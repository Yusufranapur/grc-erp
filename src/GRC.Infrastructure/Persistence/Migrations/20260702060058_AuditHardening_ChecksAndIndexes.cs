using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditHardening_ChecksAndIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VendorInvoices_ProjectId",
                table: "VendorInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_ProjectId",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_ProjectId",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_CostEntries_ProjectId",
                table: "CostEntries");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInvoices_ProjectId_Status",
                table: "VendorInvoices",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_ProjectId_Status",
                table: "PurchaseOrders",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_ProjectId_Status",
                table: "Invoices",
                columns: new[] { "ProjectId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CostEntries_ProjectId_CostCodeId_CostType",
                table: "CostEntries",
                columns: new[] { "ProjectId", "CostCodeId", "CostType" });

            // DB-level backstop alongside app validation (all columns verified to have zero existing
            // violations, so these apply cleanly). Extends the earlier CheckConstraints migration to the
            // vendor-AP and client-billing money columns and the advance recovery percentage.
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] ADD CONSTRAINT [CK_VendorInvoices_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] ADD CONSTRAINT [CK_VendorInvoices_Vat] CHECK ([Vat] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] ADD CONSTRAINT [CK_VendorInvoices_Total] CHECK ([Total] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] ADD CONSTRAINT [CK_VendorInvoiceLines_Quantity] CHECK ([Quantity] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] ADD CONSTRAINT [CK_VendorInvoiceLines_UnitPrice] CHECK ([UnitPrice] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] ADD CONSTRAINT [CK_VendorInvoiceLines_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_RetentionAmount] CHECK ([RetentionAmount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_PreviouslyBilled] CHECK ([PreviouslyBilled] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_ThisPeriodBilled] CHECK ([ThisPeriodBilled] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_SubTotal] CHECK ([SubTotal] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_Vat] CHECK ([Vat] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_AdvanceRecovered] CHECK ([AdvanceRecoveredThisPeriod] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_RetentionPct] CHECK ([RetentionPct] >= 0 AND [RetentionPct] <= 100);");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] ADD CONSTRAINT [CK_AdvancePayments_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] ADD CONSTRAINT [CK_AdvancePayments_RecoveredToDate] CHECK ([RecoveredToDate] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] ADD CONSTRAINT [CK_AdvancePayments_RecoveryPct] CHECK ([RecoveryPct] >= 0 AND [RecoveryPct] <= 100);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] DROP CONSTRAINT [CK_VendorInvoices_Amount];");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] DROP CONSTRAINT [CK_VendorInvoices_Vat];");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoices] DROP CONSTRAINT [CK_VendorInvoices_Total];");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] DROP CONSTRAINT [CK_VendorInvoiceLines_Quantity];");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] DROP CONSTRAINT [CK_VendorInvoiceLines_UnitPrice];");
            migrationBuilder.Sql("ALTER TABLE [VendorInvoiceLines] DROP CONSTRAINT [CK_VendorInvoiceLines_Amount];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_RetentionAmount];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_PreviouslyBilled];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_ThisPeriodBilled];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_SubTotal];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_Vat];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_AdvanceRecovered];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_RetentionPct];");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] DROP CONSTRAINT [CK_AdvancePayments_Amount];");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] DROP CONSTRAINT [CK_AdvancePayments_RecoveredToDate];");
            migrationBuilder.Sql("ALTER TABLE [AdvancePayments] DROP CONSTRAINT [CK_AdvancePayments_RecoveryPct];");

            migrationBuilder.DropIndex(
                name: "IX_VendorInvoices_ProjectId_Status",
                table: "VendorInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_ProjectId_Status",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_ProjectId_Status",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_CostEntries_ProjectId_CostCodeId_CostType",
                table: "CostEntries");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInvoices_ProjectId",
                table: "VendorInvoices",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_ProjectId",
                table: "PurchaseOrders",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_ProjectId",
                table: "Invoices",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_CostEntries_ProjectId",
                table: "CostEntries",
                column: "ProjectId");
        }
    }
}
