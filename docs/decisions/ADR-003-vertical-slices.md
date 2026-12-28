# ADR 003 — Vertical slices and lightweight CQRS

**Status:** Accepted · [Conventions](../../CONTRIBUTING.md)

## Context

A new payment route currently changes large bot classes, callbacks, pricing and settlement together.
Horizontal service folders alone do not reveal which operation owns a rule.

## Decision

Organize application code as Module / UseCase. Keep request, validator, handler, typed result and
use-case tests aligned. Commands express intent; queries return detached projections without business
writes. Use a small DI-based dispatcher for authentication context, authorization, validation and
telemetry. Handlers still revalidate mutable facts at admission. A process manager coordinates
multi-step operations. No blanket transaction, replay middleware or separate read database.

## Consequences and verification

A new use case can reuse policies without inheriting a large base handler. Extract a shared rule
only when its semantics are identical. Test that queries cannot invoke mutation ports and a failed
validation cannot reach a gateway, wallet or panel.
