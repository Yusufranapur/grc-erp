using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EquipmentFuelMaintCostCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CostCodeId",
                table: "MaintenanceOrders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CostCodeId",
                table: "FuelLogs",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MaintenanceOrders_CostCodeId",
                table: "MaintenanceOrders",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_FuelLogs_CostCodeId",
                table: "FuelLogs",
                column: "CostCodeId");

            migrationBuilder.AddForeignKey(
                name: "FK_FuelLogs_CostCodes_CostCodeId",
                table: "FuelLogs",
                column: "CostCodeId",
                principalTable: "CostCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MaintenanceOrders_CostCodes_CostCodeId",
                table: "MaintenanceOrders",
                column: "CostCodeId",
                principalTable: "CostCodes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FuelLogs_CostCodes_CostCodeId",
                table: "FuelLogs");

            migrationBuilder.DropForeignKey(
                name: "FK_MaintenanceOrders_CostCodes_CostCodeId",
                table: "MaintenanceOrders");

            migrationBuilder.DropIndex(
                name: "IX_MaintenanceOrders_CostCodeId",
                table: "MaintenanceOrders");

            migrationBuilder.DropIndex(
                name: "IX_FuelLogs_CostCodeId",
                table: "FuelLogs");

            migrationBuilder.DropColumn(
                name: "CostCodeId",
                table: "MaintenanceOrders");

            migrationBuilder.DropColumn(
                name: "CostCodeId",
                table: "FuelLogs");
        }
    }
}
