using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SpecificationFields0320 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSpecification",
                table: "CustomFields",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LabelAr",
                table: "CustomFields",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Max",
                table: "CustomFields",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Min",
                table: "CustomFields",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StarterKey",
                table: "CustomFields",
                type: "nvarchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Unit",
                table: "CustomFields",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsNameplate",
                table: "Attachments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "NameplateReadingId",
                table: "Attachments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NameplateText",
                table: "Assets",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attachments_NameplateReadingId",
                table: "Attachments",
                column: "NameplateReadingId",
                filter: "[NameplateReadingId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Attachments_NameplateReadingId",
                table: "Attachments");

            migrationBuilder.DropColumn(
                name: "IsSpecification",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "LabelAr",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "Max",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "Min",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "StarterKey",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "Unit",
                table: "CustomFields");

            migrationBuilder.DropColumn(
                name: "IsNameplate",
                table: "Attachments");

            migrationBuilder.DropColumn(
                name: "NameplateReadingId",
                table: "Attachments");

            migrationBuilder.DropColumn(
                name: "NameplateText",
                table: "Assets");
        }
    }
}
