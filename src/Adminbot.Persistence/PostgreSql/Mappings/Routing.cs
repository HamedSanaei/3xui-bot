using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/TelegramUpdateInbox to app.telegram_update_inbox.</summary>
/// <remarks>Durable Telegram inbox. Sequence orders admitted work; update IDs deduplicate within a bot only.</remarks>
internal sealed class TelegramUpdateInboxEntryRowMapping : IEntityTypeConfiguration<TelegramUpdateInboxEntryRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_update_inbox.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramUpdateInboxEntryRow> row)
    {
        row.ToTable("telegram_update_inbox");
        row.HasKey(x => x.Sequence);
        row.Property(x => x.Sequence).HasColumnName("sequence").UseIdentityByDefaultColumn();
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.UpdateId).HasColumnName("update_id");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.UpdateType).HasColumnName("update_type");
        row.Property(x => x.Payload).HasColumnName("payload");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.AcceptedAtUtc).HasColumnName("accepted_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FailureCode).HasColumnName("failure_code");
        row.Property(x => x.ReviewReference).HasColumnName("review_reference");
        row.Property(x => x.ReviewedAtUtc).HasColumnName("reviewed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReviewedByTelegramUserId).HasColumnName("reviewed_by_telegram_user_id");
        row.HasIndex(x => new { x.BotId, x.TelegramUserId, x.Sequence }).HasDatabaseName("ix_inbox_bot_id_user_sequence");
        row.HasIndex(x => new { x.BotId, x.UpdateId }).HasDatabaseName("ux_inbox_bot_id_update_id").IsUnique();
        row.HasIndex(x => new { x.Status, x.Sequence }).HasDatabaseName("ix_inbox_status_sequence");
    }
}

/// <summary>Maps users.db/TelegramEndpointStates to app.telegram_endpoint_states.</summary>
/// <remarks>Endpoint control state for a specific bot identity. Revision fences concurrent updates.</remarks>
internal sealed class TelegramEndpointStateRowMapping : IEntityTypeConfiguration<TelegramEndpointStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_endpoint_states.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramEndpointStateRow> row)
    {
        row.ToTable("telegram_endpoint_states");
        row.HasKey(x => new { x.BotId, x.TelegramBotId });
        row.Property(x => x.BotId).HasColumnName("bot_id").ValueGeneratedNever();
        row.Property(x => x.TelegramBotId).HasColumnName("telegram_bot_id").ValueGeneratedNever();
        row.Property(x => x.DesiredEndpoint).HasColumnName("desired_endpoint").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.EffectiveEndpoint).HasColumnName("effective_endpoint").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.MigrationState).HasColumnName("migration_state").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.Generation).HasColumnName("generation").HasDefaultValueSql("1").ValueGeneratedNever();
        row.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.ControlRevision).HasColumnName("control_revision").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.AutoFailoverEnabled).HasColumnName("auto_failover_enabled").HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.LastSuccessfulHealthAtUtc).HasColumnName("last_successful_health_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastHealthCheckAtUtc).HasColumnName("last_health_check_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastFailureAtUtc).HasColumnName("last_failure_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastFailureCategory).HasColumnName("last_failure_category");
        row.Property(x => x.LastMigrationAtUtc).HasColumnName("last_migration_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CloudReuseEligibleAtUtc).HasColumnName("cloud_reuse_eligible_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ConsecutiveFailures).HasColumnName("consecutive_failures");
        row.Property(x => x.ConsecutiveSuccesses).HasColumnName("consecutive_successes");
        row.Property(x => x.OperationId).HasColumnName("operation_id");
        row.Property(x => x.ActorTelegramUserId).HasColumnName("actor_telegram_user_id");
        row.Property(x => x.Trigger).HasColumnName("trigger");
        row.Property(x => x.MigrationStartedAtUtc).HasColumnName("migration_started_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LogoutAttemptedAtUtc).HasColumnName("logout_attempted_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LogoutEndpoint).HasColumnName("logout_endpoint");
        row.Property(x => x.LogoutAcknowledgedAtUtc).HasColumnName("logout_acknowledged_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.RecoveryAttempts).HasColumnName("recovery_attempts");
        row.Property(x => x.OutageId).HasColumnName("outage_id");
        row.Property(x => x.LastOutageNotifiedAtUtc).HasColumnName("last_outage_notified_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.MigrationState, x.NextAttemptAtUtc }).HasDatabaseName("ix_es_migration_state_due");
    }
}

/// <summary>Maps users.db/TelegramEndpointHistory to app.telegram_endpoint_history.</summary>
/// <remarks>Historical endpoint transition for an internal route and numeric Telegram bot identity.</remarks>
internal sealed class TelegramEndpointHistoryRowMapping : IEntityTypeConfiguration<TelegramEndpointHistoryRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_endpoint_history.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramEndpointHistoryRow> row)
    {
        row.ToTable("telegram_endpoint_history");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.TelegramBotId).HasColumnName("telegram_bot_id");
        row.Property(x => x.OperationId).HasColumnName("operation_id");
        row.Property(x => x.ActorTelegramUserId).HasColumnName("actor_telegram_user_id");
        row.Property(x => x.FromDesiredEndpoint).HasColumnName("from_desired_endpoint");
        row.Property(x => x.ToDesiredEndpoint).HasColumnName("to_desired_endpoint");
        row.Property(x => x.FromEffectiveEndpoint).HasColumnName("from_effective_endpoint");
        row.Property(x => x.ToEffectiveEndpoint).HasColumnName("to_effective_endpoint");
        row.Property(x => x.MigrationState).HasColumnName("migration_state");
        row.Property(x => x.Reason).HasColumnName("reason");
        row.Property(x => x.Outcome).HasColumnName("outcome");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Revision).HasColumnName("revision");
        row.HasIndex(x => new { x.BotId, x.TelegramBotId, x.Id }).HasDatabaseName("ix_eh_bot_id_tg_bot_id");
    }
}

/// <summary>Maps users.db/TelegramEndpointAlerts to app.telegram_endpoint_alerts.</summary>
/// <remarks>Endpoint incident delivery claim. A send in progress is separate from migration success.</remarks>
internal sealed class TelegramEndpointAlertRowMapping : IEntityTypeConfiguration<TelegramEndpointAlertRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_endpoint_alerts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramEndpointAlertRow> row)
    {
        row.ToTable("telegram_endpoint_alerts");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.IncidentKey).HasColumnName("incident_key");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.TelegramBotId).HasColumnName("telegram_bot_id");
        row.Property(x => x.DestinationChatId).HasColumnName("destination_chat_id");
        row.Property(x => x.Category).HasColumnName("category");
        row.Property(x => x.MigrationState).HasColumnName("migration_state");
        row.Property(x => x.DesiredEndpoint).HasColumnName("desired_endpoint");
        row.Property(x => x.EffectiveEndpoint).HasColumnName("effective_endpoint");
        row.Property(x => x.Generation).HasColumnName("generation");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.ClaimId).HasColumnName("claim_id");
        row.Property(x => x.LeaseUntilUtc).HasColumnName("lease_until_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SendStartedAtUtc).HasColumnName("send_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SendDeadlineAtUtc).HasColumnName("send_deadline_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Attempts).HasColumnName("attempts");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ErrorCategory).HasColumnName("error_category");
        row.Property(x => x.DeliveredAtUtc).HasColumnName("delivered_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.IncidentKey).HasDatabaseName("ux_ea_incident_key").IsUnique();
        row.HasIndex(x => new { x.Status, x.LeaseUntilUtc }).HasDatabaseName("ix_ea_status_lease");
        row.HasIndex(x => new { x.Status, x.NextAttemptAtUtc, x.Id }).HasDatabaseName("ix_ea_status_due_id");
    }
}

/// <summary>Maps users.db/TelegramEndpointAlertReceipts to app.telegram_endpoint_alert_receipts.</summary>
/// <remarks>Durable incident deduplication key that can outlive the corresponding endpoint alert.</remarks>
internal sealed class TelegramEndpointAlertReceiptRowMapping : IEntityTypeConfiguration<TelegramEndpointAlertReceiptRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for telegram_endpoint_alert_receipts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TelegramEndpointAlertReceiptRow> row)
    {
        row.ToTable("telegram_endpoint_alert_receipts");
        row.HasKey(x => x.IncidentKey);
        row.Property(x => x.IncidentKey).HasColumnName("incident_key").ValueGeneratedNever();
    }
}
