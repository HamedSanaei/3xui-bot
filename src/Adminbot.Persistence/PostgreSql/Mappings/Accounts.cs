using Adminbot.Domain;
using Adminbot.Persistence.Background;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/XuiV3RenewalOperations to app.xui_renewal_operations.</summary>
/// <remarks>Renewal mutation and settlement evidence. An unresolved account key crosses bots; a tenant link is public text.</remarks>
internal sealed class XuiV3RenewalOperationMapping : IEntityTypeConfiguration<XuiV3RenewalOperation>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for xui_renewal_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<XuiV3RenewalOperation> row)
    {
        row.ToTable("xui_renewal_operations");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.OperationKey).HasColumnName("operation_key").IsRequired();
        row.Property(x => x.OperationId).HasColumnName("operation_id").IsRequired();
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired(false);
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id").IsRequired(false);
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_ref").IsRequired(false);
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.TargetEmail).HasColumnName("target_email").IsRequired(false);
        row.Property(x => x.TargetUuid).HasColumnName("target_uuid").IsRequired(false);
        row.Property(x => x.ServiceKey).HasColumnName("service_key").IsRequired(false);
        row.Property(x => x.AddedTrafficGb).HasColumnName("added_traffic_gb");
        row.Property(x => x.AddedTrafficBytes).HasColumnName("added_traffic_bytes");
        row.Property(x => x.AddedDurationDays).HasColumnName("added_duration_days");
        row.Property(x => x.PriceToman).HasColumnName("price_toman");
        row.Property(x => x.PaymentMethod).HasColumnName("payment_method").IsRequired(false);
        row.Property(x => x.ExpectedTotalBytesBefore).HasColumnName("expected_total_bytes_before");
        row.Property(x => x.ExpectedExpiryTimeBefore).HasColumnName("expected_expiry_time_before");
        row.Property(x => x.TargetTotalBytes).HasColumnName("target_total_bytes");
        row.Property(x => x.TargetExpiryTime).HasColumnName("target_expiry_time");
        row.Property(x => x.MutationPayloadJson).HasColumnName("mutation_payload_json").IsRequired(false);
        row.Property(x => x.ShouldResetTraffic).HasColumnName("should_reset_traffic");
        row.Property(x => x.IsUnlimited).HasColumnName("is_unlimited");
        row.Property(x => x.Status).HasColumnName("status").IsRequired();
        row.Property(x => x.SettlementStatus).HasColumnName("settlement_status").IsRequired();
        row.Property(x => x.SettlementStartedAtUtc).HasColumnName("settlement_started_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SuccessLogSentAtUtc).HasColumnName("success_log_sent_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ClaimToken).HasColumnName("claim_token").IsRequired(false);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastError).HasColumnName("last_error").IsRequired(false);
        row.Property(x => x.AccountLockKey).HasColumnName("account_lock_key").IsRequired(false);
        row.Property(x => x.ExpectedInboundIdsJson).HasColumnName("expected_inbound_ids_json").IsRequired(false);
        row.Property(x => x.LastReconcileAtUtc).HasColumnName("last_reconcile_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ManualReviewAtUtc).HasColumnName("manual_review_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.MutationStartedAtUtc).HasColumnName("mutation_started_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NextReconcileAtUtc).HasColumnName("next_reconcile_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NormalizedTargetEmail).HasColumnName("normalized_target_email").IsRequired(false);
        row.Property(x => x.NormalizedTargetUuid).HasColumnName("normalized_target_uuid").IsRequired(false);
        row.Property(x => x.ReconcileAttemptCount).HasColumnName("reconcile_attempt_count").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.RecoveryClaimToken).HasColumnName("recovery_claim_token").IsRequired(false);
        row.Property(x => x.RecoveryEligible).HasColumnName("recovery_eligible").HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.RecoveryLeaseUntilUtc).HasColumnName("recovery_lease_until_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FirstPreMutationObservedAtUtc).HasColumnName("first_pre_mutation_observed_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastComparisonOutcome).HasColumnName("last_comparison_outcome").IsRequired(false);
        row.Property(x => x.LastMismatchSummary).HasColumnName("last_mismatch_summary").IsRequired(false);
        row.Property(x => x.PreMutationObservationCount).HasColumnName("pre_mutation_observation_count")
            .HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.PreMutationSnapshotJson).HasColumnName("pre_mutation_snapshot_json").IsRequired(false);
        row.Property(x => x.InboxSequence).HasColumnName("inbox_sequence");
        row.Property(x => x.ManualReviewNotifiedAtUtc).HasColumnName("manual_review_notified_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ManualReviewResolution).HasColumnName("manual_review_resolution").IsRequired(false);
        row.Property(x => x.ManualReviewResolvedAtUtc).HasColumnName("manual_review_resolved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ManualReviewResolvedByTelegramUserId).HasColumnName("manual_review_resolved_by_telegram_user_id");
        row.HasIndex(x => x.AccountLockKey)
            .HasDatabaseName("ux_xr_account_lock_key").IsUnique()
            .HasFilter("account_lock_key IS NOT NULL");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_xr_bot_id");
        row.HasIndex(x => x.InboxSequence).HasDatabaseName("ix_xr_inbox_sequence");
        row.HasIndex(x => new { x.NormalizedTargetEmail, x.Status, x.SettlementStatus })
            .HasDatabaseName("ix_xr_target_email_status_settlement_status");
        row.HasIndex(x => new { x.NormalizedTargetUuid, x.Status, x.SettlementStatus })
            .HasDatabaseName("ix_xr_target_uuid_status_settlement_status");
        row.HasIndex(x => x.OperationKey).HasDatabaseName("ux_xr_operation_key").IsUnique();
        row.HasIndex(x => new { x.SettlementStatus, x.SettlementStartedAtUtc })
            .HasDatabaseName("ix_xr_settlement_status_settlement_started_at");
        row.HasIndex(x => new { x.Status, x.LeaseUntilUtc }).HasDatabaseName("ix_xr_status_lease");
        row.HasIndex(x => new { x.Status, x.ManualReviewNotifiedAtUtc }).HasDatabaseName("ix_xr_status_manual_review_notified_at");
        row.HasIndex(x => new { x.Status, x.NextReconcileAtUtc, x.RecoveryLeaseUntilUtc })
            .HasDatabaseName("ix_xr_status_next_reconcile_at_recovery_lease");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_xr_user");
        row.HasIndex(x => x.TenantBotOrderId)
            .HasDatabaseName("ux_xr_tenant_order_ref").IsUnique()
            .HasFilter("tenant_order_ref IS NOT NULL");
    }
}

/// <summary>Maps users.db/XuiV3LinkChangeOperations to app.xui_link_change_operations.</summary>
/// <remarks>Link change claim with panel-scoped client lock. Keep unresolved identities for review.</remarks>
internal sealed class XuiV3LinkChangeOperationRowMapping : IEntityTypeConfiguration<XuiV3LinkChangeOperationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for xui_link_change_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<XuiV3LinkChangeOperationRow> row)
    {
        row.ToTable("xui_link_change_operations");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.OperationKey).HasColumnName("operation_key");
        row.Property(x => x.PanelKey).HasColumnName("panel_key");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.BotType).HasColumnName("bot_type");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.MessageId).HasColumnName("message_id");
        row.Property(x => x.ClientId).HasColumnName("client_id");
        row.Property(x => x.Source).HasColumnName("source");
        row.Property(x => x.Page).HasColumnName("page");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.Stage).HasColumnName("stage");
        row.Property(x => x.OldEmail).HasColumnName("old_email");
        row.Property(x => x.OldUuid).HasColumnName("old_uuid");
        row.Property(x => x.OldSubId).HasColumnName("old_sub_id");
        row.Property(x => x.NewEmail).HasColumnName("new_email");
        row.Property(x => x.NewUuid).HasColumnName("new_uuid");
        row.Property(x => x.NewSubId).HasColumnName("new_sub_id");
        row.Property(x => x.SnapshotJson).HasColumnName("snapshot_json");
        row.Property(x => x.PayloadJson).HasColumnName("payload_json");
        row.Property(x => x.IdentityCommitted).HasColumnName("identity_committed");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.ConfirmationExpiresAtUtc).HasColumnName("confirmation_expires_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SiteSyncQueued).HasColumnName("site_sync_queued");
        row.Property(x => x.SuccessAuditLogged).HasColumnName("success_audit_logged");
        row.Property(x => x.SuccessNotificationSent).HasColumnName("success_notification_sent");
        row.Property(x => x.InboxSequence).HasColumnName("inbox_sequence");
        row.HasIndex(x => x.InboxSequence).HasDatabaseName("ix_xl_inbox_sequence");
        row.HasIndex(x => x.OperationKey).HasDatabaseName("ux_xl_operation_key").IsUnique();
        row.HasIndex(x => new { x.PanelKey, x.ClientId })
            .HasDatabaseName("ux_xl_panel_key_client_id").IsUnique()
            .HasFilter("status IN ('awaiting_confirmation','processing','recovery_pending','manual_review')");
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("ix_xl_status_due");
        row.HasIndex(x => new { x.TelegramUserId, x.CreatedAtUtc }).HasDatabaseName("ix_xl_user_created_at");
    }
}

/// <summary>Maps users.db/XuiV3VolumeReminderStates to app.xui_volume_reminder_states.</summary>
/// <remarks>Volume notification state per panel client. A new cycle rearms thresholds, not a Telegram retry.</remarks>
internal sealed class XuiV3VolumeReminderStateRowMapping : IEntityTypeConfiguration<XuiV3VolumeReminderStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for xui_volume_reminder_states.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<XuiV3VolumeReminderStateRow> row)
    {
        row.ToTable("xui_volume_reminder_states");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.PanelKey).HasColumnName("panel_key");
        row.Property(x => x.ClientId).HasColumnName("client_id");
        row.Property(x => x.ClientCreatedAt).HasColumnName("client_created_at");
        row.Property(x => x.Email).HasColumnName("email");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.CycleNumber).HasColumnName("cycle_number");
        row.Property(x => x.PanelUpdatedAt).HasColumnName("panel_updated_at");
        row.Property(x => x.TotalBytes).HasColumnName("total_bytes");
        row.Property(x => x.UsedBytes).HasColumnName("used_bytes");
        row.Property(x => x.LastRenewedAtUtc).HasColumnName("last_renewed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.HighestHandledThreshold).HasColumnName("highest_handled_threshold");
        row.Property(x => x.ClaimedThreshold).HasColumnName("claimed_threshold");
        row.Property(x => x.DeliveryStatus).HasColumnName("delivery_status");
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.TelegramMessageId).HasColumnName("telegram_message_id");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastObservedAtUtc).HasColumnName("last_observed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastDeliveredAtUtc).HasColumnName("last_delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastEligibilityCode).HasColumnName("last_eligibility_code");
        row.Property(x => x.LastEligibilityProbeAtUtc).HasColumnName("last_eligibility_probe_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastEligibilitySummary).HasColumnName("last_eligibility_summary");
        row.Property(x => x.NextEligibilityProbeAtUtc).HasColumnName("next_eligibility_probe_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.PanelKey, x.ClientId }).HasDatabaseName("ux_volume_panel_key_client_id").IsUnique();
        row.HasIndex(x => new { x.PanelKey, x.LastObservedAtUtc }).HasDatabaseName("ix_volume_panel_key_last_observed_at");
    }
}

/// <summary>Maps users.db/DailyReminderReceipts to app.daily_reminder_receipts.</summary>
/// <remarks>Tehran-day reminder barrier scoped by bot, owner and panel client.</remarks>
internal sealed class DailyReminderReceiptMapping : IEntityTypeConfiguration<DailyReminderReceipt>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for daily_reminder_receipts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<DailyReminderReceipt> row)
    {
        row.ToTable("daily_reminder_receipts");
        row.HasKey(x => new { x.IranDay, x.BotId, x.UserId, x.ClientId });
        row.Property(x => x.IranDay).HasColumnName("iran_day").ValueGeneratedNever();
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired().ValueGeneratedNever();
        row.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        row.Property(x => x.ClientId).HasColumnName("client_id").ValueGeneratedNever();
    }
}

/// <summary>Maps users.db/GozargahSiteSyncEvents to app.gozargah_site_sync_events.</summary>
/// <remarks>Site synchronization outbox evidence. Preserve both identities without resubmitting an external mutation.</remarks>
internal sealed class GozargahSiteSyncEventRowMapping : IEntityTypeConfiguration<GozargahSiteSyncEventRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for gozargah_site_sync_events.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<GozargahSiteSyncEventRow> row)
    {
        row.ToTable("gozargah_site_sync_events");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.BuyerTelegramUserId).HasColumnName("buyer_telegram_user_id");
        row.Property(x => x.Email).HasColumnName("email");
        row.Property(x => x.PreviousEmail).HasColumnName("previous_email");
        row.Property(x => x.Uuid).HasColumnName("uuid");
        row.Property(x => x.SubId).HasColumnName("sub_id");
        row.Property(x => x.SubLink).HasColumnName("sub_link");
        row.Property(x => x.Operation).HasColumnName("operation");
        row.Property(x => x.SiteOrderId).HasColumnName("site_order_id");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.RetryCount).HasColumnName("retry_count");
        row.Property(x => x.LastError).HasColumnName("last_error");
        row.Property(x => x.RequestJson).HasColumnName("request_json");
        row.Property(x => x.ResponseJson).HasColumnName("response_json");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SucceededAtUtc).HasColumnName("succeeded_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_site_sync_bot_id");
        row.HasIndex(x => x.BuyerTelegramUserId).HasDatabaseName("ix_site_sync_buyer_user");
        row.HasIndex(x => x.Email).HasDatabaseName("ix_site_sync_email");
        row.HasIndex(x => new { x.Operation, x.Email, x.PreviousEmail, x.Uuid, x.SubId })
            .HasDatabaseName("ix_site_sync_operation_email_previous_email_uuid_sub_id");
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_site_sync_owner_user");
        row.HasIndex(x => x.Status).HasDatabaseName("ix_site_sync_status");
        row.HasIndex(x => x.SubId).HasDatabaseName("ix_site_sync_sub_id");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_site_sync_user");
        row.HasIndex(x => x.TenantBotId).HasDatabaseName("ix_site_sync_tenant_bot_id");
        row.HasIndex(x => x.Uuid).HasDatabaseName("ix_site_sync_uuid");
    }
}
