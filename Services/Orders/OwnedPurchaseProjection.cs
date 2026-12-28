using Adminbot.Application.Orders;
using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Services.Orders;

/// <summary>Records owned funding evidence and releases individual deliveries, without debit or provider capabilities.</summary>
/// <param name="users">Local database of owned sales, including their exact frozen item sets.</param>
/// <param name="ledger">Existing receipt-validated ledger writer shared between callback and background recovery.</param>
/// <remarks>Each users.db transition is idempotent. A ledger failure leaves the original receipt intact for the next attempt.</remarks>
public sealed class OwnedPurchaseProjection(UserDbContextFactory users, WalletLedgerService ledger) : IPurchaseProjection
{
    /// <summary>Identifies purchase receipts with durable headers and repairs only their local projections.</summary>
    /// <param name="receipt">Committed signed debit in credentials.db. Never derive its buyer from an active Telegram session.</param>
    /// <param name="token">Cancellation of local recovery. The receipt remains eligible if projection stops.</param>
    /// <returns>True if the original order was recognized and settled; false for unrelated or pre-header legacy keys.</returns>
    /// <remarks>Legacy receipts still use the historical audit path. Once a header exists, any mismatch blocks projection
    /// rather than falling back to a generic receipt. This worker never claims or delivers a customer's private account.</remarks>
    /// <exception cref="InvalidOperationException">A sale exists but its route, bot, evidence or amount is inconsistent.</exception>
    /// <example><code>if (await projection.TryRecoverAsync(receipt, token)) MarkReconciled(receipt);</code></example>
    public async Task<bool> TryRecoverAsync(WalletOperation receipt, CancellationToken token)
    {
        const string prefix = "purchase:";
        const string suffix = ":debit";
        if (!receipt.OperationKey.StartsWith("purchase:purchase:", StringComparison.Ordinal) ||
            !receipt.OperationKey.EndsWith(suffix, StringComparison.Ordinal))
            return false;

        var id = receipt.OperationKey[prefix.Length..^suffix.Length];
        await using var db = users.CreateDbContext();
        var order = await db.Set<OwnedPurchaseOrder>().AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == id, token);
        if (order == null) return false;
        if (order.SiteWallet || order.BotId != receipt.BotId || receipt.AmountToman >= 0 ||
            receipt.AmountToman != -order.ProvenSubtotal())
            throw new InvalidOperationException("Owned purchase receipt conflicts with the saved order.");

        await SettleOwnedPurchase.ApplyProofAsync(this, order, new PurchaseDebit(receipt.OperationKey,
            receipt.TelegramUserId, receipt.BeforeBalance, receipt.AfterBalance), token);
        return true;
    }

    /// <summary>Marks source funding observed or definitively refused, without changing any balance.</summary>
    /// <param name="order">Authorized, sealed order in users.db.</param>
    /// <param name="debit">Validated evidence from the application, null only for pre-debit site refusal.</param>
    /// <param name="token">Cancellation of a local conditional update.</param>
    /// <returns>Completion when the order has the requested durable funding marker.</returns>
    /// <remarks>The stop fence must precede any rollback. No network call occurs inside SQLite retries.</remarks>
    /// <exception cref="InvalidOperationException">The order is not sealed or its other terminal path won.</exception>
    /// <example><code>await projection.RecordFundingAsync(order, debit, token);</code></example>
    public async Task RecordFundingAsync(OwnedPurchaseOrder order, PurchaseDebit debit, CancellationToken token)
    {
        var now = DateTime.UtcNow;
        var changed = await SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            var active = db.Set<OwnedPurchaseOrder>().Where(x => x.Id == order.Id && x.SealedAtUtc != null && x.StoppedAtUtc == null);
            return debit == null
                ? await active.Where(x => x.SiteWallet && x.FundedAtUtc == null && x.SettledAtUtc == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.StoppedAtUtc, now), ct)
                : await active.ExecuteUpdateAsync(s => s.SetProperty(x => x.FundedAtUtc, x => x.FundedAtUtc ?? now), ct);
        }, token);
        if (changed != 1)
            throw new InvalidOperationException("Purchase funding transition refused.");
        if (debit == null) order.StoppedAtUtc = now;
        else order.FundedAtUtc = now;
    }

    /// <summary>Projects the receipt once, then independently releases only proved items for delivery.</summary>
    /// <param name="order">Funded owned order; the header and ledger use the original business key.</param>
    /// <param name="debit">Validated payer balances in whole toman, never a fresh debit instruction.</param>
    /// <param name="token">Cancellation of ledger and order marker writes.</param>
    /// <returns>Completion after the settlement marker is durable. Telegram delivery may still be pending.</returns>
    /// <remarks>Crash recovery uses the same ledger key even when the independent wallet reconciler wins.
    /// Site sales have no local wallet projection; a failed notification must never recall either wallet.</remarks>
    /// <exception cref="InvalidOperationException">Funding has not committed or the existing projection conflicts.</exception>
    /// <example><code>await projection.CommitSettlementAsync(order, debit, token);</code></example>
    public async Task CommitSettlementAsync(OwnedPurchaseOrder order, PurchaseDebit debit, CancellationToken token)
    {
        if (order.FundedAtUtc == null || debit.Key != order.DebitKey || order.StoppedAtUtc.HasValue)
            throw new InvalidOperationException("Purchase is not funded.");
        var amount = order.ProvenSubtotal();
        if (!order.SiteWallet && amount > 0)
        {
            var audit = await ledger.RecordAsync(order.BuyerId, WalletLedgerDirections.Debit, amount,
                debit.BeforeToman, debit.AfterToman, WalletLedgerReasons.AccountPurchase, provider: "wallet",
                referenceType: "xui-v3-bulk", referenceId: order.Id, orderId: order.Id,
                description: "Owned XUI account purchase", botId: order.BotId,
                idempotencyKey: order.DebitKey, cancellationToken: token);
            if (audit.BotId != order.BotId || audit.OrderId != order.Id || audit.BalanceBefore != debit.BeforeToman ||
                audit.BalanceAfter != debit.AfterToman)
                throw new InvalidOperationException("Purchase audit conflicts with committed debit.");
        }
        if (order.SettledAtUtc.HasValue) return;

        var now = DateTime.UtcNow;
        var changed = await SqliteOperation.RunAsync(async ct =>
        {
            await using var db = users.CreateDbContext();
            return await db.Set<OwnedPurchaseOrder>()
                .Where(x => x.Id == order.Id && x.FundedAtUtc != null && x.StoppedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SettledAtUtc, x => x.SettledAtUtc ?? now), ct);
        }, token);
        if (changed != 1)
            throw new InvalidOperationException("Purchase settlement transition refused.");
        order.SettledAtUtc = now;
    }
}
