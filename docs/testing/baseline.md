# Phase 0: reproducible legacy baseline

[Feature and callback inventory](../refactoring/FEATURE-INVENTORY.md) · [Business rules and tests](../refactoring/BEHAVIOR.md) · [Risk owners](../refactoring/RISKS.md)

## What was measured

- Source `03663bbb9d9cab7f36f6632859243198c7a82e11` on `main` (application version `1.1.0`).
  Before measurement the local changes were documentation only: repository rules, README, code map,
  deployment and tenant wallet docs, development guide, architecture, decisions, roadmap and test strategy.
  The baseline used a local Git clone of that exact commit; separate copies added only the test changes
  below. No runtime change, live host, secret configuration, real panel, customer or payment was required.
- Windows x64 10.0.26300, Core i5-13450HX (10 cores, 16 logical processors), .NET SDK 10.0.302,
  runtime 10.0.10, Release/net10.0. One existing `Adminbot.Tests` assembly, Microsoft.NET.Test.Sdk
  17.14.1, xUnit 2.9.3 with VSTest adapter 3.1.4. EF Core/CLI 10.0.8; temporary SQLite files
  (the concurrency fixture creates both databases in WAL mode with pooling off).
- Measurements are local, not an approved release, simulated production traffic or an SLO. Initial comparisons
  used independent directories and overlapped; elapsed times are **not** a before/after speed comparison.
  Keep TRX, Coverlet JSON and Cobertura, and ReportGenerator's `Summary.txt` in private local results
  outside publish. The evidence from this run is under ignored `artifacts/phase0-03663bb/`; other
  checkouts regenerate it. Do not publish raw test logs or use user files as input.

## Build and test evidence

Release restore and build succeeded on the baseline and the patched working tree with zero errors and the same 12 test-only
warnings. The application publish for framework-dependent Linux x64 succeeded; no Data, test host,
test assembly, xUnit, local reports or database in publish. Both EF pending-model checks and the
fresh-database `--migration-check` succeeded on Windows. The Linux executable was built, not run.
The three offline tests in [deploy-workflow.tests.py](../../scripts/deploy-workflow.tests.py)
passed against the current event matrix, verification dependency and manual default. These tests
evaluate the tracked expression; no live-database migration, release workflow, staging run or
deployment took place.

| Warning | Existing test file and line |
|---|---|
| CS8767 | TelegramForegroundLatencyFollowUpTests:118 |
| CS8602, xUnit2004 | GatewayAdminCallbackTests:136,117 |
| CS8604 | MultiStoreTests:900 |
| CS8625 (5), CS8600 | XuiV3RenewalManualReviewLifecycleTests:346,421,453,479,521; 750 |
| xUnit1012 (2) | TenantCardReceiptRecoveryTests:136,548 |

All runs below were unfiltered. Counts are **tests**, not Fact/Theory methods. Compare each
discovery against its own binaries. In the name cross-check only, decode the two UTF-16 surrogate
pairs used for the inbox and smile emoji in TRX display names. No discovered case was lost.

| Isolated run / TRX | Discovered | Executed | Passed | Failed | Skipped / not run | Name differences | Elapsed |
|---|---:|---:|---:|---:|---:|---:|---:|
| Original + Coverlet, `baseline.trx` | 1,936 | 1,936 | 1,935 | 1 | 0 / 0 | 0 | 652 s |
| Bulk and timing probes, `characterized.trx` | 1,938 | 1,938 | 1,938 | 0 | 0 / 0 | 0 | 658 s |
| All four added cases, original backup fixture, `final.trx` | 1,940 | 1,940 | 1,939 | 1 | 0 / 0 | 0 | 637 s |
| Verified after test clock control, `verified.trx` | 1,940 | 1,940 | 1,940 | 0 | 0 / 0 | 0 | 612 s |

**Final ordinary suite:** `verified.trx` passed in full with no new warnings or relaxed assertions.
`final.trx` is the earlier pre-fix observation, not the acceptance result. Coverage was measured
on the original revision, not by instrumenting this last run.

The complete instrumented run failed `Fast_background_sqlite_is_aggregated_before_allocation_and_keeps_important_details`:
6,696 bytes vs zero at `LatencyTelemetryReliabilityTests.cs:54` (10,000 calls). On the original
revision the isolated test then passed without instrumentation, passed with the same Coverlet
filter and passed again without it (`ordinary.trx`, `instrumented.trx`, `ordinary-after.trx`).
This does **not** establish causality, erase the first failure or authorize changing the assertion.
Keep the coverage observation and the ordinary suite result distinct. Owner: B01 in the risk register.

Added [two bulk cases](../../Adminbot.Tests/BulkPurchaseCharacterizationTests.cs) with failure injection
in [the existing loopback panel](../../Adminbot.Tests/ProvisionalProvisioningPlacementTests.cs),
[audience/price separation](../../Adminbot.Tests/PurchaseAudienceTests.cs), [renewal comparison](../../Adminbot.Tests/RenewalEvidenceTests.cs)
and handler timing in the [existing FIFO benchmark](../../Adminbot.Tests/InboxOutcomeTests.cs).
The focused bulk + scheduler pilot passed 3/3 and the two policy tests passed 2/2.
These are characterization checks, not a claim of exhaustive payment or production E2E coverage.

## Original production assembly coverage

[Grouping script](../../scripts/phase0-coverage.py) uses only the unmodified suite's `Adminbot.dll`
Coverlet JSON. Merge duplicate executable line numbers per file across methods, count a line once
if any probe hit it, and count all reported branch probes. These are disjoint **source** groups;
partial class families are combined. Single methods can span logical domains. No source filters for
migrations or generated EF designers were passed to the collector.

| Legacy source group | Files | Lines | Branches |
|---|---:|---:|---:|
| Host | 1 | 270/505 (53.47%) | 32/130 (24.62%) |
| Logging | 12 | 1103/1264 (87.26%) | 592/764 (77.49%) |
| Migrations | 141 | 138647/139325 (99.51%) | n/a |
| Other legacy code | 44 | 2381/3492 (68.18%) | 1157/1941 (59.61%) |
| Owned orchestration | 10 | 1293/6622 (19.53%) | 732/3278 (22.33%) |
| Payments | 18 | 3331/5454 (61.07%) | 1282/2650 (48.38%) |
| Persistence | 6 | 946/984 (96.14%) | 227/372 (61.02%) |
| Reporting | 8 | 873/1112 (78.51%) | 337/470 (71.70%) |
| Telegram endpoints | 18 | 2659/2952 (90.07%) | 2676/3364 (79.55%) |
| Telegram runtime and UI | 38 | 3461/4046 (85.54%) | 1920/2734 (70.23%) |
| Telemetry | 23 | 1925/2314 (83.19%) | 1805/2801 (64.44%) |
| Tenant orchestration | 16 | 5686/10945 (51.95%) | 3260/6565 (49.66%) |
| Tenant policies and workers | 40 | 3881/4764 (81.47%) | 2519/3688 (68.30%) |
| Utilities | 8 | 168/287 (58.54%) | 74/152 (48.68%) |
| Wallets, referrals and site | 14 | 1781/2596 (68.61%) | 872/1576 (55.33%) |
| XUI catalog and creation | 5 | 884/1228 (71.99%) | 407/770 (52.86%) |
| XUI flows and panel | 19 | 3473/13868 (25.04%) | 1807/6523 (27.70%) |
| XUI reminders | 5 | 212/1288 (16.46%) | 91/568 (16.02%) |
| XUI renewal | 12 | 1363/2129 (64.02%) | 321/890 (36.07%) |
| Excluding migrations | 297 | 35690/65850 (54.20%) | 20111/39236 (51.26%) |
| All production sources | 438 | 174337/205175 (84.97%) | 20111/39236 (51.26%) |

Coverlet CLI displayed 84.96% lines, 51.25% branches and 74.17% methods. Above, exact counts are
rounded to two decimals rather than truncated. ReportGenerator's Cobertura summary confirms the
same line counts but reconstructs 19,153/37,838 branches (50.6%); do not mix that denominator
with JSON probes in trend comparisons. The known failed allocation test stopped at its first
assertion, so these are observed hits, not a green coverage gate. Start with characterization of
reminders, owned orchestration and XUI workflows before moving their code.

### Where group averages hide risk

These are individual class line rates from the same ReportGenerator `Summary.txt`, not branch
coverage or evidence of a production defect. Zero means **no lines observed in this capture**.

| Area | Observed contrast | Next boundary to exercise |
|---|---|---|
| Renewal | `XuiV3RenewalOperationStore` 63.3%; `XuiV3RenewalRecoveryService` 0% | Start from a persisted claim, stop/restart the worker, check GETs and settlement count rather than invoking only the comparison. |
| Reminders | `XuiV3AccountExpiryReminderService` 0%; `XuiV3VolumeExpirationReminderService` 1.6% | Advance a fake clock across due windows; inspect actual grouped messages, delivery claims and the next scan. |
| Payments | `PaymentController` 14.1%; `UniquePaySettlementService` 44.8%; `AtlasPaySettlementService` 88.0% | Drive the HTTP boundary as well as the domain entry. Retain request method, signed input, original invoice identity and failure classification. |
| Wallets | `CredentialsStore` 94.9%; `WalletOperationReconciliationService` 66.0% | Reconstruct missing projections after a committed receipt. Re-read balances and verify no additional mutation. |
| Dispatch | `TelegramUpdateScheduler` 95.7%; `TelegramBotService` 19.5%; `TenantBotService` 51.9%; `XuiV3BotFlowService` 22.9% | Replay a stale menu, actor and origin across a restart. Assert persisted state and the absence of unauthorized effects. |

The first 1,940-case run had one different failure: `BackupRecoveryTests.Live_burst_and_multibot_requests_coalesce(true)`
expected two documents but received four. The dispatcher observed generation 20 after generation 1
had already been covered. A real-time burst through SQLite could span the fixture's 300 ms debounce.
[The fixture](../../Adminbot.Tests/BackupRecoveryTests.cs) now holds its injected clock at one instant
until the twentieth accepted request. It asserts no early document, one file per database, and still
tests requests during an upload separately. Both burst variants, debounce and follow-up passed 4/4
(`backup.trx`). This is a test precondition fix, not a change to production backup frequency.

## Performance fixture

[Scheduler_fifty_users_multiple_updates_benchmark](../../Adminbot.Tests/InboxOutcomeTests.cs) in three
fresh test processes, each with two bots, 50 distinct users, three FIFO updates per user, SQLite
WAL and 16 workers. The test **enqueues all 150 before starting the scheduler**. Queue wait is
acceptance-to-handler entry and therefore includes preload; handler duration uses Stopwatch,
a saturation barrier and a simulated 10 ms delay, excluding the terminal write. These are nearest
ranks (75th and 143rd of 150), not Telegram round trips or production queue percentiles. No
external network calls are part of the queue workload. Busy retries count only the application
meter, not time spent inside the SQLite driver.

| Run | Wait p50 / p95 ms | Handler p50 / p95 ms | Ready queries | SQLite busy retries |
|---|---:|---:|---:|---:|
| 1 | 4,335.5 / 5,428.2 | 19.2 / 31.9 | 146 | 0 |
| 2 | 4,388.3 / 5,813.9 | 16.2 / 26.6 | 136 | 0 |
| 3 | 4,585.0 / 5,541.3 | 15.4 / 29.7 | 119 | 0 |

Each run: 150 completions, peak concurrency 16, zero duplicate effects, uncertain completions
and FIFO violations (`queue-1.trx` through `queue-3.trx`). At the network boundary the separate bulk
fixture captured exactly two loopback add POSTs per case across both invocations, never a third
item or a repeated add. This is not a measurement of real provider latency or a general HTTP budget.

[Telemetry benchmark](../../Services/Telemetry/LatencyTelemetryBenchmarkCli.cs): three fresh processes,
512 warmup updates then 10,000 producer samples **per mode**, writer running when enabled. Measured
producer time excludes drain. Allocation counts use thread-local producer and process-wide managed
bytes per update, not RSS. Disabled producer mean 1,112.12 bytes/update. No dropped samples or
writer faults in measured batches; the separate intentional saturation probe rejected 192 of 256.

| Run | Disabled p50 / p95 ms | Enabled p50 / p95 ms | Added p95 ms | Enabled producer / process mean bytes per update |
|---|---:|---:|---:|---:|
| 1 | 0.0012 / 0.0029 | 0.0092 / 0.0309 | 0.0280 | 45,561.16 / 59,573.05 |
| 2 | 0.0012 / 0.0015 | 0.0092 / 0.0267 | 0.0252 | 45,561.15 / 58,959.41 |
| 3 | 0.0012 / 0.0020 | 0.0092 / 0.0217 | 0.0197 | 45,561.14 / 67,396.91 |

The local producer delta met the CLI's diagnostic <1 ms target. The allocation delta is about
44 KB/update on this fixture and deserves profiling before changing instrumentation. None of these
measurements establishes real customer response time, external service health or a release budget.

## Repeating the experiment

Use an isolated, credential-free Git worktree or local clone. Keep the SHA available to assembly
metadata tests. Run these steps once on the indicated baseline and once with the characterization
tests included. Use **different output directories** for each execution. For example, from the
checkout in PowerShell with a fresh writable parent and NuGet access:

```powershell
dotnet tool restore
dotnet restore Adminbot.sln
dotnet build Adminbot.sln --configuration Release --no-restore
dotnet test Adminbot.Tests/Adminbot.Tests.csproj -c Release --no-build --list-tests
dotnet test Adminbot.Tests/Adminbot.Tests.csproj -c Release --no-build --logger 'trx;LogFileName=ordinary-suite.trx' --results-directory ../ordinary-results
```

For the separate original-source coverage observation, keep the tools local to the experiment.
Do not run the normal suite concurrently against an instrumented bin directory. Capture the exit
code **before** reporting because coverage can be written even after a failed test. The reporting
script is from this patch; pass its absolute path if running against an earlier commit.

```powershell
dotnet tool install coverlet.console --version 10.1.1 --tool-path ../tools
dotnet tool install dotnet-reportgenerator-globaltool --version 5.6.4 --tool-path ../tools
../tools/coverlet Adminbot.Tests/bin/Release/net10.0/Adminbot.Tests.dll --target dotnet --targetargs 'test Adminbot.Tests/Adminbot.Tests.csproj -c Release --no-build --logger trx;LogFileName=baseline.trx --results-directory ../results --logger console;verbosity=normal' --include '[Adminbot]*' --format json --format cobertura --output ../coverage/coverage
../tools/reportgenerator -reports:../coverage/coverage.cobertura.xml -targetdir:../report -reporttypes:TextSummary
python scripts/phase0-coverage.py ../coverage/coverage.json
```

For the workload, use the version with the added timing probes, a fresh testhost each time,
no active full-suite runs and three separate trials. Record the two timing lines from test output
and the enabled/disabled lines from the CLI. Do not average percentiles or promote them to CI budgets.

```powershell
1..3 | ForEach-Object {
    dotnet test Adminbot.Tests/Adminbot.Tests.csproj -c Release --no-build --filter FullyQualifiedName~Scheduler_fifty_users_multiple_updates_benchmark --logger 'console;verbosity=detailed' --logger "trx;LogFileName=queue-$_.trx" --results-directory ../timings
    dotnet bin/Release/net10.0/Adminbot.dll telemetry-benchmark --iterations 10000
}
dotnet bin/Release/net10.0/Adminbot.dll --migration-check
python -B scripts/deploy-workflow.tests.py -v
```

Use [the development guide](../../CONTRIBUTING.md) for both EF checks and the Linux publish command.
Compare discovered display names with individual TRX results as well as counts. Retain each failing
observation. Do not replace the existing release gate or reinterpret a filtered run as a full suite.
