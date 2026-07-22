using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RfqEvaluation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DeliveryDays",
                table: "VendorQuotations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPct",
                table: "VendorQuotations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "Freight",
                table: "VendorQuotations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "GrandTotal",
                table: "VendorQuotations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "VendorQuotations",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentTerms",
                table: "VendorQuotations",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TaxPct",
                table: "VendorQuotations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "TechnicalCompliance",
                table: "VendorQuotations",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WarrantyMonths",
                table: "VendorQuotations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "RfqLineId",
                table: "VendorQuotationLines",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RfqRecommendation",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RfqId = table.Column<long>(type: "bigint", nullable: false),
                    VendorQuotationId = table.Column<long>(type: "bigint", nullable: false),
                    Justification = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RecommendedById = table.Column<long>(type: "bigint", nullable: true),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: true),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    PurchaseOrderId = table.Column<long>(type: "bigint", nullable: true),
                    IsSuperseded = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RfqRecommendation", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RfqRecommendation_CostCodes_CostCodeId",
                        column: x => x.CostCodeId,
                        principalTable: "CostCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RfqRecommendation_Rfqs_RfqId",
                        column: x => x.RfqId,
                        principalTable: "Rfqs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RfqRecommendation_VendorQuotations_VendorQuotationId",
                        column: x => x.VendorQuotationId,
                        principalTable: "VendorQuotations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorQuotationLines_RfqLineId",
                table: "VendorQuotationLines",
                column: "RfqLineId");

            migrationBuilder.CreateIndex(
                name: "IX_RfqRecommendation_CostCodeId",
                table: "RfqRecommendation",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_RfqRecommendation_RfqId",
                table: "RfqRecommendation",
                column: "RfqId");

            migrationBuilder.CreateIndex(
                name: "IX_RfqRecommendation_VendorQuotationId",
                table: "RfqRecommendation",
                column: "VendorQuotationId");

            migrationBuilder.AddForeignKey(
                name: "FK_VendorQuotationLines_RfqLine_RfqLineId",
                table: "VendorQuotationLines",
                column: "RfqLineId",
                principalTable: "RfqLine",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_VendorQuotationLines_RfqLine_RfqLineId",
                table: "VendorQuotationLines");

            migrationBuilder.DropTable(
                name: "RfqRecommendation");

            migrationBuilder.DropIndex(
                name: "IX_VendorQuotationLines_RfqLineId",
                table: "VendorQuotationLines");

            migrationBuilder.DropColumn(
                name: "DeliveryDays",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "DiscountPct",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "Freight",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "GrandTotal",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "PaymentTerms",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "TaxPct",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "TechnicalCompliance",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "WarrantyMonths",
                table: "VendorQuotations");

            migrationBuilder.DropColumn(
                name: "RfqLineId",
                table: "VendorQuotationLines");
        }
    }
}
