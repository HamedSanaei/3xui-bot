using Adminbot.Domain;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps credentials.db/WalletOperations to app.wallet_operations.</summary>
/// <remarks>Immutable global wallet receipt. Reconciliation progress is not a new debit or credit.</remarks>
internal sealed class WalletOperationMapping : IEntityTypeConfiguration<WalletOperation>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for wallet_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<WalletOperation> row)
    {
        row.ToTable("wallet_operations");
        row.HasKey(x => x.OperationKey);
        row.Property(x => x.OperationKey).HasColumnName("operation_key").IsRequired().ValueGeneratedNever();
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.BeforeBalance).HasColumnName("before_balance");
        row.Property(x => x.AfterBalance).HasColumnName("after_balance");
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired(false);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReconciledAtUtc).HasColumnName("reconciled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ApprovalKind).HasColumnName("approval_kind").IsRequired(false);
        row.Property(x => x.ApprovedByTelegramUserId).HasColumnName("approved_by_telegram_user_id");
        row.Property(x => x.InboxSequence).HasColumnName("inbox_sequence");
        row.HasIndex(x => x.InboxSequence).HasDatabaseName("ix_wo_inbox_sequence");
        row.HasIndex(x => new { x.ReconciledAtUtc, x.CreatedAtUtc }).HasDatabaseName("ix_wo_reconciled_at_created_at");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_wo_user");
    }
}

/// <summary>Maps users.db/WalletLedgerEntries to app.wallet_ledger_entries.</summary>
/// <remarks>Wallet ledger projection. Idempotency keys identify effects; never add these amounts to receipt totals.</remarks>
internal sealed class WalletLedgerEntryRowMapping : IEntityTypeConfiguration<WalletLedgerEntryRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for wallet_ledger_entries.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<WalletLedgerEntryRow> row)
    {
        row.ToTable("wallet_ledger_entries");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotType).HasColumnName("bot_type");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.CounterpartyTelegramUserId).HasColumnName("counterparty_telegram_user_id");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Description).HasColumnName("description");
        row.Property(x => x.Direction).HasColumnName("direction");
        row.Property(x => x.OrderId).HasColumnName("order_id");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.Provider).HasColumnName("provider");
        row.Property(x => x.Reason).HasColumnName("reason");
        row.Property(x => x.ReferenceId).HasColumnName("reference_id");
        row.Property(x => x.ReferenceType).HasColumnName("reference_type");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_ledger_bot_id");
        row.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_ledger_created_at");
        row.HasIndex(x => x.IdempotencyKey)
            .HasDatabaseName("ux_ledger_idempotency_key").IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");
        row.HasIndex(x => x.OrderId).HasDatabaseName("ix_ledger_order_id");
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_ledger_owner_user");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_ledger_user");
    }
}

/// <summary>Maps users.db/SiteWalletDebitOperation to app.site_wallet_debit_operations.</summary>
/// <remarks>Site wallet debit evidence keyed by the original request. An uncertain result cannot authorize local fallback.</remarks>
internal sealed class SiteWalletDebitOperationRowMapping : IEntityTypeConfiguration<SiteWalletDebitOperationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for site_wallet_debit_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<SiteWalletDebitOperationRow> row)
    {
        row.ToTable("site_wallet_debit_operations");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.BeforeBalance).HasColumnName("before_balance");
        row.Property(x => x.AfterBalance).HasColumnName("after_balance");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.OwnerTelegramUserId, x.Status }).HasDatabaseName("ix_site_debit_owner_user_status");
    }
}

/// <summary>Maps users.db/TenantDebtTransfer to app.tenant_debt_transfers.</summary>
/// <remarks>Owner debt transfer. Pending uniqueness does not remove completed transfer history.</remarks>
internal sealed class TenantDebtTransferRowMapping : IEntityTypeConfiguration<TenantDebtTransferRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_debt_transfers.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantDebtTransferRow> row)
    {
        row.ToTable("tenant_debt_transfers");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.Status).HasColumnName("status");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ux_debt_owner_user").IsUnique().HasFilter("status = 'pending'");
    }
}

/// <summary>Maps users.db/WalletChargeBonuses to app.wallet_charge_bonuses.</summary>
/// <remarks>Bonus per provider and local payment, retaining the frozen rate and completion evidence.</remarks>
internal sealed class WalletChargeBonusMapping : IEntityTypeConfiguration<WalletChargeBonus>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for wallet_charge_bonuses.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<WalletChargeBonus> row)
    {
        row.ToTable("wallet_charge_bonuses");
        row.HasKey(x => new { x.Provider, x.PaymentId });
        row.Property(x => x.Provider).HasColumnName("provider").IsRequired().ValueGeneratedNever();
        row.Property(x => x.PaymentId).HasColumnName("payment_id").ValueGeneratedNever();
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired(false);
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.Name).HasColumnName("name").IsRequired(false);
        row.Property(x => x.Percent).HasColumnName("percent");
        row.Property(x => x.PrincipalToman).HasColumnName("principal_toman");
        row.Property(x => x.BonusToman).HasColumnName("bonus_toman");
        row.Property(x => x.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalConfirmed).HasColumnName("provisional_confirmed");
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.CompletedAtUtc, x.NextAttemptAtUtc }).HasDatabaseName("ix_bonus_completed_at_due");
    }
}

/// <summary>Maps users.db/WalletChargeCampaigns to app.wallet_charge_campaigns.</summary>
/// <remarks>Global campaign setting, not retroactive authority to change a historical bonus.</remarks>
internal sealed class WalletChargeCampaignMapping : IEntityTypeConfiguration<WalletChargeCampaign>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for wallet_charge_campaigns.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<WalletChargeCampaign> row)
    {
        row.ToTable("wallet_charge_campaigns");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.Name).HasColumnName("name").IsRequired(false);
        row.Property(x => x.Percent).HasColumnName("percent");
        row.Property(x => x.Enabled).HasColumnName("enabled");
    }
}

/// <summary>Maps users.db/ReferralPaymentEvents to app.referral_payment_events.</summary>
/// <remarks>Referral eligibility event. One first eligible payment per referred account, independent of rewards.</remarks>
internal sealed class ReferralPaymentEventMapping : IEntityTypeConfiguration<ReferralPaymentEvent>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for referral_payment_events.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ReferralPaymentEvent> row)
    {
        row.ToTable("referral_payment_events");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.ReferralRelationshipId).HasColumnName("referral_relationship_id");
        row.Property(x => x.SourcePaymentKey).HasColumnName("source_payment_key").IsRequired();
        row.Property(x => x.Provider).HasColumnName("provider").IsRequired();
        row.Property(x => x.PaymentType).HasColumnName("payment_type").IsRequired();
        row.Property(x => x.ProviderPaymentId).HasColumnName("provider_payment_id").IsRequired();
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired();
        row.Property(x => x.ReferredTelegramUserId).HasColumnName("referred_telegram_user_id");
        row.Property(x => x.ReferrerTelegramUserId).HasColumnName("referrer_telegram_user_id");
        row.Property(x => x.SourceAmountToman).HasColumnName("source_amount_toman");
        row.Property(x => x.IsFirstEligiblePayment).HasColumnName("is_first_eligible_payment");
        row.Property(x => x.Status).HasColumnName("status").IsRequired();
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.LastError).HasColumnName("last_error").IsRequired(false);
        row.Property(x => x.SourceSettledAtUtc).HasColumnName("source_settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.ReferralRelationshipId).HasDatabaseName("ix_rpe_referral_relationship_id");
        row.HasIndex(x => new { x.ReferredTelegramUserId, x.IsFirstEligiblePayment })
            .HasDatabaseName("ux_rpe_referred_user_is_first_eligible_payment").IsUnique()
            .HasFilter("is_first_eligible_payment IS TRUE");
        row.HasIndex(x => x.SourcePaymentKey).HasDatabaseName("ux_rpe_source_payment_key").IsUnique();
        row.HasIndex(x => new { x.Status, x.UpdatedAtUtc }).HasDatabaseName("ix_rpe_status_updated_at");
    }
}

/// <summary>Maps users.db/ReferralRelationships to app.referral_relationships.</summary>
/// <remarks>Global relationship between different Telegram accounts; no self-referral.</remarks>
internal sealed class ReferralRelationshipMapping : IEntityTypeConfiguration<ReferralRelationship>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for referral_relationships.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ReferralRelationship> row)
    {
        row.ToTable("referral_relationships", table => table.HasCheckConstraint("ck_referral_relationships", "referrer_telegram_user_id <> referred_telegram_user_id"));
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.ReferrerTelegramUserId).HasColumnName("referrer_telegram_user_id");
        row.Property(x => x.ReferredTelegramUserId).HasColumnName("referred_telegram_user_id");
        row.Property(x => x.AttributionBotId).HasColumnName("attribution_bot_id").IsRequired();
        row.Property(x => x.ReferralCode).HasColumnName("referral_code").IsRequired();
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.AttributionBotId).HasDatabaseName("ix_rr_attribution_bot_id");
        row.HasIndex(x => x.ReferredTelegramUserId).HasDatabaseName("ux_rr_referred_user").IsUnique();
        row.HasIndex(x => x.ReferrerTelegramUserId).HasDatabaseName("ix_rr_referrer_user");
    }
}

/// <summary>Maps users.db/ReferralRewards to app.referral_rewards.</summary>
/// <remarks>Reward per source, beneficiary and kind. The wallet mutation key prevents duplicate credits.</remarks>
internal sealed class ReferralRewardMapping : IEntityTypeConfiguration<ReferralReward>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for referral_rewards.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ReferralReward> row)
    {
        row.ToTable("referral_rewards");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.ReferralPaymentEventId).HasColumnName("referral_payment_event_id");
        row.Property(x => x.ReferralRelationshipId).HasColumnName("referral_relationship_id");
        row.Property(x => x.SourcePaymentKey).HasColumnName("source_payment_key").IsRequired();
        row.Property(x => x.BeneficiaryTelegramUserId).HasColumnName("beneficiary_telegram_user_id");
        row.Property(x => x.ReferrerTelegramUserId).HasColumnName("referrer_telegram_user_id");
        row.Property(x => x.ReferredTelegramUserId).HasColumnName("referred_telegram_user_id");
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired();
        row.Property(x => x.RewardKind).HasColumnName("reward_kind").IsRequired();
        row.Property(x => x.RewardAmountToman).HasColumnName("reward_amount_toman");
        row.Property(x => x.SourceAmountToman).HasColumnName("source_amount_toman");
        row.Property(x => x.RewardPercentSnapshot).HasColumnName("reward_percent_snapshot");
        row.Property(x => x.MinimumRewardTomanSnapshot).HasColumnName("minimum_reward_toman_snapshot");
        row.Property(x => x.MaximumRewardTomanSnapshot).HasColumnName("maximum_reward_toman_snapshot");
        row.Property(x => x.Status).HasColumnName("status").IsRequired();
        row.Property(x => x.WalletMutationKey).HasColumnName("wallet_mutation_key").IsRequired();
        row.Property(x => x.WalletLedgerEntryId).HasColumnName("wallet_ledger_entry_id");
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.AttemptCount).HasColumnName("attempt_count");
        row.Property(x => x.LastError).HasColumnName("last_error").IsRequired(false);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AppliedAtUtc).HasColumnName("applied_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NotifiedAtUtc).HasColumnName("notified_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.BeneficiaryTelegramUserId, x.Status }).HasDatabaseName("ix_rw_beneficiary_user_status");
        row.HasIndex(x => x.ReferralPaymentEventId).HasDatabaseName("ix_rw_referral_payment_event_id");
        row.HasIndex(x => x.ReferralRelationshipId).HasDatabaseName("ix_rw_referral_relationship_id");
        row.HasIndex(x => new { x.SourcePaymentKey, x.BeneficiaryTelegramUserId, x.RewardKind })
            .HasDatabaseName("ux_rw_source_payment_key_beneficiary_user_reward_kind").IsUnique();
        row.HasIndex(x => x.WalletMutationKey).HasDatabaseName("ux_rw_wallet_mutation_key").IsUnique();
    }
}
