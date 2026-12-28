namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Individual card payment evidence. Only the order-selected attempt can authorize delivery.</summary>
/// <remarks>Storage only: users.db/TenantManualPaymentReceipts to app.tenant_manual_payment_receipts. Keep this row inside Persistence.</remarks>
internal sealed class TenantManualPaymentReceiptRow
{
    /// <summary>Local identity in tenant_manual_payment_receipts; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Opaque public order reference. Never cast to a local payment ID.</summary>
    public string? OrderId { get; set; }
    /// <summary>Internal store key. Check the customer and the owner in this scope before use.</summary>
    public string? TenantBotId { get; set; }
    /// <summary>Tenant bot username from TenantManualPaymentReceipts.TenantBotUsername.</summary>
    public string? TenantBotUsername { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Telegram customer identifier within the associated store.</summary>
    public long CustomerTelegramUserId { get; set; }
    /// <summary>Customer chat id from TenantManualPaymentReceipts.CustomerChatId.</summary>
    public long CustomerChatId { get; set; }
    /// <summary>Photo file id from TenantManualPaymentReceipts.PhotoFileId.</summary>
    public string? PhotoFileId { get; set; }
    /// <summary>Amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long AmountToman { get; set; }
    /// <summary>Status from TenantManualPaymentReceipts.Status.</summary>
    public string? Status { get; set; }
    /// <summary>Reviewer telegram user id from TenantManualPaymentReceipts.ReviewerTelegramUserId.</summary>
    public long? ReviewerTelegramUserId { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ApprovedAtUtc { get; set; }
    /// <summary>Rejected at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? RejectedAtUtc { get; set; }
    /// <summary>Final confirmed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? FinalConfirmedAtUtc { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
}

/// <summary>Manual receipt block for one customer in one store only.</summary>
/// <remarks>Storage only: users.db/TenantCustomerBlocks to app.tenant_customer_blocks. Keep this row inside Persistence.</remarks>
internal sealed class TenantCustomerBlockRow
{
    /// <summary>Internal BotInstances identifier of the tenant storefront that owns this restriction.</summary>
    public required string TenantBotId { get; set; }
    /// <summary>Numeric Telegram user id restricted within this storefront.</summary>
    public long CustomerTelegramUserId { get; set; }
    /// <summary>Receipt id from TenantCustomerBlocks.ReceiptId.</summary>
    public int ReceiptId { get; set; }
    /// <summary>Global Telegram user id of the authorized storefront owner who decided the block.</summary>
    public long BlockedByTelegramUserId { get; set; }
    /// <summary>Blocked at as a UTC instant with exact .NET ticks.</summary>
    public DateTime BlockedAtUtc { get; set; }
}

/// <summary>Provisional delivery state keyed by operation, not by numeric ID. Pending mutations require read-only verification.</summary>
/// <remarks>Storage only: users.db/TenantCardProvisionalOperations to app.tenant_card_provisional_operations. Keep this row inside Persistence.</remarks>
internal sealed class TenantCardProvisionalOperationRow
{
    /// <summary>Stable business key retained across attempts and process restarts.</summary>
    public required string OperationKey { get; set; }
    /// <summary>Gets or sets the internal identity of this saga row.</summary>
    public int Id { get; set; }
    /// <summary>Gets or sets the internal database id of the tenant order this saga mutates.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Gets or sets the public tenant order id used to rebuild the operation key after a restart.</summary>
    public string? OrderId { get; set; }
    /// <summary>Kind from TenantCardProvisionalOperations.Kind.</summary>
    public required string Kind { get; set; }
    /// <summary>Step from TenantCardProvisionalOperations.Step.</summary>
    public required string Step { get; set; }
    /// <summary>Disabled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DisabledAtUtc { get; set; }
    /// <summary>Reset at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ResetAtUtc { get; set; }
    /// <summary>Re disabled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ReDisabledAtUtc { get; set; }
    /// <summary>Zeroed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ZeroedAtUtc { get; set; }
    /// <summary>Quota written at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? QuotaWrittenAtUtc { get; set; }
    /// <summary>Proven at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvenAtUtc { get; set; }
    /// <summary>Completed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CompletedAtUtc { get; set; }
    /// <summary>Evidence json preserved verbatim; keep out of diagnostics.</summary>
    public string? EvidenceJson { get; set; }
    /// <summary>Error code from TenantCardProvisionalOperations.ErrorCode.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Final expiry time ms from TenantCardProvisionalOperations.FinalExpiryTimeMs.</summary>
    public long? FinalExpiryTimeMs { get; set; }
    /// <summary>Final quota bytes from TenantCardProvisionalOperations.FinalQuotaBytes.</summary>
    public long? FinalQuotaBytes { get; set; }
    /// <summary>Finalization effective at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? FinalizationEffectiveAtUtc { get; set; }
    /// <summary>Closed mutation stage for audit, without request bodies or account credentials.</summary>
    public string? LastMutationStage { get; set; }
    /// <summary>Last proven step before escalation; null for historical rows whose progress must be inferred conservatively.</summary>
    public string? LastProvenStep { get; set; }
    /// <summary>True after a mutation intent commits and until its effect is durably proven; never authorizes replay in reviewed recovery.</summary>
    public bool MutationPending { get; set; }
    /// <summary>Logical reference to the administrator review that authorized recovery; null never grants historical automatic recovery.</summary>
    public long? ReviewedRecoveryId { get; set; }
}

/// <summary>One authorized review of a specific order, operation and snapshot. Retain original evidence.</summary>
/// <remarks>Storage only: users.db/TenantCardProvisionalReviews to app.tenant_card_provisional_reviews. Keep this row inside Persistence.</remarks>
internal sealed class TenantCardProvisionalReviewRow
{
    /// <summary>Local identity in tenant_card_provisional_reviews; preserve assigned values and the original sequence high-water mark.</summary>
    public long Id { get; set; }
    /// <summary>Internal tenant purchase order id, immutable.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Exact finalize saga key, never a revoke or renewal operation.</summary>
    public required string OperationKey { get; set; }
    /// <summary>Authorized global administrator's Telegram user id, not the tenant owner.</summary>
    public long ActorTelegramUserId { get; set; }
    /// <summary>Owned bot in which the review was prepared; confirmations cannot cross bots.</summary>
    public string? BotId { get; set; }
    /// <summary>Private Telegram chat that owns the confirmation.</summary>
    public long ChatId { get; set; }
    /// <summary>Binding hash preserved verbatim; keep out of diagnostics.</summary>
    public required string BindingHash { get; set; }
    /// <summary>Snapshot hash preserved verbatim; keep out of diagnostics.</summary>
    public required string SnapshotHash { get; set; }
    /// <summary>Exact catalog inbound ids approved by this review, as a sorted JSON array; not a request payload.</summary>
    public string? ExpectedInboundIdsJson { get; set; }
    /// <summary>Only claimed (proven pre-mutation) or proven (GET-only applied reconciliation) may be authorized.</summary>
    public string? ResumeStep { get; set; }
    /// <summary>Original closed manual-review reason retained even after recovery succeeds.</summary>
    public string? OriginalReason { get; set; }
    /// <summary>Sanitized boolean/numeric proof summary; no UUID, email, SubId, token or raw response.</summary>
    public string? EvidenceJson { get; set; }
    /// <summary>reviewed, authorized, fulfilled or refused; authorization is consumed once and never automatically reset.</summary>
    public string? Status { get; set; }
    /// <summary>Safe durable outcome/refusal code; never an exception message.</summary>
    public string? OutcomeCode { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Expires at as a UTC instant with exact .NET ticks.</summary>
    public DateTime ExpiresAtUtc { get; set; }
    /// <summary>Authorized at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? AuthorizedAtUtc { get; set; }
    /// <summary>Completed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CompletedAtUtc { get; set; }
}
