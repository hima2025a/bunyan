#!/usr/bin/env python3
"""يقارن مخطط SQLite بمخطط PostgreSQL: الجداول، الأعمدة، الفهارس، المفاتيح الأجنبية، الـTriggers.

    python3 scripts/compare-schema.py --sqlite bunyan.db --postgres bunyan_fresh

يحتاج psql في PATH، وsqlite3 (مكتبة Python القياسية). يخرج بكود 1 لو اختلف أي شيء.
"""
import argparse
import sqlite3
import subprocess
import sys

PG_RULES = {"r": "RESTRICT", "a": "NO ACTION", "c": "CASCADE", "n": "SET NULL", "d": "SET DEFAULT"}
PG_ONLY_TRIGGERS = {"trg_documents_truncate", "trg_journalentries_truncate", "trg_journallines_truncate"}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--sqlite", required=True, help="مسار ملف قاعدة SQLite")
    parser.add_argument("--postgres", required=True, help="اسم قاعدة PostgreSQL")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--user", default="postgres")
    args = parser.parse_args()

    def pg(sql: str) -> list[str]:
        cmd = ["psql", "-h", args.host, "-U", args.user, "-d", args.postgres, "-tAF", "|", "-c", sql]
        out = subprocess.run(cmd, capture_output=True, text=True, check=True).stdout
        return [line for line in out.strip().split("\n") if line]

    con = sqlite3.connect(args.sqlite)
    cur = con.cursor()

    def q(sql: str, params: tuple = ()) -> list[tuple]:
        return cur.execute(sql, params).fetchall()

    def internal(name: str) -> bool:
        return name.startswith("__EF") or name.startswith("sqlite_")

    sq_tables = sorted(r[0] for r in q("select name from sqlite_master where type='table'") if not internal(r[0]))
    pg_tables = sorted(t for t in pg("select tablename from pg_tables where schemaname='public'") if not internal(t))

    def sq_columns(table: str) -> list[tuple]:
        return [(r[1], r[3]) for r in q(f'pragma table_info("{table}")')]

    def pg_columns(table: str) -> list[tuple]:
        rows = pg("select column_name, is_nullable from information_schema.columns "
                  f"where table_name='{table}' and table_schema='public'")
        return [(name, 1 if nullable == "NO" else 0) for name, nullable in (row.split("|") for row in rows)]

    def sq_primary_keys() -> dict[str, tuple]:
        keys = {}
        for table in sq_tables:
            columns = sorted(r[1] for r in q(f'pragma table_info("{table}")') if r[5])
            keys[table] = tuple(columns)
        return keys

    def pg_primary_keys() -> dict[str, tuple]:
        keys = {}
        for row in pg("""
                select t.relname, array_to_string(array_agg(a.attname order by a.attname), ',')
                from pg_index i
                join pg_class t on t.oid = i.indrelid
                join pg_attribute a on a.attrelid = t.oid and a.attnum = any(i.indkey)
                where i.indisprimary and t.relnamespace = 'public'::regnamespace
                group by t.relname"""):
            table, columns = row.split("|")
            keys[table] = tuple(sorted(columns.split(",")))
        return keys

    def sq_indexes() -> set:
        found = set()
        for name, table in q("select name, tbl_name from sqlite_master where type='index'").copy():
            if internal(table):
                continue
            columns = tuple(sorted(r[2] for r in q(f'pragma index_info("{name}")')))
            unique = next((r[2] for r in q(f'pragma index_list("{table}")') if r[1] == name), 0)
            found.add((table, columns, unique))
        return found

    def pg_indexes() -> set:
        found = set()
        rows = pg("""
            select t.relname, i.indisunique,
                   array_to_string(array_agg(a.attname order by a.attname), ',')
            from pg_index i
            join pg_class t on t.oid = i.indrelid
            join pg_class ix on ix.oid = i.indexrelid
            join pg_attribute a on a.attrelid = t.oid and a.attnum = any(i.indkey)
            where t.relkind = 'r' and t.relnamespace = 'public'::regnamespace
            group by t.relname, ix.relname, i.indisunique""")
        for row in rows:
            table, unique, columns = row.split("|")
            if internal(table):
                continue
            found.add((table, tuple(sorted(columns.split(","))), 1 if unique == "t" else 0))
        return found

    def sq_foreign_keys() -> set:
        found = set()
        for table in sq_tables:
            groups: dict[int, list[tuple]] = {}
            for row in q(f'pragma foreign_key_list("{table}")'):
                groups.setdefault(row[0], []).append((row[3], row[2], row[4], row[6]))
            for group in groups.values():
                found.add((table,
                           tuple(sorted(column[0] for column in group)),
                           group[0][1],
                           tuple(sorted(column[2] for column in group)),
                           group[0][3]))
        return found

    def pg_foreign_keys() -> set:
        found = set()
        rows = pg("""
            select c.conrelid::regclass::text,
                   (select string_agg(a.attname, ',' order by a.attname) from unnest(c.conkey) k
                      join pg_attribute a on a.attrelid = c.conrelid and a.attnum = k),
                   c.confrelid::regclass::text,
                   (select string_agg(a.attname, ',' order by a.attname) from unnest(c.confkey) k
                      join pg_attribute a on a.attrelid = c.confrelid and a.attnum = k),
                   c.confdeltype
            from pg_constraint c
            where c.contype = 'f' and c.connamespace = 'public'::regnamespace""")
        for row in rows:
            child, child_columns, parent, parent_columns, rule = row.split("|")
            found.add((child.replace('"', ""),
                       tuple(sorted(child_columns.split(","))),
                       parent.replace('"', ""),
                       tuple(sorted(parent_columns.split(","))),
                       PG_RULES[rule]))
        return found

    ok = True

    def report(label: str, sqlite_value, postgres_value, show=None) -> None:
        nonlocal ok
        same = sqlite_value == postgres_value
        ok = ok and same
        print(f"{label}: {'متطابق' if same else 'مختلف'}")
        if not same and show:
            show(sqlite_value, postgres_value)

    report("الجداول", sq_tables, pg_tables,
           lambda a, b: print("   الفرق:", set(a) ^ set(b)))

    column_diffs = [t for t in sq_tables if sorted(sq_columns(t)) != sorted(pg_columns(t))]
    ok = ok and not column_diffs
    print(f"الأعمدة: {'متطابق' if not column_diffs else 'مختلف'} "
          f"({sum(len(sq_columns(t)) for t in sq_tables)} عمودًا في كل مزود)")
    for table in column_diffs:
        print(f"   {table}: sqlite={sq_columns(table)} postgres={pg_columns(table)}")

    # فهرس المفتاح الأساسي ضمني في SQLite (rowid) وصريح في PostgreSQL: يُستبعد من المقارنة.
    sq_pk, pg_pk = sq_primary_keys(), pg_primary_keys()
    sq_idx = {i for i in sq_indexes() if i[1] != sq_pk.get(i[0])}
    pg_idx = {i for i in pg_indexes() if i[1] != pg_pk.get(i[0])}
    report(f"الفهارس ({len(sq_idx)})", sq_idx, pg_idx,
           lambda a, b: [print("   SQLite فقط:", x) for x in sorted(a - b, key=str)] +
                        [print("   PostgreSQL فقط:", x) for x in sorted(b - a, key=str)])

    sq_fk, pg_fk = sq_foreign_keys(), pg_foreign_keys()
    report(f"المفاتيح الأجنبية ({len(sq_fk)})", sq_fk, pg_fk,
           lambda a, b: [print("   الفرق:", x) for x in sorted(a ^ b, key=str)])

    sq_trg = {r[0] for r in q("select name from sqlite_master where type='trigger'")}
    pg_trg = set(pg("select tgname from pg_trigger where not tgisinternal")) - PG_ONLY_TRIGGERS
    report(f"الـTriggers ({len(sq_trg)})", sq_trg, pg_trg,
           lambda a, b: print("   الفرق:", a ^ b))

    print("النتيجة:", "المزودان متطابقان." if ok else "هناك اختلاف.")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
