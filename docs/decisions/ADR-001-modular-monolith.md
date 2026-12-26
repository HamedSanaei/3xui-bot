# ADR 001 — Modular monolith

**Status:** Accepted · [Architecture](../architecture/overview.md)

## Context

One Telegram interaction can span a storefront, a shared balance, payment evidence and an XUI
mutation. These flows already need durable recovery. Deploying them independently now would add
network failure modes before their responsibilities are separated.

## Decision

Keep one production process and one release artifact. Define [logical modules](../architecture/module-boundaries.md)
with explicit application contracts. Migrate in small, releasable slices using the
[incremental migration procedure](../architecture/migration-strategy.md). Neither a rewrite on
a long-lived branch nor a service per provider is part of this plan.

## Consequences and verification

Use in-process calls for immediate decisions and durable jobs for deferred work. Process isolation
is not provided: bound concurrency and verify that one slow bot cannot monopolize the scheduler.
A release must have one executable owner of receivers, background jobs and mutations. Consider
a separate service only after independent scaling or isolation needs are measured.
