# Module boundaries

The following are logical ownership boundaries, not one project, service or database per row.
An owner authorizes a state change. Adapters perform I/O on its behalf. Cross-module coordination
belongs to an application workflow; see [dependency rules](dependency-rules.md).

| Module | Owns | Boundary to preserve |
|---|---|---|
| Identity | Authenticated Telegram identity, roles, block policy | A username helps lookup; it never authorizes a request |
| BotManagement | Bot registrations, transport selection, receiver generations | One receiver per token; no default-bot fallback for a money operation |
| Storefronts | Exact tenant, owner, activation, grants, funding admission and settings | Multiple stores may share an owner, not a customer's conversation |
| Catalog | Products, durations, plan keys, audience and placement definitions | Visibility and authorization are distinct from role pricing |
| Pricing | Role rates, tenant manual/percentage policies, rounding and quotes | Resolve both roles from the same inputs; no wallet effects |
| Discounts | Eligibility, reservations, consumption and release | A retry cannot redeem a discount twice |
| Orders | Order, items, accepted quote, funding route and workflow progress | Partial bulk outcomes remain attributable per item |
| Payments | Purpose, intent, provider attempts, evidence and inquiry | A paid invoice is not proof of fulfillment or settlement |
| Wallets | Balance, receipt, funding-source selection and compensation | Preserve global wallet identity and per-operation provenance |
| Accounting | Ledger, settlement records and reconciliation of projections | Repair a missing projection from evidence, never from current balance |
| Accounts | Exact account identity, ownership and management permissions | Renewal permission never grants access to links or management |
| Provisioning | Creation reservation, single POST claim and read-back | A timeout is not rejection and does not permit another POST |
| Renewals | Target lock, pre-state, absolute target, comparison and review | Recovery must not recompute the target or replay the update |
| Promotions | Campaign offer snapshot, eligibility and bonus entitlement | Principal, gift and direct orders are distinct |
| Referrals | Attribution and reward eligibility | Use proven qualifying origin and principal, not fees or gifts |
| Conversations | Typed temporary flow state and navigation | Restart recovers state; reset does not cancel admitted work |
| Notifications | Delivery intent, routing, retries and uncertain delivery | Retry delivery only, never the originating transaction |
| Reminders | Time and volume eligibility, thresholds, deduplication | A volume cycle is not a calendar-day key |
| Reporting | Read models, windows and delivery eligibility | No wallet or account mutations from reporting |
| Broadcasting | Audience snapshot, pacing and job progress | Obey bot scope and avoid blocking interactive work |
| SiteSync | Site synchronization intents and retry policy | Site wallet debits are financial operations, not sync jobs |
| Releases | Release notes, audience and announcement receipts | One relevant announcement per bot, user and release |

## Identity and money are not interchangeable

Carry internal bot ID, tenant/store ID when relevant, authenticated actor, payer, account owner,
store owner and delivery chat separately. A Telegram bot's numeric ID is not the internal bot ID.
Reload authoritative scopes at the action boundary. An outbox row must retain the intended origin
even after a different bot becomes the default. Never log credentials, account links or raw callbacks.

Use one conceptual Order with one or more OrderItems for owned and tenant purchases and renewals.
Keep separate payment, fulfillment, settlement and notification states. A wallet top-up is a payment
intent, not an OrderItem. A direct tenant gateway order, a personal-card order and a customer-wallet
order have different owner settlement rules; do not reduce them to a single profit formula.
See [ADR 004](../decisions/ADR-004-domain-boundaries.md) and
[ADR 006](../decisions/ADR-006-financial-consistency.md).

## Example: retiring the controller-to-bot dependency

[PaymentController](../../src/Adminbot.Web/PaymentController.cs) dispatches typed payment signals through
[application ports](../../src/Adminbot.Application/Payments/CallbackDispatch.cs), without a concrete
bot-service dependency. The [host handlers](../../src/Adminbot.Host/Payments) use provider adapters to
verify evidence and hand direct orders to `ITenantGatewayOrderFulfiller` via the settlement path.
Payments correlates it to the saved origin, purpose, amount, unit and attempt. The workflow routes
a top-up to Wallets or a direct order to Orders. The winning claim authorizes the next step.
A duplicate callback, inquiry or admin verification reads the same durable outcome. Notifications
uses the saved delivery intent. No callback path needs to instantiate a Telegram menu handler.
