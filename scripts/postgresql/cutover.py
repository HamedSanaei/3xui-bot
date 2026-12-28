"""Linux-only database half of the isolated, synthetic handover. Invoke rehearse.py instead."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, closing, contextmanager
import fcntl
from pathlib import Path
import re
import sqlite3

from cluster import WRITER, isolated_cluster
from images import FILES, Image, ParityError, capture_postgres, capture_sqlite, export_sqlite, import_postgres, require

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TESTS = ROOT / "Adminbot.Tests"
ASSEMBLY = TESTS / "bin/Release/net10.0"


@contextmanager
def frozen_images(root):
    """Fence the host pair and all SQLite writers before opening either handover direction."""
    with ExitStack() as stack:
        connections = {}
        for name in sorted((FILES["wallet"], FILES["workflow"])):
            lock = root / (name + ".host.lock")
            stream = stack.enter_context(lock.open("xb"))
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
            with lock.open("rb") as other:
                try:
                    fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    pass
                else:
                    raise ParityError("Second host lease allowed")
        for schema, name in FILES.items():
            path = root / name
            require(path.is_file() and not path.is_symlink(), "Missing fixture")
            db = stack.enter_context(closing(sqlite3.connect(path, timeout=0)))
            db.execute("BEGIN IMMEDIATE")
            with closing(sqlite3.connect(path, timeout=0)) as other:
                try:
                    other.execute("BEGIN IMMEDIATE")
                except sqlite3.OperationalError as error:
                    require(error.sqlite_errorcode == sqlite3.SQLITE_BUSY, "Unexpected fence error")
                else:
                    raise ParityError("Second SQLite writer allowed")
            connections[schema] = db
        yield connections


def verify_cutover(tables, before, after):
    """Reconstruct the only permitted change independently; compare everything else verbatim."""
    names = {table.key: table.fields for table in tables}
    orders = "workflow.OwnedPurchaseOrders"
    accounts = "wallet.Users"
    receipts = "wallet.WalletOperations"
    ledger = "workflow.WalletLedgerEntries"
    credit_key = "payment:uniquepay:77"
    debit_key = "purchase:pg-new:debit"
    buyer = 4_200_000_123
    expected = Image({k: list(rows) for k, rows in before.rows.items()}, dict(before.high))

    def select(image, key, **where):
        matches = [r for r in image.rows[key] if all(r[names[key].index(k)] == v for k, v in where.items())]
        require(len(matches) == 1, f"Missing or repeated evidence: {key}")
        return dict(zip(names[key], matches[0], strict=True))

    def replace(key, field, value, **where):
        row = select(expected, key, **where)
        expected.rows[key].remove(tuple(row.values()))
        row[field] = value
        expected.rows[key].append(tuple(row.values()))

    def append(key, **values):
        require(values.keys() <= set(names[key]), f"Unexpected field: {key}")
        expected.rows[key].append(tuple(values.get(f) for f in names[key]))

    source = select(before, receipts, OperationKey=credit_key)
    require((source["TelegramUserId"], source["AmountToman"], source["BeforeBalance"], source["AfterBalance"])
            == (buyer, 900000, 0, 900000), "Bad initial receipt")
    credit = select(before, ledger, IdempotencyKey=credit_key)
    require(credit["BalanceAfter"] == select(before, accounts, TelegramUserId=buyer)["AccountBalance"]
            == source["AfterBalance"] and credit["ReferenceId"] == "77", "Credit not mirrored")
    pending = select(before, "workflow.TenantBotOrders", Id=151, TenantBotId="b", CustomerTelegramUserId=buyer)
    select(before, "workflow.BotInstances", Id="b", Type="tenant", OwnerTelegramUserId=pending["OwnerTelegramUserId"])
    select(before, "workflow.BotUserStates", BotId="a", TelegramUserId=buyer, LastStep="renew-account")
    select(before, "workflow.BotUserStates", BotId="b", TelegramUserId=buyer, SelectedCountry="normal")
    select(before, "workflow.UniquePayPaymentInfos", Id=pending["UniquePayPaymentInfoId"], BotId="b",
           TenantBotOrderId=151, CreationState="ambiguous", IsAddedToBalance=0)
    select(before, "workflow.TelegramUpdateInbox", BotId="a", UpdateId=81, Status="running")
    select(before, "workflow.TelegramUpdateInbox", BotId="a", UpdateId=82, Status="queued")
    select(before, "workflow.PaymentSettlementNotifications", ProviderPaymentId=77, Status="pending")

    stamp = select(after, receipts, OperationKey=debit_key)["CreatedAtUtc"]
    require(stamp and before.high[ledger] == 175, "Missing cutover timestamp or sequence gap")
    replace(accounts, "AccountBalance", 875000, TelegramUserId=buyer)
    replace(orders, "FundedAtUtc", stamp, Id="pg-new", BotId="a")
    append(receipts, OperationKey=debit_key, TelegramUserId=buyer, AmountToman=-25000, BeforeBalance=900000,
           AfterBalance=875000, BotId="a", CreatedAtUtc=stamp, ApprovalKind="official", ReconciledAtUtc=stamp)
    expected.high[ledger] += 1
    append(ledger, Id=176, AmountToman=25000, BalanceAfter=875000, BalanceBefore=900000, BotId="a",
           BotType="owned", CreatedAtUtc=stamp, Direction="debit", OrderId="pg-new", Reason="account_purchase",
           TelegramUserId=buyer, IdempotencyKey=debit_key)
    expected.compare(after)


def check_guards(pg, tables, before):
    """Prove PK, partial unique, FK, singleton checks and the comparison itself fail closed."""
    pg.deny_writer()
    pg.sql('INSERT INTO wallet."WalletOperations" SELECT * FROM wallet."WalletOperations";', error="23505")
    pg.sql("""INSERT INTO workflow."WalletLedgerEntries"
        ("Id","CreatedAtUtc","AmountToman","BalanceBefore","BalanceAfter","TelegramUserId","IdempotencyKey")
        SELECT 99,"CreatedAtUtc","AmountToman","BalanceBefore","BalanceAfter","TelegramUserId","IdempotencyKey"
        FROM workflow."WalletLedgerEntries";""", error="23505")
    # RESTRICT violations have a dedicated SQLSTATE on recent server versions;
    # an orphan insert must still be rejected as a foreign key violation on both.
    pg.sql("""DELETE FROM workflow."OwnedPurchaseOrders" WHERE "Id"='pg-new';""", error=("23001", "23503"))
    pg.sql("""INSERT INTO workflow."OwnedPurchaseItems" ("OrderId","Position","Result")
              VALUES ('missing',1,1);""", error="23503")
    pg.sql('UPDATE operations."DatabaseBackupState" SET "Id"=2;', error="23514")
    for change in (
        'UPDATE wallet."WalletOperations" SET "AfterBalance"=1;',
        'UPDATE workflow."TelegramUpdateInbox" SET "Status"=\'queued\';',
        'DELETE FROM workflow."PaymentSettlementNotifications";',
    ):
        # Negative controls are restricted to the private lab and never accepted as a baseline.
        corrupted = capture_postgres(pg, tables, negative_control=change)
        try:
            before.compare(corrupted)
        except ParityError:
            continue
        raise ParityError("Comparison missed a deliberate fault")


def rehearse(root, bin_dir):
    with frozen_images(root / "source") as old, isolated_cluster(bin_dir) as pg:
        tables, before = capture_sqlite(old)
        print(f"PostgreSQL {pg.sql('SHOW server_version;')}: {len(tables)} tables, "
              f"{sum(map(len, before.rows.values()))} source rows, {len(before.high)} identities", flush=True)
        import_postgres(pg, tables, before)
        before.compare(capture_postgres(pg, tables))
        check_guards(pg, tables, before)
        before.compare(capture_postgres(pg, tables))

        transaction = (HERE / "synthetic-debit.sql").read_text(encoding="utf-8")
        pg.allow_writer()
        pg.sql("SET lab.interrupt='yes';\n" + transaction, user=WRITER, error="Simulated interruption")
        pg.deny_writer()
        before.compare(capture_postgres(pg, tables))
        pg.allow_writer()
        with ThreadPoolExecutor(max_workers=4) as clients:
            list(clients.map(lambda _: pg.sql(transaction, user=WRITER), range(8)))
        pg.deny_writer()
        after = capture_postgres(pg, tables)
        verify_cutover(tables, before, after)
        before.compare(capture_sqlite(old)[1])
        export_sqlite(root / "restored", old, tables, after)
        with frozen_images(root / "restored") as new:
            restored_tables, restored = capture_sqlite(new)
            require(tables == restored_tables, "Schema drift after reverse export")
            after.compare(restored)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture")
    parser.add_argument("--pg-bin", type=Path)
    args = parser.parse_args()
    require(re.fullmatch(r"handover-[a-z0-9_]{8}", args.fixture), "Invalid fixture name")
    root = ASSEMBLY / args.fixture
    require(root.is_dir() and not root.is_symlink() and not (root / "source").is_symlink(), "Invalid root")
    require({x.name for x in root.iterdir()} == {"source"}, "Fixture already consumed")
    rehearse(root, args.pg_bin)
