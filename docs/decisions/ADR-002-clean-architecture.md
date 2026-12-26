# ADR 002 — Inward dependencies

**Status:** Accepted · [Reference matrix](../architecture/dependency-rules.md)

## Context

Several existing domain files also deal with HTTP or persistence. Separating directories alone
would leave application tests dependent on Telegram, EF and live configuration.

## Decision

Domain is BCL-only. Application references Domain, defines use cases and owns the interfaces it
needs. Persistence and Infrastructure implement those ports. Telegram, Web and Workers enter through
Application. Host composes them. Translate provider payloads, database records and transport errors
at the boundary rather than transporting framework objects through the core.

## Consequences and verification

An adapter may require explicit mapping. A core rule must be testable with plain values and
deterministic ports. Enforce project and module rules with architecture tests; no reference back
to the legacy executable is permitted. An existing violation is an extraction target, not precedent.
