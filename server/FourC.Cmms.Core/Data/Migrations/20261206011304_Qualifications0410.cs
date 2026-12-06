using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Qualifications0410 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "QualificationIds",
                table: "WorkOrders",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ToolCheckoutId",
                table: "WorkOrderCosts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CrewTypeId",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeadEmployeeId",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QualificationIds",
                table: "PmTasks",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AddTeamMembers",
                table: "PmSchedules",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "QualificationIds",
                table: "PermitTypes",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsTool",
                table: "Parts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "ToolRate",
                table: "Parts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CrewTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    QualificationIds = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_CrewTypes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PmTaskTools",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PmTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    PlannedHours = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Sequence = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PmTaskTools", x => x.Id);
                    table.CheckConstraint("CK_PmTaskTools_PlannedHours", "[PlannedHours] IS NULL OR [PlannedHours] BETWEEN 0 AND 1000");
                    table.CheckConstraint("CK_PmTaskTools_Quantity", "[Quantity] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_PmTaskTools_Parts_PartId",
                        column: x => x.PartId,
                        principalTable: "Parts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PmTaskTools_PmTasks_PmTaskId",
                        column: x => x.PmTaskId,
                        principalTable: "PmTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Qualifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    ValidityMonths = table.Column<int>(type: "int", nullable: true),
                    RemindDays = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_Qualifications", x => x.Id);
                    table.CheckConstraint("CK_Qualifications_RemindDays", "[RemindDays] BETWEEN 0 AND 180");
                    table.CheckConstraint("CK_Qualifications_ValidityMonths", "[ValidityMonths] IS NULL OR [ValidityMonths] BETWEEN 1 AND 120");
                });

            migrationBuilder.CreateTable(
                name: "ToolCheckouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StoreId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OutAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OutById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OutByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DueBackAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReturnedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReturnedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReturnedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Hours = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Rate = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    LostAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OverdueNotifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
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
                    table.PrimaryKey("PK_ToolCheckouts", x => x.Id);
                    table.CheckConstraint("CK_ToolCheckouts_Target", "[EmployeeId] IS NOT NULL OR [WorkOrderId] IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_ToolCheckouts_Assets_UnitId",
                        column: x => x.UnitId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkOrderTools",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StoreId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    PlannedHours = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrderTools", x => x.Id);
                    table.CheckConstraint("CK_WorkOrderTools_PlannedHours", "[PlannedHours] IS NULL OR [PlannedHours] BETWEEN 0 AND 1000");
                    table.CheckConstraint("CK_WorkOrderTools_Quantity", "[Quantity] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_WorkOrderTools_Parts_PartId",
                        column: x => x.PartId,
                        principalTable: "Parts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkOrderTools_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeQualifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QualificationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                    IssuedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RemindedFor = table.Column<DateOnly>(type: "date", nullable: true),
                    EndedNotifiedFor = table.Column<DateOnly>(type: "date", nullable: true),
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
                    table.PrimaryKey("PK_EmployeeQualifications", x => x.Id);
                    table.CheckConstraint("CK_EmployeeQualifications_Dates", "[ExpiresOn] IS NULL OR [ExpiresOn] >= [IssuedOn]");
                    table.ForeignKey(
                        name: "FK_EmployeeQualifications_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeQualifications_Qualifications_QualificationId",
                        column: x => x.QualificationId,
                        principalTable: "Qualifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderCosts_ToolCheckoutId",
                table: "WorkOrderCosts",
                column: "ToolCheckoutId",
                unique: true,
                filter: "[ToolCheckoutId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Teams_CrewTypeId",
                table: "Teams",
                column: "CrewTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Teams_LeadEmployeeId",
                table: "Teams",
                column: "LeadEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_CrewTypes_TenantId_Code",
                table: "CrewTypes",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CrewTypes_TenantId_LegacyRef",
                table: "CrewTypes",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeQualifications_EmployeeId",
                table: "EmployeeQualifications",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeQualifications_QualificationId",
                table: "EmployeeQualifications",
                column: "QualificationId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeQualifications_TenantId_EmployeeId_QualificationId",
                table: "EmployeeQualifications",
                columns: new[] { "TenantId", "EmployeeId", "QualificationId" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeQualifications_TenantId_ExpiresOn",
                table: "EmployeeQualifications",
                columns: new[] { "TenantId", "ExpiresOn" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeQualifications_TenantId_LegacyRef",
                table: "EmployeeQualifications",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PmTaskTools_PartId",
                table: "PmTaskTools",
                column: "PartId");

            migrationBuilder.CreateIndex(
                name: "IX_PmTaskTools_PmTaskId_PartId",
                table: "PmTaskTools",
                columns: new[] { "PmTaskId", "PartId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Qualifications_TenantId_Code",
                table: "Qualifications",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Qualifications_TenantId_LegacyRef",
                table: "Qualifications",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ToolCheckouts_TenantId_EmployeeId_ReturnedAt",
                table: "ToolCheckouts",
                columns: new[] { "TenantId", "EmployeeId", "ReturnedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ToolCheckouts_TenantId_LegacyRef",
                table: "ToolCheckouts",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ToolCheckouts_TenantId_SiteId_DueBackAt",
                table: "ToolCheckouts",
                columns: new[] { "TenantId", "SiteId", "DueBackAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ToolCheckouts_TenantId_WorkOrderId",
                table: "ToolCheckouts",
                columns: new[] { "TenantId", "WorkOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_ToolCheckouts_UnitId",
                table: "ToolCheckouts",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "UX_ToolCheckouts_OpenPerUnit",
                table: "ToolCheckouts",
                columns: new[] { "TenantId", "UnitId" },
                unique: true,
                filter: "[ReturnedAt] IS NULL AND [LostAt] IS NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderTools_PartId",
                table: "WorkOrderTools",
                column: "PartId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderTools_TenantId_WorkOrderId",
                table: "WorkOrderTools",
                columns: new[] { "TenantId", "WorkOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderTools_WorkOrderId",
                table: "WorkOrderTools",
                column: "WorkOrderId");

            migrationBuilder.AddForeignKey(
                name: "FK_Teams_CrewTypes_CrewTypeId",
                table: "Teams",
                column: "CrewTypeId",
                principalTable: "CrewTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Teams_Employees_LeadEmployeeId",
                table: "Teams",
                column: "LeadEmployeeId",
                principalTable: "Employees",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Teams_CrewTypes_CrewTypeId",
                table: "Teams");

            migrationBuilder.DropForeignKey(
                name: "FK_Teams_Employees_LeadEmployeeId",
                table: "Teams");

            migrationBuilder.DropTable(
                name: "CrewTypes");

            migrationBuilder.DropTable(
                name: "EmployeeQualifications");

            migrationBuilder.DropTable(
                name: "PmTaskTools");

            migrationBuilder.DropTable(
                name: "ToolCheckouts");

            migrationBuilder.DropTable(
                name: "WorkOrderTools");

            migrationBuilder.DropTable(
                name: "Qualifications");

            migrationBuilder.DropIndex(
                name: "IX_WorkOrderCosts_ToolCheckoutId",
                table: "WorkOrderCosts");

            migrationBuilder.DropIndex(
                name: "IX_Teams_CrewTypeId",
                table: "Teams");

            migrationBuilder.DropIndex(
                name: "IX_Teams_LeadEmployeeId",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "QualificationIds",
                table: "WorkOrders");

            migrationBuilder.DropColumn(
                name: "ToolCheckoutId",
                table: "WorkOrderCosts");

            migrationBuilder.DropColumn(
                name: "CrewTypeId",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "LeadEmployeeId",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "QualificationIds",
                table: "PmTasks");

            migrationBuilder.DropColumn(
                name: "AddTeamMembers",
                table: "PmSchedules");

            migrationBuilder.DropColumn(
                name: "QualificationIds",
                table: "PermitTypes");

            migrationBuilder.DropColumn(
                name: "IsTool",
                table: "Parts");

            migrationBuilder.DropColumn(
                name: "ToolRate",
                table: "Parts");
        }
    }
}
