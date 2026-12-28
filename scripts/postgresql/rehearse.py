#!/usr/bin/env python3
"""Exercise both directions of an offline SQLite/PostgreSQL cutover with disposable synthetic data."""

import argparse
import os
from pathlib import Path
import shutil
import sys
import subprocess
import tempfile
from xml.etree import ElementTree

from images import require

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TESTS = ROOT / "Adminbot.Tests"
ASSEMBLY = TESTS / "bin/Release/net10.0"
TEST = "ConcurrencyTests.PostgreSql_handover_preserves_synthetic_receipts_and_claims"


def fixture(root, mode):
    """The locked test never accepts a database path, only a disposable child name."""
    sdk = shutil.which("dotnet")
    require(sdk, "Missing .NET SDK")
    with tempfile.TemporaryDirectory(dir=ASSEMBLY, prefix="handover-result-") as output:
        report = Path(output) / "check.trx"
        subprocess.run([sdk, "test", "Adminbot.Tests/Adminbot.Tests.csproj", "-c", "Release", "--no-build",
                        "--filter", f"FullyQualifiedName={TEST}", "--environment",
                        f"ADMINBOT_PG_HANDOVER={mode}:{root.name}", "--logger", "trx;LogFileName=check.trx",
                        "--results-directory", str(report.parent.relative_to(ROOT))],
                       cwd=ROOT, check=True, timeout=150)
        # The test runner can exit zero with no matching tests.
        results = ElementTree.parse(report).findall(".//{*}UnitTestResult")
        require(len(results) == 1 and results[0].get("outcome") == "Passed"
                and results[0].get("testName") == TEST, "Missing or skipped fixture verification")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", help="Linux PostgreSQL server binary directory, not a data directory")
    parser.add_argument("--wsl", help="WSL distribution for the database half when running .NET on Windows")
    args = parser.parse_args()
    require((os.name == "nt") == bool(args.wsl), "Supply --wsl with a distribution only on Windows")
    require((ASSEMBLY / "Adminbot.Tests.dll").is_file(), "Build the solution in Release first")
    python = ["wsl.exe", "-d", args.wsl, "--", "python3"] if args.wsl else [sys.executable]
    with tempfile.TemporaryDirectory(prefix="handover-", dir=ASSEMBLY) as temp:
        root = Path(temp)
        fixture(root, "seed")
        cmd = [*python, "-B", "scripts/postgresql/cutover.py", root.name]
        if args.pg_bin:
            cmd.extend(["--pg-bin", args.pg_bin])
        subprocess.run(cmd, cwd=ROOT, check=True)
        fixture(root, "return")
        print("PASS: fenced writers, rollback on interruption, 8 requests, 1 new receipt, "
              "balance 900000 -> 875000, reverse export and application replay verified.")
