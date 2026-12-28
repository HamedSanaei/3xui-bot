"""Offline regression tests for the rehearsal. No actual application files or DSN are read."""

from contextlib import closing
from pathlib import Path
import sqlite3
import tempfile
import unittest

from images import ParityError
from single_schema import Field, decode, encode, high_water, mappings, snapshot


class TransferContract(unittest.TestCase):
    def test_nulls_line_boundaries_and_literal_psql_markers(self):
        """Embedded separators, backslash-dot and the null sentinel must never terminate a COPY row."""
        for value in (None, "", "\\N", "\\.", "\\t", "\n\\.\r\n", "one\\two\tthree",
                      "\f\v\b", "\u2028\U0001f4b3\u06cc"):
            escaped = encode(value)
            self.assertNotIn("\n", escaped)
            self.assertNotIn("\t", escaped)
            self.assertNotEqual(r"\.", escaped)
            self.assertEqual(value, decode(escaped))

    def test_tick_and_offset_round_trip(self):
        """A one-tick change to a lease or a lost offset must not pass as equivalent."""
        lease = Field("Due", "due_utc_ticks", "bigint")
        for value, ticks in (("0001-01-01 00:00:00", 0), ("0001-01-01 00:00:00.0000001", 1),
                             ("9999-12-31 23:59:59.9999999", 3155378975999999999)):
            self.assertEqual(str(ticks), lease.forward(value))
            self.assertEqual(value, lease.reverse(str(ticks)))
        offset = Field("Cookie", "expiration_date", "text")
        value = "2026-03-03 03:30:00.0000001+03:30"
        self.assertEqual(value, offset.reverse(offset.forward(value)))
        with self.assertRaises(ParityError):
            lease.forward(value)

    def test_invalid_amounts_and_flags_do_not_coerce(self):
        """The target must not silently round money or invent an approval flag."""
        amount = Field("Amount", "amount", "numeric")
        maximum = "79228162514264337593543950335"
        self.assertEqual(maximum, amount.forward(maximum))
        for value in (str(int(maximum) + 1), "NaN", "1e-30", "0." + "0" * 28 + "1", 1.5):
            with self.assertRaises(ParityError):
                amount.forward(value)
        for flag in (2, -1, "1"):
            with self.assertRaises(ParityError):
                Field("Flag", "flag", "boolean").forward(flag)

    def test_counter_above_remaining_rows_and_snapshot_barrier(self):
        """Deleted rows must not cause id reuse. Frozen input must reject sidecars and writes."""
        ledger = next(t for t in mappings() if t.target == "wallet_ledger_entries")
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "fixture.db"
            with closing(sqlite3.connect(path)) as db:
                db.executescript("""
                    CREATE TABLE WalletLedgerEntries(Id INTEGER PRIMARY KEY AUTOINCREMENT);
                    INSERT INTO WalletLedgerEntries VALUES (175);
                    DELETE FROM WalletLedgerEntries;
                """)
            with closing(snapshot(path)) as frozen:
                self.assertEqual(175, high_water(frozen, ledger))
                with self.assertRaises(sqlite3.OperationalError):
                    frozen.execute("INSERT INTO WalletLedgerEntries DEFAULT VALUES")
            Path(str(path) + "-wal").touch()
            with self.assertRaises(ParityError):
                snapshot(path)


if __name__ == "__main__":
    unittest.main()
