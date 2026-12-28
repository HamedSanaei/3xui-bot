using Adminbot.Application.Renewals;
using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Services.Renewals;

/// <summary>Bridges renewal claims, immutable debit receipts and ledger projection without a Telegram conversation.</summary>
/// <param name="users">Factory for independent short-lived journal reads, never shared with a remote call.</param>
/// <param name="operations">Global account lock and authorized settlement markers in users.db.</param>
/// <param name="credentials">Atomic bot wallet/receipt writer in credentials.db, shared across owned bots.</param>
/// <param name="ledger">Users ledger projection keyed by the same local debit reference.</param>
/// <param name="site">Website adapter that durably records an intent before remote debit.</param>
public sealed class OwnedRenewalFunding(UserDbContextFactory users, XuiV3RenewalOperationStore operations,
    CredentialsStore credentials, WalletLedgerService ledger, GozargahSiteSyncService site) : IRenewalFunding
{
    /// <summary>Loads the immutable operation rather than a replacement price or callback wallet.</summary>
    /// <param name="key">Required opaque key of the existing owned renewal.</param>
    /// <param name="token">Cancellation for this users.db read.</param>
    /// <returns>Detached original terms or null; an absent record prohibits settlement.</returns>
    /// <remarks>Use the committed payer and route, never a callback's current user or a newly chosen payment method.</remarks>
    /// <example><code>var original = await funding.LoadAsync(operationKey, token);</code></example>
    public Task<XuiV3RenewalOperation> LoadAsync(string key, CancellationToken token) =>
        operations.GetByKeyAsync(key, token);

    /// <summary>Commits an exclusive pending-to-settling marker before either wallet may be called.</summary>
    /// <param name="row">Applied operation validated against the originating bot and payer.</param>
    /// <param name="token">Database cancellation; it never resets a committed claim.</param>
    /// <returns>True only for the first authorized executor. No wallet debit occurs here.</returns>
    /// <remarks>Only the winning transition can initiate collection. Losing callers may look for receipts but must not repeat a debit.</remarks>
    /// <example><code>var acquired = await funding.ClaimAsync(applied, token);</code></example>
    public Task<bool> ClaimAsync(XuiV3RenewalOperation row, CancellationToken token) =>
        operations.TryClaimSettlementAsync(row, token);

    /// <summary>Checks both possible debit stores, preventing cross-wallet retries of a sending website intent.</summary>
    /// <param name="row">Applied operation with original positive price in toman and payer identity.</param>
    /// <param name="token">Cancellation for read-only receipt queries.</param>
    /// <returns>Existing immutable receipt, or null if no debit has been proven.</returns>
    /// <remarks>Old local receipts may omit bot id, but payer, signed amount and key must match. Inconclusive site
    /// evidence can never create a second site or bot debit. No balance is inferred from a current wallet value.</remarks>
    /// <exception cref="InvalidOperationException">Stored payment evidence conflicts or is ambiguous.</exception>
    public async Task<RenewalDebit> ReadAsync(XuiV3RenewalOperation row, CancellationToken token)
    {
        var key = RenewalIdentity.ReceiptKey(row, false);
        var receipt = await credentials.GetWalletOperationAsync(key, token);
        if (row.PaymentMethod == "gozargah_site_wallet")
        {
            var siteKey = RenewalIdentity.ReceiptKey(row, true);
            await using var db = users.CreateDbContext();
            var proof = await db.Set<SiteWalletDebitOperation>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == siteKey, token);
            if (proof != null)
            {
                if (receipt != null || proof.AmountToman != row.PriceToman || proof.OwnerTelegramUserId != row.TelegramUserId)
                    throw new InvalidOperationException("Conflicting renewal wallet receipts.");
                if (proof.Status != "applied")
                {
                    if (row.SettlementStatus == XuiV3RenewalSettlementStatuses.Pending)
                        throw new SiteWalletDebitUncertainException(siteKey);
                    return null;
                }
                return new(proof.Id, proof.OwnerTelegramUserId, proof.BeforeBalance, proof.AfterBalance, true);
            }
        }

        if (receipt == null)
            return null;
        if ((!string.IsNullOrEmpty(receipt.BotId) && receipt.BotId != row.BotId) ||
            receipt.AmountToman != -row.PriceToman || receipt.TelegramUserId != row.TelegramUserId)
            throw new InvalidOperationException("Conflicting renewal wallet receipt.");
        return new(receipt.OperationKey, receipt.TelegramUserId, receipt.BeforeBalance, receipt.AfterBalance, false);
    }

    /// <summary>Debits once after delivery, using only the immutable funding route.</summary>
    /// <param name="row">Applied owned operation whose caller won the durable settlement claim.</param>
    /// <param name="token">Cancellation may interrupt confirmation; a committed debit is recoverable by receipt only.</param>
    /// <returns>Committed before/after balances in toman. Post-delivery local debit retains the existing overdraft policy.</returns>
    /// <remarks>A website rejection before dispatch permits the existing bot fallback. Any uncertain send throws
    /// instead. No local transaction is held during website I/O; the balance and local receipt commit together.</remarks>
    /// <exception cref="InvalidOperationException">Missing payer, orphaned ledger or ambiguous remote outcome.</exception>
    public async Task<RenewalDebit> DebitAsync(XuiV3RenewalOperation row, CancellationToken token)
    {
        var key = RenewalIdentity.ReceiptKey(row, false);
        if (await ledger.GetByKeyAsync(key, token) != null)
            throw new InvalidOperationException("Historical renewal ledger lacks an authoritative debit receipt.");

        if (row.PaymentMethod == "gozargah_site_wallet")
        {
            var debit = await site.DeductSiteWalletAfterPanelSuccessAsync(row.TelegramUserId, row.PriceToman,
                "xui-v3-client", row.OperationId, "XUI account renewal", token);
            if (debit.Success)
                return new(RenewalIdentity.ReceiptKey(row, true), row.TelegramUserId, debit.BeforeWallet, debit.AfterWallet, true);
        }

        var receipt = await credentials.MutateWalletAsync(row.TelegramUserId, -row.PriceToman, key, token, row.BotId)
            ?? throw new InvalidOperationException("Renewal payer not found.");
        return new(receipt.OperationKey, receipt.TelegramUserId, receipt.BeforeBalance, receipt.AfterBalance, false);
    }

    /// <summary>Projects the local signed receipt once and releases the operation lock only after persistence.</summary>
    /// <param name="row">Original renewal, carrying the panel reference and bot of the buyer.</param>
    /// <param name="debit">Proven receipt, in whole toman. Site debits remain in their own journal.</param>
    /// <param name="token">Cancellation can leave a projection incomplete; the same proof completes it after restart.</param>
    /// <returns>Task completing after settlement. Does not issue wallet or panel mutations, or send notifications.</returns>
    /// <remarks>Ledger insert and terminal status are individually idempotent. Repeating after either commit is safe.</remarks>
    public async Task CompleteAsync(XuiV3RenewalOperation row, RenewalDebit debit, CancellationToken token)
    {
        if (!debit.Site)
            await ledger.RecordAsync(row.TelegramUserId, WalletLedgerDirections.Debit, row.PriceToman,
                debit.BeforeBalance, debit.AfterBalance, WalletLedgerReasons.AccountRenew,
                provider: row.PaymentMethod == "gozargah_site_wallet" ? "gozargah_site_wallet_fallback_bot_wallet" : "wallet",
                referenceType: "xui-v3-client", referenceId: row.TargetEmail, description: "XUI account renewal",
                botId: row.BotId, idempotencyKey: debit.Key, cancellationToken: token);

        await operations.MarkSettledAsync(row, token);
    }

    /// <summary>Escalates an expired, unproven settlement lease without retrying a financial mutation.</summary>
    /// <param name="row">Applied row for which neither journal could prove a debit.</param>
    /// <param name="token">Cancellation for the conditional users.db transition.</param>
    /// <returns>Current persisted settlement state.</returns>
    /// <remarks>Expiration is evidence of an abandoned claim, not proof that the website or local wallet was untouched.</remarks>
    /// <example><code>var state = await funding.CheckLeaseAsync(applied, token);</code></example>
    public Task<string> CheckLeaseAsync(XuiV3RenewalOperation row, CancellationToken token) =>
        operations.ResolveSettlementStateAsync(row, token);
}
