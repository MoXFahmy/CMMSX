using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Fmea0390 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssetCategoryId",
                table: "AiCalls",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FailureModes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetCategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Effect = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Causes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Controls = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Severity = table.Column<byte>(type: "tinyint", nullable: false),
                    Occurrence = table.Column<byte>(type: "tinyint", nullable: false),
                    Detection = table.Column<byte>(type: "tinyint", nullable: false),
                    Rpn = table.Column<int>(type: "int", nullable: false, computedColumnSql: "CAST([Severity] AS int) * [Occurrence] * [Detection]", stored: true),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_FailureModes", x => x.Id);
                    table.CheckConstraint("CK_FailureModes_Detection", "[Detection] BETWEEN 1 AND 10");
                    table.CheckConstraint("CK_FailureModes_Occurrence", "[Occurrence] BETWEEN 1 AND 10");
                    table.CheckConstraint("CK_FailureModes_Severity", "[Severity] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_FailureModes_AssetCategories_AssetCategoryId",
                        column: x => x.AssetCategoryId,
                        principalTable: "AssetCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FmeaProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetCategoryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AttachmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NextTryAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    AiCallId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PageCount = table.Column<int>(type: "int", nullable: true),
                    AnswerJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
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
                    table.PrimaryKey("PK_FmeaProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FmeaProposals_AssetCategories_AssetCategoryId",
                        column: x => x.AssetCategoryId,
                        principalTable: "AssetCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FailureModeCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FailureModeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FailureCodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FailureModeCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FailureModeCodes_FailureCodes_FailureCodeId",
                        column: x => x.FailureCodeId,
                        principalTable: "FailureCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FailureModeCodes_FailureModes_FailureModeId",
                        column: x => x.FailureModeId,
                        principalTable: "FailureModes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FailureModeTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FailureModeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    DescriptionAr = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Strategy = table.Column<int>(type: "int", nullable: false),
                    Frequency = table.Column<int>(type: "int", nullable: true),
                    Unit = table.Column<int>(type: "int", nullable: true),
                    TradeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EstimatedHours = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: true),
                    StepsJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    PmTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FailureModeTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FailureModeTasks_FailureModes_FailureModeId",
                        column: x => x.FailureModeId,
                        principalTable: "FailureModes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FailureModeTasks_PmTasks_PmTaskId",
                        column: x => x.PmTaskId,
                        principalTable: "PmTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "FmeaProposalItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FmeaProposalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    CreatedId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FmeaProposalItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FmeaProposalItems_FmeaProposals_FmeaProposalId",
                        column: x => x.FmeaProposalId,
                        principalTable: "FmeaProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FailureModeCodes_FailureCodeId",
                table: "FailureModeCodes",
                column: "FailureCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureModeCodes_FailureModeId_FailureCodeId",
                table: "FailureModeCodes",
                columns: new[] { "FailureModeId", "FailureCodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FailureModes_AssetCategoryId",
                table: "FailureModes",
                column: "AssetCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureModes_TenantId_AssetCategoryId_Rpn",
                table: "FailureModes",
                columns: new[] { "TenantId", "AssetCategoryId", "Rpn" });

            migrationBuilder.CreateIndex(
                name: "IX_FailureModes_TenantId_LegacyRef",
                table: "FailureModes",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FailureModeTasks_FailureModeId",
                table: "FailureModeTasks",
                column: "FailureModeId");

            migrationBuilder.CreateIndex(
                name: "IX_FailureModeTasks_PmTaskId",
                table: "FailureModeTasks",
                column: "PmTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_FmeaProposalItems_FmeaProposalId",
                table: "FmeaProposalItems",
                column: "FmeaProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_FmeaProposals_AssetCategoryId",
                table: "FmeaProposals",
                column: "AssetCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_FmeaProposals_TenantId_LegacyRef",
                table: "FmeaProposals",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FmeaProposals_TenantId_Status_Kind_NextTryAt",
                table: "FmeaProposals",
                columns: new[] { "TenantId", "Status", "Kind", "NextTryAt" });

            // The built-in roles that manage maintenance get the new permission, as new organizations do.
            migrationBuilder.Sql("""
                UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'fmea.manage')
                WHERE Name IN (N'Administrator', N'Maintenance Manager')
                  AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'fmea.manage');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FailureModeCodes");

            migrationBuilder.DropTable(
                name: "FailureModeTasks");

            migrationBuilder.DropTable(
                name: "FmeaProposalItems");

            migrationBuilder.DropTable(
                name: "FailureModes");

            migrationBuilder.DropTable(
                name: "FmeaProposals");

            migrationBuilder.DropColumn(
                name: "AssetCategoryId",
                table: "AiCalls");
        }
    }
}
