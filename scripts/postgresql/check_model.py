#!/usr/bin/env python3
"""Run the PostgreSQL EF migration and compare its catalog with the reviewed single-schema model."""

import argparse
import os
from pathlib import Path
import shutil
import subprocess
from xml.etree import ElementTree

from cluster import isolated_cluster
from images import require

ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / "Adminbot.Tests/bin/Release/net10.0/Adminbot.Tests.dll"
REVIEW = ROOT / "docs/architecture/postgresql/schema.sql"
TEST = "PostgreSqlPersistenceTests.Initial_migration_is_independent_and_preserves_claims_after_restart"

# Ignore physical order, sequence names and EF-generated constraint names. The index key order,
# partial predicates, FK delete actions, all column defaults and case-sensitive collations must match.
CATALOG = """
WITH tables AS (
  SELECT oid, relname FROM pg_class
  WHERE relnamespace = 'app'::regnamespace AND relkind = 'r'
    AND relname <> '__EFMigrationsHistory'
)
SELECT 'column', t.relname, a.attname, format_type(a.atttypid, a.atttypmod),
       a.attnotnull, a.attidentity::text, col.collname, pg_get_expr(d.adbin, d.adrelid)
FROM tables t
JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum > 0 AND NOT a.attisdropped
LEFT JOIN pg_collation col ON a.attcollation = col.oid
LEFT JOIN pg_attrdef d ON d.adrelid = t.oid AND d.adnum = a.attnum
UNION ALL
SELECT 'index', t.relname, CASE WHEN i.indisprimary THEN 'PK' ELSE c.relname END,
       split_part(pg_get_indexdef(i.indexrelid), ' ON ', 2), i.indisunique, NULL, NULL, NULL
FROM tables t JOIN pg_index i ON i.indrelid = t.oid JOIN pg_class c ON c.oid = i.indexrelid
UNION ALL
SELECT 'constraint', t.relname, k.contype::text, pg_get_constraintdef(k.oid),
       k.convalidated, NULL, NULL, NULL
FROM tables t JOIN pg_constraint k ON k.conrelid = t.oid WHERE k.contype IN ('c', 'f')
ORDER BY 1, 2, 3, 4;
"""


def check(pg):
    """No DSN or existing data accepted: pass only the runner's single-use Unix socket to xUnit."""
    sdk = shutil.which("dotnet")
    require(sdk and TESTS.is_file(), "Install the Linux .NET 10 SDK and build Adminbot.sln in Release first")
    ddl = REVIEW.read_text(encoding="utf-8").strip()
    require(ddl.endswith("ROLLBACK;"), "The reviewed fixture must remain rollback-only")
    expected = pg.sql(ddl.removesuffix("ROLLBACK;") + CATALOG + "ROLLBACK;")
    require(pg.sql("SELECT to_regnamespace('app') IS NULL;") == "t", "Review schema was not rolled back")

    results = pg.root / "test-results"
    env = {key: value for key, value in os.environ.items() if not key.startswith("PG")}
    env["ADMINBOT_PG_MODEL_LAB"] = str(pg.root)
    subprocess.run([sdk, "vstest", str(TESTS), "--TestCaseFilter:FullyQualifiedName=" + TEST,
                    "--Logger:trx;LogFileName=provider.trx", "--ResultsDirectory:" + str(results)],
                   env=env, cwd=ROOT, check=True, timeout=150)
    tests = ElementTree.parse(results / "provider.trx").findall(".//{*}UnitTestResult")
    require(len(tests) == 1 and tests[0].get("testName") == TEST and tests[0].get("outcome") == "Passed",
            "Missing or skipped PostgreSQL provider test")
    require(pg.sql('SELECT count(*) FROM app."__EFMigrationsHistory";') == "1", "Unexpected provider history")
    require(pg.sql("SELECT count(*) FROM app.bot_user_states;") == "2", "Live provider checks did not finish")
    actual = pg.sql("BEGIN; SET LOCAL search_path = pg_catalog;" + CATALOG + "ROLLBACK;")
    if actual != expected:
        diff = sorted(set(actual.splitlines()) ^ set(expected.splitlines()))
        raise RuntimeError(f"PostgreSQL model differs from the reviewed catalog: {diff[:6]}")
    print("PASS: PostgreSQL", pg.sql("SHOW server_version;"), "EF migration, restart, concurrency and catalog parity")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", help="Linux PostgreSQL server binary directory, not a database directory")
    with isolated_cluster(parser.parse_args().pg_bin) as cluster:
        check(cluster)
