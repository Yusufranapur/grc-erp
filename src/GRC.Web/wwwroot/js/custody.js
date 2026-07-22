// Custody Workspace (custody-transparency enhancement): the complete money story of ONE custody —
// bank-statement with running balance, every expense drillable to lines / approvals / documents,
// and spend breakdowns by cost center, project, category and BOQ item. Reached via #custody/{id}.
(function () {
  const G = (window.GRC = window.GRC || {});
  const money = (n) => (G.fmtNum ? G.fmtNum(n) : n) + " KD";
  const esc = (s) => (G.esc ? G.esc(s) : s);
  const d10 = (s) => (s ? String(s).slice(0, 10) : "—");

  G.renderCustodyBreakdown = async function (cfg, container, ctx) {
    const id = ctx.deepId;
    container.innerHTML = `<div class="text-center py-5 text-muted">Loading…</div>`;
    let b;
    try { b = await ctx.api(`/custody-assignments/${id}/breakdown`); }
    catch (e) { container.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return true; }
    const h = b.header;
    const scope = h.projectNo ? `<a href="#projects/${h.projectId}">${esc(h.projectNo)} · ${esc(h.projectName || "")}</a>`
      : (h.scopeProjects && h.scopeProjects.length ? h.scopeProjects.map((p) => `<a href="#projects/${p.projectId}">${esc(p.projectNo || "")}</a>`).join(", ") : "General (any project)");

    const stat = (label, val, cls) => `<div class="col-6 col-md-4 col-xl-2 mb-2"><div class="card mb-0 h-100"><div class="card-body py-2 px-3">
      <small class="text-muted d-block">${label}</small><span class="fw-bold ${cls || "text-black"}" style="font-size:1.05rem">${val}</span></div></div></div>`;

    container.innerHTML = `
      <div class="mb-2"><a href="#custody"><i class="fa fa-arrow-left me-1"></i>Custody</a>
        <i class="fa fa-angle-right mx-1 text-muted"></i><span class="text-muted">${esc(h.assignmentNo)}</span></div>
      <div class="form-head d-md-flex mb-3 align-items-start">
        <div class="me-auto">
          <h2 class="text-black font-w600 mb-1">${esc(h.assignmentNo)} <span class="badge ${h.status === "Active" ? "badge-success" : "badge-secondary"} light ms-1">${esc(h.status)}</span></h2>
          <p class="mb-0 text-muted">Holder: <b>${esc(h.holder || "—")}</b> · Funded by: ${esc(h.assigner || "—")} · Scope: ${scope}${h.purpose ? " · " + esc(h.purpose) : ""}</p>
        </div>
      </div>
      <div class="row">
        ${stat("Initial amount", money(h.initialAmount))}
        ${stat("Top-ups", money(h.topUps))}
        ${stat("Total available", money(h.totalAvailable))}
        ${stat("Total spent", money(h.spent), "text-danger")}
        ${stat("Returned", money(h.returned))}
        ${stat("Remaining balance", money(h.remaining), h.remaining > 0 ? "text-success" : "text-muted")}
      </div>
      <ul class="nav nav-pills my-3">
        <li class="nav-item"><a class="nav-link active" data-cbtab="spend" href="javascript:void(0);">Spending Breakdown</a></li>
        <li class="nav-item"><a class="nav-link" data-cbtab="stmt" href="javascript:void(0);">Statement (running balance)</a></li>
        <li class="nav-item"><a class="nav-link" data-cbtab="groups" href="javascript:void(0);">By Cost Center / Project / Category / BOQ</a></li>
      </ul>
      <div id="cb-body"></div>`;

    const body = container.querySelector("#cb-body");
    const tabs = container.querySelectorAll("[data-cbtab]");

    function spendTab() {
      if (!b.expenses.length) { body.innerHTML = `<div class="card"><div class="card-body text-muted">No expenses recorded on this custody yet.</div></div>`; return; }
      const rows = b.expenses.map((e) => {
        const lines = e.lines.map((l) => `<tr class="small">
            <td></td><td class="text-muted">↳ ${esc(l.description || l.costType)}</td>
            <td>${l.projectId ? `<a href="#projects/${l.projectId}">${esc(l.projectNo || "")}</a>` : "—"}</td>
            <td>${esc(l.costCenter || "—")}</td><td>${esc(l.costCode || "—")}</td>
            <td>${l.boqId ? `<a href="#boq/${l.boqId}">${esc(l.boqItem || "BOQ")}</a>` : "—"}</td>
            <td></td><td class="text-end">${money(l.amount)}</td><td></td><td colspan="3"></td></tr>`).join("");
        const hist = e.history.map((x) => `<div class="small">• <b>${esc(x.action)}</b> — ${esc(x.by)} · ${d10(x.atUtc)}${x.comments ? " · “" + esc(x.comments) + "”" : ""}</div>`).join("") || '<div class="small text-muted">No approval events yet.</div>';
        const docsH = (e.documents && e.documents.length)
          ? e.documents.map((d) => `<a class="badge bg-light text-dark border me-1" href="/api/v1/documents/${d.id}/download" target="_blank"><i class="fa fa-paperclip me-1"></i>${esc(d.fileName)}</a>`).join("")
          : '<span class="small text-muted">No attached receipts — attach via Documents.</span>';
        const detail = `<tr class="d-none" data-det="${e.id}"><td colspan="12" style="background:rgba(46,123,246,.04)">
            <div class="p-2"><b>Approval history</b>${hist}<div class="mt-2"><b>Documents</b><div>${docsH}</div></div></div></td></tr>`;
        const first = e.lines[0] || {};
        return `<tr>
          <td>${d10(e.date)}</td>
          <td><a href="javascript:void(0)" data-open="${e.id}" class="fw-bold">${esc(e.expenseNo)}</a></td>
          <td>${esc(e.description || "—")}</td>
          <td>${esc(e.category || "—")}</td>
          <td>${first.projectId ? `<a href="#projects/${first.projectId}">${esc(first.projectNo || "")}</a>` : "—"}${e.lines.length > 1 ? ` <span class="badge badge-light">+${e.lines.length - 1}</span>` : ""}</td>
          <td>${esc(first.costCenter || "—")}</td>
          <td>${e.vendorId ? `<a href="#vendors/${e.vendorId}">${esc(e.vendor)}</a>` : "—"}</td>
          <td class="text-end fw-bold">${money(e.amount)}</td>
          <td>${G.cell ? G.cell(e.status, "status") : esc(e.status)}</td>
          <td class="small">${esc(e.createdBy)}</td>
          <td class="small">${esc(e.approvedBy || "—")}</td>
          <td><button class="btn btn-xs btn-outline-secondary" data-open="${e.id}" title="Approval history & documents"><i class="fa fa-angle-down"></i></button></td>
        </tr>${e.lines.length > 1 ? lines : ""}${detail}`;
      }).join("");
      body.innerHTML = `<div class="card"><div class="card-body"><div class="table-responsive">
        <table class="table table-hover table-sm verticle-middle"><thead><tr>
          <th>Date</th><th>Transaction</th><th>Description</th><th>Category</th><th>Project</th><th>Cost Center</th><th>Vendor</th>
          <th class="text-end">Amount</th><th>Status</th><th>Created By</th><th>Approved By</th><th></th></tr></thead>
        <tbody>${rows}</tbody></table></div></div></div>`;
      body.querySelectorAll("[data-open]").forEach((el) => (el.onclick = () => {
        const det = body.querySelector(`[data-det="${el.dataset.open}"]`);
        if (det) det.classList.toggle("d-none");
      }));
    }

    function stmtTab() {
      const rows = b.statement.map((s) => `<tr>
        <td>${d10(s.dateUtc)}</td>
        <td>${s.expenseId ? `<a href="javascript:void(0)" data-goexp="${s.expenseId}">${esc(s.refNo)}</a>` : esc(s.type)}</td>
        <td>${esc(s.description || "—")}</td><td>${esc(s.category || "—")}</td><td>${esc(s.vendor || "—")}</td>
        <td class="text-end text-success">${s.moneyIn != null ? money(s.moneyIn) : ""}</td>
        <td class="text-end text-danger">${s.moneyOut != null ? money(s.moneyOut) : ""}</td>
        <td class="text-end fw-bold">${money(s.balance)}</td></tr>`).join("");
      body.innerHTML = `<div class="card"><div class="card-body">
        <p class="text-muted small mb-2">Every movement on this custody, oldest first — like a bank statement. The balance after each row is shown on the right.</p>
        <div class="table-responsive"><table class="table table-sm table-hover verticle-middle"><thead><tr>
          <th>Date</th><th>Movement</th><th>Description</th><th>Category</th><th>Vendor</th>
          <th class="text-end">In (+)</th><th class="text-end">Out (−)</th><th class="text-end">Balance</th></tr></thead>
        <tbody>${rows || '<tr><td colspan="8" class="text-muted text-center py-3">No movements yet.</td></tr>'}</tbody></table></div></div></div>`;
      body.querySelectorAll("[data-goexp]").forEach((el) => (el.onclick = () => { tabs[0].click(); setTimeout(() => { const btn = body.querySelector(`[data-open="${el.dataset.goexp}"]`); if (btn) btn.click(); }, 50); }));
    }

    function groupsTab() {
      const block = (title, items, render) => `<div class="col-md-6 col-xl-3"><div class="card"><div class="card-body">
        <h5 class="card-title">${title}</h5>
        ${items && items.length ? `<table class="table table-sm mb-0"><tbody>${items.map(render).join("")}
          <tr class="fw-bold"><td>Total</td><td class="text-end">${money(items.reduce((s, x) => s + x.amount, 0))}</td></tr></tbody></table>`
          : '<p class="text-muted small mb-0">Nothing approved yet.</p>'}</div></div></div>`;
      body.innerHTML = `<p class="text-muted small">Approved spend only — pending expenses are not counted until approved.</p><div class="row">
        ${block("By Cost Center", b.byCostCenter, (x) => `<tr><td>${esc(x.costCenter)}</td><td class="text-end">${money(x.amount)}</td></tr>`)}
        ${block("By Project", b.byProject, (x) => `<tr><td>${x.projectId ? `<a href="#projects/${x.projectId}">${esc(x.projectNo || "")}</a> ${esc(x.name || "")}` : "—"}</td><td class="text-end">${money(x.amount)}</td></tr>`)}
        ${block("By Category", b.byCategory, (x) => `<tr><td>${esc(x.category)}</td><td class="text-end">${money(x.amount)}</td></tr>`)}
        ${block("By BOQ Item", b.byBoqItem, (x) => `<tr><td>${x.boqId ? `<a href="#boq/${x.boqId}">${esc(x.boqItem || "BOQ")}</a>` : esc(x.boqItem || "—")}</td><td class="text-end">${money(x.amount)}</td></tr>`)}
      </div>`;
    }

    const render = { spend: spendTab, stmt: stmtTab, groups: groupsTab };
    tabs.forEach((t) => (t.onclick = () => { tabs.forEach((x) => x.classList.remove("active")); t.classList.add("active"); render[t.dataset.cbtab](); }));
    spendTab();
    return true;
  };
})();
