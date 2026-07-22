// G&R Construction ERP — Executive analytics dashboard (Phase 8). Uses Chart.js + helpers on window.GRC.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const COL = { primary: "#3B4CB8", success: "#2ECC71", danger: "#E74C3C", warn: "#F39C12", info: "#3498DB", grey: "#9aa0b3", purple: "#8E44AD" };
  const PIE = [COL.primary, COL.info, COL.success, COL.warn, COL.danger, COL.purple, COL.grey];
  const money = (n) => G.fmtNum(n) + " KD";

  // ── CSV + print helpers (reused by reports) ──
  G.exportCsv = function (filename, headers, rows) {
    const esc = (v) => {
      v = v == null ? "" : String(v);
      if (/^[=+\-@\t\r]/.test(v)) v = "'" + v;                 // neutralise CSV/formula injection (=,+,-,@,TAB,CR)
      return /[",\n\r]/.test(v) ? '"' + v.replace(/"/g, '""') + '"' : v;
    };
    const csv = [headers.map(esc).join(",")].concat(rows.map((r) => r.map(esc).join(","))).join("\n");
    const blob = new Blob(["﻿" + csv], { type: "text/csv;charset=utf-8;" });
    const a = document.createElement("a"); a.href = URL.createObjectURL(blob); a.download = filename; a.click(); URL.revokeObjectURL(a.href);
  };
  G.printHtml = function (title, innerHtml) {
    const w = window.open("", "_blank");
    if (!w) return G.toast("Allow pop-ups to print", true);
    if (G.t) title = G.t(title);                              // print window is a separate document — translate here
    const dir = G.isRtl && G.isRtl() ? ' dir="rtl"' : "";
    const align = G.isRtl && G.isRtl() ? "right" : "left";
    w.document.write(`<html${dir}><head><meta charset="utf-8"><title>${title}</title><style>body{font-family:Segoe UI,Arial,sans-serif;padding:24px;color:#222}h2{color:#2E7BF6}table{width:100%;border-collapse:collapse;margin-top:10px}th,td{border:1px solid #ccc;padding:6px 8px;text-align:${align};font-size:12px}th{background:#f3f4fa}.r{text-align:right}</style></head><body><h2>${title}</h2><p>G&amp;R Enterprise · ${new Date().toLocaleString()}</p>${innerHtml}</body></html>`);
    w.document.close(); w.focus(); setTimeout(() => w.print(), 300);
  };

  let exCharts = [];                                  // track instances so re-renders don't leak charts
  function chart(el, cfg) {
    if (!window.Chart || !el) return;
    // Chart.js draws on canvas — the i18n DOM walker can't reach it, so translate labels here.
    // Axis/category labels too: statuses/types translate, data labels (months, project nos) pass through.
    if (G.t && cfg && cfg.data) {
      if (cfg.data.datasets) cfg.data.datasets.forEach((d) => { if (d.label) d.label = G.t(d.label); });
      if (Array.isArray(cfg.data.labels)) cfg.data.labels = cfg.data.labels.map((l) => (typeof l === "string" ? G.t(l) : l));
    }
    const c = new window.Chart(el, cfg); exCharts.push(c); return c;
  }

  // ── Executive dashboard ──
  G.renderExecutive = async function (cfg, container, ctx) {
    while (exCharts.length) { try { exCharts.pop().destroy(); } catch (e) { /* ignore */ } }
    container.innerHTML = `<div class="form-head mb-4"><h2 class="text-black font-w600 mb-1">Executive Dashboard</h2><p class="mb-0">Portfolio performance · G&amp;R Enterprise</p></div><div id="ex-body"><div class="text-center py-5 text-muted">Loading analytics…</div></div>`;
    const body = container.querySelector("#ex-body");
    let pf, ar, ap, cf, rk;
    try { [pf, ar, ap, cf, rk] = await Promise.all([ctx.api("/analytics/portfolio"), ctx.api("/analytics/ar-aging"), ctx.api("/analytics/ap-aging"), ctx.api("/analytics/cash-flow"), ctx.api("/analytics/projects-at-risk").catch(() => null)]); }
    catch (e) { body.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; return; }

    const TONE = { navy: ["#e7edf5", "#0A2540"], blue: ["#eaf2ff", "#2E7BF6"], green: ["#e7f6ec", "#16a34a"], amber: ["#fef3e2", "#f59e0b"], slate: ["#eef1f6", "#475569"], cyan: ["#e3f6ff", "#0aa5e0"] };
    const kpi = (v, l, icon, tone, cls, nav) => {
      const [bg, ic] = TONE[tone] || TONE.blue;
      return `<div class="col-6 col-md-4 col-xl-3 mb-3"><div class="card mb-0 grc-kpi"${nav ? ` data-nav="${nav}" style="cursor:pointer" title="Open"` : ""}><div class="card-body py-3 d-flex align-items-center" style="gap:14px;">
        <div class="grc-stat-ic" style="background:${bg};color:${ic};"><i class="fa ${icon}"></i></div>
        <div style="min-width:0;"><h3 class="mb-0 ${cls || "text-black"}" style="font-size:1.45rem;line-height:1.2;">${v}</h3><small class="text-muted">${l}</small></div>
      </div></div></div>`;
    };
    const projRows = pf.projects.map((p) => `<tr data-proj="${p.id}" style="cursor:pointer">
      <td class="fw-bold text-primary">${G.esc(p.projectNo)}</td><td>${G.esc(p.name)}</td><td>${G.esc(p.clientName || "—")}</td>
      <td class="text-end">${money(p.contractValue)}</td><td class="text-end">${money(p.actual)}</td><td class="text-end">${money(p.eac)}</td>
      <td class="text-end ${p.hasCostData ? (p.margin < 0 ? "text-danger" : "text-success") : "text-muted"}">${p.hasCostData ? p.marginPct + "%" : "No cost data"}</td><td class="text-end">${p.physicalProgressPct}%</td><td>${G.cell(p.status, "status")}</td></tr>`).join("")
      || `<tr><td colspan="9" class="text-center text-muted py-3">No projects yet.</td></tr>`;

    // ── Projects-at-risk widget (pending exposure + EVM burn flags from /analytics/projects-at-risk) ──
    const riskFlags = (r) => [
      r.overBudget ? '<span class="badge badge-danger me-1 mb-1">Over budget</span>' : "",
      r.burnAhead ? '<span class="badge badge-danger me-1 mb-1">Burn ahead of progress</span>' : "",
      r.pendingOverrun ? '<span class="badge badge-warning me-1 mb-1">Pending exceeds budget</span>' : "",
      r.nearBudget ? '<span class="badge badge-warning me-1 mb-1">Near budget</span>' : "",
      r.unbudgeted ? '<span class="badge badge-warning me-1 mb-1">No budget</span>' : "",
    ].join("");
    const riskRows = rk ? rk.projects.map((r) => `<tr data-riskproj="${r.id}" style="cursor:pointer">
      <td class="fw-bold text-primary">${G.esc(r.projectNo)}</td><td>${G.esc(r.name)}</td><td>${riskFlags(r)}</td>
      <td class="text-end ${r.usedPct >= 100 ? "text-danger" : r.usedPct >= rk.warnPct ? "text-warning" : ""}">${r.budget > 0 ? r.usedPct + "%" : "—"}</td>
      <td class="text-end">${r.progressPct}%</td>
      <td class="text-end ${r.cpi == null ? "text-muted" : r.cpi < 1 ? "text-danger" : "text-success"}">${r.cpi == null ? "—" : r.cpi}</td>
      <td class="text-end">${money(r.eacForecast)}</td>
      <td class="text-end ${r.vac < 0 ? "text-danger" : ""}">${money(r.vac)}</td>
      <td class="text-end ${r.pending > 0 ? "text-warning" : ""}">${money(r.pending)}</td></tr>`).join("") : "";
    const riskCard = !rk ? "" : `<div class="row"><div class="col-xl-12"><div class="card"><div class="card-body">
      <h4 class="card-title mb-2"><i class="fa fa-triangle-exclamation text-warning me-2"></i>Projects at risk</h4>
      ${rk.count === 0
        ? '<p class="text-muted mb-0">All monitored projects are within budget and burn limits.</p>'
        : `<div class="table-responsive"><table class="table table-sm table-hover verticle-middle">
          <thead><tr><th>No.</th><th>Project</th><th>Why flagged</th><th class="text-end">Budget used</th><th class="text-end">Progress</th><th class="text-end" title="Cost Performance Index — earned value ÷ actual cost; below 1 means burning faster than progressing">CPI</th><th class="text-end">Forecast at completion</th><th class="text-end">Forecast variance</th><th class="text-end">Pending approval</th></tr></thead>
          <tbody>${riskRows}</tbody></table></div>`}
    </div></div></div></div>`;

    body.innerHTML = `
      <div class="row">
        ${kpi(money(pf.totalContractValue), "Contract value", "fa-file-contract", "navy", null, "#reports/company-performance")}
        ${kpi(money(pf.totalBilled), "Billed", "fa-file-invoice-dollar", "blue", null, "#reports/revenue")}
        ${kpi(money(pf.totalReceived), "Collected", "fa-sack-dollar", "green", null, "#payments")}
        ${kpi(money(pf.totalOutstanding), "Outstanding (AR)", "fa-hourglass-half", "amber", pf.totalOutstanding > 0 ? "text-warning" : "text-black", "#reports/ar-aging-detail")}
        ${kpi(money(pf.totalActual), "Actual cost", "fa-money-bill-wave", "slate", null, "#reports/cost-center-transactions")}
        ${kpi(money(pf.projectedMargin), "Projected margin", "fa-chart-line", "green", pf.projectedMargin < 0 ? "text-danger" : "text-success", "#reports/project-profitability")}
        ${kpi(pf.activeCount + " / " + pf.projectCount, "Active projects", "fa-folder-open", "blue", null, "#projects")}
        ${kpi(pf.pendingApprovals, "Pending approvals", "fa-clipboard-check", "cyan", pf.pendingApprovals > 0 ? "text-primary" : "text-black", "#approvals")}
      </div>
      ${riskCard}
      <div class="row">
        <div class="col-xl-4 col-lg-6"><div class="card"><div class="card-body"><h4 class="card-title">Projects by status</h4><div style="height:260px"><canvas id="ex-status"></canvas></div></div></div></div>
        <div class="col-xl-4 col-lg-6"><div class="card"><div class="card-body"><h4 class="card-title">Receivables vs Payables aging</h4><div style="height:260px"><canvas id="ex-aging"></canvas></div></div></div></div>
        <div class="col-xl-4"><div class="card"><div class="card-body"><h4 class="card-title">Cash flow</h4><div style="height:260px"><canvas id="ex-cash"></canvas></div></div></div></div>
      </div>
      <div class="row"><div class="col-xl-12"><div class="card"><div class="card-body"><h4 class="card-title">Cost vs Budget by project</h4><div style="height:300px"><canvas id="ex-cost"></canvas></div></div></div></div></div>
      <div class="row"><div class="col-xl-12"><div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">Projects</h4>
          <div><button class="btn btn-sm btn-outline-primary me-1" id="ex-csv"><i class="fa fa-file-csv me-1"></i>CSV</button><button class="btn btn-sm btn-outline-primary" id="ex-print"><i class="fa fa-print me-1"></i>Print</button></div></div>
        <div class="table-responsive"><table class="table table-hover verticle-middle" id="ex-table">
          <thead><tr><th>No.</th><th>Project</th><th>Client</th><th class="text-end">Contract</th><th class="text-end">Actual</th><th class="text-end">EAC</th><th class="text-end">Margin</th><th class="text-end">Progress</th><th>Status</th></tr></thead>
          <tbody>${projRows}</tbody></table></div>
      </div></div></div></div>`;

    // Charts
    chart(container.querySelector("#ex-status"), {
      type: "doughnut",
      data: { labels: pf.statusMix.map((s) => s.status), datasets: [{ data: pf.statusMix.map((s) => s.count), backgroundColor: PIE }] },
      options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } } },
    });
    chart(container.querySelector("#ex-aging"), {
      type: "bar",
      data: {
        labels: ["0–30", "31–60", "61–90", "90+"],
        datasets: [
          { label: "Receivable", backgroundColor: COL.primary, data: [ar.current, ar.d31to60, ar.d61to90, ar.over90] },
          { label: "Payable", backgroundColor: COL.warn, data: [ap.current, ap.d31to60, ap.d61to90, ap.over90] },
        ],
      },
      options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } }, scales: { y: { ticks: { callback: (v) => G.fmtNum(v) } } } },
    });
    chart(container.querySelector("#ex-cash"), {
      type: "line",
      data: {
        labels: cf.data.map((x) => x.period),
        datasets: [
          { label: "Billed", borderColor: COL.primary, backgroundColor: COL.primary, fill: false, tension: 0.25, data: cf.data.map((x) => x.billed) },
          { label: "Collected", borderColor: COL.success, backgroundColor: COL.success, fill: false, tension: 0.25, data: cf.data.map((x) => x.collected) },
          { label: "Net (cum.)", borderColor: COL.info, backgroundColor: COL.info, fill: false, tension: 0.25, data: cf.data.map((x) => x.netCumulative) },
        ],
      },
      options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } }, scales: { y: { ticks: { callback: (v) => G.fmtNum(v) } } } },
    });
    chart(container.querySelector("#ex-cost"), {
      type: "bar",
      data: {
        labels: pf.projects.map((p) => p.projectNo),
        datasets: [
          { label: "Budget", backgroundColor: COL.grey, data: pf.projects.map((p) => p.budget) },
          { label: "Actual", backgroundColor: COL.danger, data: pf.projects.map((p) => p.actual) },
          { label: "EAC", backgroundColor: COL.primary, data: pf.projects.map((p) => p.eac) },
        ],
      },
      options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } }, scales: { y: { ticks: { callback: (v) => G.fmtNum(v) } } } },
    });

    // Interactions
    body.querySelectorAll("[data-proj]").forEach((tr) => tr.onclick = () => G.renderProjectHub(Number(tr.dataset.proj), container, ctx));
    body.querySelectorAll("[data-riskproj]").forEach((tr) => tr.onclick = () => G.renderProjectHub(Number(tr.dataset.riskproj), container, ctx));
    const headers = ["Project No", "Name", "Client", "Contract", "Budget", "Committed", "Actual", "EAC", "Margin", "Margin %", "Progress %", "Status"];
    const dataRows = () => pf.projects.map((p) => [p.projectNo, p.name, p.clientName || "", p.contractValue, p.budget, p.committed, p.actual, p.eac, p.margin, p.marginPct, p.physicalProgressPct, p.status]);
    body.querySelector("#ex-csv").onclick = () => G.exportCsv("portfolio.csv", headers, dataRows());
    body.querySelector("#ex-print").onclick = () => G.printHtml("Portfolio Report", document.getElementById("ex-table").outerHTML);
    return true;
  };

  // ── Shared dashboard helpers ──
  const TONE = { navy: ["#e7edf5", "#0A2540"], blue: ["#eaf2ff", "#2E7BF6"], green: ["#e7f6ec", "#16a34a"], amber: ["#fef3e2", "#f59e0b"], slate: ["#eef1f6", "#475569"], cyan: ["#e3f6ff", "#0aa5e0"] };
  const kpi = (v, l, icon, tone, cls, nav) => {
    const [bg, ic] = TONE[tone] || TONE.blue;
    return `<div class="col-6 col-md-4 col-xl-3 mb-3"><div class="card mb-0 grc-kpi"${nav ? ` data-nav="${nav}" style="cursor:pointer" title="Open"` : ""}><div class="card-body py-3 d-flex align-items-center" style="gap:14px;">
      <div class="grc-stat-ic" style="background:${bg};color:${ic};"><i class="fa ${icon}"></i></div>
      <div style="min-width:0;"><h3 class="mb-0 ${cls || "text-black"}" style="font-size:1.45rem;line-height:1.2;">${v}</h3><small class="text-muted">${l}</small></div>
    </div></div></div>`;
  };
  // Dashboard deep navigation: any tile carrying data-nav opens its module page on click (one delegated listener).
  document.addEventListener("click", (e) => {
    const t = e.target && e.target.closest ? e.target.closest("[data-nav]") : null;
    if (t && t.dataset.nav) { location.hash = t.dataset.nav; }
  });
  const dashHead = (title, sub) => `<div class="form-head mb-4"><h2 class="text-black font-w600 mb-1">${title}</h2><p class="mb-0">${sub} · G&amp;R Enterprise</p></div><div id="dash2"><div class="text-center py-5 text-muted">Loading…</div></div>`;
  const errBox = (e) => `<div class="alert alert-danger">${G.esc(e.message)}</div>`;
  const simpleTable = (cols, rows) => `<div class="table-responsive"><table class="table table-sm table-hover"><thead><tr>${cols.map((c) => `<th>${c}</th>`).join("")}</tr></thead><tbody>${rows.length ? rows.map((r) => `<tr>${r.map((c, i) => `<td class="${i > 0 ? "text-end" : ""}">${c}</td>`).join("")}</tr>`).join("") : `<tr><td colspan="${cols.length}" class="text-center text-muted py-2">None.</td></tr>`}</tbody></table></div>`;
  const doughnut = (labels, data) => ({ type: "doughnut", data: { labels, datasets: [{ data, backgroundColor: PIE }] }, options: { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } } } });
  const moneyAxis = { maintainAspectRatio: false, plugins: { legend: { position: "bottom" } }, scales: { y: { ticks: { callback: (v) => G.fmtNum(v) } } } };

  // ── Finance dashboard ──
  G.renderFinance = async function (cfg, container, ctx) {
    while (exCharts.length) { try { exCharts.pop().destroy(); } catch (e) { /* */ } }
    container.innerHTML = dashHead("Finance Dashboard", "Cash, receivables &amp; payables");
    const body = container.querySelector("#dash2");
    let d; try { d = await ctx.api("/analytics/finance"); } catch (e) { body.innerHTML = errBox(e); return; }
    const cu = d.custody || {};
    body.innerHTML = `
      <div class="row">
        ${kpi(money(d.billed), "Billed", "fa-file-invoice-dollar", "blue", null, "#invoices")}${kpi(money(d.collected), "Collected", "fa-sack-dollar", "green", "text-success", "#payments")}${kpi(money(d.outstanding), "Outstanding (AR)", "fa-hourglass-half", "amber", d.outstanding > 0 ? "text-warning" : "", "#invoices")}${kpi(money(d.netCashPosition), "Net cash", "fa-wallet", "navy", d.netCashPosition < 0 ? "text-danger" : "text-success")}
        ${kpi(money(d.retentionHeld), "Retention held", "fa-lock", "slate", null, "#retention-releases")}${kpi(money(d.advanceOutstanding), "Advance outstanding", "fa-money-check-dollar", "slate", null, "#advances")}${kpi(money(d.apOutstanding), "Payables (AP)", "fa-file-invoice", "amber", d.apOutstanding > 0 ? "text-warning" : "", "#reports/ap-aging-detail")}
      </div>
      <div class="row">
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Receivables vs Payables aging</h4><div style="height:260px"><canvas id="f-aging"></canvas></div></div></div></div>
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Invoices by status</h4><div style="height:260px"><canvas id="f-mix"></canvas></div></div></div></div>
      </div>
      <div class="row"><div class="col-xl-7"><div class="card"><div class="card-body"><h4 class="card-title">Top debtors</h4>${simpleTable(["Client", "Outstanding"], d.topDebtors.map((x) => [G.esc(x.name), money(x.outstanding)]))}</div></div></div></div>
      <h4 class="mb-3 mt-1">Custody (petty cash)</h4>
      <div class="row">
        ${kpi(money(cu.issued || 0), "Custody issued", "fa-hand-holding-dollar", "navy", null, "#custody")}${kpi(money(cu.spent || 0), "Custody spent", "fa-money-bill-transfer", "blue", null, "#reports/custody-transactions")}${kpi(money(cu.remaining || 0), "In holders' hands", "fa-wallet", "green", "text-success", "#custody")}${kpi(money(cu.pendingAmount || 0), "Pending custody approvals", "fa-hourglass-half", "amber", (cu.pendingCount || 0) > 0 ? "text-warning" : "", "#custody")}
      </div>
      <div class="row">
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Top custody holders</h4>${simpleTable(["Holder", "In hand", "Spent"], (cu.topHolders || []).map((x) => [G.esc(x.name), money(x.available), money(x.spent)]))}</div></div></div>
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Custody spend by project</h4>${simpleTable(["Project", "Spend"], (cu.byProject || []).map((x) => [`${G.esc(x.projectNo)} — ${G.esc(x.name)}`, money(x.spend)]))}</div></div></div>
      </div>`;
    chart(container.querySelector("#f-aging"), { type: "bar", data: { labels: ["0–30", "31–60", "61–90", "90+"], datasets: [{ label: "Receivable", backgroundColor: COL.primary, data: [d.arAging.current, d.arAging.d31to60, d.arAging.d61to90, d.arAging.over90] }, { label: "Payable", backgroundColor: COL.warn, data: [d.apAging.current, d.apAging.d31to60, d.apAging.d61to90, d.apAging.over90] }] }, options: moneyAxis });
    chart(container.querySelector("#f-mix"), doughnut(d.invoiceMix.map((x) => x.status), d.invoiceMix.map((x) => x.count)));
    return true;
  };

  // ── Procurement dashboard ──
  G.renderProcurement = async function (cfg, container, ctx) {
    while (exCharts.length) { try { exCharts.pop().destroy(); } catch (e) { /* */ } }
    container.innerHTML = dashHead("Procurement Dashboard", "Commitments, vendors &amp; payables");
    const body = container.querySelector("#dash2");
    let d; try { d = await ctx.api("/analytics/procurement"); } catch (e) { body.innerHTML = errBox(e); return; }
    const rq = d.rfq || {};
    body.innerHTML = `
      <div class="row">
        ${kpi(money(d.committed), "Committed (approved PO)", "fa-file-signature", "navy", null, "#purchase-orders")}${kpi(d.poCount, "Purchase orders", "fa-cart-shopping", "blue", null, "#purchase-orders")}${kpi(money(d.vendorInvoiceTotal), "Vendor invoiced", "fa-file-invoice-dollar", "blue", null, "#vendor-invoices")}${kpi(money(d.apOutstanding), "Payables (AP)", "fa-hand-holding-dollar", "amber", d.apOutstanding > 0 ? "text-warning" : "", "#vendor-invoices")}
        ${kpi(d.grnCount, "Goods receipts", "fa-boxes-packing", "green", null, "#goods-receipts")}${kpi(d.mrCount, "Material requests", "fa-clipboard-list", "slate", null, "#material-requests")}
      </div>
      <h4 class="mb-3 mt-1">${G.t ? G.t("Sourcing (RFQ) cockpit") : "Sourcing (RFQ) cockpit"}</h4>
      <div class="row">
        ${kpi(rq.open ?? 0, "Open RFQs", "fa-envelope-open-text", "blue", null, "#rfqs")}${kpi(rq.awaitingResponses ?? 0, "Awaiting vendor responses", "fa-hourglass-half", "amber", (rq.awaitingResponses || 0) > 0 ? "text-warning" : "", "#rfqs")}${kpi(rq.awaitingEvaluation ?? 0, "Awaiting evaluation", "fa-scale-balanced", "cyan", null, "#rfqs")}${kpi(rq.awarded ?? 0, "Awarded", "fa-trophy", "green", "text-success", "#rfqs")}
        ${kpi((rq.responseRatePct ?? 0) + "%", "Vendor response rate", "fa-reply", "slate", null, "#rfqs")}${kpi((rq.avgCycleDays ?? 0) + " d", "Avg cycle (issue → award)", "fa-stopwatch", "navy", null, "#rfqs")}${kpi(money(rq.savings ?? 0), "Realised savings vs estimate", "fa-piggy-bank", (rq.savings || 0) >= 0 ? "green" : "amber", (rq.savings || 0) >= 0 ? "text-success" : "text-warning", "#reports")}
      </div>
      <div class="row">
        <div class="col-xl-5"><div class="card"><div class="card-body"><h4 class="card-title">POs by status</h4><div style="height:260px"><canvas id="p-status"></canvas></div></div></div></div>
        <div class="col-xl-3"><div class="card"><div class="card-body"><h4 class="card-title">Open RFQ aging</h4><div style="height:260px"><canvas id="p-rfqage"></canvas></div></div></div></div>
        <div class="col-xl-4"><div class="card"><div class="card-body"><h4 class="card-title">Top vendors by spend</h4>${simpleTable(["Vendor", "Spend"], d.topVendors.map((x) => [G.esc(x.name), money(x.spend)]))}</div></div></div></div>
      </div>`;
    chart(container.querySelector("#p-status"), doughnut(d.poByStatus.map((x) => x.status), d.poByStatus.map((x) => x.count)));
    if (rq.aging) chart(container.querySelector("#p-rfqage"), { type: "bar", data: { labels: ["≤1 wk", "1–2 wk", "2–4 wk", "older"], datasets: [{ label: "Open RFQs", backgroundColor: COL.warn, data: [rq.aging.w1, rq.aging.w2, rq.aging.m1, rq.aging.older] }] }, options: { maintainAspectRatio: false, plugins: { legend: { display: false } }, scales: { y: { ticks: { precision: 0 } } } } });
    return true;
  };

  // ── Equipment dashboard ──
  G.renderEquipment = async function (cfg, container, ctx) {
    while (exCharts.length) { try { exCharts.pop().destroy(); } catch (e) { /* */ } }
    container.innerHTML = dashHead("Equipment Dashboard", "Fleet, utilization &amp; cost");
    const body = container.querySelector("#dash2");
    let d; try { d = await ctx.api("/analytics/equipment"); } catch (e) { body.innerHTML = errBox(e); return; }
    body.innerHTML = `
      <div class="row">
        ${kpi(d.totalEquipment, "Total equipment", "fa-truck", "navy", null, "#equipment")}${kpi(d.available, "Available", "fa-circle-check", "green", "text-success", "#equipment")}${kpi(d.assigned, "Assigned", "fa-person-digging", "blue", "text-primary", "#allocations")}${kpi(d.underMaintenance, "Under maintenance", "fa-screwdriver-wrench", "amber", "text-warning", "#maintenance")}
        ${kpi(money(d.fleetValue), "Fleet value", "fa-sack-dollar", "navy", null, "#equipment")}${kpi(money(d.fuelCost), "Fuel cost", "fa-gas-pump", "slate", null, "#fuel")}${kpi(money(d.maintenanceCost), "Maintenance cost", "fa-wrench", "slate", null, "#maintenance")}${kpi(d.utilizationPct + "%", "Utilization", "fa-gauge-high", "cyan", null, "#utilization")}
      </div>
      <div class="row">
        <div class="col-xl-4"><div class="card"><div class="card-body"><h4 class="card-title">By status</h4><div style="height:240px"><canvas id="e-status"></canvas></div></div></div></div>
        <div class="col-xl-8"><div class="card"><div class="card-body"><h4 class="card-title">By category</h4><div style="height:240px"><canvas id="e-cat"></canvas></div></div></div></div>
      </div>
      <div class="row">
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Equipment cost by project (posted)</h4>${simpleTable(["Project", "Cost"], d.perProjectCost.map((x) => [G.esc(x.project), money(x.cost)]))}</div></div></div></div>
        <div class="col-xl-6"><div class="card"><div class="card-body"><h4 class="card-title">Maintenance by type</h4>${simpleTable(["Type", "Count", "Cost"], d.maintByType.map((x) => [x.type, x.count, money(x.cost)]))}</div></div></div></div>
      </div>`;
    chart(container.querySelector("#e-status"), doughnut(d.statusMix.map((x) => x.status), d.statusMix.map((x) => x.count)));
    chart(container.querySelector("#e-cat"), { type: "bar", data: { labels: d.byCategory.map((x) => x.category), datasets: [{ label: "Count", backgroundColor: COL.primary, data: d.byCategory.map((x) => x.count) }] }, options: moneyAxis });
    return true;
  };

  // ── Maintenance centre (KPIs + preventive-service schedule + charts + the full orders list) ──
  G.renderMaintenance = async function (cfg, container, ctx) {
    while (exCharts.length) { try { exCharts.pop().destroy(); } catch (e) { /* */ } }
    container.innerHTML = `<div class="form-head mb-4 d-flex justify-content-between align-items-center flex-wrap">
        <div><h2 class="text-black font-w600 mb-1">Maintenance</h2><p class="mb-0">Service schedule, orders &amp; cost · G&amp;R Enterprise</p></div>
        <button class="btn btn-sm btn-outline-primary" id="m-refresh"><i class="fa fa-rotate me-1"></i>Refresh</button>
      </div><div id="dash2"><div class="text-center py-5 text-muted">Loading…</div></div>`;
    container.querySelector("#m-refresh").onclick = () => G.renderMaintenance(cfg, container, ctx);
    const body = container.querySelector("#dash2");
    let d; try { d = await ctx.api("/maintenance-orders/overview"); } catch (e) { body.innerHTML = errBox(e); return; }

    const win = d.dueWindowDays || 30;
    const dueBadge = (days) => {
      const c = days < 0 ? COL.danger : days <= win ? COL.warn : COL.grey;
      const txt = days < 0 ? Math.abs(days) + "d overdue" : "in " + days + "d";
      return `<span class="badge" style="background:${c};color:#fff;padding:5px 9px;border-radius:10px;font-size:11px;">${txt}</span>`;
    };
    const schedRows = d.schedule.map((s) => `<tr>
        <td class="fw-bold">${G.esc(s.equipment)}</td>
        <td>${G.esc(s.type)}</td>
        <td>${String(s.lastServiceDate).slice(0, 10)}</td>
        <td class="${s.daysUntil < 0 ? "text-danger fw-bold" : s.daysUntil <= win ? "text-warning fw-bold" : ""}">${String(s.nextServiceDate).slice(0, 10)}</td>
        <td class="text-end">${dueBadge(s.daysUntil)}</td>
      </tr>`).join("") || `<tr><td colspan="5" class="text-center text-muted py-3">No services scheduled yet. Set a “Next service date” on an approved maintenance order and it will appear here.</td></tr>`;

    body.innerHTML = `
      <div class="row">
        ${kpi(d.totalOrders, "Total orders", "fa-clipboard-list", "navy")}
        ${kpi(d.pendingApproval, "Pending approval", "fa-hourglass-half", "blue", d.pendingApproval > 0 ? "text-primary" : "text-black")}
        ${kpi(d.dueSoon, "Due soon (≤" + win + "d)", "fa-clock", "amber", d.dueSoon > 0 ? "text-warning" : "text-success")}
        ${kpi(d.overdue, "Overdue", "fa-triangle-exclamation", "amber", d.overdue > 0 ? "text-danger" : "text-success")}
        ${kpi(money(d.costThisMonth), "Cost this month", "fa-money-bill-wave", "slate")}
        ${kpi(money(d.costYtd), "Cost YTD", "fa-coins", "slate")}
      </div>
      <div class="row">
        <div class="col-xl-8"><div class="card"><div class="card-body">
          <h4 class="card-title">Service schedule <small class="text-muted fw-normal">— soonest due first</small></h4>
          <div class="table-responsive"><table class="table table-sm table-hover verticle-middle">
            <thead><tr><th>Equipment</th><th>Type</th><th>Last service</th><th>Next due</th><th class="text-end">When</th></tr></thead>
            <tbody>${schedRows}</tbody></table></div>
        </div></div></div>
        <div class="col-xl-4"><div class="card"><div class="card-body">
          <h4 class="card-title">Orders by type</h4><div style="height:210px"><canvas id="m-type"></canvas></div>
          <div class="mt-3">${simpleTable(["Type", "Count", "Cost"], d.byType.map((x) => [x.type, x.count, money(x.cost)]))}</div>
        </div></div></div>
      </div>
      <div class="row">
        <div class="col-xl-12"><div class="card"><div class="card-body">
          <h4 class="card-title">Maintenance cost — last 6 months</h4><div style="height:220px"><canvas id="m-cost"></canvas></div>
        </div></div></div>
      </div>
      <div class="row"><div class="col-xl-12"><div id="maint-list"></div></div></div>`;

    chart(container.querySelector("#m-type"), doughnut(d.byType.map((x) => x.type), d.byType.map((x) => x.count)));
    chart(container.querySelector("#m-cost"), { type: "bar", data: { labels: d.costByMonth.map((x) => x.period), datasets: [{ label: "Cost", backgroundColor: COL.primary, data: d.costByMonth.map((x) => x.cost) }] }, options: moneyAxis });

    // Embed the full Maintenance Orders list (create/edit/submit/approve/reject + filters + export) beneath the dashboard.
    const listCfg = Object.assign({}, cfg); delete listCfg.custom;
    if (G.renderList) G.renderList(listCfg, container.querySelector("#maint-list"), ctx);
    return true;
  };

  // ── Reporting Center (BI R1): categorized catalog → filters → linked, drillable tables ──
  const STATUSES = ["Draft", "Submitted", "UnderReview", "Approved", "Rejected", "Returned", "Cancelled"];
  const isNumericKind = (k) => k === "Money" || k === "Number" || k === "Percent";
  function fmtCell(v, kind) {
    if (v == null || v === "") return "";
    if (kind === "Money") return money(v);
    if (kind === "Number") return G.fmtNum(v);
    if (kind === "Percent") return G.fmtNum(v) + "%";
    if (kind === "Date") return String(v).slice(0, 10);
    return G.esc(v);
  }
  const CAT_META = {
    Executive:   { icon: "fa-chart-line",          desc: "Company-wide financial health at a glance" },
    Projects:    { icon: "fa-building",            desc: "Budgets, costs and transactions per project" },
    Sales:       { icon: "fa-file-signature",      desc: "Quotations, margins and estimate accuracy" },
    Finance:     { icon: "fa-file-invoice-dollar", desc: "Client invoices, receivables, expenses, revenue and cash flow" },
    Procurement: { icon: "fa-cart-shopping",       desc: "Orders, vendor invoices, sourcing and vendor performance" },
    Custody:     { icon: "fa-wallet",              desc: "Entrusted money: who holds it, what was spent, running balances" },
    Equipment:   { icon: "fa-truck",               desc: "Utilization, fuel, maintenance and per-project equipment cost" },
    Governance:  { icon: "fa-user-shield",         desc: "Approval speed, user activity and the audit trail" },
  };

  G.renderReports = async function (cfg, container, ctx) {
    container.innerHTML = `
      <div class="form-head mb-3"><h2 class="text-black font-w600 mb-1">Reporting Center</h2><p class="mb-0">Every number opens its breakdown — pick a category, then click rows and document numbers.</p></div>
      <div id="rc-body"><div class="text-center py-4 text-muted">Loading reports…</div></div>`;
    const shell = container.querySelector("#rc-body");

    let cat = [], projects = [];
    try {
      const [c, p] = await Promise.all([
        ctx.api("/reports").then((r) => r.data || []),
        ctx.api("/projects").then((r) => r.data || r || []).catch(() => []),
      ]);
      cat = c; projects = p;
    } catch (e) { shell.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; return true; }
    if (!cat.length) { shell.innerHTML = `<div class="alert alert-warning">No reports available.</div>`; return true; }

    // ── Home: category cards, each listing its reports with plain-language descriptions ──
    function home() {
      const groups = [];
      cat.forEach((c) => { if (!groups.includes(c.group)) groups.push(c.group); });
      shell.innerHTML = `<div class="row">` + groups.map((g) => {
        const meta = CAT_META[g] || { icon: "fa-file-alt", desc: "" };
        const reps = cat.filter((c) => c.group === g);
        return `<div class="col-xl-6">
          <div class="card"><div class="card-body pb-2">
            <div class="d-flex align-items-center mb-2">
              <span class="me-2 d-inline-flex align-items-center justify-content-center rounded" style="width:38px;height:38px;background:rgba(46,123,246,.1)"><i class="fa ${meta.icon} text-primary"></i></span>
              <div><h4 class="card-title mb-0">${G.esc(g)}</h4><small class="text-muted">${G.esc(meta.desc)}</small></div>
              <span class="badge light badge-primary ms-auto">${reps.length}</span>
            </div>
            <div class="list-group list-group-flush">` +
          reps.map((r) => `<a href="javascript:void(0)" class="list-group-item list-group-item-action px-0 py-2" data-rep="${r.key}">
                <div class="d-flex align-items-center"><b>${G.esc(r.title)}</b>${r.drill ? `<span class="badge light badge-info ms-2" title="Rows open a deeper report">drill-down</span>` : ""}<i class="fa fa-chevron-right ms-auto text-muted"></i></div>
                <small class="text-muted">${G.esc(r.description || "")}</small>
              </a>`).join("") +
          `</div></div></div></div>`;
      }).join("") + `</div>`;
      shell.querySelectorAll("[data-rep]").forEach((a) => { a.onclick = () => open(a.getAttribute("data-rep"), {}, []); });
    }

    // ── Run view: filters + saved presets + summary chips + linked/drillable table + exports ──
    // init = { projectId?, status?, from?, to?, fixed?: {param, value, label} } — fixed carries a drill key
    // that has no visible filter control (e.g. refId = one cost code). stack = breadcrumb of parent views.
    async function open(key, init, stack) {
      const def = cat.find((c) => c.key === key);
      if (!def) return home();
      init = init || {};
      const f = def.filters || [];
      const drill = def.drill || null;

      // data-rnav, NOT data-nav: the dashboards install a document-level [data-nav] click delegate
      // that rewrites location.hash — reusing that attribute here would hijack the breadcrumb.
      const crumbs = [`<a href="javascript:void(0)" data-rnav="home"><i class="fa fa-table-list me-1"></i>Reports</a>`]
        .concat(stack.map((s, i) => `<a href="javascript:void(0)" data-rnav="${i}">${G.esc(s.title)}</a>`))
        .concat([`<span class="text-muted">${G.esc(def.title)}</span>`])
        .join(` <i class="fa fa-angle-right mx-1 text-muted"></i> `);

      shell.innerHTML = `
        <div class="mb-2">${crumbs}</div>
        <div class="card"><div class="card-body pb-3">
          <div class="d-flex align-items-start flex-wrap">
            <div class="me-3"><h4 class="card-title mb-0">${G.esc(def.title)}</h4><small class="text-muted">${G.esc(def.description || "")}</small></div>
            <div class="ms-auto d-flex flex-wrap align-items-center" id="rc-presets"></div>
          </div>
          ${init.fixed ? `<div class="mt-2"><span class="badge light badge-info" style="font-size:12px"><i class="fa fa-filter me-1"></i>${G.esc(init.fixed.label)}</span></div>` : ""}
          <div class="row g-2 align-items-end mt-1" id="rc-filters"></div>
          <div class="mt-3 d-flex flex-wrap align-items-center">
            <button class="btn btn-primary btn-sm" id="rc-run"><i class="fa fa-play me-1"></i>Run</button>
            <div class="ms-3" id="rc-group"></div>
            <div class="ms-auto">
              <button class="btn btn-outline-success btn-sm" id="rc-xlsx"><i class="fa fa-file-excel me-1"></i>Excel</button>
              <button class="btn btn-outline-danger btn-sm ms-1" id="rc-pdf"><i class="fa fa-file-pdf me-1"></i>PDF</button>
              <button class="btn btn-outline-primary btn-sm ms-1" id="rc-csv"><i class="fa fa-file-csv me-1"></i>CSV</button>
              <button class="btn btn-outline-secondary btn-sm ms-1" id="rc-print"><i class="fa fa-print me-1"></i>Print</button>
            </div>
          </div>
        </div></div>
        <div id="rc-sum" class="mt-3"></div>
        <div id="rc-out" class="mt-2"></div>`;

      shell.querySelectorAll("[data-rnav]").forEach((a) => {
        a.onclick = () => {
          const nav = a.getAttribute("data-rnav");
          if (nav === "home") return home();
          const s = stack[Number(nav)];
          open(s.key, s.init, stack.slice(0, Number(nav)));
        };
      });

      const fl = shell.querySelector("#rc-filters");
      let h = "";
      if (f.includes("project")) h += `<div class="col-md-4"><label class="form-label mb-1">Project</label>
        <select id="rc-proj" class="form-control form-control-sm"><option value="">All (my projects)</option>${projects.map((p) => `<option value="${p.id}"${String(p.id) === String(init.projectId || "") ? " selected" : ""}>${G.esc((p.projectNo || "") + " · " + (p.name || ""))}</option>`).join("")}</select></div>`;
      if (f.includes("status")) h += `<div class="col-md-3"><label class="form-label mb-1">Status</label>
        <select id="rc-status" class="form-control form-control-sm"><option value="">All</option>${STATUSES.map((s) => `<option${s === init.status ? " selected" : ""}>${s}</option>`).join("")}</select></div>`;
      if (f.includes("dateRange")) h += `<div class="col-md-2"><label class="form-label mb-1">From</label><input type="date" id="rc-from" class="form-control form-control-sm" value="${G.esc(init.from || "")}"></div>
        <div class="col-md-2"><label class="form-label mb-1">To</label><input type="date" id="rc-to" class="form-control form-control-sm" value="${G.esc(init.to || "")}"></div>`;
      fl.innerHTML = h;

      function filterState() {
        const st = {};
        const proj = fl.querySelector("#rc-proj"); if (proj && proj.value) st.projectId = proj.value;
        const s = fl.querySelector("#rc-status"); if (s && s.value) st.status = s.value;
        const from = fl.querySelector("#rc-from"); if (from && from.value) st.from = from.value;
        const to = fl.querySelector("#rc-to"); if (to && to.value) st.to = to.value;
        return st;
      }
      function setFilters(st) {
        const proj = fl.querySelector("#rc-proj"); if (proj) proj.value = st.projectId || "";
        const s = fl.querySelector("#rc-status"); if (s) s.value = st.status || "";
        const from = fl.querySelector("#rc-from"); if (from) from.value = st.from || "";
        const to = fl.querySelector("#rc-to"); if (to) to.value = st.to || "";
      }
      function params() {
        const p = new URLSearchParams(), st = filterState();
        Object.keys(st).forEach((k) => p.set(k, st[k]));
        if (init.fixed) p.set(init.fixed.param, init.fixed.value);
        return p.toString();
      }

      // ── Saved filters: same pill UX as the list pages, scoped per report ──
      const presetHost = shell.querySelector("#rc-presets");
      const slug = "report:" + key;
      async function loadPresets() {
        let presets = [];
        try { presets = (await ctx.api(`/list-presets?slug=${encodeURIComponent(slug)}`)).data || []; } catch { presets = []; }
        presetHost.innerHTML = presets.map((p, i) => `<span class="badge rounded-pill ${p.isFavorite ? "bg-warning text-dark" : "bg-light text-dark"} border d-inline-flex align-items-center me-1 mb-1" style="font-size:12px;font-weight:500;padding:6px 10px;" data-pidx="${i}">
            <span data-apply style="cursor:pointer;">${G.esc(p.name)}</span>
            <i class="fa fa-times ms-1" data-del title="Delete" style="cursor:pointer;opacity:.5;"></i>
          </span>`).join("") +
          `<button class="btn btn-outline-primary btn-xs mb-1" id="rc-save-preset" title="Save the current filters as a preset" style="font-size:12px;padding:3px 8px;"><i class="fa fa-save me-1"></i>Save filters</button>`;
        presetHost.querySelectorAll("[data-pidx]").forEach((el) => {
          const p = presets[+el.dataset.pidx];
          el.querySelector("[data-apply]").onclick = () => { let st = {}; try { st = JSON.parse(p.filtersJson) || {}; } catch {} setFilters(st); run(); };
          el.querySelector("[data-del]").onclick = async (e) => {
            e.stopPropagation();
            if (!confirm(`Delete the "${p.name}" preset?`)) return;
            try { await ctx.api(`/list-presets/${p.id}`, { method: "DELETE" }); loadPresets(); } catch (er) { G.toast(er.message, true); }
          };
        });
        presetHost.querySelector("#rc-save-preset").onclick = async () => {
          const st = filterState();
          if (!Object.keys(st).length) { G.toast("Set one or more filters first, then save them.", true); return; }
          const name = prompt("Name this filter set:");
          if (!name || !name.trim()) return;
          try { await ctx.api("/list-presets", { method: "POST", body: { slug, name: name.trim(), filtersJson: JSON.stringify(st), isFavorite: false } }); G.toast("Filters saved."); loadPresets(); }
          catch (er) { G.toast(er.message, true); }
        };
      }
      loadPresets();

      let last = null, groupReady = false;

      function renderGroupControl(res) {
        const host = shell.querySelector("#rc-group");
        const opts = res.columns.filter((c) => c.kind === "Text").map((c) => `<option value="${c.key}">${G.esc(c.label)}</option>`).join("");
        if (!opts) { host.innerHTML = ""; return; }
        host.innerHTML = `<div class="d-inline-flex align-items-center"><label class="form-label mb-0 me-1 small text-muted">Group by</label>
          <select id="rc-groupby" class="form-control form-control-sm" style="width:auto"><option value="">None</option>${opts}</select></div>`;
        host.querySelector("#rc-groupby").onchange = () => { if (last) renderTable(last); };
      }

      function renderTable(res) {
        last = res;
        const out = shell.querySelector("#rc-out"), sum = shell.querySelector("#rc-sum");
        if (!res.rows.length) {
          sum.innerHTML = "";
          out.innerHTML = `<div class="card"><div class="card-body"><h4 class="card-title">${G.esc(res.title)}</h4><p class="text-muted mb-0">No data for the selected filters.</p></div></div>`;
          return;
        }
        const all = res.columns;
        const vis = []; all.forEach((c, i) => { if (c.kind !== "Hidden") vis.push(i); });
        const colIdx = {}; all.forEach((c, i) => { colIdx[c.key] = i; });
        const span = vis.length + (drill ? 1 : 0);

        // Summary chips: row count + each money column's total.
        const chips = [`<b>${res.total}</b>&nbsp;row(s)`];
        vis.forEach((i) => {
          const c = all[i];
          if (c.kind === "Money" && !c.noTotal) { let s = 0; res.rows.forEach((r) => { const n = Number(r[i]); if (!isNaN(n)) s += n; }); chips.push(`${G.esc(c.label)}:&nbsp;<b>${money(s)}</b>`); }
        });
        sum.innerHTML = chips.slice(0, 7).map((c) => `<span class="badge bg-light text-dark border me-2 mb-1" style="font-size:12.5px;padding:7px 10px;">${c}</span>`).join("");

        const cell = (r, i) => {
          const c = all[i]; let v = fmtCell(r[i], c.kind);
          if (c.linkSlug && v !== "") {
            if (c.linkSlug === "@") {
              // Per-row link: the hidden "{key}Link" cell carries "slug/id" (rows can point at different modules).
              const href = r[colIdx[c.key + "Link"]];
              if (href) v = `<a href="#${G.esc(href)}">${v}</a>`;
            } else {
              const id = r[colIdx[c.key + "Id"]];
              if (id != null) v = `<a href="#${c.linkSlug}/${id}">${v}</a>`;
            }
          }
          return `<td class="${isNumericKind(c.kind) ? "text-end" : ""}">${v}</td>`;
        };
        const drillCell = (r, ri) => drill ? `<td class="text-end"><button class="btn btn-outline-info btn-xs" style="padding:2px 8px;" data-drill="${ri}" title="Open this row's breakdown"><i class="fa fa-search-plus"></i></button></td>` : "";
        const dataRow = (r, ri) => `<tr>${vis.map((i) => cell(r, i)).join("")}${drillCell(r, ri)}</tr>`;

        const gbSel = shell.querySelector("#rc-groupby");
        const gkey = gbSel && gbSel.value ? gbSel.value : "";
        let bodyHtml = "";
        if (!gkey || colIdx[gkey] == null) {
          bodyHtml = res.rows.map((r, ri) => dataRow(r, ri)).join("");
        } else {
          const gi = colIdx[gkey];
          const groups = new Map();
          res.rows.forEach((r, ri) => {
            const k = r[gi] == null || r[gi] === "" ? "—" : String(r[gi]);
            if (!groups.has(k)) groups.set(k, []);
            groups.get(k).push(ri);
          });
          Array.from(groups.keys()).sort((a, b) => a.localeCompare(b)).forEach((k) => {
            const idxs = groups.get(k);
            bodyHtml += `<tr class="table-active"><td colspan="${span}" class="fw-bold">${G.esc(k)} <span class="text-muted fw-normal">— ${idxs.length} row(s)</span></td></tr>`;
            idxs.forEach((ri) => { bodyHtml += dataRow(res.rows[ri], ri); });
            bodyHtml += `<tr class="fw-bold" style="background:rgba(46,123,246,.06)">` + vis.map((i, vi) => {
              const c = all[i];
              if (c.kind === "Money" || c.kind === "Number") {
                let s = 0; idxs.forEach((ri) => { const n = Number(res.rows[ri][i]); if (!isNaN(n)) s += n; });
                return `<td class="text-end">${c.kind === "Money" ? money(s) : G.fmtNum(s)}</td>`;
              }
              return `<td>${vi === 0 ? "Subtotal" : ""}</td>`;
            }).join("") + (drill ? "<td></td>" : "") + `</tr>`;
          });
        }

        const totals = vis.map((i, vi) => {
          const c = all[i];
          if ((c.kind === "Money" || c.kind === "Number") && !c.noTotal) {
            let s = 0; res.rows.forEach((r) => { const n = Number(r[i]); if (!isNaN(n)) s += n; });
            return `<td class="text-end fw-bold">${c.kind === "Money" ? money(s) : G.fmtNum(s)}</td>`;
          }
          return `<td class="fw-bold">${vi === 0 ? "TOTAL" : ""}</td>`;
        }).join("") + (drill ? "<td></td>" : "");

        const thead = vis.map((i) => `<th class="${isNumericKind(all[i].kind) ? "text-end" : ""}">${G.esc(all[i].label)}</th>`).join("") + (drill ? `<th style="width:46px"></th>` : "");
        const note = res.truncated ? `<span class="text-warning ms-2">Showing first ${res.rows.length} of ${res.total} — download Excel for all rows.</span>` : "";
        out.innerHTML = `<div class="card"><div class="card-body">
          <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">${G.esc(res.title)}</h4><small class="text-muted">${res.total} row(s)${note}</small></div>
          <div class="table-responsive"><table class="table table-hover table-sm verticle-middle">
            <thead><tr>${thead}</tr></thead><tbody>${bodyHtml}</tbody><tfoot><tr>${totals}</tr></tfoot></table></div>
        </div></div>`;

        if (drill) out.querySelectorAll("[data-drill]").forEach((b) => {
          b.onclick = () => {
            const r = res.rows[Number(b.getAttribute("data-drill"))];
            const val = r[colIdx[drill.fromCol]];
            if (val == null) { G.toast("This row has nothing to drill into."); return; }
            const labelKey = drill.fromCol.replace(/Id$/, "");
            const labelIdx = colIdx[labelKey];
            const st = filterState();
            const next = { status: st.status, from: st.from, to: st.to };
            if (drill.param === "projectId") next.projectId = val;
            else {
              // Carry the row's own project (if present) so the child shows exactly this row's slice.
              const rowProj = colIdx.projectNoId != null ? r[colIdx.projectNoId] : null;
              next.projectId = rowProj != null ? rowProj : st.projectId;
              next.fixed = { param: drill.param, value: val, label: (labelIdx != null ? all[labelIdx].label + ": " + r[labelIdx] : "Filtered") };
            }
            open(drill.report, next, stack.concat([{ key, init, title: def.title }]));
          };
        });
      }

      async function run() {
        const out = shell.querySelector("#rc-out");
        out.innerHTML = `<div class="text-center py-4 text-muted">Loading…</div>`;
        try {
          const qs = params();
          const res = await ctx.api("/reports/" + key + (qs ? "?" + qs : ""));
          if (!groupReady) { renderGroupControl(res); groupReady = true; }
          renderTable(res);
        } catch (e) { out.innerHTML = `<div class="alert alert-danger">${G.esc(e.message)}</div>`; }
      }

      shell.querySelector("#rc-run").onclick = run;
      shell.querySelector("#rc-xlsx").onclick = () => G.downloadReport(key, params(), "xlsx");
      shell.querySelector("#rc-pdf").onclick = () => G.downloadReport(key, params(), "pdf");
      shell.querySelector("#rc-csv").onclick = () => {
        if (!last || !last.rows.length) return G.toast("Run the report first");
        const all = last.columns, vis = []; all.forEach((c, i) => { if (c.kind !== "Hidden") vis.push(i); });
        G.exportCsv(last.key + ".csv", vis.map((i) => all[i].label),
          last.rows.map((r) => vis.map((i) => (all[i].kind === "Date" && r[i]) ? String(r[i]).slice(0, 10) : (r[i] == null ? "" : r[i]))));
      };
      shell.querySelector("#rc-print").onclick = () => {
        if (!last || !last.rows.length) return G.toast("Run the report first");
        const all = last.columns, vis = []; all.forEach((c, i) => { if (c.kind !== "Hidden") vis.push(i); });
        const thead = vis.map((i) => `<th class="${isNumericKind(all[i].kind) ? "r" : ""}">${G.esc(all[i].label)}</th>`).join("");
        const body = last.rows.map((r) => `<tr>${vis.map((i) => `<td class="${isNumericKind(all[i].kind) ? "r" : ""}">${fmtCell(r[i], all[i].kind)}</td>`).join("")}</tr>`).join("");
        G.printHtml(last.title, `<table><thead><tr>${thead}</tr></thead><tbody>${body}</tbody></table>`);
      };

      run();
    }

    // Deep link (#reports/{key}) — dashboard KPI tiles land straight on their matching report.
    if (ctx && ctx.deepId && cat.some((c) => c.key === ctx.deepId)) open(ctx.deepId, {}, []);
    else home();
    return true;
  };

  // Download a report as a branded file (token-auth fetch → blob → save). fmt: "xlsx" (default) or "pdf".
  G.downloadReport = async function (key, qs, fmt) {
    fmt = fmt || "xlsx";
    try {
      const res = await fetch("/api/v1/reports/" + key + "/" + fmt + (qs ? "?" + qs : ""),
        { headers: { Authorization: "Bearer " + localStorage.getItem("grc.token") } });
      if (!res.ok) { G.toast("Export failed (" + res.status + ")", true); return; }
      const cd = res.headers.get("Content-Disposition") || "";
      const m = /filename=([^;]+)/.exec(cd);
      const name = (m && m[1].trim().replace(/["']/g, "")) || key + "." + fmt;
      const url = URL.createObjectURL(await res.blob());
      const a = document.createElement("a"); a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) { G.toast(e.message, true); }
  };
})();
