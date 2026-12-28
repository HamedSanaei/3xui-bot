# PostgreSQL entity relationships · phase 16

**Isolated provider, not deployed.** [ADR 013](../../decisions/ADR-013-postgresql-single-schema.md) · [Implementation plan #22](https://github.com/HamedSanaei/3xui-bot/issues/22) · [Physical model and source mappings](schema.sql) · [Types, constraints and index strategy](design.md) · [Provider verification](design.md#provider-verification)

The target is one database (`adminbot`), one application schema (`app`) and one modular PostgreSQL
context. The baseline at [2797ca8](https://github.com/HamedSanaei/3xui-bot/commit/2797ca86164d0ad5a61a10bfe6fc1f5c32a9f062)
uses SQLite. These diagrams cover every application table but show only selected attributes.
Use the SQL for all 1,075 columns, nullability, key order, defaults and exact index predicates.

| Source | Application tables | Columns | Identity columns | Secondary indexes |
|---|---:|---:|---:|---:|
| `credentials.db` | 2 | 24 | 0 | 3 |
| `users.db` | 51 | 1032 | 30 | 169 |
| `telegram-log-outbox.db` | 2 | 19 | 1 | 1 |
| **Total** | 55 | 1075 | 31 | 173 |

**Reading the diagrams:** Each box is a table in `app`. PK fields together form the primary key.
UK marks a single-column, unfiltered unique index only; conditional and composite uniqueness
are in the [index catalog](schema.sql). Solid lines show enforced foreign keys. Dotted lines
show application joins, **not** proof of integrity or permissions. A circle means optional,
a bar means one, and a fork means many. Optional parents allow missing history; some are required
by a particular workflow. Standalone boxes have no safe relational join in that view.
Repeated boxes denote the same table. For readability, reverse pointers are explained in prose.

## 1. Identity and conversation

```mermaid
erDiagram
    users {
        bigint telegram_user_id PK
        bigint account_balance_toman
        boolean is_blocked
    }
    bot_instances {
        text id PK
        bigint telegram_bot_id UK
        bigint owner_telegram_user_id
        integer tenant_store_number
    }
    bot_user_states {
        text bot_id PK
        bigint telegram_user_id PK
        text flow
        integer pending_receipt_order_db_id
        text owner_store_id
    }
    cookies {
        uuid id PK
        text expiration_date
    }
    release_notice_receipts {
        text bot_id PK
        bigint telegram_user_id PK
        text version_key PK
        text status
    }
    legacy_user_states {
        bigint id PK
        text config_price_text
        bigint config_price
    }
    users |o..o{ bot_instances : "owner_telegram_user_id"
    users |o..o{ bot_user_states : "telegram_user_id"
    bot_instances |o..o{ bot_user_states : "bot_id"
    bot_instances |o..o{ release_notice_receipts : "bot_id"
    users |o..o{ release_notice_receipts : "telegram_user_id"
```

Treat the Telegram user as global and each conversation as local to its bot. A store number is scoped to its owner. A selected owner store is a navigation hint, **not** permission. A missing wallet registration or a retired bot must not erase state or receipts. The legacy identity and cookie cache are standalone; neither defines wallet ownership.

## 2. Wallet, rewards and referrals

```mermaid
erDiagram
    users {
        bigint telegram_user_id PK
        bigint account_balance_toman
    }
    wallet_operations {
        text operation_key PK
        bigint telegram_user_id
        bigint amount_toman
        bigint before_balance
        bigint after_balance
    }
    referral_payment_events {
        bigint id PK
        bigint referral_relationship_id
        text source_payment_key UK
        boolean is_first_eligible_payment
    }
    referral_relationships {
        bigint id PK
        bigint referrer_telegram_user_id
        bigint referred_telegram_user_id UK
    }
    referral_rewards {
        bigint id PK
        bigint referral_payment_event_id
        text wallet_mutation_key UK
        integer wallet_ledger_entry_id
    }
    tenant_debt_transfers {
        text id PK
        bigint owner_telegram_user_id
        text status
    }
    wallet_ledger_entries {
        integer id PK
        bigint telegram_user_id
        text idempotency_key
        text direction
        bigint amount_toman
    }
    users |o..o{ wallet_operations : "telegram_user_id"
    users |o..o{ wallet_ledger_entries : "telegram_user_id"
    users |o..o{ tenant_debt_transfers : "owner_telegram_user_id"
    users |o..o| referral_relationships : "referred_telegram_user_id"
    users |o..o{ referral_relationships : "referrer_telegram_user_id"
    referral_relationships |o..o{ referral_payment_events : "referral_relationship_id"
    referral_payment_events |o..o{ referral_rewards : "referral_payment_event_id"
    referral_relationships |o..o{ referral_rewards : "referral_relationship_id"
    wallet_operations |o..o| wallet_ledger_entries : "operation_key to idempotency_key"
    wallet_operations |o..o| referral_rewards : "operation_key to wallet_mutation_key"
    wallet_ledger_entries |o..o{ referral_rewards : "wallet_ledger_entry_id"
```

Receipts are authoritative for local movements. A ledger projection may be absent or may have no matching receipt. Compare the principal and **signed** receipt amount to direction plus magnitude in the ledger. Never sum both streams together. Check the role pair and relationship again before rewarding. Uniqueness is per source, beneficiary and reward kind.

## 3. Owned checkout and creation

```mermaid
erDiagram
    users {
        bigint telegram_user_id PK
    }
    wallet_operations {
        text operation_key PK
        bigint amount_toman
    }
    bot_instances {
        text id PK
    }
    colleague_trial_grants {
        text id PK
        bigint telegram_user_id
        text operation_key UK
        text delivery_request_key UK
        date grant_date_iran
    }
    owned_purchase_items {
        text order_id PK, FK
        integer position PK
        integer result
        integer message_id
    }
    owned_purchase_orders {
        text id PK
        text bot_id
        bigint buyer_id
        integer quantity
        bigint unit_toman
        boolean site_wallet
        bigint sealed_at_utc_ticks
    }
    site_wallet_debit_operations {
        text id PK
        bigint owner_telegram_user_id
        bigint amount_toman
    }
    xui_creation_operations {
        text operation_key PK
        integer outcome
        bigint inbox_sequence
    }
    bot_instances |o..o{ owned_purchase_orders : "bot_id"
    users |o..o{ owned_purchase_orders : "buyer_id"
    owned_purchase_orders ||--o{ owned_purchase_items : "order_id"
    owned_purchase_orders |o..o| site_wallet_debit_operations : "computed site DebitKey"
    owned_purchase_orders |o..o| wallet_operations : "computed local DebitKey"
    users |o..o{ colleague_trial_grants : "telegram_user_id"
    colleague_trial_grants |o..o| xui_creation_operations : "operation_key"
```

Positions start at one. The FK prevents deleting a parent; it does not prove a complete, ordered prefix of created items. Use the sealed proof and [DebitKey](../../../src/Adminbot.Domain/Orders/OwnedPurchaseOrder.cs), not quantity alone. Local and site funding are alternatives, never a fallback on a timeout. Trial delivery and creation have different unique keys.

## 4. Tenant checkout and discounts

```mermaid
erDiagram
    bot_instances {
        text id PK
    }
    tenant_ledger_entries {
        integer id PK
        integer tenant_order_id UK
        bigint sale_price_toman
        bigint profit_toman
    }
    tenant_orders {
        integer id PK
        text order_ref UK
        text tenant_bot_id
        bigint customer_telegram_user_id
        bigint owner_telegram_user_id
        integer tenant_discount_code_id
        text customer_wallet_admission_key UK
    }
    tenant_discount_codes {
        integer id PK
        text tenant_bot_id
        text code
        boolean is_deleted
    }
    tenant_discount_quotes {
        integer id PK
        integer code_id
        integer tenant_order_id
        text tenant_bot_id
        bigint customer_telegram_user_id
    }
    tenant_discount_redemptions {
        integer id PK
        integer tenant_order_id UK
        integer code_id
    }
    tenant_order_notifications {
        integer id PK
        integer tenant_order_id
        text kind
    }
    tenant_wallet_routes {
        integer tenant_order_id PK
        text source
        bigint amount_toman
    }
    bot_instances |o..o{ tenant_orders : "tenant_bot_id"
    bot_instances |o..o{ tenant_discount_codes : "tenant_bot_id"
    tenant_discount_codes |o..o{ tenant_discount_quotes : "code_id"
    tenant_discount_codes |o..o{ tenant_discount_redemptions : "code_id"
    tenant_discount_codes |o..o{ tenant_orders : "tenant_discount_code_id"
    tenant_orders |o..o| tenant_ledger_entries : "tenant_order_id"
    tenant_orders |o..o| tenant_wallet_routes : "tenant_order_id"
    tenant_orders |o..o| tenant_discount_quotes : "tenant_order_id"
    tenant_orders |o..o| tenant_discount_redemptions : "tenant_order_id"
    tenant_orders |o..o{ tenant_order_notifications : "tenant_order_id"
```

Validate tenant, payer and owner separately. A quote may exist without a code or an admitted order. Preserve code revision, customer, chat and message binding, and the route chosen before any debit. A ledger row and each delivery kind have independent uniqueness guarantees; delivery is not accounting evidence.

## 5. Gateway attempts and payment evidence

```mermaid
erDiagram
    atlas_pay_payments {
        integer id PK
        integer tenant_order_id
        text merchant_order_ref UK
        integer provider_order_id
    }
    hoosh_pay_payments {
        integer id PK
        integer tenant_order_id
        text order_id UK
        text invoice_uid
    }
    swapino_payments {
        integer id PK
        integer tenant_order_id
        text order_id UK
        text parent_order_id
        text payment_id
    }
    tenant_orders {
        integer id PK
        text order_ref UK
        text tenant_bot_id
        text payment_provider
    }
    tetraminator_payments {
        integer id PK
        integer tenant_order_id
        text order_id UK
        text pay_id
    }
    unique_pay_payments {
        integer id PK
        integer tenant_order_id
        text hash_id UK
        text ref_id
    }
    zibal_payments {
        integer id PK
        bigint track_id
        bigint amount_rial
    }
    tenant_orders |o..o{ atlas_pay_payments : "tenant_order_id"
    tenant_orders |o..o{ hoosh_pay_payments : "tenant_order_id"
    tenant_orders |o..o{ swapino_payments : "tenant_order_id"
    tenant_orders |o..o{ tetraminator_payments : "tenant_order_id"
    tenant_orders |o..o{ unique_pay_payments : "tenant_order_id"
```

Each gateway may also charge a wallet with no order. Validate the parent’s selected attempt pointer **and** the attempt’s order, purpose, bot, customer and amount before acceptance. For NOWPayments the pointer is `now_payments_payment_info_id` into `swapino_payments.id`. Never match on the numeric ID alone across providers. Zibal has no tenant order pointer in this source.

## 6. Payment follow-ups and storefront alerts

```mermaid
erDiagram
    users {
        bigint telegram_user_id PK
    }
    bot_instances {
        text id PK
    }
    payment_settlement_notifications {
        integer id PK
        text provider
        integer provider_payment_id
        text notification_key UK
        bigint amount_toman
    }
    referral_payment_events {
        bigint id PK
        text provider
        text provider_payment_id
        text source_payment_key UK
    }
    tenant_storefront_funding_alert_states {
        text tenant_bot_id PK
        integer episode_number
    }
    tenant_storefront_funding_alerts {
        integer id PK
        text tenant_bot_id
        integer episode_number
        text business_key UK
    }
    wallet_charge_bonuses {
        text provider PK
        integer payment_id PK
        bigint principal_toman
        bigint bonus_toman
    }
    wallet_charge_campaigns {
        integer id PK
        boolean enabled
        integer percent
    }
    users |o..o{ payment_settlement_notifications : "telegram_user_id"
    users |o..o{ wallet_charge_bonuses : "telegram_user_id"
    users |o..o{ referral_payment_events : "referred_telegram_user_id"
    bot_instances |o..o| tenant_storefront_funding_alert_states : "tenant_bot_id"
    bot_instances |o..o{ tenant_storefront_funding_alerts : "tenant_bot_id"
```

Notification and bonus references are provider-discriminated local payment IDs. Referral source IDs are text and can represent provider identifiers instead. No universal payment FK exists. Campaign settings are read at award time, not joined by a historical campaign ID. Each bonus keeps its original percent. Funding alerts retain episode evidence independently of the current funding state.

## 7. Manual payments and provisional delivery

```mermaid
erDiagram
    bot_user_states {
        text bot_id PK
        bigint telegram_user_id PK
        integer pending_receipt_order_db_id
    }
    tenant_orders {
        integer id PK
        integer manual_receipt_id
        text order_ref UK
    }
    tenant_card_provisional_operations {
        text operation_key PK
        integer id
        integer tenant_order_id
        bigint reviewed_recovery_id
        boolean mutation_pending
    }
    tenant_card_provisional_reviews {
        bigint id PK
        integer tenant_order_id
        text operation_key
        text status
    }
    tenant_customer_blocks {
        text tenant_bot_id PK
        bigint customer_telegram_user_id PK
        integer receipt_id
    }
    tenant_manual_payment_receipts {
        integer id PK
        integer tenant_order_id
        text tenant_bot_id
        bigint customer_telegram_user_id
    }
    tenant_manual_receipt_notifications {
        integer id PK
        integer receipt_id UK
    }
    tenant_orders |o..o{ tenant_manual_payment_receipts : "tenant_order_id"
    tenant_manual_payment_receipts |o..o| tenant_manual_receipt_notifications : "receipt_id"
    tenant_manual_payment_receipts |o..o{ tenant_customer_blocks : "receipt_id"
    tenant_orders |o..o{ tenant_card_provisional_operations : "tenant_order_id"
    tenant_orders |o..o{ tenant_card_provisional_reviews : "tenant_order_id"
    tenant_card_provisional_operations |o..o{ tenant_card_provisional_reviews : "operation_key"
    tenant_orders |o..o{ bot_user_states : "pending_receipt_order_db_id"
```

The current `manual_receipt_id` selects one attempt; retain previous receipts. A block is unique per store/customer. The provisional operation PK is **operation_key**, not its integer `id`. `reviewed_recovery_id` selects a specific review, not every review on the order. Validate its order and snapshot before acting.

## 8. XUI, reminders and site synchronization

```mermaid
erDiagram
    bot_instances {
        text id PK
    }
    daily_reminder_receipts {
        integer iran_day PK
        text bot_id PK
        bigint user_id PK
        integer client_id PK
    }
    gozargah_site_sync_events {
        integer id PK
        text bot_id
        text tenant_bot_id
        text operation
    }
    telegram_update_inbox {
        bigint sequence PK
        text bot_id
        integer update_id
    }
    tenant_orders {
        integer id PK
        text order_ref UK
        text tenant_bot_id
    }
    xui_creation_operations {
        text operation_key PK
        bigint inbox_sequence
    }
    xui_link_change_operations {
        integer id PK
        text panel_key
        integer client_id
        bigint inbox_sequence
        text operation_key UK
    }
    xui_renewal_operations {
        integer id PK
        text tenant_order_ref
        text tenant_bot_id
        text operation_key UK
        text account_lock_key
        bigint inbox_sequence
        boolean recovery_eligible
    }
    xui_volume_reminder_states {
        integer id PK
        text panel_key
        integer client_id
        bigint cycle_number
        integer highest_handled_threshold
    }
    telegram_update_inbox |o..o{ xui_creation_operations : "inbox_sequence"
    telegram_update_inbox |o..o{ xui_link_change_operations : "inbox_sequence"
    telegram_update_inbox |o..o{ xui_renewal_operations : "inbox_sequence"
    tenant_orders |o..o| xui_renewal_operations : "order_ref to tenant_order_ref"
    bot_instances |o..o{ daily_reminder_receipts : "bot_id"
    bot_instances |o..o{ xui_volume_reminder_states : "bot_id"
    bot_instances |o..o{ gozargah_site_sync_events : "bot_id"
```

Renewals reference a **text** order ref, with the same tenant, not `tenant_orders.id`. A payer need not own the XUI client. Panel/client is an external identity, not an FK to a local subscription table. A time-reminder receipt uses a Tehran day number in a single configured panel. A volume cycle is scoped by panel and numeric client. Keep sync evidence independent from current email and UUID.

## 9. Telegram routing and durable background work

```mermaid
erDiagram
    bot_instances {
        text id PK
        bigint telegram_bot_id UK
    }
    broadcast_jobs {
        text id PK
        text sender_bot_id
        text status_bot_id
        bigint revision
    }
    broadcast_pages {
        text job_id PK, FK
        integer page PK
    }
    telegram_endpoint_alert_receipts {
        text incident_key PK
    }
    telegram_endpoint_alerts {
        bigint id PK
        text incident_key UK
        text bot_id
        bigint telegram_bot_id
    }
    telegram_endpoint_history {
        bigint id PK
        text bot_id
        bigint telegram_bot_id
        bigint revision
    }
    telegram_endpoint_states {
        text bot_id PK
        bigint telegram_bot_id PK
        bigint revision
        bigint control_revision
    }
    telegram_update_inbox {
        bigint sequence PK
        text bot_id
        bigint telegram_user_id
        integer update_id
    }
    usage_report_dispatches {
        integer id PK
        text report_key UK
    }
    database_backup_state {
        bigint id PK
        bigint requested
        bigint covered
    }
    telegram_log_outbox {
        bigint id PK
        text bot_id
        integer priority
        integer status
    }
    bot_instances |o..o{ telegram_endpoint_states : "bot_id and Telegram identity"
    telegram_endpoint_states |o..o{ telegram_endpoint_history : "bot_id and telegram_bot_id"
    telegram_endpoint_states |o..o{ telegram_endpoint_alerts : "bot_id and telegram_bot_id"
    telegram_endpoint_alerts |o..o| telegram_endpoint_alert_receipts : "incident_key"
    bot_instances |o..o{ telegram_update_inbox : "bot_id"
    bot_instances |o..o{ broadcast_jobs : "sender_bot_id"
    broadcast_jobs ||--o{ broadcast_pages : "job_id"
    bot_instances |o..o{ telegram_log_outbox : "bot_id"
```

The same internal route can have historical Telegram identities. Alert receipts must survive alert cleanup. Never cascade-delete financial evidence when pruning the inbox. Only broadcast pages cascade. `usage_report_dispatches.report_key` is an opaque deduplication key. The global backup watermark must survive removal of acknowledged log rows.
