"""Strict, offline conversion between frozen SQLite files and the migrated app schema.

No network DSN, migrations, settlement, backfill, Telegram or provider calls. Use the private
runner or the fenced local socket adapter. Never print row values on failure.
"""

from contextlib import closing
from dataclasses import dataclass
from datetime import date, datetime, timedelta
from decimal import Decimal
import json
from pathlib import Path
import re
import sqlite3
import subprocess
from uuid import UUID

from cluster import DB, OPERATOR
from images import FILES, ident, require, ParityError

DESIGN = Path(__file__).resolve().parents[2] / "docs/architecture/postgresql/schema.sql"
DAY = 864_000_000_000
FRACTION = re.compile(r"(\d{4}-\d\d-\d\d)[ T](\d\d:\d\d:\d\d)(?:\.(\d{1,7}))?(Z|[+-]\d\d:\d\d)?")
ESCAPE = {"\\": "\\", "\t": "t", "\r": "r", "\n": "n", "\b": "b", "\f": "f", "\v": "v"}
UNESCAPE = {v: k for k, v in ESCAPE.items()}


def clock(text, offset=False, utc=False):
    """No float conversions. SQLite's seventh fractional digit is part of the database key."""
    match = FRACTION.fullmatch(text)
    require(match is not None, "Unsupported timestamp")
    day, time, fraction, suffix = match.groups()
    require((offset and suffix and suffix != "Z") or
            (not offset and (not suffix or (utc and suffix in ("Z", "+00:00")))), "Unproven time zone")
    instant = datetime.fromisoformat(day + "T" + time + (suffix or ""))
    if offset:
        require(abs(instant.utcoffset()) <= timedelta(hours=14) and int(suffix[-2:]) < 60, "Invalid offset")
    return (instant.toordinal() - 1) * DAY + (instant.hour * 3600 + instant.minute * 60 + instant.second) * 10_000_000 + int((fraction or "").ljust(7, "0"))


def wall(ticks):
    """Return the seven-digit SQLite DateTime format without assuming the machine time zone."""
    days, within = divmod(ticks, DAY)
    seconds, fraction = divmod(within, 10_000_000)
    suffix = f".{fraction:07d}".rstrip("0") if fraction else ""
    return f"{date.fromordinal(days + 1).isoformat()} {seconds // 3600:02}:{seconds // 60 % 60:02}:{seconds % 60:02}{suffix}"


@dataclass(frozen=True)
class Field:
    """One explicitly reviewed source column; names never come from a row or user input."""
    source: str
    target: str
    kind: str

    def forward(self, value):
        """Convert a SQLite storage value to its exact PostgreSQL COPY text or null."""
        if value is None:
            return None
        if self.target.endswith("_ticks"):
            return str(clock(value, utc=self.target.endswith("_utc_ticks")))
        if self.kind in ("integer", "bigint", "boolean"):
            require(type(value) is int, "Unexpected SQLite integer storage class")
            if self.kind == "boolean":
                require(value in (0, 1), "Invalid flag")
                return "t" if value else "f"
            limit = 2**31 if self.kind == "integer" else 2**63
            require(-limit <= value < limit, "Integer overflow")
            return str(value)
        require(isinstance(value, str) and "\0" not in value, "Invalid SQLite text")
        if self.kind == "numeric":
            require(re.fullmatch(r"-?\d+(?:\.\d+)?", value), "Invalid financial decimal")
            amount = Decimal(value)
            require(amount.is_finite() and amount.as_tuple().exponent >= -28 and
                    int("".join(map(str, amount.as_tuple().digits))) <= 79228162514264337593543950335,
                    "Decimal outside CLR range")
            return format(amount, "f")
        if self.kind == "date":
            require(clock(value) % DAY == 0, "Non-midnight grant date")
            return value[:10]
        if self.kind == "uuid":
            return str(UUID(value))
        if self.target == "expiration_date":
            clock(value, offset=True)
            return datetime.fromisoformat(value).isoformat(timespec="seconds")[:19] + f".{clock(value, True) % 10000000:07d}" + value[-6:]
        if self.target == "addresses":
            ids = json.loads(value)
            require(type(ids) is list and 0 < len(ids) <= 256 and
                    all(type(x) is int and 0 < x < 2**63 for x in ids), "Invalid broadcast recipients")
        require(self.kind == "text", "Unsupported column")
        return value

    def reverse(self, text):
        """Produce a value accepted by the SQLite EF reader, without losing precision."""
        if text is None:
            return None
        if self.target.endswith("_ticks"):
            return wall(int(text))
        if self.kind in ("integer", "bigint"):
            return int(text)
        if self.kind == "boolean":
            return {"t": 1, "f": 0}[text]
        if self.kind == "date":
            return text + " 00:00:00"
        if self.kind == "uuid":
            return str(UUID(text)).upper()
        if self.target == "expiration_date":
            return wall(clock(text, offset=True)) + text[-6:]
        return text


@dataclass(frozen=True)
class Mapping:
    """Cross-store identity includes the file. The two Users tables are never merged."""
    file: str
    source: str
    target: str
    fields: tuple[Field, ...]
    keys: tuple[int, ...]
    identity: Field | None

    def source_rows(self, conn):
        """Read by explicit name, not by a deployment-specific physical column position."""
        columns = ", ".join(ident(f.source) for f in self.fields)
        return conn.execute(f"SELECT {columns} FROM {ident(self.source)}")

    def canonical(self, row):
        """Validate storage domains before COPY. No value appears in the diagnostic."""
        result = []
        for field, value in zip(self.fields, row, strict=True):
            try:
                result.append(field.forward(value))
            except Exception:
                raise ParityError(f"Unsupported value at {self.target}.{field.target}") from None
        return tuple(result)

    def key(self, canonical):
        """Canonical primary-key tuple in declared order, not a text concatenation."""
        return tuple(canonical[i] for i in self.keys)


def mappings():
    """Extract only the explicit source annotations from the reviewed ERD, never guess names."""
    ddl = DESIGN.read_text(encoding="utf-8")
    result = []
    for file, source, target, body in re.findall(
            r"-- Source: ([^/\n]+)/(\w+)\nCREATE TABLE app\.(\w+) \(\n([\s\S]+?)\n\);", ddl):
        require(file in FILES.values(), "Unknown store")
        fields = tuple(Field(origin, name, kind) for name, kind, origin in
                       re.findall(r"^    (\w+) (\w+).*? -- (\w+)", body, re.M))
        by_name = {f.target: i for i, f in enumerate(fields)}
        require(len(by_name) == len(fields) == len({f.source for f in fields}), "Duplicate field")
        keys = re.search(r"PRIMARY KEY \(([^)]+)\)", body)[1].split(", ")
        auto = re.findall(r"^    (\w+) \w+ GENERATED BY DEFAULT AS IDENTITY", body, re.M)
        require(not auto or auto == keys and len(auto) == 1, "Invalid identity")
        result.append(Mapping(file, source, target, fields, tuple(by_name[k] for k in keys),
                              fields[by_name[auto[0]]] if auto else None))
    require(len(result) == len({t.target for t in result}) == len({(t.file, t.source) for t in result}) == 55
            and sum(len(t.fields) for t in result) == 1075 and sum(t.identity is not None for t in result) == 31,
            "The transfer contract needs review")
    return result


def pg_io(pg, sql):
    """Bounded COPY via pipes only. A psql exception or error detail can contain personal information."""
    if hasattr(pg, "copy"):
        return pg.copy(sql)
    result = subprocess.run([pg.bin / "psql", "-X", "-qAtw", "-h", str(pg.root), "-p", "55439",
                             "-U", OPERATOR, "-d", DB, "-v", "ON_ERROR_STOP=1", "-v", "VERBOSITY=sqlstate"],
                            cwd=pg.root, input=sql.encode(), env=pg.env, capture_output=True, timeout=120)
    require(result.returncode == 0, "PostgreSQL rejected the data transfer")
    return result.stdout.decode("utf-8")


def encode(value):
    """Escape COPY controls including literal backslash-N and the psql end marker."""
    return r"\N" if value is None else value.translate(TRANSLATE)


TRANSLATE = str.maketrans({k: "\\" + v for k, v in ESCAPE.items()})


def decode(value):
    """Decode PostgreSQL text COPY without treating arbitrary Unicode separators as row breaks."""
    if value == r"\N":
        return None
    return re.sub(r"\\(.)", lambda m: UNESCAPE[m[1]], value) if "\\" in value else value


def snapshot(path):
    """Open an already complete, standalone SQLite backup; never a live WAL database."""
    require(path.is_file() and not path.is_symlink() and not any(
        Path(str(path) + suffix).exists() for suffix in ("-wal", "-journal", "-shm")), "Not a frozen SQLite backup")
    conn = sqlite3.connect(path.as_uri() + "?mode=ro&immutable=1", uri=True)
    conn.execute("PRAGMA trusted_schema=OFF")
    conn.execute("PRAGMA query_only=ON")
    return conn


def healthy(conn):
    """Integrity, foreign keys and migration locks must be clean before accepting a file."""
    require(conn.execute("PRAGMA integrity_check").fetchall() == [("ok",)], "SQLite integrity check failed")
    require(not conn.execute("PRAGMA foreign_key_check").fetchone(), "SQLite foreign key check failed")


def verify_schema(db, template, tables):
    """Reject drift rather than ingest an unrecognized real table, index, migration or column."""
    healthy(db)
    def inventory(conn):
        return set(conn.execute("SELECT type, name FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'"))
    require(inventory(db) == inventory(template), "Source schema inventory mismatch")
    names = {name for kind, name in inventory(db) if kind == "table"}
    if "__EFMigrationsHistory" in names:
        require({r[0] for r in db.execute("SELECT MigrationId FROM __EFMigrationsHistory")} ==
                {r[0] for r in template.execute("SELECT MigrationId FROM __EFMigrationsHistory")},
                "Unknown migration history")
        require(not db.execute("SELECT 1 FROM __EFMigrationsLock").fetchone(), "Migration in progress")
        names -= {"__EFMigrationsHistory", "__EFMigrationsLock"}
    require(names == {t.source for t in tables}, "Missing application table")
    for t in tables:
        columns = lambda conn: {r[1:] for r in conn.execute(f"PRAGMA table_xinfo({ident(t.source)})")}
        require(columns(db) == columns(template) and {r[0] for r in columns(db)} == {f.source for f in t.fields},
                f"Source columns differ: {t.target}")
        keys = [r[0] for r in sorted(columns(db), key=lambda r: r[4]) if r[4]]
        require(keys == [t.fields[i].source for i in t.keys], f"Key mismatch: {t.target}")
        for pragma in ("foreign_key_list", "index_list"):
            query = f"PRAGMA {pragma}({ident(t.source)})"
            start = 1 if pragma == "index_list" else 0
            require({r[start:] for r in db.execute(query)} == {r[start:] for r in template.execute(query)},
                    f"Source constraint mismatch: {t.target}")
        for _, name, *_ in db.execute(f"PRAGMA index_list({ident(t.source)})"):
            query = "SELECT name,desc,coll,key FROM pragma_index_xinfo(?) ORDER BY seqno"
            require(db.execute(query, (name,)).fetchall() == template.execute(query, (name,)).fetchall(),
                    f"Index mismatch: {t.target}")
            definition = "SELECT sql FROM sqlite_schema WHERE type='index' AND name=?"
            require(db.execute(definition, (name,)).fetchone() == template.execute(definition, (name,)).fetchone(),
                    f"Index definition drift: {t.target}")
        if t.identity:
            require("AUTOINCREMENT" in db.execute("SELECT sql FROM sqlite_schema WHERE type='table' AND name=?",
                                                  (t.source,)).fetchone()[0].upper(), "Missing SQLite sequence")


def high_water(db, table):
    """Counters can be higher than all remaining primary keys, even in an empty table."""
    seq = db.execute("SELECT seq FROM sqlite_sequence WHERE name=?", (table.source,)).fetchall()
    require(len(seq) <= 1, "Duplicate SQLite counter")
    require(not seq or type(seq[0][0]) is int and seq[0][0] >= 0, "Invalid SQLite counter")
    high = db.execute(f"SELECT max({ident(table.identity.source)}) FROM {ident(table.source)}").fetchone()[0]
    result = max(0, high or 0, seq[0][0] if seq else 0)
    require(result < (2**31-1 if table.identity.kind == "integer" else 2**63-1), "Exhausted identity")
    return result


def load(pg, sources, templates, tables, *, rehearsal=True):
    """One atomic COPY into an empty, isolated migration target. No replay after errors."""
    for file, conn in sources.items():
        verify_schema(conn, templates[file], [t for t in tables if t.file == file])
    sql = ["BEGIN;", "SET LOCAL statement_timeout='60s';"]
    # Identity reseeds use transactional RESTART, never non-transactional setval on a shared writer.
    for t in tables:
        src = sources[t.file]
        names = ", ".join(ident(f.target) for f in t.fields)
        sql.append(f"COPY app.{ident(t.target)} ({names}) FROM STDIN;")
        for row in t.source_rows(src):
            sql.append("\t".join(encode(x) for x in t.canonical(row)))
        sql.append(r"\.")
        if t.identity:
            sql.append(f"ALTER TABLE app.{ident(t.target)} ALTER COLUMN {ident(t.identity.target)} "
                       f"RESTART WITH {high_water(src, t) + 1};")
    body = "\n".join(sql)
    # Prove COPY and the transactional sequence restarts are discarded together on disconnect.
    # This is a disposable database with no active application role, never a retry of an uncertain commit.
    counts = " UNION ALL ".join(f"SELECT 1 FROM app.{ident(t.target)}" for t in tables)
    empty = f"SELECT NOT EXISTS ({counts});"
    require(pg.sql(empty) == "t", "Nonempty migration destination")
    require(all(counter(pg, t) == 0 for t in tables if t.identity), "Used migration destination")
    if rehearsal:
        pg_io(pg, body + "\n")
        require(pg.sql(empty) == "t" and all(counter(pg, t) == 0 for t in tables if t.identity),
                "Uncommitted import survived disconnect")
        print("PASS: disconnect before commit left no rows or sequence changes", flush=True)
    pg_io(pg, body + "\nCOMMIT;\nANALYZE;\n")


def postgres_rows(pg, table):
    """Use the fenced snapshot, decoding COPY in memory without writing a data dump."""
    columns = ", ".join(ident(f.target) for f in table.fields)
    data = pg_io(pg, f"COPY (SELECT 1, {columns} FROM app.{ident(table.target)}) TO STDOUT;")
    for line in data.split("\n"):
        if line:
            marker, *items = line.split("\t")
            require(marker == "1" and len(items) == len(table.fields), "Invalid COPY framing")
            yield tuple(map(decode, items))


def counter(pg, table):
    """Read sequence state without consuming the next ID. No writers may run during export."""
    seq = pg.sql(f"SELECT pg_get_serial_sequence('app.{table.target}', '{table.identity.target}');")
    require(re.fullmatch(r"app\.[a-z0-9_]+", seq), "Invalid sequence name")
    return int(pg.sql(f"SELECT last_value - CASE WHEN is_called THEN 0 ELSE 1 END FROM {seq};"))


def compare_and_export(pg, sources, templates, tables, output, *, additions=None, advances=None, latest=False):
    """Check every field, including all keys, raw payloads and partial workflows, before accepting a reverse export.

    additions and advances describe independently expected row and sequence changes for isolated test writes.
    latest is for a fenced post-write return only: PostgreSQL is authoritative. Retain old SQLite
    encodings only for unchanged fields. Require a second strict comparison against the output.
    The caller discards the entire scratch directory on any failure. No file replaces a source.
    """
    output.mkdir(mode=0o700)
    total = 0
    for file, db in sources.items():
        with closing(sqlite3.connect(output / file)) as target:
            # Clone the schema created by the real application, not the original data.
            templates[file].backup(target)
            target.execute("PRAGMA foreign_keys=ON")
            target.execute("BEGIN IMMEDIATE")
            # Historical migrations bootstrap a route and the log store bootstraps a singleton.
            # Remove only these defaults in the NEW destination, even if absent from the snapshot.
            for t in (m for m in tables if m.file == file):
                if t.source in ("BotInstances", "DatabaseBackupState"):
                    target.execute(f"DELETE FROM {ident(t.source)}")
                require(not target.execute(f"SELECT 1 FROM {ident(t.source)} LIMIT 1").fetchone(),
                        f"Unexpected template seed: {t.target}")
            if file != FILES["operations"]:
                target.execute("DELETE FROM __EFMigrationsHistory")
                target.executemany("INSERT INTO __EFMigrationsHistory(MigrationId,ProductVersion) VALUES (?,?)",
                                   db.execute("SELECT MigrationId,ProductVersion FROM __EFMigrationsHistory"))
            for t in (m for m in tables if m.file == file):
                expected = {}
                for original in t.source_rows(db):
                    values = t.canonical(original)
                    expected[t.key(values)] = (values, original)
                if additions:
                    additions(t, expected)
                require(latest or len(expected) == pg_count(pg, t), f"Count mismatch: {t.target}")
                names = ", ".join(ident(f.source) for f in t.fields)
                bindings = ",".join("?" for _ in t.fields)
                insert = f"INSERT INTO {ident(t.source)} ({names}) VALUES ({bindings})"
                checked = {}
                for values in postgres_rows(pg, t):
                    key = t.key(values)
                    require(latest or key in expected, f"Unexpected primary key: {t.target}")
                    if latest:
                        wanted = values
                        original = expected[key][1] if key in expected else tuple(
                            field.reverse(value) for field, value in zip(t.fields, values, strict=True))
                    else:
                        wanted, original = expected.pop(key)
                    restored = []
                    for f, current, before, raw in zip(t.fields, values, wanted, original, strict=True):
                        require(current == before, f"Value mismatch: {t.target}.{f.target}")
                        decoded = f.reverse(current)
                        require(f.forward(decoded) == current, f"Reverse mismatch: {t.target}.{f.target}")
                        # Preserve SQLite's exact legacy spelling only after independent reverse conversion.
                        # New writes must have a reversible value even when no legacy representation exists.
                        restored.append(raw if decoded != raw and f.forward(raw) == current else decoded)
                    try:
                        target.execute(insert, restored)
                    except sqlite3.Error as exc:
                        raise ParityError(f"Destination rejected {t.target}: {exc.sqlite_errorname}") from None
                    checked[key] = tuple(restored)
                require(latest or not expected, f"Missing record: {t.target}")
                for row in t.source_rows(target):
                    key = t.key(t.canonical(row))
                    require(checked.pop(key, None) == row, f"SQLite readback mismatch: {t.target}")
                    total += 1
                require(not checked, f"SQLite rows missing: {t.target}")
                if t.identity:
                    high = counter(pg, t)
                    baseline = high_water(db, t) + (advances or {}).get(t.target, 0)
                    require((high >= baseline if latest else high == baseline)
                            and high >= high_water(target, t), f"Sequence mismatch: {t.target}")
                    target.execute("DELETE FROM sqlite_sequence WHERE name=?", (t.source,))
                    if high or db.execute("SELECT 1 FROM sqlite_sequence WHERE name=?", (t.source,)).fetchone():
                        target.execute("INSERT INTO sqlite_sequence(name,seq) VALUES (?,?)", (t.source, high))
                    require(high == high_water(target, t), "Unsafe SQLite counter")
            target.commit()
            healthy(target)
            require(target.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0] == 0, "Busy reverse export")
    return total


def pg_count(pg, table):
    """Return only the application row count, not customer values."""
    return int(pg.sql(f"SELECT count(*) FROM app.{ident(table.target)};"))
