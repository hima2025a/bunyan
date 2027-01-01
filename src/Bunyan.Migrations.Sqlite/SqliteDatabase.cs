using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Bunyan.Migrations.Sqlite;

public static class SqliteDatabase
{
    public static DbContextOptions<BunyanDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<BunyanDbContext>()
            .UseSqlite(connectionString, o => o.MigrationsAssembly(typeof(SqliteDatabase).Assembly.GetName().Name))
            .Options;
}

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<BunyanDbContext>
{
    public BunyanDbContext CreateDbContext(string[] args) => new(SqliteDatabase.Options(
        Environment.GetEnvironmentVariable("BUNYAN_SQLITE") ?? "Data Source=bunyan-design.db"));
}
