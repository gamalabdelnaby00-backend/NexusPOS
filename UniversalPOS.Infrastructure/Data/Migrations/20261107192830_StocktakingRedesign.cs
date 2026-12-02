using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class StocktakingRedesign : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "StockAdjustments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CountNumber",
                table: "StockAdjustments",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "StockAdjustments",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartedAtUtc",
                table: "StockAdjustments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CountUnitCode",
                table: "StockAdjustmentItems",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CountUnitFactor",
                table: "StockAdjustmentItems",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "EnteredQuantity",
                table: "StockAdjustmentItems",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "IsCounted",
                table: "StockAdjustmentItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_CountNumber",
                table: "StockAdjustments",
                column: "CountNumber",
                unique: true,
                filter: "[CountNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockAdjustments_OneOpenCountPerBranch",
                table: "StockAdjustments",
                column: "BranchId",
                unique: true,
                filter: "[Status] = 0 AND [CountNumber] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_StockAdjustments_Branches_BranchId",
                table: "StockAdjustments",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StockAdjustments_Branches_BranchId",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_CountNumber",
                table: "StockAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_StockAdjustments_OneOpenCountPerBranch",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "CountNumber",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "StartedAtUtc",
                table: "StockAdjustments");

            migrationBuilder.DropColumn(
                name: "CountUnitCode",
                table: "StockAdjustmentItems");

            migrationBuilder.DropColumn(
                name: "CountUnitFactor",
                table: "StockAdjustmentItems");

            migrationBuilder.DropColumn(
                name: "EnteredQuantity",
                table: "StockAdjustmentItems");

            migrationBuilder.DropColumn(
                name: "IsCounted",
                table: "StockAdjustmentItems");
        }
    }
}
