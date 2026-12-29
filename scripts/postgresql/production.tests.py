#!/usr/bin/env python3
"""Exercise the operator path in a fresh PG18 cluster, never production systemd, TCP, or live Data."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
from cluster import OPERATOR, isolated_cluster
from images import FILES, ParityError, require
from production import BIN, Local, check_access, freeze, initialize, install, prove_dump, select_server, transfer
from rehearse_copy import inputs


def drill(cluster, host, source):
    root = cluster.root
    pg = Local()
    pg.database = "postgres"
    pg.prefix = []
    pg.socket = ["-h", str(root), "-p", "55439", "-U", OPERATOR, "-w"]
    pg.application = ["-h", str(root), "-p", "55439"]
    require(pg.sql("SHOW data_directory;") == str(cluster.data), "Unexpected lab cluster")
    config = root / "configuration.json"
    sample = b'{\n "unrelated": [true, "a"]\n}'
    install(config, select_server(sample))
    require(config.read_bytes().endswith(sample[1:]), "Settings changed")
    try:
        select_server(config.read_bytes())
    except ParityError:
        pass
    else:
        raise RuntimeError("Repeated transition accepted")
    templates = root / "templates"
    subprocess.run([host, "--release-storage-kit", templates], cwd=root, check=True,
                   capture_output=True, timeout=90)
    initialize(pg, templates, root / "pgpass")
    # Require actual SCRAM on this private socket for both app users. No TCP listeners or shared roles.
    auth = cluster.data / "pg_hba.conf"
    auth.write_text("local adminbot adminbot_runtime,adminbot_backup scram-sha-256\n" + auth.read_text())
    pg.sql("SELECT pg_reload_conf();")
    test_pass = root / "socket.pgpass"
    test_pass.write_text((root / "pgpass").read_text().replace("127.0.0.1:5432:", "*:55439:"))
    check_access(pg, test_pass)
    # Use a private duplicate, not live WAL or immutable source files, when exercising the backup call.
    staging = root / "staging"
    staging.mkdir()
    for file in FILES.values():
        shutil.copyfile((source or templates) / file, staging / file)
    freeze(staging, root / "source")
    transfer(pg, root, templates)
    prove_dump(pg, root, templates)
    require(pg.sql("""SELECT NOT has_table_privilege('adminbot_backup','app.users','UPDATE')
        AND has_table_privilege('adminbot_runtime','app.users','UPDATE')
        AND NOT has_table_privilege('adminbot_runtime','app."__EFMigrationsHistory"','INSERT');""") == "t",
        "Unexpected privileges")
    pg.sql("ALTER ROLE adminbot_runtime LOGIN;")
    try:
        pg.fenced()
    except ParityError:
        pass
    else:
        raise RuntimeError("Unfenced return accepted")
    pg.sql("ALTER ROLE adminbot_runtime NOLOGIN;")
    returning = root / "returning"
    returning.mkdir()
    freeze(staging, returning / "source")
    transfer(pg, returning, templates, reverse=True)
    print("PASS: kit, separated roles, frozen import, custom dump restore, login fence, verified return")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", type=Path)
    parser.add_argument("--snapshot", type=Path)
    args = parser.parse_args()
    os.umask(0o077)
    with isolated_cluster(BIN, disk=True) as cluster:
        drill(cluster, args.host.resolve(strict=True), inputs(args.snapshot) if args.snapshot else None)
