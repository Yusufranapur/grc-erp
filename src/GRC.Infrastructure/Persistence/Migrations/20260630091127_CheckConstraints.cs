using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CheckConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DB-level backstop alongside app validation. Only columns verified to have zero existing
            // violations are constrained, so this applies cleanly. (CostEntries.Amount is intentionally
            // NOT constrained — the cost ledger may carry signed reversal/credit entries.)

            // Non-negative amounts / quantities / prices.
            migrationBuilder.Sql("ALTER TABLE [PoLines] ADD CONSTRAINT [CK_PoLines_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [PoLines] ADD CONSTRAINT [CK_PoLines_Quantity] CHECK ([Quantity] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [PoLines] ADD CONSTRAINT [CK_PoLines_UnitPrice] CHECK ([UnitPrice] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Expenses] ADD CONSTRAINT [CK_Expenses_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_GrandTotal] CHECK ([GrandTotal] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [BudgetLines] ADD CONSTRAINT [CK_BudgetLines_BudgetedAmount] CHECK ([BudgetedAmount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [CustodyAccounts] ADD CONSTRAINT [CK_CustodyAccounts_AmountIssued] CHECK ([AmountIssued] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [VendorPayments] ADD CONSTRAINT [CK_VendorPayments_Amount] CHECK ([Amount] >= 0);");
            migrationBuilder.Sql("ALTER TABLE [BoqLines] ADD CONSTRAINT [CK_BoqLines_Quantity] CHECK ([Quantity] >= 0);");

            // Percentages within 0..100.
            migrationBuilder.Sql("ALTER TABLE [InvoiceLines] ADD CONSTRAINT [CK_InvoiceLines_PercentComplete] CHECK ([PercentComplete] >= 0 AND [PercentComplete] <= 100);");
            migrationBuilder.Sql("ALTER TABLE [InvoiceLines] ADD CONSTRAINT [CK_InvoiceLines_PreviousPct] CHECK ([PreviousPct] >= 0 AND [PreviousPct] <= 100);");
            migrationBuilder.Sql("ALTER TABLE [Quotations] ADD CONSTRAINT [CK_Quotations_VatPct] CHECK ([VatPct] >= 0 AND [VatPct] <= 100);");
            migrationBuilder.Sql("ALTER TABLE [Projects] ADD CONSTRAINT [CK_Projects_RetentionPct] CHECK ([RetentionPct] >= 0 AND [RetentionPct] <= 100);");
            migrationBuilder.Sql("ALTER TABLE [Projects] ADD CONSTRAINT [CK_Projects_PhysicalProgressPct] CHECK ([PhysicalProgressPct] >= 0 AND [PhysicalProgressPct] <= 100);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE [PoLines] DROP CONSTRAINT [CK_PoLines_Amount];");
            migrationBuilder.Sql("ALTER TABLE [PoLines] DROP CONSTRAINT [CK_PoLines_Quantity];");
            migrationBuilder.Sql("ALTER TABLE [PoLines] DROP CONSTRAINT [CK_PoLines_UnitPrice];");
            migrationBuilder.Sql("ALTER TABLE [Expenses] DROP CONSTRAINT [CK_Expenses_Amount];");
            migrationBuilder.Sql("ALTER TABLE [Invoices] DROP CONSTRAINT [CK_Invoices_GrandTotal];");
            migrationBuilder.Sql("ALTER TABLE [BudgetLines] DROP CONSTRAINT [CK_BudgetLines_BudgetedAmount];");
            migrationBuilder.Sql("ALTER TABLE [CustodyAccounts] DROP CONSTRAINT [CK_CustodyAccounts_AmountIssued];");
            migrationBuilder.Sql("ALTER TABLE [VendorPayments] DROP CONSTRAINT [CK_VendorPayments_Amount];");
            migrationBuilder.Sql("ALTER TABLE [BoqLines] DROP CONSTRAINT [CK_BoqLines_Quantity];");
            migrationBuilder.Sql("ALTER TABLE [InvoiceLines] DROP CONSTRAINT [CK_InvoiceLines_PercentComplete];");
            migrationBuilder.Sql("ALTER TABLE [InvoiceLines] DROP CONSTRAINT [CK_InvoiceLines_PreviousPct];");
            migrationBuilder.Sql("ALTER TABLE [Quotations] DROP CONSTRAINT [CK_Quotations_VatPct];");
            migrationBuilder.Sql("ALTER TABLE [Projects] DROP CONSTRAINT [CK_Projects_RetentionPct];");
            migrationBuilder.Sql("ALTER TABLE [Projects] DROP CONSTRAINT [CK_Projects_PhysicalProgressPct];");
        }
    }
}
