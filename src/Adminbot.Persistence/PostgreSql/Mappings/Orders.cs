using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/TenantBotOrders to app.tenant_orders.</summary>
/// <remarks>Storefront order. Public reference and integer key are distinct; payment, fulfillment and owner credit are separate evidence.</remarks>
internal sealed class TenantBotOrderRowMapping : IEntityTypeConfiguration<TenantBotOrderRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_orders.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantBotOrderRow> row)
    {
        row.ToTable("tenant_orders");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.AccountCount).HasColumnName("account_count");
        row.Property(x => x.BaseCostToman).HasColumnName("base_cost_toman");
        row.Property(x => x.CreatedAccountEmail).HasColumnName("created_account_email");
        row.Property(x => x.CreatedAccountJson).HasColumnName("created_account_json");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreatedSubLink).HasColumnName("created_sub_link");
        row.Property(x => x.CustomerChatId).HasColumnName("customer_chat_id");
        row.Property(x => x.CustomerFirstName).HasColumnName("customer_first_name");
        row.Property(x => x.CustomerLastName).HasColumnName("customer_last_name");
        row.Property(x => x.CustomerTelegramUserId).HasColumnName("customer_telegram_user_id");
        row.Property(x => x.CustomerUsername).HasColumnName("customer_username");
        row.Property(x => x.DurationKey).HasColumnName("duration_key");
        row.Property(x => x.ErrorMessage).HasColumnName("error_message");
        row.Property(x => x.FulfilledAtUtc).HasColumnName("fulfilled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FulfillmentSource).HasColumnName("fulfillment_source");
        row.Property(x => x.HooshPayInvoiceUid).HasColumnName("hoosh_pay_invoice_uid");
        row.Property(x => x.HooshPayPaymentInfoId).HasColumnName("hoosh_pay_payment_info_id");
        row.Property(x => x.IsFulfilled).HasColumnName("is_fulfilled");
        row.Property(x => x.IsOwnerCredited).HasColumnName("is_owner_credited");
        row.Property(x => x.ManualReceiptId).HasColumnName("manual_receipt_id");
        row.Property(x => x.NowPaymentsPaymentInfoId).HasColumnName("now_payments_payment_info_id");
        row.Property(x => x.OrderId).HasColumnName("order_ref");
        row.Property(x => x.OwnerBalanceAfter).HasColumnName("owner_balance_after");
        row.Property(x => x.OwnerBalanceBefore).HasColumnName("owner_balance_before");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.OwnerWalletDelta).HasColumnName("owner_wallet_delta");
        row.Property(x => x.PaidAtUtc).HasColumnName("paid_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.PaymentProvider).HasColumnName("payment_provider");
        row.Property(x => x.PaymentStatus).HasColumnName("payment_status");
        row.Property(x => x.PaymentUrl).HasColumnName("payment_url");
        row.Property(x => x.ProfitToman).HasColumnName("profit_toman");
        row.Property(x => x.SalePriceToman).HasColumnName("sale_price_toman");
        row.Property(x => x.ServiceKey).HasColumnName("service_key");
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.TenantBotUsername).HasColumnName("tenant_bot_username");
        row.Property(x => x.TrafficGb).HasColumnName("traffic_gb");
        row.Property(x => x.UnlimitedPlanKey).HasColumnName("unlimited_plan_key");
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UserComment).HasColumnName("user_comment");
        row.Property(x => x.OrderKind).HasColumnName("order_kind").HasDefaultValueSql("'purchase'").ValueGeneratedNever();
        row.Property(x => x.TargetAccountEmail).HasColumnName("target_account_email");
        row.Property(x => x.TetraminatorPaymentInfoId).HasColumnName("tetraminator_payment_info_id");
        row.Property(x => x.UniquePayPaymentInfoId).HasColumnName("unique_pay_payment_info_id");
        row.Property(x => x.TargetAccountUuid).HasColumnName("target_account_uuid");
        row.Property(x => x.RenewalServiceResolutionMode).HasColumnName("renewal_service_resolution_mode");
        row.Property(x => x.AtlasPayPaymentInfoId).HasColumnName("atlas_pay_payment_info_id");
        row.Property(x => x.ProvisionalAccountEmail).HasColumnName("provisional_account_email");
        row.Property(x => x.ProvisionalAccountUuid).HasColumnName("provisional_account_uuid");
        row.Property(x => x.ProvisionalCreatedAtUtc).HasColumnName("provisional_created_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalDeliveredAtUtc).HasColumnName("provisional_delivered_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalDeliveryState).HasColumnName("provisional_delivery_state")
            .HasDefaultValueSql("'none'").ValueGeneratedNever();
        row.Property(x => x.ProvisionalErrorCode).HasColumnName("provisional_error_code");
        row.Property(x => x.ProvisionalFinalizedAtUtc).HasColumnName("provisional_finalized_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalRevokedAtUtc).HasColumnName("provisional_revoked_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ProvisionalSubId).HasColumnName("provisional_sub_id");
        row.Property(x => x.CustomerWalletAdmissionKey).HasColumnName("customer_wallet_admission_key");
        row.Property(x => x.CustomerWalletState).HasColumnName("customer_wallet_state");
        row.Property(x => x.OwnerSiteWalletSnapshotRecorded).HasColumnName("owner_site_wallet_snapshot_recorded")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.OwnerSiteBalanceBefore).HasColumnName("owner_site_balance_before");
        row.Property(x => x.OwnerSiteBalanceAfter).HasColumnName("owner_site_balance_after");
        row.Property(x => x.OriginalSalePriceToman).HasColumnName("original_sale_price_toman");
        row.Property(x => x.DiscountAmountToman).HasColumnName("discount_amount_toman");
        row.Property(x => x.TenantDiscountCodeId).HasColumnName("tenant_discount_code_id");
        row.Property(x => x.AppliedDiscountCode).HasColumnName("applied_discount_code");
        row.Property(x => x.DiscountInvoiceAttemptState).HasColumnName("discount_invoice_attempt_state");
        row.Property(x => x.DiscountInvoiceAttemptedAtUtc).HasColumnName("discount_invoice_attempted_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.AtlasPayPaymentInfoId).HasDatabaseName("ix_ord_atlas_pay_payment_info_id");
        row.HasIndex(x => x.CustomerTelegramUserId).HasDatabaseName("ix_ord_customer_user");
        row.HasIndex(x => x.CustomerWalletAdmissionKey).HasDatabaseName("ux_ord_customer_wallet_admission_key").IsUnique();
        row.HasIndex(x => x.HooshPayPaymentInfoId).HasDatabaseName("ix_ord_hoosh_pay_payment_info_id");
        row.HasIndex(x => x.ManualReceiptId).HasDatabaseName("ix_ord_manual_receipt_id");
        row.HasIndex(x => x.NowPaymentsPaymentInfoId).HasDatabaseName("ix_ord_now_payments_payment_info_id");
        row.HasIndex(x => x.OrderId).HasDatabaseName("ux_ord_order_ref").IsUnique();
        row.HasIndex(x => x.OrderKind).HasDatabaseName("ix_ord_order_kind");
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_ord_owner_user");
        row.HasIndex(x => new { x.ProvisionalDeliveryState, x.TenantBotId })
            .HasDatabaseName("ix_ord_provisional_delivery_state_tenant_bot_id");
        row.HasIndex(x => x.TenantBotId).HasDatabaseName("ix_ord_tenant_bot_id");
        row.HasIndex(x => x.TetraminatorPaymentInfoId).HasDatabaseName("ix_ord_tetraminator_payment_info_id");
        row.HasIndex(x => x.UniquePayPaymentInfoId).HasDatabaseName("ix_ord_unique_pay_payment_info_id");
    }
}

/// <summary>Maps users.db/TenantBotLedgerEntries to app.tenant_ledger_entries.</summary>
/// <remarks>One accounting projection per tenant order. Preserve original owner and signed balance snapshots.</remarks>
internal sealed class TenantBotLedgerEntryRowMapping : IEntityTypeConfiguration<TenantBotLedgerEntryRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_ledger_entries.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantBotLedgerEntryRow> row)
    {
        row.ToTable("tenant_ledger_entries");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.TenantBotUsername).HasColumnName("tenant_bot_username");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.OrderId).HasColumnName("order_ref");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.CustomerTelegramUserId).HasColumnName("customer_telegram_user_id");
        row.Property(x => x.SalePriceToman).HasColumnName("sale_price_toman");
        row.Property(x => x.BaseCostToman).HasColumnName("base_cost_toman");
        row.Property(x => x.ProfitToman).HasColumnName("profit_toman");
        row.Property(x => x.OwnerBalanceBefore).HasColumnName("owner_balance_before");
        row.Property(x => x.OwnerBalanceAfter).HasColumnName("owner_balance_after");
        row.Property(x => x.Description).HasColumnName("description");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.CustomerTelegramUserId).HasDatabaseName("ix_tl_customer_user");
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_tl_owner_user");
        row.HasIndex(x => x.TenantBotId).HasDatabaseName("ix_tl_tenant_bot_id");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ux_tl_tenant_order_id").IsUnique();
    }
}

/// <summary>Maps users.db/TenantWalletRoute to app.tenant_wallet_routes.</summary>
/// <remarks>Funding choice frozen against the internal order ID before any owner wallet effect.</remarks>
internal sealed class TenantWalletRouteRowMapping : IEntityTypeConfiguration<TenantWalletRouteRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_wallet_routes.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantWalletRouteRow> row)
    {
        row.ToTable("tenant_wallet_routes");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("tenant_order_id").ValueGeneratedNever();
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.AmountToman).HasColumnName("amount_toman");
        row.Property(x => x.Source).HasColumnName("source");
    }
}

/// <summary>Maps users.db/TenantDiscountCodes to app.tenant_discount_codes.</summary>
/// <remarks>Store discount definition. Retain deleted codes for historical evidence.</remarks>
internal sealed class TenantDiscountCodeRowMapping : IEntityTypeConfiguration<TenantDiscountCodeRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_discount_codes.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantDiscountCodeRow> row)
    {
        row.ToTable("tenant_discount_codes");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.Code).HasColumnName("code");
        row.Property(x => x.Kind).HasColumnName("kind");
        row.Property(x => x.Scope).HasColumnName("scope");
        row.Property(x => x.FixedAmountToman).HasColumnName("fixed_amount_toman");
        row.Property(x => x.Percent).HasColumnName("percent");
        row.Property(x => x.MaxDiscountToman).HasColumnName("max_discount_toman");
        row.Property(x => x.MinimumOrderToman).HasColumnName("minimum_order_toman");
        row.Property(x => x.MaxUses).HasColumnName("max_uses");
        row.Property(x => x.IsActive).HasColumnName("is_active");
        row.Property(x => x.IsDeleted).HasColumnName("is_deleted");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.TenantBotId, x.Code })
            .HasDatabaseName("ux_code_tenant_bot_id_code").IsUnique()
            .HasFilter("is_deleted IS FALSE");
    }
}

/// <summary>Maps users.db/TenantDiscountQuotes to app.tenant_discount_quotes.</summary>
/// <remarks>Quote bound to a store, customer and message. Code revision must still match at admission.</remarks>
internal sealed class TenantDiscountQuoteRowMapping : IEntityTypeConfiguration<TenantDiscountQuoteRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_discount_quotes.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantDiscountQuoteRow> row)
    {
        row.ToTable("tenant_discount_quotes");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.TenantBotId).HasColumnName("tenant_bot_id");
        row.Property(x => x.CustomerTelegramUserId).HasColumnName("customer_telegram_user_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.MessageId).HasColumnName("message_id");
        row.Property(x => x.SelectionKey).HasColumnName("selection_key");
        row.Property(x => x.CodeId).HasColumnName("code_id");
        row.Property(x => x.CodeUpdatedAtUtc).HasColumnName("code_updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.GrossToman).HasColumnName("gross_toman");
        row.Property(x => x.BaseCostToman).HasColumnName("base_cost_toman");
        row.Property(x => x.DiscountAmountToman).HasColumnName("discount_amount_toman");
        row.Property(x => x.NetToman).HasColumnName("net_toman");
        row.Property(x => x.OrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.SelectedProvider).HasColumnName("selected_provider");
        row.Property(x => x.State).HasColumnName("state");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AdmittedAtUtc).HasColumnName("admitted_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.OrderId).HasDatabaseName("ux_quote_tenant_order_id").IsUnique().HasFilter("tenant_order_id IS NOT NULL");
        row.HasIndex(x => new { x.State, x.ExpiresAtUtc }).HasDatabaseName("ix_quote_state_expires_at");
        row.HasIndex(x => new { x.TenantBotId, x.CustomerTelegramUserId, x.ChatId, x.MessageId })
            .HasDatabaseName("ux_quote_tenant_bot_id_customer_user_chat_id_message_id").IsUnique()
            .HasFilter("message_id IS NOT NULL");
    }
}

/// <summary>Maps users.db/TenantDiscountRedemptions to app.tenant_discount_redemptions.</summary>
/// <remarks>One discount reservation per order. Preserve separate consumption and release milestones.</remarks>
internal sealed class TenantDiscountRedemptionRowMapping : IEntityTypeConfiguration<TenantDiscountRedemptionRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for tenant_discount_redemptions.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<TenantDiscountRedemptionRow> row)
    {
        row.ToTable("tenant_discount_redemptions");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.CodeId).HasColumnName("code_id");
        row.Property(x => x.TenantBotOrderId).HasColumnName("tenant_order_id");
        row.Property(x => x.State).HasColumnName("state");
        row.Property(x => x.ReservedAtUtc).HasColumnName("reserved_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ConsumedAtUtc).HasColumnName("consumed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReleasedAtUtc).HasColumnName("released_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.CodeId, x.State }).HasDatabaseName("ix_redeem_code_id_state");
        row.HasIndex(x => x.TenantBotOrderId).HasDatabaseName("ux_redeem_tenant_order_id").IsUnique();
    }
}
