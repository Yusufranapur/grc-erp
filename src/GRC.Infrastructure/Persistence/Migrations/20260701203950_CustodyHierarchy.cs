using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustodyHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CostEntries_Source_SourceId",
                table: "CostEntries");

            migrationBuilder.AddColumn<string>(
                name: "UserAgent",
                table: "AuditLogs",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CustodyAssignments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AssignmentNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ParentAssignmentId = table.Column<long>(type: "bigint", nullable: true),
                    RootAssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    Depth = table.Column<int>(type: "int", nullable: false),
                    AssigneeType = table.Column<int>(type: "int", nullable: false),
                    AssigneeUserId = table.Column<long>(type: "bigint", nullable: true),
                    ProjectId = table.Column<long>(type: "bigint", nullable: true),
                    Purpose = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    AmountAssigned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountSubAssigned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountSpent = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountReturned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AvailableBalance = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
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
                    table.PrimaryKey("PK_CustodyAssignments", x => x.Id);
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
                        name: "FK_CustodyAssignments_Users_AssigneeUserId",
                        column: x => x.AssigneeUserId,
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
                    AssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    CounterpartyId = table.Column<long>(type: "bigint", nullable: true),
                    EntryType = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    SignedEffect = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ExpenseId = table.Column<long>(type: "bigint", nullable: true),
                    ReturnId = table.Column<long>(type: "bigint", nullable: true),
                    ReversesEntryId = table.Column<long>(type: "bigint", nullable: true),
                    TxnDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyEntries_CustodyAssignments_AssignmentId",
                        column: x => x.AssignmentId,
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
                    AssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: false),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    TxnDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    BudgetExceeded = table.Column<bool>(type: "bit", nullable: false),
                    BudgetRemainingAtEntry = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ApprovalRequestId = table.Column<long>(type: "bigint", nullable: true),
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
                        name: "FK_CustodyExpenses_CustodyAssignments_AssignmentId",
                        column: x => x.AssignmentId,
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
                    AssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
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
                        name: "FK_CustodyReturns_CustodyAssignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "CustodyAssignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_CostEntries_CustodySource",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId" },
                unique: true,
                filter: "[Source] IN (3, 9)");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_AssigneeUserId_Status",
                table: "CustodyAssignments",
                columns: new[] { "AssigneeUserId", "Status" },
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_AssignmentNo",
                table: "CustodyAssignments",
                column: "AssignmentNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_CreatedById",
                table: "CustodyAssignments",
                column: "CreatedById",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_ParentAssignmentId",
                table: "CustodyAssignments",
                column: "ParentAssignmentId",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_ProjectId",
                table: "CustodyAssignments",
                column: "ProjectId",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAssignments_RootAssignmentId",
                table: "CustodyAssignments",
                column: "RootAssignmentId",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyEntries_AssignmentId_CreatedAtUtc",
                table: "CustodyEntries",
                columns: new[] { "AssignmentId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CustodyEntries_ExpenseId",
                table: "CustodyEntries",
                column: "ExpenseId",
                filter: "[ExpenseId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_AssignmentId",
                table: "CustodyExpenses",
                column: "AssignmentId",
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_CostCodeId",
                table: "CustodyExpenses",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_ExpenseNo",
                table: "CustodyExpenses",
                column: "ExpenseNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyExpenses_ProjectId",
                table: "CustodyExpenses",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_AssignmentId",
                table: "CustodyReturns",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_ReturnNo",
                table: "CustodyReturns",
                column: "ReturnNo",
                unique: true);

            // ── DB-level backstops (the atomic app-layer guards are the enforcement; these catch anything else) ──
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] ADD CONSTRAINT [CK_CustodyAssignments_Amounts] CHECK ([AmountAssigned] >= 0 AND [AmountSubAssigned] >= 0 AND [AmountSpent] >= 0 AND [AmountReturned] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] ADD CONSTRAINT [CK_CustodyAssignments_Balance] CHECK ([AvailableBalance] = [AmountAssigned] - [AmountSubAssigned] - [AmountSpent] - [AmountReturned] AND [AvailableBalance] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] ADD CONSTRAINT [CK_CustodyAssignments_NotSelf] CHECK ([ParentAssignmentId] IS NULL OR [ParentAssignmentId] <> [Id]);");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] ADD CONSTRAINT [CK_CustodyAssignments_Depth] CHECK ([Depth] BETWEEN 0 AND 10);");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] ADD CONSTRAINT [CK_CustodyAssignments_AssigneeShape] CHECK (([AssigneeType] = 1 AND [AssigneeUserId] IS NOT NULL AND [ProjectId] IS NULL) OR ([AssigneeType] = 2 AND [ProjectId] IS NOT NULL));");
            migrationBuilder.Sql("ALTER TABLE [CustodyEntries] ADD CONSTRAINT [CK_CustodyEntries_Amount] CHECK ([Amount] >= 0);"); // 0 allowed for note-only Adjustments (transfer/cancel markers)
            migrationBuilder.Sql("ALTER TABLE [CustodyExpenses] ADD CONSTRAINT [CK_CustodyExpenses_Amount] CHECK ([Amount] > 0);");
            migrationBuilder.Sql("ALTER TABLE [CustodyReturns] ADD CONSTRAINT [CK_CustodyReturns_Amount] CHECK ([Amount] > 0);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] DROP CONSTRAINT [CK_CustodyAssignments_Amounts];");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] DROP CONSTRAINT [CK_CustodyAssignments_Balance];");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] DROP CONSTRAINT [CK_CustodyAssignments_NotSelf];");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] DROP CONSTRAINT [CK_CustodyAssignments_Depth];");
            migrationBuilder.Sql("ALTER TABLE [CustodyAssignments] DROP CONSTRAINT [CK_CustodyAssignments_AssigneeShape];");
            migrationBuilder.Sql("ALTER TABLE [CustodyEntries] DROP CONSTRAINT [CK_CustodyEntries_Amount];");
            migrationBuilder.Sql("ALTER TABLE [CustodyExpenses] DROP CONSTRAINT [CK_CustodyExpenses_Amount];");
            migrationBuilder.Sql("ALTER TABLE [CustodyReturns] DROP CONSTRAINT [CK_CustodyReturns_Amount];");
            migrationBuilder.DropTable(
                name: "CustodyEntries");

            migrationBuilder.DropTable(
                name: "CustodyExpenses");

            migrationBuilder.DropTable(
                name: "CustodyReturns");

            migrationBuilder.DropTable(
                name: "CustodyAssignments");

            migrationBuilder.DropIndex(
                name: "UX_CostEntries_CustodySource",
                table: "CostEntries");

            migrationBuilder.DropColumn(
                name: "UserAgent",
                table: "AuditLogs");

            migrationBuilder.CreateIndex(
                name: "IX_CostEntries_Source_SourceId",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId" });
        }
    }
}
