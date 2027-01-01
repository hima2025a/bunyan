using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

/// <summary>Triggers تمنع تعديل أو حذف القيود والمستندات المرحلة. يمكن تشغيلها أكثر من مرة.</summary>
public static class DatabaseGuards
{
    public static async Task InstallAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        var sqlite = db.Database.ProviderName!.Contains("Sqlite", StringComparison.Ordinal);
        foreach (var sql in sqlite ? Sqlite : Postgres)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
    }

    private static readonly string[] Sqlite =
    [
        """CREATE TRIGGER IF NOT EXISTS trg_entry_no_update BEFORE UPDATE ON "JournalEntries" BEGIN SELECT RAISE(ABORT, 'posted entry'); END""",
        """CREATE TRIGGER IF NOT EXISTS trg_entry_no_delete BEFORE DELETE ON "JournalEntries" BEGIN SELECT RAISE(ABORT, 'posted entry'); END""",
        """CREATE TRIGGER IF NOT EXISTS trg_line_no_update BEFORE UPDATE ON "JournalLines" BEGIN SELECT RAISE(ABORT, 'posted line'); END""",
        """CREATE TRIGGER IF NOT EXISTS trg_line_no_delete BEFORE DELETE ON "JournalLines" BEGIN SELECT RAISE(ABORT, 'posted line'); END""",
        """CREATE TRIGGER IF NOT EXISTS trg_doc_no_delete BEFORE DELETE ON "Documents" WHEN OLD."Status" <> 0 BEGIN SELECT RAISE(ABORT, 'posted document'); END""",
        """
        CREATE TRIGGER IF NOT EXISTS trg_doc_no_update BEFORE UPDATE ON "Documents"
        WHEN OLD."Status" = 2 OR (OLD."Status" = 1 AND (NEW."Status" <> 2
          OR NEW."Number" IS NOT OLD."Number" OR NEW."Year" IS NOT OLD."Year"
          OR NEW."DocType" IS NOT OLD."DocType" OR NEW."DocDateUtc" IS NOT OLD."DocDateUtc"
          OR NEW."CompanyId" IS NOT OLD."CompanyId" OR NEW."ProjectId" IS NOT OLD."ProjectId"))
        BEGIN SELECT RAISE(ABORT, 'posted document'); END
        """,
    ];

    private static readonly string[] Postgres =
    [
        """
        CREATE OR REPLACE FUNCTION bunyan_reject() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'posted record'; END $$
        """,
        """CREATE OR REPLACE TRIGGER trg_entry_guard BEFORE UPDATE OR DELETE ON "JournalEntries" FOR EACH ROW EXECUTE FUNCTION bunyan_reject()""",
        """CREATE OR REPLACE TRIGGER trg_line_guard BEFORE UPDATE OR DELETE ON "JournalLines" FOR EACH ROW EXECUTE FUNCTION bunyan_reject()""",
        """CREATE OR REPLACE TRIGGER trg_doc_no_delete BEFORE DELETE ON "Documents" FOR EACH ROW WHEN (OLD."Status" <> 0) EXECUTE FUNCTION bunyan_reject()""",
        """
        CREATE OR REPLACE TRIGGER trg_doc_no_update BEFORE UPDATE ON "Documents" FOR EACH ROW
        WHEN (OLD."Status" = 2 OR (OLD."Status" = 1 AND (NEW."Status" <> 2
          OR NEW."Number" IS DISTINCT FROM OLD."Number" OR NEW."Year" IS DISTINCT FROM OLD."Year"
          OR NEW."DocType" IS DISTINCT FROM OLD."DocType" OR NEW."DocDateUtc" IS DISTINCT FROM OLD."DocDateUtc"
          OR NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId" OR NEW."ProjectId" IS DISTINCT FROM OLD."ProjectId")))
        EXECUTE FUNCTION bunyan_reject()
        """,
    ];
}
