# Product version and release lifecycle

[ADR 010](../decisions/ADR-010-versioning.md) and [ADR 011](../decisions/ADR-011-deployment.md)
are phase-2 targets. This page is **not** an activation runbook.

## What exists now

- The [project](../../Adminbot.csproj) sets a version; [Program](../../Program.cs) reports commit
  and build configuration. This does not constitute a user-facing release history.
- The [Actions workflow](../../.github/workflows/deploy-production.yml) verifies pushes and PRs.
  A verified push to main or a main dispatch without `verify_only` can deploy today.
  [deploy-production.sh](../../scripts/deploy-production.sh) checks the artifact and migration
  copies, synchronizes runtime files and restarts the service. The separate
  [immutable release script](../../scripts/deploy-release.sh) is not the active workflow.
- See [current operations](../deployment.md). Do not assume a branch protection rule,
  a symlink switch or a PR-only gate has been installed by this decision.

## Version and announcement contract

1. A change affecting users supplies a short Persian fragment in `releases/unreleased/` with
   audience, category and visible outcome. Keep operator-only details separate. A change with
   no customer impact explicitly records that fact in review.
2. Propose SemVer from Conventional Commits since the previous product release: a breaking change
   takes precedence over a feature, then a fix. The owner approves the product version and notes
   in the PR before merge. Do not invent a public change from a technical commit subject.
3. Produce reviewed entries under `releases/versions/` and the changelog. Embed the approved
   version, automatically generated build number and exact source SHA in the release artifact.
   Diagnostics identify the build; user history describes the product, not the server.
4. Offer `/version` and **🆕 تغییرات ربات** as read-only navigation, filtered by bot type and
   audience. Do not reset an active conversation. On the next eligible private interaction show
   the latest relevant change, not a backlog. Defer during checkout, receipt upload, access
   challenges or active data entry. No broadcast and no extra prompt for an internal-only change.
5. Persist a unique announcement claim per internal bot, Telegram user and product release.
   Suppress duplicate claims, prevent downgrade announcements, and keep receipts across
   restart, rollback and re-upgrade. Treat uncertain delivery separately from confirmed failure.
   A new build of the same release is not another notice. History remains available even when
   automatic delivery was uncertain.

## Target production gate

| Input | Verification | Activate? |
|---|---|---|
| Feature branch, open PR or PR closed without merge | Applicable checks only | No |
| Direct push to main, tag or manual verification | Verification only | No |
| Owner-approved PR merged into main | Prove merged result SHA, all required tests and release checks | Only for the eligible, current, verified artifact |
| Missing evidence, superseded candidate or failed check | Fail closed | No |

A main push alone is insufficient proof. Test merge provenance for the enabled merge strategies;
bind review, release metadata, suite results, artifact ID and checksum to the exact candidate.
Never promote an untrusted PR artifact. Verify on isolated runners with fake providers, not a
staging environment. Check both EF models, fresh migrations, application-only Linux publish,
assets and artifact exclusions. Do not rebuild on the server. Serialize activations and recheck
freshness inside the deployment lock.

## Activation and rollback criteria

Install an immutable candidate separately. While the current host serves, verify artifact integrity,
the active configuration and migration compatibility on consistent copies. Preserve shared Data,
including databases, WAL state, certificates, catalog and private configuration. Confirm a known-good
previous release and its compatibility with the resulting schema and outstanding workflows.

Allow enough time for the configured shutdown drain. Fence receivers and workers, stop the old
instance, switch the active pointer atomically and start one host. Verify readiness, expected
build identity, storage access, worker health and receiver ownership. A running PID alone does
not prove readiness. Failed preflight must leave the old host serving. If the switch fails after
drain, restart the unchanged release only after verifying its pointer and fencing. After switch, stop
the candidate before reverting to a compatible binary. If unsafe, fence affected operations and
require supervised forward recovery. Never restore an old financial database automatically.
Exercise these branches with isolated deployment fixtures before changing production automation.
