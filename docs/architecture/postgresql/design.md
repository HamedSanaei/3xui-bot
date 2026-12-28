# PostgreSQL physical design and review gates

[Relationship diagrams](README.md) · [Rollback-only SQL model](schema.sql) · [ADR 013](../../decisions/ADR-013-postgresql-single-schema.md)

## What the model describes

This is a proposed **parity** layout for the first PostgreSQL release. It is not a migration,
an importer or permission to switch engines. In the [SQLite baseline](https://github.com/HamedSanaei/3xui-bot/tree/2797ca86164d0ad5a61a10bfe6fc1f5c32a9f062),
[UserDbContext](../../../Data/UserDbContext.cs), [CredentialsDbContext](../../../src/Adminbot.Persistence/Wallets/CredentialsDbContext.cs)
and the [log outbox](../../../Domain/Logging/TelegramLogOutbox.cs) own separate stores. A single
PostgreSQL context **type** does not make them one long-lived session or one business transaction.
Preserve their independent receipt, projection, settlement and delivery commit points.

The SQL uses section comments `Source: file/table`, with the original column or index name at the
end of each declaration. Together they are the explicit mapping in both directions. Column order
follows fresh migrated SQLite files, not alphabetical CLR property order. Always load by **name**.
Do not apply a second snake-case convention. In particular:

| Source | Target in `app` | Reason |
|---|---|---|
| `credentials.db/Users.TelegramUserId` | `users.telegram_user_id` | Assigned global identity, not generated |
| `users.db/Users.Id` | `legacy_user_states.id` | Preserve its independent counter; never join for authorization |
| `Users._ConfigPrice` / `Users.ConfigPrice` in users.db | `legacy_user_states.config_price_text` / `config_price` | Distinct stored fields, not aliases |
| `TotoalGB` in both state shapes | `total_gb_text` | Conversation input, not a billing quantity |
| `TenantBotOrders.Id` / `OrderId` | `tenant_orders.id` / `order_ref` | Local integer / unique public text |
| `TenantDiscountQuotes.OrderId`, `TenantWalletRoute.Id` | `tenant_order_id` in their respective tables | Both point at the integer key |
| `XuiV3RenewalOperations.TenantBotOrderId` | `xui_renewal_operations.tenant_order_ref` | Public text key, unlike gateway rows |
| `ZibalPaymentInfos.Amount` | `zibal_payments.amount_rial` | Do not divide by ten in the importer |

There are 59 non-internal SQLite tables in the migrated fixture. The two copies each of
`__EFMigrationsHistory` and `__EFMigrationsLock` are not application tables. Preserve both source
histories as evidence, never import locks or claim that PostgreSQL DDL ran. EF will manage **one**
new PostgreSQL history in `app`, separate from the 55 modeled tables. Keep the SQLite history IDs
and code paths intact until the recovery window closes. Reject extra or missing source objects,
type mismatches or data outside the reviewed mapping. No invented provider table.

## Type and conversion contract

| Data | Proposed storage | Admission and reverse rules |
|---|---|---|
| CLR Int32 / Int64 | `integer` / `bigint` | Check signed range against the CLR reader, including max sequence. Telegram users, chats and bot numbers are 64-bit; internal bot keys are text. Preserve negative chat IDs. |
| Local amounts | signed `bigint` | Whole toman unless explicitly in another unit. Preserve negative values and before/after snapshots. No exchange conversion, repricing or inferred balances. |
| CLR decimal | `numeric` without scale coercion | Parse invariant decimal text exactly. Verify CLR range and scale on return. Retain the existing reward percentage precision contract in validation. Reject non-finite values. |
| Flags and enums | `boolean` and the existing integer/text representation | Accept only 0/1 for SQLite flags. Keep unknown historic enum values for review, not a guessed default. Preserve nullable state, empty strings and sentinels distinctly. |
| Opaque IDs, payloads, raw JSON, hashes | `text COLLATE "C"` | Preserve ordinal equality, formatting and case. No JSON reserialization, implicit lowercasing, trimming, or conversion of business keys to UUID. Reject NUL or invalid UTF-8. Verify non-ASCII sort/search behavior separately. |
| Cookie key / expiration | `uuid` / offset-bearing `text` | Only the CLR Guid is a native UUID. Validate the offset and round trip the original DateTimeOffset value; cookie secrets are not lookup keys for users. |
| Broadcast recipient list | `text` | Preserve the provider JSON encoding of the ordered long array. Check order, page width and valid addresses; not a list of relational foreign keys. |
| XUI quotas and expiry | signed `bigint` | Preserve bytes, source time units, zero and negative first-use sentinels; never interpret them as CLR ticks. |
| Calendar boundaries | `date` / `integer` | GrantDateIran must be local midnight, then store the calendar date. IranDay remains the application's Tehran day number. No server-local timezone conversion. |

**Time precision in the isolated provider.** Store CLR DateTime values as signed `bigint` ticks from
0001-01-01 (10,000,000 per second, valid range 0–3155378975999999999). Use a consistent value
converter for columns **and** query parameters. Parse the seven fractional digits directly, not
through floating point. Restore UTC for `*_utc_ticks`; do not reinterpret the legacy free-account
wall clocks. Verify the origin of Zibal's unqualified times before changing their kind. Reject
ambiguous inputs; retain zero as the actual minimum-value sentinel. This sacrifices native time
arithmetic for exact round trips. [PostgreSQL timestamps](https://www.postgresql.org/docs/current/datatype-datetime.html)
have microsecond resolution. The [weekly report worker](../../../Services/WeeklyUsageReportHostedService.cs)
compares exact leases and [discount quotes](../../../Services/TenantDiscountService.cs) bind a code
revision. A silent 100 ns loss can change equality. For reporting, project a UTC timestamp plus
the sub-microsecond remainder; never wrap the indexed column for due scans.

**Identifiers and sequences.** The 31 AUTOINCREMENT keys are `GENERATED BY DEFAULT AS IDENTITY`
to admit original explicit IDs. With **all writers stopped**, capture each original high-water mark
even for empty tables. Set the next ID to one beyond the greater of the positive source counter
and all imported keys (start at one when both are absent/zero). Use the sequence owned by the
column, not a guessed name. Stop on exhaustion. Snapshot target counters again on reverse export;
restore `sqlite_sequence` in the corresponding fresh files. Do not test a live sequence by calling
`nextval` inside a rolled-back transaction. In the fixture the ledger counter is **175**, not
the largest visible ID; the next ledger insertion must be **176**.

## Relationships: what to enforce and when

Two FKs already exist. Preserve `owned_purchase_items.order_id → owned_purchase_orders.id` with
**RESTRICT**, and `broadcast_pages.job_id → broadcast_jobs.id` with **CASCADE**. Composite PKs
begin with the child join key in both cases. Keep the no-self-referral and singleton backup checks.
Do not manufacture missing parents or silently set a reference to null to satisfy a new FK.

Below are **candidates**, not constraints installed by the parity SQL. The left side is the
dependent. Unless noted, the parent key is `id`; all new relationships use NO ACTION, never
a cascading delete. A unique dependent key means at most one child per parent, not that one exists.

| Dependent | Principal | Cardinality and checks before enforcement |
|---|---|---|
| `wallet_operations.telegram_user_id` | `users.telegram_user_id` | Many receipts per global account. Audit account deletion and historical imports first. |
| `tenant_ledger_entries.tenant_order_id`, `tenant_wallet_routes.tenant_order_id` | `tenant_orders` | At most one of each. Check store, owner and authoritative cost against the accepted order. |
| `tenant_order_notifications.tenant_order_id` | `tenant_orders` | Many kinds, unique per order/kind. Validate retention independently of the ledger. |
| `tenant_discount_redemptions.tenant_order_id`, `tenant_discount_quotes.tenant_order_id` | `tenant_orders` | At most one of each; quote may be unbound. Verify quote customer and store as well. |
| `tenant_discount_redemptions.code_id`, `tenant_discount_quotes.code_id`, `tenant_orders.tenant_discount_code_id` | `tenant_discount_codes` | Multiple uses; last two nullable. Verify store through order or quote. Code deletion is soft. |
| `tenant_manual_payment_receipts.tenant_order_id`, `tenant_card_provisional_operations.tenant_order_id`, `tenant_card_provisional_reviews.tenant_order_id` | `tenant_orders` | Many attempts or steps; verify text ref and scope. Never infer the current attempt from the highest ID. |
| `tenant_manual_receipt_notifications.receipt_id` | `tenant_manual_payment_receipts` | At most one notification; receipt may outlive the payload. |
| `tenant_card_provisional_reviews.operation_key` | `tenant_card_provisional_operations.operation_key` | Multiple reviews per operation; also check order, evidence and selected review ID. |
| `referral_payment_events.referral_relationship_id`, `referral_rewards.referral_relationship_id` | `referral_relationships` | Many events/rewards. Verify that both role snapshots agree with the parent. |
| `referral_rewards.referral_payment_event_id` | `referral_payment_events` | Many rewards per event; reconcile source key and relationship. |
| Five tenant gateway tables' nullable `tenant_order_id` | `tenant_orders` | Many attempts per order. No blanket NOT NULL or uniqueness; wallet charges are independent. |

Before adding each candidate in a later reviewed migration: run the orphan anti-join and scope
audit against the entire copy, verify deletion and creation order, test failure/restart, then
validate the constraint with bounded locks. Record dispositions for every exception. A plain FK
on a numeric ID **cannot authorize** access across stores. Where both tables have a mandatory
store key, evaluate a composite reference to an explicitly unique parent pair; nullable historic
scopes still require validation. Measure child-side indexes, particularly on review operation keys.

### References intentionally kept logical

- [Gateway evidence](../../../Services/Orders/TenantBotService.PaymentEvidence.cs) binds a local
  payment row, provider, order, store, customer and amount. Parent pointers may lag the attempt;
  avoid an immediate circular FK. A notification or referral does not prove settlement.
- [Tenant renewal](../../../Services/Renewals/TenantBotService.RenewalSettlement.cs) uses
  `(tenant_bot_id, tenant_order_ref)` against `(tenant_bot_id, order_ref)`. Owned operations need
  no tenant parent. The currency, service and target identity remain separately checked.
- `inbox_sequence` is optional historical provenance. The inbox can be pruned before financial
  receipts, panel operations or audits. Endpoint alerts may be pruned before their receipts;
  the direction matters. Mutable store selectors, approval pointers and conversation drafts may
  be unset or stale; validate them at consumption.
- No FKs to mutable email, username, sub-link, JSON content, an external panel row or a live price
  catalog. Global user ID is not the key of a local chat or conversation. Do not require a matching
  row in the legacy state table for wallet operations.

## Index policy

The SQL mirrors **55 PKs, 40 additional unique indexes (12 partial) and 133 non-unique indexes**.
It is a comparison baseline, not a recommendation to keep every read index forever. Retain each
unique predicate, column order and default NULL-distinct behavior. In particular:

- Inbox: `(bot_id, update_id)` deduplicates, `(bot_id, telegram_user_id, sequence)` orders a lane.
  A global update ID or a global Telegram-user queue changes behavior.
- Wallet receipt key, ledger idempotency key when present, funding route, tenant admission key,
  referral source and beneficiary keys prevent distinct effects. A duplicate with different terms
  is a conflict, not success. A missing confirmation is never a reason to issue another charge.
- Pending owner debt only, non-deleted store discount codes only, first eligible referral only,
  bound quote message and order only. Terminal link changes release their panel/client key.
  [Renewal admission](../../../src/Adminbot.Persistence/Renewals/RenewalAdmission.cs) uses both
  normalized UUID and email fallback. The unique non-null account lock alone cannot cover
  historical rows without keys. Recheck the full blocking predicate under writer exclusion,
  including manual review and applied-but-unsettled operations. Test races where one contender
  has just email and another has UUID plus email. Do not rely on SQLite's single writer.
- Keep conditional claims and compare-and-swap on the mapped revision fields. A faster SELECT
  does not acquire a lease. An unknown commit is resolved by the existing evidence key, never by
  replaying a gateway request or panel mutation.

### Benchmark candidates, not part of the baseline

Try **one change at a time** on an isolated, representative dataset. Do not turn the following
examples into unconditional migrations.

```sql
-- Recent wallet activity, with provider filtering still applied by the caller.
CREATE INDEX trial_ledger_recent ON app.wallet_ledger_entries
    (telegram_user_id, created_at_utc_ticks DESC, id DESC);

-- Stable cursor for the unreconciled receipt subset.
CREATE INDEX trial_wallet_reconcile ON app.wallet_operations
    (created_at_utc_ticks, operation_key) WHERE reconciled_at_utc_ticks IS NULL;

-- Latest order for one authenticated customer in one store.
CREATE INDEX trial_store_latest ON app.tenant_orders
    (tenant_bot_id, customer_telegram_user_id, created_at_utc_ticks DESC);

-- NULL is due immediately. The query must explicitly use the same NULL ordering.
CREATE INDEX trial_payment_due ON app.payment_settlement_notifications
    (status, next_attempt_at_utc_ticks NULLS FIRST, id);
CREATE INDEX trial_order_due ON app.tenant_order_notifications
    (status, next_attempt_at_utc_ticks NULLS FIRST, id);

-- Compare with the existing status + due + lease path; keep all eligibility filters.
CREATE INDEX trial_renewal_due ON app.xui_renewal_operations
    (COALESCE(next_reconcile_at_utc_ticks, created_at_utc_ticks))
    WHERE recovery_eligible AND status IN ('ambiguous', 'processing', 'applied')
          AND settlement_status NOT IN ('settled', 'manual_review');

-- Priority-first path for a mostly ready queue. Status 0 means Pending.
CREATE INDEX trial_log_priority ON app.telegram_log_outbox
    (priority DESC, id) INCLUDE (next_attempt_at_utc_ticks) WHERE status = 0;
```

| Evidence | Decision to measure |
|---|---|
| [Wallet history](../../../Services/WalletLedgerService.cs) and [receipt recovery](../../../Services/WalletOperationReconciliationService.cs) | Compare filtered pagination and the 101-row cursor scan. Preserve the bonus-prefix exclusion and ordinal tie-break. |
| [Customer order lookup](../../../Services/TenantBotService.cs) | Compare the latest-row query with the two individual indexes. Do not silently invent a different tie-break. |
| [Payment notices](../../../Services/PaymentSettlementNotificationWorker.cs) and [tenant notices](../../../Services/TenantOrderNotificationWorker.cs) | Match ascending SQLite null ordering with explicit NULLS FIRST. Test pending, future and expired leases separately. Keep lease expiry access for processing rows. |
| [Renewal recovery](../../../Services/XuiV3RenewalOperationStore.cs) | Test COALESCE ordering, expired processing leases and sparse eligible rows. Manual review, unstarted operations and unproven targets must never be treated as due just because an index matches. |
| [Operational outbox](../../../Domain/Logging/TelegramLogOutbox.cs) | Compare priority-first against due-first when a large fraction is delayed. Keep the due condition; INCLUDE is not a range key. |

Run ANALYZE and compare `EXPLAIN (ANALYZE, BUFFERS)` on **read-only** representative queries
with both actual bound parameters and prepared plans. [Partial indexes](https://www.postgresql.org/docs/current/indexes-partial.html)
require predicates the planner can prove. Measure p50/p95/p99, rows removed, sorting, index
size, write latency, WAL and lock waits at the agreed concurrency. Test long provider keys and
historical payloads against B-tree entry limits; stop on overflow rather than truncate evidence.
Only consider dropping a non-unique prefix index after checking all readers, e.g. owner lookups
on `bot_instances` and store-only lookups on `tenant_manual_payment_receipts`. Never discard a
business constraint because its scan count is zero.

## Provider verification

[AdminbotDbContext](../../../src/Adminbot.Persistence/PostgreSql/AdminbotDbContext.cs) is a separate
Npgsql migration model. The host drill checks it before starting; no startup migration, production
connection setting or automatic write retry is introduced. The design factory is disconnected. The only history is
`app."__EFMigrationsHistory"`. Scaffold into `PostgreSql/Migrations` in Persistence; never modify a
SQLite snapshot to incorporate this model. Roll back failed experiments by discarding the temporary
cluster, not by applying a destructive downgrade to a populated database.

[Module mappings](../../../src/Adminbot.Persistence/PostgreSql/Mappings) reuse inward types where
available. [Internal rows](../../../src/Adminbot.Persistence/PostgreSql/Rows) replace dependencies on
legacy host types and raw SQL, not their business services. Column references are explicit, not a
runtime renaming algorithm. Load by name even when EF emits a different column order. For non-identity
defaults, `ValueGeneratedNever` preserves explicit zero, false and null values instead of letting a
database default change the imported value. The importer must supply the complete row. Never treat
direct access to these types as authorization to settle, deliver or bypass workflow admission.

[Converters](../../../src/Adminbot.Persistence/PostgreSql/StorageConversions.cs) require UTC for
nonzero instants. SQLite timestamps can be unspecified: determine their source meaning before
constructing the typed row. Preserve local calendar labels, ordered recipient IDs and cookie offsets.
No live data conversion is part of this step.

After a Release build, run the normal xUnit suite for offline model, migration and conversion checks.
Run these additional checks from the repository root (provider tests require Linux, a non-root user,
the .NET 10 SDK and local PostgreSQL server binaries, not a running database):

```sh
dotnet ef migrations has-pending-model-changes --no-build --configuration Release --project src/Adminbot.Persistence --startup-project src/Adminbot.Host --context AdminbotDbContext
python3 -B scripts/postgresql/check_model.py --pg-bin /usr/lib/postgresql/16/bin
python3 -B scripts/postgresql/check_model.py --pg-bin /usr/lib/postgresql/18/bin
```

The [runner](../../../scripts/postgresql/check_model.py) evaluates the rollback-only SQL in an
empty ephemeral cluster, then runs the [EF fixture](../../../Adminbot.Tests/PostgreSqlPersistenceTests.cs)
through its private Unix socket. It verifies migration history and compares the resulting catalog
by name, including column types, collations, nullability, defaults, identities, key order, partial
indexes, FK actions and checks. Skipped or missing tests fail the runner. The fixture also reopens
the database, tests conflicting writers and verifies that migration does not backfill notifications.
This is **not** the older handover lab or a data import tool.

## Frozen copy rehearsal

Use the [copy runner](../../../scripts/postgresql/rehearse_copy.py) only with explicit approval for
the data and a protected local Linux account. It takes **neither a remote host nor a database URL**.
Build Release first. Supply three finalized, mutually consistent SQLite online backups under
`/var/tmp/adminbot-isolated.XXXXXXXX/source/` (replace the eight letters with the private lab suffix).
The directory and files must be owned by the invoking non-root user, mode 0700 and 0600 respectively,
outside version control. No symlinks or WAL sidecars. Never use a live path, config, credentials from
the host environment, or a copy made by reading only the main file while WAL writers were active.
Treat the source directory as sensitive even after the cluster is gone. A concurrent source backup
establishes a point-in-time rehearsal, **not** a cutover fence across application transactions.

```sh
python3 -B scripts/postgresql/single_schema.tests.py
python3 -B scripts/postgresql/rehearse_copy.py --pg-bin /usr/lib/postgresql/18/bin --snapshot /var/tmp/adminbot-isolated.XXXXXXXX
```

Run again with the other server version. Linux needs Python 3.10+, local .NET 10 SDK, PostgreSQL
server and matching client tools, a disk-backed private temporary directory and space for the database,
dump and restored copies. The transfer buffers one COPY script in memory; size for the full input plus
conversion overhead. No bot, worker, remote provider or delivery path starts. Each run discards its
private cluster, socket, dump, result files and reverse outputs. Source backups stay read-only.

1. Migrate an empty database with EF, compare the physical catalog to rollback-only review SQL,
   then create fresh SQLite schemas through the original migrations and outbox initializer.
   [Conversion](../../../scripts/postgresql/single_schema.py) validates source inventory, key order,
   migration ids, integrity and index definitions, then uses explicit file/table/column annotations.
   Disconnect before commit and prove that all rows and identity restarts rolled back. Commit a fresh
   import only after that proof. Never retry an ambiguous operational mutation.
2. Stream the typed model and [check scoped evidence](../../../src/Adminbot.Application/Storefronts/IStorefrontEvidence.cs).
   [Logical joins](../../../scripts/postgresql/relationships.py) report counts only. Any exception
   requires review before cutover, even if it was already present in the source. No new FK or repair.
   Compare every canonical field per primary key. Reverse into **new** SQLite databases, removing only
   the template's default route and backup singleton before inserting the verified rows. Restore EF
   histories and sequence high-water marks, then read back and check integrity. Preserve the original
   spelling of equivalent values only after checking conversion in both directions.
3. Grant a separate writer only the lab capabilities. Use a reserved synthetic wallet and eight
   competing clients. A transaction-scoped operation lock precedes the wallet row lock; balance and
   receipt commit together, ledger projection separately. Test a mismatched replay and insufficient
   funds. Disable login, require all writer sessions drained, verify reconnect fails, then dump and
   restore into an empty database on the same private cluster. Reject the stale baseline. Compare again
   against an independently predicted delta of three rows and one ledger sequence advance. Reopen the
   new SQLite files with the application readers. This is **not** an arbitrary live change capture tool.
4. Recheck the original receipt after restore; race different debits, global renewal reservations with
   mixed UUID/email keys, and overlapping daily reminder claims. Order locks consistently. Grant only
   inserted reminder ids, preserving isolation across bots. No account, notification or payment is sent.
5. Compare prepared account-balance lookups (same 512-key maximum sample) and an isolated contended
   counter, using one and eight dedicated clients, five warm-ups per client and 1,000 reads or 100 writes
   each. Verify exact balances and update counts. SQLite uses WAL/FULL, PostgreSQL checks fsync and
   synchronous commit. Report throughput and p50/p95/p99 per command, not an end-to-end bot SLA. Do
   not use these results to select production pool sizes or an outage budget.

## Isolated host

Append `--host` to the frozen-copy command to branch **after** the baseline export, instead of
running the return/load drills. Linux must support unprivileged user and network namespaces,
`unshare`, `/usr/sbin/ip`, and the distribution PostgreSQL binaries. Never run as root. Only the
disposable clone is writable by the host. The import and reverse comparison still need SQLite;
the separate host process does not. No production DSN, real application settings or token is used
to start receivers. The normal executable still selects the file lease and SQLite migrations.

- [Binding](../../../src/Adminbot.Host/Hosting/PostgreSqlHostStorage.cs) takes a database-local session
  lock, checks the exact ordered migration history and selects one pool before building the normal
  service graph. Dispose the host before releasing the lease. Legacy static helpers use the same pool.
  The compatibility views project 53 runtime entities from the migration model; they never own DDL.
- Legacy workflow transactions take a transaction advisory lock before their first decision. This
  conservative bridge protects read-before-insert paths (including inbox capacity), not arbitrary
  reads outside transactions. Wallet events use their own key and row locks. Review contention
  before replacing this bridge with narrower reservations. There is no automatic mutation replay.
- [Audit storage](../../../Domain/Logging/PostgreSqlLogStore.cs) handles the two other tables. A payment
  log and its backup intent commit together. A custom-format dump covers only the captured generation
  after upload to the fake transport. This is **not** a production backup policy or credential grant.
- [Host gate](../../../Adminbot.Tests/PostgreSqlHostTests.Runtime.cs) materializes the unfiltered copy,
  then runs with a restricted role. RLS hides old work and real bot routes. The SDK receives two
  synthetic private conversations with the same sender and update number. Check readiness, command
  completion, independent receipts, duplicate wallet operations, log dispatch, shutdown, exclusive
  restart admission and unchanged historical wallet evidence. No external Telegram, XUI, gateway or
  live backup calls. Raw test logs, private configuration and archives stay in the disposable directory.

This is not an operational switch. Production still requires role provisioning, a monitored lease-loss
fence, backup and restore procedures, representative throughput and a verified reverse path for general
writes. Do not permit a SQLite writer and a PostgreSQL writer on the same live business identities.

## Verification boundary

Run [schema.sql](schema.sql) **only** with an empty disposable UTF-8 database and
`psql -X -v ON_ERROR_STOP=1 -f docs/architecture/postgresql/schema.sql`. It creates the model in a
transaction and rolls it back. Do not substitute it for Npgsql migrations. The role must not have
production access. Before shipping the adapter, repeat these acceptance checks:

1. Compare the catalogs with fresh and upgraded SQLite files. Check every mapped name, field
   domain, null, default, key, FK action, partial predicate and sequence high-water mark. Confirm
   228 indexes including PKs, two FKs and two explicit checks in the parity model.
2. Preserve equal IDs in the two Users tables with different values and two independent bot states.
   Verify every wallet and receipt, including partial orders, retries, open leases and manual holds.
3. Reject duplicate credits, duplicate updates in one bot, live lock collisions, self-referral,
   invalid backup rows and missing parents. Allow another bot's update and terminal debt history.
4. Verify new writes, interruption, concurrent claims and a **reverse** export into fresh SQLite
   files. Stop both writers on mismatch. No stale-file rollback after new operational effects.

The [three-schema experiment](../../postgresql-rehearsal.md) remains a separate historical test.
Catalog checks and a small synthetic sample do not establish production data parity, throughput,
safe downtime, automatic settlement or approval to deploy.
