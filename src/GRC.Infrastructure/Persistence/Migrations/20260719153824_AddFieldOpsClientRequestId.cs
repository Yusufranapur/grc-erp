using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFieldOpsClientRequestId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientRequestId",
                table: "Timesheets",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientRequestId",
                table: "FuelLogs",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientRequestId",
                table: "DailyLogs",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Timesheets_ClientRequestId",
                table: "Timesheets",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FuelLogs_ClientRequestId",
                table: "FuelLogs",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DailyLogs_ClientRequestId",
                table: "DailyLogs",
                column: "ClientRequestId",
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Timesheets_ClientRequestId",
                table: "Timesheets");

            migrationBuilder.DropIndex(
                name: "IX_FuelLogs_ClientRequestId",
                table: "FuelLogs");

            migrationBuilder.DropIndex(
                name: "IX_DailyLogs_ClientRequestId",
                table: "DailyLogs");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "Timesheets");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "FuelLogs");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "DailyLogs");
        }
    }
}
