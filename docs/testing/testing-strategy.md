# Test strategy and acceptance gates

[ADR 012](../decisions/ADR-012-testing.md) · [Current commands](../../CONTRIBUTING.md)

## Phase 0: establish evidence first

Start from an identified revision and record working-tree differences, OS, SDK, configuration,
input data shape and test runner. Restore, build Release, inventory discovered tests, execute
the complete existing suite and retain its TRX outside production artifacts. Report passed,
failed, skipped, not executed and discovery discrepancies; a filtered run is not a baseline.
Compare repeated measurements on equivalent hardware and fixtures. Preserve failures for diagnosis
instead of hiding them with retries or warning suppression.

Trace entry points, callbacks, state keys, dependencies and effect owners for each feature. Capture
sanitized characterization examples and flag differences between docs, code and business intent.
Measure line/branch coverage by module and record queue wait, handler duration, database contention,
external call counts and resource use on deterministic workloads. Report sample size and p50/p95
where applicable. Agree regression budgets from measured results before turning them into gates.
No production credentials, live accounts, real payments or staging service are needed.

## Suite responsibilities

Today [Adminbot.Tests](../../Adminbot.Tests/Adminbot.Tests.csproj) is the active xUnit suite.
The target split below is incremental. Phase 1 keeps the architecture checks and pure menu tests
in that same assembly; no new runner or test framework is required.

| Target | Proves | Test boundary |
|---|---|---|
| UnitTests | Domain rules, pricing, validators, transitions and orchestration | Pure inputs, FakeTimeProvider and NSubstitute for ports where useful |
| IntegrationTests | Constraints, claims, concurrent writers, transactions and recovery | Fresh real SQLite files per test, both contexts, restart with the same files |
| ContractTests | Provider requests, callbacks, response variants, failure classification | Sanitized fixtures, WireMock.Net or controlled HTTP handlers; assert request counts |
| EndToEndTests | Inbound Telegram or HTTP event through actual workflow to durable state and delivery | WebApplicationFactory or isolated host, real stores, fake Telegram, XUI, payments and site |
| ArchitectureTests | Project graph, forbidden namespace dependencies and module access | ArchUnitNET plus project-reference and artifact checks |
| TestSupport | Builders, deterministic clocks, isolated databases, fake transports | A library only; no business decisions copied into expected-value helpers |

Use Testcontainers for PostgreSQL only in the independently approved migration work. Keep tests
repeatable across Windows and Linux. Give each test its own time, data and transport scope.
No shared static bot token, live network fallback or reliance on developer configuration.
Expose secrets in neither snapshots nor failure output.

## Phase 1 verification

Run [the project check](../../scripts/verify-projects.py) after a Release build and before test discovery.
It inspects actual SDK items, not a list of expected file names. In CI, [release verification](../../scripts/verify-release.sh)
requires one discovery list and one complete TRX per emitted project; [the offline gate tests](../../scripts/deploy-production.tests.sh)
exercise a second simulated suite, missing projects, inverted references, a Domain SDK package, duplicate
compilation, missing libraries, a second runtime manifest and a leaked test dependency.

Use the [baseline procedure](baseline.md) for instrumentation, adding `--include '[Adminbot.Application]*'`
and `--include '[Adminbot.Domain]*'` alongside `--include '[Adminbot]*'`. Run
`python3 scripts/phase0-coverage.py --with-core <coverage.json>` for that scope. Without the flag the
original host-only check still applies. The line and branch definitions are unchanged; a library with
only enum declarations has no executable probes and is reported as not measurable, not 100%.

For the final layout, instrument the host and all seven production assemblies using Coverlet 10.1.1
on an isolated Release test output. Run `python3 -B scripts/phase0-coverage.py --solution coverage.json`.
This mode requires the exact production set; a missing assembly or test assembly fails validation.
Exclude generated migrations from both the host and Persistence for application comparisons. Keep
`--with-core` for reproducing earlier reports, not as evidence of current whole-solution coverage.
See [refactor verification](refactor-verification.md) for the measured baseline comparison and known gaps.

## Critical scenario matrix

| Scenario | Required assertions |
|---|---|
| Same Telegram user in two bots, invalid mention or stale callback | No cross-bot reset or unauthorized effect; one receiver per token; side navigation preserves state |
| Stale quote, hidden Eco plan, manual price below cost or disabled duration | Correct selector or refusal before any new invoice, wallet debit or XUI write |
| Duplicate webhook, inquiry and operator confirmation racing | One accepted financial effect per key; conflict on mismatched amount or identity |
| Tenant wallet purchase and renewal | Sale debit and local owner cost reservation once; no separate profit; refund only with definitive evidence |
| Wallet committed but ledger missing | Restart repairs the projection; original before/after receipt and balance are unchanged |
| Gateway timeout or malformed create success | No repeat create, safe inquiry or review; provider amount and units verified |
| Partial bulk success or ambiguous XUI create | Per-item proof, single mutation claim, no assumption that timeout means failure |
| Renewal: delayed commit, unchanged, partial, drifted or unavailable | Reconcile by reads only; settle applied once, require repeated pre-state proof over grace, hold unresolved locks; no automatic historical debit |
| Outbox failure after settlement or expired send claim | Delivery policy handles uncertainty; no wallet or provisioning replay |
| Release notice, tariff, account card and reminder | Check readable Persian, emoji, HTML escaping, callback bytes, audience, deduplication and restart |
| Upgrade and rollback | Historical and fresh migrations, no financial backfill, preserved Data, verified artifact and no overlapping pollers |

For each extraction, add tests before changing behavior. Inject failure immediately before and
after every durable claim, external request and receipt commit. Restart with a fresh host and
inspect durable results, **including effects that must be absent**, not just a success message.

## Quality gates

Record coverage with Coverlet and ReportGenerator once introduced. Ratchet measured coverage;
do not retroactively claim targets for legacy code. New-module line coverage targets: Domain 95%,
Application 90%, Persistence 80%, Infrastructure and Telegram 75% each, Workers 85%.
Require executable coverage of **100% of identified critical financial scenarios**, independent
of line percentages. Record branches separately. Missing measurements are not passing evidence.

Every PR and release candidate runs the required suites including essential E2E, architecture,
migration and text checks. Include lightweight performance checks; schedule heavier runs periodically
and before major releases. Fail on missing suite results, new warnings, unresolved blocking dependency
findings, incompatible migrations or unexplained regressions. Compare reviewed Persian snapshots
rather than regenerating baselines to accept failures. Keep heavy test data outside publish output.
