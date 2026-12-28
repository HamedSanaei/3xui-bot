"""Probe only the offline CLI in a private, synthetic Data tree; never serve real configured bots."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def probe(binary, root, *args, valid=True):
    """Never echo config values, exception text or this fixture's canary, even on failure."""
    env = {key: os.environ[key] for key in ("PATH", "DOTNET_ROOT", "LANG") if key in os.environ}
    result = subprocess.run([binary, *args], cwd=root, env=env, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=40)
    require((result.returncode == 0) == valid, f"unexpected exit for {args[0]}")
    require(b"offline-fixture-canary" not in result.stdout, "private fixture data printed")
    require(not list(root.rglob("*.db*")), "offline command opened a database or acquired a writer lease")
    return result.stdout.decode("utf-8").splitlines()


def exercise(candidate, previous=None):
    """Check both formats and, if provided, the rollback executable with identical persistent data."""
    data = Path(__file__).resolve().parents[1] / "Data"
    with tempfile.TemporaryDirectory(prefix="host-handover-") as folder:
        root = Path(folder)
        (root / "Data").mkdir()
        settings = json.loads((data / "configuration.example.json").read_text(encoding="utf-8-sig"))
        settings["bots"][0]["token"] = "offline-fixture-canary"
        legacy = root / "Data/configuration.json"
        catalog = root / "Data/xui-v3-service-plans.json"
        legacy.write_text(json.dumps(settings, ensure_ascii=False), encoding="utf-8")
        shutil.copyfile(data / catalog.name, catalog)
        originals = (legacy.read_bytes(), catalog.read_bytes())
        versions = [candidate] if previous is None else [candidate, previous]
        stamps = [probe(binary, root, "--release-info")[-1].split() for binary in versions]
        require(all(len(stamp) == 4 and stamp[-1] == stamps[0][-1] for stamp in stamps), "incompatible workflows")
        for binary in versions:
            require("ConfigurationLayout=legacy" in probe(binary, root, "--release-preflight"), "legacy mismatch")
        for mode in ("export", "compare", "activate"):
            probe(candidate, root, f"--configuration-{mode}")
        for binary in versions:
            require("ConfigurationLayout=split-v1" in probe(binary, root, "--release-preflight"), "split mismatch")
        probe(candidate, root, "--release-preflight", "--release-info", valid=False)
        # A corrupt active module must fail closed even when the legacy configuration is complete.
        (root / "Data/Configuration/telegram.json").write_text("{", encoding="utf-8")
        for binary in versions:
            probe(binary, root, "--configuration-check", valid=False)
        require(originals == (legacy.read_bytes(), catalog.read_bytes()), "legacy inputs were overwritten")
    print("Offline host handover: legacy, split, invalid module, protected files and writer isolation passed.")


if __name__ == "__main__":
    require(len(sys.argv) in (2, 3), "usage: host-handover.tests.py CANDIDATE [PRIOR_COMPATIBLE_BINARY]")
    exercise(*(Path(path).resolve(strict=True) for path in sys.argv[1:]))
