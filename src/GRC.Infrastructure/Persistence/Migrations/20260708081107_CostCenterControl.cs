using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CostCenterControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CostCenterId",
                table: "CostCodes",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CostCenters",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ParentCostCenterId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    IsAutoCreated = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CostCenters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CostCenters_CostCenters_ParentCostCenterId",
                        column: x => x.ParentCostCenterId,
                        principalTable: "CostCenters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CostCenters_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CostCodes_CostCenterId",
                table: "CostCodes",
                column: "CostCenterId");

            migrationBuilder.CreateIndex(
                name: "IX_CostCenters_ParentCostCenterId",
                table: "CostCenters",
                column: "ParentCostCenterId");

            migrationBuilder.CreateIndex(
                name: "IX_CostCenters_ProjectId_Code",
                table: "CostCenters",
                columns: new[] { "ProjectId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_CostCodes_CostCenters_CostCenterId",
                table: "CostCodes",
                column: "CostCenterId",
                principalTable: "CostCenters",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // ── Backfill: every existing project gets its "General" cost center (CC-01) and its project
            //    cost codes are attached to it, so the BudgetGuard covers pre-Phase-1 projects immediately. ──
            migrationBuilder.Sql(@"
INSERT INTO CostCenters (ProjectId, Code, Name, ParentCostCenterId, Status, IsAutoCreated, CreatedAtUtc, IsDeleted)
SELECT p.Id, 'CC-01', 'General', NULL, 1, 1, SYSUTCDATETIME(), 0
FROM Projects p
WHERE p.IsDeleted = 0
  AND NOT EXISTS (SELECT 1 FROM CostCenters c WHERE c.ProjectId = p.Id AND c.IsDeleted = 0);

UPDATE cc SET cc.CostCenterId = ctr.Id
FROM CostCodes cc
JOIN CostCenters ctr ON ctr.ProjectId = cc.ProjectId AND ctr.IsAutoCreated = 1 AND ctr.IsDeleted = 0
WHERE cc.ProjectId IS NOT NULL AND cc.CostCenterId IS NULL;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CostCodes_CostCenters_CostCenterId",
                table: "CostCodes");

            migrationBuilder.DropTable(
                name: "CostCenters");

            migrationBuilder.DropIndex(
                name: "IX_CostCodes_CostCenterId",
                table: "CostCodes");

            migrationBuilder.DropColumn(
                name: "CostCenterId",
                table: "CostCodes");
        }
    }
}
