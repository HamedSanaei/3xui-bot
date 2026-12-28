# Phase 0: business invariants and characterization cases

Read alongside the [legacy inventory](FEATURE-INVENTORY.md). Names in the last column are search
keys in [Adminbot.Tests](../../Adminbot.Tests/). They describe the tested slice, not exhaustive E2E
coverage. Prices here are whole toman unless the provider contract specifically uses a different unit.
Do not copy test values into production policies.

## Identity, pricing and account work

| Boundary and owner | Input, current behavior and forbidden effects | Executable anchor |
|---|---|---|
| `UserStateStore`, `TenantOwnerCallback` | The same user can have independent conversations. Changing the selected store invalidates a stale action for its sibling; a common owner does not merge broadcasts, settings or customers. | `Conversation_stores_preserve_bot_isolation_and_partial_state`; `Store_selection_survives_restart_and_old_A_button_cannot_edit_B`; `Shared_owner_stores_keep_customer_state_and_broadcast_audiences_separate` |
| `StorefrontAccess`, `AccountOwnership` | A colleague may open a panel, but edits require its current owner, selection and revision. A tenant customer's account actions also check the recorded origin; unscoped legacy accounts retain numeric ownership. Paying for another user does not transfer management. | `Owner_actions_require_current_profile_selection_number_and_revision`; `Shared_account_actions_use_origin_not_the_payer_or_merchant` |
| `AccountAccess`, `AccountActionProof` | Both card sources require matching owner evidence and a signed selection. Old numeric-only buttons require reselection. A reused id, changed UUID, creation marker, owner, source or action cannot authorize a write or a configuration read. Exact foreign lookup remains renewal-only. | `Both_sources_share_the_same_live_management_boundary`; `Exact_external_search_is_renewal_only_even_for_a_colleague` |
| Account confirmations | Comment input, expired-account previews and link changes recheck the original selection. Repair may fix preserved fields, not take over a replacement client. | `Comment_and_link_confirmation_recheck_the_original_account`; `Bulk_confirmation_rejects_recreated_expired_account`; `Link_change_reconciliation_reuses_reads_and_rejects_partial_repairs` |
| `TenantCustomerWalletFunding` | A new grant cannot authorize a previous merchant's unpaid order. If credentials.db already committed a 100,000 debit from 500,000, two recovery calls after revocation still leave 400,000 and one ledger entry. | `Storefront_reapproval_does_not_authorize_the_old_owners_unpaid_order`; `Storefront_revocation_blocks_new_orders_but_debit_recovery_uses_the_original_receipt` |
| [XuiV3PurchaseService](../../Services/XuiV3PurchaseService.cs) | Resolve the live catalog, duration/custom days, traffic and plan before acting. Owned audience and tenant visibility are distinct from role pricing. Test: make a regular unlimited key colleague-only; lose the role; an owned purchase is refused while tenant public/base rates remain 120,000/100,000. | `Unlimited_selection_rechecks_audience_independently_of_role_price_and_key`; `Admin_issuance_bypasses_only_customer_minimum` |
| `TenantBotService.CalculateTenantPrice`, `TenantStorefrontPricing` | Manual mode needs valid live rates. In percentage mode, zero uses public, positive uses ceiling of colleague cost times (1 + percent/100), with a base floor. The fixed-user-price override bypasses markup. Current Eco entries are colleague-only on owned, tenant-visible and **not** fixed-price. | `Storefront_percent_mode_retains_zero_markup_and_user_price_override`; `Storefront_manual_renewal_reprompts_after_price_edit_before_order` |
| `TenantDiscountService` and admission partials | Bind preview to the order, customer and storefront. A percentage or fixed discount cannot consume more than the available margin. Reservation and consumption are separate; no double redemption on replay. | `TenantDiscount_Price_caps_percentage_fixed_and_margin_without_crossing_base_cost`; `TenantDiscount_Admission_reserves_once_and_soft_delete_allows_reuse_without_rewriting_history` |
| `XuiV3BotFlowService` and `ApiServicev3` | Single purchase delivery carries connection guidance. Unlimited means a finite fair-use quota in bytes, IP limit and first-use expiry, not a second protocol. A trial grant, provisional placement and paid purchase have different admission rules. | `Paid_owned_purchase_delivers_the_connection_guide_with_its_subscription_link`; `ColleagueTrialFlow_Changed_price_refreshes_quote_without_charging_old_confirmation` |
| `XuiV3PurchaseService.CreateBulkAccountsAsync` | Count is bounded to 1–10. Each `create:{bulkOrderId}:{index}` has its own durable identity. With three requested, first proven and second rejected or unproven: two POSTs, one successful unit reported, no third reservation, no extra POST on reopen. This layer does **not** settle. | `Bulk_purchase_stops_at_first_failure_and_preserves_proven_subtotal_on_restart`; `Real_creation_outcomes_never_blindly_repeat_post` |
| Owned sale confirmation and follow-up | New short buttons bind terms and sender state. The order freezes the wallet and all positions; a restarted confirmation reads only the proved prefix, verifies the panel identity and reuses balance evidence. A photo claim without an acknowledgement is not resent. | `OwnedOrderTests.cs`, including a SQLite abort after the debit and concurrent callbacks with a lost Telegram response |

### Pricing extraction oracle

[PricingPolicyTests](../../Adminbot.Tests/PricingPolicyTests.cs) covers role and store calculations,
manual floors, invalid reductions, range limits and discount evidence. The customer callback in
[TenantPricingModesTests](../../Adminbot.Tests/TenantPricingModesTests.cs) uses a synthetic lifetime
price: 96,001 × 1.125 becomes 108,002 wholesale; 20% markup gives 129,603 gross. A 10% code removes
12,960, leaving 116,643 payable. Applying only one ceiling or rounding the discount up breaks this
case. The reservation, replay and stale-offer tests above remain necessary even when this math agrees.

### Renewal is not an ownership transfer

[Resolution](../../Services/XuiV3TenantRenewalServiceResolver.cs) uses identity-checked detail metadata
where available. Preserve the explicit family/category choice for ambiguous legacy cases. Treat
an email, subscription identity, UUID or supported configuration as a means of finding a target;
a non-owner still needs confirmation. The payer is the actor, not a new account owner. Validate
identity, family, visible options and quote again at the order and effect boundaries.

- [XuiV3RenewalPolicy](../../Services/XuiV3RenewalPolicy.cs) determines quota, expiry and any required
  reset. An expired fair-use plan receives its new quota and first-use expiry; it is not equivalent
  to extending an active plan. Activation after renewal has its own verification.
- [XuiV3RenewalOperationStore](../../Services/XuiV3RenewalOperationStore.cs) locks by normalized UUID
  with normalized email fallback. Store pre-state and absolute target, claim once, never automatically
  replay an uncertain POST. `CompareRenewalState` checks UUID first, quota at least target, expiry
  semantics, enable, semantic comment and owner when controlled. It does not force identical inbound
  lists. A positive UI response alone must not settle an unresolved operation.
- Applied work goes through `XuiV3RenewalAppliedSettlementRouter`. Unchanged requires at least three
  pre-state observations spanning ten minutes and the mutation grace. Partial or drifted evidence
  requires review; unavailable evidence is bounded (12 attempts / 24 hours). Do not auto-debit
  ineligible historical operations. A manual review notice is not an authorization.
- Tests: `Delayed_renewal_requires_the_complete_eligible_target_on_the_original_identity`,
  `Concurrent_confirmations_settle_at_most_once`, `Legacy_recovery_ineligible_manual_review_is_surfaced_to_administrators`,
  `Renewal_post_commit_settlement_failure_keeps_fulfilled_order_exactly_once`. [RenewalRestartTests](../../Adminbot.Tests/RenewalRestartTests.cs)
  additionally exercises a delayed commit over loopback HTTP, independent service graphs over shared files,
  mixed UUID/email admission, historical migration, stale settlement and paid tenant evidence. A definitive
  acknowledgment may run the foreground activation/reset; recovery can only project the frozen obligation.

## Money and evidence

Match the origin bot, store, purpose, invoice, payer, expected amount and unit **before** deciding
which workflow owns the effect. A gateway gross amount including fees is not wallet principal.
`HooshPayAmountRules` accepts 50,000–1,000,000 inclusive; `UniquePayAmountRules` requires more than
50,000; `AtlasPayAmountRules` accepts 50,000–2,000,000 inclusive; `TetraminatorAmountRules` requires at
least `max(50,000, configured)`; `NowPaymentsRateRules` uses explicit canonical IRT or declared fallback
units without magnitude guessing. A timeout, transport drop, redirect, malformed JSON or upstream 5xx is
never proof of non-creation: all five Infrastructure clients send create/verify POSTs once and never issue
a second invoice. Signed HooshPay and NOWPayments IPNs reject identity, amount, currency or fee mismatches
with HTTP 409 before importing financial fields. They may record a sanitized mismatch code. Invoice
leases coordinate updates with status checks and provisional or partial approvals. The tenant order gate
revalidates both foreign keys, exact issuer, customer, owner, purpose, expected principal and paid state.
When both gates are needed, take invoice then order. Release an observation lease before settlement.
A late pending signal cannot regress a verified row. An unrelated UniquePay root or nested reference
cannot confirm or terminate the payment. Direct NOWPayments sales require the original quote and full
crypto transfer. Partial wallet approval must still match the stored ratio and remain excluded from referrals.
Direct `tenant_order` payments route only to `ITenantGatewayOrderFulfiller` and are blocked from official,
provisional and partial wallet settlement. Anchors: `All_five_gateways_enforce_exact_currency_units_and_amount_bounds`,
`Ambiguous_invoice_create_never_issues_a_second_post`,
`Signed_ipns_with_mismatched_identity_amount_or_fee_return_conflict_without_mutation`,
`Concurrent_webhook_inquiry_and_admin_verification_produce_one_financial_outcome_per_gateway`,
`Direct_tenant_order_payments_never_convert_to_wallet_charges_across_all_five_gateways`,
`Customer_and_operator_checks_share_one_verified_sale`,
`Paid_gateway_receipt_cannot_fund_another_tenant_customer`,
`Now_signed_tenant_events_cannot_bypass_verification_or_downgrade_a_paid_invoice` and
`Crypto_partial_offer_is_checked_against_the_persisted_verification`.

| Event | Authority and invariant | Test anchor |
|---|---|---|
| Owned wallet top-up | `CredentialsStore` persists the global balance and keyed wallet receipt. `WalletChargeApplicationService` distinguishes principal from eligible campaign gift. Do not apply a campaign to tenant or direct orders, or count the gift as qualifying principal. | `AtlasPay_owned_settlement_credits_base_amount_exactly_once_with_ledger_and_notification`; `WalletCampaign_Official_owned_charge_is_frozen_for_all_owned_roles_and_origins` |
| Tenant customer top-up | `TenantWalletOwnerTopUpMirrorService` mirrors officially confirmed central principal to the immutable owner. Equal payer/owner is not credited twice. A personal-card customer top-up is not a central mirror. | `TenantCustomerWallet_HooshPay_provisional_credit_mirrors_owner_only_after_official_confirmation` |
| Customer-wallet order | `TenantCustomerWalletFunding`: sale debit plus local owner base reservation before XUI, no extra profit. Preserve receipts on crash; compensate only on proof. | `TenantCustomerWallet_Actual_saga_restart_preserves_financial_and_xui_effects`; `TenantCustomerWallet_Cross_store_admission_and_duplicate_confirmation_fail_closed` |
| Direct gateway order | A paid order still needs provisioning and owner profit settlement. No customer wallet charge or campaign. `TenantProvisioningAttemptCoordinator` binds authorized retry generations. | `AtlasPay_tenant_purchase_persists_before_create_and_fulfills_exactly_once`; `Two_store_gateway_profits_share_one_wallet_with_distinct_order_receipts` |
| Personal-card order | Receipt review is not a gateway webhook. Preserve owner funding order (local, site, debt where eligible). Provisional access, finalization, revocation and manual review have their own proofs. | `Two_store_orders_share_website_owner_without_duplicate_or_cross_wallet_debits`; `ProvisionalReview_settlement_failure_restart_never_replays_upgrade_or_resets_paid_usage` |
| Projection and delivery | Reuse the saved before/after receipt when repairing `users.db`. Notification retries never re-run credit or XUI. `PaymentSettlementNotificationWorker` bounds attempts at six and quarantines abandoned sends. Distinguish tenant claims with no send started. | `Tenant_settlement_recovers_local_receipt_after_cross_database_failure`; `Fulfillment_atomic_write_rolls_back_order_and_ledger_when_required_intent_insert_fails` |
| Principal recovery | [Journal tests](../../Adminbot.Tests/WalletJournalTests.cs) cover interrupted principal projection on all five gateways. Exact bot, amount, purpose, beneficiary, approval and receipt equation must agree. The receipt cursor advances past unresolved pages. | `Wallet_recovery_projects_only_the_exact_committed_principal`; `Wallet_recovery_advances_past_a_page_of_unresolved_receipts` |

### Concrete restart oracle for the customer wallet

Use [TenantCustomerWalletFulfillmentTests](../../Adminbot.Tests/TenantCustomerWalletFulfillmentTests.cs)
as a rehearsal before moving the funding boundary. It covers nine purchase/renewal variants with
real isolated files and an in-process panel. Do not use its synthetic rates as catalog defaults.

| Observation after recovery | Customer | Store owner | Required evidence |
|---|---:|---:|---|
| Initial balances | 500,000 | 200,000 | One 60,000 sale with 50,000 local base cost |
| Proven success | 440,000 | 150,000 | One customer debit, one owner reservation, one panel POST, fulfilled and one tenant ledger entry |
| Ambiguous, not proven applied | 440,000 | 150,000 | Neither a second mutation nor a refund; no fulfilled ledger entry |
| Proven rejection | 500,000 | 200,000 | Original receipts plus their compensations, not deletion of history |

The assertion is **zero** `tenant:{orderId}:profit` and no generic `tenant:{orderId}:base-cost`
on this route. The reservation uses `tenant-customer-wallet:{orderId}:owner-base-cost`.
The receipt and ledger rules differ from the direct gateway route even when the sale price matches.

## Other irreversible boundaries

- `XuiV3ClientUsageResolver` separates time expiry from quota exhaustion. Volume checks select only
  the highest new 80/90/99 threshold for the current client cycle. Keep daily time grouping separate.
  Identity-checked `UserComment` enrichment precedes delivery claims; do not expose raw panel metadata.
  Exclude conflicting numeric ids before lookup. An incomplete detail fails only that client. The live
  originating bot must exist and still own the route; an unknown shop is never the default bot.
- Calendar keys survive restart. A changed recipient invalidates an outstanding volume candidate.
  Work may resume before dispatch, not across an unacknowledged Telegram send. A proven 429 permits
  Pre-migration global report failures and preparation leases lack this proof: hold those keys for
  review, retaining original attempts and error evidence. No tenant or completed report is reclassified.
  delay, not an additional financial operation. Notification retries are not settlement retries.
- Re-delivering a broadcast confirmation must not replace its audience. Recheck the numeric bot id
  and shop owner for each recipient. Never replay an expired send or final summary. Release the
  private audience pages and message after completion; retain unresolved evidence.
- `DatabaseCleanupService` prunes bounded terminal payloads/inbox and eligible endpoint history/alerts
  with retention and evidence checks. It is not a catch-all payment or operation history purge.
- Keep `TelegramEndpointCoordinator` state, Cloud control ownership, identity checks and health evidence.
  Shared Local outage confirmation and migration of one bot are different events. Do not turn an
  uncertain logout into a second automatic logout.
- Local telemetry, app logs, channel alerts and customer outboxes are distinct sinks. Keep raw test
  results private and outside the publish directory. No production data is required for these checks.

## Host handover (phase 15)

- `HostUpgradeTests` migrates a synthetic schema from the historical application, preserves a pending order,
  two bot-scoped states and a blocked renewal. The interrupted queue head is reviewed, only its successor runs,
  and an existing wallet debit remains a single receipt on restart. Partial lease acquisition is unwound.
- `WebRouteTests` exercises the eight existing public routes with real loopback HTTP; `PaymentWebBoundaryTests`
  checks the assembly and rejects disclosure of invalid IPNs. Payment contracts still cover the financial handlers.
