using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropCustodyModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustodyEntries");

            migrationBuilder.DropTable(
                name: "CustodyExpenses");

            migrationBuilder.DropTable(
                name: "CustodyReplenishments");

            migrationBuilder.DropTable(
                name: "CustodyReturns");

            migrationBuilder.DropTable(
                name: "CustodyTransactions");

            migrationBuilder.DropTable(
                name: "CustodyAssignments");

            migrationBuilder.DropTable(
                name: "CustodyAccounts");

            migrationBuilder.DropIndex(
                name: "UX_CostEntries_CustodySource",
                table: "CostEntries");

            migrationBuilder.CreateIndex(
                name: "IX_CostEntries_Source_SourceId",
                table: "CostEntries",
                columns: new[] { "Source", "SourceId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CostEntries_Source_SourceId",
                table: "CostEntries");

            migrationBuilder.CreateTable(
                name: "CustodyAccounts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    HolderId = table.Column<long>(type: "bigint", nullable: true),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    AmountIssued = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountUtilized = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AvailableBalance = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    CustodyNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    HolderUserId = table.Column<long>(type: "bigint", nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyAccounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyAccounts_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyAccounts_Users_HolderId",
                        column: x => x.HolderId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustodyAssignments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AssigneeUserId = table.Column<long>(type: "bigint", nullable: true),
                    ParentAssignmentId = table.Column<long>(type: "bigint", nullable: true),
                    ProjectId = table.Column<long>(type: "bigint", nullable: true),
                    AmountAssigned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountReturned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountSpent = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AmountSubAssigned = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    AssigneeType = table.Column<int>(type: "int", nullable: false),
                    AssignmentNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AvailableBalance = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Depth = table.Column<int>(type: "int", nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    Purpose = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RootAssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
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
                name: "CustodyReplenishments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustodyAccountId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RequestedDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyReplenishments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyReplenishments_CustodyAccounts_CustodyAccountId",
                        column: x => x.CustodyAccountId,
                        principalTable: "CustodyAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CustodyTransactions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: false),
                    CustodyAccountId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ApprovalRequestId = table.Column<long>(type: "bigint", nullable: true),
                    BudgetExceeded = table.Column<bool>(type: "bit", nullable: false),
                    BudgetRemainingAtEntry = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TxnDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustodyTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustodyTransactions_CostCodes_CostCodeId",
                        column: x => x.CostCodeId,
                        principalTable: "CostCodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyTransactions_CustodyAccounts_CustodyAccountId",
                        column: x => x.CustodyAccountId,
                        principalTable: "CustodyAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustodyTransactions_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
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
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CounterpartyId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    EntryType = table.Column<int>(type: "int", nullable: false),
                    ExpenseId = table.Column<long>(type: "bigint", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReturnId = table.Column<long>(type: "bigint", nullable: true),
                    ReversesEntryId = table.Column<long>(type: "bigint", nullable: true),
                    SignedEffect = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    TxnDate = table.Column<DateTime>(type: "datetime2", nullable: false)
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
                    AssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    CostCodeId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ApprovalRequestId = table.Column<long>(type: "bigint", nullable: true),
                    BudgetExceeded = table.Column<bool>(type: "bit", nullable: false),
                    BudgetRemainingAtEntry = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CostType = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ExpenseNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TxnDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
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
                    AssignmentId = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<long>(type: "bigint", nullable: true),
                    DeleteReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReturnNo = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<long>(type: "bigint", nullable: true)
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
                name: "IX_CustodyAccounts_CustodyNo",
                table: "CustodyAccounts",
                column: "CustodyNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAccounts_HolderId",
                table: "CustodyAccounts",
                column: "HolderId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyAccounts_ProjectId",
                table: "CustodyAccounts",
                column: "ProjectId");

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
                name: "IX_CustodyReplenishments_CustodyAccountId",
                table: "CustodyReplenishments",
                column: "CustodyAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_AssignmentId",
                table: "CustodyReturns",
                column: "AssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyReturns_ReturnNo",
                table: "CustodyReturns",
                column: "ReturnNo",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustodyTransactions_CostCodeId",
                table: "CustodyTransactions",
                column: "CostCodeId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyTransactions_CustodyAccountId",
                table: "CustodyTransactions",
                column: "CustodyAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CustodyTransactions_ProjectId",
                table: "CustodyTransactions",
                column: "ProjectId");
        }
    }
}
