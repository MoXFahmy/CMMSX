using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StockOptimisation0380 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PartId",
                table: "AiCalls",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StockLevelChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ProposedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProposedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DecidedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RejectReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    LineCount = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_StockLevelChanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StockRecommendations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockLevelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StoreId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CalculatedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Class = table.Column<int>(type: "int", nullable: false),
                    ServiceLevel = table.Column<decimal>(type: "decimal(4,1)", precision: 4, scale: 1, nullable: false),
                    DailyUse = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    DailySpread = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    LeadTimeDays = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: false),
                    LeadTimeSpread = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: false),
                    LeadTimeSource = table.Column<int>(type: "int", nullable: false),
                    LeadTimeSamples = table.Column<int>(type: "int", nullable: false),
                    MinLevel = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    ReorderLevel = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    MaxLevel = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    ReorderQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    ValueBefore = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ValueAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ExcessValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    StockoutsBefore = table.Column<decimal>(type: "decimal(9,1)", precision: 9, scale: 1, nullable: true),
                    StockoutsAfter = table.Column<decimal>(type: "decimal(9,1)", precision: 9, scale: 1, nullable: true),
                    LastUseOn = table.Column<DateOnly>(type: "date", nullable: true),
                    HistoryStart = table.Column<DateOnly>(type: "date", nullable: true),
                    IsCriticalSpare = table.Column<bool>(type: "bit", nullable: false),
                    IsCovered = table.Column<bool>(type: "bit", nullable: false),
                    Facts = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AiText = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    AiLanguage = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    AiAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockRecommendations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StockRecommendations_StockLevels_StockLevelId",
                        column: x => x.StockLevelId,
                        principalTable: "StockLevels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StockLevelChangeLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StockLevelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StoreId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OldMin = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    OldReorder = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    OldMax = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    OldReorderQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    NewMin = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    NewReorder = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    NewMax = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    NewReorderQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    Result = table.Column<int>(type: "int", nullable: false),
                    ValueBefore = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ValueAfter = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    StockoutsBefore = table.Column<decimal>(type: "decimal(9,1)", precision: 9, scale: 1, nullable: true),
                    StockoutsAfter = table.Column<decimal>(type: "decimal(9,1)", precision: 9, scale: 1, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockLevelChangeLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLines_Parts_PartId",
                        column: x => x.PartId,
                        principalTable: "Parts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLines_StockLevelChanges_ChangeId",
                        column: x => x.ChangeId,
                        principalTable: "StockLevelChanges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLines_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLines_ChangeId",
                table: "StockLevelChangeLines",
                column: "ChangeId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLines_PartId",
                table: "StockLevelChangeLines",
                column: "PartId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLines_StoreId",
                table: "StockLevelChangeLines",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLines_TenantId_StockLevelId",
                table: "StockLevelChangeLines",
                columns: new[] { "TenantId", "StockLevelId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChanges_TenantId_LegacyRef",
                table: "StockLevelChanges",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChanges_TenantId_Number",
                table: "StockLevelChanges",
                columns: new[] { "TenantId", "Number" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChanges_TenantId_Status",
                table: "StockLevelChanges",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_StockRecommendations_StockLevelId",
                table: "StockRecommendations",
                column: "StockLevelId");

            migrationBuilder.CreateIndex(
                name: "IX_StockRecommendations_TenantId_StockLevelId",
                table: "StockRecommendations",
                columns: new[] { "TenantId", "StockLevelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockRecommendations_TenantId_StoreId",
                table: "StockRecommendations",
                columns: new[] { "TenantId", "StoreId" });

            // The built-in roles that approve get the new permission, as new organizations do.
            migrationBuilder.Sql("""
                UPDATE Roles SET Permissions = JSON_MODIFY(Permissions, 'append $', 'inventory.approveLevels')
                WHERE Name IN (N'Administrator', N'Maintenance Manager')
                  AND NOT EXISTS (SELECT 1 FROM OPENJSON(Permissions) WHERE [value] = 'inventory.approveLevels');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StockLevelChangeLines");

            migrationBuilder.DropTable(
                name: "StockRecommendations");

            migrationBuilder.DropTable(
                name: "StockLevelChanges");

            migrationBuilder.DropColumn(
                name: "PartId",
                table: "AiCalls");
        }
    }
}
