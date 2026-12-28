using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Adminbot.Services.Orders;

/// <summary>Short local transitions for the owned purchase aggregate and existing XUI journal in users.db.</summary>
/// <param name="users">Factory pointing to the migrated shared users file, also used by panel reservations.</param>
/// <remarks>The single host serializes a bot/buyer confirmation. Unique business keys and conditional updates still
/// guard concurrent callers. No network call is made inside a database transaction or SQLite retry.</remarks>
public sealed class OwnedPurchaseJournal(UserDbContextFactory users)
{
    /// <summary>Looks up only the active conversation's purchase key before balance, catalog and provisioning checks.</summary>
    /// <param name="botId">Internal owned bot ID from the authenticated runtime.</param>
    /// <param name="buyerId">Positive Telegram sender ID from the same private conversation.</param>
    /// <param name="session">Optional bot-scoped purchase session read from durable state, never from callback data.</param>
    /// <param name="token">Cancellation of the detached read.</param>
    /// <returns>The order and all slots, or null for a fresh session. Verify chat, panel and route with CanResume before use.</returns>
    /// <remarks>A session key alone is insufficient: the query also binds the originating bot and Telegram buyer. It does not reserve another item.</remarks>
    /// <example><code>var prior = await journal.FindAsync(botId, buyerId, state.PurchaseSessionId, token);</code></example>
    public async Task<OwnedPurchaseOrder> FindAsync(string botId, long buyerId, string session, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(session)) return null;
        var id = $"purchase:{botId}:{session}";
        await using var db = users.CreateDbContext();
        return await db.Set<OwnedPurchaseOrder>().AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == id && x.BotId == botId && x.BuyerId == buyerId, token);
    }

    /// <summary>Locks the accepted price and wallet for every slot before the first panel reservation.</summary>
    /// <param name="order">New immutable quote and bot/user/session identity, with an empty item list.</param>
    /// <param name="token">Cancellation of the local admission transaction.</param>
    /// <returns>True only for the insertion winner. False forbids provisioning with stale or legacy evidence.</returns>
    /// <exception cref="InvalidOperationException">Invalid buyer, private chat, quantity or negative sale price.</exception>
    /// <remarks>Never attach a newly chosen wallet to a historical, already-started panel operation.
    /// A conflicting or duplicate order cannot authorize another mutation.</remarks>
    /// <example><code>if (!await journal.StartAsync(order, token)) return;</code></example>
    public Task<bool> StartAsync(OwnedPurchaseOrder order, CancellationToken token)
    {
        if (order.Quantity is < 1 or > PurchaseBatch.MaximumQuantity || order.UnitToman < 0 ||
            order.BuyerId <= 0 || order.ChatId != order.BuyerId || string.IsNullOrWhiteSpace(order.BotId))
            throw new InvalidOperationException("Invalid owned purchase admission.");
        for (var i = 1; i <= order.Quantity; i++)
            order.Items.Add(new OwnedPurchaseItem { OrderId = order.Id, Position = i });
        var keys = order.Items.Select(x => x.OperationKey).ToArray();
        return SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var session = await db.BotUserStates.AsNoTracking()
                .SingleOrDefaultAsync(x => x.BotId == order.BotId && x.TelegramUserId == order.BuyerId, ct);
            if (session is not { Flow: "xui-v3", LastStep: "confirm" } ||
                string.IsNullOrWhiteSpace(session.PurchaseSessionId) ||
                order.Id != $"purchase:{order.BotId}:{session.PurchaseSessionId}" ||
                await db.Set<OwnedPurchaseOrder>().AnyAsync(x => x.Id == order.Id, ct) ||
                await db.XuiV3CreationOperations.AnyAsync(x => keys.Contains(x.OperationKey), ct))
                return false;
            db.Add(order);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }, token);
    }

    /// <summary>Freezes actual panel outcomes in a short transaction, including the unattempted tail after the first failure.</summary>
    /// <param name="order">Admitted owned order. Its buyer, stored panel identity and price must match every reservation.</param>
    /// <param name="token">Cancellation of the local proof lookup and save.</param>
    /// <returns>The detached sealed order; derive the amount only from its proven subtotal.</returns>
    /// <exception cref="InvalidOperationException">Creation references, terms or identities disagree.</exception>
    /// <remarks>Reopening an interrupted order uses only the existing operations. No next slot is posted.
    /// The buyer's bot-scoped counter advances in the same commit without replacing confirmation state.</remarks>
    /// <example><code>var frozen = await journal.SealAsync(order, token);</code></example>
    public Task<OwnedPurchaseOrder> SealAsync(OwnedPurchaseOrder order, CancellationToken token) =>
        SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var saved = await db.Set<OwnedPurchaseOrder>().Include(x => x.Items).SingleAsync(x => x.Id == order.Id, ct);
            if (!saved.CanResume(order.BotId, order.BuyerId, order.ChatId, order.PanelKey, order.SiteWallet))
                throw new InvalidOperationException("Purchase order origin conflict.");
            if (saved.SealedAtUtc.HasValue) return saved;

            var keys = saved.Items.Select(x => x.OperationKey).ToArray();
            var proofs = await db.XuiV3CreationOperations.AsNoTracking().Where(x => keys.Contains(x.OperationKey))
                .ToDictionaryAsync(x => x.OperationKey, ct);
            foreach (var item in saved.Items)
            {
                if (!proofs.TryGetValue(item.OperationKey, out var proof)) continue;
                var parameters = JObject.Parse(proof.BusinessParametersJson);
                if (proof.TelegramUserId != saved.BuyerId || proof.PanelKey != saved.PanelKey ||
                    parameters.Value<long?>("PriceToman") != saved.UnitToman ||
                    parameters.Value<long?>("TrafficBytes") != saved.TrafficBytes ||
                    parameters.Value<int?>("DurationDays") != saved.DurationDays)
                    throw new InvalidOperationException("Purchase reservation terms conflict.");
                item.Result = PurchaseBatch.Classify(proof.Outcome);
            }
            saved.SealedAtUtc = DateTime.UtcNow;
            _ = saved.ProvenSubtotal();
            var successes = saved.Items.Count(x => x.Result == PurchaseItemResult.Applied);
            if (successes > 0)
            {
                // No partial state write from the panel client: keep the plan and session available for crash recovery.
                await db.BotUserStates.Where(x => x.BotId == saved.BotId && x.TelegramUserId == saved.BuyerId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.AccountCounter, x => x.AccountCounter + successes), ct);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return saved;
        }, token);

    /// <summary>Claims the first and only automatic credentials send for a settled applied slot.</summary>
    /// <param name="item">Detached item from the validated owned order; the database rechecks the sealed result.</param>
    /// <param name="token">Cancellation before the durable local claim.</param>
    /// <returns>True only to the sender that committed the claim. False must never cause another delivery attempt.</returns>
    /// <remarks>Deliberately no expiring lease: a lost Telegram acknowledgement is indistinguishable from a successful send.</remarks>
    /// <example><code>if (await journal.TryClaimAsync(item, token)) await SendAsync(item);</code></example>
    public Task<bool> TryClaimAsync(OwnedPurchaseItem item, CancellationToken token) =>
        SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            var now = DateTime.UtcNow;
            return await db.Set<OwnedPurchaseItem>().Where(x => x.OrderId == item.OrderId && x.Position == item.Position &&
                    x.Result == PurchaseItemResult.Applied && x.SendStartedAtUtc == null && x.MessageId == null &&
                    db.Set<OwnedPurchaseOrder>().Any(o => o.Id == x.OrderId && o.SettledAtUtc != null && o.StoppedAtUtc == null))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SendStartedAtUtc, now), ct) == 1;
        }, token);

    /// <summary>Saves the Telegram acknowledgement without reopening or changing settlement.</summary>
    /// <param name="item">Exact claimed order slot.</param>
    /// <param name="messageId">Positive Telegram message ID returned in the bound delivery chat.</param>
    /// <param name="token">Cancellation of the short acknowledgement write; a failed write leaves the claim closed.</param>
    /// <returns>Completion after persisting the message ID once.</returns>
    /// <remarks>Only an existing send claim can record a positive message ID. A replay with a different ID cannot overwrite delivery evidence.</remarks>
    /// <exception cref="InvalidOperationException">Telegram returned no message identity or the claim is absent or conflicting.</exception>
    /// <example><code>await journal.DeliveredAsync(item, message.Id, token);</code></example>
    public async Task DeliveredAsync(OwnedPurchaseItem item, int messageId, CancellationToken token)
    {
        var changed = await SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            return await db.Set<OwnedPurchaseItem>().Where(x => x.OrderId == item.OrderId && x.Position == item.Position &&
                    x.SendStartedAtUtc != null && (x.MessageId == null || x.MessageId == messageId) && messageId > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.MessageId, messageId), ct);
        }, token);
        if (changed != 1)
            throw new InvalidOperationException("Purchase delivery acknowledgement missing.");
    }
}
