using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Applies the migrated app catalog to the existing operation-local CLR models.</summary>
/// <remarks>The host still owns several legacy CLR types. These are compatibility views, not migration
/// owners. Keep the workflow and profile models separate even for a shared PostgreSQL database.</remarks>
public static class PostgreSqlRuntimeModel
{
    /// <summary>Exact workflow table bindings from the reviewed file/table contract. Never infer them by casing.</summary>
    private static readonly Dictionary<string, string> Workflow = new(StringComparer.Ordinal)
    {
        ["AtlasPayPaymentInfos"] = "atlas_pay_payments",
        ["BotInstances"] = "bot_instances",
        ["BotUserStates"] = "bot_user_states",
        ["BroadcastJobs"] = "broadcast_jobs",
        ["BroadcastPages"] = "broadcast_pages",
        ["ColleagueTrialGrants"] = "colleague_trial_grants",
        ["Cookies"] = "cookies",
        ["DailyReminderReceipts"] = "daily_reminder_receipts",
        ["GozargahSiteSyncEvents"] = "gozargah_site_sync_events",
        ["HooshPayPaymentInfos"] = "hoosh_pay_payments",
        ["OwnedPurchaseItems"] = "owned_purchase_items",
        ["OwnedPurchaseOrders"] = "owned_purchase_orders",
        ["PaymentSettlementNotifications"] = "payment_settlement_notifications",
        ["ReferralPaymentEvents"] = "referral_payment_events",
        ["ReferralRelationships"] = "referral_relationships",
        ["ReferralRewards"] = "referral_rewards",
        ["ReleaseNoticeReceipts"] = "release_notice_receipts",
        ["SiteWalletDebitOperation"] = "site_wallet_debit_operations",
        ["SwapinoPaymentInfos"] = "swapino_payments",
        ["TelegramEndpointAlertReceipts"] = "telegram_endpoint_alert_receipts",
        ["TelegramEndpointAlerts"] = "telegram_endpoint_alerts",
        ["TelegramEndpointHistory"] = "telegram_endpoint_history",
        ["TelegramEndpointStates"] = "telegram_endpoint_states",
        ["TelegramUpdateInbox"] = "telegram_update_inbox",
        ["TenantBotLedgerEntries"] = "tenant_ledger_entries",
        ["TenantBotOrders"] = "tenant_orders",
        ["TenantCardProvisionalOperations"] = "tenant_card_provisional_operations",
        ["TenantCardProvisionalReviews"] = "tenant_card_provisional_reviews",
        ["TenantCustomerBlocks"] = "tenant_customer_blocks",
        ["TenantDebtTransfer"] = "tenant_debt_transfers",
        ["TenantDiscountCodes"] = "tenant_discount_codes",
        ["TenantDiscountQuotes"] = "tenant_discount_quotes",
        ["TenantDiscountRedemptions"] = "tenant_discount_redemptions",
        ["TenantManualPaymentReceipts"] = "tenant_manual_payment_receipts",
        ["TenantManualReceiptNotifications"] = "tenant_manual_receipt_notifications",
        ["TenantOrderNotifications"] = "tenant_order_notifications",
        ["TenantStorefrontFundingAlertStates"] = "tenant_storefront_funding_alert_states",
        ["TenantStorefrontFundingAlerts"] = "tenant_storefront_funding_alerts",
        ["TenantWalletRoute"] = "tenant_wallet_routes",
        ["TetraminatorPaymentInfos"] = "tetraminator_payments",
        ["UniquePayPaymentInfos"] = "unique_pay_payments",
        ["UsageReportDispatches"] = "usage_report_dispatches",
        ["Users"] = "legacy_user_states",
        ["WalletChargeBonuses"] = "wallet_charge_bonuses",
        ["WalletChargeCampaigns"] = "wallet_charge_campaigns",
        ["WalletLedgerEntries"] = "wallet_ledger_entries",
        ["XuiV3CreationOperations"] = "xui_creation_operations",
        ["XuiV3LinkChangeOperations"] = "xui_link_change_operations",
        ["XuiV3RenewalOperations"] = "xui_renewal_operations",
        ["XuiV3VolumeReminderStates"] = "xui_volume_reminder_states",
        ["ZibalPaymentInfos"] = "zibal_payments",
    };

    /// <summary>Global profiles must never bind to the similarly named legacy conversation table.</summary>
    private static readonly Dictionary<string, string> Profiles = new(StringComparer.Ordinal)
    {
        ["Users"] = "users",
        ["WalletOperations"] = "wallet_operations"
    };

    /// <summary>Projects the canonical provider's columns and conversions onto an existing runtime mapping.</summary>
    /// <param name="builder">Required completed workflow or wallet model, before provider finalization.</param>
    /// <param name="wallet">True only for the independent global credentials context, false for workflow data.</param>
    /// <remarks>Preserves relationships, bot/store keys and concurrency checks. Never runs SQL, migrations,
    /// funding or reconciliation. A missing property is a startup error, never a fallback to a SQLite file.</remarks>
    /// <exception cref="InvalidOperationException">A runtime table or column is not in the provider contract.</exception>
    /// <example><code>PostgreSqlRuntimeModel.Bind(modelBuilder, wallet: false);</code></example>
    public static void Bind(ModelBuilder builder, bool wallet)
    {
        using var design = new PostgreSqlDesignFactory().CreateDbContext([]);
        var catalog = design.Model.GetEntityTypes().ToDictionary(e => e.GetTableName()!, StringComparer.Ordinal);
        var remaining = new Dictionary<string, string>(wallet ? Profiles : Workflow, StringComparer.Ordinal);
        foreach (var entity in builder.Model.GetEntityTypes().ToArray())
        {
            var name = entity.GetTableName()!;
            if (!remaining.Remove(name, out var target) || !catalog.TryGetValue(target, out var canonical))
                throw new InvalidOperationException($"Unknown runtime table: {name}");
            entity.SetTableName(target);
            entity.SetSchema(AdminbotDbContext.Schema);
            var columns = canonical.GetProperties().ToDictionary(p => p.Name, StringComparer.Ordinal);
            foreach (var property in entity.GetProperties())
            {
                // Preserve historical CLR spellings without renaming any source property or SQLite column.
                var member = (name, property.Name) switch
                {
                    ("Users" or "BotUserStates", "TotoalGB") => "TotalGbText",
                    ("Users" or "BotUserStates", "_ConfigPrice") => "ConfigPriceText",
                    ("ZibalPaymentInfos", "IsAddedToBallance") => "IsAddedToBalance",
                    _ => property.Name
                };
                if (!columns.Remove(member, out var column))
                    throw new InvalidOperationException($"Unmapped runtime member: {name}.{property.Name}");

                property.SetColumnName(column.GetColumnName());
                property.SetColumnType(column.GetColumnType());
                property.SetMaxLength(null);
                property.SetPrecision(column.GetPrecision());
                property.SetScale(column.GetScale());
                property.SetDefaultValue(null);
                property.SetDefaultValueSql(null);
                property.ValueGenerated = column.ValueGenerated;
                property.IsConcurrencyToken |= column.IsConcurrencyToken;
                // The legacy transport enums remain enums. Their physical columns are integer, not PG enum types.
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (type.IsEnum)
                    property.SetProviderClrType(Enum.GetUnderlyingType(type));
                else if (column.GetValueConverter() is { } converter)
                    property.SetValueConverter(converter);
                if (type == typeof(long[]))
                    property.SetValueComparer(StorageConversions.AddressComparer);
            }
            if (columns.Count != 0)
                throw new InvalidOperationException($"Incomplete runtime projection: {name}.{columns.Keys.First()}");
        }
        if (remaining.Count != 0)
            throw new InvalidOperationException($"Missing runtime table: {remaining.Keys.First()}");
    }
}
