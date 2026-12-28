namespace Adminbot.Domain.Orders;

/// <summary>Shared one-item and bulk provisioning invariants. Funding and retry authority belong to the issuing storefront.</summary>
public static class PurchaseBatch
{
    /// <summary>Existing inclusive upper bound for an owned bulk sale.</summary>
    public const int MaximumQuantity = 10;

    /// <summary>Restores the legacy immutable operation key for an item, including single-item batches.</summary>
    /// <param name="orderId">Required existing unique order identity; must not contain credentials.</param>
    /// <param name="position">One-based slot in the accepted order, from one to ten.</param>
    /// <returns>Logical creation-journal key; not authorization for a POST.</returns>
    /// <remarks>Use the persisted ordinal even if earlier slots failed. Reindexing on restart could create a second account.</remarks>
    /// <example><code>var key = PurchaseBatch.CreationKey(order.Id, 1);</code></example>
    public static string CreationKey(string orderId, int position) => $"create:{orderId}:{position}";

    /// <summary>Classifies a single creation reservation for either storefront without inferring failure from a timeout.</summary>
    /// <param name="outcome">Optional persisted XUI outcome for the exact authorized item; null if never reserved.</param>
    /// <returns>Applied alone qualifies for settlement. Only explicit rejection can authorize a reviewed tenant retry.</returns>
    /// <remarks>Unknown historical or future values stay uncertain, even with explicit operator confirmation.</remarks>
    /// <example><code>var result = PurchaseBatch.Classify(creation?.Outcome);</code></example>
    public static PurchaseItemResult Classify(XuiV3CreationOutcome? outcome) => outcome switch
    {
        null or XuiV3CreationOutcome.Reserved => PurchaseItemResult.NotStarted,
        XuiV3CreationOutcome.Applied => PurchaseItemResult.Applied,
        XuiV3CreationOutcome.DefinitiveRejected => PurchaseItemResult.Rejected,
        _ => PurchaseItemResult.Uncertain
    };
}
