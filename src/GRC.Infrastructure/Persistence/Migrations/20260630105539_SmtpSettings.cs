using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SmtpSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SmtpEnabled",
                table: "CompanyProfiles",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SmtpFromEmail",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpFromName",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpHost",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpPassword",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SmtpPort",
                table: "CompanyProfiles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "SmtpUseSsl",
                table: "CompanyProfiles",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SmtpUsername",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SmtpEnabled",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpFromEmail",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpFromName",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpHost",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpPassword",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpPort",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpUseSsl",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "SmtpUsername",
                table: "CompanyProfiles");
        }
    }
}
