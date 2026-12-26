# ADR 011 — Verified PR releases and safe activation

**Status:** Accepted target; current automation differs · [Release lifecycle](../architecture/release-lifecycle.md)

## Context

A direct push and a manually dispatched workflow can currently activate production. A partially
updated runtime, concurrent receivers, or code rollback over an incompatible schema can cause
outages and duplicate side effects.

## Decision

Use short-lived branches, protected main and owner-controlled merges after required checks.
Only the verified merge result of a PR into main qualifies for automatic production activation.
There is no staging environment. Run isolated tests, verify the exact resulting commit and
build the artifact once. Promote that verified artifact, not a build from a later HEAD.

Install immutable releases with shared persistent Data, copy-only migration checks, atomic switch,
health checks and conditional rollback. Fence concurrent deployments, stale candidates and receiver
generations. A failed preflight leaves the serving release running.

## Consequences and verification

Plan a bounded drain and restart; this does not promise zero downtime. Test direct push and dispatch
denial, merged-PR eligibility, artifact mismatch, failed health, incompatible schema and concurrent
runs before enabling this path. No database rewind or release of uncertain operations as rollback.
