using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LifecycleWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReleaseNo",
                table: "RetentionReleases",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AdvanceNo",
                table: "AdvancePayments",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            // Backfill: pre-Phase-5 rows (created before doc numbering existed) get a stable legacy number.
            migrationBuilder.Sql("UPDATE RetentionReleases SET ReleaseNo = 'RTR-L' + RIGHT('0000' + CAST(Id AS varchar(10)), 4) WHERE ReleaseNo = '';");
            migrationBuilder.Sql("UPDATE AdvancePayments  SET AdvanceNo = 'ADV-L' + RIGHT('0000' + CAST(Id AS varchar(10)), 4) WHERE AdvanceNo = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReleaseNo",
                table: "RetentionReleases");

            migrationBuilder.DropColumn(
                name: "AdvanceNo",
                table: "AdvancePayments");
        }
    }
}
