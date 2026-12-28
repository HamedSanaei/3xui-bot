# Dependency rules

These are target **direct project references**, not call direction at runtime.
See [project layout](solution-structure.md). Standard framework types are not extra project references.

| Project | Allowed production references | Forbidden examples |
|---|---|---|
| Domain | None; BCL only | EF, SDKs, configuration, UI text, logging providers |
| Application | Domain | DbContext, IQueryable across ports, Telegram types, HTTP responses, service location |
| Persistence | Application, Domain | Web handlers, payment clients, Telegram callbacks |
| Infrastructure | Application, Domain | Direct access to persistence implementations, bot services |
| Telegram | Application | EF queries, payment SDKs, worker classes |
| Web | Application | Bot services, direct fulfillment or balance mutation |
| Workers | Application | Resolving UI handlers to finish a payment |
| Host | All production projects needed for composition | Business decisions in registrations or startup |

Application declares inbound use cases and outbound ports. Contracts exposed to adapters use
application-owned request/result types, not ORM entities or vendor payloads. Host wires the concrete
adapters. For example, Workers invokes a delivery use case; it does not import Telegram to construct
a bot. Application invokes a message port implemented by Telegram. The reference direction stays inward.

## Module boundaries inside a project

- A module owns its state transitions. Another module uses its public application contract or
  consumes a recorded event. No direct invocation of another module's private handler or repository.
- Domain modules share only small, stable value types whose semantics agree, such as an amount
  with a declared unit. A projection may join data through a read adapter, never write through a view.
- A workflow may coordinate multiple modules but cannot bypass their claims or receipts. Keep a
  directed call graph: return results to the orchestrator instead of calling the initiating module back.
- Transactions cover one explicitly defined local boundary. Ports describe the *atomic capability*
  required, e.g. debit-if-sufficient plus receipt, not a read followed by a generic update.

## Enforcement during extraction

Use project-reference checks plus namespace/type tests for module internals. Probe a deliberately
forbidden dependency to verify each rule catches violations. Production must never reference tests;
TestSupport never references a test runner project. Check packaged output independently of compilation.
The composition root is `src/Adminbot.Host`; **no production library may reference it**.
Record existing exceptions with their source, owner, removal phase and regression test.
Fail on new exceptions; retire the allowance when the original violation is removed.

## Implemented checks

[verify-projects.py](../../scripts/verify-projects.py) evaluates Release MSBuild items for the solution.
It permits Host → Application/Domain/Telegram/Infrastructure/Persistence/Workers/Web,
Web → Application (ASP.NET Core shared framework only),
Workers → Application (no transport or database packages), Telegram → Application (with only pinned
`Telegram.Bot`), Infrastructure → Application/Domain (pinned `Newtonsoft.Json` 13.0.4),
Persistence → Application/Domain (pinned EF/SQLite and Npgsql provider dependencies), and Application → Domain.
Add a layer to this allowlist only with its reviewed direct edges. The check rejects duplicate source ownership,
nested SDK items in the host, extra production executables and omitted tracked projects. It emits
the non-publishable test suite paths only after validating the full graph.
[ArchitectureTests](../../Adminbot.Tests/ArchitectureTests.cs) additionally inspect compiled core, Telegram,
Workers, Infrastructure and Persistence assemblies for forbidden references, verify panel, gateway, receipt and journal ownership,
and verify that `PaymentController` accepts only application inputs while coordinating adapters use the tenant fulfillment port.
This is not yet a module-wide legacy namespace audit.
