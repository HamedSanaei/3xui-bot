# CODE_MAP.md

- Refactoring: [architecture and accepted ADRs](docs/architecture/overview.md), [conventions](CONTRIBUTING.md),
  [testing](docs/testing/testing-strategy.md), [verification and limits](docs/testing/refactor-verification.md),
  [roadmap](docs/refactoring/ROADMAP.md) and
  [progress](docs/refactoring/PROGRESS.md). The **only** executable is [Adminbot.Host](src/Adminbot.Host/Adminbot.Host.csproj)
  (assembly/CLI `Adminbot`). `Hosting/HostCommands` routes offline checks before host startup;
  `Hosting/HostWriterLease` exclusively holds both database sidecars through shutdown. Never delete a live lock
  or run the previous binary concurrently. Same schema/workflow proof and drained service are required for rollback.
  `Adminbot.Web` exposes the existing routes through `Application/Payments/CallbackDispatch`; handlers under
  `src/Adminbot.Host/Payments` verify evidence, serialize updates and call the original settlement coordinators.
- Payment review: `Services/Payments/InvoiceObservationStore.cs` shares callback leases with interactive
  reads. Release the observation lease before settlement; when both are needed acquire invoice before order.
  UniquePay customer checks join the existing reconciliation gate. `Services/Orders/TenantBotService.PaymentEvidence.cs`
  verifies both links, original bot, owner, payer, purpose and principal again under the order gate. NOWPayments
  direct IPNs require the same complete transfer as lookups. Partial wallet credit is re-quoted from the latest
  persisted partial state; a late full event cannot make a partial credit eligible for referral.
  AtlasPay never imports paid status on a total mismatch; an exact reference with an explicit manual
  discrepancy retains the reported amount for support. Compare optional actual receipts against principal,
  not gross fees, except for explicit owner recovery which keeps its stricter full-total requirement.
- Phase 16 [accepted target](docs/decisions/ADR-013-postgresql-single-schema.md): one PostgreSQL schema
  `app`, modular `AdminbotDbContext`, explicit snake_case. Keep `users` and `legacy_user_states` separate;
  defer financial transaction consolidation and legacy removal. Omitted JSON `database` still selects SQLite.
  [ERD and review DDL](docs/architecture/postgresql/README.md) cover 55 tables; dotted joins are not FKs.
  Tenant renewals reference the public text order key, not the numeric order ID on gateway rows.
  [PostgreSQL persistence](src/Adminbot.Persistence/PostgreSql/AdminbotDbContext.cs) has independent Npgsql
  migrations, typed module mappings and exact tick converters. Never deploy
  the review SQL. [Provider checks](docs/architecture/postgresql/design.md#provider-verification) use
  `scripts/postgresql/check_model.py` on a disposable Linux socket; normal tests are offline.
  [Frozen-copy lab](docs/architecture/postgresql/design.md#frozen-copy-rehearsal): `scripts/postgresql/rehearse_copy.py`
  checks a private three-file snapshot, exact round trips, scoped evidence, writer fencing and restore.
  [Full host drill](docs/architecture/postgresql/design.md#isolated-host): add `--host` to run the same
  `Program.RunHostAsync` graph in a separate offline clone. `PostgreSqlHostStorage` fences startup;
  `PostgreSqlRuntimeModel` projects both existing contexts onto app; `PostgreSqlLogStore` owns audit and
  backup generations. Keep synthetic identities, RLS and loopback-only isolation.
  [Supervised production handover](docs/architecture/postgresql/operations.md): JSON-only `database.provider`
  at restart; the independent `Data/postgresql.active` fence prevents stale fallback. Never switch in CI.
  `scripts/postgresql/production.py` prepares roles, verifies a stopped import/restore or exports a new return set.
  PostgreSQL lease loss stops the host. Owned private super-admin `/pgbackup` controls the durable
  `PostgreSqlBackupSchedule`; `TelegramLogDispatcher` sends a checked `.dump` to the existing backup channel.
  `PostgreSqlWalletJournal` locks event then wallet and commits both atomically; renewal locks cover UUID and fallback
  email; reminder claims use ordered insert/returning. No historical settlement or general rollback authority.
  The [three-schema handover lab](docs/postgresql-rehearsal.md) is synthetic only.
  `scripts/postgresql/rehearse.py` drives `Adminbot.Tests/PostgreSqlHandoverTests.cs`, a private PostgreSQL
  cluster, fenced SQLite snapshots and reverse export after one concurrent purchase debit. No operator DB input.
- Phase 0 at `03663bb`: [current entry points and callbacks](docs/refactoring/FEATURE-INVENTORY.md),
  [behavior and tests](docs/refactoring/BEHAVIOR.md), [measurements](docs/testing/baseline.md) and
  [open risks](docs/refactoring/RISKS.md). Use `scripts/phase0-coverage.py` on Coverlet JSON to separate
  migrations from application code. Keep the original allocation-test failure distinct from subsequent runs.
- `src/Adminbot.Domain` defines software targets and commercial `ServiceSalesCategory`.
  `src/Adminbot.Application/ClientDownloads` selects immutable menu choices and declares
  `IClientReleaseService`/`ClientReleaseLink`/`ClientReleaseResolution`. The host's `ClientDownloadFlow`
  supplies the live switch after callback ACK and sends once for owned and tenant. The legacy root
  `Domain/` is compiled by the host, not by the independent domain library.
- Phase 5 (Telegram presentation): `src/Adminbot.Telegram` owns pure Persian message/HTML formatting
  (`TelegramHtml`, `TelegramMessageContent`), custom-emoji catalog/text/button builders (`Ui/`), home/account/
  admin menus (`StorefrontMenus`), service-family presentation (`CustomerServicePresenter`), owned/tenant tariff,
  breakdown, purchase-summary and created-account renderers (`TariffPresenter`), Tetraminator/AtlasPay payment
  presentation (`PaymentPresentation`), client-download callbacks/presenter (`ClientDownloadCallbacks`,
  `ClientDownloadPresenter`), connection-guide/tutorial presentation (`ConnectionGuidePresenter`), and release-
  history presentation (`ReleaseHistoryPresenter`). `Adminbot.Telegram` references only `Adminbot.Application` and
  pinned `Telegram.Bot` 22.10.3.2; root host services (`ClientDownloadFlow`, `ConnectionGuideFlow`,
  `BotVersionFlow`, `XuiCustomerServiceText`, `TelegramBotService`, `TenantBotService`, `XuiV3PurchaseService`)
  retain access checks, state, DB/file/HTTP I/O, and Telegram sending. See `TelegramPresentationTests.cs` and
  `ArchitectureTests.cs`.
- Phase 6 (routing, access, and conversation state): `src/Adminbot.Domain` owns `BotOwnershipKind`,
  `IranianPhoneNumber`, `TelegramAccessPolicy` (super-admin, global block, emergency inbox control, owned phone
  gate, and stale storefront owner callback authorization), `ConversationKey`, `ConversationStateSnapshot`/
  `ConversationStateTransition` (partial-update null preservation, store-switch draft cancellation, transient
  clear preserving long-lived counters/trials/`PendingReceiptOrderDbId`), and `TelegramQueueLimits`/
  `TelegramInboxTerminalPolicy`/`TelegramLaneFairScheduler`. `src/Adminbot.Application` owns
  `TelegramNavigationCommandParser` (`/start`, owned-only `/refresh`, payment-return token boundaries),
  `TelegramEmergencyCommandParser`, `TenantOwnerCallbackEnvelope` (64-byte/10m `TBM:`),
  `MandatoryJoinMembershipCache`, and `ConversationResetCoordinator` + reset ports. `src/Adminbot.Telegram` owns
  `TelegramUpdateAdmission`, `TelegramUpdateActorResolver`, `TelegramDeliveryErrorClassifier`,
  `RenewalSelectorCoalescer`, `TelegramCallbackRouter`, and `TelegramPhoneContactValidator`. Root host services
  (`BotRuntimeServices`, `TelegramUpdateInboxStore`, `TelegramUpdateScheduler`, `TelegramUpdateExecutor`,
  `TelegramInboxAdminService`, `UserStateStore`, `XuiV3PurchaseSessionStore`, `PublicChannelPostManager`,
  `TelegramBotService`, `TenantBotService`) delegate to these policies while remaining the sole receiver, durable
  inbox/state writer, and business-effect owner. See `RoutingAndConversationTests.cs`.
- Phase 7: `src/Adminbot.Domain/{Identity,Storefronts}` separates sender/colleague, account owner,
  paying customer, delivery chat, internal store, merchant and numeric Telegram bot. `StorefrontIdentityAdapter`
  projects current host rows for `Adminbot.Application.Storefronts.StorefrontAccess` (panel, funding scope,
  wallet consent). `StorefrontFundingPolicy` combines shared owner funding with store-local payment choices.
  Tenant management checks recorded account origin; external renewal is not ownership. In `TenantCustomerWalletFunding`
  recover committed debit evidence **before** new-spend checks; re-granting a store to a different owner cannot
  fund the old owner's unpaid order. See `StorefrontIdentityTests.cs` and `StorefrontAdmissionTests.cs`.
- Phase 8: `src/Adminbot.Infrastructure/Xui` owns `XuiTransport` (v3 HTTP, read allowlist, retry and
  legacy cookie client writes), `XuiWire` (acknowledgements, detail, links and update mapping) and wire contracts.
  `Services/ApiServicev3.cs` supplies host settings, routes and timing. `Services/ApiService.cs` retains v2 login
  and lookups. Keep authorization, reservations and reconciliation in the existing workflows.
  See `XuiPanelContractTests.cs`. Linux publish requires `Adminbot.Infrastructure.dll`.
- Phase 9: `Domain/Accounts/AccountAccess` and `Application/Accounts/AccountActionProof` under `src/Adminbot.*`
  separate owner policy from the signed selection. `Services/XuiV3BotFlowService.Accounts.cs` checks private
  sender, bot, panel, action and live client identity before management. Conflicting positive owners deny access.
  List/search share handlers; old unsigned actions require reselection. Comments, expired previews and link
  confirmations recheck the original target. Never treat a renewed or paid account as owned. See `AccountManagementTests.cs`.
- Phase 10 (payment gateways): `src/Adminbot.Domain/Payments/PaymentGatewayRules.cs` owns currency units, exact
  amount bounds, explicit NOWPayments IRT conversion/fallback unit rules, strict `PaymentPurposePolicy` and fail-closed
  evidence verification for all five live gateways (Tetraminator, HooshPay, UniquePay, AtlasPay, NOWPayments).
  `src/Adminbot.Application/Payments/PaymentCallbackRouting.cs` owns `PaymentRoutingPolicy`, `TetraminatorCallbackLookup`
  (canonical `order_id` plus safe legacy `orderId` lookup for in-flight tenant wallet invoices) and AtlasPay webhook/
  cooldown/failure policies. `src/Adminbot.Infrastructure/Payments/` (`PaymentGatewayHttp` and the five gateway clients/
  wire contracts/signatures) sends non-redirecting, single-attempt POSTs on create/verify and bounded transient retries
  only on read-only inquiries (`Adminbot.Infrastructure` now references `Adminbot.Application` and `Adminbot.Domain`).
  The typed handlers behind `src/Adminbot.Web/PaymentController.cs` use `ITenantGatewayOrderFulfiller` and validate
  signed HooshPay/NOWPayments IPNs fail-closed before row mutation (HTTP 409 on mismatch), and coordinate callback row
  writes with each settlement service's per-invoice gate (`EnterPaymentGateAsync`) to prevent concurrency races with
  provisional/partial settlement. `NowPaymentsSettlementService.ApplyPartialPaymentAsync` and tenant direct-order
  overloads enforce strict purpose separation. Legacy Zibal (`ZibalAPI`/`ZibalPaymentInfos`, still read by referrals
  and historical Telegram handlers) and the live `SwapinoPaymentInfos` table remain untouched; unused `Domain/Swapino.cs`
  and unregistered `ZibalHttpServer`/`ZibalPaymentCheckerService` are retained without removing migrations.
  See `PaymentGatewayContractTests.cs` and `ArchitectureTests.cs`.
  Recovery: NOWPayments merchant-list lookups require a compatible local reference and a matching
  detail payment ID; never accept a conflicting order/invoice. HooshPay and NOWPayments exception
  text excludes provider bodies and URLs. UniquePay malformed successes, redirects and unknown
  local errors stay inquiry-only; only explicit preflight rejection or definitive 4xx can close creation.
- Phase 11: `WalletPosting` + `IWalletJournal` → `Adminbot.Persistence/Wallets/WalletJournal` commit the global balance
  and immutable receipt together. `Services/Payments` maps five gateway rows and legacy Zibal for `WalletCreditTarget`;
  reject purpose/origin/amount conflicts before attributing a ledger, notice, gift or tenant mirror. A missing row
  permits only an orphan audit. Recovery pages pending receipts by (commit UTC, key). Never mirror a provisional
  tenant credit without persisted provider confirmation. Owned promotions in `src/Adminbot.Domain/Promotions`
  retain independent keys. See `WalletJournalTests` and `TenantCustomerWalletTopUpTests`.
- Phase 12: `Application/Orders/PurchaseQuote` binds new owned confirmations; admitted sales keep their route,
  terms and ordered slots in `OwnedPurchaseOrders` / `OwnedPurchaseItems` (migration `20261227235005`, no backfill).
  `Services/Orders` joins existing creation keys, seals only the proven prefix, and never re-enters provisioning
  on recovery. `SettleOwnedPurchase` reuses the exact site or local receipt. The wallet worker only has
  `IPurchaseProjection` for these orders; it repairs the order-linked audit without sending or debiting.
  A stopped pre-debit site refusal requires matching live owner, email, subscription and UUID to compensate.
  `XuiV3BotFlowService.Purchases` handles follow-up; lost acknowledgements stay uncertain. A legacy started
  creation lacking route evidence needs review. Tenant generations use the same `PurchaseBatch` classifier;
  only explicit rejection can allow a fresh authorized generation. See `OwnedOrderTests`.
- Phase 13: `Domain/Renewals` freezes a single-clock target and compares signed expiry, quota, identity and
  controlled metadata; `Persistence/Renewals` covers UUID and fallback admission in a single writer transaction.
  `Application/Renewals` owns automatic hold/release decisions and owned debit authorization. `Services/Renewals`
  separates the foreground single POST from journal-only owned and tenant recovery. Site or local receipts may
  finish an interrupted projection; missing evidence never authorizes another debit. See `RenewalRestartTests`.
  `RenewalFollowUp` verifies the acknowledged identity, quota and expiry before foreground activation or reset.
  `Services/Orders/TenantBotService.PaymentEvidence.cs` binds renewal payments to the store, seller, payer,
  reverse row id and gross sale before fees. `RenewalDelivery` guards initial delivery and resends: external or
  unbound historical renewals get a receipt, not the private account card. Never mirror an external account
  into the paying profile. Profit origin always comes from the durable order, even outside a bot session.
- Phase 14: `src/Adminbot.Workers` coordinates serial wake/cancel/drain, never Telegram, EF or money.
  `Application/Background` dispatches durable campaigns via `Persistence/Background`. The
  `AddBackgroundDelivery` migration stores jobs, private audience pages and daily expiry receipts.
  Old global `weekly:` processing/failed attempts become `delivery_uncertain`: they predate the send fence.
  Quiesce previous workers and drain volatile campaigns before upgrade. Never downgrade or replay
  a campaign across a send fence. See `BackgroundDeliveryTests` and `ReminderDeliveryTests`.

- Issues #9/#11 connection guide: `ConnectionGuideFlow` renders the shared Android/v2rayNG, iOS/V2Box and Windows/v2rayN
  chooser for owned and tenant home menus, legacy installation entries and new-purchase delivery. The guide opens a
  fresh Telegram message, preserves purchase input and uses the existing albums and `APPDL:` release callbacks.
  Owned v3 and legacy paid deliveries, tenant outbox and purchase resends attach the guide and, when enabled,
  a direct `APPDL:menu` download button side by side in a single inline row on the buyer's message or QR photo.
  The guide remains available with downloads disabled; even an old download callback rechecks live availability.
  Tenant renewals and owner notifications never use that markup.

- Customer XUI v3 service presentation uses `XuiCustomerServiceText` in owned and tenant purchase and renewal menus.
  The three labels distinguish metered normal, fair-usage unlimited and national services without renaming catalog keys
  or changing role/store prices. Known renewal targets show «تمدید همین نوع سرویس». Owned ambiguous legacy renewals
  reuse the identity-checked tenant resolver and store a compatible choice in existing bot-scoped evidence fields.
  Preview and the first mutation revalidate the type and exact target. Previously admitted renewal recovery keeps its own snapshot.

- Tenant personal-card receipts: the receipt/outbox writer serializes a single pending image per
  `(TenantBotId, CustomerTelegramUserId)` across purchase, renewal and wallet charge. Existing duplicate pending images
  remain reviewable. The same check runs before card instructions. Audit-only rows and completed decisions are outside the slot.
- `TenantCustomerBlocks` uses the same composite scope. Sales Assistant **رد رسید و مسدودسازی** commits both decisions
  atomically. The current owner can lift the exact block from order details. Accepted payments continue settling.
  Courtesy POST authorization checks the exact pending receipt. `TenantRejectedCourtesyWorker` resumes exact-client
  revocation after interruption. Migration `20261125064400_AddTenantCustomerBlocksAndReceiptLookup` preserves financial rows.

- Owned phone verification: `PhoneVerificationSettings` persists the shared, live `ownedPhoneVerificationRequired`
  root boolean in `Data/configuration.json` (default on). Only the private owned-bot super-admin panel can change it.
  Owned `/start`, `/refresh` and join/menu entry check it after mandatory membership; existing XUI purchase, renewal
  and trial checks and legacy ordinary trial admission read it live. Previously verified `CredUser.PhoneNumber` is shared
  by Telegram user ID and retained. Tenant checks, trial limits and accepted payment settlement keep their existing rules.

- `AppConfig.DatabaseCleanup` restores the existing startup section; absent/disabled leaves new diagnostic cleanup off.
  `DatabaseCleanupService` has bounded per-table batches/daily default and no financial/order/XUI-operation deletion.
  Inbox hourly pruning shares configurable >=7-day bounds, preserves unresolved/recently resolved review and XUI-linked
  audit receipts; only terminal leftover payloads age-redact. Endpoint history keeps latest 20/current operation;
  delivered alerts require permanent incident receipts, which never expire. Existing feature-specific retention stays intact.
  `TelegramUpdateAdmissionPolicy` limits all receiver subscriptions/persistence to actually handled Message/CallbackQuery
  shapes, eliminating unused channel/boost/membership receipt churn; forwarded/admin/channel-publication inputs still work.
  Maintenance is PASSIVE checkpoint plus bounded incremental vacuum only if already enabled; never live full VACUUM,
  schema conversion, WAL deletion or financial cleanup. Offline backup/compaction: `docs/database-cleanup.md`.
  Existing-project coverage: `DatabaseCleanupTests.cs`; no migration/new test project or production database mutation.

- October 13 latency fixes: `TelegramRenewalSelectorCoalescer` recognizes only same-bot/user/chat/message/target/page
  `x3:aren`/`x3:asren` clicks accepted while a preceding successful selector was running. The scheduler keeps every
  durable FIFO receipt but answers those queued repeats without another panel read or state reset. New deliberate
  clicks, intervening navigation, failed originals, financial/external-proof callbacks and restart run normally.
  Bounded process-local metadata (1024 lanes, 30 s retention) never authorizes a renewal or replaces financial locks.
  Link-change identity probes use exact direct-client email/id, with live list fallback for missing identity/absence;
  full reconciliation still checks id/UUID/preserved fields/inbounds/traffic. Pure comparisons reuse a fresh
  post-mutation observation; every corrective, inbound or traffic mutation requires read-back. Local JSON conversion
  and snapshot comparisons now expose `xui_response_parse` / `xui_snapshot_processing` without payloads. Coverage:
  `Adminbot.Tests/RenewalSelectorAndLinkLatencyTests.cs`; no schema, pricing, or mutation-retry policy change.

- Persistent Telegram latency telemetry: `Services/Telemetry/` owns a bounded single JSONL writer, UTC/monotonic
  version-one metadata, receiver/inbox timeline correlation, runtime health, cooldown incidents, read-only reporting
  and a controlled benchmark. Enabled defaults: 8192 events, daily/25 MiB files, 14-day/500 MiB retention; storage is
  `Telemetry` beside the resolved users database (production persistent publish `Data/Telemetry`), never shell CWD.
  `UpdateTelemetryTracker` adds no schema; `TelegramUpdateLatencyScope` now partitions exclusive nested stages,
  ACK versus visible responses and measured unattributed gaps. Shared pooled Telegram HTTP records headers and full
  SDK validation separately; healthy empty long polls are not slow foreground requests. DI-owned EF interceptors,
  existing SQLite BUSY retry hooks, transaction lifetimes, fixed incident-worker categories, keyed gates and shared
  XUI/site/payment/external awaits expose contention/waits without SQL values, tokens, customer payloads or altered
  financial/FIFO/retry/budget semantics. Live shutdown/recovery emits at most one terminal summary; late commit
  publication preserves receiver origin and marks unknown queue timing explicitly.
  Fast successful uncorrelated background SQLite boundaries now feed bounded `sqlite_background_aggregate`
  histograms instead of per-operation JSONL. Exact observation counts and power-of-two upper-bound buckets are
  approximate duration evidence; correlated foreground, slow/error/retry operations stay detailed.
  Writer recovery waits from the completed failure/abort, never from a successful no-op flush of a closed file.
  `Program` handles `telemetry-report --hours 24 --bot GozargahNetwork_Bot --directory <absolute path>` and
  `telemetry-benchmark --iterations 10000` before configuration/migrations/hosting. Counts exclude deduplicated
  admissions; restart clocks remain null, recovered handler-only rankings are labelled; loss counters use process
  sessions. Unknown report bot labels are pseudonymous even when filtered; global SQLite diagnostics stay visible.
  Linux files/directories are 0600/0700, Data survives both deployment layouts, and telemetry is excluded
  from source/publish synchronization. Existing-project `LatencyTelemetry*Tests` and transaction diagnostics cover
  lifecycle/FIFO, SDK/polling, fault/loss/retention/restart/shutdown and safe reporting. No new project/migration;
  operational schema, commands, limits and read-only production procedure: `docs/telegram-latency-telemetry.md`.

- Foreground latency gaps (October 5 evidence): owned account-id/renewal/snapshot lookups now use the existing
  12 s read budget; email direct/fallback share one lifetime, and my-accounts renders its one fresh response.
  Trial creation opts into `XuiV3CreateAccountOptions.ForegroundNetworkBudget` (12 s default, 15 s cap) for
  POST + GET recovery + optional links; local proof writes stay independent, ambiguous attempts remain GET-only,
  and `XuiMutation` names the creation wait. Five owned/admin/paid-trial create/update mirrors now explicitly
  defer to the existing site outbox, with no foreground website HTTP. FIFO, wallet settlement and TLS verification
  are unchanged; TLS record-integrity failures still need panel/proxy evidence. See `docs/deployment.md`.

- Customer top-up confirmations: `PaymentSettlementNotification.CreateWalletCredit` now requires the committed
  receipt's post-credit toman balance for owned and admitted wallet-enabled tenant origins. Shared
  `BuildWalletCreditMessage` combines provider/admin confirmation, balance and explicit purchase/renewal guidance:
  funding itself never activates an account. All five gateway branches and receipt recovery retain existing unique
  outbox keys; provisional/partial facts remain visible. Owned manual credits, legacy Zibal and tenant personal-card
  approval reuse the same body. Owned admin duplicate customer credit/profile sends were removed; card best-effort
  replay/delivery rules, financial effects, tenant admission and owner reports remain unchanged. No schema/config change.
  Coverage: existing `TenantCustomerWalletSettlementTests.cs` / `TenantCustomerWalletTopUpTests.cs`; operator guidance
  in `docs/tenant-customer-wallet.md`.

- Tenant weekly dashboards: `TenantWeeklyUsageReportHostedService` starts **Saturday 00:00 Tehran**
  (midnight ending Friday), independently of the global weekly flag/schedule; startup catches up only the latest week.
  Each configured store created before the boundary, including disabled stores, gets its own owner report via
  `SalesAssistantService.SendTenantWeeklyReportPhotoAsync` only; current store/owner/BotFather identity is rechecked.
  `UsageAnalyticsService.GetTenantWeeklyReportsAsync` scans fourteen daily logs once and queries fulfilled orders once:
  daily distinct users/interactions exclude super-admins, gross toman sales match both store and current owner.
  `WeeklyUsageReportContent` shares the existing Persian comparison caption; unchanged renderer makes three panels.
  Existing users.db dispatch keys and atomic `SendStarted` prevent concurrent/restart duplicates. Definite 429/no-route
  failures may retry; ambiguous delivery never automatically replays. No schema/configuration/financial change.
  `TenantWeeklyDeliveryPolicy` classifies closed recipient/caption/photo failures without raw API text. A routed
  assistant `getChat` probe (five-second bound, once per owner/cycle) precedes chart rendering/claim; no BotUserStates-contact assumption.
  Definite missing/blocked/deactivated recipients wait six hours in existing Failed/LastError/UpdatedAtUtc fields,
  with zero pre-send AttemptCount and local Debug only. Old rejected telegram_400/Sent/SendStarted/uncertain rows
  remain consumed; no historical repair/replay. Other failures retain Warning with closed stage/code.
  Existing-project `TenantWeekly*Tests.cs` cover boundaries/isolation/real-SDK delivery; operator details in
  `docs/multiple-storefronts.md` and `docs/deployment.md`.

- Trial logger controls (2026-10-05): owned **🗽 Admin → 🔔 لاگ اکانت تست** uses
  `TelegramBotService.TrialAccountLogging.cs` and singleton `TrialAccountLoggingSettings`; root
  `trialAccountLoggingEnabled` defaults **false**, persists via the shared byte-preserving root-boolean editor.
  Explicit targets, 10-minute expiry, allow-list checks and revision rejection protect live changes.
  Typed `1002/TrialAccount` (Html) and `1003/TrialAccountPayment` (Payment) are gated only by the Telegram
  provider before enqueue/formatting; all owned/tenant free and paid test acquisition audits share the flag.
  Issuance, eligibility, local diagnostics, other logs and paid-trial backup intents remain unchanged;
  previously queued logs are not purged. Existing logging/callback suites cover persistence, authorization,
  stale/expired controls and financial backup invariants; operator guidance in `docs/deployment.md`.

- Public-channel posts: owned super-admin **📣 پست عمومی کانال‌ها** uses
  `TelegramBotService.ChannelPosts.cs` / singleton-hosted `PublicChannelPostManager` (core, Preparation,
  Publication partials) / immutable `Domain/PublicChannelPost.cs`. Private real preview precedes one-shot
  confirmation; text or 1–10 photos, one caption, explicit UTF-16 entities and per-bot/channel footer links.
  Inventory is current Owned registry + detached Tenant DB rows; only enabled, identity-bound bots with public
  associated channels and actual post permission participate. Alias dedup is per bot/channel, not global;
  each target uploads cached source-photo bytes through its own bot, never cross-token file IDs/private customers.
  Worker freezes targets/content, rechecks consent/identity/association/permission before each POST/retry;
  only explicit 429 + nonnegative RetryAfter retries. Ambiguous sends are uncertain, never automatically resent.
  Bounded nonwaiting queue, cancellable previews, owned temp assets, ten-minute drafts/results; restart drops
  jobs without replay. `PublicChannelPostTests.cs` covers real-SDK authorization/media/limits/races/failures;
  constructor-only callers use the real inactive manager from `PublicChannelPostTestSupport.cs`.
  The Host links only reviewed compatibility sources (including `Data/*.cs`), release notes and assets.
  Keep published files out of the source tree. Never publish private runtime Data or remove user-owned old artifacts.

- Tenant public-channel consent: `BotInstance`/runtime `TenantPublicChannelPostsEnabled` defaults true via
  `20261005120000_AddTenantPublicChannelPostsEnabled` (users.db only). Selected-store owner `channelposts`
  callbacks reuse store addressing, explicit state, expiry/revision and optimistic writes; no token/channel
  probe, receiver restart, Enabled/forced-join/customer-broadcast/financial change. Reset and invalid-token
  cleanup deliberately preserve an explicit opt-out. Registry load/upsert retains it independently per store.
  `Adminbot.Tests/PublicChannelPostPreferenceTests.cs` covers migration/EF/raw-SQL defaults, false persistence,
  allocator replay, owner/store/revision isolation and probe-free toggles.

- Owner official gateway recovery: selected-store **✅ تایید دستی پرداخت درگاه** prompts for the public
  tenant `OrderId` (trim only; nonempty, max 140) through `TenantBotService.OwnerGatewayRecovery.cs`; cancel/
  navigation clears only this owned-bot/user input. `TenantBotService.GatewayRecovery.cs` reloads exact
  store/owner/order and reciprocal invoice links, freshly verifies AtlasPay/UniquePay/HooshPay/Tetraminator/
  NOWPayments, then reuses existing idempotent purchase/renewal fulfillment and frozen financial amounts.
  AtlasPay/UniquePay share callback/worker reconciliation gates; terminal caches and closed new-admission
  flags cannot replace fresh proof or forfeit issued invoices. No owner provisional override or card/wallet
  top-up conversion. Only a durable explicit-owner event plus definitive XUI rejection/no financial evidence
  may reopen its exact quarantined fulfillment claim; uncertain/applied operations never get a blind POST.
  UniquePay settlement now looks up solely persisted `TenantBotOrderId`, never merchant-hash OR fallback.
  `Adminbot.Tests/TenantOwnerGatewayRecoveryTests.cs` covers cross-store/actor isolation, fresh proof and
  concurrent rejected-attempt recovery without duplicate XUI/profit/ledger effects; operator steps in
  `docs/multiple-storefronts.md` and `docs/deployment.md`.

- Global commercial admission: `Domain/ServiceSalesAvailability.cs` publishes one singleton snapshot for every
  owned/tenant bot. Configured super-admins use owned **🗽 Admin → 📊 کنترل فروش و تمدید** for six independent
  normal/national/unlimited Sale/Renewal switches; missing root keys default open. `TelegramBotService.SalesControls.cs`
  uses explicit target state, revision and 10-minute expiry; tenant owners/colleagues cannot change global policy.
  Persist-before-publish edits only `normalSaleEnabled`, `normalRenewalEnabled`, `nationalSaleEnabled`,
  `nationalRenewalEnabled`, `unlimitedSaleEnabled`, `unlimitedRenewalEnabled` in the existing runtime JSON.
  `RootBooleanJsonFileEditor` serializes per-file writes across commercial, gateway and download toggles.
  Owned/tenant selectors, stale/restored selections, pending order/quote insertion and first invoice/debit/panel
  admission recheck the operation; pricing and paid fulfillment remain ungated. Issued invoices, exact committed
  debit receipts and started/applied/ambiguous mutations keep recovery/settlement. Actual card receipt images
  remain evidence; closure prevents fresh courtesy clients. Free trials/admin compensation are not paid sales.
  Discount/wallet admission requires the shared policy (missing injection fails closed); recovery-only construction
  remains valid. A closure before any wallet call releases only its exact unused frozen claim, never uncertain money.

- Owned colleague trials (2026-10-01): `TryHandleTrialAsync` admits active, unblocked colleagues without the
  ordinary phone/30-day gate. Startup `colleagueDailyFreeTrialLimit` defaults to 3; nonnegative, zero=paid-only.
  One global Telegram-user allowance spans all owned bots and both types, resetting at Tehran midnight.
  `ColleagueTrialQuotaStore` / `ColleagueTrialGrant` / migration `20261001120000_AddColleagueTrialGrants`
  retain request identities forever; Reserved/Uncertain/Consumed occupy slots, proven non-creation releases.
  One durable executor per free/paid request; missing/Reserved after restart remains held, never a replay.
  After exhaustion the SAME 1 GiB normal / 100 MiB national, three-day test is offered at colleague GiB/day
  rates rounded upward to whole toman. `x3:ct` inline approval binds original bot/actor/grant/displayed price;
  stale prices cannot debit, funded recovery survives /start. Debit/refund receipt keys are unique; only
  definitive non-creation permits an exact original debit refund. Existing wallet worker repairs owed refunds
  and ledger independently of conversation state; Applied/ambiguous creation never permits blind refunds.
- Current uncompressed `errors-14050709.log` identifies QuoteId=1 as an 8 s foreground edit deadline,
  not message-not-modified. Uncertain purchase quote edits expire/tombstone without replacement; only
  definitive Telegram 4xx rejection permits replacement, and known 400 no-op remains success.

- Telegram queue/request observability (2026-10-01): dominant predecessor = largest positive execution/wait
  overlap, exact SQLite ticks, lower sequence on ties; payload-free and bounded to the persisted claim time.
  `TelegramQueueDelayIncidentAggregator` coalesces connected lane waits: first report, fixed 10 s batches/idle
  expiry, >=30 s/doubling escalation; 1024 lanes/reports plus marked mixed-lane overflow; counts are NEW victims.
  Full per-update waits and request outcomes stay local; `Telegram queue-delay incident.` summaries stay operator-visible.
  Foreground kind/outcome/timing/API-code metadata distinguishes one request from sequential calls without new retries
  or budget changes. `Provisional tenant card account created.` is local-only; provisioning runtime is untouched.
  Historical 14177/14187 payloads/stage timings are absent from available archives: exact old slow path is unproven.
  Observe new local request records plus watchdog count/elapsed fields in production; local file minimum still applies.

- Tenant callback reliability (2026-10-01): owner discount rendering uses `EditMessageTextAllowNoOpAsync`,
  shared with the existing best-effort editor: only Telegram 400/message-not-modified is success;
  other owner discount edit errors and cancellation propagate to the durable inbox. Owner-panel getMe
  uses singleton `TenantOwnerTokenProbeCache` / injectable `ITelegramTokenProbe`: fixed 2 s deadline,
  512 LRU tenant/SHA-256-token entries, 3 min success / 20 s transient-or-unavailable TTL, single flight.
  Save/reset/invalid cleanup invalidate immediately after commit; detached old probes cannot refill
  the cache, and reload + identity/revision + workflow concurrency checks prevent stale cleanup.
  Transients never persist invalid health or erase settings; only authoritative rejection cleans identity.
  Probe waits report `TelegramProbe`; scheduler API failures keep `ErrorType`, add numeric `ErrorCode`
  and shared sanitized `ReasonCode`, never exception payloads. Regressions: `TenantDiscountTests.cs`,
  `TenantOwnerTokenProbeTests.cs`, `TelegramSchedulerDiagnosticsTests.cs`; FIFO/concurrency unchanged.

- Tenant activation/pricing fixes (2026-10-02): `BotClientProvider.GetClientForCapabilityProbe` resolves only an exact,
  non-tokenless bot for authorized pre-activation reads, including disabled tenants. `GetClient` keeps enabled/identity
  checks BEFORE cache access; a successful probe cannot enable delivery or register a receiver. Forced-join activation
  uses this path so a disabled storefront can prove its own channel-administrator capability before being enabled.
  Pricing errors longer than 200 characters use a short callback alert; the editor retains the complete diagnostics
  and incomplete manual saves retain the draft and active pricing mode. Native Windows verification: two targeted
  regressions, real-SDK isolated activation/pricing replay, and single-project Linux publish; no WSL or production DB writes.

- Pricing (phase 4): `src/Adminbot.Domain/Pricing` owns role rates, decimal metered components,
  trial bytes, unit ceilings, batch totals and cost floors. `src/Adminbot.Application/Pricing/StorefrontQuote`
  quotes one authorized selection; `XuiV3PurchaseService.ResolveTenantQuote` supplies both roles
  from one generation. Apply markup to the **rounded account cost**, never to rounded display lines.
  `src/Adminbot.Domain/Discounts/DiscountTerms` floors a percentage of gross, then caps
  by maximum and margin. `TenantDiscountService` retains scope, admission and redemption writes.
  See `PricingPolicyTests` and `TenantPricingModesTests`. Never reprice a paid order.
- Tenant storefront pricing: `BotInstance.TenantPricingMode` defaults to `percent` (zero markup
  charges the public catalog, positive markup charges colleague cost plus percentage; unlimited
  `TenantUsesUserPrice` retains public priority). `manual` instead prices normal GB/day, national
  GB and each tenant-visible unlimited plan from tenant-scoped fields/nested service+plan JSON.
  `TenantStorefrontPricing` validates case-insensitive keys, whole-toman rates, completeness and
  current colleague floors; invalid/missing selections are hidden or explicitly rejected, never
  charged at public prices. `TenantBotService.Pricing.cs` owns the revision/nonce-bound owner
  draft editor and authenticated mode changes. Manual purchase quotes bind message and gross/base;
  a changed rate expires an unpaid quote. Renewal previews bind gross/base in bot-scoped state
  and re-prompt on change before order creation; admitted orders retain frozen sale/base/profit.
  Migration `20260929160000_AddTenantStorefrontPricingModes` changes only users.db and preserves
  legacy percent settings. Full storefront reset clears the manual fields; invalid-token cleanup
  preserves them. See `Adminbot.Tests/TenantPricingModesTests.cs` for real owner/customer callbacks.
  Validation diagnostics can exceed `answerCallbackQuery`'s 200-character limit; keep full details in the editor,
  not in the callback alert. Never hide missing rates or activate manual mode after a failed completeness check.

- Tenant storefront discount codes: `Domain/TenantDiscount.cs`, `TenantDiscountService`, and
  `20260929150000_AddTenantDiscountCodes` add per-bot owner definitions, message-bound two-hour
  purchase quotes, immutable net order snapshots, and one unique redemption per order in `users.db`.
  Codes are ASCII 3–32, uppercase, unique only among live definitions in the same store; owner
  edit/disable/delete/reset is exact-store authorized and preserves historical claims. Fixed or
  percent discounts use a gross minimum, optional maximum, and a colleague-cost profit floor.
  Purchase preview binds bot/sender/chat/message/selection; `TN:DQ` admits one frozen method and
  refuses old full-price buttons on quoted messages. Renewal preview snapshots the selected code
  and tariff in bot-scoped state, then reserves the pending net order at confirmation; changed
  codes/tariffs fail closed with explicit gross retry, never silent fallback. Gateway/card/wallet
  use the stored net. Wallet quote admission shares the users.db reservation transaction and
  charges once through an immutable credentials.db debit key; insufficient funds release only
  after a definitive no-debit decision, ambiguity retains capacity. `TenantDiscountReservationWorker`
  consumes verified paid claims even if delivery fails, frees expired unselected renewals/cards
  after two hours without receipt, terminal unpaid invoices and verified wallet refunds, but
  never frees uncertain gateway attempts or submitted card receipts. See
  `Adminbot.Tests/TenantDiscountTests.cs` for cross-store, net-price, replay and expiry scenarios.
  Purchase quote rendering also uses the no-op-aware editor: identical text/markup preserves or completes
  the same message binding without warnings, replacement checkout messages, orders or reservations.
  Genuine edit failures retain send/rebind plus an expired marker on the old message.
  Owner draft/field prompts include ASCII numeric examples, fixed/capped-percent definitions, per-code
  shared paid/reserved capacity, gross minimum, scope and margin guidance. Examples are not presets.
  Code application in purchase/renewal is a typed message, not a live callback; no success popup is added.

- Super-admin issuance passes the authenticated sender id from `XuiV3AdminFlowService` through confirmation,
  single creation and bulk creation to `XuiV3PurchaseService`. The global `AdminsUserIds` allow-list is rechecked;
  only this explicit issuance context bypasses metered `minimumTrafficGb`. Recipient/audit ids and colleague pricing
  never grant an exemption. Positive traffic and all other catalog validation remain required. Customer/tenant
  purchases retain the normal-service 10 GB minimum. Regression: `AdminIssuanceMinimumTrafficTests.cs`.

- Central tenant top-up reporting: `TenantWalletOwnerTopUpMirrorService` reads immutable customer and owner wallet
  receipts after the existing credits, then persists one `tenant-owner-topup-report:{provider}:{paymentId}:{owner}`
  notification and emits the same HTML report centrally. Equal customer/owner ids reuse one receipt; personal cards
  are excluded. Replay/reconciliation repairs missing reports. `PaymentSettlementNotification.IsTenantOwnerReport`
  is a nonmapped discriminator using existing unique keys (no migration); historical keys remain customer notices.
  The notification worker routes only this kind through Sales Assistant, preserving customer origin identity checks
  and existing ambiguous-delivery review. No bulk historical report backfill. Owner panel `set:customer-balance`
  checks fresh selected-store ownership plus BotUserStates membership before showing a read-only global balance.
  Customer wallet home shows numeric id/balance only. See `docs/tenant-wallet-reporting.md`.

- Tenant customer wallet uses two independent, persisted gates per storefront. A configured super-admin grants
  identity-bound eligibility through owned `/tenantwallet [search]`; that grant alone never exposes or spends the wallet.
  The exact persisted tenant owner must then opt in from that storefront's owner panel. Final admission requires: store
  enabled + current bot/owner identities still matching the grant + owner opt-in. Owner callbacks can never create grant
  metadata; attempting to enable before a valid grant fails closed. Super-admin revocation clears both grant and owner
  opt-in immediately for new work, while paid-invoice settlement and committed-debit recovery remain independent.
  This exposes the existing GLOBAL TelegramUserId wallet, never a tenant balance. `WalletChargeApplicationService` shares
  central gateway creation with owned flow; existing personal-card approval credits only the customer without owner mirror.
  Five central providers persist immutable origin,
  exclude tenant referrals and enqueue delivery through the original tenant. `TenantCustomerWalletFunding` uses atomic
  sufficient-balance debit `tenant-customer-wallet:{orderId}:debit`. Before XUI, fulfillment also reserves local owner
  base cost with `:owner-base-cost` (no overdraft, site fallback or separate profit credit). Proven rejection can
  refund the customer and matching reservation once; ambiguity never authorizes a refund. Migration
  `20260924023225_TenantCustomerWalletOwnerActivation` adds the owner opt-in with default false, so existing and future
  storefronts remain fail-closed until the owner explicitly enables after grant. See `docs/tenant-customer-wallet.md`.

- Telegram.Bot is pinned to stable 22.10.3.2. API methods no longer use Async suffixes (`SendMessage`, `SendRequest`);
  markup uses `ReplyMarkup`, files use `TGFile`, and client BotId is non-nullable. Decorators retain delivery budgets.
  Runtime clients disable SDK automatic retries (`RetryCount=0`) to preserve application retry ownership.
  Durable updates use `JsonBotAPI.Options` with System.Text.Json, retaining the previous Bot API JSON wire format.
  `TelegramUpdateLegacyJsonTests.cs` directly persists a v19-generated callback JSON fixture to temporary SQLite,
  then verifies v22 ClaimAsync routing, nested data and single-claim state. Its one filtered regression passed.
  See `docs/telegram-bot-22-upgrade.md` for compatibility changes, file inventory and verification.

- Website outbox: `GozargahSyncSemantics` compares canonical payload plus ownership, excluding tracking_code.
  `QueueAndSendAsync` and retries share UUID/email admission; unchanged updates create no event or HTTP mutation.
  `Sync Gozargah Site` reports aggregate changed/unchanged counts. Retry cycles compact <=100 terminal rows older
  than `GozargahSiteSyncRetentionDays` (30 default), retaining latest success/deletion state; unresolved rows never purge.
  No schema/index change; see `docs/gozargah-sync-retention.md` for audit and optional manual VACUUM guidance.

- Owner access/funding: `TenantAccessService` rejects missing/blocked owners; manual Enabled remains separate.
  Bot balance >0 OR usable Gozargah wallet >= `tenantMinimumSiteWalletToman` (default 200000 toman) restores
  saved payment preferences. `InsufficientFunding` still allows customer access, but new external payments use
  the live owned-bot central gateway set and exclude the personal card. Website unavailability does not stop the bot.
  Negative local wallets trigger owner-wide partial/full website repayment through `TenantDebtTransfer` and existing
  website debit receipts; only confirmed debit authorizes unique local credit. One pending transfer per owner, no
  uncertain replay. `WalletOperationReconciliationService` recovers local credits after restart without remote calls.
  Migration `20260907120000_TenantDebtTransfers` creates empty audit storage; never downgrade with transfers present.
  Menus display `🌟اکانت تست`; the former label remains input-only for old keyboards. Ordinary trial policy is unchanged.

- Tenant gateway/trial completion: `TenantBotService` logs readable customer gateways separately from owner funding
  and routes `🌟اکانت تست` to `XuiV3BotFlowService.TryHandleTrialAsync`. Tenant phone admission stays required; owned
  ordinary trial phone admission follows the owned switch. Trial limits remain 100 MiB national or 1 GiB normal,
  three days, thirty days per type/bot/user.
  `TelegramPhoneVerification` shares owned/tenant Contact validation with each bot's own support/menu.
  `XuiV3PurchaseService` retains store, owner and recipient in tenant trial metadata; no tenant wallet/order/profit effects.

## Purpose

Adminbot is a multi-brand Telegram sales bot for XUI/3x-ui VPN accounts. It supports owned bots, colleague-owned tenant storefront bots, wallet payments, payment gateways, card-to-card tenant receipts, broadcast jobs, XUI v3 account management, and optional sync with `gozargah.network`.

## Entry Points

- Payment-log backup intent is now a global `DatabaseBackupState` watermark in `telegram-log-outbox.db`.
  `TelegramLogOutbox.EnqueueAsync` atomically increments it with Payment insertion; delivery/ACK/retry never
  requests a backup. The tracked dispatcher backup worker captures Requested before snapshotting and advances
  Covered only after both SQLite online backups upload. Historical rows bootstrap one generation once, and
  requests arriving during upload coalesce into one follow-up. Production uses the configured central backup
  destination. See `docs/backup-recovery.md` and `Adminbot.Tests/BackupRecoveryTests.cs`.
  Backup wakeups occur only after durable Payment commit; idle recovery scans default to ten seconds.
  Blank global destinations fall through to default-owned then persisted fallback. Logging classification is
  explicit: `LogPayment` (EventId 1000/Payment) = financial audit only (settlement, wallet credit/debit/refund,
  purchase, renewal, referral reward, admin wallet adjustment) = durable Telegram HTML + requests DB backup.
  `LogTelegramHtml` (EventId 1001/TelegramHtml) = important non-financial operational/security/admin audit
  (tenant lifecycle, admin phone verification, admin role changes, colleague/cooperation requests, XUI link
  changes, account deletion, XUI operation outcomes) = durable Telegram HTML, no DB backup. Ordinary
  `LogInformation` = plain memory-only best-effort logs. See `docs/backup-recovery.md`.

- `src/Adminbot.Host/Program.cs` and `Hosting/Program.*.cs`: entry point, DI, storage, configuration and listeners.
- `Services/BotRuntimeServices.cs`: bot registry, bot context accessor, bot client provider, and multi-bot receiver startup.
  Every receiver generation first proves that no webhook remains. Transient webhook GET/delete/verification failures
  leave the bot enabled and enter host-lifetime recovery with capped exponential backoff; runtime webhook conflicts use
  the same bot-scoped recovery. Per-bot lifecycle gates plus the receiver registry remain the single-receiver boundary,
  while a genuine second-process `getUpdates` conflict is stopped for operator review rather than auto-restarted.
- `Services/TelegramBotService.cs`: main dispatcher for owned bots and legacy/admin/customer flows.
- `Services/TenantBotService.cs`: tenant owner panel and tenant customer storefront flows.
- `src/Adminbot.Web/PaymentController.cs`: IPN endpoints and callback transport; never writes a balance.
- `Services/TelegramUpdateScheduler.cs` + `Services/TelegramUpdateInboxStore.cs` + `Services/TelegramUpdateExecutor.cs`:
  durable bounded Telegram update inbox in `users.db`. Receivers only persist updates; the scheduler claims and
  executes them with per-bot/per-user FIFO lanes, weighted round-robin, bounded concurrency, startup recovery, and
  shutdown drain (see the Durable Telegram Inbox section below).

## Build and Publish

- Whole-solution coverage: `python3 -B scripts/phase0-coverage.py --solution coverage.json` requires the
  host and seven production libraries. Compare non-migration lines, not the generated EF total.
- Restore/build: `dotnet tool restore`, `dotnet restore`, then
  `dotnet build Adminbot.sln --configuration Release --no-restore`. The repo-local manifest pins `dotnet-ef` to the
  same 10.0.8 release as EF runtime/design packages.
- Before publish, CI and deployment run `dotnet ef migrations has-pending-model-changes` independently for
  `UserDbContext` (host) and `CredentialsDbContext` (`--project src/Adminbot.Persistence/Adminbot.Persistence.csproj`,
  same host startup project). Publish then targets a new directory and the exact published `Adminbot
  --migration-check` executable validates fresh databases and SQLite online-backup copies; this mode starts no host,
  HTTP listener, Telegram receiver, hosted worker, or remote logger. The same non-serving shape is used by
  `--recover-missed-tenant-card-receipts` (see the tenant receipt recovery notes below).
- Product version is compiled from `src/Adminbot.Host/Adminbot.Host.csproj`; `scripts/product_release.py` checks the embedded
  `releases/versions`, changelog and owner approval. `ReleaseHistory` filters owned/tenant outcomes;
  `BotVersionFlow` offers private `/version` / `🆕 تغییرات ربات`. `ReleaseNoticeStore` conditionally claims
  `ReleaseNoticeReceipts` (bot/sender/sortable version); never replay uncertain sends or prune on /start.
- The [workflow](.github/workflows/deploy-production.yml) verifies through `scripts/verify-release.sh`:
  clean exact SHA, complete Release build/discovery/test run with explicit TRX proof, both EF model checks,
  application-only linux-x64 publish, assets and fresh published migration preflight. `45fc9c5`'s explicit
  failure propagation is retained; bounded commands do not rely on conditional-subshell errexit.
  The historical tenant-wallet downgrade regression seeds paid evidence at its old migration boundary instead
  of invoking current storefront admission, which requires the later `TenantCustomerBlocks` table.
  `scripts/release-artifact.py` binds the data-free runtime archive to commit/runtime and file checksums/modes.
  Actions proves upload/exact-ID download/checksum round trip on every verification; Production verifies again
  and runs copy-only migration and configuration preflight. Push/dispatch never deploy. Only owner-approved
  PR merges to current main qualify. `scripts/deploy-production.sh` holds the lock through `activate_release.py`;
  shared Data, atomic current switch, `ReleaseReadiness` challenge and conditional binary rollback only.
  `scripts/deploy-workflow.tests.py` checks the event matrix and intact verification/artifact gates without secrets/SSH.
  Telemetry graceful-restart regression uses the unchanged five-second production drain budget (not the one-second fixture),
  asserting zero loss/failure for both writers and all 41 records; forced-cancellation tests retain short deadlines.
  `scripts/deploy-production.tests.sh` exercises failure blocking, archive safety, timeout and real state preservation.
  Requires operator bootstrap, Python3/GNU timeout/Git/flock and .NET runtime, not SDK. See `docs/deployment.md`.
- Server publish: `dotnet publish src/Adminbot.Host/Adminbot.Host.csproj -c Release -f net10.0 -r linux-x64 --self-contained false`.
  `Data/**` is excluded because databases, production configuration, certificates, and the runtime plan catalog are
  shared state rather than release artifacts.
- `python3 scripts/verify-projects.py` checks evaluated project edges and source ownership; update its allowlist
  when introducing a layer. `scripts/verify-release.sh` discovers and checks a TRX per active suite. Currently
  `Adminbot.Tests` alone runs the architecture, application, contract and integration tests and never ships.
- `Directory.Packages.props` explicitly pins `SQLitePCLRaw.bundle_e_sqlite3` to patched 2.1.12 so EF Core's native
  SQLite library, provider, and core packages resolve as one compatible family instead of vulnerable 2.1.11.

## Data Stores

- `Data/UserDbContext.cs`: bot state, tenant bot settings, payment records, broadcast jobs, wallet ledger, global referral relationships/events/rewards, tenant orders, Gozargah sync outbox, owned-wallet settlement-notification outbox, weekly usage-report dispatch leases, durable XUI volume-reminder cycles/claims, the durable Telegram update inbox (`TelegramUpdateInbox`), and XUI creation reservations (`XuiV3CreationOperations`).
- `src/Adminbot.Persistence/Wallets/CredentialsDbContext.cs`: shared user wallet/profile data plus the append-only durable `WalletOperations`
  receipt table (balance mutation + receipt commit atomically in one credentials.db transaction; see the Wallet
  Operations section). Referral must not add tables, columns, or models to this database.
- `Data/configuration.json`: app-level settings and owned bot configs. Secrets live here locally and must not be copied into docs.
- `Domain/ApplicationConfigurationSource.cs` pins one layout under the explicit host content root. Default: the two
  existing files. Only `Data/configuration.mode` = `split-v1` selects `Data/Configuration/`. Never mix the layouts,
  recover from an example, infer activation from a directory or copy private data into an artifact.
- `Data/configuration.example.json`: sanitized configuration template including referral, four-gateway enable/readiness, panel, and bot logger/backup channel settings; all gateway switches and secrets default to off/empty placeholders. Its first key is a `_readme` array that states it is an illustrative template and NOT a schema or key whitelist, and that it must never be used to prune a real configuration. Eight test files load it as configuration, so every value added to it is deliberately equal to the documented `AppConfig` default (zero behavior change) and deployment-specific sections (pricing tables, Gozargah site sync, TLS paths, `DatabaseCleanup`/`Performance`, legacy single-bot fallback keys) stay intentionally omitted. See `docs/deployment.md` → “Configuration change safety”.
- Startup configuration validation (`Domain/ConfigurationPreflight.cs`) is the single cross-cutting configuration gate. `ValidateEnabledFeatures` is **fatal** and runs in `Program.Main` beside the per-feature `Validate*` methods, before DI and before any migration: it rejects an explicitly enabled feature whose required panel URL is missing/unusable (`volumeExpirationReminderEnabled` + no `xuiV3ApiBaseUrl`), a non-blank `xuiV3ApiBaseUrl` that is not an absolute HTTP/HTTPS URL, and `userDatabasePath`/`credentialsDatabasePath` resolving to the same file. `AccountExpiryReminderEnabled` is deliberately **not** a fatal gate because it defaults to `true`, which would make an intentionally panel-less deployment unbootable. `DescribeStartupReport` is **warn-only**, runs after bot hydration, and reports a missing Telegram logger channel, a missing backup channel, and a missing panel URL. The validator never reads/rewrites/prunes/backfills a configuration file, never rejects an unknown key (the binder ignores them, so older and newer configurations stay mutually usable), and never echoes a configured value, chat id, token, or secret. Tests: `Adminbot.Tests/ConfigurationPreflightTests.cs`.
- `Data/xui-v3-service-plans.json`: XUI v3 service catalog, inbounds, metered per-GB/per-day/lifetime pricing,
  duration availability, unlimited fair-usage plans, per-storefront unlimited audience/price policies, and
  `minimumTrafficGb`.
- [Phase 3 configuration runbook](docs/configuration/README.md): offline `--configuration-export` creates a
  fresh candidate; `--configuration-compare` verifies lossless parity before a separate operator cutover. Keep both
  originals. `Domain/Configuration/` owns section routing, private references, shared inbound groups and plan policies.
  `Program.ValidateConfiguration` and `RuntimeConfigurationProvider` gate startup, preflight and validated reload.
  Invalid changes retain the last complete snapshot. Startup options still need restart. Five panel editors target
  their module atomically. `ResolveTenantQuote` freezes both roles together; never reprice a paid order.
- Historical migration filenames and `[Migration("timestamp_name")]` ids are immutable database history. Their CLR
  types use PascalCase to keep current compilers warning-free; never rename the files or attribute ids as cleanup.

## Core Services

- `Services/XuiV3PurchaseService.cs`: resolves service selections, validates plan rules, centralizes owned/tenant
  unlimited-plan audience checks separately from role pricing, builds XUI v3 account metadata, and creates accounts.
  `NormalizeOptionalUserComment` converts empty/skip input to null and omits it from new panel metadata, while keeping
  technical ownership/Telegram fields intact.
- `Services/XuiOperationTiming.cs`: ambient monotonic timing scope for XUI audits. The v3 transport sums complete
  logical panel calls (including retries/backoff); legacy v2 routes wrap their panel calls explicitly. Central create,
  renew, delete, activation, comment/link edit, trial, bulk-admin, and tenant fulfillment logs show both
  `MM:SS.mmm` panel API time and end-to-end execution time. Total minutes are unbounded; total time includes local
  persistence, settlement, Telegram delivery, and bulk pacing performed after execution starts, but excludes customer
  confirmation/payment waiting. Link-change recovery preserves durable total time while API time covers only the
  current process attempt.
- `Services/XuiV3BotFlowService.cs`: shared customer account flows for owned and tenant bots: purchase, renewal,
  search, account list, link/comment changes, delete, state callbacks, and owner-checked configuration delivery. All
  owned account cards use one source-aware action keyboard; `x3:acfg:{clientId}:{proof}` reloads ownership, reads
  `subLinks/{subId}` with `links/{email}` fallback, deduplicates URLs ordinally, and sends short results as escaped HTML
  or long results as an in-memory UTF-8 file. The API adapter accepts raw arrays and standard envelopes and disables
  automatic URI-logging retries for these identifier-bearing paths. SubId, URLs, response bodies, tokens, and private
  request URIs must never enter callbacks or logs; non-owner exact-identifier results retain a restricted renewal-only
  menu and never receive usage details, configuration delivery, or management actions.
- `Services/TelegramNavigationCommandParser.cs`: validates bot-addressed `/start` commands and the owned-only `/refresh`
  alias, including `@BotUsername`, optional start payloads, and the legacy `/start=payload` form. The main dispatcher
  clears both the current `BotId + TelegramUserId` conversation row and bot-scoped in-memory XUI purchase selection
  before blocked-user, forced-join, tenant, regular-user, or super-admin flows. Access gates still control menu display;
  payment/referral payloads keep their existing side effects, and no wallet, ledger, order, payment, account, referral,
  long-lived counter, or other bot's state is deleted. Tenant bots accept only `/start`; owned command menus publish
  both `/start` and `/refresh` whenever their runtime starts.
- Owned purchase/renewal insufficient-balance messages expose `wallet:charge`. The dispatcher trusts only the callback sender, clears that bot's persisted state plus its in-memory XUI selection, edits the source message, and opens the same live-gateway charge menu as `💰شارژ حساب کاربری`; tenant storefronts never receive this shortcut.
- `Services/XuiV3RenewalPolicy.cs`: central renewal payload calculation for metered, national, and unlimited accounts.
- `Services/XuiV3RenewalClientActivation.cs`: the single post-renewal activation step shared by owned-bot customer,
  tenant storefront, and super-admin foreground renewals only. It reads the panel client after the
  accepted renewal mutation, does nothing when the client is already enabled, and otherwise clears a remaining disable
  flag through the ordinary enable update, then proves the state by read-back. A renewal the panel did not accept, an
  unreadable client, and a panel failure never mutate anything; the outcome is a closed-vocabulary status recorded in
  audit fields and operator warnings. Quota, expiry, identity, and ownership are preserved and the step is idempotent.
- `Services/XuiV3RenewalOperationStore.cs` + `src/Adminbot.Domain/Renewals/XuiV3RenewalOperation.cs`: durable renewal saga in
  `users.db`. `MutationStartedAtUtc` is persisted immediately before the only permitted `UpdateClient` POST; processing
  or ambiguous operations are never replayed, even when GET temporarily shows the target absent. A filtered unique
  `AccountLockKey` prefers normalized panel UUID and falls back to normalized email, and remains held for pending,
  processing, ambiguous/manual-review, and applied-but-unsettled work. Only a proven failure (including an expired
  pre-dispatch lease), reviewed abandonment or successful settlement releases it. Recovery leases permit GET-only
  detailed reconciliation with bounded exponential backoff, settles recovered owned/tenant operations through their
  existing idempotency boundaries, and escalates unavailable evidence after 12 attempts/24 hours. Migration
  `20260820061906_AddXuiV3RenewalRecoverySafetyBoundary` sets `RecoveryEligible=false` and parks every historical
  pending/processing/ambiguous/applied-unsettled operation in manual review. Only post-migration inserts explicitly set
  eligibility true; every worker claim is eligibility-filtered, and the migration never debits wallets, repairs orders,
  settles history, or calls XUI. `20260820102235_AddXuiV3RenewalReconciliationEvidence` adds only nullable comparison/
  pre-snapshot evidence and a zero observation counter; it performs no status or financial backfill. See Current
  Gotchas for the five-state comparator, identity-safe direct/list read, ten-minute proven-pre-state unlock, and the
  exact renewal-controlled fields. New operations still use a unique full-list identity snapshot before mutation, but
  inbound attachment membership is valid when empty and is not changed or compared by renewal.
- Manual-review lifecycle: `Services/XuiV3RenewalManualReviewService.cs` (durable resolution workflow),
  `Services/XuiV3RenewalManualReviewAdminService.cs` (super-admin screen), `Services/XuiV3RenewalAppliedSettlementRouter.cs`
  (the single owned/tenant settlement entry shared with background recovery), and `Domain/XuiV3RenewalBlockingNotice.cs`
  (state-aware customer wording). An operation locked in `manual_review` can be re-checked read-only (`ReprobeAsync`),
  confirmed applied only from a fresh GET comparison of `Applied` and then settled through the existing exactly-once
  path, or abandoned as not applied. Abandonment requires `manual_review` + `pending` settlement, no wallet-ledger row,
  no credentials wallet receipt, and no `site:{userId}:xui-v3-client:{operationId}` website receipt; a recovery-eligible
  row additionally needs a fresh `DefinitelyPreMutation` comparison, while a `RecoveryEligible=false` historical row
  needs an explicit super-admin override. Success writes `failed`, clears `AccountLockKey`, the recovery claim and its
  schedule, and records the resolving admin plus a closed-vocabulary resolution; rows are never deleted. Migration
  `20260919210134_AddXuiV3RenewalManualReviewLifecycle` adds only nullable columns plus one index. The single operator
  alert per escalation is claimed atomically through `ManualReviewNotifiedAtUtc`, and `XuiV3RenewalRecoveryService`
  sweeps unnotified rows (including legacy recovery-ineligible locks) so a crash between escalation and alerting, or a
  pre-deployment lock, still surfaces exactly once. The administrator entry is the owned-bot super-admin reply action
  `🧾 بررسی دستی تمدید` and the callbacks under the `x3mr:` prefix (`x3mr:a:` is only the confirmation prompt; the
  second, separate press uses `x3mr:a2:` or the override `x3mr:a3:`).
- `Services/XuiV3RenewalTargetParser.cs` + `XuiV3RenewalTargetResolver.cs`: shared side-effect-free exact renewal lookup
  for email, raw SubId/full subscription link, UUID, and VLESS/VMess/Trojan/Shadowsocks/Hysteria configurations. One
  fresh `clients/list` snapshot must produce exactly one client; configuration matching trusts only embedded UUID or
  protocol password, never host/fragment/display label. Password matching is ordinal and duplicate matches fail closed.
- `Services/XuiV3ClientPlanEligibility.cs`: checks whether an XUI client belongs to active service inbounds.
- `Services/XuiV3ClientUsageResolver.cs`: shared null-safe XUI list-response interpretation for consumption, quota,
  separate client/traffic/extension expiry evidence, `createdAt`, `updatedAt`, origin bot, and renewal metadata. Volume
  eligibility is a detailed sanitized result; time expiry is definitive only when every present panel source agrees.
  A missing nested `traffic` object falls back to top-level/extension fields.
- `Services/XuiV3VolumeExpirationReminderService.cs` + `XuiV3VolumeReminderStateStore.cs`: one-list-request
  30-minute 80/90/99 traffic reminder worker and users.db cycle/claim idempotency. Notifications are bot-scoped,
  separate per account, rate-limit-aware, and require a matching `BotUserState`. Contradictory list expiry versus
  current bot metadata is resolved by one identity-checked `GET clients/get/{email}` only; failures use durable
  per-client backoff and never consume a threshold. Migration `20260821203515_AddXuiV3VolumeReminderEligibilityDiagnostics`
  adds nullable sanitized decision/probe fields without backfill or changes to existing cycles.
- `Services/XuiV3ReminderCommentResolver.cs`: shared GET-only, identity-checked extraction of
  `XuiV3ClientMetadata.UserComment` for due time/volume reminders. Raw panel comments are never exposed; missing user
  comments omit the line, while unavailable/mismatched/malformed detail responses defer only that account before
  time dedup or volume claim. Legacy tenant-sale audit text stored in `UserComment` is treated as internal/absent. A
  detail GET already used for expiry verification is reused for comment extraction.
- `Services/XuiV3AdminFlowService.cs`: super-admin XUI v3 management flows. Historical sync, admin renewal, and
  expired-account deletion resolve tenant-created clients back to the storefront owner's Gozargah account while
  preserving the buyer's panel `tguserid`; missing tenant ownership fails closed.
- `Services/XuiV3LinkChangeOperationStore.cs`: per-operation users.db contexts, atomic confirmation, active-client uniqueness, leases, and bounded recovery state for link changes.
- `Services/XuiV3LinkChangeRecoveryService.cs`: hosted worker that resumes the exact persisted email/UUID/subId after ambiguous XUI responses or process restarts.
- `Services/BroadcastManager.cs`: a repeated confirmation keeps the original audience. Pin sender, tenant owner
  and management identity. Expired send fences become uncertain, not pending; only proven deferrals may retry.
  Payload and audience pages are cleared at completion. The final admin summary has a distinct send fence.
- `Services/SalesAssistantService.cs`: central assistant bot for tenant sale notifications and manual receipt approval.
  Receipt captions/details include an HTML-safe Telegram name link, username, numeric id, mapped payment provider, and
  catalog-aware plan label with historical-key fallback; photo-delivery fallback messages never expose raw exceptions.
- `Services/WalletLedgerService.cs`: append-only wallet ledger for credits/debits.
- `Services/ReferralService.cs`: global owned-bot relationship registration, reward calculation, users.db state/ledger idempotency, user stats, notifications, and startup reconciliation.
- `Domain/PaymentGatewayAvailability.cs`: process-wide live snapshot for HooshPay, Tetraminator, UniquePay, AtlasPay, and NOWPayments. Super-admin target-state callbacks use this service; only root `enabled` booleans are persisted through the byte-preserving atomic JSON editor. API credentials remain restart-loaded and are never displayed or logged.
- `Domain/ClientDownloadAvailability.cs` + `Services/ClientReleaseService.cs` + `Services/ClientDownloadFlow.cs`: global latest-client-software download menu for owned and tenant bots. One root boolean `latestClientDownloadEnabled` (optional; missing means disabled) is the only switch — not per tenant, not per bot, not in users.db — and a super-admin `📥 دانلود نرم‌افزار` panel toggles it live via the same byte-preserving revisioned editor, so newly rendered keyboards pick it up without a restart. Both bot families share one resolver: Windows uses GitHub `/releases/latest` for `2dust/v2rayN` and only the exact `v2rayN-windows-64.zip` asset; Android uses `/releases/latest` for `2dust/v2rayNG` and only `v2rayNG_{tag}_arm64-v8a.apk` (fallback requires exactly one safe `_arm64-v8a.apk` candidate and never the F-Droid build or another ABI); iOS is the fixed V2Box App Store URL with no provider call. Results are cached 30 minutes per repository with single-flight refresh, fall back to a stale last-known-good link for at most 24 hours (labelled as previously fetched), and otherwise answer as temporarily unavailable. Release-platform callbacks retain the closed set `APPDL:android|ios|windows`; stale reply keyboards and stale inline buttons re-check the live switch and perform no provider lookup when disabled. Only the vendor's absolute HTTPS URL is sent — archives are never uploaded through Telegram.
- The shared download selector appends `📲 Happ`; separate closed `APPDL:happ` / `APPDL:menu` navigation renders
  six exact vendor URL buttons (Android APK, Windows x64 EXE, macOS App Store, Linux x64 DEB, Apple TV and Android TV)
  plus `↩️ بازگشت به نرم‌افزارها` in new messages. Both bot families recheck the live global switch before/after ACK;
  existing storefront/access routing stays in place. No Happ platform is added to the release enum, no GitHub API call,
  file transfer, state reset, configuration or migration is added. Existing `ClientDownloadTests.cs` covers parity,
  exact URLs, parent order, stale/invalid navigation and zero resolver calls.
- `Services/AppleMobileConfig/*`: shared owned/tenant iOS APN profile generator and Telegram flow. `AppleMobileConfigGenerator` emits a valid unsigned Apple plist entirely in memory using the modern `com.apple.cellular` payload (never deprecated `com.apple.apn.managed`), distinct root/payload UUIDs, `APNs` plus `AttachAPN`, PAP/CHAP, optional credentials, and protocol masks 1/2/3 for IPv4/IPv6/dual stack. Apple's documented roaming masks and optional `EnableXLAT464` are emitted only on the APNs item. The Telegram UX is intentionally narrower: it always generates dual-stack mask 3 (IPv4 + IPv6), asks no protocol or profile-name question, and offers verified presets for همراه اول=`mcinet`, ایرانسل=`mtnirancell`, رایتل=`RighTel`, شاتل موبایل=`shatelmobile`, plus custom APN. In owned bots, both this APN action and latest-client download live under `⚙️ مدیریت اکانت` instead of the home keyboard; tenant routing remains behind `EnsureTenantCustomerJoinAsync`. Generation and delivery stay in-memory and logs contain only sanitized metadata.
- APN document sends use the 24 s multipart foreground budget; ordinary prompts remain at 8 s. If Telegram does not
  acknowledge an APN upload, the bot does not resend it automatically, leaves bot-scoped input state intact, and
  reports uncertain delivery if a text reply is possible. After an acknowledged document, the state is cleared and a
  subsequent installation-text timeout cannot be reported as a failed profile. APN callback/timeout coverage lives in
  `Adminbot.Tests/AppleMobileConfigTelegramFlowTests.cs`.
- `Domain/UniquePay.cs`: UniquePay Bearer/form-urlencoded bot-gateway client, owned-wallet settlement, fail-closed authoritative verification for both official toman fee-payer contracts, durable settlement claims, restricted provisional OWNED credits, callback coordination, and bounded recovery polling. New invoice creation is single-attempt; inquiry is read-only. `CreationState` independently records `attempting`, `created`, `ambiguous`, `failed`, or `manual_review`: the one POST reservation is saved before network I/O, while HTTP 5xx/timeouts/disconnects/malformed success remain GET-only recoverable and can never authorize another create call.
- `Services/UsageAnalyticsService.cs`: completed Tehran-day aggregation of JSONL messages/callbacks, successful owned sales, and fulfilled tenant sales; excludes global super-admin ids and supports tenant bot filtering.
- `Services/UsageReportChartRenderer.cs`: cross-platform SkiaSharp high-resolution line-chart PNG renderer with
  explicit Y scales, every weekly/monthly date, adaptive value labels, point markers, and current-versus-previous weekly comparison. It uses
  the embedded OFL-licensed `Assets/Fonts/NotoSans-Regular.ttf`; never fall back to `SKTypeface.Default`, because
  minimal Linux hosts can silently render every chart label blank.
- `Services/WeeklyUsageReportHostedService.cs`: Saturday 00:01 Tehran, direct central logger through
  the default owned bot; tenant reports keep their own Saturday 00:00 schedule and destinations.
  Expired preparation can be reclaimed, not a crossed send boundary. Preserve the exact claim generation
  on completion and persist flood waits. Contention before delivery defers the global report to the next poll.
- `Services/PaymentSettlementNotificationWorker.cs` + `Domain/PaymentSettlementNotification.cs`: delivery-only owned-wallet
  success notification outbox. The first settlement credit and unique outbox row share one users.db save; a 15-second
  worker claims two-minute leases and performs bounded transient Telegram retries without any credentials.db, wallet,
  provider-settlement, tenant, or XUI dependency. Expired claims become `delivery_uncertain` and are never resent
  automatically because Telegram may already have accepted the message.
- `Domain/GozargahSite.cs`: Gozargah site API client, typed owner/buyer sync ownership, sync event models, mapping,
  and retry helpers. Tenant website events use the colleague owner as the site account and retain the buyer separately;
  successful-event dedupe includes site owner and tenant bot. `GozargahSiteApiClient.SendAsync<T>` validates HTTP status,
  Content-Type, and body shape before deserializing: HTML/error-page bodies (`<...`), explicit non-JSON content types,
  empty bodies, and invalid JSON all become unsuccessful `GozargahSiteApiResponse<T>` values with a bounded,
  whitespace-collapsed preview (never a raw `JsonReaderException`), so a temporary website failure cannot crash the
  Telegram update/purchase flow.

## Tenant Bot Rules

- Each tenant bot is a `BotInstance` with `Type = tenant`. `TenantStoreStore` allocates up to
  `TenantMaxStoresPerOwner` (positive, default 5) in an immediate SQLite transaction, including disabled/reset rows.
  Existing ids remain unchanged and get owner-local store number 1; new ids are `tenant-{ownerId}-{storeNumber}`.
  The unique owner/number pair and add-button nonce prevent concurrent owned bots or redelivery exceeding the limit.
  Settings are independent defaults; no wallet or website account is created during allocation.
- Owner management starts with a store list. `TenantOwnerCallback` wraps actions with store number/revision/expiry
  (at most 64 UTF-8 bytes), and `TenantOwnerPanelClient` labels every owner text prompt and addresses every keyboard.
  All reads/writes recheck the authenticated owner against the exact selection. `BotUserState.OwnerStoreId` persists
  the input target per owned bot/user; changing stores cancels pending input. Legacy callbacks show the fresh list only.
  Orders, manual confirmations, stats and broadcast audiences use that selected tenant id. Reset retains ids/history.
  `TelegramBotId`, verified against getMe during registration, is unique across persisted bots; configured owned and
  assistant tokens (including disabled configurations) are also checked. Runtime token removal releases only that identity.
- Owner finances remain shared across stores. `TenantWalletRoute` pins each order's source before debit; local receipts
  remain in credentials.db and reconcile ledger writes after a crash. Online payments credit owner profit; card base cost
  prefers the local wallet, then sufficient website funds, then the existing local overdraft rule. `SiteWalletDebitStore`
  gates fresh website eligibility/debit by owner across all callers, outside SQLite transactions and XUI provisioning.
  Its users.db `SiteWalletDebitOperation` marker commits before POST; only an authoritative receipt marks it applied.
  Sending/ambiguous results never repeat POST or authorize another wallet debit, even after a top-up/restart.
  Uncertain financial operations require review, never block Telegram user lanes. Owned renewal site keys now use the
  renewal operation id, not reusable account email. No cross-database/website transaction is claimed.
  Migration `20260907031653_MultipleOwnerStorefronts` changes no balances; duplicate historical bot identities require review.
  Unfinished historical card orders with panel-success evidence get funding source `review`; only a matching local wallet
  receipt resumes automatically. Unknown website funding remains operation review without blocking Telegram lanes.
  See `docs/multiple-storefronts.md` for rollout/reconciliation and `Adminbot.Tests/MultiStoreTests.cs` for regression coverage.
- Tenant runtime state is scoped by `BotId + TelegramUserId` in `BotUserStates`; never key tenant customer flow only by Telegram user id.
- Tenant customers reuse shared XUI account flows where possible, but tenant payments and fulfillment go through `TenantBotOrder`.
- Unlimited sub-plans carry catalog-only storefront policies: `OwnedColleagueOnly` restricts owned customer purchase
  and renewal to colleague profiles, `TenantVisible` controls tenant display and authorization, and
  `TenantUsesUserPrice` fixes tenant sale to the public/user amount while keeping colleague price as owner base cost.
  Tenant markup remains authoritative for every plan where `TenantUsesUserPrice=false`; no policy is inferred from a
  key prefix, display name, traffic quota, or user limit.
- Tenant account-card renewal callbacks are intercepted before the shared owned-wallet handler and enter the tenant
  order flow. Renewal entry no longer filters ownership: email, SubId/subscription link, UUID, or supported config may
  select another user's account. A non-owner target pauses at state `renew-confirm-external-target` and fixed callback
  `x3:rgo`; the callback carries no identity and reloads bot-scoped email+UUID state before plan selection. Migration
  `20260812000000_AddRenewTargetUuidProofs` adds bot-scoped `RenewTargetUuid` and nullable order-level
  `TargetAccountUuid`. Every safely lockable new renewal stores the panel UUID, while null legacy/UUID-less owned targets
  retain owner-based settlement. Tenant pricing comes from the storefront used to renew, not the account's origin bot.
- Tenant account metadata stored in XUI comments must preserve `CreatedByBotId`, `TenantBotId`, buyer Telegram id, service key, service kind, inbounds, and last action.
- Normal and unlimited services may share the same public inbounds. Renewal/search must trust metadata first; if metadata is missing, negative expiry means unlimited, otherwise shared public inbounds should resolve to normal metered service.
- Tenant support contacts should be stored as canonical `@username`; `t.me` links are normalized before display so customers never see `@https://...`.
- Tenant operational logs, lifecycle notifications, and payment audit logs are delivered through the default owned bot to the central logger channel. Tenant storefront bots are not expected to be members of the private logger channel.
- Tenant owner-panel reset clears owner-configured settings and token identity, disables the bot and revokes identity-bound wallet approval; orders, receipts, payments, ledger entries and customer state survive. Authoritative invalid-token cleanup clears `Token`, `TelegramBotId`, `Username`, enabled state and wallet approval, preserving prices/card/support/tutorial settings.
- Tenant owner toggle uses bounded runtime startup retries for transient Telegram/network timeouts. If the receiver still cannot start, the tenant row is rolled back to `Enabled=false` and no central tenant failure notification is sent for the transient timeout.

## Payment and Ledger Rules

- NOWPayments and HooshPay payment records live in `users.db` and can be linked to tenant orders.
- UniquePay payment records live in `users.db` (`UniquePayPaymentInfos`) and link owned wallet charges or tenant orders through `HashId`, optional provider `RefId`, and `TenantBotOrder.UniquePayPaymentInfoId`. New tenant orders persist that payment FK after the local payment insert and before the provider POST, so an ambiguous provider response cannot orphan the reserved attempt. Migration `20260826152240_AddUniquePayCreationLifecycle` adds the explicit create lifecycle/index, classifies historical rows without provider or financial work, preserves inquiry counters/schedules, and fills an order FK only when exactly one payment row matches. It never replays create, settles a payment, credits a wallet, fulfills an order, or backfills a notification. `credentials.db` is unchanged.
- UniquePay amounts are Iranian toman and the authoritative API may label the currency `IRT` or `toman`. Settlement remains fail-closed: `check-invoice` must return `status=true`, `code=200`, `isPaid=true`, the saved provider reference must match `invoice.id`, and any returned root hash must match the saved merchant hash. Production inquiry responses can omit that root hash echo. The live buyer alias is `feePayer=user`: `invoice.amount` must equal the stored base and `payableAmount` must equal `base + fee + uniqueAmount`; owner-paid responses use `base + uniqueAmount`. Legacy `feePayer=buyer` responses without payable fields retain the documented `invoice.amount - invoice.fee = base` rule. The fee must match the snapshotted percentage within one toman. `isVerified` is informational and not a settlement requirement.
- UniquePay invoices use `/api/ddbot/create-invoice` so each OWNED/TENANT invoice carries separate configured return and callback URLs. The unsigned `POST /uniquepay-callback`, browser return, and customer check are lookup triggers only; every financial change still requires authoritative `/api/check-invoice`. Recovery polling uses `NextInquiryAtUtc`, exponential backoff, a configurable hard attempt cap (default 12), and independent factory-created EF contexts; an ambiguous create reaching the cap moves once to create-level `manual_review` and releases no mutation replay. Explicit callback/return/customer/admin inquiry remains GET-only and may still prove the same invoice exists. Repeated inquiry-attempt details remain in local structured logs but are suppressed from the Telegram logger; the first create failure and the terminal manual-review transition remain visible. Disabling the global switch blocks new invoices only. Explicit provider lifecycle hints map to `expired`, `cancelled`, or `failed`; absent/unknown hints remain pending, and no undocumented provider response is guessed to mean invoice-not-found.
- UniquePay settlement uses an atomic users.db claim (`pending -> processing -> settled`) before wallet/XUI side effects. Because wallet/tenant fulfillment crosses users.db, credentials.db, and XUI, a process crash after the claim is ambiguous; claims stale for 30 minutes move to `manual_review` and are never automatically replayed, preventing duplicate wallet credit, owner profit, or account delivery.
- Migration `20260801000000_AddUniquePayProvisionalApproval` adds provisional audit fields and safely requeues only unsettled rows failed by the former currency/fee-payer validator. Data-only migration `20260801220000_RequeueUniquePayOptionalHashFailures` requeues uncredited rows rejected by the former mandatory hash-echo rule; all are freshly verified before settlement. Super-admin `Verify payment` accepts `UP:<internal-id>`, Hash ID, or Ref ID; it always performs an official inquiry first. A still-unpaid, valid OWNED wallet invoice can be credited provisionally through two confirmation stages using only its stored base amount. TENANT invoices, terminal/mismatched responses, and provider/network failures cannot be provisionally approved. No referral is awarded; later official confirmation records audit only, while later terminal failure is logged for human review without automatic clawback.
- Data-only migration `20260802000000_RequeueUniquePayUserFeePayerFailures` requeues uncredited rows rejected before the live `feePayer=user` buyer alias/payable contract was supported; the worker still requires a fresh fully matching paid response before settlement.
- Data-only migration `20260803180000_RequeueUniquePayVerifiedUnsettled` schedules provider-paid but uncredited rows for a fresh authenticated inquiry after the stale-context settlement fix. `UniquePaySettlementService` owns a factory-created users.db context per attempt so reconciliation's newly persisted `paid` state cannot be hidden by the legacy singleton change tracker; no migration directly credits a wallet.
- UniquePay `feePayer` is controlled by the business-level `gatewayFee`/`feePayer` settings in the provider panel; the documented create-invoice form has no fee-payer field. Keep verification support for `user`/`buyer` and `owner` so existing invoices remain settleable; the provider currently reports `user` when the customer bears the configured 12% fee.
- `TenantPaymentGatewayPolicy` governs all five tenant central gateways. Funded mode requires
  `live global enabled && saved tenant preference`; insufficient funding ignores saved opt-outs and excludes
  new personal-card payments without mutating any setting. Purchase/discount/renewal/customer-wallet menus
  share a read-only exact-owner snapshot; stale callbacks and first provider POST recheck fresh funding.
  Disabled, missing, blocked, or reassigned storefront owners fail closed. Issued invoices and actual submitted
  card receipts retain inquiry/settlement recovery; only new courtesy-account creation is funding-gated.
  Owner panels/alerts explain temporary central-payment mode and automatic restoration of saved preferences.
  Behavioral coverage: `MultiStoreTests`, `TenantAccessThresholdTests`, `TenantCustomerWalletTopUpTests`.
- AtlasPay is a toman card-to-card provider (`Domain/AtlasPay.cs`) using `X-API-Key` over HTTPS with `POST /orders`, `GET /orders/{id}`, `POST /orders/{id}/verify`; the customer-visible reference is `trackingCode` and the charged amount is `totalAmountToman`, while settlement always credits/stores the immutable `BaseAmountToman`. Migration `20260910012628_AddAtlasPayGateway` adds `AtlasPayPaymentInfos`, `TenantBotOrders.AtlasPayPaymentInfoId`, and `BotInstances.TenantAtlasPayEnabled` (default true); no other table changes. The API key is restart-loaded only (never persisted or logged). When AtlasPay's optional direct-payment-details capability is enabled for the merchant, `POST /orders` may additionally return `cardNumber`, `cardHolderName`, and `bankName`; these are used only from the in-memory create response to render the customer's payment message and are never copied into `AtlasPayPaymentInfo`/users.db/logs. Persisted payment rows still store only `CardNumberMasked`. Invoice creation is single-attempt: the local payment row and order FK are persisted before `POST /orders`, and HTTP 400/401 are definitive while 5xx/timeout/transport/malformed-success are ambiguous and never auto-retried. Reconciliation/verify only inquire (`GET`/`verify`) and never re-create. Settlement is `IsVerifiedForAutomaticSettlement` fail-closed on identity (provider order id, merchant ref, tracking code, total amount), known status (`confirmed`/`settled` eligible), and `requiresManualDelivery` (never auto-settles; moves to `manual_review`). Owned wallet credits use operation key `payment:atlaspay:{id}:credit`; tenant fulfillment reuses the common purchase/renewal pipeline with an atomic `pending -> processing -> settled` claim and tenant/order linkage checks. New tenant AtlasPay admission uses `TenantPaymentGatewayPolicy`: live global permission is mandatory, and `TenantAtlasPayEnabled` applies only in funded mode. Owner preference is saved independently; existing payments keep settling after funding or preference changes. Referral eligibility includes `atlaspay`.
- AtlasPay supports the optional signed webhook documented in section 3.8 of `api_docs/atlaspay-sdk مستندات.md`. The public
  endpoint is `POST /atlaspay-webhook`; `atlasPayWebhookSecret` is the one-time secret returned when the merchant webhook
  is registered and must stay outside source control/logs/Telegram. `PaymentController.ReceiveAtlasPayWebhook` verifies
  `X-Webhook-Signature` as HMAC-SHA256 over the exact raw request bytes, accepts only the documented confirmed/rejected
  event shape, and binds the event to the immutable local provider order id + merchant ref + provider total. Even a valid
  signed body is only a low-latency hint: it never credits a wallet or fulfills XUI directly. The controller queues the
  local payment id into the bounded in-memory webhook-hint channel on `AtlasPayReconciliationHostedService` and returns
  quickly; the worker performs authoritative `GET /orders/{id}` and then the same existing fail-closed settlement path.
  Periodic polling remains the recovery/source-of-truth fallback because AtlasPay webhook delivery has no retry. Customer
  `apchk_<id>`/tenant checks and super-admin verification still converge on `ReconcilePaymentAsync`, so there is no second
  financial path and duplicate webhook deliveries remain idempotent.
  A durable signed `order.confirmed` received after local expiration now authorizes a fresh GET, never direct credit.
  `NeedsExpiredConfirmationInquiry` prevents either scan or queue handling from discarding that hint based only on
  cached `expired`; temporary inquiry errors retain the receipt within the existing bounded budget. A successful
  fresh expired response completes it without credit. Rejected/cancelled/manual-review states are not reopened.
  `AtlasPayWebhookTests` covers delayed confirmation, duplicate one-credit settlement and temporary-error recovery.
  To actually route **new** wallet and tenant order callbacks here, configure the public HTTPS
  `atlasPayWebhookUrl` ending in `/atlaspay-webhook`; `AtlasPay.CreateOrderAsync` includes it as the
  documented per-order `webhookUrl` override. A merchant webhook must first be registered once
  (`POST /webhook` or mini-app) and its one-time `webhookSecret` saved as `atlasPayWebhookSecret`
  outside source control: per-order overrides reuse this secret and never register or rotate it.
  An empty override keeps account-wide webhook delivery (if registered), or polling. Startup rejects
  a configured override without a secret or with an unsafe/wrong callback route when enabled.
  See `docs/deployment.md` for activation; `Data/configuration.example.json` is not runtime config.
  Webhook 401 diagnostics include only `SignatureHeaderPresent` (never the header/body/secret). A present header alone
  does not prove provider origin or secret validity; raw signed provider requests and the registered one-time merchant
  secret are required to diagnose mismatches. `GET /webhook` reveals only the registered URL, not the signing secret.
  Follow `docs/deployment.md` for coordinated registration/rotation and proxy checks; do not bypass HMAC or infer
  signature validity from payment inquiry timing. Rejected events have no durable webhook receipt/payment effect.
- AtlasPay tenant purchase reporting: `TenantBotService.ApplyPaidTenantOrderAsync` settles through the existing
  one-time storefront fulfillment path, then `EnsureAtlasPayTenantPaymentAuditAsync` emits a separate protected
  `LogPayment` receipt with local `AP:` id, provider order id, buyer/owner, tenant/order, service/plan/account,
  customer base and charged total, invoice fee, owner base cost/profit, and provider status. It verifies reciprocal
  payment/order links and settled fulfillment. A per-payment in-process gate serializes audits; detached reads
  finish before logger admission, with no users.db writer retained across the separate logger outbox commit.
  Only the conditional `SuccessLoggedAtUtc` marker write can retry contention, never `LogPayment`.
  The databases are not crash-atomic; exhausted marker persistence after admission may replay an audit on recovery.
  Check the logger destination/outbox
  when a report is missing. Data-only migration `20260929120000_RequeueAtlasPayTenantPaymentAudits` clears historical
  false markers for linked, already-fulfilled AtlasPay orders; `AtlasPayReconciliationHostedService` scans bounded
  missing audits without re-inquiring the provider or re-running XUI/wallet/ledger/customer delivery. The original
  purchase log is separate from this payment receipt. The Sales Assistant's existing durable one-send
  `sales_assistant_sale_notification` includes the customer gateway from `TenantBotOrder.PaymentProvider` and
  distinct sale/base/profit/owner-wallet amounts; customer payment source is not owner funding source.
- AtlasPay super-admin verification (`XuiV3AdminFlowService.TryHandleAtlasPayStatusAsync`) accepts `AP:<localId>`,
  `APO:<providerOrderId>`, the full merchant reference, or tracking code; bare numeric ids remain ambiguous and are
  rejected. Every lookup resolves exactly one local users.db row. Ordinary worker/customer checks skip cached terminal
  states; a pending signed late confirmation can recheck expiration with GET, and a configured super-admin can force
  one fresh official `/verify` on an expired row. A newly confirmed payment uses
  ordinary provider-verified settlement. If it remains `expired`, only a freshly checked (within two minutes) owned-bot
  `wallet_charge` with a stable provider identity, `provider_expired` reason, no known short payment, and no competing
  financial claim can offer the existing two-stage provisional admin callback. **Expired status and webhook hints are
  not payment proof**: the admin must confirm the full transfer independently against the provider/bank first. Final
  callback re-verifies; cancelled/rejected, tenant-origin/order, identity-mismatched, known underpaid, and provider-error
  rows never qualify. The one base-toman credit shares the official credentials.db receipt key, writes one admin-tagged
  users.db ledger and notice, and never awards a referral or double-credits on replay/later official confirmation.
  Expired provisional rows do not poll forever; later official confirmation can be recorded by a signed late event
  or a fresh admin recheck, without a second credit.
  See `docs/deployment.md` for the operator procedure; never edit the payment row or wallet directly.
  The status report lists local/provider ids, tracking, purpose/origin, base/total/received amounts and settlement
  state; API keys, signing material, raw provider responses and full card numbers must never be displayed.
- AtlasPay reconciliation policy: `AtlasPayFailurePolicy` is the single classifier. Only provider-marked temporary
  failures (HTTP 408/429/5xx including the documented 503, plus timeout/transport) keep the bounded automatic retry
  budget. Documented permanent errors (400 invalid input, 401 invalid key, 404 order-not-found-or-not-yours) stop
  automatic polling, persist a stable `AtlasPayFailureCodes` reason, and move the row to
  `AtlasPayReconciliationStates.Escalated` so an operator can investigate instead of the worker generating endless
  provider traffic. When the attempt budget is consumed while still unresolved the row becomes `Exhausted` with
  `ReconciliationExhaustedAtUtc` set, which keeps it discoverable and manually verifiable rather than stranded by a null
  `NextInquiryAtUtc`. Provider response bodies and transport text are never persisted; only the safe sentence and reason
  code are stored.
- AtlasPay `/verify` parsing is stricter than generic `GET` parsing: the documented verify contract guarantees a boolean
  `paid` field, so a verify payload that omits `paid` is rejected as structurally invalid instead of being optimistically
  interpreted as evidence.
- AtlasPay customer manual check is throttled per payment by `AtlasPayManualCheckPolicy` using the last inquiry (written
  by the poller too) and `atlasPayManualCheckMinIntervalSeconds` (default 10, 0 disables). During the cooldown the user is
  answered from local state with a wait hint, no provider request is made, and no financial state changes.
- Migration `20260910233159_AddAtlasPayReconciliationLifecycle` adds `AtlasPayPaymentInfos.ReconciliationState`
  (default `active`) and `ReconciliationExhaustedAtUtc`, plus an index on the pair. It performs no backfill and changes no
  balance, so existing AtlasPay rows keep polling after the upgrade.
- Super-admin `⚙️ مدیریت درگاه‌ها` displays all four live gateway states, root key names, and configuration readiness without exposing secrets. Enabling a gateway with missing token/URL is rejected. Target-state callbacks carry a revision and short expiry, and are restricted to configured super-admin ids.
- New HooshPay invoices require live global `hooshPayEnabled`; funded tenants also require
  `TenantHooshPayEnabled`, while underfunded tenants use the central set. Disabled global permission blocks new
  invoices, including stale callbacks, but existing rows retain inquiry/IPN/settlement. A missing global key is disabled.
- Provider invoice amount limits are enforced both at owned/tenant UI boundaries and inside the provider clients before
  request construction. HooshPay accepts inclusive 50,000 through 1,000,000 toman. UniquePay requires strictly more
  than 50,000 toman, so 50,000 is rejected and 50,001 is valid. Invalid tenant purchase callbacks create no order or
  payment row; invalid tenant renewal callbacks preserve the existing pending order but create no provider/payment row.
- NOWPayments creation uses the same live global snapshot and tenant funding policy: saved
  `TenantNowPaymentsEnabled` applies only in funded mode. Existing crypto inquiry/IPN/settlement remains independent.
- `Utils/DollarPriceHelper.cs` is the single market-unit normalization boundary for NOWPayments: every accepted quote is
  **IRT/Toman per 1 USDT**. The active Nobitex priority is `v3/orderbook/USDTIRT`, then API v2 IRT stats, then API IRT
  stats; ambiguous RLS-labelled markets are excluded. Multiple live IRT sources use scale consensus so a factor-of-ten
  outlier is rejected. `Domain/NowPayments.cs` never infers Rial/Toman from numeric magnitude; legacy fallback values are
  normalized once using explicit `nowpaymentUsdIrtFallbackPriceUnit` (missing unit remains backward-compatible `rial`).
  If neither a canonical live quote nor a valid configured fallback exists, invoice/payment creation fails before HTTP POST.
- Tetraminator is the second rial gateway for owned wallet charges and direct tenant purchase/renew orders. Its
  `TetraminatorPaymentInfos` rows live only in `users.db`; `OrderId` and non-null `PayId` are unique. The public GET
  callback is unsigned and therefore only triggers an authoritative `GET /payment/inquiry/{pay_id}`. Settlement
  requires provider `status=true`, exact `payment_status=paid`, exact saved `PayId`, and exact toman amount.
  `payment_link` and optional `gateway_link` persist separately, displayed in that order through shared
  `TetraminatorCustomerPaymentUi` buttons plus guidance to pay using ONE link only. Owned/tenant wallet charges,
  tenant purchase/renewal creation, reuse and unpaid inquiry redisplay share the UI. Inquiry raw JSON cannot erase URLs.
  `20261104181421_AddTetraminatorGatewayLink` adds nullable GatewayLink with no backfill or financial effect; historical invoices retain their saved link.
  Missing choices are omitted; primary URL fallback is bot then gateway. Inquiry, settlement and create-no-replay stay unchanged.
- New Tetraminator invoices require both the global `tetraminatorEnabled` switch and, for tenant storefronts, the
  per-tenant `TenantTetraminatorEnabled` preference. Disabling either switch stops only new tenant invoices; saved
  invoices remain inquiry/settlement eligible so paid customers are not stranded. Invoice creation is never retried
  automatically because the provider API has no merchant idempotency key. Owned charge state is consumed before the
  create call, while tenant orders claim one local payment row and either reuse its known link or block an ambiguous
  prior create. Read-only inquiry retries transient 429/5xx and transport failures within configured bounds.
- The owned-wallet Tetraminator button stays visible for manually entered amounts whenever the gateway is globally
  enabled. Amounts below `tetraminatorMinimumAmountToman` are rejected after selection with a clear message and never
  reach `POST /invoice/create`.
- Official owned-wallet Tetraminator settlement writes provider=`tetraminator` ledger entries and participates in the
  existing global owned-bot referral engine. Super-admin provisional approval is two-stage and limited to non-terminal
  owned wallet charges; it uses provider=`tetraminator_provisional_admin`, never rewards referrals, and later official
  confirmation records audit only. The financial service revalidates provisional eligibility and repairs a missing
  unique provisional ledger row on retry without crediting the wallet again. Tenant orders never permit provisional approval.
- Tenant fulfillment across all gateways is serialized and reloads the order under the gate before checking
  `IsFulfilled`; concurrent callback, customer check, IPN, and admin retry paths cannot create another XUI account,
  owner-wallet mutation, or tenant ledger row for an already fulfilled order.
- HooshPay wallet charges may receive a two-stage, super-admin-only provisional credit while the provider remains
  pending. The row keeps its provider status, writes one `hooshpay_provisional_admin` ledger credit, and stores the
  approving admin/time. A later official `paid` IPN/manual check writes one reconciliation audit timestamp/log only;
  it must never create a second wallet credit or ledger entry. Tenant orders and terminal HooshPay failures are never
  eligible for provisional approval.
- Super-admin manual NOWPayments checks are provider re-checks only: local code must not set `finished` or credit balances unless NOWPayments returns a paid status (`finished`, `confirmed`, or `sending`).
- 3x-ui disables a client when it expires or exhausts its quota, and `enable` is the panel's only instantaneous
  admission gate, so a renewal that merely raised quota and expiry could leave a paid account switched off. Every v3
  directly acknowledged foreground renewal (owned customer, tenant storefront, super-admin) therefore runs
  `XuiV3RenewalClientActivation` before settlement. Worker or delayed GET recovery never resets or activates.
  An unproven activation is a warning plus audit evidence only: it never changes renewal, settlement, or Telegram
  outcomes, and the traffic reset that may follow can only enable or admit a client, never disable one. The legacy v2
  renewal path in `Services/ApiService.cs` already sends `Enable = true` and is outside this v3 step.
- Never say "automatic review" for a state that cannot resolve automatically. Every blocking renewal now renders
  `XuiV3RenewalBlockingNoticeBuilder.Build(blockingOperation)`: `manual_review` (and any `RecoveryEligible=false` row)
  asks the customer to contact support, `applied` + unsettled says the renewal was applied and settlement is finishing,
  and only a recovery-eligible ambiguous/processing row still says automatic verification is in progress. The notice
  never contains an operation id, account email, UUID, panel URL, token, or stored error text. Keep every
  `FindBlockingOperationAsync` call site using this builder instead of a literal sentence.
- Unlimited renewal no longer infers a target fair-usage quota from the final duration. While active, it adds the
  selected plan's exact traffic to `TotalGB` and adds the exact plan days while preserving positive absolute-expiry or
  negative first-connection-expiry mode. When expired, it replaces `TotalGB`, resets counters, and writes only the
  selected plan duration as a negative first-connection expiry. Owned, tenant, and super-admin flows share this rule.
- Tenant central-gateway sales credit immutable `ProfitToman` once to the shared owner bot wallet, including negative balances, reducing debt. Personal-card fulfillment debits owner base cost and can leave that balance negative.
- Tenant card-to-card base cost settlement tries the owner's bot wallet first, then the owner's Gozargah website wallet when connected and sufficient, then allows the bot wallet to go negative with an owner warning. This does not auto-disable the customer account in the current phase.
- Tenant platform-gateway sales credit profit to the owner's bot wallet; the Gozargah website wallet is not mutated for gateway profit. Fulfillment persists owner bot-wallet before/after and now records read-only website-wallet before/after observations on `TenantBotOrder` (nullable when unavailable). The separate AtlasPay/UniquePay payment audit displays these persisted values; delayed AtlasPay audit replay labels pre-migration website balances as unrecorded instead of substituting current balances. `20260929140000_RecordTenantOwnerSiteWalletSnapshots` adds only these audit columns, with no historical backfill or wallet effects.
- Every wallet movement should have a matching `WalletLedgerEntry`.
- Global owned-bot referral relationships are unique by referred Telegram id; `BotId` is attribution only. The first
  relationship is immutable, self-referral and all tenant activity are excluded, and `/start ref_<base36-code>` does
  not interfere with payment return payloads.
- The owned-bot `🎁 دعوت از دوستان` main-menu command is routed centrally for regular users and super-admins after
  blocked-user, tenant, mandatory-join, and `/start ref_...` handling but before arbitrary-text customer flows. It
  clears only the current bot/user conversation state and `XuiV3PurchaseSessionStore` selection before displaying the
  existing global dashboard; tenant bots remain excluded.
- Referral dashboard delivery uses a strict plain-text Telegram sender: `parse_mode` is omitted, the returned
  `Message` is required before `dashboardSent=true`, and Telegram/API exceptions propagate into structured route logs.
  Keep the legacy exception-swallowing sender out of this path because `ref_...` is unsafe under its default Markdown.
  Routine successful dashboard opens are debug-only and must not be forwarded to the private logger channel; referral
  database or Telegram delivery failures remain error-level operational logs.
- Final real-provider owned wallet charges from NOWPayments, HooshPay, and Zibal can create referral rewards only after
  the original credit and ledger succeed. Below-minimum, provisional, partial, manual, site-wallet, failed/refunded,
  trial, gift, and tenant payments do not create an event and do not consume first-payment eligibility.
- Referral persistence and idempotency live only in `users.db`: source/reward uniqueness, reward
  `crediting`/`credited` states, and unique `WalletLedgerEntry.IdempotencyKey`. A credited reward can repair its ledger
  without another wallet change. A process interruption left at `crediting` is failed closed for manual review rather
  than automatically risking a duplicate credit; referral never changes the credentials.db schema.
- Referral startup validation requires every documented `referral` JSON key explicitly, even when disabled; numeric
  zero is never silently inferred from a missing business setting.
- Admin manual wallet credits/debits and colleague role promotions/demotions must be mirrored to the private logger channel with clickable actor and target identities.
- Owned-bot super-admins can manually verify an existing regular or colleague user's phone number by Telegram user id.
  This override accepts virtual and non-Iranian numbers, requires explicit final confirmation, writes the shared
  `CredUser.PhoneNumber`, notifies the user's previously started owned bots, and logs only masked phone values. Dynamic
  user identity fields in this flow must use encoded HTML, never the legacy default Markdown sender.
- Automatic owned-bot contact verification accepts only a contact belonging to the sender and normalizes Iranian mobile
  forms (`09`, `98`, `+98`, `0098`) to `+989...`. Own foreign contacts are rejected with the active owned bot's
  clickable support account; the manual super-admin override remains intentionally international-capable.
- Payment/order fulfillment paths must be idempotent: duplicate IPNs, repeated checks, or repeated assistant confirmations must not create another account or ledger entry.
- Official or provisional first-time owned-wallet credits for NOWPayments, HooshPay, Tetraminator, and UniquePay enqueue
  one `PaymentSettlementNotifications` row keyed by provider + local payment id. Callback replay/`AlreadyAdded` creates
  no second row. Telegram timeout cannot roll back or repeat credit, and retry delivery never invokes settlement.
  Migration `20260825230309_AddPaymentSettlementNotifications` creates an empty table and indexes only: it performs no
  historical backfill, notification, provider call, wallet mutation, tenant fulfillment, or XUI work.
- Tenant fulfillment must reload the order and treat an existing `TenantBotLedgerEntry` for the same `TenantBotOrderId` as already fulfilled; this protects against stale singleton EF tracking and duplicate "check status" clicks.
- If XUI account creation times out after a tenant card-to-card receipt is approved, keep the order unfulfilled but retryable and leave Sales Assistant approval controls available. Do not mark timeout as a definitive failed payment.
- If Sales Assistant cannot relay a tenant card-to-card receipt photo, it must send a text-only fallback with the same approve/reject/detail callbacks so the owner can still confirm the receipt.
- When a tenant order later fulfills successfully after an earlier timeout/failure, clear stale `TenantBotOrder.ErrorMessage` and linked receipt errors before saving so successful order details and audit logs do not keep showing old timeout text.
- Super-admin `Verify payment` accepts tenant storefront `OrderId` values. It retries the same tenant fulfillment path and resends stored account details for fulfilled orders instead of creating another account.

## Telegram Logger

- Durable Telegram log outbox (Payment EventId 1000 and TelegramHtml EventId 1001 only): outbox SQLite file printed at startup as `[TelegramOutbox] path:` — `<contentRoot>/Data/telegram-log-outbox.db` (production: `<publish>/Data/telegram-log-outbox.db`, resolved against the content root, never the shell cwd). WAL journal, `synchronous=FULL` re-applied per pooled connection, 5s busy timeout, parameterized statements, short single-purpose transactions, and per-message WAL checkpoint never run inside transactions; `PRAGMA wal_checkpoint(TRUNCATE)` + `PRAGMA optimize` run every 10 minutes, DeadLetter rows older than 90 days are purged then.
- Schema: `TelegramLogOutbox(Id, CreatedAtUtc, Priority, DeliveryKind, BotId, LoggerChannelId, BackupChannelId, Message, AttemptCount, NextAttemptAtUtc, LastError, Status, LeaseUntilUtc, LastAttemptAtUtc)` plus index `(Status, NextAttemptAtUtc, Priority, Id)`. ParseMode is derived deterministically from DeliveryKind (Payment/Html → HTML, Plain → none) and is not stored; legacy dev-iteration DBs keep an unused `ParseMode` column and are migrated by adding the lease columns. Only identifiers are persisted — `BotId` is resolved to a live `ITelegramBotClient` via `BotClientProvider` at delivery time, so no client object must survive a restart.
- Durable pipeline (`Domain/Logging/TelegramLogOutbox.cs` + `Domain/Logging/TelegramLogDispatcher.cs`): producer snapshot → synchronous SQLite INSERT/COMMIT (the logger call blocks only for the commit and returns `false` locally if it fails; failure is counted and console/file-logged, never re-logged through Telegram and never allowed to crash payment settlement) → wake signal → single serialized worker drains directly from SQLite (signal wake-up for latency plus a 5s periodic scan for lost wake-ups: even a crash between COMMIT and signal cannot lose a record). Atomic claim is a conditional UPDATE (`Status=Pending AND NextAttemptAtUtc<=now` → `Status=Sending`, `AttemptCount+1`, `LeaseUntilUtc=now+2min`, `LastAttemptAtUtc=now`) so two workers/restarts cannot double-own a row. Startup force-resets every Sending row without honoring the lease (single-instance assumption: the documented production unit `/etc/systemd/system/vpnetiranbot.service` in `comands.txt` runs exactly one `ExecStart` process against this DB, so a fresh process proves the previous owner is gone; two processes sharing one outbox DB is deliberately NOT supported — no distributed locking). The periodic scan additionally expires `LeaseUntilUtc<now` rows for multi-worker safety. `dotnet publish` (the documented deploy command, same `--no-restore` run) does not delete or rewrite `publish/Data/*` — verified byte-identical across republish — so the outbox and `users.db`/`credentials.db` survive application upgrades; only a deploy step that manually `rm -rf`s the publish directory could lose them. Telegram I/O never runs inside an outbox transaction and never inside a SQLite transaction.
- Retry/classification (all numbers in `Domain/Logging/TelegramRateLimitPolicy.cs`): success → DELETE row (no Delivered history; at-least-once duplicate window is the only cost). 429 → `Status=Pending`, `NextAttemptAtUtc=now+RetryAfter(+1s buffer, capped 61s)`; a restart mid-cooldown still waits. Transient (HttpRequestException, TaskCanceledException/timeout, 5xx, IO) → exponential backoff 5s,10s,20s,… capped at 5 minutes, persisted as `NextAttemptAtUtc`. Permanent (400 bad request/can't parse entities/chat not found, 401, 403 bot blocked, 410) → retried with the same short backoff and DeadLettered on the 3rd failed attempt: `Status=DeadLetter` + `LastError` + `AttemptCount` retained for inspection, never deleted implicitly, never retried forever. Sends are paced ≥350ms; shutdown mid-send leaves the row Sending for lease recovery (never ack, never lose).
- Dispatcher fairness and memory: one drain round claims at most 2 Payment + 1 Html rows (2:1 weighted, starvation-free) and then at most 1 Normal item; candidates load in pages of 96, so a 1000-row backlog never loads into RAM. Normal (plain-text) logs stay non-durable: bounded Channel capacity 256 with deterministic drop+count on overflow, so a Telegram outage cannot grow disk for informational noise. Backlog warning `[TelegramOutbox] backlog high: pending=…` prints to console/file (never Telegram) at most once per minute above 200 pending. Shutdown prints enqueued/delivered/rateLimited/transient/deadLettered/backup stats.
- Payment database backups are a coalesced side effect, decoupled from log acknowledgement: after a Payment row's Telegram delivery succeeds the dispatcher requests a backup, and a single-flight loop with a 1.5s burst debounce (5s hard cap under continuous traffic) runs at most one backup at a time against `users_backup.db`/`credentials_backup.db` (temp files adjacent to the source DBs; users.db/credentials.db paths come from the runtime AppConfig). A 20-payment burst therefore produces 1-2 backup runs, never 20 and never two concurrent copies. Backup failures stay fail-soft per database.
- Invariants enforced by the outbox harness (outside the repository): a durable Payment/Audit record is never silently lost due to process restart, server reboot, Telegram outage, 429 cooldown, full in-memory queue, or lost wake-up; crash between Telegram success and local DELETE is the accepted at-least-once duplicate window; 1000-record outage keeps RAM bounded (single-digit MB growth) and drains fully after recovery.
- Destination handling (`Domain/Logging/TelegramDestination.cs`) — one shared parser/validator decides what a Telegram log destination is: a numeric chat id (including negative `-100…` supergroup/channel ids) or an `@username`. Blank and the numeric zero sentinel are reported as *missing*; any other text is *malformed*. A bare word is never repaired into a username, because inventing a destination would misroute operational logs. `AppConfig.BackupChannel` is a `long` whose missing default is 0, so `BotRegistry.NormalizeBot` (and `BotRegistry.ToConfig` for rows already persisted by an older build) now normalizes blank/`0` to an empty string; the string `"0"` must never become a destination field again. `Program.cs` sanitizes the legacy `loggerChannel`/`backupChannel` keys and both backup-channel candidates before precedence is applied, and `WeeklyUsageReportHostedService` resolves its logger channel through the same validator instead of constructing `ChatId` from raw configuration. A durable Payment/Html event with a missing or malformed logger channel is **not** queued: `TelegramLogger` emits one throttled local-only diagnostic (a private static throttle, at most one per reason per minute, capped to four tracked reasons, console/journal only, never routed through Telegram) instead of creating an undeliverable Pending row — while a Payment event still records its durable `DatabaseBackupState` generation via `TelegramLogDispatcher.RequestBackupIntent`, which reuses the exact payment-row SQL through the shared `IncrementBackupRequestAsync` helper. Backup generation semantics are therefore **unchanged**: one payment still requests exactly one generation, whether or not its audit line could be admitted. Rows already persisted are re-validated at dispatch time: an unusable destination throws the dedicated `TelegramDestinationInvalidException`, which `TelegramRateLimitPolicy.IsPermanentFailure` treats as permanent and `TelegramLogDispatcher` **dead-letters immediately** with the stable `LastError = invalid_logger_destination` (row retained for inspection, never retried forever); `IsTransientFailure` explicitly returns `false` for it, and a plain `ArgumentException` is deliberately NOT classified as a permanent Telegram failure because it may be a programming bug. Startup calls `ConfigurationPreflight.DescribeStartupReport`, which prints sanitized warnings when no deliverable logger or backup channel resolves and never throws — a logging misconfiguration must never stop payment settlement, XUI work, or customer handling.

## Durable Telegram Update Inbox and Scheduler

**USER AVAILABILITY INVARIANT:** A failed, interrupted, or uncertain side effect may freeze only its exact durable
business operation. It must never freeze `BotId + TelegramUserId`. Provisioning and renewal are verified against XUI
before wallet debit; business recovery remains asynchronous and never blocks Telegram interaction, including `/start`
and the main menu.

- Lifecycle: `TelegramUpdateScheduler.EnqueueAsync` (called by each bot receiver) durably persists the full update in
  `users.db` (`TelegramUpdateInbox`) BEFORE the receiver moves on; if the row already exists for `BotId + UpdateId` it
  is recognized as a duplicate and accepted without capacity. Admission is bounded by unfinished rows
  (`telegramUpdateQueueCapacity`, default 1000) and waits with backpressure rather than dropping. The scheduler then
  claims rows with an atomic `queued -> running` conditional update and executes them. Every handler exit is terminal:
  `completed`, `completed_with_error`, or `completed_with_review`; all erase the private payload immediately and retain
  only coarse metadata needed for seven-day deduplication and review correlation.
- Ordering: lanes are `BotId + TelegramUserId` (zero = the separate anonymous/fallback lane). Only lane heads are
  eligible (`ReadReadyAsync` excludes rows whose lane has earlier `queued` or `running` work), so one user's live updates are
  strict FIFO while different users and different bots run concurrently. Round-robin across bots with per-bot user
  cursors prevents starvation; global active-handler concurrency is bounded by `telegramUpdateMaxConcurrency`
  (  default 16). Idle keyed state is removed; no per-user workers or in-memory queue is required for correctness.
  Claims/handlers dispatch off the coordinator: SQLite async calls may run synchronously, so one handler's synchronous
  prologue cannot prevent independent lanes from reaching the configured concurrency.
- Wake model: the coordinator waits on a coalesced `SemaphoreSlim` signal (released after durable admission commits,
  handler completion, business-review changes, and bot availability changes) OR a 2s recovery scan (`RecoveryInterval`),
  whichever fires first; `Task.Delay(25)` is gone. SQLite durable state remains the source of truth: a lost signal is
  harmless because the periodic scan re-queries `ReadReadyAsync`. Ready-query, wake, and recovery-scan counters plus
  pending-recovery count/age instruments are exposed as operational metrics; tests prove ~0.5 ready queries/second idle
  (was ~40/s) and that direct durable admission without any signal still executes.
- Execution and BotContext: `TelegramUpdateExecutor` resolves the EXACT bot by the stored `BotId` (never the default
  bot), refuses disabled/unavailable bots (their queued work stays deferred), pushes the bot runtime context through
  `BotContextAccessor` inside `using` semantics (restored even on exceptions), and runs each update in its own DI
  scope (`TelegramBotService` is scoped; a regression test asserts no singleton captures a scoped context).
  `TelegramUpdateExecutionScope` exposes the inbox sequence via AsyncLocal so wallet receipts and creation
  reservations can store an audit reference; it never stores payloads or clients.
- Restart/shutdown: startup `RecoverAsync` converts leftover `running` claims and legacy `uncertain` rows to payload-free
  `completed_with_review` receipts without replay, keeps queued work, and expires all terminal dedup receipts after 7
  days. Shutdown closes admission, drains runnable work for `telegramUpdateShutdownDrainSeconds` (default 90), then
  cancels handlers and terminalizes active receipts; `HostOptions.ShutdownTimeout` is drain + 30s. Linked XUI, renewal,
  link-change, wallet, payment, and tenant-order records retain recovery state independently while later user updates run.
- `Services/AsyncKeyedGate.cs`: short-lived per-resource in-process mutex (payment id, order id, sync-event id,
  invoice id) with idle-key removal; correctness across restarts always comes from durable database state, not gates.
- `Services/UserWorkflowStore.cs`: scoped per execution; every read returns detached snapshots (context disposed
  immediately), `SaveAsync` reloads each changed row, validates its original scalars, applies only changed fields in
  one short transaction, and fails with `DbUpdateConcurrencyException` instead of overwriting newer state. Multi-row
  batches commit atomically and never attach the input snapshot. Reload after conflict; never retry external work.
- `Data/SqliteOperation.cs`: retries ONLY SQLite BUSY/LOCKED (5/6), at most 3 attempts, fresh context per attempt,
  bounded 50/150ms + 0-50ms jitter backoff, never network inside the delegate. Both databases run WAL with a 5s busy
  timeout and private cache; connections are per-operation and short.
  `src/Adminbot.Persistence/SqliteWriterArbitration.cs` moves competing process-local writes out of native synchronous busy waits.
  Both EF contexts install command/transaction/cleanup interception; reads bypass it. Per-database cancellable
  queues cap metadata at 256 waiters, prefer inbox/active-handler persistence for at most eight turns, then serve
  background work. Owned transactions/readers retain their turn through cleanup; SQLite remains authoritative.
  Transaction disposal uses weak provider-transaction ownership, never `Context.Database` after context disposal;
  context-owned abandoned transactions roll back and release queued admission in both sync/async cleanup.
  Queue-slot/turn waits honor the existing command/connection timeout; expiry remains SQLite BUSY (5) for the
  unchanged three-attempt policy, while caller cancellation stays cancellation. Explicit timeout zero is unlimited.
  Inbox duplicate/full reads and payload serialization precede its short rechecked
  write transaction; claim deserialization and telemetry/wake publication follow context disposal.
- SQLite scan contention (2026-10-07): payment/tenant-receipt/funding lease recovery, funding retention and discount
  quote expiry preflight their exact predicates with read-only EXISTS; idle cycles never issue UPDATE/DELETE.
  Mutations recheck the predicates; newly eligible rows after an empty read wait for the next cycle. Funding cleanup
  remains <=100 rows and never retries an applied deletion batch. Native SQLite async commands still run synchronously.
  A receipt accepted by Telegram never returns to Pending after ACK persistence failure: owned-token quarantine
  preserves applied Delivered/replacement claims, or retains Processing until expiry to DeliveryUncertain.
  Regressions: `ReliabilityTests.cs`, `ReliabilityIncidentRegressionTests.cs`, `AtlasPayTests.cs`; operating notes
  in `docs/deployment.md`. No schema, funding-policy, timeout, pooling or financial mutation change.

### Foreground I/O bounds and lane-blocker diagnostics

Production incident (2026-09-11): owned-bot update `916840327` ran a "my accounts" handler for ~103.8 s inside one
`vpnetiranhub` lane; same-lane updates `916840329/330/331/332` then waited 83.6/42.8/23.1/19.1 s. A tenant
`/start` handler ran ~61 s and delayed its next two updates by 42.5 s and 5.4 s. **The scheduler was not at fault:**
strict lane FIFO is intentional and unchanged, and raising `telegramUpdateMaxConcurrency` cannot fix same-lane
blocking because a lane is serialized by design. The defect was that a foreground handler could await
provider-oriented external I/O (60 s per-attempt timeout x retry budget) and an unbounded interactive Telegram send.

- **XUI foreground read policy** (`Services/ApiServicev3.cs`, `XuiV3RequestExecutionPolicy`):
  `BackgroundRead` (default, provider timeout + transient retry unchanged), `ForegroundRead` (ONE overall wall-clock
  budget for the whole logical read — every attempt, all backoff, and response reading), `IdempotentMutation`, and
  `NoAutomaticRetryMutation`. The foreground budget is `AppConfig.XuiV3ForegroundReadTimeoutSeconds` (default 12 s)
  resolved by `ApiServicev3.ResolveForegroundReadOverallBudget`, clamped to a hard 15 s cap and to a 1 ms floor; expiry
  raises `XuiV3ForegroundReadTimeoutException` and starts no further retry. Foreground call sites: user account list,
  account search, detail reload, renewal target discovery (`Services/XuiV3BotFlowService.cs`). Reminder scans,
  reconciliation, and recovery workers keep `BackgroundRead`. All writes are single-attempt, including legacy
  `IdempotentMutation` calls. A no-retry hint also restricts foreground reads.
  Previously omitted owned-id, search-proof, preview/confirmation and pre-snapshot readers now use that policy.
  Email direct/fallback reads share one linked lifetime and never fall back after cancellation. My-accounts
  renders its authorized snapshot rather than fetching the complete list twice; each later navigation update stays fresh.
- **Trial creation network lifetime** (`XuiV3CreateAccountOptions.ForegroundNetworkBudget`,
  `XuiV3PurchaseService.CreateTrialAccountAsync`): after durable identity reservation, one opt-in cooperative budget
  spans the sole add POST, GET-only recovery and optional detail/links. Trials reuse the configured 12 s read-budget
  value, hard-capped at 15 s. Null preserves provider/background behavior; the lifetime is not business identity.
  No detached HTTP work survives the execution scope. Local expiry without proof retains Ambiguous; a new invocation
  of the same key gets a fresh GET-only lifetime. POST acceptance/exact-identity read-back persists Applied with a
  separate bounded local token; optional link expiry returns successful known-identity delivery data without refund.
  Caller cancellation remains cancellation. `TelegramUpdateStage.XuiMutation` names the creation POST;
  read-back uses `BusinessRecovery`. This contains network waits, not the later durable state/Telegram time.
- **Foreground Telegram delivery budget** (`Services/TelegramForegroundDeliveryPolicy.cs`,
  `Services/ForegroundBoundedTelegramBotClient.cs`): ordinary non-durable interactive calls have an 8 s overall
  budget; `sendMediaGroup` and `sendDocument` share a separate 24 s bounded multipart-upload budget. The six-slide iOS
  tutorial is about 8.19 MiB in its original PNG format; the former 8 s limit expired while uploading it. Images are not recompressed.
  `TelegramUpdateExecutor` wraps the resolved client **per update execution only**; receivers, long polling,
  background workers and file downloads keep the raw transport. A timed-out send is ambiguous,
  **never automatically re-sent**, and the handler releases the lane as a stable non-error outcome.
  Existing 2 s callback-ack and 5 s mandatory-join budgets are unchanged;
  durable delivery retains its own `delivery_uncertain` semantics.
- **Stage attribution** (`Services/TelegramUpdateLatencyScope.cs`): closed vocabulary `XuiRead`, `TelegramSend`,
  `TelegramEdit`, `TelegramMembership`, `TelegramProbe`, `SiteLookup`, `ProviderRead`, `DatabaseWait`, `BusinessRecovery`, carried by
  `AsyncLocal` for one update execution only. The scheduler pushes one scope per execution; the bounded client wrapper,
  `ApiServicev3` foreground reads, and `GozargahSiteApiClient.SendAsync` report stage durations. Only stages above
  `SlowStageThreshold` (default 2 s) are logged, and stage names come from the enum so no email, order id, callback
  payload, URL, or customer text can become a stage string. Background callers have no scope, so instrumentation is a
  no-op for them. The scope ALSO publishes `CurrentStage` (the innermost instrumented stage, `null` between stages) so
  the live long-handler watchdog can name what is actually blocking the lane; the value is an enum member name only and
  is never used for authorization. When two instrumented stages overlap, the later stage keeps ownership of the value,
  which is sufficient for attribution and must not be read as an exact nesting stack.
  `TelegramForegroundRequestObservation` adds explicit `TextSend`, `MessageEdit`, `CallbackAcknowledgement`,
  `DocumentUpload`, `MediaGroup`, `PhotoSend`, `DeleteMessage`, `ChatLookup`, `MembershipLookup` kinds and
  `InProgress`, `Completed`, `ForegroundBudgetExpired`, `TelegramApiError`, `CallerCancellation`, `TransportError`,
  `UnexpectedError` outcomes. The thread-safe live snapshot selects the newest still-active request; per-request
  completion records include request/handler milliseconds, numeric API code, count and summed Telegram time.
  Summed overlapping requests can exceed handler wall time. Sequential measurements use an inline slot; additional
  slots allocate only for overlap. All request-end records are local telemetry, including healthy fast attempts.
- **Lane diagnostics** (`Services/TelegramUpdateScheduler.cs`): one live watchdog fires at `LongHandlerWarningThreshold`
  (default 10 s, once per execution, via a cancellation timer rather than a polling loop) with
  `BotId/Sequence/UpdateId/UpdateType/HandlerElapsedMs/Stage/RequestKind/RequestOutcome/RequestElapsedMs`,
  request count/summed Telegram milliseconds and `ActiveHandlers/MaxConcurrency`. Stage is the existing closed
  vocabulary; request kind/outcome are enum names or `none`, never payloads. The captured scope supports timer-thread reads;
  `InteractiveHandlerThreshold` (default 5 s) records the final duration and outcome, at Warning only when the live
  warning could not fire, so a slow root handler yields exactly one alert. Completion also records request count/sum.
  Queue-wait threshold remains 5 s. `FindPreviousLaneExecutionAsync` chooses the largest positive same-lane overlap,
  clipping completion (or running observation) to the victim's accepted→persisted-start interval; exact tick ties use
  lower sequence. `TelegramLaneExecutionSummary` includes observed endpoint/overlap, with running duration measured
  up to observation rather than zero. Every victim retains its full local Warning. Instance-owned aggregation reports
  connected intervals regardless of predecessor changes: first immediately via coordinator wake, new-victim batches
  every 10 s, idle expiry after 10 s, disjoint incidents separately, >=30 s then doubling escalation. Coordinator,
  eviction and shutdown flush pending counts; at most 1024 lanes and 1024 reports plus one marked mixed-lane overflow.
  Summary fields include identities/count/max wait/dominant sequence/type/duration/overlap and UTC window bounds.
  Maintenance is bounded, monotonic-time driven, memory-only; callbacks run outside locks and cannot fault execution.
  Cancellation of the attribution read is still control flow: no business executor call, terminal
  `completed_with_review` / `execution_cancelled` receipt, private payload erased. Only ordinary diagnostic faults are optional.
- **Diagnostic envelope identity** (`Domain/Logging/DailyErrorFileLoggerProvider.cs`): the ambient
  `BotContextAccessor.CurrentBotId` falls back to the hardcoded default owned bot, so a singleton scheduler warning
  about `BotId=tenant-...` could be filed under the wrong bot. The provider now prefers an explicit `BotId=`/`botId=`
  value already present in the structured message and withholds the ambient username/type when they would contradict it;
  messages without an explicit marker keep the previous behavior.
- **Foreground Gozargah site-lookup budget** (`Domain/GozargahSite.cs`,
  `GozargahSiteApiClient.OptionalLookupTimeout` = 4 s, `OptionalLookupHardMaximum` = 5 s): the one website lookup that
  runs while a user waits — owned-bot colleague-role refresh, the profile wallet line, and storefront wallet-button
  eligibility behind the tenant access decision — is bounded by ONE overall budget through
  `CreateOptionalLookupCancellation`, which also clamps to the hard maximum. All owned/admin/paid-colleague
  post-success create/update mirrors now pass `deferSend:true`, like tenant fulfillment: local draft + short queue gate,
  then owner enrichment/send in the existing outbox worker. Explicit historical sync still waits for terminal results;
  receipt-backed website wallet debit is still synchronous. Worker/funding-monitor HTTP retains its own caller token
  and provider-oriented 30 s ceiling rather than inheriting the optional lookup budget. On expiry the existing
  business rule applies: colleague promotion keeps the locally known role, wallet eligibility reports the site as
  unavailable, and no financial state is mutated from an unknown website answer.
- **Operator-channel latency-noise policy** (`Domain/Logging/TelegramLogSuppression.cs`): production review classified
  the slow-operation families. `Outcome=completed` for the two controlled guard operations (`telegram_callback_ack`,
  `telegram_mandatory_join`) is a success and stays out of the Telegram operator channel while remaining in the daily
  diagnostic file and structured telemetry. `Outcome=local_timeout` for `telegram_callback_ack` is pure UX noise and is
  ALWAYS withheld (the business handler continues; the only cost is a button spinner). `Outcome=local_timeout` for
  `telegram_mandatory_join` is withheld while it stays isolated; sustained degradation for one bot is promoted to ONE
  bounded operator incident by `Domain/Logging/TelegramMandatoryJoinIncidentAggregator.cs` (3 timeouts inside a
  10-minute window, then at most one incident per 30-minute cooldown per `BotId`). Every other outcome —
  `transport_error`, `telegram_api_error`, `channel_access_error`, `telegram_timeout` — and every Warning, Error,
  Critical, delivery-uncertain, manual-review, XUI, payment, and provider failure is still delivered. This is a narrow
  closed-list rule, not a general log-suppression framework.
- **Operator-channel success/telemetry families and repeated-incident limits** (`Domain/Logging/TelegramLogSuppression.cs`):
  five routine success families are withheld from the operator channel while existing local providers, configured
  file minimums and persisted audit evidence are unchanged: `Tenant fulfillment timing.`,
  `Tenant fulfillment post-commit notification completed.` ONLY when `outcome=delivered` (every other outcome —
  `deferred`, `delivery_uncertain`, `failed`, `manual_review`, `pre_send_route_unavailable` — and an unreadable outcome
  remain visible), `Pruned expired missing XUI volume reminder state.`, `XUI v3 renewal applied exactly once.`,
  and the exact prefix `Provisional tenant card account created.` ONLY without an attached exception. Failed,
  partial, uncertain, duplicate/consistency and manual-review provisioning events retain their own operator routing.
  Two Warning families repeat for as long as one condition lasts and are therefore limited per key by
  `Domain/Logging/TelegramOperatorNotificationLimiter.cs` with a 10-minute window: `Telegram foreground delivery
  exceeded its interactive budget` keyed by `botId|requestKind`, and `Telegram update handler running unusually long.`
  keyed by `BotId|Stage`. The FIRST occurrence of each key is always delivered, so a genuine incident is never hidden;
  only the repeats of the same still-unresolved condition are withheld. The ambiguous foreground send is still never
  retried. The limiter is bounded (4096 keys, cleared on overflow), so clearing can only add an alert, never hide one.
- **Positive mandatory-join membership cache** (`Domain/TelegramMandatoryJoinMembershipCache.cs`): one singleton
  (registered in `Program.cs`) is injected into BOTH the owned-bot gate (`TelegramBotService.isJoinedToChannel`) and the
  tenant storefront gate (`TenantBotService.EnsureTenantCustomerJoinAsync`), so a customer who already passed the join
  check is not probed again on every message and callback. Key = exact bot id (owned: runtime `BotContextAccessor.CurrentBotId`;
  tenant: persisted `BotInstance.Id`) + numeric Telegram user id + normalized channel set (trimmed, lowercased,
  de-duplicated, ordinal-sorted), so channel reordering/casing never creates a second entry and a configured channel
  change invalidates previous entries with no write path. TTL is 30 seconds. **Positive-only:** a non-member, an
  unknown/left/kicked status, a timeout, a transport failure, an API failure, and a channel-access failure are NEVER
  stored, so they are re-checked against Telegram every time and the gate keeps failing closed. A cache miss is not
  evidence of non-membership; it only means Telegram must be asked. Because negatives are never cached, the explicit
  storefront join-retry callback re-checks whenever nothing verified is cached, which is the normal state after a
  rejection. Fallback to a private instance when no cache is injected keeps unit-test constructions isolated.
- **Central Telegram logger channel is actionable, not a telemetry stream** (`Domain/Logging/TelegramLogSuppression.cs`):
  the private channel receives incidents only, while existing console/structured records, metrics and watchdogs
  retain their measurements. Daily file records still honor `errorFileLogMinimumLevel` (default Warning); request-end
  and routine-success Information records require Information minimum for file retention. Withheld from the channel:
  (1) `Telegram slow update stage.`
  attribution lines, which by themselves only explain an already-counted handler; (2) a `completed`
  `Telegram update handler exceeded the interactive latency threshold.` record whose `HandlerDurationMs` is below
  10,000 ms — production sequence 4311 was exactly this shape (users.db: `completed`, no failure code, ~5.38 s), so a
  successful five-second handler is telemetry, not an incident; (3) the `Telegram long update handler completed.` echo
  of a >= 10 s execution whose live `Telegram update handler running unusually long.` warning already delivered the one
  operator alert; (4) the two routine tenant storefront funding bookkeeping successes (`Underfunded tenant storefront
  customer-attempt alert queued.`, `Tenant storefront became underfunded.`) — the tenant owner still receives the
  durable funding notification; (5) individual `Telegram update waited unusually long.` records and
  `Telegram foreground request completed.` records without attached exceptions. First aggregate queue alerts remain
  visible; repeats are limited per bot/user lane for ten minutes. `sqlite_busy`/`telemetry_writer_loss` summaries are
  limited per bot/category; other service/payment/order failures and attached exceptions fail open.
  Still visible: the live >= 10 s root-handler warning, any `Outcome` other than
  `completed`, a duration at or above the threshold, unparseable/negative/`NaN`/`Infinity` durations (parsing fails
  open), `Telegram queue-delay incident.` lane summaries, foreground delivery/XUI/Gozargah
  timeouts, funding `became uncertain.` / scan failures, `telegram_transport_error`, `channel_access_error`,
  `DeliveryUncertain`, `ManualReview`, and XUI/payment/provider failures. The 10 s boundary is one shared constant
  (`TelegramLogSuppression.LongHandlerOperatorThresholdMilliseconds`) that `TelegramUpdateScheduler` uses to initialize
  `LongHandlerWarningThreshold`, so the watchdog and the channel policy cannot drift. Instrumentation thresholds
  (`SlowStageThreshold` 2 s, `InteractiveHandlerThreshold` 5 s, `LongHandlerWarningThreshold` 10 s,
  `LongQueueWaitThreshold` 5 s) are intentionally unchanged: routing and accurate timing boundaries address the noise.
  The watchdog ends at actual `ExecuteAsync` completion, before any post-handler SQLite review. Completed-handler
  diagnostics and duration metrics use the frozen handler scope, never claim/review/lane-occupancy time.
- **UX telemetry attribution** (`Services/TelegramInteractionActor.cs`): `TelegramUpdateExecutor` publishes the update
  sender once per execution (callback, message, edited message, inline query, chosen inline result, checkout and
  shipping queries, poll answer, chat-member updates) through an `AsyncLocal<long?>` scope, so
  `TelegramCallbackAnswerPolicy.TryAnswerAsync` and `SafeAnswerCallbackQueryAsync` can name the waiting user even though
  most call sites only hold the opaque callback id. An explicitly supplied `CallbackQuery.From.Id` always wins; a
  non-positive id is normalized to `null`; the value is diagnostics-only and never participates in authorization.
- **Broadcast entry stays inside the lane budget** (`Services/TelegramBotService.cs`): an owner broadcast callback only
  validates, enumerates recipients, persists/enqueues the work, and sends one bounded response. Recipient enumeration is
  a pure database read — two bounded audience reads, no per-user Telegram or network call — and is measured as
  `DatabaseWait` so a very large audience is visible in stage telemetry instead of hiding inside the owner callback.
  Actual fan-out belongs to the background broadcast manager and is unchanged.
- **Durable delivery is excluded from the UX budget**: `Services/TenantOrderNotificationWorker.cs` (worker and
  `TenantOrderNotificationDeliveryService`) and `Services/TenantManualReceiptNotificationWorker.cs` use the raw
  `BotClientProvider` transport and never reference `ForegroundBoundedTelegramBotClient` /
  `TelegramForegroundDeliveryPolicy`. An account delivery that legitimately takes ~28 s still completes with
  `outcome=delivered`, and `SendStarted` / `Delivered` / `DeliveryUncertain` / `ManualReview` semantics are unchanged, so
  an ambiguous send can never become a blind duplicate account delivery.
- **Queue-wait correlation fields** (`Services/TelegramUpdateScheduler.cs`): per-victim local details retain exact
  bot/user/update identities, queue wait and clipped predecessor overlap. `TelegramLaneExecutionSummary.LaneOccupancyMs`
  includes claim through terminal persistence, not handler-only time; `PreviousLaneOccupancyMs` and
  `QueueWaitOutsideBlockerMs` do not misattribute the whole delay to one predecessor. Summaries use
  `DominantBlockerLaneOccupancyMs`; absent overlap stays unattributed, never a fabricated blocker.
- **Restored Persian literal** (`Services/TelegramBotService.cs`, NOWPayments creation failure): a later edit committed
  the customer-facing sentence as literal `?` characters. The intended text
  `ایجاد پرداخت ارز دیجیتال ناموفق بود. جزئیات خطا در ترمینال ثبت شد.` was recovered verbatim from the revision that
  introduced that NOWPayments branch and is identical to the sibling messages on the same branch; it was not guessed.
- Regression coverage: `Adminbot.Tests/TelegramForegroundLatencyTests.cs` and
  `Adminbot.Tests/TelegramForegroundLatencyFollowUpTests.cs`, plus the existing `TelegramLaneOwnerRoutingTests`
  interaction-timeout guards. The follow-up file covers operator-channel noise classification, callback sender
  attribution, the site-lookup budget and the background exclusion, edit/album delivery bounds, the owned
  installation-guide / main-menu / latest-client menus through the real owned dispatcher, the real `TN:svc:`
  storefront callback path, the durable-transport architectural guard, and the full blocker-correlation metadata.
  No EF model change and no migration.

## Wallet Operations (durable receipts)

- Every balance mutation (debit, credit, refund, purchase, renewal, referral reward, provisional payment, settlement,
  admin adjustment) goes through `CredentialsStore.MutateWalletAsync`: the `WalletOperation` receipt and the balance
  change commit in ONE credentials.db transaction; the receipt records before/after balance, signed toman amount,
  `OperationKey` (a business key such as `payment:hooshpay:{id}:credit` or `purchase:{orderId}:debit`, never a
  Telegram update id), approval evidence (`official`/`provisional`/`partial` + admin id), `BotId`, and inbox sequence.
  Reusing a key with the same user+amount returns the original receipt (idempotent, survives restart); reusing it
  with different financial parameters throws loudly. No bot client or gateway object is ever stored.
- `users.db` ledger (`WalletLedgerService.RecordAsync`) is written after the credentials commit, keyed by the same
  operation key. A crash between the two commits is repaired by `WalletOperationReconciliationService`: it reads
  committed-but-unreconciled receipts older than one minute, writes the missing users.db ledger entry idempotently,
  completes payment/referral metadata, and only then marks `ReconciledAtUtc`. Repair of existing receipts never
  replays their balance changes, calls providers, or infers history from current balances. A receipt whose payment
  target is missing stays pending for operator review. There is no distributed transaction between the two databases.
- Wallet-charge campaign (#14): the owned private super-admin panel edits the global name, whole percent (1–100)
  and explicit on/off state. Defaults are disabled, بلک‌فرایدی, 20%. `WalletChargeApplicationService` freezes an
  offer in users.db before provider POST for wallet charges from **any exact registered owned bot**, regardless of
  payer role (#15). Tenant charges, unknown origins and direct orders do not qualify. Gift
  is floor(principal × percent / 100); fees, gateway admission and referral base are unchanged.
- `WalletChargeCampaignService` stages a due promise with the verified principal marker, or with subsequent
  official confirmation of a provisional credit. The local reconciliation worker verifies the exact principal receipt
  and issues the separate `wallet-charge-bonus:{provider}:{id}` credit/ledger entry once. Combined receipt uses
  the gift operation's persisted after-balance; outbox delivery never mutates wallets. Partial/provisional-only
  credits cannot authorize a gift. The completion winner emits a private financial audit with the actual principal,
  gift, total and after-balance. Historical snapshots are never rewritten; see
  [the read-only audit and remediation runbook](docs/wallet-charge-campaign-remediation.md).

## XUI Creation Reservations

- `Services/XuiV3CreationOperationStore.cs` + `Domain/XuiV3CreationOperation.cs`: before the non-idempotent XUI
  `addClient` POST, the first caller persists a stable client identity and requested plan parameters in users.db
  (`OperationKey`, owner, `PanelKey`, inbound ids, business parameters JSON). A reservation alone NEVER authorizes
  POST: the caller must also win the atomic `TryStartPostAsync` (`Reserved -> PostStarted`, exactly one concurrent
  winner; a crash after this commit is uncertain even if HTTP was never sent). After a timeout/ambiguous response the
  operation is resolved by read-back only (GET by generated email; `MatchesReservedCreation` requires exact email,
  subscription id, Telegram owner, and UUID when present). `AppliedAtUtc` is written only after proven creation or
  identity-safe read-back. Reusing a reservation with conflicting plan parameters fails loudly. A handled-but-unproven
  creation leaves its operation `PostStarted`/`Ambiguous`; the linked inbox becomes a payload-free
  `completed_with_review` receipt and later messages run immediately.
- Creation outcome state machine (`XuiV3CreationOutcome` on `XuiV3CreationOperations`): `Reserved` (identity
  persisted, no POST) -> `PostStarted` (the ONLY durable claim that authorizes POST; atomic conditional
  `Reserved->PostStarted` update, affected-rows == 1 wins) -> `Applied` (authoritative success or identity-safe
  read-back), `DefinitiveRejected` (only explicit pre-mutation validation errors such as "empty payload"/"client
  email is required"/"at least one inbound is required"; terminal, retry needs a new business key), or `Ambiguous`
  (transport timeout/lost response/unknown failure; GET-only recovery, never a second POST). `PostStarted` and
  `Ambiguous` freeze only that creation key and allow GET-only recovery; no outcome freezes the Telegram user. Migration
  `20260906040843_AddCreationOutcomesAndInboxReview` maps historical `AppliedAtUtc != null` to `Applied` and NULL to
  `Ambiguous` (never `DefinitiveRejected`).
- Operator control plane (`Services/TelegramInboxAdminService.cs`, `Services/TelegramInboxReviewStore.cs`):
  private-chat global super-admins only (default-owned non-tenant bot; tenant owners/customers get fixed "Denied."),
  handled by the receiver BEFORE normal admission so it stays reachable when customer capacity is full.
  `/inbox_uncertain [SEQUENCE|page N]` lists sanitized metadata (sequence, bot, user, update type, coarse failure
  code, ages; never payloads/keys/links); `/inbox_reconcile SEQUENCE` performs identity-safe GET read-back of linked
  creation reservations against the configured panel (never a POST, never the original handler) and persists positive
  proof; `/inbox_resolve SEQUENCE review-N` closes a terminal review receipt only when the conservative evidence evaluator
  (`CanResolveAsync`) finds no unresolved creation, unreconciled wallet receipts, pending renewal/link/order/settlement
  evidence. Ordinary non-financial failures become `completed_with_error` and require no admin action. Review metadata
  retains the reference and operator id but never gates scheduler work. Recovery receipts do not consume admission
  capacity; periodic scans record local metrics without repeated Telegram warnings. `/inbox_reject_creation
  SEQUENCE review-N` proves only the exact persisted reserved email is absent through an authenticated XUI v3 GET
  whose successful envelope is exactly `success=false,msg=Obtain (record not found)`; it atomically transitions only
  exact linked `PostStarted`/`Ambiguous` rows to `DefinitiveRejected` and records reviewer audit fields. `/inbox_retry_tenant_order
  SEQUENCE review-N` is a generic paid/unfulfilled purchase recovery that calls the central attempt coordinator with a
  durable `ReviewedRecovery` authorization (it no longer hardcodes `retry:1`). Legacy nullable renewal/link rows
  correlate only within a bounded window (five minutes before inbox acceptance through two hours after start/acceptance);
  modern rows require exact `InboxSequence`.

## Tenant purchase provisioning attempts (generational)

- A `TenantBotOrder` is the COMMERCIAL transaction (owner, customer, service, traffic, duration, prices, paid evidence).
  An `XuiV3CreationOperation` row is one IMMUTABLE PROVISIONING ATTEMPT for that order: `tenant-create:{orderId}` for
  the first attempt and `tenant-create:{orderId}:retry:N` for explicit retries. Attempts are never rewritten or reused
  with changed parameters, and the historical row is never copied into a retry.
- `Services/TenantProvisioningAttemptCoordinator.cs` is the single attempt-resolution engine used by every tenant
  purchase fulfillment path (all flow through `FULFILLPAIDTENANTORDERASYNC`). State rules: no attempt allocates the
  base key; `Reserved` reuses and may compete for its one POST; `PostStarted`/`Ambiguous` reuse for GET-only
  read-back/reconciliation only; `Applied` resumes idempotent settlement (no addClient, no retry:N) so a crash before
  `IsFulfilled=true` continues from the same account; only `DefinitiveRejected` PLUS a NEW explicit durable retry
  authorization allocates `retry:(highest+1)` with the CURRENT operational inbound/panel topology.
- Explicit retry authorization is typed (`OwnerExplicit`, `SuperAdminExplicit`, `ReviewedRecovery`) with a durable
  restricted key (`tenant-retry:{orderId}:tg:{inboxSequence}` or `tenant-retry:{orderId}:review:{reviewReference}`)
  persisted as `XuiV3CreationOperation.AuthorizedByKey` (migration `20260906081225_AddTenantCreationAttemptRetryAuthorization`).
  Automatic paths (duplicate provider callbacks, reconciliation workers, startup, customer checks, ordinary re-entry)
  pass no authorization and can never advance a generation; one authorization event grants at most one generation, so
  replaying the same key after its attempt is rejected never allocates the next one.
- The routine owner flows that authorize retries: Sales Assistant final confirmation, owner OrderId re-entry, and the
  super-admin OrderId confirm flow (including the gateway `ApplyPaidTenantOrderAsync` overloads). `/inbox_retry_tenant_order`
  supplies the reviewed-recovery authorization. No retry creates a payment, invoice, order, or price change.

## Gozargah Site Sync

- Site sync is optional and controlled by `GozargahSite*` config flags.
- Successful create/update/delete/link-change operations enqueue or send sync events through the outbox in `users.db`.
- Website records for tenant purchases belong to the tenant owner while preserving buyer Telegram id for audit. This
  owner/buyer split applies to create, renew/update, rename, delete, expired-delete, historical sync, and admin
  recovery; it never rewrites the XUI client's `tguserid` or `XuiV3ClientMetadata.TelegramUserId`.
- Gozargah enqueue/send is best-effort after a durable panel/order/ledger effect in tenant and shared customer flows;
  website failures are logged and retried from the outbox without turning a valid account operation into failure.
- Queue admission and remote send use separate per-account gates: `QueueGate` protects only the short database-only
  unresolved/latest-state lookup, semantic dedupe, and insert/reuse decision, while `AccountGate` serializes the actual
  website I/O inside `SendEventCoreAsync`. Deferred enqueues (`deferSend: true`) therefore never wait behind
  get_user/create_order/update_order/delete_order of the same account; they persist the row, wake the retry worker,
  and return.
- `get_user` failures are classified: the documented HTTP 404 missing-user result and plain business not-found/banned
  messages become terminal Skipped; HTTP 5xx, invalid JSON, HTML/non-JSON bodies, undocumented 4xx, and empty
  responses become Failed with a bounded LastError so the retry worker can recover later instead of silently losing
  the website mirror event.
- Pending sync events may need to re-read fresh XUI panel data before a super-admin retry.
- `get_user` HTTP 404 from the Gozargah website means the Telegram user has no website account; wallet-button checks treat it as expected and must not spam the Telegram logger channel.
- A `delete_order` that hits a missing website order is the desired end state (the order is already absent). `TrySendEventAsync` marks such a delete as skipped instead of leaving it `Failed`, and `SendAsync` suppresses the warning for expected `delete_order`/`update_order` 404 "not found" responses (mirroring the `get_user` exemption). Without this, a stuck/duplicate delete stays `Failed` and the two-minute `GozargahSiteSyncRetryService` resends and re-logs it forever, flooding the logger channel with repeated `Order not found.` messages.
- Owned-bot profile/status messages should display Gozargah `get_user` 404/not-found as `متصل نشده`, not as the raw HTTP/API error.
- Owned super-admin **ℹ️ See User Account** accepts a positive numeric Telegram id, bare/@ username or a single-profile
  HTTP/HTTPS `t.me` URL via `Domain/TelegramUserAccountReference.cs` and `TelegramBotService.UserAccountLookup.cs`.
  `CredentialsStore.FindUsersByUsernameAsync` performs an exact ASCII-case-insensitive detached credentials.db read
  capped at two results: historical duplicates require numeric id instead of choosing a private profile arbitrarily.
  Only observed usernames are searchable (refreshed/cleared by later Telegram interactions); no remote username lookup,
  schema migration or new authority. Numeric/username results use the same profile renderer, adding
  `⛔ وضعیت: بلاک` only when global `CredUser.IsBlocked` is true; unblocked profiles have no status line.
  This is independent of website bans or Telegram reachability.
  Coverage is in the existing `AdminPanelRoutingTests.cs`; no wallet, order or other bot's conversation is changed.
- A successful non-banned `get_user` lookup means the owned-bot buyer should be promoted to `CredUser.IsColleague=true` before tariffs, purchases, or renewals are priced.
- Tenant renewal fulfillment mirrors the purchase `fulfillmentCommitted` boundary: after the atomic users.db commit
  (order fulfilled + ledger + notification intents) any post-commit failure (operation `MarkSettledAsync` or optional
  website mirror) is logged as a bounded warning and still returns Applied; the renewal operation stays locked and the
  recovery worker settles it later from its durable Applied state. `MarkSettledAsync` is virtual only as a test seam.
- `TenantOrderNotifications` (users.db outbox) retention is configurable via `tenantOrderNotificationRetentionDays`
  (positive, default 30). The worker deletes at most 100 rows per scan that are Delivered, older than the cutoff, and
  carry no claim/lease; Pending/Processing/DeliveryUncertain/ManualReview/FailedPermanent/Superseded rows are never
  removed.
  Migration `20260909204045_HardenTenantOrderNotificationOutbox` adds `SendStartedAtUtc` and the
  (Status, DeliveredAtUtc) index. Almost every kind in this outbox is post-fulfillment, but
  `tenant_card_receipt_reupload_recovery` is deliberately **pre-fulfillment**, so the worker's `IsFulfilled` gate is
  skipped for that one kind only (see the missed-receipt recovery notes).
- Notification worker durable send phase: after the atomic claim the row is Processing with `SendStartedAtUtc=null`;
  the phase is persisted immediately before the Telegram transport call. An expired lease with a null phase is
  recycled to Pending (send never started, retryable); an expired lease with a set phase becomes DeliveryUncertain
  (remote outcome ambiguous, never replayed).
- Tenant storefront funding alerts (users.db `TenantStorefrontFundingAlerts`/`...States`) are edge-triggered on `TenantAccessDecision.InsufficientFunding` only; `underfunded_transition` fires once per underfunded episode, `customer_attempt` obeys `tenantUnderfundedCustomerAttemptNotificationCooldownMinutes` (default 15). Owner delivery always goes through the owned/default bot, never the tenant bot transport; the customer lane only persists/queues rows.
  Both alert kinds explain that the storefront stays active on central gateways, personal card is temporarily
  unavailable, and central-sale profit repays shared bot-wallet debt; the existing OR recovery rule is unchanged.
- Funding-alert worker two-phase delivery mirrors the notification outbox: claim sets Processing + `SendStartedAtUtc=null`, the phase is persisted immediately before Telegram transport via a conditional update (Id + Processing + ClaimToken + null phase; 0 rows updated => no send). Expired lease + null phase => recycled to Pending/retryable; expired lease + set phase => DeliveryUncertain, never replayed. `Cancelled` is terminal.
- On funding recovery (`Allowed`) the same transaction clears the state episode and cancels Pending rows plus Processing rows whose send never started; Processing rows with `SendStartedAtUtc != null` stay conservative. Pre-send, the worker re-validates the storefront state: must exist, `IsUnderfunded`, and `EpisodeNumber` must match the alert (0 = legacy row, accepted while underfunded); otherwise the alert is cancelled without any Telegram call. Migration `20260910001835_HardenTenantStorefrontFundingAlertDelivery` adds `SendStartedAtUtc`, `EpisodeNumber`, and the (Status, DeliveredAtUtc) index.
- Delivered funding-alert retention is configurable via `tenantStorefrontFundingAlertRetentionDays` (positive, default 30); the worker deletes at most 100 Delivered rows per scan that are older than the cutoff and carry no claim/lease. Pending/Processing/DeliveryUncertain/ManualReview/Cancelled rows are never auto-deleted.
- `TenantStorefrontFundingMonitorHostedService` (interval `tenantStorefrontFundingMonitorIntervalMinutes`, positive, default 5) proactively detects external Gozargah wallet drops between customer interactions. It uses the read-only `TenantAccessService.EvaluateFundingSnapshotAsync` (no debt repayment, no site-wallet debit, no wallet/order/payment/XUI mutation), dedupes owners to one get_user per owner per cycle, processes a rotating bounded batch of 20 storefronts, and skips overlapping cycles.
- Optional Gozargah `get_user` lookups for owned-bot pricing and wallet-button visibility are fail-soft with a short timeout; a slow website API must not block tariff or purchase menus.
- Owned-bot renewal with a selected Gozargah website wallet falls back to a local bot-wallet debit if website
  eligibility or post-XUI debit fails; the local balance may become negative and a dedicated ledger provider records
  the compensation. Explicit bot/site bans still block service and never use this fallback.
- Central owned-bot purchase and renewal logs include the wallet that was actually debited (`کیف پول ربات`,
  `کیف پول سایت گذرگاه`, or the bot-wallet fallback after a site-wallet failure). This audit value comes from the
  completed settlement result, not merely the payment button selected by the colleague.

## Current Gotchas

- Persian/RTL Telegram text and emoji are production UI; edit surgically and verify diffs for mojibake.
- Storefront mandatory join is an ADMISSION policy only. New customer-wallet navigation, top-up, amount entry,
  gateway selection, `TN:PAYWALLET:*` and `TN:RNWALLET:*` all pass the tenant storefront's existing
  `EnsureTenantCustomerJoinAsync` gate (including the positive membership cache) before any wallet work runs, but
  payment inquiry (`hpchk_`/`tmchk_`/`upchk_`/`apchk_`/`check_crypto_payment_`/`settle_crypto_partial_`), provider
  settlement and `WalletOperationReconciliationService` receipt recovery must NEVER consult current membership. An
  already-created invoice still settles after the customer leaves the channel, and a committed debit still reconciles.
  Do not duplicate the join check or add one to settlement/recovery paths.
- Tenant-origin settlement notifications are bound to the exact BotFather identity captured when the invoice was
  created (`WalletOriginTelegramBotId`, migration `20260923100853_TenantCustomerWalletBotIdentityBinding`). If the
  storefront token is replaced, delivery parks as `manual_review` / `bot_identity_changed` instead of being sent
  through the replacement bot; the wallet credit, ledger entry and settlement stay final and are never repeated,
  rolled back, or re-credited for a delivery failure. Owned and historical rows without the field use the owned
  path unchanged.
- Tenant customer replies must build their reply keyboard from a freshly persisted storefront row via
  `BuildTenantReplyKeyboardForStore(freshRow)` or `BuildCurrentTenantReplyKeyboardAsync`. The parameterless
  `BuildTenantReplyKeyboard()` renders a deliberately wallet-less keyboard and is kept only because
  `ClientDownloadTests` reflects on it, so new customer-facing tenant replies must not call it.
- Super-admin `📊 آمار هفتگی` and `📈 آمار ماهانه` use only the latest 7/30 completed Tehran days through yesterday.
  Daily users are globally distinct across all owned/tenant bots, interactions include messages and callbacks, and
  configured super-admin ids are excluded. Both commands send a readable PNG line chart plus a concise caption rather
  than a text-only daily list. Tenant owner stats reuse the same parser with a strict tenant `BotId` filter.
- Scheduled usage reporting is controlled by optional `weeklyUsageReportEnabled`; a missing old config key is false and
  must not fail startup. Saturday 00:01 Tehran delivery compares the completed Sat-Fri week with its predecessor. Sales
  include only structured successful owned account purchase/renew events and fulfilled tenant order `SalePriceToman`.
- Owned wallet-charge and tenant online-payment buttons show their instant-settlement label and customer-facing fee
  policy: NOWPayments 0%, Tetraminator 12%, and HooshPay 15%. Owned amount entry explicitly supports either a suggested
  amount button or a manually typed toman amount; legacy gateway button labels remain routable after deployment.
- `UsageReportDispatches` exists only in `users.db`; unique `ReportKey`, atomic claims, and leases prevent concurrent
  workers. Failed generation or Telegram delivery releases the same row for retry; successful delivery is terminal.
  If Telegram returns a valid message but final sent-state persistence fails, the worker records a non-retryable
  reconciliation state instead of deliberately sending a duplicate. The report sender bypasses payment logging, so it
  does not trigger database backups.
- `credentials.db` is shared wallet/profile state and is intentionally kept stable.
- Financial `LogPayment` backup sends both `credentials.db` and `users.db` to the configured backup channel; backup failures must stay fail-soft and must not break settlement.
- XUI v3 panel responses may omit `Traffic`; helpers must use null-safe access and fallback to top-level fields or `Extra`.
- The daily 08:00 time-expiry reminder must exclude finite accounts whose bytes reached quota or whose traffic row is
  disabled at/above 99%; volume consumption messaging belongs only to the independent volume worker. Its optional
  config defaults are disabled/30 minutes, enabled interval must be 5-1440, and production config explicitly enables
  30 minutes. The full clients list supplies normal usage/`updatedAt`; direct client GETs are limited to persisted,
  backoff-controlled expiry verification or newly due reminder-comment enrichment and must never become general
  per-client polling. Reminder messages show only the verified customer `UserComment`, never raw metadata JSON.
- `XuiV3VolumeReminderStates` is unique by credential-free `PanelKey + ClientId`. A cycle resets for counter drop,
  quota increase, client recreation, newer bot renewal metadata, or successful owned/admin/tenant renewal hook;
  `updatedAt` alone never resets it. Only the highest crossed threshold is sent, stale ambiguous claims are suppressed
  to prevent duplicates, and a successful renewal must never be rolled back when reminder-state persistence fails.
  Volume eligibility persists a sanitized reason and per-expiry-source categories. A list/metadata expiry conflict is
  verified read-only by numeric client id plus normalized email; GET failure/mismatch is fail-closed with backoff, does
  not claim or advance 80/90/99, and no volume-reminder path may mutate an XUI account.
  Daily receipts survive restart. Both scans exclude conflicting duplicate ids and verify the detail owner,
  comment, origin bot and provisional status before claiming. Do not substitute the default bot for a missing shop.
  Volume claims also compare the current stored owner, email and list bot in the conditional write.
- Metered XUI pricing is centralized in `XuiV3PurchaseService.ResolvePurchase`: finite durations charge
  `trafficGb * rolePricePerGb + days * rolePricePerDay`, while zero-day lifetime durations charge
  `trafficGb * rolePricePerGb * lifetimePriceMultiplier` and round upward to whole toman. Missing daily prices,
  lifetime multipliers, and duration `isEnabled` values default to zero, one, and true for catalog compatibility.
  Disabled durations must be omitted and rejected across owned purchase/renewal, super-admin creation, and tenant
  purchase/renewal; the separate fixed-price `kind=unlimited` plans do not use these metered fields. The resolver also
  returns the authoritative metered component breakdown, and owned-bot final purchase/renewal previews must format
  that stored breakdown rather than recalculate rates or subtotals in the Telegram presentation layer.
- Unlimited audience and role price are intentionally separate. Generic `ResolvePurchase(selection, isColleague)`
  remains capable of resolving both public and colleague prices for tenant calculations; owned and tenant wrappers
  revalidate their respective audience policy before preview, callbacks/state consumption, payment/order creation,
  and final fulfillment. The Eco unlimited plans are owned-colleague-only but tenant-visible. They use ordinary tenant
  markup pricing: zero markup keeps the configured user price, while positive markup applies to the colleague base
  cost; owner base cost remains the colleague price and profit is never negative.
  Missing policy fields preserve legacy behavior (`false`, `true`, `false` respectively), so no database migration or
  callback/state format change is required. Super-admin manual creation remains an administrative `IsEnabled` flow.
- Owned XUI purchase state restored from `BotUserStates` is revalidated against the live catalog before count,
  comment, preview, or confirmation is consumed. Removed/disabled service, low traffic, disabled/custom-out-of-range
  duration, and disabled unlimited sub-plan lazily return only that bot/user to the earliest valid selection step;
  valid service/traffic choices are preserved, the triggering text is not reused, and no wallet/order/XUI effect occurs.
  Service/traffic/duration/plan/count callbacks repeat the same checks, while final resolution remains fail-closed.
  `BotUserState.ApplyPartial` deliberately means `null = preserve`; use an explicit empty string to clear one string or
  `UserDbContext.ResetUserStatus` to atomically clear all transient fields and install a replacement state. Recovery
  audit events contain only bot/user identity, previous step, coarse target, and safe service key.
- The normal metered service may enable `customDurationDays` with an inclusive `minimumDays`/`maximumDays` range capped
  at 365. Typed Latin, Persian, or Arabic-Indic whole numbers are persisted in callbacks, `users.db`, and tenant orders
  as canonical `days-N` keys. Missing policy means disabled. Custom days are independent of preset `isEnabled` flags,
  but are revalidated against the live policy before owned/tenant confirmation, payment activation, and fulfillment;
  `days-` is reserved and cannot prefix configured duration keys. Tenant purchase/renewal summaries show the effective
  storefront traffic/day calculation without exposing colleague base rates. This behavior needs no database migration.
- XUI v3 request timeout is controlled by `xuiV3RequestTimeoutSeconds` in `Data/configuration.json`; slow panels can otherwise time out during `/panel/api/clients/add`.
- Owned and tenant renewal entry uses explicit account-selection state and always clears that bot/user state before a
  terminal lookup/service/panel result. Entry, success selection cards, and terminal results expose `x3:home`, so reply
  keyboard text cannot keep being consumed as an account name. Non-owner targets require `x3:rgo`; after confirmation
  the payer gains renewal only, never configuration/change/delete/state access. The panel UUID lock is stored separately
  from `PaymentMethod`, never transported in callbacks/logs, and exact email+UUID matching is repeated before preview,
  order creation, payment settlement, or XUI mutation. The payer is audit actor only; existing `TgId`, metadata owner,
  UUID, password, SubId, and protocol identity are preserved.
- `ApiServicev3.GetClientAsync` normalizes both legacy direct `obj` and current 3x-ui `obj.client` detail envelopes,
  merging wrapper `inboundIds` without synthesizing identity. Tenant renewal classification uses that identity-checked
  detail comment before inbound/expiry inference because active normal and unlimited accounts share inbounds and an
  unlimited first-use expiry becomes positive after connection. `ServiceKey` plus `ServiceKind` must agree with one
  enabled catalog service. A transient detail failure may use readable list metadata but never legacy inference.
- After a successful detail read with no usable metadata, national inbound and negative first-use expiry remain
  deterministic. A positive/zero-expiry legacy account matching multiple categories must preserve its exact email+UUID
  lock and let the customer explicitly choose among live tenant-compatible services; quota, duration, display text, and
  free-form comments are never heuristics. `BotUserState` and `TenantBotOrder.RenewalServiceResolutionMode` persist the
  evidence. Migration `20260901234439_AddTenantRenewalServiceResolutionMode` adds nullable columns only, with no backfill
  or financial/XUI work. Null historical unpaid ambiguous orders must be recreated; null paid ambiguous orders stop for
  support review before `UpdateClient`. Payment activation and fulfillment revalidate the current candidate set.
- Tenant metered tariffs show effective storefront per-GB/per-day rates, active/custom durations, and exactly one sample
  whose total comes from authoritative tenant pricing. Purchase and renewal payment-choice messages explain that verified
  online payments fulfill automatically, while card-to-card waits for tenant-owner approval and may take longer.
- Owned and tenant renewals use the same account-level unresolved lock around their session/order operation key. A new
  renewal is rejected before mutation when UUID (or legacy email fallback) has pending, processing, ambiguous,
  manual-review, or applied-unsettled work. GET-only recovery uses `CompareRenewalState` with Applied,
  DefinitelyPreMutation, PartiallyApplied, Drifted, and Unavailable outcomes and persists a credential-free per-field
  summary. UUID, quota, expiry, enabled state, semantically compared renewal metadata, and an intentionally changed
  owner are authoritative; inbound membership, traffic-row enable, LimitIp, password, SubId, and preserved protocol
  extras are not renewal-controlled success criteria. Direct `clients/get/{email}` results are identity-checked because
  affected panels can return an unrelated client with HTTP 200; mismatch falls back to exactly one UUID match from
  `clients/list`. Recovered Applied operations reuse the existing exactly-once settlement gates. Partial/drift stays
  locked in ManualReview. A new operation stores a credential-free pre-mutation snapshot; at least three exact pre-state
  GETs spanning ten minutes may mark it Failed/NotApplied, leave settlement untouched, clear the lock, and allow a fresh
  renewal. Rows without that snapshot can never auto-unlock this way. Recovery never replays or recomputes UpdateClient.
- XUI v3 retries transient TLS/socket/timeouts and HTTP `408/429/502/503/504/520-527` only on reads.
  Each attempt uses a new handler, exact HTTP/1.1 and `Connection: close`. Writes never follow redirects.
- XUI v3 account creation treats generated email as the idempotency key. `addClient` is never replayed: if the add or the follow-up client/link read fails ambiguously, the bot re-reads the panel by email and returns the recovered panel UUID/subId when the account exists instead of creating a duplicate.
- XUI v3 failures must never expose panel URLs, root paths, endpoints, responses, tokens, or cookies in Telegram.
  The adapter discards provider bodies and paths from exceptions and diagnostics. Only fixed message categories,
  HTTP status, retry counters and transport flags leave the boundary. Preserve the exact absence check and
  the three validation suffixes. A duplicate hint permits a read only.
- XUI v3 link changes use a durable users.db saga shared by owned and tenant bots. The first `ach/asch` click only
  creates a ten-minute confirmation; an atomic callback claim, filtered unique `PanelKey + ClientId` index, and
  renewable lease ensure only one processor can rename a physical client. Snapshot and replacement email/UUID/subId
  are persisted before the first POST and reused after callbacks, timeouts, and restarts.
- Link-change identity, attach, detach, corrective-update, and traffic mutations use `NoAutomaticRetry`. Ambiguous
  responses are resolved by read-back; timeout/TLS/520/incomplete responses are `Unknown`, never empty inbound or zero
  traffic. Recovery remains locked until verification or manual review. Direct `GetClient` data supplies stable fields,
  list data supplies inbound membership, semantic JSON/null comparisons prevent false `final-fields` failures, and
  normal success logging/site sync occurs only after final verification.
- Link-change configuration keys are optional for backward compatibility and default in `AppConfig` to confirmation
  10m, poll 30s, 12 attempts, max delay 900s, and lease 300s; explicit out-of-range values fail startup. `PanelKey`
  hashes the endpoint without storing its URL and preserves case-sensitive path components.
- Durable link-change recovery treats operation columns as the immutable target identity and strips typed/response-only
  keys from XUI extension data. This prevents stale duplicate `uuid/email/subId/client` data from causing false
  `final-fields` failures or repeated corrective mutations after the panel already committed the rename.
- The 3x-ui global clients API uses different UUID names on each side of the boundary: GET `ClientRecord` responses use
  `uuid`, while POST update bodies bind `model.Client.id`. `ApiServicev3.PrepareClientUpdatePayload` performs this
  mapping; sending `uuid` in an update silently preserves the old credential on 3x-ui 3.4.x.
- A 3x-ui email rename can recreate the old email as a distinct detached ClientRecord while inbound synchronization is
  in progress. Link-change recovery deletes that row only after the replacement is fully verified, the old row has a
  different numeric id, still owns the original UUID, and has an authoritatively empty inbound set. Deletion uses
  `keepTraffic=1` and read-back, so ambiguous responses are not replayed blindly.
- XUI v3 creation-result expiry display resolves top-level `ExpiryTime`, nested `Traffic.ExpiryTime`, and client `Extra`
  before falling back to the submitted payload. This protects normal fixed-date accounts from being displayed as
  unlimited when newer 3x-ui responses return a zero top-level expiry field.
- `ApiServicev3.UpdateClientAsync` copies outgoing payloads and normalizes any legacy `Extra.allowedIPs` string into
  the JSON string-array required by 3x-ui 3.4.x. This protects owned/tenant renewal, link-change, comment, and
  enable/disable updates without discarding other panel fields.
- Owned bot `💻 ارتباط با ادمین` reads only the active bot's `SupportAccount`; it must not leak the default brand's
  support account when the active owned bot has no configured support contact.
- Operational payment/account logs are delivered through the default owned bot to the central logger channel; include origin bot metadata in the message for non-default owned bots and tenant storefronts.
- Super-admin XUI bulk-account creation audits use the dedicated `LogTelegramHtml` event: builders emit encoded `<code>` entities, the default logging bot sends them with Telegram HTML, and no financial database backup is triggered. Ordinary `LogInformation` channel messages remain plain text.
- Tenant owner mutation buttons use target-state callbacks plus row revision and an issue timestamp. Legacy invert-state
  `TBM:TOGGLE*` callbacks are read-only; delayed or repeated buttons must never reverse a newer bot/gateway/join state.
- Telegram callbacks can be stale; acknowledge long owner operations before external calls and reject expired mutation
  callbacks without changing state. Owner-panel no-op edits should be detected before calling Telegram.
- Telegram blocked-user, deactivated-user, chat-not-found, and forbidden errors are definitive per-user delivery
  failures. `Request timed out` is a transient transport failure and must never be described as an unreachable chat.
- Before every `MultiBotHostedService` receiver generation, Telegram webhook state is probed once. An active webhook is
  deleted with `dropPendingUpdates=false` and absence is verified before `StartReceiving`; transient probe/delete
  failure starts no receiver and uses the existing serialized recovery. Runtime `webhook is active` 409 schedules one
  bot-scoped stop/preflight/restart task. A real duplicate `getUpdates` process remains critical and is never restarted
  automatically; operators must remove the duplicate deployment, old service, or screen/tmux process.
- XUI/HTTP `TaskCanceledException`, `TimeoutException`, and `HttpClient.Timeout` during update handling are treated as external operation timeouts. The active bot logs `handle_update_external_timeout` and sends a best-effort retry notice instead of turning the panel delay into a Telegram polling failure.
- `Domain/Logging/TelegramLogger.cs` truncates plain-text application logs before sending them to Telegram so large exception stacks do not trigger `message is too long` and create secondary logger noise.
- `Domain/Logging/DailyErrorFileLoggerProvider.cs` writes warning/error/critical diagnostics with full exception chains
  and active bot context to the configurable daily `Data/Logs/errors-{shamsiDate}.log` file. It masks common token,
  authorization, cookie, API-key, and secret representations and is fail-soft if disk logging is unavailable.
- In owned customer routing, XUI v3 free-trial messages must be handled before purchase text flow. The trial start clears any half-built purchase session so metered purchases cannot reach summary without `TrafficGb`.
- "🗽 Admin" is privileged high-priority owned-bot navigation for configured super-admins (`AppConfig.AdminsUserIds`):
  `HandleUpdateCoreAsync` evaluates `TryHandleSuperAdminPanelEntryAsync` (then the "📑 Menu" exit) BEFORE every stateful
  XUI/customer/renewal/colleague handler and any service-plan/panel dependency. It authorizes against the admin list
  only (never `CredUser.IsColleague` or tenant ownership), refuses outside owned bots, clears only the current
  BotId/user conversation plus the in-memory XUI purchase session, and sends the fixed `پنل مدیریت` keyboard. Panel
  labels `🤝 همکار کردن کاربر` / `👤 لغو همکاری کاربر` toggle only `CredUser.IsColleague` (shared seam
  `ApplyColleagueRoleChangeAsync`) and never mutate the configuration-controlled admin allow-list.
- Bot token duplication between owned and tenant bots must be rejected or disabled at runtime.
- `MultiBotHostedService` serializes start/stop/cleanup per `BotId`; never register a receiver outside that lifecycle
  gate or overwrite its CTS. A transient bounded `GetMe` probe starts one optimistic receiver and completes identity/
  command setup in the background with `initializing/degraded` status. Invalid and duplicate tokens remain fail-closed.
- `telegramBotStartupProbeTimeoutSeconds` controls startup, registration and forced-join capability probes (default 12 seconds);
  owner-panel token refresh instead uses a fixed 2-second foreground deadline and bounded memory-only cache.
  `SetMyCommands` is background initialization and must not stop an already registered receiver.
- Super-admins can use `🤖 وضعیت ربات‌ها` to see process-local receiver health for every owned, assistant, and tenant bot. The report comes from `BotRuntimeStatusStore`; it never exposes tokens and does not call Telegram.
- Telegram polling 5xx bursts such as `502 Bad Gateway` and delivery timeouts such as `Request timed out` are transient Telegram-side noise. They are swallowed before operational Telegram logging and should not be sent repeatedly to the private logger channel. They now also apply a bounded per-bot backoff through `Domain/Logging/TelegramPollingBackoffPolicy.cs`: `TelegramPollingBackoffTracker` keeps `ConsecutiveTransientFailures`/`LastFailureAtUtc`/`LastOperationalLogAtUtc` per internal `BotId` (in-memory only, no schema, no migration), the delay is `1s,2s,4s,8s,16s,…` capped at 30s with ±20% jitter, and it is awaited with the receiver token (shutdown during backoff is the normal stop path). State decays after a `HealthyResetSeconds` (60s) gap because Telegram.Bot 22.10.3 only invokes the error handler on failure and exposes no successful-empty-`getUpdates` callback, and it is cleared on 429, on a per-user delivery error, and when a receiver stops (`StopBotCore`), so historical tenant ids cannot accumulate state. `IsTransientGatewayFailure` is the single classifier shared by `MultiBotHostedService` and `TelegramBotService`; it trusts Telegram API error codes and `RequestException.HttpStatusCode` 5xx (the Telegram edge can return a plain status without a JSON error body), and it walks the exception chain so the Telegram.Bot 22.10.3 `RequestException -> HttpRequestException -> IOException -> SocketException` TLS/connection-reset shape (`Bot API Service Failure: ...`) is transient instead of falling through to the legacy polling logger; permanent evidence (400/401/403 and both 409 conflict variants) is evaluated first and always wins, and 408/425 stay transient. Bursts log at most one `Telegram polling degraded.` summary per bot per window (suppressed from the Telegram channel); only genuine non-transient polling errors reach the process console, and these failures are never written to `TelegramOutbox`.
- Telegram `429 Too Many Requests` is handled centrally through `Domain/Logging/TelegramRateLimitPolicy.cs`: the polling error handler pauses the receiver for Telegram's `RetryAfter` (+1s buffer, capped at 60s) before the next `getUpdates` (runtime clients set `RetryCount=0`, so Telegram.Bot performs no automatic 429 retry and the receiver would otherwise tight-loop), the update wrapper swallows a 429 after the same backoff instead of letting it kill the receiver, and `Domain/Logging/TelegramLogSuppression.cs` suppresses any log entry whose exception is a Telegram 429 so the logger never amplifies the rate-limit storm. Receivers keep polling after the window and are never restarted, so no duplicate receiver instances can appear.
- `Domain/Logging/TelegramLogger.cs` also applies message-level channel suppression for known noncritical noise: stale Sales Assistant callbacks, unchanged Telegram edits, receipt-photo relay warnings that have a text fallback, repeated tenant forced-join probes, routine XUI v3 volume-reminder scan summaries, and Telegram polling 5xx/429/timeouts. Suppression is Telegram-provider-only, so standard/local logging retains these entries; payment/audit logs and real token/XUI/settlement failures still reach the private channel.
- Tenant forced-join activation validates the tenant bot identity, channel access, administrator-list access, and that the
  bot itself is an administrator; it never probes the tenant owner's membership. Runtime storefront access still checks
  each actual customer with `GetChatMember` and remains fail-closed. Only Telegram 400 `PARTICIPANT_ID_INVALID` receives
  one 500ms cancellation-aware retry; unrelated 400 responses and permission failures are never retried.
- All production data access uses factories with short-lived contexts (`UserDbContextFactory`,
  `CredentialsDbContextFactory`, `CredentialsStore`, `UserStateStore`, `UserWorkflowStore`, inbox/creation/settlement
  stores). No EF-tracked entity survives a Telegram/XUI/gateway/website HTTP call or `Task.Delay`; reads are
  `AsNoTracking` detached snapshots, writes reload their targets in the saving context. The only process-wide lock
  left is the daily error file logger's append lock (protects a genuinely global file resource); `MultiBotHostedService`
  serializes receiver start/stop per `BotId` through per-bot lifecycle gates. The legacy `PeriodicTaskRunner`
  (`async void` timer + static DbContext) and `ZibalHttpServer` are dead code with no source references and are not
  registered anywhere.
- A Telegram log destination is configuration, not data. Never treat a non-blank string as "configured": validate it
  through `TelegramDestination` (or `Sanitize`/`SelectValid`) before it reaches `ChatId` or an outbox row. In
  particular `AppConfig.BackupChannel` is a `long` whose default is `0` and must never be rendered as the string
  `"0"`, and `configuration["backupChannel"] = ""` throws in the configuration binder because the key is numeric —
  absence is the only supported "unset" form for that legacy key. A durable row whose destination can never be
  delivered must be dead-lettered with `invalid_logger_destination`, never retried as a transient failure, because a
  local `ArgumentException` from Telegram.Bot has no attachable Telegram response and would otherwise keep the row
  Pending forever while the real configuration fault stays hidden.
- `Data/configuration.json` is production state and a real outage was caused by a human pruning it against an example
  taken from another branch, which deleted `xuiV3ApiBaseUrl` and the per-bot `loggerChannel`/`backupChannel` values.
  Never prune or rebuild it from a key list (`jq '{known keys}' … > new-file`), never treat
  `Data/configuration.example.json` as a schema — it intentionally omits deployment-specific sections and its own
  `_readme` block says so — and make configuration edits additive and targeted. `jq` also rejects `//` comments, which
  is why the example's warning lives in a `_readme` key rather than in JSON comments. Startup validation is
  `ConfigurationPreflight`; it never writes config and never rejects an unknown key.

## Owner Notification Routing and Telegram Lane Safety

- Owner-facing operational notifications (`owner_sale_notification` from `TenantOrderNotificationWorker`, and storefront
  funding alerts from `TenantStorefrontFundingAlertDeliveryService`) are routed by the single
  `Services/TenantOwnerNotificationTransportResolver.cs`. The persisted `BotInstances.TenantOwnerNotificationBotId`
  wins when it still points at an owned bot that the same owner controls and that is enabled with a configured token.
  Otherwise the resolver derives the transport deterministically from the newest `BotUserStates` row for that owner
  restricted to those same valid owned bots (`explicit` then `historical_bot_user_state`). No valid owned bot, or no
  historical evidence at all, yields `OwnerNotificationTransportUnavailableException`
  (`owner_notification_transport_unavailable`) and the row stays a retryable pre-send failure: the owned default bot and
  the tenant bot are never used as owner operational transport. Sales Assistant sale notices keep their own separate
  route (`SalesAssistantSaleNotification`), and customer delivery keeps using the order's tenant bot.
- `BotInstances.TenantOwnerNotificationBotId` is written opportunistically when an owned bot is created for an owner
  (`TenantStoreStore`, `Program` bot sync); `TenantStoreStore` also backfills tenants that still have a null value.
  Migration `20260910184123_AddTenantOwnerNotificationRoute` only adds the nullable `TEXT(64)` column. It never
  backfills and never writes the default bot, so legacy tenant rows stay null and are resolved by evidence at send
  time; it is the final `UserDbContext` migration and `Database.Migrate()` startup behavior is unchanged.
- Telegram callback acknowledgements use `Services/TelegramCallbackAnswerPolicy.cs`: one 2-second linked-token budget
  per acknowledgement, local timeout / `RequestException` / `ApiRequestException` are best-effort and never abort the
  business flow, `query is too old` / invalid query id / expired response timeouts are harmless noise, and the caller's
  outer cancellation still propagates. Applied by `TelegramBotService`, `TenantBotService`, `SalesAssistantService`,
  `XuiV3AdminFlowService`, and `XuiV3BotFlowService.AnswerCallbackSafelyAsync`. Business-critical Telegram sends are
  deliberately not converted to best-effort acknowledgements.
- `TelegramBotService.isJoinedToChannel` checks every mandatory channel under one overall 5-second budget (not 5
  seconds per channel) and fails closed on timeout, transport failure, or channel-access errors, so a slow channel can
  never open a storefront. Tenant forced join keeps its separate per-customer `GetChatMember` fail-closed check with a
  single `PARTICIPANT_ID_INVALID` retry.
- Background notification workers persist only stable reason codes from
  `Services/TelegramDeliveryFailureClassifier.cs` (`telegram_chat_not_found`, `telegram_bot_blocked_by_user`,
  `telegram_user_deactivated`, `telegram_forbidden`, `telegram_api_400_other`, `telegram_api_429`,
  `telegram_api_5xx`) plus generic uncertainty codes; raw Telegram exception text is never stored. Both workers claim
  only `Pending` rows, so `ManualReview`, `DeliveryUncertain`, and `Cancelled` history is never replayed, and compaction
  deletes only old `Delivered` rows.
- Test infrastructure: `Adminbot.Tests/SqliteTestPools.cs` releases SQLite connection pools per fixture path and
  per fixture directory only. Global `SqliteConnection.ClearAllPools()` must not be used from fixture disposal, because
  a SQLite pool is keyed by the exact connection string: clearing only the fixture's own shape leaked pooled handles
  for production options, the read-only backup snapshot, and the shared-cache outbox, and the fixture directory delete
  then failed with `IOException: The process cannot access the file ... because it is being used by another process`.
  Fixture connections declare `Pooling=false`, and the helper refuses any directory outside the OS temp root.
- **Owned customer keyboard layout:** `Services/TelegramBotService.cs` renders the home menu as five two-button rows
  for both ordinary customers and colleagues. Account management applies role visibility and the live download switch
  before `Chunk(2)` packing; only an odd final action may occupy a single-button row. Labels, row-major action order,
  handlers and the tenant `/start` return remain unchanged. `Adminbot.Tests/ClientDownloadTests.cs` covers both roles
  with downloads enabled/disabled and the live-switch transition.
- **Owned and tenant installation tutorials share the same built-in photo albums, not configured URLs.** Three albums ship
  under `Assets/tutorials/` (`android_v2rayng`, `windows_v2rayn`, `ios_android_v2box`). The original numbered
  instructional slides remain PNG without lossy recompression; the six-slide iOS album is about 8.19 MiB. A clean
  publish directory must contain exactly one version of each slide: leftover JPEG copies would be uploaded as
  duplicate steps because the resolver also accepts JPEG.
  `Services/TenantTutorialAssetService.cs` owns the closed kind set (`TenantTutorialKinds.Android|Ios|Windows`),
  directory mapping, supported formats (`.jpg/.jpeg/.png`, case-insensitive; `.webp` excluded), natural step ordering,
  and batching. `Services/TenantTutorialAlbumSender.cs` uploads each batch as a real Telegram media group (at most
  10 items; caption on the first slide of the first group only); a single image uses `SendPhoto`. Streams open per
  batch and are disposed when its request finishes.
  Tenant customers retain `راهنما نصب` / `💡راهنما نصب` and `TN:tutorial:android|ios|windows`.
  Owned navigation lives in `Services/TelegramBotService.Tutorials.cs`: `⚙️ مدیریت اکانت` → `📚 آموزش‌های متفرقه`
  → `💡راهنما نصب` → Android/iOS/Windows choices; neither tutorial action appears on the owned home keyboard.
  `owned:tutorial:android|ios|windows` uploads the same original files; `owned:tutorial:back` returns to miscellaneous
  tutorials. Tutorial/account-parent navigation precedes purchase/APN text handling and preserves the active
  bot/user conversation; callbacks acknowledge before file I/O. Tutorial handlers perform no financial writes and
  accept only closed platform kinds, never paths or configured URLs. Normal dispatcher profile/last-seen touches
  remain unchanged. Tenant routing runs before owned tutorial callbacks, preserving namespace isolation.
  The menus do not read legacy per-bot platform URLs or `TenantTutorialsJson`. Tenant owner configuration is disabled:
  the `🎓 آموزش‌ها` button is no longer
  rendered, and stale `TBM:tutorials` / `TBM:tutorial-add` / `TBM:tutorial-del:*` callbacks and obsolete
  `tutorial-title` / `tutorial-url` input steps answer with a "disabled" notice and write nothing.
  **`TenantTutorialsJson` is preserved, not dropped or cleared** — the column, its historical migration, and existing
  values stay intact so owner-configurable tutorials can be re-enabled later. The legacy owner manager methods are
  retained but dormant/unreachable. `Adminbot.Host.csproj` copies `Assets\tutorials\**\*` to build and publish output as
  ordinary files (via `None Update`, not `Include`, to avoid duplicate SDK items); they are not embedded. Deployment
  refuses to release when the staged publish artifact is missing any of the three tutorial directories or when one
  contains no supported image (`assert_tutorial_assets` in `scripts/deploy-production.sh`, asserted by
  `scripts/deploy-production.tests.sh`).
- **Tenant card-to-card receipt ingestion — Photo OR safe image Document.** Production incident: a customer sent the
  receipt as a Telegram <b>document</b> ("send without compression") and the order sat in `awaiting_receipt` forever,
  because the handler only read `Message.Photo`. `Services/TenantReceiptMediaResolver.cs` is the single shared resolver
  (`TryResolve`, returning a file id, a `photo`/`document` kind, and the untrusted file name) and `HANDLECUSTOMERMESSAGEASYNC`
  routes both shapes through `CREATETENANTMANUALRECEIPTASYNC`. Accepted documents are `image/jpeg`/`image/png`/`image/webp`,
  or a `.jpg`/`.jpeg`/`.png`/`.webp` extension when Telegram omits the MIME type; PDF, ZIP, EXE, and a bare
  `application/octet-stream` with no safe extension are refused. A non-image document is answered with a JPG/PNG/WebP
  prompt **only** while a receipt upload is actually pending. A safe extension never rescues an explicitly non-image MIME
  type, and the customer file name is never used as a path. `TenantManualPaymentReceipt.PhotoFileId` keeps its name and
  stores the document file id too (no rename migration).
- **Durable exact-order receipt target (migration `20260912005131_AddTenantReceiptUploadTarget`).** Adds nullable
  `BotUserStates.PendingReceiptOrderDbId`, written by `PromptTenantReceiptUploadAsync` when the customer presses
  `TN:receipt:{orderDbId}` and consumed by `RESOLVETENANTRECEIPTTARGETORDERASYNC` when the image arrives. Scope is the
  table's existing composite `BotId` + `TelegramUserId` key, so the same Telegram user holds independent targets per
  storefront bot and no global user-only table is used. The target is honoured only if it is still that bot's, that
  customer's, `tenant_card`, unfulfilled, and in an eligible receipt state; otherwise the handler fails closed and clears
  the pointer. It is deliberately **not** cleared by `BotUserState.Clear()`, so navigation between the button press and
  the image cannot lose the binding. When no target exists at all (uploads started before this column) the legacy
  newest-eligible lookup still applies. Accessors: `UserStateStore.SetPendingReceiptTargetAsync` /
  `GetPendingReceiptTargetAsync` / `ClearPendingReceiptTargetAsync`.
- **Receipt + owner-notification durability (unchanged and load-bearing).** `PERSISTTENANTMANUALRECEIPTASYNC` still commits
  the receipt row and its `TenantManualReceiptNotification` outbox row in one transaction, and that commit happens
  **before** any panel work. `PROVISIONTENANTCARDPROVISIONALASYNC` runs only afterwards and is best-effort, so an
  unavailable XUI panel can never stop the store owner from receiving and reviewing the receipt. The customer reply is
  `رسید ثبت شد و برای تایید مدیر ارسال شد`. `TenantManualReceiptNotificationWorker` →
  `SalesAssistantService.NOTIFYMANUALRECEIPTASYNC` still downloads the file through the tenant bot and re-uploads a fresh
  stream through the assistant bot, because Telegram file ids are not portable across bots; the text fallback with the
  approval keyboard is preserved for a relay failure.
- **Missed tenant card-to-card receipt recovery — non-serving CLI, dry run by default.** Recovers customers whose
  receipt image was dropped by the pre-fix document bug (`awaiting_receipt`, `ManualReceiptId` null, no
  `TenantManualPaymentReceipt`, no `TenantManualReceiptNotification`) — for example production order 241, whose receipt
  arrived as `Message.Document`. The dropped Telegram image **cannot** be reconstructed (terminal inbox rows erase their
  private payload and activity logs only hold coarse markers such as `[Document]`), so recovery asks the customer to
  re-upload; it never fabricates a receipt, never approves a payment, never sets `receipt_submitted`, and never creates a
  provisional account. Command: `Adminbot --recover-missed-tenant-card-receipts [--until <UTC ISO-8601>] [--since <UTC>]
  [--older-than-minutes N] [--tenant-bot-id <id>] [--limit N] [--users-db <path>] [--apply]`. It is handled in
  `Program.Main` **before** host construction, exactly like `--migration-check`, so it starts no HTTP listener, Telegram
  receiver, hosted worker, provider reconciliation, XUI worker, or Telegram logging worker, and it never calls Telegram or
  XUI itself. `Services/TenantCardReceiptRecovery.cs` holds the options/scan types, the service
  (`ScanAsync` is strictly read-only; `ApplyAsync` only inserts outbox rows), and the CLI. Candidate rule:
  `PaymentProvider = tenant_card` (case-insensitive) AND `PaymentStatus = awaiting_receipt` AND `IsFulfilled = false` AND
  `ManualReceiptId IS NULL` AND `CustomerTelegramUserId > 0` AND `TenantBotId` nonblank AND `CreatedAtUtc` inside the
  window AND **no** `TenantManualPaymentReceipt` for the order AND no existing recovery intent. Purchase and renewal card
  orders both qualify; only the provisional courtesy account stays purchase-only. **`--apply` requires an explicit
  `--until`**, because after the fix an ordinary customer who selected card payment but has not paid yet is also
  `awaiting_receipt` with no receipt, and the operator must declare the incident window (the commit timestamp is never
  used as a proxy for the deploy time). Duplicate options, missing values, non-UTC timestamps, non-positive counts, and
  `--since > --until` are refused with exit code 2. **An existing receipt always wins:** `ManualReceiptId` set or any
  receipt row means the order is never a candidate, and when the owner relay is `manual_review` / `delivery_uncertain` /
  `failed_permanent` / missing the receipt is reported as an operator diagnostic instead — that is a different incident
  from a customer re-upload, so it never produces a customer message. Dry run performs zero mutations and prints only
  safe ids (order id, order number, tenant bot id, customer Telegram id, statuses); never a file id, token, or card data.
  Apply re-reads each candidate inside a short transaction and relies on the existing unique
  `(TenantBotOrderId, Kind)` index as the final guard, so repeated, concurrent, or interrupted invocations cannot produce
  more than one reminder per order and a duplicate-key race is treated as already queued rather than as a failure.
  **Delivery reuses the existing outbox:** the new kind
  `TenantOrderNotificationKinds.TenantCardReceiptReuploadRecovery` (`tenant_card_receipt_reupload_recovery`) plus status
  `TenantOrderNotificationStatuses.Superseded` (`superseded`) need no migration because `Kind` and `Status` are already
  strings. `TenantOrderNotificationWorker` claims, leases, retries, and persists it like every other row, with one
  deliberate exemption: this is the only **pre-fulfillment** kind, so `DeliverAsync` skips the `IsFulfilled` gate for it.
  `TenantOrderNotificationDeliveryService.SendTenantCardReceiptReuploadRecoveryAsync` re-reads the order immediately
  before the send; if the customer already re-uploaded, the order was fulfilled, or the status moved on, it raises
  `TenantOrderNotificationSupersededException` and the row terminates as `superseded` **without any Telegram request** (not
  FailedPermanent, not DeliveryUncertain). An unusable storefront transport (missing, disabled, tokenless, or unregistered)
  raises `TenantOrderNotificationRequiresReviewException` and terminates as `manual_review` with
  `tenant_transport_unavailable`; cross-sending through the default owned bot or the Sales Assistant is never allowed. The
  reminder itself is sent only by `order.TenantBotId`, to `CustomerChatId` when positive else `CustomerTelegramUserId`,
  states that no receipt is on file and that re-uploading creates no new payment, and carries the same
  `TN:receipt:{orderDbId}` callback as the original order, so the durable bot-scoped upload target binds the new image to
  the exact order. After the customer re-uploads, the normal receipt flow takes over unchanged (receipt + owner outbox
  first, then the optional provisional courtesy account when the feature flag is on).
- **Tenant personal card-to-card (`tenant_card`) provisional delivery — WIRED, DEFAULT OFF.**
  Migration `20260911000006_AddTenantCardProvisionalDelivery` added `TenantBotOrders.ProvisionalDeliveryState`
  (default `none`), `ProvisionalCreatedAtUtc`, `ProvisionalDeliveredAtUtc`, `ProvisionalAccountEmail`,
  `ProvisionalAccountUuid`, `ProvisionalSubId`, `ProvisionalFinalizedAtUtc`, `ProvisionalRevokedAtUtc`,
  `ProvisionalErrorCode`, plus a `(ProvisionalDeliveryState, TenantBotId)` index. No backfill, no balance/receipt/
  fulfillment field touched. `AppConfig.TenantCardProvisionalDeliveryEnabled` defaults to `false` and
  `TenantCardProvisionalStates` defines the state machine
  (`none/provisioning/delivered/finalizing/finalized/revoking/revoked/manual_review`).
  The switch is read live from configuration on every relevant call, so an operator edit takes effect without a restart.
  **Enabled** behavior, purchase-only (`PaymentProvider == "tenant_card"` and `TenantBotOrderKinds.Purchase`):
  `Services/TenantCardProvisionalProvisioningService.cs` revalidates the ORIGINAL order selection through
  `ResolveTenantProvisionalPlacement` (so a tenant-hidden or disabled plan gets no courtesy account), durably claims
  `none -> provisioning`, then creates exactly one client at 1 GiB / 1 day through
  `CreateAccountWithExplicitLimitsAsync` with operation key **`tenant-card-provisional-create:{publicOrderId}`**
  (never `tenant-create:{orderId}`), `PlanKeyOverride = provisional-1gb-1d`, `PriceTomanOverride = 0`,
  `SaveUserStatus = false`. Quota is `ApiService.ConvertGBToBytes(1)`, never a decimal 1,000,000,000. Proven identity
  (email, uuid, subId) is persisted **before** the customer Telegram send, and `provisioning -> delivered` is recorded
  only after the customer actually receives the details, so a failed send can never cause a second panel create. A brief
  Persian message states that the account is temporary, 1 GB / 1 day, still awaiting owner approval, upgraded in place on
  approval, and disabled on rejection. **No money moves at this point**: no wallet debit, no ledger row, no profit, no
  `PaidAtUtc`, no `IsFulfilled`, no final-sale or Gozargah sync.
  **Durability:** repeated receipts, duplicate Telegram updates, resubmissions, and restarts all reuse the same creation
  operation key, so the existing Reserve → single POST → Applied/Ambiguous machinery can only recover the original client
  by GET read-back and can never POST twice. At approval,
  `TenantCardProvisionalProvisioningService.IsPanelProvenUntouchedAsync` decides whether the normal account path is safe:
  an absent key, `Reserved`, or `DefinitiveRejected` proves the panel holds nothing; `PostStarted`/`Ambiguous` escalates to
  `manual_review` instead of risking a duplicate account.
  Renewals (which would destructively downgrade an existing client) and every automatic gateway (AtlasPay, HooshPay,
  Tetraminator, UniquePay, NOWPayments) are excluded, including owned-bot wallet payments.
- **RESOLVED (was: provisional limits not representable).** The 1 GB / 1 day temporary limits are not representable
  through the tenant plan catalog; `CreateAccountWithExplicitLimitsAsync` plus `ResolveTenantProvisionalPlacement` (below)
  is the supported path. Historical detail of the original blocker: `XuiV3PurchaseService.ResolvePurchase`
  requires a configured, enabled `DurationKey` (`TryResolveDurationKey`, throwing `Duration '{key}' is not configured or
  is disabled`) and `selection.TrafficGb >= GetMinimumTrafficGb(service)`. The blocking rule is the MINIMUM TRAFFIC, not a
  missing duration key: `normal` requires at least 10 GB, so a 1 GB provisional selection is refused, while `normal` does
  accept custom `days-N` durations including `days-1` (see `customDurationDays`). Services without a custom-duration
  policy (for example `national`) cannot express a 1-day duration at all, so a provisional shim placed in the catalog
  would still need a synthetic plan. Either way the configured service
  minimum may exceed 1 GB. Because `TenantBotService.FULFILLPAIDTENANTORDERASYNC` calls `ResolveTenantPurchase` before
  `_purchaseService.CreateAccountAsync`, a synthetic 1 GB/1 day selection is rejected. The two viable designs are
  (a) add an explicit provisional plan/duration to the catalog, or (b) bypass catalog resolution and call
  `ApiServicev3.CreateUserAccountAsync` directly with `XuiV3CreateAccountOptions { TrafficGb = 1, DurationDays = 1 }`,
  which requires re-deriving the service→server/inbound mapping outside the catalog (a duplication the change must
  avoid or refactor deliberately). Durable exactly-once for provisional creation is already available: pass a unique
  `OperationKey` such as `tenant-card-provisional-create:{orderId}` plus the existing `XuiV3CreationOperationStore` to
  `CreateUserAccountAsync`, which yields Reserve → single POST → `Applied`/`DefinitiveRejected`/`Ambiguous` with GET-only
  recovery and never a blind replay. Same-client finalization uses
  `ApiServicev3.UpdateClientAsync(serverInfo, configuration, email, payload, ct)`, and rejection revocation should reuse
  the same durable-update pattern rather than a second create.
- `XuiV3PurchaseService` separates *placement* resolution from *commercial* resolution. `FindService(serviceKey)`
  (enabled-only catalog lookup) and `ResolveServiceInboundIds(service)` are the authoritative
  `ServiceKey -> enabled service -> server/inbound` mapping and are the only place that mapping exists.
  `ResolvePurchase`/`ResolveTenantPurchase` remain the commercial path and still enforce `GetMinimumTrafficGb` and an
  enabled `DurationKey`.
- `XuiV3PurchaseService.CreateAccountWithExplicitLimitsAsync(...)` provisions one client with caller-supplied
  `trafficGb`/`durationDays` while reusing the catalog placement above, and deliberately skips
  `ResolvePurchase`'s minimum-traffic and duration-key validation. It exists for account shapes that are policy rather
  than catalog plans (the provisional tenant card-to-card courtesy account). It goes through the same
  `XuiV3CreationOperationStore` Reserve -> single POST -> Applied/Ambiguous boundary, so a distinct `OperationKey`
  such as `tenant-card-provisional-create:{orderId}` is exactly-once and never replays an ambiguous create. The catalog
  path provably rejects a 1 GB / 1 day `normal` selection, so this entry point is the only supported way to create that
  shape; `Adminbot.Tests/ProvisionalProvisioningPlacementTests.cs` pins both facts.
- **3x-ui traffic-endpoint wire contract (proved against upstream MHSanaei/3x-ui v3.7.0 and v3.4.2 source).**
  `POST /panel/api/clients/updateTraffic/{email}` binds JSON `{ "upload": <int64>, "download": <int64> }` and performs a
  single `UPDATE client_traffics SET up = ?, down = ? WHERE email = ?`. The panel **ignores unknown field names and still
  answers HTTP 200**, so a body spelled `up`/`down` silently writes zeros. `ApiServicev3.UpdateClientTrafficAsync` sends
  the explicit `XuiV3TrafficUpdateRequest` (`[JsonProperty("upload")]`/`[JsonProperty("download")]`) for this reason —
  never rename that body to raw `up`/`down`. This endpoint changes **only** the shared row: it does not touch the enable
  flag, `client_global_traffics`, `node_client_traffics`, or the Xray runtime.
  `POST /panel/api/clients/resetTraffic/{email}` is the only authoritative reset: it resolves every attached inbound,
  **force-enables a disabled client**, zeroes the shared row, deletes master-pushed `client_global_traffics` rows, deletes
  `node_client_traffics` rows, bumps `last_traffic_reset_time`, and marks remote nodes dirty. It is value-idempotent, so
  replaying it after an ambiguous response converges on the same zeroed/enabled state. Read paths raise `up`/`down` to the
  maximum of the shared row and fresh global rows, so a counter write **cannot** clear pushed usage.
  `Adminbot.Tests/XuiV3TrafficContractTests.cs` observes our real wire body on a loopback HTTP request and encodes the
  upstream semantics in a fake panel; the semantic half is a model of cited upstream source, not the live Go code.
- **Tenant card-to-card provisional finalize/revoke saga state.** Migration
  `20260911023015_AddTenantCardProvisionalOperation` adds table `TenantCardProvisionalOperations` keyed by
  `OperationKey` in `tenant-card-{finalize|revoke}:{publicOrderId}` form, with indexes on `TenantBotOrderId` and
  `(Step, UpdatedAtUtc)`. `Domain/TenantCardProvisionalOperation.cs` owns the step vocabulary
  (`claimed/disabled/reset/re_disabled/zeroed/quota_written/proven/revoked/manual_review`) and
  `TenantCardProvisionalOperationStore` (`ClaimAsync`/`AdvanceAsync`/`MarkManualReviewAsync`/`FindAsync`) enforces
  **forward-only** progress in short users.db transactions: a replayed step returns `false`, a row never rewinds, and
  `manual_review` is terminal to ordinary callers; explicit reviewed recovery is the only audited exception below. An unknown stored
  step sorts above every mutable step, which is the fail-closed direction. The table is audit state and holds no tokens,
  balances, ledger rows, or raw payloads; it is created empty and backfills nothing.
  **WIRED:** production callers are `PROVISIONTENANTCARDPROVISIONALASYNC` (create, after
  `PERSISTTENANTMANUALRECEIPTASYNC`), `TRYTENANTCARDPROVISIONALFINALIZATIONASYNC` (called from inside
  `FULFILLPAIDTENANTORDERASYNC`), and `REVOKETENANTCARDPROVISIONALASYNC` (from
  `SalesAssistantService.cs` `REJECT:{receiptId}` → `TenantBotService.REJECTMANUALRECEIPTASYNC`).
  **Single finalization boundary:** `APPROVEMANUALRECEIPTASYNC`, `CONFIRMMANUALCARDORDERBYORDERIDASYNC`, and
  `CONFIRMTENANTORDERBYSUPERADMINASYNC` all funnel through `FULFILLPAIDTENANTORDERASYNC`, whose
  `TRYTENANTCARDPROVISIONALFINALIZATIONASYNC` probe decides once whether to upgrade the SAME client or run the normal
  `CreateAccountAsync`. A handled-but-unsuccessful probe returns before the settlement tail, so authorization differences
  between the three confirmation paths can never bypass same-client finalization. Order state advances to `finalized` on
  the tracked order so the existing save commits it atomically with `IsFulfilled` and the ledger row.
  **Revoke:** `Services/TenantCardProvisionalRevocationService.cs` uses operation key
  **`tenant-card-revoke:{publicOrderId}`**, verifies email + uuid + subId against the live panel, disables the exact client,
  and proves the disabled state by read-back before recording `revoked`; an ambiguous outcome becomes `manual_review`. A
  fulfilled order is never revoked, placement is deliberately not part of the revoke identity check, and duplicate reject
  callbacks only re-read and re-prove. Rejection settles no money in either direction and keeps the order unfulfilled.
  **Reminder exclusion:** both reminder scans skip provisional courtesy clients by plan key / comment
  (`IsProvisionalPlanKey` / `IsProvisionalClientComment`), since a 1 GB / 1 day courtesy allowance would otherwise produce
  a misleading paid-service reminder. Existing finalization preserves the panel comment (only quota/expiry/enable change),
  so a retained provisional PlanKey can continue excluding a finalized client; metadata promotion needs a separate fix.
  Residual limitation: the volume scan can only read the comment the `clients/list` response reports, so if a panel omits
  it there the exclusion is best-effort for that single scan.
  **Gozargah:** provisional creation never enqueues a site sync. `QueueGozargahSyncBestEffortAsync("tenant-create", ...)`
  lives in the settlement tail, which only runs after `Success`, so a courtesy account is never reported as a finalized
  paid tenant sale.
  Enabling the flag without a migration is safe; both create and finalize are registered in `Program`
  (`XuiV3CreationOperationStore` singleton; the three provisional services scoped, matching `TenantBotService`).
- **Finalization ordering is dictated by the reset's enable side effect.** The finalizer deliberately **never disables**
  the client: proved against MHSanaei/3x-ui v3.7.0, `ClientService.ResetTrafficByEmail` auto-enables only under
  `if !rec.Enable` and `InboundService.resetClientTrafficLocked` builds its runtime `AddUser` plan only under
  `if !traffic.Enable`, so presenting an **enabled** client to the reset suppresses both re-admission guards. The saga is
  therefore: prove identity and enabled state → official `resetTraffic` (the only call that clears shared, master-pushed
  global, and per-inbound node usage) → prove zero by read-back → side-effect-free absolute zero counter write →
  `UpdateClientAsync` on the SAME client with the exact ordered `TotalGB`, the frozen final expiry, and `Enable = true` →
  prove every field by read-back → only then cross the financial settlement boundary. Quota is written LAST so no
  intermediate state can pair the large purchased quota with a stale depletion baseline. The post-approval `TotalGB` is
  the **absolute** ordered quota, never `purchasedBytes + usedBytes`; a bounded number of post-quota counter re-clears
  handles a customer still using the account and then escalates to `manual_review`.
- **Provisional purchase manual review:** `TenantCardProvisionalManualReviewService` / `...AdminService` and
  `TenantBotService.ProvisionalReview.cs` add private enabled-owned global-admin list/exact-OrderId search and GET-only
  reprobe. Separate durable ten-minute actor/bot/chat-bound confirmations repeat proof under the central order gate;
  `TryAuthorizeReviewedRecoveryAsync` is the sole conditional exception to terminal manual review. Only pre-write
  corrected placement may reopen `claimed`; partial/uncertain work requires complete frozen-target GET proof or stays
  locked. Exact receipt/store/owner/customer/amount, Applied creation identity/panel, active service placement and absence
  of competing mutations/initial financial artifacts are mandatory. No new client, payment approval or settlement path.
  Issue #12: courtesy creation stores write-once `VerifiedPanelUuid` from authenticated identity-matched GET, not POST
  or links. Interrupted attempts remain GET-only, and `ClientJson` is immutable. Historical null UUIDs require a
  durable creation/delivery timeline, original ownership metadata and a matching fresh live UUID/identity/provenance.
  Migration `20261126145038_AddVerifiedPanelUuidToXuiCreation` is nullable and performs no historical backfill.
  Reviewed pre-dispatch markers prohibit ambiguous POST replay; proven settlement retries never reset paid usage.
  Existing tenant wallet receipt keys, tenant ledger uniqueness and fulfillment/outbox commit remain authoritative.
  Authorization fences stale receipt writers via UpdatedAtUtc; owner approve/reject, receipt ensure and transactional
  customer photo replacement refuse edits after the durable reviewed claim, preserving approved payment evidence.
  Migration `20261030113439_AddTenantCardProvisionalReviewedRecovery` adds nullable saga audit fields plus false pending
  marker and an empty permanent review table; no historical authorization, backfill or financial/panel effect.
  Verify-payment redirects manual cases rather than reporting InvalidAmount. No background recovery or lease rearming.
  Tests: `TenantCardProvisionalManualReviewTests.cs`; operator backup/deploy/rollback: `docs/tenant-card-provisional-manual-review.md`.
- `XuiV3AccountMetadataOptions.PlanKeyOverride` / `PlanNameOverride` let a non-catalog account record a meaningful plan
  label in the panel comment (the comment JSON is the durable signal reminder/sync logic can key on).
- UX-only Telegram latency budgets are injectable for tests through the immutable
  `Services/TelegramInteractionTimeouts.cs` (`CallbackAnswer` = 2 s, `MandatoryJoin` = 5 s), registered in
  `Program.RegisterApplicationServices` as a shared singleton and consumed via a trailing *optional* constructor
  parameter on `TelegramBotService`, `XuiV3BotFlowService`, `TenantBotService`, `SalesAssistantService`, and
  `XuiV3AdminFlowService`. Production always resolves the `Production` instance because the value is never read from
  configuration. Tests shrink the budget to milliseconds by passing their own instance (directly to the service, or via
  `IncidentProvider(..., interactionTimeouts: ...)`), so timeout regressions run in milliseconds instead of sleeping the
  real 2 s / 5 s. There is deliberately no mutable static timeout; a guard test asserts the production values stay
  exactly 2 s and 5 s.
- Customer-facing rial payment buttons carry a trailing ` | ریالی` marker. Covered surfaces: the owned-bot wallet-charge
  reply keyboard (`TelegramBotService` constants `HooshPayGatewayAction` / `TetraminatorGatewayAction` /
  `UniquePayGatewayAction` / `AtlasPayGatewayAction`), the tenant purchase and renewal pre-invoice keyboards
  (`SHOWCUSTOMERCONFIRMASYNC`, `BuildTenantRenewPaymentProviderKeyboard`), the tenant personal card-to-card rows
  (`PAYCARD:` / `RNCARD:`), and the named-rial invoice payment links (`WithUrl`). NOWPayments/crypto (`CryptoGatewayAction`,
  `PAYNP:` / `RNNP:`) is deliberately unmarked because it settles in cryptocurrency. The marker is display-only and never
  enters callback data.
- `TelegramBotService.IsGatewayAction` takes the current caption plus a `params` list of previously shipped captions.
  Telegram reply keyboards are one-time and already delivered, so every caption that gained the rial marker also passes
  its pre-marker wording (and older descriptive aliases) or a stale-button press would fall through. Ordering is
  irrelevant; comparison is ordinal because these are Persian display labels, not identifiers.
- `TenantBotService.BuildTenantAtlasPayPaymentKeyboard` is `internal static` so tests can render it directly. Its two
  captions were shipped as literal `??` placeholders by an older revision (commit `93b0fce`) and were restored from the
  identical owned-bot sibling labels (`💳 پرداخت با اطلس‌پی`, `🔄 بررسی وضعیت پرداخت`) in commit-local history; the
  callback payload `apchk_{paymentId}` never changed. Other `???` runs in `TelegramBotService` (~line 6797) and
  `TenantBotService` (~lines 6663, 6966) are pre-existing corrupted prose (a NOWPayments rate-unavailable message) that
  has no in-repo authoritative counterpart and still needs the owner's original text; do not guess-replace it.

## Telegram Premium UI Infrastructure (Phase 1)

- Phase 1 is infrastructure only. It ships `Assets/telegram-ui/emoji-map.json`, the strict catalog, the button/text
  builders, the mode resolver, the runtime capability circuit, the tenant capability probe and the fallback executor.
  Existing customer menus, keyboards and messages are deliberately NOT migrated; there is no mass emoji replacement.
  The only new user-visible surface is the storefront owner's `✨ ظاهر پریمیوم` setting plus the one inert capability
  preview. See `docs/telegram-premium-ui.md` for the asset format, enable procedures and Phase 2 guidance.
- `Assets/telegram-ui/emoji-map.json` is the single source-controlled catalog of logical emoji keys, ordinary Unicode
  fallbacks and curated `customEmojiId` values. It now carries **human-reviewed curated identifiers for all 20 entries**
  (added deliberately after Phase 1, which originally shipped zero): the regression test
  `TelegramPremiumUiCatalogTests.Production_asset_contains_only_reviewed_curated_custom_emoji_ids` pins every reviewed
  identifier and fails if an entry is replaced, regenerated, or fabricated. `TelegramUiEmojiCatalogLoader` validates
  version 1, every required
  `TelegramUiEmojiKeys` constant, trimmed lower_snake_case unique keys, non-empty printable fallbacks, canonical
  positive decimal identifiers (via `BigInteger`, so `0`, `-1`, `+1`, `00123`, whitespace and non-digits all fail), and
  duplicate JSON members inside `items`. A malformed asset fails startup instead of degrading at runtime. The file is
  copied to build and publish output and resolved from `AppContext.BaseDirectory`, so it does not depend on the
  process working directory. `Adminbot.Host.csproj` copies `Assets\telegram-ui\**\*` the same way as the tutorial images.
- `Domain/TelegramUi/` holds the infrastructure. `TelegramUiButtonFactory` renders `"{fallback} {label}"` with no
  `IconCustomEmojiId` and no `Style` in classic mode, and the bare label with the curated identifier plus the semantic
  tone in premium mode; a missing identifier degrades to the fallback prefix while still applying the tone.
  `TelegramUiTextBuilder` appends the fallback as the visible placeholder and emits an explicit
  `MessageEntityType.CustomEmoji` entity only when premium mode is active **and** the catalog holds an identifier.
  Offsets are UTF-16 code units taken from `StringBuilder.Length`, never code points, runes, graphemes or UTF-8 byte
  length, which is what keeps entities correct after surrogate pairs and variation selectors.
- Button colour is an ordinary Bot API field and does NOT require Telegram Premium; grouping colour with custom emoji
  under one premium visual mode is a product decision. `TelegramPremiumUiFailureClassification` keeps definitive and
  ambiguous send failures disjoint: only a Telegram **400** is definitive (the request was not accepted), so only that
  permits one plain classic retry. Timeouts, `TelegramForegroundDeliveryTimeoutException`, connection resets, transport
  failures, 403, 429 and 5xx are ambiguous and never trigger a second send, because the first request may already have
  been delivered. The existing `ForegroundBoundedTelegramBotClient` policy bounds the probe; no second timeout layer
  was added.
- Premium mode is never inferred from a username, brand, owner id, callback payload or message content.
  `ITelegramUiModeResolver` answers `requested` (global `ownedBotPremiumUiEnabled` for owned bots, the persisted
  `BotInstanceConfig.TenantPremiumUiEnabled` for the exact storefront, and always false for the sales assistant) and
  `active` (requested AND the runtime circuit has not recorded a definitive rejection). Unknown BotIds never inherit the
  default bot's preference. `AppConfig.OwnedBotPremiumUiEnabled` is optional, defaults to false, is startup-bound
  (changing production configuration may require a restart), and is never written back at runtime.
- `BotInstances.TenantPremiumUiEnabled` is a non-null integer defaulting to 0, added by migration
  `20260913065454_AddTenantPremiumUiEnabled` (additive only: one column with a constant default, so every existing
  storefront stays opted out and no balance, receipt, fulfillment or wallet value can change). The flag survives every
  `BotInstance` -> `BotInstanceConfig` conversion and registry hydration. Configuration-owned bot synchronization
  deliberately does not write it, because only a storefront owns this preference, and it is independent per store even
  under one owner.
- Storefront enable is fail-closed and ordered: addressed store + persisted owner reload, owner
  `CallbackQuery.From.IsPremium`, catalog `premium_probe` identifier, a real capability probe over the storefront's OWN
  bot token, then a fresh storefront read plus panel-revision re-validation, then persist and refresh the registry. The
  probe runs between two independent `users.db` reads, so no SQLite transaction is held while Telegram is contacted,
  and a changed revision is reported as a stale panel instead of overwriting newer state. Redelivered enable callbacks
  are refused by the same revision guard, so a double tap cannot produce a second probe. Disable requires no Telegram
  Premium status, no probe and no configured identifier, so a storefront always returns to the classic appearance; an
  owner who is not Premium is answered without any Telegram call, and the preview callback (`PUI:preview`) is answered
  by the dispatcher before any business handler so pressing it can never mutate state.
- `TelegramPremiumUiCapabilityProbe` sends one inert preview (`✨ پیش‌نمایش ظاهر پریمیوم` with a `ظاهر پریمیوم` button
  carrying the curated identifier and `Style = Primary`). Both the decorated and baseline previews use the same text,
  chat, callback payload and style so the ONLY capability under test is `IconCustomEmojiId`; colour alone proves nothing.
  Baseline success ⇒ `Rejected`, baseline failure ⇒ `BaselineRejected`, and no path retries blindly. Probe logging is
  restricted to the internal BotId, outcome, exception type name and Telegram error code.
- `TelegramPremiumUiFallbackExecutor` is the reusable premium-with-fallback shape Phase 2 callers should adopt: classic
  mode never invokes the premium factory; a definitive 400 records the rejection, may durably clear a storefront's
  preference, and sends the classic form exactly once; an ambiguous outcome returns without sending anything else.
  `TelegramPremiumUiRuntimeState` is process-local, records only definitive answers, and exposes
  `MarkTenantCapabilityRejectedAsync` for the durable storefront auto-disable. That auto-disable is idempotent, is scoped
  to the exact storefront, and is deliberately not wired into every customer send yet; ambiguous failures never disable
  anything. Owned-bot rejections are runtime-only so a restart retries after the owner fixes Premium or the catalog, and
  no failure ever edits `configuration.json`.

## Per-bot Telegram Cloud / Local routing

- `Services/TelegramEndpoints/` owns validated startup options, exact-identity users.db state/history/alert stores,
  durable coordinator/health worker, runtime admission gate, routed SDK facade, private Super Admin panel and direct
  logger-channel notification worker. Existing bots default Cloud; no install/deployment migration changes their endpoint.
- New tenant token registration atomically adds a missing exact endpoint row with desired Local and idle
  `tenant_startup` preference in `TenantBotService`; existing Cloud/Local rows and token rotations are preserved.
  `MultiBotHostedService` arms intent before lifecycle locking, never starts an initial optimistic Cloud receiver,
  and bypasses preparation for worker-owned strict activation. Safe preflight failure permits Cloud immediately;
  post-logout Local startup failure retains cleanup proof and retries Local while the shared root is healthy;
  automatic fallback requires repeated shared-root failures spanning at least 15 seconds before safe Local logout/Cloud wait.
  Owner enable keeps safely queued startup enabled; completion races require a serialized real-receiver readiness check.
  Management-disabled first startup consumes its preference, preventing an unexpected Local migration on a later restart.
- Migration `20261009120000_AddTelegramEndpointRouting` adds four endpoint-only users.db tables (state, append-only
  history, alert outbox, permanent compact alert receipts), no financial/schema cutover. Key is internal BotId + numeric
  BotFather id; CAS `Revision` differs from operator `ControlRevision`; token/identity replacement cannot reuse old routing.
- `Program` hydrates current identities after registry loading and before any hosted sender/receiver. `BotClientProvider`
  preserves the shared HTTP pool and caches endpoint SDK epochs; reusable worker facades resolve at operation admission,
  pinned receiver epochs fail stale getUpdates with cancellation. Exact identity is mandatory for privileged control clients.
- `TelegramUpdateScheduler` acquires an endpoint lease before durable claim; paused FIFO heads stay queued while other
  bots run. `MultiBotHostedService` exposes its existing per-bot lifecycle semaphore for stop/join/strict destination readiness.
  Admitted handlers drain their original epoch; started sends are never rerouted/replayed. Existing budgets/concurrency stay fixed.
- Cloud→Local commits intent/logout marker, tokenless Local preflight, source drain, Cloud logout once, exact Local identity
  and zero-offset/non-dropping receiving readiness. Ambiguous/interrupted logout is manual intervention, never blindly repeated.
  Local→Cloud requires proven Local cleanup and persisted Cloud eligibility; conservative fresh ten-minute Local-logout wait.
  Unreachable Local cannot produce false Cloud success. Default automatic failback is off; desired and effective stay separate.
- Ordinary health keeps its 3-second budget; authorized destination identity initialization uses optional
  `destinationReadinessTimeoutSeconds` (default/minimum 15, maximum 60), within the outer migration budget.
  A healthy root plus one bot's timeout only degrades that bot; shared-root success/restart resets automatic-outage grace.
  Local structured identity diagnostics retain only API status/closed reason/bounded RetryAfter; the exact per-attempt
  detail family is Telegram-channel-suppressed, not actionable migration/terminal alerts. `tenant_startup` is a valid
  closed telemetry trigger, not a schema rejection. Success clears the current stale error without deleting history.
  SwitchingToLocal retry notices explicitly describe Local rechecks, not a Cloud fallback that was never requested.
- Strict receiver staging is lifecycle-owned: inventory/status reads of the same/older committed pending revision
  must not reset `Starting` or restore the saved source endpoint; genuinely newer restrictive receipts still fence it.
  Manual/bulk Cloud confirmations and CloudWait logger alerts explicitly describe the minimum ten-minute post-cleanup
  response pause and automatic scheduled activation, not immediate Cloud availability. Cleanup/cooldown/non-replay rules
  are unchanged; real-SDK regression coverage includes both migration directions and same-Local outage recovery.
- Official Local GetFile gives server filesystem paths, not Cloud /file HTTP downloads. `localFileServerRoot` and existing
  searchable/listable nonsymlink `localFileHostRoot` mapping are required before migration. Linux uses effective ACL/privilege
  `faccessat` plus bounded listing, never customer contents/probe writes. Root syntax validation occurs at named Local-use
  boundaries (admission, both prelogout checks, resolution), not fatal Cloud startup; origins/resource bounds stay fatal.
  `TGFile` provenance/epoch + capped bindings protect read-only transfers; never touch the shared downloader container.
- **🌐 مدیریت Telegram API** / `/telegram_api`: global live Super Admin allowlist only, private enabled owned host,
  actor/chat/message/host/BotFather-bound ten-minute single-use controls, confirmation + control revision. Read-only
  `tep:list:<page>` inventory refresh/page/return links survive expiry, prior navigation and restart; every tap rechecks
  live private-owned admin authorization and renders current metadata only, never health probes or migration replay.
  Previously delivered nonce-based inventory buttons need one panel reopen after upgrading. Another healthy
  owned bot provides recovery control; tenant owners/customers/assistant hosts have no authority.
- Endpoint main views lead with exact `☁️ CLOUD` / `🏠 LOCAL` from nullable `[NotMapped]` actual admission; fenced/unknown
  routes stay explicit. Pending source/destination is separated from live connection. `🔍 جزئیات فنی` paginates complete
  generation/gate/UTC/state/history/config source+startup/live roots/error code/phase/action without probes or mutations.
  Startup/live mapping differences require deliberate restart, never hot remap. Success requires exact-current-operation
  destination activation receipts/timestamps; newer durable admission refusal cannot masquerade as prior success.
  Initial inventory text includes full-inventory active Cloud/Local totals, separate paused/disabled and unknown counts,
  refreshed on every page/control refresh via the same `TelegramEndpointPresentation.AdmittedEndpoint` badge classifier.
- Existing receiver-start messages and tenant durable HTML lifecycle events include the captured receiving epoch's
  `☁️ CLOUD` / `🏠 LOCAL` on every startup/restart; desired failback never overrides actual origin. Staged starts remain
  explicitly not final activation. No added API/DB operation, notification path or delivery/financial/FIFO policy change.
- `TelegramEndpointDiagnosticCatalog` owns finite Persian guidance and stage-qualified failures (mapping, root health,
  identity, stop/drain, logout, receiving readiness). Admission missing mapping persists without intent/logout; failure
  history retains its closed category even after health clears current error. No schema, FIFO, financial or failover cutover.
  Read-only 2026-10-09 Gozargah evidence: active Publish/Data configuration lacks routing section/roots, Cloud generation 1,
  no migration history/logout; expected `/data` → `/opt/telegram-media-downloader-bot/data` host is accessible and tokenless
  Local root responds. Production config/identity authentication/session remain operator-owned; details in endpoint docs.
- Bulk Cloud/Local controls freeze all pages/identities/control revisions, require the same private single-use confirmation,
  and call `TelegramEndpointCoordinator.Bulk` for sequential individual intent admission (no network/drain inside callbacks).
  One nonwaiting batch lock plus existing per-bot CAS/guards; exact committed operation receipts, truthful partial/cancelled outcomes.
  Active effective destinations (including CloudRecovered/LocalDegraded) skip as `unchanged` under the bot lock, even if
  desired intent differs; preserve preference/operation/revisions/receiver epoch without a write, fence, logout or restart.
  Only opposite-route bots get new bulk intents; individual confirmations retain preference-only updates without reconnecting.
  Same-identity disabled/token-unconfigured entries are explicit `skipped_disabled`/`skipped_unconfigured` omissions,
  not failures: no individual admission, operation, logout, gate publication or receiver restart; local Debug only.
  Bulk reports separate these omissions from already-on-target and real failures. Changed identity, aliases, pending,
  uncertain cleanup and genuine migration failures retain their refusals/warnings; disabled aliases still fence active peers.
  Local explicitly retains one eligible owned Cloud control, preferring host then ordinal id; never bypasses last-control safety.
  Read-only per-actor paginated reports last one hour (max 512; latest three linked), reopenable from another healthy owned host;
  report refresh/page/reopen links use reusable `tep:report:<opaque-id>:<page>` independent of consumed/ten-minute controls.
  Each tap rechecks live private-owned global-admin access and report actor/absolute expiry; no probes or intent replay.
  Missing/expired/restarted reports show a clear notice and inventory return, never fabricate aggregate recovery.
  Report-only Telegram 400 message-not-modified is benign; unrelated edit failures remain visible without retry.
  Mutation controls still expire after ten minutes. Aggregate reports vanish on restart/expiry, individual operation/history remain durable.
  No schema/configuration/FIFO/financial/protocol change; disabled/missing/tenant/assistant entries remain visible, no uncertain replay.
- Endpoint incidents: one permanent incident receipt/outbox row, sent directly to live root `loggerChannel` (current default
  logger fallback) using an existing enabled owned nonassistant Cloud/CloudRecovered bot; verify getMe/channel/post permission.
  Counted normal lease spans checks/marker/send; Local/migrating/unhydrated/fenced tokens never probe Cloud. No notifier ids/private sends.
  Missing logger/eligible sender stays Pending with budget refund/capped delay; frozen negative destination survives 429; uncertainty never replayed.
  Migration `20261009130000_RouteEndpointIncidentsToLoggerChannel` consolidates only endpoint alert/receipt tables;
  prior ACK/pruned/started receipts prohibit replay, private recipient ids removed. Down deliberately refuses unsafe reconstruction.
- JSONL v1 adds nullable endpoint type/generation/state and four closed endpoint event families. Report series separate
  bot/endpoint/method/HTTP-SDK-foreground boundary and retain bounded newest-100 endpoint history; private actor audit stays in DB.
  Migration events also retain controlled `stage`/`operation` and uppercase `failureClassification`; intermediate transitions
  are `in_progress`, not success. Closed historical failure categories replace state-name Outcome only on failure receipts.
- `docs/telegram-api-endpoints.md` covers official restrictions, file/logger prerequisites, safe disable, staged dedicated-bot
  rollout and rollback. Older Cloud-only binaries are unsafe until every Local/uncertain identity is safely resolved to Cloud.

- Dynamic registry/token probes hydrate exact saved routes before admission; A→B→A cannot forget Local/uncertain epochs.
  Fresh internal aliases with unsafe same-BotFather history fail closed; current token-bearing duplicates cannot migrate, even disabled.
  Owner token registration/panel reads share pooled read-only routed probes, bounded historical-alias authority and
  endpoint/token-generation cache validation. New identity admission never bypasses saved cleanup/cooldown via raw Cloud getMe.
  Numeric-identity fences/drains include aliases, leased retired identities and unregistered probes; A→B→A cannot forget outstanding sends.
  Cloud→Local/manual or opt-in failback must retain another enabled non-assistant owned Cloud control identity; recheck before logout.
- Durable settlement/order/receipt/weekly senders defer proven pre-HTTP endpoint fences, refund provisional claim attempts
  and preserve budgets during Cloud waits. Identity replacement stays manual review; ambiguous payment/receipt dispatch
  outcomes are DeliveryUncertain without replay or speculative receipt fallback after a possibly delivered photo.
