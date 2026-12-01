using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClientSecurity030 : Migration
    {
        /// <summary>E-mails with a one-time link that were already sent or failed keep no text: the link in them is a key (0.30.0). Pending ones are left to be sent.</summary>
        public const string BlankSentLinkMailSql =
            "UPDATE OutboundEmails SET HtmlBody = N'', TextBody = N'' " +
            "WHERE EventKey IN (N'user.invite', N'user.reset', N'signup.confirm', N'operator.setup') AND Status <> 1";

        /// <summary>Phones already signed in keep their exemption from session limits (0.30.0): <c>Sessions.DeviceName</c> names the Android app's sessions "Android app x.y.z".</summary>
        public const string MarkAppSessionsSql = "UPDATE UserSessions SET AppSession = 1 WHERE DeviceName LIKE N'Android app%'";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AppSession",
                table: "UserSessions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Country",
                table: "UserSessions",
                type: "nvarchar(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NotAfter",
                table: "UserSessions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SecondStepAt",
                table: "UserSessions",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LastMonthlyExportFor",
                table: "Tenants",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedToken",
                table: "OutboundEmails",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CertificateCode",
                table: "ClientDeletions",
                type: "nvarchar(19)",
                maxLength: 19,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastPasskeyOptionsAt",
                table: "AspNetUsers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastTotpStep",
                table: "AspNetUsers",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedTotpSecret",
                table: "AspNetUsers",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecoveryCodeHashes",
                table: "AspNetUsers",
                type: "nvarchar(max)",
                nullable: false,
                defaultValueSql: "'[]'");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TwoStepEnabledAt",
                table: "AspNetUsers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TwoStepNudgedAt",
                table: "AspNetUsers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AccessReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedById = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SignedOffAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SignedOffById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SignedOffByName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Rows = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    VerificationCode = table.Column<string>(type: "nvarchar(19)", maxLength: 19, nullable: true),
                    PeopleCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccessReviews", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserPasskeys",
                columns: table => new
                {
                    CredentialId = table.Column<byte[]>(type: "varbinary(1024)", maxLength: 1024, nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Data = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserPasskeys", x => x.CredentialId);
                    table.ForeignKey(
                        name: "FK_AspNetUserPasskeys_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KnownDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeviceKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DeviceName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastCountry = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnownDevices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClientDeletions_CertificateCode",
                table: "ClientDeletions",
                column: "CertificateCode",
                unique: true,
                filter: "[CertificateCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AccessReviews_TenantId_StartedAt",
                table: "AccessReviews",
                columns: new[] { "TenantId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AccessReviews_VerificationCode",
                table: "AccessReviews",
                column: "VerificationCode",
                unique: true,
                filter: "[VerificationCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserPasskeys_UserId",
                table: "AspNetUserPasskeys",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_KnownDevices_TenantId",
                table: "KnownDevices",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_KnownDevices_UserId_DeviceKeyHash",
                table: "KnownDevices",
                columns: new[] { "UserId", "DeviceKeyHash" },
                unique: true);

            migrationBuilder.Sql(BlankSentLinkMailSql);
            migrationBuilder.Sql(MarkAppSessionsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccessReviews");

            migrationBuilder.DropTable(
                name: "AspNetUserPasskeys");

            migrationBuilder.DropTable(
                name: "KnownDevices");

            migrationBuilder.DropIndex(
                name: "IX_ClientDeletions_CertificateCode",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "AppSession",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "Country",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "NotAfter",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "SecondStepAt",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "LastMonthlyExportFor",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "ProtectedToken",
                table: "OutboundEmails");

            migrationBuilder.DropColumn(
                name: "CertificateCode",
                table: "ClientDeletions");

            migrationBuilder.DropColumn(
                name: "LastPasskeyOptionsAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "LastTotpStep",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ProtectedTotpSecret",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "RecoveryCodeHashes",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "TwoStepEnabledAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "TwoStepNudgedAt",
                table: "AspNetUsers");
        }
    }
}
