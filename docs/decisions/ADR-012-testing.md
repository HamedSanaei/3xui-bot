# ADR 012 — Behavior-first verification

**Status:** Accepted · [Testing strategy](../testing/testing-strategy.md)

## Context

The existing xUnit assembly exercises interdependent workflows. Counting test methods is not proof
of executed cases, application boundaries, financial safety or release compatibility.

## Decision

Characterize the legacy path before extraction. Use targeted test-first changes for domain rules,
financial effects and state transitions. Introduce separate unit, integration, contract, end-to-end
and architecture suites with a shared test support library during the approved implementation phase.
Keep existing cases discoverable until replacement coverage is demonstrated.

Use synthetic fixtures, isolated real SQLite and controlled external doubles. Run the essential
end-to-end set for every PR and release candidate. Keep broader load exercises separate from the
fast feedback path. No test runner, fixture or framework is a production dependency.

## Consequences and verification

Record test discovery and execution independently for every active assembly. Fail on missing tests,
unexpected skips, unreviewed contract changes and uncovered critical failure paths. Ratchet coverage
from the measured baseline. A percentage never replaces named evidence for duplicate callbacks,
restarts, isolation, partial success and uncertain external effects.
