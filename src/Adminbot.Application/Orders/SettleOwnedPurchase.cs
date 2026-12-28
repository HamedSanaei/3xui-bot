using Adminbot.Domain.Orders;

namespace Adminbot.Application.Orders;

/// <summary>Completes the funding and settlement milestones without invoking account creation or sending Telegram messages.</summary>
/// <param name="funding">Required source adapter for an admitted website or bot wallet purchase.</param>
/// <param name="projection">Required local users store. Independent recovery only receives this restricted port.</param>
/// <remarks>Restart always looks up an existing debit before attempting projection. A crash during delivery cannot change the price.</remarks>
public sealed class SettleOwnedPurchase(IPurchaseFunding funding, IPurchaseProjection projection)
{
    /// <summary>Checks the exact receipt against the sealed successful subtotal before projecting any financial marker.</summary>
    /// <param name="order">Required owned sale with at least one successful item, validated for this bot, payer, chat and panel.</param>
    /// <param name="token">Cancellation of one confirmation; never authorizes retries of ambiguous site debits.</param>
    /// <returns>Original payer balances, or null only for definite site refusal before debit. No other failure authorizes reversal.</returns>
    /// <exception cref="InvalidOperationException">The sale stopped, has no proven delivery, or receipt evidence conflicts.</exception>
    /// <remarks>No cross-file transaction. The adapter enforces uniqueness in each store. A committed receipt can repair a
    /// missing projection even when the remaining wallet balance could not cover another copy of the order.</remarks>
    /// <example><code>var receipt = await useCase.ExecuteAsync(sealedOrder, token);</code></example>
    public async Task<PurchaseDebit?> ExecuteAsync(OwnedPurchaseOrder order, CancellationToken token)
    {
        var amount = order.PayableSubtotal();
        var debit = await funding.DebitOnceAsync(order, amount, token);
        await ApplyProofAsync(projection, order, debit, token);
        return debit;
    }

    /// <summary>Verifies an already committed receipt independently of the Telegram request, without debit capability.</summary>
    /// <param name="projection">Local marker and ledger writer; uses the same unique keys as the interactive route.</param>
    /// <param name="order">Sealed owned order loaded by exact order ID. Never infer a missing order or a new price.</param>
    /// <param name="debit">Matching evidence in whole toman, null only for a definite pre-request website refusal.</param>
    /// <param name="token">Cancellation of local projection; a later worker can resume the same receipt.</param>
    /// <returns>Completion after marking refusal or posting the validated ledger and settlement milestones.</returns>
    /// <remarks>The caller must validate bot and funding source. No Telegram delivery, XUI mutation or balance change is possible here.</remarks>
    /// <exception cref="InvalidOperationException">Order, payer, amount or receipt does not match the sealed success prefix.</exception>
    /// <example><code>await SettleOwnedPurchase.ApplyProofAsync(projection, saved, receipt, token);</code></example>
    public static async Task ApplyProofAsync(IPurchaseProjection projection, OwnedPurchaseOrder order, PurchaseDebit? debit,
        CancellationToken token)
    {
        var amount = order.PayableSubtotal();
        if (debit is null)
        {
            // A missing receipt for an already funded purchase is never evidence for deleting a panel account.
            if (!order.SiteWallet || order.FundedAtUtc.HasValue || order.SettledAtUtc.HasValue)
                throw new InvalidOperationException("Missing purchase debit proof.");
            await projection.RecordFundingAsync(order, null, token);
            return;
        }

        if (debit.Key != order.DebitKey || debit.BuyerId != order.BuyerId ||
            (decimal)debit.BeforeToman - debit.AfterToman != amount)
            throw new InvalidOperationException("Purchase debit proof conflict.");
        if (!order.FundedAtUtc.HasValue)
            await projection.RecordFundingAsync(order, debit, token);
        await projection.CommitSettlementAsync(order, debit, token);
    }
}
