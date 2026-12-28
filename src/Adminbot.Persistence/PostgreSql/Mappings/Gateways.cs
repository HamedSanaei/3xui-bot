using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/AtlasPayPaymentInfos to app.atlas_pay_payments.</summary>
/// <remarks>AtlasPay attempt. Keep merchant and provider references distinct; creation and settlement have independent claims.</remarks>
internal sealed class AtlasPayPaymentInfoRowMapping : IEntityTypeConfiguration<AtlasPayPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for atlas_pay_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<AtlasPayPaymentInfoRow> row)
    {
        row.ToTable("atlas_pay_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.MerchantOrderRef).HasColumnName("merchant_order_ref");
        row.Property(x => x.ProviderOrderId).HasColumnName("provider_order_id");
        row.Property(x => x.TrackingCode).HasColumnName("tracking_code");
        row.Property(x => x.CustomerStartLink).HasColumnName("customer_start_link");
        row.Property(x => x.CardNumberMasked).HasColumnName("card_number_masked");
        row.Property(x => x.BaseAmountToman).HasColumnName("base_amount_toman");
        row.Property(x => x.TotalAmountToman).HasColumnName("total_amount_toman");
        row.Property(x => x.ActualReceivedAmountToman).HasColumnName("actual_received_amount_toman");
        row.Property(x => x.ProviderStatus).HasColumnName("provider_status");
        row.Property(x => x.RequiresManualDelivery).HasColumnName("requires_manual_delivery");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.PaymentPurpose).HasColumnName("payment_purpose");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.TenantOwnerTelegramUserId).HasColumnName("tenant_owner_telegram_user_id");
        row.Property(x => x.CreationState).HasColumnName("creation_state").HasDefaultValueSql("'ambiguous'").ValueGeneratedNever();
        row.Property(x => x.CreationAttemptCount).HasColumnName("creation_attempt_count");
        row.Property(x => x.CreationAttemptedAtUtc).HasColumnName("creation_attempted_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreationResolvedAtUtc).HasColumnName("creation_resolved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreationErrorCode).HasColumnName("creation_error_code");
        row.Property(x => x.LastInquiryAtUtc).HasColumnName("last_inquiry_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NextInquiryAtUtc).HasColumnName("next_inquiry_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.InquiryAttemptCount).HasColumnName("inquiry_attempt_count");
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.SettlementState).HasColumnName("settlement_state").HasDefaultValueSql("'pending'").ValueGeneratedNever();
        row.Property(x => x.SettlementAttemptId).HasColumnName("settlement_attempt_id");
        row.Property(x => x.SettlementStartedAtUtc).HasColumnName("settlement_started_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.LastErrorLoggedAtUtc).HasColumnName("last_error_logged_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SuccessLoggedAtUtc).HasColumnName("success_logged_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaymentDeadlineAtUtc).HasColumnName("payment_deadline_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReconciliationExhaustedAtUtc).HasColumnName("reconciliation_exhausted_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReconciliationState).HasColumnName("reconciliation_state")
            .HasDefaultValueSql("'active'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.Property(x => x.IsProvisionallyApproved).HasColumnName("is_provisionally_approved")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.ProviderConfirmedAfterProvisionalAtUtc).HasColumnName("provider_confirmed_after_provisional_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedAtUtc).HasColumnName("provisional_approved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedByTelegramUserId).HasColumnName("provisional_approved_by_telegram_user_id");
        row.Property(x => x.WebhookEvent).HasColumnName("webhook_event");
        row.Property(x => x.WebhookProcessedAtUtc).HasColumnName("webhook_processed_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.WebhookProviderTimestampUtc).HasColumnName("webhook_provider_timestamp_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.WebhookReceivedAtUtc).HasColumnName("webhook_received_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_atlas_bot_id");
        row.HasIndex(x => x.MerchantOrderRef).HasDatabaseName("ux_atlas_merchant_order_ref").IsUnique();
        row.HasIndex(x => x.ProviderOrderId)
            .HasDatabaseName("ux_atlas_provider_order_id").IsUnique()
            .HasFilter("provider_order_id IS NOT NULL");
        row.HasIndex(x => x.ProviderStatus).HasDatabaseName("ix_atlas_provider_status");
        row.HasIndex(x => new { x.ReconciliationState, x.ReconciliationExhaustedAtUtc })
            .HasDatabaseName("ix_atlas_reconciliation_state_reconciliation_exhausted_at");
        row.HasIndex(x => new { x.SettlementState, x.NextInquiryAtUtc }).HasDatabaseName("ix_atlas_settlement_state_next_inquiry_at");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_atlas_user");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_atlas_tenant_order_id");
        row.HasIndex(x => x.TrackingCode).HasDatabaseName("ix_atlas_tracking_code");
        row.HasIndex(x => new { x.WebhookReceivedAtUtc, x.WebhookProcessedAtUtc })
            .HasDatabaseName("ix_atlas_webhook_received_at_webhook_processed_at");
    }
}

/// <summary>Maps users.db/HooshPayPaymentInfos to app.hoosh_pay_payments.</summary>
/// <remarks>HooshPay invoice attempt. Gross payable, fee and merchant credit are independent amounts.</remarks>
internal sealed class HooshPayPaymentInfoRowMapping : IEntityTypeConfiguration<HooshPayPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for hoosh_pay_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<HooshPayPaymentInfoRow> row)
    {
        row.ToTable("hoosh_pay_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.OrderId).HasColumnName("order_id");
        row.Property(x => x.InvoiceUid).HasColumnName("invoice_uid");
        row.Property(x => x.PaymentUrl).HasColumnName("payment_url");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.PayableAmountToman).HasColumnName("payable_amount_toman");
        row.Property(x => x.MerchantCreditToman).HasColumnName("merchant_credit_toman");
        row.Property(x => x.FeeAmountToman).HasColumnName("fee_amount_toman");
        row.Property(x => x.FeePercent).HasColumnName("fee_percent");
        row.Property(x => x.FeeMode).HasColumnName("fee_mode");
        row.Property(x => x.PaymentStatus).HasColumnName("payment_status");
        row.Property(x => x.TrackingCode).HasColumnName("tracking_code");
        row.Property(x => x.RawRequestJson).HasColumnName("raw_request_json");
        row.Property(x => x.RawResponseJson).HasColumnName("raw_response_json");
        row.Property(x => x.RawIpnJson).HasColumnName("raw_ipn_json");
        row.Property(x => x.IpnCallbackUrl).HasColumnName("ipn_callback_url");
        row.Property(x => x.ReturnUrl).HasColumnName("return_url");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.PaymentPurpose).HasColumnName("payment_purpose").HasDefaultValueSql("'wallet_charge'").ValueGeneratedNever();
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.TenantOwnerTelegramUserId).HasColumnName("tenant_owner_telegram_user_id");
        row.Property(x => x.IsProvisionallyApproved).HasColumnName("is_provisionally_approved")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.ProviderConfirmedAfterProvisionalAtUtc).HasColumnName("provider_confirmed_after_provisional_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedAtUtc).HasColumnName("provisional_approved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedByTelegramUserId).HasColumnName("provisional_approved_by_telegram_user_id");
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_hoosh_bot_id");
        row.HasIndex(x => x.ChatId).HasDatabaseName("ix_hoosh_chat_id");
        row.HasIndex(x => x.InvoiceUid).HasDatabaseName("ix_hoosh_invoice_uid");
        row.HasIndex(x => x.OrderId).HasDatabaseName("ux_hoosh_order_id").IsUnique();
        row.HasIndex(x => x.PaymentPurpose).HasDatabaseName("ix_hoosh_payment_purpose");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_hoosh_user");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_hoosh_tenant_order_id");
        row.HasIndex(x => x.TenantOwnerTelegramUserId).HasDatabaseName("ix_hoosh_tenant_owner_user");
    }
}

/// <summary>Maps users.db/SwapinoPaymentInfos to app.swapino_payments.</summary>
/// <remarks>NOWPayments attempt. Retain parent chain, provider currencies, partial transfer evidence and original precision.</remarks>
internal sealed class SwapinoPaymentInfoRowMapping : IEntityTypeConfiguration<SwapinoPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for swapino_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<SwapinoPaymentInfoRow> row)
    {
        row.ToTable("swapino_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.OrderId).HasColumnName("order_id");
        row.Property(x => x.ParentOrderId).HasColumnName("parent_order_id");
        row.Property(x => x.RootOrderId).HasColumnName("root_order_id");
        row.Property(x => x.AttemptNo).HasColumnName("attempt_no");
        row.Property(x => x.Result).HasColumnName("result");
        row.Property(x => x.RawRequestJson).HasColumnName("raw_request_json");
        row.Property(x => x.RawResponseJson).HasColumnName("raw_response_json");
        row.Property(x => x.RawIpnJson).HasColumnName("raw_ipn_json");
        row.Property(x => x.IpnCallbackUrl).HasColumnName("ipn_callback_url");
        row.Property(x => x.SuccessUrl).HasColumnName("success_url");
        row.Property(x => x.CancelUrl).HasColumnName("cancel_url");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.BaseCurrency).HasColumnName("base_currency");
        row.Property(x => x.BaseAmount).HasColumnName("base_amount");
        row.Property(x => x.PayCurrency).HasColumnName("pay_currency");
        row.Property(x => x.InvoiceId).HasColumnName("invoice_id");
        row.Property(x => x.InvoiceUrl).HasColumnName("invoice_url");
        row.Property(x => x.PaymentId).HasColumnName("payment_id");
        row.Property(x => x.ParentPaymentId).HasColumnName("parent_payment_id");
        row.Property(x => x.PaymentStatus).HasColumnName("payment_status");
        row.Property(x => x.PayAddress).HasColumnName("pay_address");
        row.Property(x => x.PayinHash).HasColumnName("payin_hash");
        row.Property(x => x.PayoutHash).HasColumnName("payout_hash");
        row.Property(x => x.OutcomeCurrency).HasColumnName("outcome_currency");
        row.Property(x => x.OutcomeAmount).HasColumnName("outcome_amount");
        row.Property(x => x.ActuallyPaid).HasColumnName("actually_paid");
        row.Property(x => x.ActuallyPaidAtFiat).HasColumnName("actually_paid_at_fiat");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.PaymentPurpose).HasColumnName("payment_purpose").HasDefaultValueSql("'wallet_charge'").ValueGeneratedNever();
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.TenantOwnerTelegramUserId).HasColumnName("tenant_owner_telegram_user_id");
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_crypto_bot_id");
        row.HasIndex(x => x.ChatId).HasDatabaseName("ix_crypto_chat_id");
        row.HasIndex(x => x.OrderId).HasDatabaseName("ux_crypto_order_id").IsUnique();
        row.HasIndex(x => x.ParentOrderId).HasDatabaseName("ix_crypto_parent_order_id");
        row.HasIndex(x => x.PaymentId).HasDatabaseName("ix_crypto_payment_id");
        row.HasIndex(x => x.PaymentPurpose).HasDatabaseName("ix_crypto_payment_purpose");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_crypto_user");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_crypto_tenant_order_id");
    }
}

/// <summary>Maps users.db/TetraminatorPaymentInfos to app.tetraminator_payments.</summary>
/// <remarks>Tetraminator invoice. Both payment links reference the same provider attempt.</remarks>
internal sealed class TetraminatorPaymentInfoRowMapping : IEntityTypeConfiguration<TetraminatorPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tetraminator_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TetraminatorPaymentInfoRow> row)
    {
        row.ToTable("tetraminator_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.OrderId).HasColumnName("order_id");
        row.Property(x => x.PayId).HasColumnName("pay_id");
        row.Property(x => x.PaymentLink).HasColumnName("payment_link");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.PaymentStatus).HasColumnName("payment_status");
        row.Property(x => x.CallbackUrl).HasColumnName("callback_url");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.PaymentPurpose).HasColumnName("payment_purpose");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.TenantOwnerTelegramUserId).HasColumnName("tenant_owner_telegram_user_id");
        row.Property(x => x.RawRequestJson).HasColumnName("raw_request_json");
        row.Property(x => x.RawResponseJson).HasColumnName("raw_response_json");
        row.Property(x => x.CallbackReceived).HasColumnName("callback_received");
        row.Property(x => x.CallbackReceivedAtUtc).HasColumnName("callback_received_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.LastInquiryAtUtc).HasColumnName("last_inquiry_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.InquiryAttemptCount).HasColumnName("inquiry_attempt_count");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.IsProvisionallyApproved).HasColumnName("is_provisionally_approved");
        row.Property(x => x.ProvisionalApprovedAtUtc).HasColumnName("provisional_approved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedByTelegramUserId).HasColumnName("provisional_approved_by_telegram_user_id");
        row.Property(x => x.ProviderConfirmedAfterProvisionalAtUtc).HasColumnName("provider_confirmed_after_provisional_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.Property(x => x.GatewayLink).HasColumnName("gateway_link");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_tetra_bot_id");
        row.HasIndex(x => x.OrderId).HasDatabaseName("ux_tetra_order_id").IsUnique();
        row.HasIndex(x => x.PayId).HasDatabaseName("ux_tetra_pay_id").IsUnique().HasFilter("pay_id IS NOT NULL");
        row.HasIndex(x => x.PaymentPurpose).HasDatabaseName("ix_tetra_payment_purpose");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_tetra_user");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_tetra_tenant_order_id");
        row.HasIndex(x => x.TenantOwnerTelegramUserId).HasDatabaseName("ix_tetra_tenant_owner_user");
    }
}

/// <summary>Maps users.db/UniquePayPaymentInfos to app.unique_pay_payments.</summary>
/// <remarks>UniquePay invoice attempt. Ambiguous creation permits inquiry by hash only, not another create request.</remarks>
internal sealed class UniquePayPaymentInfoRowMapping : IEntityTypeConfiguration<UniquePayPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for unique_pay_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<UniquePayPaymentInfoRow> row)
    {
        row.ToTable("unique_pay_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.HashId).HasColumnName("hash_id");
        row.Property(x => x.RefId).HasColumnName("ref_id");
        row.Property(x => x.PaymentLink).HasColumnName("payment_link");
        row.Property(x => x.BaseAmountToman).HasColumnName("base_amount_toman");
        row.Property(x => x.ProviderAmountToman).HasColumnName("provider_amount_toman");
        row.Property(x => x.ProviderFeeToman).HasColumnName("provider_fee_toman");
        row.Property(x => x.FeePercent).HasColumnName("fee_percent");
        row.Property(x => x.FeePayer).HasColumnName("fee_payer");
        row.Property(x => x.Currency).HasColumnName("currency");
        row.Property(x => x.PaymentStatus).HasColumnName("payment_status");
        row.Property(x => x.IsProviderVerified).HasColumnName("is_provider_verified");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.Property(x => x.PaymentPurpose).HasColumnName("payment_purpose");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.TenantOwnerTelegramUserId).HasColumnName("tenant_owner_telegram_user_id");
        row.Property(x => x.RawRequestJson).HasColumnName("raw_request_json");
        row.Property(x => x.RawResponseJson).HasColumnName("raw_response_json");
        row.Property(x => x.LastInquiryAtUtc).HasColumnName("last_inquiry_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.NextInquiryAtUtc).HasColumnName("next_inquiry_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.InquiryAttemptCount).HasColumnName("inquiry_attempt_count");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.SettlementState).HasColumnName("settlement_state").HasDefaultValueSql("'pending'").ValueGeneratedNever();
        row.Property(x => x.SettlementAttemptId).HasColumnName("settlement_attempt_id");
        row.Property(x => x.SettlementStartedAtUtc).HasColumnName("settlement_started_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.BalanceBefore).HasColumnName("balance_before");
        row.Property(x => x.BalanceAfter).HasColumnName("balance_after");
        row.Property(x => x.ErrorCode).HasColumnName("error_code");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.LastErrorLoggedAtUtc).HasColumnName("last_error_logged_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SuccessLoggedAtUtc).HasColumnName("success_logged_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.IsProvisionallyApproved).HasColumnName("is_provisionally_approved")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.ProvisionalApprovedAtUtc).HasColumnName("provisional_approved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalApprovedByTelegramUserId).HasColumnName("provisional_approved_by_telegram_user_id");
        row.Property(x => x.ProviderConfirmedAfterProvisionalAtUtc).HasColumnName("provider_confirmed_after_provisional_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreationAttemptCount).HasColumnName("creation_attempt_count").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.CreationAttemptedAtUtc).HasColumnName("creation_attempted_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreationErrorCode).HasColumnName("creation_error_code");
        row.Property(x => x.CreationResolvedAtUtc).HasColumnName("creation_resolved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreationState).HasColumnName("creation_state").HasDefaultValueSql("'ambiguous'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginBotType).HasColumnName("wallet_origin_bot_type")
            .HasDefaultValueSql("'owned'").ValueGeneratedNever();
        row.Property(x => x.WalletOriginTelegramBotId).HasColumnName("wallet_origin_telegram_bot_id");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_up_bot_id");
        row.HasIndex(x => new { x.CreationState, x.NextInquiryAtUtc }).HasDatabaseName("ix_up_creation_state_next_inquiry_at");
        row.HasIndex(x => x.HashId).HasDatabaseName("ux_up_hash_id").IsUnique();
        row.HasIndex(x => new { x.IsAddedToBalance, x.SettlementState, x.NextInquiryAtUtc })
            .HasDatabaseName("ix_up_is_added_to_balance_settlement_state_next_inquiry_at");
        row.HasIndex(x => x.PaymentPurpose).HasDatabaseName("ix_up_payment_purpose");
        row.HasIndex(x => x.RefId).HasDatabaseName("ux_up_ref_id").IsUnique().HasFilter("ref_id IS NOT NULL");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_up_user");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ix_up_tenant_order_id");
        row.HasIndex(x => x.TenantOwnerTelegramUserId).HasDatabaseName("ix_up_tenant_owner_user");
    }
}

/// <summary>Maps users.db/ZibalPaymentInfos to app.zibal_payments.</summary>
/// <remarks>Legacy Zibal attempt. The provider amount is in rial, not whole toman.</remarks>
internal sealed class ZibalPaymentInfoRowMapping : IEntityTypeConfiguration<ZibalPaymentInfoRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for zibal_payments.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ZibalPaymentInfoRow> row)
    {
        row.ToTable("zibal_payments");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.Amount).HasColumnName("amount_rial");
        row.Property(x => x.AttemptsRemaining).HasColumnName("attempts_remaining");
        row.Property(x => x.CallbackUrl).HasColumnName("callback_url");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.CreatedAt).HasColumnName("created_at_ticks").HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.IsAddedToBalance).HasColumnName("is_added_to_balance");
        row.Property(x => x.IsExpired).HasColumnName("is_expired");
        row.Property(x => x.IsPaid).HasColumnName("is_paid");
        row.Property(x => x.PaidAt).HasColumnName("paid_at_ticks").HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.Result).HasColumnName("result");
        row.Property(x => x.TelMsgId).HasColumnName("tel_msg_id");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.TrackId).HasColumnName("track_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.BotUsername).HasColumnName("bot_username");
        row.HasIndex(x => x.BotId).HasDatabaseName("ix_zibal_bot_id");
    }
}
