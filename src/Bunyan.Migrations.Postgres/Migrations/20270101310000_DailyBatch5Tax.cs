using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class DailyBatch5Tax : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TaxRateBasisPoints",
                table: "PurchaseInvoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "TaxValue",
                table: "PurchaseInvoices",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "TaxRateBasisPoints",
                table: "Certificates",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "TaxValue",
                table: "Certificates",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TaxRateBasisPoints",
                table: "PurchaseInvoices");

            migrationBuilder.DropColumn(
                name: "TaxValue",
                table: "PurchaseInvoices");

            migrationBuilder.DropColumn(
                name: "TaxRateBasisPoints",
                table: "Certificates");

            migrationBuilder.DropColumn(
                name: "TaxValue",
                table: "Certificates");
        }
    }
}
