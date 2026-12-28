"""Lossless bridge for the *fixture's* current SQLite storage classes, keys and indexes.

The lab deliberately preserves EF's text timestamps/decimals and exact case. This is
not a new EF provider or a general importer. Reject unreviewed DDL rather than
silently dropping part of a constraint. No operator path or SQL is accepted.
"""

from dataclasses import dataclass
from hashlib import sha256
from pathlib import Path
import json
import re
import sqlite3


FILES = {"wallet": "credentials.db", "workflow": "users.db", "operations": "telegram-log-outbox.db"}
TYPES = {"INTEGER": "bigint", "TEXT": "text"}
CHECKS = {
    ("workflow", "ReferralRelationships"): '"ReferrerTelegramUserId" <> "ReferredTelegramUserId"',
    ("operations", "DatabaseBackupState"): "Id=1",
}


class ParityError(RuntimeError):
    """Handover must stop before enabling either writer."""


def require(ok, reason):
    """Checks stay active even when the interpreter runs with optimizations."""
    if not ok:
        raise ParityError(reason)


def ident(name):
    require(re.fullmatch(r"[a-zA-Z_][a-zA-Z_0-9]{0,62}", name), "Invalid or oversized identifier")
    return '"' + name + '"'


def index_id(name):
    # PG silently truncates identifiers at 63 bytes; the SQLite model has long,
    # otherwise colliding composite index names.
    if len(name) > 63:
        name = name[:45] + "_" + sha256(name.encode()).hexdigest()[:16]
    return ident(name)


def check_sql(key, ddl):
    found = re.findall(r"\bCHECK\s*\(([^()]*)\)", ddl, re.I)
    expected = CHECKS.get(key)
    require(len(found) == len(re.findall(r"\bCHECK\b", ddl, re.I))
            and found == ([expected] if expected else []), f"Unsupported check: {key}")
    if key == ("operations", "DatabaseBackupState"):
        return ['CHECK ("Id"=1)']
    return [f"CHECK ({expected})"] if expected else []


def indexes(db, table, qualified):
    for _, name, unique, origin, partial in db.execute(f"PRAGMA index_list({ident(table)})"):
        if origin == "pk":
            continue
        parts = []
        for _, cid, field, desc, collation, key in db.execute("SELECT * FROM pragma_index_xinfo(?)", (name,)):
            if key:
                require(cid >= 0 and collation == "BINARY", f"Unsupported index: {table}")
                parts.append(ident(field) + (" DESC" if desc else ""))
        predicate = ""
        if partial:
            ddl, = db.execute("SELECT sql FROM sqlite_master WHERE name=?", (name,)).fetchone()
            predicate = ddl.partition(" WHERE ")[2]
            require(re.fullmatch(r'''"[A-Za-z0-9_]+" (?:IS NOT NULL|= [01]|= '[a-z_]+'|IN \('[a-z_]+'(?:,'[a-z_]+')*\))''',
                                 predicate), f"Unsupported predicate: {table}")
            predicate = " WHERE " + predicate
        yield (f"CREATE {'UNIQUE ' if unique else ''}INDEX {index_id(name)} "
               f"ON {qualified} ({', '.join(parts)}){predicate};")


def relations(db, table, schema, qualified):
    for _, seq, parent, field, ref, update, delete, match in db.execute(f"PRAGMA foreign_key_list({ident(table)})"):
        require(seq == 0 and update == "NO ACTION" and delete in ("CASCADE", "RESTRICT")
                and match == "NONE", f"Unsupported relationship: {table}")
        yield (f"ALTER TABLE {qualified} ADD FOREIGN KEY ({ident(field)}) "
               f"REFERENCES {ident(schema)}.{ident(parent)} ({ident(ref)}) ON DELETE {delete};")


@dataclass(frozen=True)
class Table:
    """One table in the compatibility schema, with separately applied relationship checks."""

    schema: str
    name: str
    fields: tuple[str, ...]
    identity: str | None
    create: str
    constraints: tuple[str, ...]

    @property
    def key(self):
        return f"{self.schema}.{self.name}"

    @property
    def qualified(self):
        return f"{ident(self.schema)}.{ident(self.name)}"

    @property
    def sequence(self):
        return f"pg_get_serial_sequence('{self.qualified}', '{self.identity}')"

    @classmethod
    def read(cls, db, schema, name, ddl):
        require(not re.search(r"\b(COLLATE|VIRTUAL|GENERATED|DEFERRABLE|WITHOUT|STRICT)\b", ddl, re.I),
                f"Unsupported SQLite syntax: {name}")
        qualified = f"{ident(schema)}.{ident(name)}"
        columns = list(db.execute(f"PRAGMA table_xinfo({ident(name)})"))
        primary = [c[1] for c in sorted(columns, key=lambda c: c[5]) if c[5]]
        require(primary, f"Missing primary key: {name}")
        auto = bool(re.search(r"\bAUTOINCREMENT\b", ddl, re.I))
        require(not auto or len(primary) == 1, "Composite identity")
        identity = primary[0] if auto else None
        definitions = []
        for _, field, sql_type, required, default, _, hidden in columns:
            require(not hidden and sql_type in TYPES, f"Unsupported storage class: {name}")
            definition = f"{ident(field)} {TYPES[sql_type]}"
            if field == identity:
                require(sql_type == "INTEGER" and default is None, f"Invalid identity: {name}")
                definition += " GENERATED BY DEFAULT AS IDENTITY"
            if required:
                definition += " NOT NULL"
            if default is not None:
                require(re.fullmatch(r"[01]|'[a-z_0-9: -]*'", default), f"Unsupported default: {name}")
                definition += " DEFAULT " + default
            definitions.append(definition)
        definitions.append(f"PRIMARY KEY ({', '.join(map(ident, primary))})")
        definitions.extend(check_sql((schema, name), ddl))
        create = f"CREATE TABLE {qualified} ({', '.join(definitions)});"
        return cls(schema, name, tuple(c[1] for c in columns), identity, create,
                   (*indexes(db, name, qualified), *relations(db, name, schema, qualified)))


@dataclass
class Image:
    """All logical rows and AUTOINCREMENT high-water marks from one fenced point."""

    rows: dict[str, list[tuple]]
    high: dict[str, int]

    def compare(self, other):
        require(self.rows.keys() == other.rows.keys(), "Table inventory mismatch")
        for key, rows in self.rows.items():
            actual = other.rows[key]
            require(len(actual) == len(rows), f"Row count mismatch: {key}")
            # Exact multiset comparison includes nullable fields, claim state, IDs
            # and JSON/text bytes, not just a sum that can hide swapped balances.
            require(sorted(map(repr, actual)) == sorted(map(repr, rows)), f"Value mismatch: {key}")
        require(self.high == other.high, "Sequence mismatch")


def capture_sqlite(connections):
    tables, rows, high = [], {}, {}
    for schema, db in connections.items():
        require(db.execute("PRAGMA integrity_check").fetchall() == [("ok",)], f"Damaged {schema}")
        require(not db.execute("PRAGMA foreign_key_check").fetchall(), f"Broken link: {schema}")
        require(not db.execute("SELECT 1 FROM sqlite_master WHERE type IN ('view','trigger')").fetchone(),
                f"Unsupported schema object: {schema}")
        for name, sql in db.execute("SELECT name, sql FROM sqlite_master WHERE type='table' ORDER BY name"):
            if name == "sqlite_sequence":
                continue
            table = Table.read(db, schema, name, sql)
            tables.append(table)
            rows[table.key] = db.execute(f"SELECT * FROM {ident(name)}").fetchall()
            if table.identity:
                counter = db.execute("SELECT seq FROM sqlite_sequence WHERE name=?", (name,)).fetchone()
                high[table.key] = counter[0] if counter else 0
    return tables, Image(rows, high)


def copy_field(value):
    if value is None:
        return r"\N"
    if isinstance(value, int):
        return str(value)
    require(isinstance(value, str) and "\0" not in value, "Unrepresentable SQLite value")
    return value.translate(str.maketrans({"\\": r"\\", "\t": r"\t", "\n": r"\n", "\r": r"\r"}))


def import_postgres(pg, tables, image):
    """Publish nothing until every FK, partial index and row has validated in one transaction."""
    statements = ["BEGIN;"]
    for schema in FILES:
        statements.append(f"CREATE SCHEMA {ident(schema)};")
    for table in tables:
        statements.append(table.create)
        rows = image.rows[table.key]
        if rows:
            statements.append(f"COPY {table.qualified} FROM STDIN;")
            statements.extend("\t".join(map(copy_field, row)) for row in rows)
            statements.append(r"\.")
        high = image.high.get(table.key, 0)
        if high:
            require(type(high) is int and high > 0, "Invalid SQLite sequence")
            statements.append(f"SELECT setval({table.sequence}, {high}, true);")
    for table in tables:
        statements.extend(table.constraints)
    pg.sql("\n".join([*statements, "COMMIT;"]))


def capture_postgres(pg, tables, *, negative_control=None):
    """Read only after writer fencing: sequence values are not transactional under MVCC."""
    queries = [
        ("BEGIN ISOLATION LEVEL REPEATABLE READ; " + negative_control if negative_control
         else "BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;"),
        """SELECT table_schema || '.' || table_name FROM information_schema.tables
           WHERE table_schema IN ('wallet','workflow','operations') ORDER BY 1;""",
    ]
    for table in tables:
        seq = f"COALESCE(pg_sequence_last_value({table.sequence}::regclass), 0)" if table.identity else "NULL"
        queries.append(f"""SELECT json_build_array('{table.key}', {seq},
                            (SELECT json_agg(row_to_json(r)) FROM {table.qualified} r));""")
    output = pg.sql("\n".join([*queries, "ROLLBACK;"])).split("\n")
    inventory = {t.key for t in tables}
    require(set(output[:len(tables)]) == inventory, "Unexpected PostgreSQL schema inventory")
    rows, high = {}, {}
    for line, table in zip(output[len(tables):], tables, strict=True):
        key, seq, values = json.loads(line)
        require(key == table.key, "Bad table envelope")
        rows[key] = []
        for row in values or []:
            require(tuple(row) == table.fields, f"Column drift: {key}")
            rows[key].append(tuple(row.values()))
        if seq is not None:
            high[key] = seq
    return Image(rows, high)


def export_sqlite(directory: Path, connections, tables, image):
    """Rebuild fresh files using the source DDL but *new* data. Never rewind the original files."""
    directory.mkdir()
    for schema, source in connections.items():
        target = sqlite3.connect(directory / FILES[schema])
        try:
            target.execute("PRAGMA foreign_keys=ON")
            target.execute("BEGIN IMMEDIATE")
            target.execute("PRAGMA defer_foreign_keys=ON")
            ddl = source.execute("""SELECT sql FROM sqlite_master WHERE type IN ('table','index')
                                    AND name <> 'sqlite_sequence' AND sql IS NOT NULL ORDER BY type DESC""")
            for statement, in ddl:
                target.execute(statement)
            for table in tables:
                if table.schema != schema:
                    continue
                placeholders = ",".join("?" for _ in table.fields)
                target.executemany(f"INSERT INTO {ident(table.name)} VALUES ({placeholders})", image.rows[table.key])
                if table.identity:
                    high = image.high[table.key]
                    # A deleted highest id must never be reused on reverse handover.
                    target.execute("DELETE FROM sqlite_sequence WHERE name=?", (table.name,))
                    if high or source.execute("SELECT 1 FROM sqlite_sequence WHERE name=?", (table.name,)).fetchone():
                        target.execute("INSERT INTO sqlite_sequence(name,seq) VALUES (?,?)", (table.name, high))
            target.commit()
        finally:
            target.close()
