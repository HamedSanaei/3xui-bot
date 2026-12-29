using Adminbot.Domain.Background;
using Adminbot.Persistence.Background;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/BroadcastJobs to app.broadcast_jobs.</summary>
/// <remarks>Broadcast cursor. Revision fences stale workers and the send claim survives a crash.</remarks>
internal sealed class BroadcastJobMapping : IEntityTypeConfiguration<BroadcastJob>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for broadcast_jobs.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<BroadcastJob> row)
    {
        row.ToTable("broadcast_jobs");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").IsRequired().ValueGeneratedNever();
        row.Property(x => x.OriginMessageId).HasColumnName("origin_message_id");
        row.Property(x => x.StatusIdentity).HasColumnName("status_identity");
        row.Property(x => x.SenderIdentity).HasColumnName("sender_identity");
        row.Property(x => x.Text).HasColumnName("text").IsRequired(false);
        row.Property(x => x.SourceChat).HasColumnName("source_chat").IsRequired(false);
        row.Property(x => x.SourceMessageId).HasColumnName("source_message_id");
        row.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        row.Property(x => x.SendStartedAtUtc).HasColumnName("send_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NotBeforeUtc).HasColumnName("not_before_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PositionRetries).HasColumnName("position_retries");
        row.Property(x => x.Uncertain).HasColumnName("uncertain");
        row.Property(x => x.SummaryUncertain).HasColumnName("summary_uncertain");
        row.Property(x => x.AdminChatId).HasColumnName("admin_chat_id");
        row.Property(x => x.StatusMessageId).HasColumnName("status_message_id");
        row.Property(x => x.RequestedByTelegramUserId).HasColumnName("requested_by_telegram_user_id");
        row.Property(x => x.Total).HasColumnName("total");
        row.Property(x => x.Processed).HasColumnName("processed");
        row.Property(x => x.Sent).HasColumnName("sent");
        row.Property(x => x.Blocked).HasColumnName("blocked");
        row.Property(x => x.Failed).HasColumnName("failed");
        row.Property(x => x.RetryAttempts).HasColumnName("retry_attempts");
        row.Property(x => x.MarkdownFallbackSent).HasColumnName("markdown_fallback_sent");
        row.Property(x => x.IsForward).HasColumnName("is_forward");
        row.Property(x => x.StatusBotId).HasColumnName("status_bot_id").IsRequired();
        row.Property(x => x.SenderBotId).HasColumnName("sender_bot_id").IsRequired();
        row.Property(x => x.LastErrorCode).HasColumnName("last_error_code");
        row.Property(x => x.LastError).HasColumnName("last_error").IsRequired(false);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.CompletedAtUtc, x.NotBeforeUtc }).HasDatabaseName("ix_bj_completed_at_not_before");
        row.HasIndex(x => new { x.SenderIdentity, x.CompletedAtUtc, x.CreatedAtUtc })
            .HasDatabaseName("ix_bj_sender_identity_completed_at_created_at");
        row.HasIndex(x => new { x.StatusIdentity, x.AdminChatId, x.OriginMessageId })
            .HasDatabaseName("ux_bj_status_identity_admin_chat_id_origin_message_id").IsUnique();
    }
}

/// <summary>Maps users.db/BroadcastPages to app.broadcast_pages.</summary>
/// <remarks>Immutable ordered private recipients within one broadcast. Only these disposable pages cascade.</remarks>
internal sealed class BroadcastPageMapping : IEntityTypeConfiguration<BroadcastPage>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for broadcast_pages.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<BroadcastPage> row)
    {
        row.ToTable("broadcast_pages");
        row.HasKey(x => new { x.JobId, x.Page });
        row.HasOne<BroadcastJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        row.Property(x => x.JobId).HasColumnName("job_id").HasColumnType("text").UseCollation("C").IsRequired().ValueGeneratedNever();
        row.Property(x => x.Page).HasColumnName("page").ValueGeneratedNever();
        row.Property(x => x.Addresses).HasColumnName("addresses")
            .HasConversion(StorageConversions.Addresses, StorageConversions.AddressComparer)
            .HasColumnType("text").UseCollation("C").IsRequired();
    }
}

/// <summary>Maps users.db/PaymentSettlementNotifications to app.payment_settlement_notifications.</summary>
/// <remarks>Wallet notification claim per provider receipt. Delivery retries never settle an invoice.</remarks>
internal sealed class PaymentSettlementNotificationRowMapping : IEntityTypeConfiguration<PaymentSettlementNotificationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for payment_settlement_notifications.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<PaymentSettlementNotificationRow> row)
    {
        row.ToTable("payment_settlement_notifications");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.NotificationKey).HasColumnName("notification_key");
        row.Property(x => x.Provider).HasColumnName("provider");
        row.Property(x => x.ProviderPaymentId).HasColumnName("provider_payment_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.MessageText).HasColumnName("message_text");
        row.Property(x => x.Status).HasColumnName("status").HasDefaultValueSql("'pending'").ValueGeneratedNever();
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ClaimToken).HasColumnName("claim_token");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.DeliveredAtUtc).HasColumnName("delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_psn_bot_id");
        row.HasIndex(x => x.NotificationKey).HasDatabaseName("ux_psn_notification_key").IsUnique();
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc, x.LeaseUntilUtc }).HasDatabaseName("ix_psn_status_due_lease");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_psn_user");
    }
}

/// <summary>Maps users.db/TenantManualReceiptNotifications to app.tenant_manual_receipt_notifications.</summary>
/// <remarks>Single notification claim per manual receipt, independent of approval.</remarks>
internal sealed class TenantManualReceiptNotificationRowMapping : IEntityTypeConfiguration<TenantManualReceiptNotificationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_manual_receipt_notifications.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantManualReceiptNotificationRow> row)
    {
        row.ToTable("tenant_manual_receipt_notifications");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.ReceiptId).HasColumnName("receipt_id");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ClaimToken).HasColumnName("claim_token");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.DeliveredAtUtc).HasColumnName("delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.LeaseUntilUtc).HasDatabaseName("ix_mrn_lease");
        row.HasIndex(x => x.ReceiptId).HasDatabaseName("ux_mrn_receipt_id").IsUnique();
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("ix_mrn_status_due");
    }
}

/// <summary>Maps users.db/TenantOrderNotifications to app.tenant_order_notifications.</summary>
/// <remarks>Delivery attempt keyed by tenant order and notification kind. Never an accounting receipt.</remarks>
internal sealed class TenantOrderNotificationRowMapping : IEntityTypeConfiguration<TenantOrderNotificationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_order_notifications.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantOrderNotificationRow> row)
    {
        row.ToTable("tenant_order_notifications");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.Kind).HasColumnName("kind");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ClaimToken).HasColumnName("claim_token");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.DeliveredAtUtc).HasColumnName("delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SendStartedAtUtc).HasColumnName("send_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.LeaseUntilUtc).HasDatabaseName("ix_ton_lease");
        row.HasIndex(x => new { x.Status, x.DeliveredAtUtc }).HasDatabaseName("ix_ton_status_delivered_at");
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("ix_ton_status_due");
        row.HasIndex(x => new { x.TenantBotOrderId, x.Kind }).HasDatabaseName("ux_ton_tenant_order_id_kind").IsUnique();
    }
}

/// <summary>Maps users.db/TenantStorefrontFundingAlertStates to app.tenant_storefront_funding_alert_states.</summary>
/// <remarks>Current funding episode per store, not an owner wallet or financial authority.</remarks>
internal sealed class TenantStorefrontFundingAlertStateRowMapping : IEntityTypeConfiguration<TenantStorefrontFundingAlertStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_storefront_funding_alert_states.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantStorefrontFundingAlertStateRow> row)
    {
        row.ToTable("tenant_storefront_funding_alert_states");
        row.HasKey(x => x.TenantBotId);
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id").ValueGeneratedNever();
        row.Property(x => x.IsUnderfunded).HasColumnName("is_underfunded");
        row.Property(x => x.EpisodeNumber).HasColumnName("episode_number");
        row.Property(x => x.UnderfundedSinceUtc).HasColumnName("underfunded_since_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UnderfundedEpisodeNotifiedAtUtc).HasColumnName("underfunded_episode_notified_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastCustomerAttemptAlertAtUtc).HasColumnName("last_customer_attempt_alert_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastObservedBotBalanceToman).HasColumnName("last_observed_bot_balance_toman");
        row.Property(x => x.LastObservedSiteWalletToman).HasColumnName("last_observed_site_wallet_toman");
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
    }
}

/// <summary>Maps users.db/TenantStorefrontFundingAlerts to app.tenant_storefront_funding_alerts.</summary>
/// <remarks>Historical funding alert with frozen store balances and an independent delivery claim.</remarks>
internal sealed class TenantStorefrontFundingAlertRowMapping : IEntityTypeConfiguration<TenantStorefrontFundingAlertRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_storefront_funding_alerts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantStorefrontFundingAlertRow> row)
    {
        row.ToTable("tenant_storefront_funding_alerts");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.BusinessKey).HasColumnName("business_key");
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.TenantBotUsername).HasColumnName("tenant_bot_username");
        row.Property(x => x.Kind).HasColumnName("kind");
        row.Property(x => x.BotBalanceToman).HasColumnName("bot_balance_toman");
        row.Property(x => x.SiteWalletToman).HasColumnName("site_wallet_toman");
        row.Property(x => x.MinimumSiteWalletToman).HasColumnName("minimum_site_wallet_toman");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ClaimToken).HasColumnName("claim_token");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.DeliveredAtUtc).HasColumnName("delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.EpisodeNumber).HasColumnName("episode_number").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.SendStartedAtUtc).HasColumnName("send_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.BusinessKey).HasDatabaseName("ux_fa_business_key").IsUnique();
        row.HasIndex(x => x.LeaseUntilUtc).HasDatabaseName("ix_fa_lease");
        row.HasIndex(x => new { x.Status, x.DeliveredAtUtc }).HasDatabaseName("ix_fa_status_delivered_at");
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("ix_fa_status_due");
        row.HasIndex(x => new { x.TenantBotId, x.CreatedAtUtc }).HasDatabaseName("ix_fa_tenant_bot_id_created_at");
    }
}

/// <summary>Maps users.db/UsageReportDispatches to app.usage_report_dispatches.</summary>
/// <remarks>Weekly usage report delivery barrier. The opaque report key survives worker restarts.</remarks>
internal sealed class UsageReportDispatchRowMapping : IEntityTypeConfiguration<UsageReportDispatchRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for usage_report_dispatches.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<UsageReportDispatchRow> row)
    {
        row.ToTable("usage_report_dispatches");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.ReportKey).HasColumnName("report_key");
        row.Property(x => x.PeriodStartUtc).HasColumnName("period_start_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PeriodEndUtc).HasColumnName("period_end_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SentAtUtc).HasColumnName("sent_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.PeriodEndUtc).HasDatabaseName("ix_report_period_end");
        row.HasIndex(x => x.ReportKey).HasDatabaseName("ux_report_report_key").IsUnique();
        row.HasIndex(x => new { x.Status, x.LeaseUntilUtc }).HasDatabaseName("ix_report_status_lease");
    }
}

/// <summary>Maps telegram-log-outbox.db/TelegramLogOutbox to app.telegram_log_outbox.</summary>
/// <remarks>Operational Telegram log queue. A delivery lease has no payment or wallet authority.</remarks>
internal sealed class TelegramLogOutboxRowMapping : IEntityTypeConfiguration<TelegramLogOutboxRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_log_outbox.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramLogOutboxRow> row)
    {
        row.ToTable("telegram_log_outbox");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Priority).HasColumnName("priority");
        row.Property(x => x.DeliveryKind).HasColumnName("delivery_kind");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.LoggerChannelId).HasColumnName("logger_channel_id");
        row.Property(x => x.BackupChannelId).HasColumnName("backup_channel_id");
        row.Property(x => x.Message).HasColumnName("message");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastAttemptAtUtc).HasColumnName("last_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc, x.Priority, x.Id }).HasDatabaseName("ix_log_status_due_priority_id");
    }
}

/// <summary>Maps telegram-log-outbox.db/DatabaseBackupState to app.database_backup_state.</summary>
/// <remarks>Singleton backup watermark retained even when acknowledged log rows are pruned.</remarks>
internal sealed class DatabaseBackupStateRowMapping : IEntityTypeConfiguration<DatabaseBackupStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for database_backup_state.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<DatabaseBackupStateRow> row)
    {
        row.ToTable("database_backup_state", table => table.HasCheckConstraint("ck_database_backup_state", "id = 1"));
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.Requested).HasColumnName("requested");
        row.Property(x => x.Covered).HasColumnName("covered");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.ChannelId).HasColumnName("channel_id");
    }
}
