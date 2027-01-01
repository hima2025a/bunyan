using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class Phase2_CertificateKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Kind",
                table: "Certificates",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PayeeName",
                table: "Certificates",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Certificates_CompanyId_Kind_ProjectId_PeriodFrom",
                table: "Certificates",
                columns: new[] { "CompanyId", "Kind", "ProjectId", "PeriodFrom" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Certificates_CompanyId_Kind_ProjectId_PeriodFrom",
                table: "Certificates");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Certificates");

            migrationBuilder.DropColumn(
                name: "PayeeName",
                table: "Certificates");
        }
    }
}
