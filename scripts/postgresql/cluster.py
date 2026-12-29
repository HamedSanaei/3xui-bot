"""Private, short-lived PostgreSQL cluster used only by the handover experiment."""

from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from images import require


DB = "adminbot_lab"
WRITER = "order_writer"
OPERATOR = "lab_operator"


class Postgres:
    """Connect only to a newly initialized local socket in a private temporary directory."""

    def __init__(self, binaries, root):
        self.bin = binaries
        self.root = root
        self.data = root / "data"
        # No .pgpass, .psqlrc, services, shell, production URL or inherited PG* overrides.
        self.env = {"PATH": "/usr/bin:/bin", "HOME": str(root), "LC_ALL": "C.UTF-8", "PGCONNECT_TIMEOUT": "3",
                    "PGCLIENTENCODING": "UTF8", "PGOPTIONS": "-c statement_timeout=15000 -c lock_timeout=5000"}

    def run(self, command, *args, sql=None, error=None):
        result = subprocess.run([self.bin / command, *args], cwd=self.root, env=self.env,
                                capture_output=True, text=True, encoding="utf-8", input=sql, timeout=60)
        if error:
            reasons = error if isinstance(error, tuple) else (error,)
            require(result.returncode != 0 and any(reason in result.stderr for reason in reasons),
                    f"Expected rejection {error}: {command} exit={result.returncode} {result.stderr.splitlines()[:1]}")
        elif result.returncode:
            # Fixtures are synthetic. No rows or SQL contents are printed on a mismatch.
            raise RuntimeError(f"{command} failed: {result.stderr.splitlines()[:1]}")
        return result.stdout.rstrip("\n")

    def sql(self, statement, user=OPERATOR, db=DB, error=None):
        return self.run("psql", "-X", "-qAtw", "-h", str(self.root), "-p", "55439", "-U", user, "-d", db,
                        "-v", "ON_ERROR_STOP=1", "-v", "VERBOSITY=verbose", sql=statement, error=error)

    def start(self):
        self.run("initdb", "-D", self.data, "--no-locale", "--encoding=UTF8", "--username=" + OPERATOR,
                 "--auth-local=trust", "--auth-host=reject")
        # Root is a tempfile-generated name under /tmp, never an operator-supplied shell argument.
        options = (f"-p 55439 -c listen_addresses='' -c unix_socket_directories={self.root} "
                   "-c unix_socket_permissions=0700 -c idle_in_transaction_session_timeout=15000")
        self.run("pg_ctl", "-D", self.data, "-l", self.root / "server.log", "-o", options, "-w", "start")
        require(self.sql("SHOW data_directory;", db="postgres") == str(self.data), "Unexpected cluster")
        self.sql(f"CREATE DATABASE {DB}; CREATE ROLE {WRITER} NOLOGIN;", db="postgres")

    def allow_writer(self):
        self.sql(f"""
        BEGIN;
        GRANT USAGE ON SCHEMA wallet, workflow TO {WRITER};
        GRANT SELECT ON wallet."Users", wallet."WalletOperations", workflow."OwnedPurchaseOrders",
          workflow."OwnedPurchaseItems", workflow."WalletLedgerEntries" TO {WRITER};
        GRANT UPDATE ("AccountBalance") ON wallet."Users" TO {WRITER};
        GRANT UPDATE ("FundedAtUtc") ON workflow."OwnedPurchaseOrders" TO {WRITER};
        GRANT INSERT ON wallet."WalletOperations", workflow."WalletLedgerEntries" TO {WRITER};
        GRANT USAGE ON SEQUENCE workflow."WalletLedgerEntries_Id_seq" TO {WRITER};
        ALTER ROLE {WRITER} LOGIN;
        COMMIT;""")

    def deny_writer(self):
        # NOLOGIN blocks reconnects but does not end an in-flight transaction.
        # This rehearsal drains all synthetic clients first and refuses a hot export.
        self.sql(f"ALTER ROLE {WRITER} NOLOGIN;")
        active = self.sql(f"SELECT count(*) FROM pg_stat_activity WHERE usename='{WRITER}';")
        require(active == "0", "PostgreSQL writer must drain before rollback")
        self.sql("SELECT 1;", user=WRITER, error="is not permitted to log in")


@contextmanager
def isolated_cluster(bin_dir=None, *, disk=False):
    """Use a private ephemeral directory; the copy benchmark opts out of a tmpfs-backed /tmp."""
    require(os.geteuid() != 0, "Run the lab as a normal user")
    if not bin_dir:
        config = shutil.which("pg_config")
        require(config, "Install PostgreSQL server tools or specify --pg-bin")
        bin_dir = subprocess.check_output([config, "--bindir"], text=True, timeout=10).strip()
    binaries = Path(bin_dir).resolve(strict=True)
    for tool in ("initdb", "pg_ctl", "psql"):
        require((binaries / tool).is_file(), f"Missing PostgreSQL program: {tool}")
    with tempfile.TemporaryDirectory(prefix="adminbot-pg-", dir="/var/tmp" if disk else "/tmp") as directory:
        pg = Postgres(binaries, Path(directory))
        try:
            pg.start()
            yield pg
        finally:
            if (pg.data / "postmaster.pid").is_file():
                pg.run("pg_ctl", "-D", pg.data, "-m", "fast", "-w", "stop")
