# PostgreSQL handover — single Linux host

The release and the database change are **separate**. Merge only after the
[owner approval and verification](../release-lifecycle.md). Let the verified binary serve on SQLite first.
Actions never provisions a database or transfers rows. Keep the application on one machine; do not
start a parallel host. Never edit provider settings through Telegram, CLI overrides or the environment.

## Startup and backups

- The validated JSON root (application module if split) accepts
  `"database":{"provider":"PostgreSQL","maximumPoolSize":12,"timeoutSeconds":5,"commandTimeoutSeconds":30}`.
  Omit the section for legacy SQLite or explicitly select `SQLite`. Pool cap 4–64 sessions,
  acquisition 2–30 seconds, command budget 5–120 seconds. One slot holds the advisory lease.
  The fixed server is 127.0.0.1:5432, database adminbot, schema app. No DSN or secret in JSON.
- `Data/postgresql.active` containing exactly `app` plus LF is a safety interlock, **not** an engine
  selector. Startup rejects a disagreement in either direction. Server history, grants, local writer
  exclusion and advisory ownership must pass before ingress. A two-second periodic probe with a
  two-second command budget requests nonzero host shutdown on lease loss. Never reacquire in place
  or replay an uncertain effect. A single systemd unit must stop and join the old process first.
- PostgreSQL uses the existing default owned bot and configured backup channel, never a requester or
  a historical tenant route. In that bot's private super-admin panel use `/pgbackup` for intervals
  of 1/3/6/12/24 hours, pause, immediate request and refresh. First default run: six hours after
  activation. Times displayed in Tehran; UTC timing and stale-button revision survive restarts in
  `Data/postgresql-backup.json`. Requests are handled by the one dispatcher, usually within one
  ten-second poll plus debounce. A manual request during pause does not re-enable periodic runs.
- Each run (including quiet days) coalesces outstanding payment backup intents, runs PostgreSQL 18
  `pg_dump -Fc -n app` as adminbot_backup and reads the whole stream through offline pg_restore.
  The temporary file is private and deleted on close. Only acknowledged Telegram delivery advances
  coverage. Unconfirmed attempts wait 15 minutes and may repeat a document, never a settlement.
  SQLite's existing backup pair is unchanged while it is active.
- A custom archive is **not encrypted**. Confirm the authorized channel has restricted membership,
  monitor size limits and verify downloads by restoring to an empty **isolated** database with
  `pg_restore --no-owner --no-acl --exit-on-error --single-transaction`. Check the migration journal,
  counts, sequence counters, open effects and wallet evidence. Reapply grants under the correct owner.
  Keep encrypted independent off-host backups of data, configuration and credentials; a dump does not
  include roles, passfile, service configuration or the schedule. Do not rely on Telegram alone.

## Rehearsal and first switch

1. As a non-root Linux user with PostgreSQL 18 and the published executable, run
   `python3 -B scripts/postgresql/production.tests.py /absolute/path/to/Adminbot` (add
   `--snapshot /var/tmp/adminbot-isolated.XXXXXXXX` for an approved private copy). Also run
   [both frozen-copy drills](design.md#frozen-copy-rehearsal). Tests use private sockets and
   synthetic transports, not production systemd or public endpoints.
2. Confirm a maintenance window, drain risky external work, verify an independent restorable backup
   and check disk, memory, swap, CPU, WAL, connection headroom, and the effective backup channel.
   Require a healthy sealed release in `/root/vpnetiran`, legacy JSON without a database section,
   default file paths and the existing PostgreSQL 18 cluster with peer operator access and local
   SCRAM. Do not change cluster-wide settings, reset other roles or restart a shared cluster.
   Use a root-private copy of the exact approved scripts and reviewed schema mapping outside releases.
   Never execute the review SQL. Use the **merged and deployed** full SHA, not the PR head.
3. With the release healthy on SQLite, run
   `python3 -B scripts/postgresql/production.py prepare --approved-release SHA`. Only a fresh target
   is accepted. The verified binary exports its EF migration and fresh SQLite templates offline.
   The operator creates adminbot_owner (no login), adminbot_runtime (DML, no history writes)
   and adminbot_backup (read only), initially disabled. The latter two use
   `/etc/adminbot/postgresql.pgpass` (root, 0600). No secrets in command arguments or stdout.
4. With operator approval and the service still running, run
   `python3 -B scripts/postgresql/production.py switch --approved-release SHA`.
   The deployment lock, unit, binary seal, receiver challenge and empty-target logins must pass.
   After systemd stop, local locks protect the final Data copy and consistent online backups of
   all three journals under a new private `/root/adminbot-handover/run-*` folder. Keep the original
   release and evidence. No concurrent operator/database jobs are allowed. One transaction imports
   all 55 tables and reseeds identities. Verify joins, reverse conversion and every field, restore
   the backup role's custom archive to the restricted adminbot_verification database, verify again,
   and close that database. No automatic removal or retry of an uncertain transfer.
5. Only then persist the fence and insert the database field without rewriting other JSON values.
   Enable logins, validate the new server contract, start once and require fresh PID-bound readiness
   with prior receivers. Request an immediate backup; verify delivery and restore. Watch for 48 hours:
   service restarts, receiver coverage, inbox age, connection waits, WAL/disk, memory, p95/p99 vs
   baseline, unsettled payments, wallet reconciliation, renewal claims and notification lag.
   Stop new work and inspect any divergence before continuing. Keep historical evidence private.

## Failure and return

On a pre-fence transfer failure the controller attempts to resume the unchanged SQLite release only
if the original configuration and history still match. Inspect partial objects; do not rerun blindly.
After the fence there is no automatic database downgrade. A failed readiness check requests stop.
Resolve server access or restore a proven server backup under supervision. Routine binary rollback
requires the same server contract, not just matching SQLite migrations.

If a return is approved while the server is healthy, `python3 -B scripts/postgresql/production.py
export --approved-release SHA` stops the service, disables application logins and leaves it stopped.
The old files are encoding/schema references only. The current server determines rows, deletions,
values and identity counters. Verify a second complete comparison, reconcile external effects and
review the new export before separately authorizing any replacement. Never use pre-switch files
to rewind post-switch writes. If the service is unhealthy or the mapping changed, keep it fenced
and conduct the return offline from a verified recovery copy. No automatic restore, refund or replay.
