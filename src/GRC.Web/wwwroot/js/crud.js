// G&R Construction ERP — configuration-driven CRUD engine over the Omah theme.
// Supports: flat CRUD, header+line editing, document workflow, custom row actions, single-record forms.
// app.js calls GRC.renderModule(slug, container, ctx) where ctx = { api, escapeHtml, user }.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});

  // ── Static option sets ──
  const STATUS = [{ value: "Active", text: "Active" }, { value: "Disabled", text: "Disabled" }, { value: "Locked", text: "Locked" }];
  const INQUIRY_STATUS = [
    { value: "New", text: "New" }, { value: "SiteVisitScheduled", text: "Site Visit Scheduled" },
    { value: "BoqPreparation", text: "BOQ Preparation" }, { value: "QuotationPreparation", text: "Quotation Preparation" },
    { value: "Submitted", text: "Submitted" }, { value: "Won", text: "Won" }, { value: "Lost", text: "Lost" },
  ];
  const COST_TYPE = ["Material", "Labour", "Equipment", "Subcontract", "Overhead", "Other"].map((x) => ({ value: x, text: x }));
  const DISCOUNT_TYPE = [{ value: "Fixed", text: "Fixed amount" }, { value: "Percent", text: "Percentage" }];
  const DOC_TYPES = [["Expense", "Expense"], ["VendorInvoice", "Vendor Invoice"], ["ChangeOrder", "Change Order"], ["Quotation", "Quotation"], ["PurchaseOrder", "Purchase Order"], ["EquipmentCost", "Equipment Cost"], ["Boq", "BOQ"], ["Invoice", "Client Invoice"], ["VendorPayment", "Vendor Payment"], ["Payment", "Client Payment"], ["MaterialRequest", "Material Request"]].map(([v, t]) => ({ value: v, text: t }));
  const RISK_STATUS = ["Open", "Mitigating", "Closed"].map((x) => ({ value: x, text: x }));
  const PROJECT_OPT = { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name };
  const PEOPLE_OPT = { endpoint: "/users/approvers", value: "id", text: "fullName" };
  // ── Shared filter option sets (for the list filter bar) ──
  const DOC_STATUS = ["Draft", "Submitted", "Approved", "Rejected", "Returned"].map((x) => ({ value: x, text: x }));
  const USER_OPT = { endpoint: "/users", value: "id", text: "fullName" };
  const CLIENT_OPT = { endpoint: "/clients", value: "id", text: "name" };
  const VENDOR_OPT = { endpoint: "/vendors", value: "id", text: "name" };
  // Client CRM enum option sets (values match GRC.Domain.Common enums).
  const CLIENT_TYPE = ["Individual", "Company", "Government", "Semi-Government", "Non-Profit"].map((x, i) => ({ value: i + 1, text: x }));
  const CLIENT_REL = ["Client", "Consultant", "Main Contractor", "Subcontractor", "Supplier", "Developer"].map((x, i) => ({ value: i + 1, text: x }));
  const CLIENT_STATUS = ["Prospect", "Active", "Inactive", "Blacklisted"].map((x, i) => ({ value: i + 1, text: x }));
  const F = {
    status: { key: "status", label: "Status", type: "select", options: DOC_STATUS },
    project: { key: "projectId", label: "Project", type: "select", optionsFrom: PROJECT_OPT },
    client: { key: "clientId", label: "Client", type: "select", optionsFrom: CLIENT_OPT },
    vendor: { key: "vendorId", label: "Vendor", type: "select", optionsFrom: VENDOR_OPT },
    createdBy: { key: "createdById", label: "Created by", type: "select", optionsFrom: USER_OPT },
    from: { key: "from", label: "From", type: "date" },
    to: { key: "to", label: "To", type: "date" },
    active: { key: "isActive", label: "Status", type: "select", options: [{ value: "true", text: "Active" }, { value: "false", text: "Inactive" }] },
    clientType: { key: "type", label: "Type", type: "select", options: CLIENT_TYPE },
    clientRel: { key: "relationship", label: "Relationship", type: "select", options: CLIENT_REL },
    clientStatus: { key: "status", label: "Status", type: "select", options: CLIENT_STATUS },
  };
  // Central per-page filter map — renderList uses cfg.filters (inline) OR FILTERS_FOR[slug]. Dates filter on the
  // record's created date; status = document workflow status; active = the IsActive flag on master data.
  const FILTERS_FOR = {
    inquiries: [F.client, F.createdBy, F.from, F.to],
    boq: [F.status, F.client, F.createdBy, F.from, F.to],
    estimation: [F.status, F.createdBy, F.from, F.to],
    "site-surveys": [F.createdBy, F.from, F.to],
    "change-orders": [F.status, F.project, F.createdBy, F.from, F.to],
    milestones: [F.project, F.createdBy, F.from, F.to],
    progress: [F.project, F.createdBy, F.from, F.to],
    rfis: [F.project, F.createdBy, F.from, F.to],
    "daily-logs": [F.project, F.createdBy, F.from, F.to],
    risks: [F.project, F.createdBy, F.from, F.to],
    "punch-items": [F.project, F.createdBy, F.from, F.to],
    documents: [F.project, F.createdBy, F.from, F.to],
    contracts: [F.status, F.project, F.createdBy, F.from, F.to],
    "material-requests": [F.status, F.project, F.createdBy, F.from, F.to],
    rfqs: [F.status, F.project, F.createdBy, F.from, F.to],
    "goods-receipts": [F.project, F.createdBy, F.from, F.to],
    "retention-releases": [F.status, F.project, F.createdBy, F.from, F.to],
    advances: [F.status, F.project, F.createdBy, F.from, F.to],
    "equipment-costs": [F.status, F.project, F.createdBy, F.from, F.to],
    "equipment-requests": [F.status, F.project, F.createdBy, F.from, F.to],
    fuel: [F.project, F.createdBy, F.from, F.to],
    maintenance: [F.status, F.project, F.createdBy, F.from, F.to],
    allocations: [F.project, F.createdBy, F.from, F.to],
    "stock-transfers": [F.status, F.project, F.createdBy, F.from, F.to],
    consumption: [F.project, F.createdBy, F.from, F.to],
    clients: [F.clientStatus, F.clientType, F.clientRel, F.createdBy, F.from, F.to],
    vendors: [F.active, F.createdBy, F.from, F.to],
  };

  // Approvable list slug → the entity class name the approval interceptor stamps. Lists in this map get an
  // "Approved by" column, populated in one batch call to /approvals/stamps after each page loads.
  const APPROVABLE_TYPE = {
    quotations: "Quotation", boq: "Boq", estimation: "Estimation", invoices: "Invoice", payments: "Payment",
    "purchase-orders": "PurchaseOrder", "vendor-invoices": "VendorInvoice", "vendor-payments": "VendorPayment",
    expenses: "Expense", "change-orders": "ChangeOrder", "equipment-costs": "EquipmentCost",
    "equipment-requests": "EquipmentRequest", "material-requests": "MaterialRequest", rfqs: "Rfq", contracts: "Contract",
    maintenance: "MaintenanceOrder", fuel: "FuelLog", "stock-transfers": "StockTransfer",
    "retention-releases": "RetentionRelease", advances: "AdvancePayment", consumption: "MaterialConsumption",
  };
  async function mergeApprovalStamps(cfg, ctx, rows) {
    const type = cfg._slug && APPROVABLE_TYPE[cfg._slug];
    if (!type || !rows || !rows.length) return;
    const ids = rows.map((r) => r.id).filter(Boolean);
    if (!ids.length) return;
    try {
      const stamps = await ctx.api(`/approvals/stamps?entityType=${encodeURIComponent(type)}&ids=${ids.join(",")}`);
      rows.forEach((r) => { const s = stamps[String(r.id)]; if (s && s.approvedBy) r.__approvedBy = s.approvedBy; });
    } catch (e) { /* non-fatal — the column just stays blank */ }
  }

  // ── Module configs ──
  G.modules = {
    // ===== Analytics (Phase 8) =====
    executive: { title: "Executive Dashboard", endpoint: "/analytics", perm: "Reports", custom: "executive" },
    finance: { title: "Finance Dashboard", endpoint: "/analytics", perm: "Reports", custom: "finance" },
    "procurement-dashboard": { title: "Procurement Dashboard", endpoint: "/analytics", perm: "Reports", custom: "procurement" },
    "equipment-dashboard": { title: "Equipment Dashboard", endpoint: "/analytics", perm: "Reports", custom: "equipment" },
    reports: { title: "Reports", endpoint: "/reports", perm: "Reports", custom: "reports" },
    tasks: { title: "WBS / Schedule", endpoint: "/project-tasks", perm: "Projects", custom: "wbs" },
    gantt: { title: "Gantt / Critical Path", endpoint: "/projects", perm: "Wbs", custom: "gantt" },

    // ===== Workflow (Phase 7) =====
    approvals: { title: "Approval Center", endpoint: "/approvals", perm: "ApprovalMatrix", custom: "approvalCenter" },
    "approvals-register": {
      title: "Approvals Register", endpoint: "/approvals/register", perm: "Reports", readOnly: true, pageSize: 25,
      columns: [
        { key: "docType", label: "Document" }, { key: "docNo", label: "No." },
        { key: "approvedBy", label: "Approved by" }, { key: "approvedAtUtc", label: "Approved on", type: "date" },
        { key: "submittedBy", label: "Submitted by" }, { key: "amount", label: "Amount", type: "money" },
        { key: "projectName", label: "Project" },
      ],
      filters: [
        { key: "docType", label: "Document type", type: "select", options: [
          { value: "Quotation", text: "Quotation" }, { value: "PurchaseOrder", text: "Purchase Order" },
          { value: "Invoice", text: "Client Invoice" }, { value: "VendorInvoice", text: "Vendor Invoice" },
          { value: "Payment", text: "Client Payment" }, { value: "VendorPayment", text: "Vendor Payment" },
          { value: "Expense", text: "Expense" }, { value: "ChangeOrder", text: "Change Order" },
          { value: "EquipmentCost", text: "Equipment Cost" }, { value: "Boq", text: "BOQ" }, { value: "MaterialRequest", text: "Material Request" },
        ] },
        { key: "approvedById", label: "Approved by", type: "select", optionsFrom: USER_OPT },
        F.from, F.to,
      ],
    },
    "system-config": { title: "System Configuration", perm: "SystemConfig", custom: "systemConfig" },
    "pdf-templates": { title: "PDF Templates", perm: "Settings", custom: "pdfTemplates" },
    "activity-center": { title: "Activity Center", perm: "Audit", custom: "activityCenter" },
    "approval-matrix": {
      title: "Approval Matrix", endpoint: "/approval-rules", perm: "ApprovalMatrix", pageSize: 50,
      columns: [
        { key: "docType", label: "Document" },
        { key: "minAmount", label: "From", type: "money" }, { key: "maxAmount", label: "To", type: "money" },
        { key: "requiredSteps", label: "Steps" }, { key: "step1Role", label: "1st" }, { key: "step2Role", label: "2nd" }, { key: "step3Role", label: "3rd" },
        { key: "isActive", label: "Active", type: "bool" },
      ],
      fields: [
        { key: "docType", label: "Document type", type: "select", required: true, options: DOC_TYPES },
        { key: "minAmount", label: "Amount from (KD)", type: "number", default: 0 },
        { key: "maxAmount", label: "Amount to (KD)", type: "number", default: 1000000000 },
        { key: "requiredSteps", label: "Approval steps", type: "select", numeric: true, default: 1, options: [{ value: 1, text: "1 — single approver" }, { value: 2, text: "2 — maker → checker" }, { value: 3, text: "3 — maker → checker → approver" }] },
        { key: "step1RoleId", label: "1st approver role", type: "select", numeric: true, optionsFrom: { endpoint: "/roles", value: "id", text: "name" } },
        { key: "step2RoleId", label: "2nd approver role (if 2+ steps)", type: "select", numeric: true, optionsFrom: { endpoint: "/roles", value: "id", text: "name" } },
        { key: "step3RoleId", label: "3rd approver role (if 3 steps)", type: "select", numeric: true, optionsFrom: { endpoint: "/roles", value: "id", text: "name" } },
        { key: "projectId", label: "Project (blank = all projects)", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/projects", value: "id", text: "name" } },
        { key: "escalationHours", label: "Escalate after (hours idle)", type: "number", default: 48 },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    // ===== Field (Phase 7) =====
    rfis: {
      title: "RFIs", endpoint: "/rfis", perm: "Rfi", modalSize: "modal-lg",
      columns: [
        { key: "rfiNo", label: "No." }, { key: "subject", label: "Subject" }, { key: "projectName", label: "Project" },
        { key: "assignedToName", label: "Assigned to" }, { key: "dueDate", label: "Due", type: "date" },
        { key: "status", label: "Status", type: "status" }, { key: "answer", label: "Answer" },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: PROJECT_OPT },
        { key: "subject", label: "Subject", type: "text", required: true },
        { key: "question", label: "Question", type: "textarea", required: true },
        { key: "assignedToId", label: "Assign to", type: "select", optionsFrom: PEOPLE_OPT },
        { key: "dueDate", label: "Due date", type: "date" },
      ],
      rowActions: [
        { icon: "fa-file-pdf", title: "RFI PDF", perm: "Rfi.Read", handler: (row, ctx) => G.openDocPdf("/rfis/" + row.id + "/pdf", ctx) },
        { icon: "fa-reply", title: "Answer", perm: "Rfi.Edit", handler: (row, ctx, reload) => answerRfi(row, ctx, reload) }],
    },
    "daily-logs": {
      title: "Daily Logs", endpoint: "/daily-logs", perm: "DailyLogs", modalSize: "modal-xl",
      rowActions: [{ icon: "fa-file-pdf", title: "Daily report PDF", perm: "DailyLogs.Read", handler: (row, ctx) => G.openDocPdf("/daily-logs/" + row.id + "/pdf", ctx) }],
      columns: [
        { key: "logNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "logDate", label: "Date", type: "date" }, { key: "weather", label: "Weather" },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: PROJECT_OPT },
        { key: "logDate", label: "Date", type: "date", required: true },
        { key: "weather", label: "Weather", type: "text" },
        { key: "notes", label: "Notes", type: "textarea" },
        { key: "labour", label: "Labour on site", type: "lines", lineColumns: [
          { key: "trade", label: "Trade", type: "text" },
          { key: "headCount", label: "Workers", type: "number", width: "110px" },
          { key: "hours", label: "Hours", type: "number", width: "110px" },
        ] },
        { key: "equipment", label: "Equipment on site", type: "lines", lineColumns: [
          { key: "equipmentId", label: "Equipment", type: "select", numeric: true, optionsFrom: { endpoint: "/equipment", value: "id", text: "name" }, width: "260px" },
          { key: "hours", label: "Hours", type: "number", width: "110px" },
        ] },
      ],
    },
    risks: {
      title: "Risk Register", endpoint: "/risks", perm: "Risk", modalSize: "modal-lg",
      columns: [
        { key: "riskNo", label: "No." }, { key: "description", label: "Risk" }, { key: "projectName", label: "Project" },
        { key: "likelihood", label: "L" }, { key: "impact", label: "I" }, { key: "severity", label: "Severity" },
        { key: "ownerName", label: "Owner" }, { key: "status", label: "Status", type: "status" },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: PROJECT_OPT },
        { key: "description", label: "Risk description", type: "textarea", required: true },
        { key: "likelihood", label: "Likelihood (1–5)", type: "number", default: 3 },
        { key: "impact", label: "Impact (1–5)", type: "number", default: 3 },
        { key: "mitigationPlan", label: "Mitigation plan", type: "textarea" },
        { key: "ownerId", label: "Owner", type: "select", optionsFrom: PEOPLE_OPT },
        { key: "status", label: "Status", type: "select", options: RISK_STATUS, default: "Open" },
      ],
    },
    "punch-items": {
      title: "Punch List", endpoint: "/punch-items", perm: "PunchList", modalSize: "modal-lg",
      columns: [
        { key: "description", label: "Item" }, { key: "projectName", label: "Project" }, { key: "location", label: "Location" },
        { key: "assignedToName", label: "Assigned to" }, { key: "status", label: "Status", type: "status" },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: PROJECT_OPT },
        { key: "description", label: "Description", type: "textarea", required: true },
        { key: "location", label: "Location", type: "text" },
        { key: "assignedToId", label: "Assign to", type: "select", optionsFrom: PEOPLE_OPT },
      ],
      rowActions: [
        { icon: "fa-check", title: "Mark done", perm: "PunchList.Edit", handler: (row, ctx, reload) => markPunchDone(row, ctx, reload) },
        { icon: "fa-paperclip", title: "Photos / attachments", perm: "Documents.Read", handler: (row, ctx) => attachmentsModal(row, ctx, "PunchItem") },
      ],
    },
    documents: {
      title: "Documents", endpoint: "/documents", perm: "Documents", modalSize: "modal-lg",
      onCreate: documentUpload,
      rowActions: [{ icon: "fa-download", title: "Download file", perm: "Documents.Read", handler: (row) => row.hasFile ? G.downloadDoc(row.id, row.fileName) : toast("This document has no uploaded file yet", true) }],
      columns: [
        { key: "docNo", label: "No." }, { key: "fileName", label: "File" }, { key: "hasFile", label: "Attached", type: "bool" }, { key: "category", label: "Category" },
        { key: "projectName", label: "Project" }, { key: "entityType", label: "Linked to" }, { key: "createdAtUtc", label: "Added", type: "date" },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", optionsFrom: PROJECT_OPT },
        { key: "fileName", label: "File name", type: "text", required: true },
        { key: "filePath", label: "File path / URL", type: "text", required: true },
        { key: "category", label: "Category", type: "text" },
        { key: "entityType", label: "Linked to", type: "select", default: "Project", options: [{ value: "Project", text: "Project" }, { value: "Vendor", text: "Vendor" }, { value: "Client", text: "Client" }, { value: "SiteSurvey", text: "Site Survey" }] },
        { key: "entityId", label: "Linked record ID", type: "number", default: 0 },
        { key: "contentType", label: "Content type", type: "text" },
        { key: "sizeBytes", label: "Size (bytes)", type: "number", default: 0 },
      ],
    },

    // ===== System (Phase 1) =====
    departments: {
      title: "Departments", endpoint: "/departments", perm: "Departments",
      columns: [{ key: "code", label: "Code" }, { key: "name", label: "Name" }, { key: "parentDepartmentName", label: "Parent" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [
        { key: "name", label: "Name", type: "text", required: true },
        { key: "parentDepartmentId", label: "Parent department", type: "select", optionsFrom: { endpoint: "/departments", value: "id", text: "name" }, allowBlank: true },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    designations: {
      title: "Designations", endpoint: "/designations", perm: "Designations",
      columns: [{ key: "name", label: "Name" }, { key: "level", label: "Level" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "name", label: "Name", type: "text", required: true }, { key: "level", label: "Seniority level", type: "number", default: 1 }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },
    users: {
      title: "Users", endpoint: "/users", perm: "Users",
      rowActions: [
        { icon: "fa-unlock", title: "Unlock account (Super Admin / Admin)", perm: "Users.Edit", show: (row) => row.status === "Locked", handler: unlockUser },
        { icon: "fa-key", title: "Email a password-reset link", perm: "Users.Edit", show: (row) => !!row.email && row.status !== "Disabled", handler: (row, ctx) => sendResetLink(row, ctx) },
        { icon: "fa-right-from-bracket", title: "Force sign-out on all devices", perm: "Users.Edit", handler: (row, ctx, reload) => revokeUserSessions(row, ctx, reload) },
        { icon: "fa-clock-rotate-left", title: "History", perm: "Audit.Read", handler: (row, ctx) => recordHistory("User", row.id, ctx) },
      ],
      columns: [
        { key: "employeeId", label: "Employee ID" }, { key: "userName", label: "Username" }, { key: "fullName", label: "Full name" },
        { key: "departmentName", label: "Department" }, { key: "roleNames", label: "Roles", type: "tags" }, { key: "status", label: "Status", type: "status" },
      ],
      fields: [
        { key: "userName", label: "Username", type: "text", required: true },
        { key: "fullName", label: "Full name", type: "text", required: true },
        { key: "email", label: "Email", type: "text" }, { key: "mobile", label: "Mobile", type: "text" },
        { key: "password", label: "Password", type: "password", help: "Required for a new user; leave blank to keep current." },
        { key: "departmentId", label: "Department", type: "select", optionsFrom: { endpoint: "/departments", value: "id", text: "name" }, allowBlank: true },
        { key: "designationId", label: "Designation", type: "select", optionsFrom: { endpoint: "/designations", value: "id", text: "name" }, allowBlank: true },
        { key: "reportingManagerId", label: "Reporting manager", type: "select", optionsFrom: { endpoint: "/users/approvers", value: "id", text: "fullName" }, allowBlank: true },
        { key: "approvalManagerId", label: "Approval manager", type: "select", optionsFrom: { endpoint: "/users/approvers", value: "id", text: "fullName" }, allowBlank: true },
        { key: "approvalLimit", label: "Approval limit (KD)", type: "number", default: 0 },
        { key: "status", label: "Status", type: "select", options: STATUS, default: "Active" },
        { key: "roleIds", label: "Roles", type: "multiselect", optionsFrom: { endpoint: "/roles", value: "id", text: "name" } },
        { key: "isSuperAdmin", label: "Super administrator", type: "checkbox", default: false },
      ],
    },
    roles: { title: "Roles & Permissions", endpoint: "/roles", perm: "Roles", custom: "roles" },
    numbering: {
      title: "Numbering Sequences", endpoint: "/number-sequences", perm: "Numbering", noCreate: true, noDelete: true,
      columns: [{ key: "key", label: "Key" }, { key: "prefix", label: "Prefix" }, { key: "format", label: "Format" }, { key: "scope", label: "Scope" }, { key: "nextValue", label: "Next #" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "prefix", label: "Prefix", type: "text", required: true }, { key: "pad", label: "Zero-pad width", type: "number", default: 4 }, { key: "format", label: "Format", type: "text", help: "Tokens: {prefix} {year} {seq}" }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },
    audit: {
      title: "Audit Log", endpoint: "/audit-logs", perm: "Audit", readOnly: true, pageSize: 25,
      columns: [{ key: "whenUtc", label: "When", type: "datetime" }, { key: "fullName", label: "User" }, { key: "action", label: "Action", type: "status" }, { key: "entityType", label: "Entity" }, { key: "entityId", label: "Id" }, { key: "module", label: "Module" }],
      rowActions: [{ icon: "fa-magnifying-glass", title: "View details", perm: "Audit.Read", handler: (row, ctx) => auditDetail(row, ctx) }],
    },
    settings: {
      title: "Company & Branding", endpoint: "/company-profile", perm: "Settings", single: true,
      // Perf: the stored logos are ~800 KB of base64 EACH — fetching them inline made this page take
      // seconds to open. ?images=false omits them; previews stream lazily from /image/{kind} (cached).
      singleQuery: "?images=false",
      // Grouped into section cards for a clean settings UX (renderSingle renders these when present).
      sections: [
        { title: "Company profile", icon: "fa-building", desc: "Legal identity, currency and tax defaults that flow into every document.",
          keys: ["name", "currency", "taxNumber", "defaultVatPct", "defaultRetentionPct", "phone", "email", "website", "address"] },
        { title: "Branding & documents", icon: "fa-palette", desc: "Logo, colour and stamps shown on every generated PDF.",
          keys: ["brandColor", "logo", "stampImage", "signatureImage", "backgroundLogo", "backgroundLogoOpacity"] },
        { title: "Outbound email (SMTP)", icon: "fa-envelope", desc: "Powers approval alerts, password resets and login codes. Save, then use “Send test email”.",
          keys: ["smtpEnabled", "smtpHost", "smtpPort", "smtpUseSsl", "smtpFromEmail", "smtpFromName", "smtpUsername", "smtpPassword"] },
        { title: "Sign in with Microsoft", icon: "fa-right-to-bracket", desc: "Optional Microsoft 365 single sign-on alongside username/password.",
          keys: ["microsoftAuthEnabled", "microsoftTenantId", "microsoftClientId", "microsoftClientSecret"] },
        { title: "Login security", icon: "fa-shield-halved", desc: "Bot protection (Turnstile) and email one-time-code verification (OTP).",
          keys: ["turnstileEnabled", "turnstileSiteKey", "turnstileSecretKey", "captchaFailThreshold", "otpEnabled", "otpLength", "otpExpiryMinutes", "otpMaxAttempts", "otpMaxResends", "otpRememberDays"] },
        { title: "Cost control", icon: "fa-sliders", desc: "How the budget gate treats money documents by default (each project can override).",
          keys: ["budgetControlMode", "budgetWarnThresholdPct"] },
        { title: "Notifications", icon: "fa-bell", desc: "Desktop & mobile push for the same events that send emails.",
          keys: ["pushEnabled"] },
        { title: "Online payments (UPayments)", icon: "fa-credit-card", desc: "Lets Finance generate KNET / credit-card payment links on client invoices. Paid links post receipts automatically.",
          keys: ["upayEnabled", "upayApiToken", "upayBaseUrl", "upayMultivendor", "upaySubMerchantIban", "upayCommissionFixed"] },
      ],
      fields: [
        { key: "name", label: "Company name", type: "text", required: true }, { key: "currency", label: "Currency", type: "text", default: "KD" },
        { key: "defaultVatPct", label: "Default VAT %", type: "number", default: 0 }, { key: "defaultRetentionPct", label: "Default retention %", type: "number", default: 0 },
        { key: "taxNumber", label: "Tax number", type: "text" }, { key: "address", label: "Address", type: "textarea" },
        { key: "phone", label: "Phone", type: "text", help: "Branding — flows into every generated document." },
        { key: "email", label: "Email", type: "text" }, { key: "website", label: "Website", type: "text" },
        { key: "brandColor", label: "Brand colour", type: "color", help: "Headers, table headings and accents in all PDFs." },
        { key: "logo", label: "Company logo", type: "image", lazyKind: "logo", existsKey: "hasLogo", help: "Shown in every document header (PNG/JPG, ~1.5 MB max)." },
        { key: "stampImage", label: "Company stamp", type: "image", lazyKind: "stamp", existsKey: "hasStamp" },
        { key: "signatureImage", label: "Authorized signature", type: "image", lazyKind: "signature", existsKey: "hasSignature" },
        { key: "backgroundLogo", label: "Background logo", type: "image", lazyKind: "background", existsKey: "hasBackgroundLogo", help: "Optional — shown behind every document (replaces the old status watermark). Leave empty for a clean page. A transparent-PNG logo works best." },
        { key: "backgroundLogoOpacity", label: "Background logo visibility", type: "range", default: 50, min: 0, max: 100, help: "Drag to set how visible the background logo is (0% = hidden, 100% = solid)." },
        { key: "smtpEnabled", label: "Enable outbound email (SMTP)", type: "checkbox", default: false, help: "Email — used for approval-escalation alerts. Stays OFF until you fill in the server below and tick this box. Save, then use “Send test email” to verify." },
        { key: "smtpHost", label: "SMTP server / host", type: "text", help: "e.g. smtp.office365.com, smtp.gmail.com" },
        { key: "smtpPort", label: "SMTP port", type: "number", default: 587, help: "Usually 587 (STARTTLS) or 465 (SSL)." },
        { key: "smtpUseSsl", label: "Use SSL/TLS", type: "checkbox", default: true },
        { key: "smtpFromEmail", label: "From address", type: "text", help: "The address emails are sent from, e.g. erp@yourcompany.com" },
        { key: "smtpFromName", label: "From name", type: "text", help: "Display name on outgoing email (defaults to the company name)." },
        { key: "smtpUsername", label: "SMTP username", type: "text", help: "Login for the mail server (often the same as the From address)." },
        { key: "smtpPassword", label: "SMTP password", type: "password", help: "Leave blank to keep the current password. Stored securely; never shown back." },
        { key: "microsoftAuthEnabled", label: "Enable “Sign in with Microsoft”", type: "checkbox", default: false, help: "Lets staff sign in with their Microsoft 365 account (Microsoft runs the number-matching MFA). Opt-in — it adds a button next to the normal login; username/password still works. Stays OFF until the three Azure values below are filled in. In Azure → App registrations, register this Redirect URI: <this site>/api/v1/auth/microsoft/callback" },
        { key: "microsoftTenantId", label: "Microsoft Directory (tenant) ID", type: "text", help: "From the Azure app registration Overview. Use your tenant GUID to allow only your company’s staff (recommended), or “organizations”." },
        { key: "microsoftClientId", label: "Microsoft Application (client) ID", type: "text", help: "The “Application (client) ID” from the Azure app registration Overview." },
        { key: "microsoftClientSecret", label: "Microsoft client secret", type: "password", help: "The secret Value (not the Secret ID) from Certificates & secrets. Leave blank to keep the current one. Stored securely; never shown back." },
        { key: "turnstileEnabled", label: "Enable bot protection (Cloudflare Turnstile)", type: "checkbox", default: false, help: "Security — adds an invisible/low-friction CAPTCHA to the login. Verified server-side. Stays OFF until you add the two keys below and tick this box. Create keys free in the Cloudflare dashboard → Turnstile (add this site's domain)." },
        { key: "turnstileSiteKey", label: "Turnstile site key", type: "text", help: "The public site key from Cloudflare Turnstile (shown in the login widget)." },
        { key: "turnstileSecretKey", label: "Turnstile secret key", type: "password", help: "The secret key from Cloudflare Turnstile — used only server-side. Leave blank to keep the current one. Stored securely; never shown back." },
        { key: "captchaFailThreshold", label: "Require CAPTCHA after N failed sign-ins", type: "number", default: 0, help: "0 = always show it when enabled (recommended for strongest protection). Or e.g. 3 = only ask for the security check after 3 failed attempts on an account (lower friction, risk-based)." },
        { key: "otpEnabled", label: "Enable login verification code (email OTP)", type: "checkbox", default: false, help: "Security — after the password, a one-time code is emailed and must be entered to finish signing in. REQUIRES working outbound email (enable SMTP above and verify with “Send test email” first). Every user needs an email address on their account." },
        { key: "otpLength", label: "OTP length (digits)", type: "number", default: 6, help: "4–8 digits. Default 6." },
        { key: "otpExpiryMinutes", label: "OTP expiry (minutes)", type: "number", default: 10, help: "How long a code stays valid. Default 10 minutes." },
        { key: "otpMaxAttempts", label: "Maximum OTP attempts", type: "number", default: 5, help: "Wrong codes before the account is temporarily locked (15 minutes) and the user is notified. Default 5." },
        { key: "otpMaxResends", label: "Maximum OTP resends", type: "number", default: 3, help: "How many times a user can ask for a new code per sign-in. Default 3." },
        { key: "otpRememberDays", label: "Remember me duration (days)", type: "number", default: 7, help: "How long a trusted device skips the verification code after the user ticks “Remember me”. Default 7 days. Password changes and admin force sign-out revoke trusted devices immediately." },
        { key: "budgetControlMode", label: "Cost control mode (company default)", type: "select", default: "Block", options: [
            { value: "Block", text: "Block — stop documents that exceed the budget" },
            { value: "Advisory", text: "Advisory — allow but notify the PM" },
            { value: "Track", text: "Track — record only, never block" },
          ], help: "How the budget gate treats money documents by default. Each project can override this (e.g. Track for cost-to-cost jobs) — set that on the project in the Project Hub (administrators only). A project with no budget is never blocked; its PM is alerted instead." },
        { key: "budgetWarnThresholdPct", label: "Budget warning threshold %", type: "number", default: 80, help: "The project manager gets a notification when a cost center passes this % of its allocation (fires once, when the line is crossed). Default 80%." },
        { key: "pushEnabled", label: "Enable desktop & mobile push notifications", type: "checkbox", default: false, help: "Sends browser/OS push notifications (via Firebase) for the same events that trigger emails — approvals, decisions, and alerts. REQUIRES the Firebase service-account file on the server; if it's missing this stays off. Each user opts in per browser when prompted." },
        { key: "upayEnabled", label: "Enable online payment links", type: "checkbox", default: false, help: "Adds an “Online payment link” action on approved client invoices. Stays OFF until the API token below is saved." },
        { key: "upayApiToken", label: "UPayments API token", type: "password", help: "From the UPayments merchant dashboard (API details). Sandbox testing token: jtest123. Leave blank to keep the current one. Stored securely; never shown back." },
        { key: "upayBaseUrl", label: "Gateway API base URL", type: "text", help: "Sandbox (testing): https://sandboxapi.upayments.com/api/v1 — switch to the production URL UPayments gives you when going live." },
        { key: "upayMultivendor", label: "Multivendor split (extraMerchantData)", type: "checkbox", default: false, help: "ON → the gateway itself splits every payment: your partner's fixed commission is deducted and the remainder is deposited straight to the company IBAN below. Requires the multivendor feature on the UPayments account." },
        { key: "upaySubMerchantIban", label: "Company (sub-merchant) IBAN", type: "text", help: "The bank account that receives the remainder of each payment, e.g. KW91KFHO...." },
        { key: "upayCommissionFixed", label: "Partner commission per transaction (KD)", type: "number", default: 0, help: "Fixed amount deducted per transaction for the main merchant (e.g. 0.150). The gateway's own fee is separate, per your UPayments contract." },
      ],
      singleActions: [{ label: "Send test email", icon: "fa-paper-plane", perm: "Settings.Edit", handler: sendTestEmail }],
    },

    // ===== Sales (Phase 2) =====
    items: {
      title: "Item Library", endpoint: "/items", perm: "Items",
      columns: [
        { key: "itemCode", label: "Code" }, { key: "name", label: "Name" }, { key: "category", label: "Category" },
        { key: "subcategory", label: "Subcategory" }, { key: "unit", label: "Unit" }, { key: "defaultRate", label: "Default rate", type: "money" }, { key: "isActive", label: "Active", type: "bool" },
      ],
      fields: [
        { key: "name", label: "Item name", type: "text", required: true },
        { key: "description", label: "Detailed description", type: "textarea" },
        { key: "category", label: "Category", type: "text" }, { key: "subcategory", label: "Subcategory", type: "text" },
        { key: "unit", label: "Unit of measure", type: "text" }, { key: "defaultRate", label: "Default rate (optional)", type: "number", default: 0 },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    clients: {
      // CRM master (2026-07-13): list stays generic; opening a record ("#clients/{id}") lands on the 360°
      // workspace (clients.js). Add/Edit use the multi-section form G.openClientForm.
      title: "Clients", endpoint: "/clients", perm: "Clients", custom: "clientWorkspace",
      columns: [
        { key: "clientCode", label: "Client Ref No" }, { key: "name", label: "Name" }, { key: "companyName", label: "Company" },
        { key: "type", label: "Type", map: { 1: "Individual", 2: "Company", 3: "Government", 4: "Semi-Gov", 5: "Non-Profit" } },
        { key: "status", label: "Status", type: "status", map: { 1: "Prospect", 2: "Active", 3: "Inactive", 4: "Blacklisted" } },
        { key: "city", label: "City" }, { key: "mobile", label: "Mobile" },
      ],
      rowActions: [{ icon: "fa-eye", title: "360° workspace", perm: "Clients.Read", handler: (row) => { location.hash = "#clients/" + row.id; } }],
      onCreate: (ctx, reload) => G.openClientForm(ctx, null, reload),
      editHandler: (row, ctx, reload) => G.openClientForm(ctx, row, reload),
    },
    inquiries: {
      title: "Inquiries", endpoint: "/inquiries", perm: "Inquiries",
      columns: [{ key: "inquiryNo", label: "No." }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "clientRefNo", label: "Client Ref" }, { key: "projectName", label: "Project" }, { key: "location", label: "Location" }, { key: "inquiryDate", label: "Date", type: "date" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "clientId", label: "Client", type: "select", required: true, optionsFrom: { endpoint: "/clients", value: "id", text: (c) => c.clientCode + " · " + c.name } },
        { key: "projectName", label: "Project name", type: "text", required: true }, { key: "location", label: "Location (area)", type: "text" },
        { key: "siteAddress", label: "Site / delivery address", type: "textarea", help: "Full delivery address — becomes the Ship-To on the quotation (and carries into the project when won)." },
        { key: "inquiryDate", label: "Inquiry date", type: "date" },
        { key: "assignedPmId", label: "Project manager", type: "select", optionsFrom: { endpoint: "/users", value: "id", text: "fullName" }, allowBlank: true },
        { key: "assignedSiteEngineerId", label: "Site engineer", type: "select", optionsFrom: { endpoint: "/users", value: "id", text: "fullName" }, allowBlank: true },
        { key: "status", label: "Status", type: "select", options: INQUIRY_STATUS, default: "New" },
      ],
    },
    "site-surveys": { title: "Site Surveys", endpoint: "/site-surveys", perm: "SiteSurveys", custom: "siteSurvey" },
    boq: {
      title: "Bill of Quantities", endpoint: "/boqs", perm: "Boq", workflow: true, modalSize: "modal-xl",
      columns: [{ key: "boqNo", label: "No." }, { key: "revision", label: "Rev" }, { key: "inquiryName", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "clientRefNo", label: "Client Ref" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-file-pdf", title: "Download PDF", perm: "Boq.Read", handler: (row, ctx) => G.openDocPdf("/boqs/" + row.id + "/pdf", ctx) },
        { icon: "fa-file-invoice-dollar", title: "Create quotation", perm: "Quotations.Create", handler: quotationFromBoq },
        { icon: "fa-code-branch", title: "Revise (new version)", perm: "Boq.Edit", handler: (row, ctx, reload) => reviseDoc(row, ctx, reload, "/boqs", "BOQ") },
        { icon: "fa-history", title: "Revision history", perm: "Boq.Read", handler: (row, ctx) => showRevisions(row, ctx, "/boqs") },
      ],
      fields: [
        { key: "inquiryId", label: "Inquiry", type: "select", required: true, optionsFrom: { endpoint: "/inquiries", value: "id", text: (i) => i.inquiryNo + " · " + i.projectName } },
        { key: "lines", label: "BOQ items (scope & quantities — pricing is done on the quotation)", type: "lines", noFooter: true, lineColumns: [
          { key: "description", label: "Item / Description", type: "item", fill: { unit: "unit" } }, { key: "unit", label: "Unit", type: "text", width: "110px" },
          { key: "quantity", label: "Qty", type: "number", width: "120px", calc: true },
        ] },
      ],
    },
    estimation: {
      title: "Estimation", endpoint: "/estimations", perm: "Estimation", modalSize: "modal-xl",
      rowActions: [
        { icon: "fa-file-pdf", title: "Download PDF", perm: "Estimation.Read", handler: (row, ctx) => G.openDocPdf("/estimations/" + row.id + "/pdf", ctx) },
        // Optional maker-checker: an approved estimation is the authoritative cost basis for the quotation.
        { icon: "fa-paper-plane", title: "Submit for approval", perm: "Estimation.Edit", show: (row) => row.status === "Draft" || row.status === "Returned",
          handler: async (row, ctx, reload) => { try { await ctx.api(`/estimations/${row.id}/submit`, { method: "POST" }); toast("Submitted — an approver can now confirm this estimate"); reload(); } catch (e) { toast(e.message, true); } } },
        { icon: "fa-check", title: "Approve estimate", perm: "Estimation.Approve", show: (row) => row.status === "Submitted",
          handler: async (row, ctx, reload) => { try { await ctx.api(`/estimations/${row.id}/approve`, { method: "POST" }); toast("Estimation approved — it is now the authoritative cost basis"); reload(); } catch (e) { toast(e.message, true); } } },
        { icon: "fa-rotate-left", title: "Return for changes", perm: "Estimation.Approve", show: (row) => row.status === "Submitted",
          handler: async (row, ctx, reload) => { try { await ctx.api(`/estimations/${row.id}/return`, { method: "POST" }); toast("Returned to the estimator for changes"); reload(); } catch (e) { toast(e.message, true); } } },
      ],
      columns: [{ key: "estimationNo", label: "No." }, { key: "boqNo", label: "BOQ" }, { key: "total", label: "Cost", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "boqId", label: "BOQ", type: "select", required: true, optionsFrom: { endpoint: "/boqs", value: "id", text: "boqNo" } },
        { key: "lines", label: "Cost breakdown", type: "lines", lineColumns: [
          { key: "costType", label: "Cost type", type: "select", options: COST_TYPE, width: "140px" }, { key: "description", label: "Item / Description", type: "item", fill: { rate: "unitCost" } },
          { key: "quantity", label: "Qty", type: "number", width: "100px", calc: true }, { key: "unitCost", label: "Unit cost", type: "number", width: "120px", calc: true },
          { key: "total", label: "Total", type: "computed", width: "130px", compute: (r) => (+r.quantity || 0) * (+r.unitCost || 0) },
        ] },
      ],
    },
    quotations: {
      title: "Quotations", endpoint: "/quotations", perm: "Quotations", workflow: true, modalSize: "modal-xl",
      afterOpen: (m, row, ctx) => { quotationBoqLoader(m, row, ctx); quotationRfqNotice(m, row, ctx); },
      filters: [F.status, F.client, F.createdBy, F.from, F.to],
      columns: [{ key: "quotationNo", label: "No." }, { key: "revision", label: "Rev" }, { key: "boqNo", label: "BOQ" }, { key: "projectName", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "clientRefNo", label: "Client Ref" }, { key: "grandTotal", label: "Total", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-file-pdf", title: "Download PDF", perm: "Quotations.Read", handler: (row, ctx) => G.openDocPdf("/quotations/" + row.id + "/pdf", ctx) },
        { icon: "fa-share-nodes", title: "Share externally (secure client link)", perm: "Quotations.Read", show: (row) => row.status === "Approved", handler: (row, ctx) => shareExternally(row, ctx, "Quotation", row.quotationNo) },
        { icon: "fa-calculator", title: "Cost sheet (landed cost & true margin)", perm: "Quotations.Read", handler: quotationCostSheet },
        { icon: "fa-right-left", title: "RFQ cost check (compare & apply)", perm: "Quotations.Read", show: (row) => !!row.projectId, handler: (row, ctx, reload) => quotationRfqCompare(row, ctx, reload) },
        { icon: "fa-code-branch", title: "Revise (new version)", perm: "Quotations.Edit", handler: (row, ctx, reload) => reviseDoc(row, ctx, reload, "/quotations", "quotation") },
        { icon: "fa-history", title: "Revision history", perm: "Quotations.Read", handler: (row, ctx) => showRevisions(row, ctx, "/quotations") },
        { icon: "fa-rotate-left", title: "Reverse approval (Super Admin — undo accidental approve)", perm: "Quotations.Approve", handler: reverseApproval },
      ],
      fields: [
        { key: "boqId", label: "BOQ", type: "select", required: true, optionsFrom: { endpoint: "/boqs", value: "id", text: "boqNo" } },
        { key: "discountType", label: "Discount type", type: "select", options: DISCOUNT_TYPE, default: "Fixed" },
        { key: "discountValue", label: "Discount value", type: "number", default: 0 },
        { key: "vatPct", label: "VAT %", type: "number", default: 0 },
        { key: "deliveryTerms", label: "Delivery terms", type: "datalist", optionsFrom: { endpoint: "/delivery-terms", value: "value", text: "value" }, help: "Pick from the list or type your own (e.g. Ex-Works, Delivered at Site, CIF, FOB)." },
        { key: "deliveryPeriod", label: "Delivery period", type: "datalist", optionsFrom: { endpoint: "/delivery-periods", value: "value", text: "value" }, help: "Pick from the list or type your own (e.g. Immediate, 30 Days, As Per Project Schedule)." },
        { key: "shipToAddress", label: "Ship to (delivery address)", type: "textarea", help: "Leave blank to use the inquiry's site address; edit to override the delivery address for this quotation." },
        { key: "terms", label: "Terms & conditions", type: "textarea" },
        { key: "lines", label: "Quotation items", type: "lines", summary: quotationProfitSummary, hiddenKeys: ["boqLineId"], lineColumns: [
          { key: "description", label: "Item / Description", type: "item", fill: { unit: "unit", rate: "rate" } }, { key: "unit", label: "Unit", type: "text", width: "80px" },
          { key: "quantity", label: "Qty", type: "number", width: "110px", calc: true },
          { key: "unitCost", label: "Unit cost", type: "number", width: "120px", calc: true }, { key: "rate", label: "Client rate", type: "number", width: "120px", calc: true },
          { key: "costSource", label: "Cost source", type: "select", width: "125px", options: [
            { value: "Manual", text: "Manual" }, { value: "Rfq", text: "RFQ based" }, { value: "Historical", text: "Historical" }, { value: "VendorContract", text: "Contract rate" }] },
          { key: "amount", label: "Amount", type: "computed", width: "115px", compute: (r) => (+r.quantity || 0) * (+r.rate || 0) },
          { key: "lineProfit", label: "Profit", type: "computed", width: "115px", noTotal: true, compute: (r) => ((+r.rate || 0) - (+r.unitCost || 0)) * (+r.quantity || 0) },
        ] },
      ],
    },

    custody: {
      title: "Custody", endpoint: "/custody-assignments", perm: "Custody", custom: "custody",
    },

    delegations: {
      // Personal feature: everyone may cover their own approvals during leave — no permission module.
      // Server-side row security keeps non-admins on their own delegations; the engine enforces the
      // module scope and the ≤3-month window.
      title: "Delegations", endpoint: "/delegations", createPerm: "*", noEdit: true, noDelete: true,
      columns: [
        { key: "fromUserName", label: "Delegated by" }, { key: "toUserName", label: "Covered by" },
        { key: "fromDate", label: "From", type: "date" }, { key: "toDate", label: "To", type: "date" },
        { key: "module", label: "Scope" }, { key: "isLive", label: "Live now", type: "bool" },
      ],
      rowActions: [
        { icon: "fa-ban", title: "End this delegation now", show: (row) => row.isActive,
          handler: async (row, ctx, reload) => { if (!confirm("End this delegation immediately?")) return; try { await ctx.api(`/delegations/${row.id}/deactivate`, { method: "POST" }); toast("Delegation ended"); reload(); } catch (e) { toast(e.message, true); } } },
      ],
      fields: [
        { key: "toUserId", label: "Who covers my approvals?", type: "select", required: true, optionsFrom: PEOPLE_OPT },
        { key: "fromDate", label: "From", type: "date", required: true },
        { key: "toDate", label: "To", type: "date", required: true, help: "Maximum 3 months — renew if needed." },
        { key: "module", label: "Scope (document type)", type: "select", allowBlank: true, options: DOC_TYPES, help: "Leave blank to cover ALL approval types, or limit the hand-over to one document type." },
      ],
    },

    // BI R4: admin-managed scheduled report emails (server enforces Reports.FullControl; runs company-wide scope).
    "report-schedules": {
      title: "Scheduled Reports", endpoint: "/report-schedules", perm: "Reports",
      columns: [
        { key: "reportTitle", label: "Report" }, { key: "frequency", label: "Frequency" },
        { key: "recipients", label: "Recipients" }, { key: "format", label: "Format" },
        { key: "isActive", label: "Active", type: "bool" },
        { key: "nextRunUtc", label: "Next run", type: "date" }, { key: "lastRunUtc", label: "Last run", type: "date" },
        { key: "lastResult", label: "Last result" },
      ],
      rowActions: [
        { icon: "fa-paper-plane", title: "Send now", perm: "Reports.FullControl",
          handler: async (row, ctx, reload) => { try { const r = await ctx.api(`/report-schedules/${row.id}/run`, { method: "POST" }); toast(r.result); reload(); } catch (e) { toast(e.message, true); } } },
      ],
      fields: [
        { key: "reportKey", label: "Report", type: "select", required: true, optionsFrom: { endpoint: "/reports", value: "key", text: (r) => r.group + " — " + r.title } },
        { key: "frequency", label: "How often?", type: "select", required: true, default: "Weekly", options: [
          { value: "Daily", text: "Daily (every morning)" }, { value: "Weekly", text: "Weekly" },
          { value: "Monthly", text: "Monthly" }, { value: "Quarterly", text: "Quarterly" }] },
        { key: "recipients", label: "Recipients (emails, comma-separated)", type: "text", required: true, help: "Scheduled reports contain company-wide data — send to management only." },
        { key: "format", label: "Attachment format", type: "select", default: "xlsx", options: [{ value: "xlsx", text: "Excel (.xlsx)" }, { value: "pdf", text: "PDF" }] },
        { key: "projectId", label: "Project filter (optional)", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "status", label: "Status filter (optional)", type: "select", allowBlank: true, options: DOC_STATUS },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },

    // Mobile App M1: release channel for the phone app — the anonymous /api/mobile/v1/version gate reads the
    // newest ACTIVE row per platform. Publish the build to the store/track FIRST, then update the row here.
    "mobile-app-versions": {
      title: "Mobile App Versions", endpoint: "/mobile-app-versions", perm: "Settings",
      columns: [
        { key: "platform", label: "Platform" }, { key: "latestVersion", label: "Latest" },
        { key: "minSupportedVersion", label: "Min supported" }, { key: "forceUpdate", label: "Force update", type: "bool" },
        { key: "isActive", label: "Active", type: "bool" }, { key: "publishedAtUtc", label: "Published", type: "date" },
      ],
      fields: [
        { key: "platform", label: "Platform", type: "select", required: true, options: [
          { value: "android", text: "Android" }, { value: "ios", text: "iOS (iPhone/iPad)" }] },
        { key: "latestVersion", label: "Latest version (e.g. 1.2.0)", type: "text", required: true },
        { key: "minSupportedVersion", label: "Minimum supported version", type: "text", required: true, help: "Phones on an OLDER version than this are blocked until they update." },
        { key: "forceUpdate", label: "Force update (block anything below the latest)", type: "checkbox", default: false },
        { key: "storeUrl", label: "Download / store link", type: "text" },
        { key: "releaseNotes", label: "Release notes (English)", type: "textarea" },
        { key: "releaseNotesAr", label: "Release notes (Arabic)", type: "textarea" },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    // Mobile App M1: who is signed in on which phone; force sign-out kills the device's sessions,
    // Remember-Me trust and push registration in one action.
    "mobile-devices": {
      title: "Mobile Devices", endpoint: "/mobile-devices", perm: "Users", readOnly: true, pageSize: 50,
      columns: [
        { key: "userName", label: "User" }, { key: "platform", label: "Platform" },
        { key: "model", label: "Device" }, { key: "osVersion", label: "OS" }, { key: "appVersion", label: "App" },
        { key: "hasPush", label: "Push", type: "bool" }, { key: "lastSeenUtc", label: "Last seen", type: "date" },
        { key: "status", label: "Status" },
      ],
      rowActions: [
        { icon: "fa-ban", title: "Force sign-out (revoke device)", perm: "Users.Edit",
          handler: async (row, ctx, reload) => {
            if (row.status === "Revoked") { toast("Already revoked"); return; }
            if (!confirm(`Force sign-out ${row.userName}'s ${row.model || row.platform}? The phone will need a fresh login (and OTP) to reconnect.`)) return;
            try { await ctx.api(`/mobile-devices/${row.id}/revoke`, { method: "POST" }); toast("Device revoked"); reload(); } catch (e) { toast(e.message, true); }
          } },
      ],
    },

    "delivery-terms": {
      title: "Delivery Terms", endpoint: "/delivery-terms", perm: "Quotations",
      columns: [{ key: "value", label: "Delivery term" }, { key: "sortOrder", label: "Order" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "value", label: "Delivery term", type: "text", required: true }, { key: "sortOrder", label: "Sort order", type: "number", default: 0 }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },
    "delivery-periods": {
      title: "Delivery Periods", endpoint: "/delivery-periods", perm: "Quotations",
      columns: [{ key: "value", label: "Delivery period" }, { key: "sortOrder", label: "Order" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "value", label: "Delivery period", type: "text", required: true }, { key: "sortOrder", label: "Sort order", type: "number", default: 0 }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },

    // ===== Projects & Financial Spine (Phase 3) =====
    projects: { title: "Projects", custom: "projects", perm: "Projects" },
    budgets: { title: "Budgets", custom: "projects", perm: "Budgets" },
    "cost-codes": {
      title: "Cost Codes (WBS)", endpoint: "/cost-codes", perm: "Wbs",
      columns: [{ key: "code", label: "Code" }, { key: "name", label: "Name" }, { key: "projectId", label: "Project" }, { key: "isTemplate", label: "Template", type: "bool" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, allowBlank: true, help: "Leave blank for a reusable template" },
        { key: "code", label: "Code", type: "text", required: true }, { key: "name", label: "Name", type: "text", required: true }, { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    "change-orders": {
      title: "Change Orders", endpoint: "/change-orders", perm: "ChangeOrders", workflow: true, modalSize: "modal-xl",
      rowActions: [{ icon: "fa-file-pdf", title: "Variation order PDF", perm: "ChangeOrders.Read", handler: (row, ctx) => G.openDocPdf("/change-orders/" + row.id + "/pdf", ctx) }],
      columns: [{ key: "changeOrderNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "title", label: "Title" }, { key: "type", label: "Type" }, { key: "contractValueDelta", label: "Contract Δ", type: "money" }, { key: "budgetDelta", label: "Budget Δ", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "title", label: "Title", type: "text", required: true },
        { key: "type", label: "Type", type: "select", options: [{ value: "Client", text: "Client (adjusts contract)" }, { value: "Internal", text: "Internal (budget only)" }], default: "Client" },
        { key: "contractValueDelta", label: "Contract value change (KD)", type: "number", default: 0 },
        { key: "timeImpactDays", label: "Time impact (days)", type: "number", default: 0 },
        { key: "clientReference", label: "Client reference", type: "text" },
        { key: "reason", label: "Reason", type: "textarea" },
        { key: "lines", label: "Budget adjustments (per cost code)", type: "lines", lineColumns: [
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "220px" },
          { key: "costType", label: "Type", type: "select", options: COST_TYPE, width: "130px" },
          { key: "description", label: "Item / Description", type: "item", fill: {} },
          { key: "amount", label: "Amount", type: "number", width: "120px", sum: true },
        ] },
      ],
    },
    progress: {
      title: "Progress Updates", endpoint: "/progress-updates", perm: "Progress",
      rowActions: [{ icon: "fa-file-pdf", title: "Progress report PDF", perm: "Progress.Read", handler: (row, ctx) => G.openDocPdf("/progress-updates/" + row.id + "/pdf", ctx) }],
      columns: [{ key: "progressNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "asOfDate", label: "As of", type: "date" }, { key: "physicalPct", label: "Physical %" }, { key: "financialPct", label: "Financial %" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "asOfDate", label: "As of date", type: "date" },
        { key: "physicalPct", label: "Physical progress %", type: "number", default: 0 }, { key: "financialPct", label: "Financial progress %", type: "number", default: 0 },
        { key: "plannedValue", label: "Planned value (PV)", type: "number", default: 0 }, { key: "earnedValue", label: "Earned value (EV)", type: "number", default: 0 }, { key: "actualCost", label: "Actual cost (AC)", type: "number", default: 0 },
        { key: "notes", label: "Notes", type: "textarea" },
      ],
    },
    milestones: {
      title: "Milestones", endpoint: "/milestones", perm: "Milestones",
      columns: [{ key: "name", label: "Milestone" }, { key: "projectName", label: "Project" }, { key: "plannedDate", label: "Planned", type: "date" }, { key: "actualDate", label: "Actual", type: "date" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "name", label: "Milestone", type: "text", required: true },
        { key: "plannedDate", label: "Planned date", type: "date" }, { key: "actualDate", label: "Actual date", type: "date" },
        { key: "weightage", label: "Weightage", type: "number", default: 0 },
        { key: "status", label: "Status", type: "select", options: [{ value: "Pending", text: "Pending" }, { value: "InProgress", text: "In Progress" }, { value: "Achieved", text: "Achieved" }, { value: "Missed", text: "Missed" }], default: "Pending" },
      ],
    },

    // ===== Procurement & Inventory (Phase 4) =====
    vendors: {
      title: "Vendors", endpoint: "/vendors", perm: "Vendors",
      columns: [{ key: "vendorCode", label: "Code" }, { key: "name", label: "Name" }, { key: "contactPerson", label: "Contact" }, { key: "mobile", label: "Mobile" }, { key: "category", label: "Category" }, { key: "isActive", label: "Active", type: "bool" }],
      rowActions: [
        { icon: "fa-chart-line", title: "Performance scorecard", perm: "Vendors.Read", handler: (row, ctx) => vendorScorecard(row, ctx) },
      ],
      fields: [
        { key: "name", label: "Vendor name", type: "text", required: true }, { key: "contactPerson", label: "Contact person", type: "text" },
        { key: "email", label: "Email", type: "text" }, { key: "mobile", label: "Mobile", type: "text" }, { key: "category", label: "Category", type: "text" },
        { key: "taxNumber", label: "Tax number", type: "text" }, { key: "address", label: "Address", type: "textarea" },
        { key: "rating", label: "Rating (0-5)", type: "number", default: 0 }, { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    materials: {
      title: "Materials", endpoint: "/materials", perm: "Inventory",
      columns: [{ key: "materialCode", label: "Code" }, { key: "name", label: "Name" }, { key: "unit", label: "Unit" }, { key: "category", label: "Category" }, { key: "standardCost", label: "Std cost", type: "money" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [
        { key: "name", label: "Material name", type: "text", required: true }, { key: "unit", label: "Unit", type: "text" }, { key: "category", label: "Category", type: "text" },
        { key: "minStockLevel", label: "Min stock level", type: "number", default: 0 }, { key: "standardCost", label: "Standard cost", type: "number", default: 0 }, { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    warehouses: {
      title: "Warehouses", endpoint: "/warehouses", perm: "Inventory",
      columns: [{ key: "code", label: "Code" }, { key: "name", label: "Name" }, { key: "location", label: "Location" }, { key: "isSite", label: "Site", type: "bool" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [
        { key: "name", label: "Warehouse name", type: "text", required: true }, { key: "location", label: "Location", type: "text" }, { key: "isSite", label: "Site store", type: "checkbox" },
        { key: "projectId", label: "Project (for site stores)", type: "select", optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, allowBlank: true },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    "material-requests": {
      title: "Material Requests", endpoint: "/material-requests", perm: "Procurement", workflow: true, modalSize: "modal-xl",
      rowActions: [{ icon: "fa-file-pdf", title: "Download PDF", perm: "Procurement.Read", handler: (row, ctx) => G.openDocPdf("/material-requests/" + row.id + "/pdf", ctx) }],
      columns: [{ key: "mrNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "requestedByName", label: "Requested by" }, { key: "requiredDate", label: "Required", type: "date" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "requiredDate", label: "Required date", type: "date" },
        { key: "lines", label: "Requested items", type: "lines", lineColumns: [
          { key: "materialId", label: "Material", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/materials", value: "id", text: (m) => m.materialCode + " · " + m.name }, width: "200px" },
          { key: "description", label: "Item / Description", type: "item", fill: { unit: "unit" } }, { key: "quantity", label: "Qty", type: "number", width: "90px" }, { key: "unit", label: "Unit", type: "text", width: "80px" },
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "180px" },
        ] },
      ],
    },
    "purchase-orders": {
      title: "Purchase Orders", endpoint: "/purchase-orders", perm: "Procurement", workflow: true, modalSize: "modal-xl",
      filters: [F.status, F.project, F.vendor, F.createdBy, F.from, F.to],
      columns: [{ key: "poNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "vendorName", label: "Vendor" }, { key: "total", label: "Total", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-file-pdf", title: "Download PDF", perm: "Procurement.Read", handler: (row, ctx) => G.openDocPdf("/purchase-orders/" + row.id + "/pdf", ctx) },
        { icon: "fa-share-nodes", title: "Share externally (secure vendor link)", perm: "Procurement.Read", show: (row) => row.status === "Approved", handler: (row, ctx) => shareExternally(row, ctx, "PurchaseOrder", row.poNo) },
        { icon: "fa-truck", title: "Receive goods", perm: "Procurement.Create", handler: receivePo },
        { icon: "fa-file-invoice-dollar", title: "Create invoice", perm: "Procurement.Create", handler: invoiceFromPo },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, onChange: projectSiteAddressHint("deliveryLocation") },
        { key: "vendorId", label: "Vendor", type: "select", required: true, optionsFrom: { endpoint: "/vendors", value: "id", text: (v) => v.vendorCode + " · " + v.name } },
        { key: "commitmentType", label: "Type", type: "select", options: [{ value: "PurchaseOrder", text: "Purchase Order" }, { value: "Subcontract", text: "Subcontract" }], default: "PurchaseOrder" },
        { key: "materialRequestId", label: "Material request (requisition trail)", type: "select", allowBlank: true, optionsFrom: { endpoint: "/material-requests", value: "id", text: (m) => m.mrNo + " · " + (m.projectName || ""), filter: (m) => m.status === "Approved" }, help: "Optional below the direct-purchase limit; REQUIRED above it (unless the PO was awarded from an RFQ)." },
        { key: "vatPct", label: "VAT %", type: "number", default: 0 },
        { key: "deliveryTerms", label: "Delivery terms", type: "datalist", optionsFrom: { endpoint: "/delivery-terms", value: "value", text: "value" }, help: "Pick from the list or type your own (e.g. Delivered at Site, Ex-Works, CIF, FOB)." },
        { key: "deliveryLocation", label: "Delivery location", type: "textarea", help: "Where the vendor delivers. Leave blank to use the project's site address; edit to override for this PO." },
        { key: "lines", label: "Order items", type: "lines", lineColumns: [
          { key: "description", label: "Item / Description", type: "item", fill: { rate: "unitPrice" } }, { key: "quantity", label: "Qty", type: "number", width: "90px", calc: true }, { key: "unitPrice", label: "Unit price", type: "number", width: "110px", calc: true },
          { key: "amount", label: "Amount", type: "computed", width: "120px", compute: (r) => (+r.quantity || 0) * (+r.unitPrice || 0) },
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "180px" },
          { key: "costType", label: "Type", type: "select", options: COST_TYPE, width: "120px" },
        ] },
      ],
    },
    "vendor-invoices": {
      title: "Vendor Invoices", endpoint: "/vendor-invoices", perm: "Procurement", workflow: true, modalSize: "modal-xl",
      filters: [F.status, F.project, F.createdBy, F.from, F.to],
      columns: [{ key: "vendorInvNo", label: "No." }, { key: "poNo", label: "PO" }, { key: "vendorName", label: "Vendor" }, { key: "projectName", label: "Project" }, { key: "total", label: "Total", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-ban", title: "Void (reverse its cost; blocked while payments exist)", perm: "Procurement.Approve", show: (row) => row.status === "Approved",
          handler: (row, ctx, reload) => voidDoc("/vendor-invoices", "vendor invoice", row, ctx, reload) },
      ],
      fields: [
        { key: "purchaseOrderId", label: "Purchase order", type: "select", required: true, optionsFrom: { endpoint: "/purchase-orders", value: "id", text: (p) => p.poNo + " · " + (p.vendorName || "") } },
        { key: "invoiceDate", label: "Invoice date", type: "date" }, { key: "vatPct", label: "VAT %", type: "number", default: 0 },
        { key: "lines", label: "Invoice items", type: "lines", lineColumns: [
          { key: "description", label: "Description", type: "text" }, { key: "quantity", label: "Qty", type: "number", width: "90px", calc: true }, { key: "unitPrice", label: "Unit price", type: "number", width: "110px", calc: true },
          { key: "amount", label: "Amount", type: "computed", width: "120px", compute: (r) => (+r.quantity || 0) * (+r.unitPrice || 0) },
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "180px" },
          { key: "costType", label: "Type", type: "select", options: COST_TYPE, width: "120px" },
        ] },
      ],
    },
    "vendor-payments": {
      title: "Vendor Payments", endpoint: "/vendor-payments", perm: "Procurement", workflow: true,
      filters: [F.status, F.project, F.createdBy, F.from, F.to],
      columns: [{ key: "paymentNo", label: "No." }, { key: "vendorInvNo", label: "Invoice" }, { key: "amount", label: "Amount", type: "money" }, { key: "method", label: "Method" }, { key: "paidDate", label: "Paid", type: "date" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "vendorInvoiceId", label: "Vendor invoice", type: "select", required: true, optionsFrom: { endpoint: "/vendor-invoices", value: "id", text: (v) => v.vendorInvNo + " (" + v.total + " KD)" } },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 },
        { key: "method", label: "Method", type: "select", options: [{ value: "Bank Transfer", text: "Bank Transfer" }, { value: "Cheque", text: "Cheque" }, { value: "Cash", text: "Cash" }], default: "Bank Transfer" },
        { key: "paidDate", label: "Paid date", type: "date" },
      ],
    },
    "goods-receipts": {
      title: "Goods Receipts", endpoint: "/goods-receipts", perm: "Procurement", readOnly: true,
      columns: [{ key: "grnNo", label: "No." }, { key: "poNo", label: "PO" }, { key: "projectName", label: "Project" }, { key: "receivedDate", label: "Received", type: "date" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        // Maker-checker (Phase 3): a receipt is recorded, then a SECOND person confirms it — only then does
        // stock enter the store and the received quantity become invoiceable (real 3-way match).
        { icon: "fa-check", title: "Confirm receipt (approve)", perm: "Procurement.Approve", show: (row) => row.status === "Submitted" || row.status === "UnderReview",
          handler: async (row, ctx, reload) => { try { await ctx.api(`/goods-receipts/${row.id}/approve`, { method: "POST" }); toast("Receipt confirmed — stock posted, quantities now invoiceable"); reload(); } catch (e) { toast(e.message, true); } } },
        { icon: "fa-times", title: "Reject receipt", perm: "Procurement.Approve", show: (row) => row.status === "Submitted" || row.status === "UnderReview",
          handler: async (row, ctx, reload) => { try { await ctx.api(`/goods-receipts/${row.id}/reject`, { method: "POST" }); toast("Receipt rejected"); reload(); } catch (e) { toast(e.message, true); } } },
      ],
    },
    stock: {
      title: "Stock On Hand", endpoint: "/stock", perm: "Inventory", readOnly: true,
      columns: [{ key: "materialName", label: "Material" }, { key: "warehouseName", label: "Warehouse" }, { key: "onHand", label: "On hand" }],
    },
    "low-stock": {
      title: "Low Stock Alerts", endpoint: "/stock/low-stock", perm: "Inventory", readOnly: true,
      columns: [{ key: "materialCode", label: "Code" }, { key: "materialName", label: "Material" }, { key: "onHand", label: "On hand" }, { key: "minStock", label: "Reorder level" }, { key: "shortBy", label: "Short by" }, { key: "unit", label: "Unit" }],
    },
    "stock-transfers": {
      title: "Stock Transfers", endpoint: "/stock-transfers", perm: "Inventory",
      columns: [{ key: "transferNo", label: "No." }, { key: "fromWarehouseName", label: "From" }, { key: "toWarehouseName", label: "To" }, { key: "materialName", label: "Material" }, { key: "quantity", label: "Qty" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [{ icon: "fa-truck-loading", title: "Post (move the stock)", perm: "Inventory.Approve", handler: postTransfer }],
      fields: [
        { key: "fromWarehouseId", label: "From warehouse", type: "select", required: true, optionsFrom: { endpoint: "/warehouses", value: "id", text: (w) => w.code + " · " + w.name } },
        { key: "toWarehouseId", label: "To warehouse", type: "select", required: true, optionsFrom: { endpoint: "/warehouses", value: "id", text: (w) => w.code + " · " + w.name } },
        { key: "materialId", label: "Material", type: "select", required: true, optionsFrom: { endpoint: "/materials", value: "id", text: (m) => m.materialCode + " · " + m.name } },
        { key: "quantity", label: "Quantity", type: "number", default: 0 },
        { key: "transferDate", label: "Transfer date", type: "date" },
      ],
    },
    consumption: {
      title: "Material Consumption", endpoint: "/consumption", perm: "Inventory",
      columns: [{ key: "projectName", label: "Project" }, { key: "materialName", label: "Material" }, { key: "quantity", label: "Qty" }, { key: "amount", label: "Amount", type: "money" }, { key: "costCodeName", label: "Cost code" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [{ icon: "fa-check", title: "Approve → post Actual", perm: "Inventory.Approve", handler: approveConsumption }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "materialId", label: "Material", type: "select", required: true, optionsFrom: { endpoint: "/materials", value: "id", text: (m) => m.materialCode + " · " + m.name } },
        { key: "warehouseId", label: "Warehouse", type: "select", required: true, optionsFrom: { endpoint: "/warehouses", value: "id", text: (w) => w.code + " · " + w.name } },
        { key: "quantity", label: "Quantity", type: "number", default: 0 }, { key: "unitCost", label: "Unit cost", type: "number", default: 0 },
        { key: "costCodeId", label: "Cost code", type: "select", required: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name } },
        { key: "consumedDate", label: "Consumed date", type: "date" },
      ],
    },

    // ===== Expenses & Billing (Phase 5) =====
    expenses: {
      title: "Expenses", endpoint: "/expenses", perm: "Expenses", workflow: true,
      filters: [F.status, F.project, F.createdBy, F.from, F.to],
      columns: [{ key: "expenseNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "categoryName", label: "Category" }, { key: "costCodeName", label: "Cost code" }, { key: "amount", label: "Amount", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-ban", title: "Void (reverse the cost out of the ledger)", perm: "Expenses.Approve", show: (row) => row.status === "Approved",
          handler: (row, ctx, reload) => voidDoc("/expenses", "expense", row, ctx, reload) },
      ],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "categoryId", label: "Category", type: "select", optionsFrom: { endpoint: "/expense-categories", value: "id", text: "name" }, allowBlank: true },
        { key: "costCodeId", label: "Cost code", type: "select", required: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name } },
        { key: "costType", label: "Cost type", type: "select", options: COST_TYPE, default: "Other" },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 }, { key: "expenseDate", label: "Date", type: "date" },
      ],
    },
    "expense-categories": {
      title: "Expense Categories", endpoint: "/expense-categories", perm: "Expenses",
      columns: [{ key: "name", label: "Name" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "name", label: "Name", type: "text", required: true }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },
    invoices: {
      title: "Client Invoices", endpoint: "/invoices", perm: "Billing", workflow: true, modalSize: "modal-xl",
      filters: [F.status, F.project, F.client, F.createdBy, F.from, F.to],
      rowActions: [
        { icon: "fa-file-pdf", title: "Payment certificate PDF", perm: "Billing.Read", handler: (row, ctx) => G.openDocPdf("/invoices/" + row.id + "/pdf", ctx) },
        { icon: "fa-share-nodes", title: "Share externally (secure client link)", perm: "Billing.Read", show: (row) => row.status === "Approved", handler: (row, ctx) => shareExternally(row, ctx, "Invoice", row.invoiceNo) },
        { icon: "fa-hand-holding-dollar", title: "Record payment against this invoice", perm: "Payments.Create", show: (row) => row.status === "Approved" && row.outstanding > 0.001, handler: (row, ctx, reload) => recordPayment(row, ctx, reload) },
        { icon: "fa-link", title: "Online payment link (KNET / card)", perm: "Payments.Create", show: (row) => row.status === "Approved" && row.outstanding > 0.001, handler: (row, ctx, reload) => paymentLinkDialog(row, ctx, reload) },
        { icon: "fa-rotate-left", title: "Reverse approval (Super Admin — undo accidental approve)", perm: "Billing.Approve", show: (row) => row.status === "Approved", handler: reverseInvoiceApproval },
        { icon: "fa-clock-rotate-left", title: "History", perm: "Audit.Read", handler: (row, ctx) => recordHistory("Invoice", row.id, ctx) },
      ],
      columns: [{ key: "invoiceNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "clientRefNo", label: "Client Ref" }, { key: "billingType", label: "Type" }, { key: "grandTotal", label: "Total", type: "money" }, { key: "netPayable", label: "Net payable", type: "money" }, { key: "paid", label: "Paid", type: "money" }, { key: "outstanding", label: "Outstanding", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, onChange: fillInvoiceFromQuotation, help: "Line items load automatically from this project's approved quotation — you just enter this period's % complete." },
        { key: "billingType", label: "Billing type", type: "select", required: true, allowBlank: true, options: [{ value: "Advance", text: "Advance" }, { value: "Progress", text: "Progress" }, { value: "Final", text: "Final" }], help: "Advance / Progress are interim bills. Final closes billing on this project — it blocks further invoices until reversed, and prompts you to release retention." },
        { key: "invoiceDate", label: "Invoice date", type: "date", default: new Date().toISOString().slice(0, 10) },
        { key: "retentionPct", label: "Retention %", type: "number", default: 0 }, { key: "vatPct", label: "VAT %", type: "number", default: 0 },
        { key: "autoAdvanceRecovery", label: "Auto-recover advance (use each advance's recovery %)", type: "checkbox", default: true, onChange: (val, form) => { const cb = form.querySelector("#fld_autoAdvanceRecovery"); const amt = form.querySelector("#fld_advanceRecoveredThisPeriod"); if (cb && amt) { amt.disabled = cb.checked; if (cb.checked) amt.value = ""; } } },
        { key: "advanceRecoveredThisPeriod", label: "Advance recovered (KD)", type: "number", default: 0, help: "Filled automatically from the advance recovery % when auto-recover is on; turn that off to enter a manual amount." },
        { key: "lines", label: "Schedule of values (progress billing)", type: "lines", lineColumns: [
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "170px" },
          { key: "description", label: "Description", type: "text" },
          { key: "scheduledValue", label: "Sched. value", type: "number", width: "120px", calc: true },
          { key: "previousPct", label: "Prev %", type: "number", width: "85px", calc: true },
          { key: "percentComplete", label: "% Complete", type: "number", width: "100px", calc: true },
          { key: "amountThisPeriod", label: "This period", type: "computed", width: "120px", compute: (r) => (+r.scheduledValue || 0) * ((+r.percentComplete || 0) - (+r.previousPct || 0)) / 100 },
        ] },
      ],
    },
    payments: {
      title: "Client Payments", endpoint: "/payments", perm: "Payments", workflow: true,
      filters: [F.status, F.project, F.client, F.createdBy, F.from, F.to],
      columns: [{ key: "paymentNo", label: "No." }, { key: "invoiceNo", label: "Invoice" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "amount", label: "Amount", type: "money" }, { key: "method", label: "Method" }, { key: "receivedDate", label: "Received", type: "date" }, { key: "status", label: "Status", type: "status", map: { Approved: "Received" } }],
      fields: [
        { key: "invoiceId", label: "Invoice", type: "select", required: true, optionsFrom: { endpoint: "/invoices", value: "id", text: (v) => v.invoiceNo + " · outstanding " + G.fmtNum(v.outstanding) + " KD", filter: (v) => v.status === "Approved" && v.outstanding > 0.001 } },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 },
        { key: "method", label: "Method", type: "select", options: [{ value: "Bank Transfer", text: "Bank Transfer" }, { value: "Cheque", text: "Cheque" }, { value: "Cash", text: "Cash" }], default: "Bank Transfer" },
        { key: "receivedDate", label: "Received date", type: "date" }, { key: "reference", label: "Reference", type: "text" },
      ],
    },
    "retention-releases": {
      title: "Retention Releases", endpoint: "/retention-releases", perm: "Payments", workflow: true,
      columns: [{ key: "releaseNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "amount", label: "Amount", type: "money" }, { key: "releasedDate", label: "Released", type: "date" }, { key: "status", label: "Status", type: "status", map: { Approved: "Released" } }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 }, { key: "releasedDate", label: "Released date", type: "date" },
      ],
    },
    advances: {
      title: "Advance Payments", endpoint: "/advances", perm: "Payments", workflow: true,
      columns: [{ key: "advanceNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "amount", label: "Amount", type: "money" }, { key: "recoveryPct", label: "Recovery %" }, { key: "recoveredToDate", label: "Recovered", type: "money" }, { key: "status", label: "Status", type: "status", map: { Approved: "Received" } }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 }, { key: "recoveryPct", label: "Recovery % per invoice", type: "number", default: 0 }, { key: "receivedDate", label: "Received date", type: "date" },
      ],
    },

    // ===== Heavy Machinery & Equipment (Phase 6) =====
    equipment: {
      title: "Equipment", endpoint: "/equipment", perm: "Equipment",
      columns: [{ key: "equipmentCode", label: "Code" }, { key: "name", label: "Name" }, { key: "categoryName", label: "Category" }, { key: "brand", label: "Brand" }, { key: "hourlyRate", label: "Rate/h", type: "money" }, { key: "ownershipType", label: "Ownership" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [{ icon: "fa-clock", title: "Cost from logged hours", perm: "Equipment.Create", handler: (row, ctx) => equipCostFromHours(row, ctx) }],
      fields: [
        { key: "name", label: "Equipment name", type: "text", required: true },
        { key: "categoryId", label: "Category", type: "select", required: true, optionsFrom: { endpoint: "/equipment-categories", value: "id", text: "name" } },
        { key: "assetNo", label: "Asset no.", type: "text" }, { key: "serialNo", label: "Serial no.", type: "text" }, { key: "registrationNo", label: "Registration no.", type: "text" },
        { key: "brand", label: "Brand", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "year", label: "Year", type: "number" },
        { key: "purchaseDate", label: "Purchase date", type: "date" }, { key: "purchaseCost", label: "Purchase cost", type: "number", default: 0 }, { key: "currentValue", label: "Current value", type: "number", default: 0 },
        { key: "hourlyRate", label: "Hourly rate (for utilization costing)", type: "number", default: 0 },
        { key: "ownershipType", label: "Ownership", type: "select", options: [{ value: "Owned", text: "Owned" }, { value: "Rented", text: "Rented" }, { value: "Leased", text: "Leased" }], default: "Owned" },
        { key: "supplierVendorId", label: "Supplier (rented/leased)", type: "select", optionsFrom: { endpoint: "/vendors", value: "id", text: (v) => v.vendorCode + " · " + v.name }, allowBlank: true },
        { key: "status", label: "Status", type: "select", options: [{ value: "Available", text: "Available" }, { value: "Assigned", text: "Assigned" }, { value: "UnderMaintenance", text: "Under Maintenance" }, { value: "OutOfService", text: "Out of Service" }, { value: "Sold", text: "Sold" }, { value: "Retired", text: "Retired" }], default: "Available" },
      ],
    },
    "equipment-categories": {
      title: "Equipment Categories", endpoint: "/equipment-categories", perm: "Equipment",
      columns: [{ key: "name", label: "Name" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [{ key: "name", label: "Name", type: "text", required: true }, { key: "isActive", label: "Active", type: "checkbox", default: true }],
    },
    allocations: {
      title: "Equipment Allocations", endpoint: "/equipment-allocations", perm: "Equipment",
      columns: [{ key: "equipmentName", label: "Equipment" }, { key: "projectName", label: "Project" }, { key: "operatorName", label: "Operator" }, { key: "allocationDate", label: "From", type: "date" }, { key: "expectedReturnDate", label: "Expected return", type: "date" }, { key: "actualReturnDate", label: "Returned", type: "date" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [{ icon: "fa-rotate-left", title: "Return", perm: "Equipment.Edit", handler: returnAllocation }],
      fields: [
        { key: "equipmentId", label: "Equipment", type: "select", required: true, optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name } },
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "operatorUserId", label: "Operator", type: "select", optionsFrom: { endpoint: "/users", value: "id", text: "fullName" }, allowBlank: true },
        { key: "allocationDate", label: "Allocation date", type: "date" }, { key: "expectedReturnDate", label: "Expected return", type: "date" },
        { key: "rentalRate", label: "Rental rate", type: "number", default: 0 }, { key: "allowOverlap", label: "Allow overlap (double-book)", type: "checkbox", default: false },
      ],
    },
    utilization: {
      title: "Equipment Utilization", endpoint: "/equipment-utilization", perm: "Equipment",
      columns: [{ key: "equipmentName", label: "Equipment" }, { key: "logDate", label: "Date", type: "date" }, { key: "workingHours", label: "Working" }, { key: "idleHours", label: "Idle" }, { key: "downtimeHours", label: "Downtime" }, { key: "utilizationPct", label: "Utilization %" }],
      fields: [
        { key: "equipmentId", label: "Equipment", type: "select", required: true, optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name } },
        { key: "projectId", label: "Project", type: "select", optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, allowBlank: true },
        { key: "logDate", label: "Log date", type: "date" },
        { key: "workingHours", label: "Working hours", type: "number", default: 0 }, { key: "idleHours", label: "Idle hours", type: "number", default: 0 },
        { key: "downtimeHours", label: "Downtime hours", type: "number", default: 0 }, { key: "breakdownHours", label: "Breakdown hours", type: "number", default: 0 },
        { key: "operatorUserId", label: "Operator", type: "select", optionsFrom: { endpoint: "/users", value: "id", text: "fullName" }, allowBlank: true },
      ],
    },
    fuel: {
      title: "Fuel Logs", endpoint: "/fuel-logs", perm: "Equipment", workflow: true,
      columns: [{ key: "fuelNo", label: "No." }, { key: "equipmentName", label: "Equipment" }, { key: "date", label: "Date", type: "date" }, { key: "quantity", label: "Qty" }, { key: "totalCost", label: "Cost", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-ban", title: "Void (reverse the cost out of the ledger)", perm: "Equipment.Approve", show: (row) => row.status === "Approved",
          handler: (row, ctx, reload) => voidDoc("/fuel-logs", "fuel log", row, ctx, reload) },
      ],
      fields: [
        { key: "equipmentId", label: "Equipment", type: "select", required: true, optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name } },
        { key: "projectId", label: "Project", type: "select", optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, allowBlank: true },
        { key: "date", label: "Date", type: "date" }, { key: "quantity", label: "Quantity (L)", type: "number", default: 0 }, { key: "unitCost", label: "Unit cost", type: "number", default: 0 },
        { key: "supplierVendorId", label: "Supplier", type: "select", optionsFrom: { endpoint: "/vendors", value: "id", text: (v) => v.vendorCode + " · " + v.name }, allowBlank: true },
        { key: "costCodeId", label: "Cost code", type: "select", optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, allowBlank: true, help: "Set with a project to roll this fuel cost into the project ledger on approval" },
      ],
    },
    maintenance: {
      title: "Maintenance Orders", endpoint: "/maintenance-orders", perm: "Equipment", workflow: true, custom: "maintenance",
      columns: [{ key: "maintNo", label: "No." }, { key: "equipmentName", label: "Equipment" }, { key: "type", label: "Type" }, { key: "serviceDate", label: "Service date", type: "date" }, { key: "cost", label: "Cost", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-ban", title: "Void (reverse the cost out of the ledger)", perm: "Equipment.Approve", show: (row) => row.status === "Approved",
          handler: (row, ctx, reload) => voidDoc("/maintenance-orders", "maintenance order", row, ctx, reload) },
      ],
      fields: [
        { key: "equipmentId", label: "Equipment", type: "select", required: true, optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name } },
        { key: "projectId", label: "Project", type: "select", optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, allowBlank: true },
        { key: "type", label: "Type", type: "select", options: [{ value: "Preventive", text: "Preventive" }, { value: "Corrective", text: "Corrective" }, { value: "Emergency", text: "Emergency" }], default: "Preventive" },
        { key: "serviceDate", label: "Service date", type: "date" }, { key: "serviceProvider", label: "Service provider", type: "text" },
        { key: "cost", label: "Cost (KD)", type: "number", default: 0 }, { key: "nextServiceDate", label: "Next service date", type: "date" },
        { key: "costCodeId", label: "Cost code", type: "select", optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, allowBlank: true, help: "Set with a project to roll this maintenance cost into the project ledger on approval" },
      ],
    },
    "equipment-costs": {
      title: "Equipment Costs", endpoint: "/equipment-costs", perm: "Equipment", workflow: true,
      columns: [{ key: "equipmentName", label: "Equipment" }, { key: "projectName", label: "Project" }, { key: "costCodeName", label: "Cost code" }, { key: "costKind", label: "Kind" }, { key: "amount", label: "Amount", type: "money" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-ban", title: "Void (reverse the cost out of the ledger)", perm: "Equipment.Approve", show: (row) => row.status === "Approved",
          handler: (row, ctx, reload) => voidDoc("/equipment-costs", "equipment cost", row, ctx, reload) },
      ],
      fields: [
        { key: "equipmentId", label: "Equipment", type: "select", required: true, optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name } },
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "costCodeId", label: "Cost code", type: "select", required: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name } },
        { key: "costKind", label: "Cost kind", type: "select", options: [{ value: "Fuel", text: "Fuel" }, { value: "Maintenance", text: "Maintenance" }, { value: "Operator", text: "Operator" }, { value: "Rental", text: "Rental" }, { value: "Insurance", text: "Insurance" }], default: "Rental" },
        { key: "amount", label: "Amount (KD)", type: "number", default: 0 }, { key: "periodFrom", label: "Period from", type: "date" }, { key: "periodTo", label: "Period to", type: "date" },
      ],
    },
    "equipment-requests": {
      title: "Equipment Requests", endpoint: "/equipment-requests", perm: "Equipment", workflow: true,
      columns: [{ key: "reqNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "requestedByName", label: "Requested by" }, { key: "equipmentName", label: "Equipment" }, { key: "fromDate", label: "From", type: "date" }, { key: "toDate", label: "To", type: "date" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "equipmentId", label: "Specific equipment", type: "select", optionsFrom: { endpoint: "/equipment", value: "id", text: (e) => e.equipmentCode + " · " + e.name }, allowBlank: true },
        { key: "categoryId", label: "Or category", type: "select", optionsFrom: { endpoint: "/equipment-categories", value: "id", text: "name" }, allowBlank: true },
        { key: "fromDate", label: "From date", type: "date" }, { key: "toDate", label: "To date", type: "date" },
      ],
    },

    // ===== Phase 9 / backlog completions =====
    rfqs: {
      title: "RFQs", endpoint: "/rfqs", perm: "Procurement", workflow: true, wfSubmitOnly: true, modalSize: "modal-xl", custom: "rfqWorkspace",
      // Guided Mode: "Add RFQ" opens the plain-language wizard (one question per step, mapping automatic).
      // The full form stays available via Edit for power users.
      onCreate: (ctx, reload) => G.rfqWizard(ctx, reload),
      afterOpen: (m, row, ctx) => rfqBoqLoader(m, row, ctx),
      columns: [{ key: "rfqNo", label: "No." }, { key: "mode", label: "Type" }, { key: "projectName", label: "Project" }, { key: "boqNo", label: "BOQ" }, { key: "priority", label: "Priority" }, { key: "lineCount", label: "Items" }, { key: "quotationCount", label: "Quotes" }, { key: "status", label: "Status", type: "status" }],
      rowActions: [
        { icon: "fa-arrow-up-right-from-square", title: "Open RFQ workspace", perm: "Procurement.Read", handler: (row) => { location.hash = "#rfqs/" + row.id; } },
      ],
      fields: [
        { key: "projectId", label: "Project (procurement RFQ — after winning)", type: "select", allowBlank: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name }, help: "Pick a project OR an approved BOQ below. Project = post-award procurement; BOQ = tender sourcing before you bid the client." },
        { key: "boqId", label: "Approved BOQ (tender sourcing — before winning)", type: "select", allowBlank: true, optionsFrom: { endpoint: "/boqs", value: "id", text: "boqNo", filter: (b) => b.status === "Approved" } },
        { key: "priority", label: "Priority", type: "select", default: "Normal", options: [{ value: "Low", text: "Low" }, { value: "Normal", text: "Normal" }, { value: "High", text: "High" }, { value: "Urgent", text: "Urgent" }] },
        { key: "dueDate", label: "Vendor response due date", type: "date" },
        { key: "requiredDeliveryDate", label: "Required delivery date", type: "date" },
        { key: "vendorIds", label: "Invite vendors", type: "multiselect", optionsFrom: { endpoint: "/vendors", value: "id", text: (v) => v.vendorCode + " · " + v.name } },
        { key: "lines", label: "RFQ items (the shared scope every vendor quotes against)", type: "lines", hiddenKeys: ["boqLineId", "materialRequestLineId"], lineColumns: [
          { key: "description", label: "Item / Description", type: "item", fill: { unit: "unit" } }, { key: "quantity", label: "Qty", type: "number", width: "90px" }, { key: "unit", label: "Unit", type: "text", width: "80px" },
          { key: "costCodeId", label: "Cost code", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name }, width: "180px" },
          { key: "estimatedUnitCost", label: "Est. unit cost", type: "number", width: "120px" },
        ] },
      ],
    },
    "vendor-quotations": {
      title: "Vendor Quotations", endpoint: "/vendor-quotations", perm: "Procurement", modalSize: "modal-xl",
      columns: [{ key: "vendorQuoteNo", label: "No." }, { key: "rfqNo", label: "RFQ" }, { key: "vendorName", label: "Vendor" }, { key: "total", label: "Goods", type: "money" }, { key: "grandTotal", label: "Landed", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "rfqId", label: "RFQ", type: "select", required: true, optionsFrom: { endpoint: "/rfqs", value: "id", text: "rfqNo" } },
        { key: "vendorId", label: "Vendor", type: "select", required: true, optionsFrom: { endpoint: "/vendors", value: "id", text: (v) => v.vendorCode + " · " + v.name } },
        { key: "validUntil", label: "Valid until", type: "date" },
        { key: "deliveryDays", label: "Delivery lead time (days)", type: "number", group: "Commercial terms" },
        { key: "warrantyMonths", label: "Warranty (months)", type: "number", group: "Commercial terms" },
        { key: "paymentTerms", label: "Payment terms", type: "text", group: "Commercial terms" },
        { key: "discountPct", label: "Discount %", type: "number", default: 0, group: "Commercial terms" },
        { key: "freight", label: "Freight (KD)", type: "number", default: 0, group: "Commercial terms" },
        { key: "taxPct", label: "Tax %", type: "number", default: 0, group: "Commercial terms" },
        { key: "technicalCompliance", label: "Technical compliance / deviations", type: "textarea" },
        { key: "notes", label: "Notes", type: "textarea" },
        { key: "lines", label: "Quoted items", type: "lines", lineColumns: [
          { key: "description", label: "Item / Description", type: "item", fill: { unit: "unit", rate: "unitPrice" } }, { key: "unit", label: "Unit", type: "text", width: "90px" },
          { key: "quantity", label: "Qty", type: "number", width: "100px", calc: true }, { key: "unitPrice", label: "Unit price", type: "number", width: "120px", calc: true },
          { key: "amount", label: "Amount", type: "computed", width: "130px", compute: (r) => (+r.quantity || 0) * (+r.unitPrice || 0) },
        ] },
      ],
    },
    contracts: {
      title: "Contracts", endpoint: "/contracts", perm: "Contracts", workflow: true, modalSize: "modal-xl",
      columns: [{ key: "contractNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" }, { key: "contractValue", label: "Value", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "contractValue", label: "Contract value (KD)", type: "number", default: 0 },
        { key: "signedDate", label: "Signed date", type: "date" }, { key: "startDate", label: "Start date", type: "date" }, { key: "endDate", label: "End date", type: "date" },
        { key: "terms", label: "Terms", type: "textarea" },
        { key: "milestones", label: "Billing milestones", type: "lines", lineColumns: [
          { key: "name", label: "Milestone", type: "text" }, { key: "amount", label: "Amount", type: "number", width: "130px" }, { key: "dueDate", label: "Due", type: "date", width: "150px" },
        ] },
      ],
    },
    resources: {
      title: "Resources", endpoint: "/resources", perm: "Resources",
      columns: [{ key: "resourceCode", label: "Code" }, { key: "name", label: "Name" }, { key: "type", label: "Type" }, { key: "costRate", label: "Rate", type: "money" }, { key: "unit", label: "Unit" }, { key: "isActive", label: "Active", type: "bool" }],
      fields: [
        { key: "name", label: "Name", type: "text", required: true },
        { key: "type", label: "Type", type: "select", options: [{ value: "Labour", text: "Labour" }, { value: "Plant", text: "Plant" }, { value: "Crew", text: "Crew" }, { value: "Subcontractor", text: "Subcontractor" }], default: "Labour" },
        { key: "costRate", label: "Cost rate (per unit)", type: "number", default: 0 }, { key: "unit", label: "Unit", type: "text", default: "hour" },
        { key: "isActive", label: "Active", type: "checkbox", default: true },
      ],
    },
    timesheets: {
      title: "Timesheets", endpoint: "/timesheets", perm: "Resources", workflow: true, modalSize: "modal-lg",
      columns: [{ key: "projectName", label: "Project" }, { key: "resourceName", label: "Resource" }, { key: "date", label: "Date", type: "date" }, { key: "hours", label: "Hours" }, { key: "amount", label: "Amount", type: "money" }, { key: "status", label: "Status", type: "status" }],
      fields: [
        { key: "projectId", label: "Project", type: "select", required: true, optionsFrom: { endpoint: "/projects", value: "id", text: (p) => p.projectNo + " · " + p.name } },
        { key: "resourceId", label: "Resource", type: "select", optionsFrom: { endpoint: "/resources", value: "id", text: (r) => r.resourceCode + " · " + r.name }, allowBlank: true, help: "Rate auto-fills from the resource if left 0" },
        { key: "costCodeId", label: "Cost code", type: "select", required: true, optionsFrom: { endpoint: "/cost-codes", value: "id", text: (c) => c.code + " · " + c.name } },
        { key: "costType", label: "Cost type", type: "select", options: COST_TYPE, default: "Labour" },
        { key: "date", label: "Date", type: "date" }, { key: "hours", label: "Hours", type: "number", default: 0 }, { key: "rate", label: "Rate (0 = use resource rate)", type: "number", default: 0 },
      ],
    },
    notifications: { title: "Notifications", custom: "notifications" },
  };

  // ── Entry point ──
  G.renderModule = function (slug, container, ctx) {
    const cfg = G.modules[slug];
    if (!cfg) { container.innerHTML = ""; return false; }
    cfg._slug = slug;
    if (cfg.custom === "custody") {
      // #custody/{id} deep link opens the per-custody Workspace (spending breakdown / statement / groupings).
      if (ctx && ctx.deepId && G.renderCustodyBreakdown) return G.renderCustodyBreakdown(cfg, container, ctx);
      return G.renderCustody(cfg, container, ctx);
    }
    if (cfg.custom === "systemConfig") return G.renderSystemConfig(cfg, container, ctx);
    if (cfg.custom === "roles") return renderRoles(cfg, container, ctx);
    if (cfg.custom === "approvalCenter") return renderApprovalCenter(cfg, container, ctx);
    if (cfg.custom === "executive") return G.renderExecutive(cfg, container, ctx);
    if (cfg.custom === "finance") return G.renderFinance(cfg, container, ctx);
    if (cfg.custom === "procurement") return G.renderProcurement(cfg, container, ctx);
    if (cfg.custom === "equipment") return G.renderEquipment(cfg, container, ctx);
    if (cfg.custom === "maintenance") return G.renderMaintenance(cfg, container, ctx);
    if (cfg.custom === "pdfTemplates") return G.renderPdfTemplates(cfg, container, ctx);
    if (cfg.custom === "activityCenter") return G.renderActivityCenter(cfg, container, ctx);
    if (cfg.custom === "siteSurvey") return G.renderSiteSurvey(cfg, container, ctx);
    if (cfg.custom === "reports") return G.renderReports(cfg, container, ctx);
    if (cfg.custom === "gantt") return G.renderGantt(cfg, container, ctx);
    if (cfg.custom === "wbs") return renderWbs(cfg, container, ctx);
    if (cfg.custom === "notifications") return renderNotifications(cfg, container, ctx);
    if (cfg.custom === "projects") return G.renderProjects(cfg, container, ctx);
    // RFQ V2: the list stays generic; opening a record ("#rfqs/{id}") lands on the full workspace page.
    if (cfg.custom === "rfqWorkspace") return ctx.deepId ? G.renderRfqWorkspace(cfg, container, ctx) : renderList(cfg, container, ctx);
    // Client CRM: the list stays generic; opening a record ("#clients/{id}") lands on the 360° workspace.
    if (cfg.custom === "clientWorkspace") return ctx.deepId ? G.renderClientWorkspace(cfg, container, ctx) : renderList(cfg, container, ctx);
    if (cfg.single) return renderSingle(cfg, container, ctx);
    return renderList(cfg, container, ctx);
  };
  G.renderList = renderList;

  const can = (ctx, code) => !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes(code) || (ctx.user.permissions || []).includes(code.split(".")[0] + ".FullControl");

  // ── List screen ──
  async function renderList(cfg, container, ctx) {
    const state = { page: 1, pageSize: cfg.pageSize || 20, q: "", filters: {}, total: 0, data: [] };
    if (!cfg.filters && cfg._slug && FILTERS_FOR[cfg._slug]) cfg.filters = FILTERS_FOR[cfg._slug];
    if (cfg._slug && APPROVABLE_TYPE[cfg._slug] && !cfg.columns.some((c) => c.key === "__approvedBy"))
      cfg.columns = [...cfg.columns, { key: "__approvedBy", label: "Approved by" }];
    container.innerHTML = head(cfg) + `
      <div class="card"><div class="card-body">
        <div class="d-flex justify-content-between flex-wrap mb-3" style="gap:10px;">
          <div class="input-group" style="max-width:320px;">
            <input id="crud-q" class="form-control" placeholder="Search…" />
            <button id="crud-search" class="btn btn-primary">Search</button>
          </div>
          ${!cfg.readOnly && !cfg.noCreate && (cfg.createPerm === "*" || can(ctx, cfg.createPerm || cfg.perm + ".Create")) ? `<button id="crud-add" class="btn btn-primary"><i class="fa fa-plus me-2"></i>Add ${escapeAttr(singular(cfg.title))}</button>` : ""}
        </div>
        ${(cfg.filters || []).length ? `<div class="mb-3 pb-2 border-bottom">
          <div id="crud-quick" class="d-flex flex-wrap mb-2" style="gap:6px;"></div>
          <div id="crud-filters" class="d-flex flex-wrap align-items-end" style="gap:10px;"></div>
          <div id="crud-presets" class="d-flex flex-wrap align-items-center mt-2" style="gap:6px;"></div>
          <div id="crud-chips" class="d-flex flex-wrap mt-2" style="gap:6px;"></div>
        </div>` : ""}
        <div class="table-responsive">
          <table class="table table-hover verticle-middle">
            <thead><tr>${cfg.columns.map((c) => `<th>${escapeHtml(ctx, c.label)}</th>`).join("")}<th class="text-end">Actions</th></tr></thead>
            <tbody id="crud-rows"></tbody>
          </table>
        </div>
        <div id="crud-pager" class="d-flex justify-content-between align-items-center mt-2"></div>
      </div></div>`;

    const load = async () => {
      try {
        const fq = Object.entries(state.filters).map(([k, v]) => `&${encodeURIComponent(k)}=${encodeURIComponent(v)}`).join("");
        const res = await ctx.api(`${cfg.endpoint}?q=${encodeURIComponent(state.q)}&page=${state.page}&pageSize=${state.pageSize}${fq}`);
        state.data = res.data || []; state.total = res.total ?? state.data.length;
        await mergeApprovalStamps(cfg, ctx, state.data); // populate the "Approved by" column (approvable lists)
      } catch (e) { state.data = []; state.total = 0; toast(e.message, true); }
      drawRows(cfg, container, ctx, state, load);
    };
    container.querySelector("#crud-search").onclick = () => { state.q = container.querySelector("#crud-q").value.trim(); state.page = 1; load(); };
    container.querySelector("#crud-q").addEventListener("keydown", (e) => { if (e.key === "Enter") container.querySelector("#crud-search").click(); });
    const addBtn = container.querySelector("#crud-add");
    if (addBtn) addBtn.onclick = () => cfg.onCreate ? cfg.onCreate(ctx, load) : openForm(cfg, null, ctx, load);
    await renderFilters(cfg, container, ctx, state, load);
    await load();
    if (ctx.deepId) { const id = ctx.deepId; ctx.deepId = null; openRecordById(cfg, id, ctx, load); } // deep link → open the record
    return true;
  }

  // ── Deep-link record view (Deep Linking engine) ──
  // "#expenses/12" lands here: fetch the record and show it read-only, with Edit (when allowed) and Copy link.
  async function openRecordById(cfg, id, ctx, reload) {
    let item = null;
    try { item = await ctx.api(`${cfg.endpoint}/${id}`); } catch (e) { /* not every module exposes GET-by-id */ }
    if (!item || item.id == null) {
      // Fallback: find it in the (permission-scoped) list — covers list-only CRUD modules.
      try { const res = await ctx.api(`${cfg.endpoint}?page=1&pageSize=1000`); item = (res.data || []).find((r) => String(r.id) === String(id)) || null; } catch (e) { /* ignore */ }
    }
    if (!item) { toast("Record not found — it may have been deleted or you don't have access to it.", true); return; }
    openRecordView(cfg, item, ctx, reload);
  }
  function openRecordView(cfg, item, ctx, reload) {
    const rows = cfg.columns.filter((c) => !c.key.startsWith("__")).map((c) => {
      const raw = item[c.key];
      const val = c.map ? (c.map[raw] != null ? c.map[raw] : raw) : raw;
      return `<tr><th style="width:38%">${escapeHtml(ctx, c.label)}</th><td>${cell(ctx, val, c.type)}</td></tr>`;
    }).join("");
    const m = modal(singular(cfg.title), `<table class="table table-sm mb-0"><tbody>${rows}</tbody></table>`, "");
    const save = m.find("#crud-save");
    const editable = !cfg.readOnly && !cfg.noEdit && can(ctx, cfg.perm + ".Edit")
      && (!cfg.workflow || item.status == null || ["Draft", "Returned"].includes(item.status));
    if (editable) { save.textContent = "Edit"; save.onclick = () => { m.close(); openForm(cfg, item, ctx, reload || (() => {})); }; }
    else save.remove();
    const footer = m.el.querySelector(".modal-footer");
    if (footer && cfg._slug && item.id != null) {
      const b = document.createElement("button");
      b.type = "button"; b.className = "btn btn-outline-primary";
      b.innerHTML = '<i class="fa fa-link me-1"></i>Copy link';
      b.onclick = () => G.copyLink(cfg._slug, item.id);
      footer.insertBefore(b, footer.firstChild);
    }
  }

  // Copy a shareable in-app deep link for a record (internal sharing — recipients still need their own access).
  G.copyLink = function (slug, id) {
    const url = location.origin + location.pathname + "#" + slug + (id != null ? "/" + id : "");
    const done = () => toast("Link copied — paste it to a colleague");
    const fallback = () => { try { prompt((G.t ? G.t("Copy this link:") : "Copy this link:"), url); } catch (e) { /* blocked */ } };
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(url).then(done).catch(fallback);
    else fallback();
  };

  // ── Filter helpers (dates are local-safe; quick pills only offer server-backed filters) ──
  const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
  function monthRange() { const d = new Date(); return { from: iso(new Date(d.getFullYear(), d.getMonth(), 1)), to: iso(new Date(d.getFullYear(), d.getMonth() + 1, 0)) }; }
  function weekRange() { const d = new Date(); const off = (d.getDay() + 6) % 7; const mon = new Date(d); mon.setDate(d.getDate() - off); const sun = new Date(mon); sun.setDate(mon.getDate() + 6); return { from: iso(mon), to: iso(sun) }; }

  // Quick-filter pills — each toggles one or more underlying filter values. Only pills whose backing filter is
  // declared for the page are offered, so every pill actually filters server-side (never a decorative shell).
  function quickFiltersFor(cfg, ctx) {
    const keys = (cfg.filters || []).map((f) => f.key);
    const has = (k) => keys.includes(k);
    const out = [];
    if (has("from") && has("to")) {
      out.push({ label: "This month", icon: "fa-calendar-day",
        apply: (s) => { const r = monthRange(); s.filters.from = r.from; s.filters.to = r.to; },
        clear: (s) => { delete s.filters.from; delete s.filters.to; },
        active: (s) => { const r = monthRange(); return s.filters.from === r.from && s.filters.to === r.to; } });
      out.push({ label: "This week", icon: "fa-calendar-week",
        apply: (s) => { const r = weekRange(); s.filters.from = r.from; s.filters.to = r.to; },
        clear: (s) => { delete s.filters.from; delete s.filters.to; },
        active: (s) => { const r = weekRange(); return s.filters.from === r.from && s.filters.to === r.to; } });
    }
    if (has("createdById") && ctx.user && ctx.user.id != null) {
      const me = String(ctx.user.id);
      out.push({ label: "Created by me", icon: "fa-user",
        apply: (s) => { s.filters.createdById = me; },
        clear: (s) => { delete s.filters.createdById; },
        active: (s) => s.filters.createdById === me });
    }
    if (has("isActive")) {
      out.push({ label: "Active only", icon: "fa-circle-check",
        apply: (s) => { s.filters.isActive = "true"; },
        clear: (s) => { delete s.filters.isActive; },
        active: (s) => s.filters.isActive === "true" });
    }
    return out;
  }

  // Export the *entire filtered result set* (all pages, still server-scoped) to a UTF-8 CSV Excel opens directly.
  async function exportRows(cfg, ctx, state) {
    try {
      const fq = Object.entries(state.filters).map(([k, v]) => `&${encodeURIComponent(k)}=${encodeURIComponent(v)}`).join("");
      const res = await ctx.api(`${cfg.endpoint}?q=${encodeURIComponent(state.q || "")}&page=1&pageSize=100000${fq}`);
      const rows = res.data || [];
      if (!rows.length) { toast("No rows match the current filters — nothing to export.", true); return; }
      await mergeApprovalStamps(cfg, ctx, rows); // include the "Approved by" values in the export
      const cols = cfg.columns;
      const esc = (v) => {
        let s = v == null ? "" : String(v);
        if (/^[=+\-@\t\r]/.test(s)) s = "'" + s;                       // neutralize CSV/Excel formula injection
        return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
      };
      const header = cols.map((c) => esc(c.label)).join(",");
      const body = rows.map((r) => cols.map((c) => { const raw = r[c.key]; const v = c.map ? (c.map[raw] != null ? c.map[raw] : raw) : raw; return esc(v); }).join(",")).join("\r\n");
      const csv = "﻿" + header + "\r\n" + body;
      const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url; a.download = `${String(cfg.title || "export").replace(/[^\w]+/g, "_")}_${iso(new Date())}.csv`;
      document.body.appendChild(a); a.click(); a.remove(); URL.revokeObjectURL(url);
      toast(`Exported ${rows.length} row(s).`);
    } catch (e) { toast(e.message, true); }
  }

  // Server-backed filter bar: quick pills + option/date controls + removable active-filter chips + Export.
  // Every change re-queries the list (so filtering respects paging + the caller's permission scope — never a
  // client-only row hide). Option-backed filters the user can't source (empty/403) are omitted so no dead
  // dropdown is shown, while their quick-pill equivalents (e.g. "Created by me") keep working.
  async function renderFilters(cfg, container, ctx, state, load) {
    const host = container.querySelector("#crud-filters");
    if (!host || !(cfg.filters || []).length) return;
    const quickHost = container.querySelector("#crud-quick");
    const chipHost = container.querySelector("#crud-chips");

    const optsMap = {};
    for (const f of cfg.filters.filter((f) => f.optionsFrom)) {
      try { optsMap[f.key] = (await ctx.api(f.optionsFrom.endpoint + "?pageSize=1000")).data || []; } catch { optsMap[f.key] = []; }
    }
    const visible = cfg.filters.filter((f) => !f.optionsFrom || (optsMap[f.key] || []).length);

    const textFor = (f, value) => {
      if (f.type === "date") return value;
      if (f.key === "createdById" && ctx.user && String(ctx.user.id) === String(value)) return ctx.user.fullName || "me";
      if (f.options) { const o = f.options.find((o) => String(o.value != null ? o.value : o) === String(value)); return o ? (o.text != null ? o.text : o) : value; }
      const o = (optsMap[f.key] || []).find((x) => String(x[f.optionsFrom.value]) === String(value));
      return o ? (typeof f.optionsFrom.text === "function" ? f.optionsFrom.text(o) : o[f.optionsFrom.text]) : value;
    };
    const control = (f) => {
      const lbl = `<label class="form-label mb-0" style="font-size:11px;color:#8089a8;text-transform:uppercase;letter-spacing:.04em;">${escapeHtml(ctx, f.label)}</label>`;
      if (f.type === "date") return `<div>${lbl}<input type="date" class="form-control form-control-sm" data-filter="${f.key}" style="min-width:140px;"></div>`;
      const opts = f.options
        ? f.options.map((o) => ({ value: o.value != null ? o.value : o, text: o.text != null ? o.text : o }))
        : (optsMap[f.key] || []).map((o) => ({ value: o[f.optionsFrom.value], text: typeof f.optionsFrom.text === "function" ? f.optionsFrom.text(o) : o[f.optionsFrom.text] }));
      return `<div>${lbl}<select class="form-select form-select-sm" data-filter="${f.key}" style="min-width:150px;">
        <option value="">All</option>${opts.map((o) => `<option value="${escapeAttr(String(o.value))}">${escapeHtml(ctx, String(o.text))}</option>`).join("")}</select></div>`;
    };

    host.innerHTML = visible.map(control).join("") +
      `<div class="d-flex align-items-end" style="gap:6px;">
         <button id="crud-clear" class="btn btn-sm btn-outline-secondary" title="Clear all filters"><i class="fa fa-filter-circle-xmark me-1"></i>Clear</button>
         <button id="crud-export" class="btn btn-sm btn-outline-success" title="Download the filtered rows as an Excel/CSV file"><i class="fa fa-file-arrow-down me-1"></i>Export</button>
       </div>`;

    const syncControls = () => host.querySelectorAll("[data-filter]").forEach((el) => { el.value = state.filters[el.dataset.filter] != null ? state.filters[el.dataset.filter] : ""; });
    const setFilter = (k, v) => { if (v == null || v === "") delete state.filters[k]; else state.filters[k] = String(v); };
    const apply = () => { state.page = 1; load(); refresh(); };

    host.querySelectorAll("[data-filter]").forEach((el) => el.addEventListener("change", () => { setFilter(el.dataset.filter, el.value); apply(); }));
    host.querySelector("#crud-clear").onclick = () => {
      state.filters = {}; state.q = "";
      syncControls(); const qi = container.querySelector("#crud-q"); if (qi) qi.value = "";
      apply();
    };
    host.querySelector("#crud-export").onclick = () => exportRows(cfg, ctx, state);

    const quicks = quickFiltersFor(cfg, ctx);
    function drawQuick() {
      if (!quickHost) return;
      quickHost.innerHTML = quicks.map((qf, i) => `<button type="button" class="btn btn-sm ${qf.active(state) ? "btn-primary" : "btn-outline-primary"}" data-quick="${i}"><i class="fa ${qf.icon} me-1"></i>${escapeHtml(ctx, qf.label)}</button>`).join("");
      quickHost.querySelectorAll("[data-quick]").forEach((b) => b.onclick = () => { const qf = quicks[+b.dataset.quick]; qf.active(state) ? qf.clear(state) : qf.apply(state); syncControls(); apply(); });
    }
    function drawChips() {
      if (!chipHost) return;
      chipHost.innerHTML = Object.entries(state.filters).map(([k, v]) => {
        const f = cfg.filters.find((f) => f.key === k); if (!f) return "";
        return `<span class="badge rounded-pill bg-light text-dark border d-inline-flex align-items-center" style="font-size:12px;font-weight:500;padding:6px 10px;">${escapeHtml(ctx, f.label)}: ${escapeHtml(ctx, String(textFor(f, v)))}<a href="#" data-chip="${escapeAttr(k)}" class="text-danger text-decoration-none ms-2" title="Remove">&times;</a></span>`;
      }).join("");
      chipHost.querySelectorAll("[data-chip]").forEach((a) => a.onclick = (e) => { e.preventDefault(); delete state.filters[a.dataset.chip]; syncControls(); apply(); });
    }
    function refresh() { drawQuick(); drawChips(); }

    // ── Saved filter presets (personal, server-stored per page) ──
    const presetHost = container.querySelector("#crud-presets");
    const slug = cfg._slug || "";
    async function loadPresets() {
      if (!presetHost || !slug) return;
      let presets = [];
      try { presets = (await ctx.api(`/list-presets?slug=${encodeURIComponent(slug)}`)).data || []; } catch { presets = []; }
      const pills = presets.map((p, i) => `<span class="badge rounded-pill ${p.isFavorite ? "bg-warning text-dark" : "bg-light text-dark"} border d-inline-flex align-items-center" style="font-size:12px;font-weight:500;padding:6px 10px;" data-pidx="${i}">
          <i class="fa fa-star" data-fav title="${p.isFavorite ? "Unpin" : "Pin"}" style="cursor:pointer;opacity:${p.isFavorite ? 1 : .35};"></i>
          <span data-apply class="ms-1" style="cursor:pointer;">${escapeHtml(ctx, p.name)}</span>
          <a href="#" data-del class="text-danger text-decoration-none ms-2" title="Delete preset">&times;</a>
        </span>`).join("");
      presetHost.innerHTML = (presets.length ? `<span class="text-muted me-1" style="font-size:12px;">Saved:</span>` + pills : "") +
        `<button type="button" id="crud-save-preset" class="btn btn-sm btn-outline-info" title="Save the current filters as a reusable preset"><i class="fa fa-bookmark me-1"></i>Save filter</button>`;

      presetHost.querySelectorAll("[data-pidx]").forEach((el) => {
        const p = presets[+el.dataset.pidx];
        el.querySelector("[data-apply]").onclick = () => { let f = {}; try { f = JSON.parse(p.filtersJson) || {}; } catch {} state.filters = { ...f }; syncControls(); apply(); };
        el.querySelector("[data-fav]").onclick = async (e) => { e.stopPropagation(); try { await ctx.api(`/list-presets/${p.id}/favorite`, { method: "PUT", body: { isFavorite: !p.isFavorite } }); loadPresets(); } catch (er) { toast(er.message, true); } };
        el.querySelector("[data-del]").onclick = async (e) => { e.preventDefault(); if (!confirm(`Delete the "${p.name}" preset?`)) return; try { await ctx.api(`/list-presets/${p.id}`, { method: "DELETE" }); loadPresets(); } catch (er) { toast(er.message, true); } };
      });
      const sb = presetHost.querySelector("#crud-save-preset");
      if (sb) sb.onclick = async () => {
        if (!Object.keys(state.filters).length) { toast("Set one or more filters first, then save them as a preset.", true); return; }
        const name = prompt("Name this filter preset:");
        if (!name || !name.trim()) return;
        try { await ctx.api("/list-presets", { method: "POST", body: { slug, name: name.trim(), filtersJson: JSON.stringify(state.filters), isFavorite: false } }); toast("Filter preset saved."); loadPresets(); }
        catch (er) { toast(er.message, true); }
      };
    }

    refresh();
    await loadPresets();
  }

  function drawRows(cfg, container, ctx, state, reload) {
    const tbody = container.querySelector("#crud-rows");
    if (!state.data.length) {
      tbody.innerHTML = `<tr><td colspan="${cfg.columns.length + 1}" class="text-center text-muted py-4">No records yet.</td></tr>`;
      pager(cfg, container, state, reload); return;
    }
    tbody.innerHTML = state.data.map((row, idx) => {
      const cells = cfg.columns.map((c) => {
        const raw = row[c.key]; const val = c.map ? (c.map[raw] != null ? c.map[raw] : raw) : raw;
        let html = cell(ctx, val, c.type);
        // Cross-record hyperlink: a column may declare link(row) → "#slug/id" (gated on linkPerm so
        // users who can't open the target don't get a dead link). Used e.g. to make every Client
        // name across the system open the Client 360° workspace.
        if (c.link && val != null && val !== "") {
          const href = c.link(row);
          if (href && (!c.linkPerm || can(ctx, c.linkPerm))) html = `<a href="${href}" class="text-primary">${html}</a>`;
        }
        return `<td>${html}</td>`;
      }).join("");
      const actions = `<td class="text-end grc-act-cell"><button class="grc-act-toggle" data-actidx="${idx}" type="button">Actions <i class="fa fa-angle-down"></i></button></td>`;
      return `<tr>${cells}${actions}</tr>`;
    }).join("");

    const rowItems = state.data.map((row, idx) => buildRowItems(cfg, row, idx, ctx, reload));
    tbody.querySelectorAll(".grc-act-toggle").forEach((b) => {
      const items = rowItems[+b.dataset.actidx];
      if (!items.length) { b.disabled = true; b.classList.add("grc-act-empty"); b.textContent = "—"; return; }
      b.onclick = (e) => { e.stopPropagation(); openRowMenu(b, items); };
    });
    pager(cfg, container, state, reload);
  }

  // Build the list of actions available on one row (workflow + custom rowActions + edit/delete), each with a run() closure.
  function buildRowItems(cfg, row, idx, ctx, reload) {
    const items = [];
    const canEdit = !cfg.readOnly && !cfg.noEdit && can(ctx, cfg.perm + ".Edit");
    const canDel = !cfg.readOnly && !cfg.noDelete && can(ctx, cfg.perm + ".Delete");
    if (cfg.workflow) {
      if (["Draft", "Returned"].includes(row.status) && canEdit)
        items.push({ icon: "paper-plane", label: cfg.wfSubmitOnly ? "Issue to vendors" : "Submit for approval", tone: "primary", run: () => wfAction(cfg, row.id, "submit", ctx, reload) });
      // wfSubmitOnly (RFQ V2): "Submitted" means COLLECTING QUOTES, not awaiting a generic approve — the
      // award approval is routed from the workspace, so the engine's approve/reject buttons are suppressed.
      if (!cfg.wfSubmitOnly && ["Submitted", "UnderReview"].includes(row.status) && can(ctx, cfg.perm + ".Approve")) {
        items.push({ icon: "check", label: "Approve", tone: "success", run: () => wfAction(cfg, row.id, "approve", ctx, reload) });
        items.push({ icon: "times", label: "Reject", tone: "danger", run: () => wfAction(cfg, row.id, "reject", ctx, reload) });
      }
    }
    (cfg.rowActions || []).forEach((a) => {
      if ((!a.perm || can(ctx, a.perm)) && (!a.show || a.show(row)))
        items.push({ icon: a.icon.replace("fa-", ""), label: a.label || a.title.split("(")[0].trim(), title: a.title, run: () => a.handler(row, ctx, reload) });
    });
    if (canEdit) items.push({ icon: "pen", label: "Edit", tone: "primary", run: () => cfg.editHandler ? cfg.editHandler(row, ctx, reload) : openForm(cfg, row, ctx, reload) });
    if (canDel) items.push({ icon: "trash", label: "Delete", tone: "danger", run: () => del(cfg, row.id, ctx, reload) });
    if (cfg._slug && row.id != null) items.push({ icon: "link", label: "Copy link", run: () => G.copyLink(cfg._slug, row.id) });
    return items;
  }

  // One shared floating menu (position:fixed → never clipped by the table's horizontal scroll).
  let _rowMenu = null, _rowMenuBtn = null;
  function closeRowMenu() {
    if (_rowMenuBtn) _rowMenuBtn.classList.remove("open");
    if (_rowMenu) _rowMenu.remove();
    _rowMenu = null; _rowMenuBtn = null;
    document.removeEventListener("click", closeRowMenu);
    document.removeEventListener("scroll", closeRowMenu, true);
    window.removeEventListener("resize", closeRowMenu);
  }
  function openRowMenu(anchor, items) {
    const wasOpen = _rowMenuBtn === anchor;
    closeRowMenu();
    if (wasOpen || !items || !items.length) return;   // clicking the same toggle closes it
    const m = document.createElement("div");
    m.className = "grc-act-menu";
    m.innerHTML = items.map((it, i) =>
      `<button type="button" class="grc-act-item ${it.tone ? "t-" + it.tone : ""}" data-i="${i}" title="${(it.title || it.label).replace(/"/g, "&quot;")}"><i class="fa fa-${it.icon}"></i><span>${it.label}</span></button>`
    ).join("");
    document.body.appendChild(m);
    const r = anchor.getBoundingClientRect();
    const mw = m.offsetWidth, mh = m.offsetHeight;
    let left = Math.max(8, r.right - mw);
    if (left + mw > window.innerWidth - 8) left = Math.max(8, window.innerWidth - mw - 8);
    let top = r.bottom + 6;
    if (top + mh > window.innerHeight - 8) top = Math.max(8, r.top - mh - 6);
    m.style.left = left + "px"; m.style.top = top + "px";
    anchor.classList.add("open");
    m.querySelectorAll(".grc-act-item").forEach((b) =>
      b.onclick = (e) => { e.stopPropagation(); const it = items[+b.dataset.i]; closeRowMenu(); it.run(); });
    _rowMenu = m; _rowMenuBtn = anchor;
    setTimeout(() => {
      document.addEventListener("click", closeRowMenu);
      document.addEventListener("scroll", closeRowMenu, true);
      window.addEventListener("resize", closeRowMenu);
    }, 0);
  }

  function pager(cfg, container, state, reload) {
    const pages = Math.max(1, Math.ceil(state.total / state.pageSize));
    container.querySelector("#crud-pager").innerHTML = `
      <span class="text-muted fs-13">${state.total} record(s)</span>
      <div class="btn-group">
        <button class="btn btn-sm btn-outline-primary" ${state.page <= 1 ? "disabled" : ""} data-prev>Prev</button>
        <button class="btn btn-sm btn-light" disabled>Page ${state.page} / ${pages}</button>
        <button class="btn btn-sm btn-outline-primary" ${state.page >= pages ? "disabled" : ""} data-next>Next</button>
      </div>`;
    const pv = container.querySelector("[data-prev]"), nx = container.querySelector("[data-next]");
    if (pv) pv.onclick = () => { state.page--; reload(); };
    if (nx) nx.onclick = () => { state.page++; reload(); };
  }

  const btn = (style, icon, title, attrs, iconOnly, label) =>
    `<button class="btn btn-xs btn-${style} me-1 mb-1" title="${title}" ${attrs}><i class="fa fa-${icon}"></i>${iconOnly ? "" : " " + (label || title)}</button>`;

  // Best-effort singular label for a list ("Quotations"→"Quotation", "Bill of Quantities"→"BOQ") for confirm prompts.
  function singularName(cfg) {
    const t = (cfg.title || "").trim();
    if (!t) return "record";
    const map = { "Bill of Quantities": "BOQ", "BOQ": "BOQ", "Site Surveys": "site survey" };
    if (map[t]) return map[t];
    if (/ies$/i.test(t)) return t.replace(/ies$/i, "y");
    if (/[^s]s$/i.test(t)) return t.replace(/s$/i, "");
    return t;
  }

  async function del(cfg, id, ctx, reload) {
    const noun = singularName(cfg);
    const ok = await grcConfirm({
      title: "Delete this " + noun + "?",
      message: "Are you sure you want to delete this " + noun + "? This cannot be undone.",
      okLabel: "Yes, delete", tone: "danger", icon: "trash",
    });
    if (!ok) return;
    try { await ctx.api(`${cfg.endpoint}/${id}`, { method: "DELETE" }); toast("Deleted."); reload(); }
    catch (e) { toast(e.message, true); }
  }

  // Styled confirmation dialog → resolves true (confirmed) / false (cancelled). Esc = cancel, Enter = confirm.
  function grcConfirm({ title, message, okLabel = "Confirm", tone = "primary", icon = "question" }) {
    return new Promise((resolve) => {
      const ov = document.createElement("div");
      ov.className = "grc-confirm-overlay";
      ov.innerHTML =
        `<div class="grc-confirm-box" role="dialog" aria-modal="true">
           <div class="grc-confirm-ic t-${tone}"><i class="fa fa-${icon}"></i></div>
           <div class="grc-confirm-title">${title}</div>
           <div class="grc-confirm-msg">${message}</div>
           <div class="grc-confirm-actions">
             <button type="button" class="btn btn-light grc-confirm-cancel">Cancel</button>
             <button type="button" class="btn btn-${tone} grc-confirm-ok">${okLabel}</button>
           </div>
         </div>`;
      document.body.appendChild(ov);
      const done = (v) => { ov.remove(); document.removeEventListener("keydown", onKey); resolve(v); };
      // Safety: Escape cancels; Enter does NOT auto-confirm (the user must click the button on purpose, so an
      // accidental keystroke can never approve/reject/delete). Cancel is focused as the safe default.
      const onKey = (e) => { if (e.key === "Escape") done(false); };
      ov.querySelector(".grc-confirm-ok").onclick = () => done(true);
      ov.querySelector(".grc-confirm-cancel").onclick = () => done(false);
      ov.onclick = (e) => { if (e.target === ov) done(false); };
      document.addEventListener("keydown", onKey);
      setTimeout(() => ov.querySelector(".grc-confirm-cancel").focus(), 30);
    });
  }

  async function wfAction(cfg, id, action, ctx, reload) {
    if (action === "approve" || action === "reject") {
      const isReject = action === "reject";
      const name = singularName(cfg);
      const ok = await grcConfirm({
        title: (isReject ? "Reject this " : "Approve this ") + name + "?",
        message: "Are you sure you want to " + (isReject ? "reject" : "approve") + " this " + name + "?",
        okLabel: isReject ? "Yes, reject" : "Yes, approve",
        tone: isReject ? "danger" : "success",
        icon: isReject ? "times-circle" : "check-circle",
      });
      if (!ok) return;
    }
    try {
      const r = await ctx.api(`${cfg.endpoint}/${id}/${action}`, { method: "POST" });
      if (action === "approve" && r && r.projectNo) toast("Approved · Project " + r.projectNo + " created");
      else if (action === "approve" && cfg.endpoint === "/invoices" && r && r.billingType === "Final") toast("Final invoice approved — this project is now finalized. Release any retention held from the Retention Releases screen.");
      else toast(action === "submit" ? "Submitted." : action === "approve" ? "Approved." : action === "reject" ? "Rejected." : "Done.");
      reload();
    } catch (e) { toast(e.message, true); }
  }

  // Returns an onChange that shows the selected project's site address as a HINT (placeholder) on the target field,
  // WITHOUT filling it. Blank = deliver to the project's site address (resolved live at render); typing = a per-PO override.
  function projectSiteAddressHint(targetKey) {
    return (val, form, ctx, projects) => {
      const p = (projects || []).find((x) => String(x.id) === String(val));
      const t = form.querySelector("#fld_" + targetKey);
      const addr = p && (p.siteAddress || p.location);
      if (t) t.placeholder = addr ? ("Delivers to the project site: " + addr) : "Delivers to the project's site address";
    };
  }

  // ── Create/Edit modal ──
  async function openForm(cfg, item, ctx, onSaved, preset) {
    const isEdit = !!item;
    // For a NEW record a drill-in can seed values (preset.values) and lock them (preset.lock) — e.g. "Record
    // payment" opens the payment form with the invoice fixed. Edits always read from the saved item.
    const initVal = (f) => item ? item[f.key] : (preset && preset.values && (f.key in preset.values) ? preset.values[f.key] : f.default);
    const opts = {};
    for (const f of cfg.fields.filter((f) => f.optionsFrom)) {
      try {
        let d = (await ctx.api(f.optionsFrom.endpoint + "?pageSize=1000")).data || [];
        if (typeof f.optionsFrom.filter === "function") d = d.filter(f.optionsFrom.filter);
        opts[f.key] = d;
      } catch { opts[f.key] = []; }
    }
    // prefetch dynamic options for line-editor select columns
    for (const f of cfg.fields.filter((f) => f.type === "lines")) {
      f._lineOpts = {};
      for (const c of (f.lineColumns || []).filter((c) => c.optionsFrom)) {
        try {
          let d = (await ctx.api(c.optionsFrom.endpoint + "?pageSize=1000")).data || [];
          if (typeof c.optionsFrom.filter === "function") d = d.filter(c.optionsFrom.filter); // honor line-column filters (parity with scalar fields)
          f._lineOpts[c.key] = d;
        } catch { f._lineOpts[c.key] = []; }
      }
    }
    const body = cfg.fields.map((f) => fieldHtml(ctx, f, initVal(f), opts[f.key])).join("");
    const m = modal(`${isEdit ? "Edit" : "Add"} ${escapeAttr(singular(cfg.title))}`, body, cfg.modalSize, { static: true });
    cfg.fields.filter((f) => f.type === "lines").forEach((f) => wireLines(m.el, f, ctx));
    wireImageFields(m.el);
    // Lock preset fields (drill-in fixes them, e.g. the invoice on a record-payment). Disabled inputs are still read by collect().
    if (preset && preset.lock) preset.lock.forEach((k) => { const e = m.el.querySelector("#fld_" + k); if (e) e.setAttribute("disabled", "disabled"); });
    // Field-level change hooks — e.g. picking a project maps its site/delivery address into a delivery field.
    cfg.fields.filter((f) => typeof f.onChange === "function").forEach((f) => {
      const elm = m.el.querySelector("#fld_" + f.key);
      if (!elm) return;
      elm.addEventListener("change", () => f.onChange(elm.value, m.el, ctx, opts[f.key] || []));
      // Fire once on open for NEW records so the default-selected value maps immediately (a browser's
      // default <select> selection fires no change event). Skipped on edit so a saved value isn't clobbered.
      if (!isEdit && elm.value) f.onChange(elm.value, m.el, ctx, opts[f.key] || []);
    });
    // Module-level after-open hook (e.g. the RFQ's approved-BOQ loader, the quotation's RFQ-pricing notice).
    if (typeof cfg.afterOpen === "function") { try { cfg.afterOpen(m, isEdit ? item : null, ctx); } catch (e) { /* non-fatal */ } }

    const saveBtn = m.find("#crud-save");
    saveBtn.onclick = async () => {
      if (saveBtn.disabled) return;                 // guard against a double-click firing two POSTs (duplicate records)
      const payload = collect(cfg.fields.filter((f) => f.type !== "lines"), m.el);
      cfg.fields.filter((f) => f.type === "lines").forEach((f) => payload[f.key] = collectLines(m.el, f));
      // Optimistic concurrency: round-trip the record's RowVersion token so the server can reject the
      // save with a friendly 409 if someone else changed the record after this list/detail was loaded.
      if (isEdit && item.rowVersion) payload.rowVersion = item.rowVersion;
      saveBtn.disabled = true;
      try {
        if (isEdit) await ctx.api(`${cfg.endpoint}/${item.id}`, { method: "PUT", body: payload });
        else await ctx.api(cfg.endpoint, { method: "POST", body: payload });
        m.close(); toast("Saved."); onSaved();
      } catch (e) { m.error(e.message); saveBtn.disabled = false; }   // re-enable so the user can correct and retry
    };
  }

  function fieldHtml(ctx, f, value, options) {
    if (f.type === "lines") return linesHtml(ctx, f, value);
    const id = "fld_" + f.key;
    let input;
    if (f.type === "select") {
      const opts = (f.options || options || []).map((o) => {
        const v = f.options ? o.value : o[f.optionsFrom.value];
        const t = f.options ? o.text : optText(f, o);
        return `<option value="${escapeAttr(v)}" ${String(value) === String(v) ? "selected" : ""}>${escapeHtml(ctx, t)}</option>`;
      }).join("");
      input = `<select id="${id}" class="form-control">${f.allowBlank ? '<option value="">—</option>' : ""}${opts}</select>`;
    } else if (f.type === "multiselect") {
      const sel = Array.isArray(value) ? value.map(String) : [];
      const rows = (options || []).map((o) => {
        const ov = String(o[f.optionsFrom.value]);
        return `<label class="grc-check"><input type="checkbox" value="${escapeAttr(ov)}" ${sel.includes(ov) ? "checked" : ""}><span>${escapeHtml(ctx, optText(f, o))}</span></label>`;
      }).join("") || `<div class="text-muted px-2 py-1" style="font-size:13px;">No options available.</div>`;
      input = `<div id="${id}" class="grc-checklist">${rows}</div>`;
    } else if (f.type === "checkbox") {
      input = `<div class="form-check"><input id="${id}" type="checkbox" class="form-check-input" ${value ? "checked" : ""}><label class="form-check-label" for="${id}">Yes</label></div>`;
    } else if (f.type === "textarea") {
      input = `<textarea id="${id}" class="form-control" rows="2">${value != null ? escapeHtml(ctx, value) : ""}</textarea>`;
    } else if (f.type === "date") {
      input = `<input id="${id}" type="date" class="form-control" value="${toDateVal(value)}" />`;
    } else if (f.type === "color") {
      input = `<input id="${id}" type="color" class="form-control form-control-color" style="width:64px;height:38px;" value="${value || "#3B4CB8"}" />`;
    } else if (f.type === "range") {
      const rv = value != null && value !== "" ? value : (f.default != null ? f.default : 50);
      input = `<div class="d-flex align-items-center" style="gap:12px;">
        <input id="${id}" type="range" class="form-range" min="${f.min != null ? f.min : 0}" max="${f.max != null ? f.max : 100}" value="${rv}" style="max-width:300px;" oninput="this.parentNode.querySelector('[data-rangeval]').textContent=this.value+'%'">
        <span class="badge bg-primary" data-rangeval style="min-width:48px;">${rv}%</span></div>`;
    } else if (f.type === "image") {
      if (f.lazyKind) {
        // Lazy image (settings/branding): the stored base64 (~800 KB per logo) never enters the DOM.
        // `value` is a BOOLEAN (exists?). Preview streams from the cached /image/{kind} endpoint after
        // render. Save semantics: keep-flag set = field untouched → OMITTED from the payload (server
        // keeps the stored image); new file = data URI; Remove = "" (server clears).
        const exists = !!value;
        input = `<div data-imgfield data-lazykind="${f.lazyKind}">
          <img data-imgprev alt="" style="max-height:64px;max-width:220px;border:1px solid #e3e6f0;border-radius:6px;padding:4px;background:#fff;margin-bottom:6px;display:none;">
          <input type="hidden" id="${id}" value="" ${exists ? 'data-keep="1"' : ""}>
          <div class="d-flex" style="gap:8px;">
            <input type="file" accept="image/*" class="form-control form-control-sm" data-imginput style="max-width:280px;">
            <button type="button" class="btn btn-sm btn-outline-danger" data-imgclear style="${exists ? "" : "display:none;"}">Remove</button>
          </div></div>`;
      } else {
        input = `<div data-imgfield>
          <img data-imgprev src="${value || ""}" style="max-height:64px;max-width:220px;border:1px solid #e3e6f0;border-radius:6px;padding:4px;background:#fff;margin-bottom:6px;${value ? "" : "display:none;"}">
          <input type="hidden" id="${id}" value="${value != null ? escapeAttr(value) : ""}">
          <div class="d-flex" style="gap:8px;">
            <input type="file" accept="image/*" class="form-control form-control-sm" data-imginput style="max-width:280px;">
            <button type="button" class="btn btn-sm btn-outline-danger" data-imgclear style="${value ? "" : "display:none;"}">Remove</button>
          </div></div>`;
      }
    } else if (f.type === "datalist") {
      // free text OR pick from a master list (e.g. Delivery Terms / Delivery Period)
      const listId = "dl_" + f.key;
      const optHtml = (f.options || options || []).map((o) => {
        const v = f.options ? o.value : optText(f, o);
        return `<option value="${escapeAttr(v)}">`;
      }).join("");
      input = `<input id="${id}" class="form-control" list="${listId}" autocomplete="off" value="${value != null ? escapeAttr(value) : ""}"><datalist id="${listId}">${optHtml}</datalist>`;
    } else {
      const t = f.type === "password" ? "password" : f.type === "number" ? "number" : "text";
      input = `<input id="${id}" type="${t}" class="form-control" value="${value != null ? escapeAttr(value) : ""}" />`;
    }
    return `<div class="form-group mb-3"><label class="form-label">${escapeHtml(ctx, f.label)}${f.required ? ' <span class="text-danger">*</span>' : ""}</label>
      ${input}${f.help ? `<small class="text-muted d-block mt-1">${escapeHtml(ctx, f.help)}</small>` : ""}</div>`;
  }
  const optText = (f, o) => typeof f.optionsFrom.text === "function" ? f.optionsFrom.text(o) : o[f.optionsFrom.text];

  function collect(fields, root) {
    const out = {};
    for (const f of fields) {
      const elm = root.querySelector("#fld_" + f.key);
      if (!elm) continue;
      if (f.type === "checkbox") out[f.key] = elm.checked;
      else if (f.type === "multiselect") out[f.key] = Array.from(elm.querySelectorAll('input[type="checkbox"]:checked')).map((c) => Number(c.value));
      else if (f.type === "number" || f.type === "range") out[f.key] = elm.value === "" ? 0 : Number(elm.value);
      else if (f.type === "select") out[f.key] = elm.value === "" ? null : (isNaN(elm.value) ? elm.value : Number(elm.value));
      else if (f.type === "date") out[f.key] = elm.value || null;
      else if (f.type === "image" && f.lazyKind) {
        // untouched lazy image (keep-flag intact, no new value) → omit: server keeps the stored one
        if (!(elm.dataset.keep === "1" && elm.value === "")) out[f.key] = elm.value;
      }
      else { out[f.key] = elm.value; if (f.type === "password" && elm.value === "") delete out[f.key]; }
    }
    return out;
  }

  // ── Image upload fields (branding logo / stamp / signature → base64 data URI) ──
  function wireImageFields(root) {
    if (!root) return;
    root.querySelectorAll("[data-imgfield]").forEach((wrap) => {
      const hidden = wrap.querySelector("input[type=hidden]");
      const prev = wrap.querySelector("[data-imgprev]");
      const file = wrap.querySelector("[data-imginput]");
      const clr = wrap.querySelector("[data-imgclear]");
      file.addEventListener("change", () => {
        const f = file.files && file.files[0]; if (!f) return;
        if (f.size > 1500000) { toast("Image too large — keep it under ~1.5 MB.", true); file.value = ""; return; }
        const r = new FileReader();
        r.onload = () => { hidden.value = r.result; delete hidden.dataset.keep; prev.src = r.result; prev.style.display = "block"; clr.style.display = ""; };
        r.readAsDataURL(f);
      });
      clr.addEventListener("click", () => { hidden.value = ""; delete hidden.dataset.keep; prev.src = ""; prev.style.display = "none"; clr.style.display = "none"; file.value = ""; });
      // Lazy preview: stream the stored image from the cacheable endpoint (ETag → 304 after first
      // load) instead of inlining ~800 KB of base64 into the page JSON + DOM.
      const kind = wrap.dataset.lazykind;
      if (kind && hidden.dataset.keep === "1") {
        fetch(`/api/v1/company-profile/image/${kind}`, {
          headers: { Authorization: "Bearer " + (localStorage.getItem("grc.token") || "") },
        }).then((r) => (r.ok ? r.blob() : null)).then((b) => {
          if (b && document.contains(prev)) { prev.src = URL.createObjectURL(b); prev.style.display = "block"; }
        }).catch(() => {});
      }
    });
  }

  // ── Line-items editor ──
  function linesHtml(ctx, f, rows) {
    rows = Array.isArray(rows) ? rows : [];
    const cols = f.lineColumns;
    const header = cols.map((c) => `<th style="${c.width ? "width:" + c.width : ""}">${escapeHtml(ctx, c.label)}</th>`).join("") + "<th></th>";
    const body = rows.map((r) => lineRow(ctx, f, r)).join("");
    const foot = f.noFooter ? "" : `<tfoot><tr><td colspan="${cols.length - 1}" class="text-end fw-bold">Total</td><td class="text-end fw-bold" data-lines-total>0</td><td></td></tr></tfoot>`;
    return `<div class="form-group mb-3"><label class="form-label">${escapeHtml(ctx, f.label || "Items")}</label>
      <div class="table-responsive"><table class="table table-sm table-bordered mb-1" data-lines="${f.key}">
        <thead><tr>${header}</tr></thead><tbody>${body}</tbody>
        ${foot}
      </table></div>
      <button type="button" class="btn btn-sm btn-outline-primary" data-add-line="${f.key}"><i class="fa fa-plus me-1"></i>Add line</button>
      ${f.summary ? `<div class="mt-2" data-lines-summary="${f.key}"></div>` : ""}</div>`;
  }
  function lineRow(ctx, f, r) {
    const cells = f.lineColumns.map((c) => {
      const v = r ? r[c.key] : undefined;
      if (c.type === "computed") return `<td class="text-end" data-cell="${c.key}">${fmtNum(compute(c, r || {}))}</td>`;
      if (c.type === "select") {
        const list = c.options || (f._lineOpts && f._lineOpts[c.key]) || [];
        const opts = list.map((o) => {
          const val = c.options ? o.value : o[c.optionsFrom.value];
          const txt = c.options ? o.text : (typeof c.optionsFrom.text === "function" ? c.optionsFrom.text(o) : o[c.optionsFrom.text]);
          return `<option value="${escapeAttr(val)}" ${String(v) === String(val) ? "selected" : ""}>${escapeHtml(ctx, txt)}</option>`;
        }).join("");
        return `<td><select class="form-control form-control-sm" data-lf="${c.key}" ${c.numeric ? "data-num" : ""}>${c.allowBlank ? '<option value="">—</option>' : ""}${opts}</select></td>`;
      }
      if (c.type === "item") {
        const idv = r && r.itemId != null ? r.itemId : "";
        return `<td><input type="text" class="form-control form-control-sm" data-lf="${c.key}" data-item-picker value="${v != null ? escapeAttr(v) : ""}" autocomplete="off" placeholder="Type to search the item library…">
          <input type="hidden" data-lf="itemId" data-num value="${escapeAttr(idv)}"></td>`;
      }
      const t = c.type === "number" ? "number" : "text";
      // Honour the column width as a MIN-width on the input so a narrow numeric field (Qty/Rate/Cost) can't be
      // squeezed to the point of clipping its value when the line table has many columns (the table scrolls instead).
      const mw = c.width ? ` style="min-width:${c.width}"` : "";
      return `<td><input type="${t}" class="form-control form-control-sm" data-lf="${c.key}" value="${v != null ? escapeAttr(v) : ""}"${mw} ${c.calc || c.sum ? "data-calc" : ""}></td>`;
    }).join("");
    // Invisible round-trip keys (e.g. a quotation line's boqLineId, an RFQ line's MR-line trace): carried as
    // hidden inputs so EDITING through the form can never sever the document links behind the costing loop.
    const hidden = (f.hiddenKeys || []).map((k) => {
      const hv = r ? r[k] : null;
      return hv != null ? `<input type="hidden" data-lf="${k}" data-num value="${escapeAttr(hv)}">` : "";
    }).join("");
    return `<tr>${cells.replace("</td>", hidden + "</td>")}<td class="text-center"><button type="button" class="btn btn-xs btn-outline-danger" data-del-line><i class="fa fa-times"></i></button></td></tr>`;
  }
  const compute = (col, row) => { try { return col.compute ? col.compute(row) : 0; } catch { return 0; } };
  function rowValues(tr) {
    const o = {};
    tr.querySelectorAll("[data-lf]").forEach((i) => {
      const num = i.type === "number" || i.hasAttribute("data-num");
      o[i.dataset.lf] = num ? (i.value === "" ? (i.hasAttribute("data-num") ? null : 0) : +i.value) : i.value;
    });
    return o;
  }
  function wireLines(root, f, ctx) {
    const table = root.querySelector(`[data-lines="${f.key}"]`);
    if (!table) return;
    const recompute = () => {
      let total = 0;
      const rowsData = [];
      table.querySelectorAll("tbody tr").forEach((tr) => {
        const row = rowValues(tr);
        rowsData.push(row);
        f.lineColumns.forEach((c) => {
          if (c.type === "computed") { const val = compute(c, row); const cell = tr.querySelector(`[data-cell="${c.key}"]`); if (cell) cell.textContent = fmtNum(val); if (!c.noTotal) total += val; }
          else if (c.sum) total += (+row[c.key] || 0);
        });
      });
      const t = table.querySelector("[data-lines-total]"); if (t) t.textContent = fmtNum(total);
      // Optional per-field summary strip (e.g. quotation profitability). Fed the live row values on every edit.
      if (f.summary) { const box = root.querySelector(`[data-lines-summary="${f.key}"]`); if (box) box.innerHTML = f.summary(rowsData); }
    };
    const wirePickers = (scope) => {
      scope.querySelectorAll("input[data-item-picker]").forEach((inp) => {
        if (inp.dataset.wired) return; inp.dataset.wired = "1";
        const col = f.lineColumns.find((c) => c.type === "item" && c.key === inp.dataset.lf);
        if (col && ctx) wireItemPicker(inp, ctx, col, recompute);
      });
    };
    // Cascading selects: a column with filterBy:{column,prop} shows only the options whose .prop matches
    // the row's sibling select (e.g. cost codes narrowed to the row's chosen project).
    const cascCols = f.lineColumns.filter((c) => c.type === "select" && c.filterBy && c.options);
    const applyCascade = (tr) => cascCols.forEach((c) => {
      const src = tr.querySelector(`[data-lf="${c.filterBy.column}"]`);
      const dst = tr.querySelector(`[data-lf="${c.key}"]`);
      if (!src || !dst) return;
      const keep = dst.value;
      const list = c.options.filter((o) => !src.value || String(o[c.filterBy.prop]) === String(src.value));
      dst.innerHTML = (c.allowBlank ? '<option value="">—</option>' : "") +
        list.map((o) => `<option value="${escapeAttr(o.value)}" ${String(o.value) === String(keep) ? "selected" : ""}>${escapeHtml(ctx, o.text)}</option>`).join("");
      if (dst.selectedIndex < 0) dst.selectedIndex = 0;   // previous pick no longer valid → first allowed option
    });
    if (cascCols.length) {
      table.addEventListener("change", (e) => {
        const inp = e.target.closest("[data-lf]");
        if (inp && cascCols.some((c) => c.filterBy.column === inp.dataset.lf)) applyCascade(inp.closest("tr"));
      });
      table.querySelectorAll("tbody tr").forEach(applyCascade);
    }
    table.addEventListener("input", recompute);
    table.addEventListener("click", (e) => { const b = e.target.closest("[data-del-line]"); if (b) { b.closest("tr").remove(); recompute(); } });
    root.querySelector(`[data-add-line="${f.key}"]`).addEventListener("click", () => {
      const tb = table.querySelector("tbody"); const tmp = document.createElement("tbody"); tmp.innerHTML = lineRow(ctx, f, {}); const tr = tmp.firstElementChild; tb.appendChild(tr); wirePickers(tr); if (cascCols.length) applyCascade(tr); recompute();
    });
    wirePickers(table);
    recompute();
  }

  // ── Master Item Library picker (line-editor "item" column): search → auto-fill, override-friendly,
  //    inline-create with duplicate warning. Dropdown is body-anchored (position:fixed) to avoid table clipping. ──
  let _itemDD = null;
  function itemDD() {
    if (_itemDD) return _itemDD;
    _itemDD = document.createElement("div");
    _itemDD.style.cssText = "position:fixed;z-index:1099;display:none;max-height:280px;overflow:auto;background:#fff;border:1px solid #d7dbec;border-radius:8px;box-shadow:0 10px 30px rgba(31,42,103,.20);";
    document.body.appendChild(_itemDD);
    return _itemDD;
  }
  const hideItemDD = () => { if (_itemDD) _itemDD.style.display = "none"; };
  document.addEventListener("scroll", hideItemDD, true);
  window.addEventListener("resize", hideItemDD);

  function fillRowFromItem(tr, col, it) {
    const set = (key, val) => { if (!key) return; const el = tr.querySelector(`[data-lf="${key}"]`); if (el && val != null && val !== "") el.value = val; };
    set(col.key, it.description || it.name);           // line description snapshot (overridable afterwards)
    const fill = col.fill || {};
    if (fill.unit) set(fill.unit, it.unit);
    if (fill.rate) set(fill.rate, it.defaultRate);
    const hid = tr.querySelector('[data-lf="itemId"]'); if (hid) hid.value = it.id;
  }

  function wireItemPicker(input, ctx, col, recompute) {
    const tr = input.closest("tr");
    const dd = itemDD();
    let timer = null;
    const place = () => { const r = input.getBoundingClientRect(); dd.style.left = r.left + "px"; dd.style.top = (r.bottom + 2) + "px"; dd.style.minWidth = Math.max(300, r.width) + "px"; };
    const render = (rows, typed) => {
      const opts = rows.map((it, i) =>
        `<div data-i="${i}" class="grc-item-opt" style="padding:7px 12px;cursor:pointer;border-bottom:1px solid #f1f2f7;">
           <div style="font-weight:600;font-size:13px;color:#1f2a67;">${G.esc(it.name)}</div>
           <div style="font-size:11px;color:#8089a8;">${G.esc(it.itemCode)}${it.category ? " · " + G.esc(it.category) : ""}${it.unit ? " · " + G.esc(it.unit) : ""}${it.defaultRate != null ? " · " + fmtNum(it.defaultRate) + " KD" : ""}</div>
         </div>`).join("");
      const create = typed ? `<div class="grc-item-create" style="padding:8px 12px;cursor:pointer;color:#3B4CB8;font-weight:600;font-size:13px;background:#f6f7fc;"><i class="fa fa-plus me-1"></i>Create “${G.esc(typed)}” as a new item</div>` : "";
      dd.innerHTML = opts + create || `<div style="padding:8px 12px;color:#8089a8;font-size:13px;">Type a name to search or create an item.</div>`;
      place(); dd.style.display = "block";
      dd.querySelectorAll(".grc-item-opt").forEach((o) => o.addEventListener("mousedown", (e) => { e.preventDefault(); fillRowFromItem(tr, col, rows[+o.dataset.i]); hideItemDD(); recompute(); }));
      const cb = dd.querySelector(".grc-item-create"); if (cb) cb.addEventListener("mousedown", (e) => { e.preventDefault(); createItemInline(typed, ctx, tr, col, recompute); });
    };
    const search = async () => {
      try { const res = await ctx.api("/items/search?q=" + encodeURIComponent(input.value.trim())); render(res.data || [], input.value.trim()); }
      catch (e) { /* picker is best-effort */ }
    };
    input.addEventListener("focus", search);
    input.addEventListener("input", () => { if (timer) clearTimeout(timer); timer = setTimeout(search, 220); });
    input.addEventListener("blur", () => setTimeout(hideItemDD, 180));
  }

  async function createItemInline(name, ctx, tr, col, recompute) {
    hideItemDD();
    name = (name || "").trim(); if (!name) return;
    try {
      const sim = await ctx.api("/items/similar?name=" + encodeURIComponent(name));
      if (sim.data && sim.data.length) {
        const ex = sim.data[0];
        if (confirm("A similar item already exists:\n\n“" + ex.name + "”  (" + ex.itemCode + ")\n\nUse the existing item?\n\nOK = use existing      Cancel = create new")) {
          fillRowFromItem(tr, col, ex); recompute(); return;
        }
      }
      const created = await ctx.api("/items", { method: "POST", body: { name } });
      fillRowFromItem(tr, col, created); recompute();
      toast("Item “" + created.name + "” added to the library");
    } catch (e) { toast(e.message, true); }
  }
  function collectLines(root, f) {
    const table = root.querySelector(`[data-lines="${f.key}"]`); const out = [];
    if (table) table.querySelectorAll("tbody tr").forEach((tr) => out.push(rowValues(tr)));
    return out;
  }

  // ── Single-record form (Settings) ──
  async function renderSingle(cfg, container, ctx) {
    // Perceived speed: paint a skeleton IMMEDIATELY, then fetch. The settings page used to render
    // nothing until a multi-MB JSON arrived — it now opens instantly and fills in.
    container.innerHTML = head(cfg) + `<div class="grc-set-wrap">${'<div class="card grc-set-card"><div class="card-body"><div class="grc-skel" style="width:35%"></div><div class="grc-skel"></div><div class="grc-skel" style="width:80%"></div></div></div>'.repeat(3)}</div>`;
    let item = {};
    try { item = await ctx.api(cfg.endpoint + (cfg.singleQuery || "")); } catch (e) { toast(e.message, true); }
    const canEdit = can(ctx, cfg.perm + ".Edit");
    const actions = (cfg.singleActions || []).filter((a) => !a.perm || can(ctx, a.perm));
    const actionsHtml = actions.map((a, i) => `<button data-single-action="${i}" class="btn btn-outline-primary">${a.icon ? `<i class="fa ${a.icon} me-1"></i>` : ""}${escapeHtml(ctx, a.label)}</button>`).join("");
    // lazy image fields carry an "exists?" boolean instead of the base64 value
    const valOf = (f) => f.existsKey ? !!item[f.existsKey] : (item[f.key] != null ? item[f.key] : f.default);

    let bodyHtml;
    if (cfg.sections && cfg.sections.length) {
      // Grouped settings layout: sticky section navigator + one card per section + sticky save bar.
      const byKey = {}; cfg.fields.forEach((f) => (byKey[f.key] = f));
      const fullWidth = new Set(["textarea", "image", "range", "multiselect", "lines"]);
      const cardFor = (s, ix) => {
        const cells = (s.keys || []).map((k) => {
          const f = byKey[k]; if (!f) return "";
          const span = fullWidth.has(f.type) ? 12 : 6;
          return `<div class="col-md-${span}">${fieldHtml(ctx, f, valOf(f))}</div>`;
        }).join("");
        return `<div class="card grc-set-card" id="setsec-${ix}"><div class="card-body">
          <div class="grc-set-head"><span class="grc-set-ico"><i class="fa ${s.icon || "fa-gear"}"></i></span>
            <div><h4 class="mb-0">${escapeHtml(ctx, s.title)}</h4>${s.desc ? `<p class="text-muted mb-0 grc-fs13">${escapeHtml(ctx, s.desc)}</p>` : ""}</div></div>
          <div class="row gx-3 gy-1">${cells}</div></div></div>`;
      };
      // Sticky pill navigator across the top (scrollspy keeps the active pill in sync while scrolling).
      const navHtml = `<div class="grc-setnav" id="setnav">${cfg.sections.map((s, ix) =>
        `<a href="javascript:void(0)" data-setnav="${ix}" class="grc-setnav-pill${ix === 0 ? " active" : ""}"><i class="fa ${s.icon || "fa-gear"}"></i><span>${escapeHtml(ctx, s.title)}</span></a>`).join("")}</div>`;
      bodyHtml = `${navHtml}
        <div id="single-body" class="grc-set-wrap">${cfg.sections.map(cardFor).join("")}
        <div id="single-err" class="text-danger mb-2" style="display:none"></div></div>
        <div class="grc-set-actions" style="position:sticky;bottom:0;background:var(--card,#fff);padding:12px;border-top:1px solid #e3e6f0;z-index:5;border-radius:0 0 8px 8px;box-shadow:0 -4px 12px rgba(0,0,0,.04);">
          ${canEdit ? '<button id="single-save" class="btn btn-primary"><i class="fa fa-save me-1"></i>Save changes</button>' : '<span class="text-muted">You have read-only access.</span>'}
          ${actionsHtml}
          <span id="single-dirty" class="badge badge-warning light ms-2" style="display:none">Unsaved changes</span>
        </div>`;
    } else {
      const body = cfg.fields.map((f) => fieldHtml(ctx, f, valOf(f))).join("");
      bodyHtml = `<div class="card"><div class="card-body" id="single-body" style="max-width:640px;">
        ${body}<div id="single-err" class="text-danger mb-2" style="display:none"></div>
        ${canEdit ? '<button id="single-save" class="btn btn-primary">Save changes</button>' : '<p class="text-muted">You have read-only access.</p>'}${actionsHtml ? " " + actionsHtml : ""}</div></div>`;
    }
    container.innerHTML = head(cfg) + bodyHtml;
    wireImageFields(container.querySelector("#single-body"));

    // section navigator: smooth-scroll on click + scrollspy (the active pill follows as you scroll)
    const pills = Array.from(container.querySelectorAll("[data-setnav]"));
    const setActivePill = (ix) => pills.forEach((x) => x.classList.toggle("active", x.dataset.setnav === String(ix)));
    pills.forEach((a) => a.onclick = () => {
      const target = container.querySelector("#setsec-" + a.dataset.setnav);
      if (target) target.scrollIntoView({ behavior: "smooth", block: "start" });
      setActivePill(a.dataset.setnav);
    });
    if (pills.length && "IntersectionObserver" in window) {
      const spy = new IntersectionObserver((entries) => {
        const vis = entries.filter((e) => e.isIntersecting)
          .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top)[0];
        if (vis) setActivePill(vis.target.id.replace("setsec-", ""));
      }, { rootMargin: "-96px 0px -60% 0px" });
      container.querySelectorAll("[id^=setsec-]").forEach((el) => spy.observe(el));
    }
    // dirty tracking: any edit lights the badge; save clears it
    const dirty = container.querySelector("#single-dirty");
    const markDirty = () => { if (dirty) dirty.style.display = ""; };
    const bodyEl = container.querySelector("#single-body");
    if (bodyEl && dirty) { bodyEl.addEventListener("input", markDirty); bodyEl.addEventListener("change", markDirty); }

    const saveBtn = container.querySelector("#single-save");
    if (saveBtn) saveBtn.onclick = async () => {
      const payload = collect(cfg.fields, container.querySelector("#single-body"));
      saveBtn.disabled = true;
      try {
        await ctx.api(cfg.endpoint, { method: "PUT", body: payload });
        toast("Saved.");
        if (dirty) dirty.style.display = "none";
        const err = container.querySelector("#single-err"); err.textContent = ""; err.style.display = "none";
      }
      catch (e) { const err = container.querySelector("#single-err"); err.textContent = e.message; err.style.display = "block"; }
      saveBtn.disabled = false;
    };
    actions.forEach((a, i) => {
      const btn = container.querySelector(`[data-single-action="${i}"]`);
      if (btn) btn.onclick = () => a.handler(ctx, container, cfg);
    });
    return true;
  }

  // Settings → "Send test email": confirm SMTP works. Reads the SAVED settings server-side, so prompt to save first.
  function sendTestEmail(ctx) {
    const m = modal("Send test email", `
      <p class="text-muted mb-2">This sends a test message using your <strong>saved</strong> SMTP settings. If you just changed them, click <em>Save changes</em> first.</p>
      <label class="form-label">Send to</label>
      <input id="te-to" type="email" class="form-control" placeholder="Leave blank to use your account email">
      <div id="te-result" class="mt-2"></div>`);
    m.find("#crud-save").textContent = "Send";
    m.find("#crud-save").onclick = async () => {
      const to = m.find("#te-to").value.trim();
      const res = m.find("#te-result");
      res.innerHTML = '<span class="text-muted">Sending…</span>';
      try {
        const r = await ctx.api("/company-profile/test-email", { method: "POST", body: { toEmail: to || null } });
        if (r.sent) res.innerHTML = `<span class="text-success"><i class="fa fa-check me-1"></i>Sent to ${escapeHtml(ctx, r.to)}. Check the inbox.</span>`;
        else res.innerHTML = `<span class="text-danger"><i class="fa fa-times me-1"></i>Not sent: ${escapeHtml(ctx, r.error || "email is disabled or not configured")}</span>`;
      } catch (e) { res.innerHTML = `<span class="text-danger">${escapeHtml(ctx, e.message)}</span>`; }
    };
  }

  // ── Roles + permission matrix ──
  const ACTIONS = ["Read", "Create", "Edit", "Delete", "Approve", "FullControl"];
  // Friendly, business names for the internal permission-module codes (shown on the Roles & Permissions screen).
  const MODULE_LABELS = {
    Billing: "Client Invoices", Payments: "Client Payments", Procurement: "Procurement (PR / RFQ / PO / GRN)",
    Boq: "BOQ", Wbs: "WBS / Cost Codes", Rfi: "RFIs", Risk: "Risk Register", PunchList: "Punch List",
    DailyLogs: "Daily Logs", ChangeOrders: "Change Orders", SiteSurveys: "Site Surveys", Inquiries: "Inquiries",
    Estimation: "Estimation", Quotations: "Quotations", Projects: "Projects", Budgets: "Budgets", Progress: "Progress",
    Milestones: "Milestones", Contracts: "Contracts", Vendors: "Vendors", Inventory: "Inventory / Materials",
    Items: "Item Library", Expenses: "Expenses", Equipment: "Equipment", Resources: "Resources / Timesheets",
    Documents: "Documents", Clients: "Clients", Reports: "Reports & Dashboards", Settings: "Company Settings",
    Users: "User Management", Roles: "Role Management", ApprovalMatrix: "Approval Matrix", Numbering: "Numbering",
    Audit: "Audit Log", Departments: "Departments", Designations: "Designations",
  };
  const ACTION_LABELS = { Read: "View", Create: "Create", Edit: "Edit", Delete: "Delete", Approve: "Approve", FullControl: "Full access" };
  async function renderRoles(cfg, container, ctx) {
    const roleCfg = {
      title: "Roles", endpoint: "/roles", perm: "Roles",
      columns: [{ key: "name", label: "Role" }, { key: "description", label: "Description" }, { key: "isCheckerRole", label: "Approver", type: "bool" }, { key: "userCount", label: "Users" }],
      rowActions: [{ icon: "fa-shield-alt", title: "Permissions", perm: "Roles.Read", handler: (row) => openMatrix(row.id, ctx) }],
      fields: [{ key: "name", label: "Name", type: "text", required: true }, { key: "description", label: "Description", type: "text" }, { key: "isCheckerRole", label: "Approver role", type: "checkbox" }],
    };
    return renderList(roleCfg, container, ctx);
  }
  async function openMatrix(roleId, ctx) {
    let rows = [];
    try { rows = (await ctx.api(`/roles/${roleId}/permissions`)).data || []; } catch (e) { return toast(e.message, true); }
    const byMod = {}; rows.forEach((r) => { (byMod[r.module] = byMod[r.module] || {})[r.action] = r; });
    const modules = [...new Set(rows.map((r) => r.module))].sort((a, b) => (MODULE_LABELS[a] || a).localeCompare(MODULE_LABELS[b] || b));
    const header = `<th>Module</th>` + ACTIONS.map((a) => `<th class="text-center">${ACTION_LABELS[a] || a}</th>`).join("");
    const tbody = modules.map((m) => `<tr><td class="fw-bold">${MODULE_LABELS[m] || m}<br><small class="text-muted fw-normal">${m}</small></td>` + ACTIONS.map((a) => {
      const r = byMod[m][a];
      return r ? `<td class="text-center"><input type="checkbox" class="form-check-input" data-pid="${r.permissionId}" data-act="${a}" ${r.level !== "NoAccess" ? "checked" : ""}></td>` : `<td></td>`;
    }).join("") + `</tr>`).join("");
    const m = modal("Permissions", `<div class="table-responsive" style="max-height:55vh;overflow:auto;"><table class="table table-sm table-bordered mb-0"><thead><tr>${header}</tr></thead><tbody>${tbody}</tbody></table></div>`, "modal-xl");
    m.find("#crud-save").onclick = async () => {
      const items = Array.from(m.el.querySelectorAll("input[data-pid]")).map((cb) => ({ permissionId: Number(cb.dataset.pid), level: cb.checked ? cb.dataset.act : "NoAccess" }));
      try { await ctx.api(`/roles/${roleId}/permissions`, { method: "PUT", body: items }); m.close(); toast("Permissions updated."); }
      catch (e) { m.error(e.message); }
    };
  }

  // ── Client 360 overview ──
  async function openClientOverview(row, ctx) {
    let d;
    try { d = await ctx.api(`/clients/${row.id}/overview`); } catch (e) { return toast(e.message, true); }
    const s = d.stats, money = (n) => fmtNum(n) + " KD";
    const tile = (v, l) => `<div class="col-6 col-md-3 mb-2"><div class="border rounded p-2 text-center"><h4 class="mb-0">${v}</h4><small class="text-muted">${l}</small></div></div>`;
    const list = (title, items, cols) => `<h6 class="mt-3">${title}</h6>` + (items.length ? `<table class="table table-sm"><thead><tr>${cols.map((c) => `<th>${c.label}</th>`).join("")}</tr></thead><tbody>${items.map((it) => `<tr>${cols.map((c) => `<td>${cell(ctx, it[c.key], c.type)}</td>`).join("")}</tr>`).join("")}</tbody></table>` : `<p class="text-muted">None.</p>`);
    const body = `
      <h5>${escapeHtml(ctx, d.client.name)} <small class="text-muted">${d.client.clientCode}</small></h5>
      <div class="row mb-2">
        ${tile(s.totalProjects, "Projects")} ${tile(s.activeProjects, "Active")} ${tile(s.totalInquiries, "Inquiries")} ${tile(money(s.totalContractValue), "Contract value")}
        ${tile(money(s.totalInvoiced), "Invoiced")} ${tile(money(s.totalCollected), "Collected")} ${tile(money(s.outstanding), "Outstanding")} ${tile(s.completedProjects, "Completed")}
      </div>
      ${list("Inquiries", d.inquiries, [{ key: "inquiryNo", label: "No." }, { key: "projectName", label: "Project" }, { key: "status", label: "Status", type: "status" }])}
      ${list("Projects", d.projects, [{ key: "projectNo", label: "No." }, { key: "name", label: "Name" }, { key: "contractValue", label: "Value", type: "money" }, { key: "status", label: "Status", type: "status" }])}`;
    const m = modal("Client 360°", body, "modal-lg");
    m.find("#crud-save").remove(); m.el.querySelector(".modal-footer .btn-light").textContent = "Close";
  }

  async function quotationFromBoq(row, ctx) {
    try { const r = await ctx.api(`/quotations/from-boq/${row.id}`, { method: "POST" }); toast("Quotation " + r.quotationNo + " created"); location.hash = "#quotations"; }
    catch (e) { toast(e.message, true); }
  }
  // Live profitability strip under the quotation line-items: Revenue (Σ qty×rate), Cost (Σ qty×unit cost),
  // Profit, Margin %. Uses line totals before overall discount/VAT (VAT isn't yours). Green when profitable.
  function quotationProfitSummary(rows) {
    let revenue = 0, cost = 0;
    (rows || []).forEach((r) => { revenue += (+r.quantity || 0) * (+r.rate || 0); cost += (+r.quantity || 0) * (+r.unitCost || 0); });
    const profit = revenue - cost;
    const margin = revenue > 0 ? (profit / revenue) * 100 : 0;
    const cls = profit < 0 ? "text-danger" : "text-success";
    const cell = (label, val, extra) => `<div class="col"><div class="p-2 rounded" style="background:#f6f8fc;"><div class="text-muted small">${label}</div><div class="fw-bold ${extra || ""}">${val}</div></div></div>`;
    return `<div class="row g-2 text-center">
      ${cell("Revenue (rate)", fmtNum(revenue) + " KD")}
      ${cell("Cost", fmtNum(cost) + " KD")}
      ${cell("Profit", fmtNum(profit) + " KD", cls)}
      ${cell("Margin", (revenue > 0 ? margin.toFixed(1) + "%" : "—"), cls)}
    </div>`;
  }
  // ── Quotation landed-cost sheet (trading "cost sheet" model): logistics/fees/financing/overhead on top
  // of the line unit costs → landed cost, suggested sell price, TRUE margin vs the current quote. ──
  async function quotationCostSheet(row, ctx, reload) {
    let d;
    try { d = await ctx.api(`/quotations/${row.id}/cost-sheet`); } catch (e) { return toast(e.message, true); }
    const editable = row.status === "Draft" || row.status === "Returned";
    const num = (k, label, val, step) => `<div class="col-md-4 mb-2"><label class="form-label" style="font-size:12.5px;">${label}</label>
      <input type="number" min="0" step="${step || "0.001"}" class="form-control form-control-sm cs-in" id="cs_${k}" value="${val || 0}" ${editable ? "" : "disabled"}></div>`;
    const body = `
      <div class="row">
        <div class="col-md-4 mb-2"><label class="form-label" style="font-size:12.5px;">Incoterm</label>
          <select id="cs_incoterm" class="form-control form-control-sm" ${editable ? "" : "disabled"}>
            ${["", "EXW", "FOB", "CIF"].map((x) => `<option value="${x}" ${d.incoterm === x ? "selected" : ""}>${x || "—"}</option>`).join("")}
          </select></div>
        ${num("localTransportation", "Local transportation (KD)", d.localTransportation)}
        ${num("documentsFees", "Documents fees (KD)", d.documentsFees)}
        ${num("forwarding", "Forwarding (KD)", d.forwarding)}
        ${num("freight", "Freight (KD)", d.freight)}
        ${num("insurance", "Insurance (KD)", d.insurance)}
        ${num("charges", "Charges (KD)", d.charges)}
        ${num("clearingFees", "Clearing fees (KD)", d.clearingFees)}
        ${num("bankFeesPerMonth", "Bank fees / month (KD)", d.bankFeesPerMonth)}
        ${num("numberOfMonths", "Number of months", d.numberOfMonths, "1")}
        ${num("fluctuationPct", "Fluctuation % (of base cost)", d.fluctuationPct, "0.1")}
        ${num("overheadPct", "Overhead % (of base cost)", d.overheadPct, "0.1")}
        ${num("profitPct", "Profit % (on landed cost)", d.profitPct, "0.1")}
        <div class="col-md-8 mb-2"><label class="form-label" style="font-size:12.5px;">Notes</label>
          <input type="text" id="cs_notes" class="form-control form-control-sm" value="${G.esc(d.notes || "")}" ${editable ? "" : "disabled"}></div>
      </div>
      <div id="cs-strip" class="row g-2 text-center mt-1"></div>
      ${editable ? "" : '<p class="text-muted mt-2 mb-0" style="font-size:12px;">This quotation is ' + row.status + " — the cost sheet is locked with the document.</p>"}`;
    const m = modal(`Cost sheet — ${row.quotationNo}`, body, "modal-lg");
    const V = (k) => Number((m.find("#cs_" + k) || {}).value || 0);
    function strip() {
      const fixed = V("localTransportation") + V("documentsFees") + V("forwarding") + V("freight") + V("insurance") + V("charges") + V("clearingFees") + V("bankFeesPerMonth") * Math.max(0, V("numberOfMonths"));
      const extras = fixed + d.baseCost * (Math.max(0, V("fluctuationPct")) + Math.max(0, V("overheadPct"))) / 100;
      const landed = d.baseCost + extras;
      const suggested = landed * (1 + Math.max(0, V("profitPct")) / 100);
      const trueProfit = d.quotedSubTotal - landed;
      const marginPct = d.quotedSubTotal > 0 ? (trueProfit / d.quotedSubTotal) * 100 : 0;
      const cls = trueProfit < 0 ? "text-danger" : "text-success";
      const cell = (l, v, extra) => `<div class="col"><div class="p-2 rounded" style="background:#f6f8fc;"><div class="text-muted" style="font-size:11.5px;">${l}</div><div class="fw-bold ${extra || ""}" style="font-size:14px;">${v}</div></div></div>`;
      m.find("#cs-strip").innerHTML =
        cell("Base cost", fmtNum(d.baseCost) + " KD") +
        cell("Extras", fmtNum(extras) + " KD") +
        cell("Landed cost", fmtNum(landed) + " KD") +
        cell("Suggested price", fmtNum(suggested) + " KD") +
        cell("Quoted (sub-total)", fmtNum(d.quotedSubTotal) + " KD") +
        cell("True margin", (d.quotedSubTotal > 0 ? marginPct.toFixed(1) + "%" : "—"), cls);
    }
    m.el.querySelectorAll(".cs-in").forEach((el) => (el.oninput = strip));
    strip();
    const save = m.find("#crud-save");
    if (!editable) { if (save) save.remove(); }
    else if (save) save.onclick = async () => {
      const payload = {
        incoterm: m.find("#cs_incoterm").value || null,
        localTransportation: V("localTransportation"), documentsFees: V("documentsFees"), forwarding: V("forwarding"),
        freight: V("freight"), insurance: V("insurance"), charges: V("charges"), clearingFees: V("clearingFees"),
        bankFeesPerMonth: V("bankFeesPerMonth"), numberOfMonths: Math.round(V("numberOfMonths")),
        fluctuationPct: V("fluctuationPct"), overheadPct: V("overheadPct"), profitPct: V("profitPct"),
        notes: m.find("#cs_notes").value || null,
      };
      try { await ctx.api(`/quotations/${row.id}/cost-sheet`, { method: "PUT", body: payload }); m.close(); toast("Cost sheet saved — the quotation margin now includes these costs"); reload && reload(); }
      catch (e) { m.error(e.message); }
    };
  }

  async function reverseApproval(row, ctx, reload) {
    if (!ctx.user || !ctx.user.isSuperAdmin) return toast("Only a Super Admin can reverse an approval", true);
    if (row.status !== "Approved") return toast("Only an approved quotation can be reversed", true);
    if (!confirm(`Reverse the approval of ${row.quotationNo}?\n\nThis removes the auto-created project and returns the quotation to Draft. It only works if that project has no activity yet (no budget, POs, costs, invoices, etc.).`)) return;
    try { await ctx.api(`/quotations/${row.id}/reverse-approval`, { method: "POST" }); toast(`${row.quotationNo} reversed → Draft; the project was removed`); reload(); }
    catch (e) { toast(e.message, true); }
  }
  // ── Custody (Phase 2): hierarchical money accountability, anchored to a project Cost Center ──
  // Finance/Admin fund a holder; the holder spends (approved custody expenses), sub-assigns down, or returns;
  // the funder settles once every fils is accounted. All balance moves are server-side atomic.
  G.renderCustody = async function (cfg, container, ctx) {
    const canFund = can(ctx, "Custody.Create");
    const canApprove = can(ctx, "Custody.Approve");
    const money = (n) => fmtNum(n) + " KD";
    container.innerHTML = `
      <div class="form-head d-md-flex mb-4 align-items-start">
        <div class="me-auto"><h2 class="text-black font-w600 mb-1">Custody</h2>
          <p class="mb-0 text-muted">Entrusted money — for one project, several projects, or general use — every fils is spent, sub-assigned or returned before settlement.</p></div>
        ${canFund ? '<button id="cu-fund" class="btn btn-primary rounded"><i class="fa fa-plus me-2"></i>Fund custody</button>' : ""}
      </div>
      <ul class="nav nav-pills mb-3">
        <li class="nav-item"><a class="nav-link active" data-tab="assignments" href="javascript:void(0);">Assignments</a></li>
        <li class="nav-item"><a class="nav-link" data-tab="expenses" href="javascript:void(0);">Custody expenses</a></li>
        <li class="nav-item"><a class="nav-link" data-tab="returns" href="javascript:void(0);">Returns</a></li>
      </ul>
      <div id="cu-body"><div class="text-center py-5 text-muted">Loading…</div></div>`;
    const body = container.querySelector("#cu-body");
    let tab = "assignments";
    const tabs = container.querySelectorAll("[data-tab]");
    tabs.forEach((t) => (t.onclick = () => { tabs.forEach((x) => x.classList.remove("active")); t.classList.add("active"); tab = t.dataset.tab; load(); }));
    const fund = container.querySelector("#cu-fund");
    if (fund) fund.onclick = () => fundCustody(ctx, load);

    async function load() {
      body.innerHTML = '<div class="text-center py-5 text-muted">Loading…</div>';
      try { if (tab === "assignments") await loadAssignments(); else if (tab === "expenses") await loadExpenses(); else await loadReturns(); }
      catch (e) { body.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; }
    }

    async function loadAssignments() {
      const res = await ctx.api("/custody-assignments");
      const rows = res.data || [];
      const tr = rows.map((a) => {
        const acts = [];
        if (a.isMine && a.status === "Active") {
          acts.push(`<button class="btn btn-xs btn-primary me-1" data-exp="${a.id}" title="Record what you spent"><i class="fa fa-receipt"></i></button>`);
          acts.push(`<button class="btn btn-xs btn-outline-primary me-1" data-sub="${a.id}" title="Sub-assign part of it to someone"><i class="fa fa-share"></i></button>`);
          acts.push(`<button class="btn btn-xs btn-outline-success me-1" data-ret="${a.id}" title="Return unspent cash"><i class="fa fa-rotate-left"></i></button>`);
        }
        if (a.isIssuedByMe || can(ctx, "Custody.FullControl")) {
          if (canFund && (a.status === "Active" || a.status === "Exhausted")) acts.push(`<button class="btn btn-xs btn-outline-primary me-1" data-top="${a.id}" title="Top up"><i class="fa fa-plus"></i></button>`);
          if (a.status === "Active") acts.push(`<button class="btn btn-xs btn-outline-danger me-1" data-can="${a.id}" data-no="${G.esc(a.assignmentNo)}" title="Cancel (only if untouched)"><i class="fa fa-ban"></i></button>`);
          if (a.status !== "Settled" && a.status !== "Cancelled") acts.push(`<button class="btn btn-xs btn-success me-1" data-set="${a.id}" data-no="${G.esc(a.assignmentNo)}" title="Settle — every fils accounted"><i class="fa fa-flag-checkered"></i></button>`);
        }
        acts.push(`<a class="btn btn-xs btn-outline-info me-1" href="#custody/${a.id}" title="Spending breakdown — where every fils went"><i class="fa fa-magnifying-glass-dollar"></i></a>`);
        acts.push(`<button class="btn btn-xs btn-outline-secondary" data-hist="${a.id}" title="Movement history"><i class="fa fa-history"></i></button>`);
        return `<tr>
          <td class="fw-bold text-primary">${G.esc(a.assignmentNo)}${a.parentAssignmentId ? ' <span class="badge badge-light">sub</span>' : ""}</td>
          <td>${G.esc(a.assigneeName || "")}${a.isMine ? ' <span class="badge badge-info">me</span>' : ""}</td>
          <td>${G.esc(a.assignerName || "")}</td>
          <td title="${G.esc((a.projects || []).map((p) => p.no).join(", "))}">${G.esc(a.projectLabel || a.projectNo || "")}</td>
          <td><small>${G.esc(a.costCenterName || "—")}</small></td>
          <td class="text-end">${money(a.assigned)}</td><td class="text-end">${money(a.subAssigned)}</td>
          <td class="text-end">${money(a.spent)}</td><td class="text-end">${money(a.returned)}</td>
          <td class="text-end fw-bold ${a.available > 0 ? "text-success" : ""}">${money(a.available)}</td>
          <td>${cell(ctx, a.status, "status")}</td>
          <td class="text-end" style="white-space:nowrap">${acts.join("")}</td></tr>`;
      }).join("") || `<tr><td colspan="12" class="text-center text-muted py-4">No custody assignments${canFund ? " — click <b>Fund custody</b> to entrust money to someone." : "."}</td></tr>`;
      body.innerHTML = `<div class="card"><div class="card-body"><div class="table-responsive"><table class="table table-sm table-hover">
        <thead><tr><th>No.</th><th>Holder</th><th>Funded by</th><th>Project</th><th>Cost center</th>
        <th class="text-end">Assigned</th><th class="text-end">Sub-assigned</th><th class="text-end">Spent</th><th class="text-end">Returned</th><th class="text-end">Available</th><th>Status</th><th></th></tr></thead>
        <tbody>${tr}</tbody></table></div></div></div>`;
      const row = (id) => rows.find((x) => x.id == id);
      body.querySelectorAll("[data-exp]").forEach((b) => b.onclick = () => custodyRecordExpense(row(b.dataset.exp), ctx, load));
      body.querySelectorAll("[data-sub]").forEach((b) => b.onclick = () => custodySubAssign(row(b.dataset.sub), ctx, load));
      body.querySelectorAll("[data-ret]").forEach((b) => b.onclick = () => custodyReturnCash(row(b.dataset.ret), ctx, load));
      body.querySelectorAll("[data-top]").forEach((b) => b.onclick = () => custodyTopUp(row(b.dataset.top), ctx, load));
      body.querySelectorAll("[data-can]").forEach((b) => b.onclick = async () => {
        if (!confirm(`Cancel ${b.dataset.no}? Only possible while nothing was spent, sub-assigned or returned.`)) return;
        try { await ctx.api(`/custody-assignments/${b.dataset.can}/cancel`, { method: "POST" }); toast("Custody cancelled — funds reclaimed"); load(); } catch (e) { toast(e.message, true); }
      });
      body.querySelectorAll("[data-set]").forEach((b) => b.onclick = async () => {
        if (!confirm(`Settle ${b.dataset.no}?\n\nRequires a zero balance (all spent/returned) and all sub-custody settled.`)) return;
        try { await ctx.api(`/custody-assignments/${b.dataset.set}/settle`, { method: "POST" }); toast("Custody settled"); load(); } catch (e) { toast(e.message, true); }
      });
      body.querySelectorAll("[data-hist]").forEach((b) => b.onclick = () => custodyHistory(b.dataset.hist, ctx));
    }

    async function loadExpenses() {
      const res = await ctx.api("/custody-expenses");
      const rows = res.data || [];
      const uid = ctx.user && ctx.user.id;
      const tr = rows.map((e) => {
        const acts = [];
        if (e.status === "Draft") {
          acts.push(`<button class="btn btn-xs btn-primary me-1" data-sub="${e.id}" title="Submit for approval"><i class="fa fa-paper-plane"></i></button>`);
          acts.push(`<button class="btn btn-xs btn-outline-danger me-1" data-del="${e.id}" title="Delete draft"><i class="fa fa-times"></i></button>`);
        }
        if ((e.status === "Submitted" || e.status === "UnderReview") && canApprove) {
          acts.push(`<button class="btn btn-xs btn-success me-1" data-app="${e.id}" title="Approve — debits the custody + posts to the cost ledger"><i class="fa fa-check"></i></button>`);
          acts.push(`<button class="btn btn-xs btn-outline-danger me-1" data-rej="${e.id}" title="Reject"><i class="fa fa-times"></i></button>`);
        }
        const lineTip = (e.lines || []).map((l) => `${l.projectNo || ""} ${l.costCodeName || ""}: ${fmtNum(l.amount)} KD`).join("\n");
        return `<tr><td class="fw-bold text-primary">${G.esc(e.expenseNo)}</td><td>${G.esc(e.assignmentNo || "")}</td>
          <td>${G.esc(e.holderName || "")}</td><td title="${G.esc(lineTip)}"><small>${G.esc(e.costCodeName || "")}</small></td>
          <td class="text-end">${money(e.amount)}</td><td>${G.esc((e.expenseDate || "").slice(0, 10))}</td>
          <td>${G.esc(e.description || "—")}</td><td>${cell(ctx, e.status, "status")}</td>
          <td class="text-end" style="white-space:nowrap">${acts.join("")}</td></tr>`;
      }).join("") || '<tr><td colspan="9" class="text-center text-muted py-4">No custody expenses yet — holders record them from the Assignments tab.</td></tr>';
      body.innerHTML = `<div class="card"><div class="card-body"><div class="table-responsive"><table class="table table-sm table-hover">
        <thead><tr><th>No.</th><th>Custody</th><th>Holder</th><th>Cost code</th><th class="text-end">Amount</th><th>Date</th><th>Description</th><th>Status</th><th></th></tr></thead>
        <tbody>${tr}</tbody></table></div></div></div>`;
      body.querySelectorAll("[data-sub]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/custody-expenses/${b.dataset.sub}/submit`, { method: "POST" }); toast("Sent for approval"); load(); } catch (e) { toast(e.message, true); } });
      body.querySelectorAll("[data-del]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/custody-expenses/${b.dataset.del}`, { method: "DELETE" }); toast("Draft deleted"); load(); } catch (e) { toast(e.message, true); } });
      body.querySelectorAll("[data-app]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/custody-expenses/${b.dataset.app}/approve`, { method: "POST" }); toast("Approved — custody debited and cost posted"); load(); } catch (e) { toast(e.message, true); } });
      body.querySelectorAll("[data-rej]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/custody-expenses/${b.dataset.rej}/reject`, { method: "POST" }); toast("Rejected"); load(); } catch (e) { toast(e.message, true); } });
    }

    async function loadReturns() {
      const res = await ctx.api("/custody-returns");
      const rows = res.data || [];
      const tr = rows.map((r) => {
        const acts = r.status === "Submitted"
          ? `<button class="btn btn-xs btn-success me-1" data-app="${r.id}" title="Confirm you RECEIVED the cash"><i class="fa fa-check"></i></button>
             <button class="btn btn-xs btn-outline-danger" data-rej="${r.id}" title="Reject"><i class="fa fa-times"></i></button>` : "";
        return `<tr><td class="fw-bold text-primary">${G.esc(r.returnNo)}</td><td>${G.esc(r.assignmentNo || "")}</td>
          <td>${G.esc(r.holderName || "")}</td><td class="text-end">${money(r.amount)}</td>
          <td>${G.esc((r.returnDate || "").slice(0, 10))}</td><td>${G.esc(r.note || "—")}</td>
          <td>${cell(ctx, r.status, "status")}</td><td class="text-end">${acts}</td></tr>`;
      }).join("") || '<tr><td colspan="8" class="text-center text-muted py-4">No returns — holders return unspent cash from the Assignments tab; the funder confirms receipt here.</td></tr>';
      body.innerHTML = `<div class="card"><div class="card-body"><div class="table-responsive"><table class="table table-sm table-hover">
        <thead><tr><th>No.</th><th>Custody</th><th>Returned by</th><th class="text-end">Amount</th><th>Date</th><th>Note</th><th>Status</th><th></th></tr></thead>
        <tbody>${tr}</tbody></table></div></div></div>`;
      body.querySelectorAll("[data-app]").forEach((b) => b.onclick = async () => {
        if (!confirm("Confirm you have physically RECEIVED this cash? The custody balance moves only after this.")) return;
        try { await ctx.api(`/custody-returns/${b.dataset.app}/approve`, { method: "POST" }); toast("Receipt confirmed — balances updated"); load(); } catch (e) { toast(e.message, true); }
      });
      body.querySelectorAll("[data-rej]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/custody-returns/${b.dataset.rej}/reject`, { method: "POST" }); toast("Return rejected"); load(); } catch (e) { toast(e.message, true); } });
    }

    await load();
    return true;
  };

  // Fund a ROOT custody. Project is OPTIONAL (2026-07-08): tick ONE project (cost-center earmark
  // available), tick SEVERAL (multi-project scope), or tick none (general custody — any project).
  async function fundCustody(ctx, reload) {
    let people = [], projects = [];
    try {
      people = ((await ctx.api("/users/approvers")).data || []);
      projects = ((await ctx.api("/projects?pageSize=200")).data || []);
    } catch (e) { return toast(e.message, true); }
    const projBoxes = projects.map((p) => `<label class="d-flex align-items-center py-1 px-2 m-0" style="cursor:pointer;gap:8px;">
        <input type="checkbox" class="form-check-input m-0" data-proj="${p.id}"><span>${G.esc(p.projectNo + " · " + p.name)}</span></label>`).join("")
      || '<div class="text-muted small p-2">No projects yet.</div>';
    const body = `
      <div class="mb-3"><label class="form-label">Who will hold the money? <span class="text-danger">*</span></label>
        <select id="cu-assignee" class="form-control"><option value="">— pick a person —</option>${people.map((u) => `<option value="${u.id}">${G.esc(u.fullName)}</option>`).join("")}</select></div>
      <div class="mb-3"><label class="form-label">Projects <small class="text-muted">(optional — tick one or more; leave empty for a GENERAL custody usable on any project)</small></label>
        <div class="border rounded">
          <button type="button" id="cu-projbtn" class="btn btn-light w-100 d-flex justify-content-between align-items-center" style="border:0;"><span id="cu-projlabel">Any project</span><i class="fa fa-angle-down"></i></button>
          <div id="cu-projlist" class="border-top" style="display:none;max-height:220px;overflow:auto;">${projBoxes}</div>
        </div></div>
      <div class="mb-3" id="cu-ccwrap" style="display:none;"><label class="form-label">Cost center <small class="text-muted">(optional earmark — available when exactly one project is ticked)</small></label>
        <select id="cu-cc" class="form-control"><option value="">— no earmark —</option></select></div>
      <div class="mb-3"><label class="form-label">Amount (KD) <span class="text-danger">*</span></label><input id="cu-amount" type="number" class="form-control" min="0" step="0.001"></div>
      <div class="mb-3"><label class="form-label">Purpose</label><input id="cu-purpose" type="text" class="form-control"></div>`;
    const m = modal("Fund custody", body);
    const $ = (s) => m.el.querySelector(s);
    $("#cu-projbtn").onclick = () => { const l = $("#cu-projlist"); l.style.display = l.style.display === "none" ? "" : "none"; };
    const checked = () => Array.from(m.el.querySelectorAll("[data-proj]:checked")).map((c) => Number(c.dataset.proj));
    async function sync() {
      const ids = checked();
      $("#cu-projlabel").textContent = ids.length === 0 ? "Any project"
        : ids.length === 1 ? ((projects.find((p) => p.id === ids[0]) || {}).projectNo || "1 project")
        : ids.length + " projects selected";
      const wrap = $("#cu-ccwrap"), sel = $("#cu-cc");
      if (ids.length === 1) {
        wrap.style.display = "";
        sel.innerHTML = '<option value="">— no earmark —</option>';
        try { const r = await ctx.api(`/cost-centers?projectId=${ids[0]}`); (r.data || []).forEach((cc) => { const o = document.createElement("option"); o.value = cc.id; o.textContent = `${cc.code} · ${cc.name} (${fmtNum(cc.available)} KD available)`; sel.appendChild(o); }); } catch (e) { /* ignore */ }
      } else { wrap.style.display = "none"; sel.innerHTML = '<option value=""></option>'; }
    }
    m.el.querySelectorAll("[data-proj]").forEach((c) => (c.onchange = sync));
    m.find("#crud-save").onclick = async () => {
      const ids = checked();
      if (!$("#cu-assignee").value) return m.error("Pick who will hold the money");
      const payload = {
        assigneeId: Number($("#cu-assignee").value),
        projectIds: ids,
        costCenterId: ids.length === 1 && $("#cu-cc").value ? Number($("#cu-cc").value) : null,
        amount: Number($("#cu-amount").value || 0),
        purpose: $("#cu-purpose").value || null,
      };
      try { await ctx.api("/custody-assignments", { method: "POST", body: payload }); m.close(); toast("Custody funded"); reload(); }
      catch (e) { m.error(e.message); }
    };
  }

  function custodySubAssign(a, ctx, reload) {
    openForm({
      title: "Sub-assign custody",
      endpoint: `/custody-assignments/${a.id}/sub-assignments`,
      fields: [
        { key: "assigneeId", label: "Hand part of it to", type: "select", required: true, optionsFrom: PEOPLE_OPT },
        { key: "amount", label: `Amount (KD) — ${fmtNum(a.available)} available`, type: "number", required: true },
        { key: "purpose", label: "Purpose", type: "text" },
      ],
    }, null, ctx, reload);
  }

  function custodyTopUp(a, ctx, reload) {
    openForm({
      title: "Top up custody",
      endpoint: `/custody-assignments/${a.id}/topup`,
      fields: [
        { key: "amount", label: "Amount (KD)", type: "number", required: true },
        { key: "note", label: "Note", type: "text" },
      ],
    }, null, ctx, reload);
  }

  function custodyReturnCash(a, ctx, reload) {
    openForm({
      title: "Return unspent cash",
      endpoint: "/custody-returns",
      fields: [
        { key: "custodyAssignmentId", label: "Custody", type: "select", required: true, options: [{ value: a.id, text: a.assignmentNo }], default: a.id },
        { key: "amount", label: `Amount (KD) — ${fmtNum(a.available)} available`, type: "number", required: true },
        { key: "note", label: "Note", type: "text", help: "The person who funded you must confirm they received the cash before the balance moves." },
      ],
    }, null, ctx, reload);
  }

  // Record a custody expense as LINE ITEMS: split one recording across several projects and cost codes
  // (one approval, one custody debit of the total, one ledger entry per line). Rules the server enforces:
  // every line's project must be inside the custody's scope AND (for non-admins) a project the recorder
  // is assigned to; each cost code must belong to its line's project.
  async function custodyRecordExpense(a, ctx, reload) {
    const custodyField = { key: "custodyAssignmentId", label: "Custody", type: "select", required: true, options: [{ value: a.id, text: `${a.assignmentNo} (${fmtNum(a.available)} KD available)` }], default: a.id };
    const headFields = [
      { key: "expenseDate", label: "Date", type: "date" },
      { key: "description", label: "Overall description", type: "text" },
      // Traceability (custody-breakdown enhancement): what kind of spend, and from whom — optional but recommended.
      { key: "categoryId", label: "Category (optional)", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/expense-categories", value: "id", text: "name" } },
      { key: "vendorId", label: "Vendor / shop (optional)", type: "select", numeric: true, allowBlank: true, optionsFrom: { endpoint: "/vendors", value: "id", text: "name" } },
    ];
    if (a.projectId) {
      // Single-project custody: no project column — split across that project's cost codes only.
      let codes = [];
      try { codes = ((await ctx.api(`/cost-codes?projectId=${a.projectId}`)).data || []).filter((c) => c.projectId && (!a.costCenterId || !c.costCenterId || c.costCenterId == a.costCenterId)); } catch (e) { /* ignore */ }
      if (!codes.length) return toast("The custody's project has no cost codes yet — set up the project budget first", true);
      openForm({
        title: "Record custody expense", endpoint: "/custody-expenses", modalSize: "modal-lg",
        fields: [custodyField, ...headFields,
          { key: "lines", label: "What was the money spent on? (add a row per cost code)", type: "lines", lineColumns: [
            { key: "costCodeId", label: "Cost code", type: "select", numeric: true, options: codes.map((c) => ({ value: c.id, text: c.code + " · " + c.name })), width: "220px" },
            { key: "costType", label: "Type", type: "select", options: COST_TYPE, width: "120px" },
            { key: "amount", label: "Amount (KD)", type: "number", width: "120px" },
            { key: "description", label: "Detail", type: "text" },
          ] }],
      }, null, ctx, reload);
      return;
    }
    // Multi-project / general custody: projects limited to (custody scope ∩ YOUR assigned projects —
    // /projects is already membership-scoped for non-admins). Cost codes are prefixed with their project.
    let visible = [];
    try { visible = ((await ctx.api("/projects?pageSize=200")).data || []); } catch (e) { /* ignore */ }
    let allowed = visible;
    if (a.projects && a.projects.length) {
      const scopeIds = a.projects.map((p) => p.id);
      allowed = visible.filter((p) => scopeIds.includes(p.id));
    }
    if (!allowed.length) return toast("None of this custody's projects are assigned to you — ask an administrator to add you to the project team", true);
    const codeOpts = [];
    for (const p of allowed) {
      try {
        const r = await ctx.api(`/cost-codes?projectId=${p.id}`);
        ((r.data || []).filter((c) => c.projectId)).forEach((c) => codeOpts.push({ value: c.id, text: p.projectNo + " · " + c.code + " · " + c.name, projectId: p.id }));
      } catch (e) { /* ignore */ }
    }
    if (!codeOpts.length) return toast("Your projects have no cost codes yet — set up their budgets first", true);
    openForm({
      title: "Record custody expense", endpoint: "/custody-expenses", modalSize: "modal-xl",
      fields: [custodyField, ...headFields,
        { key: "lines", label: "What was the money spent on? (add a row per project / cost code — pick the cost code matching the row's project)", type: "lines", lineColumns: [
          { key: "projectId", label: "Project", type: "select", numeric: true, options: allowed.map((p) => ({ value: p.id, text: p.projectNo + " · " + p.name })), width: "200px" },
          { key: "costCodeId", label: "Cost code (project · code)", type: "select", numeric: true, options: codeOpts, width: "260px", filterBy: { column: "projectId", prop: "projectId" } },
          { key: "costType", label: "Type", type: "select", options: COST_TYPE, width: "120px" },
          { key: "amount", label: "Amount (KD)", type: "number", width: "120px" },
          { key: "description", label: "Detail", type: "text" },
        ] }],
    }, null, ctx, reload);
  }

  async function custodyHistory(id, ctx) {
    let d; try { d = await ctx.api(`/custody-assignments/${id}`); } catch (e) { return toast(e.message, true); }
    const a = d.assignment || {};
    const rows = (d.entries || []).map((e) => `<tr><td>${G.esc((e.whenUtc || "").slice(0, 16).replace("T", " "))}</td>
      <td><span class="badge badge-light">${G.esc(e.type)}</span></td><td class="text-end">${fmtNum(e.amount)} KD</td><td>${G.esc(e.note || "—")}</td></tr>`).join("")
      || '<tr><td colspan="4" class="text-center text-muted py-3">No movements yet.</td></tr>';
    const kids = (d.children || []).map((c) => `<li>${G.esc(c.assignmentNo)} → ${G.esc(c.assigneeName || "")} · ${fmtNum(c.assigned)} KD (${G.esc(c.status)})</li>`).join("");
    modal(`Custody ${G.esc(a.assignmentNo || "")} — history`, `
      <p class="mb-2"><b>${G.esc(a.assigneeName || "")}</b> · ${G.esc(a.costCenterName || "")} · Available <b>${fmtNum(a.available)} KD</b></p>
      ${kids ? `<p class="mb-2 text-muted">Sub-custody:</p><ul>${kids}</ul>` : ""}
      <div class="table-responsive"><table class="table table-sm table-bordered mb-0">
        <thead><tr><th>When</th><th>Type</th><th class="text-end">Amount</th><th>Note</th></tr></thead><tbody>${rows}</tbody></table></div>`, "modal-lg");
  }
  function recordPayment(row, ctx, reload) {
    openForm(G.modules.payments, null, ctx, () => { reload && reload(); }, { values: { invoiceId: row.id, amount: row.outstanding }, lock: ["invoiceId"] });
  }
  async function reverseInvoiceApproval(row, ctx, reload) {
    if (!ctx.user || !ctx.user.isSuperAdmin) return toast("Only a Super Admin can reverse an approval", true);
    if (row.status !== "Approved") return toast("Only an approved invoice can be reversed", true);
    if (!confirm(`Reverse the approval of ${row.invoiceNo}?\n\nThis returns the invoice to Draft so it can be corrected and re-submitted. It only works when there are no payments on it, it's the latest approved invoice on the project, and no released retention depends on it. Any advance it recovered is returned.`)) return;
    try { await ctx.api(`/invoices/${row.id}/reverse-approval`, { method: "POST" }); toast(`${row.invoiceNo} reversed → Draft`); reload(); }
    catch (e) { toast(e.message, true); }
  }
  // Invoice line items come from the project's approved quotation: picking a project fills the Schedule of Values
  // (description + contract value + %-already-billed) so the user only enters this period's % complete. Only fills a
  // fresh/new invoice — an existing invoice's saved lines are left untouched (the lines table is only rebuilt on a Draft add).
  async function fillInvoiceFromQuotation(projectId, form, ctx) {
    if (!projectId) return;
    let t;
    try { t = await ctx.api("/invoices/from-quotation/" + projectId); }
    catch (e) { toast(e.message || "No approved quotation to bill from — add the schedule of values manually."); return; }
    const set = (k, v) => { const el = form.querySelector("#fld_" + k); if (el && v != null) el.value = v; };
    set("retentionPct", t.retentionPct); set("vatPct", t.vatPct);
    const lf = G.modules.invoices.fields.find((f) => f.type === "lines");
    const table = form.querySelector('[data-lines="lines"]');
    if (table && lf) {
      // %complete starts at what's already billed (so "This period" starts at 0); the user bumps it up to this period's level.
      table.querySelector("tbody").innerHTML = (t.lines || [])
        .map((r) => lineRow(ctx, lf, { description: r.description, scheduledValue: r.scheduledValue, previousPct: r.previousPct, percentComplete: r.previousPct }))
        .join("");
      table.dispatchEvent(new Event("input"));
    }
  }
  async function receivePo(row, ctx) {
    try { const r = await ctx.api(`/goods-receipts/receive-po/${row.id}`, { method: "POST" }); toast("Goods received · " + r.grnNo); location.hash = "#goods-receipts"; }
    catch (e) { toast(e.message, true); }
  }
  async function invoiceFromPo(row, ctx) {
    try { const r = await ctx.api(`/vendor-invoices/from-po/${row.id}`, { method: "POST" }); toast("Invoice " + r.vendorInvNo + " created — submit & approve to post Actuals"); location.hash = "#vendor-invoices"; }
    catch (e) { toast(e.message, true); }
  }
  async function approveConsumption(row, ctx, reload) {
    try { await ctx.api(`/consumption/${row.id}/approve`, { method: "POST" }); toast("Posted to the cost ledger"); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function postTransfer(row, ctx, reload) {
    try { await ctx.api(`/stock-transfers/${row.id}/post`, { method: "POST" }); toast("Transfer posted — stock moved between warehouses"); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function rfqSeedFromMr(row, ctx, reload) {
    try {
      const mrs = ((await ctx.api(`/material-requests?projectId=${row.projectId}&pageSize=100`)).data || []);
      if (!mrs.length) return toast(G.t ? G.t("No material requests on this project to seed from.") : "No material requests on this project to seed from.", true);
      const opts = mrs.map((m) => `<option value="${m.id}">${G.esc(m.mrNo + (m.requiredDate ? " · " + String(m.requiredDate).slice(0, 10) : ""))}</option>`).join("");
      const m = modal(`${G.t ? G.t("Seed RFQ items from a Material Request") : "Seed RFQ items from a Material Request"} — ${G.esc(row.rfqNo)}`,
        `<div class="form-group mb-0"><label class="form-label">${G.t ? G.t("Material Request") : "Material Request"}</label>
         <select id="rfq-mr" class="form-control">${opts}</select>
         <small class="text-muted d-block mt-1">${G.t ? G.t("Copies the request's line items into this RFQ's shared scope.") : "Copies the request's line items into this RFQ's shared scope."}</small></div>`, "modal-md");
      const save = m.find("#crud-save"); if (save) { save.textContent = G.t ? G.t("Seed items") : "Seed items"; save.onclick = async () => {
        const mrId = Number(m.find("#rfq-mr").value); if (!mrId) return;
        save.disabled = true;
        try { await ctx.api(`/rfqs/${row.id}/seed-from-mr/${mrId}`, { method: "POST" }); toast(G.t ? G.t("RFQ items seeded.") : "RFQ items seeded."); m.close(); reload && reload(); }
        catch (e) { m.error(e.message); save.disabled = false; }
      }; }
    } catch (e) { toast(e.message, true); }
  }
  // ── BOQ → RFQ mapping: when a project is picked in the RFQ form, offer its APPROVED BOQ items as a
  //    checklist (all/some, editable qty) that fills the scope lines — no manual re-entry. ──
  async function rfqBoqLoader(m, row, ctx) {
    const T = (s) => (G.t ? G.t(s) : s);
    const projSel = m.el.querySelector("#fld_projectId");
    const linesGroup = m.el.querySelector('[data-lines="lines"]');
    if (!projSel || !linesGroup) return;
    const host = document.createElement("div");
    linesGroup.closest(".form-group").before(host);
    let items = [], boqNo = null;

    const renderPanel = () => {
      if (!items.length) { host.innerHTML = ""; return; }
      host.innerHTML = `<div class="alert alert-info py-2 px-3 mb-2 d-flex justify-content-between align-items-center flex-wrap" style="gap:6px">
          <span><i class="fa fa-file-lines me-1"></i>${T("Approved BOQ")} <b>${G.esc(boqNo)}</b> — ${items.length} ${T("item(s) available for this project.")}</span>
          <button type="button" id="boq-toggle" class="btn btn-sm btn-primary">${T("Select BOQ items")}</button>
        </div>
        <div id="boq-pick" style="display:none" class="border rounded p-2 mb-2">
          <div class="table-responsive" style="max-height:260px;overflow:auto"><table class="table table-sm table-bordered mb-1">
            <thead class="table-light"><tr><th style="width:34px"><input type="checkbox" id="boq-all" checked></th>
              <th>#</th><th>${T("Description")}</th><th style="width:110px">${T("Qty")}</th><th>${T("Unit")}</th><th class="text-end">${T("Est. unit cost")}</th></tr></thead>
            <tbody>${items.map((it, i) => `<tr>
              <td><input type="checkbox" class="boq-ck" data-i="${i}" checked></td>
              <td>${it.itemNo || i + 1}</td><td>${G.esc(it.description)}</td>
              <td><input type="number" step="0.001" class="form-control form-control-sm" data-qty="${i}" value="${it.quantity}"></td>
              <td>${G.esc(it.unit || "")}</td><td class="text-end text-muted">${it.estimatedUnitCost != null ? G.fmtNum(it.estimatedUnitCost) : "—"}</td></tr>`).join("")}
            </tbody></table></div>
          <div class="text-end"><button type="button" id="boq-add" class="btn btn-sm btn-success">${T("Add selected items to the RFQ")}</button></div>
        </div>`;
      host.querySelector("#boq-toggle").onclick = () => { const p = host.querySelector("#boq-pick"); p.style.display = p.style.display === "none" ? "" : "none"; };
      host.querySelector("#boq-all").onchange = (e) => host.querySelectorAll(".boq-ck").forEach((c) => c.checked = e.target.checked);
      host.querySelector("#boq-add").onclick = () => {
        const table = m.el.querySelector('[data-lines="lines"]');
        const addBtn = m.el.querySelector('[data-add-line="lines"]');
        let added = 0;
        host.querySelectorAll(".boq-ck:checked").forEach((c) => {
          const it = items[Number(c.dataset.i)];
          const qty = +host.querySelector(`[data-qty="${c.dataset.i}"]`).value || it.quantity;
          addBtn.click();
          const tr = table.querySelector("tbody tr:last-child");
          const set = (key, val) => { const inp = tr.querySelector(`[data-lf="${key}"]`); if (inp && val != null && val !== "") { inp.value = val; } };
          set("description", it.description); set("itemId", it.itemId); set("unit", it.unit);
          set("quantity", qty); set("estimatedUnitCost", it.estimatedUnitCost);
          const cc = tr.querySelector('[data-lf="costCodeId"]'); if (cc && it.costCodeId != null) cc.value = String(it.costCodeId);
          // Trace the scope line back to its BOQ line — the key that lets awarded prices flow into the quotation.
          const hid = document.createElement("input");
          hid.type = "hidden"; hid.value = String(it.boqLineId);
          hid.setAttribute("data-lf", "boqLineId"); hid.setAttribute("data-num", "");
          tr.querySelector("td").appendChild(hid);
          added++;
        });
        table.dispatchEvent(new Event("input", { bubbles: true }));
        host.querySelector("#boq-pick").style.display = "none";
        toast(added + " " + T("BOQ item(s) added to the RFQ scope."));
      };
    };

    const boqSel = m.el.querySelector("#fld_boqId");
    const load = async () => {
      items = []; boqNo = null;
      // Dual-mode source: the project (Mode B) wins when both are set; otherwise the approved BOQ (Mode A tender).
      const qs = projSel.value ? `projectId=${projSel.value}` : (boqSel && boqSel.value ? `boqId=${boqSel.value}` : null);
      if (qs) { try { const res = await ctx.api(`/rfqs/boq-items?${qs}`); items = res.data || []; boqNo = res.boqNo; } catch (e) { /* no BOQ — hide */ } }
      renderPanel();
    };
    projSel.addEventListener("change", load);
    if (boqSel) boqSel.addEventListener("change", load);
    await load();
  }

  // ── BOQ → Quotation LINKED loading (V2, kills the unlinked-lines trap): in the Add/Edit quotation form,
  //    picking a BOQ offers its approved lines pre-costed from the estimation, each carrying its boqLineId. ──
  async function quotationBoqLoader(m, row, ctx) {
    const T = (s) => (G.t ? G.t(s) : s);
    const boqSel = m.el.querySelector("#fld_boqId");
    const linesGroup = m.el.querySelector('[data-lines="lines"]');
    if (!boqSel || !linesGroup) return;
    const host = document.createElement("div");
    linesGroup.closest(".form-group").before(host);
    const load = async () => {
      host.innerHTML = "";
      if (!boqSel.value) return;
      let res; try { res = await ctx.api(`/quotations/boq-lines/${boqSel.value}`); } catch (e) { return; }
      const items = res.data || [];
      if (!res.approved || !items.length) return;
      host.innerHTML = `<div class="alert alert-info py-2 px-3 mb-2 d-flex justify-content-between align-items-center flex-wrap" style="gap:6px">
        <span><i class="fa fa-link me-1"></i>${T("BOQ")} <b>${G.esc(res.boqNo)}</b> — ${items.length} ${T("item(s) can be loaded LINKED (keeps costing + RFQ mapping intact).")}</span>
        <button type="button" id="qbl-add" class="btn btn-sm btn-primary">${T("Load BOQ items (linked)")}</button></div>`;
      host.querySelector("#qbl-add").onclick = () => {
        const table = m.el.querySelector('[data-lines="lines"]');
        const addBtn = m.el.querySelector('[data-add-line="lines"]');
        items.forEach((it) => {
          addBtn.click();
          const tr = table.querySelector("tbody tr:last-child");
          const set = (k, v) => { const e = tr.querySelector(`[data-lf="${k}"]`); if (e && v != null && v !== "") e.value = v; };
          set("description", it.description); set("itemId", it.itemId); set("unit", it.unit);
          set("quantity", it.quantity); set("unitCost", it.unitCost); set("rate", it.rate);
          const hid = document.createElement("input");
          hid.type = "hidden"; hid.value = String(it.boqLineId);
          hid.setAttribute("data-lf", "boqLineId"); hid.setAttribute("data-num", "");
          tr.querySelector("td").appendChild(hid);
        });
        table.dispatchEvent(new Event("input", { bubbles: true }));
        toast(items.length + " " + T("BOQ item(s) loaded with their links intact."));
        host.innerHTML = "";
      };
    };
    boqSel.addEventListener("change", load);
    if (!row) await load();   // add-mode: offer immediately for the pre-selected BOQ
  }

  // ── RFQ → Quotation costing notice: when editing a quotation whose BOQ items have RFQ pricing on the won
  //    project, surface it with one-click adoption INTO the open form (saved via the normal Save path). ──
  async function quotationRfqNotice(m, row, ctx) {
    const T = (s) => (G.t ? G.t(s) : s);
    if (!row || !row.id || !row.projectId) return;   // create mode / not won yet → nothing to compare
    let res; try { res = await ctx.api(`/quotations/${row.id}/rfq-costs`); } catch (e) { return; }
    const rows = (res.data || []).filter((r) => r.rfqCost !== r.currentCost);
    if (!rows.length) return;
    const strip = document.createElement("div");
    strip.className = "alert alert-warning py-2 px-3 mb-2";
    strip.innerHTML = `<i class="fa fa-right-left me-1"></i>${T("Procurement (RFQ) pricing exists for")} <b>${rows.length}</b> ${T("item(s) and differs from the entered cost.")}
      <button type="button" id="qr-apply" class="btn btn-sm btn-outline-primary ms-2">${T("Use RFQ costs in this form")}</button>
      <span class="text-muted fs-12 ms-1">${T("or keep your manual costs — nothing changes unless you apply & save.")}</span>`;
    m.el.querySelector(".modal-body").prepend(strip);
    strip.querySelector("#qr-apply").onclick = () => {
      // Match form rows to quotation lines by position (form renders lines in DTO order).
      const lineIds = (row.lines || []).map((l) => l.id);
      const trs = [...m.el.querySelectorAll('[data-lines="lines"] tbody tr')];
      let applied = 0;
      rows.forEach((r) => {
        const idx = lineIds.indexOf(r.quotationLineId);
        if (idx < 0 || !trs[idx]) return;
        const cost = trs[idx].querySelector('[data-lf="unitCost"]'); if (cost) cost.value = r.rfqCost;
        const src = trs[idx].querySelector('[data-lf="costSource"]'); if (src) src.value = "Rfq";
        applied++;
      });
      const table = m.el.querySelector('[data-lines="lines"]'); if (table) table.dispatchEvent(new Event("input", { bubbles: true }));
      toast(applied + " " + T("line cost(s) updated from RFQ pricing — review and Save."));
      strip.remove();
    };
  }

  // ── Quotation ↔ RFQ cost comparison (row action): manual vs procurement price per BOQ item, apply selected
  //    server-side (costing metadata only — client rates untouched, works on any status, audited). ──
  async function quotationRfqCompare(row, ctx, reload) {
    const T = (s) => (G.t ? G.t(s) : s);
    try {
      const res = await ctx.api(`/quotations/${row.id}/rfq-costs`);
      const rows = res.data || [];
      if (!rows.length) return toast(T("No RFQ pricing found for this quotation's BOQ items yet."), true);
      const body = `<p class="text-muted fs-13 mb-2">${T("Procurement pricing from the project's RFQs, next to the cost entered on this quotation. Apply what you trust — client rates are never changed.")}</p>
        <div class="table-responsive"><table class="table table-sm table-bordered mb-2">
        <thead class="table-light"><tr><th style="width:34px"><input type="checkbox" id="qc-all" checked></th>
          <th>${T("Item")}</th><th class="text-end">${T("Quotation cost")}</th><th>${T("Source")}</th>
          <th class="text-end">${T("RFQ price")}</th><th>${T("From")}</th><th class="text-end">${T("Variance")}</th></tr></thead>
        <tbody>${rows.map((r, i) => `<tr>
          <td><input type="checkbox" class="qc-ck" data-id="${r.quotationLineId}" ${r.rfqCost !== r.currentCost ? "checked" : ""}></td>
          <td>${G.esc(r.description)}</td>
          <td class="text-end">${G.fmtNum(r.currentCost)}</td><td class="fs-12">${T(r.costSource === "Rfq" ? "RFQ based" : r.costSource)}</td>
          <td class="text-end"><b>${G.fmtNum(r.rfqCost)}</b>${r.isAwarded ? ` <span class="badge badge-success">${T("awarded")}</span>` : ` <span class="badge badge-light">${T("lowest bid")}</span>`}</td>
          <td class="fs-12">${G.esc(r.rfqNo)} · ${G.esc(r.vendorName)}</td>
          <td class="text-end ${r.variancePct > 0 ? "text-danger" : "text-success"}">${r.variancePct != null ? (r.variancePct > 0 ? "+" : "") + G.fmtNum(r.variancePct) + "%" : "—"}</td></tr>`).join("")}
        </tbody></table></div>`;
      const m = modal(`${T("RFQ cost check")} — ${G.esc(row.quotationNo)}`, body, "modal-xl");
      m.el.querySelector("#qc-all").onchange = (e) => m.el.querySelectorAll(".qc-ck").forEach((c) => c.checked = e.target.checked);
      const save = m.find("#crud-save");
      if (save) { save.textContent = T("Apply selected RFQ costs"); save.onclick = async () => {
        const ids = [...m.el.querySelectorAll(".qc-ck:checked")].map((c) => Number(c.dataset.id));
        if (!ids.length) return;
        save.disabled = true;
        try { const r = await ctx.api(`/quotations/${row.id}/apply-rfq-costs`, { method: "POST", body: { lineIds: ids } });
          toast(r.applied + " " + T("line cost(s) updated from RFQ pricing.")); m.close(); reload && reload(); }
        catch (e) { m.error(e.message); save.disabled = false; }
      }; }
    } catch (e) { toast(e.message, true); }
  }

  // Vendor performance scorecard (RFQ Phase 4): live-computed metrics from the sourcing + delivery trail.
  // The 0–5 score is a SUGGESTION shown beside the manually set Rating — it never overwrites it.
  async function vendorScorecard(row, ctx) {
    const T = (s) => (G.t ? G.t(s) : s);
    try {
      const p = await ctx.api(`/vendors/${row.id}/performance`);
      const pct = (v) => (v == null ? "—" : G.fmtNum(v) + "%");
      const num = (v) => (v == null ? "—" : G.fmtNum(v));
      const stars = Math.round(p.score);
      const starHtml = [1, 2, 3, 4, 5].map((i) => `<i class="fa fa-star ${i <= stars ? "text-warning" : "text-muted"}"></i>`).join("");
      const metric = (label, value, hint) => `<div class="col-md-4 col-6 mb-3"><div class="border rounded p-2 h-100">
        <div class="text-muted fs-12">${T(label)}</div><div class="fs-4 fw-bold">${value}</div>${hint ? `<div class="text-muted fs-11">${T(hint)}</div>` : ""}</div></div>`;
      const body = `
        <div class="d-flex justify-content-between align-items-center mb-3 flex-wrap">
          <div><h5 class="mb-0">${G.esc(p.name)} <span class="text-muted fs-14">${G.esc(p.vendorCode)}</span></h5></div>
          <div class="text-end"><div>${starHtml} <b>${G.fmtNum(p.score)}</b>/5 <span class="text-muted fs-12">${T("computed")}</span></div>
          <div class="text-muted fs-12">${T("Manual rating")}: ${G.fmtNum(p.manualRating)}/5</div></div>
        </div>
        <div class="row">
          ${metric("Vendor response rate", pct(p.responseRatePct), "responded / invited RFQs")}
          ${metric("Avg quote turnaround", p.avgTurnaroundDays == null ? "—" : G.fmtNum(p.avgTurnaroundDays) + " " + T("days"), "issue → quote received")}
          ${metric("Win rate", pct(p.winRatePct), "awarded / submitted quotes")}
          ${metric("Price competitiveness", p.priceIndexPct == null ? "—" : "+" + G.fmtNum(p.priceIndexPct) + "%", "avg above the lowest bid (0% = cheapest)")}
          ${metric("On-time delivery", pct(p.onTimePct), "vs the RFQ required date")}
          ${metric("Awarded (12 mo)", G.fmtNum(p.awardedLast12M) + " KD", "approved purchase orders")}
        </div>
        <div class="text-muted fs-12 mb-0">${T("Invited")}: ${p.invited} · ${T("Responded")}: ${p.responded} · ${T("Quotes")}: ${p.quotesSubmitted} · ${T("Wins")}: ${p.quotesAwarded} · ${T("Deliveries judged")}: ${p.deliveriesJudged}</div>
        <p class="text-muted fs-12 mt-2 mb-0">${T("Computed live from RFQ invitations, quotes, awards and goods receipts. Metrics with no history yet show — and score neutrally.")}</p>`;
      const m = modal(`${T("Performance scorecard")} — ${G.esc(p.name)}`, body, "modal-lg");
      const save = m.find("#crud-save"); if (save) save.style.display = "none";
    } catch (e) { toast(e.message, true); }
  }

  // RFQ communication centre (Phase 3): the Q&A log for the tender window. Ask (broadcast or about one
  // vendor), answer inline, delete with Procurement.Delete. Everything timestamps + shows the author.
  async function rfqClarifications(row, ctx) {
    const T = (s) => (G.t ? G.t(s) : s);
    const fmtDt = (s) => (s ? String(s).replace("T", " ").slice(0, 16) : "");
    try {
      const vendors = ((await ctx.api(`/vendors?pageSize=200`)).data || []);
      const vOpts = `<option value="">${T("All vendors (broadcast)")}</option>` + vendors.map((v) => `<option value="${v.id}">${G.esc(v.name)}</option>`).join("");
      const m = modal(`${T("Clarifications")} — ${G.esc(row.rfqNo)}`, `
        <div class="row g-2 mb-3 align-items-end">
          <div class="col-md-6"><label class="form-label fs-12 mb-1">${T("Question / note")}</label><input id="clar-q" class="form-control form-control-sm" placeholder="${T("e.g. Is delivery to site included?")}"></div>
          <div class="col-md-4"><label class="form-label fs-12 mb-1">${T("About vendor")}</label><select id="clar-v" class="form-control form-control-sm">${vOpts}</select></div>
          <div class="col-md-2"><button id="clar-add" class="btn btn-primary btn-sm w-100">${T("Ask")}</button></div>
        </div>
        <div id="clar-list"><div class="text-muted">${T("Loading…")}</div></div>`, "modal-lg");
      const canDelete = can(ctx, "Procurement.Delete");
      const list = m.find("#clar-list");
      const refresh = async () => {
        const res = await ctx.api(`/rfqs/${row.id}/clarifications`);
        const rows = res.data || [];
        list.innerHTML = rows.length ? rows.map((c) => `
          <div class="border rounded p-2 mb-2">
            <div class="d-flex justify-content-between">
              <div><b>${G.esc(c.question)}</b>${c.vendorName ? ` <span class="badge badge-light">${G.esc(c.vendorName)}</span>` : ` <span class="badge badge-light">${T("broadcast")}</span>`}</div>
              ${canDelete ? `<button class="btn btn-xs btn-outline-danger" data-del="${c.id}"><i class="fa fa-times"></i></button>` : ""}
            </div>
            <div class="text-muted fs-12">${G.esc(c.askedBy || "")} · ${fmtDt(c.askedAtUtc)}</div>
            ${c.answer
              ? `<div class="mt-1 ps-2 border-start border-2"><span class="text-success"><i class="fa fa-reply me-1"></i>${G.esc(c.answer)}</span><div class="text-muted fs-12">${G.esc(c.answeredBy || "")} · ${fmtDt(c.answeredAtUtc)}</div></div>`
              : `<div class="mt-1 d-flex" style="gap:6px"><input class="form-control form-control-sm" data-ans-input="${c.id}" placeholder="${T("Type the answer…")}"><button class="btn btn-sm btn-outline-success" data-ans="${c.id}">${T("Answer")}</button></div>`}
          </div>`).join("") : `<div class="text-muted">${T("No clarifications yet — questions raised during the tender window appear here.")}</div>`;
        list.querySelectorAll("[data-ans]").forEach((b) => b.onclick = async () => {
          const inp = list.querySelector(`[data-ans-input="${b.dataset.ans}"]`);
          if (!inp.value.trim()) return;
          b.disabled = true;
          try { await ctx.api(`/rfqs/${row.id}/clarifications/${b.dataset.ans}/answer`, { method: "POST", body: { answer: inp.value.trim() } }); await refresh(); }
          catch (e) { toast(e.message, true); b.disabled = false; }
        });
        list.querySelectorAll("[data-del]").forEach((b) => b.onclick = async () => {
          try { await ctx.api(`/rfqs/${row.id}/clarifications/${b.dataset.del}`, { method: "DELETE" }); await refresh(); }
          catch (e) { toast(e.message, true); }
        });
      };
      m.find("#clar-add").onclick = async () => {
        const q = m.find("#clar-q").value.trim(); if (!q) return;
        const v = m.find("#clar-v").value;
        m.find("#clar-add").disabled = true;
        try { await ctx.api(`/rfqs/${row.id}/clarifications`, { method: "POST", body: { question: q, vendorId: v ? Number(v) : null } }); m.find("#clar-q").value = ""; await refresh(); }
        catch (e) { toast(e.message, true); }
        m.find("#clar-add").disabled = false;
      };
      const save = m.find("#crud-save"); if (save) save.style.display = "none"; // read/append surface — no Save button
      await refresh();
    } catch (e) { toast(e.message, true); }
  }

  // Record a vendor's quote AGAINST the RFQ's shared scope: each line is pre-bound to its RFQ scope line
  // (rfqLineId) so the comparison matrix lines up apples-to-apples. Vendor enters unit prices + commercial terms.
  async function rfqRecordQuote(row, ctx, reload) {
    const T = (s) => (G.t ? G.t(s) : s);
    try {
      const rfq = await ctx.api(`/rfqs/${row.id}`);
      const lines = (rfq.lines || []);
      if (!lines.length) return toast(T("Add scope items to the RFQ first — vendors quote against them."), true);
      const vendors = ((await ctx.api(`/vendors?pageSize=200`)).data || []);
      const invited = new Set((rfq.vendors || []).map((v) => v.vendorId || v));   // best-effort highlight of invited vendors
      const vOpts = vendors.map((v) => `<option value="${v.id}">${G.esc((v.vendorCode ? v.vendorCode + " · " : "") + v.name)}</option>`).join("");
      const lineRows = lines.map((l) => `<tr>
        <td>${G.esc(l.description)}<input type="hidden" data-rfqline="${l.id}"></td>
        <td class="text-end">${G.fmtNum(l.quantity)} ${G.esc(l.unit || "")}</td>
        <td><input type="number" step="0.001" class="form-control form-control-sm text-end" data-price placeholder="0.000"></td>
        <td class="text-end" data-amt>—</td></tr>`).join("");
      const body = `<div class="row g-2 mb-2">
          <div class="col-md-6"><label class="form-label fs-12 mb-1">${T("Vendor")}</label><select id="vq-vendor" class="form-control form-control-sm">${vOpts}</select></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Valid until")}</label><input id="vq-valid" type="date" class="form-control form-control-sm"></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Delivery (days)")}</label><input id="vq-days" type="number" class="form-control form-control-sm"></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Warranty (mo)")}</label><input id="vq-warr" type="number" class="form-control form-control-sm"></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Discount %")}</label><input id="vq-disc" type="number" class="form-control form-control-sm" value="0"></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Freight (KD)")}</label><input id="vq-frt" type="number" class="form-control form-control-sm" value="0"></div>
          <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Tax %")}</label><input id="vq-tax" type="number" class="form-control form-control-sm" value="0"></div>
          <div class="col-md-9"><label class="form-label fs-12 mb-1">${T("Payment terms")}</label><input id="vq-pay" type="text" class="form-control form-control-sm" placeholder="${T("e.g. 30 days net")}"></div>
          <div class="col-md-12"><label class="form-label fs-12 mb-1">${T("Technical compliance / deviations")}</label><input id="vq-tech" type="text" class="form-control form-control-sm"></div>
        </div>
        <div class="table-responsive"><table class="table table-sm table-bordered mb-1">
          <thead class="table-light"><tr><th>${T("Scope item")}</th><th class="text-end">${T("Qty")}</th><th style="width:140px">${T("Unit price")}</th><th class="text-end" style="width:130px">${T("Amount")}</th></tr></thead>
          <tbody>${lineRows}</tbody>
          <tfoot><tr><td colspan="3" class="text-end fw-bold">${T("Landed total")}</td><td class="text-end fw-bold" id="vq-landed">—</td></tr></tfoot>
        </table></div>`;
      const m = modal(`${T("Record vendor quote")} — ${G.esc(rfq.rfqNo)}`, body, "modal-xl");
      const recompute = () => {
        let goods = 0;
        m.el.querySelectorAll("tbody tr").forEach((tr) => {
          const q = 0; const price = +tr.querySelector("[data-price]").value || 0;
          const li = lines[[...m.el.querySelectorAll("tbody tr")].indexOf(tr)];
          const amt = (li ? +li.quantity || 0 : 0) * price; goods += amt;
          tr.querySelector("[data-amt]").textContent = amt ? G.fmtNum(amt) : "—";
        });
        const disc = +m.find("#vq-disc").value || 0, frt = +m.find("#vq-frt").value || 0, tax = +m.find("#vq-tax").value || 0;
        const landed = ((goods * (1 - disc / 100)) + frt) * (1 + tax / 100);
        m.find("#vq-landed").textContent = G.fmtNum(landed) + " KD";
      };
      m.el.addEventListener("input", recompute); recompute();
      const save = m.find("#crud-save"); if (save) { save.textContent = T("Save quote"); save.onclick = async () => {
        const vqLines = [...m.el.querySelectorAll("tbody tr")].map((tr, i) => ({
          rfqLineId: Number(tr.querySelector("[data-rfqline]").getAttribute("data-rfqline")),
          description: lines[i].description, quantity: +lines[i].quantity || 0, unit: lines[i].unit,
          unitPrice: +tr.querySelector("[data-price]").value || 0,
        })).filter((l) => l.unitPrice > 0);
        if (!vqLines.length) return m.error(T("Enter a unit price for at least one item."));
        save.disabled = true;
        try {
          await ctx.api(`/vendor-quotations`, { method: "POST", body: {
            rfqId: row.id, vendorId: Number(m.find("#vq-vendor").value), validUntil: m.find("#vq-valid").value || null,
            deliveryDays: m.find("#vq-days").value ? Number(m.find("#vq-days").value) : null,
            warrantyMonths: m.find("#vq-warr").value ? Number(m.find("#vq-warr").value) : null,
            paymentTerms: m.find("#vq-pay").value || null, technicalCompliance: m.find("#vq-tech").value || null,
            discountPct: +m.find("#vq-disc").value || 0, freight: +m.find("#vq-frt").value || 0, taxPct: +m.find("#vq-tax").value || 0,
            lines: vqLines } });
          toast(T("Vendor quote recorded.")); m.close(); reload && reload();
        } catch (e) { m.error(e.message); save.disabled = false; }
      }; }
    } catch (e) { toast(e.message, true); }
  }
  async function equipCostFromHours(row, ctx) {
    try {
      const projects = (await ctx.api("/projects?pageSize=100")).data || [];
      const body = `<div class="form-group mb-2"><label class="form-label">Project</label><select id="eu-proj" class="form-control">${projects.map((p) => `<option value="${p.id}">${G.esc(p.projectNo + " · " + p.name)}</option>`).join("")}</select></div>
        <div class="form-group mb-2"><label class="form-label">Cost code</label><select id="eu-cc" class="form-control"></select></div>
        <div class="row"><div class="col"><label class="form-label">From</label><input id="eu-from" type="date" class="form-control"></div><div class="col"><label class="form-label">To</label><input id="eu-to" type="date" class="form-control"></div></div>
        <p class="text-muted mt-2 fs-12">Builds a draft Equipment Cost = working hours logged in the period × this equipment's hourly rate (${G.fmtNum(row.hourlyRate || 0)} KD/h). Submit &amp; approve it to post to the ledger.</p>`;
      const m = modal(`Cost from hours — ${G.esc(row.name)}`, body, "modal-lg");
      const loadCcs = async () => {
        const pid = m.find("#eu-proj").value;
        const ccs = ((await ctx.api(`/cost-codes?projectId=${pid}`)).data || []).filter((c) => c.projectId == pid || c.isTemplate);
        m.find("#eu-cc").innerHTML = ccs.map((c) => `<option value="${c.id}">${G.esc(c.code + " · " + c.name)}</option>`).join("");
      };
      m.find("#eu-proj").onchange = loadCcs; await loadCcs();
      const save = m.find("#crud-save"); save.textContent = "Generate";
      save.onclick = async () => {
        try {
          const r = await ctx.api("/equipment-costs/from-utilization", { method: "POST", body: { equipmentId: row.id, projectId: Number(m.find("#eu-proj").value), costCodeId: Number(m.find("#eu-cc").value), periodFrom: m.find("#eu-from").value, periodTo: m.find("#eu-to").value } });
          toast("Draft equipment cost created: " + G.fmtNum(r.amount) + " KD — submit & approve to post"); m.close(); location.hash = "#equipment-costs";
        } catch (e) { toast(e.message, true); }
      };
    } catch (e) { toast(e.message, true); }
  }
  async function returnAllocation(row, ctx, reload) {
    try { await ctx.api(`/equipment-allocations/${row.id}/return`, { method: "POST" }); toast("Equipment returned"); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function answerRfi(row, ctx, reload) {
    const ans = prompt("Answer for " + (row.rfiNo || "this RFI") + ":", row.answer || "");
    if (ans === null || ans === "") return;
    try { await ctx.api(`/rfis/${row.id}/answer`, { method: "POST", body: { answer: ans } }); toast("RFI answered"); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function markPunchDone(row, ctx, reload) {
    try { await ctx.api(`/punch-items/${row.id}/done`, { method: "POST" }); toast("Marked done"); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function reviseDoc(row, ctx, reload, endpoint, label) {
    const reason = prompt(`Why are you revising this ${label}? (kept in the revision history)`, "");
    if (reason === null) return; // cancelled
    try { const r = await ctx.api(`${endpoint}/${row.id}/revise`, { method: "POST", body: { reason } }); toast(`${label} revised → now Rev ${r.revision} (Draft) — edit the items and re-submit`); reload(); }
    catch (e) { toast(e.message, true); }
  }
  async function showRevisions(row, ctx, endpoint) {
    try {
      const res = await ctx.api(`${endpoint}/${row.id}/revisions`);
      const rows = res.data || [];
      const body = rows.length
        ? `<p class="mb-2 text-muted">Earlier versions, archived each time this document was revised.</p>
           <table class="table table-sm table-bordered mb-0"><thead><tr><th style="width:70px">Rev</th><th style="width:120px">Date</th><th>Reason</th></tr></thead>
           <tbody>${rows.map((v) => `<tr><td>Rev ${v.revision}</td><td>${G.esc((v.createdAtUtc || "").slice(0, 10))}</td><td>${G.esc(v.reason || "—")}</td></tr>`).join("")}</tbody></table>`
        : `<p class="text-muted mb-0">No earlier versions — this is the original (Rev 1).</p>`;
      modal("Revision history", body, "modal-lg");
    } catch (e) { toast(e.message, true); }
  }

  async function renderNotifications(cfg, container, ctx) {
    async function load() {
      let res; try { res = await ctx.api("/notifications?pageSize=50"); } catch (e) { container.innerHTML = head(cfg) + `<div class="alert alert-danger">${G.esc(e.message)}</div>`; return; }
      const rows = res.data || [];
      const items = rows.length ? rows.map((n) => `
        <a href="${G.esc(n.link || "#dashboard")}" data-id="${n.id}" class="list-group-item list-group-item-action ${n.isRead ? "" : "bg-light"}">
          <div class="d-flex justify-content-between"><span class="${n.isRead ? "" : "font-w600 text-black"}">${G.esc(n.title)}</span><small class="text-muted">${G.esc((n.createdAtUtc || "").slice(0, 16).replace("T", " "))}</small></div>
          <div class="fs-13 text-muted">${G.esc(n.body)}</div></a>`).join("")
        : `<div class="list-group-item text-muted">You have no notifications.</div>`;
      container.innerHTML = head(cfg) + `<div class="mb-3"><button id="notif-all" class="btn btn-sm btn-light"><i class="fa fa-check-double me-1"></i>Mark all read</button></div><div class="list-group">${items}</div>`;
      container.querySelector("#notif-all").onclick = async () => { try { await ctx.api("/notifications/read-all", { method: "POST" }); toast("All marked read"); if (G.refreshNotifBadge) G.refreshNotifBadge(); load(); } catch (e) { toast(e.message, true); } };
      container.querySelectorAll("[data-id]").forEach((a) => a.addEventListener("click", async () => { try { await ctx.api(`/notifications/${a.dataset.id}/read`, { method: "POST" }); if (G.refreshNotifBadge) G.refreshNotifBadge(); } catch (e) {} }));
    }
    await load();
    return true;
  }

  // ── External sharing (Deep Linking engine): tokenized, expiring, view-only client/vendor links ──
  async function shareExternally(row, ctx, entityType, docNo) {
    let existing = { data: [] };
    try { existing = await ctx.api(`/share?entityType=${entityType}&entityId=${row.id}`); } catch (e) { /* list is optional */ }
    const fmtD = (s) => (s || "").slice(0, 16).replace("T", " ");
    const rows = (existing.data || []).map((l) => `<tr>
      <td>${fmtD(l.createdAtUtc)}</td><td>${l.expired ? '<span class="badge badge-danger">Expired</span>' : G.esc(fmtD(l.expiresAtUtc))}</td>
      <td class="text-center">${l.passwordProtected ? '<i class="fa fa-lock text-warning" title="Password protected"></i>' : "—"}</td>
      <td class="text-end">${l.accessCount}</td>
      <td class="text-end"><button class="btn btn-xs btn-outline-danger" data-revoke="${l.id}" title="Revoke — the link stops working immediately"><i class="fa fa-ban"></i></button></td></tr>`).join("");
    const m = modal(`Share ${G.esc(docNo || "")} externally`, `
      <p class="text-muted fs-13 mb-3">Creates a secure link to the <strong>client copy PDF</strong> only — no login needed, view-only, expires automatically, and every open is logged. You can revoke it at any time.</p>
      <div class="row">
        <div class="col-6"><div class="form-group"><label class="form-label">Valid for (days)</label><input id="sh-days" type="number" class="form-control" value="7" min="1" max="30" /></div></div>
        <div class="col-6"><div class="form-group"><label class="form-label">Password (optional)</label><input id="sh-pass" type="text" class="form-control" placeholder="Leave empty for none" /></div></div>
      </div>
      <div id="sh-result" class="mt-2" style="display:none;">
        <label class="form-label">Share this link (shown once):</label>
        <div class="input-group"><input id="sh-url" class="form-control" readonly /><button id="sh-copy" class="btn btn-primary" type="button"><i class="fa fa-copy"></i></button></div>
        <small class="text-muted">Send it by email or WhatsApp. If you set a password, tell the recipient separately.</small>
      </div>
      ${rows ? `<hr><h6 class="mb-2">Active links for this document</h6><div class="table-responsive"><table class="table table-sm mb-0">
        <thead><tr><th>Created</th><th>Expires</th><th class="text-center">Password</th><th class="text-end">Opens</th><th></th></tr></thead><tbody>${rows}</tbody></table></div>` : ""}`, "modal-lg");
    const save = m.find("#crud-save"); save.innerHTML = '<i class="fa fa-share-nodes me-1"></i>Create link';
    save.onclick = async () => {
      try {
        const r = await ctx.api("/share", { method: "POST", body: { entityType, entityId: row.id, days: Number(m.find("#sh-days").value) || 7, password: m.find("#sh-pass").value || null } });
        m.find("#sh-result").style.display = "";
        m.find("#sh-url").value = r.url;
        toast("External link created — valid until " + fmtD(r.expiresAtUtc));
        save.style.display = "none";
      } catch (e) { m.error(e.message); }
    };
    m.el.querySelectorAll("[data-revoke]").forEach((b) => (b.onclick = async () => {
      try { await ctx.api(`/share/${b.dataset.revoke}`, { method: "DELETE" }); toast("Link revoked."); b.closest("tr").remove(); }
      catch (e) { m.error(e.message); }
    }));
    m.el.addEventListener("click", (e) => {
      if (e.target && e.target.closest && e.target.closest("#sh-copy")) {
        const url = m.find("#sh-url").value;
        if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(url).then(() => toast("Link copied"));
        else prompt("Copy this link:", url);
      }
    });
  }

  // ── Online payment link (UPayments): generate a hosted checkout link for an approved invoice,
  //    copy it or email it to the client, and watch its status. "Paid" is decided ONLY by the server
  //    re-verifying with the gateway — the Refresh button runs that same check on demand. ──
  async function paymentLinkDialog(row, ctx, reload) {
    let info = { data: [], outstanding: 0, gatewayEnabled: false };
    try { info = await ctx.api("/payment-links/by-invoice/" + row.id); } catch (e) { toast(e.message, true); return; }
    const chip = (s) => s === "Paid" ? '<span class="badge badge-success">Paid</span>'
      : s === "Pending" ? '<span class="badge badge-warning">Pending</span>'
      : s === "Cancelled" ? '<span class="badge badge-secondary">Cancelled</span>' : `<span class="badge badge-danger">${G.esc(s)}</span>`;
    const fmtD = (s) => (s || "").slice(0, 16).replace("T", " ");
    const histRows = (info.data || []).map((l) => `<tr>
      <td>${G.esc(l.linkNo)}</td><td class="text-end">${G.fmtNum(l.amount)}</td><td>${chip(l.status)}</td>
      <td>${l.emailedTo ? G.esc(l.emailedTo) : "—"}</td><td>${fmtD(l.createdAtUtc)}</td>
      <td class="text-end">
        ${l.status === "Pending" ? `<button class="btn btn-xs btn-outline-primary me-1" data-plcopy="${G.esc(l.url)}" title="Copy link"><i class="fa fa-copy"></i></button>
        <button class="btn btn-xs btn-outline-info me-1" data-plmail="${l.id}" title="Email to client"><i class="fa fa-envelope"></i></button>
        <button class="btn btn-xs btn-outline-success me-1" data-plref="${l.id}" title="Check with the gateway now"><i class="fa fa-rotate"></i></button>
        <button class="btn btn-xs btn-outline-danger" data-plcancel="${l.id}" title="Cancel this link"><i class="fa fa-ban"></i></button>` : ""}
      </td></tr>`).join("");
    const m = modal(`Payment link — ${G.esc(row.invoiceNo)}`, `
      ${info.gatewayEnabled ? "" : '<div class="alert alert-warning fs-13">Online payments are not enabled yet — an administrator must configure the UPayments gateway in System → Company &amp; Branding.</div>'}
      <p class="text-muted fs-13 mb-3">Creates a secure checkout page (KNET / credit card) hosted by the payment gateway. Send the link to your client; when they pay, the receipt posts against this invoice automatically.</p>
      <div class="row">
        <div class="col-6"><div class="form-group"><label class="form-label">Amount (KD)</label><input id="pl-amount" type="number" step="0.001" class="form-control" value="${info.outstanding}" /></div></div>
        <div class="col-6"><div class="form-group"><label class="form-label">Outstanding balance</label><input class="form-control" readonly value="${G.fmtNum(info.outstanding)} KD" /></div></div>
      </div>
      <div id="pl-result" class="mt-2" style="display:none;">
        <label class="form-label">Payment link (send to the client):</label>
        <div class="input-group"><input id="pl-url" class="form-control" readonly /><button id="pl-copy" class="btn btn-primary" type="button"><i class="fa fa-copy"></i></button></div>
      </div>
      ${histRows ? `<hr><h6 class="mb-2">Links for this invoice</h6><div class="table-responsive"><table class="table table-sm mb-0">
        <thead><tr><th>No.</th><th class="text-end">Amount</th><th>Status</th><th>Emailed to</th><th>Created</th><th></th></tr></thead><tbody>${histRows}</tbody></table></div>` : ""}`, "modal-lg");
    const save = m.find("#crud-save"); save.innerHTML = '<i class="fa fa-link me-1"></i>Generate link';
    if (!info.gatewayEnabled) save.style.display = "none";
    save.onclick = async () => {
      try {
        const r = await ctx.api("/payment-links", { method: "POST", body: { invoiceId: row.id, amount: Number(m.find("#pl-amount").value) || null } });
        m.find("#pl-result").style.display = "";
        m.find("#pl-url").value = r.url;
        toast("Payment link created — copy it or reopen this dialog to email it");
        save.style.display = "none";
      } catch (e) { m.error(e.message); }
    };
    m.el.addEventListener("click", async (e) => {
      const t = e.target && e.target.closest ? e.target.closest("[data-plcopy],[data-plmail],[data-plref],[data-plcancel],#pl-copy") : null;
      if (!t) return;
      try {
        if (t.id === "pl-copy" || t.dataset.plcopy) {
          const url = t.dataset.plcopy || m.find("#pl-url").value;
          if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(url).then(() => toast("Link copied"));
          else prompt("Copy this link:", url);
        } else if (t.dataset.plmail) {
          await ctx.api("/payment-links/" + t.dataset.plmail + "/email", { method: "POST", body: {} });
          toast("Payment request emailed to the client"); m.close(); paymentLinkDialog(row, ctx, reload);
        } else if (t.dataset.plref) {
          const r = await ctx.api("/payment-links/" + t.dataset.plref + "/refresh", { method: "POST" });
          toast(r.status === "Paid" ? "PAID — the receipt was posted against the invoice" : "Still " + r.status + (r.lastResult ? " (" + r.lastResult + ")" : ""));
          if (r.status === "Paid") { m.close(); if (reload) reload(); }
        } else if (t.dataset.plcancel) {
          await ctx.api("/payment-links/" + t.dataset.plcancel + "/cancel", { method: "POST" });
          toast("Link cancelled"); m.close(); paymentLinkDialog(row, ctx, reload);
        }
      } catch (err) { m.error(err.message); }
    });
  }

  // ── Void an approved cost document (Phase 5) — reverses its cost out of the project ledger ──
  async function voidDoc(endpoint, label, row, ctx, reload) {
    const reason = prompt("Reason for voiding this " + label + " (required — its cost will be reversed out of the project ledger):");
    if (reason === null) return;
    if (!reason.trim()) { toast("A reason is required to void a financial document", true); return; }
    try {
      await ctx.api(endpoint + "/" + row.id + "/void", { method: "POST", body: { reason: reason.trim() } });
      toast(label + " voided — its cost was reversed out of the project ledger");
      reload();
    } catch (e) { toast(e.message, true); }
  }

  // ── Approval Center (custom) ──
  const PRETTY_DOC = { Expense: "Expense", VendorInvoice: "Vendor Invoice", ChangeOrder: "Change Order", Quotation: "Quotation", PurchaseOrder: "Purchase Order", EquipmentCost: "Equipment Cost", CustodyExpense: "Custody Expense", Invoice: "Client Invoice", RetentionRelease: "Retention Release", AdvancePayment: "Advance Payment" };
  async function renderApprovalCenter(cfg, container, ctx) {
    const esc = (s) => escapeHtml(ctx, s);
    const acCard = (inner) => `<div class="card"><div class="card-body">${inner}</div></div>`;
    const prettyType = (t) => PRETTY_DOC[t] || t;
    container.innerHTML = head(cfg) + `
      <ul class="nav nav-pills mb-3">
        <li class="nav-item"><a class="nav-link active" data-tab="pending" href="javascript:void(0);">Waiting on me <span class="badge badge-light ms-1" id="ac-count">0</span></a></li>
        <li class="nav-item"><a class="nav-link" data-tab="mine" href="javascript:void(0);">My requests</a></li>
      </ul><div id="ac-body"><div class="text-center py-5 text-muted">Loading…</div></div>`;
    const body = container.querySelector("#ac-body");
    const tabs = container.querySelectorAll("[data-tab]");
    tabs.forEach((t) => (t.onclick = () => { tabs.forEach((x) => x.classList.remove("active")); t.classList.add("active"); show(t.dataset.tab); }));

    function rowsTable(rows, actionable) {
      const thead = `<tr><th>Document</th><th>Type</th><th>Project</th><th class="text-end">Amount</th><th>Submitted by</th><th>Step</th><th>${actionable ? "Waiting on" : "Status"}</th><th class="text-end">Actions</th></tr>`;
      const tb = rows.map((r) => `<tr>
        <td><a href="#${r.slug}" class="fw-bold text-primary">${esc(r.docNo || ("#" + r.entityId))}</a></td>
        <td>${esc(prettyType(r.entityType))}</td>
        <td>${esc(r.projectName || "—")}</td>
        <td class="text-end">${fmtNum(r.amount)} KD</td>
        <td>${esc(r.submittedBy)}</td>
        <td><span class="badge badge-light">${r.currentStep}/${r.totalSteps}</span></td>
        <td>${actionable ? esc(r.stepRole || "—") : cell(ctx, r._status, "status")}</td>
        <td class="text-end" style="white-space:nowrap;">
          ${actionable ? `
            <button class="btn btn-success btn-sm py-1 px-2 me-1" data-act="Approve" data-id="${r.id}" title="Approve"><i class="fa fa-check"></i></button>
            <button class="btn btn-danger btn-sm py-1 px-2 me-1" data-act="Reject" data-id="${r.id}" title="Reject"><i class="fa fa-times"></i></button>
            <button class="btn btn-warning btn-sm py-1 px-2 me-1" data-act="Return" data-id="${r.id}" title="Return for correction"><i class="fa fa-reply"></i></button>
            <button class="btn btn-outline-info btn-sm py-1 px-2 me-1" data-act="Delegate" data-id="${r.id}" title="Delegate"><i class="fa fa-user-friends"></i></button>` : ""}
          ${!actionable && r._status === "Pending" ? `<button class="btn btn-outline-primary btn-sm py-1 px-2 me-1" data-remind="${r.id}" title="Send a reminder to the approval manager"><i class="fa fa-bell"></i></button>` : ""}
          ${!actionable && r._status === "Pending" ? `<button class="btn btn-outline-secondary btn-sm py-1 px-2 me-1" data-withdraw="${r.id}" title="Withdraw (back to draft)"><i class="fa fa-rotate-left"></i></button>` : ""}
          <button class="btn btn-light btn-sm py-1 px-2" data-view="${r.id}" title="History"><i class="fa fa-stream"></i></button>
        </td></tr>`).join("");
      return acCard(`<div class="table-responsive"><table class="table table-hover verticle-middle"><thead>${thead}</thead><tbody>${tb}</tbody></table></div>`);
    }
    const emptyCard = (msg) => acCard(`<div class="text-center py-5"><span class="grc-stat-ic bg-success text-white mb-3 mx-auto d-inline-flex align-items-center justify-content-center" style="width:56px;height:56px;font-size:24px;border-radius:50%;"><i class="fa fa-check"></i></span><h5 class="mb-0">${esc(msg)}</h5></div>`);

    async function show(tab) {
      body.innerHTML = `<div class="text-center py-5 text-muted">Loading…</div>`;
      try {
        if (tab === "pending") {
          const res = await ctx.api("/approvals/pending");
          const rows = res.data || [];
          const c = container.querySelector("#ac-count"); if (c) c.textContent = rows.length;
          body.innerHTML = rows.length ? rowsTable(rows, true) : emptyCard("You're all caught up — nothing waiting on you.");
        } else {
          const res = await ctx.api("/approvals/my-requests");
          const rows = (res.data || []).map((x) => Object.assign({}, x.dto, { _status: x.status }));
          body.innerHTML = rows.length ? rowsTable(rows, false) : emptyCard("You haven't submitted anything for approval yet.");
        }
      } catch (e) { body.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
      body.querySelectorAll("[data-act]").forEach((b) => (b.onclick = () => act(b.dataset.id, b.dataset.act)));
      body.querySelectorAll("[data-view]").forEach((b) => (b.onclick = () => viewTrail(b.dataset.view)));
      body.querySelectorAll("[data-withdraw]").forEach((b) => (b.onclick = () => withdraw(b.dataset.withdraw)));
      body.querySelectorAll("[data-remind]").forEach((b) => (b.onclick = () => remind(b.dataset.remind)));
    }

    async function remind(id) {
      const b = body.querySelector(`[data-remind="${id}"]`);
      if (b) b.disabled = true;
      try { await ctx.api(`/approvals/${id}/remind`, { method: "POST" }); toast("Reminder sent to the approval manager."); }
      catch (e) { toast(e.message, true); }
      finally { if (b) b.disabled = false; }
    }

    async function withdraw(id) {
      if (!confirm("Withdraw this request? It goes back to Draft so you can edit or delete it.")) return;
      try { await ctx.api(`/approvals/${id}/withdraw`, { method: "POST" }); toast("Withdrawn — back to draft"); show("mine"); if (G.refreshApprovalBadge) G.refreshApprovalBadge(); }
      catch (e) { toast(e.message, true); }
    }

    async function act(id, action) {
      // Use the styled confirm (Enter never auto-confirms) instead of native confirm/prompt, so a stray keystroke
      // can't approve/reject on the highest-stakes screen.
      if (action === "Approve") {
        const ok = await grcConfirm({ title: "Approve this document?", message: "Are you sure you want to approve this document?", okLabel: "Yes, approve", tone: "success", icon: "check-circle" });
        if (!ok) return; return send(id, { action: "Approve" });
      }
      if (action === "Reject" || action === "Return") {
        const isReject = action === "Reject";
        const m = modal((isReject ? "Reject document" : "Return for correction"),
          `<div class="form-group"><label class="form-label">Note ${isReject ? "(reason)" : "(what needs correcting)"}</label><textarea id="act-c" class="form-control" rows="3"></textarea></div>`, "");
        const save = m.find("#crud-save"); save.textContent = isReject ? "Reject" : "Return"; save.className = "btn " + (isReject ? "btn-danger" : "btn-warning");
        save.onclick = async () => { try { await ctx.api(`/approvals/${id}/decide`, { method: "POST", body: { action, comments: m.find("#act-c").value } }); m.close(); toast(action + " done"); show("pending"); if (G.refreshApprovalBadge) G.refreshApprovalBadge(); } catch (e) { m.error(e.message); } };
        return;
      }
      if (action === "Delegate") return delegate(id);
    }
    async function delegate(id) {
      let users = [];
      try { users = (await ctx.api("/users/approvers")).data || []; } catch (e) { return toast(e.message, true); }
      const opts = users.map((u) => `<option value="${u.id}">${esc(u.fullName)}</option>`).join("");
      const m = modal("Delegate this approval", `<div class="form-group mb-2"><label class="form-label">Delegate to</label><select id="dlg-user" class="form-control">${opts}</select></div><div class="form-group"><label class="form-label">Note (optional)</label><input id="dlg-c" class="form-control" /></div>`, "");
      const save = m.find("#crud-save"); save.textContent = "Delegate";
      save.onclick = async () => {
        try { await ctx.api(`/approvals/${id}/decide`, { method: "POST", body: { action: "Delegate", delegateToId: Number(m.find("#dlg-user").value), comments: m.find("#dlg-c").value } }); m.close(); toast("Delegated."); show("pending"); }
        catch (e) { m.error(e.message); }
      };
    }
    async function send(id, payload) {
      try {
        const r = await ctx.api(`/approvals/${id}/decide`, { method: "POST", body: payload });
        toast(payload.action + (r.completed ? " — workflow complete" : " — moved to the next approver"));
        show("pending");
        if (G.refreshApprovalBadge) G.refreshApprovalBadge();
      } catch (e) { toast(e.message, true); }
    }
    async function viewTrail(id) {
      let d;
      try { d = await ctx.api(`/approvals/${id}`); } catch (e) { return toast(e.message, true); }
      const steps = d.steps.map((s) => `<tr><td>${s.stepNo}</td><td>${esc(s.role || "—")}</td><td>${cell(ctx, s.status, "status")}</td></tr>`).join("");
      const decs = d.decisions.length ? d.decisions.map((x) => `<tr><td>${x.stepNo}</td><td>${esc(x.decider)}</td><td>${esc(x.action)}</td><td>${esc(x.comments || "—")}</td><td>${new Date(x.decidedAt).toLocaleString()}</td></tr>`).join("") : `<tr><td colspan="5" class="text-muted">No decisions recorded yet.</td></tr>`;
      const b = `<h5>${esc(d.docNo || ("#" + d.entityId))} <small class="text-muted">${esc(prettyType(d.entityType))} · ${fmtNum(d.amount)} KD</small></h5>
        <p class="mb-2">Submitted by <strong>${esc(d.submittedBy)}</strong> · ${cell(ctx, d.status, "status")}</p>
        <h6 class="mt-3">Approval path</h6><table class="table table-sm"><thead><tr><th>#</th><th>Approver</th><th>Status</th></tr></thead><tbody>${steps}</tbody></table>
        <h6 class="mt-3">Decision history</h6><table class="table table-sm"><thead><tr><th>Step</th><th>By</th><th>Action</th><th>Note</th><th>When</th></tr></thead><tbody>${decs}</tbody></table>`;
      const m = modal("Approval trail", b, "modal-lg");
      m.find("#crud-save").remove();
      const cancel = m.el.querySelector(".modal-footer .btn-light"); if (cancel) cancel.textContent = "Close";
    }

    await show("pending");
    if (ctx.deepId) { const id = ctx.deepId; ctx.deepId = null; viewTrail(id); }  // "#approvals/123" → open that request's trail
    return true;
  }

  // ── WBS / Schedule (custom: hierarchy + weighted progress) ──
  async function renderWbs(cfg, container, ctx) {
    const esc = (s) => escapeHtml(ctx, s);
    container.innerHTML = head(cfg) + `
      <div class="card"><div class="card-body">
        <div class="row mb-3 align-items-end">
          <div class="col-md-6"><label class="form-label">Project</label><select id="wbs-proj" class="form-control"></select></div>
          <div class="col-md-6 text-end" id="wbs-summary"></div>
        </div>
        <div id="wbs-body"><p class="text-muted mb-0">Select a project.</p></div>
      </div></div>`;
    const sel = container.querySelector("#wbs-proj");
    let projects = [];
    try { projects = (await ctx.api("/projects?pageSize=200")).data || []; } catch (e) { toast(e.message, true); }
    sel.innerHTML = '<option value="">— select a project —</option>' + projects.map((p) => `<option value="${p.id}">${esc(p.projectNo + " · " + p.name)}</option>`).join("");
    sel.onchange = () => load(Number(sel.value));
    if (projects.length) { sel.value = projects[0].id; load(projects[0].id); }

    async function load(pid) {
      const body = container.querySelector("#wbs-body");
      if (!pid) { body.innerHTML = '<p class="text-muted mb-0">Select a project.</p>'; container.querySelector("#wbs-summary").innerHTML = ""; return; }
      body.innerHTML = '<div class="text-center py-4 text-muted">Loading…</div>';
      let w;
      try { w = await ctx.api(`/project-tasks/wbs?projectId=${pid}`); } catch (e) { body.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
      container.querySelector("#wbs-summary").innerHTML = `<h2 class="mb-0 text-primary d-inline">${w.physicalProgressPct}%</h2> <small class="text-muted">weighted physical progress</small>`;
      const rows = [];
      const walk = (nodes, level) => nodes.forEach((n) => { rows.push(rowHtml(n, level)); walk(n.children, level + 1); });
      walk(w.tree, 0);
      body.innerHTML = `
        <div class="mb-2"><button class="btn btn-sm btn-primary" id="wbs-addroot"><i class="fa fa-plus me-1"></i>Add phase</button></div>
        <div class="table-responsive"><table class="table table-sm verticle-middle">
          <thead><tr><th>WBS</th><th>Task</th><th class="text-end">Weight</th><th style="width:200px">Progress (rolled-up)</th><th class="text-end">Actions</th></tr></thead>
          <tbody>${rows.join("") || '<tr><td colspan="5" class="text-center text-muted py-3">No WBS yet — add a phase to begin.</td></tr>'}</tbody>
        </table></div>`;
      body.querySelector("#wbs-addroot").onclick = () => taskForm(pid, null, null);
      body.querySelectorAll("[data-add]").forEach((b) => (b.onclick = () => taskForm(pid, Number(b.dataset.add), null)));
      body.querySelectorAll("[data-edit]").forEach((b) => (b.onclick = () => taskForm(pid, null, JSON.parse(b.dataset.edit))));
      body.querySelectorAll("[data-del]").forEach((b) => (b.onclick = () => del(pid, Number(b.dataset.del))));
    }
    function rowHtml(n, level) {
      const pad = level * 22;
      const bar = `<div class="progress" style="height:14px;"><div class="progress-bar ${n.rolledUpPct >= 100 ? "bg-success" : "bg-primary"}" style="width:${n.rolledUpPct}%"></div></div><small>${n.rolledUpPct}%</small>`;
      const meta = { id: n.id, name: n.name, wbsCode: n.wbsCode, weightage: n.weightage, ownPct: n.ownPct, parentTaskId: n.parentTaskId };
      return `<tr>
        <td style="padding-left:${pad + 8}px">${n.isLeaf ? "" : '<i class="fa fa-folder text-warning me-1"></i>'}${esc(n.wbsCode || "")}</td>
        <td style="padding-left:${pad}px" class="${n.isLeaf ? "" : "fw-bold"}">${esc(n.name)}${n.isLeaf ? ` <small class="text-muted">(own ${n.ownPct}%)</small>` : ""}</td>
        <td class="text-end">${n.weightage}</td>
        <td>${bar}</td>
        <td class="text-end" style="white-space:nowrap">
          <button class="btn btn-light btn-sm py-1 px-2" data-add="${n.id}" title="Add sub-task"><i class="fa fa-plus"></i></button>
          <button class="btn btn-light btn-sm py-1 px-2" data-edit='${escapeAttr(JSON.stringify(meta))}' title="Edit"><i class="fa fa-pen"></i></button>
          <button class="btn btn-light btn-sm py-1 px-2" data-del="${n.id}" title="Delete"><i class="fa fa-trash"></i></button>
        </td></tr>`;
    }
    function taskForm(pid, parentId, edit) {
      const e = edit || {};
      const m = modal(edit ? "Edit task" : (parentId ? "Add sub-task" : "Add phase"), `
        <div class="form-group mb-2"><label class="form-label">WBS code (e.g. 1.2)</label><input id="f-code" class="form-control" value="${escapeAttr(e.wbsCode || "")}"></div>
        <div class="form-group mb-2"><label class="form-label">Name</label><input id="f-name" class="form-control" value="${escapeAttr(e.name || "")}"></div>
        <div class="row"><div class="col-6"><div class="form-group mb-2"><label class="form-label">Weightage</label><input id="f-weight" type="number" class="form-control" value="${e.weightage != null ? e.weightage : 1}"></div></div>
        <div class="col-6"><div class="form-group mb-2"><label class="form-label">Own progress %</label><input id="f-pct" type="number" class="form-control" value="${e.ownPct != null ? e.ownPct : 0}"></div></div></div>
        <p class="text-muted fs-12 mb-0">Parents roll up automatically — set % only on leaf tasks.</p>`, "");
      m.find("#crud-save").onclick = async () => {
        const body = { projectId: pid, parentTaskId: edit ? e.parentTaskId : parentId, wbsCode: m.find("#f-code").value, name: m.find("#f-name").value, weightage: Number(m.find("#f-weight").value) || 0, percentComplete: Number(m.find("#f-pct").value) || 0 };
        try { if (edit) await ctx.api(`/project-tasks/${e.id}`, { method: "PUT", body }); else await ctx.api("/project-tasks", { method: "POST", body }); m.close(); toast("Saved"); load(pid); }
        catch (err) { m.error(err.message); }
      };
    }
    async function del(pid, id) {
      if (!confirm("Delete this task?")) return;
      try { await ctx.api(`/project-tasks/${id}`, { method: "DELETE" }); toast("Deleted"); load(pid); }
      catch (e) { toast(e.message, true); }
    }
    return true;
  }

  // ── UI helpers ──
  function head(cfg) { return `<div class="form-head d-md-flex mb-4 align-items-start"><div class="me-auto"><h2 class="text-black font-w600 mb-1">${cfg.title}</h2><p class="mb-0">G&amp;R Enterprise</p></div></div>`; }
  const STATUS_CLASS = { Draft: "badge-light", Submitted: "badge-warning", UnderReview: "badge-warning", Approved: "badge-success", Rejected: "badge-danger", Returned: "badge-info", Cancelled: "badge-dark", New: "badge-light", SiteVisitScheduled: "badge-info", BoqPreparation: "badge-info", QuotationPreparation: "badge-info", Won: "badge-success", Lost: "badge-danger", Active: "badge-success", Disabled: "badge-light", Locked: "badge-danger", Created: "badge-success", Updated: "badge-info", Deleted: "badge-danger", Planning: "badge-info", InProgress: "badge-primary", Completed: "badge-success", Closed: "badge-dark", Received: "badge-success", Released: "badge-success" };
  function cell(ctx, v, type) {
    if (v == null || v === "") return '<span class="text-muted">—</span>';
    if (type === "bool") return v ? '<span class="badge badge-success">Yes</span>' : '<span class="badge badge-light">No</span>';
    if (type === "status") return `<span class="badge ${STATUS_CLASS[v] || "badge-primary"}">${escapeHtml(ctx, v)}</span>`;
    if (type === "tags") return (Array.isArray(v) ? v : [v]).map((t) => `<span class="badge badge-primary light me-1">${escapeHtml(ctx, t)}</span>`).join("");
    if (type === "money") return fmtNum(v) + " KD";
    if (type === "datetime") return new Date(v).toLocaleString();
    if (type === "date") return new Date(v).toLocaleDateString();
    return escapeHtml(ctx, v);
  }
  const fmtNum = (n) => Number(n || 0).toLocaleString(undefined, { minimumFractionDigits: 0, maximumFractionDigits: 3 });
  const toDateVal = (v) => v ? String(v).slice(0, 10) : "";
  const singular = (t) => t.replace(/ies$/, "y").replace(/s$/, "");
  // Escape BOTH quote styles + angle brackets so the value is safe in single- OR double-quoted attributes
  // (WBS embeds JSON in a single-quoted attribute; a stray apostrophe would otherwise break out).
  const escapeAttr = (s) => String(s == null ? "" : s).replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/'/g, "&#39;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  const escapeHtml = (ctx, s) => ctx.escapeHtml ? ctx.escapeHtml(s) : String(s);

  // Users: Super Admin / Admin unlocks a locked account (clears the lockout + failed-attempt counter).
  async function unlockUser(row, ctx, reload) {
    if (row.status !== "Locked") return toast(row.userName + " is not locked", false);
    if (!confirm("Unlock " + row.userName + "? They will be able to sign in again immediately.")) return;
    try { await ctx.api("/users/" + row.id + "/unlock", { method: "POST" }); toast(row.userName + " unlocked"); reload(); }
    catch (e) { toast(e.message, true); }
  }

  async function revokeUserSessions(row, ctx, reload) {
    if (!confirm("Sign " + row.userName + " out of all devices? They'll need to log in again.")) return;
    try { await ctx.api("/users/" + row.id + "/revoke-sessions", { method: "POST" }); toast(row.userName + " signed out on all devices"); reload(); }
    catch (e) { toast(e.message, true); }
  }

  async function sendResetLink(row, ctx) {
    if (!row.email) return toast(row.userName + " has no email address on file", true);
    if (!confirm("Email a secure password-reset link to " + row.userName + " (" + row.email + ")?\n\nThey set their own new password — you never see it.")) return;
    try { const r = await ctx.api("/users/" + row.id + "/send-reset-link", { method: "POST" }); toast((r && r.message) || "Reset link sent"); }
    catch (e) { toast(e.message, true); }
  }

  // Audit-log detail: who/when/where + a before→after diff (the diff is shown to super-admins only).
  async function auditDetail(row, ctx) {
    let d;
    try { d = await ctx.api("/audit-logs/" + row.id); } catch (e) { return toast(e.message, true); }
    const fmt = (s) => { if (!s) return "—"; try { return JSON.stringify(JSON.parse(s), null, 2); } catch { return s; } };
    const diff = d.diffHidden
      ? '<div class="text-muted small">Before / after detail is visible to super administrators only.</div>'
      : '<div class="row"><div class="col-6"><h6 class="small text-muted">Before</h6><pre class="small bg-light p-2" style="max-height:280px;overflow:auto">' + G.esc(fmt(d.beforeJson)) + '</pre></div>' +
        '<div class="col-6"><h6 class="small text-muted">After</h6><pre class="small bg-light p-2" style="max-height:280px;overflow:auto">' + G.esc(fmt(d.afterJson)) + '</pre></div></div>';
    const body = `<dl class="row mb-2 small">
      <dt class="col-4">When</dt><dd class="col-8">${new Date(d.whenUtc).toLocaleString()}</dd>
      <dt class="col-4">User</dt><dd class="col-8">${G.esc(d.fullName || d.userName || "—")}</dd>
      <dt class="col-4">Action</dt><dd class="col-8">${G.esc(d.action)} · ${G.esc(d.module)}</dd>
      <dt class="col-4">Record</dt><dd class="col-8">${G.esc(d.entityType)} #${G.esc(d.entityId)}</dd>
      <dt class="col-4">IP address</dt><dd class="col-8">${G.esc(d.ipAddress || "—")}</dd>
      <dt class="col-4">Device</dt><dd class="col-8" style="word-break:break-all">${G.esc(d.userAgent || "—")}</dd>
    </dl>${diff}`;
    const m = modal("Audit entry", body, "modal-lg");
    const save = m.find("#crud-save"); if (save) save.style.display = "none";
  }

  // Generic per-record history — opens the audit rows for one record (When / Who / Action). Exposed for
  // any module that wants a 'History' rowAction: handler: (row, ctx) => G.recordHistory('Invoice', row.id, ctx)
  async function recordHistory(entityType, entityId, ctx) {
    let res;
    try { res = await ctx.api(`/audit-logs?entityType=${encodeURIComponent(entityType)}&entityId=${entityId}&pageSize=100`); }
    catch (e) { return toast(e.message, true); }
    const rows = (res.data || []).map((r) =>
      `<tr><td>${new Date(r.whenUtc).toLocaleString()}</td><td>${G.esc(r.fullName || r.userName || "—")}</td><td>${G.esc(r.action)}</td></tr>`).join("");
    const body = rows
      ? `<table class="table table-sm"><thead><tr><th>When</th><th>Who</th><th>Action</th></tr></thead><tbody>${rows}</tbody></table>`
      : '<div class="text-muted">No history recorded for this record.</div>';
    const m = modal("Record history", body, "modal-lg");
    const save = m.find("#crud-save"); if (save) save.style.display = "none";
  }
  G.recordHistory = recordHistory;

  // Documents: upload a real file (multipart) instead of typing metadata. Wired via the Documents config's onCreate.
  // Per-record attachments manager (reuses the Documents file store via polymorphic entityType+entityId).
  // Lists that record's files with download/delete, plus an inline upload. entityType e.g. "PunchItem"/"SiteSurvey".
  async function attachmentsModal(row, ctx, entityType) {
    const eid = row.id;
    const pid = row.projectId || null;
    const m = G.modal("Photos / attachments", `
      <div id="att-list" class="mb-3"><div class="text-muted">Loading…</div></div>
      <div class="border-top pt-3">
        <label class="form-label mb-1">Add a file <span class="text-muted">— photo, PDF or drawing, max 50 MB</span></label>
        <input id="att-file" type="file" class="form-control">
      </div>`, "modal-lg");
    const save = m.find("#crud-save"); save.textContent = "Upload";
    const canDelete = can(ctx, "Documents.Delete");

    async function refresh() {
      const list = m.find("#att-list");
      try {
        const r = await ctx.api(`/documents?entityType=${encodeURIComponent(entityType)}&entityId=${eid}&pageSize=100`);
        const docs = r.data || [];
        if (!docs.length) { list.innerHTML = '<div class="text-muted">No attachments yet.</div>'; return; }
        list.innerHTML = `<table class="table table-sm align-middle mb-0"><tbody>${docs.map((d) => `
          <tr><td><i class="fa fa-paperclip text-muted me-1"></i>${G.esc(d.fileName)}</td>
            <td class="text-muted" style="width:120px">${(d.sizeBytes / 1024 / 1024).toFixed(2)} MB</td>
            <td class="text-muted" style="width:150px">${G.esc(d.uploadedByName || "")}</td>
            <td class="text-end" style="width:120px">
              <button class="btn btn-sm btn-outline-primary" data-dl="${d.id}" data-fn="${G.esc(d.fileName)}"><i class="fa fa-download"></i></button>
              ${canDelete ? `<button class="btn btn-sm btn-outline-danger ms-1" data-del="${d.id}"><i class="fa fa-trash"></i></button>` : ""}
            </td></tr>`).join("")}</tbody></table>`;
        list.querySelectorAll("[data-dl]").forEach((b) => b.onclick = () => G.downloadDoc(b.dataset.dl, b.dataset.fn));
        list.querySelectorAll("[data-del]").forEach((b) => b.onclick = async () => {
          if (!confirm("Delete this attachment?")) return;
          try { await ctx.api("/documents/" + b.dataset.del, { method: "DELETE" }); refresh(); } catch (e) { G.toast(e.message, true); }
        });
      } catch (e) { list.innerHTML = `<div class="text-danger">${G.esc(e.message)}</div>`; }
    }

    save.onclick = async () => {
      const fileEl = m.find("#att-file"); const f = fileEl.files && fileEl.files[0];
      if (!f) return m.error("Choose a file to upload");
      if (f.size > 52428800) return m.error("File exceeds the 50 MB limit");
      const fd = new FormData();
      fd.append("file", f, f.name);
      fd.append("entityType", entityType); fd.append("entityId", String(eid));
      if (pid) fd.append("projectId", String(pid));
      fd.append("category", "Attachment");
      save.disabled = true;
      try {
        const res = await fetch("/api/v1/documents/upload", { method: "POST", headers: { Authorization: "Bearer " + localStorage.getItem("grc.token") }, body: fd });
        if (!res.ok) { let msg = "Upload failed (" + res.status + ")"; try { const j = await res.json(); if (j.title) msg = j.title; } catch (e) {} save.disabled = false; return m.error(msg); }
        fileEl.value = ""; save.disabled = false; toast("File uploaded"); refresh();
      } catch (e) { save.disabled = false; m.error(e.message); }
    };
    refresh();
  }

  async function documentUpload(ctx, reload) {
    let projects = [];
    try { projects = (await ctx.api("/projects?pageSize=200")).data || []; } catch (e) {}
    const projOpts = '<option value="">— none —</option>' + projects.map((p) => `<option value="${p.id}">${G.esc(p.projectNo + " · " + (p.name || ""))}</option>`).join("");
    const body = `
      <div class="mb-2"><label class="form-label">File <span class="text-danger">*</span></label><input id="dup-file" type="file" class="form-control"></div>
      <div class="mb-2"><label class="form-label">Project</label><select id="dup-proj" class="form-control">${projOpts}</select></div>
      <div class="mb-2"><label class="form-label">Category</label><input id="dup-cat" type="text" class="form-control" placeholder="e.g. Contract, Drawing, Photo, Permit"></div>
      <div class="row">
        <div class="col-7 mb-2"><label class="form-label">Linked to</label><select id="dup-et" class="form-control">
          <option value="Project">Project</option><option value="Vendor">Vendor</option><option value="Client">Client</option><option value="SiteSurvey">Site Survey</option><option value="PunchItem">Punch item</option><option value="Quotation">Quotation</option></select></div>
        <div class="col-5 mb-2"><label class="form-label">Linked record ID</label><input id="dup-eid" type="number" class="form-control" value="0"></div>
      </div>
      <small class="text-muted">Max 50 MB. The file is stored securely inside the system.</small>`;
    const m = G.modal("Upload document", body, "modal-lg");
    const save = m.find("#crud-save"); save.textContent = "Upload";
    save.onclick = async () => {
      const fileEl = m.find("#dup-file");
      const f = fileEl.files && fileEl.files[0];
      if (!f) return m.error("Choose a file to upload");
      if (f.size > 52428800) return m.error("File exceeds the 50 MB limit");
      const fd = new FormData();
      fd.append("file", f, f.name);
      const proj = m.find("#dup-proj").value; if (proj) fd.append("projectId", proj);
      fd.append("entityType", m.find("#dup-et").value);
      fd.append("entityId", m.find("#dup-eid").value || "0");
      const cat = m.find("#dup-cat").value; if (cat) fd.append("category", cat);
      save.disabled = true;
      try {
        const res = await fetch("/api/v1/documents/upload", { method: "POST", headers: { Authorization: "Bearer " + localStorage.getItem("grc.token") }, body: fd });
        if (!res.ok) { let msg = "Upload failed (" + res.status + ")"; try { const j = await res.json(); if (j.title) msg = j.title; } catch (e) {} save.disabled = false; return m.error(msg); }
        m.close(); toast("File uploaded"); reload();
      } catch (e) { save.disabled = false; m.error(e.message); }
    };
  }

  function modal(title, bodyHtml, sizeCls, opts) {
    const wrap = document.createElement("div");
    wrap.className = "modal fade"; wrap.tabIndex = -1;
    wrap.innerHTML = `<div class="modal-dialog ${sizeCls || ""} modal-dialog-centered modal-dialog-scrollable"><div class="modal-content">
      <div class="modal-header"><h5 class="modal-title">${title}</h5><button type="button" class="btn-close" data-bs-dismiss="modal"></button></div>
      <div class="modal-body">${bodyHtml}<div id="crud-merr" class="text-danger mt-2" style="display:none"></div></div>
      <div class="modal-footer"><button class="btn btn-light" data-bs-dismiss="modal">Cancel</button><button id="crud-save" class="btn btn-primary">Save</button></div>
    </div></div>`;
    document.body.appendChild(wrap);
    // Data-entry forms pass { static:true } so a stray backdrop click or Esc can't discard half-typed input —
    // the X and Cancel buttons remain the only ways to dismiss. Read-only popups stay freely dismissable.
    const inst = new window.bootstrap.Modal(wrap, (opts && opts.static) ? { backdrop: "static", keyboard: false } : undefined);
    inst.show();
    wrap.addEventListener("hidden.bs.modal", () => wrap.remove());
    return { el: wrap, find: (sel) => wrap.querySelector(sel), close: () => inst.hide(), error: (msg) => { const e = wrap.querySelector("#crud-merr"); e.textContent = msg; e.style.display = "block"; } };
  }

  function toast(msg, isErr) {
    // Toasts live in a fixed stack BELOW the app header (which is position:fixed and ~72-119px tall
    // depending on layout) so they never overlap the profile/bell controls. The theme's .alert-danger
    // background is 15%-transparent, so solid colours are forced inline for readability.
    let box = document.getElementById("grc-toasts");
    if (!box) {
      box = document.createElement("div");
      box.id = "grc-toasts";
      box.style.cssText = "position:fixed;top:130px;right:18px;z-index:2000;display:flex;flex-direction:column;gap:8px;align-items:flex-end;pointer-events:none;";
      document.body.appendChild(box);
    }
    const t = document.createElement("div");
    t.className = "alert " + (isErr ? "alert-danger" : "alert-success");
    t.style.cssText = "min-width:220px;max-width:360px;margin:0;pointer-events:auto;box-shadow:0 6px 18px rgba(0,0,0,.18);"
      + (isErr ? "background:#fdecea;border-color:#f5c2c7;color:#b02a37;" : "background:#d1e7dd;border-color:#badbcc;color:#0f5132;");
    t.textContent = msg;
    box.appendChild(t);
    setTimeout(() => t.remove(), 3500);
  }

  // ── Exposed helpers (used by the Project Hub and other custom views) ──
  G.modal = modal;
  G.toast = toast;
  G.attachments = (row, ctx, entityType) => attachmentsModal(row, ctx, entityType);   // photo/doc manager (used by custom pages)
  // RFQ V2 workspace (rfq.js) reuses the polished input modals + the generic modal/toast primitives.
  G.rfqActions = { recordQuote: rfqRecordQuote, clarifications: rfqClarifications, seedFromMr: rfqSeedFromMr, editForm: (cfg, row, ctx, reload) => openForm(cfg, row, ctx, reload) };
  G.modalDlg = (title, body, size, opts) => modal(title, body, size, opts);
  G.toastMsg = (msg, isErr) => toast(msg, isErr);
  G.can = can;
  G.fmtNum = fmtNum;
  G.cell = (v, type) => cell({ escapeHtml: (s) => G.esc(s) }, v, type);
  G.esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  G.openForm = openForm;

  // Full-screen blocking preloader (spinner + message). Counter-based so overlapping calls behave. Blocks all
  // clicks while shown → the user can't fire the same slow action twice.
  let _loaderCount = 0;
  function showLoader(message) {
    _loaderCount++;
    let ov = document.getElementById("grc-loader");
    if (!ov) {
      ov = document.createElement("div");
      ov.id = "grc-loader";
      ov.className = "grc-loader-overlay";
      ov.innerHTML = `<div class="grc-loader-box"><div class="grc-spinner"></div><div class="grc-loader-msg"></div></div>`;
      document.body.appendChild(ov);
    }
    ov.querySelector(".grc-loader-msg").textContent = message || "Please wait…";
    ov.classList.add("show");
  }
  function hideLoader() {
    _loaderCount = Math.max(0, _loaderCount - 1);
    if (_loaderCount === 0) { const ov = document.getElementById("grc-loader"); if (ov) ov.classList.remove("show"); }
  }
  G.showLoader = showLoader; G.hideLoader = hideLoader;

  // ── PDF audience chooser: Internal Company Copy / Client Copy / Both. Remembers the last choice. ──
  function pdfChooser() {
    return new Promise((resolve) => {
      const last = localStorage.getItem("grc.pdfCopy") || "client";
      const ov = document.createElement("div");
      ov.className = "grc-confirm-overlay";
      const opt = (val, icon, title, desc) => `
        <label class="grc-pdf-opt ${last === val ? "sel" : ""}" data-val="${val}">
          <input type="radio" name="pdfcopy" value="${val}" ${last === val ? "checked" : ""} class="form-check-input me-2" />
          <i class="fa fa-${icon} me-2"></i>
          <span><b>${title}</b><small class="d-block text-muted">${desc}</small></span>
        </label>`;
      ov.innerHTML = `
        <div class="grc-confirm-box" role="dialog" aria-modal="true" style="max-width:440px;text-align:left;">
          <div class="grc-confirm-title" style="text-align:center;">Generate PDF</div>
          <div class="grc-pdf-opts">
            ${opt("client", "user-tie", "Client Copy", "Clean, professional — safe to send out. No internal workflow information.")}
            ${opt("internal", "building", "Internal Company Copy", "Document control: approval history, revisions, audit + client acceptance box.")}
            ${opt("both", "copy", "Generate Both", "Downloads both PDFs together.")}
          </div>
          <div class="grc-confirm-actions" style="margin-top:16px;">
            <button type="button" class="btn btn-light grc-confirm-cancel">Cancel</button>
            <button type="button" class="btn btn-primary grc-confirm-ok">Generate</button>
          </div>
        </div>`;
      document.body.appendChild(ov);
      const done = (v) => { ov.remove(); document.removeEventListener("keydown", onKey); resolve(v); };
      const onKey = (e) => { if (e.key === "Escape") done(null); };
      ov.querySelectorAll(".grc-pdf-opt").forEach((l) => l.onclick = () => {
        ov.querySelectorAll(".grc-pdf-opt").forEach((x) => x.classList.remove("sel"));
        l.classList.add("sel"); l.querySelector("input").checked = true;
      });
      ov.querySelector(".grc-confirm-ok").onclick = () => {
        const v = (ov.querySelector("input[name=pdfcopy]:checked") || {}).value || "client";
        localStorage.setItem("grc.pdfCopy", v); done(v);
      };
      ov.querySelector(".grc-confirm-cancel").onclick = () => done(null);
      ov.onclick = (e) => { if (e.target === ov) done(null); };
      document.addEventListener("keydown", onKey);
    });
  }

  async function fetchPdfBlob(url) {
    const res = await fetch(url, { headers: { Authorization: "Bearer " + localStorage.getItem("grc.token") } });
    if (res.status === 403) throw new Error("You are not authorized to generate the Internal Company Copy");
    if (!res.ok) throw new Error("Could not generate PDF (" + res.status + ")");
    const cd = res.headers.get("Content-Disposition") || "";
    const fm = cd.match(/filename\*?=(?:UTF-8'')?"?([^";]+)/i);
    return { blob: await res.blob(), name: fm ? decodeURIComponent(fm[1]) : "document.pdf" };
  }

  // Open a centralized-engine PDF. Token-auth SPA → fetch with Bearer, then blob-open (a plain link can't send
  // the Authorization header). Users with the InternalDocs permission first choose the audience (Internal /
  // Client / Both); everyone else gets the clean Client Copy directly (the server enforces the same gate).
  // PDF generation can take a few seconds → blocking preloader + repeat-click guard.
  G.openDocPdf = async function (path, ctx) {
    if (G._pdfBusy) return;          // a PDF is already being generated — ignore extra clicks
    const withCopy = (c) => "/api/v1" + path + (path.includes("?") ? "&" : "?") + "copy=" + c;
    const allowInternal = !!(ctx && ctx.user) && can(ctx, "InternalDocs.Read");
    const choice = allowInternal ? await pdfChooser() : "client";
    if (!choice || G._pdfBusy) return;                 // cancelled (or a parallel click won the race)
    G._pdfBusy = true;
    showLoader("Generating PDF… this can take a few seconds.");
    try {
      if (choice === "both") {
        // Two files → download both (a second window.open would be popup-blocked).
        for (const c of ["internal", "client"]) {
          const { blob, name } = await fetchPdfBlob(withCopy(c));
          const url = URL.createObjectURL(blob);
          const a = document.createElement("a"); a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
          setTimeout(() => URL.revokeObjectURL(url), 60000);
        }
        toast("Internal + Client copies downloaded.");
      } else {
        const { blob } = await fetchPdfBlob(withCopy(choice));
        const url = URL.createObjectURL(blob);
        window.open(url, "_blank");
        setTimeout(() => URL.revokeObjectURL(url), 60000);
      }
    } catch (e) { toast(e.message, true); }
    finally { G._pdfBusy = false; hideLoader(); }
  };

  // Download a stored document file (token-auth fetch → blob → save with its filename).
  G.downloadDoc = async function (id, fileName) {
    try {
      const res = await fetch("/api/v1/documents/" + id + "/download", { headers: { Authorization: "Bearer " + localStorage.getItem("grc.token") } });
      if (!res.ok) { toast(res.status === 404 ? "No file attached to this document" : "Download failed (" + res.status + ")", true); return; }
      const url = URL.createObjectURL(await res.blob());
      const a = document.createElement("a"); a.href = url; a.download = fileName || "document"; document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) { toast(e.message, true); }
  };

  // ══════════════ PDF TEMPLATES (admin) — configure Internal Copy & Client Copy independently ══════════════
  G.renderPdfTemplates = async function (cfg, container, ctx) {
    container.innerHTML = head(cfg) + `<div id="pdft-wrap"><div class="card"><div class="card-body">Loading…</div></div></div>`;
    const wrap = container.querySelector("#pdft-wrap");
    let data;
    try { data = await ctx.api("/pdf-templates"); }
    catch (e) { wrap.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; return; }
    let docKey = data.docs[0].key;

    const FLAGS_INTERNAL = [
      ["watermark", "Status watermark (DRAFT / APPROVED / REJECTED)"],
      ["showApprovalTrail", "Approval history table"],
      ["showRevisionHistory", "Revision history table"],
      ["showAuditInfo", "Audit information table"],
      ["showClientSignature", "Client acceptance signature box"],
      ["showCompanySignature", "Company signature & stamp images"],
      ["showQr", "QR verification code"],
    ];
    const FLAGS_CLIENT = [
      ["showCompanySignature", "Company signature & stamp images"],
      ["showQr", "QR verification code"],
    ];

    const esc = (s) => (s || "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
    const card = (aud, flags, note) => {
      const o = data.templates[docKey][aud];
      return `
      <div class="col-lg-6 mb-3"><div class="card h-100"><div class="card-body" data-aud="${aud}">
        <h4 class="mb-1">${aud === "Internal" ? "Internal Company Copy" : "Client Copy"}</h4>
        <p class="text-muted fs-13 mb-3">${note}</p>
        ${flags.map(([k, label]) => `<div class="form-check mb-2"><input class="form-check-input" type="checkbox" id="pdft_${aud}_${k}" data-k="${k}" ${o[k] ? "checked" : ""}/><label class="form-check-label" for="pdft_${aud}_${k}">${label}</label></div>`).join("")}
        <div class="mb-2 mt-3"><label class="form-label">Footer text (optional)</label><input class="form-control" data-k="footerText" value="${esc(o.footerText)}" /></div>
        <div class="mb-3"><label class="form-label">Extra terms &amp; conditions (appended)</label><textarea class="form-control" rows="2" data-k="extraTerms">${esc(o.extraTerms)}</textarea></div>
        <button class="btn btn-primary btn-sm" data-save="${aud}">Save</button>
        <button class="btn btn-outline-secondary btn-sm ms-2" data-reset="${aud}">Reset to defaults</button>
      </div></div></div>`;
    };

    const draw = () => {
      wrap.innerHTML = `
        <div class="card mb-3"><div class="card-body py-3 d-md-flex align-items-center">
          <label class="me-3 mb-0 fw-bold">Document type</label>
          <select id="pdft-doc" class="form-select" style="max-width:340px">${data.docs.map((d) => `<option value="${d.key}" ${d.key === docKey ? "selected" : ""}>${d.label}</option>`).join("")}</select>
        </div></div>
        <div class="row">
          ${card("Internal", FLAGS_INTERNAL, "Full document-control copy for company records: status, approval history, revisions, audit + a client acceptance box. Only users with the Internal Documents permission can generate it.")}
          ${card("Client", FLAGS_CLIENT, "Clean customer-facing copy. Approval workflow, internal users, statuses, notes and audit data are NEVER shown — enforced by the system, regardless of these settings.")}
        </div>`;
      wrap.querySelector("#pdft-doc").onchange = (e) => { docKey = e.target.value; draw(); };
      wrap.querySelectorAll("[data-save]").forEach((b) => b.onclick = async () => {
        const aud = b.dataset.save, body = wrap.querySelector(`[data-aud="${aud}"]`), o = { ...data.templates[docKey][aud] };
        body.querySelectorAll("input[type=checkbox][data-k]").forEach((c) => o[c.dataset.k] = c.checked);
        body.querySelectorAll("input.form-control[data-k], textarea[data-k]").forEach((c) => o[c.dataset.k] = c.value || null);
        try { await ctx.api(`/pdf-templates/${docKey}/${aud}`, { method: "PUT", body: { options: o } }); data.templates[docKey][aud] = o; toast("Template saved."); }
        catch (e2) { toast(e2.message, true); }
      });
      wrap.querySelectorAll("[data-reset]").forEach((b) => b.onclick = async () => {
        const aud = b.dataset.reset;
        try { await ctx.api(`/pdf-templates/${docKey}/${aud}`, { method: "DELETE" }); data = await ctx.api("/pdf-templates"); toast("Reset to defaults."); draw(); }
        catch (e2) { toast(e2.message, true); }
      });
    };
    draw();
  };

  // ══════════════ ADMIN ACTIVITY CENTER — management timeline + today's-activity widget ══════════════
  const ACT_CATS = ["All", "User", "Approval", "Project", "Sales", "Financial", "Procurement", "Equipment", "Field", "System"];
  const ACT_CAT_ICON = { User: "user", Approval: "clipboard-check", Project: "folder-open", Sales: "handshake", Financial: "coins", Procurement: "shopping-cart", Equipment: "truck", Field: "clipboard-list", System: "cog" };
  const ACT_PRI_TONE = { High: "danger", Medium: "warning", Low: "secondary" };

  G.renderActivityCenter = async function (cfg, container, ctx) {
    const esc = (s) => (s == null ? "" : String(s)).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
    const state = { page: 1, pageSize: 40, category: "All", q: "", userId: "", priority: "", from: "", to: "", rows: [], total: 0, auto: true };
    let users = [];
    try { users = (await ctx.api("/users?page=1&pageSize=500")).data || []; } catch { /* optional */ }

    container.innerHTML = head(cfg) + `
      <div id="act-summary" class="row mb-3"></div>
      <div class="card mb-3"><div class="card-body py-3">
        <div id="act-cats" class="mb-2"></div>
        <div class="row g-2 align-items-end">
          <div class="col-md-3"><label class="form-label mb-0 fs-13">Search</label><input id="act-q" class="form-control form-control-sm" placeholder="quotation, approve, login…" /></div>
          <div class="col-md-2"><label class="form-label mb-0 fs-13">User</label><select id="act-user" class="form-select form-select-sm"><option value="">All users</option>${users.map((u) => `<option value="${u.id}">${esc(u.fullName || u.userName)}</option>`).join("")}</select></div>
          <div class="col-md-2"><label class="form-label mb-0 fs-13">Priority</label><select id="act-pri" class="form-select form-select-sm"><option value="">All</option><option>High</option><option>Medium</option><option>Low</option></select></div>
          <div class="col-md-2"><label class="form-label mb-0 fs-13">From</label><input id="act-from" type="date" class="form-control form-control-sm" /></div>
          <div class="col-md-2"><label class="form-label mb-0 fs-13">To</label><input id="act-to" type="date" class="form-control form-control-sm" /></div>
          <div class="col-md-1 d-flex gap-1"><button id="act-apply" class="btn btn-primary btn-sm w-100">Apply</button></div>
        </div>
        <div class="mt-2 d-flex align-items-center gap-2">
          <button id="act-clear" class="btn btn-outline-secondary btn-xs">Clear</button>
          <button id="act-export" class="btn btn-outline-success btn-xs"><i class="fa fa-file-excel me-1"></i>Export</button>
          <label class="ms-auto mb-0 fs-13"><input type="checkbox" id="act-auto" checked /> Auto-refresh</label>
          <button id="act-refresh" class="btn btn-outline-primary btn-xs"><i class="fa fa-sync"></i></button>
        </div>
      </div></div>
      <div id="act-feed"></div>
      <div id="act-more" class="text-center my-3"></div>`;

    const $ = (id) => container.querySelector(id);
    const drawCats = () => { $("#act-cats").innerHTML = ACT_CATS.map((c) => `<button class="btn btn-xs ${state.category === c ? "btn-primary" : "btn-outline-primary"} me-1 mb-1" data-cat="${c}">${c}</button>`).join(""); container.querySelectorAll("[data-cat]").forEach((b) => b.onclick = () => { state.category = b.dataset.cat; state.page = 1; load(true); }); };

    async function loadSummary() {
      try {
        const s = await ctx.api("/activity/summary");
        $("#act-summary").innerHTML = `<div class="col-12"><div class="fs-13 text-muted mb-1">Today's activity · ${esc(s.date)} · ${s.totalToday} total</div></div>` +
          s.tiles.map((t) => `<div class="col-6 col-md-3 col-xl mb-2"><div class="card mb-0 h-100"><div class="card-body py-2 px-3 d-flex align-items-center">
            <span class="grc-stat-ic me-2 bg-${t.tone} text-white" style="width:38px;height:38px;font-size:15px;"><i class="fa fa-${t.icon}"></i></span>
            <div><div class="h4 mb-0">${t.value}</div><div class="fs-12 text-muted">${esc(t.label)}</div></div></div></div></div>`).join("");
      } catch (e) { $("#act-summary").innerHTML = ""; }
    }

    function itemRow(a) {
      const tone = ACT_PRI_TONE[a.priority] || "secondary";
      const icon = ACT_CAT_ICON[a.category] || "circle";
      const open = a.slug ? `<button class="btn btn-xs btn-outline-primary" data-open="${a.slug}"><i class="fa fa-arrow-up-right-from-square me-1"></i>Open</button>` : "";
      return `<div class="grc-act-feed-row">
        <span class="grc-act-dot bg-${tone}" title="${a.priority} priority"></span>
        <span class="grc-act-cat"><i class="fa fa-${icon} me-1"></i>${esc(a.category)}</span>
        <span class="grc-act-text">${esc(a.text)}</span>
        <span class="grc-act-when">${esc(a.when)}</span>
        ${open}
      </div>`;
    }

    async function load(reset) {
      const feed = $("#act-feed");
      if (reset) { state.page = 1; feed.innerHTML = `<div class="text-center text-muted py-4">Loading…</div>`; }
      const qs = new URLSearchParams({ page: state.page, pageSize: state.pageSize });
      if (state.category && state.category !== "All") qs.set("category", state.category);
      if (state.q) qs.set("q", state.q);
      if (state.userId) qs.set("userId", state.userId);
      if (state.priority) qs.set("priority", state.priority);
      if (state.from) qs.set("from", state.from);
      if (state.to) qs.set("to", state.to);
      let res;
      try { res = await ctx.api("/activity/feed?" + qs.toString()); }
      catch (e) { feed.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
      if (reset) state.rows = [];
      state.rows = state.rows.concat(res.data || []);
      state.total = res.total;
      feed.innerHTML = state.rows.length ? state.rows.map(itemRow).join("") : `<div class="text-center text-muted py-4">No activity for these filters.</div>`;
      container.querySelectorAll("[data-open]").forEach((b) => b.onclick = () => { location.hash = "#" + b.dataset.open; window.dispatchEvent(new HashChangeEvent("hashchange")); });
      $("#act-more").innerHTML = state.rows.length < state.total ? `<button class="btn btn-outline-primary btn-sm" id="act-loadmore">Load more (${state.rows.length} of ${state.total})</button>` : (state.total ? `<span class="text-muted fs-13">All ${state.total} shown</span>` : "");
      const lm = $("#act-loadmore"); if (lm) lm.onclick = () => { state.page++; load(false); };
    }

    // Wire controls
    drawCats();
    $("#act-apply").onclick = () => { state.q = $("#act-q").value.trim(); state.userId = $("#act-user").value; state.priority = $("#act-pri").value; state.from = $("#act-from").value; state.to = $("#act-to").value; load(true); };
    $("#act-q").onkeydown = (e) => { if (e.key === "Enter") $("#act-apply").click(); };
    $("#act-clear").onclick = () => { state.q = state.userId = state.priority = state.from = state.to = ""; state.category = "All"; $("#act-q").value = ""; $("#act-user").value = ""; $("#act-pri").value = ""; $("#act-from").value = ""; $("#act-to").value = ""; drawCats(); load(true); };
    $("#act-refresh").onclick = () => { loadSummary(); load(true); };
    $("#act-auto").onchange = (e) => { state.auto = e.target.checked; };
    $("#act-export").onclick = () => {
      if (!state.rows.length) return toast("Nothing to export yet.", true);
      const cols = [["when", "When (Kuwait)"], ["priority", "Priority"], ["category", "Category"], ["actor", "User"], ["action", "Action"], ["entityType", "Type"], ["docNo", "Reference"], ["text", "Activity"]];
      const cell = (v) => { let s = v == null ? "" : String(v); if (/^[=+\-@\t\r]/.test(s)) s = "'" + s; return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
      const csv = "﻿" + cols.map((c) => c[1]).join(",") + "\r\n" + state.rows.map((r) => cols.map((c) => cell(r[c[0]])).join(",")).join("\r\n");
      const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8;" }));
      const a = document.createElement("a"); a.href = url; a.download = "activity_" + new Date().toISOString().slice(0, 10) + ".csv"; document.body.appendChild(a); a.click(); a.remove(); URL.revokeObjectURL(url);
    };

    loadSummary(); load(true);
    // Live auto-refresh (page-1 only) every 30s; stops when the user navigates away (container detached).
    const timer = setInterval(() => {
      if (!document.body.contains(container)) { clearInterval(timer); return; }
      if (state.auto && state.page === 1) { loadSummary(); load(true); }
    }, 30000);
  };
})();
