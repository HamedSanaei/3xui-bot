# ADR 010 — Human-approved product versions

**Status:** Accepted · [Release lifecycle](../architecture/release-lifecycle.md)

## Context

A deployed binary needs traceable provenance. Users need meaningful changes, not a new
announcement on every build, restart or infrastructure repair.

## Decision

Use SemVer for the product. Propose a version from Conventional Commits, review the product
version and audience-specific notes before merging a release PR, and generate the build number
and commit SHA automatically. Bind all three to the artifact. Do not infer the running version
from a checkout, a mutable branch or the installed configuration.

Offer `/version`, the Persian changes menu and release history. Announce a relevant release once
per bot and user on the first suitable interaction, never as a broadcast or in a sensitive flow.
An administrative fix need not generate a customer announcement. This concerns the application,
not tariff revisions or configuration history.

## Consequences and verification

Release fragments need review alongside code. Test a duplicate interaction, two bots, restart,
downgrade and re-upgrade. An artifact rebuild must not reset notice eligibility. Do not claim
guaranteed delivery for a Telegram call whose result is unknown.
