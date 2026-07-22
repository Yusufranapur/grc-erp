using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ItemLibrary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "QuotationLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "EstimationLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ItemId",
                table: "BoqLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Items",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ItemCode = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Category = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Subcategory = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    DefaultRate = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Items", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuotationLines_ItemId",
                table: "QuotationLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_EstimationLines_ItemId",
                table: "EstimationLines",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_BoqLines_ItemId",
                table: "BoqLines",
                column: "ItemId");

            migrationBuilder.AddForeignKey(
                name: "FK_BoqLines_Items_ItemId",
                table: "BoqLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_EstimationLines_Items_ItemId",
                table: "EstimationLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_QuotationLines_Items_ItemId",
                table: "QuotationLines",
                column: "ItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BoqLines_Items_ItemId",
                table: "BoqLines");

            migrationBuilder.DropForeignKey(
                name: "FK_EstimationLines_Items_ItemId",
                table: "EstimationLines");

            migrationBuilder.DropForeignKey(
                name: "FK_QuotationLines_Items_ItemId",
                table: "QuotationLines");

            migrationBuilder.DropTable(
                name: "Items");

            migrationBuilder.DropIndex(
                name: "IX_QuotationLines_ItemId",
                table: "QuotationLines");

            migrationBuilder.DropIndex(
                name: "IX_EstimationLines_ItemId",
                table: "EstimationLines");

            migrationBuilder.DropIndex(
                name: "IX_BoqLines_ItemId",
                table: "BoqLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "QuotationLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "EstimationLines");

            migrationBuilder.DropColumn(
                name: "ItemId",
                table: "BoqLines");
        }
    }
}
