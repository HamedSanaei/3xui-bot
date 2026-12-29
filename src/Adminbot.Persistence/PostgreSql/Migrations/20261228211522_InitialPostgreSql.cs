using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Adminbot.Persistence.PostgreSql.Migrations
{
    /// <summary>Creates the first PostgreSQL schema for profiles, workflows and the operational outbox.</summary>
    /// <remarks>
    /// Empty database only. No SQLite history, account, payment, wallet, configuration or notification backfill.
    /// Keep the independent global and legacy identities, tenant keys, partial locks and signed amounts.
    /// See docs/architecture/postgresql for table origins, retention and logical relationships.
    /// </remarks>
    public partial class InitialPostgreSql : Migration
    {
        /// <summary>Creates app tables and indexes without importing or replaying any prior business operation.</summary>
        /// <param name="migrationBuilder">Npgsql builder for the dedicated PostgreSQL migration history.</param>
        /// <remarks>Only disposable broadcast pages cascade. Owned purchase evidence restricts parent deletion.</remarks>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "app");

            migrationBuilder.CreateTable(
                name: "atlas_pay_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    merchant_order_ref = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    provider_order_id = table.Column<int>(type: "integer", nullable: true),
                    tracking_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_start_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    card_number_masked = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    base_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    total_amount_toman = table.Column<long>(type: "bigint", nullable: true),
                    actual_received_amount_toman = table.Column<long>(type: "bigint", nullable: true),
                    provider_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    requires_manual_delivery = table.Column<bool>(type: "boolean", nullable: false),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    tel_msg_id = table.Column<int>(type: "integer", nullable: true),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_purpose = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    tenant_owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    creation_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'ambiguous'", collation: "C"),
                    creation_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    creation_attempted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    creation_resolved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    creation_error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_inquiry_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    next_inquiry_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    inquiry_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    settlement_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'pending'", collation: "C"),
                    settlement_attempt_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    settlement_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_error_logged_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    success_logged_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    payment_deadline_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    reconciliation_exhausted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    reconciliation_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'active'", collation: "C"),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    is_provisionally_approved = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    provider_confirmed_after_provisional_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    webhook_event = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    webhook_processed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    webhook_provider_timestamp_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    webhook_received_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_atlas_pay_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bot_instances",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    brand_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    channel_ids_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    support_account = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    logger_channel = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    backup_channel = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ios_tutorial_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    android_tutorial_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    windows_tutorial_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_price_markup_percent = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    tenant_welcome_text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_mandatory_join_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    tenant_channel_ids_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_card_payment_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    tenant_card_number = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_card_holder_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_hoosh_pay_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    tenant_now_payments_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    tenant_tutorials_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_tetraminator_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    tenant_unique_pay_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    telegram_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    tenant_creation_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_store_number = table.Column<int>(type: "integer", nullable: true),
                    tenant_atlas_pay_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    tenant_owner_notification_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_premium_ui_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    tenant_customer_wallet_approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    tenant_customer_wallet_approved_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    tenant_customer_wallet_approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    tenant_customer_wallet_approved_owner_id = table.Column<long>(type: "bigint", nullable: true),
                    tenant_customer_wallet_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    tenant_customer_wallet_owner_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    tenant_pricing_mode = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'percent'", collation: "C"),
                    tenant_normal_price_per_gb_toman = table.Column<long>(type: "bigint", nullable: true),
                    tenant_normal_price_per_day_toman = table.Column<long>(type: "bigint", nullable: true),
                    tenant_national_price_per_gb_toman = table.Column<long>(type: "bigint", nullable: true),
                    tenant_unlimited_plan_prices_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_public_channel_posts_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bot_instances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bot_user_states",
                schema: "app",
                columns: table => new
                {
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    selected_country = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    selected_period = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    flow = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_step = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    total_gb_text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    config_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    sub_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    config_price_text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_free_acc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    payment_method = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    account_counter = table.Column<int>(type: "integer", nullable: false),
                    pending_account_count = table.Column<int>(type: "integer", nullable: false),
                    pending_user_comment = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_free_national_acc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    last_free_normal_acc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    renew_target_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    renewal_session_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    renewal_service_resolution_mode = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    purchase_session_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    owner_store_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    pending_receipt_order_db_id = table.Column<int>(type: "integer", nullable: true),
                    owner_discount_draft_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    renewal_discount_selection_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    purchase_discount_quote_id = table.Column<int>(type: "integer", nullable: true),
                    owner_pricing_draft_json = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bot_user_states", x => new { x.bot_id, x.telegram_user_id });
                });

            migrationBuilder.CreateTable(
                name: "broadcast_jobs",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    origin_message_id = table.Column<int>(type: "integer", nullable: false),
                    status_identity = table.Column<long>(type: "bigint", nullable: false),
                    sender_identity = table.Column<long>(type: "bigint", nullable: false),
                    text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    source_chat = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    source_message_id = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    send_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    not_before_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    position_retries = table.Column<int>(type: "integer", nullable: false),
                    uncertain = table.Column<int>(type: "integer", nullable: false),
                    summary_uncertain = table.Column<bool>(type: "boolean", nullable: false),
                    admin_chat_id = table.Column<long>(type: "bigint", nullable: false),
                    status_message_id = table.Column<int>(type: "integer", nullable: false),
                    requested_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    total = table.Column<int>(type: "integer", nullable: false),
                    processed = table.Column<int>(type: "integer", nullable: false),
                    sent = table.Column<int>(type: "integer", nullable: false),
                    blocked = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    retry_attempts = table.Column<int>(type: "integer", nullable: false),
                    markdown_fallback_sent = table.Column<int>(type: "integer", nullable: false),
                    is_forward = table.Column<bool>(type: "boolean", nullable: false),
                    status_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    sender_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    last_error_code = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_broadcast_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "colleague_trial_grants",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    service_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    delivery_request_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    grant_date_iran = table.Column<DateOnly>(type: "date", nullable: false),
                    free_creation_started = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    state = table.Column<int>(type: "integer", nullable: false),
                    paid_quote_toman = table.Column<long>(type: "bigint", nullable: true),
                    paid_creation_state = table.Column<int>(type: "integer", nullable: false),
                    paid_refund_recorded_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    consumed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    released_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_colleague_trial_grants", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cookies",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    session_cookie = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    expiration_date = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cookies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "daily_reminder_receipts",
                schema: "app",
                columns: table => new
                {
                    iran_day = table.Column<int>(type: "integer", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    client_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_reminder_receipts", x => new { x.iran_day, x.bot_id, x.user_id, x.client_id });
                });

            migrationBuilder.CreateTable(
                name: "database_backup_state",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false),
                    requested = table.Column<long>(type: "bigint", nullable: false),
                    covered = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    channel_id = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_database_backup_state", x => x.id);
                    table.CheckConstraint("ck_database_backup_state", "id = 1");
                });

            migrationBuilder.CreateTable(
                name: "gozargah_site_sync_events",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    buyer_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    previous_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    sub_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    sub_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    operation = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    site_order_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    retry_count = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    request_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    response_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    succeeded_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gozargah_site_sync_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "hoosh_pay_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    order_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    invoice_uid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    payable_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    merchant_credit_toman = table.Column<long>(type: "bigint", nullable: false),
                    fee_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    fee_percent = table.Column<decimal>(type: "numeric", nullable: false),
                    fee_mode = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tracking_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_request_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_response_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_ipn_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ipn_callback_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    return_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    tel_msg_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_purpose = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'wallet_charge'", collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    tenant_owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    is_provisionally_approved = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    provider_confirmed_after_provisional_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_hoosh_pay_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "legacy_user_states",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    selected_country = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    selected_period = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    flow = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_step = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    total_gb_text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    config_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    sub_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    config_price_text = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    config_price = table.Column<long>(type: "bigint", nullable: false),
                    last_free_acc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    payment_method = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    account_counter = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    pending_account_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    pending_user_comment = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_free_national_acc_ticks = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    last_free_normal_acc_ticks = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    purchase_session_id = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_legacy_user_states", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "owned_purchase_orders",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    buyer_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    panel_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    site_wallet = table.Column<bool>(type: "boolean", nullable: false),
                    service_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    service_name = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    plan_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    is_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    traffic_gb = table.Column<int>(type: "integer", nullable: false),
                    traffic_bytes = table.Column<long>(type: "bigint", nullable: false),
                    duration_days = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    unit_toman = table.Column<long>(type: "bigint", nullable: false),
                    accepted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    sealed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    funded_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    stopped_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_owned_purchase_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "payment_settlement_notifications",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    notification_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    provider = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    provider_payment_id = table.Column<int>(type: "integer", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    message_text = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'pending'", collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_settlement_notifications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "referral_payment_events",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    referral_relationship_id = table.Column<long>(type: "bigint", nullable: false),
                    source_payment_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    provider = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    payment_type = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    provider_payment_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    referred_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    referrer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    source_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    is_first_eligible_payment = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    source_settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_referral_payment_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "referral_relationships",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    referrer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    referred_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    attribution_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    referral_code = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_referral_relationships", x => x.id);
                    table.CheckConstraint("ck_referral_relationships", "referrer_telegram_user_id <> referred_telegram_user_id");
                });

            migrationBuilder.CreateTable(
                name: "referral_rewards",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    referral_payment_event_id = table.Column<long>(type: "bigint", nullable: false),
                    referral_relationship_id = table.Column<long>(type: "bigint", nullable: false),
                    source_payment_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    beneficiary_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    referrer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    referred_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    reward_kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    reward_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    source_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    reward_percent_snapshot = table.Column<decimal>(type: "numeric", nullable: false),
                    minimum_reward_toman_snapshot = table.Column<long>(type: "bigint", nullable: false),
                    maximum_reward_toman_snapshot = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    wallet_mutation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    wallet_ledger_entry_id = table.Column<int>(type: "integer", nullable: true),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    applied_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    notified_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_referral_rewards", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "release_notice_receipts",
                schema: "app",
                columns: table => new
                {
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    version_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_release_notice_receipts", x => new { x.bot_id, x.telegram_user_id, x.version_key });
                });

            migrationBuilder.CreateTable(
                name: "site_wallet_debit_operations",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    before_balance = table.Column<long>(type: "bigint", nullable: false),
                    after_balance = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_site_wallet_debit_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "swapino_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    order_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    parent_order_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    root_order_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    attempt_no = table.Column<int>(type: "integer", nullable: false),
                    result = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_request_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_response_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_ipn_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    ipn_callback_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    success_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    cancel_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    base_currency = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    base_amount = table.Column<decimal>(type: "numeric", nullable: false),
                    pay_currency = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    invoice_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    invoice_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    parent_payment_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    pay_address = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payin_hash = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payout_hash = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    outcome_currency = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    outcome_amount = table.Column<decimal>(type: "numeric", nullable: false),
                    actually_paid = table.Column<decimal>(type: "numeric", nullable: false),
                    actually_paid_at_fiat = table.Column<decimal>(type: "numeric", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    tel_msg_id = table.Column<long>(type: "bigint", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_purpose = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'wallet_charge'", collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    tenant_owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_swapino_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_endpoint_alert_receipts",
                schema: "app",
                columns: table => new
                {
                    incident_key = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_endpoint_alert_receipts", x => x.incident_key);
                });

            migrationBuilder.CreateTable(
                name: "telegram_endpoint_alerts",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    incident_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_bot_id = table.Column<long>(type: "bigint", nullable: false),
                    destination_chat_id = table.Column<long>(type: "bigint", nullable: true),
                    category = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    migration_state = table.Column<int>(type: "integer", nullable: false),
                    desired_endpoint = table.Column<int>(type: "integer", nullable: false),
                    effective_endpoint = table.Column<int>(type: "integer", nullable: false),
                    generation = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    claim_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    send_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    send_deadline_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    error_category = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_endpoint_alerts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_endpoint_history",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_bot_id = table.Column<long>(type: "bigint", nullable: false),
                    operation_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    actor_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    from_desired_endpoint = table.Column<int>(type: "integer", nullable: false),
                    to_desired_endpoint = table.Column<int>(type: "integer", nullable: false),
                    from_effective_endpoint = table.Column<int>(type: "integer", nullable: false),
                    to_effective_endpoint = table.Column<int>(type: "integer", nullable: false),
                    migration_state = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    outcome = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_endpoint_history", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_endpoint_states",
                schema: "app",
                columns: table => new
                {
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_bot_id = table.Column<long>(type: "bigint", nullable: false),
                    desired_endpoint = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    effective_endpoint = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    migration_state = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    generation = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "1"),
                    revision = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    control_revision = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    auto_failover_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    last_successful_health_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_health_check_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_failure_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_failure_category = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_migration_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    cloud_reuse_eligible_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    consecutive_successes = table.Column<int>(type: "integer", nullable: false),
                    operation_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    actor_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    trigger = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    migration_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    logout_attempted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    logout_endpoint = table.Column<int>(type: "integer", nullable: true),
                    logout_acknowledged_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    recovery_attempts = table.Column<int>(type: "integer", nullable: false),
                    outage_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_outage_notified_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_endpoint_states", x => new { x.bot_id, x.telegram_bot_id });
                });

            migrationBuilder.CreateTable(
                name: "telegram_log_outbox",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    delivery_kind = table.Column<int>(type: "integer", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    logger_channel_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    backup_channel_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    message = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    status = table.Column<int>(type: "integer", nullable: false),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_log_outbox", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_update_inbox",
                schema: "app",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    update_id = table.Column<int>(type: "integer", nullable: false),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    update_type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payload = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    accepted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    failure_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    review_reference = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reviewed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    reviewed_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_telegram_update_inbox", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "tenant_card_provisional_operations",
                schema: "app",
                columns: table => new
                {
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    id = table.Column<int>(type: "integer", nullable: false),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    order_ref = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    step = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    disabled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    reset_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    re_disabled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    zeroed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    quota_written_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    proven_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    evidence_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    final_expiry_time_ms = table.Column<long>(type: "bigint", nullable: true),
                    final_quota_bytes = table.Column<long>(type: "bigint", nullable: true),
                    finalization_effective_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_mutation_stage = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_proven_step = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    mutation_pending = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    reviewed_recovery_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_card_provisional_operations", x => x.operation_key);
                });

            migrationBuilder.CreateTable(
                name: "tenant_card_provisional_reviews",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    actor_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    binding_hash = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    snapshot_hash = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    expected_inbound_ids_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    resume_step = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    original_reason = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    evidence_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    outcome_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    expires_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    authorized_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_card_provisional_reviews", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_customer_blocks",
                schema: "app",
                columns: table => new
                {
                    tenant_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    customer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    receipt_id = table.Column<int>(type: "integer", nullable: false),
                    blocked_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    blocked_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_customer_blocks", x => new { x.tenant_bot_id, x.customer_telegram_user_id });
                });

            migrationBuilder.CreateTable(
                name: "tenant_debt_transfers",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_debt_transfers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_discount_codes",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    code = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    scope = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    fixed_amount_toman = table.Column<long>(type: "bigint", nullable: true),
                    percent = table.Column<int>(type: "integer", nullable: true),
                    max_discount_toman = table.Column<long>(type: "bigint", nullable: true),
                    minimum_order_toman = table.Column<long>(type: "bigint", nullable: false),
                    max_uses = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_discount_codes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_discount_quotes",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    customer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    message_id = table.Column<int>(type: "integer", nullable: true),
                    selection_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    code_id = table.Column<int>(type: "integer", nullable: true),
                    code_updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    gross_toman = table.Column<long>(type: "bigint", nullable: false),
                    base_cost_toman = table.Column<long>(type: "bigint", nullable: false),
                    discount_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    net_toman = table.Column<long>(type: "bigint", nullable: false),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    selected_provider = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    state = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    expires_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    admitted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_discount_quotes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_discount_redemptions",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code_id = table.Column<int>(type: "integer", nullable: false),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    reserved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    consumed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    released_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_discount_redemptions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_ledger_entries",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    order_ref = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    sale_price_toman = table.Column<long>(type: "bigint", nullable: false),
                    base_cost_toman = table.Column<long>(type: "bigint", nullable: false),
                    profit_toman = table.Column<long>(type: "bigint", nullable: false),
                    owner_balance_before = table.Column<long>(type: "bigint", nullable: true),
                    owner_balance_after = table.Column<long>(type: "bigint", nullable: true),
                    description = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_ledger_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_manual_payment_receipts",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    order_ref = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_chat_id = table.Column<long>(type: "bigint", nullable: false),
                    photo_file_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reviewer_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    rejected_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    final_confirmed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_manual_payment_receipts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_manual_receipt_notifications",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    receipt_id = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_manual_receipt_notifications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_order_notifications",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    send_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_order_notifications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_orders",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    account_count = table.Column<int>(type: "integer", nullable: false),
                    base_cost_toman = table.Column<long>(type: "bigint", nullable: false),
                    created_account_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_account_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    created_sub_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_chat_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_first_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_last_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    customer_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    duration_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    fulfilled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    fulfillment_source = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    hoosh_pay_invoice_uid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    hoosh_pay_payment_info_id = table.Column<int>(type: "integer", nullable: true),
                    is_fulfilled = table.Column<bool>(type: "boolean", nullable: false),
                    is_owner_credited = table.Column<bool>(type: "boolean", nullable: false),
                    manual_receipt_id = table.Column<int>(type: "integer", nullable: true),
                    now_payments_payment_info_id = table.Column<int>(type: "integer", nullable: true),
                    order_ref = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    owner_balance_after = table.Column<long>(type: "bigint", nullable: true),
                    owner_balance_before = table.Column<long>(type: "bigint", nullable: true),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    owner_wallet_delta = table.Column<long>(type: "bigint", nullable: false),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    payment_provider = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    profit_toman = table.Column<long>(type: "bigint", nullable: false),
                    sale_price_toman = table.Column<long>(type: "bigint", nullable: false),
                    service_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    traffic_gb = table.Column<int>(type: "integer", nullable: true),
                    unlimited_plan_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    user_comment = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    order_kind = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'purchase'", collation: "C"),
                    target_account_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tetraminator_payment_info_id = table.Column<int>(type: "integer", nullable: true),
                    unique_pay_payment_info_id = table.Column<int>(type: "integer", nullable: true),
                    target_account_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    renewal_service_resolution_mode = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    atlas_pay_payment_info_id = table.Column<int>(type: "integer", nullable: true),
                    provisional_account_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    provisional_account_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    provisional_created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_delivery_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'none'", collation: "C"),
                    provisional_error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    provisional_finalized_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_revoked_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_sub_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_wallet_admission_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    customer_wallet_state = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    owner_site_wallet_snapshot_recorded = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    owner_site_balance_before = table.Column<long>(type: "bigint", nullable: true),
                    owner_site_balance_after = table.Column<long>(type: "bigint", nullable: true),
                    original_sale_price_toman = table.Column<long>(type: "bigint", nullable: true),
                    discount_amount_toman = table.Column<long>(type: "bigint", nullable: true),
                    tenant_discount_code_id = table.Column<int>(type: "integer", nullable: true),
                    applied_discount_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    discount_invoice_attempt_state = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    discount_invoice_attempted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_storefront_funding_alert_states",
                schema: "app",
                columns: table => new
                {
                    tenant_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    is_underfunded = table.Column<bool>(type: "boolean", nullable: false),
                    episode_number = table.Column<int>(type: "integer", nullable: false),
                    underfunded_since_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    underfunded_episode_notified_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_customer_attempt_alert_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_observed_bot_balance_toman = table.Column<long>(type: "bigint", nullable: false),
                    last_observed_site_wallet_toman = table.Column<long>(type: "bigint", nullable: true),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_storefront_funding_alert_states", x => x.tenant_bot_id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_storefront_funding_alerts",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    business_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    tenant_bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    kind = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_balance_toman = table.Column<long>(type: "bigint", nullable: false),
                    site_wallet_toman = table.Column<long>(type: "bigint", nullable: true),
                    minimum_site_wallet_toman = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    episode_number = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    send_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_storefront_funding_alerts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tenant_wallet_routes",
                schema: "app",
                columns: table => new
                {
                    tenant_order_id = table.Column<int>(type: "integer", nullable: false),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_wallet_routes", x => x.tenant_order_id);
                });

            migrationBuilder.CreateTable(
                name: "tetraminator_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    order_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    pay_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    payment_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    callback_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    tel_msg_id = table.Column<long>(type: "bigint", nullable: true),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_purpose = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    tenant_owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    raw_request_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_response_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    callback_received = table.Column<bool>(type: "boolean", nullable: false),
                    callback_received_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_inquiry_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    inquiry_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    is_provisionally_approved = table.Column<bool>(type: "boolean", nullable: false),
                    provisional_approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    provider_confirmed_after_provisional_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    gateway_link = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tetraminator_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unique_pay_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    hash_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    ref_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_link = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    base_amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    provider_amount_toman = table.Column<long>(type: "bigint", nullable: true),
                    provider_fee_toman = table.Column<long>(type: "bigint", nullable: true),
                    fee_percent = table.Column<decimal>(type: "numeric", nullable: false),
                    fee_payer = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    currency = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_status = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    is_provider_verified = table.Column<bool>(type: "boolean", nullable: false),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    tel_msg_id = table.Column<long>(type: "bigint", nullable: true),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payment_purpose = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_order_id = table.Column<int>(type: "integer", nullable: true),
                    tenant_owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    raw_request_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    raw_response_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_inquiry_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    next_inquiry_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    inquiry_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    paid_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    settlement_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'pending'", collation: "C"),
                    settlement_attempt_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    settlement_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    balance_before = table.Column<long>(type: "bigint", nullable: true),
                    balance_after = table.Column<long>(type: "bigint", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    error_message = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_error_logged_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    success_logged_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    is_provisionally_approved = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    provisional_approved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    provider_confirmed_after_provisional_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    creation_attempt_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    creation_attempted_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    creation_error_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    creation_resolved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    creation_state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'ambiguous'", collation: "C"),
                    wallet_origin_bot_type = table.Column<string>(type: "text", nullable: true, defaultValueSql: "'owned'", collation: "C"),
                    wallet_origin_telegram_bot_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_unique_pay_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "usage_report_dispatches",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    period_start_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    period_end_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    sent_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usage_report_dispatches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "app",
                columns: table => new
                {
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    first_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    language_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    account_balance_toman = table.Column<long>(type: "bigint", nullable: false),
                    phone_number = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    is_colleague = table.Column<bool>(type: "boolean", nullable: false),
                    is_blocked = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    blocked_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    blocked_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_users", x => x.telegram_user_id);
                });

            migrationBuilder.CreateTable(
                name: "wallet_charge_bonuses",
                schema: "app",
                columns: table => new
                {
                    provider = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    payment_id = table.Column<int>(type: "integer", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    percent = table.Column<int>(type: "integer", nullable: false),
                    principal_toman = table.Column<long>(type: "bigint", nullable: false),
                    bonus_toman = table.Column<long>(type: "bigint", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    provisional_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_charge_bonuses", x => new { x.provider, x.payment_id });
                });

            migrationBuilder.CreateTable(
                name: "wallet_charge_campaigns",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    percent = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_charge_campaigns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "wallet_ledger_entries",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    balance_after = table.Column<long>(type: "bigint", nullable: false),
                    balance_before = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    counterparty_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    direction = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    order_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    owner_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    provider = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reason = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reference_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reference_type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    idempotency_key = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_ledger_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "wallet_operations",
                schema: "app",
                columns: table => new
                {
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    inbox_sequence = table.Column<long>(type: "bigint", nullable: true),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    amount_toman = table.Column<long>(type: "bigint", nullable: false),
                    before_balance = table.Column<long>(type: "bigint", nullable: false),
                    after_balance = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    approval_kind = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    approved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    reconciled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_operations", x => x.operation_key);
                });

            migrationBuilder.CreateTable(
                name: "xui_creation_operations",
                schema: "app",
                columns: table => new
                {
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    panel_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    client_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    inbound_ids_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    applied_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    business_parameters_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    inbox_sequence = table.Column<long>(type: "bigint", nullable: true),
                    outcome = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    post_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    authorized_by_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    verified_panel_uuid = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_xui_creation_operations", x => x.operation_key);
                });

            migrationBuilder.CreateTable(
                name: "xui_link_change_operations",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    panel_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_type = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    message_id = table.Column<int>(type: "integer", nullable: false),
                    client_id = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    page = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    stage = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    old_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    old_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    old_sub_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    new_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    new_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    new_sub_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    snapshot_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    payload_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    identity_committed = table.Column<bool>(type: "boolean", nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    confirmation_expires_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    confirmed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    completed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    site_sync_queued = table.Column<bool>(type: "boolean", nullable: false),
                    success_audit_logged = table.Column<bool>(type: "boolean", nullable: false),
                    success_notification_sent = table.Column<bool>(type: "boolean", nullable: false),
                    inbox_sequence = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_xui_link_change_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "xui_renewal_operations",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    inbox_sequence = table.Column<long>(type: "bigint", nullable: true),
                    operation_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    operation_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tenant_order_ref = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    target_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    target_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    service_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    added_traffic_gb = table.Column<int>(type: "integer", nullable: false),
                    added_traffic_bytes = table.Column<long>(type: "bigint", nullable: false),
                    added_duration_days = table.Column<int>(type: "integer", nullable: false),
                    price_toman = table.Column<long>(type: "bigint", nullable: false),
                    payment_method = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    expected_total_bytes_before = table.Column<long>(type: "bigint", nullable: false),
                    expected_expiry_time_before = table.Column<long>(type: "bigint", nullable: false),
                    target_total_bytes = table.Column<long>(type: "bigint", nullable: false),
                    target_expiry_time = table.Column<long>(type: "bigint", nullable: false),
                    mutation_payload_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    pre_mutation_snapshot_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    normalized_target_email = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    normalized_target_uuid = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    account_lock_key = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    recovery_eligible = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    expected_inbound_ids_json = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    mutation_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    should_reset_traffic = table.Column<bool>(type: "boolean", nullable: false),
                    is_unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    settlement_status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    settlement_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    settled_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    success_log_sent_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reconcile_attempt_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    next_reconcile_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_reconcile_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_comparison_outcome = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_mismatch_summary = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    pre_mutation_observation_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    first_pre_mutation_observed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    recovery_lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    recovery_claim_token = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    manual_review_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    manual_review_notified_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    manual_review_resolved_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    manual_review_resolved_by_telegram_user_id = table.Column<long>(type: "bigint", nullable: true),
                    manual_review_resolution = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_xui_renewal_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "xui_volume_reminder_states",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    panel_key = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    client_id = table.Column<int>(type: "integer", nullable: false),
                    client_created_at = table.Column<long>(type: "bigint", nullable: false),
                    email = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    bot_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    cycle_number = table.Column<long>(type: "bigint", nullable: false),
                    panel_updated_at = table.Column<long>(type: "bigint", nullable: false),
                    total_bytes = table.Column<long>(type: "bigint", nullable: false),
                    used_bytes = table.Column<long>(type: "bigint", nullable: false),
                    last_renewed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    highest_handled_threshold = table.Column<int>(type: "integer", nullable: false),
                    claimed_threshold = table.Column<int>(type: "integer", nullable: true),
                    delivery_status = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    lease_until_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    telegram_message_id = table.Column<int>(type: "integer", nullable: true),
                    last_error = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    last_observed_at_utc_ticks = table.Column<long>(type: "bigint", nullable: false),
                    last_delivered_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_eligibility_code = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    last_eligibility_probe_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    last_eligibility_summary = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    next_eligibility_probe_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_xui_volume_reminder_states", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "zibal_payments",
                schema: "app",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    amount_rial = table.Column<long>(type: "bigint", nullable: false),
                    attempts_remaining = table.Column<int>(type: "integer", nullable: false),
                    callback_url = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at_ticks = table.Column<long>(type: "bigint", nullable: false),
                    is_added_to_balance = table.Column<bool>(type: "boolean", nullable: false),
                    is_expired = table.Column<bool>(type: "boolean", nullable: false),
                    is_paid = table.Column<bool>(type: "boolean", nullable: false),
                    paid_at_ticks = table.Column<long>(type: "bigint", nullable: false),
                    result = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tel_msg_id = table.Column<long>(type: "bigint", nullable: false),
                    telegram_user_id = table.Column<long>(type: "bigint", nullable: false),
                    track_id = table.Column<long>(type: "bigint", nullable: false),
                    bot_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    bot_username = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_zibal_payments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "broadcast_pages",
                schema: "app",
                columns: table => new
                {
                    job_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    page = table.Column<int>(type: "integer", nullable: false),
                    addresses = table.Column<string>(type: "text", nullable: false, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_broadcast_pages", x => new { x.job_id, x.page });
                    table.ForeignKey(
                        name: "FK_broadcast_pages_broadcast_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "app",
                        principalTable: "broadcast_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "owned_purchase_items",
                schema: "app",
                columns: table => new
                {
                    order_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    position = table.Column<int>(type: "integer", nullable: false),
                    result = table.Column<int>(type: "integer", nullable: false),
                    send_started_at_utc_ticks = table.Column<long>(type: "bigint", nullable: true),
                    message_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_owned_purchase_items", x => new { x.order_id, x.position });
                    table.ForeignKey(
                        name: "FK_owned_purchase_items_owned_purchase_orders_order_id",
                        column: x => x.order_id,
                        principalSchema: "app",
                        principalTable: "owned_purchase_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_atlas_bot_id",
                schema: "app",
                table: "atlas_pay_payments",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_atlas_provider_status",
                schema: "app",
                table: "atlas_pay_payments",
                column: "provider_status");

            migrationBuilder.CreateIndex(
                name: "ix_atlas_reconciliation_state_reconciliation_exhausted_at",
                schema: "app",
                table: "atlas_pay_payments",
                columns: new[] { "reconciliation_state", "reconciliation_exhausted_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_atlas_settlement_state_next_inquiry_at",
                schema: "app",
                table: "atlas_pay_payments",
                columns: new[] { "settlement_state", "next_inquiry_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_atlas_tenant_order_id",
                schema: "app",
                table: "atlas_pay_payments",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_atlas_tracking_code",
                schema: "app",
                table: "atlas_pay_payments",
                column: "tracking_code");

            migrationBuilder.CreateIndex(
                name: "ix_atlas_user",
                schema: "app",
                table: "atlas_pay_payments",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_atlas_webhook_received_at_webhook_processed_at",
                schema: "app",
                table: "atlas_pay_payments",
                columns: new[] { "webhook_received_at_utc_ticks", "webhook_processed_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_atlas_merchant_order_ref",
                schema: "app",
                table: "atlas_pay_payments",
                column: "merchant_order_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_atlas_provider_order_id",
                schema: "app",
                table: "atlas_pay_payments",
                column: "provider_order_id",
                unique: true,
                filter: "provider_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bot_owner_user",
                schema: "app",
                table: "bot_instances",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_username",
                schema: "app",
                table: "bot_instances",
                column: "username");

            migrationBuilder.CreateIndex(
                name: "ux_bot_owner_user_tenant_store_number",
                schema: "app",
                table: "bot_instances",
                columns: new[] { "owner_telegram_user_id", "tenant_store_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_bot_telegram_bot_id",
                schema: "app",
                table: "bot_instances",
                column: "telegram_bot_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bus_flow",
                schema: "app",
                table: "bot_user_states",
                column: "flow");

            migrationBuilder.CreateIndex(
                name: "ix_bus_user",
                schema: "app",
                table: "bot_user_states",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_bj_completed_at_not_before",
                schema: "app",
                table: "broadcast_jobs",
                columns: new[] { "completed_at_utc_ticks", "not_before_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_bj_sender_identity_completed_at_created_at",
                schema: "app",
                table: "broadcast_jobs",
                columns: new[] { "sender_identity", "completed_at_utc_ticks", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_bj_status_identity_admin_chat_id_origin_message_id",
                schema: "app",
                table: "broadcast_jobs",
                columns: new[] { "status_identity", "admin_chat_id", "origin_message_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_trial_paid_creation_state_paid_refund_recorded_at_created_at",
                schema: "app",
                table: "colleague_trial_grants",
                columns: new[] { "paid_creation_state", "paid_refund_recorded_at_utc_ticks", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_trial_user_grant_date_iran_state",
                schema: "app",
                table: "colleague_trial_grants",
                columns: new[] { "telegram_user_id", "grant_date_iran", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_trial_delivery_request_key",
                schema: "app",
                table: "colleague_trial_grants",
                column: "delivery_request_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_trial_operation_key",
                schema: "app",
                table: "colleague_trial_grants",
                column: "operation_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_bot_id",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_buyer_user",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "buyer_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_email",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_operation_email_previous_email_uuid_sub_id",
                schema: "app",
                table: "gozargah_site_sync_events",
                columns: new[] { "operation", "email", "previous_email", "uuid", "sub_id" });

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_owner_user",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_status",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_sub_id",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "sub_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_tenant_bot_id",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "tenant_bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_user",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_site_sync_uuid",
                schema: "app",
                table: "gozargah_site_sync_events",
                column: "uuid");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_bot_id",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_chat_id",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "chat_id");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_invoice_uid",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "invoice_uid");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_payment_purpose",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "payment_purpose");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_tenant_order_id",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_tenant_owner_user",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "tenant_owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_hoosh_user",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_hoosh_order_id",
                schema: "app",
                table: "hoosh_pay_payments",
                column: "order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_opo_bot_id_buyer_id_accepted_at",
                schema: "app",
                table: "owned_purchase_orders",
                columns: new[] { "bot_id", "buyer_id", "accepted_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_psn_bot_id",
                schema: "app",
                table: "payment_settlement_notifications",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_psn_status_due_lease",
                schema: "app",
                table: "payment_settlement_notifications",
                columns: new[] { "status", "next_attempt_at_utc_ticks", "lease_until_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_psn_user",
                schema: "app",
                table: "payment_settlement_notifications",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_psn_notification_key",
                schema: "app",
                table: "payment_settlement_notifications",
                column: "notification_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rpe_referral_relationship_id",
                schema: "app",
                table: "referral_payment_events",
                column: "referral_relationship_id");

            migrationBuilder.CreateIndex(
                name: "ix_rpe_status_updated_at",
                schema: "app",
                table: "referral_payment_events",
                columns: new[] { "status", "updated_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_rpe_referred_user_is_first_eligible_payment",
                schema: "app",
                table: "referral_payment_events",
                columns: new[] { "referred_telegram_user_id", "is_first_eligible_payment" },
                unique: true,
                filter: "is_first_eligible_payment IS TRUE");

            migrationBuilder.CreateIndex(
                name: "ux_rpe_source_payment_key",
                schema: "app",
                table: "referral_payment_events",
                column: "source_payment_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rr_attribution_bot_id",
                schema: "app",
                table: "referral_relationships",
                column: "attribution_bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_rr_referrer_user",
                schema: "app",
                table: "referral_relationships",
                column: "referrer_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_rr_referred_user",
                schema: "app",
                table: "referral_relationships",
                column: "referred_telegram_user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rw_beneficiary_user_status",
                schema: "app",
                table: "referral_rewards",
                columns: new[] { "beneficiary_telegram_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_rw_referral_payment_event_id",
                schema: "app",
                table: "referral_rewards",
                column: "referral_payment_event_id");

            migrationBuilder.CreateIndex(
                name: "ix_rw_referral_relationship_id",
                schema: "app",
                table: "referral_rewards",
                column: "referral_relationship_id");

            migrationBuilder.CreateIndex(
                name: "ux_rw_source_payment_key_beneficiary_user_reward_kind",
                schema: "app",
                table: "referral_rewards",
                columns: new[] { "source_payment_key", "beneficiary_telegram_user_id", "reward_kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_rw_wallet_mutation_key",
                schema: "app",
                table: "referral_rewards",
                column: "wallet_mutation_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_site_debit_owner_user_status",
                schema: "app",
                table: "site_wallet_debit_operations",
                columns: new[] { "owner_telegram_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_crypto_bot_id",
                schema: "app",
                table: "swapino_payments",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_chat_id",
                schema: "app",
                table: "swapino_payments",
                column: "chat_id");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_parent_order_id",
                schema: "app",
                table: "swapino_payments",
                column: "parent_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_payment_id",
                schema: "app",
                table: "swapino_payments",
                column: "payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_payment_purpose",
                schema: "app",
                table: "swapino_payments",
                column: "payment_purpose");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_tenant_order_id",
                schema: "app",
                table: "swapino_payments",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_crypto_user",
                schema: "app",
                table: "swapino_payments",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_crypto_order_id",
                schema: "app",
                table: "swapino_payments",
                column: "order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ea_status_due_id",
                schema: "app",
                table: "telegram_endpoint_alerts",
                columns: new[] { "status", "next_attempt_at_utc_ticks", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_ea_status_lease",
                schema: "app",
                table: "telegram_endpoint_alerts",
                columns: new[] { "status", "lease_until_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_ea_incident_key",
                schema: "app",
                table: "telegram_endpoint_alerts",
                column: "incident_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_eh_bot_id_tg_bot_id",
                schema: "app",
                table: "telegram_endpoint_history",
                columns: new[] { "bot_id", "telegram_bot_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_es_migration_state_due",
                schema: "app",
                table: "telegram_endpoint_states",
                columns: new[] { "migration_state", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_log_status_due_priority_id",
                schema: "app",
                table: "telegram_log_outbox",
                columns: new[] { "status", "next_attempt_at_utc_ticks", "priority", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_inbox_bot_id_user_sequence",
                schema: "app",
                table: "telegram_update_inbox",
                columns: new[] { "bot_id", "telegram_user_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_inbox_status_sequence",
                schema: "app",
                table: "telegram_update_inbox",
                columns: new[] { "status", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ux_inbox_bot_id_update_id",
                schema: "app",
                table: "telegram_update_inbox",
                columns: new[] { "bot_id", "update_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tpo_step_updated_at",
                schema: "app",
                table: "tenant_card_provisional_operations",
                columns: new[] { "step", "updated_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_tpo_tenant_order_id",
                schema: "app",
                table: "tenant_card_provisional_operations",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_tpr_status_expires_at",
                schema: "app",
                table: "tenant_card_provisional_reviews",
                columns: new[] { "status", "expires_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_tpr_tenant_order_id_created_at",
                schema: "app",
                table: "tenant_card_provisional_reviews",
                columns: new[] { "tenant_order_id", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_debt_owner_user",
                schema: "app",
                table: "tenant_debt_transfers",
                column: "owner_telegram_user_id",
                unique: true,
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ux_code_tenant_bot_id_code",
                schema: "app",
                table: "tenant_discount_codes",
                columns: new[] { "tenant_bot_id", "code" },
                unique: true,
                filter: "is_deleted IS FALSE");

            migrationBuilder.CreateIndex(
                name: "ix_quote_state_expires_at",
                schema: "app",
                table: "tenant_discount_quotes",
                columns: new[] { "state", "expires_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_quote_tenant_bot_id_customer_user_chat_id_message_id",
                schema: "app",
                table: "tenant_discount_quotes",
                columns: new[] { "tenant_bot_id", "customer_telegram_user_id", "chat_id", "message_id" },
                unique: true,
                filter: "message_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_quote_tenant_order_id",
                schema: "app",
                table: "tenant_discount_quotes",
                column: "tenant_order_id",
                unique: true,
                filter: "tenant_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_redeem_code_id_state",
                schema: "app",
                table: "tenant_discount_redemptions",
                columns: new[] { "code_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ux_redeem_tenant_order_id",
                schema: "app",
                table: "tenant_discount_redemptions",
                column: "tenant_order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tl_customer_user",
                schema: "app",
                table: "tenant_ledger_entries",
                column: "customer_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_tl_owner_user",
                schema: "app",
                table: "tenant_ledger_entries",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_tl_tenant_bot_id",
                schema: "app",
                table: "tenant_ledger_entries",
                column: "tenant_bot_id");

            migrationBuilder.CreateIndex(
                name: "ux_tl_tenant_order_id",
                schema: "app",
                table: "tenant_ledger_entries",
                column: "tenant_order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_receipt_customer_user",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                column: "customer_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_owner_user",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_status",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_tenant_bot_id",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                column: "tenant_bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_tenant_bot_id_customer_user_status",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                columns: new[] { "tenant_bot_id", "customer_telegram_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_receipt_tenant_order_id",
                schema: "app",
                table: "tenant_manual_payment_receipts",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_mrn_lease",
                schema: "app",
                table: "tenant_manual_receipt_notifications",
                column: "lease_until_utc_ticks");

            migrationBuilder.CreateIndex(
                name: "ix_mrn_status_due",
                schema: "app",
                table: "tenant_manual_receipt_notifications",
                columns: new[] { "status", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_mrn_receipt_id",
                schema: "app",
                table: "tenant_manual_receipt_notifications",
                column: "receipt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ton_lease",
                schema: "app",
                table: "tenant_order_notifications",
                column: "lease_until_utc_ticks");

            migrationBuilder.CreateIndex(
                name: "ix_ton_status_delivered_at",
                schema: "app",
                table: "tenant_order_notifications",
                columns: new[] { "status", "delivered_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_ton_status_due",
                schema: "app",
                table: "tenant_order_notifications",
                columns: new[] { "status", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_ton_tenant_order_id_kind",
                schema: "app",
                table: "tenant_order_notifications",
                columns: new[] { "tenant_order_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ord_atlas_pay_payment_info_id",
                schema: "app",
                table: "tenant_orders",
                column: "atlas_pay_payment_info_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_customer_user",
                schema: "app",
                table: "tenant_orders",
                column: "customer_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_hoosh_pay_payment_info_id",
                schema: "app",
                table: "tenant_orders",
                column: "hoosh_pay_payment_info_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_manual_receipt_id",
                schema: "app",
                table: "tenant_orders",
                column: "manual_receipt_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_now_payments_payment_info_id",
                schema: "app",
                table: "tenant_orders",
                column: "now_payments_payment_info_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_order_kind",
                schema: "app",
                table: "tenant_orders",
                column: "order_kind");

            migrationBuilder.CreateIndex(
                name: "ix_ord_owner_user",
                schema: "app",
                table: "tenant_orders",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_provisional_delivery_state_tenant_bot_id",
                schema: "app",
                table: "tenant_orders",
                columns: new[] { "provisional_delivery_state", "tenant_bot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ord_tenant_bot_id",
                schema: "app",
                table: "tenant_orders",
                column: "tenant_bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_tetraminator_payment_info_id",
                schema: "app",
                table: "tenant_orders",
                column: "tetraminator_payment_info_id");

            migrationBuilder.CreateIndex(
                name: "ix_ord_unique_pay_payment_info_id",
                schema: "app",
                table: "tenant_orders",
                column: "unique_pay_payment_info_id");

            migrationBuilder.CreateIndex(
                name: "ux_ord_customer_wallet_admission_key",
                schema: "app",
                table: "tenant_orders",
                column: "customer_wallet_admission_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_ord_order_ref",
                schema: "app",
                table: "tenant_orders",
                column: "order_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fa_lease",
                schema: "app",
                table: "tenant_storefront_funding_alerts",
                column: "lease_until_utc_ticks");

            migrationBuilder.CreateIndex(
                name: "ix_fa_status_delivered_at",
                schema: "app",
                table: "tenant_storefront_funding_alerts",
                columns: new[] { "status", "delivered_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_fa_status_due",
                schema: "app",
                table: "tenant_storefront_funding_alerts",
                columns: new[] { "status", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_fa_tenant_bot_id_created_at",
                schema: "app",
                table: "tenant_storefront_funding_alerts",
                columns: new[] { "tenant_bot_id", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_fa_business_key",
                schema: "app",
                table: "tenant_storefront_funding_alerts",
                column: "business_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tetra_bot_id",
                schema: "app",
                table: "tetraminator_payments",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_tetra_payment_purpose",
                schema: "app",
                table: "tetraminator_payments",
                column: "payment_purpose");

            migrationBuilder.CreateIndex(
                name: "ix_tetra_tenant_order_id",
                schema: "app",
                table: "tetraminator_payments",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_tetra_tenant_owner_user",
                schema: "app",
                table: "tetraminator_payments",
                column: "tenant_owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_tetra_user",
                schema: "app",
                table: "tetraminator_payments",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_tetra_order_id",
                schema: "app",
                table: "tetraminator_payments",
                column: "order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_tetra_pay_id",
                schema: "app",
                table: "tetraminator_payments",
                column: "pay_id",
                unique: true,
                filter: "pay_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_up_bot_id",
                schema: "app",
                table: "unique_pay_payments",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_up_creation_state_next_inquiry_at",
                schema: "app",
                table: "unique_pay_payments",
                columns: new[] { "creation_state", "next_inquiry_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_up_is_added_to_balance_settlement_state_next_inquiry_at",
                schema: "app",
                table: "unique_pay_payments",
                columns: new[] { "is_added_to_balance", "settlement_state", "next_inquiry_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_up_payment_purpose",
                schema: "app",
                table: "unique_pay_payments",
                column: "payment_purpose");

            migrationBuilder.CreateIndex(
                name: "ix_up_tenant_order_id",
                schema: "app",
                table: "unique_pay_payments",
                column: "tenant_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_up_tenant_owner_user",
                schema: "app",
                table: "unique_pay_payments",
                column: "tenant_owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_up_user",
                schema: "app",
                table: "unique_pay_payments",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_up_hash_id",
                schema: "app",
                table: "unique_pay_payments",
                column: "hash_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_up_ref_id",
                schema: "app",
                table: "unique_pay_payments",
                column: "ref_id",
                unique: true,
                filter: "ref_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_report_period_end",
                schema: "app",
                table: "usage_report_dispatches",
                column: "period_end_utc_ticks");

            migrationBuilder.CreateIndex(
                name: "ix_report_status_lease",
                schema: "app",
                table: "usage_report_dispatches",
                columns: new[] { "status", "lease_until_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_report_report_key",
                schema: "app",
                table: "usage_report_dispatches",
                column: "report_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bonus_completed_at_due",
                schema: "app",
                table: "wallet_charge_bonuses",
                columns: new[] { "completed_at_utc_ticks", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_ledger_bot_id",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_created_at",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "created_at_utc_ticks");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_order_id",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "order_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_owner_user",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "owner_telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_user",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_ledger_idempotency_key",
                schema: "app",
                table: "wallet_ledger_entries",
                column: "idempotency_key",
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_wo_inbox_sequence",
                schema: "app",
                table: "wallet_operations",
                column: "inbox_sequence");

            migrationBuilder.CreateIndex(
                name: "ix_wo_reconciled_at_created_at",
                schema: "app",
                table: "wallet_operations",
                columns: new[] { "reconciled_at_utc_ticks", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_wo_user",
                schema: "app",
                table: "wallet_operations",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_xc_inbox_sequence",
                schema: "app",
                table: "xui_creation_operations",
                column: "inbox_sequence");

            migrationBuilder.CreateIndex(
                name: "ix_xc_user_created_at",
                schema: "app",
                table: "xui_creation_operations",
                columns: new[] { "telegram_user_id", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xl_inbox_sequence",
                schema: "app",
                table: "xui_link_change_operations",
                column: "inbox_sequence");

            migrationBuilder.CreateIndex(
                name: "ix_xl_status_due",
                schema: "app",
                table: "xui_link_change_operations",
                columns: new[] { "status", "next_attempt_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xl_user_created_at",
                schema: "app",
                table: "xui_link_change_operations",
                columns: new[] { "telegram_user_id", "created_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_xl_operation_key",
                schema: "app",
                table: "xui_link_change_operations",
                column: "operation_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_xl_panel_key_client_id",
                schema: "app",
                table: "xui_link_change_operations",
                columns: new[] { "panel_key", "client_id" },
                unique: true,
                filter: "status IN ('awaiting_confirmation','processing','recovery_pending','manual_review')");

            migrationBuilder.CreateIndex(
                name: "ix_xr_bot_id",
                schema: "app",
                table: "xui_renewal_operations",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_xr_inbox_sequence",
                schema: "app",
                table: "xui_renewal_operations",
                column: "inbox_sequence");

            migrationBuilder.CreateIndex(
                name: "ix_xr_settlement_status_settlement_started_at",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "settlement_status", "settlement_started_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_status_lease",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "status", "lease_until_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_status_manual_review_notified_at",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "status", "manual_review_notified_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_status_next_reconcile_at_recovery_lease",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "status", "next_reconcile_at_utc_ticks", "recovery_lease_until_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_target_email_status_settlement_status",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "normalized_target_email", "status", "settlement_status" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_target_uuid_status_settlement_status",
                schema: "app",
                table: "xui_renewal_operations",
                columns: new[] { "normalized_target_uuid", "status", "settlement_status" });

            migrationBuilder.CreateIndex(
                name: "ix_xr_user",
                schema: "app",
                table: "xui_renewal_operations",
                column: "telegram_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_xr_account_lock_key",
                schema: "app",
                table: "xui_renewal_operations",
                column: "account_lock_key",
                unique: true,
                filter: "account_lock_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_xr_operation_key",
                schema: "app",
                table: "xui_renewal_operations",
                column: "operation_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_xr_tenant_order_ref",
                schema: "app",
                table: "xui_renewal_operations",
                column: "tenant_order_ref",
                unique: true,
                filter: "tenant_order_ref IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_volume_panel_key_last_observed_at",
                schema: "app",
                table: "xui_volume_reminder_states",
                columns: new[] { "panel_key", "last_observed_at_utc_ticks" });

            migrationBuilder.CreateIndex(
                name: "ux_volume_panel_key_client_id",
                schema: "app",
                table: "xui_volume_reminder_states",
                columns: new[] { "panel_key", "client_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_zibal_bot_id",
                schema: "app",
                table: "zibal_payments",
                column: "bot_id");
        }

        /// <summary>Removes the initial tables in dependency order, destroying any rows in them.</summary>
        /// <param name="migrationBuilder">Npgsql migration builder for a disposable, fenced test database.</param>
        /// <remarks>Not a data rollback procedure. Never downgrade an operational database to recover an older binary.</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "atlas_pay_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "bot_instances",
                schema: "app");

            migrationBuilder.DropTable(
                name: "bot_user_states",
                schema: "app");

            migrationBuilder.DropTable(
                name: "broadcast_pages",
                schema: "app");

            migrationBuilder.DropTable(
                name: "colleague_trial_grants",
                schema: "app");

            migrationBuilder.DropTable(
                name: "cookies",
                schema: "app");

            migrationBuilder.DropTable(
                name: "daily_reminder_receipts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "database_backup_state",
                schema: "app");

            migrationBuilder.DropTable(
                name: "gozargah_site_sync_events",
                schema: "app");

            migrationBuilder.DropTable(
                name: "hoosh_pay_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "legacy_user_states",
                schema: "app");

            migrationBuilder.DropTable(
                name: "owned_purchase_items",
                schema: "app");

            migrationBuilder.DropTable(
                name: "payment_settlement_notifications",
                schema: "app");

            migrationBuilder.DropTable(
                name: "referral_payment_events",
                schema: "app");

            migrationBuilder.DropTable(
                name: "referral_relationships",
                schema: "app");

            migrationBuilder.DropTable(
                name: "referral_rewards",
                schema: "app");

            migrationBuilder.DropTable(
                name: "release_notice_receipts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "site_wallet_debit_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "swapino_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_endpoint_alert_receipts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_endpoint_alerts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_endpoint_history",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_endpoint_states",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_log_outbox",
                schema: "app");

            migrationBuilder.DropTable(
                name: "telegram_update_inbox",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_card_provisional_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_card_provisional_reviews",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_customer_blocks",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_debt_transfers",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_discount_codes",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_discount_quotes",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_discount_redemptions",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_ledger_entries",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_manual_payment_receipts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_manual_receipt_notifications",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_order_notifications",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_orders",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_storefront_funding_alert_states",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_storefront_funding_alerts",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tenant_wallet_routes",
                schema: "app");

            migrationBuilder.DropTable(
                name: "tetraminator_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "unique_pay_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "usage_report_dispatches",
                schema: "app");

            migrationBuilder.DropTable(
                name: "users",
                schema: "app");

            migrationBuilder.DropTable(
                name: "wallet_charge_bonuses",
                schema: "app");

            migrationBuilder.DropTable(
                name: "wallet_charge_campaigns",
                schema: "app");

            migrationBuilder.DropTable(
                name: "wallet_ledger_entries",
                schema: "app");

            migrationBuilder.DropTable(
                name: "wallet_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "xui_creation_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "xui_link_change_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "xui_renewal_operations",
                schema: "app");

            migrationBuilder.DropTable(
                name: "xui_volume_reminder_states",
                schema: "app");

            migrationBuilder.DropTable(
                name: "zibal_payments",
                schema: "app");

            migrationBuilder.DropTable(
                name: "broadcast_jobs",
                schema: "app");

            migrationBuilder.DropTable(
                name: "owned_purchase_orders",
                schema: "app");
        }
    }
}
