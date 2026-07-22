using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SiteSurveyPro : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientRepName",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientSignature",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAtUtc",
                table: "SiteSurveys",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "GpsLat",
                table: "SiteSurveys",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "GpsLng",
                table: "SiteSurveys",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Participants",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SiteAccessNotes",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "SiteSurveys",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SurveyorSignature",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Weather",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SurveyChecklistItem",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SiteSurveyId = table.Column<long>(type: "bigint", nullable: false),
                    Section = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Item = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Answer = table.Column<int>(type: "int", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyChecklistItem", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SurveyChecklistItem_SiteSurveys_SiteSurveyId",
                        column: x => x.SiteSurveyId,
                        principalTable: "SiteSurveys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SurveyMeasurement",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SiteSurveyId = table.Column<long>(type: "bigint", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Length = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Width = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Height = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Remarks = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurveyMeasurement", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SurveyMeasurement_SiteSurveys_SiteSurveyId",
                        column: x => x.SiteSurveyId,
                        principalTable: "SiteSurveys",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SurveyChecklistItem_SiteSurveyId",
                table: "SurveyChecklistItem",
                column: "SiteSurveyId");

            migrationBuilder.CreateIndex(
                name: "IX_SurveyMeasurement_SiteSurveyId",
                table: "SurveyMeasurement",
                column: "SiteSurveyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SurveyChecklistItem");

            migrationBuilder.DropTable(
                name: "SurveyMeasurement");

            migrationBuilder.DropColumn(
                name: "ClientRepName",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "ClientSignature",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "CompletedAtUtc",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "GpsLat",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "GpsLng",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "Participants",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "SiteAccessNotes",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "SurveyorSignature",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "Weather",
                table: "SiteSurveys");
        }
    }
}
