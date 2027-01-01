using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class DailyBatch10Approvals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovedAtUtc",
                table: "PurchaseInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedByUserId",
                table: "PurchaseInvoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ApprovalPolicies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchasesRequireApproval = table.Column<bool>(type: "boolean", nullable: false),
                    PurchaseThreshold = table.Column<long>(type: "bigint", nullable: false),
                    CertificatesRequireApproval = table.Column<bool>(type: "boolean", nullable: false),
                    CertificateThreshold = table.Column<long>(type: "bigint", nullable: false),
                    PreventSelfApproval = table.Column<bool>(type: "boolean", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovalPolicies", x => x.Id);
                    table.UniqueConstraint("AK_ApprovalPolicies_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_ApprovalPolicies_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalPolicies_CompanyId",
                table: "ApprovalPolicies",
                column: "CompanyId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApprovalPolicies");

            migrationBuilder.DropColumn(
                name: "ApprovedAtUtc",
                table: "PurchaseInvoices");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "PurchaseInvoices");
        }
    }
}
