using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LineItemRefProcurement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "VendorQuotationLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "PoLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "MaterialRequestLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "ChangeOrderLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorQuotationLines_ItemId",
                table: "VendorQuotationLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PoLines_ItemId",
                table: "PoLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MaterialRequestLines_ItemId",
                table: "MaterialRequestLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ChangeOrderLines_ItemId",
                table: "ChangeOrderLines",
                column: "ItemId");

            migrationBuilder.AddForeignKey(
                name: "FK_ChangeOrderLines_Items_ItemId",
                table: "ChangeOrderLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MaterialRequestLines_Items_ItemId",
                table: "MaterialRequestLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PoLines_Items_ItemId",
                table: "PoLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_VendorQuotationLines_Items_ItemId",
                table: "VendorQuotationLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ChangeOrderLines_Items_ItemId",
                table: "ChangeOrderLines");

            migrationBuilder.DropForeignKey(
                name: "FK_MaterialRequestLines_Items_ItemId",
                table: "MaterialRequestLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PoLines_Items_ItemId",
                table: "PoLines");

            migrationBuilder.DropForeignKey(
                name: "FK_VendorQuotationLines_Items_ItemId",
                table: "VendorQuotationLines");

            migrationBuilder.DropIndex(
                name: "IX_VendorQuotationLines_ItemId",
                table: "VendorQuotationLines");

            migrationBuilder.DropIndex(
                name: "IX_PoLines_ItemId",
                table: "PoLines");

            migrationBuilder.DropIndex(
                name: "IX_MaterialRequestLines_ItemId",
                table: "MaterialRequestLines");

            migrationBuilder.DropIndex(
                name: "IX_ChangeOrderLines_ItemId",
                table: "ChangeOrderLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "VendorQuotationLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "PoLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "MaterialRequestLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "ChangeOrderLines");
        }
    }
}
