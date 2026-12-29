-- PostgreSQL 16+ review model for #22, SQLite baseline 2797ca8. NOT an EF migration.
-- Only run via psql -X -v ON_ERROR_STOP=1 on an empty disposable database.
-- No data or provider history. The transaction always ends in ROLLBACK.
-- Each trailing comment is the exact SQLite field or index name, not a naming heuristic.
BEGIN;
SET LOCAL search_path = pg_catalog;
CREATE SCHEMA app;

-- Identity, routing and conversation

-- Source: credentials.db/Users
CREATE TABLE app.users (
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatID
    username text COLLATE "C", -- Username
    first_name text COLLATE "C", -- FirstName
    last_name text COLLATE "C", -- LastName
    language_code text COLLATE "C", -- LanguageCode
    account_balance_toman bigint NOT NULL, -- AccountBalance
    phone_number text COLLATE "C", -- PhoneNumber
    email text COLLATE "C", -- Email
    is_colleague boolean NOT NULL, -- IsColleague
    is_blocked boolean NOT NULL DEFAULT false, -- IsBlocked
    blocked_at_utc_ticks bigint, -- BlockedAtUtc
    blocked_by_telegram_user_id bigint, -- BlockedByTelegramUserId
    PRIMARY KEY (telegram_user_id)
);

-- Source: users.db/BotInstances
CREATE TABLE app.bot_instances (
    id text COLLATE "C" NOT NULL, -- Id
    username text COLLATE "C", -- Username
    brand_name text COLLATE "C", -- BrandName
    type text COLLATE "C", -- Type
    is_default boolean NOT NULL, -- IsDefault
    enabled boolean NOT NULL, -- Enabled
    owner_telegram_user_id bigint, -- OwnerTelegramUserId
    channel_ids_json text COLLATE "C", -- ChannelIdsJson
    support_account text COLLATE "C", -- SupportAccount
    logger_channel text COLLATE "C", -- LoggerChannel
    backup_channel text COLLATE "C", -- BackupChannel
    ios_tutorial_json text COLLATE "C", -- IosTutorialJson
    android_tutorial_json text COLLATE "C", -- AndroidTutorialJson
    windows_tutorial_json text COLLATE "C", -- WindowsTutorialJson
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    token text COLLATE "C", -- Token
    tenant_price_markup_percent integer NOT NULL DEFAULT 0, -- TenantPriceMarkupPercent
    tenant_welcome_text text COLLATE "C", -- TenantWelcomeText
    tenant_mandatory_join_enabled boolean NOT NULL DEFAULT false, -- TenantMandatoryJoinEnabled
    tenant_channel_ids_json text COLLATE "C", -- TenantChannelIdsJson
    tenant_card_payment_enabled boolean NOT NULL DEFAULT false, -- TenantCardPaymentEnabled
    tenant_card_number text COLLATE "C", -- TenantCardNumber
    tenant_card_holder_name text COLLATE "C", -- TenantCardHolderName
    tenant_hoosh_pay_enabled boolean NOT NULL DEFAULT true, -- TenantHooshPayEnabled
    tenant_now_payments_enabled boolean NOT NULL DEFAULT true, -- TenantNowPaymentsEnabled
    tenant_tutorials_json text COLLATE "C", -- TenantTutorialsJson
    tenant_tetraminator_enabled boolean NOT NULL DEFAULT true, -- TenantTetraminatorEnabled
    tenant_unique_pay_enabled boolean NOT NULL DEFAULT true, -- TenantUniquePayEnabled
    telegram_bot_id bigint, -- TelegramBotId
    tenant_creation_key text COLLATE "C", -- TenantCreationKey
    tenant_store_number integer, -- TenantStoreNumber
    tenant_atlas_pay_enabled boolean NOT NULL DEFAULT true, -- TenantAtlasPayEnabled
    tenant_owner_notification_bot_id text COLLATE "C", -- TenantOwnerNotificationBotId
    tenant_premium_ui_enabled boolean NOT NULL DEFAULT false, -- TenantPremiumUiEnabled
    tenant_customer_wallet_approved_at_utc_ticks bigint, -- TenantCustomerWalletApprovedAtUtc
    tenant_customer_wallet_approved_bot_id bigint, -- TenantCustomerWalletApprovedBotId
    tenant_customer_wallet_approved_by_telegram_user_id bigint, -- TenantCustomerWalletApprovedByTelegramUserId
    tenant_customer_wallet_approved_owner_id bigint, -- TenantCustomerWalletApprovedOwnerId
    tenant_customer_wallet_enabled boolean NOT NULL DEFAULT false, -- TenantCustomerWalletEnabled
    tenant_customer_wallet_owner_enabled boolean NOT NULL DEFAULT false, -- TenantCustomerWalletOwnerEnabled
    tenant_pricing_mode text COLLATE "C" NOT NULL DEFAULT 'percent', -- TenantPricingMode
    tenant_normal_price_per_gb_toman bigint, -- TenantNormalPricePerGbToman
    tenant_normal_price_per_day_toman bigint, -- TenantNormalPricePerDayToman
    tenant_national_price_per_gb_toman bigint, -- TenantNationalPricePerGbToman
    tenant_unlimited_plan_prices_json text COLLATE "C", -- TenantUnlimitedPlanPricesJson
    tenant_public_channel_posts_enabled boolean NOT NULL DEFAULT true, -- TenantPublicChannelPostsEnabled
    PRIMARY KEY (id)
);
CREATE INDEX ix_bot_owner_user ON app.bot_instances (owner_telegram_user_id); -- IX_BotInstances_OwnerTelegramUserId
CREATE UNIQUE INDEX ux_bot_owner_user_tenant_store_number ON app.bot_instances (owner_telegram_user_id, tenant_store_number); -- IX_BotInstances_OwnerTelegramUserId_TenantStoreNumber
CREATE UNIQUE INDEX ux_bot_telegram_bot_id ON app.bot_instances (telegram_bot_id); -- IX_BotInstances_TelegramBotId
CREATE INDEX ix_bot_username ON app.bot_instances (username); -- IX_BotInstances_Username

-- Source: users.db/BotUserStates
CREATE TABLE app.bot_user_states (
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    selected_country text COLLATE "C", -- SelectedCountry
    selected_period text COLLATE "C", -- SelectedPeriod
    type text COLLATE "C", -- Type
    flow text COLLATE "C", -- Flow
    last_step text COLLATE "C", -- LastStep
    total_gb_text text COLLATE "C", -- TotoalGB
    config_link text COLLATE "C", -- ConfigLink
    sub_link text COLLATE "C", -- SubLink
    email text COLLATE "C", -- Email
    config_price_text text COLLATE "C", -- _ConfigPrice
    last_free_acc_ticks bigint NOT NULL, -- LastFreeAcc
    payment_method text COLLATE "C", -- PaymentMethod
    account_counter integer NOT NULL, -- AccountCounter
    pending_account_count integer NOT NULL, -- PendingAccountCount
    pending_user_comment text COLLATE "C", -- PendingUserComment
    last_free_national_acc_ticks bigint NOT NULL, -- LastFreeNationalAcc
    last_free_normal_acc_ticks bigint NOT NULL, -- LastFreeNormalAcc
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    renew_target_uuid text COLLATE "C", -- RenewTargetUuid
    renewal_session_id text COLLATE "C", -- RenewalSessionId
    renewal_service_resolution_mode text COLLATE "C", -- RenewalServiceResolutionMode
    purchase_session_id text COLLATE "C", -- PurchaseSessionId
    owner_store_id text COLLATE "C", -- OwnerStoreId
    pending_receipt_order_db_id integer, -- PendingReceiptOrderDbId
    owner_discount_draft_json text COLLATE "C", -- OwnerDiscountDraftJson
    renewal_discount_selection_json text COLLATE "C", -- RenewalDiscountSelectionJson
    purchase_discount_quote_id integer, -- PurchaseDiscountQuoteId
    owner_pricing_draft_json text COLLATE "C", -- OwnerPricingDraftJson
    PRIMARY KEY (bot_id, telegram_user_id)
);
CREATE INDEX ix_bus_flow ON app.bot_user_states (flow); -- IX_BotUserStates_Flow
CREATE INDEX ix_bus_user ON app.bot_user_states (telegram_user_id); -- IX_BotUserStates_TelegramUserId

-- Source: users.db/Users
CREATE TABLE app.legacy_user_states (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    selected_country text COLLATE "C", -- SelectedCountry
    selected_period text COLLATE "C", -- SelectedPeriod
    type text COLLATE "C", -- Type
    flow text COLLATE "C", -- Flow
    last_step text COLLATE "C", -- LastStep
    total_gb_text text COLLATE "C", -- TotoalGB
    config_link text COLLATE "C", -- ConfigLink
    sub_link text COLLATE "C", -- SubLink
    email text COLLATE "C", -- Email
    config_price_text text COLLATE "C", -- _ConfigPrice
    config_price bigint NOT NULL, -- ConfigPrice
    last_free_acc_ticks bigint NOT NULL, -- LastFreeAcc
    payment_method text COLLATE "C", -- PaymentMethod
    account_counter integer NOT NULL DEFAULT 0, -- AccountCounter
    pending_account_count integer NOT NULL DEFAULT 0, -- PendingAccountCount
    pending_user_comment text COLLATE "C", -- PendingUserComment
    last_free_national_acc_ticks bigint NOT NULL DEFAULT 0, -- LastFreeNationalAcc
    last_free_normal_acc_ticks bigint NOT NULL DEFAULT 0, -- LastFreeNormalAcc
    purchase_session_id text COLLATE "C", -- PurchaseSessionId
    PRIMARY KEY (id)
);

-- Source: users.db/Cookies
CREATE TABLE app.cookies (
    id uuid NOT NULL, -- Id
    url text COLLATE "C", -- Url
    session_cookie text COLLATE "C", -- SessionCookie
    expiration_date text COLLATE "C" NOT NULL, -- ExpirationDate
    PRIMARY KEY (id)
);

-- Source: users.db/ReleaseNoticeReceipts
CREATE TABLE app.release_notice_receipts (
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    version_key text COLLATE "C" NOT NULL, -- VersionKey
    status text COLLATE "C" NOT NULL, -- Status
    PRIMARY KEY (bot_id, telegram_user_id, version_key)
);

-- Wallet and rewards

-- Source: credentials.db/WalletOperations
CREATE TABLE app.wallet_operations (
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    amount_toman bigint NOT NULL, -- AmountToman
    before_balance bigint NOT NULL, -- BeforeBalance
    after_balance bigint NOT NULL, -- AfterBalance
    bot_id text COLLATE "C", -- BotId
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    reconciled_at_utc_ticks bigint, -- ReconciledAtUtc
    approval_kind text COLLATE "C", -- ApprovalKind
    approved_by_telegram_user_id bigint, -- ApprovedByTelegramUserId
    inbox_sequence bigint, -- InboxSequence
    PRIMARY KEY (operation_key)
);
CREATE INDEX ix_wo_inbox_sequence ON app.wallet_operations (inbox_sequence); -- IX_WalletOperations_InboxSequence
CREATE INDEX ix_wo_reconciled_at_created_at ON app.wallet_operations (reconciled_at_utc_ticks, created_at_utc_ticks); -- IX_WalletOperations_ReconciledAtUtc_CreatedAtUtc
CREATE INDEX ix_wo_user ON app.wallet_operations (telegram_user_id); -- IX_WalletOperations_TelegramUserId

-- Source: users.db/WalletLedgerEntries
CREATE TABLE app.wallet_ledger_entries (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    amount_toman bigint NOT NULL, -- AmountToman
    balance_after bigint NOT NULL, -- BalanceAfter
    balance_before bigint NOT NULL, -- BalanceBefore
    bot_id text COLLATE "C", -- BotId
    bot_type text COLLATE "C", -- BotType
    bot_username text COLLATE "C", -- BotUsername
    counterparty_telegram_user_id bigint, -- CounterpartyTelegramUserId
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    description text COLLATE "C", -- Description
    direction text COLLATE "C", -- Direction
    order_id text COLLATE "C", -- OrderId
    owner_telegram_user_id bigint, -- OwnerTelegramUserId
    provider text COLLATE "C", -- Provider
    reason text COLLATE "C", -- Reason
    reference_id text COLLATE "C", -- ReferenceId
    reference_type text COLLATE "C", -- ReferenceType
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    idempotency_key text COLLATE "C", -- IdempotencyKey
    PRIMARY KEY (id)
);
CREATE INDEX ix_ledger_bot_id ON app.wallet_ledger_entries (bot_id); -- IX_WalletLedgerEntries_BotId
CREATE INDEX ix_ledger_created_at ON app.wallet_ledger_entries (created_at_utc_ticks); -- IX_WalletLedgerEntries_CreatedAtUtc
CREATE UNIQUE INDEX ux_ledger_idempotency_key ON app.wallet_ledger_entries (idempotency_key) WHERE idempotency_key IS NOT NULL; -- IX_WalletLedgerEntries_IdempotencyKey
CREATE INDEX ix_ledger_order_id ON app.wallet_ledger_entries (order_id); -- IX_WalletLedgerEntries_OrderId
CREATE INDEX ix_ledger_owner_user ON app.wallet_ledger_entries (owner_telegram_user_id); -- IX_WalletLedgerEntries_OwnerTelegramUserId
CREATE INDEX ix_ledger_user ON app.wallet_ledger_entries (telegram_user_id); -- IX_WalletLedgerEntries_TelegramUserId

-- Source: users.db/SiteWalletDebitOperation
CREATE TABLE app.site_wallet_debit_operations (
    id text COLLATE "C" NOT NULL, -- Id
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    amount_toman bigint NOT NULL, -- AmountToman
    status text COLLATE "C", -- Status
    before_balance bigint NOT NULL, -- BeforeBalance
    after_balance bigint NOT NULL, -- AfterBalance
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_site_debit_owner_user_status ON app.site_wallet_debit_operations (owner_telegram_user_id, status); -- IX_SiteWalletDebitOperation_OwnerTelegramUserId_Status

-- Source: users.db/TenantDebtTransfer
CREATE TABLE app.tenant_debt_transfers (
    id text COLLATE "C" NOT NULL, -- Id
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    amount_toman bigint NOT NULL, -- AmountToman
    status text COLLATE "C", -- Status
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_debt_owner_user ON app.tenant_debt_transfers (owner_telegram_user_id) WHERE status = 'pending'; -- IX_TenantDebtTransfer_OwnerTelegramUserId

-- Source: users.db/WalletChargeBonuses
CREATE TABLE app.wallet_charge_bonuses (
    provider text COLLATE "C" NOT NULL, -- Provider
    payment_id integer NOT NULL, -- PaymentId
    bot_id text COLLATE "C", -- BotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    name text COLLATE "C", -- Name
    percent integer NOT NULL, -- Percent
    principal_toman bigint NOT NULL, -- PrincipalToman
    bonus_toman bigint NOT NULL, -- BonusToman
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    provisional_confirmed boolean NOT NULL, -- ProvisionalConfirmed
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    PRIMARY KEY (provider, payment_id)
);
CREATE INDEX ix_bonus_completed_at_due ON app.wallet_charge_bonuses (completed_at_utc_ticks, next_attempt_at_utc_ticks); -- IX_WalletChargeBonuses_CompletedAtUtc_NextAttemptAtUtc

-- Source: users.db/WalletChargeCampaigns
CREATE TABLE app.wallet_charge_campaigns (
    id integer NOT NULL, -- Id
    name text COLLATE "C", -- Name
    percent integer NOT NULL, -- Percent
    enabled boolean NOT NULL, -- Enabled
    PRIMARY KEY (id)
);

-- Source: users.db/ReferralRelationships
CREATE TABLE app.referral_relationships (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    referrer_telegram_user_id bigint NOT NULL, -- ReferrerTelegramUserId
    referred_telegram_user_id bigint NOT NULL, -- ReferredTelegramUserId
    attribution_bot_id text COLLATE "C" NOT NULL, -- AttributionBotId
    referral_code text COLLATE "C" NOT NULL, -- ReferralCode
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    PRIMARY KEY (id),
    CHECK (referrer_telegram_user_id <> referred_telegram_user_id)
);
CREATE INDEX ix_rr_attribution_bot_id ON app.referral_relationships (attribution_bot_id); -- IX_ReferralRelationships_AttributionBotId
CREATE UNIQUE INDEX ux_rr_referred_user ON app.referral_relationships (referred_telegram_user_id); -- IX_ReferralRelationships_ReferredTelegramUserId
CREATE INDEX ix_rr_referrer_user ON app.referral_relationships (referrer_telegram_user_id); -- IX_ReferralRelationships_ReferrerTelegramUserId

-- Source: users.db/ReferralPaymentEvents
CREATE TABLE app.referral_payment_events (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    referral_relationship_id bigint NOT NULL, -- ReferralRelationshipId
    source_payment_key text COLLATE "C" NOT NULL, -- SourcePaymentKey
    provider text COLLATE "C" NOT NULL, -- Provider
    payment_type text COLLATE "C" NOT NULL, -- PaymentType
    provider_payment_id text COLLATE "C" NOT NULL, -- ProviderPaymentId
    bot_id text COLLATE "C" NOT NULL, -- BotId
    referred_telegram_user_id bigint NOT NULL, -- ReferredTelegramUserId
    referrer_telegram_user_id bigint NOT NULL, -- ReferrerTelegramUserId
    source_amount_toman bigint NOT NULL, -- SourceAmountToman
    is_first_eligible_payment boolean NOT NULL, -- IsFirstEligiblePayment
    status text COLLATE "C" NOT NULL, -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    last_error text COLLATE "C", -- LastError
    source_settled_at_utc_ticks bigint NOT NULL, -- SourceSettledAtUtc
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_rpe_referral_relationship_id ON app.referral_payment_events (referral_relationship_id); -- IX_ReferralPaymentEvents_ReferralRelationshipId
CREATE UNIQUE INDEX ux_rpe_referred_user_is_first_eligible_payment ON app.referral_payment_events (referred_telegram_user_id, is_first_eligible_payment) WHERE is_first_eligible_payment IS TRUE; -- IX_ReferralPaymentEvents_ReferredTelegramUserId_IsFirstEligiblePayment
CREATE UNIQUE INDEX ux_rpe_source_payment_key ON app.referral_payment_events (source_payment_key); -- IX_ReferralPaymentEvents_SourcePaymentKey
CREATE INDEX ix_rpe_status_updated_at ON app.referral_payment_events (status, updated_at_utc_ticks); -- IX_ReferralPaymentEvents_Status_UpdatedAtUtc

-- Source: users.db/ReferralRewards
CREATE TABLE app.referral_rewards (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    referral_payment_event_id bigint NOT NULL, -- ReferralPaymentEventId
    referral_relationship_id bigint NOT NULL, -- ReferralRelationshipId
    source_payment_key text COLLATE "C" NOT NULL, -- SourcePaymentKey
    beneficiary_telegram_user_id bigint NOT NULL, -- BeneficiaryTelegramUserId
    referrer_telegram_user_id bigint NOT NULL, -- ReferrerTelegramUserId
    referred_telegram_user_id bigint NOT NULL, -- ReferredTelegramUserId
    bot_id text COLLATE "C" NOT NULL, -- BotId
    reward_kind text COLLATE "C" NOT NULL, -- RewardKind
    reward_amount_toman bigint NOT NULL, -- RewardAmountToman
    source_amount_toman bigint NOT NULL, -- SourceAmountToman
    reward_percent_snapshot numeric NOT NULL, -- RewardPercentSnapshot
    minimum_reward_toman_snapshot bigint NOT NULL, -- MinimumRewardTomanSnapshot
    maximum_reward_toman_snapshot bigint NOT NULL, -- MaximumRewardTomanSnapshot
    status text COLLATE "C" NOT NULL, -- Status
    wallet_mutation_key text COLLATE "C" NOT NULL, -- WalletMutationKey
    wallet_ledger_entry_id integer, -- WalletLedgerEntryId
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    attempt_count integer NOT NULL, -- AttemptCount
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    applied_at_utc_ticks bigint, -- AppliedAtUtc
    notified_at_utc_ticks bigint, -- NotifiedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_rw_beneficiary_user_status ON app.referral_rewards (beneficiary_telegram_user_id, status); -- IX_ReferralRewards_BeneficiaryTelegramUserId_Status
CREATE INDEX ix_rw_referral_payment_event_id ON app.referral_rewards (referral_payment_event_id); -- IX_ReferralRewards_ReferralPaymentEventId
CREATE INDEX ix_rw_referral_relationship_id ON app.referral_rewards (referral_relationship_id); -- IX_ReferralRewards_ReferralRelationshipId
CREATE UNIQUE INDEX ux_rw_source_payment_key_beneficiary_user_reward_kind ON app.referral_rewards (source_payment_key, beneficiary_telegram_user_id, reward_kind); -- IX_ReferralRewards_SourcePaymentKey_BeneficiaryTelegramUserId_RewardKind
CREATE UNIQUE INDEX ux_rw_wallet_mutation_key ON app.referral_rewards (wallet_mutation_key); -- IX_ReferralRewards_WalletMutationKey

-- Owned and tenant orders

-- Source: users.db/OwnedPurchaseOrders
CREATE TABLE app.owned_purchase_orders (
    id text COLLATE "C" NOT NULL, -- Id
    bot_id text COLLATE "C" NOT NULL, -- BotId
    buyer_id bigint NOT NULL, -- BuyerId
    chat_id bigint NOT NULL, -- ChatId
    panel_key text COLLATE "C" NOT NULL, -- PanelKey
    site_wallet boolean NOT NULL, -- SiteWallet
    service_key text COLLATE "C" NOT NULL, -- ServiceKey
    service_name text COLLATE "C" NOT NULL, -- ServiceName
    plan_key text COLLATE "C" NOT NULL, -- PlanKey
    is_unlimited boolean NOT NULL, -- IsUnlimited
    traffic_gb integer NOT NULL, -- TrafficGb
    traffic_bytes bigint NOT NULL, -- TrafficBytes
    duration_days integer NOT NULL, -- DurationDays
    quantity integer NOT NULL, -- Quantity
    unit_toman bigint NOT NULL, -- UnitToman
    accepted_at_utc_ticks bigint NOT NULL, -- AcceptedAtUtc
    sealed_at_utc_ticks bigint, -- SealedAtUtc
    funded_at_utc_ticks bigint, -- FundedAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    stopped_at_utc_ticks bigint, -- StoppedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_opo_bot_id_buyer_id_accepted_at ON app.owned_purchase_orders (bot_id, buyer_id, accepted_at_utc_ticks); -- IX_OwnedPurchaseOrders_BotId_BuyerId_AcceptedAtUtc

-- Source: users.db/OwnedPurchaseItems
CREATE TABLE app.owned_purchase_items (
    order_id text COLLATE "C" NOT NULL, -- OrderId
    position integer NOT NULL, -- Position
    result integer NOT NULL, -- Result
    send_started_at_utc_ticks bigint, -- SendStartedAtUtc
    message_id integer, -- MessageId
    PRIMARY KEY (order_id, position),
    FOREIGN KEY (order_id) REFERENCES app.owned_purchase_orders (id) ON DELETE RESTRICT
);

-- Source: users.db/TenantBotOrders
CREATE TABLE app.tenant_orders (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    account_count integer NOT NULL, -- AccountCount
    base_cost_toman bigint NOT NULL, -- BaseCostToman
    created_account_email text COLLATE "C", -- CreatedAccountEmail
    created_account_json text COLLATE "C", -- CreatedAccountJson
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    created_sub_link text COLLATE "C", -- CreatedSubLink
    customer_chat_id bigint NOT NULL, -- CustomerChatId
    customer_first_name text COLLATE "C", -- CustomerFirstName
    customer_last_name text COLLATE "C", -- CustomerLastName
    customer_telegram_user_id bigint NOT NULL, -- CustomerTelegramUserId
    customer_username text COLLATE "C", -- CustomerUsername
    duration_key text COLLATE "C", -- DurationKey
    error_message text COLLATE "C", -- ErrorMessage
    fulfilled_at_utc_ticks bigint, -- FulfilledAtUtc
    fulfillment_source text COLLATE "C", -- FulfillmentSource
    hoosh_pay_invoice_uid text COLLATE "C", -- HooshPayInvoiceUid
    hoosh_pay_payment_info_id integer, -- HooshPayPaymentInfoId
    is_fulfilled boolean NOT NULL, -- IsFulfilled
    is_owner_credited boolean NOT NULL, -- IsOwnerCredited
    manual_receipt_id integer, -- ManualReceiptId
    now_payments_payment_info_id integer, -- NowPaymentsPaymentInfoId
    order_ref text COLLATE "C" NOT NULL, -- OrderId
    owner_balance_after bigint, -- OwnerBalanceAfter
    owner_balance_before bigint, -- OwnerBalanceBefore
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    owner_wallet_delta bigint NOT NULL, -- OwnerWalletDelta
    paid_at_utc_ticks bigint, -- PaidAtUtc
    payment_provider text COLLATE "C", -- PaymentProvider
    payment_status text COLLATE "C", -- PaymentStatus
    payment_url text COLLATE "C", -- PaymentUrl
    profit_toman bigint NOT NULL, -- ProfitToman
    sale_price_toman bigint NOT NULL, -- SalePriceToman
    service_key text COLLATE "C", -- ServiceKey
    tenant_bot_id text COLLATE "C", -- TenantBotId
    tenant_bot_username text COLLATE "C", -- TenantBotUsername
    traffic_gb integer, -- TrafficGb
    unlimited_plan_key text COLLATE "C", -- UnlimitedPlanKey
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    user_comment text COLLATE "C", -- UserComment
    order_kind text COLLATE "C" DEFAULT 'purchase', -- OrderKind
    target_account_email text COLLATE "C", -- TargetAccountEmail
    tetraminator_payment_info_id integer, -- TetraminatorPaymentInfoId
    unique_pay_payment_info_id integer, -- UniquePayPaymentInfoId
    target_account_uuid text COLLATE "C", -- TargetAccountUuid
    renewal_service_resolution_mode text COLLATE "C", -- RenewalServiceResolutionMode
    atlas_pay_payment_info_id integer, -- AtlasPayPaymentInfoId
    provisional_account_email text COLLATE "C", -- ProvisionalAccountEmail
    provisional_account_uuid text COLLATE "C", -- ProvisionalAccountUuid
    provisional_created_at_utc_ticks bigint, -- ProvisionalCreatedAtUtc
    provisional_delivered_at_utc_ticks bigint, -- ProvisionalDeliveredAtUtc
    provisional_delivery_state text COLLATE "C" NOT NULL DEFAULT 'none', -- ProvisionalDeliveryState
    provisional_error_code text COLLATE "C", -- ProvisionalErrorCode
    provisional_finalized_at_utc_ticks bigint, -- ProvisionalFinalizedAtUtc
    provisional_revoked_at_utc_ticks bigint, -- ProvisionalRevokedAtUtc
    provisional_sub_id text COLLATE "C", -- ProvisionalSubId
    customer_wallet_admission_key text COLLATE "C", -- CustomerWalletAdmissionKey
    customer_wallet_state text COLLATE "C", -- CustomerWalletState
    owner_site_wallet_snapshot_recorded boolean NOT NULL DEFAULT false, -- OwnerSiteWalletSnapshotRecorded
    owner_site_balance_before bigint, -- OwnerSiteBalanceBefore
    owner_site_balance_after bigint, -- OwnerSiteBalanceAfter
    original_sale_price_toman bigint, -- OriginalSalePriceToman
    discount_amount_toman bigint, -- DiscountAmountToman
    tenant_discount_code_id integer, -- TenantDiscountCodeId
    applied_discount_code text COLLATE "C", -- AppliedDiscountCode
    discount_invoice_attempt_state text COLLATE "C", -- DiscountInvoiceAttemptState
    discount_invoice_attempted_at_utc_ticks bigint, -- DiscountInvoiceAttemptedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_ord_atlas_pay_payment_info_id ON app.tenant_orders (atlas_pay_payment_info_id); -- IX_TenantBotOrders_AtlasPayPaymentInfoId
CREATE INDEX ix_ord_customer_user ON app.tenant_orders (customer_telegram_user_id); -- IX_TenantBotOrders_CustomerTelegramUserId
CREATE UNIQUE INDEX ux_ord_customer_wallet_admission_key ON app.tenant_orders (customer_wallet_admission_key); -- IX_TenantBotOrders_CustomerWalletAdmissionKey
CREATE INDEX ix_ord_hoosh_pay_payment_info_id ON app.tenant_orders (hoosh_pay_payment_info_id); -- IX_TenantBotOrders_HooshPayPaymentInfoId
CREATE INDEX ix_ord_manual_receipt_id ON app.tenant_orders (manual_receipt_id); -- IX_TenantBotOrders_ManualReceiptId
CREATE INDEX ix_ord_now_payments_payment_info_id ON app.tenant_orders (now_payments_payment_info_id); -- IX_TenantBotOrders_NowPaymentsPaymentInfoId
CREATE UNIQUE INDEX ux_ord_order_ref ON app.tenant_orders (order_ref); -- IX_TenantBotOrders_OrderId
CREATE INDEX ix_ord_order_kind ON app.tenant_orders (order_kind); -- IX_TenantBotOrders_OrderKind
CREATE INDEX ix_ord_owner_user ON app.tenant_orders (owner_telegram_user_id); -- IX_TenantBotOrders_OwnerTelegramUserId
CREATE INDEX ix_ord_provisional_delivery_state_tenant_bot_id ON app.tenant_orders (provisional_delivery_state, tenant_bot_id); -- IX_TenantBotOrders_ProvisionalDeliveryState_TenantBotId
CREATE INDEX ix_ord_tenant_bot_id ON app.tenant_orders (tenant_bot_id); -- IX_TenantBotOrders_TenantBotId
CREATE INDEX ix_ord_tetraminator_payment_info_id ON app.tenant_orders (tetraminator_payment_info_id); -- IX_TenantBotOrders_TetraminatorPaymentInfoId
CREATE INDEX ix_ord_unique_pay_payment_info_id ON app.tenant_orders (unique_pay_payment_info_id); -- IX_TenantBotOrders_UniquePayPaymentInfoId

-- Source: users.db/TenantBotLedgerEntries
CREATE TABLE app.tenant_ledger_entries (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_bot_id text COLLATE "C", -- TenantBotId
    tenant_bot_username text COLLATE "C", -- TenantBotUsername
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    order_ref text COLLATE "C", -- OrderId
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    customer_telegram_user_id bigint NOT NULL, -- CustomerTelegramUserId
    sale_price_toman bigint NOT NULL, -- SalePriceToman
    base_cost_toman bigint NOT NULL, -- BaseCostToman
    profit_toman bigint NOT NULL, -- ProfitToman
    owner_balance_before bigint, -- OwnerBalanceBefore
    owner_balance_after bigint, -- OwnerBalanceAfter
    description text COLLATE "C", -- Description
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_tl_customer_user ON app.tenant_ledger_entries (customer_telegram_user_id); -- IX_TenantBotLedgerEntries_CustomerTelegramUserId
CREATE INDEX ix_tl_owner_user ON app.tenant_ledger_entries (owner_telegram_user_id); -- IX_TenantBotLedgerEntries_OwnerTelegramUserId
CREATE INDEX ix_tl_tenant_bot_id ON app.tenant_ledger_entries (tenant_bot_id); -- IX_TenantBotLedgerEntries_TenantBotId
CREATE UNIQUE INDEX ux_tl_tenant_order_id ON app.tenant_ledger_entries (tenant_order_id); -- IX_TenantBotLedgerEntries_TenantBotOrderId

-- Source: users.db/TenantWalletRoute
CREATE TABLE app.tenant_wallet_routes (
    tenant_order_id integer NOT NULL, -- Id
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    amount_toman bigint NOT NULL, -- AmountToman
    source text COLLATE "C", -- Source
    PRIMARY KEY (tenant_order_id)
);

-- Source: users.db/TenantDiscountCodes
CREATE TABLE app.tenant_discount_codes (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_bot_id text COLLATE "C" NOT NULL, -- TenantBotId
    code text COLLATE "C" NOT NULL, -- Code
    kind text COLLATE "C" NOT NULL, -- Kind
    scope text COLLATE "C" NOT NULL, -- Scope
    fixed_amount_toman bigint, -- FixedAmountToman
    percent integer, -- Percent
    max_discount_toman bigint, -- MaxDiscountToman
    minimum_order_toman bigint NOT NULL, -- MinimumOrderToman
    max_uses integer NOT NULL, -- MaxUses
    is_active boolean NOT NULL, -- IsActive
    is_deleted boolean NOT NULL, -- IsDeleted
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_code_tenant_bot_id_code ON app.tenant_discount_codes (tenant_bot_id, code) WHERE is_deleted IS FALSE; -- IX_TenantDiscountCodes_TenantBotId_Code

-- Source: users.db/TenantDiscountQuotes
CREATE TABLE app.tenant_discount_quotes (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_bot_id text COLLATE "C" NOT NULL, -- TenantBotId
    customer_telegram_user_id bigint NOT NULL, -- CustomerTelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    message_id integer, -- MessageId
    selection_key text COLLATE "C" NOT NULL, -- SelectionKey
    code_id integer, -- CodeId
    code_updated_at_utc_ticks bigint, -- CodeUpdatedAtUtc
    gross_toman bigint NOT NULL, -- GrossToman
    base_cost_toman bigint NOT NULL, -- BaseCostToman
    discount_amount_toman bigint NOT NULL, -- DiscountAmountToman
    net_toman bigint NOT NULL, -- NetToman
    tenant_order_id integer, -- OrderId
    selected_provider text COLLATE "C", -- SelectedProvider
    state text COLLATE "C" NOT NULL, -- State
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    expires_at_utc_ticks bigint NOT NULL, -- ExpiresAtUtc
    admitted_at_utc_ticks bigint, -- AdmittedAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_quote_tenant_order_id ON app.tenant_discount_quotes (tenant_order_id) WHERE tenant_order_id IS NOT NULL; -- IX_TenantDiscountQuotes_OrderId
CREATE INDEX ix_quote_state_expires_at ON app.tenant_discount_quotes (state, expires_at_utc_ticks); -- IX_TenantDiscountQuotes_State_ExpiresAtUtc
CREATE UNIQUE INDEX ux_quote_tenant_bot_id_customer_user_chat_id_message_id ON app.tenant_discount_quotes (tenant_bot_id, customer_telegram_user_id, chat_id, message_id) WHERE message_id IS NOT NULL; -- IX_TenantDiscountQuotes_TenantBotId_CustomerTelegramUserId_ChatId_MessageId

-- Source: users.db/TenantDiscountRedemptions
CREATE TABLE app.tenant_discount_redemptions (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    code_id integer NOT NULL, -- CodeId
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    state text COLLATE "C" NOT NULL, -- State
    reserved_at_utc_ticks bigint NOT NULL, -- ReservedAtUtc
    consumed_at_utc_ticks bigint, -- ConsumedAtUtc
    released_at_utc_ticks bigint, -- ReleasedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_redeem_code_id_state ON app.tenant_discount_redemptions (code_id, state); -- IX_TenantDiscountRedemptions_CodeId_State
CREATE UNIQUE INDEX ux_redeem_tenant_order_id ON app.tenant_discount_redemptions (tenant_order_id); -- IX_TenantDiscountRedemptions_TenantBotOrderId

-- Gateway evidence and manual review

-- Source: users.db/AtlasPayPaymentInfos
CREATE TABLE app.atlas_pay_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    merchant_order_ref text COLLATE "C" NOT NULL, -- MerchantOrderRef
    provider_order_id integer, -- ProviderOrderId
    tracking_code text COLLATE "C", -- TrackingCode
    customer_start_link text COLLATE "C", -- CustomerStartLink
    card_number_masked text COLLATE "C", -- CardNumberMasked
    base_amount_toman bigint NOT NULL, -- BaseAmountToman
    total_amount_toman bigint, -- TotalAmountToman
    actual_received_amount_toman bigint, -- ActualReceivedAmountToman
    provider_status text COLLATE "C", -- ProviderStatus
    requires_manual_delivery boolean NOT NULL, -- RequiresManualDelivery
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    tel_msg_id integer, -- TelMsgId
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    payment_purpose text COLLATE "C", -- PaymentPurpose
    tenant_order_id integer, -- TenantBotOrderId
    tenant_owner_telegram_user_id bigint, -- TenantOwnerTelegramUserId
    creation_state text COLLATE "C" NOT NULL DEFAULT 'ambiguous', -- CreationState
    creation_attempt_count integer NOT NULL, -- CreationAttemptCount
    creation_attempted_at_utc_ticks bigint, -- CreationAttemptedAtUtc
    creation_resolved_at_utc_ticks bigint, -- CreationResolvedAtUtc
    creation_error_code text COLLATE "C", -- CreationErrorCode
    last_inquiry_at_utc_ticks bigint, -- LastInquiryAtUtc
    next_inquiry_at_utc_ticks bigint, -- NextInquiryAtUtc
    inquiry_attempt_count integer NOT NULL, -- InquiryAttemptCount
    paid_at_utc_ticks bigint, -- PaidAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    is_added_to_balance boolean NOT NULL, -- IsAddedToBalance
    settlement_state text COLLATE "C" NOT NULL DEFAULT 'pending', -- SettlementState
    settlement_attempt_id text COLLATE "C", -- SettlementAttemptId
    settlement_started_at_utc_ticks bigint, -- SettlementStartedAtUtc
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    error_code text COLLATE "C", -- ErrorCode
    error_message text COLLATE "C", -- ErrorMessage
    last_error_logged_at_utc_ticks bigint, -- LastErrorLoggedAtUtc
    success_logged_at_utc_ticks bigint, -- SuccessLoggedAtUtc
    payment_deadline_at_utc_ticks bigint, -- PaymentDeadlineAtUtc
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    reconciliation_exhausted_at_utc_ticks bigint, -- ReconciliationExhaustedAtUtc
    reconciliation_state text COLLATE "C" NOT NULL DEFAULT 'active', -- ReconciliationState
    wallet_origin_bot_type text COLLATE "C" DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    is_provisionally_approved boolean NOT NULL DEFAULT false, -- IsProvisionallyApproved
    provider_confirmed_after_provisional_at_utc_ticks bigint, -- ProviderConfirmedAfterProvisionalAtUtc
    provisional_approved_at_utc_ticks bigint, -- ProvisionalApprovedAtUtc
    provisional_approved_by_telegram_user_id bigint, -- ProvisionalApprovedByTelegramUserId
    webhook_event text COLLATE "C", -- WebhookEvent
    webhook_processed_at_utc_ticks bigint, -- WebhookProcessedAtUtc
    webhook_provider_timestamp_utc_ticks bigint, -- WebhookProviderTimestampUtc
    webhook_received_at_utc_ticks bigint, -- WebhookReceivedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_atlas_bot_id ON app.atlas_pay_payments (bot_id); -- IX_AtlasPayPaymentInfos_BotId
CREATE UNIQUE INDEX ux_atlas_merchant_order_ref ON app.atlas_pay_payments (merchant_order_ref); -- IX_AtlasPayPaymentInfos_MerchantOrderRef
CREATE UNIQUE INDEX ux_atlas_provider_order_id ON app.atlas_pay_payments (provider_order_id) WHERE provider_order_id IS NOT NULL; -- IX_AtlasPayPaymentInfos_ProviderOrderId
CREATE INDEX ix_atlas_provider_status ON app.atlas_pay_payments (provider_status); -- IX_AtlasPayPaymentInfos_ProviderStatus
CREATE INDEX ix_atlas_reconciliation_state_reconciliation_exhausted_at ON app.atlas_pay_payments (reconciliation_state, reconciliation_exhausted_at_utc_ticks); -- IX_AtlasPayPaymentInfos_ReconciliationState_ReconciliationExhaustedAtUtc
CREATE INDEX ix_atlas_settlement_state_next_inquiry_at ON app.atlas_pay_payments (settlement_state, next_inquiry_at_utc_ticks); -- IX_AtlasPayPaymentInfos_SettlementState_NextInquiryAtUtc
CREATE INDEX ix_atlas_user ON app.atlas_pay_payments (telegram_user_id); -- IX_AtlasPayPaymentInfos_TelegramUserId
CREATE INDEX ix_atlas_tenant_order_id ON app.atlas_pay_payments (tenant_order_id); -- IX_AtlasPayPaymentInfos_TenantBotOrderId
CREATE INDEX ix_atlas_tracking_code ON app.atlas_pay_payments (tracking_code); -- IX_AtlasPayPaymentInfos_TrackingCode
CREATE INDEX ix_atlas_webhook_received_at_webhook_processed_at ON app.atlas_pay_payments (webhook_received_at_utc_ticks, webhook_processed_at_utc_ticks); -- IX_AtlasPayPaymentInfos_WebhookReceivedAtUtc_WebhookProcessedAtUtc

-- Source: users.db/HooshPayPaymentInfos
CREATE TABLE app.hoosh_pay_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    order_id text COLLATE "C" NOT NULL, -- OrderId
    invoice_uid text COLLATE "C", -- InvoiceUid
    payment_url text COLLATE "C", -- PaymentUrl
    amount_toman bigint NOT NULL, -- AmountToman
    payable_amount_toman bigint NOT NULL, -- PayableAmountToman
    merchant_credit_toman bigint NOT NULL, -- MerchantCreditToman
    fee_amount_toman bigint NOT NULL, -- FeeAmountToman
    fee_percent numeric NOT NULL, -- FeePercent
    fee_mode text COLLATE "C", -- FeeMode
    payment_status text COLLATE "C", -- PaymentStatus
    tracking_code text COLLATE "C", -- TrackingCode
    raw_request_json text COLLATE "C", -- RawRequestJson
    raw_response_json text COLLATE "C", -- RawResponseJson
    raw_ipn_json text COLLATE "C", -- RawIpnJson
    ipn_callback_url text COLLATE "C", -- IpnCallbackUrl
    return_url text COLLATE "C", -- ReturnUrl
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    tel_msg_id bigint, -- TelMsgId
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    paid_at_utc_ticks bigint, -- PaidAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    is_added_to_balance boolean NOT NULL, -- IsAddedToBalance
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    error_code text COLLATE "C", -- ErrorCode
    error_message text COLLATE "C", -- ErrorMessage
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    payment_purpose text COLLATE "C" DEFAULT 'wallet_charge', -- PaymentPurpose
    tenant_order_id integer, -- TenantBotOrderId
    tenant_owner_telegram_user_id bigint, -- TenantOwnerTelegramUserId
    is_provisionally_approved boolean NOT NULL DEFAULT false, -- IsProvisionallyApproved
    provider_confirmed_after_provisional_at_utc_ticks bigint, -- ProviderConfirmedAfterProvisionalAtUtc
    provisional_approved_at_utc_ticks bigint, -- ProvisionalApprovedAtUtc
    provisional_approved_by_telegram_user_id bigint, -- ProvisionalApprovedByTelegramUserId
    wallet_origin_bot_type text COLLATE "C" DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    PRIMARY KEY (id)
);
CREATE INDEX ix_hoosh_bot_id ON app.hoosh_pay_payments (bot_id); -- IX_HooshPayPaymentInfos_BotId
CREATE INDEX ix_hoosh_chat_id ON app.hoosh_pay_payments (chat_id); -- IX_HooshPayPaymentInfos_ChatId
CREATE INDEX ix_hoosh_invoice_uid ON app.hoosh_pay_payments (invoice_uid); -- IX_HooshPayPaymentInfos_InvoiceUid
CREATE UNIQUE INDEX ux_hoosh_order_id ON app.hoosh_pay_payments (order_id); -- IX_HooshPayPaymentInfos_OrderId
CREATE INDEX ix_hoosh_payment_purpose ON app.hoosh_pay_payments (payment_purpose); -- IX_HooshPayPaymentInfos_PaymentPurpose
CREATE INDEX ix_hoosh_user ON app.hoosh_pay_payments (telegram_user_id); -- IX_HooshPayPaymentInfos_TelegramUserId
CREATE INDEX ix_hoosh_tenant_order_id ON app.hoosh_pay_payments (tenant_order_id); -- IX_HooshPayPaymentInfos_TenantBotOrderId
CREATE INDEX ix_hoosh_tenant_owner_user ON app.hoosh_pay_payments (tenant_owner_telegram_user_id); -- IX_HooshPayPaymentInfos_TenantOwnerTelegramUserId

-- Source: users.db/SwapinoPaymentInfos
CREATE TABLE app.swapino_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    order_id text COLLATE "C" NOT NULL, -- OrderId
    parent_order_id text COLLATE "C", -- ParentOrderId
    root_order_id text COLLATE "C", -- RootOrderId
    attempt_no integer NOT NULL, -- AttemptNo
    result text COLLATE "C", -- Result
    raw_request_json text COLLATE "C", -- RawRequestJson
    raw_response_json text COLLATE "C", -- RawResponseJson
    raw_ipn_json text COLLATE "C", -- RawIpnJson
    ipn_callback_url text COLLATE "C", -- IpnCallbackUrl
    success_url text COLLATE "C", -- SuccessUrl
    cancel_url text COLLATE "C", -- CancelUrl
    amount_toman bigint NOT NULL, -- AmountToman
    base_currency text COLLATE "C", -- BaseCurrency
    base_amount numeric NOT NULL, -- BaseAmount
    pay_currency text COLLATE "C", -- PayCurrency
    invoice_id text COLLATE "C", -- InvoiceId
    invoice_url text COLLATE "C", -- InvoiceUrl
    payment_id text COLLATE "C", -- PaymentId
    parent_payment_id text COLLATE "C", -- ParentPaymentId
    payment_status text COLLATE "C", -- PaymentStatus
    pay_address text COLLATE "C", -- PayAddress
    payin_hash text COLLATE "C", -- PayinHash
    payout_hash text COLLATE "C", -- PayoutHash
    outcome_currency text COLLATE "C", -- OutcomeCurrency
    outcome_amount numeric NOT NULL, -- OutcomeAmount
    actually_paid numeric NOT NULL, -- ActuallyPaid
    actually_paid_at_fiat numeric NOT NULL, -- ActuallyPaidAtFiat
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    paid_at_utc_ticks bigint, -- PaidAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    is_added_to_balance boolean NOT NULL, -- IsAddedToBalance
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    chat_id bigint NOT NULL, -- ChatId
    tel_msg_id bigint, -- TelMsgId
    error_code text COLLATE "C", -- ErrorCode
    error_message text COLLATE "C", -- ErrorMessage
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    payment_purpose text COLLATE "C" DEFAULT 'wallet_charge', -- PaymentPurpose
    tenant_order_id integer, -- TenantBotOrderId
    tenant_owner_telegram_user_id bigint, -- TenantOwnerTelegramUserId
    wallet_origin_bot_type text COLLATE "C" DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    PRIMARY KEY (id)
);
CREATE INDEX ix_crypto_bot_id ON app.swapino_payments (bot_id); -- IX_SwapinoPaymentInfos_BotId
CREATE INDEX ix_crypto_chat_id ON app.swapino_payments (chat_id); -- IX_SwapinoPaymentInfos_ChatId
CREATE UNIQUE INDEX ux_crypto_order_id ON app.swapino_payments (order_id); -- IX_SwapinoPaymentInfos_OrderId
CREATE INDEX ix_crypto_parent_order_id ON app.swapino_payments (parent_order_id); -- IX_SwapinoPaymentInfos_ParentOrderId
CREATE INDEX ix_crypto_payment_id ON app.swapino_payments (payment_id); -- IX_SwapinoPaymentInfos_PaymentId
CREATE INDEX ix_crypto_payment_purpose ON app.swapino_payments (payment_purpose); -- IX_SwapinoPaymentInfos_PaymentPurpose
CREATE INDEX ix_crypto_user ON app.swapino_payments (telegram_user_id); -- IX_SwapinoPaymentInfos_TelegramUserId
CREATE INDEX ix_crypto_tenant_order_id ON app.swapino_payments (tenant_order_id); -- IX_SwapinoPaymentInfos_TenantBotOrderId

-- Source: users.db/TetraminatorPaymentInfos
CREATE TABLE app.tetraminator_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    order_id text COLLATE "C" NOT NULL, -- OrderId
    pay_id text COLLATE "C", -- PayId
    payment_link text COLLATE "C", -- PaymentLink
    amount_toman bigint NOT NULL, -- AmountToman
    payment_status text COLLATE "C", -- PaymentStatus
    callback_url text COLLATE "C", -- CallbackUrl
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    tel_msg_id bigint, -- TelMsgId
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    payment_purpose text COLLATE "C", -- PaymentPurpose
    tenant_order_id integer, -- TenantBotOrderId
    tenant_owner_telegram_user_id bigint, -- TenantOwnerTelegramUserId
    raw_request_json text COLLATE "C", -- RawRequestJson
    raw_response_json text COLLATE "C", -- RawResponseJson
    callback_received boolean NOT NULL, -- CallbackReceived
    callback_received_at_utc_ticks bigint, -- CallbackReceivedAtUtc
    last_inquiry_at_utc_ticks bigint, -- LastInquiryAtUtc
    inquiry_attempt_count integer NOT NULL, -- InquiryAttemptCount
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    paid_at_utc_ticks bigint, -- PaidAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    is_added_to_balance boolean NOT NULL, -- IsAddedToBalance
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    error_code text COLLATE "C", -- ErrorCode
    error_message text COLLATE "C", -- ErrorMessage
    is_provisionally_approved boolean NOT NULL, -- IsProvisionallyApproved
    provisional_approved_at_utc_ticks bigint, -- ProvisionalApprovedAtUtc
    provisional_approved_by_telegram_user_id bigint, -- ProvisionalApprovedByTelegramUserId
    provider_confirmed_after_provisional_at_utc_ticks bigint, -- ProviderConfirmedAfterProvisionalAtUtc
    wallet_origin_bot_type text COLLATE "C" DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    gateway_link text COLLATE "C", -- GatewayLink
    PRIMARY KEY (id)
);
CREATE INDEX ix_tetra_bot_id ON app.tetraminator_payments (bot_id); -- IX_TetraminatorPaymentInfos_BotId
CREATE UNIQUE INDEX ux_tetra_order_id ON app.tetraminator_payments (order_id); -- IX_TetraminatorPaymentInfos_OrderId
CREATE UNIQUE INDEX ux_tetra_pay_id ON app.tetraminator_payments (pay_id) WHERE pay_id IS NOT NULL; -- IX_TetraminatorPaymentInfos_PayId
CREATE INDEX ix_tetra_payment_purpose ON app.tetraminator_payments (payment_purpose); -- IX_TetraminatorPaymentInfos_PaymentPurpose
CREATE INDEX ix_tetra_user ON app.tetraminator_payments (telegram_user_id); -- IX_TetraminatorPaymentInfos_TelegramUserId
CREATE INDEX ix_tetra_tenant_order_id ON app.tetraminator_payments (tenant_order_id); -- IX_TetraminatorPaymentInfos_TenantBotOrderId
CREATE INDEX ix_tetra_tenant_owner_user ON app.tetraminator_payments (tenant_owner_telegram_user_id); -- IX_TetraminatorPaymentInfos_TenantOwnerTelegramUserId

-- Source: users.db/UniquePayPaymentInfos
CREATE TABLE app.unique_pay_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    hash_id text COLLATE "C" NOT NULL, -- HashId
    ref_id text COLLATE "C", -- RefId
    payment_link text COLLATE "C", -- PaymentLink
    base_amount_toman bigint NOT NULL, -- BaseAmountToman
    provider_amount_toman bigint, -- ProviderAmountToman
    provider_fee_toman bigint, -- ProviderFeeToman
    fee_percent numeric NOT NULL, -- FeePercent
    fee_payer text COLLATE "C", -- FeePayer
    currency text COLLATE "C", -- Currency
    payment_status text COLLATE "C", -- PaymentStatus
    is_provider_verified boolean NOT NULL, -- IsProviderVerified
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    tel_msg_id bigint, -- TelMsgId
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    payment_purpose text COLLATE "C", -- PaymentPurpose
    tenant_order_id integer, -- TenantBotOrderId
    tenant_owner_telegram_user_id bigint, -- TenantOwnerTelegramUserId
    raw_request_json text COLLATE "C", -- RawRequestJson
    raw_response_json text COLLATE "C", -- RawResponseJson
    last_inquiry_at_utc_ticks bigint, -- LastInquiryAtUtc
    next_inquiry_at_utc_ticks bigint, -- NextInquiryAtUtc
    inquiry_attempt_count integer NOT NULL, -- InquiryAttemptCount
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    paid_at_utc_ticks bigint, -- PaidAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    is_added_to_balance boolean NOT NULL, -- IsAddedToBalance
    settlement_state text COLLATE "C" NOT NULL DEFAULT 'pending', -- SettlementState
    settlement_attempt_id text COLLATE "C", -- SettlementAttemptId
    settlement_started_at_utc_ticks bigint, -- SettlementStartedAtUtc
    balance_before bigint, -- BalanceBefore
    balance_after bigint, -- BalanceAfter
    error_code text COLLATE "C", -- ErrorCode
    error_message text COLLATE "C", -- ErrorMessage
    last_error_logged_at_utc_ticks bigint, -- LastErrorLoggedAtUtc
    success_logged_at_utc_ticks bigint, -- SuccessLoggedAtUtc
    is_provisionally_approved boolean NOT NULL DEFAULT false, -- IsProvisionallyApproved
    provisional_approved_at_utc_ticks bigint, -- ProvisionalApprovedAtUtc
    provisional_approved_by_telegram_user_id bigint, -- ProvisionalApprovedByTelegramUserId
    provider_confirmed_after_provisional_at_utc_ticks bigint, -- ProviderConfirmedAfterProvisionalAtUtc
    creation_attempt_count integer NOT NULL DEFAULT 0, -- CreationAttemptCount
    creation_attempted_at_utc_ticks bigint, -- CreationAttemptedAtUtc
    creation_error_code text COLLATE "C", -- CreationErrorCode
    creation_resolved_at_utc_ticks bigint, -- CreationResolvedAtUtc
    creation_state text COLLATE "C" NOT NULL DEFAULT 'ambiguous', -- CreationState
    wallet_origin_bot_type text COLLATE "C" DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    PRIMARY KEY (id)
);
CREATE INDEX ix_up_bot_id ON app.unique_pay_payments (bot_id); -- IX_UniquePayPaymentInfos_BotId
CREATE INDEX ix_up_creation_state_next_inquiry_at ON app.unique_pay_payments (creation_state, next_inquiry_at_utc_ticks); -- IX_UniquePayPaymentInfos_CreationState_NextInquiryAtUtc
CREATE UNIQUE INDEX ux_up_hash_id ON app.unique_pay_payments (hash_id); -- IX_UniquePayPaymentInfos_HashId
CREATE INDEX ix_up_is_added_to_balance_settlement_state_next_inquiry_at ON app.unique_pay_payments (is_added_to_balance, settlement_state, next_inquiry_at_utc_ticks); -- IX_UniquePayPaymentInfos_IsAddedToBalance_SettlementState_NextInquiryAtUtc
CREATE INDEX ix_up_payment_purpose ON app.unique_pay_payments (payment_purpose); -- IX_UniquePayPaymentInfos_PaymentPurpose
CREATE UNIQUE INDEX ux_up_ref_id ON app.unique_pay_payments (ref_id) WHERE ref_id IS NOT NULL; -- IX_UniquePayPaymentInfos_RefId
CREATE INDEX ix_up_user ON app.unique_pay_payments (telegram_user_id); -- IX_UniquePayPaymentInfos_TelegramUserId
CREATE INDEX ix_up_tenant_order_id ON app.unique_pay_payments (tenant_order_id); -- IX_UniquePayPaymentInfos_TenantBotOrderId
CREATE INDEX ix_up_tenant_owner_user ON app.unique_pay_payments (tenant_owner_telegram_user_id); -- IX_UniquePayPaymentInfos_TenantOwnerTelegramUserId

-- Source: users.db/ZibalPaymentInfos
CREATE TABLE app.zibal_payments (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    amount_rial bigint NOT NULL, -- Amount
    attempts_remaining integer NOT NULL, -- AttemptsRemaining
    callback_url text COLLATE "C", -- CallbackUrl
    chat_id bigint NOT NULL, -- ChatId
    created_at_ticks bigint NOT NULL, -- CreatedAt
    is_added_to_balance boolean NOT NULL, -- IsAddedToBallance
    is_expired boolean NOT NULL, -- IsExpired
    is_paid boolean NOT NULL, -- IsPaid
    paid_at_ticks bigint NOT NULL, -- PaidAt
    result text COLLATE "C", -- Result
    tel_msg_id bigint NOT NULL, -- TelMsgId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    track_id bigint NOT NULL, -- TrackId
    bot_id text COLLATE "C", -- BotId
    bot_username text COLLATE "C", -- BotUsername
    PRIMARY KEY (id)
);
CREATE INDEX ix_zibal_bot_id ON app.zibal_payments (bot_id); -- IX_ZibalPaymentInfos_BotId

-- Source: users.db/TenantManualPaymentReceipts
CREATE TABLE app.tenant_manual_payment_receipts (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    order_ref text COLLATE "C", -- OrderId
    tenant_bot_id text COLLATE "C", -- TenantBotId
    tenant_bot_username text COLLATE "C", -- TenantBotUsername
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    customer_telegram_user_id bigint NOT NULL, -- CustomerTelegramUserId
    customer_chat_id bigint NOT NULL, -- CustomerChatId
    photo_file_id text COLLATE "C", -- PhotoFileId
    amount_toman bigint NOT NULL, -- AmountToman
    status text COLLATE "C", -- Status
    reviewer_telegram_user_id bigint, -- ReviewerTelegramUserId
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    approved_at_utc_ticks bigint, -- ApprovedAtUtc
    rejected_at_utc_ticks bigint, -- RejectedAtUtc
    final_confirmed_at_utc_ticks bigint, -- FinalConfirmedAtUtc
    error_message text COLLATE "C", -- ErrorMessage
    PRIMARY KEY (id)
);
CREATE INDEX ix_receipt_customer_user ON app.tenant_manual_payment_receipts (customer_telegram_user_id); -- IX_TenantManualPaymentReceipts_CustomerTelegramUserId
CREATE INDEX ix_receipt_owner_user ON app.tenant_manual_payment_receipts (owner_telegram_user_id); -- IX_TenantManualPaymentReceipts_OwnerTelegramUserId
CREATE INDEX ix_receipt_status ON app.tenant_manual_payment_receipts (status); -- IX_TenantManualPaymentReceipts_Status
CREATE INDEX ix_receipt_tenant_bot_id ON app.tenant_manual_payment_receipts (tenant_bot_id); -- IX_TenantManualPaymentReceipts_TenantBotId
CREATE INDEX ix_receipt_tenant_bot_id_customer_user_status ON app.tenant_manual_payment_receipts (tenant_bot_id, customer_telegram_user_id, status); -- IX_TenantManualPaymentReceipts_TenantBotId_CustomerTelegramUserId_Status
CREATE INDEX ix_receipt_tenant_order_id ON app.tenant_manual_payment_receipts (tenant_order_id); -- IX_TenantManualPaymentReceipts_TenantBotOrderId

-- Source: users.db/TenantCustomerBlocks
CREATE TABLE app.tenant_customer_blocks (
    tenant_bot_id text COLLATE "C" NOT NULL, -- TenantBotId
    customer_telegram_user_id bigint NOT NULL, -- CustomerTelegramUserId
    receipt_id integer NOT NULL, -- ReceiptId
    blocked_by_telegram_user_id bigint NOT NULL, -- BlockedByTelegramUserId
    blocked_at_utc_ticks bigint NOT NULL, -- BlockedAtUtc
    PRIMARY KEY (tenant_bot_id, customer_telegram_user_id)
);

-- Source: users.db/TenantCardProvisionalOperations
CREATE TABLE app.tenant_card_provisional_operations (
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    id integer NOT NULL, -- Id
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    order_ref text COLLATE "C", -- OrderId
    kind text COLLATE "C" NOT NULL, -- Kind
    step text COLLATE "C" NOT NULL, -- Step
    disabled_at_utc_ticks bigint, -- DisabledAtUtc
    reset_at_utc_ticks bigint, -- ResetAtUtc
    re_disabled_at_utc_ticks bigint, -- ReDisabledAtUtc
    zeroed_at_utc_ticks bigint, -- ZeroedAtUtc
    quota_written_at_utc_ticks bigint, -- QuotaWrittenAtUtc
    proven_at_utc_ticks bigint, -- ProvenAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    evidence_json text COLLATE "C", -- EvidenceJson
    error_code text COLLATE "C", -- ErrorCode
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    final_expiry_time_ms bigint, -- FinalExpiryTimeMs
    final_quota_bytes bigint, -- FinalQuotaBytes
    finalization_effective_at_utc_ticks bigint, -- FinalizationEffectiveAtUtc
    last_mutation_stage text COLLATE "C", -- LastMutationStage
    last_proven_step text COLLATE "C", -- LastProvenStep
    mutation_pending boolean NOT NULL DEFAULT false, -- MutationPending
    reviewed_recovery_id bigint, -- ReviewedRecoveryId
    PRIMARY KEY (operation_key)
);
CREATE INDEX ix_tpo_step_updated_at ON app.tenant_card_provisional_operations (step, updated_at_utc_ticks); -- IX_TenantCardProvisionalOperations_Step_UpdatedAtUtc
CREATE INDEX ix_tpo_tenant_order_id ON app.tenant_card_provisional_operations (tenant_order_id); -- IX_TenantCardProvisionalOperations_TenantBotOrderId

-- Source: users.db/TenantCardProvisionalReviews
CREATE TABLE app.tenant_card_provisional_reviews (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    actor_telegram_user_id bigint NOT NULL, -- ActorTelegramUserId
    bot_id text COLLATE "C", -- BotId
    chat_id bigint NOT NULL, -- ChatId
    binding_hash text COLLATE "C" NOT NULL, -- BindingHash
    snapshot_hash text COLLATE "C" NOT NULL, -- SnapshotHash
    expected_inbound_ids_json text COLLATE "C", -- ExpectedInboundIdsJson
    resume_step text COLLATE "C", -- ResumeStep
    original_reason text COLLATE "C", -- OriginalReason
    evidence_json text COLLATE "C", -- EvidenceJson
    status text COLLATE "C", -- Status
    outcome_code text COLLATE "C", -- OutcomeCode
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    expires_at_utc_ticks bigint NOT NULL, -- ExpiresAtUtc
    authorized_at_utc_ticks bigint, -- AuthorizedAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_tpr_status_expires_at ON app.tenant_card_provisional_reviews (status, expires_at_utc_ticks); -- IX_TenantCardProvisionalReviews_Status_ExpiresAtUtc
CREATE INDEX ix_tpr_tenant_order_id_created_at ON app.tenant_card_provisional_reviews (tenant_order_id, created_at_utc_ticks); -- IX_TenantCardProvisionalReviews_TenantBotOrderId_CreatedAtUtc

-- XUI and site sync

-- Source: users.db/ColleagueTrialGrants
CREATE TABLE app.colleague_trial_grants (
    id text COLLATE "C" NOT NULL, -- Id
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    bot_id text COLLATE "C" NOT NULL, -- BotId
    service_key text COLLATE "C" NOT NULL, -- ServiceKey
    delivery_request_key text COLLATE "C" NOT NULL, -- DeliveryRequestKey
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    grant_date_iran date NOT NULL, -- GrantDateIran
    free_creation_started boolean NOT NULL DEFAULT false, -- FreeCreationStarted
    state integer NOT NULL, -- State
    paid_quote_toman bigint, -- PaidQuoteToman
    paid_creation_state integer NOT NULL, -- PaidCreationState
    paid_refund_recorded_at_utc_ticks bigint, -- PaidRefundRecordedAtUtc
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    consumed_at_utc_ticks bigint, -- ConsumedAtUtc
    released_at_utc_ticks bigint, -- ReleasedAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_trial_delivery_request_key ON app.colleague_trial_grants (delivery_request_key); -- IX_ColleagueTrialGrants_DeliveryRequestKey
CREATE UNIQUE INDEX ux_trial_operation_key ON app.colleague_trial_grants (operation_key); -- IX_ColleagueTrialGrants_OperationKey
CREATE INDEX ix_trial_paid_creation_state_paid_refund_recorded_at_created_at ON app.colleague_trial_grants (paid_creation_state, paid_refund_recorded_at_utc_ticks, created_at_utc_ticks); -- IX_ColleagueTrialGrants_PaidCreationState_PaidRefundRecordedAtUtc_CreatedAtUtc
CREATE INDEX ix_trial_user_grant_date_iran_state ON app.colleague_trial_grants (telegram_user_id, grant_date_iran, state); -- IX_ColleagueTrialGrants_TelegramUserId_GrantDateIran_State

-- Source: users.db/XuiV3CreationOperations
CREATE TABLE app.xui_creation_operations (
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    panel_key text COLLATE "C", -- PanelKey
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    client_json text COLLATE "C", -- ClientJson
    inbound_ids_json text COLLATE "C", -- InboundIdsJson
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    applied_at_utc_ticks bigint, -- AppliedAtUtc
    business_parameters_json text COLLATE "C", -- BusinessParametersJson
    inbox_sequence bigint, -- InboxSequence
    outcome integer NOT NULL DEFAULT 0, -- Outcome
    post_started_at_utc_ticks bigint, -- PostStartedAtUtc
    authorized_by_key text COLLATE "C", -- AuthorizedByKey
    verified_panel_uuid text COLLATE "C", -- VerifiedPanelUuid
    PRIMARY KEY (operation_key)
);
CREATE INDEX ix_xc_inbox_sequence ON app.xui_creation_operations (inbox_sequence); -- IX_XuiV3CreationOperations_InboxSequence
CREATE INDEX ix_xc_user_created_at ON app.xui_creation_operations (telegram_user_id, created_at_utc_ticks); -- IX_XuiV3CreationOperations_TelegramUserId_CreatedAtUtc

-- Source: users.db/XuiV3LinkChangeOperations
CREATE TABLE app.xui_link_change_operations (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    panel_key text COLLATE "C" NOT NULL, -- PanelKey
    bot_id text COLLATE "C" NOT NULL, -- BotId
    bot_username text COLLATE "C", -- BotUsername
    bot_type text COLLATE "C", -- BotType
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    message_id integer NOT NULL, -- MessageId
    client_id integer NOT NULL, -- ClientId
    source text COLLATE "C", -- Source
    page integer NOT NULL, -- Page
    status text COLLATE "C" NOT NULL, -- Status
    stage text COLLATE "C", -- Stage
    old_email text COLLATE "C", -- OldEmail
    old_uuid text COLLATE "C", -- OldUuid
    old_sub_id text COLLATE "C", -- OldSubId
    new_email text COLLATE "C", -- NewEmail
    new_uuid text COLLATE "C", -- NewUuid
    new_sub_id text COLLATE "C", -- NewSubId
    snapshot_json text COLLATE "C", -- SnapshotJson
    payload_json text COLLATE "C", -- PayloadJson
    identity_committed boolean NOT NULL, -- IdentityCommitted
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    last_error text COLLATE "C", -- LastError
    confirmation_expires_at_utc_ticks bigint NOT NULL, -- ConfirmationExpiresAtUtc
    confirmed_at_utc_ticks bigint, -- ConfirmedAtUtc
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    site_sync_queued boolean NOT NULL, -- SiteSyncQueued
    success_audit_logged boolean NOT NULL, -- SuccessAuditLogged
    success_notification_sent boolean NOT NULL, -- SuccessNotificationSent
    inbox_sequence bigint, -- InboxSequence
    PRIMARY KEY (id)
);
CREATE INDEX ix_xl_inbox_sequence ON app.xui_link_change_operations (inbox_sequence); -- IX_XuiV3LinkChangeOperations_InboxSequence
CREATE UNIQUE INDEX ux_xl_operation_key ON app.xui_link_change_operations (operation_key); -- IX_XuiV3LinkChangeOperations_OperationKey
CREATE UNIQUE INDEX ux_xl_panel_key_client_id ON app.xui_link_change_operations (panel_key, client_id) WHERE status IN ('awaiting_confirmation','processing','recovery_pending','manual_review'); -- IX_XuiV3LinkChangeOperations_PanelKey_ClientId
CREATE INDEX ix_xl_status_due ON app.xui_link_change_operations (status, next_attempt_at_utc_ticks); -- IX_XuiV3LinkChangeOperations_Status_NextAttemptAtUtc
CREATE INDEX ix_xl_user_created_at ON app.xui_link_change_operations (telegram_user_id, created_at_utc_ticks); -- IX_XuiV3LinkChangeOperations_TelegramUserId_CreatedAtUtc

-- Source: users.db/XuiV3RenewalOperations
CREATE TABLE app.xui_renewal_operations (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    operation_key text COLLATE "C" NOT NULL, -- OperationKey
    operation_id text COLLATE "C" NOT NULL, -- OperationId
    bot_id text COLLATE "C", -- BotId
    tenant_bot_id text COLLATE "C", -- TenantBotId
    tenant_order_ref text COLLATE "C", -- TenantBotOrderId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    target_email text COLLATE "C", -- TargetEmail
    target_uuid text COLLATE "C", -- TargetUuid
    service_key text COLLATE "C", -- ServiceKey
    added_traffic_gb integer NOT NULL, -- AddedTrafficGb
    added_traffic_bytes bigint NOT NULL, -- AddedTrafficBytes
    added_duration_days integer NOT NULL, -- AddedDurationDays
    price_toman bigint NOT NULL, -- PriceToman
    payment_method text COLLATE "C", -- PaymentMethod
    expected_total_bytes_before bigint NOT NULL, -- ExpectedTotalBytesBefore
    expected_expiry_time_before bigint NOT NULL, -- ExpectedExpiryTimeBefore
    target_total_bytes bigint NOT NULL, -- TargetTotalBytes
    target_expiry_time bigint NOT NULL, -- TargetExpiryTime
    mutation_payload_json text COLLATE "C", -- MutationPayloadJson
    should_reset_traffic boolean NOT NULL, -- ShouldResetTraffic
    is_unlimited boolean NOT NULL, -- IsUnlimited
    status text COLLATE "C" NOT NULL, -- Status
    settlement_status text COLLATE "C" NOT NULL, -- SettlementStatus
    settlement_started_at_utc_ticks bigint, -- SettlementStartedAtUtc
    settled_at_utc_ticks bigint, -- SettledAtUtc
    success_log_sent_at_utc_ticks bigint, -- SuccessLogSentAtUtc
    lease_until_utc_ticks bigint NOT NULL, -- LeaseUntilUtc
    claim_token text COLLATE "C", -- ClaimToken
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    last_error text COLLATE "C", -- LastError
    account_lock_key text COLLATE "C", -- AccountLockKey
    expected_inbound_ids_json text COLLATE "C", -- ExpectedInboundIdsJson
    last_reconcile_at_utc_ticks bigint, -- LastReconcileAtUtc
    manual_review_at_utc_ticks bigint, -- ManualReviewAtUtc
    mutation_started_at_utc_ticks bigint, -- MutationStartedAtUtc
    next_reconcile_at_utc_ticks bigint, -- NextReconcileAtUtc
    normalized_target_email text COLLATE "C", -- NormalizedTargetEmail
    normalized_target_uuid text COLLATE "C", -- NormalizedTargetUuid
    reconcile_attempt_count integer NOT NULL DEFAULT 0, -- ReconcileAttemptCount
    recovery_claim_token text COLLATE "C", -- RecoveryClaimToken
    recovery_eligible boolean NOT NULL DEFAULT false, -- RecoveryEligible
    recovery_lease_until_utc_ticks bigint, -- RecoveryLeaseUntilUtc
    first_pre_mutation_observed_at_utc_ticks bigint, -- FirstPreMutationObservedAtUtc
    last_comparison_outcome text COLLATE "C", -- LastComparisonOutcome
    last_mismatch_summary text COLLATE "C", -- LastMismatchSummary
    pre_mutation_observation_count integer NOT NULL DEFAULT 0, -- PreMutationObservationCount
    pre_mutation_snapshot_json text COLLATE "C", -- PreMutationSnapshotJson
    inbox_sequence bigint, -- InboxSequence
    manual_review_notified_at_utc_ticks bigint, -- ManualReviewNotifiedAtUtc
    manual_review_resolution text COLLATE "C", -- ManualReviewResolution
    manual_review_resolved_at_utc_ticks bigint, -- ManualReviewResolvedAtUtc
    manual_review_resolved_by_telegram_user_id bigint, -- ManualReviewResolvedByTelegramUserId
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_xr_account_lock_key ON app.xui_renewal_operations (account_lock_key) WHERE account_lock_key IS NOT NULL; -- IX_XuiV3RenewalOperations_AccountLockKey
CREATE INDEX ix_xr_bot_id ON app.xui_renewal_operations (bot_id); -- IX_XuiV3RenewalOperations_BotId
CREATE INDEX ix_xr_inbox_sequence ON app.xui_renewal_operations (inbox_sequence); -- IX_XuiV3RenewalOperations_InboxSequence
CREATE INDEX ix_xr_target_email_status_settlement_status ON app.xui_renewal_operations (normalized_target_email, status, settlement_status); -- IX_XuiV3RenewalOperations_NormalizedTargetEmail_Status_SettlementStatus
CREATE INDEX ix_xr_target_uuid_status_settlement_status ON app.xui_renewal_operations (normalized_target_uuid, status, settlement_status); -- IX_XuiV3RenewalOperations_NormalizedTargetUuid_Status_SettlementStatus
CREATE UNIQUE INDEX ux_xr_operation_key ON app.xui_renewal_operations (operation_key); -- IX_XuiV3RenewalOperations_OperationKey
CREATE INDEX ix_xr_settlement_status_settlement_started_at ON app.xui_renewal_operations (settlement_status, settlement_started_at_utc_ticks); -- IX_XuiV3RenewalOperations_SettlementStatus_SettlementStartedAtUtc
CREATE INDEX ix_xr_status_lease ON app.xui_renewal_operations (status, lease_until_utc_ticks); -- IX_XuiV3RenewalOperations_Status_LeaseUntilUtc
CREATE INDEX ix_xr_status_manual_review_notified_at ON app.xui_renewal_operations (status, manual_review_notified_at_utc_ticks); -- IX_XuiV3RenewalOperations_Status_ManualReviewNotifiedAtUtc
CREATE INDEX ix_xr_status_next_reconcile_at_recovery_lease ON app.xui_renewal_operations (status, next_reconcile_at_utc_ticks, recovery_lease_until_utc_ticks); -- IX_XuiV3RenewalOperations_Status_NextReconcileAtUtc_RecoveryLeaseUntilUtc
CREATE INDEX ix_xr_user ON app.xui_renewal_operations (telegram_user_id); -- IX_XuiV3RenewalOperations_TelegramUserId
CREATE UNIQUE INDEX ux_xr_tenant_order_ref ON app.xui_renewal_operations (tenant_order_ref) WHERE tenant_order_ref IS NOT NULL; -- IX_XuiV3RenewalOperations_TenantBotOrderId

-- Source: users.db/XuiV3VolumeReminderStates
CREATE TABLE app.xui_volume_reminder_states (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    panel_key text COLLATE "C" NOT NULL, -- PanelKey
    client_id integer NOT NULL, -- ClientId
    client_created_at bigint NOT NULL, -- ClientCreatedAt
    email text COLLATE "C" NOT NULL, -- Email
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    cycle_number bigint NOT NULL, -- CycleNumber
    panel_updated_at bigint NOT NULL, -- PanelUpdatedAt
    total_bytes bigint NOT NULL, -- TotalBytes
    used_bytes bigint NOT NULL, -- UsedBytes
    last_renewed_at_utc_ticks bigint, -- LastRenewedAtUtc
    highest_handled_threshold integer NOT NULL, -- HighestHandledThreshold
    claimed_threshold integer, -- ClaimedThreshold
    delivery_status text COLLATE "C" NOT NULL, -- DeliveryStatus
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    attempt_count integer NOT NULL, -- AttemptCount
    telegram_message_id integer, -- TelegramMessageId
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    last_observed_at_utc_ticks bigint NOT NULL, -- LastObservedAtUtc
    last_delivered_at_utc_ticks bigint, -- LastDeliveredAtUtc
    last_eligibility_code text COLLATE "C", -- LastEligibilityCode
    last_eligibility_probe_at_utc_ticks bigint, -- LastEligibilityProbeAtUtc
    last_eligibility_summary text COLLATE "C", -- LastEligibilitySummary
    next_eligibility_probe_at_utc_ticks bigint, -- NextEligibilityProbeAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_volume_panel_key_client_id ON app.xui_volume_reminder_states (panel_key, client_id); -- IX_XuiV3VolumeReminderStates_PanelKey_ClientId
CREATE INDEX ix_volume_panel_key_last_observed_at ON app.xui_volume_reminder_states (panel_key, last_observed_at_utc_ticks); -- IX_XuiV3VolumeReminderStates_PanelKey_LastObservedAtUtc

-- Source: users.db/DailyReminderReceipts
CREATE TABLE app.daily_reminder_receipts (
    iran_day integer NOT NULL, -- IranDay
    bot_id text COLLATE "C" NOT NULL, -- BotId
    user_id bigint NOT NULL, -- UserId
    client_id integer NOT NULL, -- ClientId
    PRIMARY KEY (iran_day, bot_id, user_id, client_id)
);

-- Source: users.db/GozargahSiteSyncEvents
CREATE TABLE app.gozargah_site_sync_events (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    bot_id text COLLATE "C", -- BotId
    tenant_bot_id text COLLATE "C", -- TenantBotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    owner_telegram_user_id bigint, -- OwnerTelegramUserId
    buyer_telegram_user_id bigint, -- BuyerTelegramUserId
    email text COLLATE "C", -- Email
    previous_email text COLLATE "C", -- PreviousEmail
    uuid text COLLATE "C", -- Uuid
    sub_id text COLLATE "C", -- SubId
    sub_link text COLLATE "C", -- SubLink
    operation text COLLATE "C", -- Operation
    site_order_id text COLLATE "C", -- SiteOrderId
    status text COLLATE "C", -- Status
    retry_count integer NOT NULL, -- RetryCount
    last_error text COLLATE "C", -- LastError
    request_json text COLLATE "C", -- RequestJson
    response_json text COLLATE "C", -- ResponseJson
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint, -- UpdatedAtUtc
    succeeded_at_utc_ticks bigint, -- SucceededAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_site_sync_bot_id ON app.gozargah_site_sync_events (bot_id); -- IX_GozargahSiteSyncEvents_BotId
CREATE INDEX ix_site_sync_buyer_user ON app.gozargah_site_sync_events (buyer_telegram_user_id); -- IX_GozargahSiteSyncEvents_BuyerTelegramUserId
CREATE INDEX ix_site_sync_email ON app.gozargah_site_sync_events (email); -- IX_GozargahSiteSyncEvents_Email
CREATE INDEX ix_site_sync_operation_email_previous_email_uuid_sub_id ON app.gozargah_site_sync_events (operation, email, previous_email, uuid, sub_id); -- IX_GozargahSiteSyncEvents_Operation_Email_PreviousEmail_Uuid_SubId
CREATE INDEX ix_site_sync_owner_user ON app.gozargah_site_sync_events (owner_telegram_user_id); -- IX_GozargahSiteSyncEvents_OwnerTelegramUserId
CREATE INDEX ix_site_sync_status ON app.gozargah_site_sync_events (status); -- IX_GozargahSiteSyncEvents_Status
CREATE INDEX ix_site_sync_sub_id ON app.gozargah_site_sync_events (sub_id); -- IX_GozargahSiteSyncEvents_SubId
CREATE INDEX ix_site_sync_user ON app.gozargah_site_sync_events (telegram_user_id); -- IX_GozargahSiteSyncEvents_TelegramUserId
CREATE INDEX ix_site_sync_tenant_bot_id ON app.gozargah_site_sync_events (tenant_bot_id); -- IX_GozargahSiteSyncEvents_TenantBotId
CREATE INDEX ix_site_sync_uuid ON app.gozargah_site_sync_events (uuid); -- IX_GozargahSiteSyncEvents_Uuid

-- Telegram, scheduling and delivery

-- Source: users.db/TelegramUpdateInbox
CREATE TABLE app.telegram_update_inbox (
    sequence bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Sequence
    bot_id text COLLATE "C" NOT NULL, -- BotId
    update_id integer NOT NULL, -- UpdateId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    update_type text COLLATE "C", -- UpdateType
    payload text COLLATE "C", -- Payload
    status text COLLATE "C" NOT NULL, -- Status
    accepted_at_utc_ticks bigint NOT NULL, -- AcceptedAtUtc
    started_at_utc_ticks bigint, -- StartedAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    failure_code text COLLATE "C", -- FailureCode
    review_reference text COLLATE "C", -- ReviewReference
    reviewed_at_utc_ticks bigint, -- ReviewedAtUtc
    reviewed_by_telegram_user_id bigint, -- ReviewedByTelegramUserId
    PRIMARY KEY (sequence)
);
CREATE INDEX ix_inbox_bot_id_user_sequence ON app.telegram_update_inbox (bot_id, telegram_user_id, sequence); -- IX_TelegramUpdateInbox_BotId_TelegramUserId_Sequence
CREATE UNIQUE INDEX ux_inbox_bot_id_update_id ON app.telegram_update_inbox (bot_id, update_id); -- IX_TelegramUpdateInbox_BotId_UpdateId
CREATE INDEX ix_inbox_status_sequence ON app.telegram_update_inbox (status, sequence); -- IX_TelegramUpdateInbox_Status_Sequence

-- Source: users.db/TelegramEndpointStates
CREATE TABLE app.telegram_endpoint_states (
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_bot_id bigint NOT NULL, -- TelegramBotId
    desired_endpoint integer NOT NULL DEFAULT 0, -- DesiredEndpoint
    effective_endpoint integer NOT NULL DEFAULT 0, -- EffectiveEndpoint
    migration_state integer NOT NULL DEFAULT 0, -- MigrationState
    generation bigint NOT NULL DEFAULT 1, -- Generation
    revision bigint NOT NULL DEFAULT 0, -- Revision (compare-and-swap)
    control_revision bigint NOT NULL DEFAULT 0, -- ControlRevision
    auto_failover_enabled boolean NOT NULL DEFAULT true, -- AutoFailoverEnabled
    last_successful_health_at_utc_ticks bigint, -- LastSuccessfulHealthAtUtc
    last_health_check_at_utc_ticks bigint, -- LastHealthCheckAtUtc
    last_failure_at_utc_ticks bigint, -- LastFailureAtUtc
    last_failure_category text COLLATE "C", -- LastFailureCategory
    last_migration_at_utc_ticks bigint, -- LastMigrationAtUtc
    cloud_reuse_eligible_at_utc_ticks bigint, -- CloudReuseEligibleAtUtc
    consecutive_failures integer NOT NULL, -- ConsecutiveFailures
    consecutive_successes integer NOT NULL, -- ConsecutiveSuccesses
    operation_id text COLLATE "C", -- OperationId
    actor_telegram_user_id bigint, -- ActorTelegramUserId
    trigger text COLLATE "C", -- Trigger
    migration_started_at_utc_ticks bigint, -- MigrationStartedAtUtc
    logout_attempted_at_utc_ticks bigint, -- LogoutAttemptedAtUtc
    logout_endpoint integer, -- LogoutEndpoint
    logout_acknowledged_at_utc_ticks bigint, -- LogoutAcknowledgedAtUtc
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    recovery_attempts integer NOT NULL, -- RecoveryAttempts
    outage_id text COLLATE "C", -- OutageId
    last_outage_notified_at_utc_ticks bigint, -- LastOutageNotifiedAtUtc
    PRIMARY KEY (bot_id, telegram_bot_id)
);
CREATE INDEX ix_es_migration_state_due ON app.telegram_endpoint_states (migration_state, next_attempt_at_utc_ticks); -- IX_TelegramEndpointStates_MigrationState_NextAttemptAtUtc

-- Source: users.db/TelegramEndpointHistory
CREATE TABLE app.telegram_endpoint_history (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_bot_id bigint NOT NULL, -- TelegramBotId
    operation_id text COLLATE "C", -- OperationId
    actor_telegram_user_id bigint, -- ActorTelegramUserId
    from_desired_endpoint integer NOT NULL, -- FromDesiredEndpoint
    to_desired_endpoint integer NOT NULL, -- ToDesiredEndpoint
    from_effective_endpoint integer NOT NULL, -- FromEffectiveEndpoint
    to_effective_endpoint integer NOT NULL, -- ToEffectiveEndpoint
    migration_state integer NOT NULL, -- MigrationState
    reason text COLLATE "C" NOT NULL, -- Reason
    outcome text COLLATE "C" NOT NULL, -- Outcome
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    revision bigint NOT NULL, -- Revision
    PRIMARY KEY (id)
);
CREATE INDEX ix_eh_bot_id_tg_bot_id ON app.telegram_endpoint_history (bot_id, telegram_bot_id, id); -- IX_TelegramEndpointHistory_BotId_TelegramBotId_Id

-- Source: users.db/TelegramEndpointAlerts
CREATE TABLE app.telegram_endpoint_alerts (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    incident_key text COLLATE "C" NOT NULL, -- IncidentKey
    bot_id text COLLATE "C" NOT NULL, -- BotId
    telegram_bot_id bigint NOT NULL, -- TelegramBotId
    destination_chat_id bigint, -- DestinationChatId
    category text COLLATE "C" NOT NULL, -- Category
    migration_state integer NOT NULL, -- MigrationState
    desired_endpoint integer NOT NULL, -- DesiredEndpoint
    effective_endpoint integer NOT NULL, -- EffectiveEndpoint
    generation bigint NOT NULL, -- Generation
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    status integer NOT NULL, -- Status
    claim_id text COLLATE "C", -- ClaimId
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    send_started_at_utc_ticks bigint, -- SendStartedAtUtc
    send_deadline_at_utc_ticks bigint, -- SendDeadlineAtUtc
    attempts integer NOT NULL, -- Attempts
    next_attempt_at_utc_ticks bigint NOT NULL, -- NextAttemptAtUtc
    error_category text COLLATE "C", -- ErrorCategory
    delivered_at_utc_ticks bigint, -- DeliveredAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_ea_incident_key ON app.telegram_endpoint_alerts (incident_key); -- IX_TelegramEndpointAlerts_IncidentKey
CREATE INDEX ix_ea_status_lease ON app.telegram_endpoint_alerts (status, lease_until_utc_ticks); -- IX_TelegramEndpointAlerts_Status_LeaseUntilUtc
CREATE INDEX ix_ea_status_due_id ON app.telegram_endpoint_alerts (status, next_attempt_at_utc_ticks, id); -- IX_TelegramEndpointAlerts_Status_NextAttemptAtUtc_Id

-- Source: users.db/TelegramEndpointAlertReceipts
CREATE TABLE app.telegram_endpoint_alert_receipts (
    incident_key text COLLATE "C" NOT NULL, -- IncidentKey
    PRIMARY KEY (incident_key)
);

-- Source: users.db/BroadcastJobs
CREATE TABLE app.broadcast_jobs (
    id text COLLATE "C" NOT NULL, -- Id
    origin_message_id integer NOT NULL, -- OriginMessageId
    status_identity bigint NOT NULL, -- StatusIdentity
    sender_identity bigint NOT NULL, -- SenderIdentity
    text text COLLATE "C", -- Text
    source_chat text COLLATE "C", -- SourceChat
    source_message_id integer NOT NULL, -- SourceMessageId
    revision bigint NOT NULL, -- Revision (compare-and-swap)
    send_started_at_utc_ticks bigint, -- SendStartedAtUtc
    not_before_utc_ticks bigint NOT NULL, -- NotBeforeUtc
    position_retries integer NOT NULL, -- PositionRetries
    uncertain integer NOT NULL, -- Uncertain
    summary_uncertain boolean NOT NULL, -- SummaryUncertain
    admin_chat_id bigint NOT NULL, -- AdminChatId
    status_message_id integer NOT NULL, -- StatusMessageId
    requested_by_telegram_user_id bigint NOT NULL, -- RequestedByTelegramUserId
    total integer NOT NULL, -- Total
    processed integer NOT NULL, -- Processed
    sent integer NOT NULL, -- Sent
    blocked integer NOT NULL, -- Blocked
    failed integer NOT NULL, -- Failed
    retry_attempts integer NOT NULL, -- RetryAttempts
    markdown_fallback_sent integer NOT NULL, -- MarkdownFallbackSent
    is_forward boolean NOT NULL, -- IsForward
    status_bot_id text COLLATE "C" NOT NULL, -- StatusBotId
    sender_bot_id text COLLATE "C" NOT NULL, -- SenderBotId
    last_error_code integer NOT NULL, -- LastErrorCode
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    completed_at_utc_ticks bigint, -- CompletedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_bj_completed_at_not_before ON app.broadcast_jobs (completed_at_utc_ticks, not_before_utc_ticks); -- IX_BroadcastJobs_CompletedAtUtc_NotBeforeUtc
CREATE INDEX ix_bj_sender_identity_completed_at_created_at ON app.broadcast_jobs (sender_identity, completed_at_utc_ticks, created_at_utc_ticks); -- IX_BroadcastJobs_SenderIdentity_CompletedAtUtc_CreatedAtUtc
CREATE UNIQUE INDEX ux_bj_status_identity_admin_chat_id_origin_message_id ON app.broadcast_jobs (status_identity, admin_chat_id, origin_message_id); -- IX_BroadcastJobs_StatusIdentity_AdminChatId_OriginMessageId

-- Source: users.db/BroadcastPages
CREATE TABLE app.broadcast_pages (
    job_id text COLLATE "C" NOT NULL, -- JobId
    page integer NOT NULL, -- Page
    addresses text COLLATE "C" NOT NULL, -- Addresses
    PRIMARY KEY (job_id, page),
    FOREIGN KEY (job_id) REFERENCES app.broadcast_jobs (id) ON DELETE CASCADE
);

-- Source: users.db/UsageReportDispatches
CREATE TABLE app.usage_report_dispatches (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    report_key text COLLATE "C" NOT NULL, -- ReportKey
    period_start_utc_ticks bigint NOT NULL, -- PeriodStartUtc
    period_end_utc_ticks bigint NOT NULL, -- PeriodEndUtc
    status text COLLATE "C" NOT NULL, -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    last_error text COLLATE "C", -- LastError
    telegram_message_id integer, -- TelegramMessageId
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    sent_at_utc_ticks bigint, -- SentAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_report_period_end ON app.usage_report_dispatches (period_end_utc_ticks); -- IX_UsageReportDispatches_PeriodEndUtc
CREATE UNIQUE INDEX ux_report_report_key ON app.usage_report_dispatches (report_key); -- IX_UsageReportDispatches_ReportKey
CREATE INDEX ix_report_status_lease ON app.usage_report_dispatches (status, lease_until_utc_ticks); -- IX_UsageReportDispatches_Status_LeaseUntilUtc

-- Source: users.db/PaymentSettlementNotifications
CREATE TABLE app.payment_settlement_notifications (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    notification_key text COLLATE "C" NOT NULL, -- NotificationKey
    provider text COLLATE "C" NOT NULL, -- Provider
    provider_payment_id integer NOT NULL, -- ProviderPaymentId
    bot_id text COLLATE "C", -- BotId
    telegram_user_id bigint NOT NULL, -- TelegramUserId
    chat_id bigint NOT NULL, -- ChatId
    amount_toman bigint NOT NULL, -- AmountToman
    message_text text COLLATE "C" NOT NULL, -- MessageText
    status text COLLATE "C" NOT NULL DEFAULT 'pending', -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    claim_token text COLLATE "C", -- ClaimToken
    telegram_message_id integer, -- TelegramMessageId
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    delivered_at_utc_ticks bigint, -- DeliveredAtUtc
    wallet_origin_bot_type text COLLATE "C" NOT NULL DEFAULT 'owned', -- WalletOriginBotType
    wallet_origin_telegram_bot_id bigint, -- WalletOriginTelegramBotId
    PRIMARY KEY (id)
);
CREATE INDEX ix_psn_bot_id ON app.payment_settlement_notifications (bot_id); -- IX_PaymentSettlementNotifications_BotId
CREATE UNIQUE INDEX ux_psn_notification_key ON app.payment_settlement_notifications (notification_key); -- IX_PaymentSettlementNotifications_NotificationKey
CREATE INDEX ix_psn_status_due_lease ON app.payment_settlement_notifications (status, next_attempt_at_utc_ticks, lease_until_utc_ticks); -- IX_PaymentSettlementNotifications_Status_NextAttemptAtUtc_LeaseUntilUtc
CREATE INDEX ix_psn_user ON app.payment_settlement_notifications (telegram_user_id); -- IX_PaymentSettlementNotifications_TelegramUserId

-- Source: users.db/TenantManualReceiptNotifications
CREATE TABLE app.tenant_manual_receipt_notifications (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    receipt_id integer NOT NULL, -- ReceiptId
    status text COLLATE "C" NOT NULL, -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    claim_token text COLLATE "C", -- ClaimToken
    telegram_message_id integer, -- TelegramMessageId
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    delivered_at_utc_ticks bigint, -- DeliveredAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_mrn_lease ON app.tenant_manual_receipt_notifications (lease_until_utc_ticks); -- IX_TenantManualReceiptNotifications_LeaseUntilUtc
CREATE UNIQUE INDEX ux_mrn_receipt_id ON app.tenant_manual_receipt_notifications (receipt_id); -- IX_TenantManualReceiptNotifications_ReceiptId
CREATE INDEX ix_mrn_status_due ON app.tenant_manual_receipt_notifications (status, next_attempt_at_utc_ticks); -- IX_TenantManualReceiptNotifications_Status_NextAttemptAtUtc

-- Source: users.db/TenantOrderNotifications
CREATE TABLE app.tenant_order_notifications (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    tenant_order_id integer NOT NULL, -- TenantBotOrderId
    kind text COLLATE "C" NOT NULL, -- Kind
    status text COLLATE "C" NOT NULL, -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    claim_token text COLLATE "C", -- ClaimToken
    telegram_message_id integer, -- TelegramMessageId
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    delivered_at_utc_ticks bigint, -- DeliveredAtUtc
    send_started_at_utc_ticks bigint, -- SendStartedAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_ton_lease ON app.tenant_order_notifications (lease_until_utc_ticks); -- IX_TenantOrderNotifications_LeaseUntilUtc
CREATE INDEX ix_ton_status_delivered_at ON app.tenant_order_notifications (status, delivered_at_utc_ticks); -- IX_TenantOrderNotifications_Status_DeliveredAtUtc
CREATE INDEX ix_ton_status_due ON app.tenant_order_notifications (status, next_attempt_at_utc_ticks); -- IX_TenantOrderNotifications_Status_NextAttemptAtUtc
CREATE UNIQUE INDEX ux_ton_tenant_order_id_kind ON app.tenant_order_notifications (tenant_order_id, kind); -- IX_TenantOrderNotifications_TenantBotOrderId_Kind

-- Source: users.db/TenantStorefrontFundingAlertStates
CREATE TABLE app.tenant_storefront_funding_alert_states (
    tenant_bot_id text COLLATE "C" NOT NULL, -- TenantBotId
    is_underfunded boolean NOT NULL, -- IsUnderfunded
    episode_number integer NOT NULL, -- EpisodeNumber
    underfunded_since_utc_ticks bigint, -- UnderfundedSinceUtc
    underfunded_episode_notified_at_utc_ticks bigint, -- UnderfundedEpisodeNotifiedAtUtc
    last_customer_attempt_alert_at_utc_ticks bigint, -- LastCustomerAttemptAlertAtUtc
    last_observed_bot_balance_toman bigint NOT NULL, -- LastObservedBotBalanceToman
    last_observed_site_wallet_toman bigint, -- LastObservedSiteWalletToman
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    PRIMARY KEY (tenant_bot_id)
);

-- Source: users.db/TenantStorefrontFundingAlerts
CREATE TABLE app.tenant_storefront_funding_alerts (
    id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    business_key text COLLATE "C" NOT NULL, -- BusinessKey
    tenant_bot_id text COLLATE "C" NOT NULL, -- TenantBotId
    owner_telegram_user_id bigint NOT NULL, -- OwnerTelegramUserId
    tenant_bot_username text COLLATE "C", -- TenantBotUsername
    kind text COLLATE "C" NOT NULL, -- Kind
    bot_balance_toman bigint NOT NULL, -- BotBalanceToman
    site_wallet_toman bigint, -- SiteWalletToman
    minimum_site_wallet_toman bigint NOT NULL, -- MinimumSiteWalletToman
    status text COLLATE "C" NOT NULL, -- Status
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint, -- NextAttemptAtUtc
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    claim_token text COLLATE "C", -- ClaimToken
    telegram_message_id integer, -- TelegramMessageId
    last_error text COLLATE "C", -- LastError
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    updated_at_utc_ticks bigint NOT NULL, -- UpdatedAtUtc
    delivered_at_utc_ticks bigint, -- DeliveredAtUtc
    episode_number integer NOT NULL DEFAULT 0, -- EpisodeNumber
    send_started_at_utc_ticks bigint, -- SendStartedAtUtc
    PRIMARY KEY (id)
);
CREATE UNIQUE INDEX ux_fa_business_key ON app.tenant_storefront_funding_alerts (business_key); -- IX_TenantStorefrontFundingAlerts_BusinessKey
CREATE INDEX ix_fa_lease ON app.tenant_storefront_funding_alerts (lease_until_utc_ticks); -- IX_TenantStorefrontFundingAlerts_LeaseUntilUtc
CREATE INDEX ix_fa_status_delivered_at ON app.tenant_storefront_funding_alerts (status, delivered_at_utc_ticks); -- IX_TenantStorefrontFundingAlerts_Status_DeliveredAtUtc
CREATE INDEX ix_fa_status_due ON app.tenant_storefront_funding_alerts (status, next_attempt_at_utc_ticks); -- IX_TenantStorefrontFundingAlerts_Status_NextAttemptAtUtc
CREATE INDEX ix_fa_tenant_bot_id_created_at ON app.tenant_storefront_funding_alerts (tenant_bot_id, created_at_utc_ticks); -- IX_TenantStorefrontFundingAlerts_TenantBotId_CreatedAtUtc

-- Source: telegram-log-outbox.db/TelegramLogOutbox
CREATE TABLE app.telegram_log_outbox (
    id bigint GENERATED BY DEFAULT AS IDENTITY NOT NULL, -- Id
    created_at_utc_ticks bigint NOT NULL, -- CreatedAtUtc
    priority integer NOT NULL, -- Priority
    delivery_kind integer NOT NULL, -- DeliveryKind
    bot_id text COLLATE "C" NOT NULL, -- BotId
    logger_channel_id text COLLATE "C" NOT NULL, -- LoggerChannelId
    backup_channel_id text COLLATE "C" NOT NULL, -- BackupChannelId
    message text COLLATE "C" NOT NULL, -- Message
    attempt_count integer NOT NULL, -- AttemptCount
    next_attempt_at_utc_ticks bigint NOT NULL, -- NextAttemptAtUtc
    last_error text COLLATE "C", -- LastError
    status integer NOT NULL, -- Status
    lease_until_utc_ticks bigint, -- LeaseUntilUtc
    last_attempt_at_utc_ticks bigint, -- LastAttemptAtUtc
    PRIMARY KEY (id)
);
CREATE INDEX ix_log_status_due_priority_id ON app.telegram_log_outbox (status, next_attempt_at_utc_ticks, priority, id); -- IX_TelegramLogOutbox_Due

-- Source: telegram-log-outbox.db/DatabaseBackupState
CREATE TABLE app.database_backup_state (
    id bigint NOT NULL, -- Id
    requested bigint NOT NULL, -- Requested
    covered bigint NOT NULL, -- Covered
    bot_id text COLLATE "C" NOT NULL, -- BotId
    channel_id text COLLATE "C" NOT NULL, -- ChannelId
    PRIMARY KEY (id),
    CHECK (id = 1)
);

ROLLBACK;
