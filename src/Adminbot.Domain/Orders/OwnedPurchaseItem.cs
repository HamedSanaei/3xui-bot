namespace Adminbot.Domain.Orders;

/// <summary>Creation proof observed at settlement cutoff. Never infer an outcome from the Telegram send result.</summary>
public enum PurchaseItemResult
{
    /// <summary>No POST authorization; includes the tail after the first incomplete item.</summary>
    NotStarted = 0,
    /// <summary>Authoritative add or exact read-back proved creation for this item.</summary>
    Applied = 1,
    /// <summary>Panel validation proved no creation.</summary>
    Rejected = 2,
    /// <summary>POST may have reached the panel. Exclude from the subtotal and hold for read-only review.</summary>
    Uncertain = 3
}

/// <summary>Proof and delivery claim for one position in an owned purchase, keyed by order plus one-based position.</summary>
/// <remarks>Credentials remain solely in the original creation operation. Keep these rows with the order for audit;
/// neither restart nor an expired Telegram request can reopen an uncertain delivery.</remarks>
public sealed class OwnedPurchaseItem
{
    /// <summary>Internal business key of the owned parent, enforced by a restrictive foreign key.</summary>
    public required string OrderId { get; init; }
    /// <summary>One-based original slot, not the number of deliveries or retries.</summary>
    public int Position { get; init; }
    /// <summary>Frozen provisioning evidence, independent of payment and delivery.</summary>
    public PurchaseItemResult Result { get; set; }
    /// <summary>UTC durable send claim. A claim without a message ID is uncertain and never automatically resent.</summary>
    public DateTime? SendStartedAtUtc { get; set; }
    /// <summary>Positive Telegram message ID returned in the original chat; null until confirmed.</summary>
    public int? MessageId { get; set; }
    /// <summary>Stable logical link to the XUI journal. An unattempted slot deliberately has no matching row.</summary>
    public string OperationKey => PurchaseBatch.CreationKey(OrderId, Position);
}
