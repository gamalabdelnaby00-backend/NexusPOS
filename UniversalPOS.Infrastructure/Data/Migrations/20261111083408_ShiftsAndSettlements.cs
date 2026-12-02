using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShiftsAndSettlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ActualTotal",
                table: "CashShifts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "CashShifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ClosedByUserId",
                table: "CashShifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedTotal",
                table: "CashShifts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "CashShifts",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<string>(
                name: "ShiftNumber",
                table: "CashShifts",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TotalDifference",
                table: "CashShifts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CashShiftSettlements",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CashShiftId = table.Column<int>(type: "int", nullable: false),
                    Method = table.Column<int>(type: "int", nullable: false),
                    ExpectedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ActualAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Difference = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashShiftSettlements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CashShiftSettlements_CashShifts_CashShiftId",
                        column: x => x.CashShiftId,
                        principalTable: "CashShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CashShifts_BranchId",
                table: "CashShifts",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_CashShifts_ClosedByUserId",
                table: "CashShifts",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_CashShifts_ShiftNumber",
                table: "CashShifts",
                column: "ShiftNumber",
                unique: true,
                filter: "[ShiftNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CashShiftSettlements_CashShiftId_Method",
                table: "CashShiftSettlements",
                columns: new[] { "CashShiftId", "Method" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CashShifts_Branches_BranchId",
                table: "CashShifts",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CashShifts_Users_ClosedByUserId",
                table: "CashShifts",
                column: "ClosedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CashShifts_Branches_BranchId",
                table: "CashShifts");

            migrationBuilder.DropForeignKey(
                name: "FK_CashShifts_Users_ClosedByUserId",
                table: "CashShifts");

            migrationBuilder.DropTable(
                name: "CashShiftSettlements");

            migrationBuilder.DropIndex(
                name: "IX_CashShifts_BranchId",
                table: "CashShifts");

            migrationBuilder.DropIndex(
                name: "IX_CashShifts_ClosedByUserId",
                table: "CashShifts");

            migrationBuilder.DropIndex(
                name: "IX_CashShifts_ShiftNumber",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "ActualTotal",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "ClosedByUserId",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "ExpectedTotal",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "ShiftNumber",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "TotalDifference",
                table: "CashShifts");
        }
    }
}
