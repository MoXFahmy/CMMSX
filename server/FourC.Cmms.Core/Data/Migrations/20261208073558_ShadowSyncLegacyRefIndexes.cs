using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShadowSyncLegacyRefIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderStatusChanges_TenantId_LegacyRef",
                table: "WorkOrderStatusChanges",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderLabor_TenantId_LegacyRef",
                table: "WorkOrderLabor",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            // WorkOrderStatusChanges and WorkOrderLabor are in CmmsDbContext.CompressedTables: every index on them stays PAGE-compressed (rule from 0.29.7).
            if (migrationBuilder.ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer")
            {
                migrationBuilder.Sql("ALTER INDEX [IX_WorkOrderStatusChanges_TenantId_LegacyRef] ON [WorkOrderStatusChanges] REBUILD WITH (DATA_COMPRESSION = PAGE);");
                migrationBuilder.Sql("ALTER INDEX [IX_WorkOrderLabor_TenantId_LegacyRef] ON [WorkOrderLabor] REBUILD WITH (DATA_COMPRESSION = PAGE);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkOrderStatusChanges_TenantId_LegacyRef",
                table: "WorkOrderStatusChanges");

            migrationBuilder.DropIndex(
                name: "IX_WorkOrderLabor_TenantId_LegacyRef",
                table: "WorkOrderLabor");
        }
    }
}
