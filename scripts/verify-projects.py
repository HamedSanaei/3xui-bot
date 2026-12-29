"""Inspect evaluated Release projects; stdout is exclusively the active suite paths for verify-release.sh."""
import json
from pathlib import Path
import subprocess
import sys


HOST = Path("src/Adminbot.Host/Adminbot.Host.csproj")
WEB = Path("src/Adminbot.Web/Adminbot.Web.csproj")
DOMAIN = Path("src/Adminbot.Domain/Adminbot.Domain.csproj")
APPLICATION = Path("src/Adminbot.Application/Adminbot.Application.csproj")
TELEGRAM = Path("src/Adminbot.Telegram/Adminbot.Telegram.csproj")
INFRASTRUCTURE = Path("src/Adminbot.Infrastructure/Adminbot.Infrastructure.csproj")
PERSISTENCE = Path("src/Adminbot.Persistence/Adminbot.Persistence.csproj")
WORKERS = Path("src/Adminbot.Workers/Adminbot.Workers.csproj")
LEGACY_TESTS = Path("Adminbot.Tests/Adminbot.Tests.csproj")
ALLOWED = {
    HOST: {APPLICATION, DOMAIN, TELEGRAM, INFRASTRUCTURE, PERSISTENCE, WORKERS, WEB},
    WEB: {APPLICATION},
    WORKERS: {APPLICATION},
    PERSISTENCE: {APPLICATION, DOMAIN},
    INFRASTRUCTURE: {APPLICATION, DOMAIN},
    TELEGRAM: {APPLICATION},
    APPLICATION: {DOMAIN},
    DOMAIN: set(),
}
TELEGRAM_ALLOWED_PACKAGES = {"Telegram.Bot"}


def dotnet(*args):
    """Use SDK evaluation instead of guessing compile globs, imported properties or conditional references."""
    return subprocess.check_output(["dotnet", *args], encoding="utf-8-sig", timeout=45)


def verify():
    """Reject missing suites, unreviewed production projects, cross-layer references and duplicate ownership."""
    root = Path.cwd()
    projects = {Path(line.strip().replace("\\", "/")) for line in
                dotnet("sln", "Adminbot.sln", "list").splitlines() if line.strip().endswith(".csproj")}
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", "*.csproj"], encoding="utf-8", timeout=15)
    if any(Path(name) not in projects for name in tracked.split("\0") if name):
        raise ValueError("tracked C# project missing from solution")
    if not (set(ALLOWED) | {LEGACY_TESTS}) <= projects:
        raise ValueError("solution omitted a required project")
    owners = {}
    suites = []
    for project in sorted(projects):
        if project.is_absolute() or ".." in project.parts or project.as_posix().startswith("-"):
            raise ValueError("invalid solution path")
        model = json.loads(dotnet("msbuild", str(project), "-nologo", "-p:Configuration=Release",
                                  "-getProperty:IsTestProject,IsPublishable,OutputType",
                                  "-getItem:ProjectReference,PackageReference,PackageVersion,FrameworkReference,Compile,Content,None,EmbeddedResource"))
        props, items = model["Properties"], model["Items"]
        # The SDK's evaluated PackageReference lacks Version under Central Package Management.
        versions = {pkg["Identity"]: pkg["Version"] for pkg in items.get("PackageVersion", [])}
        for package in items["PackageReference"]:
            if package.get("VersionOverride"):
                raise ValueError(f"unreviewed package override: {project}")
            if not package.get("Version"):
                package["Version"] = versions.get(package["Identity"])
        if props["IsTestProject"].lower() == "true":
            if project in ALLOWED or props["IsPublishable"].lower() != "false":
                raise ValueError(f"unexpected or publishable test project: {project}")
            suites.append(project)
        else:
            expected = "Exe" if project == HOST else "Library"
            if project not in ALLOWED or props["OutputType"] != expected:
                raise ValueError(f"unreviewed production project or output type: {project}")
            if project == DOMAIN and (items["PackageReference"] or any(
                    ref["Identity"] != "Microsoft.NETCore.App" for ref in items["FrameworkReference"])):
                raise ValueError("Domain must use the base class library only")
            if project in (APPLICATION, WORKERS) and (items["PackageReference"] or any(
                    ref["Identity"] != "Microsoft.NETCore.App" for ref in items["FrameworkReference"])):
                raise ValueError(f"{project.stem} must not reference external SDK packages")
            if project == WEB and (items["PackageReference"] or any(
                    ref["Identity"] not in {"Microsoft.NETCore.App", "Microsoft.AspNetCore.App"}
                    for ref in items["FrameworkReference"])):
                raise ValueError("Web accepts only the ASP.NET Core shared framework")
            if project == TELEGRAM and (any(
                    pkg["Identity"] not in TELEGRAM_ALLOWED_PACKAGES or pkg["Version"] != "22.10.3.2" for pkg in items["PackageReference"]) or any(
                    ref["Identity"] != "Microsoft.NETCore.App" for ref in items["FrameworkReference"])):
                raise ValueError("Telegram layer may reference only the pinned Telegram.Bot package")
            if project == INFRASTRUCTURE and (any(
                    (pkg["Identity"], pkg.get("Version")) != ("Newtonsoft.Json", "13.0.4")
                    for pkg in items["PackageReference"]) or any(
                    ref["Identity"] != "Microsoft.NETCore.App" for ref in items["FrameworkReference"])):
                raise ValueError("Infrastructure adapters may reference only the existing pinned JSON package")
            if project == PERSISTENCE and (any(
                    (pkg["Identity"], pkg.get("Version")) not in {
                        ("Microsoft.EntityFrameworkCore.Sqlite", "10.0.8"),
                        ("Npgsql.EntityFrameworkCore.PostgreSQL", "10.0.3"),
                        ("SQLitePCLRaw.bundle_e_sqlite3", "2.1.12"),
                    } for pkg in items["PackageReference"]) or any(
                    ref["Identity"] != "Microsoft.NETCore.App" for ref in items["FrameworkReference"])):
                raise ValueError("Persistence accepts only reviewed database packages")
            for reference in items["ProjectReference"]:
                target = Path(reference["FullPath"]).resolve().relative_to(root)
                if target not in ALLOWED[project]:
                    raise ValueError(f"forbidden project reference: {project} -> {target}")

        for kind in ("Compile", "Content", "None", "EmbeddedResource"):
            for item in items[kind]:
                path = Path(item["FullPath"]).resolve()
                if project == HOST and not path.is_relative_to(root / HOST.parent):
                    rel = path.relative_to(root)
                    # Allow only explicit compatibility code, packaged assets and reviewed release history.
                    compatible = (kind == "Compile" and rel.suffix == ".cs" and
                                  rel.parts[0] in {"Data", "Migrations", "Services", "Domain", "Utils"})
                    packaged = ((kind in ("Content", "EmbeddedResource") and rel.parts[0] == "Assets") or
                                (kind == "EmbeddedResource" and rel.parent == Path("releases/versions")
                                 and rel.suffix == ".json"))
                    if not compatible and not packaged:
                        raise ValueError(f"unexpected {kind} in host: {path.name}")
                if kind == "Compile":
                    if path in owners:
                        raise ValueError(f"duplicate source {path.name}: {owners[path]} and {project}")
                    owners[path] = project

    if LEGACY_TESTS not in suites:
        raise ValueError("existing test suite must remain discoverable")
    return suites


if __name__ == "__main__":
    try:
        for suite in verify():
            print(suite.as_posix())
    except (ValueError, KeyError, OSError, subprocess.SubprocessError) as error:
        sys.exit(f"Project verification failed: {error}")
