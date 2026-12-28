# ADR 005 — Preserve SQLite during extraction

**Status:** Accepted · [Migration strategy](../architecture/migration-strategy.md)

## Context

Balances and wallet receipts live in credentials.db; order, conversation, ledger and most workflow
records live in users.db. The Telegram operational log outbox has a separate database. Moving
storage engines during a behavioral rewrite would obscure failures and complicate rollback.

## Decision

Keep SQLite, current EF migration identities, keys and writer coordination through phase 15.
Use EF Core in Persistence, short local transactions, conditional claims, uniqueness constraints
and optimistic concurrency. Use purpose-specific repositories for writes and projection queries
for reads, not a universal CRUD repository. An external call never holds a local write transaction.

Preserve external and historical IDs. Consider UUIDv7 for new internal identities where needed;
never use this as a reason to rewrite existing keys or change external callback contracts.
The original multi-schema PostgreSQL proposal is superseded by
[ADR 013](ADR-013-postgresql-single-schema.md): one application schema and one modular PostgreSQL
context. The SQLite and transaction safeguards above remain in force.

## Consequences and verification

No cross-file atomicity is assumed. Test contention and both sides of every commit gap using real
isolated SQLite files, not just in-memory substitutes. Validate fresh and upgraded databases for
both contexts. Before any later engine cutover, rehearse row/amount/receipt reconciliation,
outstanding claims, writer fencing and a safe recovery path. A schema change alone cannot prove parity.

The [isolated synthetic rehearsal](../postgresql-rehearsal.md) used the earlier layout.
Neither that experiment nor design approval permits a live copy or provider switch.
