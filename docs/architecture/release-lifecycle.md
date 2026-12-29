# Product version and release lifecycle

[ADR 010](../decisions/ADR-010-versioning.md) and [ADR 011](../decisions/ADR-011-deployment.md)
are implemented on the refactoring branch. See [operator prerequisites](../deployment.md) before merging.

## Release PR checklist

- Start from current main. Run `python3 -B scripts/product_release.py --base origin/main`.
  The suggestion uses the last integrated version entry (the pre-catalog baseline is `03663bb`)
  and commit messages, not a tag or a tariff change. Review the suggestion; it is not approval.
- Set the host `Version` in `src/Adminbot.Host/Adminbot.Host.csproj`. Add new single-object JSON fragments under
  `releases/unreleased/` with unique filenames. Assemble exactly those new objects in review order
  in `releases/versions/<version>.json` and add public outcomes under `## <version>` in `CHANGELOG.md`.
  Existing entries are immutable; previously integrated fragments are ignored. Audiences are
  `owned`, `tenant`, `all` or `internal`, categories `feature`, `fix`, `change` or `internal`.
  For infrastructure only, use an internal audience and a heading without public outcomes.
- On a same-repository PR the owner reviews the final contents and posts a standalone comment
  `approve-release <version> <full-40-character-PR-head-sha>` **before** merge. Repeat after edits.
  This works for owner-authored PRs too. Protect main and workflow paths, disallow direct pushes and
  require verification checks in repository settings. No local script changes repository settings.
- Merge via merge commit, squash or rebase. The closed event must identify the exact resulting
  main commit. The job checks the owner's unedited-before-merge proof, notes at the approved head,
  release increment and current main, then offers only the verified artifact to Production.
  No matching proof means no automatic activation. Dispatch is verification-only.
- `BuildInfo` uses run number.attempt in CI (UTC timestamp locally) and full source SHA.
  `--release-info` also identifies the open-workflow compatibility epoch and both EF histories.
  Change the epoch before a breaking change to pending workflows. Never ship by running a legacy script.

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

## Production gate

| Input | Verification | Activate? |
|---|---|---|
| Feature branch, open PR or PR closed without merge | Applicable checks only | No |
| Direct push to main or manual verification | Verification only | No |
| Tag | No release trigger | No |
| Owner-approved PR merged into main | Prove merged result SHA, all required tests and release checks | Only for the eligible, current, verified artifact |
| Missing evidence, superseded candidate or failed check | Fail closed | No |

A main push alone is insufficient proof. Test merge provenance for the enabled merge strategies;
bind review, release metadata, suite results, artifact ID and checksum to the exact candidate.
Never promote an untrusted PR artifact. Verify on isolated runners with fake providers, not a
staging environment. Check all three EF models, isolated PostgreSQL catalog parity, fresh migrations, application-only Linux publish,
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
