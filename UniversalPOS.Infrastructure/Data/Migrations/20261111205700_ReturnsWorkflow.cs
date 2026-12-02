using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReturnsWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "SaleReturns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CashShiftId",
                table: "SaleReturns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OperationId",
                table: "SaleReturns",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalCashShiftId",
                table: "SaleReturns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalCashierUserId",
                table: "SaleReturns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RefundMethodDiffersFromOriginal",
                table: "SaleReturns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReturnNumber",
                table: "SaleReturns",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Condition",
                table: "SaleReturnItems",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_BranchId",
                table: "SaleReturns",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_CashShiftId",
                table: "SaleReturns",
                column: "CashShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_OperationId",
                table: "SaleReturns",
                column: "OperationId",
                unique: true,
                filter: "[OperationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_OriginalCashierUserId",
                table: "SaleReturns",
                column: "OriginalCashierUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_OriginalCashShiftId",
                table: "SaleReturns",
                column: "OriginalCashShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_SaleReturns_ReturnNumber",
                table: "SaleReturns",
                column: "ReturnNumber",
                unique: true,
                filter: "[ReturnNumber] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_Branches_BranchId",
                table: "SaleReturns",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_CashShifts_CashShiftId",
                table: "SaleReturns",
                column: "CashShiftId",
                principalTable: "CashShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_CashShifts_OriginalCashShiftId",
                table: "SaleReturns",
                column: "OriginalCashShiftId",
                principalTable: "CashShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SaleReturns_Users_OriginalCashierUserId",
                table: "SaleReturns",
                column: "OriginalCashierUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_Branches_BranchId",
                table: "SaleReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_CashShifts_CashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_CashShifts_OriginalCashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SaleReturns_Users_OriginalCashierUserId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_BranchId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_CashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_OperationId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_OriginalCashierUserId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_OriginalCashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropIndex(
                name: "IX_SaleReturns_ReturnNumber",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "CashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "OperationId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "OriginalCashShiftId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "OriginalCashierUserId",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "RefundMethodDiffersFromOriginal",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "ReturnNumber",
                table: "SaleReturns");

            migrationBuilder.DropColumn(
                name: "Condition",
                table: "SaleReturnItems");
        }
    }
}
