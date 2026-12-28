# Refactor verification — 2026-12-28

Scope: `refactor`, starting at `03663bb`. The [phase tracker](../refactoring/PROGRESS.md) records the
extractions and their rollback boundaries. This is local and CI evidence, **not production approval**.
The runtime remains one `Adminbot` process using SQLite. Host-owned compatibility adapters still compile
from the root service tree; see [assembly ownership](../architecture/solution-structure.md).

## What failed during review and how to reproduce it

Run the [Release checks](../../CONTRIBUTING.md#verify-this-checkout) in an isolated working copy.
Use the existing test assembly; the fixture transports and databases require no operating credentials.

- [Gateway contracts](../../Adminbot.Tests/PaymentGatewayContractTests.cs): an unrelated nested
  UniquePay invoice could change payment status. A signed crypto notification alone could bypass a
  missing amount or identity; a late status could regress a paid invoice. Exercise mismatches, partial
  approval after the stored evidence changes, and HooshPay's invalid principal or fee cases. Invalid
  evidence must neither settle nor substitute a different invoice.
- [Tenant confirmations](../../Adminbot.Tests/TenantOwnerGatewayRecoveryTests.cs): a paid row for
  another payer could mark an order paid. Concurrent customer checks also raced detached updates
  against settlement. Recheck both links, origin and buyer under the order guard; serialize observations
  with invoice updates. Five provider race cases passed in six additional runs. The invariant is one
  provisioning effect for a valid direct sale and no wallet top-up.
- [AtlasPay](../../Adminbot.Tests/AtlasPayTests.cs): the first complete review run caught a regression
  in handling a manually reviewed amount discrepancy. Preserve support evidence without adopting an
  incompatible paid status. Compare optional net receipts with principal, not the fee-inclusive total;
  retain the stricter explicit owner check. All 132 filtered cases passed after the correction.
- [Architecture](../../Adminbot.Tests/ArchitectureTests.cs): instrumentation introduced a `netstandard`
  reference. The worker assertion now names that facade, the two runtime dependencies and Application
  explicitly, rather than permitting every `System.*` dependency.

See [effect ownership and restart oracles](../refactoring/BEHAVIOR.md) for the rest of the critical paths.
Never reproduce these failures against live providers, Telegram credentials or panel clients.

## Measurements

The production source under review was `ff4dca8` with the architecture test adjustment above.
Both the ordinary and Coverlet 10.1.1 runs passed 2,301/2,301, none skipped. Discovery and TRX agreed.
In one uninstrumented queue run all 150 synthetic updates completed (zero duplicate effects,
FIFO violations, uncertain results or SQLite busy retries; p95 queue wait 7,490.5 ms). This is a
saturated local fixture, not end-user response latency or a service objective.

| Production library | Lines | Branches | Line target |
|---|---:|---:|---:|
| Adminbot.Application | 480/494 (97.17%) | 476/528 (90.15%) | 90% |
| Adminbot.Domain | 1003/1018 (98.53%) | 924/1045 (88.42%) | 95% |
| Adminbot.Infrastructure | 1361/1529 (89.01%) | 654/947 (69.06%) | 75% |
| Adminbot.Persistence | 424/445 (95.28%) | 224/310 (72.26%) | 80% |
| Adminbot.Telegram | 1197/1244 (96.22%) | 675/849 (79.51%) | 75% |
| Adminbot.Web | 46/46 (100.00%) | 11/11 (100.00%) | — |
| Adminbot.Workers | 32/32 (100.00%) | 20/20 (100.00%) | 85% |
| Seven libraries | 4543/4808 (94.49%) | 2984/3710 (80.43%) | — |
| Whole application excluding migrations | 42027/67328 (62.42%) | 23785/41347 (57.53%) | — |

The [baseline](baseline.md) measured 54.20% of non-migration lines and 51.26% of branches before
the split. Per-module percentages cannot be compared directly to the old file groups. Remaining
low-coverage areas include owned orchestration (18.68%) and XUI flows and panel (32.37%). Full
scenario runs do not prove that every legacy path is covered.

Use the [baseline instrumentation procedure](baseline.md) with an isolated copy of the Release
test output. Include `[Adminbot]*` and `[Adminbot.<name>]*` for each of the seven libraries listed above.
Pass JSON to `python3 -B scripts/phase0-coverage.py --solution coverage.json`. This counts each
document line once, counts branch probes separately and excludes EF migrations in both assemblies
from the non-migration row. Including generated migrations would raise the displayed line score to 87.70%.

## Upgrade boundaries

- Three additive users migrations: `AddReleaseNoticeReceipts`, `AddOwnedPurchaseOrders` and
  `AddBackgroundDelivery`. The last also quarantines older global `weekly:` reports in processing
  or failed state as uncertain. Do not resend them blindly. No historical financial backfill.
  Credentials migration identities are unchanged. Neither live JSON file was rewritten.
- Both EF model checks, framework-dependent Linux publish, offline migration preflight, artifact
  verification and [host handover](../../scripts/host-handover.tests.py) passed. The two configuration
  layouts were tested separately, including rejection of a broken module. The local Docker engine
  was unavailable; this is not a container run or a live integration test.
- [PostgreSQL phase 16](../postgresql-rehearsal.md) ran separately with synthetic data on versions
  16.16 and 18.7. It does not switch the production provider or certify a live data migration.
- Before first activation, complete the [operator checks](../deployment.md), drain older broadcasts
  and stop old writers. Fall back only to a compatible release using the current data. Never rewind
  balances, reactivate a legacy writer alongside the host or repeat uncertain mutations. An incompatible
  rollback requires operator review and a forward repair, not a database restore.
