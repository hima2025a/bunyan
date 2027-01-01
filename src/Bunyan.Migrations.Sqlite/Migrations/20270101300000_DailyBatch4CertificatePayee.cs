using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class DailyBatch4CertificatePayee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PayeePartyId",
                table: "Certificates",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PayeePartyId",
                table: "Certificates");
        }
    }
}
