using Adminbot.Domain.Orders;

namespace Adminbot.Application.Orders;

/// <summary>Proven debit of a single sealed owned order. Never log balances or display these without payer authorization.</summary>
/// <param name="Key">Original immutable wallet operation key for the selected source.</param>
/// <param name="BuyerId">Global numeric Telegram payer on that receipt.</param>
/// <param name="BeforeToman">Signed whole-toman wallet balance immediately before this exact posting.</param>
/// <param name="AfterToman">Signed whole-toman balance on the same receipt, not a later balance query.</param>
public sealed record PurchaseDebit(string Key, long BuyerId, long BeforeToman, long AfterToman);

/// <summary>Owned purchase debits. The projection-only recovery path must never depend on this port.</summary>
public interface IPurchaseFunding
{
    /// <summary>Returns the exact prior receipt or executes the already accepted source-specific debit once.</summary>
    /// <param name="order">Sealed, caller-authorized owned purchase including the immutable route and bot ID.</param>
    /// <param name="amountToman">Nonnegative proven item subtotal, in whole toman.</param>
    /// <param name="token">Cancellation; a cancelled external debit is not proof of failure.</param>
    /// <returns>Original balances or null only for a definite pre-debit site refusal. An ambiguous debit must throw.</returns>
    /// <remarks>Never substitute another funding route. Zero-cost sales have equal balances and no receipt write.</remarks>
    /// <example><code>var receipt = await funding.DebitOnceAsync(order, order.PayableSubtotal(), token);</code></example>
    Task<PurchaseDebit?> DebitOnceAsync(OwnedPurchaseOrder order, long amountToman, CancellationToken token);
}

/// <summary>Local funding milestones and projection. Implementations can audit receipts, never issue debits.</summary>
public interface IPurchaseProjection
{
    /// <summary>Records proof of funding separately from the ledger projection; null permanently stops a refused order.</summary>
    /// <param name="order">Sealed owned order matching the authorized debit key.</param>
    /// <param name="debit">Validated receipt, or null for a definite site refusal before any request.</param>
    /// <param name="token">Cancellation of the short local database update.</param>
    /// <returns>Completion of the idempotent milestone, without a balance change.</returns>
    /// <remarks>Refused orders cannot later be funded through the local wallet.</remarks>
    /// <example><code>await projection.RecordFundingAsync(order, receipt, token);</code></example>
    Task RecordFundingAsync(OwnedPurchaseOrder order, PurchaseDebit? debit, CancellationToken token);

    /// <summary>Projects the ledger under the receipt key and only then enables per-item delivery.</summary>
    /// <param name="order">Funded purchase with a frozen item count and source.</param>
    /// <param name="debit">Validated before/after evidence from the selected wallet; never a new debit request.</param>
    /// <param name="token">Cancellation of local projection and marker writes.</param>
    /// <returns>Completion after recording settlement, with no contact to XUI or Telegram.</returns>
    /// <remarks>Site purchases do not write local wallet rows. A projection failure leaves the original debit authoritative.</remarks>
    /// <example><code>await projection.CommitSettlementAsync(order, receipt, token);</code></example>
    Task CommitSettlementAsync(OwnedPurchaseOrder order, PurchaseDebit debit, CancellationToken token);
}
