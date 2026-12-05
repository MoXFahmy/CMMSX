using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FourC.Cmms.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class FmeaProposalPoll0390 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_FmeaProposals_Status_Kind_NextTryAt",
                table: "FmeaProposals",
                columns: new[] { "Status", "Kind", "NextTryAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FmeaProposals_Status_Kind_NextTryAt",
                table: "FmeaProposals");
        }
    }
}
