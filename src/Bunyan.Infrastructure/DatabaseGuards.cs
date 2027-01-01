using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>
/// حماية على مستوى القاعدة، بنفس القواعد على SQLite وPostgreSQL.
/// قائمة الأعمدة المحمية صريحة: أي عمود جديد في Documents يجب إضافته هنا،
/// ويكشف ذلك اختبار Every_document_column_is_immutable.
/// القواعد تُركَّب من الـMigration نفسها، فهي موجودة في أي قاعدة بُنيت بالـMigrations
/// حتى لو لم يُشغّل DatabaseInitializer. من يملك ملف SQLite يستطيع حذف الـTriggers؛
/// هي تمنع الخطأ لا العبث المتعمد.
/// </summary>
public static class DatabaseGuards
{
    /// <summary>اسم كل حماية، ليقارن اختبار التكافؤ بين المزودين.</summary>
    public sealed record Guard(string Name, string Table, string Event);

    public static readonly Guard[] Guards =
    [
        new("trg_company_singleton", "Companies", "INSERT"),
        new("trg_audit_no_update", "AuditEntries", "UPDATE"),
        new("trg_audit_no_delete", "AuditEntries", "DELETE"),
        new("trg_doc_insert", "Documents", "INSERT"),
        new("trg_doc_delete", "Documents", "DELETE"),
        new("trg_doc_update", "Documents", "UPDATE"),
        new("trg_doc_draft_cancel", "Documents", "UPDATE"),
        new("trg_entry_insert", "JournalEntries", "INSERT"),
        new("trg_entry_period", "JournalEntries", "INSERT"),
        new("trg_entry_delete", "JournalEntries", "DELETE"),
        new("trg_entry_update", "JournalEntries", "UPDATE"),
        new("trg_entry_balance", "JournalEntries", "UPDATE"),
        new("trg_entry_mirror", "JournalEntries", "UPDATE"),
        new("trg_line_insert", "JournalLines", "INSERT"),
        new("trg_line_project", "JournalLines", "INSERT"),
        new("trg_line_delete", "JournalLines", "DELETE"),
        new("trg_line_update", "JournalLines", "UPDATE"),
    ];

    /// <summary>
    /// حمايات إضافية لـPostgreSQL فقط: TRUNCATE لا يمر على Triggers الصفوف.
    /// </summary>
    public static readonly Guard[] PostgresOnlyGuards =
    [
        new("trg_documents_truncate", "Documents", "TRUNCATE"),
        new("trg_journalentries_truncate", "JournalEntries", "TRUNCATE"),
        new("trg_journallines_truncate", "JournalLines", "TRUNCATE"),
    ];

    /// <summary>دوال PostgreSQL التي تُنشئها الحمايات، لحذفها في Down.</summary>
    public static readonly string[] PostgresFunctions =
    [
        "trg_company_singleton_fn", "trg_audit_no_update_fn", "trg_audit_no_delete_fn", "trg_doc_insert_fn", "trg_doc_delete_fn", "trg_doc_update_fn", "trg_doc_draft_cancel_fn",
        "trg_entry_insert_fn", "trg_entry_period_fn", "trg_entry_delete_fn", "trg_entry_update_fn",
        "trg_entry_balance_fn", "trg_entry_mirror_fn",
        "trg_line_insert_fn", "trg_line_project_fn", "trg_line_delete_fn", "trg_line_update_fn",
        "bunyan_no_truncate",
    ];

    /// <summary>يعيد تركيب كل الحمايات. عملية آمنة التكرار، وتُستخدم للإصلاح لا للإنشاء.</summary>
    public static async Task InstallAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        var sqlite = db.Database.ProviderName!.Contains("Sqlite", StringComparison.Ordinal);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var sql in sqlite ? Sqlite : Postgres)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
        foreach (var sql in sqlite ? Phase1Sqlite : Phase1Postgres)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
        await tx.CommitAsync(ct);
    }

    // ===== العمود المحمي: أي تغيير فيه على مستند مُرحَّل مرفوض =====

    private const string SqliteDocImmutable = """
        NEW."Id" IS NOT OLD."Id" OR NEW."CompanyId" IS NOT OLD."CompanyId" OR NEW."DocType" IS NOT OLD."DocType" OR NEW."Year" IS NOT OLD."Year" OR NEW."Number" IS NOT OLD."Number" OR NEW."DocDate" IS NOT OLD."DocDate" OR NEW."CreatedAtUtc" IS NOT OLD."CreatedAtUtc" OR NEW."OperationId" IS NOT OLD."OperationId" OR NEW."RequestHash" IS NOT OLD."RequestHash" OR NEW."ProjectId" IS NOT OLD."ProjectId" OR NEW."CreatedByUserId" IS NOT OLD."CreatedByUserId"
        """;

    private const string PgDocImmutable = """
        NEW."Id" IS DISTINCT FROM OLD."Id" OR NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId" OR NEW."DocType" IS DISTINCT FROM OLD."DocType" OR NEW."Year" IS DISTINCT FROM OLD."Year" OR NEW."Number" IS DISTINCT FROM OLD."Number" OR NEW."DocDate" IS DISTINCT FROM OLD."DocDate" OR NEW."CreatedAtUtc" IS DISTINCT FROM OLD."CreatedAtUtc" OR NEW."OperationId" IS DISTINCT FROM OLD."OperationId" OR NEW."RequestHash" IS DISTINCT FROM OLD."RequestHash" OR NEW."ProjectId" IS DISTINCT FROM OLD."ProjectId" OR NEW."CreatedByUserId" IS DISTINCT FROM OLD."CreatedByUserId"
        """;

    // ===== SQLite =====

    public static readonly string[] Sqlite =
    [
        // --- Companies: شركة واحدة لكل تنصيب بعد إتمام التجهيز الأول ---
        """
        DROP TRIGGER IF EXISTS trg_company_singleton
        """,
        """
        CREATE TRIGGER trg_company_singleton BEFORE INSERT ON "Companies"
        WHEN EXISTS (SELECT 1 FROM "Installations" WHERE "CompanyId" IS NOT NULL)
        BEGIN SELECT RAISE(ABORT, 'single company installation'); END
        """,
        // --- Documents: الإدراج ---
        """
        DROP TRIGGER IF EXISTS trg_doc_insert
        """,
        """
        CREATE TRIGGER trg_doc_insert BEFORE INSERT ON "Documents"
        WHEN NEW."Status" = 2
        OR NEW."Year" <> CAST(strftime('%Y', NEW."DocDate") AS INTEGER)
        OR EXISTS (SELECT 1 FROM "Documents" d WHERE d."Id" = NEW."Id"
          OR (d."CompanyId" = NEW."CompanyId" AND d."OperationId" = NEW."OperationId")
          OR (d."CompanyId" = NEW."CompanyId" AND d."DocType" = NEW."DocType" AND d."Year" = NEW."Year" AND d."Number" = NEW."Number"))
        OR (NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "Projects" p WHERE p."CompanyId" = NEW."CompanyId" AND p."Id" = NEW."ProjectId"))
        BEGIN SELECT RAISE(ABORT, 'invalid document insert'); END
        """,
        // --- Documents: الحذف ---
        """
        DROP TRIGGER IF EXISTS trg_doc_delete
        """,
        """
        CREATE TRIGGER trg_doc_delete BEFORE DELETE ON "Documents"
        WHEN OLD."Status" <> 0
        BEGIN SELECT RAISE(ABORT, 'posted document'); END
        """,
        // --- Documents: التعديل ---
        """
        DROP TRIGGER IF EXISTS trg_doc_update
        """,
        $"""
        CREATE TRIGGER trg_doc_update BEFORE UPDATE ON "Documents"
        WHEN OLD."Status" = 2 OR (OLD."Status" = 1 AND (
        {SqliteDocImmutable}
        OR NOT COALESCE((NEW."Status" = 2 AND NEW."CancelReason" IS NOT NULL AND LENGTH(TRIM(NEW."CancelReason")) > 0
        AND NEW."CancelledAtUtc" IS NOT NULL AND NEW."CancelledByUserId" IS NOT NULL
        AND EXISTS (SELECT 1 FROM "JournalEntries" r WHERE r."DocumentId" = OLD."Id"
          AND r."CompanyId" = OLD."CompanyId" AND r."EntryPurpose" = 'Reversal' AND r."IsSealed")), 0)))
        BEGIN SELECT RAISE(ABORT, 'posted document'); END
        """,
        // --- Documents: لا إلغاء لمسودة ---
        """
        DROP TRIGGER IF EXISTS trg_doc_draft_cancel
        """,
        """
        CREATE TRIGGER trg_doc_draft_cancel BEFORE UPDATE ON "Documents"
        WHEN OLD."Status" = 0 AND NEW."Status" = 2
        BEGIN SELECT RAISE(ABORT, 'draft cannot be cancelled'); END
        """,
        // --- JournalEntries: الإدراج ---
        """
        DROP TRIGGER IF EXISTS trg_entry_insert
        """,
        """
        CREATE TRIGGER trg_entry_insert BEFORE INSERT ON "JournalEntries"
        WHEN NEW."IsSealed"
        OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."Id"
          OR (e."CompanyId" = NEW."CompanyId" AND e."DocumentId" = NEW."DocumentId" AND e."EntryPurpose" = NEW."EntryPurpose")
          OR (e."CompanyId" = NEW."CompanyId" AND e."ReversesEntryId" = NEW."ReversesEntryId"))
        OR NOT EXISTS (SELECT 1 FROM "Documents" d WHERE d."Id" = NEW."DocumentId" AND d."CompanyId" = NEW."CompanyId")
        OR (NEW."ReversesEntryId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId" AND o."CompanyId" = NEW."CompanyId"))
        BEGIN SELECT RAISE(ABORT, 'invalid entry insert'); END
        """,
        // --- JournalEntries: الفترة مفتوحة ---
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
        // --- JournalEntries: الحذف ممنوع دائمًا ---
        """
        DROP TRIGGER IF EXISTS trg_entry_delete
        """,
        """
        CREATE TRIGGER trg_entry_delete BEFORE DELETE ON "JournalEntries"
        BEGIN SELECT RAISE(ABORT, 'posted entry'); END
        """,
        // --- JournalEntries: التعديل ---
        """
        DROP TRIGGER IF EXISTS trg_entry_update
        """,
        """
        CREATE TRIGGER trg_entry_update BEFORE UPDATE ON "JournalEntries"
        WHEN OLD."IsSealed" OR NOT NEW."IsSealed"
        OR NEW."Id" IS NOT OLD."Id" OR NEW."CompanyId" IS NOT OLD."CompanyId" OR NEW."DocumentId" IS NOT OLD."DocumentId" OR NEW."EntryPurpose" IS NOT OLD."EntryPurpose" OR NEW."ReversesEntryId" IS NOT OLD."ReversesEntryId" OR NEW."EntryDate" IS NOT OLD."EntryDate"
        BEGIN SELECT RAISE(ABORT, 'posted entry'); END
        """,
        // --- JournalEntries: التوازن عند الإقفال ---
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
        // --- JournalEntries: العكس يطابق الأصل ---
        """
        DROP TRIGGER IF EXISTS trg_entry_mirror
        """,
        """
        CREATE TRIGGER trg_entry_mirror BEFORE UPDATE ON "JournalEntries"
        WHEN NEW."EntryPurpose" = 'Reversal' AND (
        (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id")
          <> (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."ReversesEntryId")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId"
          AND o."CompanyId" = NEW."CompanyId" AND o."DocumentId" = NEW."DocumentId" AND o."EntryPurpose" = 'Post')
        OR EXISTS (
          SELECT "AccountId", "ProjectId", SUM("Debit"), SUM("Credit") FROM "JournalLines"
            WHERE "EntryId" = NEW."Id" GROUP BY "AccountId", "ProjectId"
          EXCEPT
          SELECT "AccountId", "ProjectId", SUM("Credit"), SUM("Debit") FROM "JournalLines"
            WHERE "EntryId" = NEW."ReversesEntryId" GROUP BY "AccountId", "ProjectId"))
        BEGIN SELECT RAISE(ABORT, 'reversal does not mirror original'); END
        """,
        // --- JournalLines: الإدراج ---
        """
        DROP TRIGGER IF EXISTS trg_line_insert
        """,
        """
        CREATE TRIGGER trg_line_insert BEFORE INSERT ON "JournalLines"
        WHEN EXISTS (SELECT 1 FROM "JournalLines" l WHERE l."Id" = NEW."Id")
        OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."IsSealed")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."CompanyId" = NEW."CompanyId")
        BEGIN SELECT RAISE(ABORT, 'sealed entry'); END
        """,
        // --- JournalLines: عزل الشركة والمشروع بدون الاعتماد على المفاتيح الأجنبية ---
        """
        DROP TRIGGER IF EXISTS trg_line_project
        """,
        """
        CREATE TRIGGER trg_line_project BEFORE INSERT ON "JournalLines"
        WHEN NOT EXISTS (SELECT 1 FROM "Accounts" a WHERE a."Id" = NEW."AccountId" AND a."CompanyId" = NEW."CompanyId")
        OR (NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "Projects" p WHERE p."Id" = NEW."ProjectId" AND p."CompanyId" = NEW."CompanyId"))
        OR EXISTS (SELECT 1 FROM "JournalEntries" e JOIN "Documents" d ON d."Id" = e."DocumentId"
          WHERE e."Id" = NEW."EntryId" AND d."ProjectId" IS NOT NULL AND NEW."ProjectId" IS NOT d."ProjectId")
        BEGIN SELECT RAISE(ABORT, 'project mismatch'); END
        """,
        // --- JournalLines: لا حذف ولا تعديل ---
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

    // ===== PostgreSQL =====

    public static readonly string[] Postgres =
    [
        // --- Companies: شركة واحدة لكل تنصيب بعد إتمام التجهيز الأول ---
        """
        CREATE OR REPLACE FUNCTION trg_company_singleton_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF EXISTS (SELECT 1 FROM "Installations" WHERE "CompanyId" IS NOT NULL) THEN
          RAISE EXCEPTION 'single company installation';
        END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_company_singleton BEFORE INSERT ON "Companies"
        FOR EACH ROW EXECUTE FUNCTION trg_company_singleton_fn()
        """,
        // --- Documents: الإدراج ---
        """
        CREATE OR REPLACE FUNCTION trg_doc_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."Status" = 2
        OR NEW."Year" <> EXTRACT(YEAR FROM NEW."DocDate")
        OR EXISTS (SELECT 1 FROM "Documents" d WHERE d."Id" = NEW."Id"
          OR (d."CompanyId" = NEW."CompanyId" AND d."OperationId" = NEW."OperationId")
          OR (d."CompanyId" = NEW."CompanyId" AND d."DocType" = NEW."DocType" AND d."Year" = NEW."Year" AND d."Number" = NEW."Number"))
        OR (NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "Projects" p WHERE p."CompanyId" = NEW."CompanyId" AND p."Id" = NEW."ProjectId"))
        THEN RAISE EXCEPTION 'invalid document insert'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_insert BEFORE INSERT ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_insert_fn()
        """,
        // --- Documents: الحذف ---
        """
        CREATE OR REPLACE FUNCTION trg_doc_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'posted document'; END IF;
        RETURN OLD;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_delete BEFORE DELETE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_delete_fn()
        """,
        // --- Documents: التعديل ---
        $"""
        CREATE OR REPLACE FUNCTION trg_doc_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" = 2 OR (OLD."Status" = 1 AND (
        {PgDocImmutable}
        OR NOT COALESCE((NEW."Status" = 2 AND NEW."CancelReason" IS NOT NULL AND LENGTH(TRIM(NEW."CancelReason")) > 0
        AND NEW."CancelledAtUtc" IS NOT NULL AND NEW."CancelledByUserId" IS NOT NULL
        AND EXISTS (SELECT 1 FROM "JournalEntries" r WHERE r."DocumentId" = OLD."Id"
          AND r."CompanyId" = OLD."CompanyId" AND r."EntryPurpose" = 'Reversal' AND r."IsSealed")), FALSE)))
        THEN RAISE EXCEPTION 'posted document'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_update BEFORE UPDATE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_update_fn()
        """,
        // --- Documents: لا إلغاء لمسودة ---
        """
        CREATE OR REPLACE FUNCTION trg_doc_draft_cancel_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."Status" = 0 AND NEW."Status" = 2 THEN RAISE EXCEPTION 'draft cannot be cancelled'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_doc_draft_cancel BEFORE UPDATE ON "Documents"
        FOR EACH ROW EXECUTE FUNCTION trg_doc_draft_cancel_fn()
        """,
        // --- JournalEntries: الإدراج ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."IsSealed"
        OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."Id"
          OR (e."CompanyId" = NEW."CompanyId" AND e."DocumentId" = NEW."DocumentId" AND e."EntryPurpose" = NEW."EntryPurpose")
          OR (e."CompanyId" = NEW."CompanyId" AND e."ReversesEntryId" = NEW."ReversesEntryId"))
        OR NOT EXISTS (SELECT 1 FROM "Documents" d WHERE d."Id" = NEW."DocumentId" AND d."CompanyId" = NEW."CompanyId")
        OR (NEW."ReversesEntryId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId" AND o."CompanyId" = NEW."CompanyId"))
        THEN RAISE EXCEPTION 'invalid entry insert'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_insert BEFORE INSERT ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_insert_fn()
        """,
        // --- JournalEntries: الفترة مفتوحة ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_period_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NOT EXISTS (SELECT 1 FROM "FiscalPeriods" p WHERE p."CompanyId" = NEW."CompanyId"
          AND p."Year" = EXTRACT(YEAR FROM NEW."EntryDate")
          AND p."Month" = EXTRACT(MONTH FROM NEW."EntryDate") AND NOT p."IsClosed") THEN RAISE EXCEPTION 'period not open'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_period BEFORE INSERT ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_period_fn()
        """,
        // --- JournalEntries: الحذف ممنوع دائمًا ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'posted entry'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_delete BEFORE DELETE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_delete_fn()
        """,
        // --- JournalEntries: التعديل ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF OLD."IsSealed" OR NOT NEW."IsSealed"
        OR NEW."Id" IS DISTINCT FROM OLD."Id" OR NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId" OR NEW."DocumentId" IS DISTINCT FROM OLD."DocumentId" OR NEW."EntryPurpose" IS DISTINCT FROM OLD."EntryPurpose" OR NEW."ReversesEntryId" IS DISTINCT FROM OLD."ReversesEntryId" OR NEW."EntryDate" IS DISTINCT FROM OLD."EntryDate"
        THEN RAISE EXCEPTION 'posted entry'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_update BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_update_fn()
        """,
        // --- JournalEntries: التوازن عند الإقفال ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_balance_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id") < 2
        OR (SELECT COALESCE(SUM("Debit"), 0) - COALESCE(SUM("Credit"), 0)
            FROM "JournalLines" WHERE "EntryId" = NEW."Id") <> 0
        THEN RAISE EXCEPTION 'unbalanced entry'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_balance BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_balance_fn()
        """,
        // --- JournalEntries: العكس يطابق الأصل ---
        """
        CREATE OR REPLACE FUNCTION trg_entry_mirror_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NEW."EntryPurpose" = 'Reversal' AND (
        (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."Id")
          <> (SELECT COUNT(*) FROM "JournalLines" WHERE "EntryId" = NEW."ReversesEntryId")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" o WHERE o."Id" = NEW."ReversesEntryId"
          AND o."CompanyId" = NEW."CompanyId" AND o."DocumentId" = NEW."DocumentId" AND o."EntryPurpose" = 'Post')
        OR EXISTS (
          SELECT "AccountId", "ProjectId", SUM("Debit"), SUM("Credit") FROM "JournalLines"
            WHERE "EntryId" = NEW."Id" GROUP BY "AccountId", "ProjectId"
          EXCEPT
          SELECT "AccountId", "ProjectId", SUM("Credit"), SUM("Debit") FROM "JournalLines"
            WHERE "EntryId" = NEW."ReversesEntryId" GROUP BY "AccountId", "ProjectId"))
        THEN RAISE EXCEPTION 'reversal does not mirror original'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_entry_mirror BEFORE UPDATE ON "JournalEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_entry_mirror_fn()
        """,
        // --- JournalLines: الإدراج ---
        """
        CREATE OR REPLACE FUNCTION trg_line_insert_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF EXISTS (SELECT 1 FROM "JournalLines" l WHERE l."Id" = NEW."Id")
        OR EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."IsSealed")
        OR NOT EXISTS (SELECT 1 FROM "JournalEntries" e WHERE e."Id" = NEW."EntryId" AND e."CompanyId" = NEW."CompanyId")
        THEN RAISE EXCEPTION 'sealed entry'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_insert BEFORE INSERT ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_insert_fn()
        """,
        // --- JournalLines: عزل الشركة والمشروع ---
        """
        CREATE OR REPLACE FUNCTION trg_line_project_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN
        IF NOT EXISTS (SELECT 1 FROM "Accounts" a WHERE a."Id" = NEW."AccountId" AND a."CompanyId" = NEW."CompanyId")
        OR (NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
          SELECT 1 FROM "Projects" p WHERE p."Id" = NEW."ProjectId" AND p."CompanyId" = NEW."CompanyId"))
        OR EXISTS (SELECT 1 FROM "JournalEntries" e JOIN "Documents" d ON d."Id" = e."DocumentId"
          WHERE e."Id" = NEW."EntryId" AND d."ProjectId" IS NOT NULL AND NEW."ProjectId" IS DISTINCT FROM d."ProjectId")
        THEN RAISE EXCEPTION 'project mismatch'; END IF;
        RETURN NEW;
        END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_project BEFORE INSERT ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_project_fn()
        """,
        // --- JournalLines: لا حذف ولا تعديل ---
        """
        CREATE OR REPLACE FUNCTION trg_line_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'posted line'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_delete BEFORE DELETE ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_delete_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_line_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'posted line'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_line_update BEFORE UPDATE ON "JournalLines"
        FOR EACH ROW EXECUTE FUNCTION trg_line_update_fn()
        """,
        // --- حماية خاصة بـPostgreSQL: TRUNCATE يتجاوز أي Trigger على الصفوف ---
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

    // ===== حمايات المرحلة الأولى =====
    // منفصلة عن المصفوفتين أعلاه لأن Migration المرحلة صفر تُنفّذهما قبل إنشاء جدول AuditEntries،
    // فلو كانت الـTriggers فيهما لَفشلت قاعدة جديدة. تُنفَّذ من Phase1_Guards ومن InstallAsync.

    public static readonly string[] Phase1Sqlite =
    [
        """
        DROP TRIGGER IF EXISTS trg_audit_no_update
        """,
        """
        CREATE TRIGGER trg_audit_no_update BEFORE UPDATE ON "AuditEntries"
        BEGIN SELECT RAISE(ABORT, 'audit log is append-only'); END
        """,
        """
        DROP TRIGGER IF EXISTS trg_audit_no_delete
        """,
        """
        CREATE TRIGGER trg_audit_no_delete BEFORE DELETE ON "AuditEntries"
        BEGIN SELECT RAISE(ABORT, 'audit log is append-only'); END
        """,
    ];

    public static readonly string[] Phase1Postgres =
    [
        """
        CREATE OR REPLACE FUNCTION trg_audit_no_update_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'audit log is append-only'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_audit_no_update BEFORE UPDATE ON "AuditEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_audit_no_update_fn()
        """,
        """
        CREATE OR REPLACE FUNCTION trg_audit_no_delete_fn() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'audit log is append-only'; END $$
        """,
        """
        CREATE OR REPLACE TRIGGER trg_audit_no_delete BEFORE DELETE ON "AuditEntries"
        FOR EACH ROW EXECUTE FUNCTION trg_audit_no_delete_fn()
        """,
    ];
}
