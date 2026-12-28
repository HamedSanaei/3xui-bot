"""Offline catalog checks and an exact-head, pre-merge owner approval gate. No repository writes."""

import argparse
import base64
import datetime
import json
import os
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
REPO = "HamedSanaei/3xui-bot"
BASELINE = "03663bbb9d9cab7f36f6632859243198c7a82e11"
HOST = "src/Adminbot.Host/Adminbot.Host.csproj"


def previous_version(base):
    """Read the version from the actual base tree, even when comparing across the host move."""
    projects = git("ls-tree", "-r", "--name-only", base, "--", HOST, "Adminbot.csproj").splitlines()
    require(len(projects) == 1, "release base must contain exactly one application project")
    return ET.fromstring(git("show", f"{base}:{projects[0]}")).findtext("PropertyGroup/Version")




def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, encoding="utf-8").strip()


def semver(text):
    require(re.fullmatch(r"(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)", text, re.ASCII), "invalid stable version")
    return tuple(map(int, text.split(".")))


def propose(previous, messages):
    """Breaking footer or ! wins, then feat, then patch. Never publish a commit subject as customer copy."""
    major, minor, patch = semver(previous)
    if re.search(r"^(?:[\w-]+(?:\([^)]+\))?!:|BREAKING[ -]CHANGE:)", messages, re.M):
        return f"{major + 1}.0.0"
    if re.search(r"^feat(?:\([^)]+\))?:", messages, re.M):
        return f"{major}.{minor + 1}.0"
    return f"{major}.{minor}.{patch + 1}"


def catalog():
    version = ET.parse(ROOT / HOST).findtext("PropertyGroup/Version")
    entries = {}
    for file in (ROOT / "releases/versions").glob("*.json"):
        notes = json.loads(file.read_text(encoding="utf-8"))
        require(isinstance(notes, list) and notes, "missing release notes")
        for note in notes:
            require(set(note) == {"audience", "category", "text"} and note["audience"] in
                    {"all", "owned", "tenant", "internal"} and note["category"] in {"feature", "fix", "change", "internal"}
                    and (note["category"] != "internal" or note["audience"] == "internal")
                    and 0 < len(note["text"].strip()) <= 400, "invalid release note")
        require(sum(len(n["text"].encode("utf-16-le")) // 2 + 3 for n in notes) <= 3800, "oversized release page")
        entries[file.stem] = notes
    require(max(entries, key=semver) == version, "current version must end release history")
    changes = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    require(f"## {version}\n" in changes, "missing changelog entry")
    for note in entries[version]:
        if note["audience"] != "internal":
            require(note["text"] in changes.split(f"## {version}\n")[1].split("\n## ")[0], "missing public note")
    return version, entries


def approved(event, sha, version, comments, current):
    """Use event evidence for all three merge strategies; parent count is not proof of a merge."""
    pr = event["pull_request"]
    head = pr["head"]["sha"]
    if not (event["action"] == "closed" and pr["merged"] is True and pr["base"]["ref"] == "main"
            and pr["base"]["repo"]["full_name"] == REPO and pr["head"]["repo"]["full_name"] == REPO
            and re.fullmatch("[0-9a-f]{40}", head) and re.fullmatch("[0-9a-f]{40}", sha)
            and pr["merge_commit_sha"] == sha == current):
        return False
    merged = datetime.datetime.fromisoformat(pr["merged_at"].replace("Z", "+00:00"))
    return any(c["user"]["login"] == REPO.split("/")[0] and c["user"]["type"] == "User"
               and c["body"].strip() == f"approve-release {version} {head}"
               and datetime.datetime.fromisoformat(c["updated_at"].replace("Z", "+00:00")) < merged
               for c in comments)


def api(path, *args):
    return subprocess.check_output(["gh", "api", f"repos/{REPO}/{path}", *args], encoding="utf-8")


def review(base, sha, version, entries):
    """Fail a PR before merge if its reviewed release, historical entries and fragments disagree."""
    previous = previous_version(base)
    require(semver(version) > semver(previous), "release PR must advance the product version")
    changed = git("diff", "--name-only", base, sha, "--", "releases/versions").splitlines()
    path = f"releases/versions/{version}.json"
    allowed = [path] if previous != "1.1.0" else ["releases/versions/1.1.0.json", path]
    require(sorted(changed) == sorted(allowed), "release history cannot be rewritten")
    fragments = git("diff", "--name-only", "--diff-filter=A", base, sha, "--", "releases/unreleased").splitlines()
    notes = [json.loads((ROOT / file).read_text(encoding="utf-8")) for file in fragments]
    require(sorted(notes, key=lambda n: json.dumps(n, sort_keys=True)) ==
            sorted(entries[version], key=lambda n: json.dumps(n, sort_keys=True)), "release must match new review fragments")


def promotion(event, version, entries):
    pr = event["pull_request"]
    head = pr["head"]["sha"]
    require(re.fullmatch("[0-9a-f]{40}", head), "invalid PR source")
    sha = os.environ["GITHUB_SHA"]
    require(git("rev-parse", "HEAD") == sha, "wrong checkout")
    path = f"releases/versions/{version}.json"
    comments = json.loads(api(f"issues/{int(event['number'])}/comments", "--paginate", "--slurp"))
    current = json.loads(api("git/ref/heads/main"))["object"]["sha"]
    require(approved(event, sha, version, [c for page in comments for c in page], current),
            "missing exact pre-merge owner approval or obsolete merge")
    reviewed = json.loads(api(f"contents/{path}?ref={head}"))
    require(json.loads(base64.b64decode(reviewed["content"])) == entries[version], "reviewed notes changed at merge")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--base", default="origin/main")
    parser.add_argument("--check-pr", action="store_true")
    parser.add_argument("--promote", action="store_true")
    args = parser.parse_args()
    version, entries = catalog()
    base = git("rev-parse", "--verify", args.base + "^{commit}")
    previous = previous_version(base)
    anchor = git("log", "-1", "--format=%H", base, "--", f"releases/versions/{previous}.json") or BASELINE
    messages = git("log", "--format=%B", f"{anchor}..HEAD")
    print(f"Previous: {previous}; proposal: {propose(previous, messages)}; review candidate: {version}")
    if args.check_pr or args.promote:
        review(base, git("rev-parse", "HEAD"), version, entries)
    if args.promote:
        promotion(json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8")), version, entries)


if __name__ == "__main__":
    main()
