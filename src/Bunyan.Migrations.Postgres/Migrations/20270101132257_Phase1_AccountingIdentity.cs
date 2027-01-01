using Bunyan.Infrastructure;
﻿using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bunyan.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class Phase1_AccountingIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite يعيد بناء جدول Documents عند إضافة عمود بمفتاح أجنبي،
            // والـTriggers التي تشير إلى الجدول تُفسد عملية إعادة البناء.
            // نُسقط الحمايات هنا، وتُركَّب من جديد في Migration Phase1_Guards التالية.
            foreach (var guard in Bunyan.Infrastructure.DatabaseGuards.Guards.Reverse())
                migrationBuilder.Sql($"DROP TRIGGER IF EXISTS \"{guard.Name}\" ON \"{guard.Table}\"");

            migrationBuilder.AddColumn<Guid>(
                name: "CancelledByUserId",
                table: "Documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CreatedByUserId",
                table: "Documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Documents_CompanyId_CancelledByUserId",
                table: "Documents",
                columns: new[] { "CompanyId", "CancelledByUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_CompanyId_CreatedByUserId",
                table: "Documents",
                columns: new[] { "CompanyId", "CreatedByUserId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Documents_Users_CompanyId_CancelledByUserId",
                table: "Documents",
                columns: new[] { "CompanyId", "CancelledByUserId" },
                principalTable: "Users",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Documents_Users_CompanyId_CreatedByUserId",
                table: "Documents",
                columns: new[] { "CompanyId", "CreatedByUserId" },
                principalTable: "Users",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Documents_Users_CompanyId_CancelledByUserId",
                table: "Documents");

            migrationBuilder.DropForeignKey(
                name: "FK_Documents_Users_CompanyId_CreatedByUserId",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_Documents_CompanyId_CancelledByUserId",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_Documents_CompanyId_CreatedByUserId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "CancelledByUserId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "Documents");
        }
    }
}
