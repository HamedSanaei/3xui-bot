using Adminbot.Domain;
using Adminbot.Domain.Renewals;

namespace Adminbot.Application.Renewals;

/// <summary>Exact receipt for one owned renewal in whole toman. Balance may be negative only under existing wallet rules.</summary>
/// <param name="Key">Stable local or website receipt key, never derived from a new Telegram callback.</param>
/// <param name="Payer">Telegram user charged; not necessarily the panel owner.</param>
/// <param name="BeforeBalance">Original pre-debit balance in toman, never sampled after a restart.</param>
/// <param name="AfterBalance">Committed post-debit balance in toman.</param>
/// <param name="Site">True only for a final website receipt, false for a local receipt including a permitted fallback.</param>
public sealed record RenewalDebit(string Key, long Payer, long BeforeBalance, long AfterBalance, bool Site);

/// <summary>Disposition of owned settlement; only a complete durable marker authorizes a success notification.</summary>
/// <param name="Receipt">Exact receipt if available. Null for historical already-settled rows without proof.</param>
/// <param name="InProgress">Another executor still holds a claim; never initiate an alternate debit.</param>
/// <param name="ManualReview">Money movement is prohibited until reviewed by an operator.</param>
public sealed record RenewalSettlement(RenewalDebit? Receipt = null, bool InProgress = false, bool ManualReview = false);

/// <summary>Durable boundary for owned renewals. No panel, catalog, conversation or notification dependency is permitted.</summary>
public interface IRenewalFunding
{
    /// <summary>Reads current immutable terms and actor from users storage by the existing operation key.</summary>
    /// <param name="key">Opaque operation key from admission. Not a Telegram id or panel credential.</param>
    /// <param name="token">Cancellation before financial work.</param>
    /// <returns>Detached authoritative row, or null if no longer present.</returns>
    /// <remarks>Do not replace the original buyer with the current callback sender or resolve a new price during recovery.</remarks>
    /// <example><code>var original = await funding.LoadAsync(operation.OperationKey, token);</code></example>
    Task<XuiV3RenewalOperation?> LoadAsync(string key, CancellationToken token);

    /// <summary>Commits sole authorization to debit for a proven, eligible applied renewal.</summary>
    /// <param name="row">Fresh applied owned row scoped to the same bot and payer.</param>
    /// <param name="token">Cancellation of the conditional marker update.</param>
    /// <returns>True only for the executor changing pending to settling. The claim itself moves no money.</returns>
    /// <remarks>Only the successful claimant may invoke the debit port. Other callers must inspect durable receipts instead.</remarks>
    /// <example><code>var canDebit = await funding.ClaimAsync(applied, token);</code></example>
    Task<bool> ClaimAsync(XuiV3RenewalOperation row, CancellationToken token);

    /// <summary>Reads committed local or website evidence without retrying either wallet.</summary>
    /// <param name="row">Original operation with immutable receipt identity and positive price in toman.</param>
    /// <param name="token">Cancellation for both receipt reads.</param>
    /// <returns>Existing proof or null when none can safely be established.</returns>
    /// <remarks>Null does not prove a debit failed. A previous claimant may have lost its response or still be writing evidence.</remarks>
    /// <example><code>var prior = await funding.ReadAsync(original, token);</code></example>
    Task<RenewalDebit?> ReadAsync(XuiV3RenewalOperation row, CancellationToken token);

    /// <summary>Executes the first debit from frozen terms only after winning the settlement marker.</summary>
    /// <param name="row">Applied operation with original bot, payer, amount in toman and selected wallet.</param>
    /// <param name="token">Cancellation cannot authorize replay of an uncertain debit.</param>
    /// <returns>Committed receipt. An indeterminate site call must never fall through to a local debit.</returns>
    /// <remarks>A refusal before dispatch may permit the documented wallet fallback. An ambiguous site debit must never trigger local collection.</remarks>
    /// <example><code>if (canDebit &amp;&amp; prior is null) debit = await funding.DebitAsync(original, token);</code></example>
    Task<RenewalDebit> DebitAsync(XuiV3RenewalOperation row, CancellationToken token);

    /// <summary>Projects an existing receipt, then marks settled and releases the lock.</summary>
    /// <param name="row">Original operation linked to the immutable debit key.</param>
    /// <param name="debit">Validated proof, not a request for new money movement.</param>
    /// <param name="token">Cancellation of idempotent writes; recovery may complete them later.</param>
    /// <returns>Task completing after the durable users settlement marker.</returns>
    /// <remarks>Repairing a missing ledger projection uses the existing debit key, not another withdrawal. Do not unlock before durable completion.</remarks>
    /// <example><code>await funding.CompleteAsync(original, verifiedReceipt, token);</code></example>
    Task CompleteAsync(XuiV3RenewalOperation row, RenewalDebit debit, CancellationToken token);

    /// <summary>Parks a stale executor with no conclusive financial proof; never repeats a debit.</summary>
    /// <param name="row">Unresolved receipt-less operation whose lease is checked in storage.</param>
    /// <param name="token">Cancellation of the status check.</param>
    /// <returns>Persisted settlement status; active claims remain pending further checks.</returns>
    /// <remarks>Call after a lost claim with no receipt. An elapsed grant is grounds for investigation, never implicit permission to replay.</remarks>
    /// <example><code>var state = await funding.CheckLeaseAsync(original, token);</code></example>
    Task<string> CheckLeaseAsync(XuiV3RenewalOperation row, CancellationToken token);
}

/// <summary>Settles a proven owned renewal, also completing the journal after a crash between two databases.</summary>
/// <param name="funding">Scoped invoice and receipt ports with atomic, duplicate-resistant writes.</param>
public sealed class SettleOwnedRenewal(IRenewalFunding funding)
{
    /// <summary>Authorizes the original buyer and settles the stored amount once, without repeating a panel action.</summary>
    /// <param name="key">Required opaque durable operation key from this confirmation or recovery claim.</param>
    /// <param name="botId">Originating enabled owned storefront identifier, not a Telegram token.</param>
    /// <param name="payer">Authenticated Telegram buyer from the bot or the original durable assignment; positive.</param>
    /// <param name="token">Request or worker lifetime. Cancellation never resets a debit claim.</param>
    /// <returns>Durable outcome. Only success may produce a notification; no message failure affects money.</returns>
    /// <remarks>The authoritative price is positive whole toman from admission. A local wallet may go negative
    /// under existing post-delivery rules. After a crash only a proven receipt may complete the projection.
    /// An orphaned settling marker without proof stays locked instead of debiting again.</remarks>
    /// <exception cref="InvalidOperationException">Receipt identity, amount or wallet conflicts with the durable intent.</exception>
    /// <example><code>var result = await settlement.ExecuteAsync(row.OperationKey, bot.Id, buyer.Id, token);</code></example>
    public async Task<RenewalSettlement> ExecuteAsync(string key, string botId, long payer, CancellationToken token)
    {
        var row = await funding.LoadAsync(key, token);
        if (row == null || !RenewalIdentity.CanSettle(row) || payer <= 0 || row.TelegramUserId != payer ||
            string.IsNullOrWhiteSpace(botId) || row.BotId != botId || !string.IsNullOrEmpty(row.TenantBotOrderId) ||
            !string.IsNullOrEmpty(row.TenantBotId) || row.PriceToman <= 0 ||
            row.PaymentMethod is not ("credit" or "gozargah_site_wallet"))
            return new(ManualReview: true);

        var settled = row.SettlementStatus == XuiV3RenewalSettlementStatuses.Settled;
        var winner = row.SettlementStatus == XuiV3RenewalSettlementStatuses.Pending && await funding.ClaimAsync(row, token);
        var receipt = await funding.ReadAsync(row, token);
        if (receipt == null)
        {
            if (settled)
                return new();
            if (!winner)
            {
                var state = await funding.CheckLeaseAsync(row, token);
                return state switch
                {
                    XuiV3RenewalSettlementStatuses.Settled => new(),
                    XuiV3RenewalSettlementStatuses.ManualReview => new(ManualReview: true),
                    _ => new(InProgress: true)
                };
            }
            receipt = await funding.DebitAsync(row, token);
        }

        // Re-receiving a callback can complete a lost journal write, never debit a second wallet.
        if (receipt.Payer != payer || receipt.Key != RenewalIdentity.ReceiptKey(row, receipt.Site) ||
            (decimal)receipt.BeforeBalance - receipt.AfterBalance != row.PriceToman ||
            (receipt.Site && row.PaymentMethod != "gozargah_site_wallet"))
            throw new InvalidOperationException("Conflicting renewal payment evidence.");
        if (!settled)
            await funding.CompleteAsync(row, receipt, token);
        return new(receipt);
    }
}
