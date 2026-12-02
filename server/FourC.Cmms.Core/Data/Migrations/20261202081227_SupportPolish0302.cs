using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SupportPolish0302 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "SupportVisits",
                type: "nvarchar(5)",
                maxLength: 5,
                nullable: true);

            // 0.30.2: a language chosen in a visit used to be written to the shared support account; it now lives on the visit, so clear those.
            migrationBuilder.Sql("UPDATE [AspNetUsers] SET [Language] = NULL WHERE [IsSupportAccount] = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Language",
                table: "SupportVisits");
        }
    }
}
