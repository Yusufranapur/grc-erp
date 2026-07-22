// ═══════════════════════ CLIENT CRM — master record ═══════════════════════
// The customer master is the hub every inquiry/quote/project/invoice/payment hangs off (2026-07-13).
//  · G.openClientForm      — multi-section Add/Edit modal (Basic/Company/Contact/Address/Financial/
//                            Classification/Contacts) with live duplicate detection before saving.
//  · G.renderClientWorkspace — the 360° page ("#clients/{id}"): header + KPI cards + tabs
//                            (Overview / Contacts / Projects / Inquiries / Quotations / Invoices /
//                             Payments / Documents / Timeline). Dispatched from crud.js.
(function () {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const T = (s) => (G.t ? G.t(s) : s);
  const esc = (s) => G.esc(s == null ? "" : s);
  const num = (n) => G.fmtNum(n == null ? 0 : n);
  const dt = (s) => (s ? String(s).replace("T", " ").slice(0, 16) : "—");
  const day = (s) => (s ? String(s).slice(0, 10) : "—");

  // ── enum label maps (kept in sync with GRC.Domain.Common.Enums) ──
  const TYPES = { 1: "Individual", 2: "Company", 3: "Government", 4: "Semi-Government", 5: "Non-Profit" };
  const RELS = { 1: "Client", 2: "Consultant", 3: "Main Contractor", 4: "Subcontractor", 5: "Supplier", 6: "Developer" };
  const STATUSES = { 1: "Prospect", 2: "Active", 3: "Inactive", 4: "Blacklisted" };
  const SIZES = { 1: "Small", 2: "Medium", 3: "Large", 4: "Enterprise" };
  const STATUS_CLASS = { 1: "badge-info", 2: "badge-success", 3: "badge-light", 4: "badge-danger" };
  const DOC_STATUS = { 1: "Draft", 2: "Submitted", 3: "UnderReview", 4: "Approved", 5: "Rejected", 6: "Returned", 7: "Cancelled" };
  const PRJ_STATUS = { 1: "Planning", 2: "Approved", 3: "InProgress", 4: "OnHold", 5: "Completed", 6: "Closed", 7: "Cancelled" };
  const INQ_STATUS = { 1: "New", 2: "SiteVisitScheduled", 3: "BoqPreparation", 4: "QuotationPreparation", 5: "Submitted", 6: "Won", 7: "Lost" };
  G.CLIENT_ENUMS = { TYPES, RELS, STATUSES, SIZES };

  const opts = (map, sel) => Object.keys(map).map((k) =>
    `<option value="${k}"${String(sel) === String(k) ? " selected" : ""}>${esc(T(map[k]))}</option>`).join("");

  // ═══════════════════════════ Add / Edit form ═══════════════════════════

  G.openClientForm = async function (ctx, item, onSaved) {
    let c = {};
    if (item && item.id) {
      try { c = await ctx.api(`/clients/${item.id}`); }
      catch (e) { return G.toastMsg(e.message, true); }
    }
    const isNew = !(c && c.id);
    // Sensible defaults for a brand-new client so the sections pre-fill the common case.
    if (isNew) { c.type = 2; c.relationship = 1; c.status = 2; c.currency = "KWD"; c.creditLimit = 0; }
    const contacts = (c.contacts || []).slice();

    // one labelled input
    const inp = (key, label, o = {}) => {
      const v = c[key] == null ? (o.def != null ? o.def : "") : c[key];
      const attrs = `data-k="${key}" data-type="${o.type || "text"}"`;
      let ctrl;
      if (o.select) ctrl = `<select class="form-control" ${attrs}>${o.empty ? `<option value="">${esc(o.empty)}</option>` : ""}${opts(o.select, v)}</select>`;
      else if (o.type === "textarea") ctrl = `<textarea class="form-control" rows="2" ${attrs}>${esc(v)}</textarea>`;
      else ctrl = `<input class="form-control" ${attrs} type="${o.input || "text"}" value="${esc(v)}" ${o.ph ? `placeholder="${esc(o.ph)}"` : ""}>`;
      return `<div class="col-md-${o.col || 6} mb-2"><label class="form-label mb-1 fs-13">${esc(T(label))}${o.req ? ' <span class="text-danger">*</span>' : ""}</label>${ctrl}</div>`;
    };

    const contactRow = (k = {}) => `<tr data-crow>
      <td><input class="form-control form-control-sm" data-ck="name" value="${esc(k.name || "")}" placeholder="${esc(T("Full name"))}"></td>
      <td><input class="form-control form-control-sm" data-ck="designation" value="${esc(k.designation || "")}" placeholder="${esc(T("Designation"))}"></td>
      <td><input class="form-control form-control-sm" data-ck="mobile" value="${esc(k.mobile || "")}" placeholder="${esc(T("Mobile"))}"></td>
      <td><input class="form-control form-control-sm" data-ck="email" value="${esc(k.email || "")}" placeholder="${esc(T("Email"))}"></td>
      <td class="text-center align-middle"><input type="checkbox" data-ck="isPrimary" ${k.isPrimary ? "checked" : ""}></td>
      <td class="text-center align-middle"><button type="button" class="btn btn-sm btn-outline-danger py-0 px-1" data-crm><i class="fa fa-times"></i></button></td></tr>`;

    const tab = (id, label, active) => `<li class="nav-item"><a class="nav-link ${active ? "active" : ""}" data-ctab="${id}" href="javascript:void(0)">${esc(T(label))}</a></li>`;
    const pane = (id, active, html) => `<div data-cpane="${id}" style="display:${active ? "block" : "none"}"><div class="row">${html}</div></div>`;

    const body = `
      <ul class="nav nav-pills mb-3 flex-wrap" style="gap:4px;">
        ${tab("basic", "Basic", true)}${tab("company", "Company")}${tab("contact", "Contact")}
        ${tab("address", "Address")}${tab("financial", "Financial")}${tab("class", "Classification")}
        ${tab("contacts", "Contacts")}
      </ul>
      <div id="cf-panes">
        ${pane("basic", true,
          inp("name", "Client name", { req: true, col: 8 }) +
          inp("shortName", "Short name", { col: 4 }) +
          inp("type", "Client type", { select: TYPES, col: 4 }) +
          inp("relationship", "Relationship", { select: RELS, col: 4 }) +
          inp("status", "Status", { select: STATUSES, col: 4 }))}
        ${pane("company", false,
          inp("companyName", "Company name", { col: 6 }) +
          inp("commercialReg", "CR / License no.", { col: 6 }) +
          inp("taxNumber", "VAT / Tax no.", { col: 6 }) +
          inp("industry", "Industry", { col: 6 }) +
          inp("size", "Company size", { select: SIZES, empty: T("—"), col: 6 }) +
          inp("website", "Website", { col: 6, ph: "https://" }))}
        ${pane("contact", false,
          inp("contactPerson", "Contact person", { col: 6 }) +
          inp("designation", "Designation", { col: 6 }) +
          inp("mobile", "Mobile", { col: 4 }) +
          inp("email", "Email", { col: 4 }) +
          inp("officePhone", "Office phone", { col: 4 }))}
        ${pane("address", false,
          inp("country", "Country", { col: 4 }) +
          inp("city", "City", { col: 4 }) +
          inp("area", "Area", { col: 4 }) +
          inp("address", "Address line 1", { col: 6 }) +
          inp("addressLine2", "Address line 2", { col: 6 }) +
          inp("mapLat", "Map latitude", { col: 6, type: "number", input: "number" }) +
          inp("mapLng", "Map longitude", { col: 6, type: "number", input: "number" }))}
        ${pane("financial", false,
          inp("creditLimit", "Credit limit", { col: 6, type: "number", input: "number", def: 0 }) +
          inp("currency", "Currency", { col: 6, def: "KWD" }) +
          inp("paymentTerms", "Payment terms", { col: 6, ph: "Net 30" }) +
          inp("paymentMethod", "Payment method", { col: 6, ph: "Bank Transfer" }))}
        ${pane("class", false,
          inp("category", "Category", { col: 4, ph: "VIP / Retail…" }) +
          inp("segment", "Segment", { col: 4, ph: "Residential…" }) +
          inp("leadSource", "Lead source", { col: 4, ph: "Referral / Website…" }))}
        <div data-cpane="contacts" style="display:none">
          <p class="text-muted fs-13 mb-2">${esc(T("Additional people at this client (CEO, Finance, Site contact…). The primary contact above is on the main record."))}</p>
          <div class="table-responsive"><table class="table table-sm align-middle mb-2">
            <thead><tr><th>${esc(T("Name"))}</th><th>${esc(T("Designation"))}</th><th>${esc(T("Mobile"))}</th><th>${esc(T("Email"))}</th><th class="text-center">${esc(T("Primary"))}</th><th></th></tr></thead>
            <tbody id="cf-contacts">${contacts.map(contactRow).join("")}</tbody>
          </table></div>
          <button type="button" class="btn btn-sm btn-outline-primary" id="cf-addcontact"><i class="fa fa-plus me-1"></i>${esc(T("Add contact"))}</button>
        </div>
      </div>
      <div id="cf-dup" class="mt-2"></div>`;

    const m = G.modal((isNew ? T("New client") : T("Edit client") + " · " + esc(c.clientCode || "")), body, "modal-lg", { static: true });
    const save = m.find("#crud-save");
    let dupConfirmed = false;

    // tab switching
    m.el.querySelectorAll("[data-ctab]").forEach((a) => a.onclick = () => {
      m.el.querySelectorAll("[data-ctab]").forEach((x) => x.classList.remove("active"));
      a.classList.add("active");
      m.el.querySelectorAll("[data-cpane]").forEach((p) => p.style.display = p.getAttribute("data-cpane") === a.dataset.ctab ? "block" : "none");
    });
    // contacts add/remove
    m.find("#cf-addcontact").onclick = () => { const t = document.createElement("template"); t.innerHTML = contactRow().trim(); m.find("#cf-contacts").appendChild(t.content.firstChild); wireContactRemove(); };
    function wireContactRemove() { m.el.querySelectorAll("[data-crm]").forEach((b) => b.onclick = () => b.closest("tr").remove()); }
    wireContactRemove();

    const val = (k) => { const el = m.el.querySelector(`[data-k="${k}"]`); if (!el) return null; const t = el.getAttribute("data-type"); const v = el.value; if (v === "" || v == null) return t === "number" ? null : null; return t === "number" ? Number(v) : v; };
    const gather = () => {
      const payload = {
        name: val("name"), shortName: val("shortName"),
        type: Number(val("type") || 2), relationship: Number(val("relationship") || 1), status: Number(val("status") || 2), isActive: true,
        companyName: val("companyName"), commercialReg: val("commercialReg"), taxNumber: val("taxNumber"),
        industry: val("industry"), size: val("size") != null ? Number(val("size")) : null, website: val("website"),
        contactPerson: val("contactPerson"), designation: val("designation"), mobile: val("mobile"), email: val("email"), officePhone: val("officePhone"),
        country: val("country"), city: val("city"), area: val("area"), address: val("address"), addressLine2: val("addressLine2"),
        mapLat: val("mapLat"), mapLng: val("mapLng"),
        creditLimit: Number(val("creditLimit") || 0), paymentTerms: val("paymentTerms"), currency: val("currency") || "KWD", paymentMethod: val("paymentMethod"),
        category: val("category"), segment: val("segment"), leadSource: val("leadSource"),
        contacts: [], rowVersion: c.rowVersion || null,
      };
      let order = 0;
      m.el.querySelectorAll("[data-crow]").forEach((r) => {
        const g = (ck) => { const e = r.querySelector(`[data-ck="${ck}"]`); return e ? (e.type === "checkbox" ? e.checked : (e.value || null)) : null; };
        const name = g("name"); if (!name) return;
        payload.contacts.push({ name, designation: g("designation"), mobile: g("mobile"), email: g("email"), officePhone: null, role: null, isPrimary: !!g("isPrimary"), sortOrder: order++ });
      });
      return payload;
    };

    save.onclick = async () => {
      const p = gather();
      if (!p.name) { m.error(T("Client name is required.")); m.el.querySelector('[data-ctab="basic"]').click(); return; }
      save.disabled = true;
      try {
        // Duplicate detection — only on NEW clients, and only until the user confirms once.
        if (isNew && !dupConfirmed) {
          const qs = new URLSearchParams();
          if (p.name) qs.set("name", p.name);
          if (p.mobile) qs.set("mobile", p.mobile);
          if (p.email) qs.set("email", p.email);
          if (p.commercialReg) qs.set("cr", p.commercialReg);
          const dup = await ctx.api(`/clients/check-duplicate?${qs.toString()}`);
          const matches = (dup && dup.matches) || [];
          if (matches.length) {
            m.find("#cf-dup").innerHTML = `<div class="alert alert-warning mb-0">
              <b><i class="fa fa-triangle-exclamation me-1"></i>${esc(T("Possible duplicate"))}</b>
              <div class="fs-13 mt-1">${esc(T("A client matching this record already exists:"))}</div>
              <ul class="mb-2 mt-1 fs-13">${matches.map((x) => `<li>${esc(x.clientCode)} · <b>${esc(x.name)}</b>${x.companyName ? " (" + esc(x.companyName) + ")" : ""}${x.mobile ? " · " + esc(x.mobile) : ""} <span class="text-muted">— ${esc(T("matched on"))} ${esc(x.on)}</span></li>`).join("")}</ul>
              <button type="button" class="btn btn-sm btn-warning" id="cf-saveanyway">${esc(T("Save anyway"))}</button></div>`;
            save.disabled = false;
            m.find("#cf-saveanyway").onclick = () => { dupConfirmed = true; save.click(); };
            return;
          }
        }
        const out = isNew
          ? await ctx.api("/clients", { method: "POST", body: p })
          : await ctx.api(`/clients/${c.id}`, { method: "PUT", body: p });
        G.toastMsg(isNew ? T("Client created.") : T("Client saved."));
        m.close();
        if (onSaved) onSaved(out);
      } catch (e) { m.error(e.message); save.disabled = false; }
    };
  };

  // ═══════════════════════════ 360° workspace ═══════════════════════════

  G.renderClientWorkspace = async function (cfg, container, ctx) {
    const id = ctx.deepId;
    container.innerHTML = `<div class="text-center py-5 text-muted">${T("Loading…")}</div>`;
    let ov;
    try { ov = await ctx.api(`/clients/${id}/overview`); }
    catch (e) { container.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return true; }
    const c = ov.client, s = ov.stats;
    const reloadPage = () => G.renderClientWorkspace(cfg, container, ctx);
    const canEdit = !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes("Clients.Edit") || (ctx.user.permissions || []).includes("Clients.FullControl");

    const chip = (icon, label) => label ? `<span class="badge badge-light border me-1" style="font-size:12px;"><i class="fa ${icon} me-1"></i>${esc(label)}</span>` : "";
    const statusBadge = `<span class="badge ${STATUS_CLASS[c.status] || "badge-primary"}">${esc(T(STATUSES[c.status] || "—"))}</span>`;
    const kpi = (label, value, sub) => `<div class="col-6 col-md-3 mb-3"><div class="card h-100"><div class="card-body py-3">
      <div class="text-muted fs-12 text-uppercase" style="letter-spacing:.4px;">${esc(T(label))}</div>
      <div class="fs-18 font-w600 text-black">${value}</div>${sub ? `<div class="fs-12 text-muted">${sub}</div>` : ""}</div></div></div>`;

    const tabs = [["overview", "Overview"], ["contacts", `${T("Contacts")} (${(c.contacts || []).length})`],
      ["projects", `${T("Projects")} (${(ov.projects || []).length})`], ["inquiries", `${T("Inquiries")} (${(ov.inquiries || []).length})`],
      ["quotations", `${T("Quotations")} (${(ov.quotations || []).length})`], ["invoices", `${T("Invoices")} (${(ov.invoices || []).length})`],
      ["payments", `${T("Payments")} (${(ov.payments || []).length})`], ["documents", `${T("Documents")} (${s.documentCount})`],
      ["timeline", "Timeline"]];

    container.innerHTML = `
      <div class="form-head mb-3 d-flex justify-content-between align-items-start flex-wrap" style="gap:10px;">
        <div>
          <h2 class="text-black font-w600 mb-1">${esc(c.name)} <span class="fs-14 text-muted">· ${esc(c.clientCode)}</span></h2>
          <div class="mb-1">${statusBadge}
            <span class="badge badge-primary light ms-1">${esc(T(TYPES[c.type] || ""))}</span>
            <span class="badge badge-secondary light ms-1">${esc(T(RELS[c.relationship] || ""))}</span>
            ${chip("fa-industry", c.industry)} ${chip("fa-location-dot", [c.city, c.country].filter(Boolean).join(", "))}
          </div>
          <div class="text-muted fs-12">
            ${c.contactPerson ? `<i class="fa fa-user me-1"></i>${esc(c.contactPerson)}${c.designation ? " · " + esc(c.designation) : ""}` : ""}
            ${c.mobile ? ` &nbsp;<i class="fa fa-phone me-1"></i>${esc(c.mobile)}` : ""}
            ${c.email ? ` &nbsp;<i class="fa fa-envelope me-1"></i>${esc(c.email)}` : ""}
            ${s.lastActivity ? ` &nbsp;·&nbsp; ${esc(T("Last activity"))}: ${dt(s.lastActivity)}` : ""}</div>
        </div>
        <div class="text-end">
          <a href="#clients" class="btn btn-sm btn-outline-secondary me-1"><i class="fa fa-arrow-left me-1"></i>${T("All clients")}</a>
          ${canEdit ? `<button id="cw-edit" class="btn btn-sm btn-outline-primary me-1"><i class="fa fa-pen me-1"></i>${T("Edit")}</button>` : ""}
          <button id="cw-copy" class="btn btn-sm btn-outline-secondary"><i class="fa fa-link me-1"></i>${T("Copy link")}</button>
        </div>
      </div>
      <div class="row">
        ${kpi("Projects", s.totalProjects, `${s.activeProjects} ${T("active")} · ${s.completedProjects} ${T("done")}`)}
        ${kpi("Contract value", num(s.totalContractValue) + " <span class='fs-12'>KWD</span>", "")}
        ${kpi("Invoiced", num(s.totalInvoiced) + " <span class='fs-12'>KWD</span>", `${T("Collected")}: ${num(s.totalCollected)}`)}
        ${kpi("Outstanding", `<span class="${s.outstanding > 0 ? "text-danger" : "text-success"}">${num(s.outstanding)} <span class='fs-12'>KWD</span></span>`, `${s.totalQuotations} ${T("quotations")}`)}
      </div>
      <ul class="nav nav-tabs mb-3" id="cw-tabs" style="flex-wrap:wrap;">
        ${tabs.map(([k, l], i) => `<li class="nav-item"><a class="nav-link ${i === 0 ? "active" : ""}" data-tab="${k}" href="javascript:void(0)">${esc(l)}</a></li>`).join("")}
      </ul>
      <div id="cw-body"></div>`;

    const body = container.querySelector("#cw-body");
    if (canEdit) container.querySelector("#cw-edit").onclick = () => G.openClientForm(ctx, { id: c.id }, reloadPage);
    container.querySelector("#cw-copy").onclick = () => G.copyLink("clients", c.id);
    container.querySelectorAll("#cw-tabs [data-tab]").forEach((a) => a.onclick = () => {
      container.querySelectorAll("#cw-tabs .nav-link").forEach((x) => x.classList.remove("active"));
      a.classList.add("active"); renderTab(a.dataset.tab);
    });

    const linkTable = (rows, cols) => rows.length
      ? `<div class="table-responsive"><table class="table table-hover align-middle mb-0"><thead><tr>${cols.map((c2) => `<th class="${c2.end ? "text-end" : ""}">${esc(T(c2.h))}</th>`).join("")}</tr></thead>
         <tbody>${rows.map((r) => `<tr>${cols.map((c2) => `<td class="${c2.end ? "text-end" : ""}">${c2.cell(r)}</td>`).join("")}</tr>`).join("")}</tbody></table></div>`
      : `<div class="text-muted py-4 text-center">${T("Nothing yet.")}</div>`;
    const dlink = (slug, idv, label) => `<a href="#${slug}/${idv}" class="text-primary fw-500">${esc(label)}</a>`;
    const sbadge = (map, cls, v) => `<span class="badge ${cls || "badge-light"}">${esc(map[v] || v)}</span>`;

    function renderTab(tab) {
      if (tab === "overview") return renderOverview();
      if (tab === "contacts") return renderContacts();
      if (tab === "projects") return body.innerHTML = linkTable(ov.projects || [], [
        { h: "No.", cell: (r) => dlink("projects", r.id, r.projectNo) },
        { h: "Name", cell: (r) => esc(r.name) },
        { h: "Status", cell: (r) => sbadge(PRJ_STATUS, "badge-info", r.status) },
        { h: "Contract", end: true, cell: (r) => num(r.revisedContractValue || r.contractValue) },
      ]);
      if (tab === "inquiries") return body.innerHTML = linkTable(ov.inquiries || [], [
        { h: "No.", cell: (r) => dlink("inquiries", r.id, r.inquiryNo) },
        { h: "Project", cell: (r) => esc(r.projectName) },
        { h: "Location", cell: (r) => esc(r.location || "—") },
        { h: "Status", cell: (r) => sbadge(INQ_STATUS, "badge-info", r.status) },
        { h: "Date", cell: (r) => day(r.inquiryDate) },
      ]);
      if (tab === "quotations") return body.innerHTML = linkTable(ov.quotations || [], [
        { h: "No.", cell: (r) => dlink("quotations", r.id, r.quotationNo) },
        { h: "Rev", cell: (r) => "v" + r.revision },
        { h: "Status", cell: (r) => sbadge(DOC_STATUS, "badge-info", r.status) },
        { h: "Grand total", end: true, cell: (r) => num(r.grandTotal) },
      ]);
      if (tab === "invoices") return body.innerHTML = linkTable(ov.invoices || [], [
        { h: "No.", cell: (r) => dlink("invoices", r.id, r.invoiceNo) },
        { h: "Date", cell: (r) => day(r.invoiceDate) },
        { h: "Status", cell: (r) => sbadge(DOC_STATUS, "badge-info", r.status) },
        { h: "Grand total", end: true, cell: (r) => num(r.grandTotal) },
      ]);
      if (tab === "payments") return body.innerHTML = linkTable(ov.payments || [], [
        { h: "No.", cell: (r) => dlink("payments", r.id, r.paymentNo) },
        { h: "Received", cell: (r) => day(r.receivedDate) },
        { h: "Method", cell: (r) => esc(r.method || "—") },
        { h: "Amount", end: true, cell: (r) => num(r.amount) },
      ]);
      if (tab === "documents") return renderDocuments();
      if (tab === "timeline") return renderTimeline();
    }

    function row(label, value) { return value ? `<div class="col-md-6 mb-2"><div class="text-muted fs-12 text-uppercase" style="letter-spacing:.3px;">${esc(T(label))}</div><div class="text-black">${value}</div></div>` : ""; }
    function renderOverview() {
      const mapLink = (c.mapLat != null && c.mapLng != null)
        ? `<a href="https://www.google.com/maps?q=${c.mapLat},${c.mapLng}" target="_blank" rel="noopener">${c.mapLat.toFixed(5)}, ${c.mapLng.toFixed(5)} <i class="fa fa-external-link-alt fs-11"></i></a>` : null;
      body.innerHTML = `<div class="card"><div class="card-body"><div class="row">
        ${row("Short name", esc(c.shortName))}
        ${row("Company", esc(c.companyName))}
        ${row("CR / License", esc(c.commercialReg))}
        ${row("VAT / Tax no.", esc(c.taxNumber))}
        ${row("Industry", esc(c.industry))}
        ${row("Company size", c.size ? esc(T(SIZES[c.size])) : null)}
        ${row("Website", c.website ? `<a href="${esc(c.website)}" target="_blank" rel="noopener">${esc(c.website)} <i class="fa fa-external-link-alt fs-11"></i></a>` : null)}
        ${row("Lead source", esc(c.leadSource))}
        ${row("Category", esc(c.category))}
        ${row("Segment", esc(c.segment))}
      </div><hr>
      <div class="row">
        ${row("Primary contact", c.contactPerson ? esc(c.contactPerson) + (c.designation ? ` <span class="text-muted">· ${esc(c.designation)}</span>` : "") : null)}
        ${row("Mobile", esc(c.mobile))}
        ${row("Email", esc(c.email))}
        ${row("Office phone", esc(c.officePhone))}
        ${row("Address", [c.address, c.addressLine2, c.area, c.city, c.country].filter(Boolean).map(esc).join(", ") || null)}
        ${row("Map", mapLink)}
      </div><hr>
      <div class="row">
        ${row("Credit limit", num(c.creditLimit) + " " + esc(c.currency || "KWD"))}
        ${row("Payment terms", esc(c.paymentTerms))}
        ${row("Payment method", esc(c.paymentMethod))}
        ${row("Currency", esc(c.currency))}
      </div></div></div>`;
    }

    function renderContacts() {
      const list = c.contacts || [];
      body.innerHTML = list.length ? linkTable(list, [
        { h: "Name", cell: (r) => `${esc(r.name)}${r.isPrimary ? ' <span class="badge badge-success ms-1">' + T("Primary") + "</span>" : ""}` },
        { h: "Designation", cell: (r) => esc(r.designation || r.role || "—") },
        { h: "Mobile", cell: (r) => r.mobile ? `<a href="tel:${esc(r.mobile)}">${esc(r.mobile)}</a>` : "—" },
        { h: "Email", cell: (r) => r.email ? `<a href="mailto:${esc(r.email)}">${esc(r.email)}</a>` : "—" },
        { h: "Office", cell: (r) => esc(r.officePhone || "—") },
      ]) : `<div class="text-muted py-4 text-center">${T("No additional contacts. Add them via Edit → Contacts.")}</div>`;
    }

    async function renderDocuments() {
      body.innerHTML = `<div class="text-center py-4 text-muted">${T("Loading…")}</div>`;
      let docs = [];
      try { const r = await ctx.api(`/documents?entityType=Client&entityId=${c.id}&pageSize=100`); docs = r.data || []; } catch (e) {}
      const canDoc = !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes("Documents.Create") || (ctx.user.permissions || []).includes("Documents.FullControl");
      body.innerHTML = `<div class="d-flex justify-content-between align-items-center mb-2">
          <span class="text-muted fs-13">${docs.length} ${T("file(s)")} — ${T("licenses, contracts, VAT certificates, profiles…")}</span>
          ${canDoc ? `<button class="btn btn-sm btn-outline-primary" id="cw-adddoc"><i class="fa fa-paperclip me-1"></i>${T("Manage documents")}</button>` : ""}</div>` +
        (docs.length ? linkTable(docs, [
          { h: "File", cell: (r) => esc(r.fileName) },
          { h: "Category", cell: (r) => esc(r.category || "—") },
          { h: "Uploaded by", cell: (r) => esc(r.uploadedByName || "—") },
          { h: "When", cell: (r) => dt(r.createdAtUtc) },
        ]) : `<div class="text-muted py-4 text-center">${T("No documents attached yet.")}</div>`);
      const b = container.querySelector("#cw-adddoc");
      if (b) b.onclick = () => G.attachments({ id: c.id }, ctx, "Client");
    }

    async function renderTimeline() {
      body.innerHTML = `<div class="text-center py-4 text-muted">${T("Loading…")}</div>`;
      let items = [];
      try { const r = await ctx.api(`/clients/${c.id}/timeline`); items = r.data || []; } catch (e) {}
      const canNote = !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes("Clients.Edit") || (ctx.user.permissions || []).includes("Clients.FullControl");
      const ICON = { Note: "fa-note-sticky", Call: "fa-phone", Meeting: "fa-handshake", Email: "fa-envelope", Inquiry: "fa-magnifying-glass", Quotation: "fa-file-invoice", Project: "fa-folder-open", Invoice: "fa-file-invoice-dollar", Payment: "fa-hand-holding-dollar", Record: "fa-pen" };
      const composer = canNote ? `<div class="card mb-3"><div class="card-body py-2">
          <div class="d-flex" style="gap:8px;">
            <select id="cw-notekind" class="form-control" style="max-width:130px;"><option>Note</option><option>Call</option><option>Meeting</option><option>Email</option></select>
            <input id="cw-notebody" class="form-control" placeholder="${esc(T("Log a note, call or meeting…"))}">
            <button id="cw-noteadd" class="btn btn-primary"><i class="fa fa-plus"></i></button>
          </div></div></div>` : "";
      body.innerHTML = composer + (items.length ? `<div class="timeline-wrap">${items.map((it) => `
        <div class="d-flex mb-3" style="gap:12px;">
          <div class="text-center" style="width:34px;flex:0 0 34px;"><span class="badge badge-primary light rounded-circle" style="width:32px;height:32px;line-height:26px;display:inline-block;"><i class="fa ${ICON[it.kind] || "fa-circle"}"></i></span></div>
          <div class="flex-grow-1 border-bottom pb-2">
            <div class="d-flex justify-content-between"><b class="text-black">${it.link ? `<a href="${it.link}" class="text-primary">${esc(it.title)}</a>` : esc(it.title)}</b><span class="text-muted fs-12">${dt(it.whenUtc)}</span></div>
            ${it.detail ? `<div class="fs-13">${esc(it.detail)}</div>` : ""}
            ${it.who ? `<div class="text-muted fs-12"><i class="fa fa-user me-1"></i>${esc(it.who)}</div>` : ""}
          </div></div>`).join("")}</div>` : `<div class="text-muted py-4 text-center">${T("No activity yet.")}</div>`);
      const add = container.querySelector("#cw-noteadd");
      if (add) add.onclick = async () => {
        const bodyText = (container.querySelector("#cw-notebody").value || "").trim();
        const kind = container.querySelector("#cw-notekind").value;
        if (!bodyText) return;
        add.disabled = true;
        try { await ctx.api(`/clients/${c.id}/notes`, { method: "POST", body: { body: bodyText, kind } }); G.toastMsg(T("Note added.")); renderTimeline(); }
        catch (e) { G.toastMsg(e.message, true); add.disabled = false; }
      };
    }

    renderTab("overview");
    return true;
  };
})();
