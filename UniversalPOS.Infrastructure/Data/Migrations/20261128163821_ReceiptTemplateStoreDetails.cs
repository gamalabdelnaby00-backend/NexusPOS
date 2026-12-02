using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptTemplateStoreDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LogoKey",
                table: "ReceiptTemplates");


            migrationBuilder.RenameColumn(
                name: "ShowBranchAddress",
                table: "ReceiptTemplates",
                newName: "ShowAddress");

            migrationBuilder.AddColumn<bool>(
                name: "ContactAtBottom",
                table: "ReceiptTemplates",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "LogoImage",
                table: "ReceiptTemplates",
                type: "varbinary(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StoreAddress",
                table: "ReceiptTemplates",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StorePhone",
                table: "ReceiptTemplates",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContactAtBottom",
                table: "ReceiptTemplates");

            migrationBuilder.DropColumn(
                name: "LogoImage",
                table: "ReceiptTemplates");

            migrationBuilder.DropColumn(
                name: "StoreAddress",
                table: "ReceiptTemplates");

            migrationBuilder.DropColumn(
                name: "StorePhone",
                table: "ReceiptTemplates");

            migrationBuilder.RenameColumn(
                name: "ShowPhone",
                table: "ReceiptTemplates",
                newName: "ShowBranchPhone");

            migrationBuilder.RenameColumn(
                name: "ShowAddress",
                table: "ReceiptTemplates",
                newName: "ShowBranchAddress");

            migrationBuilder.AddColumn<string>(
                name: "LogoKey",
                table: "ReceiptTemplates",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);
        }
    }
}
