using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class BranchStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_StockBalances",
                table: "StockBalances");

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "StockMovements",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "StockBalances",
                type: "int",
                nullable: false,
                defaultValue: 0);
            migrationBuilder.Sql(@"
DECLARE @b int = (SELECT TOP 1 Id FROM Branches WHERE IsActive = 1 ORDER BY Id);
IF @b IS NULL SET @b = (SELECT TOP 1 Id FROM Branches ORDER BY Id);
IF @b IS NULL THROW 50000, 'Create a branch before applying this migration.', 1;
UPDATE StockBalances  SET BranchId = @b WHERE BranchId = 0;
UPDATE StockMovements SET BranchId = @b WHERE BranchId = 0;");

            migrationBuilder.AlterColumn<string>(
                name: "Description",
                table: "ReceiptTemplates",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(1000)",
                oldMaxLength: 1000);

            migrationBuilder.AddPrimaryKey(
                name: "PK_StockBalances",
                table: "StockBalances",
                columns: new[] { "BranchId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_BranchId",
                table: "StockMovements",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_StockBalances_ProductId",
                table: "StockBalances",
                column: "ProductId");

            migrationBuilder.AddForeignKey(
                name: "FK_StockBalances_Branches_BranchId",
                table: "StockBalances",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockMovements_Branches_BranchId",
                table: "StockMovements",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StockBalances_Branches_BranchId",
                table: "StockBalances");

            migrationBuilder.DropForeignKey(
                name: "FK_StockMovements_Branches_BranchId",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_BranchId",
                table: "StockMovements");

            migrationBuilder.DropPrimaryKey(
                name: "PK_StockBalances",
                table: "StockBalances");

            migrationBuilder.DropIndex(
                name: "IX_StockBalances_ProductId",
                table: "StockBalances");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "StockMovements");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "StockBalances");

            migrationBuilder.AlterColumn<string>(
                name: "Description",
                table: "ReceiptTemplates",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500);

            migrationBuilder.AddPrimaryKey(
                name: "PK_StockBalances",
                table: "StockBalances",
                column: "ProductId");
        }
    }
}
