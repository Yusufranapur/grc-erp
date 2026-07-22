using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustodyExpenseLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries");

            migrationBuilder.CreateTable(
                name: "CustodyExpenseLine",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustodyExpenseId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: false),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyExpenseLine", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyExpenseLine_CostCodes_CostCodeId",
                        column: x => x.CostCodeId,
                        principalTable: "CostCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyExpenseLine_CustodyExpenses_CustodyExpenseId",
                        column: x => x.CustodyExpenseId,
                        principalTable: "CustodyExpenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyExpenseLine_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId", "SourceLineId" },
                unique: true,
                filter: "[Source] = 9 AND [IsReversal] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenseLine_CostCodeId",
                table: "CustodyExpenseLine",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenseLine_CustodyExpenseId",
                table: "CustodyExpenseLine",
                column: "CustodyExpenseId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenseLine_ProjectId",
                table: "CustodyExpenseLine",
                column: "ProjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustodyExpenseLine");

            migrationBuilder.DropIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries");

            migrationBuilder.CreateIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId" },
                unique: true,
                filter: "[Source] = 9 AND [IsReversal] = 0");
        }
    }
}
