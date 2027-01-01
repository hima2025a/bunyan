using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Bunyan.Migrations.Postgres;

public static class PostgresDatabase
{
    public static DbContextOptions<BunyanDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<BunyanDbContext>()
            .UseNpgsql(connectionString, o => o.MigrationsAssembly(typeof(PostgresDatabase).Assembly.GetName().Name))
            .Options;
}

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<BunyanDbContext>
{
    public BunyanDbContext CreateDbContext(string[] args) => new(PostgresDatabase.Options(
        Environment.GetEnvironmentVariable("BUNYAN_POSTGRES") ?? "Host=localhost;Database=bunyan;Username=postgres;Password=postgres"));
}
