using Adminbot.Domain;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps credentials.db/Users to app.users.</summary>
/// <remarks>Global Telegram profile. Signed whole-toman balance changes require a matching durable operation.</remarks>
internal sealed class CredUserMapping : IEntityTypeConfiguration<CredUser>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for users.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<CredUser> row)
    {
        row.ToTable("users");
        row.HasKey(x => x.TelegramUserId);
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id").ValueGeneratedNever();
        row.Property(x => x.ChatID).HasColumnName("chat_id");
        row.Property(x => x.Username).HasColumnName("username").IsRequired(false);
        row.Property(x => x.FirstName).HasColumnName("first_name").IsRequired(false);
        row.Property(x => x.LastName).HasColumnName("last_name").IsRequired(false);
        row.Property(x => x.LanguageCode).HasColumnName("language_code").IsRequired(false);
        row.Property(x => x.AccountBalance).HasColumnName("account_balance_toman");
        row.Property(x => x.PhoneNumber).HasColumnName("phone_number").IsRequired(false);
        row.Property(x => x.Email).HasColumnName("email").IsRequired(false);
        row.Property(x => x.IsColleague).HasColumnName("is_colleague");
        row.Property(x => x.IsBlocked).HasColumnName("is_blocked").HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.BlockedAtUtc).HasColumnName("blocked_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.BlockedByTelegramUserId).HasColumnName("blocked_by_telegram_user_id");
    }
}

/// <summary>Maps users.db/BotInstances to app.bot_instances.</summary>
/// <remarks>Owned bot or tenant store. Preserve its owner, Telegram identity and scoped settings; never expose credentials.</remarks>
internal sealed class BotInstanceRowMapping : IEntityTypeConfiguration<BotInstanceRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for bot_instances.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<BotInstanceRow> row)
    {
        row.ToTable("bot_instances");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.Username).HasColumnName("username");
        row.Property(x => x.BrandName).HasColumnName("brand_name");
        row.Property(x => x.Type).HasColumnName("type");
        row.Property(x => x.IsDefault).HasColumnName("is_default");
        row.Property(x => x.Enabled).HasColumnName("enabled");
        row.Property(x => x.OwnerTelegramUserId).HasColumnName("owner_telegram_user_id");
        row.Property(x => x.ChannelIdsJson).HasColumnName("channel_ids_json");
        row.Property(x => x.SupportAccount).HasColumnName("support_account");
        row.Property(x => x.LoggerChannel).HasColumnName("logger_channel");
        row.Property(x => x.BackupChannel).HasColumnName("backup_channel");
        row.Property(x => x.IosTutorialJson).HasColumnName("ios_tutorial_json");
        row.Property(x => x.AndroidTutorialJson).HasColumnName("android_tutorial_json");
        row.Property(x => x.WindowsTutorialJson).HasColumnName("windows_tutorial_json");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.Token).HasColumnName("token");
        row.Property(x => x.TenantPriceMarkupPercent).HasColumnName("tenant_price_markup_percent")
            .HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.TenantWelcomeText).HasColumnName("tenant_welcome_text");
        row.Property(x => x.TenantMandatoryJoinEnabled).HasColumnName("tenant_mandatory_join_enabled")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.TenantChannelIdsJson).HasColumnName("tenant_channel_ids_json");
        row.Property(x => x.TenantCardPaymentEnabled).HasColumnName("tenant_card_payment_enabled")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.TenantCardNumber).HasColumnName("tenant_card_number");
        row.Property(x => x.TenantCardHolderName).HasColumnName("tenant_card_holder_name");
        row.Property(x => x.TenantHooshPayEnabled).HasColumnName("tenant_hoosh_pay_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.TenantNowPaymentsEnabled).HasColumnName("tenant_now_payments_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.TenantTutorialsJson).HasColumnName("tenant_tutorials_json");
        row.Property(x => x.TenantTetraminatorEnabled).HasColumnName("tenant_tetraminator_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.TenantUniquePayEnabled).HasColumnName("tenant_unique_pay_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.TelegramBotId).HasColumnName("telegram_bot_id");
        row.Property(x => x.TenantCreationKey).HasColumnName("tenant_creation_key");
        row.Property(x => x.TenantStoreNumber).HasColumnName("tenant_store_number");
        row.Property(x => x.TenantAtlasPayEnabled).HasColumnName("tenant_atlas_pay_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.Property(x => x.TenantOwnerNotificationBotId).HasColumnName("tenant_owner_notification_bot_id");
        row.Property(x => x.TenantPremiumUiEnabled).HasColumnName("tenant_premium_ui_enabled")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.TenantCustomerWalletApprovedAtUtc).HasColumnName("tenant_customer_wallet_approved_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.TenantCustomerWalletApprovedBotId).HasColumnName("tenant_customer_wallet_approved_bot_id");
        row.Property(x => x.TenantCustomerWalletApprovedByTelegramUserId).HasColumnName("tenant_customer_wallet_approved_by_telegram_user_id");
        row.Property(x => x.TenantCustomerWalletApprovedOwnerId).HasColumnName("tenant_customer_wallet_approved_owner_id");
        row.Property(x => x.TenantCustomerWalletEnabled).HasColumnName("tenant_customer_wallet_enabled")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.TenantCustomerWalletOwnerEnabled).HasColumnName("tenant_customer_wallet_owner_enabled")
            .HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.TenantPricingMode).HasColumnName("tenant_pricing_mode").HasDefaultValueSql("'percent'").ValueGeneratedNever();
        row.Property(x => x.TenantNormalPricePerGbToman).HasColumnName("tenant_normal_price_per_gb_toman");
        row.Property(x => x.TenantNormalPricePerDayToman).HasColumnName("tenant_normal_price_per_day_toman");
        row.Property(x => x.TenantNationalPricePerGbToman).HasColumnName("tenant_national_price_per_gb_toman");
        row.Property(x => x.TenantUnlimitedPlanPricesJson).HasColumnName("tenant_unlimited_plan_prices_json");
        row.Property(x => x.TenantPublicChannelPostsEnabled).HasColumnName("tenant_public_channel_posts_enabled")
            .HasDefaultValueSql("true").ValueGeneratedNever();
        row.HasIndex(x => x.OwnerTelegramUserId).HasDatabaseName("ix_bot_owner_user");
        row.HasIndex(x => new { x.OwnerTelegramUserId, x.TenantStoreNumber })
            .HasDatabaseName("ux_bot_owner_user_tenant_store_number").IsUnique();
        row.HasIndex(x => x.TelegramBotId).HasDatabaseName("ux_bot_telegram_bot_id").IsUnique();
        row.HasIndex(x => x.Username).HasDatabaseName("ix_bot_username");
    }
}

/// <summary>Maps users.db/BotUserStates to app.bot_user_states.</summary>
/// <remarks>Conversation snapshot isolated by internal bot and Telegram sender, not by mutable username.</remarks>
internal sealed class BotUserStateRowMapping : IEntityTypeConfiguration<BotUserStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for bot_user_states.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<BotUserStateRow> row)
    {
        row.ToTable("bot_user_states");
        row.HasKey(x => new { x.BotId, x.TelegramUserId });
        row.Property(x => x.BotId).HasColumnName("bot_id").ValueGeneratedNever();
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id").ValueGeneratedNever();
        row.Property(x => x.SelectedCountry).HasColumnName("selected_country");
        row.Property(x => x.SelectedPeriod).HasColumnName("selected_period");
        row.Property(x => x.Type).HasColumnName("type");
        row.Property(x => x.Flow).HasColumnName("flow");
        row.Property(x => x.LastStep).HasColumnName("last_step");
        row.Property(x => x.TotalGbText).HasColumnName("total_gb_text");
        row.Property(x => x.ConfigLink).HasColumnName("config_link");
        row.Property(x => x.SubLink).HasColumnName("sub_link");
        row.Property(x => x.Email).HasColumnName("email");
        row.Property(x => x.ConfigPriceText).HasColumnName("config_price_text");
        row.Property(x => x.LastFreeAcc).HasColumnName("last_free_acc_ticks").HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.PaymentMethod).HasColumnName("payment_method");
        row.Property(x => x.AccountCounter).HasColumnName("account_counter");
        row.Property(x => x.PendingAccountCount).HasColumnName("pending_account_count");
        row.Property(x => x.PendingUserComment).HasColumnName("pending_user_comment");
        row.Property(x => x.LastFreeNationalAcc).HasColumnName("last_free_national_acc_ticks")
            .HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.LastFreeNormalAcc).HasColumnName("last_free_normal_acc_ticks").HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.RenewTargetUuid).HasColumnName("renew_target_uuid");
        row.Property(x => x.RenewalSessionId).HasColumnName("renewal_session_id");
        row.Property(x => x.RenewalServiceResolutionMode).HasColumnName("renewal_service_resolution_mode");
        row.Property(x => x.PurchaseSessionId).HasColumnName("purchase_session_id");
        row.Property(x => x.OwnerStoreId).HasColumnName("owner_store_id");
        row.Property(x => x.PendingReceiptOrderDbId).HasColumnName("pending_receipt_order_db_id");
        row.Property(x => x.OwnerDiscountDraftJson).HasColumnName("owner_discount_draft_json");
        row.Property(x => x.RenewalDiscountSelectionJson).HasColumnName("renewal_discount_selection_json");
        row.Property(x => x.PurchaseDiscountQuoteId).HasColumnName("purchase_discount_quote_id");
        row.Property(x => x.OwnerPricingDraftJson).HasColumnName("owner_pricing_draft_json");
        row.HasIndex(x => x.Flow).HasDatabaseName("ix_bus_flow");
        row.HasIndex(x => x.TelegramUserId).HasDatabaseName("ix_bus_user");
    }
}

/// <summary>Maps users.db/Users to app.legacy_user_states.</summary>
/// <remarks>Independent legacy conversation data. Its numeric identifier is not the global profile key.</remarks>
internal sealed class LegacyUserStateRowMapping : IEntityTypeConfiguration<LegacyUserStateRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for legacy_user_states.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<LegacyUserStateRow> row)
    {
        row.ToTable("legacy_user_states");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        row.Property(x => x.SelectedCountry).HasColumnName("selected_country");
        row.Property(x => x.SelectedPeriod).HasColumnName("selected_period");
        row.Property(x => x.Type).HasColumnName("type");
        row.Property(x => x.Flow).HasColumnName("flow");
        row.Property(x => x.LastStep).HasColumnName("last_step");
        row.Property(x => x.TotalGbText).HasColumnName("total_gb_text");
        row.Property(x => x.ConfigLink).HasColumnName("config_link");
        row.Property(x => x.SubLink).HasColumnName("sub_link");
        row.Property(x => x.Email).HasColumnName("email");
        row.Property(x => x.ConfigPriceText).HasColumnName("config_price_text");
        row.Property(x => x.ConfigPrice).HasColumnName("config_price");
        row.Property(x => x.LastFreeAcc).HasColumnName("last_free_acc_ticks").HasConversion(StorageConversions.WallTicks);
        row.Property(x => x.PaymentMethod).HasColumnName("payment_method");
        row.Property(x => x.AccountCounter).HasColumnName("account_counter").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.PendingAccountCount).HasColumnName("pending_account_count").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.PendingUserComment).HasColumnName("pending_user_comment");
        row.Property(x => x.LastFreeNationalAcc).HasColumnName("last_free_national_acc_ticks")
            .HasConversion(StorageConversions.WallTicks)
            .HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.LastFreeNormalAcc).HasColumnName("last_free_normal_acc_ticks")
            .HasConversion(StorageConversions.WallTicks)
            .HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.PurchaseSessionId).HasColumnName("purchase_session_id");
    }
}

/// <summary>Maps users.db/Cookies to app.cookies.</summary>
/// <remarks>Private session cookie with original offset. Not a user identity or a reusable authorization decision.</remarks>
internal sealed class CookieDataRowMapping : IEntityTypeConfiguration<CookieDataRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for cookies.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<CookieDataRow> row)
    {
        row.ToTable("cookies");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.Url).HasColumnName("url");
        row.Property(x => x.SessionCookie).HasColumnName("session_cookie");
        row.Property(x => x.ExpirationDate).HasColumnName("expiration_date")
            .HasConversion(StorageConversions.OffsetText)
            .HasColumnType("text").UseCollation("C");
    }
}

/// <summary>Maps users.db/ReleaseNoticeReceipts to app.release_notice_receipts.</summary>
/// <remarks>One release announcement decision per internal bot, recipient and commercial version.</remarks>
internal sealed class ReleaseNoticeReceiptRowMapping : IEntityTypeConfiguration<ReleaseNoticeReceiptRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for release_notice_receipts.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ReleaseNoticeReceiptRow> row)
    {
        row.ToTable("release_notice_receipts");
        row.HasKey(x => new { x.BotId, x.TelegramUserId, x.VersionKey });
        row.Property(x => x.BotId).HasColumnName("bot_id").ValueGeneratedNever();
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id").ValueGeneratedNever();
        row.Property(x => x.VersionKey).HasColumnName("version_key").ValueGeneratedNever();
        row.Property(x => x.Status).HasColumnName("status");
    }
}
