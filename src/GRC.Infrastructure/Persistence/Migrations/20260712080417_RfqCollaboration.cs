using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RfqCollaboration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RespondedAtUtc",
                table: "RfqVendors",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SentAtUtc",
                table: "RfqVendors",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RfqClarification",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RfqId = table.Column<long>(type: "bigint", nullable: false),
                    VendorId = table.Column<long>(type: "bigint", nullable: true),
                    Question = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Answer = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    AskedById = table.Column<long>(type: "bigint", nullable: true),
                    AskedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AnsweredById = table.Column<long>(type: "bigint", nullable: true),
                    AnsweredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RfqClarification", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RfqClarification_Rfqs_RfqId",
                        column: x => x.RfqId,
                        principalTable: "Rfqs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RfqClarification_Vendors_VendorId",
                        column: x => x.VendorId,
                        principalTable: "Vendors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RfqClarification_RfqId",
                table: "RfqClarification",
                column: "RfqId");

            migrationBuilder.CreateIndex(
                name: "IX_RfqClarification_VendorId",
                table: "RfqClarification",
                column: "VendorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RfqClarification");

            migrationBuilder.DropColumn(
                name: "RespondedAtUtc",
                table: "RfqVendors");

            migrationBuilder.DropColumn(
                name: "SentAtUtc",
                table: "RfqVendors");
        }
    }
}
