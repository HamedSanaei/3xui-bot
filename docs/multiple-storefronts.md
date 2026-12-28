# Multiple storefronts with shared owner accounts

## Funding fallback, owner restrictions and automatic debt repayment

All messages and callbacks are gated by the fresh shared owner profile. A blocked owner takes priority and produces
`ربات به علت تخلف مسدود است. به پشتیبانی پیام دهید.` without a support id/link. Receivers stay alive to answer;
manual store Enabled remains unchanged and therefore still applies after the owner is unblocked.

For an unblocked owner, funding eligibility remains **positive bot-wallet balance OR a readable usable Gozargah
wallet at least `tenantMinimumSiteWalletToman`** (default **200,000 toman**, inclusive). Both wallets do not need
to be positive. When neither condition holds, the storefront stays accessible instead of refusing customers.
New external payments use exactly the currently enabled global gateways offered by owned bots, even when the
tenant's saved provider switches are off; normal provider amount limits still apply. No gateway is hard-coded.
New personal-storefront-card payments and courtesy-account creation are unavailable until funding recovers.
Saved settings and manual Enabled are never overwritten; recovery automatically restores ordinary preferences.
Existing approved customer-wallet purchases, issued invoices and actual submitted receipts retain their original
settlement/recovery rules. Owner blocking and missing-owner restrictions are not bypassed.

Central-gateway purchase/renewal settlement credits the order's immutable `ProfitToman` exactly once to the owner's
shared bot wallet, including a negative balance. This reduces debt without introducing a new balance mutation or
repayment mechanism. Existing customer-wallet top-up approval and central mirror rules remain unchanged.

On customer interaction, negative local balance triggers repayment of min(local debt, usable website funds), including
partial repayment. The immutable owner-wide transfer is reserved before website I/O. Website admission rechecks funds
and local debt; no SQLite transaction spans the network. Successful website receipts authorize a separate idempotent
local credit, not a purchase or profit. The ledger reason is `owner_debt_settlement`.

One pending transfer per owner prevents sibling stores from starting another. Missing/sending website receipts never
authorize credit or an automatic retry. Review such transfers against website evidence; never mark applied based on
current balances alone. Confirmed receipts resume local credit through the existing periodic wallet recovery worker,
including after restart. A deposit arriving during remote I/O may make the resulting local wallet positive; confirmed
transferred funds are still credited exactly once. This is not a distributed transaction with the website.

Before deployment, stop the single polling process, take a coordinated backup of credentials.db and users.db using
the procedure below, and apply migrations before receivers start. `20260907120000_TenantDebtTransfers` creates empty
storage and does not replay historical debt. Its downgrade refuses to erase any transfer history. Monitor pending
transfers, credit recovery warnings, and website contention. No automatic deployment is part of this change.

`TenantMaxStoresPerOwner` is positive and defaults to 5. Every allocated row counts, even when disabled or reset.
Lowering the limit never disables an existing store. Reuse a disabled store instead of deleting its history.
The owner menu lists stores; every panel/prompt identifies its selected store. Gateway enable flags, support,
mandatory channels, welcome, markup, card details and tutorials are local to that store. Online API keys and
global gateway switches remain central. All stores share the owner's credentials.db wallet and Gozargah account.

## Automatic weekly owner reports

Each configured storefront receives its own Saturday-through-Friday report through Sales Assistant at
**Saturday 00:00 Tehran**, the midnight ending Friday. Owners must have started the configured assistant and
must not block it. One owner with several stores receives several separately labelled reports; configured
disabled stores remain eligible. Reset/unconfigured stores and stores created at/after the reporting boundary
are skipped. Startup catches up only the latest completed week, without historical backfill.

The existing three-panel chart compares daily distinct customers, message/callback interactions and successful
gross sales in toman against the preceding week. The caption includes totals and percentage changes; its user
total is the **sum of daily distinct users**, not a weekly distinct-user count. Configured super-admins are excluded.
Sales count only fulfilled orders matching both the storefront and its current owner, not pending orders or net
profit. Missing/malformed interaction logs are disclosed for either comparison week; sales still come from orders.
The global weekly-report flag and 00:01 schedule do not control these owner reports.

Delivery is recorded in users.db. Concurrent scans/restarts cannot blindly repeat a report whose send has started.
A definite rate-limit rejection or unavailable assistant route can retry; ambiguous timeout/network/server results
require review instead of automatic resend. Reports never use the storefront token to contact the owner and never
change wallets, orders, profit or ledger balances.

Before chart generation and the durable photo barrier, the current routed Sales Assistant checks the exact
owner's private chat with read-only `getChat`, bounded to five seconds and at most once per owner in a cycle. Missing chat, blocked-user and
deactivated-user rejections are expected recipient waits: existing `Failed` rows carry a closed diagnostic and
six-hour retry delay via `UpdatedAtUtc`, with no photo claim/attempt or repeated Telegram logger warning. An owner
must start/unblock the assistant; the next due probe may then deliver the latest completed week once. There is no
fallback to a storefront/owned token. Absence of `BotUserStates` is deliberately not treated as missing consent,
because the assistant does not need to create purchase/conversation state even for reachable owners.

Known recipient rejection after a positive probe is also definite no-delivery and receives the same delay.
Caption/photo bugs and unknown failures retain sanitized Warning diagnostics including the stage; raw API text,
tokens and report content are never logged. A network/408/5xx **photo** outcome is still uncertain and never
automatically resent; a failed read-only probe has not crossed that boundary. Historical generic `telegram_400`
Rejected rows and existing Sent/SendStarted/DeliveryUncertain rows are not repaired, backfilled or reopened.
No migration or financial change is required. See [Telegram's bot conversation rules](https://core.telegram.org/bots#how-are-bots-different-from-users).

## Public-channel posts

In an owned bot, configured super-admins open **🗽 Admin → 📣 پست عمومی کانال‌ها**, send text or 1–10 photos
with one common caption, then press **👁 پیش‌نمایش**. Preview is private and sends nothing to any channel.
Review each destination's bot/channel footer before **✅ ارسال به همه کانال‌ها**. Editing content or changing
the preview invalidates the older confirmation. Including the footer, the composer conservatively permits 4096
UTF-16 code units for text or 1024 for a photo caption; overlong content is blocked rather than truncated.

Only enabled Owned/Tenant bots' associated **public channels** qualify. Each channel must have a username and
grant its own associated bot administrator post permission. Private channels, groups, unavailable transports
and denied destinations are reported as skipped. Aliases within one bot publish once; a channel associated
with different bots receives one post per association, with that bot's own clickable footer. This is separate
from **📢 پیام عمومی**, which remains the existing private-customer broadcast.

In the owned-bot owner menu, select the exact storefront and use **🚫 غیرفعال‌سازی پست عمومی کانال** or
**✅ فعال‌سازی پست عمومی کانال**. Participation defaults enabled for existing/new stores but is independent
per store, even for one shared owner. Disabling the store also excludes it. Turning customer forced-join off
does not opt the store out: the saved channel association still identifies the publication destination.
An explicit opt-out survives reset, token cleanup/rotation and restart; only a fresh enable action reverses it.
Changing this preference does not probe the token/channel, restart receivers or change balances.

Confirmation queues one immutable job; duplicate confirmation/status failures never publish it again.
Navigation/cancel abandons only unpublished composition, not an already queued job. The worker rechecks each
destination and owner consent immediately before sending and before a rate-limit retry. Inspect the private
progress report for skipped, failed and uncertain results: only an explicit 429 with RetryAfter is retried;
an uncertain result may already be visible in the channel and must not be blindly resent. Unpublished drafts
expire after ten minutes of inactivity/preview readiness; completed progress is retained for ten minutes.
Drafts/jobs are process-local and restart never automatically replays publication.

## Financial recovery

An order retains its owner, originating tenant and customer separately. Online gateway profit goes to the owner
wallet. Card base cost uses local funds first, then an eligible website wallet, then the existing local overdraft
policy. `TenantWalletRoute` persists the source before the first effect so a retry cannot switch wallets merely
because balances changed. Local wallet receipts and ledger keys remain order-specific.
Historical unfinished card orders with saved panel-success evidence receive route `review` during migration.
A matching committed local debit receipt can resolve that route to `bot` without charging again. Otherwise the
exact order requires operator reconciliation; no new source is guessed from current balances.

`SiteWalletDebitOperation` records a business key before the single `deduct_wallet` call. `applied` contains the
confirmed before/after receipt. `sending` means the result is unresolved after a timeout, malformed response,
failed local receipt commit or process loss. It does **not** prove that the website failed to debit.

- Inspect unresolved rows by id, owner, amount and creation time; never dump bot tokens or message payloads.
- Compare the exact event against website transaction records. Do not infer absence from today's balance,
  repeat POST, refund automatically, debit another wallet, or delete the marker to make retries run.
- When the website authoritatively proves the debit, preserve that evidence in the operator audit, then record
  the verified before/after balances and `applied` status for that exact row. Retry the linked order's existing
  settlement/recovery path, not XUI creation. There is no automatic operator-resolution UI in this change.
- If the result cannot be proved, keep the operation for review. Other stores and Telegram menus remain available.
  Historical ambiguous operations must also be reconciled before enabling new financial traffic.

The application coordinates website balance checks and debits by owner in one process. It does not control
website-side writers or provide a distributed transaction with the website or between the two SQLite databases.

### Store owner: official gateway recovery by OrderId

1. Open **🛒 فعالسازی ربات فروشگاهی** in an owned bot and select the exact storefront.
2. Copy the public `OrderId` from that storefront's **سفارش‌ها** list. Do not use the integer database id,
   AtlasPay `AP:<id>`/merchant reference, UniquePay hash, bank tracking code, or another storefront's OrderId.
3. Press **✅ تایید دستی پرداخت درگاه**, beside the existing card-to-card confirmation, and send that OrderId.
   Surrounding whitespace is trimmed; blank input or more than 140 characters keeps the prompt open.
   **بازگشت به پنل**, opening the store list, or switching stores cancels the pending input.

AtlasPay, UniquePay, HooshPay, Tetraminator and NOWPayments use their official provider inquiry, not an owner's
assertion or a cached local paid flag. The exact store, current owner, customer, reciprocal payment/order links,
original amount and provider invoice identity must match; fee or crypto-quote checks remain provider-specific.
Other owners and sibling stores cannot inspect or settle this order. Card and customer-wallet orders retain
their dedicated confirmation/recovery routes; this button does not create a card receipt or credit a wallet top-up.

Full official payment resumes the existing purchase/renewal settlement with frozen sale/base/profit amounts and
the same durable XUI operations, wallet receipts and ledger keys. A completed replay never creates, renews or
credits profit again. Recovery of already-issued invoices remains available when new sales or gateway admission
is closed. A definitively rejected purchase may use the existing explicit durable owner retry generation;
reserved, started, ambiguous or applied operations never authorize a blind replacement POST.

Unpaid, short-paid, mismatched, unavailable-provider and uncertain cases are **not approved**. An unresolved
financial/XUI claim remains for the global super-admin's reviewed recovery. AtlasPay/UniquePay provisional
financial approval stays global-super-admin-only; this owner button never grants it. The returned outcome clears
only the active owned-bot/user input and refreshes the same storefront panel; notification failure cannot undo settlement.

## Deployment checks for the approved release

1. Run full tests, Release build and both `dotnet ef migrations has-pending-model-changes --context ...` checks.
   Publish to a new release directory with
   `dotnet publish src/Adminbot.Host/Adminbot.Host.csproj -c Release -f net10.0 -r linux-x64 --self-contained false`.
2. Run the published migration preflight on fresh databases and backup copies of the current databases:
   `Adminbot --migration-check --users-source <copy-users.db> --credentials-source <copy-credentials.db>`.
   This mode starts no Telegram receiver or web server. Follow the immutable-release procedure in `deployment.md`.
3. Stop the polling service and all webhook/background writers before the final coordinated backup. Capture
   **both** users.db and credentials.db from this stopped state using SQLite online backup, and retain the current
   release/configuration. Do not copy only the main files while WAL writers are active. Keep the Telegram log outbox
   database with the backup set as described in `backup-recovery.md`.
4. Keep exactly one polling process. Run migrations before receivers start (normal startup already migrates both
   contexts before host workers). Existing tenant ids and balances stay intact; legacy owner conversations reopen
   the list because old input lacks a store target. A duplicate historical Telegram identity fails migration/startup
   for review rather than choosing a winning owner silently.
5. Verify each existing store, then allocate another store and configure its own token/channels/payment switches.
   Check shared owner balance display, store-specific orders, receiver status, queue pressure, SQLite retries and
   unresolved website debit markers. No deployment is performed by the implementation task.

Do not downgrade while new storefronts or wallet operations exist. The migration's Down guard refuses to erase
those identities or receipts. Resolve financial uncertainty and prepare a deliberate compatible recovery release;
never restore only one database or replay historical financial effects to force a rollback.

## Verification coverage

Funding-mode regression coverage uses the existing `Adminbot.Tests` project: `TenantAccessThresholdTests`,
`MultiStoreTests`, `TenantCustomerWalletTopUpTests` and funding-alert tests cover threshold boundaries, live global
gateway selection, stale-card rejection, preference restoration and first-provider-POST admission.
A temporary executable also exercised real storefront handlers and SQLite settlement: accessible `/start`,
purchase/renewal/top-up choices, partial/full debt repayment through profit, duplicate-credit prevention and owner
blocking. Telegram delivery was recorded locally; no live gateway, panel or production database was contacted.
Temporary verification tooling and auxiliary test assemblies are excluded from production Linux publish.

Tenant purchase and renewal audit messages display a fixed readable label from `PaymentProvider`, separately
from owner settlement funding. Unknown provider values are never echoed. Storefronts expose `🌟اکانت تست`
through the shared owned v3 trial handler: non-colleagues, verified sender-owned Iranian mobile, national 100 MiB
or normal 1 GiB, three days, thirty days per trial type and bot/user. `TelegramPhoneVerification` is shared;
rejection support and menus belong to the receiving store. Trials retain recipient, store and owner metadata
through the existing durable XUI creation boundary, with no financial order, owner debit or profit.

`MultiStoreTests.cs` uses real temporary SQLite databases and the production handler/service graph. It covers
concurrent cap enforcement, add redelivery, lower limits, upgrade identity/balance preservation, input restart,
stale/wrong-owner callbacks, UTF-8 callback limits, customer state/broadcast scope, token identity uniqueness,
store reset and receiver independence. A loopback fake website exercises two orders with one owner, duplicate
settlement, insufficient funds and an applied-but-ambiguous response. Barrier tests prove independent database
writes and other owners progress while a website debit waits. Existing XUI recovery and scheduler tests remain active.
