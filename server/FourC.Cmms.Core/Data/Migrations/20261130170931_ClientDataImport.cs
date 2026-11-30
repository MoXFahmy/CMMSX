using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClientDataImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SetupSince",
                table: "Tenants",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WentLiveAt",
                table: "Tenants",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAt",
                table: "ClientDeletions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RowsDeleted",
                table: "ClientDeletions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "RowsTotal",
                table: "ClientDeletions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "FileKeys",
                table: "ClientDeletions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BackupKeys",
                table: "ClientDeletions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeZone",
                table: "ClientDeletions",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LegacyBackups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    UploadId = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    UploadedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OperatorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReadyAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RemovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyBackups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LegacyImportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BackupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    StartedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OperatorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    NotBefore = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    HeartbeatAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NotifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Stage = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Step = table.Column<int>(type: "int", nullable: false),
                    Steps = table.Column<int>(type: "int", nullable: false),
                    Done = table.Column<long>(type: "bigint", nullable: false),
                    Total = table.Column<long>(type: "bigint", nullable: false),
                    ReportJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MeasuredMb = table.Column<long>(type: "bigint", nullable: true),
                    Error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    TaskArn = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyImportJobs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyBackups_TenantId_StartedAt",
                table: "LegacyBackups",
                columns: new[] { "TenantId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportJobs_Status_CreatedAt",
                table: "LegacyImportJobs",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportJobs_TenantId",
                table: "LegacyImportJobs",
                column: "TenantId",
                unique: true,
                filter: "[Status] IN ('Queued','Waiting','Starting','Running','Stopping')");

            // Deletions from before the background worker are complete.
            migrationBuilder.Sql("UPDATE [ClientDeletions] SET [CompletedAt] = [DeletedAt] WHERE [CompletedAt] IS NULL");

            Compress(migrationBuilder, "PAGE");
        }

        // Frozen here on purpose: a migration doesn't change when CmmsDbContext.CompressedTables does.
        private static readonly string[] Tables =
            ["WorkOrders", "AuditEntries", "WorkOrderStatusChanges", "WorkOrderTasks", "WorkOrderLabor", "WorkOrderAssets", "WorkRequests", "StockTransactions"];

        /// <summary>
        /// Rebuilds the biggest history tables, and every index on them, with the given compression (SQL Server only; other providers have none).
        /// Later migrations that rebuild one of these tables must keep PAGE (ClientDataImportModelTests checks).
        /// </summary>
        private static void Compress(MigrationBuilder migrationBuilder, string compression)
        {
            if (migrationBuilder.ActiveProvider != "Microsoft.EntityFrameworkCore.SqlServer") return;
            // One rebuild per table: with a clustered index, ALTER INDEX ALL rebuilds it and every other index; a heap needs ALTER TABLE as well.
            foreach (var table in Tables)
                migrationBuilder.Sql(
                    $"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'[{table}]') AND type = 1) " +
                    $"ALTER TABLE [{table}] REBUILD WITH (DATA_COMPRESSION = {compression}); " +
                    $"ALTER INDEX ALL ON [{table}] REBUILD WITH (DATA_COMPRESSION = {compression});");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Compress(migrationBuilder, "NONE");

            migrationBuilder.DropTable(
                name: "LegacyBackups");

            migrationBuilder.DropTable(
                name: "LegacyImportJobs");

            migrationBuilder.DropColumn(
                name: "SetupSince",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "WentLiveAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "RowsDeleted",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "RowsTotal",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "FileKeys",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "BackupKeys",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "TimeZone",
                table: "ClientDeletions");
        }
    }
}
