using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PoRequisitionTrail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "MaterialRequestId",
                table: "PurchaseOrders",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_MaterialRequestId",
                table: "PurchaseOrders",
                column: "MaterialRequestId");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseOrders_MaterialRequests_MaterialRequestId",
                table: "PurchaseOrders",
                column: "MaterialRequestId",
                principalTable: "MaterialRequests",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseOrders_MaterialRequests_MaterialRequestId",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_MaterialRequestId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "MaterialRequestId",
                table: "PurchaseOrders");
        }
    }
}
