using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShadowSync0450 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Practice",
                table: "Tenants",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ShadowSince",
                table: "Tenants",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "BackupId",
                table: "LegacyImportJobs",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<bool>(
                name: "ApplyRemovals",
                table: "LegacyImportJobs",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Final",
                table: "LegacyImportJobs",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "LinkId",
                table: "LegacyImportJobs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LegacyLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecretName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SharedFromTenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SavedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SavedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SavedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ShadowStartedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ShadowStartedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyLinks", x => x.Id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_LegacyImportJobs_Source",
                table: "LegacyImportJobs",
                sql: "([BackupId] IS NULL AND [LinkId] IS NOT NULL) OR ([BackupId] IS NOT NULL AND [LinkId] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyLinks_TenantId",
                table: "LegacyLinks",
                column: "TenantId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LegacyLinks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LegacyImportJobs_Source",
                table: "LegacyImportJobs");

            migrationBuilder.DropColumn(
                name: "Practice",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "ShadowSince",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "ApplyRemovals",
                table: "LegacyImportJobs");

            migrationBuilder.DropColumn(
                name: "Final",
                table: "LegacyImportJobs");

            migrationBuilder.DropColumn(
                name: "LinkId",
                table: "LegacyImportJobs");

            migrationBuilder.AlterColumn<Guid>(
                name: "BackupId",
                table: "LegacyImportJobs",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);
        }
    }
}
