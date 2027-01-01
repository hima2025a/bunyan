using Bunyan.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <summary>
    /// إعادة تركيب الحمايات بعد إضافة جداول المرحلة الأولى.
    /// الجديد هنا: trg_company_singleton (شركة واحدة لكل تنصيب).
    /// الـSQL مصدره DatabaseGuards نفسه، والتشغيل آمن التكرار.
    /// </summary>
    [DbContext(typeof(BunyanDbContext))]
    [Migration("20270101160000_Phase1_Guards")]
    public partial class Phase1_Guards : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in Bunyan.Infrastructure.DatabaseGuards.Postgres)
                migrationBuilder.Sql(sql);

            foreach (var sql in Bunyan.Infrastructure.DatabaseGuards.Phase1Postgres)
                migrationBuilder.Sql(sql);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS \"trg_company_singleton\" ON \"Companies\"");
        }
    }
}
