using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <summary>
    /// تركيب حمايات قاعدة البيانات (Triggers) على PostgreSQL.
    /// الـSQL نفسه هو المستخدم في DatabaseGuards، فلا تنسخ نسخة ثانية هنا.
    /// </summary>
    [DbContext(typeof(BunyanDbContext))]
    [Migration("20270101123500_DatabaseGuards")]
    public partial class DatabaseGuards : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in Bunyan.Infrastructure.DatabaseGuards.Postgres)
                migrationBuilder.Sql(sql);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var guard in Bunyan.Infrastructure.DatabaseGuards.Guards
                         .Concat(Bunyan.Infrastructure.DatabaseGuards.PostgresOnlyGuards).Reverse())
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS \"{guard.Name}\" ON \"{guard.Table}\"");

            foreach (var fn in Bunyan.Infrastructure.DatabaseGuards.PostgresFunctions)
                migrationBuilder.Sql($"DROP FUNCTION IF EXISTS \"{fn}\"() CASCADE");
        }
    }
}
