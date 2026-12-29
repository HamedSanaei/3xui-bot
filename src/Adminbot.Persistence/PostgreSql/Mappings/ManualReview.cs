using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/TenantManualPaymentReceipts to app.tenant_manual_payment_receipts.</summary>
/// <remarks>Individual card payment evidence. Only the order-selected attempt can authorize delivery.</remarks>
internal sealed class TenantManualPaymentReceiptRowMapping : IEntityTypeConfiguration<TenantManualPaymentReceiptRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_manual_payment_receipts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantManualPaymentReceiptRow> row)
    {
        row.ToTable("tenant_manual_payment_receipts");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.OrderId).HasColumnName("order_ref");
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.TenantBotUsername).HasColumnName("tenant_bot_username");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.CustomerTelegramUserId).HasColumnName("customer_telegram_user_id");
        row.Property(x => x.CustomerChatId).HasColumnName("customer_chat_id");
        row.Property(x => x.PhotoFileId).HasColumnName("photo_file_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.ReviewerTelegramUserId).HasColumnName("reviewer_telegram_user_id");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.RejectedAtUtc).HasColumnName("rejected_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FinalConfirmedAtUtc).HasColumnName("final_confirmed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.HasIndex(x => x.CustomerTelegramUserId).HasDatabaseName("ix_receipt_customer_user");
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_receipt_owner_user");
        row.HasIndex(x => x.Status).HasDatabaseName("ix_receipt_status");
        row.HasIndex(x => x.TenantBotId).HasDatabaseName("ix_receipt_tenant_bot_id");
        row.HasIndex(x => new { x.TenantBotId, x.CustomerTelegramUserId, x.Status })
            .HasDatabaseName("ix_receipt_tenant_bot_id_customer_user_status");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_receipt_tenant_order_id");
    }
}

/// <summary>Maps users.db/TenantCustomerBlocks to app.tenant_customer_blocks.</summary>
/// <remarks>Manual receipt block for one customer in one store only.</remarks>
internal sealed class TenantCustomerBlockRowMapping : IEntityTypeConfiguration<TenantCustomerBlockRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_customer_blocks.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantCustomerBlockRow> row)
    {
        row.ToTable("tenant_customer_blocks");
        row.HasKey(x => new { x.TenantBotId, x.CustomerTelegramUserId });
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id").ValueGeneratedNever();
        row.Property(x => x.CustomerTelegramUserId).HasColumnName("customer_telegram_user_id").ValueGeneratedNever();
        row.Property(x => x.ReceiptId).HasColumnName("receipt_id");
        row.Property(x => x.BlockedByTelegramUserId).HasColumnName("blocked_by_telegram_user_id");
        row.Property(x => x.BlockedAtUtc).HasColumnName("blocked_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
    }
}

/// <summary>Maps users.db/TenantCardProvisionalOperations to app.tenant_card_provisional_operations.</summary>
/// <remarks>Provisional delivery state keyed by operation, not by numeric ID. Pending mutations require read-only verification.</remarks>
internal sealed class TenantCardProvisionalOperationRowMapping : IEntityTypeConfiguration<TenantCardProvisionalOperationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_card_provisional_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantCardProvisionalOperationRow> row)
    {
        row.ToTable("tenant_card_provisional_operations");
        row.HasKey(x => x.OperationKey);
        row.Property(x => x.OperationKey).HasColumnName("operation_key").ValueGeneratedNever();
        row.Property(x => x.Id).HasColumnName("id");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.OrderId).HasColumnName("order_ref");
        row.Property(x => x.Kind).HasColumnName("kind");
        row.Property(x => x.Step).HasColumnName("step");
        row.Property(x => x.DisabledAtUtc).HasColumnName("disabled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ResetAtUtc).HasColumnName("reset_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReDisabledAtUtc).HasColumnName("re_disabled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ZeroedAtUtc).HasColumnName("zeroed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.QuotaWrittenAtUtc).HasColumnName("quota_written_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvenAtUtc).HasColumnName("proven_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.EvidenceJson).HasColumnName("evidence_json");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FinalExpiryTimeMs).HasColumnName("final_expiry_time_ms");
        row.Property(x => x.FinalQuotaBytes).HasColumnName("final_quota_bytes");
        row.Property(x => x.FinalizationEffectiveAtUtc).HasColumnName("finalization_effective_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastMutationStage).HasColumnName("last_mutation_stage");
        row.Property(x => x.LastProvenStep).HasColumnName("last_proven_step");
        row.Property(x => x.MutationPending).HasColumnName("mutation_pending").HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.ReviewedRecoveryId).HasColumnName("reviewed_recovery_id");
        row.HasIndex(x => new { x.Step, x.UpdatedAtUtc }).HasDatabaseName("ix_tpo_step_updated_at");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_tpo_tenant_order_id");
    }
}

/// <summary>Maps users.db/TenantCardProvisionalReviews to app.tenant_card_provisional_reviews.</summary>
/// <remarks>One authorized review of a specific order, operation and snapshot. Retain original evidence.</remarks>
internal sealed class TenantCardProvisionalReviewRowMapping : IEntityTypeConfiguration<TenantCardProvisionalReviewRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_card_provisional_reviews.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantCardProvisionalReviewRow> row)
    {
        row.ToTable("tenant_card_provisional_reviews");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.OperationKey).HasColumnName("operation_key");
        row.Property(x => x.ActorTelegramUserId).HasColumnName("actor_telegram_user_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.BindingHash).HasColumnName("binding_hash");
        row.Property(x => x.SnapshotHash).HasColumnName("snapshot_hash");
        row.Property(x => x.ExpectedInboundIdsJson).HasColumnName("expected_inbound_ids_json");
        row.Property(x => x.ResumeStep).HasColumnName("resume_step");
        row.Property(x => x.OriginalReason).HasColumnName("original_reason");
        row.Property(x => x.EvidenceJson).HasColumnName("evidence_json");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.OutcomeCode).HasColumnName("outcome_code");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AuthorizedAtUtc).HasColumnName("authorized_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.Status, x.ExpiresAtUtc }).HasDatabaseName("ix_tpr_status_expires_at");
        row.HasIndex(x => new { x.TenantBotOrderId, x.CreatedAtUtc }).HasDatabaseName("ix_tpr_tenant_order_id_created_at");
    }
}
