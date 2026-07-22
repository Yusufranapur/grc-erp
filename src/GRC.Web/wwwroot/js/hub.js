// G&R Construction ERP — Project Hub (financial spine view).
// Uses helpers exposed by crud.js on window.GRC.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const can = (ctx, code) => !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes(code) || (ctx.user.permissions || []).includes(code.split(".")[0] + ".FullControl");
  let hubCharts = [];                                  // track Chart.js instances so they're destroyed on re-render (no leak)
  const cpiCls = (v) => v == null ? "badge-light" : (v >= 1 ? "badge-success" : "badge-danger");

  const PROJECT_STATUS = ["Planning", "Approved", "InProgress", "OnHold", "Completed", "Closed", "Cancelled"].map((x) => ({ value: x, text: x }));
  const PROJECT_ROLE = ["ProjectManager", "SiteEngineer", "QsEngineer", "ProcurementOfficer", "Accountant", "FinanceController", "Viewer"].map((x) => ({ value: x, text: x }));

  // ── Projects list (Open → hub) ──
  G.renderProjects = function (cfg, container, ctx) {
    if (ctx && ctx.deepId) { const id = Number(ctx.deepId); ctx.deepId = null; if (id > 0) return G.renderProjectHub(id, container, ctx); }
    const listCfg = {
      title: cfg.title || "Projects", endpoint: "/projects", perm: "Projects", readOnly: true,
      columns: [
        { key: "projectNo", label: "No." }, { key: "name", label: "Project" }, { key: "clientName", label: "Client", link: (r) => r.clientId ? "#clients/" + r.clientId : null, linkPerm: "Clients.Read" },
        { key: "contractValue", label: "Contract", type: "money" }, { key: "revisedContractValue", label: "Revised", type: "money" },
        { key: "status", label: "Status", type: "status" }, { key: "physicalProgressPct", label: "Progress %" },
      ],
      rowActions: [{ icon: "fa-folder-open", title: "Open", handler: (row) => G.renderProjectHub(row.id, container, ctx) }],
    };
    return G.renderList(listCfg, container, ctx);
  };

  // ── Project Hub ──
  G.renderProjectHub = async function (projectId, container, ctx) {
    // Deep-linkable URL: refresh/copy of the address bar returns to THIS hub (silent — no re-route).
    try { history.replaceState(null, "", location.pathname + location.search + "#projects/" + projectId); } catch (e) { /* ignore */ }
    while (hubCharts.length) { try { hubCharts.pop().destroy(); } catch (e) { /* ignore */ } }
    container.innerHTML = '<div class="text-center py-5 text-muted">Loading project…</div>';
    let p, fin, ledger, members;
    try {
      [p, fin, ledger, members] = await Promise.all([
        ctx.api(`/projects/${projectId}`), ctx.api(`/projects/${projectId}/financials`),
        ctx.api(`/projects/${projectId}/cost-ledger`), ctx.api(`/projects/${projectId}/members`),
      ]);
    } catch (e) { container.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; return; }

    // Phase-8 panels + budget record + cost centers + related records — tolerate failure so the hub still renders.
    const [sc, closeout, bud, ccs, rel] = await Promise.all([
      ctx.api(`/projects/${projectId}/s-curve`).catch(() => null),
      ctx.api(`/projects/${projectId}/closeout-readiness`).catch(() => null),
      ctx.api(`/budgets?projectId=${projectId}`).catch(() => ({ budget: null })),
      ctx.api(`/cost-centers?projectId=${projectId}`).catch(() => null),
      ctx.api(`/projects/${projectId}/related`).catch(() => null),
    ]);
    const budget = bud && bud.budget;                    // active budget record (null until generated)
    const hasBudgetRecord = !!budget;
    const budgetLocked = !!(budget && budget.baselineLockedAtUtc);

    const reload = () => G.renderProjectHub(projectId, container, ctx);
    const money = (n) => G.fmtNum(n) + " KD";
    const stat = (v, l, cls, tip) => `<div class="col-6 col-md-3 col-xl-2 mb-3"><div class="card mb-0"${tip ? ` title="${G.esc(tip)}"` : ""}><div class="card-body py-3 text-center"><h4 class="mb-0 ${cls || ""}">${v}</h4><small class="text-muted">${l}</small></div></div></div>`;
    const tt = (s) => (G.t ? G.t(s) : s);
    const pendTip = (fin.pendingBreakdown || []).map((b) => `${tt(b.kind)}: ${G.fmtNum(b.amount)} KD (${b.count})`).join(" · ");

    // "Related records" — every record connected to this project, one click away (Deep Linking engine).
    const relLink = (o) => o ? `<a href="#${o.slug}/${o.id}" class="badge badge-light border me-1 mb-1">${G.esc(o.no || ("#" + o.id))}</a>` : "";
    const relatedCard = (r) => {
      if (!r) return "";
      const chain = [["Client", r.client], ["Inquiry", r.inquiry], ["BOQ", r.boq], ["Quotation", r.quotation]]
        .filter((x) => x[1]).map((x) => `<div class="d-flex align-items-center mb-1"><small class="text-muted me-2" style="min-width:72px">${x[0]}</small>${relLink(x[1])}</div>`).join("");
      const groups = (r.groups || []).map((g) => `<div class="mb-2"><small class="text-muted d-block mb-1">${G.esc(g.label)} <span class="badge badge-light">${g.count}</span></small>
        ${(g.items || []).map((it) => `<a href="#${g.slug}/${it.id}" class="badge badge-light border me-1 mb-1">${G.esc(it.no || ("#" + it.id))}</a>`).join("")}${g.count > (g.items || []).length ? `<a href="#${g.slug}" class="badge badge-primary light me-1 mb-1">…</a>` : ""}</div>`).join("");
      if (!chain && !groups) return "";
      return `<div class="card"><div class="card-body">
        <h4 class="card-title mb-2"><i class="fa fa-diagram-project me-2 text-primary"></i>Related records</h4>
        ${chain}${chain && groups ? '<hr class="my-2">' : ""}${groups}
      </div></div>`;
    };
    const hasBudget = fin.budgetTotal > 0;

    const ledRows = ledger.data.map((r) => `<tr><td>${G.esc(r.costCode)}${r.unbudgeted ? ' <span class="badge badge-warning" title="Cost recorded on a code with no budget line">unbudgeted</span>' : ""}</td><td>${G.esc(r.costType)}</td>
      <td class="text-end">${money(r.budget)}</td><td class="text-end">${money(r.committed)}</td><td class="text-end">${money(r.actual)}</td>
      <td class="text-end">${money(r.remaining)}</td><td class="text-end">${money(r.eac)}</td>
      <td class="text-end ${r.variance < 0 ? "text-danger" : ""}">${money(r.variance)}</td></tr>`).join("")
      || `<tr><td colspan="8" class="text-center text-muted py-3">No budget yet${hasBudget ? "" : (hasBudgetRecord ? " — the budget is empty; click “Re-sync from Quotation”." : " — click “Generate budget from Quotation”.")}</td></tr>`;
    const t = ledger.totals;

    const memRows = members.data.map((m) => `<tr><td>${G.esc(m.userName)}</td><td><small>${G.esc(m.roleOnProject)}</small></td>
      <td class="text-end">${can(ctx, "Projects.Edit") ? `<button class="btn btn-xs btn-outline-danger" data-rmmember="${m.id}"><i class="fa fa-times"></i></button>` : ""}</td></tr>`).join("")
      || `<tr><td colspan="3" class="text-center text-muted py-2">No team members yet.</td></tr>`;

    container.innerHTML = `
      <div class="form-head d-md-flex mb-3 align-items-start">
        <div class="me-auto">
          <button class="btn btn-light btn-sm mb-2" id="hub-back"><i class="fa fa-arrow-left me-1"></i>Projects</button>
          <h2 class="text-black font-w600 mb-0">${G.esc(p.projectNo)} · ${G.esc(p.name)} ${G.cell(p.status, "status")}</h2>
          <p class="mb-0">${p.clientName ? (p.clientId && can(ctx, "Clients.Read") ? `<a href="#clients/${p.clientId}" class="text-primary">${G.esc(p.clientName)}</a>` : G.esc(p.clientName)) : ""}${p.location ? " · " + G.esc(p.location) : ""}</p>
        </div>
        <div class="mt-2">
          <button class="btn btn-outline-primary rounded me-1" id="hub-copylink" title="Copy a direct link to this project"><i class="fa fa-link me-1"></i>Copy link</button>
          ${can(ctx, "Projects.Edit") ? '<button class="btn btn-primary rounded light me-1" id="hub-edit"><i class="fa fa-pen me-1"></i>Edit</button>' : ""}
          ${!hasBudgetRecord && can(ctx, "Budgets.Create")
            ? '<button class="btn btn-primary" id="hub-genbudget"><i class="fa fa-coins me-1"></i>Generate budget from Quotation</button>'
            : (hasBudgetRecord && !budgetLocked && can(ctx, "Budgets.Edit")
                ? `<button class="btn ${hasBudget ? "btn-outline-primary" : "btn-warning"}" id="hub-resyncbudget"><i class="fa fa-rotate me-1"></i>${hasBudget ? "Re-sync from Quotation" : "Budget is empty — Re-sync from Quotation"}</button>`
                : "")}
        </div>
      </div>
      <div class="row">
        ${stat(money(fin.contractValue), "Contract")}
        ${stat(money(fin.revisedContractValue), "Revised contract")}
        ${stat(money(fin.budgetTotal), "Budget")}
        ${stat(money(fin.committed), "Committed")}
        ${stat(money(fin.pendingExposure || 0), "Pending approval", (fin.pendingExposure || 0) > 0 ? "text-warning" : "", pendTip)}
        ${stat(money(fin.actual), "Actual")}
        ${stat(money(fin.eac), "EAC")}
        ${fin.hasCostData
            ? stat(money(fin.projectedProfit), "Projected profit", fin.projectedProfit < 0 ? "text-danger" : "text-success")
            : stat('<span class="text-muted" style="font-size:.8rem;">No cost data</span>', "Projected profit")}
        ${fin.hasCostData
            ? stat(fin.marginPct + "%", "Margin")
            : stat('<span class="text-muted" style="font-size:.8rem;">No cost data</span>', "Margin")}
        ${stat(money(fin.billed), "Billed")}
        ${stat(money(fin.received), "Received")}
        ${stat(money(fin.outstanding), "Outstanding")}
        ${stat(fin.physicalProgressPct + "%", "Physical progress")}
      </div>
      <div class="row">
        <div class="col-xl-8">
          <div class="card"><div class="card-body">
            <h4 class="card-title">Cost Ledger</h4>
            <div class="table-responsive"><table class="table table-sm">
              <thead><tr><th>Cost code</th><th>Type</th><th class="text-end">Budget</th><th class="text-end">Committed</th><th class="text-end">Actual</th><th class="text-end">Remaining</th><th class="text-end">EAC</th><th class="text-end">Variance</th></tr></thead>
              <tbody>${ledRows}</tbody>
              <tfoot><tr class="fw-bold"><td colspan="2">Totals</td><td class="text-end">${money(t.budget)}</td><td class="text-end">${money(t.committed)}</td><td class="text-end">${money(t.actual)}</td><td class="text-end">${money(t.budget - t.committed - t.actual)}</td><td class="text-end">${money(t.eac)}</td><td class="text-end">${money(t.variance)}</td></tr></tfoot>
            </table></div>
          </div></div>
        </div>
        <div class="col-xl-4">
          <div class="card"><div class="card-body">
            <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">Team</h4>
              ${can(ctx, "Projects.Edit") ? '<button class="btn btn-xs btn-primary" id="hub-addmember"><i class="fa fa-plus me-1"></i>Add</button>' : ""}</div>
            <table class="table table-sm"><tbody>${memRows}</tbody></table>
          </div></div>
          ${relatedCard(rel)}
        </div>
      </div>

      ${ccs ? `<div class="row"><div class="col-xl-12">
        <div class="card"><div class="card-body">
          <div class="d-flex justify-content-between align-items-center mb-2">
            <h4 class="card-title mb-0">Cost Centers <small class="text-muted fw-normal">— budget control: spending beyond Available is blocked</small></h4>
            ${can(ctx, "Budgets.Edit") ? '<button class="btn btn-xs btn-primary" id="hub-addcc"><i class="fa fa-plus me-1"></i>Add cost center</button>' : ""}
          </div>
          <div class="table-responsive"><table class="table table-sm">
            <thead><tr><th>Code</th><th>Name</th><th class="text-end">Cost codes</th><th class="text-end">Allocated</th><th class="text-end">Committed</th><th class="text-end">Consumed</th><th class="text-end">Available</th><th>Status</th><th class="text-end"></th></tr></thead>
            <tbody>${(ccs.data || []).map((c) => `<tr>
              <td class="fw-bold">${G.esc(c.code)}</td><td>${G.esc(c.name)}${c.isAutoCreated ? ' <span class="badge badge-light">auto</span>' : ""}</td>
              <td class="text-end">${c.costCodeCount}</td>
              <td class="text-end">${money(c.allocated)}</td><td class="text-end">${money(c.committed)}</td><td class="text-end">${money(c.consumed)}</td>
              <td class="text-end fw-bold ${c.available < 0 ? "text-danger" : "text-success"}">${money(c.available)}</td>
              <td>${G.cell(c.status, "status")}</td>
              <td class="text-end">${can(ctx, "Budgets.Edit") ? `
                ${(ccs.data || []).length > 1 ? `<button class="btn btn-xs btn-outline-primary me-1" data-ccmove="${c.id}" title="Move cost codes into this center"><i class="fa fa-right-left"></i></button>` : ""}
                <button class="btn btn-xs btn-outline-${c.status === "Active" ? "warning" : "success"}" data-ccfreeze="${c.id}" data-ccstatus="${c.status}" data-ccname="${G.esc(c.name)}" title="${c.status === "Active" ? "Freeze (block new spend)" : "Re-activate"}"><i class="fa fa-${c.status === "Active" ? "snowflake" : "play"}"></i></button>` : ""}</td>
            </tr>`).join("") || '<tr><td colspan="9" class="text-center text-muted py-3">No cost centers yet.</td></tr>'}</tbody>
          </table></div>
        </div></div>
      </div></div>` : ""}

      <div class="row">
        <div class="col-xl-8">
          <div class="card"><div class="card-body">
            <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">Cost &amp; Cash S-curve</h4>
              ${sc && sc.hasBaseline ? `<span class="badge ${cpiCls(sc.cpi)} me-1">CPI ${sc.cpi == null ? "n/a" : sc.cpi}</span><span class="badge ${cpiCls(sc.spi)}">SPI ${sc.spi == null ? "n/a" : sc.spi}</span>` : ""}</div>
            ${sc && sc.series && sc.series.length ? '<div style="height:280px"><canvas id="hub-scurve"></canvas></div>' : '<p class="text-muted py-4 text-center mb-0">Not enough dated activity to plot yet (set the project start/end dates).</p>'}
          </div></div>
        </div>
        <div class="col-xl-4">
          <div class="card"><div class="card-body">
            <h4 class="card-title">Earned Value</h4>
            ${sc && sc.hasBaseline ? evmChips(sc) : '<p class="text-muted mb-0">Set a project budget to see Earned-Value metrics.</p>'}
          </div></div>
        </div>
      </div>

      <div class="row"><div class="col-xl-12">
        <div class="card"><div class="card-body">
          <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">Closeout readiness</h4>
            <div>${can(ctx, "Projects.Read") ? `<div class="btn-group me-1"><button class="btn btn-sm btn-outline-secondary dropdown-toggle" data-bs-toggle="dropdown"><i class="fa fa-certificate me-1"></i>Certificate</button><div class="dropdown-menu"><a class="dropdown-item" href="javascript:void(0)" onclick="GRC.openDocPdf('/projects/${projectId}/certificate?kind=completion')">Completion certificate</a><a class="dropdown-item" href="javascript:void(0)" onclick="GRC.openDocPdf('/projects/${projectId}/certificate?kind=handover')">Handover certificate</a><a class="dropdown-item" href="javascript:void(0)" onclick="GRC.openDocPdf('/projects/${projectId}/certificate?kind=warranty')">Warranty certificate</a></div></div>` : ""}${can(ctx, "Projects.Edit") ? '<button class="btn btn-sm btn-outline-primary me-1" id="hub-complete"><i class="fa fa-flag-checkered me-1"></i>Mark complete</button>' : ""}${can(ctx, "Projects.Approve") ? '<button class="btn btn-sm btn-success" id="hub-close"><i class="fa fa-lock me-1"></i>Close project</button>' : ""}</div>
          </div>
          ${closeout ? closeoutList(closeout) : '<p class="text-muted mb-0">—</p>'}
        </div></div>
      </div></div>`;

    // The hub opens without changing the hash (still #projects), so re-assigning it fires no hashchange.
    // Dispatch it explicitly so the router re-renders the projects list.
    container.querySelector("#hub-back").onclick = () => { location.hash = "#projects"; window.dispatchEvent(new HashChangeEvent("hashchange")); };
    container.querySelector("#hub-copylink").onclick = () => G.copyLink("projects", projectId);
    const eb = container.querySelector("#hub-edit"); if (eb) eb.onclick = () => editProject(p, ctx, reload);
    const gb = container.querySelector("#hub-genbudget");
    if (gb) gb.onclick = async () => { try { await ctx.api("/budgets/generate-from-quotation", { method: "POST", body: { projectId } }); G.toast("Budget generated from Quotation"); reload(); } catch (e) { G.toast(e.message, true); } };
    const rb = container.querySelector("#hub-resyncbudget");
    if (rb) rb.onclick = async () => { try { await ctx.api(`/budgets/${budget.id}/resync-from-quotation`, { method: "POST" }); G.toast("Budget re-synced from Quotation"); reload(); } catch (e) { G.toast(e.message, true); } };
    const am = container.querySelector("#hub-addmember"); if (am) am.onclick = () => addMember(projectId, ctx, reload);

    // ── Cost Center actions (budget-control layer) ──
    const accc = container.querySelector("#hub-addcc");
    if (accc) accc.onclick = async () => {
      const name = prompt(G.t("Name for the new cost center (e.g. Civil Works, MEP):"));
      if (!name || !name.trim()) return;
      try { await ctx.api("/cost-centers", { method: "POST", body: { projectId, name: name.trim() } }); G.toast("Cost center created — now move cost codes into it"); reload(); }
      catch (e) { G.toast(e.message, true); }
    };
    container.querySelectorAll("[data-ccfreeze]").forEach((b) => b.onclick = async () => {
      const to = b.dataset.ccstatus === "Active" ? "Frozen" : "Active";
      if (to === "Frozen" && !confirm(G.t("Freeze this cost center? New expenses/POs on it will be blocked."))) return;
      try { await ctx.api(`/cost-centers/${b.dataset.ccfreeze}`, { method: "PUT", body: { name: b.dataset.ccname, status: to } }); G.toast(`Cost center ${to === "Frozen" ? "frozen" : "re-activated"}`); reload(); }
      catch (e) { G.toast(e.message, true); }
    });
    container.querySelectorAll("[data-ccmove]").forEach((b) => b.onclick = () => {
      const codes = (ccs && ccs.codes) || [];
      if (!codes.length) return G.toast("This project has no cost codes yet", true);
      const m = G.modal("Move cost codes into this center", `
        <p class="text-muted">Tick the cost codes to move — their budget allocation and cost history follow them.</p>
        <div class="grc-checklist" style="max-height:300px;overflow:auto;">
          ${codes.map((c) => `<label class="d-block mb-1"><input type="checkbox" value="${c.id}" class="me-2">${G.esc(c.code)} · ${G.esc(c.name)}</label>`).join("")}
        </div>
        <div class="text-end mt-3"><button class="btn btn-primary" data-ccmove-save>Move selected</button></div>`);
      m.el.querySelector("[data-ccmove-save]").onclick = async () => {
        const ids = [...m.el.querySelectorAll("input:checked")].map((i) => +i.value);
        if (!ids.length) return m.error("Tick at least one cost code");
        try { await ctx.api(`/cost-centers/${b.dataset.ccmove}/assign-codes`, { method: "POST", body: { costCodeIds: ids } }); m.close(); G.toast(`${ids.length} cost code(s) moved`); reload(); }
        catch (e) { m.error(e.message); }
      };
    });
    container.querySelectorAll("[data-rmmember]").forEach((b) => b.onclick = async () => { try { await ctx.api(`/projects/${projectId}/members/${b.dataset.rmmember}`, { method: "DELETE" }); reload(); } catch (e) { G.toast(e.message, true); } });

    // S-curve chart (Chart.js)
    const canvas = container.querySelector("#hub-scurve");
    if (sc && sc.series && sc.series.length && window.Chart && canvas) {
      const lbls = sc.series.map((s) => s.period);
      const ds = (label, key, color) => ({ label: G.t ? G.t(label) : label, data: sc.series.map((s) => s[key]), borderColor: color, backgroundColor: color, fill: false, tension: 0.25, spanGaps: true, pointRadius: 2 });
      hubCharts.push(new window.Chart(canvas, {
        type: "line",
        data: { labels: lbls, datasets: [ds("Planned", "plannedCum", "#9aa0b3"), ds("Actual cost", "actualCum", "#E74C3C"), ds("Billed", "billedCum", "#3B4CB8"), ds("Collected", "collectedCum", "#2ECC71")] },
        options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } }, scales: { y: { ticks: { callback: (v) => G.fmtNum(v) } } } },
      }));
    }
    // Closeout actions
    const cpl = container.querySelector("#hub-complete");
    if (cpl) cpl.onclick = async () => { if (!confirm(G.t("Mark this project complete?"))) return; try { await ctx.api(`/projects/${projectId}/complete`, { method: "POST" }); G.toast("Project marked complete"); reload(); } catch (e) { G.toast(e.message, true); } };
    const clb = container.querySelector("#hub-close");
    if (clb) clb.onclick = async () => {
      if (!closeout) { G.toast("Couldn't load closeout readiness — refresh and retry", true); return; }
      const ready = closeout.canClose === true;
      if (!ready && !confirm(G.t("This project still has open items. Force-close anyway? (records remain intact)"))) return;
      if (ready && !confirm(G.t("Close this project?"))) return;
      try { await ctx.api(`/projects/${projectId}/close${ready ? "" : "?force=true"}`, { method: "POST" }); G.toast("Project closed"); reload(); } catch (e) { G.toast(e.message, true); }
    };
  };

  // EVM metric chips for the hub Earned-Value card.
  function evmChips(sc) {
    const money = (n) => G.fmtNum(n) + " KD";
    const chip = (l, v, bad) => `<div class="d-flex justify-content-between border-bottom py-1"><span class="text-muted">${l}</span><span class="fw-bold ${bad ? "text-danger" : ""}">${v}</span></div>`;
    return chip("Budget (BAC)", money(sc.bac)) + chip("Earned (EV)", money(sc.ev)) + chip("Actual (AC)", money(sc.ac), sc.ac > sc.ev) +
      chip("Planned (PV)", money(sc.pv)) + chip("Cost var (CV)", money(sc.cv), sc.cv < 0) + chip("Sched var (SV)", money(sc.sv), sc.sv < 0) +
      chip("Forecast at completion", money(sc.eacForecast), sc.eacForecast > sc.bac) + chip("Var at completion", money(sc.vac), sc.vac < 0);
  }
  // Closeout readiness checklist.
  function closeoutList(c) {
    const item = (x) => `<div class="col-md-6 mb-2"><span class="badge ${x.ok ? "badge-success" : "badge-warning"} me-2"><i class="fa fa-${x.ok ? "check" : "exclamation"}"></i></span>${x.label} <small class="text-muted">(${x.detail})</small></div>`;
    return `<div class="row">${c.checks.map(item).join("")}</div><p class="mt-2 mb-0">${c.canClose ? '<span class="text-success fw-bold">All clear — ready to close.</span>' : '<span class="text-warning fw-bold">Open items remain (see above).</span>'}</p>`;
  }

  function editProject(p, ctx, reload) {
    G.openForm({
      title: "Project", endpoint: "/projects",
      fields: [
        { key: "name", label: "Name", type: "text", required: true },
        { key: "location", label: "Location (area)", type: "text" },
        { key: "siteAddress", label: "Site / delivery address", type: "textarea", help: "Full delivery address — becomes the Ship-To on this project's invoices." },
        { key: "scopeOfWork", label: "Scope of work", type: "textarea" },
        { key: "startDate", label: "Start date", type: "date" }, { key: "endDate", label: "End date", type: "date" },
        { key: "status", label: "Status", type: "select", options: PROJECT_STATUS },
        { key: "projectManagerId", label: "Project manager", type: "select", optionsFrom: { endpoint: "/users", value: "id", text: "fullName" }, allowBlank: true },
        { key: "retentionPct", label: "Retention %", type: "number" }, { key: "advancePct", label: "Advance %", type: "number" },
        { key: "costControlMode", label: "Cost control", type: "select", default: "Default", options: [
            { value: "Default", text: "Default (company setting)" },
            { value: "Block", text: "Block — stop documents that exceed the budget" },
            { value: "Advisory", text: "Advisory — allow but notify the PM" },
            { value: "Track", text: "Track — cost-to-cost project (record only, never block)" },
          ], help: "How strictly the budget gate treats this project's money documents. Changing it needs an administrator." },
      ],
    }, p, ctx, reload);
  }

  function addMember(projectId, ctx, reload) {
    G.openForm({
      title: "Team member", endpoint: `/projects/${projectId}/members`,
      fields: [
        { key: "userId", label: "User", type: "select", required: true, optionsFrom: { endpoint: "/users", value: "id", text: "fullName" } },
        { key: "roleOnProject", label: "Role on project", type: "select", options: PROJECT_ROLE, default: "ProjectManager" },
      ],
    }, null, ctx, reload);
  }
})();
