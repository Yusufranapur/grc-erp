using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RfqSourcingV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<long>(
                name: "ProjectId",
                table: "Rfqs",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AddColumn<DateTime>(
                name: "AwardedAtUtc",
                table: "Rfqs",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BoqId",
                table: "Rfqs",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Rfqs_BoqId",
                table: "Rfqs",
                column: "BoqId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Rfqs_Source",
                table: "Rfqs",
                sql: "[ProjectId] IS NOT NULL OR [BoqId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Rfqs_Boqs_BoqId",
                table: "Rfqs",
                column: "BoqId",
                principalTable: "Boqs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Rfqs_Boqs_BoqId",
                table: "Rfqs");

            migrationBuilder.DropIndex(
                name: "IX_Rfqs_BoqId",
                table: "Rfqs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Rfqs_Source",
                table: "Rfqs");

            migrationBuilder.DropColumn(
                name: "AwardedAtUtc",
                table: "Rfqs");

            migrationBuilder.DropColumn(
                name: "BoqId",
                table: "Rfqs");

            migrationBuilder.AlterColumn<long>(
                name: "ProjectId",
                table: "Rfqs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);
        }
    }
}
