# Development guide

Start with [repository rules](AGENTS.md), [current code map](CODE_MAP.md) and the
[accepted architecture](docs/architecture/overview.md). Check the [progress tracker](docs/refactoring/PROGRESS.md)
before treating a target project, package, gate or release process as available.

## Plan one reviewable change

Use a short-lived branch. For refactoring work, track a phase as a milestone and one independently
releasable change per issue/PR. Record the current behavior and entry points, desired outcome,
in/out of scope, effect owner, tenant and financial invariants, test evidence, data/deployment
impact and rollback. Link the relevant ADR and phase. A plan does not authorize publishing,
opening issues, merging, changing a server or deploying.

Use Conventional Commits, for example `refactor(pricing): extract tenant quote policy`.
Describe user-visible impact separately from implementation details. Technical documentation,
ADRs and XML comments are in English. Keep planning, progress and user explanations in Persian.

## Implement the smallest useful boundary

| When | Prefer | Avoid |
|---|---|---|
| Stateless rule with variants | Named policy or strategy, pure inputs and explicit units | Branching on display names or duplicating a formula in a keyboard |
| External API or legacy seam | Small capability port, adapter and explicit mapping | Vendor payloads as domain objects or interfaces for every class |
| Input and navigation | Typed command/query, validator, policy check and presenter | Business rules in callback strings |
| Progress across restarts | Explicit state transitions and a durable process manager | Shared mutable singletons or a transaction held across HTTP |
| Independent follow-up | Outbox with business key, claim, retry limits and terminal handling | Fire-and-forget financial work or re-running checkout to resend |
| Persistence | Atomic write methods and detached query projections | Generic CRUD layers and ORM types in application contracts |

Keep business names and units visible in types and fields. Prefer small cohesive handlers,
constructor injection, explicit cancellation and deterministic time. Distinguish expected refusal,
transient unavailability and uncertain mutation. Never apply a generic retry to a command.
Share proven rules, not coincidentally similar code with different ownership or accounting.
Preserve Persian text, callback compatibility, migration IDs and historical operation keys.
Use redacted diagnostics and synthetic examples only. Follow the XML documentation requirements
in [AGENTS.md](AGENTS.md) even for non-trivial private helpers and regression tests.

## Verify this checkout

Use the SDK selected by `global.json` from the repository root, in an isolated
checkout with no production credentials. The Release build supplies the executable for tests.

```sh
dotnet tool restore
dotnet restore Adminbot.sln
dotnet build Adminbot.sln --configuration Release --no-restore
python3 scripts/verify-projects.py
dotnet test Adminbot.Tests/Adminbot.Tests.csproj --configuration Release --no-build
dotnet ef migrations has-pending-model-changes --no-build --project src/Adminbot.Host/Adminbot.Host.csproj --startup-project src/Adminbot.Host/Adminbot.Host.csproj --context UserDbContext --configuration Release
dotnet ef migrations has-pending-model-changes --no-build --project src/Adminbot.Persistence/Adminbot.Persistence.csproj --startup-project src/Adminbot.Host/Adminbot.Host.csproj --context CredentialsDbContext --configuration Release
dotnet publish src/Adminbot.Host/Adminbot.Host.csproj -c Release -f net10.0 -r linux-x64 --self-contained false
git diff --check
git diff --word-diff
```

The graph check prints the active suites; the test command above covers the current single assembly.
Run discovery and execution per emitted path when more suites are approved.
See [release verification](scripts/verify-release.sh) for clean-SHA, discovery, TRX, Linux
migration preflight and artifact proof. Inspect untracked files separately: ordinary diffs omit
them. Never use live databases as test fixtures. A local build or filtered test run is not release
approval. See the [test strategy](docs/testing/testing-strategy.md) for acceptance criteria.

## Before review

- Prove the old and new behavior with the same inputs; document any intentional difference
  separately. Verify both bot types and each applicable payment route.
- Review new warnings, dependencies, package contents, migrations, recovery and rollback.
  Confirm no second writer, receiver or side-effect path was introduced.
- Inspect readable UTF-8, emoji, labels, casing and callback bytes; scan for corruption.
- Update the code map and affected docs. Record actual checks, failures and skipped work in
  the PR. Update the tracker when phase status changes; do not mark a phase done from a plan.
- The owner controls merge. Follow the [release review protocol](docs/architecture/release-lifecycle.md)
  for product fragments, the exact-head approval and the deployment prerequisites. Push and
  dispatch only verify. Never bypass a failed merge gate with a second build on the server.
