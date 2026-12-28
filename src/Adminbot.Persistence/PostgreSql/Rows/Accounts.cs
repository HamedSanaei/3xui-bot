namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Link change claim with panel-scoped client lock. Keep unresolved identities for review.</summary>
/// <remarks>Storage only: users.db/XuiV3LinkChangeOperations to app.xui_link_change_operations. Keep this row inside Persistence.</remarks>
internal sealed class XuiV3LinkChangeOperationRow
{
    /// <summary>Local identity in xui_link_change_operations; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Public random operation key carried by Telegram callbacks; it contains no panel secret.</summary>
    public required string OperationKey { get; set; }
    /// <summary>SHA-256 fingerprint of the normalized panel base URL and root path.</summary>
    public required string PanelKey { get; set; }
    /// <summary>Internal owned or tenant bot id that created the operation.</summary>
    public required string BotId { get; set; }
    /// <summary>Telegram bot username retained for progress and audit attribution.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Owned or tenant runtime type retained for isolation and recovery.</summary>
    public string? BotType { get; set; }
    /// <summary>Numeric Telegram user id that owns the selected account and operation callbacks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Telegram chat id containing the editable progress message.</summary>
    public long ChatId { get; set; }
    /// <summary>Telegram message id edited as the operation progresses.</summary>
    public int MessageId { get; set; }
    /// <summary>Stable numeric XUI client id; changing link identity must never change this value.</summary>
    public int ClientId { get; set; }
    /// <summary>Source from XuiV3LinkChangeOperations.Source.</summary>
    public string? Source { get; set; }
    /// <summary>Zero-based account-list or search-results page restored after completion.</summary>
    public int Page { get; set; }
    /// <summary>Status from XuiV3LinkChangeOperations.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Stable stage key used by progress UI, diagnostics, and recovery.</summary>
    public string? Stage { get; set; }
    /// <summary>Old email preserved verbatim; keep out of diagnostics.</summary>
    public string? OldEmail { get; set; }
    /// <summary>Old uuid preserved verbatim; keep out of diagnostics.</summary>
    public string? OldUuid { get; set; }
    /// <summary>Original subscription id captured before confirmation.</summary>
    public string? OldSubId { get; set; }
    /// <summary>New email preserved verbatim; keep out of diagnostics.</summary>
    public string? NewEmail { get; set; }
    /// <summary>New uuid preserved verbatim; keep out of diagnostics.</summary>
    public string? NewUuid { get; set; }
    /// <summary>Single replacement subscription id generated for this operation.</summary>
    public string? NewSubId { get; set; }
    /// <summary>Immutable live pre-change snapshot serialized as JSON before the first mutation.</summary>
    public string? SnapshotJson { get; set; }
    /// <summary>Complete update payload serialized as JSON before the first mutation.</summary>
    public string? PayloadJson { get; set; }
    /// <summary>Whether read-back proved that the panel committed the saved replacement identity.</summary>
    public bool IdentityCommitted { get; set; }
    /// <summary>Number of processing attempts, including foreground confirmation and background recovery.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Non-secret latest diagnostic error. Raw panel URLs, tokens, and request bodies are forbidden.</summary>
    public string? LastError { get; set; }
    /// <summary>Confirmation expires at as a UTC instant with exact .NET ticks.</summary>
    public DateTime ConfirmationExpiresAtUtc { get; set; }
    /// <summary>Confirmed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ConfirmedAtUtc { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Completed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CompletedAtUtc { get; set; }
    /// <summary>Whether the Gozargah rename outbox action was queued after final verification.</summary>
    public bool SiteSyncQueued { get; set; }
    /// <summary>Whether the normal success audit and private payment-style log were emitted.</summary>
    public bool SuccessAuditLogged { get; set; }
    /// <summary>Whether the final success message was sent or edited for the customer.</summary>
    public bool SuccessNotificationSent { get; set; }
    /// <summary>Optional provenance in the prunable update inbox, not an idempotency key.</summary>
    public long? InboxSequence { get; set; }
}

/// <summary>Volume notification state per panel client. A new cycle rearms thresholds, not a Telegram retry.</summary>
/// <remarks>Storage only: users.db/XuiV3VolumeReminderStates to app.xui_volume_reminder_states. Keep this row inside Persistence.</remarks>
internal sealed class XuiV3VolumeReminderStateRow
{
    /// <summary>Local identity in xui_volume_reminder_states; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>SHA-256 identity of the panel base URL and root path; it contains no credentials.</summary>
    public required string PanelKey { get; set; }
    /// <summary>Numeric client id assigned by the XUI v3 panel.</summary>
    public int ClientId { get; set; }
    /// <summary>Panel creation timestamp in Unix milliseconds, used to detect a recreated client id.</summary>
    public long ClientCreatedAt { get; set; }
    /// <summary>Email preserved verbatim; keep out of diagnostics.</summary>
    public required string Email { get; set; }
    /// <summary>Owned or tenant runtime bot id that created and must send notifications for this account.</summary>
    public required string BotId { get; set; }
    /// <summary>Numeric Telegram id of the account owner.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Local monotonically increasing volume cycle number for this physical panel client.</summary>
    public long CycleNumber { get; set; }
    /// <summary>Panel updated at from XuiV3VolumeReminderStates.PanelUpdatedAt.</summary>
    public long PanelUpdatedAt { get; set; }
    /// <summary>Most recently observed finite traffic quota in bytes.</summary>
    public long TotalBytes { get; set; }
    /// <summary>Most recently observed upload plus download consumption in bytes.</summary>
    public long UsedBytes { get; set; }
    /// <summary>Last renewed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastRenewedAtUtc { get; set; }
    /// <summary>Highest threshold durably handled in the current cycle; lower skipped thresholds are implicitly handled.</summary>
    public int HighestHandledThreshold { get; set; }
    /// <summary>Threshold currently claimed for Telegram delivery, or null when no send is in progress.</summary>
    public int? ClaimedThreshold { get; set; }
    /// <summary>Delivery status from XuiV3VolumeReminderStates.DeliveryStatus.</summary>
    public required string DeliveryStatus { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Number of Telegram send claims attempted during the current cycle.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Telegram message id returned by the latest successful threshold notification.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Sanitized latest delivery or persistence error retained for operational diagnosis.</summary>
    public string? LastError { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Last observed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime LastObservedAtUtc { get; set; }
    /// <summary>Last delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastDeliveredAtUtc { get; set; }
    /// <summary>Stable code for the latest volume/recipient eligibility decision; it never contains account identifiers.</summary>
    public string? LastEligibilityCode { get; set; }
    /// <summary>Last eligibility probe at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastEligibilityProbeAtUtc { get; set; }
    /// <summary>Sanitized categorical expiry and enablement evidence for the latest eligibility decision.</summary>
    public string? LastEligibilitySummary { get; set; }
    /// <summary>Next eligibility probe at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextEligibilityProbeAtUtc { get; set; }
}

/// <summary>Site synchronization outbox evidence. Preserve both identities without resubmitting an external mutation.</summary>
/// <remarks>Storage only: users.db/GozargahSiteSyncEvents to app.gozargah_site_sync_events. Keep this row inside Persistence.</remarks>
internal sealed class GozargahSiteSyncEventRow
{
    /// <summary>Local identity in gozargah_site_sync_events; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Bot id that initiated the operation. Owned bots use their configured id; tenant sales use the tenant bot id.</summary>
    public string? BotId { get; set; }
    /// <summary>Tenant storefront id when the operation belongs to a tenant sale; otherwise null for owned bots.</summary>
    public string? TenantBotId { get; set; }
    /// <summary>Telegram user id of the website account that should own the order on Gozargah. For tenant sales this is the tenant owner, not the storefront customer.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Tenant owner Telegram user id when a tenant operation is being synced; null for owned-bot customer operations.</summary>
    public long? OwnerTelegramUserId { get; set; }
    /// <summary>Buyer telegram user id from GozargahSiteSyncEvents.BuyerTelegramUserId.</summary>
    public long? BuyerTelegramUserId { get; set; }
    /// <summary>Email preserved verbatim; keep out of diagnostics.</summary>
    public string? Email { get; set; }
    /// <summary>Previous email preserved verbatim; keep out of diagnostics.</summary>
    public string? PreviousEmail { get; set; }
    /// <summary>Uuid preserved verbatim; keep out of diagnostics.</summary>
    public string? Uuid { get; set; }
    /// <summary>XUI v3 subscription id after creation or rename.</summary>
    public string? SubId { get; set; }
    /// <summary>Sub link preserved verbatim; keep out of diagnostics.</summary>
    public string? SubLink { get; set; }
    /// <summary>Operation from GozargahSiteSyncEvents.Operation.</summary>
    public string? Operation { get; set; }
    /// <summary>Last known website order id returned by the API when create or update succeeds.</summary>
    public string? SiteOrderId { get; set; }
    /// <summary>Status from GozargahSiteSyncEvents.Status.</summary>
    public string? Status { get; set; }
    /// <summary>Number of send attempts already performed against the website API.</summary>
    public int RetryCount { get; set; }
    /// <summary>Last API or validation error. Secrets are never stored here.</summary>
    public string? LastError { get; set; }
    /// <summary>JSON request payload sent to the website API. Stored for audit and retry.</summary>
    public string? RequestJson { get; set; }
    /// <summary>Raw JSON response returned by the website API for the last attempt.</summary>
    public string? ResponseJson { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Succeeded at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SucceededAtUtc { get; set; }
}
