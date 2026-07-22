using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TurnstileSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CaptchaFailThreshold",
                table: "CompanyProfiles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "TurnstileEnabled",
                table: "CompanyProfiles",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TurnstileSecretKey",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TurnstileSiteKey",
                table: "CompanyProfiles",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CaptchaFailThreshold",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "TurnstileEnabled",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "TurnstileSecretKey",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "TurnstileSiteKey",
                table: "CompanyProfiles");
        }
    }
}
