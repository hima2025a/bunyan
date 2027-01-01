using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class Phase2_Cheques : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Cheques",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    PartyName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ChequeNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    BankName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    DueDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    RegisterDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SettleDocumentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CompanyId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Cheques", x => x.Id);
                    table.UniqueConstraint("AK_Cheques_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_Cheques_Amount", "\"Amount\" > 0");
                    table.ForeignKey(
                        name: "FK_Cheques_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Cheques_Documents_CompanyId_RegisterDocumentId",
                        columns: x => new { x.CompanyId, x.RegisterDocumentId },
                        principalTable: "Documents",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Cheques_Documents_CompanyId_SettleDocumentId",
                        columns: x => new { x.CompanyId, x.SettleDocumentId },
                        principalTable: "Documents",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Cheques_Projects_CompanyId_ProjectId",
                        columns: x => new { x.CompanyId, x.ProjectId },
                        principalTable: "Projects",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cheques_CompanyId_Kind_DueDate",
                table: "Cheques",
                columns: new[] { "CompanyId", "Kind", "DueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Cheques_CompanyId_ProjectId",
                table: "Cheques",
                columns: new[] { "CompanyId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_Cheques_CompanyId_RegisterDocumentId",
                table: "Cheques",
                columns: new[] { "CompanyId", "RegisterDocumentId" });

            migrationBuilder.CreateIndex(
                name: "IX_Cheques_CompanyId_SettleDocumentId",
                table: "Cheques",
                columns: new[] { "CompanyId", "SettleDocumentId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Cheques");
        }
    }
}
