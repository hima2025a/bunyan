using Microsoft.EntityFrameworkCore;

namespace Bunyan.Infrastructure;

public static class DatabaseInitializer
{
    /// <summary>يطبق الـMigrations ثم يعيد تركيب الـTriggers.</summary>
    public static async Task InitializeAsync(BunyanDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.GetMigrations().Any())
            throw new InvalidOperationException(
                "لا توجد Migrations. شغّل scripts/add-migrations.ps1 ثم أعد البناء.");

        await db.Database.MigrateAsync(ct);
        await DatabaseGuards.InstallAsync(db, ct);
    }
}
