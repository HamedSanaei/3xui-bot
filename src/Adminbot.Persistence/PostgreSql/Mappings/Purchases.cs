using Adminbot.Domain.Orders;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Adminbot.Persistence.PostgreSql.Mappings;

/// <summary>Maps users.db/OwnedPurchaseOrders to app.owned_purchase_orders.</summary>
/// <remarks>Owned order with immutable quote, cutoff and funding milestones. Restrict deletion while item evidence exists.</remarks>
internal sealed class OwnedPurchaseOrderMapping : IEntityTypeConfiguration<OwnedPurchaseOrder>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for owned_purchase_orders.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<OwnedPurchaseOrder> row)
    {
        row.ToTable("owned_purchase_orders");
        row.HasKey(x => x.Id);
        row.Ignore(x => x.DebitKey);
        row.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        row.Property(x => x.Id).HasColumnName("id").IsRequired().ValueGeneratedNever();
        row.Property(x => x.BotId).HasColumnName("bot_id").IsRequired();
        row.Property(x => x.BuyerId).HasColumnName("buyer_id");
        row.Property(x => x.ChatId).HasColumnName("chat_id");
        row.Property(x => x.PanelKey).HasColumnName("panel_key").IsRequired();
        row.Property(x => x.SiteWallet).HasColumnName("site_wallet");
        row.Property(x => x.ServiceKey).HasColumnName("service_key").IsRequired();
        row.Property(x => x.ServiceName).HasColumnName("service_name").IsRequired();
        row.Property(x => x.PlanKey).HasColumnName("plan_key").IsRequired();
        row.Property(x => x.IsUnlimited).HasColumnName("is_unlimited");
        row.Property(x => x.TrafficGb).HasColumnName("traffic_gb");
        row.Property(x => x.TrafficBytes).HasColumnName("traffic_bytes");
        row.Property(x => x.DurationDays).HasColumnName("duration_days");
        row.Property(x => x.Quantity).HasColumnName("quantity");
        row.Property(x => x.UnitToman).HasColumnName("unit_toman");
        row.Property(x => x.AcceptedAtUtc).HasColumnName("accepted_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SealedAtUtc).HasColumnName("sealed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.FundedAtUtc).HasColumnName("funded_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.SettledAtUtc).HasColumnName("settled_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.StoppedAtUtc).HasColumnName("stopped_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => new { x.BotId, x.BuyerId, x.AcceptedAtUtc }).HasDatabaseName("ix_opo_bot_id_buyer_id_accepted_at");
    }
}

/// <summary>Maps users.db/OwnedPurchaseItems to app.owned_purchase_items.</summary>
/// <remarks>One-based item evidence retained with the owned order. A message receipt is not payment proof.</remarks>
internal sealed class OwnedPurchaseItemMapping : IEntityTypeConfiguration<OwnedPurchaseItem>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for owned_purchase_items.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<OwnedPurchaseItem> row)
    {
        row.ToTable("owned_purchase_items");
        row.HasKey(x => new { x.OrderId, x.Position });
        row.Ignore(x => x.OperationKey);
        row.Property(x => x.OrderId).HasColumnName("order_id").IsRequired().ValueGeneratedNever();
        row.Property(x => x.Position).HasColumnName("position").ValueGeneratedNever();
        row.Property(x => x.Result).HasColumnName("result");
        row.Property(x => x.SendStartedAtUtc).HasColumnName("send_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.MessageId).HasColumnName("message_id");
    }
}

/// <summary>Maps users.db/ColleagueTrialGrants to app.colleague_trial_grants.</summary>
/// <remarks>Daily grant for a colleague. Keep paid fallback evidence distinct from the free reservation.</remarks>
internal sealed class ColleagueTrialGrantRowMapping : IEntityTypeConfiguration<ColleagueTrialGrantRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for colleague_trial_grants.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<ColleagueTrialGrantRow> row)
    {
        row.ToTable("colleague_trial_grants");
        row.HasKey(x => x.Id);
        row.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.BotId).HasColumnName("bot_id");
        row.Property(x => x.ServiceKey).HasColumnName("service_key");
        row.Property(x => x.DeliveryRequestKey).HasColumnName("delivery_request_key");
        row.Property(x => x.OperationKey).HasColumnName("operation_key");
        row.Property(x => x.GrantDateIran).HasColumnName("grant_date_iran").HasConversion(StorageConversions.IranDay);
        row.Property(x => x.FreeCreationStarted).HasColumnName("free_creation_started").HasDefaultValueSql("false").ValueGeneratedNever();
        row.Property(x => x.State).HasColumnName("state");
        row.Property(x => x.PaidQuoteToman).HasColumnName("paid_quote_toman");
        row.Property(x => x.PaidCreationState).HasColumnName("paid_creation_state");
        row.Property(x => x.PaidRefundRecordedAtUtc).HasColumnName("paid_refund_recorded_at_utc_ticks")
            .HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ConsumedAtUtc).HasColumnName("consumed_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.ReleasedAtUtc).HasColumnName("released_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.HasIndex(x => x.DeliveryRequestKey).HasDatabaseName("ux_trial_delivery_request_key").IsUnique();
        row.HasIndex(x => x.OperationKey).HasDatabaseName("ux_trial_operation_key").IsUnique();
        row.HasIndex(x => new { x.PaidCreationState, x.PaidRefundRecordedAtUtc, x.CreatedAtUtc })
            .HasDatabaseName("ix_trial_paid_creation_state_paid_refund_recorded_at_created_at");
        row.HasIndex(x => new { x.TelegramUserId, x.GrantDateIran, x.State }).HasDatabaseName("ix_trial_user_grant_date_iran_state");
    }
}

/// <summary>Maps users.db/XuiV3CreationOperations to app.xui_creation_operations.</summary>
/// <remarks>Frozen creation attempt. Preserve prior authorization and panel evidence without replay.</remarks>
internal sealed class XuiV3CreationOperationRowMapping : IEntityTypeConfiguration<XuiV3CreationOperationRow>
{
    /// <summary>Configures the PostgreSQL keys, columns and constraints for xui_creation_operations.</summary>
    /// <param name="row">Required model builder for this entity in the app schema.</param>
    /// <remarks>Model metadata only; no rows are seeded or reconciled.</remarks>
    public void Configure(EntityTypeBuilder<XuiV3CreationOperationRow> row)
    {
        row.ToTable("xui_creation_operations");
        row.HasKey(x => x.OperationKey);
        row.Property(x => x.OperationKey).HasColumnName("operation_key").ValueGeneratedNever();
        row.Property(x => x.PanelKey).HasColumnName("panel_key");
        row.Property(x => x.TelegramUserId).HasColumnName("telegram_user_id");
        row.Property(x => x.ClientJson).HasColumnName("client_json");
        row.Property(x => x.InboundIdsJson).HasColumnName("inbound_ids_json");
        row.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AppliedAtUtc).HasColumnName("applied_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.BusinessParametersJson).HasColumnName("business_parameters_json");
        row.Property(x => x.InboxSequence).HasColumnName("inbox_sequence");
        row.Property(x => x.Outcome).HasColumnName("outcome").HasDefaultValueSql("0").ValueGeneratedNever();
        row.Property(x => x.PostStartedAtUtc).HasColumnName("post_started_at_utc_ticks").HasConversion(StorageConversions.UtcTicks);
        row.Property(x => x.AuthorizedByKey).HasColumnName("authorized_by_key");
        row.Property(x => x.VerifiedPanelUuid).HasColumnName("verified_panel_uuid");
        row.HasIndex(x => x.InboxSequence).HasDatabaseName("ix_xc_inbox_sequence");
        row.HasIndex(x => new { x.TelegramUserId, x.CreatedAtUtc }).HasDatabaseName("ix_xc_user_created_at");
    }
}
