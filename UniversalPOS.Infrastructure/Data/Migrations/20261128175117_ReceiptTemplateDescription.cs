using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptTemplateDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ShowPhone",
                table: "ReceiptTemplates");

            migrationBuilder.RenameColumn(
                name: "StorePhone",
                table: "ReceiptTemplates",
                newName: "BranchLine");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "ReceiptTemplates",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Description",
                table: "ReceiptTemplates");

            migrationBuilder.RenameColumn(
                name: "BranchLine",
                table: "ReceiptTemplates",
                newName: "StorePhone");

            migrationBuilder.AddColumn<bool>(
                name: "ShowPhone",
                table: "ReceiptTemplates",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }
    }
}
