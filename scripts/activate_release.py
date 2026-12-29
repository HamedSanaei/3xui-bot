"""Linux activation controller. Invoked only after locked archive and copy-only migration checks."""

import hashlib
import os
from pathlib import Path
import re
import secrets
import signal
import sqlite3
import subprocess
import sys
import time


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def run(*command, cwd=None, timeout=15):
    # Never relay configuration exceptions, credentials, journal entries or provider responses to CI.
    return subprocess.run(command, check=True, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                          cwd=cwd, timeout=timeout, text=True, close_fds=True).stdout.strip()


def fingerprint(root):
    """Seal immutable bytes and modes, deliberately excluding only the shared Data link."""
    digest = hashlib.sha256()
    for item in sorted(root.rglob("*")):
        if item == root / "Data":
            continue
        require(not item.is_symlink(), "unexpected runtime link")
        if item.is_file():
            digest.update(f"{item.relative_to(root)}:{item.stat().st_mode}:".encode())
            file_hash = hashlib.sha256()
            with item.open("rb") as stream:
                for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                    file_hash.update(chunk)
            digest.update(file_hash.digest())
    return digest.hexdigest()


def stop_seconds(text):
    """systemctl displays TimeoutStopUSec as a human-readable duration, e.g. 11min 40s."""
    require(re.fullmatch(r"(?:\d+(?:min|h|s) *)+", text), "unrecognized systemd stop timeout")
    return sum(int(n) * {"min": 60, "h": 3600, "s": 1}[unit] for n, unit in re.findall(r"(\d+)(min|h|s)", text))


def storage_contract(data):
    """Match the two actual SQLite migration journals to the binary, not just two binaries to each other."""
    histories = []
    for name in ("users.db", "credentials.db"):
        path = data / name
        require(path.is_file() and not path.is_symlink(), "invalid live database path")
        connection = sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=5)
        try:
            rows = connection.execute('SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId')
            histories.append(",".join(row[0] for row in rows))
        finally:
            connection.close()
    return hashlib.sha256("|".join(histories).encode()).hexdigest().upper()


class Activation:
    def __init__(self, root, key, service, repo):
        self.root, self.service, self.repo = root, service, repo
        self.current = root / "current"
        self.previous = self.current.resolve(strict=True)
        self.candidate = root / "releases" / key
        self.data = root / "shared/Data"
        self.data_id = self.data.stat()
        self.expected = set()
        require(self.current.is_symlink() and self.previous.parent == root / "releases"
                and self.previous != self.candidate, "known-good pointer required")
        self.stop_budget = 0

    def ctl(self, *args, timeout=15):
        return run("systemctl", *args, self.service, timeout=timeout)

    def prop(self, name):
        return self.ctl("show", "--value", "-p", name)

    def fresh(self):
        line = run("git", "ls-remote", "--exit-code", self.repo, "refs/heads/main", timeout=30)
        require(line == self.candidate.name.split("-")[0] + "\trefs/heads/main", "main advanced or cannot be proven")

    def layout(self, tree):
        require(tree.resolve(strict=True) == tree and (tree / "Data").is_symlink()
                and (tree / "Data").resolve(strict=True) == self.data
                and self.data.resolve(strict=True) == self.data and os.path.samestat(self.data_id, self.data.stat()),
                "shared storage or release path changed")

    def identity(self, tree):
        self.layout(tree)
        value = (tree / "release.identity").read_text(encoding="ascii").strip()
        require(re.fullmatch(r"[0-9a-f]{40} \d+(?:\.\d+)? \d+\.\d+\.\d+ workflows\d+-[0-9A-F]{64}", value)
                and tree.name.startswith(value.split()[0] + "-")
                and run(tree / "Adminbot", "--release-info", cwd=tree, timeout=30) == value,
                "binary identity mismatch")
        fence = self.data / "postgresql.active"
        if fence.exists() or fence.is_symlink():
            require(fence.is_file() and not fence.is_symlink() and fence.read_bytes() == b"app\n",
                    "invalid database fence")
            result = run(tree / "Adminbot", "--release-preflight", cwd=tree, timeout=45)
            # A SQLite-only binary cannot prove server compatibility, even with identical legacy journals.
            prefix = " ".join(value.split()[:3])
            match = re.findall(r"^StorageIdentity=(" + re.escape(prefix) + r" pg\d+-[0-9A-F]{64})$", result, re.M)
            require(len(match) == 1, "unknown server storage contract")
            return match[0]
        require(value.split("-")[-1] == storage_contract(self.data), "live migration history is incompatible")
        return value

    def config(self, tree):
        result = run(tree / "Adminbot", "--release-preflight", cwd=tree, timeout=45)
        # Both binaries must understand the active layout. A pre-split rollback binary could otherwise
        # report a valid drain budget while silently using stale credentials or pricing from legacy Data.
        marker = self.data / "configuration.mode"
        if marker.exists() or marker.is_symlink():
            require(not marker.is_symlink() and marker.is_file() and marker.read_bytes().strip() == b"split-v1"
                    and "ConfigurationLayout=split-v1" in result.splitlines(), "unsupported configuration layout")
        match = re.fullmatch(r"DrainSeconds=(\d+)", result.splitlines()[-1])
        require(match and 31 <= int(match[1]) <= 630, "cannot prove shutdown drain budget")
        return int(match[1])

    def seal(self, tree):
        return self.root / "releases" / (tree.name + ".healthy")

    def verify_previous(self):
        self.layout(self.previous)
        require(self.seal(self.previous).read_text(encoding="ascii").strip() == fingerprint(self.previous),
                "previous release changed or not certified")

    def certify(self):
        """One-time operator bootstrap of an already verified, serving release. Never start or switch anything."""
        tree = self.previous
        self.layout(tree)
        identity = self.identity(tree)
        self.config(tree)
        digest = fingerprint(tree)
        self.ready(tree, identity)
        require(digest == fingerprint(tree), "runtime changed during certification")
        with self.seal(tree).open("x", encoding="ascii") as output:
            output.write(digest)

    def stop(self):
        self.ctl("stop", timeout=self.stop_budget)
        require(self.prop("ActiveState") == "inactive" and self.prop("MainPID") == "0",
                "previous generation not fenced")

    def switch(self, old, new):
        self.layout(new)
        require(self.current.is_symlink() and self.current.resolve(strict=True) == old,
                "unexpected current pointer")
        link = self.root / (".next-" + secrets.token_hex(16))
        link.symlink_to(new, target_is_directory=True)
        os.replace(link, self.current)

    def start(self, tree, identity):
        self.layout(tree)
        require(self.current.resolve(strict=True) == tree and self.prop("MainPID") == "0"
                and self.prop("ActiveState") == "inactive", "unsafe start")
        self.ctl("start", timeout=60)
        self.ready(tree, identity)

    def ready(self, tree, identity):
        deadline = time.monotonic() + 240
        while time.monotonic() < deadline:
            pid = self.prop("MainPID")
            require(pid.isdigit() and int(pid) > 0 and self.prop("ActiveState") == "active",
                    "service stopped before readiness")
            challenge = pid + ":" + secrets.token_hex(16)
            temporary = self.data / (".probe-" + secrets.token_hex(16))
            temporary.write_text(challenge, encoding="ascii")
            os.replace(temporary, self.data / ".release-request")
            time.sleep(3)
            response = self.data / ".release-ready"
            prefix = challenge + " " + identity + " "
            answer = response.read_text(encoding="ascii") if response.is_file() else ""
            if answer.startswith(prefix):
                live = set(answer[len(prefix):].split(","))
                if all(re.fullmatch("[0-9A-F]{64}", key) for key in live) and self.expected <= live:
                    require(pid == self.prop("MainPID") and self.current.resolve(strict=True) == tree
                            and Path(f"/proc/{pid}/exe").resolve(strict=True) == tree / "Adminbot",
                            "unexpected service generation")
                    self.expected = live
                    return
        raise RuntimeError("missing fresh application readiness or lost receivers")

    def activate(self):
        self.verify_previous()
        old = self.identity(self.previous)
        new = self.identity(self.candidate)
        require(old.split()[3] == new.split()[3], "schema or pending workflow contract requires supervised rollout")
        require(tuple(map(int, new.split()[2].split("."))) >= tuple(map(int, old.split()[2].split("."))),
                "automatic product downgrade refused")
        require(f"path={self.current}/Adminbot ;" in self.prop("ExecStart")
                and self.prop("WorkingDirectory") == str(self.current)
                and self.prop("KillMode") in ("mixed", "control-group"), "systemd unit not fenced or not using current")
        drain = max(self.config(self.previous), self.config(self.candidate))
        stop_limit = stop_seconds(self.prop("TimeoutStopUSec"))
        require(drain + 5 <= stop_limit <= 720, "systemd timeout incompatible with application drain")
        self.stop_budget = stop_limit + 15
        candidate_hash = fingerprint(self.candidate)
        self.ready(self.previous, old)
        self.fresh()
        # From this point any failure must fence the attempted generation before even considering rollback.
        try:
            self.stop()
            self.fresh()
            require(self.identity(self.candidate) == new and fingerprint(self.candidate) == candidate_hash,
                    "candidate or storage changed during drain")
            self.switch(self.previous, self.candidate)
            self.start(self.candidate, new)
            require(fingerprint(self.candidate) == candidate_hash, "runtime mutated during startup")
            self.seal(self.candidate).write_text(candidate_hash, encoding="ascii")
        except BaseException:
            self.stop()
            self.verify_previous()
            require(self.identity(self.previous) == old and self.identity(self.candidate) == new,
                    "cannot prove rollback compatibility; service remains fenced")
            self.config(self.previous)
            if self.current.resolve(strict=True) == self.candidate:
                self.switch(self.candidate, self.previous)
            try:
                self.start(self.previous, old)
            except BaseException:
                self.stop()
                raise
            print("Previous release restored and healthy; no database rewind.", file=sys.stderr)
            raise


if __name__ == "__main__":
    def interrupted(*_):
        raise InterruptedError("activation interrupted")

    try:
        import fcntl
        fcntl.flock(9, fcntl.LOCK_EX | fcntl.LOCK_NB)
        signal.signal(signal.SIGTERM, interrupted)
        signal.signal(signal.SIGHUP, interrupted)
        if sys.argv[1:] == ["--certify-current"]:
            Activation(Path("/root/vpnetiran"), "bootstrap", "vpnetiranbot.service", None).certify()
            print("Serving baseline passed readiness; no service action requested.")
        else:
            Activation(Path(sys.argv[1]), *sys.argv[2:]).activate()
            print("Approved release activated and ready.")
    except Exception as error:
        print("Activation refused:", str(error) if type(error) is RuntimeError else type(error).__name__, file=sys.stderr)
        sys.exit(64)
