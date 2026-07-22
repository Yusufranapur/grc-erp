using System.Linq.Expressions;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace GRC.Infrastructure.Persistence;

public class AppDbContext : DbContext, IAppDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // ── Security & org ──
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Designation> Designations => Set<Designation>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<PasswordHistory> PasswordHistories => Set<PasswordHistory>();
    public DbSet<LoginOtpChallenge> LoginOtpChallenges => Set<LoginOtpChallenge>();
    public DbSet<TrustedDevice> TrustedDevices => Set<TrustedDevice>();

    // ── Platform ──
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ActivityLog> ActivityLogs => Set<ActivityLog>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();   // external tokenized document links (Deep Linking engine)
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();   // Web Push (FCM) browser registrations
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();   // Mobile P2: per-user push mute / quiet hours
    public DbSet<UserListPreset> UserListPresets => Set<UserListPreset>();
    public DbSet<MobileDevice> MobileDevices => Set<MobileDevice>();          // Mobile App M1: install registry (session/push anchor)
    public DbSet<MobileAppVersion> MobileAppVersions => Set<MobileAppVersion>();   // Mobile App M1: per-platform version gate
    public DbSet<ReportSchedule> ReportSchedules => Set<ReportSchedule>();   // BI R4: scheduled report emails
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<ConfigSnapshot> ConfigSnapshots => Set<ConfigSnapshot>();   // System Config: encrypted config backups
    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();

    // ── Approvals ──
    public DbSet<ApprovalMatrixRule> ApprovalMatrixRules => Set<ApprovalMatrixRule>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();
    public DbSet<ApprovalDecision> ApprovalDecisions => Set<ApprovalDecision>();
    public DbSet<Delegation> Delegations => Set<Delegation>();
    public DbSet<DocumentApproval> DocumentApprovals => Set<DocumentApproval>();

    // ── Sales ──
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<ClientContact> ClientContacts => Set<ClientContact>();
    public DbSet<ClientNote> ClientNotes => Set<ClientNote>();
    public DbSet<Inquiry> Inquiries => Set<Inquiry>();
    public DbSet<SiteSurvey> SiteSurveys => Set<SiteSurvey>();
    public DbSet<Boq> Boqs => Set<Boq>();
    public DbSet<BoqLine> BoqLines => Set<BoqLine>();
    public DbSet<BoqRevision> BoqRevisions => Set<BoqRevision>();
    public DbSet<Estimation> Estimations => Set<Estimation>();
    public DbSet<EstimationLine> EstimationLines => Set<EstimationLine>();
    public DbSet<Quotation> Quotations => Set<Quotation>();
    public DbSet<QuotationLine> QuotationLines => Set<QuotationLine>();
    public DbSet<QuotationRevision> QuotationRevisions => Set<QuotationRevision>();
    public DbSet<DeliveryTerm> DeliveryTerms => Set<DeliveryTerm>();
    public DbSet<DeliveryPeriod> DeliveryPeriods => Set<DeliveryPeriod>();

    // ── Master Item & Description Library ──
    public DbSet<Item> Items => Set<Item>();

    // ── Projects / spine ──
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<CostCode> CostCodes => Set<CostCode>();
    public DbSet<CostCenter> CostCenters => Set<CostCenter>();
    public DbSet<Milestone> Milestones => Set<Milestone>();
    public DbSet<ProjectTask> ProjectTasks => Set<ProjectTask>();
    public DbSet<TaskDependency> TaskDependencies => Set<TaskDependency>();
    public DbSet<Baseline> Baselines => Set<Baseline>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<BudgetLine> BudgetLines => Set<BudgetLine>();
    public DbSet<ChangeOrder> ChangeOrders => Set<ChangeOrder>();
    public DbSet<ChangeOrderLine> ChangeOrderLines => Set<ChangeOrderLine>();
    public DbSet<CostEntry> CostEntries => Set<CostEntry>();
    public DbSet<ProgressUpdate> ProgressUpdates => Set<ProgressUpdate>();
    public DbSet<ProgressLine> ProgressLines => Set<ProgressLine>();

    // ── Procurement ──
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<VendorContact> VendorContacts => Set<VendorContact>();
    public DbSet<VendorEvaluation> VendorEvaluations => Set<VendorEvaluation>();
    public DbSet<MaterialRequest> MaterialRequests => Set<MaterialRequest>();
    public DbSet<MaterialRequestLine> MaterialRequestLines => Set<MaterialRequestLine>();
    public DbSet<Rfq> Rfqs => Set<Rfq>();
    public DbSet<RfqVendor> RfqVendors => Set<RfqVendor>();
    public DbSet<VendorQuotation> VendorQuotations => Set<VendorQuotation>();
    public DbSet<VendorQuotationLine> VendorQuotationLines => Set<VendorQuotationLine>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PoLine> PoLines => Set<PoLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GrnLine> GrnLines => Set<GrnLine>();
    public DbSet<VendorInvoice> VendorInvoices => Set<VendorInvoice>();
    public DbSet<VendorInvoiceLine> VendorInvoiceLines => Set<VendorInvoiceLine>();
    public DbSet<VendorPayment> VendorPayments => Set<VendorPayment>();

    // ── Inventory ──
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Material> Materials => Set<Material>();
    public DbSet<StockTxn> StockTxns => Set<StockTxn>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<MaterialConsumption> MaterialConsumptions => Set<MaterialConsumption>();

    // ── Custody (hierarchical, Cost-Center-anchored — Phase 2) ──
    public DbSet<CustodyAssignment> CustodyAssignments => Set<CustodyAssignment>();
    public DbSet<CustodyEntry> CustodyEntries => Set<CustodyEntry>();
    public DbSet<CustodyExpense> CustodyExpenses => Set<CustodyExpense>();
    public DbSet<CustodyReturn> CustodyReturns => Set<CustodyReturn>();

    // ── Finance ──
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentLink> PaymentLinks => Set<PaymentLink>();   // online payment links (UPayments)
    public DbSet<RetentionRelease> RetentionReleases => Set<RetentionRelease>();
    public DbSet<AdvancePayment> AdvancePayments => Set<AdvancePayment>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ContractMilestone> ContractMilestones => Set<ContractMilestone>();

    // ── Equipment ──
    public DbSet<EquipmentCategory> EquipmentCategories => Set<EquipmentCategory>();
    public DbSet<Equipment> Equipments => Set<Equipment>();
    public DbSet<EquipmentAllocation> EquipmentAllocations => Set<EquipmentAllocation>();
    public DbSet<EquipmentUtilization> EquipmentUtilizations => Set<EquipmentUtilization>();
    public DbSet<FuelLog> FuelLogs => Set<FuelLog>();
    public DbSet<MaintenanceOrder> MaintenanceOrders => Set<MaintenanceOrder>();
    public DbSet<EquipmentCost> EquipmentCosts => Set<EquipmentCost>();
    public DbSet<EquipmentRequest> EquipmentRequests => Set<EquipmentRequest>();

    // ── Field / resources ──
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DailyLog> DailyLogs => Set<DailyLog>();
    public DbSet<DailyLogLabour> DailyLogLabours => Set<DailyLogLabour>();
    public DbSet<DailyLogEquipment> DailyLogEquipments => Set<DailyLogEquipment>();
    public DbSet<Rfi> Rfis => Set<Rfi>();
    public DbSet<Submittal> Submittals => Set<Submittal>();
    public DbSet<PunchItem> PunchItems => Set<PunchItem>();
    public DbSet<Risk> Risks => Set<Risk>();
    public DbSet<RiskAction> RiskActions => Set<RiskAction>();
    public DbSet<Resource> Resources => Set<Resource>();
    public DbSet<Timesheet> Timesheets => Set<Timesheet>();

    protected override void ConfigureConventions(ModelConfigurationBuilder cfg)
    {
        // KD uses 3 decimal places — default (18,2) would silently truncate every amount.
        cfg.Properties<decimal>().HavePrecision(18, 3);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        ConfigureRelationships(b);
        ConfigureIndexes(b);
        ConfigurePerTypeConventions(b);
        RestrictAllCascades(b); // must run last — after every FK (convention + explicit) exists
    }

    // ── Explicit relationships: multi-FK-to-same-principal, self-refs, the 1:1 ──
    private static void ConfigureRelationships(ModelBuilder b)
    {
        // User self-references (org / approval hierarchy)
        b.Entity<User>().HasOne(u => u.ReportingManager).WithMany().HasForeignKey(u => u.ReportingManagerId);
        b.Entity<User>().HasOne(u => u.ApprovalManager).WithMany().HasForeignKey(u => u.ApprovalManagerId);

        // WBS self-reference (Project → Phase → Task → Sub-task)
        b.Entity<ProjectTask>().HasOne(t => t.ParentTask).WithMany(t => t.Children).HasForeignKey(t => t.ParentTaskId).OnDelete(DeleteBehavior.Restrict);

        // Two User FKs on one entity
        b.Entity<Inquiry>().HasOne(i => i.AssignedPm).WithMany().HasForeignKey(i => i.AssignedPmId);
        b.Entity<Inquiry>().HasOne(i => i.AssignedSiteEngineer).WithMany().HasForeignKey(i => i.AssignedSiteEngineerId);
        b.Entity<Rfi>().HasOne(r => r.AssignedTo).WithMany().HasForeignKey(r => r.AssignedToId);
        b.Entity<Rfi>().HasOne(r => r.AnsweredBy).WithMany().HasForeignKey(r => r.AnsweredById);
        b.Entity<Delegation>().HasOne(d => d.FromUser).WithMany().HasForeignKey(d => d.FromUserId);
        b.Entity<Delegation>().HasOne(d => d.ToUser).WithMany().HasForeignKey(d => d.ToUserId);

        // Two Warehouse FKs on one entity
        b.Entity<StockTransfer>().HasOne(s => s.FromWarehouse).WithMany().HasForeignKey(s => s.FromWarehouseId);
        b.Entity<StockTransfer>().HasOne(s => s.ToWarehouse).WithMany().HasForeignKey(s => s.ToWarehouseId);

        // Two ProjectTask FKs on one entity
        b.Entity<TaskDependency>().HasOne(t => t.PredecessorTask).WithMany().HasForeignKey(t => t.PredecessorTaskId);
        b.Entity<TaskDependency>().HasOne(t => t.SuccessorTask).WithMany().HasForeignKey(t => t.SuccessorTaskId);

        // Self references
        b.Entity<Department>().HasOne(d => d.ParentDepartment).WithMany().HasForeignKey(d => d.ParentDepartmentId);
        b.Entity<CostCode>().HasOne(c => c.ParentCostCode).WithMany().HasForeignKey(c => c.ParentCostCodeId);
        b.Entity<CostEntry>().HasOne(c => c.ReversesCostEntry).WithMany().HasForeignKey(c => c.ReversesCostEntryId);
        b.Entity<CostCenter>().HasOne(c => c.ParentCostCenter).WithMany().HasForeignKey(c => c.ParentCostCenterId);
        b.Entity<CostCode>().HasOne(c => c.CostCenter).WithMany(cc => cc.CostCodes).HasForeignKey(c => c.CostCenterId);

        // ── Custody: two User FKs, self-ref chain, and the DB-level no-overdraw guarantee ──
        b.Entity<CustodyAssignment>().HasOne(c => c.Assigner).WithMany().HasForeignKey(c => c.AssignerId);
        b.Entity<CustodyAssignment>().HasOne(c => c.Assignee).WithMany().HasForeignKey(c => c.AssigneeId);
        b.Entity<CustodyAssignment>().HasOne(c => c.ParentAssignment).WithMany().HasForeignKey(c => c.ParentAssignmentId);
        // Multi-project scope rows (2026-07-08): cascade with the assignment; a project in someone's
        // custody scope can't be hard-deleted from under it.
        b.Entity<CustodyAssignmentProject>().HasOne(p => p.CustodyAssignment).WithMany(a => a.ScopeProjects)
            .HasForeignKey(p => p.CustodyAssignmentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CustodyAssignmentProject>().HasOne(p => p.Project).WithMany()
            .HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<CustodyAssignmentProject>().HasIndex(p => new { p.CustodyAssignmentId, p.ProjectId }).IsUnique();
        // Available is a PERSISTED computed column + CHECK ≥ 0: even if application logic slips, the database
        // itself refuses any movement that would overdraw a custody (the core invariant of the redesign spec).
        b.Entity<CustodyAssignment>().Property(c => c.AvailableAmount)
            .HasComputedColumnSql("[AssignedAmount] - [SubAssignedAmount] - [SpentAmount] - [ReturnedAmount]", stored: true);
        b.Entity<CustodyAssignment>().ToTable(t => t.HasCheckConstraint("CK_CustodyAssignment_NoOverdraw",
            "[AssignedAmount] - [SubAssignedAmount] - [SpentAmount] - [ReturnedAmount] >= 0"));
        b.Entity<CustodyAssignment>().ToTable(t => t.HasCheckConstraint("CK_CustodyAssignment_NonNegative",
            "[AssignedAmount] >= 0 AND [SubAssignedAmount] >= 0 AND [SpentAmount] >= 0 AND [ReturnedAmount] >= 0"));

        // Quotation ↔ Project : exactly one project per winning quotation
        b.Entity<Project>()
            .HasOne(p => p.SourceQuotation)
            .WithOne(q => q.Project)
            .HasForeignKey<Project>(p => p.SourceQuotationId);
    }

    // ── Indexes: unique document numbers/codes, join tuples, polymorphic lookups, business rules ──
    private static void ConfigureIndexes(ModelBuilder b)
    {
        // Unique auto-numbers & natural codes (bounded length so the unique index is creatable).
        var uniqueCodes = new (Type type, string prop)[]
        {
            (typeof(Department), "Code"), (typeof(User), "EmployeeId"),
            (typeof(Permission), "Code"),
            (typeof(Client), "ClientCode"), (typeof(Inquiry), "InquiryNo"), (typeof(SiteSurvey), "SurveyNo"),
            (typeof(Boq), "BoqNo"), (typeof(Estimation), "EstimationNo"), (typeof(Quotation), "QuotationNo"),
            (typeof(Project), "ProjectNo"), (typeof(Budget), "BudgetNo"), (typeof(ChangeOrder), "ChangeOrderNo"),
            (typeof(ProgressUpdate), "ProgressNo"),
            (typeof(Vendor), "VendorCode"), (typeof(MaterialRequest), "MrNo"), (typeof(Rfq), "RfqNo"),
            (typeof(VendorQuotation), "VendorQuoteNo"), (typeof(PurchaseOrder), "PoNo"),
            (typeof(GoodsReceipt), "GrnNo"), (typeof(VendorInvoice), "VendorInvNo"), (typeof(VendorPayment), "PaymentNo"),
            (typeof(Warehouse), "Code"), (typeof(Material), "MaterialCode"), (typeof(StockTransfer), "TransferNo"),
            (typeof(Expense), "ExpenseNo"),
            (typeof(Invoice), "InvoiceNo"), (typeof(Payment), "PaymentNo"), (typeof(Contract), "ContractNo"),
            (typeof(Equipment), "EquipmentCode"), (typeof(FuelLog), "FuelNo"), (typeof(MaintenanceOrder), "MaintNo"),
            (typeof(EquipmentRequest), "ReqNo"), (typeof(Resource), "ResourceCode"),
            (typeof(DailyLog), "LogNo"), (typeof(Rfi), "RfiNo"), (typeof(Submittal), "SubmittalNo"),
            (typeof(Risk), "RiskNo"), (typeof(Document), "DocNo"),
            (typeof(CustodyAssignment), "AssignmentNo"), (typeof(CustodyExpense), "ExpenseNo"), (typeof(CustodyReturn), "ReturnNo"),
        };
        foreach (var (type, prop) in uniqueCodes)
        {
            b.Entity(type).Property(prop).HasMaxLength(64);
            b.Entity(type).HasIndex(new[] { prop }).IsUnique();
        }

        // User identity
        b.Entity<User>().Property(u => u.UserName).HasMaxLength(256);
        b.Entity<User>().Property(u => u.Email).HasMaxLength(256);
        // Filtered so soft-deleted users don't block reuse, and email (optional) allows many "no email" users.
        b.Entity<User>().HasIndex(u => u.UserName).IsUnique().HasFilter("[IsDeleted] = 0");
        b.Entity<User>().HasIndex(u => u.Email).IsUnique().HasFilter("[Email] IS NOT NULL AND [IsDeleted] = 0");

        // Refresh tokens — unique hash lookup + per-user scan for revoke-family / cleanup.
        b.Entity<RefreshToken>().Property(x => x.TokenHash).HasMaxLength(128);
        b.Entity<RefreshToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<RefreshToken>().HasIndex(x => x.UserId);
        // Password-reset tokens — unique hash lookup + per-user scan (invalidate prior unused on new issue).
        b.Entity<PasswordResetToken>().Property(x => x.TokenHash).HasMaxLength(128);
        b.Entity<PasswordResetToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<PasswordResetToken>().HasIndex(x => x.UserId);
        b.Entity<PasswordHistory>().HasIndex(x => x.UserId);
        // Quotation cost sheet — strictly one per quotation.
        b.Entity<QuotationCostSheet>().HasIndex(x => x.QuotationId).IsUnique();
        b.Entity<QuotationCostSheet>().HasOne(x => x.Quotation).WithOne(q => q.CostSheet).HasForeignKey<QuotationCostSheet>(x => x.QuotationId);
        // Login OTP challenges — unique opaque-handle lookup + per-user scan (invalidate open ones on new issue).
        b.Entity<LoginOtpChallenge>().Property(x => x.ChallengeToken).HasMaxLength(64);
        b.Entity<LoginOtpChallenge>().Property(x => x.CodeHash).HasMaxLength(128);
        b.Entity<LoginOtpChallenge>().HasIndex(x => x.ChallengeToken).IsUnique();
        b.Entity<LoginOtpChallenge>().HasIndex(x => x.UserId);
        // Trusted devices — unique token-hash lookup + per-user list/revoke-all.
        b.Entity<TrustedDevice>().Property(x => x.TokenHash).HasMaxLength(128);
        b.Entity<TrustedDevice>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<TrustedDevice>().HasIndex(x => x.UserId);
        b.Entity<DeviceToken>().Property(x => x.Token).HasMaxLength(400);
        b.Entity<DeviceToken>().HasIndex(x => x.Token).IsUnique();
        b.Entity<DeviceToken>().HasIndex(x => x.UserId);
        // Mobile devices — unique install id + per-user list; session/trust rows join on DeviceId for device revoke.
        b.Entity<MobileDevice>().Property(x => x.DeviceId).HasMaxLength(64);
        b.Entity<MobileDevice>().Property(x => x.Platform).HasMaxLength(16);
        b.Entity<MobileDevice>().Property(x => x.Model).HasMaxLength(128);
        b.Entity<MobileDevice>().Property(x => x.OsVersion).HasMaxLength(64);
        b.Entity<MobileDevice>().Property(x => x.AppVersion).HasMaxLength(32);
        b.Entity<MobileDevice>().Property(x => x.FcmToken).HasMaxLength(400);
        b.Entity<MobileDevice>().HasIndex(x => x.DeviceId).IsUnique();
        b.Entity<MobileDevice>().HasIndex(x => x.UserId);
        // One preference row per user (upsert target).
        b.Entity<NotificationPreference>().Property(x => x.MutedCategories).HasMaxLength(256);
        b.Entity<NotificationPreference>().HasIndex(x => x.UserId).IsUnique();
        b.Entity<RefreshToken>().Property(x => x.DeviceId).HasMaxLength(64);
        b.Entity<RefreshToken>().HasIndex(x => x.DeviceId).HasFilter("[DeviceId] IS NOT NULL");
        b.Entity<TrustedDevice>().Property(x => x.DeviceId).HasMaxLength(64);
        b.Entity<MobileAppVersion>().Property(x => x.Platform).HasMaxLength(16);
        b.Entity<MobileAppVersion>().Property(x => x.LatestVersion).HasMaxLength(32);
        b.Entity<MobileAppVersion>().Property(x => x.MinSupportedVersion).HasMaxLength(32);
        b.Entity<MobileAppVersion>().Property(x => x.StoreUrl).HasMaxLength(400);
        b.Entity<MobileAppVersion>().HasIndex(x => x.Platform);
        // Offline-replay idempotency: a client GUID may create at most one row (filtered unique — nulls exempt).
        b.Entity<Expense>().Property(x => x.ClientRequestId).HasMaxLength(64);
        b.Entity<Expense>().HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        b.Entity<CustodyExpense>().Property(x => x.ClientRequestId).HasMaxLength(64);
        b.Entity<CustodyExpense>().HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        // P3: the mobile offline outbox extends to the field-ops captures.
        b.Entity<DailyLog>().Property(x => x.ClientRequestId).HasMaxLength(64);
        b.Entity<DailyLog>().HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        b.Entity<Timesheet>().Property(x => x.ClientRequestId).HasMaxLength(64);
        b.Entity<Timesheet>().HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        b.Entity<FuelLog>().Property(x => x.ClientRequestId).HasMaxLength(64);
        b.Entity<FuelLog>().HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        // Survey child lines are replaced wholesale on save — cascade so clearing the nav deletes the old rows.
        b.Entity<SiteSurvey>().HasMany(x => x.Checklist).WithOne(c => c.SiteSurvey!).HasForeignKey(c => c.SiteSurveyId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SiteSurvey>().HasMany(x => x.MeasurementLines).WithOne(c => c.SiteSurvey!).HasForeignKey(c => c.SiteSurveyId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SurveyChecklistItem>().HasIndex(x => x.SiteSurveyId);
        b.Entity<SurveyMeasurement>().HasIndex(x => x.SiteSurveyId);
        b.Entity<DocumentApproval>().HasIndex(x => new { x.EntityType, x.EntityId }); // "who approved this doc" lookup

        // Join-table uniqueness
        b.Entity<ProjectMember>().HasIndex(x => new { x.ProjectId, x.UserId }).IsUnique();
        b.Entity<UserRole>().HasIndex(x => new { x.UserId, x.RoleId }).IsUnique();
        b.Entity<RolePermission>().HasIndex(x => new { x.RoleId, x.PermissionId }).IsUnique();
        b.Entity<RfqVendor>().HasIndex(x => new { x.RfqId, x.VendorId }).IsUnique();
        // RFQ shared-scope lines (singular table, no DbSet) — cascade with the RFQ; replace via RemoveRange in the service.
        b.Entity<Rfq>().HasMany(x => x.Lines).WithOne(l => l.Rfq!).HasForeignKey(l => l.RfqId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<RfqLine>().HasIndex(x => x.RfqId);
        // Phase 2: bid line ↔ RFQ scope line (no cascade from RfqLine — keep the quote if a scope line is edited).
        b.Entity<VendorQuotationLine>().HasIndex(x => x.RfqLineId);
        // Sourcing recommendation (singular table, no DbSet). Restrict on delete — the audit trail stays.
        b.Entity<RfqRecommendation>().HasIndex(x => x.RfqId);
        // Phase 3: clarifications log (singular table, no DbSet) — the RFQ communication centre.
        b.Entity<RfqClarification>().HasIndex(x => x.RfqId);
        // Phase 4 portal scaffolding: the invitation token must resolve to exactly one invite when the portal ships.
        b.Entity<RfqVendor>().Property(x => x.InvitationToken).HasMaxLength(64);
        b.Entity<RfqVendor>().HasIndex(x => x.InvitationToken).IsUnique().HasFilter("[InvitationToken] IS NOT NULL");
        // V2 dual-mode sourcing: an RFQ belongs to a project (Mode B) and/or a source BOQ (Mode A tender).
        b.Entity<Rfq>().HasOne(x => x.Boq).WithMany().HasForeignKey(x => x.BoqId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Rfq>().HasIndex(x => x.BoqId);
        b.Entity<Rfq>().ToTable(t => t.HasCheckConstraint("CK_Rfqs_Source", "[ProjectId] IS NOT NULL OR [BoqId] IS NOT NULL"));

        // Numbering sequence key (null Year/ProjectId mean "global"; service guarantees one row per key)
        b.Entity<NumberSequence>().Property(x => x.Key).HasMaxLength(64);
        b.Entity<NumberSequence>().HasIndex(x => new { x.Key, x.Scope, x.Year, x.ProjectId }).IsUnique();

        // Polymorphic lookups (non-unique) — keep these as plain columns, never relationships
        b.Entity<Document>().HasIndex(x => new { x.EntityType, x.EntityId });
        b.Entity<ApprovalRequest>().HasIndex(x => new { x.EntityType, x.EntityId });
        b.Entity<AuditLog>().HasIndex(x => new { x.EntityType, x.EntityId });
        b.Entity<AuditLog>().HasIndex(x => x.WhenUtc);   // QA P-2: hot for date-ranged Activity feed + Governance reports
        b.Entity<AuditLog>().HasIndex(x => x.UserId);    // QA P-2: hot for per-user activity (no nav → no auto FK index)
        b.Entity<ActivityLog>().HasIndex(x => new { x.EntityType, x.EntityId });
        b.Entity<StockTxn>().HasIndex(x => new { x.RefType, x.RefId });
        b.Entity<CostEntry>().HasIndex(x => new { x.Source, x.SourceId }); // hot query path (kept for lookups)
        // Idempotency now ENFORCED at the DB (not just the service AnyAsync guard): exactly one ORIGINAL posting
        // per (source, sourceId, sourceLineId). Reversal rows (IsReversal=1) are excluded so a void can still add
        // its negative row. Generalises UX_CostEntries_CustodyExpense_Once to every cost source, so two concurrent
        // approvals of the same document can never both post cost.
        b.Entity<CostEntry>().HasIndex(x => new { x.Source, x.SourceId, x.SourceLineId })
            .IsUnique().HasFilter("[IsReversal] = 0").HasDatabaseName("UX_CostEntries_Idempotent");
        // Business-rule indexes
        b.Entity<Project>().HasIndex(p => p.SourceQuotationId).IsUnique()
            .HasFilter("[SourceQuotationId] IS NOT NULL AND [IsDeleted] = 0");
        b.Entity<Budget>().HasIndex(x => x.ProjectId).IsUnique()
            .HasFilter("[IsActive] = 1 AND [IsDeleted] = 0"); // one active baseline per project

        // Hot Analytics/Reports paths filter money docs by (ProjectId, Status == Approved). Composite indexes
        // turn those repeated per-project scans into seeks.
        b.Entity<Invoice>().HasIndex(x => new { x.ProjectId, x.Status });
        b.Entity<PurchaseOrder>().HasIndex(x => new { x.ProjectId, x.Status });
        b.Entity<VendorInvoice>().HasIndex(x => new { x.ProjectId, x.Status });
        b.Entity<Payment>().HasIndex(x => x.ProjectId);
        b.Entity<CostEntry>().HasIndex(x => new { x.ProjectId, x.CostCodeId, x.CostType });

        // Cost Center control layer: per-project code uniqueness + the hot cost-code→center resolution path.
        b.Entity<CostCenter>().Property(x => x.Code).HasMaxLength(32);
        b.Entity<CostCenter>().Property(x => x.Name).HasMaxLength(200);
        b.Entity<CostCenter>().HasIndex(x => new { x.ProjectId, x.Code }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.Entity<CostCode>().HasIndex(x => x.CostCenterId);

        // Custody hot paths: my-custody lists, subtree walks, per-assignment ledgers.
        b.Entity<CustodyAssignment>().HasIndex(x => x.AssigneeId);
        b.Entity<CustodyAssignment>().HasIndex(x => new { x.ProjectId, x.Status });
        b.Entity<CustodyAssignment>().HasIndex(x => x.ParentAssignmentId);
        b.Entity<CustodyEntry>().HasIndex(x => x.CustodyAssignmentId);
        b.Entity<CustodyExpense>().HasIndex(x => x.CustodyAssignmentId);
        b.Entity<CustodyExpense>().HasIndex(x => new { x.ProjectId, x.Status });
        b.Entity<CustodyExpenseLine>().HasIndex(x => x.CustodyExpenseId);
        b.Entity<CustodyExpenseLine>().HasOne(l => l.CustodyExpense).WithMany(e => e.Lines)
            .HasForeignKey(l => l.CustodyExpenseId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CustodyReturn>().HasIndex(x => x.CustodyAssignmentId);
        // DB-level double-post guard for custody actuals: at most ONE cost entry per custody expense LINE
        // (SourceLineId null for line-less expenses → still exactly one row per expense).
        // NOTE: named explicitly — a plain HasIndex would RECONFIGURE the existing non-unique
        // idempotency index (breaking multi-line VendorInvoice postings) instead of adding a second index.
        b.Entity<CostEntry>().HasIndex(new[] { nameof(CostEntry.Source), nameof(CostEntry.SourceId), nameof(CostEntry.SourceLineId) }, "UX_CostEntries_CustodyExpense_Once")
            .IsUnique()
            .HasFilter($"[Source] = {(int)GRC.Domain.Common.CostEntrySource.CustodyExpense} AND [IsReversal] = 0");
    }

    // ── Reflection-driven conventions: soft-delete filter, rowversion, UTC datetimes ──
    private static void ConfigurePerTypeConventions(ModelBuilder b)
    {
        var utc = new ValueConverter<DateTime, DateTime>(
            v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        var utcNullable = new ValueConverter<DateTime?, DateTime?>(
            v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

        foreach (var et in b.Model.GetEntityTypes())
        {
            var clr = et.ClrType;

            // Soft-delete query filter for auditable entities
            if (typeof(AuditableEntity).IsAssignableFrom(clr))
            {
                var p = Expression.Parameter(clr, "e");
                var body = Expression.Equal(
                    Expression.Property(p, nameof(AuditableEntity.IsDeleted)),
                    Expression.Constant(false));
                b.Entity(clr).HasQueryFilter(Expression.Lambda(body, p));
                b.Entity(clr).Property(nameof(AuditableEntity.RowVersion)).IsRowVersion();
            }

            // Treat *Utc DateTime properties as UTC on read
            foreach (var prop in et.GetProperties())
            {
                if (!prop.Name.EndsWith("Utc", StringComparison.Ordinal)) continue;
                if (prop.ClrType == typeof(DateTime)) prop.SetValueConverter(utc);
                else if (prop.ClrType == typeof(DateTime?)) prop.SetValueConverter(utcNullable);
            }
        }
    }

    // ── Make Restrict the project-wide delete behavior (dissolves every multiple-cascade-path) ──
    private static void RestrictAllCascades(ModelBuilder b)
    {
        foreach (var fk in b.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.Restrict;
    }
}
