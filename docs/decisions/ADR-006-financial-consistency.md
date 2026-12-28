# ADR 006 — Durable effects and evidence-based recovery

**Status:** Accepted · [Order model](ADR-004-domain-boundaries.md)

## Context

A worker can crash after a provider accepts a request, after a local debit, or after Telegram
accepts a message. A timeout does not prove rejection. Network delivery cannot be made exactly
once by wrapping an entire handler in a retry.

## Decision

A durable application workflow owns each transition. Persist intent and an exclusive claim before
a non-repeatable call. Correlate every callback, inquiry and recovery result with the original
provider, purpose, origin, identity, amount and unit. Keep the caller's business key stable, not
the Telegram update ID. No second caller may independently perform the original effect.

| Boundary | Required evidence and recovery |
|---|---|
| Invoice creation | Keep the local attempt and correlation ID. After an ambiguous POST use supported inquiry or review; never blind retry. |
| Local wallet | Balance and signed whole-toman receipt commit together. A matching replay reuses it; conflicting parameters fail. Repair a missing ledger entry from the receipt without another debit. |
| Site wallet | Pin the funding source before POST. Uncertainty prevents fallback to another wallet. |
| XUI creation | Persist identity and win the single POST claim. Read back the reserved identity after ambiguity. No second POST for that attempt. |
| XUI renewal | Lock the target through resolution and settlement. Compare the stored absolute target to GET evidence. Never recompute the mutation during recovery. |
| Notification | Store the delivery intent with its local business marker where possible. Handle uncertain sends separately; retries never invoke settlement. |

## Consequences and verification

Use an outbox for deferred delivery and site sync, not as a replacement for verified funding.
When two stores cannot commit together, preserve a receipt and an explicit reconciliation step.
Compensation is a distinct, idempotent operation authorized by definitive evidence, not elapsed time.

Test concurrent callbacks, lost acknowledgements and restart at each boundary. Require one matching
receipt for every expected financial effect, no duplicate external mutation and no automatic
settlement of historical/manual-review renewals. See [test scenarios](../testing/testing-strategy.md).
