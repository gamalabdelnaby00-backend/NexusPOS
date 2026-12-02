using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReceiptTemplates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    InvoiceTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    FooterLine = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    PaperWidthMm = table.Column<int>(type: "int", nullable: false),
                    ShowLogo = table.Column<bool>(type: "bit", nullable: false),
                    LogoKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ShowBranchName = table.Column<bool>(type: "bit", nullable: false),
                    ShowBranchAddress = table.Column<bool>(type: "bit", nullable: false),
                    ShowBranchPhone = table.Column<bool>(type: "bit", nullable: false),
                    ShowInvoiceNumber = table.Column<bool>(type: "bit", nullable: false),
                    ShowDateTime = table.Column<bool>(type: "bit", nullable: false),
                    ShowCashierName = table.Column<bool>(type: "bit", nullable: false),
                    ShowItemCount = table.Column<bool>(type: "bit", nullable: false),
                    ShowPaymentDetails = table.Column<bool>(type: "bit", nullable: false),
                    AutoPrintAfterSale = table.Column<bool>(type: "bit", nullable: false),
                    PrinterName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceiptTemplates", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReceiptTemplates");
        }
    }
}
