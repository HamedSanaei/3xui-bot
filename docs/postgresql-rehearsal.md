# PostgreSQL handover lab (phase 16)

This is the separately approved, **synthetic-only** experiment in [ADR 005](decisions/ADR-005-database-strategy.md).
The deployed provider remains SQLite. There is no host flag, production importer, data-directory argument,
connection string, provider credential, server installation, dual write or deployment step here.

This lab still uses three schemas. The accepted [production design](decisions/ADR-013-postgresql-single-schema.md)
uses only `app`. Passing this lab does not verify that model, its name mappings or its migrations.

## Run

Use a fresh working copy, the pinned .NET SDK and Python 3.11+ with the standard library.
PostgreSQL server tools (`initdb`, `pg_ctl`, `psql`) must be installed on Linux. Run as a normal user.
No database service has to be running. From the repository root:

```sh
dotnet restore Adminbot.sln
dotnet build Adminbot.sln -c Release --no-restore
python3 -B scripts/postgresql/rehearse.py
```

Use `--pg-bin /usr/lib/postgresql/16/bin` or `--pg-bin /usr/lib/postgresql/18/bin` to select an
installed version instead of `pg_config --bindir`. On Windows, run the .NET steps in PowerShell and
`python -B scripts/postgresql/rehearse.py --wsl Ubuntu`. The Windows SDK runs on Windows; the
database process runs in the named Linux distribution. Both must see the same checkout. The runner
invokes the existing `PostgreSqlHandoverTests.cs` scenario twice and checks each TRX, including
the test name and count. A normal unit-test run only exercises the SQLite part.

## Evidence and stop conditions

1. Migrate empty disposable files with the real EF contexts and log outbox. Seed a global wallet,
   two bot-scoped conversations, a paid credit awaiting notification, an ambiguous tenant invoice,
   a two-item partially successful purchase, a manual renewal lock, both running and queued
   updates, a log containing RTL, emoji and control characters, and backup state. SQLite online
   backups include any committed WAL pages. No application workers or outbound integrations start.
2. The source fixture process exits. Acquire both host sidecars and reserve **all three** database
   writers with `BEGIN IMMEDIATE`. Prove contenders fail. This is a cold handover: simultaneous file
   copies of active databases cannot establish a shared point in time. Keep source writers fenced
   until the direction of recovery has been decided.
3. Start a new private cluster under Linux `/tmp`, without TCP, under a fresh mode-0700 directory.
   Load one database with schemas `wallet` (credentials), `workflow` (users) and `operations`
   (log outbox). Map INTEGER to signed bigint and preserve TEXT verbatim, including EF decimal
   and timestamp encodings. Keep original migration histories, primary and composite keys,
   FK actions, defaults, checks and partial unique indexes. Restore identity high-water marks
   from `sqlite_sequence`, not `MAX(id)`. Unsupported column types or constraints stop the lab.
4. Before enabling the limited order writer, compare inventory, counts, exact row multisets and
   identity counters. Prove duplicate receipt and ledger keys, orphan items, parent removal and a
   second backup key are rejected. In independent rolled-back transactions change a receipt,
   change a queue claim and remove a notification. Each mismatch must be detected.
5. Interrupt a transaction between the balance update and the receipt. Confirm no change. Send
   eight requests for the same sealed order using up to four database clients. Only the first item
   has proof of creation. Exactly one 25,000-toman debit, one ledger row, one funding marker and
   a balance change from 900,000 to 875,000 are allowed. The SQL fixture models only this order;
   it is not a second production pricing or settlement implementation.
6. Disable new logins, require existing writer sessions to drain and prove a new login is rejected.
   Compare the result against an independently constructed expected image. The original source
   must still match its frozen baseline. Export the **post-write** image into three *new* SQLite
   files using the old DDL. Validate integrity, foreign keys, values and sequence parity again.
   The application must find both old and new receipts, reject different debit terms and preserve
   the restored balance on replay. Exit nonzero on any failure; the runner stops the disposable
   cluster and removes its temporary files.

## What this does not authorize

Before any live move, separately review the production provider and migration assembly, all SQL
dialect and isolation differences, workload and backup/restore sizing, credential handling, maintenance
window, old-process drain and a write fence valid on the actual hosts. The lab holds its small data set
in memory. It does not prove throughput or recoverability of live data. In particular, a prior SQLite
backup is **not** a valid rollback target after a PostgreSQL commit. Keep writers stopped on either
side of any mismatch; never use a second settlement, resend or a panel mutation to reconcile a copy.
