using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SurveyMap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BoundaryJson",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SiteAddress",
                table: "SiteSurveys",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SiteLat",
                table: "SiteSurveys",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "SiteLng",
                table: "SiteSurveys",
                type: "float",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BoundaryJson",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "SiteAddress",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "SiteLat",
                table: "SiteSurveys");

            migrationBuilder.DropColumn(
                name: "SiteLng",
                table: "SiteSurveys");
        }
    }
}
