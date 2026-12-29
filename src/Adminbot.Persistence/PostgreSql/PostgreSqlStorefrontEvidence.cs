using Adminbot.Application.Storefronts;
using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Projects the local evidence required to verify cross-module joins, never the protected row payloads.</summary>
/// <param name="contexts">Required factory of independent, short-lived PostgreSQL units of work.</param>
/// <remarks>Not an authorization or recovery service. An incoming tenant payment is only linked when purpose,
/// local invoice, local order, exact store, owner and customer agree. No wallet or provider operation runs.</remarks>
public sealed class PostgreSqlStorefrontEvidence(IDbContextFactory<AdminbotDbContext> contexts) : IStorefrontEvidence
{
    /// <summary>Persisted tenant checkout discriminator, distinct from a wallet top-up on the same route.</summary>
    private const string TenantOrder = "tenant_order";

    /// <summary>Counts private history in a consistent snapshot without relying on a global profile.</summary>
    /// <param name="bot">Nonempty exact route key from an authorized bot.</param>
    /// <param name="customer">Positive Telegram actor in this route.</param>
    /// <param name="token">Caller cancellation for the read transaction.</param>
    /// <returns>Detached counts for this actor and route only. No delivery or funding authority.</returns>
    /// <exception cref="ArgumentException">Invalid route or actor.</exception>
    /// <remarks>Use repeatable read so the four indexes describe the same committed state.</remarks>
    /// <example><code>var snapshot = await evidence.ActivityAsync(bot.Id, actor, token);</code></example>
    public async Task<BotActivity> ActivityAsync(string bot, long customer, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(customer);
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var snapshot = new BotActivity(
            await db.Set<BotUserStateRow>().AnyAsync(x => x.BotId == bot && x.TelegramUserId == customer, token),
            await db.Set<TelegramUpdateInboxEntryRow>().LongCountAsync(x => x.BotId == bot && x.TelegramUserId == customer, token),
            await db.Set<OwnedPurchaseOrder>().LongCountAsync(x => x.BotId == bot && x.BuyerId == customer, token),
            await db.Set<XuiV3RenewalOperation>().LongCountAsync(x => x.BotId == bot && x.TelegramUserId == customer &&
                (x.TenantBotId == null || x.TenantBotId == bot), token));
        await transaction.CommitAsync(token);
        return snapshot;
    }

    /// <summary>Finds one exact tenant order and verifies its local links in a single SQL statement.</summary>
    /// <param name="store">Nonempty tenant route from the verified binding.</param>
    /// <param name="owner">Positive Telegram store owner id at checkout.</param>
    /// <param name="customer">Positive Telegram buyer id, never the owner by default.</param>
    /// <param name="orderId">Positive local tenant order key from the store, not the public reference.</param>
    /// <param name="token">Caller cancellation of the detached projection.</param>
    /// <returns>Private link counts or null for any mismatched scope. No inference of financial success.</returns>
    /// <exception cref="ArgumentException">Missing store or invalid identifiers.</exception>
    /// <remarks>Renewals reference the public string, payments the integer. Do not coerce one into the other.</remarks>
    /// <example><code>var evidence = await storeReader.TenantAsync(route, owner, buyer, order.Id, token);</code></example>
    public async Task<TenantEvidence?> TenantAsync(string store, long owner, long customer, int orderId, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(store);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(owner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(customer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(orderId);
        await using var db = await contexts.CreateDbContextAsync(token);
        return await db.Set<TenantBotOrderRow>().Where(order => order.Id == orderId && order.TenantBotId == store &&
                order.OwnerTelegramUserId == owner && order.CustomerTelegramUserId == customer)
            .Select(order => new TenantEvidence(
                // The legacy NowPayments pointer targets Swapino; invoice ids overlap across provider tables.
                (db.Set<AtlasPayPaymentInfoRow>().Any(p => p.Id == order.AtlasPayPaymentInfoId &&
                    p.TenantBotOrderId == order.Id && p.PaymentPurpose == TenantOrder && p.BotId == store &&
                    p.TenantOwnerTelegramUserId == owner && p.TelegramUserId == customer) ? 1 : 0) +
                (db.Set<HooshPayPaymentInfoRow>().Any(p => p.Id == order.HooshPayPaymentInfoId &&
                    p.TenantBotOrderId == order.Id && p.PaymentPurpose == TenantOrder && p.BotId == store &&
                    p.TenantOwnerTelegramUserId == owner && p.TelegramUserId == customer) ? 1 : 0) +
                (db.Set<SwapinoPaymentInfoRow>().Any(p => p.Id == order.NowPaymentsPaymentInfoId &&
                    p.TenantBotOrderId == order.Id && p.PaymentPurpose == TenantOrder && p.BotId == store &&
                    p.TenantOwnerTelegramUserId == owner && p.TelegramUserId == customer) ? 1 : 0) +
                (db.Set<TetraminatorPaymentInfoRow>().Any(p => p.Id == order.TetraminatorPaymentInfoId &&
                    p.TenantBotOrderId == order.Id && p.PaymentPurpose == TenantOrder && p.BotId == store &&
                    p.TenantOwnerTelegramUserId == owner && p.TelegramUserId == customer) ? 1 : 0) +
                (db.Set<UniquePayPaymentInfoRow>().Any(p => p.Id == order.UniquePayPaymentInfoId &&
                    p.TenantBotOrderId == order.Id && p.PaymentPurpose == TenantOrder && p.BotId == store &&
                    p.TenantOwnerTelegramUserId == owner && p.TelegramUserId == customer) ? 1 : 0),
                db.Set<TenantManualPaymentReceiptRow>().Any(r => r.Id == order.ManualReceiptId &&
                    r.TenantBotOrderId == order.Id && r.OrderId == order.OrderId && r.TenantBotId == store &&
                    r.OwnerTelegramUserId == owner && r.CustomerTelegramUserId == customer),
                db.Set<TenantBotLedgerEntryRow>().LongCount(l => l.TenantBotOrderId == order.Id &&
                    l.OrderId == order.OrderId && l.TenantBotId == store &&
                    l.OwnerTelegramUserId == owner && l.CustomerTelegramUserId == customer),
                db.Set<TenantOrderNotificationRow>().LongCount(n => n.TenantBotOrderId == order.Id),
                db.Set<XuiV3RenewalOperation>().LongCount(r => r.TenantBotOrderId == order.OrderId &&
                    r.TenantBotId == store && r.TelegramUserId == customer)))
            .SingleOrDefaultAsync(token);
    }
}
