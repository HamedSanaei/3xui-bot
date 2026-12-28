# Phase 0: baseline entry points and effect owners

Source: `03663bbb9d9cab7f36f6632859243198c7a82e11`. This is the **pre-refactor** inventory.
See [current assembly ownership](../architecture/solution-structure.md) and the
[module boundaries](../architecture/module-boundaries.md). Use it with the [measurements](../testing/baseline.md)
and [risk register](RISKS.md). Keys below are wire contracts, not permission checks. A row identifies
a seam to test before moving it; it does not certify every branch.

## From input to effect

1. The original `Program.cs` (now [HostCommands](../../src/Adminbot.Host/Hosting/HostCommands.cs)) handles `--migration-check`, `--recover-missed-tenant-card-receipts`,
   `telemetry-report` and `telemetry-benchmark` before normal startup. Receipt recovery has an explicit
   apply mode; it is **not** a benchmark. Normal startup wires ASP.NET controllers, EF factories, Telegram
   and background services in a single executable. No separate Worker or Web deployment exists.
2. [BotRuntimeServices](../../Services/BotRuntimeServices.cs) owns bot identity, webhook preflight and
   receiver lifetime. Endpoint generations fence traffic. After admission, `TelegramUpdateInboxStore`
   deduplicates `(BotId, UpdateId)`; `TelegramUpdateScheduler` orders each `(BotId, TelegramUserId)` lane.
   `TelegramUpdateExecutor` restores the origin. Private emergency controls have their own admission path.
   An acknowledged callback is neither a completed handler nor proof of payment.
3. [TelegramBotService](../../Services/TelegramBotService.cs), [TenantBotService](../../Services/TenantBotService.cs)
   and `SalesAssistantService` route by actual bot and actor. `UserStateStore` maps bot-scoped
   `BotUserState` to the legacy `User` view. In partial updates null preserves an old field; use the
   defined clear/reset transition. `XuiV3PurchaseSessionStore` is not a durable receipt.
4. [UserDbContext](../../Data/UserDbContext.cs) stores workflow, attempts, orders, inbox, projections and
   delivery records. [CredentialsDbContext](../../src/Adminbot.Persistence/Wallets/CredentialsDbContext.cs) stores global users and
   wallet operations. SQLite transactions do not span those files or an HTTP request. Use immutable
   receipt keys to repair missing projections. Never infer a successful effect from the UI step.

## Compatibility inventory

Preserve existing messages that can outlive a deployment. Values in braces below denote variable
parts; alternatives separated by commas are distinct actions. Keep casing, actor/chat binding, bot,
store revision, expiry and one-use semantics. Reject unmatched input rather than widening a parser.

| Entry or callback family | Current owner and state or effect |
|---|---|
| `/start`, payloads and `@bot` mentions; owned `/refresh` | `TelegramNavigationCommandParser`, owned and tenant dispatchers; reset only this conversation, recheck access and mandatory join. Owned also advertises `renew_email`, `enable_email`, `disable_email`, `account_number`. |
| `/version`, `🆕 تغییرات ربات` | `BotVersionFlow`, owned and tenant private navigation; read-only history, per-bot/user release receipts outside reset. A plain start combines new outcomes with the welcome in one request. |
| `/renew_{email}`, `/enable_{email}`, `/disable_{email}`, account number and reply text | `TelegramBotService` / `XuiV3BotFlowService`; keep old state names and role/ownership checks. `owned:renew:accounts` is not a payment. |
| `x3:svc:{service}`, `gb`, `dur`, `upl`, `cnt`, `ok`, `sitepay`, `back`, `cancel`, `home` | [XuiV3PurchaseCallbacks](../../Services/XuiV3PurchaseService.cs), owned purchase session, text and confirmation handlers; service, GB, duration or unlimited key, count and comment. Both compact unlimited and metered confirmations exist. |
| `x3:alist`, `asrch`, `asl`, `aview`, `asv`, `acfg`, `acct`, `asacct`, `acom`, `ascom`, `adelask`, `asdelask`, `adel`, `asdel` | Account list/search, configs, toggle, comment, deletion. Re-read the numeric client and check ownership. Keep list/search page and page-less legacy toggle. |
| `x3:ach`, `asch`, `chok`, `chcancel`, `chstatus` | `XuiV3LinkChangeOperationStore` and `XuiV3LinkChangeRecoveryService`; operation key, traffic preservation, recover before accepting a new write. |
| `x3:aren`, `asren`, `auren`, `rgo` | Card/reminder, search and external renewal confirmation. `XuiV3RenewalTargetParser` and `XuiV3RenewalTargetResolver` bind exact evidence; `RenewTargetUuid` is not a payment method. |
| `x3:ct`, `ctc`; `x3admin:`, `x3mr:`, `tcpm:` | Colleague trials and counters; authorized admin issuance, provider verification, renewal review and provisional card review. Review can lead to settlement; preserve separate confirmation and evidence. |
| `TN:svc`, `GB`, `dur`, `upl`, `home`; `TN:DQ:`, discount actions | Tenant customer checkout and renewal. `TenantBotService` partials for pricing, discounts, purchase and renewal admission rebind the selected store, quote, expiry, discount and payer. |
| `TN:PAY{suffix}` and `TN:RN{suffix}` for `HP/TM/UP/AP/NP/CARD/WALLET`; `TN:CHK`, `receipt` | Distinct purchase and renewal routes. Gateway visibility is not authorization. Bind checks and media to the existing invoice/order and store. |
| `TCW:` history/charge/payment options, `TWA:`, `/tenantwallet` | Customer wallet menu, top-up and admin controls. `TenantCustomerWalletPolicy` and grants gate new work; revocation does not undo a debit or invalidate proof. |
| `TBM:` including store list, panel, settings, orders, prices, users and broadcasts | `TenantOwnerCallback` and `TenantStoreStore`. Revalidate owner, selected store and revision. One owner can have multiple stores, receivers and independent customer scopes. |
| `check_crypto_payment_`, `settle_crypto_partial_`, `check_hooshpay_payment_`, `hpchk_`, `tmchk_`, `upchk_`, `apchk_` | `TelegramBotService` manual payment checks; identify saved invoice and purpose before credit/delivery. Keep long-form HooshPay lookup. |
| `owned:tutorial:`, `owned:tutorial:guide:`, `TN:tutorial:`, `TN:guide:`, `APPDL:android/ios/windows/happ/menu`, `IOSAPN:` | `ConnectionGuideFlow`, tutorial albums, `ClientDownloadFlow`, `ClientReleaseService`, Apple APN profile flow. Preserve in-progress checkout, recheck enable flags; Happ uses static links. |
| `SA:`, `broadcast_status_`, `broadcast_scope_`, `cpp:`, `PUI:preview` | `SalesAssistantService` payment moderation, `BroadcastManager`, `PublicChannelPostManager` preparation/publication, premium UI probe. Keep actor and destination checks separate from delivery retries. |
| `gw:`, `ledger:`, `cdl:`, `sales:`, `triallog:`, `/userlog` and its level/status switches | Owned admin controls, ledger and user lookup (numeric, username or t.me reference), runtime sales, logger and software toggles. Display identity is not authorization. |
| `/telegram_api`, `tep:list:{page}`, `tep:report:…` and bound controls | `TelegramEndpointAdminService`, coordinator, runtime gate and endpoint store. Read-only refresh cannot register a second migration. Keep a Cloud control route. |
| `/inbox_uncertain`, `/inbox_resolve`, `/inbox_reconcile`, `/inbox_reject_creation`, `/inbox_retry_tenant_order` | `TelegramInboxAdminService` and `TelegramInboxReviewStore`. Separate review, proof gathering, definitive rejection and explicitly authorized new attempt. |

These are compatibility **families**, not a new grammar. Check the producer and consumer together.
For example, replay `x3:upl:unlimited:u2-m1` after role loss using `PurchaseAudienceTests.cs`;
do not infer the current policy from the key. A literal search for complete callback strings misses
prefix concatenation and reply keyboard text. Search `WithCallbackData`, `CallbackQuery.Data`,
`StartsWith` and the scoped parsers when extracting handlers.

## Payment edge

At baseline, `Controllers/PaymentController.cs` reached `TenantBotService` directly and provider
request code lived under `Domain/`. In the new host the [HTTP controller](../../src/Adminbot.Web/PaymentController.cs)
uses typed application ports. See the [callback handlers](../../src/Adminbot.Host/Payments) and
[transport adapters](../../src/Adminbot.Infrastructure/Payments) before changing a route.

| Route | Boundary to preserve |
|---|---|
| GET/POST `/nowpayments-ipn` | Keep GET separate from POST processing. Retain raw-body signature checks, provider currency/amount semantics, existing invoice lookup and partial-payment handling. |
| GET/POST `/hooshpay-ipn` | Recheck stored identity and provider evidence. Preserve the distinction between provisional approval and official confirmation. |
| GET `/tetraminator-callback` | An unsigned hint requires inquiry. Bot and gateway links can point to one invoice, never two charge keys. |
| GET `/uniquepay-return`; POST `/uniquepay-callback` | A browser return is not settlement. Preserve correlation by stored hash and the read-only inquiry path after uncertain creation. |
| POST `/atlaspay-webhook` | Authenticate the event, verify provider state and saved reference. Fallback polling and operator verification must not bypass the common effect guard. |

Do not infer a deployed gateway from a model, comment or historical migration (for example
`ZibalHttpServer` and `Swapino`). Check current host registration and live availability policy.
See also [current money and lifecycle rules](BEHAVIOR.md).

## Hosted work and non-interactive entry points

The original `Program.cs` registered these 27 hosted services (including singleton aliases).
Recheck [the current composition root](../../src/Adminbot.Host/Hosting/Program.Composition.cs) for additions.
Running an old and new writer at the same time is not a safe rollout.

| Area | Baseline registrations | Durable boundary or dependency |
|---|---|---|
| Routing | `MultiBotHostedService`, `TelegramUpdateScheduler`, `TelegramEndpointCoordinatorWorker`, `TelegramEndpointNotificationWorker` | Receiver token/generation, inbox sequence, endpoint operations, delivery intents. |
| Ownership and finance | `WalletOperationReconciliationService`, `TenantCustomerWalletRecoveryWorker`, `TenantDiscountReservationWorker`, `ReferralReconciliationHostedService`, `GozargahSiteSyncRetryService` | Original receipt, exact order, code reservation, qualifying principal and site outbox. Site wallet debit is a different synchronous operation. |
| Gateways and delivery | `UniquePayReconciliationHostedService`, `AtlasPayReconciliationHostedService`, `PaymentSettlementNotificationWorker`, `TenantManualReceiptNotificationWorker`, `TenantOrderNotificationWorker`, `TenantRejectedCourtesyWorker` | Inquiry, post-credit delivery, receipt relay, order notification and revocation have **different** retry rights. |
| Store funding | `TenantStorefrontFundingAlertWorker`, `TenantStorefrontFundingMonitorHostedService` | Store eligibility and episode-specific alerts to the owner, not customer payment receipts. |
| XUI | `XuiV3LinkChangeRecoveryService`, `XuiV3RenewalRecoveryService`, `XuiV3AccountExpiryReminderService`, `XuiV3VolumeExpirationReminderService` | Per-operation recovery vs daily expiry vs quota-cycle claims. |
| Reports and publishing | `WeeklyUsageReportHostedService`, `TenantWeeklyUsageReportHostedService`, `BroadcastManager`, `PublicChannelPostManager` | Usage windows, isolated recipient sets, announcement progress and publication destination. |
| Operations | `DatabaseCleanupService`, `LatencyTelemetryService` | Retention batches vs bounded operational telemetry. Internal logger/backup loops are not extra hosted registrations. |

## Runtime dependencies to preserve

Historical source: `Adminbot.csproj` and `Program.cs` at the baseline commit. For current startup see [Host](../../src/Adminbot.Host/Program.cs).

| Dependency at this revision | Why it crosses an extraction boundary |
|---|---|
| ASP.NET Core / .NET 10, Telegram.Bot 22.10.3.2 | Long-lived receiver, scheduler and endpoint generation; scoped `TelegramBotService`, `TenantBotService`, `SalesAssistantService` and XUI flows. Do not capture a scoped dispatcher in another bot's long-lived worker. |
| EF Core / SQLite / Design 10.0.8, SQLitePCLRaw bundle 2.1.12 | Two factory-backed contexts and migration histories; 42 declared sets for users and two for credentials. The logging outbox also uses SQLite directly. `UserStateStore` is shared; its keys, not its lifetime, enforce isolation. |
| Newtonsoft.Json 13.0.4 | Existing catalog, panel and provider contracts, metadata and durable payloads. Preserve exact names, units, null handling and signature inputs. No serializer replacement in a move. |
| XUI, site and payment HTTP adapters | `XuiV3PurchaseService`, purchase sessions and creation/renewal stores are singletons. Gateway clients and scoped settlement handlers have different lifetimes. Keep fresh scopes when re-entering workflows from recovery. |
| QRCoder 1.8.0, SkiaSharp and Linux native assets 4.150.1 | Delivery media and report rendering depend on the embedded font and native runtime. Verify published assets, not just managed compilation. The download flow also depends on release metadata and a separate static-link path. |
| Local files, tutorial assets and release scripts | Startup configuration, catalog reads, operational logs and persistent Data are different resources. Do not ship working credentials or test reports. Preserve the tutorial files expected by the artifact checks. |

## First extraction constraints

- `Domain` mixes models, SDK adapters, configuration, UI and logging. `Services` mixes orchestration,
  storage, jobs and transport. EF entities and Telegram types cross these boundaries. Extract by use
  case with adapters, not by renaming directories.
- `XuiV3RenewalAppliedSettlementRouter` reaches both bot flows; `PaymentController` reaches the tenant
  orchestrator; partial bot classes share state. Route a single effect through a seam before moving
  it. Keep existing operation keys and historical migration IDs.
- Do not treat `Data/configuration.json` or `Data/xui-v3-service-plans.json` as refactoring fixtures.
  User secrets stay outside source. Catalog tests use the **tracked** catalog in an isolated checkout
  and mutate only a test-owned copy. The planned split is phase 3, not this baseline.
