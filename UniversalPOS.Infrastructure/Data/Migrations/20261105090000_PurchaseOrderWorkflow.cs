using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Purchase-order workflow: order number, branch, creator, approval / rejection / receiving audit columns, a row version for
    /// concurrency, frozen unit and product snapshots on the lines, per-product units, the document sequence table, and the
    /// supplier code / address and product manufacturer / preferred supplier columns. Existing rows are preserved and stay valid.
    /// </summary>
    /// <inheritdoc />
    public partial class PurchaseOrderWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ---- Purchases
            migrationBuilder.AddColumn<string>(name: "OrderNumber", table: "Purchases", type: "nvarchar(30)", maxLength: 30, nullable: true);
            migrationBuilder.AddColumn<int>(name: "BranchId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<int>(name: "CreatedByUserId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "CreatedAtUtc", table: "Purchases", type: "datetime2", nullable: true);
            migrationBuilder.AddColumn<string>(name: "Notes", table: "Purchases", type: "nvarchar(500)", maxLength: 500, nullable: true);
            migrationBuilder.AddColumn<int>(name: "ApprovedByUserId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "ApprovedAtUtc", table: "Purchases", type: "datetime2", nullable: true);
            migrationBuilder.AddColumn<int>(name: "RejectedByUserId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "RejectedAtUtc", table: "Purchases", type: "datetime2", nullable: true);
            migrationBuilder.AddColumn<string>(name: "RejectionReason", table: "Purchases", type: "nvarchar(500)", maxLength: 500, nullable: true);
            migrationBuilder.AddColumn<int>(name: "ReceivedByUserId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "ReceivedAtUtc", table: "Purchases", type: "datetime2", nullable: true);
            migrationBuilder.AddColumn<int>(name: "LastModifiedByUserId", table: "Purchases", type: "int", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "LastModifiedAtUtc", table: "Purchases", type: "datetime2", nullable: true);
            migrationBuilder.AddColumn<byte[]>(name: "RowVersion", table: "Purchases", type: "rowversion", rowVersion: true, nullable: false, defaultValue: new byte[0]);

            // ---- PurchaseItems (frozen snapshots; old rows count as base-unit lines with factor 1)
            migrationBuilder.AddColumn<decimal>(name: "ConversionFactor", table: "PurchaseItems", type: "decimal(18,4)", precision: 18, scale: 4, nullable: false, defaultValue: 1m);
            migrationBuilder.AddColumn<string>(name: "ProductCode", table: "PurchaseItems", type: "nvarchar(50)", maxLength: 50, nullable: true);
            migrationBuilder.AddColumn<string>(name: "ProductName", table: "PurchaseItems", type: "nvarchar(200)", maxLength: 200, nullable: true);
            migrationBuilder.AddColumn<string>(name: "UnitCode", table: "PurchaseItems", type: "nvarchar(30)", maxLength: 30, nullable: true);
            migrationBuilder.AddColumn<string>(name: "UnitNameAr", table: "PurchaseItems", type: "nvarchar(100)", maxLength: 100, nullable: true);
            migrationBuilder.AddColumn<string>(name: "UnitNameEn", table: "PurchaseItems", type: "nvarchar(100)", maxLength: 100, nullable: true);

            // ---- Products / Suppliers
            migrationBuilder.AddColumn<string>(name: "Manufacturer", table: "Products", type: "nvarchar(150)", maxLength: 150, nullable: true);
            migrationBuilder.AddColumn<int>(name: "PreferredSupplierId", table: "Products", type: "int", nullable: true);
            migrationBuilder.AddColumn<string>(name: "Code", table: "Suppliers", type: "nvarchar(30)", maxLength: 30, nullable: true);
            migrationBuilder.AddColumn<string>(name: "Address", table: "Suppliers", type: "nvarchar(300)", maxLength: 300, nullable: true);

            // Existing suppliers get a code (SUP-0001 ...) before the unique index is created.
            migrationBuilder.Sql("UPDATE Suppliers SET Code = 'SUP-' + RIGHT('0000' + CAST(Id AS varchar(10)), 4) WHERE Code IS NULL");

            // ---- new tables
            migrationBuilder.CreateTable(
                name: "DocumentSequences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    LastNumber = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table => { table.PrimaryKey("PK_DocumentSequences", x => x.Id); });

            migrationBuilder.CreateTable(
                name: "ProductUnits",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ConversionToBase = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    IsBase = table.Column<bool>(type: "bit", nullable: false),
                    AllowPurchase = table.Column<bool>(type: "bit", nullable: false),
                    AllowSale = table.Column<bool>(type: "bit", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductUnits", x => x.Id);
                    table.ForeignKey(name: "FK_ProductUnits_Products_ProductId", column: x => x.ProductId, principalTable: "Products",
                        principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                });

            // ---- indexes and foreign keys
            migrationBuilder.CreateIndex(name: "IX_DocumentSequences_Name", table: "DocumentSequences", column: "Name", unique: true);
            migrationBuilder.CreateIndex(name: "IX_ProductUnits_ProductId_Code", table: "ProductUnits", columns: new[] { "ProductId", "Code" }, unique: true);
            migrationBuilder.CreateIndex(name: "IX_Purchases_BranchId", table: "Purchases", column: "BranchId");
            migrationBuilder.CreateIndex(name: "IX_Purchases_OrderNumber", table: "Purchases", column: "OrderNumber", unique: true, filter: "[OrderNumber] IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_Products_PreferredSupplierId", table: "Products", column: "PreferredSupplierId");
            migrationBuilder.CreateIndex(name: "IX_Suppliers_Code", table: "Suppliers", column: "Code", unique: true, filter: "[Code] IS NOT NULL");

            migrationBuilder.AddForeignKey(name: "FK_Purchases_Branches_BranchId", table: "Purchases", column: "BranchId",
                principalTable: "Branches", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_Products_Suppliers_PreferredSupplierId", table: "Products", column: "PreferredSupplierId",
                principalTable: "Suppliers", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_Products_Suppliers_PreferredSupplierId", table: "Products");
            migrationBuilder.DropForeignKey(name: "FK_Purchases_Branches_BranchId", table: "Purchases");

            migrationBuilder.DropTable(name: "ProductUnits");
            migrationBuilder.DropTable(name: "DocumentSequences");

            migrationBuilder.DropIndex(name: "IX_Suppliers_Code", table: "Suppliers");
            migrationBuilder.DropIndex(name: "IX_Products_PreferredSupplierId", table: "Products");
            migrationBuilder.DropIndex(name: "IX_Purchases_OrderNumber", table: "Purchases");
            migrationBuilder.DropIndex(name: "IX_Purchases_BranchId", table: "Purchases");

            foreach (var column in new[] { "Address", "Code" }) migrationBuilder.DropColumn(name: column, table: "Suppliers");
            foreach (var column in new[] { "PreferredSupplierId", "Manufacturer" }) migrationBuilder.DropColumn(name: column, table: "Products");
            foreach (var column in new[] { "UnitNameEn", "UnitNameAr", "UnitCode", "ProductName", "ProductCode", "ConversionFactor" })
                migrationBuilder.DropColumn(name: column, table: "PurchaseItems");
            foreach (var column in new[]
                     {
                         "RowVersion", "LastModifiedAtUtc", "LastModifiedByUserId", "ReceivedAtUtc", "ReceivedByUserId", "RejectionReason",
                         "RejectedAtUtc", "RejectedByUserId", "ApprovedAtUtc", "ApprovedByUserId", "Notes", "CreatedAtUtc",
                         "CreatedByUserId", "BranchId", "OrderNumber"
                     })
                migrationBuilder.DropColumn(name: column, table: "Purchases");
        }
    }
}
