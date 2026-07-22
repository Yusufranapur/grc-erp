using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustodyExpenseDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CategoryId",
                table: "CustodyExpenses",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "VendorId",
                table: "CustodyExpenses",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BoqLineId",
                table: "CustodyExpenseLine",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_CategoryId",
                table: "CustodyExpenses",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_VendorId",
                table: "CustodyExpenses",
                column: "VendorId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenseLine_BoqLineId",
                table: "CustodyExpenseLine",
                column: "BoqLineId");

            migrationBuilder.AddForeignKey(
                name: "FK_CustodyExpenseLine_BoqLines_BoqLineId",
                table: "CustodyExpenseLine",
                column: "BoqLineId",
                principalTable: "BoqLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CustodyExpenses_ExpenseCategories_CategoryId",
                table: "CustodyExpenses",
                column: "CategoryId",
                principalTable: "ExpenseCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CustodyExpenses_Vendors_VendorId",
                table: "CustodyExpenses",
                column: "VendorId",
                principalTable: "Vendors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CustodyExpenseLine_BoqLines_BoqLineId",
                table: "CustodyExpenseLine");

            migrationBuilder.DropForeignKey(
                name: "FK_CustodyExpenses_ExpenseCategories_CategoryId",
                table: "CustodyExpenses");

            migrationBuilder.DropForeignKey(
                name: "FK_CustodyExpenses_Vendors_VendorId",
                table: "CustodyExpenses");

            migrationBuilder.DropIndex(
                name: "IX_CustodyExpenses_CategoryId",
                table: "CustodyExpenses");

            migrationBuilder.DropIndex(
                name: "IX_CustodyExpenses_VendorId",
                table: "CustodyExpenses");

            migrationBuilder.DropIndex(
                name: "IX_CustodyExpenseLine_BoqLineId",
                table: "CustodyExpenseLine");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "CustodyExpenses");

            migrationBuilder.DropColumn(
                name: "VendorId",
                table: "CustodyExpenses");

            migrationBuilder.DropColumn(
                name: "BoqLineId",
                table: "CustodyExpenseLine");
        }
    }
}
