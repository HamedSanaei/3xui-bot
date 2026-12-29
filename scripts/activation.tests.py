"""Unprivileged Linux rehearsals with real atomic pointers, isolated Data and no network or services."""
from pathlib import Path
import hashlib
import sqlite3
import tempfile
import unittest
from unittest.mock import patch
from activate_release import Activation, fingerprint, stop_seconds, storage_contract


class Host(Activation):
    """Substitute only systemd, network, configuration and process readiness at their boundaries."""

    def __init__(self, root):
        super().__init__(root, "b" * 40 + "-2-1", "fixture", "offline")
        self.running = self.previous
        self.events = []
        self.failure = ""
        self.checks = 0
        self.seal(self.previous).write_text(fingerprint(self.previous))

    def prop(self, name):
        return {"KillMode": "control-group", "TimeoutStopUSec": "11min 40s",
                "ExecStart": f"{{ path={self.current}/Adminbot ; }}", "WorkingDirectory": str(self.current),
                "ActiveState": "active" if self.running else "inactive", "MainPID": "1" if self.running else "0"}[name]

    def ctl(self, action, timeout=0):
        if action == "start":
            if self.running is not None:
                raise AssertionError("two simultaneous pollers")
            self.running = self.current.resolve(strict=True)
            self.events.append(("start", self.running))
        elif action == "stop":
            self.events.append(("stop", self.running))
            if self.failure != "fencing":
                self.running = None
        else:
            raise AssertionError(action)

    def identity(self, tree):
        self.layout(tree)
        incompatible = tree == self.candidate and self.failure == "incompatible"
        return f"{tree.name[:40]} 1.1 1.2.0 workflows{2 if incompatible else 1}"

    def config(self, tree):
        if tree == self.candidate and self.failure == "config":
            raise RuntimeError("invalid config")
        return 120

    def fresh(self):
        self.checks += 1
        if self.failure == "stale" or (self.failure == "after drain" and self.checks == 2):
            raise RuntimeError("superseded")

    def ready(self, tree, identity):
        if self.running != tree:
            raise AssertionError("verified wrong executable")
        if tree == self.candidate and self.failure in ("health", "unsafe rollback"):
            if self.failure == "unsafe rollback":
                (self.previous / "Adminbot").write_text("tampered")
            raise RuntimeError("no ready proof")


class ActivationTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name).resolve()
        data = root / "shared/Data"
        data.mkdir(parents=True)
        (data / "users.db-wal").write_bytes(b"accepted transactions")
        for key in ("a" * 40 + "-1-1", "b" * 40 + "-2-1"):
            tree = root / "releases" / key
            tree.mkdir(parents=True)
            (tree / "Adminbot").write_text("runtime")
            (tree / "Data").symlink_to(data)
        (root / "current").symlink_to(root / "releases" / ("a" * 40 + "-1-1"))
        self.host = Host(root)

    def tearDown(self):
        self.assertEqual((self.host.current / "Data/users.db-wal").read_bytes(), b"accepted transactions")

    def test_success(self):
        h = self.host
        h.activate()
        self.assertEqual(h.events, [("stop", h.previous), ("start", h.candidate)])
        self.assertEqual(h.seal(h.candidate).read_text(), fingerprint(h.candidate))
        self.assertEqual(h.checks, 2)

    def test_server_requires_current_database_proof_without_opening_retired_journals(self):
        host = self.host
        (host.data / "postgresql.active").write_bytes(b"app\n")
        for tree in (host.previous, host.candidate):
            prefix = tree.name[:40] + " 1.1 1.3.0 "
            binary = prefix + "workflows1-" + "A" * 64
            (tree / "release.identity").write_text(binary)
            server = prefix + "pg1-" + "B" * 64
            with patch("activate_release.run", side_effect=[binary, "StorageIdentity=" + server]):
                self.assertEqual(Activation.identity(host, tree), server)
            with patch("activate_release.run", side_effect=[binary, "DrainSeconds=120"]):
                with self.assertRaisesRegex(RuntimeError, "unknown server"):
                    Activation.identity(host, tree)
        self.assertEqual(host.events, [])

    def test_split_requires_positive_layout_proof_from_both_binaries(self):
        """An old executable can validate legacy files but must not become the rollback target after cutover."""
        host = self.host
        marker = host.data / "configuration.mode"
        marker.write_bytes(b"split-v1")
        for tree in (host.previous, host.candidate):
            with patch("activate_release.run", return_value="DrainSeconds=120"):
                with self.assertRaisesRegex(RuntimeError, "unsupported configuration layout"):
                    Activation.config(host, tree)
            with patch("activate_release.run", return_value="ConfigurationLayout=split-v1\nDrainSeconds=120"):
                self.assertEqual(Activation.config(host, tree), 120)
        self.assertEqual(marker.read_bytes(), b"split-v1")
        self.assertEqual(host.events, [])

    def test_live_schema_evidence_detects_pending_or_unknown_migrations(self):
        data = self.host.root / "isolated"
        data.mkdir()
        for name in ("users.db", "credentials.db"):
            db = sqlite3.connect(data / name)
            db.execute('CREATE TABLE "__EFMigrationsHistory" (MigrationId TEXT PRIMARY KEY)')
            db.executemany('INSERT INTO "__EFMigrationsHistory" VALUES (?)', [("002_Edit",), ("001_Add",)])
            db.commit()
            db.close()
        expected = hashlib.sha256(b"001_Add,002_Edit|001_Add,002_Edit").hexdigest().upper()
        self.assertEqual(storage_contract(data), expected)
        db = sqlite3.connect(data / "credentials.db")
        db.execute('INSERT INTO "__EFMigrationsHistory" VALUES ("003_Unknown")')
        db.commit()
        db.close()
        self.assertNotEqual(storage_contract(data), expected)

    def test_certification_only_proves_current_and_never_replaces_evidence(self):
        h = self.host
        h.seal(h.previous).unlink()
        h.certify()
        h.verify_previous()
        with self.assertRaises(FileExistsError):
            h.certify()
        self.assertFalse(h.events)

    def test_preflight_refusal_preserves_serving_instance(self):
        h = self.host
        for h.failure in ("incompatible", "stale", "config"):
            with self.assertRaises(RuntimeError):
                h.activate()
            self.assertFalse(h.events)
            self.assertEqual(h.running, h.previous)

    def test_fence_failure_never_starts_another_instance(self):
        h = self.host
        h.failure = "fencing"
        with self.assertRaises(RuntimeError):
            h.activate()
        self.assertEqual(h.current.resolve(), h.previous)
        self.assertFalse(any(action == "start" for action, _ in h.events))

    def test_stale_after_drain_restarts_previous(self):
        h = self.host
        h.failure = "after drain"
        with self.assertRaises(RuntimeError):
            h.activate()
        self.assertEqual(h.running, h.previous)
        self.assertNotIn(("start", h.candidate), h.events)

    def test_failed_readiness_fences_then_rolls_back(self):
        h = self.host
        h.failure = "health"
        with self.assertRaises(RuntimeError):
            h.activate()
        self.assertEqual(h.current.resolve(), h.previous)
        self.assertEqual(h.events, [("stop", h.previous), ("start", h.candidate),
                                    ("stop", h.candidate), ("start", h.previous)])

    def test_changed_previous_holds_for_forward_recovery(self):
        h = self.host
        h.failure = "unsafe rollback"
        with self.assertRaises(RuntimeError):
            h.activate()
        self.assertIsNone(h.running)
        self.assertNotIn(("start", h.previous), h.events)

    def test_stale_response_is_not_readiness(self):
        h = self.host
        (h.data / ".release-ready").write_text("1:old stale")
        with patch("activate_release.time.monotonic", side_effect=[0, 1, 241]), patch("activate_release.time.sleep"):
            with self.assertRaisesRegex(RuntimeError, "missing fresh"):
                Activation.ready(h, h.previous, h.identity(h.previous))
        self.assertEqual(stop_seconds("11min 40s"), 700)
        with self.assertRaises(RuntimeError):
            stop_seconds("infinity")


if __name__ == "__main__":
    unittest.main()
