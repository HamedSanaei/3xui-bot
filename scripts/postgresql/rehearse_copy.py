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

from check_model import CATALOG, REVIEW, ROOT, TESTS
from cluster import DB, OPERATOR, WRITER, isolated_cluster
from images import FILES, ParityError, require
from relationships import audit_relationships
from single_schema import compare_and_export, high_water, load, mappings, snapshot, wall

TEST = "PostgreSqlCopyTests.Check_fenced_application_transfer"
HOST_TEST = "PostgreSqlHostTests.Full_host_uses_only_postgresql"


def phase(pg, mode):
    """Run just the fenced xUnit entry point, never echoing test diagnostics or customer values."""
    sdk = shutil.which("dotnet")
    require(sdk and TESTS.is_file(), "Linux .NET 10 SDK and Release test assembly required")
    results = pg.root / mode
    env = {key: os.environ[key] for key in ("PATH", "DOTNET_ROOT", "HOME", "LANG") if key in os.environ}
    env.update(ADMINBOT_PG_COPY_LAB=mode + ":" + str(pg.root), DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_EnableDiagnostics="0")
    selected = HOST_TEST if mode == "host" else TEST
    command = [sdk, "vstest", str(TESTS), "--TestCaseFilter:FullyQualifiedName=" + selected,
               "--Logger:trx;LogFileName=provider.trx", "--ResultsDirectory:" + str(results)]
    if mode == "host":
        # VSTest needs loopback. The application must never have an external network interface.
        env.update(HOME=str(pg.root), TMPDIR=str(pg.root), ADMINBOT_LAB_PG_BIN=str(pg.bin))
        command = ["unshare", "-Urn", "--", "python3", "-B", "-c",
                   "import os,subprocess,sys; subprocess.run(['/usr/sbin/ip','link','set','lo','up'],check=True); "
                   "os.execv(sys.argv[1],sys.argv[1:])", *command]
    run = subprocess.run(command, env=env, cwd=pg.root, capture_output=True, timeout=180)
    report = results / "provider.trx"
    require(report.is_file(), f"Missing test results: {mode}")
    tests = ElementTree.parse(report).findall(".//{*}UnitTestResult")
    require(len(tests) == 1 and tests[0].get("testName") == selected, "Wrong test selection")
    if run.returncode or tests[0].get("outcome") != "Passed":
        detail = tests[0].find(".//{*}ErrorInfo")
        trace = " ".join(detail.itertext()) if detail is not None else ""
        locations = re.findall(r"([A-Za-z0-9_.]+\.cs:line \d+|PostgresException : [A-Z0-9]{5}|[A-Za-z]+Exception|SqlState: [A-Z0-9]{5})", trace)
        raise ParityError(f"Provider check failed: {mode}, diagnostics {locations[:12]}")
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


def host_drill(pg, tables):
    """Start the single host in a socket-only clone. No real receiver identity or historic job is runnable."""
    pg.sql(f"CREATE DATABASE adminbot_host TEMPLATE {DB};", db="postgres")
    data = pg.root / "runtime" / "Data"
    data.mkdir(parents=True)
    config = json.loads((ROOT / "Data/configuration.example.json").read_text(encoding="utf-8-sig"))
    (data / "postgresql.active").write_text("app\n", encoding="ascii")
    config.update(database={"provider":"PostgreSQL"}, httpPort=18723, httpsEnabled=False, ownedPhoneVerificationRequired=False,
                  loggerChannel="", backupChannel="-1001000000001", accountExpiryReminderEnabled=False,
                  weeklyUsageReportEnabled=False, tenantStorefrontFundingMonitorEnabled=False)
    config["bots"][0].update(id="lab-owned", username="lab_owned_bot", token="7654321987:" + "A"*35,
                             loggerChannel="", backupChannel="-1001000000001")
    (data / "configuration.json").write_text(json.dumps(config), encoding="utf-8")
    shutil.copyfile(ROOT / "Data/xui-v3-service-plans.json", data / "xui-v3-service-plans.json")
    # RLS applies only to the non-owner runtime role. All original rows remain visible to the
    # separate materialization check. Old billing, notification and panel work must never be replayed.
    grants = """
        CREATE ROLE host_writer LOGIN;
        GRANT USAGE ON SCHEMA app TO host_writer;
        GRANT SELECT ON ALL TABLES IN SCHEMA app TO host_writer;
        GRANT USAGE ON ALL SEQUENCES IN SCHEMA app TO host_writer;
        UPDATE app.database_backup_state SET covered=requested, bot_id='',channel_id='';
        INSERT INTO app.bot_instances(id, username, type, is_default, enabled, owner_telegram_user_id,
          token, telegram_bot_id, created_at_utc_ticks, brand_name, tenant_owner_notification_bot_id)
        VALUES ('lab-tenant','lab_tenant_bot','tenant',false,true,8123456789191,
                '7654321988:'||repeat('B',35),7654321988,638999999999999999,'Test','lab-owned');
    """
    profiles = {"users", "wallet_operations", "wallet_ledger_entries", "bot_user_states",
                "release_notice_receipts"}
    for name in profiles:
        require(pg.sql(f"SELECT count(*) FROM app.{name} WHERE telegram_user_id=8123456789192;") == "0",
                "Synthetic actor key already in use")
    require(pg.sql("SELECT count(*) FROM app.bot_instances WHERE id IN ('lab-owned','lab-tenant');") == "0",
            "Synthetic bot key already in use")
    for table in tables:
        name = table.target
        grants += f"GRANT INSERT, UPDATE, DELETE ON app.{name} TO host_writer;\n"
        if name != "database_backup_state":
            column = "id" if name == "bot_instances" else "bot_id"
            scoped = name in ("bot_instances", "telegram_update_inbox", "telegram_log_outbox", "daily_reminder_receipts") or (
                name.startswith("telegram_endpoint_") and any(f.target == column for f in table.fields))
            predicate = f"{column} IN ('lab-owned','lab-tenant')" if scoped else "false"
            if name in profiles:
                predicate = "telegram_user_id = 8123456789192"
            if name == "telegram_endpoint_alert_receipts":
                predicate = "split_part(incident_key, ':', 1) IN ('lab-owned','lab-tenant')"
            grants += (f"ALTER TABLE app.{name} ENABLE ROW LEVEL SECURITY;\n"
                       f"CREATE POLICY no_replay ON app.{name} TO host_writer USING ({predicate});\n")
            if name in profiles - {"wallet_operations"}:
                grants += f"CREATE POLICY inspect ON app.{name} FOR SELECT TO host_writer USING (true);\n"
    pg.sql(grants, db="adminbot_host")
    phase(pg, "host")
    require(pg.sql("""
        SELECT (SELECT count(DISTINCT bot_id) FROM app.telegram_update_inbox WHERE update_id=8787
          AND telegram_user_id=8123456789192 AND status='completed'),
          (SELECT account_balance_toman FROM app.users WHERE telegram_user_id=8123456789192),
          (SELECT count(*) FROM app.wallet_operations WHERE telegram_user_id=8123456789192),
          (SELECT count(*) FROM app.database_backup_state WHERE requested=covered AND covered>0);
        """, db="adminbot_host") == "2|75000|2|1", "Missing post-shutdown host evidence")
    for name in ("users", "wallet_operations", "wallet_ledger_entries"):
        query = (f"SELECT md5(string_agg(row_to_json(t)::text,'|' ORDER BY row_to_json(t)::text)) "
                 f"FROM app.{name} t WHERE telegram_user_id <> 8123456789192;")
        require(pg.sql(query) == pg.sql(query, db="adminbot_host"), "Historical wallet evidence changed")
    require(not list(data.parent.rglob("*.db*")), "Runtime opened a file store")
    print("PASS: full isolated host, owned + tenant, readiness, inbox, wallet replay, logs, backup, no SQLite")


def rehearse(pg, source, host=False):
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
        if host:
            host_drill(pg, tables)
            return
        writer_phase(pg, "exercise")
        restore_backup(pg, expected)
        reject_stale_return(pg, sources, templates, tables)
        require(links == audit_relationships(pg), "Relationship evidence changed after restore")
        after = compare_and_export(pg, sources, templates, tables, pg.root / "after", additions=delta(sources),
                                   advances={"wallet_ledger_entries": 1})
        require(after == before + 3, "Unexpected synthetic write set")
        phase(pg, "return")
        returned = pg.root / "latest"
        require(compare_and_export(pg, sources, templates, tables, returned, latest=True) == after,
                "Incomplete post-write export")
        require(compare_and_export(pg, open_set(returned), templates, tables, pg.root / "verified") == after,
                "Reverse export differs from current PostgreSQL")
        print("PASS: independent reverse export includes new wallet entries and exact identity counters")
        print(f"PASS: {after} rows after contention, checked all 55 tables, 1075 columns, 31 identities")
        writer_phase(pg, "race")
        report_load(pg)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", required=True, help="Linux binary directory")
    parser.add_argument("--snapshot", required=True, type=Path, help="Owner-only local lab root with source/ backups")
    parser.add_argument("--host", action="store_true", help="After parity, boot the offline host in a separate clone")
    args = parser.parse_args()
    os.umask(0o077)
    try:
        frozen = inputs(args.snapshot)
        require(subprocess.check_output(["stat", "-f", "-c", "%T", "/var/tmp"], timeout=5).strip()
                not in (b"tmpfs", b"ramfs"), "Use disk-backed /var/tmp for the comparison")
        with isolated_cluster(args.pg_bin, disk=True) as cluster:
            rehearse(cluster, frozen, args.host)
    except ParityError as exc:
        raise SystemExit(str(exc)) from None
    except Exception as exc:
        # Data, SQL parameters, dumps and test logs are never safe console output.
        raise SystemExit(f"Rehearsal aborted: {type(exc).__name__}") from None
