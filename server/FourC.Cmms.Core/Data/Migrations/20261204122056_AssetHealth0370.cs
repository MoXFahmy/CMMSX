using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AssetHealth0370 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AgeAdjustYears",
                table: "Assets",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "CostConsequence",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "EnvironmentConsequence",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "FailureLikelihood",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "ProductionConsequence",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReplacementCost",
                table: "Assets",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "SafetyConsequence",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedLifeYears",
                table: "AssetCategories",
                type: "decimal(5,1)",
                precision: 5,
                scale: 1,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AssetHealth",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    CalculatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Health = table.Column<byte>(type: "tinyint", nullable: true),
                    Likelihood = table.Column<byte>(type: "tinyint", nullable: true),
                    Consequence = table.Column<byte>(type: "tinyint", nullable: false),
                    Risk = table.Column<byte>(type: "tinyint", nullable: true),
                    Criticality = table.Column<int>(type: "int", nullable: false),
                    AgeScore = table.Column<byte>(type: "tinyint", nullable: true),
                    PmScore = table.Column<byte>(type: "tinyint", nullable: true),
                    BreakdownsScore = table.Column<byte>(type: "tinyint", nullable: true),
                    ReadingsScore = table.Column<byte>(type: "tinyint", nullable: true),
                    BacklogScore = table.Column<byte>(type: "tinyint", nullable: true),
                    DowntimeScore = table.Column<byte>(type: "tinyint", nullable: true),
                    CostScore = table.Column<byte>(type: "tinyint", nullable: true),
                    StepsScore = table.Column<byte>(type: "tinyint", nullable: true),
                    Weights = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Facts = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Mrr = table.Column<decimal>(type: "decimal(9,1)", precision: 9, scale: 1, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetHealth", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssetHealth_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AssetHealthDays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Health = table.Column<byte>(type: "tinyint", nullable: true),
                    Likelihood = table.Column<byte>(type: "tinyint", nullable: true),
                    Consequence = table.Column<byte>(type: "tinyint", nullable: false),
                    Risk = table.Column<byte>(type: "tinyint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetHealthDays", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssetHealthDays_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AssetLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromAssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ToAssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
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
                    table.PrimaryKey("PK_AssetLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AssetLinks_Assets_FromAssetId",
                        column: x => x.FromAssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AssetLinks_Assets_ToAssetId",
                        column: x => x.ToAssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealth_AssetId",
                table: "AssetHealth",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealth_TenantId_AssetId",
                table: "AssetHealth",
                columns: new[] { "TenantId", "AssetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealth_TenantId_Risk",
                table: "AssetHealth",
                columns: new[] { "TenantId", "Risk" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealthDays_AssetId",
                table: "AssetHealthDays",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealthDays_TenantId_AssetId_Day",
                table: "AssetHealthDays",
                columns: new[] { "TenantId", "AssetId", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AssetHealthDays_TenantId_Day",
                table: "AssetHealthDays",
                columns: new[] { "TenantId", "Day" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetLinks_FromAssetId",
                table: "AssetLinks",
                column: "FromAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetLinks_TenantId_FromAssetId_ToAssetId_Kind",
                table: "AssetLinks",
                columns: new[] { "TenantId", "FromAssetId", "ToAssetId", "Kind" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AssetLinks_TenantId_LegacyRef",
                table: "AssetLinks",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AssetLinks_TenantId_ToAssetId",
                table: "AssetLinks",
                columns: new[] { "TenantId", "ToAssetId" });

            migrationBuilder.CreateIndex(
                name: "IX_AssetLinks_ToAssetId",
                table: "AssetLinks",
                column: "ToAssetId");

            // AssetHealth and AssetHealthDays are in CmmsDbContext.CompressedTables: every index on them is PAGE-compressed (rule from 0.29.7).
            if (migrationBuilder.ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer")
                foreach (var table in new[] { "AssetHealthDays", "AssetHealth" })
                    migrationBuilder.Sql($"ALTER TABLE [{table}] REBUILD WITH (DATA_COMPRESSION = PAGE); ALTER INDEX ALL ON [{table}] REBUILD WITH (DATA_COMPRESSION = PAGE);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssetHealth");

            migrationBuilder.DropTable(
                name: "AssetHealthDays");

            migrationBuilder.DropTable(
                name: "AssetLinks");

            migrationBuilder.DropColumn(
                name: "AgeAdjustYears",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "CostConsequence",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "EnvironmentConsequence",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "FailureLikelihood",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "ProductionConsequence",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "ReplacementCost",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "SafetyConsequence",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "ExpectedLifeYears",
                table: "AssetCategories");
        }
    }
}
