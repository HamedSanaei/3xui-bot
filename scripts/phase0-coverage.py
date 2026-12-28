"""Group legacy, core or complete production Coverlet JSON without reading source or databases."""

import argparse
import json
from collections import Counter, defaultdict
from pathlib import Path


def area(document):
    """Classify the current source, including partial classes, without guessing future project boundaries."""
    path = "/" + document.replace("\\", "/")
    name = path.rsplit("/", 1)[1]
    if "/Migrations/" in path:
        return "Migrations"
    if "/Services/Telemetry/" in path:
        return "Telemetry"
    if "/Services/TelegramEndpoints/" in path:
        return "Telegram endpoints"
    if "/Domain/Logging/" in path:
        return "Logging"
    if "/Data/" in path:
        return "Persistence"
    if name == "Program.cs" or "/Adminbot.Host/Hosting/" in path:
        return "Host"
    if "/Utils/" in path:
        return "Utilities"
    if "/Controllers/" in path or name.startswith((
        "AtlasPay", "HooshPay", "NowPayments", "Payment", "Swapino", "Tetraminator", "UniquePay", "Zibal"
    )):
        return "Payments"
    if name.startswith(("CredentialsStore", "Wallet", "SiteWallet", "Referral", "Gozargah", "OwnerWallet")):
        return "Wallets, referrals and site"
    if name.startswith(("TenantWeekly", "WeeklyUsage", "Usage")):
        return "Reporting"
    if name.startswith("TenantBotService"):
        return "Tenant orchestration"
    if name.startswith("Tenant"):
        return "Tenant policies and workers"
    if name.startswith("XuiV3Renewal"):
        return "XUI renewal"
    if name.startswith(("XuiV3Volume", "XuiV3AccountExpiry", "XuiV3Reminder")):
        return "XUI reminders"
    if name.startswith(("XuiV3Purchase", "XuiV3ServicePlans", "XuiV3Creation")):
        return "XUI catalog and creation"
    if name.startswith(("Xui", "ApiService", "ColleagueTrial")):
        return "XUI flows and panel"
    if name.startswith("TelegramBotService"):
        return "Owned orchestration"
    if name.startswith(("Telegram", "BotRuntime", "UserState", "UserWorkflow")):
        return "Telegram runtime and UI"
    return "Other legacy code"


def measure(documents):
    """Count each visible file/line once across methods; keep all distinct branch probes reported by Coverlet."""
    groups = defaultdict(Counter)
    for document, classes in documents.items():
        lines = set()
        hit = set()
        group = groups[area(document)]
        for methods in classes.values():
            for details in methods.values():
                lines.update(details["Lines"])
                hit.update(number for number, visits in details["Lines"].items() if visits > 0)
                branches = details["Branches"]
                group["branches"] += len(branches)
                group["taken"] += sum(branch["Hits"] > 0 for branch in branches)
        group.update(files=1, lines=len(lines), hit=len(hit))
    return groups


def ratio(hits, total):
    """An area without probes has no measured percentage."""
    return f"{hits}/{total} ({100 * hits / total:.2f}%)" if total else "n/a"


def main():
    """Print a reproducible Markdown table; reject an empty or differently scoped capture."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("coverage", type=Path, help="JSON from coverlet --include '[Adminbot]*' --format json")
    scope = parser.add_mutually_exclusive_group()
    scope.add_argument("--with-core", action="store_true",
                       help="Retain the historical partial module report")
    scope.add_argument("--solution", action="store_true",
                       help="Require the host and all seven production libraries; group EF migrations separately")
    args = parser.parse_args()
    modules = json.loads(args.coverage.read_text(encoding="utf-8-sig"))
    required = {"Adminbot.dll"}
    if args.with_core:
        required.add("Adminbot.Application.dll")
    # Coverlet can omit an assembly containing only enums because there are no executable probes.
    optional = ("Adminbot.Domain", "Adminbot.Telegram", "Adminbot.Infrastructure", "Adminbot.Persistence")
    if args.solution:
        optional = (*optional, "Adminbot.Workers", "Adminbot.Web")
        required.update(name + ".dll" for name in ("Adminbot.Application", *optional))
    permitted = required | {name + ".dll" for name in optional} if args.with_core else required
    if not required <= set(modules) <= permitted:
        parser.error("Coverage modules do not match the requested scope")
    groups = measure(modules["Adminbot.dll"])
    if args.solution and not any(values["lines"] for label, values in groups.items() if label != "Migrations"):
        parser.error("No executable host lines outside migrations")
    if args.with_core or args.solution:
        for name in ("Adminbot.Application", *optional):
            if name != "Adminbot.Domain" and (name + ".dll") not in modules:
                continue
            documents = modules.get(name + ".dll", {})
            measured = measure(documents)
            if args.solution:
                # Credentials migrations moved into Persistence. Including them in its score
                # would disguise untested wallet and order paths with generated schema code.
                groups["Migrations"].update(measured.pop("Migrations", Counter()))
            groups[name] = sum(measured.values(), Counter())
            if args.solution and not groups[name]["lines"]:
                parser.error(f"No executable lines for {name}")
    total = sum(groups.values(), Counter())
    if not total["lines"] or not total["hit"] or not total["branches"]:
        parser.error("No usable coverage collected")
    print("| Source group | Files | Lines | Branches |" if args.with_core or args.solution else
          "| Legacy source group | Files | Lines | Branches |")
    print("|---|---:|---:|---:|")
    rows = sorted(groups.items())
    rows.append(("Excluding migrations", total - groups["Migrations"]))
    rows.append(("All production sources", total))
    for label, counts in rows:
        lines = ratio(counts["hit"], counts["lines"])
        branches = ratio(counts["taken"], counts["branches"])
        print(f'| {label} | {counts["files"]} | {lines} | {branches} |')


if __name__ == "__main__":
    main()
