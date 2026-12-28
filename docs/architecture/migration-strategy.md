# Incremental migration (Strangler Fig)

The [roadmap](../refactoring/ROADMAP.md) orders extractions by dependency and risk. Keep the
existing executable serving while replacing one behavior at a time. New features use the new
boundaries as they become available, with a narrow legacy adapter where needed.

## Per-slice procedure

1. **Trace.** List every entry point, including old callbacks, operator tools, webhook, scheduled
   work and restart recovery. Identify the current writer, persisted IDs, permissions and consumers.
2. **Characterize.** Lock down the current result using synthetic input, isolated stores and
   deterministic transport doubles. Record disagreements between business expectations, docs,
   source and tests. Resolve changes of behavior separately from moving the code.
3. **Introduce the seam.** Put the new application contract in front of the existing behavior.
   The root adapter may call legacy code; the new module never references the legacy executable.
4. **Compare.** Run old and new pure decisions against the same captured inputs and clock.
   Compare amounts, rounding, keys, visibility, Persian labels and state transitions.
   Do not shadow-run network I/O, sends, claims, wallet writes, fulfillment or migrations.
5. **Transfer ownership.** Route every producer of an effect through one implementation.
   Existing durable operations retain their identity, evidence and recovery protocol. Drain, fence
   or route old work explicitly. A timeout is never permission to try the other implementation.
6. **Verify and retire.** Test duplicate delivery, concurrency, interruption and restart. Remove
   replaced code only after all callers and queued formats are covered, rollback is rehearsed
   and the [progress tracker](../refactoring/PROGRESS.md) links the evidence.

## Example: pricing before wallets

Capture one catalog, the actor's role, storefront policy, manual rates, discount inputs and selection.
Compare owned and tenant availability, final sale, colleague cost, profit and rounding without
creating an invoice. Exercise disabled durations, hidden plans, custom days and a stale quote.
After parity, switch the quote provider used by menus, preview and final admission together.
Previously paid orders keep their accepted terms. Do not attach a second wallet path to compare debits.

## Compatibility and rollback

Preserve migration identifiers, historical keys, callback payloads and pending jobs. Introduce
additive schema changes before readers depend on them; remove obsolete fields only after the
rollback window and a separate compatibility review. Verify both EF contexts on isolated copies.
Protect both existing JSON files, unknown keys, secrets and shared Data. Configuration conversion
requires its own phase-3 parity check and explicit activation.

A rollback reverts code only if the previous version understands the current schema, durable claims
and admitted work. Otherwise stop new affected work and arrange forward recovery. Never restore an
old wallet database over new receipts or clear an ambiguous operation to unblock a deployment.
See [release lifecycle](release-lifecycle.md).
