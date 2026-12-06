using System;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Maps0420 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ChainageFromKm",
                table: "WorkRequests",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ChainageToKm",
                table: "WorkRequests",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "WorkRequests",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "WorkRequests",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ChainageFromKm",
                table: "WorkOrders",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ChainageToKm",
                table: "WorkOrders",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "WorkOrders",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "WorkOrders",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AppVersion",
                table: "UserSessions",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastSyncAt",
                table: "UserSessions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "PendingActions",
                table: "UserSessions",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ViewVersion",
                table: "UserSessions",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "PositionAccuracyM",
                table: "Locations",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PositionSetAt",
                table: "Locations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "PositionSource",
                table: "Locations",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EndChainageKm",
                table: "Assets",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Latitude",
                table: "Assets",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LinePoints",
                table: "Assets",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Longitude",
                table: "Assets",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "PositionAccuracyM",
                table: "Assets",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PositionSetAt",
                table: "Assets",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "PositionSource",
                table: "Assets",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StartChainageKm",
                table: "Assets",
                type: "decimal(9,3)",
                precision: 9,
                scale: 3,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WorkOrderCheckIns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DistanceM = table.Column<int>(type: "int", nullable: false),
                    AccuracyM = table.Column<short>(type: "smallint", nullable: false),
                    Near = table.Column<bool>(type: "bit", nullable: false),
                    PointSource = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrderCheckIns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkOrderCheckIns_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_Position",
                table: "Assets",
                columns: new[] { "TenantId", "Latitude", "Longitude" },
                filter: "[Latitude] IS NOT NULL")
                .Annotation("SqlServer:Include", new[] { "SiteId", "LocationId", "Status", "AssetNumber" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Assets_Chainage",
                table: "Assets",
                sql: "([StartChainageKm] IS NULL AND [EndChainageKm] IS NULL) OR ([StartChainageKm] IS NOT NULL AND [EndChainageKm] IS NOT NULL AND [EndChainageKm] > [StartChainageKm])");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Assets_Position",
                table: "Assets",
                sql: "([Latitude] IS NULL AND [Longitude] IS NULL) OR ([Latitude] IS NOT NULL AND [Longitude] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCheckIns_TenantId_WorkOrderId",
                table: "WorkOrderCheckIns",
                columns: new[] { "TenantId", "WorkOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCheckIns_WorkOrderId",
                table: "WorkOrderCheckIns",
                column: "WorkOrderId");

            // Existing organizations get an explicit maps block, off.
            migrationBuilder.Sql(MapsMigrationSql.Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkOrderCheckIns");

            migrationBuilder.DropIndex(
                name: "IX_Assets_Position",
                table: "Assets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Assets_Chainage",
                table: "Assets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Assets_Position",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "ChainageFromKm",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ChainageToKm",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ChainageFromKm",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "ChainageToKm",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "AppVersion",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "LastSyncAt",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "PendingActions",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "ViewVersion",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "PositionAccuracyM",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "PositionSetAt",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "PositionSource",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "EndChainageKm",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "Latitude",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "LinePoints",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "Longitude",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "PositionAccuracyM",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "PositionSetAt",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "PositionSource",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "StartChainageKm",
                table: "Assets");
        }
    }
}
