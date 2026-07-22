using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RfqIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AcknowledgedAtUtc",
                table: "RfqVendors",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeclinedReason",
                table: "RfqVendors",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvitationToken",
                table: "RfqVendors",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderCount",
                table: "RfqVendors",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_RfqVendors_InvitationToken",
                table: "RfqVendors",
                column: "InvitationToken",
                unique: true,
                filter: "[InvitationToken] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RfqVendors_InvitationToken",
                table: "RfqVendors");

            migrationBuilder.DropColumn(
                name: "AcknowledgedAtUtc",
                table: "RfqVendors");

            migrationBuilder.DropColumn(
                name: "DeclinedReason",
                table: "RfqVendors");

            migrationBuilder.DropColumn(
                name: "InvitationToken",
                table: "RfqVendors");

            migrationBuilder.DropColumn(
                name: "ReminderCount",
                table: "RfqVendors");
        }
    }
}
