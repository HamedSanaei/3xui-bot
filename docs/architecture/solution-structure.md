# Solution structure

[Architecture](overview.md) · [Allowed references](dependency-rules.md)

## Today

[Adminbot.sln](../../Adminbot.sln) contains one [Host](../../src/Adminbot.Host/Adminbot.Host.csproj),
[Web](../../src/Adminbot.Web/Adminbot.Web.csproj),
[Domain](../../src/Adminbot.Domain/Adminbot.Domain.csproj), [Application](../../src/Adminbot.Application/Adminbot.Application.csproj),
[Telegram](../../src/Adminbot.Telegram/Adminbot.Telegram.csproj),
[Infrastructure](../../src/Adminbot.Infrastructure/Adminbot.Infrastructure.csproj),
[Persistence](../../src/Adminbot.Persistence/Adminbot.Persistence.csproj),
[Workers](../../src/Adminbot.Workers/Adminbot.Workers.csproj)
and the non-publishable [xUnit suite](../../Adminbot.Tests/Adminbot.Tests.csproj). The suite explicitly
compiles only top-level `*.cs` files. [Build defaults](../../Directory.Build.props) and
[central package versions](../../Directory.Packages.props) keep one tested graph. New libraries use nullable analysis.
The only entry point is [Program](../../src/Adminbot.Host/Program.cs). Compatibility adapters under the root
`Services/`, `Domain/`, `Utils/`, EF workflow context and historical migrations compile in Host, not the core.
Namespaces alone are not evidence of assembly ownership. The root no longer contains an executable project.

The first read-only slice is [GetClientDownloadMenu](../../src/Adminbot.Application/ClientDownloads/GetClientDownloadMenu.cs).
Domain defines supported targets and commercial service categories. Application selects ordered options from the
validated destination and current switch, and defines release contracts and structured release-history queries.
[Adminbot.Telegram](../../src/Adminbot.Telegram/Adminbot.Telegram.csproj) owns pure Telegram presentation:
HTML/currency/support/user/wallet formatting, the custom-emoji catalog and text/button builders, owned and tenant
menus, customer service-family wording, tariff/breakdown/summary/created-account rendering, Tetraminator and
AtlasPay display builders, client-download callbacks/menus/results, connection-guide menus/actions/captions, and
release-history formatting/command matching. It references only `Adminbot.Application` and pinned `Telegram.Bot`.
Root adapters (`ClientDownloadFlow`, `ConnectionGuideFlow`, `BotVersionFlow`, `TelegramBotService`,
`TenantBotService`, `XuiV3PurchaseService`) keep live switches, authorization, conversation state, storage, and
Telegram sends. No second executable, receiver, or business-effect owner exists.

For routing, access, and conversation state (phase 6), [Domain](../../src/Adminbot.Domain/Adminbot.Domain.csproj)
owns `BotOwnershipKind`, `IranianPhoneNumber`, `TelegramAccessPolicy`, `ConversationKey`,
`ConversationStateTransition`, and fair queue/terminal policies (`TelegramQueueLimits`, `TelegramInboxTerminalPolicy`,
`TelegramLaneFairScheduler`). [Application](../../src/Adminbot.Application/Adminbot.Application.csproj) owns
`TelegramNavigationCommandParser`, `TelegramEmergencyCommandParser`, `TenantOwnerCallbackEnvelope`,
`MandatoryJoinMembershipCache`, and `ConversationResetCoordinator` with scoped reset ports.
[Adminbot.Telegram](../../src/Adminbot.Telegram/Adminbot.Telegram.csproj) adds `TelegramUpdateAdmission`,
`TelegramUpdateActorResolver`, `TelegramDeliveryErrorClassifier`, `RenewalSelectorCoalescer`,
`TelegramCallbackRouter`, and `TelegramPhoneContactValidator`. Root host receivers, `TelegramUpdateInboxStore`,
`TelegramUpdateScheduler`, `TelegramInboxAdminService`, `UserStateStore`, `XuiV3PurchaseSessionStore`, and bot
services remain the sole runtime receiver, persistence writer, and business-effect owners.

For phase 7, [Identity](../../src/Adminbot.Domain/Identity) distinguishes the authenticated colleague
role from account ownership. [Storefronts](../../src/Adminbot.Domain/Storefronts) separates internal
and Telegram bot IDs, original merchant, payer conversation and delivery chat. Funding belongs to
the merchant; settings and grants belong to the exact store. The [host adapter](../../Services/StorefrontIdentityAdapter.cs)
projects single-action snapshots for [StorefrontAccess](../../src/Adminbot.Application/Storefronts/StorefrontAccess.cs).
Owner UI, funding reads and new wallet admission use those decisions. The host still authenticates updates,
reloads rows, checks revisions inside existing writes and reconciles immutable receipts before new spend.
No schema change, new context, grant cache or second wallet writer is involved.

For phase 8, [XUI Infrastructure](../../src/Adminbot.Infrastructure/Xui) builds and sends v3 requests,
normalizes client detail and update formats, and translates failures into status codes and fixed messages.
It also owns cookie-authenticated legacy client writes. The [v3 facade](../../Services/ApiServicev3.cs)
adapts host settings, endpoint selection and timing. [Legacy login](../../Services/ApiService.cs), cookie
persistence and v2 lookups remain in the host. Existing workflows own authorization, creation claims,
read-back and settlement. No panel DTO enters Application or Domain.

Only GET, HEAD and the explicit read-only POST routes can retry transient failures. A single-attempt
hint always wins. No write follows redirects, even with a legacy idempotent hint. A missing or conflicting
acknowledgement never proves rejection. Reconcile against the original identity before resolving a claim.
See the [contract tests](../../Adminbot.Tests/XuiPanelContractTests.cs) for request counts and redaction.

Phase 9 keeps [account ownership](../../src/Adminbot.Domain/Accounts/AccountAccess.cs) independent
of [selection binding](../../src/Adminbot.Application/Accounts/AccountActionProof.cs). The
[host adapter](../../Services/XuiV3BotFlowService.Accounts.cs) supplies the authenticated conversation
and projects panel evidence into those policies. An action tag binds the exact route to the bot,
sender, panel fingerprint and client incarnation. It contains no raw account credential and is not
a durable mutation receipt. The host rechecks the live owner and detail before using it, and retains
the existing operation store for link changes. Rotating the panel secret invalidates old cards.
Neither the renewal resolver nor an order or payment confers permission to manage a customer account.

Phase 10 moves pure payment rules and all five live payment gateway HTTP/wire adapters out of the root host:
- [Domain payment rules](../../src/Adminbot.Domain/Payments/PaymentGatewayRules.cs) own currency units, exact
  amount limits, explicit NOWPayments canonical IRT conversion/fallback rules, strict `PaymentPurposePolicy`
  isolation and fail-closed evidence verification for Tetraminator, HooshPay, UniquePay, AtlasPay and NOWPayments.
- [Application payment routing](../../src/Adminbot.Application/Payments/PaymentCallbackRouting.cs) owns
  `PaymentRoutingPolicy`, canonical + legacy in-flight `TetraminatorCallbackLookup`, and AtlasPay webhook,
  cooldown and failure-classification policies.
- [Infrastructure payment adapters](../../src/Adminbot.Infrastructure/Payments) own the shared non-redirecting
  `PaymentGatewayHttp` engine plus the five gateway clients, wire DTOs and HMAC signature helpers. `POST` invoice
  creation and verification never retry on ambiguous failure; only read-only inquiries retry bounded transient faults.
- [PaymentController](../../src/Adminbot.Web/PaymentController.cs) binds HTTP to
  [typed application signals](../../src/Adminbot.Application/Payments/CallbackDispatch.cs). Separate
  [provider coordinators](../../src/Adminbot.Host/Payments) verify signatures, reload invoice evidence under
  the matching gate, and call the original wallet owner or [tenant port](../../Services/ITenantGatewayOrderFulfiller.cs).
  No request payload, forwarding headers or recent payment details are printed on invalid IPN or lookup miss.
- The legacy Zibal handlers and live `SwapinoPaymentInfos` table retain their original names and history.

Phase 11 splits the global journal from dependent financial effects:
- [WalletPosting](../../src/Adminbot.Domain/Wallets/WalletPosting.cs) evaluates replays before current funds.
  [Application wallet contracts](../../src/Adminbot.Application/Wallets) distinguish signed principal, purpose,
  origin and authority. A single [journal](../../src/Adminbot.Persistence/Wallets/WalletJournal.cs) owns the
  balance/receipt commit. The credentials migrations moved with the context; all migration IDs are unchanged.
- [Gateway settlement adapters](../../Services/Payments) use the resulting immutable receipt. Audit, outbox,
  [owned promotions](../../src/Adminbot.Domain/Promotions), and tenant owner mirror have separate identities.
  The host coordinates these SQLite operations without retrying any provider mutation. Historical Zibal is
  read in rial and projected in toman; missing invoices remain unresolved even with a receipt-only audit.
See [PaymentGatewayContractTests](../../Adminbot.Tests/PaymentGatewayContractTests.cs) and
[ArchitectureTests](../../Adminbot.Tests/ArchitectureTests.cs).

Phase 12 separates purchase admission and recovery. [Domain](../../src/Adminbot.Domain/Orders) validates
an ordered prefix; [Application](../../src/Adminbot.Application/Orders) binds confirmation to a quote
and verifies the original receipt. [Persistence](../../src/Adminbot.Persistence/Orders) maps immutable sale
terms and per-slot progress in users.db. [Host adapters](../../Services/Orders) coordinate the existing
XUI journal and two wallet sources. Only a new accepted header authorizes first provisioning; recovery
can read panel identities but cannot create again. The ledger worker uses a projection-only port. A
durable Telegram send claim with no acknowledgement is not a fresh slot. Tenant attempts keep their
existing keys and share the same conservative evidence classification. See [restart tests](../../Adminbot.Tests/OwnedOrderTests.cs).

Phase 13 separates [renewal target and evidence](../../src/Adminbot.Domain/Renewals) from the menu:
- [RenewalAdmission](../../src/Adminbot.Persistence/Renewals/RenewalAdmission.cs) checks UUID and legacy
  email fallback in one writer transaction. [RenewalDispatch](../../Services/Renewals/RenewalDispatch.cs) is
  the one-shot foreground sender. [Recovery policy and settlement](../../src/Adminbot.Application/Renewals)
  have no dependency on that sender. [Adapters](../../Services/Renewals) restore original terms and
  reconcile exact local/site receipts or the original paid tenant order. No replay for missing evidence.

Phase 14: [WorkerLoop](../../src/Adminbot.Workers/WorkerLoop.cs) owns serial scheduling, per-target
isolation and bounded draining. [WorkCycle](../../src/Adminbot.Application/Background/WorkCycle.cs)
describes waits; the host owns actual transports and scopes. [BroadcastDispatch](../../src/Adminbot.Application/Background/BroadcastDispatch.cs)
uses [durable cursors and calendar keys](../../src/Adminbot.Persistence/Background) and
[progress rules](../../src/Adminbot.Domain/Background). Telegram can acknowledge a message just before a
crash. An abandoned send fence is evidence of uncertainty, not permission to resend. Background scans
have no authority to retry a charge, create a new account or change a paid order.

For pricing, [the catalog adapter](../../Services/XuiV3PurchaseService.cs) resolves eligibility and
two rates from one catalog. [Domain pricing](../../src/Adminbot.Domain/Pricing) handles unit arithmetic;
[StorefrontQuote](../../src/Adminbot.Application/Pricing/StorefrontQuote.cs) computes a gross selling
price and cost. [The storefront adapter](../../Services/TenantStorefrontPricing.cs) maps one bot's
settings, including manual service/plan keys. [DiscountTerms](../../src/Adminbot.Domain/Discounts/DiscountTerms.cs)
is numerical only. The existing discount service still checks the authenticated quote, locks the
code and reserves it in the same transaction as the order. No second writer or pricing of paid orders.

## Production layout and planned test categories (currently one test assembly)

```text
Adminbot.sln
src/
  Adminbot.Domain/          business types, invariants and pure policies
  Adminbot.Application/     modules, use cases, contracts, validators and ports
  Adminbot.Persistence/     EF Core, migrations, transaction and query adapters
  Adminbot.Infrastructure/  XUI, payment, site, filesystem and other external adapters
  Adminbot.Telegram/        receivers, callbacks, keyboards, localization, message transport
  Adminbot.Web/             HTTP endpoints, webhook parsing and response mapping
  Adminbot.Workers/         scheduling, leases, bounded execution and shutdown
  Adminbot.Host/            only production executable; DI and configuration composition
tests/
  Adminbot.UnitTests/
  Adminbot.IntegrationTests/
  Adminbot.ContractTests/
  Adminbot.EndToEndTests/
  Adminbot.ArchitectureTests/
  Adminbot.TestSupport/     shared test library, not a test runner
releases/
  unreleased/               reviewed change fragments
  versions/                 published notes per audience
```

Module folders are created only in layers that need them. For example, an
`Application/Renewals/ConfirmRenewal/` slice contains the command, validator, handler and result.
Domain owns the target calculation; Persistence implements the claim port. A Telegram presenter
renders the result. A worker can request reconciliation without referencing a presenter.

## Transition constraints

1. [Project verification](../../scripts/verify-projects.py) checks evaluated Release items and references.
   Never compile the same source in two projects or include nested build output. Verify discovery and results
   in [release verification](../../scripts/verify-release.sh) for each active suite.
2. Use `src/Adminbot.Host/Adminbot.Host.csproj` for local startup, EF startup and explicit Linux publish;
   the deployed executable is still `Adminbot`. Offline commands select their mode before normal startup.
   An exclusive writer lease on both configured database sidecars supplements stop-and-join. Old versions
   without this guard must be stopped before activation. Keep both sidecars, even after stopping.
3. `global.json`, common MSBuild settings and central package pins govern the build. Preserve resolved versions;
   do not bundle dependency upgrades with an extraction. New libraries enable nullable analysis.
4. Keep `Assets/` and Persian resources intact. `Data/` is persistent environment state,
   never release content. The seven-file configuration layout is [phase 3](../refactoring/ROADMAP.md),
   not a prerequisite for loading the two files currently used. No test project or test support
   dependency may enter the production reference graph or publish output.
