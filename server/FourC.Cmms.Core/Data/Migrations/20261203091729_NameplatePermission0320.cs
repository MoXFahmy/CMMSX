using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class NameplatePermission0320 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing organizations' Technician and Maintenance Manager roles get "Record nameplates", as new ones do (0.32.0). No schema change.
            migrationBuilder.Sql(NameplatePermission.AppendSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
