namespace Adminbot.Application.Renewals;

/// <summary>Restricts tenant recovery to the original order's receipt and settlement path, without a mutation API.</summary>
public interface ITenantRenewalSettlement
{
    /// <summary>Completes a proven tenant renewal under the shared order gate.</summary>
    /// <param name="operation">Applied durable record pinned to the paying storefront, buyer and immutable terms.</param>
    /// <param name="cancellationToken">Cancellation for gate, evidence and journal work, never a refund instruction.</param>
    /// <returns>True for durable completion, false for an unresolved or conflicting order that must stay locked.</returns>
    /// <remarks>Official orders credit profit. Manual and customer-wallet orders consume the original base-cost
    /// route. Repeating a notification or callback must not produce another ledger entry or panel change.</remarks>
    /// <example><code>await settlement.SettleRecoveredTenantRenewalAsync(applied, token);</code></example>
    Task<bool> SettleRecoveredTenantRenewalAsync(Domain.XuiV3RenewalOperation operation, CancellationToken cancellationToken);
}
