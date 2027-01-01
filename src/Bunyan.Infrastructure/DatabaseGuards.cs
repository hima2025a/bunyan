using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// حماية على مستوى القاعدة. قائمة الأعمدة المحمية صريحة: أي عمود جديد في Documents
/// يجب إضافته هنا، ويكشف ذلك اختبار Every_document_column_is_immutable.
/// من يملك ملف SQLite يستطيع حذف الـTriggers؛ هي تمنع الخطأ لا العبث المتعمد.
/// </summary>
public static class DatabaseGuards
{
    public static async Task InstallAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        var sqlite = db.Database.ProviderName!.Contains("Sqlite", StringComparison.Ordinal);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var sql in sqlite ? Sqlite : Postgres)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
        await tx.CommitAsync(ct);
    }

    internal static readonly string[] Sqlite =
    [
        """
        DROP TRIGGER IF EXISTS trg_doc_insert
        """,
        """
        CREATE TRIGGER trg_doc_insert BEFORE INSERT ON "Documents"
        WHEN NEW."Status" = 2 OR EXISTS (SELECT 1 FROM "Documents" d WHERE d."Id" = NEW."Id"
          OR (d."CompanyId" = NEW."CompanyId" AND (d."OperationId" = NEW."OperationId"
          OR (d."DocType" = NEW."DocType" AND d."Year" = NEW."Year" AND d."Number" = NEW."Number"))))
        BEGIN SELECT RAISE(ABORT, 'invalid document insert'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_doc_delete
        """,
        """
        CREATE TRIGGER trg_doc_delete BEFORE DELETE ON "Documents"
        WHEN OLD."Status" <> 0
        BEGIN SELECT RAISE(ABORT, 'posted document'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_doc_update
        """,
        """
        CREATE TRIGGER trg_doc_update BEFORE UPDATE ON "Documents"
        WHEN OLD."Status" = 2 OR (OLD."Status" = 1 AND (
        NEW."Id" IS NOT OLD."Id" OR NEW."CompanyId" IS NOT OLD."CompanyId" OR NEW."DocType" IS NOT OLD."DocType" OR NEW."Year" IS NOT OLD."Year" OR NEW."Number" IS NOT OLD."Number" OR NEW."DocDate" IS NOT OLD."DocDate" OR NEW."CreatedAtUtc" IS NOT OLD."CreatedAtUtc" OR NEW."OperationId" IS NOT OLD."OperationId" OR NEW."RequestHash" IS NOT OLD."RequestHash" OR NEW."ProjectId" IS NOT OLD."ProjectId"
        OR NOT COALESCE((NEW."Status" = 2 AND NEW."CancelReason" IS NOT NULL AND LENGTH(TRIM(NEW."CancelReason")) > 0
        AND NEW."CancelledAtUtc" IS NOT NULL
        AND EXISTS (SELECT 1 FROM "JournalEntries" r WHERE r."DocumentId" = OLD."Id"
          AND r."EntryPurpose" = 'Reversal' AND r."IsSealed")), 0)))
        BEGIN SELECT RAISE(ABORT, 'posted document'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_doc_draft_cancel
        """,
        """
        CREATE TRIGGER trg_doc_draft_cancel BEFORE UPDATE ON "Documents"
        WHEN OLD."Status" = 0 AND NEW."Status" = 2
        BEGIN SELECT RAISE(ABORT, 'draft cannot be cancelled'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_insert
        """,
        """
        CREATE TRIGGER trg_entry_insert BEFORE INSERT ON "JournalEntries"
        WHEN NEW."IsSealed" OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."Id"
          OR (e."CompanyId" = NEW."CompanyId" AND e."DocumentId" = NEW."DocumentId" AND e."EntryPurpose" = NEW."EntryPurpose")
          OR (e."CompanyId" = NEW."CompanyId" AND e."ReversesEntryId" = NEW."ReversesEntryId"))
        BEGIN SELECT RAISE(ABORT, 'invalid entry insert'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_period
        """,
        """
        CREATE TRIGGER trg_entry_period BEFORE INSERT ON "JournalEntries"
        WHEN NOT EXISTS (SELECT 1 FROM "FiscalPeriods" p WHERE p."CompanyId" = NEW."CompanyId"
          AND p."Year" = CAST(strftime('%Y', NEW."EntryDate") AS INTEGER)
          AND p."Month" = CAST(strftime('%m', NEW."EntryDate") AS INTEGER) AND NOT p."IsClosed")
        BEGIN SELECT RAISE(ABORT, 'period not open'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_delete
        """,
        """
        CREATE TRIGGER trg_entry_delete BEFORE DELETE ON "JournalEntries"
        BEGIN SELECT RAISE(ABORT, 'posted entry'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_update
        """,
        """
        CREATE TRIGGER trg_entry_update BEFORE UPDATE ON "JournalEntries"
        WHEN OLD."IsSealed" OR NOT NEW."IsSealed"
        OR NEW."Id" IS NOT OLD."Id" OR NEW."CompanyId" IS NOT OLD."CompanyId" OR NEW."DocumentId" IS NOT OLD."DocumentId" OR NEW."EntryPurpose" IS NOT OLD."EntryPurpose" OR NEW."ReversesEntryId" IS NOT OLD."ReversesEntryId" OR NEW."EntryDate" IS NOT OLD."EntryDate"
        BEGIN SELECT RAISE(ABORT, 'posted entry'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_balance
        """,
        """
        CREATE TRIGGER trg_entry_balance BEFORE UPDATE ON "JournalEntries"
        WHEN (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id") < 2
        OR (SELECT COALESCE(SUM("Debit"), 0) - COALESCE(SUM("Credit"), 0)
            FROM "JournalLines" WHERE "EntryId" = NEW."Id") <> 0
        BEGIN SELECT RAISE(ABORT, 'unbalanced entry'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_entry_mirror
        """,
        """
        CREATE TRIGGER trg_entry_mirror BEFORE UPDATE ON "JournalEntries"
        WHEN NEW."EntryPurpose" = 'Reversal' AND (
        (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id")
          <> (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."ReversesEntryId")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId"
          AND o."DocumentId" = NEW."DocumentId" AND o."EntryPurpose" = 'Post')
        OR EXISTS (
          SELECT "AccountId", "ProjectId", SUM("Debit"), SUM("Credit") FROM "JournalLines"
            WHERE "EntryId" = NEW."Id" GROUP BY "AccountId", "ProjectId"
          EXCEPT
          SELECT "AccountId", "ProjectId", SUM("Credit"), SUM("Debit") FROM "JournalLines"
            WHERE "EntryId" = NEW."ReversesEntryId" GROUP BY "AccountId", "ProjectId"))
        BEGIN SELECT RAISE(ABORT, 'reversal does not mirror original'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_line_insert
        """,
        """
        CREATE TRIGGER trg_line_insert BEFORE INSERT ON "JournalLines"
        WHEN EXISTS (SELECT 1 FROM "JournalLines" l WHERE l."Id" = NEW."Id")
        OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."IsSealed")
        BEGIN SELECT RAISE(ABORT, 'sealed entry'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_line_project
        """,
        """
        CREATE TRIGGER trg_line_project BEFORE INSERT ON "JournalLines"
        WHEN EXISTS (SELECT 1 FROM "JournalEntries" e JOIN "Documents" d ON d."Id" = e."DocumentId"
          WHERE e."Id" = NEW."EntryId" AND d."ProjectId" IS NOT NULL AND NEW."ProjectId" IS NOT d."ProjectId")
        BEGIN SELECT RAISE(ABORT, 'project mismatch'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_line_delete
        """,
        """
        CREATE TRIGGER trg_line_delete BEFORE DELETE ON "JournalLines"
        BEGIN SELECT RAISE(ABORT, 'posted line'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_line_update
        """,
        """
        CREATE TRIGGER trg_line_update BEFORE UPDATE ON "JournalLines"
        BEGIN SELECT RAISE(ABORT, 'posted line'); END
        """,
    ];

    internal static readonly string[] Postgres =
    [
        """
        CREATE OR REPLACE FUNCTION trg_doc_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."Status" = 2 THEN RAISE EXCEPTION 'invalid document insert'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_insert BEFORE INSERT ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_insert_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_doc_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'posted document'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_delete BEFORE DELETE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_delete_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_doc_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" = 2 OR (OLD."Status" = 1 AND (
        NEW."Id" IS DISTINCT FROM OLD."Id" OR NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId" OR NEW."DocType" IS DISTINCT FROM OLD."DocType" OR NEW."Year" IS DISTINCT FROM OLD."Year" OR NEW."Number" IS DISTINCT FROM OLD."Number" OR NEW."DocDate" IS DISTINCT FROM OLD."DocDate" OR NEW."CreatedAtUtc" IS DISTINCT FROM OLD."CreatedAtUtc" OR NEW."OperationId" IS DISTINCT FROM OLD."OperationId" OR NEW."RequestHash" IS DISTINCT FROM OLD."RequestHash" OR NEW."ProjectId" IS DISTINCT FROM OLD."ProjectId"
        OR NOT COALESCE((NEW."Status" = 2 AND NEW."CancelReason" IS NOT NULL AND LENGTH(TRIM(NEW."CancelReason")) > 0
        AND NEW."CancelledAtUtc" IS NOT NULL
        AND EXISTS (SELECT 1 FROM "JournalEntries" r WHERE r."DocumentId" = OLD."Id"
          AND r."EntryPurpose" = 'Reversal' AND r."IsSealed")), FALSE))) THEN RAISE EXCEPTION 'posted document'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_update BEFORE UPDATE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_update_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_doc_draft_cancel_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" = 0 AND NEW."Status" = 2 THEN RAISE EXCEPTION 'draft cannot be cancelled'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_draft_cancel BEFORE UPDATE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_draft_cancel_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."IsSealed" THEN RAISE EXCEPTION 'invalid entry insert'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_insert BEFORE INSERT ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_insert_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_period_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NOT EXISTS (SELECT 1 FROM "FiscalPeriods" p WHERE p."CompanyId" = NEW."CompanyId"
          AND p."Year" = EXTRACT(YEAR FROM NEW."EntryDate")
          AND p."Month" = EXTRACT(MONTH FROM NEW."EntryDate") AND NOT p."IsClosed") THEN RAISE EXCEPTION 'period not open'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_period BEFORE INSERT ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_period_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        RAISE EXCEPTION 'posted entry';
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_delete BEFORE DELETE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_delete_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."IsSealed" OR NOT NEW."IsSealed"
        OR NEW."Id" IS DISTINCT FROM OLD."Id" OR NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId" OR NEW."DocumentId" IS DISTINCT FROM OLD."DocumentId" OR NEW."EntryPurpose" IS DISTINCT FROM OLD."EntryPurpose" OR NEW."ReversesEntryId" IS DISTINCT FROM OLD."ReversesEntryId" OR NEW."EntryDate" IS DISTINCT FROM OLD."EntryDate" THEN RAISE EXCEPTION 'posted entry'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_update BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_update_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_balance_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id") < 2
        OR (SELECT COALESCE(SUM("Debit"), 0) - COALESCE(SUM("Credit"), 0)
            FROM "JournalLines" WHERE "EntryId" = NEW."Id") <> 0 THEN RAISE EXCEPTION 'unbalanced entry'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_balance BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_balance_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_entry_mirror_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."EntryPurpose" = 'Reversal' AND (
        (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id")
          <> (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."ReversesEntryId")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId"
          AND o."DocumentId" = NEW."DocumentId" AND o."EntryPurpose" = 'Post')
        OR EXISTS (
          SELECT "AccountId", "ProjectId", SUM("Debit"), SUM("Credit") FROM "JournalLines"
            WHERE "EntryId" = NEW."Id" GROUP BY "AccountId", "ProjectId"
          EXCEPT
          SELECT "AccountId", "ProjectId", SUM("Credit"), SUM("Debit") FROM "JournalLines"
            WHERE "EntryId" = NEW."ReversesEntryId" GROUP BY "AccountId", "ProjectId")) THEN RAISE EXCEPTION 'reversal does not mirror original'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_mirror BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_mirror_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_line_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."IsSealed") THEN RAISE EXCEPTION 'sealed entry'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_insert BEFORE INSERT ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_insert_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_line_project_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF EXISTS (SELECT 1 FROM "JournalEntries" e JOIN "Documents" d ON d."Id" = e."DocumentId"
          WHERE e."Id" = NEW."EntryId" AND d."ProjectId" IS NOT NULL AND NEW."ProjectId" IS DISTINCT FROM d."ProjectId") THEN RAISE EXCEPTION 'project mismatch'; END IF;
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_project BEFORE INSERT ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_project_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_line_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        RAISE EXCEPTION 'posted line';
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_delete BEFORE DELETE ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_delete_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_line_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        RAISE EXCEPTION 'posted line';
        IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_update BEFORE UPDATE ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_update_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION bunyan_no_truncate() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'truncate not allowed'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_documents_truncate BEFORE TRUNCATE ON "Documents"
        FOR EACH STATEMENT EXECUTE FUNCTION bunyan_no_truncate()
        """,
        """
        CREATE OR REPLACE TRIGGER trg_journalentries_truncate BEFORE TRUNCATE ON "JournalEntries"
        FOR EACH STATEMENT EXECUTE FUNCTION bunyan_no_truncate()
        """,
        """
        CREATE OR REPLACE TRIGGER trg_journallines_truncate BEFORE TRUNCATE ON "JournalLines"
        FOR EACH STATEMENT EXECUTE FUNCTION bunyan_no_truncate()
        """,
    ];
}
