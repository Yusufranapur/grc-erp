using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustodyModuleV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustodyAssignments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AssignmentNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AssignerId = table.Column<long>(type: "bigint", nullable: false),
                    AssigneeId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    CostCenterId = table.Column<long>(type: "bigint", nullable: false),
                    ParentAssignmentId = table.Column<long>(type: "bigint", nullable: true),
                    Depth = table.Column<int>(type: "int", nullable: false),
                    Purpose = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    AssignedAmount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    SubAssignedAmount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    SpentAmount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ReturnedAmount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AvailableAmount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false, computedColumnSql: "[AssignedAmount] - [SubAssignedAmount] - [SpentAmount] - [ReturnedAmount]", stored: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    SettledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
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
                    table.PrimaryKey("PK_CustodyAssignments", x => x.Id);
                    table.CheckConstraint("CK_CustodyAssignment_NonNegative", "[AssignedAmount] >= 0 AND [SubAssignedAmount] >= 0 AND [SpentAmount] >= 0 AND [ReturnedAmount] >= 0");
                    table.CheckConstraint("CK_CustodyAssignment_NoOverdraw", "[AssignedAmount] - [SubAssignedAmount] - [SpentAmount] - [ReturnedAmount] >= 0");
                    table.ForeignKey(
                        name: "FK_CustodyAssignments_CostCenters_CostCenterId",
                        column: x => x.CostCenterId,
                        principalTable: "CostCenters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyAssignments_CustodyAssignments_ParentAssignmentId",
                        column: x => x.ParentAssignmentId,
                        principalTable: "CustodyAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyAssignments_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyAssignments_Users_AssigneeId",
                        column: x => x.AssigneeId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyAssignments_Users_AssignerId",
                        column: x => x.AssignerId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustodyEntries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustodyAssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    RefId = table.Column<long>(type: "bigint", nullable: true),
                    ActorId = table.Column<long>(type: "bigint", nullable: true),
                    WhenUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReversesEntryId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyEntries_CustodyAssignments_CustodyAssignmentId",
                        column: x => x.CustodyAssignmentId,
                        principalTable: "CustodyAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustodyExpenses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExpenseNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CustodyAssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: false),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ExpenseDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_CustodyExpenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyExpenses_CostCodes_CostCodeId",
                        column: x => x.CostCodeId,
                        principalTable: "CostCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyExpenses_CustodyAssignments_CustodyAssignmentId",
                        column: x => x.CustodyAssignmentId,
                        principalTable: "CustodyAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyExpenses_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustodyReturns",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReturnNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CustodyAssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ReturnDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_CustodyReturns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyReturns_CustodyAssignments_CustodyAssignmentId",
                        column: x => x.CustodyAssignmentId,
                        principalTable: "CustodyAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId" },
                unique: true,
                filter: "[Source] = 9 AND [IsReversal] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_AssigneeId",
                table: "CustodyAssignments",
                column: "AssigneeId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_AssignerId",
                table: "CustodyAssignments",
                column: "AssignerId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_AssignmentNo",
                table: "CustodyAssignments",
                column: "AssignmentNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_CostCenterId",
                table: "CustodyAssignments",
                column: "CostCenterId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_ParentAssignmentId",
                table: "CustodyAssignments",
                column: "ParentAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_ProjectId_Status",
                table: "CustodyAssignments",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CustodyEntries_CustodyAssignmentId",
                table: "CustodyEntries",
                column: "CustodyAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_CostCodeId",
                table: "CustodyExpenses",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_CustodyAssignmentId",
                table: "CustodyExpenses",
                column: "CustodyAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_ExpenseNo",
                table: "CustodyExpenses",
                column: "ExpenseNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_ProjectId_Status",
                table: "CustodyExpenses",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_CustodyAssignmentId",
                table: "CustodyReturns",
                column: "CustodyAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_ReturnNo",
                table: "CustodyReturns",
                column: "ReturnNo",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustodyEntries");

            migrationBuilder.DropTable(
                name: "CustodyExpenses");

            migrationBuilder.DropTable(
                name: "CustodyReturns");

            migrationBuilder.DropTable(
                name: "CustodyAssignments");

            migrationBuilder.DropIndex(
                name: "UX_CostEntries_CustodyExpense_Once",
                table: "CostEntries");
        }
    }
}
