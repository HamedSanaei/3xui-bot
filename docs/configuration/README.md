# Configuration and catalog operations

The running host pins **one** content-root layout at startup. There is no database migration, price
history, remote settings fetch, second receiver or automatic conversion. A release contains neither
configuration nor a mode marker. Keep the **entire** shared Data directory protected and backed up.

## Modes and ownership

Without `Data/configuration.mode`, the sources are `Data/configuration.json` and its
`xuiV3ServicePlansPath` (default `Data/xui-v3-service-plans.json`). Relative catalog paths start at
the host content root, not the assembly directory. A candidate directory alone is inert.
Only `split-v1` selects these seven sibling documents under `Data/Configuration/`:

| File | Source of truth |
|---|---|
| application.json | Database paths, cleanup, telemetry, logging, HTTPS, store limits, wallet eligibility, referrals and extension references |
| telegram.json | Owned bots, administrators, assistant, channels, tutorials, routing, broadcast, queue, premium UI, download and phone switches |
| payments.json | Gateway settings, invoice policy, callback and inquiry settings, provisional card delivery |
| xui.json | Panel settings, retries, link recovery, trial limits, legacy role tables and category sale/renewal switches |
| notifications.json | Reminder and weekly report controls, trial logging, funding alerts and order-notification retention |
| integrations.json | Site sync, site wallet and external endpoints |
| service-plans.json | Service identity, placement, durations, quotas, rates, audience and tenant pricing policies |

The first six retain flat option names plus a required `$module` discriminator matching the stem.
The catalog locator is implicit in split mode. Every other key, including unknown extensions, is
carried over, not filtered through an example. JSON comments and whitespace are not part of parity;
the originals stay byte-for-byte intact. Duplicate names (including case variants), conflicting
module ownership, missing modules and incomplete references fail validation.

**Private material:** `private/values.json` inside the split directory is a restricted backing store,
not an eighth configuration overlay. A `{"$private":"v1"}` object references exactly one value.
Tokens, keys, credential-bearing URLs, other protected fields and opaque root extensions stay here.
`required` records the original root names so a truncated module cannot silently default them.
When changing an existing secret, preserve its ID. When adding a protected option, allocate a fresh
ID, set both sides offline, then validate. Unused IDs or duplicate use fail. Removing an originally
required key needs a deliberate inventory update. Never paste any file into logs, chats, CI or Git.
References are **not encryption**. Restrict Data and backups to the service account, including on
Windows. Export uses a 0700 staging root and 0600 files on Unix. Review custom nested extensions
before sharing even a redacted document. Never treat the modules as public sample files.

## Schemas, defaults and effective time

Run `./Adminbot --configuration-schema telegram` (or any of the other five settings stems) from a
trusted build to print the editor JSON Schema. It uses the CLR model, **not** private values.
Associate the schema with that file in your editor without inserting extra root properties.
It lists the actual known keys, typed structures, scalar defaults where public, and `x-apply` per
root key. The canonical spelling is camel case; older property casing still binds. An omitted
object uses its [typed initializer](../../Domain/AppConfig.cs), never a copy of a partially populated
example. Refer to [service-plans.schema.json](service-plans.schema.json) for the seventh file.
These are editing aids; the executable's combined validation is authoritative.

- Keep existing panel permissions, update callbacks and per-file edit serialization. Gateway
  switches write payments, phone/download write telegram, trial logging writes notifications,
  and the six sale/renewal flags write xui. The in-process control changes **only after** a
  successful atomic save. Restart for direct manual edits to these startup-seeded controls.
- Startup-bound options (including hydrated bots, routing, jobs and DB paths) need restart.
  Consumers of the live configuration root, such as administrator revocation checks, see
  accepted changes sooner; a change of layout always needs a restart.
- The live root checks metadata every two seconds and the catalog at quote time. Use atomic
  replacement with a new modification time. Stage multi-file edits offline: a poll is **not**
  a transaction across a series of independent operator saves. A malformed or unstable candidate
  leaves the previous complete snapshot active and emits a sanitized diagnostic. Initial failure
  blocks startup. If no valid version is available, correct the input before starting.
- Each service references an ordered array in `inboundGroups` through `inboundGroup`. Every
  unlimited plan has a `policy` in `planPolicies`. An empty policy retains the model defaults
  (ordinary owned visibility, tenant-visible, normal markup). To customize one plan, add a
  definition and redirect only that plan. A shared group never merges normal and unlimited
  identities. Both tenant role prices use one detached snapshot per quote. Prices remain whole
  toman. This does not change permissions, order admission, fulfillment, or reprice paid orders.

## Offline runbook and rollback

Use the service identity and the deployment's **actual working directory** (with its preserved
Data link), never a checkout containing examples. Keep maintenance exclusive of deploys and
panel edits. Do not run the host itself for these checks.

1. Back up both original files and shared state securely. First install and verify a split-aware
   binary in legacy mode. Keep a known-good split-aware rollback binary. Verify the current
   configuration without starting HTTP, Telegram, EF or any payment worker:
   `./Adminbot --configuration-check`.
2. Run `./Adminbot --configuration-export` once. It stages from the actual originals, validates
   and compares the expanded catalog and every setting except the locator, then publishes the
   directory by rename. It refuses an existing destination. On stale candidates, archive them
   securely outside the active path while still in legacy mode and export afresh.
3. Run `./Adminbot --configuration-compare` and review the candidate locally. A nonzero exit
   means **do not switch**. A new deployment or panel save can invalidate an earlier comparison.
4. **Separate, authorized maintenance only**: stop and fence the service, exclude concurrent
   writers and run `./Adminbot --configuration-activate`. It repeats parity validation and creates
   the marker by rename without overwriting an existing marker. Run `--configuration-check`,
   then `--release-preflight` on both binaries using the shared paths. Require
   `ConfigurationLayout=split-v1` and valid drain evidence before starting a single receiver.
   The automated activation controller rejects older binaries without this proof before stop.
5. Verify health and an owned and tenant quote. Preserve the two original files (also required
   by the deployment safety checks). Do not dual-write. If the cutover fails **before any new
   edits**, stop, verify parity, move only the marker into protected operator storage and validate
   legacy mode before restarting. After edits, roll back to a compatible binary **with the same
   split files**. Never remove the marker to silently discard new permissions, prices or credentials.
   Returning to legacy after divergence requires separate reconciliation and a fresh parity proof.
   Never rewind wallet or order databases as part of a configuration rollback.
