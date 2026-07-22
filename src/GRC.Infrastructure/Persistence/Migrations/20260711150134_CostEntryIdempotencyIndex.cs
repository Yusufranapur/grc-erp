using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CostEntryIdempotencyIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "UX_CostEntries_Idempotent",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId", "SourceLineId" },
                unique: true,
                filter: "[IsReversal] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CostEntries_Idempotent",
                table: "CostEntries");
        }
    }
}
