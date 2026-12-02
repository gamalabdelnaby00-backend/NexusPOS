
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReturnsApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ApprovedByUserId",
                table: "SaleReturns",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_ApprovedByUserId",
                table: "SaleReturns",
                column: "ApprovedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_Users_ApprovedByUserId",
                table: "SaleReturns",
                column: "ApprovedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_Users_ApprovedByUserId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_ApprovedByUserId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "SaleReturns");
        }
    }
}
