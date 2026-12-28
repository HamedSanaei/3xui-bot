# ADR 004 — Shared order model, distinct business policies

**Status:** Accepted · [Module ownership](../architecture/module-boundaries.md)

## Context

Owned and tenant customers select similar plans, but authorization, pricing, funding and timing of
debits differ. Two complete implementations drift; one set of unconditional financial steps is unsafe.

## Decision

Use pragmatic DDD. Model an order with items and a snapshot of product, quantity, duration, prices,
discounts, currency, origin and principals. Keep per-item fulfillment results so a partially successful
bulk request is not a single boolean. A renewal also pins the exact target identity. This is a
conceptual model, not a request to replace historical tables or IDs.

Keep payment, provisioning, settlement and delivery independently recoverable. Distinguish an intent,
its provider attempts and verified evidence. Top-ups fund a wallet; orders acquire a service.
Choose explicit audience, pricing, admission and funding policies using the authenticated storefront,
not display names, plan prefixes or callback claims.

## Consequences and verification

Share calculations only where policies agree. A public price lookup is not owned-bot authorization.
Test the same plan for ordinary users, colleagues, manual and percentage tenants, including stale
quotes. Never silently reprice a paid order. Require separate tests for each funding route and
partial bulk success before replacing an existing workflow.
