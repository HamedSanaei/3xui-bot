namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Wallet notification claim per provider receipt. Delivery retries never settle an invoice.</summary>
/// <remarks>Storage only: users.db/PaymentSettlementNotifications to app.payment_settlement_notifications. Keep this row inside Persistence.</remarks>
internal sealed class PaymentSettlementNotificationRow
{
    /// <summary>Local identity in payment_settlement_notifications; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Globally unique idempotency key formed from origin, provider and local payment-row id, or a tenant refund order id.</summary>
    public required string NotificationKey { get; set; }
    /// <summary>Non-secret provider label such as nowpayments, hooshpay, tetraminator, or uniquepay.</summary>
    public required string Provider { get; set; }
    /// <summary>Local payment row identifier interpreted only with the provider discriminator.</summary>
    public int ProviderPaymentId { get; set; }
    /// <summary>Internal runtime bot id whose Telegram token must deliver the notification. Empty values resolve to the default owned bot for legacy payment rows. Owner reports retain the tenant origin here but deliver via Sales Assistant.</summary>
    public string? BotId { get; set; }
    /// <summary>Numeric Telegram user id whose global platform wallet received the credit.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Numeric Telegram chat id that receives the settlement message.</summary>
    public long ChatId { get; set; }
    /// <summary>Credited wallet amount in Iranian toman, stored as a major currency unit.</summary>
    public long AmountToman { get; set; }
    /// <summary>Message text preserved verbatim; keep out of diagnostics.</summary>
    public required string MessageText { get; set; }
    /// <summary>Status from PaymentSettlementNotifications.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Total number of claimed Telegram delivery attempts, including the current processing attempt.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Opaque lease identity. Never log or carry into another claim.</summary>
    public string? ClaimToken { get; set; }
    /// <summary>Telegram message id returned after successful delivery; null until Telegram acknowledges a message.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Sanitized failure category/message containing no bot token, provider secret, or response body.</summary>
    public string? LastError { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
    /// <summary>Immutable wallet origin family; existing rows default to owned for backward compatibility.</summary>
    public required string WalletOriginBotType { get; set; }
    /// <summary>Exact numeric BotFather identity for tenant-origin delivery; null means historical identity was not recorded.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
}

/// <summary>Single notification claim per manual receipt, independent of approval.</summary>
/// <remarks>Storage only: users.db/TenantManualReceiptNotifications to app.tenant_manual_receipt_notifications. Keep this row inside Persistence.</remarks>
internal sealed class TenantManualReceiptNotificationRow
{
    /// <summary>Local identity in tenant_manual_receipt_notifications; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Receipt id from TenantManualReceiptNotifications.ReceiptId.</summary>
    public int ReceiptId { get; set; }
    /// <summary>Status from TenantManualReceiptNotifications.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Attempt count from TenantManualReceiptNotifications.AttemptCount.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Opaque lease identity. Never log or carry into another claim.</summary>
    public string? ClaimToken { get; set; }
    /// <summary>Telegram message id from TenantManualReceiptNotifications.TelegramMessageId.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Last error from TenantManualReceiptNotifications.LastError.</summary>
    public string? LastError { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
}

/// <summary>Delivery attempt keyed by tenant order and notification kind. Never an accounting receipt.</summary>
/// <remarks>Storage only: users.db/TenantOrderNotifications to app.tenant_order_notifications. Keep this row inside Persistence.</remarks>
internal sealed class TenantOrderNotificationRow
{
    /// <summary>Local identity in tenant_order_notifications; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int TenantBotOrderId { get; set; }
    /// <summary>Kind from TenantOrderNotifications.Kind.</summary>
    public required string Kind { get; set; }
    /// <summary>Status from TenantOrderNotifications.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Attempt count from TenantOrderNotifications.AttemptCount.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Opaque lease identity. Never log or carry into another claim.</summary>
    public string? ClaimToken { get; set; }
    /// <summary>Telegram message id from TenantOrderNotifications.TelegramMessageId.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Last error from TenantOrderNotifications.LastError.</summary>
    public string? LastError { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
    /// <summary>Send started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SendStartedAtUtc { get; set; }
}

/// <summary>Current funding episode per store, not an owner wallet or financial authority.</summary>
/// <remarks>Storage only: users.db/TenantStorefrontFundingAlertStates to app.tenant_storefront_funding_alert_states. Keep this row inside Persistence.</remarks>
internal sealed class TenantStorefrontFundingAlertStateRow
{
    /// <summary>Internal store key. Check the customer and the owner in this scope before use.</summary>
    public required string TenantBotId { get; set; }
    /// <summary>Is underfunded from TenantStorefrontFundingAlertStates.IsUnderfunded.</summary>
    public bool IsUnderfunded { get; set; }
    /// <summary>Episode number from TenantStorefrontFundingAlertStates.EpisodeNumber.</summary>
    public int EpisodeNumber { get; set; }
    /// <summary>Underfunded since as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UnderfundedSinceUtc { get; set; }
    /// <summary>Underfunded episode notified at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UnderfundedEpisodeNotifiedAtUtc { get; set; }
    /// <summary>Last customer attempt alert at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastCustomerAttemptAlertAtUtc { get; set; }
    /// <summary>Last observed bot balance in whole Iranian toman; preserve the recorded sign.</summary>
    public long LastObservedBotBalanceToman { get; set; }
    /// <summary>Last observed site wallet in whole Iranian toman; preserve the recorded sign.</summary>
    public long? LastObservedSiteWalletToman { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Historical funding alert with frozen store balances and an independent delivery claim.</summary>
/// <remarks>Storage only: users.db/TenantStorefrontFundingAlerts to app.tenant_storefront_funding_alerts. Keep this row inside Persistence.</remarks>
internal sealed class TenantStorefrontFundingAlertRow
{
    /// <summary>Local identity in tenant_storefront_funding_alerts; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Business key from TenantStorefrontFundingAlerts.BusinessKey.</summary>
    public required string BusinessKey { get; set; }
    /// <summary>Internal store key. Check the customer and the owner in this scope before use.</summary>
    public required string TenantBotId { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long OwnerTelegramUserId { get; set; }
    /// <summary>Tenant bot username from TenantStorefrontFundingAlerts.TenantBotUsername.</summary>
    public string? TenantBotUsername { get; set; }
    /// <summary>Kind from TenantStorefrontFundingAlerts.Kind.</summary>
    public required string Kind { get; set; }
    /// <summary>Bot balance in whole Iranian toman; preserve the recorded sign.</summary>
    public long BotBalanceToman { get; set; }
    /// <summary>Site wallet in whole Iranian toman; preserve the recorded sign.</summary>
    public long? SiteWalletToman { get; set; }
    /// <summary>Minimum site wallet in whole Iranian toman; preserve the recorded sign.</summary>
    public long MinimumSiteWalletToman { get; set; }
    /// <summary>Status from TenantStorefrontFundingAlerts.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Attempt count from TenantStorefrontFundingAlerts.AttemptCount.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Opaque lease identity. Never log or carry into another claim.</summary>
    public string? ClaimToken { get; set; }
    /// <summary>Telegram message id from TenantStorefrontFundingAlerts.TelegramMessageId.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Last error from TenantStorefrontFundingAlerts.LastError.</summary>
    public string? LastError { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
    /// <summary>Episode number from TenantStorefrontFundingAlerts.EpisodeNumber.</summary>
    public int EpisodeNumber { get; set; }
    /// <summary>Send started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SendStartedAtUtc { get; set; }
}

/// <summary>Weekly usage report delivery barrier. The opaque report key survives worker restarts.</summary>
/// <remarks>Storage only: users.db/UsageReportDispatches to app.usage_report_dispatches. Keep this row inside Persistence.</remarks>
internal sealed class UsageReportDispatchRow
{
    /// <summary>Local identity in usage_report_dispatches; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Report key from UsageReportDispatches.ReportKey.</summary>
    public required string ReportKey { get; set; }
    /// <summary>Period start as a UTC instant with exact .NET ticks.</summary>
    public DateTime PeriodStartUtc { get; set; }
    /// <summary>Period end as a UTC instant with exact .NET ticks.</summary>
    public DateTime PeriodEndUtc { get; set; }
    /// <summary>Status from UsageReportDispatches.Status.</summary>
    public required string Status { get; set; }
    /// <summary>Number of global processing claims or tenant durable send-start transitions.</summary>
    public int AttemptCount { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Last sanitized generation or Telegram delivery error; never contains bot tokens or API secrets.</summary>
    public string? LastError { get; set; }
    /// <summary>Positive Telegram message id returned for the global channel or exact tenant owner.</summary>
    public int? TelegramMessageId { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Sent at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SentAtUtc { get; set; }
}

/// <summary>Operational Telegram log queue. A delivery lease has no payment or wallet authority.</summary>
/// <remarks>Storage only: telegram-log-outbox.db/TelegramLogOutbox to app.telegram_log_outbox. Keep this row inside Persistence.</remarks>
internal sealed class TelegramLogOutboxRow
{
    /// <summary>Local identity in telegram_log_outbox; preserve assigned values and the original sequence high-water mark.</summary>
    public long Id { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Priority from TelegramLogOutbox.Priority.</summary>
    public int Priority { get; set; }
    /// <summary>Delivery kind from TelegramLogOutbox.DeliveryKind.</summary>
    public int DeliveryKind { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public required string BotId { get; set; }
    /// <summary>Logger channel id from TelegramLogOutbox.LoggerChannelId.</summary>
    public required string LoggerChannelId { get; set; }
    /// <summary>Backup channel id from TelegramLogOutbox.BackupChannelId.</summary>
    public required string BackupChannelId { get; set; }
    /// <summary>Message preserved verbatim; keep out of diagnostics.</summary>
    public required string Message { get; set; }
    /// <summary>Attempt count from TelegramLogOutbox.AttemptCount.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime NextAttemptAtUtc { get; set; }
    /// <summary>Last error from TelegramLogOutbox.LastError.</summary>
    public string? LastError { get; set; }
    /// <summary>Status from TelegramLogOutbox.Status.</summary>
    public int Status { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Last attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastAttemptAtUtc { get; set; }
}

/// <summary>Singleton backup watermark retained even when acknowledged log rows are pruned.</summary>
/// <remarks>Storage only: telegram-log-outbox.db/DatabaseBackupState to app.database_backup_state. Keep this row inside Persistence.</remarks>
internal sealed class DatabaseBackupStateRow
{
    /// <summary>Singleton key; the only valid value is one.</summary>
    public long Id { get; set; }
    /// <summary>Requested from DatabaseBackupState.Requested.</summary>
    public long Requested { get; set; }
    /// <summary>Covered from DatabaseBackupState.Covered.</summary>
    public long Covered { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public required string BotId { get; set; }
    /// <summary>Channel id from DatabaseBackupState.ChannelId.</summary>
    public required string ChannelId { get; set; }
}
