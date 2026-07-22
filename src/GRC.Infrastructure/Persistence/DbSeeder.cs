using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Infrastructure.Persistence;

/// <summary>Idempotent seed of the security baseline, numbering sequences and company profile.</summary>
public static class DbSeeder
{
    private static readonly string[] Modules =
    {
        "Departments","Designations","Users","Roles","ApprovalMatrix","Numbering",
        "Clients","Inquiries","SiteSurveys","Boq","Estimation","Quotations",
        "Projects","Wbs","Budgets","ChangeOrders","Progress","Milestones",
        "Procurement","Vendors","Inventory","Expenses","Billing","Payments",
        "Equipment","DailyLogs","Rfi","Risk","PunchList","Documents","Reports","Settings","Audit",
        "Contracts","Resources","Items",
        "InternalDocs",   // gate for generating INTERNAL COPY PDFs (document control / approval trail)
        "Custody",        // Phase-2 hierarchical custody (Create = may FUND custody → Finance/Admin by decision)
        "SystemConfig",   // System Configuration center. Action mapping: Read=View · Edit=Edit ·
                          // Approve=Test-connection · FullControl=Reveal/Export/Import/Restore.
                          // Deliberately NOT in the one-time Viewer-Read seed (already burned) — only
                          // Super Admin (auto FullControl) + the explicit Admin grant below see it.
    };

    private static readonly PermissionAction[] Actions =
    {
        PermissionAction.Read, PermissionAction.Create, PermissionAction.Edit,
        PermissionAction.Delete, PermissionAction.Approve, PermissionAction.FullControl,
    };

    // key, prefix, pad, scope
    private static readonly (string key, string prefix, int pad, SequenceScope scope)[] Sequences =
    {
        ("EMPLOYEE","EMP",4,SequenceScope.Global), ("DEPARTMENT","DEP",4,SequenceScope.Global),
        ("CLIENT","CLI",6,SequenceScope.Global), ("INQUIRY","INQ",4,SequenceScope.Yearly),
        ("SURVEY","SRV",4,SequenceScope.Global), ("BOQ","BOQ",4,SequenceScope.Yearly),
        ("ESTIMATION","EST",4,SequenceScope.Global), ("QUOTATION","QTN",4,SequenceScope.Yearly),
        ("PROJECT","PRJ",5,SequenceScope.Global), ("BUDGET","BUD",5,SequenceScope.Global),
        ("CHANGEORDER","CO",4,SequenceScope.Yearly), ("PROGRESS","PRG",4,SequenceScope.Global),
        ("VENDOR","VND",4,SequenceScope.Global), ("MATERIALREQUEST","MR",4,SequenceScope.Yearly),
        ("RFQ","RFQ",4,SequenceScope.Yearly), ("VENDORQUOTE","VQ",4,SequenceScope.Global),
        ("PO","PO",4,SequenceScope.Yearly), ("GRN","GRN",4,SequenceScope.Yearly),
        ("VENDORINVOICE","VINV",4,SequenceScope.Yearly), ("VENDORPAYMENT","VPAY",4,SequenceScope.Global),
        ("MATERIAL","MAT",4,SequenceScope.Global), ("WAREHOUSE","WH",4,SequenceScope.Global),
        ("STOCKTRANSFER","TRN",4,SequenceScope.Global), ("CUSTODY","CUS",4,SequenceScope.Global),
        ("CUSTODYASSIGN","CUA",4,SequenceScope.Yearly), ("CUSTODYEXPENSE","CUX",4,SequenceScope.Yearly), ("CUSTODYRETURN","CUR",4,SequenceScope.Yearly),
        ("EXPENSE","EXP",4,SequenceScope.Yearly), ("INVOICE","INV",4,SequenceScope.Yearly),
        ("PAYMENT","PAY",4,SequenceScope.Yearly), ("CONTRACT","CON",4,SequenceScope.Yearly),
        ("EQUIPMENT","EQP",4,SequenceScope.Global), ("FUEL","FUEL",4,SequenceScope.Global),
        ("MAINTENANCE","MNT",4,SequenceScope.Global), ("EQUIPMENTREQUEST","EQR",4,SequenceScope.Global),
        ("RESOURCE","RES",4,SequenceScope.Global), ("DAILYLOG","DL",4,SequenceScope.Yearly),
        ("RFI","RFI",4,SequenceScope.Yearly), ("SUBMITTAL","SUB",4,SequenceScope.Global),
        ("RISK","RSK",4,SequenceScope.Global), ("DOCUMENT","DOC",4,SequenceScope.Global),
        ("ITEM","ITM",4,SequenceScope.Global),
        ("RETENTION","RTR",4,SequenceScope.Yearly), ("ADVANCE","ADV",4,SequenceScope.Yearly),
    };

    // Canonical role set (admins can add more at runtime).
    private static readonly (string name, bool checker)[] Roles =
    {
        ("Super Admin", true), ("Admin", true), ("Finance Manager", true), ("Accountant", false),
        ("Project Manager", true), ("Site Engineer", false), ("Viewer", false),
    };

    public static async Task SeedAsync(AppDbContext db, IPasswordService pw,
        string adminUser, string adminEmail, string adminPassword, CancellationToken ct = default)
    {
        await db.Database.MigrateAsync(ct);

        // ── Permissions (idempotent: provision any missing module × action, so new modules light up) ──
        var existingCodes = (await db.Permissions.Select(p => p.Code).ToListAsync(ct)).ToHashSet();
        var addedPerm = false;
        foreach (var m in Modules)
            foreach (var a in Actions)
                if (existingCodes.Add($"{m}.{a}")) { db.Permissions.Add(new Permission { Module = m, Action = a, Code = $"{m}.{a}" }); addedPerm = true; }
        if (addedPerm) await db.SaveChangesAsync(ct);

        // ── Custody grants (idempotent, runs on existing DBs too): per the 2026-07-08 architecture decision,
        //    the roles named "Admin" and "Finance Manager" hold the full Custody module (Create = may fund
        //    custody roots). Other roles get access only if an admin grants it. Users must re-login (perms in JWT).
        var custodyPerms = await db.Permissions.Where(p => p.Module == "Custody").ToListAsync(ct);
        var custodyRoles = await db.Roles.Where(r => r.Name == "Admin" || r.Name == "Finance Manager").ToListAsync(ct);
        if (custodyPerms.Count > 0 && custodyRoles.Count > 0)
        {
            var have = (await db.RolePermissions.Where(rp => custodyPerms.Select(p => p.Id).Contains(rp.PermissionId))
                .Select(rp => new { rp.RoleId, rp.PermissionId }).ToListAsync(ct)).ToHashSet();
            var grantAdded = false;
            foreach (var r in custodyRoles)
                foreach (var p in custodyPerms)
                    if (have.Add(new { RoleId = r.Id, PermissionId = p.Id }))
                    { db.RolePermissions.Add(new RolePermission { RoleId = r.Id, PermissionId = p.Id, Level = PermissionAction.FullControl }); grantAdded = true; }
            if (grantAdded) await db.SaveChangesAsync(ct);
        }

        // ── SystemConfig grants (idempotent, mirrors the custody block): the "Admin" role is this
        //    system's IT-administrator seat — it gets the full System Configuration module. Nobody
        //    else is granted anything here; other roles see the area only if an admin grants it. ──
        var sysCfgPerms = await db.Permissions.Where(p => p.Module == "SystemConfig").ToListAsync(ct);
        var adminRole = await db.Roles.FirstOrDefaultAsync(r => r.Name == "Admin", ct);
        if (sysCfgPerms.Count > 0 && adminRole is not null)
        {
            var haveSc = (await db.RolePermissions.Where(rp => rp.RoleId == adminRole.Id)
                .Select(rp => rp.PermissionId).ToListAsync(ct)).ToHashSet();
            var scAdded = false;
            foreach (var p in sysCfgPerms)
                if (haveSc.Add(p.Id))
                { db.RolePermissions.Add(new RolePermission { RoleId = adminRole.Id, PermissionId = p.Id, Level = p.Action }); scAdded = true; }
            if (scAdded) await db.SaveChangesAsync(ct);
        }

        // ── Roles ──
        if (!await db.Roles.AnyAsync(ct))
        {
            foreach (var (name, checker) in Roles)
                db.Roles.Add(new Role { Name = name, IsSystem = true, IsCheckerRole = checker });
            await db.SaveChangesAsync(ct);
        }

        // ── Super Admin gets FullControl on everything (idempotent: covers newly-added modules) ──
        var superRole = await db.Roles.FirstAsync(r => r.Name == "Super Admin", ct);
        var superHas = (await db.RolePermissions.Where(rp => rp.RoleId == superRole.Id).Select(rp => rp.PermissionId).ToListAsync(ct)).ToHashSet();
        foreach (var p in await db.Permissions.Where(p => p.Action == PermissionAction.FullControl).ToListAsync(ct))
            if (superHas.Add(p.Id)) db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionId = p.Id, Level = PermissionAction.FullControl });
        await db.SaveChangesAsync(ct);

        // ── Viewer gets Read on everything — ONCE, at first seed (guarded flag). Re-running on every boot
        // would silently restore any Read grant an admin later removed, defeating least-privilege narrowing. ──
        if (!await db.AppSettings.AnyAsync(s => s.Key == "Seed.ViewerRead.v1", ct))
        {
            var viewerRole = await db.Roles.FirstAsync(r => r.Name == "Viewer", ct);
            var viewerHas = (await db.RolePermissions.Where(rp => rp.RoleId == viewerRole.Id).Select(rp => rp.PermissionId).ToListAsync(ct)).ToHashSet();
            foreach (var p in await db.Permissions.Where(p => p.Action == PermissionAction.Read).ToListAsync(ct))
                if (viewerHas.Add(p.Id)) db.RolePermissions.Add(new RolePermission { RoleId = viewerRole.Id, PermissionId = p.Id, Level = PermissionAction.Read });
            db.AppSettings.Add(new AppSetting { Key = "Seed.ViewerRead.v1", Value = "done", Category = "Backfill" });
            await db.SaveChangesAsync(ct);
        }

        // ── Default permission sets for the seeded business roles — ONCE (guarded flag). The roles ship
        //    empty; without this, assigning a user a role grants nothing (the #1 "granted a role but no
        //    access" cause). Admins can refine any of these later on the Roles screen — this block never
        //    re-runs, so it won't undo their edits. Letters: V=Read C=Create E=Edit D=Delete A=Approve F=Full. ──
        if (!await db.AppSettings.AnyAsync(s => s.Key == "Seed.RoleDefaults.v1", ct))
        {
            var codeToId = await db.Permissions.ToDictionaryAsync(p => p.Code, p => p.Id, ct);
            var roleNameToId = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id, ct);

            async Task GrantDefaults(string roleName, string spec)
            {
                if (!roleNameToId.TryGetValue(roleName, out var roleId)) return;
                var have = (await db.RolePermissions.Where(rp => rp.RoleId == roleId).Select(rp => rp.PermissionId).ToListAsync(ct)).ToHashSet();
                foreach (var token in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var bits = token.Split(':');
                    var module = bits[0].Trim();
                    foreach (var ch in bits[1].Trim())
                    {
                        var action = ch switch
                        {
                            'V' => PermissionAction.Read, 'C' => PermissionAction.Create, 'E' => PermissionAction.Edit,
                            'D' => PermissionAction.Delete, 'A' => PermissionAction.Approve, 'F' => PermissionAction.FullControl,
                            _ => PermissionAction.NoAccess,
                        };
                        if (action == PermissionAction.NoAccess) continue;
                        if (codeToId.TryGetValue($"{module}.{action}", out var pid) && have.Add(pid))
                            db.RolePermissions.Add(new RolePermission { RoleId = roleId, PermissionId = pid, Level = action });
                    }
                }
            }

            // Admin — full operational control across every module (still NOT a super-admin: cannot forge
            // tokens or mint super-admins; the RolesController sensitive-grant guard still applies to it).
            await GrantDefaults("Admin", string.Join(";", Modules.Select(m => $"{m}:F")));
            await GrantDefaults("Finance Manager",
                "Billing:VCEA;Payments:VCEA;Expenses:VCEA;Budgets:VCEA;Contracts:VCEA;Procurement:VCEA;Vendors:VCE;Reports:V;Projects:V;Clients:V;Documents:VC;Audit:V;Quotations:V;Boq:V");
            await GrantDefaults("Accountant",
                "Billing:VCE;Payments:VCE;Expenses:VCE;Reports:V;Vendors:V;Procurement:V;Projects:V;Clients:V;Documents:V");
            await GrantDefaults("Project Manager",
                "Projects:VCEA;Wbs:VCE;Progress:VCEA;Milestones:VCEA;ChangeOrders:VCEA;DailyLogs:VCE;Rfi:VCEA;PunchList:VCE;Risk:VCE;Documents:VCE;Boq:VCE;Quotations:VCE;Estimation:VC;Procurement:VCE;Budgets:V;Reports:V;Inquiries:VCE;SiteSurveys:VCE;Clients:V;Vendors:V;Resources:VCE;Equipment:VC;Contracts:V;Inventory:V");
            await GrantDefaults("Site Engineer",
                "DailyLogs:VCE;Progress:VCE;Rfi:VCE;PunchList:VCE;Documents:VC;Milestones:V;Projects:V;Wbs:V;Risk:VC;Inventory:V;Procurement:VC;Resources:V;Equipment:V");
            await GrantDefaults("Supervisor",
                "DailyLogs:VCEA;Progress:VCEA;PunchList:VCEA;Rfi:VCE;Documents:VC;Projects:V;Milestones:V;Resources:VCE;Inventory:V;Equipment:V;Procurement:V");

            db.AppSettings.Add(new AppSetting { Key = "Seed.RoleDefaults.v1", Value = "done", Category = "Backfill" });
            await db.SaveChangesAsync(ct);
        }

        // ── Number sequences (idempotent: add any missing key so newly-added modules get numbering) ──
        var existingSeqKeys = (await db.NumberSequences.Select(s => s.Key).ToListAsync(ct)).ToHashSet();
        var addedSeq = false;
        var year = DateTime.UtcNow.Year;
        foreach (var (key, prefix, pad, scope) in Sequences)
        {
            if (!existingSeqKeys.Add(key)) continue;
            db.NumberSequences.Add(new NumberSequence
            {
                Key = key,
                Prefix = prefix,
                Pad = pad,
                NextValue = 1,
                Scope = scope,
                Year = scope == SequenceScope.Yearly ? year : null,
                Format = scope == SequenceScope.Yearly ? "{prefix}-{year}-{seq}" : "{prefix}-{seq}",
                IsActive = true,
            });
            addedSeq = true;
        }
        if (addedSeq) await db.SaveChangesAsync(ct);

        // ── Company profile ──
        if (!await db.CompanyProfiles.AnyAsync(ct))
        {
            db.CompanyProfiles.Add(new CompanyProfile { Name = "G&R Construction", Currency = "KD" });
            await db.SaveChangesAsync(ct);
        }

        // ── Expense categories ──
        if (!await db.Set<ExpenseCategory>().AnyAsync(ct))
        {
            foreach (var name in new[] { "Site", "Transportation", "Fuel", "Accommodation", "Petty Cash", "Miscellaneous" })
                db.Set<ExpenseCategory>().Add(new ExpenseCategory { Name = name, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        // ── Delivery Terms / Delivery Period master lists (quotation commercial terms) ──
        if (!await db.Set<DeliveryTerm>().AnyAsync(ct))
        {
            var terms = new[] { "Ex-Works (EXW)", "Delivered at Site", "CIF", "FOB", "As Per Contract" };
            for (var i = 0; i < terms.Length; i++) db.Set<DeliveryTerm>().Add(new DeliveryTerm { Value = terms[i], IsActive = true, SortOrder = i });
            await db.SaveChangesAsync(ct);
        }
        if (!await db.Set<DeliveryPeriod>().AnyAsync(ct))
        {
            var periods = new[] { "Immediate", "7 Days", "15 Days", "30 Days", "45 Days", "60 Days", "As Per Project Schedule" };
            for (var i = 0; i < periods.Length; i++) db.Set<DeliveryPeriod>().Add(new DeliveryPeriod { Value = periods[i], IsActive = true, SortOrder = i });
            await db.SaveChangesAsync(ct);
        }

        // ── One-time: reformat client codes to the CLI-000001 "Client Reference Number" scheme ──
        // (Reuses the existing ClientCode as the single client identifier; renumbers every client so the
        //  format is consistent. Guarded on the old "CLT" prefix so it runs exactly once per environment.)
        var clientSeq = await db.NumberSequences.FirstOrDefaultAsync(s => s.Key == "CLIENT", ct);
        if (clientSeq is not null && clientSeq.Prefix == "CLT")
        {
            clientSeq.Prefix = "CLI";
            clientSeq.Pad = 6;
            var clients = await db.Set<Client>().IgnoreQueryFilters().OrderBy(c => c.Id).ToListAsync(ct);
            var n = 1;
            foreach (var c in clients) { c.ClientCode = $"CLI-{n:D6}"; n++; }
            clientSeq.NextValue = n;
            await db.SaveChangesAsync(ct);
        }

        // ── One-time: backfill Site/delivery address onto projects (and their POs) from the originating inquiry ──
        // (Projects created before the site-address feature never inherited it, so their Ship-To fell back to the
        //  short Location. New projects already inherit it in ApprovalFinalizer; this fixes the existing ones.)
        if (!await db.Set<AppSetting>().AnyAsync(s => s.Key == "Backfill.SiteAddress.v1", ct))
        {
            var projects = await db.Set<Project>()
                .Include(p => p.SourceQuotation!).ThenInclude(q => q.Boq!).ThenInclude(b => b.Inquiry)
                .Where(p => (p.SiteAddress == null || p.SiteAddress == "") && p.SourceQuotationId != null)
                .ToListAsync(ct);
            foreach (var p in projects)
            {
                var addr = p.SourceQuotation?.Boq?.Inquiry?.SiteAddress;
                if (!string.IsNullOrWhiteSpace(addr)) p.SiteAddress = addr;
            }
            if (projects.Count > 0) await db.SaveChangesAsync(ct);

            // Re-point POs whose delivery location is blank or just the project's short Location (a stale auto-fill).
            var pos = await db.Set<PurchaseOrder>().Include(po => po.Project).ToListAsync(ct);
            foreach (var po in pos)
            {
                var site = po.Project?.SiteAddress;
                if (!string.IsNullOrWhiteSpace(site) &&
                    (string.IsNullOrWhiteSpace(po.DeliveryLocation) || po.DeliveryLocation == po.Project!.Location))
                    po.DeliveryLocation = site;
            }
            if (pos.Count > 0) await db.SaveChangesAsync(ct);

            db.Set<AppSetting>().Add(new AppSetting { Key = "Backfill.SiteAddress.v1", Value = "done", Category = "Backfill" });
            await db.SaveChangesAsync(ct);
        }

        // ── One-time: switch existing POs to LIVE project-address delivery ──
        // The model is now "PurchaseOrder.DeliveryLocation = an explicit per-PO override ONLY; blank = deliver to the
        // project's CURRENT site address (resolved live at render)". The old create/backfill stored a snapshot of the
        // project address into each PO, so an edit to the project never reached its POs. Clear those snapshots (where a
        // PO's location just mirrors the project's site address or short Location) so those POs follow the project live.
        // A genuinely different typed override (not equal to the project's address) is left untouched.
        if (!await db.Set<AppSetting>().AnyAsync(s => s.Key == "Backfill.PoLiveDelivery.v1", ct))
        {
            var pos = await db.Set<PurchaseOrder>().Include(po => po.Project).ToListAsync(ct);
            foreach (var po in pos)
            {
                if (string.IsNullOrWhiteSpace(po.DeliveryLocation)) continue;
                if (po.DeliveryLocation == po.Project?.SiteAddress || po.DeliveryLocation == po.Project?.Location)
                    po.DeliveryLocation = null; // was an auto-snapshot → inherit the project's site address live
            }
            if (pos.Count > 0) await db.SaveChangesAsync(ct);
            db.Set<AppSetting>().Add(new AppSetting { Key = "Backfill.PoLiveDelivery.v1", Value = "done", Category = "Backfill" });
            await db.SaveChangesAsync(ct);
        }

        // ── One-time: seed the "who approved" register from the existing engine approval decisions ──
        // Going forward the SaveChanges interceptor stamps every Status→Approved; this backfills history for
        // documents that went through the approval engine (the final approver per document).
        if (!await db.Set<AppSetting>().AnyAsync(s => s.Key == "Backfill.DocumentApprovals.v1", ct))
        {
            var decisions = await db.Set<ApprovalDecision>()
                .Where(d => d.Action == ApprovalAction.Approve)
                .Select(d => new
                {
                    d.ApprovalStep!.ApprovalRequest!.EntityType,
                    d.ApprovalStep.ApprovalRequest.EntityId,
                    d.DeciderId,
                    d.DecidedAtUtc,
                })
                .ToListAsync(ct);
            var existing = (await db.Set<DocumentApproval>().Select(x => new { x.EntityType, x.EntityId }).ToListAsync(ct))
                .Select(x => x.EntityType + "#" + x.EntityId).ToHashSet();
            foreach (var g in decisions.GroupBy(d => new { d.EntityType, d.EntityId }))
            {
                if (existing.Contains(g.Key.EntityType + "#" + g.Key.EntityId)) continue;
                var final = g.OrderByDescending(x => x.DecidedAtUtc).First(); // the approval that completed it
                db.Set<DocumentApproval>().Add(new DocumentApproval
                {
                    EntityType = g.Key.EntityType,
                    EntityId = g.Key.EntityId,
                    ApprovedById = final.DeciderId,
                    ApprovedAtUtc = final.DecidedAtUtc,
                });
            }
            db.Set<AppSetting>().Add(new AppSetting { Key = "Backfill.DocumentApprovals.v1", Value = "done", Category = "Backfill" });
            await db.SaveChangesAsync(ct);
        }

        // ── Default approval matrix (sensible bands; admins refine via the Approval Matrix screen) ──
        if (!await db.ApprovalMatrixRules.AnyAsync(ct))
        {
            var roleIds = await db.Roles.ToDictionaryAsync(r => r.Name, r => (long?)r.Id, ct);
            long? Pm = roleIds.GetValueOrDefault("Project Manager");
            long? Fin = roleIds.GetValueOrDefault("Finance Manager");
            long? Adm = roleIds.GetValueOrDefault("Admin");
            const decimal Big = 1_000_000_000m;
            void Rule(string doc, decimal min, decimal max, int steps, long? s1, long? s2) =>
                db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = doc, MinAmount = min, MaxAmount = max, RequiredSteps = steps, Step1RoleId = s1, Step2RoleId = s2, EscalationHours = 48, IsActive = true });

            Rule("Expense", 0, 1000, 1, Pm, null);           // small spend → PM signs off
            Rule("Expense", 1000, Big, 2, Pm, Fin);          // larger spend → PM then Finance
            Rule("PurchaseOrder", 0, 5000, 1, Fin, null);
            Rule("PurchaseOrder", 5000, Big, 2, Fin, Adm);   // big commitments → Finance then Admin
            Rule("VendorInvoice", 0, Big, 1, Fin, null);
            Rule("ChangeOrder", 0, Big, 2, Pm, Fin);         // scope/cost change → PM then Finance
            Rule("Quotation", 0, Big, 1, Adm, null);         // approving creates the project
            Rule("EquipmentCost", 0, Big, 1, Pm, null);
            await db.SaveChangesAsync(ct);
        }

        // Client payment (money-in) maker-checker + material request routing + a 3-level PO chain (banking-grade).
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "Payment", ct))
        {
            var pm = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var fin = await db.Roles.Where(r => r.Name == "Finance Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "Payment", MinAmount = 0, MaxAmount = 1_000_000_000m, RequiredSteps = 2, Step1RoleId = pm, Step2RoleId = fin, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "MaterialRequest", ct))
        {
            var pm = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "MaterialRequest", MinAmount = 0, MaxAmount = 1_000_000_000m, RequiredSteps = 1, Step1RoleId = pm, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }
        // 3-level chain for large purchase orders (PM → Finance → Admin), banking-grade escalation above 20,000 KD.
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "PurchaseOrder" && r.RequiredSteps == 3, ct))
        {
            var pm = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var fin = await db.Roles.Where(r => r.Name == "Finance Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var adm = await db.Roles.Where(r => r.Name == "Admin").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "PurchaseOrder", MinAmount = 20000, MaxAmount = 1_000_000_000m, RequiredSteps = 3, Step1RoleId = pm, Step2RoleId = fin, Step3RoleId = adm, EscalationHours = 24, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.AppSettings.AnyAsync(s => s.Key == "Security.PasswordMinLength", ct))
            db.AppSettings.Add(new AppSetting { Key = "Security.PasswordMinLength", Value = "8", Category = "Security" });
        await db.SaveChangesAsync(ct);

        // BOQ approval routing (idempotent) — a PM signs off the bill of quantities before it is priced into a quotation.
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "Boq", ct))
        {
            var pmId = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "Boq", MinAmount = 0, MaxAmount = 1_000_000_000m, RequiredSteps = 1, Step1RoleId = pmId, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        // Client invoice approval routing (idempotent) — PM then Finance Manager (dual approval for money-in).
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "Invoice", ct))
        {
            var pmId = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var finId = await db.Roles.Where(r => r.Name == "Finance Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "Invoice", MinAmount = 0, MaxAmount = 1_000_000_000m, RequiredSteps = 2, Step1RoleId = pmId, Step2RoleId = finId, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        // Vendor payment approval routing (idempotent) — Finance Manager then Admin (DUAL approval for money-out).
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "VendorPayment", ct))
        {
            var finId = await db.Roles.Where(r => r.Name == "Finance Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var admId = await db.Roles.Where(r => r.Name == "Admin").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "VendorPayment", MinAmount = 0, MaxAmount = 1_000_000_000m, RequiredSteps = 2, Step1RoleId = finId, Step2RoleId = admId, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        // RFQ award routing (V2, idempotent): the award itself is approved BEFORE any PO exists. Bands start as
        // copies of the ACTIVE PurchaseOrder bands (same money = same approvers) — admin-editable afterwards.
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "RfqAward", ct))
        {
            var poRules = await db.ApprovalMatrixRules.AsNoTracking()
                .Where(r => r.DocType == "PurchaseOrder" && r.IsActive && r.ProjectId == null).ToListAsync(ct);
            foreach (var p in poRules)
                db.ApprovalMatrixRules.Add(new ApprovalMatrixRule
                {
                    DocType = "RfqAward", MinAmount = p.MinAmount, MaxAmount = p.MaxAmount, RequiredSteps = p.RequiredSteps,
                    Step1RoleId = p.Step1RoleId, Step2RoleId = p.Step2RoleId, Step3RoleId = p.Step3RoleId,
                    EscalationHours = p.EscalationHours, IsActive = true,
                });
            if (poRules.Count > 0) await db.SaveChangesAsync(ct);
        }

        // Custody-expense approval routing (idempotent) — mirrors Expense bands: petty spend one-step (PM),
        // larger spend two-step (PM → Finance). Without this, a custody-expense amount matched no band and
        // (pre-fix) crashed the router; now it always has an explicit path rather than only the manager fallback.
        if (!await db.ApprovalMatrixRules.AnyAsync(r => r.DocType == "CustodyExpense", ct))
        {
            var pmId = await db.Roles.Where(r => r.Name == "Project Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            var finId = await db.Roles.Where(r => r.Name == "Finance Manager").Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "CustodyExpense", MinAmount = 0, MaxAmount = 1000, RequiredSteps = 1, Step1RoleId = pmId, EscalationHours = 48, IsActive = true });
            db.ApprovalMatrixRules.Add(new ApprovalMatrixRule { DocType = "CustodyExpense", MinAmount = 1000, MaxAmount = 1_000_000_000m, RequiredSteps = 2, Step1RoleId = pmId, Step2RoleId = finId, EscalationHours = 48, IsActive = true });
            await db.SaveChangesAsync(ct);
        }

        // ── Super admin user ──
        if (!await db.Users.AnyAsync(u => u.UserName == adminUser, ct))
        {
            var admin = new User
            {
                EmployeeId = "EMP-0001",
                UserName = adminUser,
                Email = adminEmail,
                FullName = "System Administrator",
                PasswordHash = pw.Hash(adminPassword),
                Status = UserStatus.Active,
                IsSuperAdmin = true,
                // Security (M2): the seed password is a known committed placeholder. Force a change on first
                // login so a fresh/rebuilt DB can never leave a usable known-credential super-admin — the M1
                // password-change gate blocks all API access until it's rotated.
                MustChangePassword = true,
            };
            db.Users.Add(admin);
            await db.SaveChangesAsync(ct);
            db.UserRoles.Add(new UserRole { UserId = admin.Id, RoleId = superRole.Id });
            await db.SaveChangesAsync(ct);
        }

        // The seeded admin occupies EMP-0001, so the EMPLOYEE sequence must skip it
        // (otherwise the first generated employee number collides). Idempotent floor.
        var empSeq = await db.NumberSequences.FirstOrDefaultAsync(s => s.Key == "EMPLOYEE", ct);
        if (empSeq is not null && empSeq.NextValue < 2)
        {
            empSeq.NextValue = 2;
            await db.SaveChangesAsync(ct);
        }
    }
}
