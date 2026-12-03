using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CleanFailureCodes0310 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsCatchAll",
                table: "Symptoms",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsCatchAll",
                table: "Remedies",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsCatchAll",
                table: "FailureCodes",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "WorkOrderCodeChecks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Reasons = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SymptomId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CauseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemedyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SuggestedSymptomId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SuggestedSymptomConfidence = table.Column<int>(type: "int", nullable: true),
                    SuggestedCauseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SuggestedCauseConfidence = table.Column<int>(type: "int", nullable: true),
                    SuggestedRemedyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SuggestedRemedyConfidence = table.Column<int>(type: "int", nullable: true),
                    Source = table.Column<int>(type: "int", nullable: false),
                    FlaggedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReviewedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    LegacyRef = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrderCodeChecks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCodeChecks_TenantId_LegacyRef",
                table: "WorkOrderCodeChecks",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCodeChecks_TenantId_Status",
                table: "WorkOrderCodeChecks",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCodeChecks_TenantId_WorkOrderId",
                table: "WorkOrderCodeChecks",
                columns: new[] { "TenantId", "WorkOrderId" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkOrderCodeChecks");

            migrationBuilder.DropColumn(
                name: "IsCatchAll",
                table: "Symptoms");

            migrationBuilder.DropColumn(
                name: "IsCatchAll",
                table: "Remedies");

            migrationBuilder.DropColumn(
                name: "IsCatchAll",
                table: "FailureCodes");
        }
    }
}
