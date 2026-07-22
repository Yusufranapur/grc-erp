using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApprovalStep3Level : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Step3RoleId",
                table: "ApprovalMatrixRules",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApprovalMatrixRules_Step3RoleId",
                table: "ApprovalMatrixRules",
                column: "Step3RoleId");

            migrationBuilder.AddForeignKey(
                name: "FK_ApprovalMatrixRules_Roles_Step3RoleId",
                table: "ApprovalMatrixRules",
                column: "Step3RoleId",
                principalTable: "Roles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ApprovalMatrixRules_Roles_Step3RoleId",
                table: "ApprovalMatrixRules");

            migrationBuilder.DropIndex(
                name: "IX_ApprovalMatrixRules_Step3RoleId",
                table: "ApprovalMatrixRules");

            migrationBuilder.DropColumn(
                name: "Step3RoleId",
                table: "ApprovalMatrixRules");
        }
    }
}
