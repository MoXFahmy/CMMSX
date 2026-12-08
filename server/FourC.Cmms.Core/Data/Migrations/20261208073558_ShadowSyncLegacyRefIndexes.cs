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
