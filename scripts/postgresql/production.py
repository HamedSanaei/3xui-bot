#!/usr/bin/env python3
"""One supervised, local-only handover. Never imported by the service or automatic deployment."""
import argparse
from contextlib import ExitStack, closing
import fcntl
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import sqlite3
import subprocess
import sys
import tempfile

from images import FILES, ParityError, require
from relationships import audit_relationships
from single_schema import compare_and_export, load, mappings, snapshot, healthy
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from activate_release import Activation, run, stop_seconds

ROOT = Path("/root/vpnetiran")
PASS = Path("/etc/adminbot/postgresql.pgpass")
BIN = Path("/usr/lib/postgresql/18/bin")
SOCKET = "/var/run/postgresql"
BACKUPS = Path("/root/adminbot-handover")
FENCE = "postgresql.active"
ENV = {"PATH": "/usr/bin:/bin", "LC_ALL": "C.UTF-8", "PGCONNECT_TIMEOUT": "5",
       "PGCLIENTENCODING": "UTF8", "PGOPTIONS": "-c lock_timeout=5s -c statement_timeout=120s"}
ROLES = ("adminbot_owner", "adminbot_runtime", "adminbot_backup")


class Local:
    """Local postgres operator over peer authentication. No DSN or remote host input."""
    prefix = ["/usr/sbin/runuser", "-u", "postgres", "--"]
    socket = ["-h", SOCKET, "-p", "5432", "-U", "postgres", "-w"]
    application = ["-h", "127.0.0.1", "-p", "5432"]
    database = "adminbot"

    def execute(self, binary, args, payload=b""):
        result = subprocess.run([*self.prefix, BIN / binary, *self.socket, *args],
                                input=payload, capture_output=True, cwd="/", env=ENV,
                                start_new_session=True, timeout=240)
        require(result.returncode == 0, binary + " failed; inspect locally before any further action")
        return result.stdout

    def copy(self, sql):
        return self.execute("psql", ["-XqAt", "-v", "ON_ERROR_STOP=1", "-d", self.database],
                            sql.encode()).decode()

    def sql(self, sql):
        return self.copy(sql).strip()

    def password(self, role, value):
        # psql's \password encrypts locally; no password in argv, server statements or command output.
        self.execute("psql", ["-XqAt", "-v", "ON_ERROR_STOP=1", "-d", "postgres",
                              "-c", "SET password_encryption='scram-sha-256'", "-c", "\\password " + role],
                     (value + "\n" + value + "\n").encode())

    def fenced(self):
        require(self.sql("""SELECT current_database()='adminbot'
            AND (SELECT count(*)=3 AND bool_and(NOT rolcanlogin AND NOT rolsuper AND NOT rolbypassrls)
                 FROM pg_roles WHERE rolname IN ('adminbot_owner','adminbot_runtime','adminbot_backup'))
            AND NOT EXISTS (SELECT FROM pg_stat_activity WHERE datname=current_database()
                AND backend_type='client backend' AND pid<>pg_backend_pid())
            AND NOT EXISTS (SELECT FROM pg_prepared_xacts WHERE database=current_database());""") == "t",
                "Storage is not fenced")


def initialize(pg, folder, passfile):
    """Exclusive first provisioning. No IF NOT EXISTS, role reuse, global settings or automatic rerun."""
    pg.database = "postgres"
    require(not passfile.exists() and not passfile.is_symlink() and pg.sql("""
        SELECT current_setting('server_version_num')::int BETWEEN 180000 AND 189999
          AND NOT EXISTS (SELECT FROM pg_database WHERE datname IN ('adminbot','adminbot_verification'))
          AND NOT EXISTS (SELECT FROM pg_roles WHERE rolname IN
             ('adminbot_owner','adminbot_runtime','adminbot_backup'));""") == "t", "Not a fresh target")
    pg.sql("""
        BEGIN;
        CREATE ROLE adminbot_owner NOLOGIN;
        CREATE ROLE adminbot_runtime NOLOGIN CONNECTION LIMIT 68;
        CREATE ROLE adminbot_backup NOLOGIN CONNECTION LIMIT 2;
        COMMIT;
        CREATE DATABASE adminbot OWNER adminbot_owner TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C';
        REVOKE ALL ON DATABASE adminbot FROM PUBLIC;
        GRANT CONNECT ON DATABASE adminbot TO adminbot_runtime,adminbot_backup;
    """)
    pg.database = "adminbot"
    pg.sql("SET ROLE adminbot_owner;\n" + (folder / "app.sql").read_text(encoding="utf-8-sig"))
    pg.sql("""
        REVOKE CREATE ON SCHEMA public FROM PUBLIC;
        GRANT USAGE ON SCHEMA app TO adminbot_runtime,adminbot_backup;
        GRANT SELECT ON ALL TABLES IN SCHEMA app TO adminbot_runtime,adminbot_backup;
        GRANT INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA app TO adminbot_runtime;
        REVOKE INSERT, UPDATE, DELETE ON app."__EFMigrationsHistory" FROM adminbot_runtime;
        GRANT SELECT ON ALL SEQUENCES IN SCHEMA app TO adminbot_backup;
        GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA app TO adminbot_runtime;
    """)
    pg.fenced()
    with passfile.open("x", encoding="ascii") as out:
        os.fchmod(out.fileno(), 0o600)
        for role in ROLES[1:]:
            password = secrets.token_hex(32)
            pg.password(role, password)
            out.write(f"127.0.0.1:5432:adminbot:{role}:{password}\n")
        out.flush()
        os.fsync(out.fileno())
    require(pg.sql("""SELECT count(*) FROM pg_authid WHERE rolname IN ('adminbot_runtime','adminbot_backup')
                    AND rolpassword LIKE 'SCRAM-SHA-256$%';""") == "2", "Incomplete role credentials")


def check_access(pg, passfile):
    """Prove both loopback logins on the still-empty target, then disable them before import."""
    pg.fenced()
    require(all(pg.sql(f"SELECT NOT EXISTS (SELECT FROM app.{t.target});") == "t"
                for t in mappings()), "Not an empty target")
    try:
        pg.sql("BEGIN; ALTER ROLE adminbot_runtime LOGIN; ALTER ROLE adminbot_backup LOGIN; COMMIT;")
        for role in ROLES[1:]:
            probe = subprocess.run([BIN / "psql", *pg.application, "-U", role,
                                    "-d", "adminbot", "-XqAtw", "-v", "ON_ERROR_STOP=1",
                                    "-c", "SELECT current_user FROM app.\"__EFMigrationsHistory\" LIMIT 1;"],
                                   env=dict(ENV, PGPASSFILE=str(passfile)), capture_output=True, timeout=15)
            require(probe.returncode == 0 and probe.stdout.strip() == role.encode(), "Login probe failed")
    finally:
        pg.sql("BEGIN; ALTER ROLE adminbot_runtime NOLOGIN; ALTER ROLE adminbot_backup NOLOGIN; COMMIT;")
    pg.fenced()


def select_server(raw):
    """Insert one field without serializing or reformatting the installation's other settings."""
    def unique(items):
        require(len({key.casefold() for key, _ in items}) == len(items), "Duplicate configuration key")
        return dict(items)
    original = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(original, dict) and original and "database" not in {k.casefold() for k in original},
            "Expected first legacy transition; explicit provider needs manual review")
    start = raw.index(b"{") + 1
    edited = raw[:start] + b'\n  "database": {"provider": "PostgreSQL"},' + raw[start:]
    require(json.loads(edited) == dict(original, database={"provider":"PostgreSQL"}), "Unexpected JSON edit")
    return edited


def freeze(data, source):
    """Copy all three journals including committed WAL frames after all service writers have drained."""
    source.mkdir(mode=0o700)
    for file in FILES.values():
        path = data / file
        require(path.is_file() and not path.is_symlink() and path.stat().st_size > 0, "Unknown source")
        with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db, \
                closing(sqlite3.connect(source / file)) as target:
            db.backup(target)
            healthy(target)


def stores(stack, folder):
    return {file: stack.enter_context(closing(snapshot(folder / file))) for file in FILES.values()}


def transfer(pg, run_dir, templates, reverse=False):
    """No active client sessions; no credential or workflow mutations by application code."""
    pg.fenced()
    tables = mappings()
    with ExitStack() as stack:
        schemas = stores(stack, templates)
        sources = stores(stack, run_dir / "source")
        if not reverse:
            load(pg, sources, schemas, tables, rehearsal=False)
        require(not audit_relationships(pg), "Review logical relationships before enabling a writer")
        exported = run_dir / "export"
        count = compare_and_export(pg, sources, schemas, tables, exported, latest=reverse)
        if reverse:
            require(compare_and_export(pg, stores(stack, exported), schemas, tables,
                                       run_dir / "checked") == count, "Return verification failed")
        pg.fenced()
        print("Verified rows:", count, flush=True)


def prove_dump(pg, work, templates):
    """Restore the exact read-only role's custom archive into a never-used database; no live replacement."""
    pg.fenced()
    dump = pg.execute("pg_dump", ["--role=adminbot_backup", "-Fc", "-n", "app", "--no-acl", "-d", "adminbot"])
    require(dump.startswith(b"PGDMP"), "Invalid archive")
    with (work / "adminbot.dump").open("xb") as out:
        out.write(dump)
        out.flush()
        os.fsync(out.fileno())
    pg.sql("""CREATE DATABASE adminbot_verification TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C'
                ALLOW_CONNECTIONS false;
              REVOKE ALL ON DATABASE adminbot_verification FROM PUBLIC;
              ALTER DATABASE adminbot_verification ALLOW_CONNECTIONS true;""")
    history = 'SELECT * FROM app."__EFMigrationsHistory" ORDER BY 1;'
    original = pg.sql(history)
    pg.database = "adminbot_verification"
    pg.execute("pg_restore", ["--exit-on-error", "--no-owner", "--no-acl", "--single-transaction",
                              "-d", pg.database], dump)
    with ExitStack() as stack:
        compare_and_export(pg, stores(stack, work / "source"), stores(stack, templates), mappings(),
                           work / "from-dump")
    require(original and original == pg.sql(history), "History mismatch")
    pg.database = "adminbot"
    pg.sql("ALTER DATABASE adminbot_verification ALLOW_CONNECTIONS false;")
    pg.fenced()
    print("Verified custom archive restored into isolated database", flush=True)


def install(path, payload):
    """Persist the fence or exact JSON change with an atomic sibling rename."""
    temporary = path.with_name("." + path.name + "-" + secrets.token_hex(12))
    with temporary.open("xb") as out:
        out.write(payload)
        out.flush()
        os.fsync(out.fileno())
    os.replace(temporary, path)
    descriptor = os.open(path.parent, os.O_DIRECTORY)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def guard(host):
    """Reuse the deployment seal, PID-bound readiness and drain budget on the exact approved binary."""
    host.verify_previous()
    require(f"path={host.current}/Adminbot ;" in host.prop("ExecStart")
            and host.prop("WorkingDirectory") == str(host.current)
            and host.prop("KillMode") in ("mixed", "control-group"), "Unexpected service unit")
    limit = stop_seconds(host.prop("TimeoutStopUSec"))
    require(host.config(host.previous) + 5 <= limit <= 720, "Unsafe drain budget")
    host.stop_budget = limit + 15
    identity = host.identity(host.previous)
    host.ready(host.previous, identity)
    return identity


def startup(host, identity):
    try:
        host.start(host.previous, identity)
    except BaseException:
        # Once a server writer may have run, never boot a stale SQLite snapshot automatically.
        host.stop()
        raise


def supervised(action, sha):
    """The service stays on the same release. Only a separately approved operator invokes this command."""
    require(os.geteuid() == 0 and re.fullmatch("[0-9a-f]{40}", sha), "Expected approved release SHA")
    host = Activation(ROOT, "manual-only", "vpnetiranbot.service", "")
    require(host.previous.name.startswith(sha + "-") and (host.previous / "Adminbot").is_file(),
            "Wrong release")
    data = host.data
    path = data / "configuration.json"
    marker = data / FENCE
    require(not path.is_symlink() and not (data / "configuration.mode").exists()
            and not marker.is_symlink() and marker.exists() == (action == "export"),
            "Unexpected configuration layout")
    original = path.read_bytes()
    selection = None if action == "export" else select_server(original)
    old = guard(host)
    BACKUPS.mkdir(mode=0o700, exist_ok=True)
    require(BACKUPS.resolve() == BACKUPS and BACKUPS.stat().st_uid == 0 and not BACKUPS.stat().st_mode & 0o077,
            "Unsafe working directory")
    require(shutil.disk_usage(BACKUPS).free > 2 * 1024**3, "Not enough disk headroom")
    work = Path(tempfile.mkdtemp(prefix="run-", dir=BACKUPS))
    print("Private evidence directory:", work, flush=True)
    templates = work / "templates"
    run(host.previous / "Adminbot", "--release-storage-kit", templates, cwd=work, timeout=180)
    pg = Local()
    if action == "prepare":
        PASS.parent.mkdir(mode=0o700, exist_ok=True)
        require(PASS.parent.resolve() == PASS.parent and PASS.parent.stat().st_uid == 0
                and not PASS.parent.stat().st_mode & 0o022, "Unsafe passfile parent")
        initialize(pg, templates, PASS)
        print("Prepared empty schema; both new logins are disabled. SQLite still serves.")
        return
    require(PASS.is_file() and not PASS.is_symlink() and PASS.stat().st_uid == 0
            and PASS.stat().st_mode & 0o777 == 0o600, "Unsafe passfile")
    if action == "switch":
        check_access(pg, PASS)
        require(pg.sql("SELECT count(*) FROM pg_database WHERE datname='adminbot_verification';") == "0",
                "Verification target exists")
    require(host.identity(host.previous) == old and host.current.resolve() == host.previous,
            "Changed release")
    host.stop()
    if action == "export":
        pg.sql("BEGIN; ALTER ROLE adminbot_runtime NOLOGIN; ALTER ROLE adminbot_backup NOLOGIN; COMMIT;")
        pg.fenced()
        freeze(data, work / "source")
        transfer(pg, work, templates, reverse=True)
        print("Stopped and fenced. Export verified. No live files were replaced.")
        return
    try:
        with ExitStack() as locks:
            # Keep out a manually launched file writer even after systemd has completely stopped.
            for file in ("users.db.host.lock", "credentials.db.host.lock", ".server-writer.lock"):
                lease = locks.enter_context((data / file).open("a"))
                fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
            require(host.prop("MainPID") == "0" and path.read_bytes() == original, "Unexpected writer or settings")
            shutil.copytree(data, work / "Data", symlinks=True)
            freeze(data, work / "source")
            transfer(pg, work, templates)
            prove_dump(pg, work, templates)
            require(path.read_bytes() == original and host.prop("MainPID") == "0", "Writer or configuration changed")
            install(marker, b"app\n")
            install(path, selection)
            pg.sql("BEGIN; ALTER ROLE adminbot_backup LOGIN; ALTER ROLE adminbot_runtime LOGIN; COMMIT;")
            new = host.identity(host.previous)
            require(new.split()[3].startswith("pg1-"), "Unexpected server identity")
    except BaseException:
        if not marker.exists() and path.read_bytes() == original and host.identity(host.previous) == old:
            startup(host, old)
        raise
    startup(host, new)
    print("Server storage ready; inspect service health and verify scheduled archive delivery.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["prepare", "switch", "export"])
    parser.add_argument("--approved-release", required=True)
    args = parser.parse_args()
    os.umask(0o077)
    try:
        with open("/var/lock/vpnetiran-deploy.lock", "a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            supervised(args.action, args.approved_release)
    except Exception as exc:
        reason = str(exc) if type(exc) is ParityError else type(exc).__name__
        raise SystemExit(f"Handover halted: {reason}. Inspect service and fence. Never blindly rerun.") from None
