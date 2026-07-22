using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GRC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditLogImmutabilityTrigger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Make the audit trail append-only at the DATABASE layer: an INSTEAD OF trigger rejects any UPDATE
            // or DELETE on AuditLogs, so even direct SQL / a compromised app-pool login can't tamper with it.
            migrationBuilder.Sql(@"
CREATE TRIGGER TR_AuditLogs_Immutable ON [AuditLogs]
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    RAISERROR('AuditLogs is append-only: rows cannot be modified or deleted.', 16, 1);
END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_AuditLogs_Immutable;");
        }
    }
}
