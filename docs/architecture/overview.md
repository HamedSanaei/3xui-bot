# Adminbot architecture

**Status: accepted design, incremental implementation.** Use the [roadmap](../refactoring/ROADMAP.md)
for phase gates and [progress tracker](../refactoring/PROGRESS.md) for evidence of what has shipped.
The [code map](../../CODE_MAP.md) describes the running design in this checkout. The target below is
not an instruction to change production configuration, migrate data or start a second service.

## Current entry points

| Concern | Trace in the current application | Extraction boundary |
|---|---|---|
| Composition and startup | [Program](../../src/Adminbot.Host/Program.cs) registers HTTP, databases, bots and hosted workers | Host composes; business decisions leave startup and transport code |
| Telegram | [Bot runtime](../../Services/BotRuntimeServices.cs) → durable inbox → [scheduler](../../Services/TelegramUpdateScheduler.cs) → [executor](../../Services/TelegramUpdateExecutor.cs) | Keep bot identity, admission, FIFO and the authorized emergency path intact |
| Storefront | [Owned](../../Services/TelegramBotService.cs), [tenant](../../Services/TenantBotService.cs) and [XUI flows](../../Services/XuiV3BotFlowService.cs) mix presentation with orchestration | Share use cases, not one giant handler with bot-type branches |
| Money | [Web](../../src/Adminbot.Web/PaymentController.cs) binds gateway evidence; [handlers](../../src/Adminbot.Host/Payments) and [renewal recovery](../../Services/XuiV3RenewalAppliedSettlementRouter.cs) hand off to effect owners | Web, Telegram and recovery submit evidence to the same application workflow |
| Storage | [UserDbContext](../../Data/UserDbContext.cs), [CredentialsDbContext](../../src/Adminbot.Persistence/Wallets/CredentialsDbContext.cs) and a separate Telegram log outbox | Preserve transaction and recovery boundaries while moving adapters |

## Target design

One deployable modular monolith. Group business capabilities into modules and organize each use case
as a vertical slice. Domain rules stay independent of storage and transports. Application coordinates
work and defines the ports that adapters implement. The host is the only composition root.

- [Solution structure](solution-structure.md): projects, build boundaries and the transitional host.
- [Dependency rules](dependency-rules.md): reference matrix, cross-module calls and enforcement.
- [Module boundaries](module-boundaries.md): who owns each decision and durable effect.
- [Migration strategy](migration-strategy.md): how to replace a live path without two writers.
- [PostgreSQL design](postgresql/README.md): relationship views, exact source mappings and index review; not a live provider.
- [Engineering conventions](../../CONTRIBUTING.md) and [test strategy](../testing/testing-strategy.md).
- [Release lifecycle](release-lifecycle.md): version proposals, announcements, automation and rollback.

### Example: a tenant renewal after an uncertain panel response

1. Telegram authenticates the actor in the selected bot. The renewal use case resolves the exact
   account, service and allowed plan. Renewing another person's account does not grant management rights.
2. Orders records the offer and funding route. A gateway callback supplies evidence for that order;
   a wallet route requires its own committed receipts. The workflow checks the applicable evidence.
3. Renewals freezes the absolute target and wins the durable mutation claim. The XUI adapter issues
   the authorized update once. A timeout leaves the account locked.
4. A worker invokes the same application reconciliation use case with the stored operation ID.
   It reads the panel, never resubmits the update. Only eligible, proven application proceeds to
   the outstanding settlement steps; previously committed money movements are not repeated.
5. Notifications delivers the stored result independently. Retrying delivery must not re-enter
   payment, wallet or panel code. See [financial consistency](../decisions/ADR-006-financial-consistency.md).

## Decision records

Accepted means the direction is agreed, not that a project, package or deployment control already exists.
Record a material reversal in a new numbered ADR and link it to the superseded decision.

| Decision | Question resolved |
|---|---|
| [001 Modular monolith](../decisions/ADR-001-modular-monolith.md) | What is deployed together? |
| [002 Clean Architecture](../decisions/ADR-002-clean-architecture.md) | Which way do dependencies point? |
| [003 Vertical slices](../decisions/ADR-003-vertical-slices.md) | Where does a use case live? |
| [004 Domain boundaries](../decisions/ADR-004-domain-boundaries.md) | What is shared between owned and tenant flows? |
| [005 Database strategy](../decisions/ADR-005-database-strategy.md) | What can commit together? |
| [006 Financial consistency](../decisions/ADR-006-financial-consistency.md) | Which effects may be retried or compensated? |
| [007 Telegram architecture](../decisions/ADR-007-telegram-architecture.md) | How are updates routed and authorized? |
| [008 Conversation state](../decisions/ADR-008-conversation-state.md) | What survives reset and restart? |
| [009 Technology stack](../decisions/ADR-009-technology-stack.md) | Which tools belong in each layer? |
| [010 Versioning](../decisions/ADR-010-versioning.md) | What constitutes a user-visible release? |
| [011 Deployment](../decisions/ADR-011-deployment.md) | What may reach production? |
| [012 Testing](../decisions/ADR-012-testing.md) | What evidence is required before cutover? |
| [013 PostgreSQL layout](../decisions/ADR-013-postgresql-single-schema.md) | How will one application schema preserve module boundaries and legacy data? |
