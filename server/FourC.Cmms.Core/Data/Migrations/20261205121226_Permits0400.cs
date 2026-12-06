using System;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class Permits0400 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "HazardId",
                table: "WorkOrderTasks",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Hazards",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Precautions = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: true),
                    PrecautionsAr = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: true),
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
                    table.PrimaryKey("PK_Hazards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IsolationPoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LocationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Where = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    WhereAr = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    EnergyType = table.Column<int>(type: "int", nullable: false),
                    LockType = table.Column<int>(type: "int", nullable: false),
                    VerifyMethod = table.Column<int>(type: "int", nullable: false),
                    VerifyNotes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    VerifyNotesAr = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    FromAi = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_IsolationPoints", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IsolationPoints_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IsolationPoints_Locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "Locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IsolationPoints_Sites_SiteId",
                        column: x => x.SiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PermitTypes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    GasTestRequired = table.Column<bool>(type: "bit", nullable: false),
                    GasReadings = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    MaxValidityHours = table.Column<int>(type: "int", nullable: false),
                    NeedsApproval = table.Column<bool>(type: "bit", nullable: false),
                    Questions = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    ExtraSignatures = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_PermitTypes", x => x.Id);
                    table.CheckConstraint("CK_PermitTypes_MaxValidityHours", "[MaxValidityHours] BETWEEN 1 AND 168");
                });

            migrationBuilder.CreateTable(
                name: "WorkOrderIsolations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsolationPointId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Where = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    WhereAr = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    EnergyType = table.Column<int>(type: "int", nullable: false),
                    LockType = table.Column<int>(type: "int", nullable: false),
                    VerifyMethod = table.Column<int>(type: "int", nullable: false),
                    LockNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    AppliedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AppliedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AppliedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    VerifiedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VerifiedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RemovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RemovedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RemovedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SignedOffAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SignedOffById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SignedOffByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SignOffAttachmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrderIsolations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkOrderIsolations_IsolationPoints_IsolationPointId",
                        column: x => x.IsolationPointId,
                        principalTable: "IsolationPoints",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkOrderIsolations_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AssetSafetyItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    HazardId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IsolationPointId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PermitTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FromAi = table.Column<bool>(type: "bit", nullable: false),
                    AddedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AddedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetSafetyItems", x => x.Id);
                    table.CheckConstraint("CK_AssetSafetyItems_OneKind", "(CASE WHEN [HazardId] IS NULL THEN 0 ELSE 1 END) + (CASE WHEN [IsolationPointId] IS NULL THEN 0 ELSE 1 END) + (CASE WHEN [PermitTypeId] IS NULL THEN 0 ELSE 1 END) = 1");
                    table.ForeignKey(
                        name: "FK_AssetSafetyItems_Assets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "Assets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AssetSafetyItems_Hazards_HazardId",
                        column: x => x.HazardId,
                        principalTable: "Hazards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AssetSafetyItems_IsolationPoints_IsolationPointId",
                        column: x => x.IsolationPointId,
                        principalTable: "IsolationPoints",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AssetSafetyItems_PermitTypes_PermitTypeId",
                        column: x => x.PermitTypeId,
                        principalTable: "PermitTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Permits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SiteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermitTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Round = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RequestedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ApprovedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    IssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FirstIssuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ValidTo = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    IssuedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    IssuedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SuspendedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SuspendedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SuspendedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SuspendReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClosedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ClosedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CloseNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CancelledById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CancelledByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CancelReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    HolderEmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    HolderCompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    HolderName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    HolderPhone = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Answers = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    EndingNotifiedFor = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TimesSuspended = table.Column<int>(type: "int", nullable: false),
                    TimesExpired = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_Permits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Permits_Employees_HolderEmployeeId",
                        column: x => x.HolderEmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Permits_PermitTypes_PermitTypeId",
                        column: x => x.PermitTypeId,
                        principalTable: "PermitTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Permits_Sites_SiteId",
                        column: x => x.SiteId,
                        principalTable: "Sites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Permits_Suppliers_HolderCompanyId",
                        column: x => x.HolderCompanyId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Permits_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PmTaskSafetyItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PmTaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    HazardId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PermitTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FromAi = table.Column<bool>(type: "bit", nullable: false),
                    AddedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AddedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PmTaskSafetyItems", x => x.Id);
                    table.CheckConstraint("CK_PmTaskSafetyItems_OneKind", "(CASE WHEN [HazardId] IS NULL THEN 0 ELSE 1 END) + (CASE WHEN [PermitTypeId] IS NULL THEN 0 ELSE 1 END) = 1");
                    table.ForeignKey(
                        name: "FK_PmTaskSafetyItems_Hazards_HazardId",
                        column: x => x.HazardId,
                        principalTable: "Hazards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PmTaskSafetyItems_PermitTypes_PermitTypeId",
                        column: x => x.PermitTypeId,
                        principalTable: "PermitTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PmTaskSafetyItems_PmTasks_PmTaskId",
                        column: x => x.PmTaskId,
                        principalTable: "PmTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkOrderPermitRequirements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermitTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrderPermitRequirements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkOrderPermitRequirements_PermitTypes_PermitTypeId",
                        column: x => x.PermitTypeId,
                        principalTable: "PermitTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkOrderPermitRequirements_WorkOrders_WorkOrderId",
                        column: x => x.WorkOrderId,
                        principalTable: "WorkOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PermitGasTests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TakenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    TakenById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TakenByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Instrument = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Readings = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValueSql: "'[]'"),
                    Passed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PermitGasTests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PermitGasTests_Permits_PermitId",
                        column: x => x.PermitId,
                        principalTable: "Permits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PermitSignatures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Round = table.Column<int>(type: "int", nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    RoleName = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    SignedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SignedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SignedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AttachmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PermitSignatures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PermitSignatures_Permits_PermitId",
                        column: x => x.PermitId,
                        principalTable: "Permits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssetSafetyItems_AssetId",
                table: "AssetSafetyItems",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetSafetyItems_HazardId",
                table: "AssetSafetyItems",
                column: "HazardId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetSafetyItems_IsolationPointId",
                table: "AssetSafetyItems",
                column: "IsolationPointId");

            migrationBuilder.CreateIndex(
                name: "IX_AssetSafetyItems_PermitTypeId",
                table: "AssetSafetyItems",
                column: "PermitTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Hazards_TenantId_Code",
                table: "Hazards",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Hazards_TenantId_LegacyRef",
                table: "Hazards",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IsolationPoints_AssetId",
                table: "IsolationPoints",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_IsolationPoints_LocationId",
                table: "IsolationPoints",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_IsolationPoints_SiteId",
                table: "IsolationPoints",
                column: "SiteId");

            migrationBuilder.CreateIndex(
                name: "IX_IsolationPoints_TenantId_LegacyRef",
                table: "IsolationPoints",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_IsolationPoints_TenantId_SiteId_Code",
                table: "IsolationPoints",
                columns: new[] { "TenantId", "SiteId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PermitGasTests_PermitId",
                table: "PermitGasTests",
                column: "PermitId");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_HolderCompanyId",
                table: "Permits",
                column: "HolderCompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_HolderEmployeeId",
                table: "Permits",
                column: "HolderEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_PermitTypeId",
                table: "Permits",
                column: "PermitTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_SiteId",
                table: "Permits",
                column: "SiteId");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_TenantId_LegacyRef",
                table: "Permits",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_TenantId_Number",
                table: "Permits",
                columns: new[] { "TenantId", "Number" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Permits_TenantId_SiteId_Status",
                table: "Permits",
                columns: new[] { "TenantId", "SiteId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Permits_TenantId_Status_ValidTo",
                table: "Permits",
                columns: new[] { "TenantId", "Status", "ValidTo" });

            migrationBuilder.CreateIndex(
                name: "IX_Permits_TenantId_WorkOrderId",
                table: "Permits",
                columns: new[] { "TenantId", "WorkOrderId" });

            migrationBuilder.CreateIndex(
                name: "UX_Permits_LivePerType",
                table: "Permits",
                columns: new[] { "WorkOrderId", "PermitTypeId" },
                unique: true,
                filter: "[Status] IN (1,2,3,4) AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PermitSignatures_PermitId",
                table: "PermitSignatures",
                column: "PermitId");

            migrationBuilder.CreateIndex(
                name: "IX_PermitTypes_TenantId_Code",
                table: "PermitTypes",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PermitTypes_TenantId_LegacyRef",
                table: "PermitTypes",
                columns: new[] { "TenantId", "LegacyRef" },
                filter: "[LegacyRef] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PmTaskSafetyItems_HazardId",
                table: "PmTaskSafetyItems",
                column: "HazardId");

            migrationBuilder.CreateIndex(
                name: "IX_PmTaskSafetyItems_PermitTypeId",
                table: "PmTaskSafetyItems",
                column: "PermitTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_PmTaskSafetyItems_PmTaskId",
                table: "PmTaskSafetyItems",
                column: "PmTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderIsolations_IsolationPointId",
                table: "WorkOrderIsolations",
                column: "IsolationPointId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderIsolations_WorkOrderId_IsolationPointId",
                table: "WorkOrderIsolations",
                columns: new[] { "WorkOrderId", "IsolationPointId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderPermitRequirements_PermitTypeId",
                table: "WorkOrderPermitRequirements",
                column: "PermitTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrderPermitRequirements_WorkOrderId_PermitTypeId",
                table: "WorkOrderPermitRequirements",
                columns: new[] { "WorkOrderId", "PermitTypeId" },
                unique: true);

            // The built-in roles that manage maintenance get the three new permissions, as new organizations do (the statement the test runs).
            migrationBuilder.Sql(PermitsPermission.AppendSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssetSafetyItems");

            migrationBuilder.DropTable(
                name: "PermitGasTests");

            migrationBuilder.DropTable(
                name: "PermitSignatures");

            migrationBuilder.DropTable(
                name: "PmTaskSafetyItems");

            migrationBuilder.DropTable(
                name: "WorkOrderIsolations");

            migrationBuilder.DropTable(
                name: "WorkOrderPermitRequirements");

            migrationBuilder.DropTable(
                name: "Permits");

            migrationBuilder.DropTable(
                name: "Hazards");

            migrationBuilder.DropTable(
                name: "IsolationPoints");

            migrationBuilder.DropTable(
                name: "PermitTypes");

            migrationBuilder.DropColumn(
                name: "HazardId",
                table: "WorkOrderTasks");
        }
    }
}
