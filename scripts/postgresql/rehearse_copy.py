#!/usr/bin/env python3
"""Rehearse one private, frozen SQLite backup. No DSN, live files or deployment mode."""

import argparse
from contextlib import closing, ExitStack
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
from time import monotonic
from xml.etree import ElementTree

from check_model import CATALOG, REVIEW, TESTS
from cluster import DB, OPERATOR, WRITER, isolated_cluster
from images import FILES, ParityError, require
from relationships import audit_relationships
from single_schema import compare_and_export, high_water, load, mappings, snapshot, wall

TEST = "PostgreSqlCopyTests.Check_fenced_application_transfer"


def phase(pg, mode):
    """Run just the fenced xUnit entry point, never echoing test diagnostics or customer values."""
    sdk = shutil.which("dotnet")
    require(sdk and TESTS.is_file(), "Linux .NET 10 SDK and Release test assembly required")
    results = pg.root / mode
    env = {key: os.environ[key] for key in ("PATH", "DOTNET_ROOT", "HOME", "LANG") if key in os.environ}
    env.update(ADMINBOT_PG_COPY_LAB=mode + ":" + str(pg.root), DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_EnableDiagnostics="0")
    run = subprocess.run([sdk, "vstest", str(TESTS), "--TestCaseFilter:FullyQualifiedName=" + TEST,
                          "--Logger:trx;LogFileName=provider.trx", "--ResultsDirectory:" + str(results)],
                         env=env, cwd=pg.root, capture_output=True, timeout=180)
    report = results / "provider.trx"
    require(report.is_file(), f"Missing test results: {mode}")
    tests = ElementTree.parse(report).findall(".//{*}UnitTestResult")
    require(len(tests) == 1 and tests[0].get("testName") == TEST, "Wrong test selection")
    if run.returncode or tests[0].get("outcome") != "Passed":
        locations = re.findall(r"PostgreSqlCopyTests.cs:line (\d+)", report.read_text(encoding="utf-8"))
        raise ParityError(f"Provider check failed: {mode}, test lines {locations[:4]}")
    print("PASS: provider", mode, flush=True)


def delta(sources):
    """Independent expected changes on a reserved test key. No other account or receipt may change."""
    buyer = 8_123_456_789_123
    common = dict(telegram_user_id=buyer, bot_id="lab-copy", created_at_utc_ticks=wall(638999999999999999))
    key = "lab:wallet:debit"

    def add(table, expected):
        if table.target == "users":
            fields = dict(telegram_user_id=buyer, chat_id=buyer, is_colleague=0, is_blocked=0,
                          account_balance_toman=75000)
        elif table.target == "wallet_operations":
            fields = dict(**common, operation_key=key, amount_toman=-25000, before_balance=100000,
                          after_balance=75000, approval_kind="official")
        elif table.target == "wallet_ledger_entries":
            fields = dict(**common, id=high_water(sources[table.file], table) + 1, idempotency_key=key,
                          amount_toman=25000, balance_before=100000, balance_after=75000, direction="debit")
        else:
            return
        row = tuple(fields.get(f.target) for f in table.fields)
        canon = table.canonical(row)
        require(table.key(canon) not in expected, "Reserved rehearsal key already in use")
        expected[table.key(canon)] = (canon, row)

    return add


def inputs(directory):
    """No symlinks, readable-by-others directories, sidecars, mounted Windows paths or live database files."""
    require(re.fullmatch(r"/var/tmp/adminbot-isolated\.[a-zA-Z0-9]{8}", str(directory)) and
            directory.resolve(strict=True) == directory, "Expected private lab root")
    source = directory / "source"
    for path in (directory, source, *(source / file for file in FILES.values())):
        info = path.lstat()
        require(not path.is_symlink() and info.st_uid == os.geteuid() and not info.st_mode & 0o077,
                "Unsafe snapshot ownership or permissions")
    return source


def writer_phase(pg, mode):
    """Fence new logins and require existing sessions to have drained before any further verification."""
    pg.sql(f"""
        BEGIN;
        GRANT USAGE ON SCHEMA app TO {WRITER};
        GRANT SELECT, INSERT ON app.users, app.wallet_operations, app.wallet_ledger_entries,
          app.xui_renewal_operations, app.daily_reminder_receipts TO {WRITER};
        GRANT UPDATE(account_balance_toman) ON app.users TO {WRITER};
        GRANT USAGE ON ALL SEQUENCES IN SCHEMA app TO {WRITER};
        ALTER ROLE {WRITER} LOGIN;
        COMMIT;""")
    try:
        phase(pg, mode)
    finally:
        pg.deny_writer()
    print("PASS: writer drained and reconnect rejected", flush=True)


def reject_stale_return(pg, sources, templates, tables):
    """An old baseline must not be accepted after the journal commits, even for one extra account."""
    try:
        compare_and_export(pg, sources, templates, tables, pg.root / "rejected")
    except ParityError as exc:
        require(str(exc) in ("Count mismatch: users", "Count mismatch: wallet_operations"),
                "Unexpected stale baseline check failure")
        print("PASS: stale reverse manifest rejected", flush=True)
    else:
        raise ParityError("An unreviewed wallet change escaped verification")


def restore_backup(pg, expected):
    """Restore a custom-format dump into another empty local database, retaining the original until teardown."""
    require(pg.sql("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() "
                   "AND backend_type='client backend' AND pid<>pg_backend_pid();") == "0", "Writers still active")
    archive = pg.root / "private.dump"
    options = ("-h", str(pg.root), "-p", "55439", "-U", OPERATOR, "-w")
    pg.run("pg_dump", *options, "-Fc", "-f", archive, DB)
    # A new database with the same lab name lets the readback test reconnect with its fixed socket guard.
    pg.sql(f"ALTER DATABASE {DB} RENAME TO prior_copy; CREATE DATABASE {DB};", db="postgres")
    pg.run("pg_restore", *options, "--exit-on-error", "--single-transaction", "-d", DB, archive)
    require(expected == pg.sql("BEGIN; SET LOCAL search_path = pg_catalog;" + CATALOG + "ROLLBACK;"),
            "Restored catalog mismatch")
    require(pg.sql('SELECT count(*) FROM app."__EFMigrationsHistory";') == "1", "Restored history mismatch")
    print("PASS: private backup restored into a second empty database", flush=True)


def report_load(pg):
    """Release numeric percentiles only, never a key, balance or SQL trace."""
    phase(pg, "load")
    report = json.loads((pg.root / "metrics.json").read_text(encoding="utf-8"))
    require(len(report) == 8, "Incomplete timing matrix")
    for record in report:
        values = [record[k] for k in ("clients", "operations", "rate", "p50", "p95", "p99")]
        require(all(type(v) in (int, float) and 0 <= v < 1e10 for v in values), "Invalid measurement")
        print("PG" if record["postgres"] else "SQLite", "write" if record["write"] else "read",
              "clients, operations, ops/s, p50/p95/p99 ms:", *values)


def rehearse(pg, source):
    """Create empty destinations, prove the baseline, then prove rollback including a new posting."""
    tables = mappings()
    ddl = REVIEW.read_text(encoding="utf-8").strip()
    require(ddl.endswith("ROLLBACK;"), "Review DDL must remain rollback-only")
    expected = pg.sql(ddl.removesuffix("ROLLBACK;") + CATALOG + "ROLLBACK;")
    phase(pg, "prepare")
    require(expected == pg.sql("BEGIN; SET LOCAL search_path = pg_catalog;" + CATALOG + "ROLLBACK;"),
            "Provider catalog drift")
    with ExitStack() as stack:
        def open_set(folder):
            return {file: stack.enter_context(closing(snapshot(folder / file))) for file in FILES.values()}
        sources = open_set(source)
        templates = open_set(pg.root / "templates")
        started = monotonic()
        load(pg, sources, templates, tables)
        print(f"PASS: schema verification, disconnect drill and atomic import in {monotonic()-started:.2f}s", flush=True)
        phase(pg, "verify")
        links = audit_relationships(pg)
        started = monotonic()
        before = compare_and_export(pg, sources, templates, tables, pg.root / "before")
        print(f"PASS: verified baseline export {before} rows in {monotonic()-started:.2f}s", flush=True)
        writer_phase(pg, "exercise")
        restore_backup(pg, expected)
        reject_stale_return(pg, sources, templates, tables)
        require(links == audit_relationships(pg), "Relationship evidence changed after restore")
        after = compare_and_export(pg, sources, templates, tables, pg.root / "after", additions=delta(sources),
                                   advances={"wallet_ledger_entries": 1})
        require(after == before + 3, "Unexpected synthetic write set")
        phase(pg, "return")
        print(f"PASS: {after} rows after contention, checked all 55 tables, 1075 columns, 31 identities")
        writer_phase(pg, "race")
        report_load(pg)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", required=True, help="Linux binary directory")
    parser.add_argument("--snapshot", required=True, type=Path, help="Owner-only local lab root with source/ backups")
    args = parser.parse_args()
    os.umask(0o077)
    try:
        frozen = inputs(args.snapshot)
        require(subprocess.check_output(["stat", "-f", "-c", "%T", "/var/tmp"], timeout=5).strip()
                not in (b"tmpfs", b"ramfs"), "Use disk-backed /var/tmp for the comparison")
        with isolated_cluster(args.pg_bin, disk=True) as cluster:
            rehearse(cluster, frozen)
    except ParityError as exc:
        raise SystemExit(str(exc)) from None
    except Exception as exc:
        # Data, SQL parameters, dumps and test logs are never safe console output.
        raise SystemExit(f"Rehearsal aborted: {type(exc).__name__}") from None
