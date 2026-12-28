# ADR 013 — One PostgreSQL application schema and a modular context

**Status:** Accepted design for [phase 16, issue #22](https://github.com/HamedSanaei/3xui-bot/issues/22).
Supersedes only the proposed PostgreSQL layout in [ADR 005](ADR-005-database-strategy.md).
The host still uses SQLite. This decision authorizes neither a live copy nor a production switch.

## Context

The [synthetic rehearsal](../postgresql-rehearsal.md) separated three source files by schema.
The application is one modular monolith. One namespace simplifies naming, reporting and migration
ownership. It does not guarantee faster queries or make separate writes atomic. Table grants and
module contracts must preserve access boundaries previously expressed by separate stores.

## Decisions

1. **One database, one application schema.** Use `adminbot` with schema `app`, not `public` or
   separate schemas per module or tenant. Explicitly qualify mappings and raw SQL. Restrict runtime,
   migration and backup roles to their required operations. Keep bot and tenant keys in every scoped
   lookup, claim and uniqueness constraint.
2. **One modular PostgreSQL model.** Persistence owns `AdminbotDbContext`, one PostgreSQL migration
   history in `app` and per-module `IEntityTypeConfiguration<T>` mappings, including the log outbox.
   Create a short-lived instance per unit of work; never share one across parallel handlers.
   Application declares capability-specific ports; Persistence implements repositories and projections.
   Do not expose EF types, universal CRUD or cross-module write access. Retain existing SQLite
   contexts and migration identities for compatibility and recovery.
3. **Explicit, reversible naming.** Map tables and columns to lowercase `snake_case`. Maintain a
   versioned mapping keyed by source file, table and column, including keys, indexes, constraints,
   sequences, units and inverse conversions. Reject unknown or colliding identifiers before import.
   Do not infer mappings from casing or rewrite provider IDs, callback data or stored values.
4. **Copy first, retire later.** Preserve all source rows, including legacy state. The two `Users`
   tables are different models, even for equal numeric IDs. Never merge them by ID. Archive SQLite
   migration histories as source evidence, not as applied PostgreSQL migrations. Retire legacy data
   only in a separate reviewed change after proving no remaining readers and a tested recovery path.
5. **Preserve financial behavior first.** Retain existing commit boundaries, receipts, idempotency
   keys, claims and recovery rules through cutover. Do not settle, repair or replay during import.
   After parity and operational stability, separately review combining related local balance, receipt,
   ledger, payment and notification-outbox writes into short transactions. Keep Telegram, gateway
   and XUI calls outside transactions. See [ADR 006](ADR-006-financial-consistency.md).

## Required mappings and evidence

| SQLite source | PostgreSQL target |
|---|---|
| `credentials.db` → `Users` (CredUser) | `app.users` |
| `credentials.db` → `WalletOperations` | `app.wallet_operations` |
| `users.db` → `Users` (legacy User) | `app.legacy_user_states` |
| `users.db` → `BotUserStates` | `app.bot_user_states` |
| `users.db` → `WalletLedgerEntries` | `app.wallet_ledger_entries` |
| `telegram-log-outbox.db` → `TelegramLogOutbox` | `app.telegram_log_outbox` |
| `telegram-log-outbox.db` → `DatabaseBackupState` | `app.database_backup_state` |

See the [ERD and full mapping](../architecture/postgresql/README.md) for the proposed physical model.
These mappings anchor the full inventory, not a whitelist of data to retain. Test a round trip
with equal IDs and different values in the two source tables, independent bot states, and
post-import writes. Verify the real host without SQLite files, per-wallet amounts and receipts,
open operations, sequence high-water marks and writer exclusion. The three-schema lab is not
acceptance evidence for this layout. After any new operational commit or uncertain external effect,
never resume stale SQLite files. Fence writers and recover forward or validate a reverse export of
the latest state into fresh files. See the [phase plan](../refactoring/ROADMAP.md#phase-16).
