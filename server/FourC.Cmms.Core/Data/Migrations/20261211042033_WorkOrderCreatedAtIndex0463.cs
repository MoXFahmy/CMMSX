using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrderCreatedAtIndex0463 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // WorkOrders is in CmmsDbContext.CompressedTables, so the index is PAGE-compressed (rule from 0.29.7). On SQL Server it is built
            // compressed in one pass, not built and then rebuilt: production's WorkOrders holds MEG's whole history, and the 0.46.3 hotfix
            // must start within the deploy's health-check grace.
            if (migrationBuilder.ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer")
                migrationBuilder.Sql("CREATE INDEX [IX_WorkOrders_TenantId_CreatedAt] ON [WorkOrders] ([TenantId], [CreatedAt]) INCLUDE ([IsDeleted]) WITH (DATA_COMPRESSION = PAGE);");
            else
                migrationBuilder.CreateIndex(
                    name: "IX_WorkOrders_TenantId_CreatedAt",
                    table: "WorkOrders",
                    columns: new[] { "TenantId", "CreatedAt" })
                    .Annotation("SqlServer:Include", new[] { "IsDeleted" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkOrders_TenantId_CreatedAt",
                table: "WorkOrders");
        }
    }
}
