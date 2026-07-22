// ═══════════════════════ RFQ WORKSPACE (V2) ═══════════════════════
// One page for the whole sourcing lifecycle — replaces the scattered row-action modals.
// Route: "#rfqs/{id}" (the RFQs list stays generic; crud.js dispatches here via custom "rfqWorkspace").
// Status ribbon · deep-link chips (BOQ/Project/Vendor/PO) · tabs: Scope / Vendors & Quotes /
// Comparison & Award / Clarifications / Activity · actions reuse crud.js's polished input modals.
(function () {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const T = (s) => (G.t ? G.t(s) : s);
  const esc = (s) => G.esc(s == null ? "" : s);
  const num = (n) => G.fmtNum(n == null ? 0 : n);
  const dt = (s) => (s ? String(s).replace("T", " ").slice(0, 16) : "—");

  // ═══════════ GUIDED MODE — the plain-language RFQ wizard ═══════════
  // For non-technical staff: four simple questions, one per step. No "modes", no cost-code jargon,
  // no manual re-entry — every mapping (BOQ links, cost codes, tender vs project) happens automatically.
  G.rfqWizard = async function (ctx, reload) {
    let sources = { projects: [], boqs: [] }, vendors = [];
    try {
      const [p, b, v] = await Promise.all([
        ctx.api("/projects?pageSize=200").then((r) => r.data || []).catch(() => []),
        ctx.api("/boqs?pageSize=200").then((r) => (r.data || []).filter((x) => x.status === "Approved")).catch(() => []),
        ctx.api("/vendors?pageSize=200").then((r) => (r.data || []).filter((x) => x.isActive !== false)).catch(() => []),
      ]);
      sources = { projects: p, boqs: b }; vendors = v;
    } catch (e) { return G.toastMsg(e.message, true); }

    const state = { step: 1, projectId: null, boqId: null, items: [], picked: {}, vendorIds: [], dueDate: "", ccs: [] };
    const m = G.modalDlg(T("New price request (RFQ)"), `<div id="wiz"></div>`, "modal-lg", { static: true });
    const save = m.find("#crud-save"); if (save) save.style.display = "none";
    const wiz = m.find("#wiz");

    const stepDots = () => `<div class="d-flex align-items-center mb-3" style="gap:8px;">
      ${[1, 2, 3, 4].map((i) => `<span class="badge ${i === state.step ? "bg-primary text-white" : i < state.step ? "bg-success text-white" : "badge-light"}" style="border-radius:12px;">${i}</span>
      <span class="fs-12 ${i === state.step ? "fw-bold" : "text-muted"}">${[T("What is it for?"), T("Which items?"), T("Which vendors?"), T("Check & send")][i - 1]}</span>
      ${i < 4 ? '<i class="fa fa-angle-right text-muted"></i>' : ""}`).join("")}</div>`;
    const nav = (backOk, nextLabel) => `<div class="d-flex justify-content-between mt-3">
      <button type="button" id="wz-back" class="btn btn-light btn-sm" ${backOk ? "" : "disabled"}>${T("Back")}</button>
      <button type="button" id="wz-next" class="btn btn-primary btn-sm">${nextLabel}</button></div>`;

    async function render() {
      if (state.step === 1) {
        const pOpts = sources.projects.map((p) => `<option value="p${p.id}">${esc((p.projectNo || "") + " · " + (p.name || ""))}</option>`).join("");
        const bOpts = sources.boqs.map((b) => `<option value="b${b.id}">${esc(b.boqNo + (b.clientName ? " · " + b.clientName : ""))}</option>`).join("");
        wiz.innerHTML = stepDots() + `
          <p class="mb-2">${T("What do you need vendor prices for?")}</p>
          <select id="wz-src" class="form-control">
            <option value="">${T("— choose —")}</option>
            ${pOpts ? `<optgroup label="${T("A project we are building (buy materials)")}">${pOpts}</optgroup>` : ""}
            ${bOpts ? `<optgroup label="${T("A tender we are pricing (before quoting the client)")}">${bOpts}</optgroup>` : ""}
          </select>
          <small class="text-muted d-block mt-2">${T("Pick a project to buy for it, or an approved BOQ to collect prices before you quote the client. That's the only decision you need to make — everything else is automatic.")}</small>
          ${nav(false, T("Next"))}`;
        const cur = state.projectId ? "p" + state.projectId : state.boqId ? "b" + state.boqId : "";
        if (cur) wiz.querySelector("#wz-src").value = cur;
        wiz.querySelector("#wz-next").onclick = async () => {
          const v = wiz.querySelector("#wz-src").value;
          if (!v) return G.toastMsg(T("Please choose what this request is for."), true);
          state.projectId = v[0] === "p" ? Number(v.slice(1)) : null;
          state.boqId = v[0] === "b" ? Number(v.slice(1)) : null;
          // Load the BOQ items + (for a project) its cost codes — mapping handled silently.
          const qs = state.projectId ? `projectId=${state.projectId}` : `boqId=${state.boqId}`;
          try {
            const res = await ctx.api(`/rfqs/boq-items?${qs}`);
            state.items = res.data || []; state.boqNo = res.boqNo;
            state.picked = {}; state.items.forEach((it, i) => state.picked[i] = { on: true, qty: it.quantity });
          } catch (e) { state.items = []; }
          if (state.projectId) { try { state.ccs = ((await ctx.api(`/cost-codes?projectId=${state.projectId}`)).data || []).filter((c) => c.projectId === state.projectId || c.isTemplate); } catch (e) { state.ccs = []; } }
          state.step = 2; render();
        };
      }
      if (state.step === 2) {
        const hasBoq = state.items.length > 0;
        wiz.innerHTML = stepDots() + `
          ${hasBoq ? `<p class="mb-2">${T("These items come from the approved BOQ")} <b>${esc(state.boqNo || "")}</b>. ${T("Untick what you don't need; change quantities if needed.")}</p>
          <div class="table-responsive" style="max-height:300px;overflow:auto;"><table class="table table-sm table-bordered mb-1">
            <thead class="table-light"><tr><th style="width:36px;"><input type="checkbox" id="wz-all" checked></th><th>${T("Item")}</th><th style="width:120px;">${T("Qty")}</th><th>${T("Unit")}</th></tr></thead>
            <tbody>${state.items.map((it, i) => `<tr>
              <td><input type="checkbox" class="wz-ck" data-i="${i}" ${state.picked[i] && state.picked[i].on ? "checked" : ""}></td>
              <td>${esc(it.description)}</td>
              <td><input type="number" step="0.001" class="form-control form-control-sm" data-q="${i}" value="${state.picked[i] ? state.picked[i].qty : it.quantity}"></td>
              <td>${esc(it.unit || "")}</td></tr>`).join("")}</tbody></table></div>`
          : `<p class="mb-2">${T("No approved BOQ items found for this choice — type what you need:")}</p>
          <div id="wz-manual"></div><button type="button" id="wz-addrow" class="btn btn-sm btn-outline-primary">${T("Add item")}</button>`}
          ${nav(true, T("Next"))}`;
        if (hasBoq) {
          wiz.querySelector("#wz-all").onchange = (e) => wiz.querySelectorAll(".wz-ck").forEach((c) => { c.checked = e.target.checked; });
        } else {
          const host = wiz.querySelector("#wz-manual");
          const addRow = (d, q, u) => { const div = document.createElement("div"); div.className = "d-flex mb-2"; div.style.gap = "6px";
            div.innerHTML = `<input class="form-control form-control-sm wz-md" placeholder="${T("Item description")}" value="${esc(d || "")}">
              <input type="number" class="form-control form-control-sm wz-mq" style="max-width:110px" placeholder="${T("Qty")}" value="${q || ""}">
              <input class="form-control form-control-sm wz-mu" style="max-width:90px" placeholder="${T("Unit")}" value="${esc(u || "")}">`;
            host.appendChild(div); };
          (state.manual || [{}]).forEach((r) => addRow(r.d, r.q, r.u));
          wiz.querySelector("#wz-addrow").onclick = () => addRow();
        }
        wiz.querySelector("#wz-back").onclick = () => { state.step = 1; render(); };
        wiz.querySelector("#wz-next").onclick = () => {
          if (state.items.length) {
            wiz.querySelectorAll(".wz-ck").forEach((c) => { const i = Number(c.dataset.i); state.picked[i] = { on: c.checked, qty: +wiz.querySelector(`[data-q="${i}"]`).value || state.items[i].quantity }; });
            if (!Object.values(state.picked).some((p) => p.on)) return G.toastMsg(T("Tick at least one item."), true);
          } else {
            state.manual = [...wiz.querySelectorAll("#wz-manual > div")].map((d) => ({ d: d.querySelector(".wz-md").value.trim(), q: +d.querySelector(".wz-mq").value || 0, u: d.querySelector(".wz-mu").value.trim() })).filter((r) => r.d);
            if (!state.manual.length) return G.toastMsg(T("Add at least one item."), true);
          }
          state.step = 3; render();
        };
      }
      if (state.step === 3) {
        wiz.innerHTML = stepDots() + `
          <p class="mb-2">${T("Which vendors should we ask for prices?")}</p>
          ${vendors.length ? `<div class="grc-checklist" style="max-height:240px;overflow:auto;">
            ${vendors.map((v) => `<label class="grc-check"><input type="checkbox" class="wz-v" value="${v.id}" ${state.vendorIds.includes(v.id) ? "checked" : ""}><span>${esc(v.name)}${v.category ? ` <span class="text-muted fs-12">· ${esc(v.category)}</span>` : ""}</span></label>`).join("")}
          </div>` : `<div class="alert alert-warning py-2">${T("No vendors registered yet — add them under Procurement → Vendors first.")}</div>`}
          <div class="mt-2" style="max-width:240px;"><label class="form-label fs-12 mb-1">${T("We need their reply by")}</label>
          <input type="date" id="wz-due" class="form-control form-control-sm" value="${state.dueDate}"></div>
          ${nav(true, T("Next"))}`;
        wiz.querySelector("#wz-back").onclick = () => { state.step = 2; render(); };
        wiz.querySelector("#wz-next").onclick = () => {
          state.vendorIds = [...wiz.querySelectorAll(".wz-v:checked")].map((c) => Number(c.value));
          if (!state.vendorIds.length) return G.toastMsg(T("Tick at least one vendor."), true);
          state.dueDate = wiz.querySelector("#wz-due").value;
          state.step = 4; render();
        };
      }
      if (state.step === 4) {
        const nItems = state.items.length ? Object.values(state.picked).filter((p) => p.on).length : (state.manual || []).length;
        const vNames = vendors.filter((v) => state.vendorIds.includes(v.id)).map((v) => v.name);
        const srcLabel = state.projectId
          ? (sources.projects.find((p) => p.id === state.projectId) || {}).name
          : T("Tender") + " " + (state.boqNo || "");
        wiz.innerHTML = stepDots() + `
          <div class="card"><div class="card-body">
            <p class="mb-1"><b>${T("For")}:</b> ${esc(srcLabel || "")}</p>
            <p class="mb-1"><b>${T("Items")}:</b> ${nItems}</p>
            <p class="mb-1"><b>${T("Vendors")}:</b> ${esc(vNames.join("، "))}</p>
            <p class="mb-0"><b>${T("Reply needed by")}:</b> ${state.dueDate || "—"}</p>
          </div></div>
          <p class="text-muted fs-12 mt-2 mb-0">${T("Clicking Send creates the request and marks it as issued to these vendors. You can then record each vendor's prices as they reply.")}</p>
          ${nav(true, '<i class="fa fa-paper-plane me-1"></i>' + T("Create & send"))}`;
        wiz.querySelector("#wz-back").onclick = () => { state.step = 3; render(); };
        wiz.querySelector("#wz-next").onclick = async () => {
          const btn = wiz.querySelector("#wz-next"); btn.disabled = true;
          // Build lines with every mapping filled in silently: BOQ link, cost code (item's own, else the
          // project's first code so the issue gate never trips a non-technical user), estimate baseline.
          const defCc = state.ccs.length ? state.ccs[0].id : null;
          const lines = state.items.length
            ? state.items.map((it, i) => ({ it, p: state.picked[i] })).filter((x) => x.p && x.p.on)
                .map((x) => ({ boqLineId: x.it.boqLineId, itemId: x.it.itemId, description: x.it.description, quantity: x.p.qty, unit: x.it.unit,
                  costCodeId: state.projectId ? (x.it.costCodeId || defCc) : x.it.costCodeId, estimatedUnitCost: x.it.estimatedUnitCost }))
            : state.manual.map((r) => ({ description: r.d, quantity: r.q || 1, unit: r.u, costCodeId: state.projectId ? defCc : null }));
          try {
            const rfq = await ctx.api("/rfqs", { method: "POST", body: {
              projectId: state.projectId, boqId: state.boqId, priority: "Normal", dueDate: state.dueDate || null,
              vendorIds: state.vendorIds, lines } });
            await ctx.api(`/rfqs/${rfq.id}/submit`, { method: "POST" });
            G.toastMsg(T("Price request sent — record vendor prices as they reply."));
            m.close(); location.hash = "#rfqs/" + rfq.id;
          } catch (e) { G.toastMsg(e.message, true); btn.disabled = false; }
        };
      }
    }
    render();
  };

  G.renderRfqWorkspace = async function (cfg, container, ctx) {
    const id = ctx.deepId;
    container.innerHTML = `<div class="text-center py-5 text-muted">${T("Loading…")}</div>`;
    let rfq;
    try { rfq = await ctx.api(`/rfqs/${id}`); }
    catch (e) { container.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return true; }

    const state = { tab: "scope", rfq, cmp: null, clar: null };
    const reloadPage = () => G.renderRfqWorkspace(cfg, container, ctx);

    // ── lifecycle ribbon: where this RFQ stands, at a glance ──
    const stageOf = (r) => {
      if (r.status === "Approved") return 5;
      if (r.status === "UnderReview") return 4;
      if (r.status === "Submitted") return r.quotationCount > 0 ? 3 : 2;
      return 1; // Draft / Returned
    };
    const stages = [T("Draft"), T("Issued"), T("Collecting quotes"), T("Evaluation"), T("Awaiting award approval"), T("Awarded")];
    const cur = stageOf(rfq);
    const ribbon = stages.map((s, i) => {
      const n = i + 1 > 5 ? 5 : i;
      const on = i <= cur, active = i === cur;
      return `<div class="d-flex align-items-center" style="gap:6px;">
        <span class="badge ${active ? "bg-primary text-white" : on ? "bg-success text-white" : "badge-light"}" style="border-radius:12px;">${i + 1}</span>
        <span class="${active ? "fw-bold" : on ? "" : "text-muted"}" style="font-size:12.5px;">${s}</span>
        ${i < stages.length - 1 ? '<i class="fa fa-angle-right text-muted mx-1"></i>' : ""}</div>`;
    }).join("");

    // ── header chips: everything this RFQ touches is one click away ──
    const chip = (icon, label, hash) => hash
      ? `<a class="badge badge-light border me-1" style="font-size:12px;" href="${hash}"><i class="fa ${icon} me-1"></i>${esc(label)}</a>` : "";
    const rec = state.rec = null; // filled after comparison load (PO chip)
    const modeBadge = rfq.mode === "Tender"
      ? `<span class="badge bg-info text-white me-1">${T("Tender sourcing")}</span>`
      : `<span class="badge bg-secondary text-white me-1">${T("Project procurement")}</span>`;

    const canEdit = !ctx.user || ctx.user.isSuperAdmin || (ctx.user.permissions || []).includes("Procurement.Edit") || (ctx.user.permissions || []).includes("Procurement.FullControl");
    const editable = ["Draft", "Returned"].includes(rfq.status);

    container.innerHTML = `
      <div class="form-head mb-3 d-flex justify-content-between align-items-start flex-wrap" style="gap:10px;">
        <div>
          <h2 class="text-black font-w600 mb-1">${esc(rfq.rfqNo)} <span class="fs-14 text-muted">· ${T("Priority")}: ${T(rfq.priority)}</span></h2>
          <div class="mb-1">${modeBadge}
            ${chip("fa-file-lines", (T("BOQ") + " " + (rfq.boqNo || "")), rfq.boqId ? "#boq" : null)}
            ${chip("fa-folder-open", rfq.projectName || "", rfq.projectId ? "#projects/" + rfq.projectId : null)}
            <span id="rw-po-chip"></span>
          </div>
          <div class="text-muted fs-12">${T("Response due")}: ${rfq.dueDate ? String(rfq.dueDate).slice(0, 10) : "—"} · ${T("Required delivery")}: ${rfq.requiredDeliveryDate ? String(rfq.requiredDeliveryDate).slice(0, 10) : "—"}${rfq.awardedAtUtc ? " · " + T("Awarded") + ": " + dt(rfq.awardedAtUtc) : ""}</div>
        </div>
        <div class="text-end">
          <a href="#rfqs" class="btn btn-sm btn-outline-secondary me-1"><i class="fa fa-arrow-left me-1"></i>${T("All RFQs")}</a>
          ${editable && canEdit ? `<button id="rw-edit" class="btn btn-sm btn-outline-primary me-1"><i class="fa fa-pen me-1"></i>${T("Edit")}</button>
          <button id="rw-issue" class="btn btn-sm btn-primary"><i class="fa fa-paper-plane me-1"></i>${T("Issue to vendors")}</button>` : ""}
          <button id="rw-attach" class="btn btn-sm btn-outline-secondary ms-1"><i class="fa fa-paperclip me-1"></i>${T("Attachments")}</button>
        </div>
      </div>
      <div class="card mb-3"><div class="card-body py-2 d-flex flex-wrap align-items-center" style="gap:4px;">${ribbon}</div></div>
      <div id="rw-next"></div>
      <ul class="nav nav-tabs mb-3" id="rw-tabs" style="flex-wrap:wrap;">
        ${[["scope", T("Scope") + ` (${rfq.lineCount})`], ["vendors", T("Vendors & Quotes") + ` (${rfq.quotationCount}/${rfq.vendorCount})`], ["compare", T("Comparison & Award")], ["clar", T("Clarifications")], ["activity", T("Activity")]]
          .map(([k, l]) => `<li class="nav-item"><a class="nav-link ${k === "scope" ? "active" : ""}" data-tab="${k}" href="javascript:void(0)">${l}</a></li>`).join("")}
      </ul>
      <div id="rw-body"></div>`;

    const body = container.querySelector("#rw-body");
    const editBtn = container.querySelector("#rw-edit");
    if (editBtn) editBtn.onclick = () => G.rfqActions.editForm(G.modules.rfqs, rfq, ctx, reloadPage);
    const issueBtn = container.querySelector("#rw-issue");
    if (issueBtn) issueBtn.onclick = async () => {
      if (!confirm(T("Issue this RFQ to the invited vendors?"))) return;
      try { await ctx.api(`/rfqs/${id}/submit`, { method: "POST" }); G.toastMsg(T("RFQ issued to vendors.")); reloadPage(); }
      catch (e) { G.toastMsg(e.message, true); }
    };
    container.querySelector("#rw-attach").onclick = () => G.attachments(rfq, ctx, "Rfq");
    container.querySelectorAll("#rw-tabs [data-tab]").forEach((a) => a.onclick = () => {
      container.querySelectorAll("#rw-tabs .nav-link").forEach((x) => x.classList.remove("active"));
      a.classList.add("active");
      renderTab(a.dataset.tab);
    });

    async function renderTab(tab) {
      body.innerHTML = `<div class="text-center py-4 text-muted">${T("Loading…")}</div>`;
      if (tab === "scope") return renderScope();
      if (tab === "vendors") return renderVendors();
      if (tab === "compare") return renderCompare();
      if (tab === "clar") return renderClar();
      if (tab === "activity") return renderActivity();
    }

    // ── Scope: the shared item list every vendor prices ──
    function renderScope() {
      const rows = (rfq.lines || []).map((l) => `<tr>
        <td>${esc(l.description)}</td><td class="text-end">${num(l.quantity)}</td><td>${esc(l.unit || "")}</td>
        <td>${esc(l.costCodeLabel || "—")}</td>
        <td class="text-end text-muted">${l.estimatedUnitCost != null ? num(l.estimatedUnitCost) : "—"}</td>
        <td class="text-center">${l.boqLineId ? '<i class="fa fa-link text-success" title="BOQ-linked"></i>' : l.materialRequestLineId ? '<i class="fa fa-clipboard-list text-primary" title="From material request"></i>' : '<span class="text-muted">—</span>'}</td></tr>`).join("");
      body.innerHTML = `<div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2 flex-wrap" style="gap:6px;">
          <h4 class="card-title mb-0">${T("RFQ items (the shared scope every vendor quotes against)")}</h4>
          ${editable && canEdit && rfq.projectId ? `<button id="rw-seedmr" class="btn btn-sm btn-outline-primary"><i class="fa fa-list-check me-1"></i>${T("Seed items from a Material Request")}</button>` : ""}
        </div>
        ${rows ? `<div class="table-responsive"><table class="table table-sm table-bordered mb-0">
          <thead class="table-light"><tr><th>${T("Description")}</th><th class="text-end">${T("Qty")}</th><th>${T("Unit")}</th><th>${T("Cost code")}</th><th class="text-end">${T("Est. unit cost")}</th><th class="text-center">${T("Source")}</th></tr></thead>
          <tbody>${rows}</tbody></table></div>`
          : `<p class="text-muted mb-0">${T("No items yet — click Edit to add them (the approved BOQ loads automatically).")}</p>`}
      </div></div>`;
      const seedBtn = body.querySelector("#rw-seedmr");
      if (seedBtn) seedBtn.onclick = () => G.rfqActions.seedFromMr(rfq, ctx, reloadPage);
    }

    // ── Vendors & Quotes: who was invited, who replied, with what ──
    async function renderVendors() {
      let quotes = [];
      try { quotes = (await ctx.api(`/vendor-quotations?rfqId=${id}&pageSize=100`)).data || []; } catch (e) { /* ignore */ }
      const qRows = quotes.map((q) => `<tr>
        <td>${esc(q.vendorQuoteNo)}</td><td>${esc(q.vendorName)}</td>
        <td class="text-end">${num(q.total)}</td><td class="text-end"><b>${num(q.grandTotal)}</b></td>
        <td class="text-center">${q.deliveryDays != null ? q.deliveryDays + " " + T("days") : "—"}</td>
        <td class="text-center">${q.warrantyMonths != null ? q.warrantyMonths + " " + T("mo") : "—"}</td>
        <td>${esc(q.paymentTerms || "—")}</td><td><span class="badge ${q.status === "Approved" ? "badge-success" : "badge-light"}">${T(q.status)}</span></td></tr>`).join("");
      body.innerHTML = `<div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2 flex-wrap" style="gap:6px;">
          <h4 class="card-title mb-0">${T("Vendor quotations")} (${quotes.length})</h4>
          ${rfq.status !== "Approved" && canEdit ? `<button id="rw-recq" class="btn btn-sm btn-primary"><i class="fa fa-file-invoice-dollar me-1"></i>${T("Record a vendor quote")}</button>` : ""}
        </div>
        ${qRows ? `<div class="table-responsive"><table class="table table-sm table-bordered mb-0">
          <thead class="table-light"><tr><th>${T("Quote")}</th><th>${T("Vendor")}</th><th class="text-end">${T("Goods")}</th><th class="text-end">${T("Landed total")}</th><th class="text-center">${T("Delivery")}</th><th class="text-center">${T("Warranty")}</th><th>${T("Payment")}</th><th>${T("Status")}</th></tr></thead>
          <tbody>${qRows}</tbody></table></div>`
          : `<p class="text-muted mb-0">${T("No vendor quotations recorded yet.")}</p>`}
      </div></div>`;
      const b = body.querySelector("#rw-recq");
      if (b) b.onclick = () => G.rfqActions.recordQuote(rfq, ctx, () => renderTab("vendors"));
    }

    // ── Comparison & Award: the matrix + the governed award ──
    async function renderCompare() {
      let res;
      try { res = await ctx.api(`/rfqs/${id}/comparison`); }
      catch (e) { body.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }
      const vendors = res.vendors || [], rows = res.rows || [], recm = res.recommendation;
      const poChip = container.querySelector("#rw-po-chip");
      if (poChip && recm && recm.purchaseOrderId)
        poChip.innerHTML = `<a class="badge badge-success border me-1" style="font-size:12px;" href="#purchase-orders/${recm.purchaseOrderId}"><i class="fa fa-file-signature me-1"></i>${T("Purchase order")}</a>`;
      if (!vendors.length) { body.innerHTML = `<div class="alert alert-info">${T("No vendor quotations recorded yet — collect quotes first.")}</div>`; return; }

      const money = (n) => (n == null ? "—" : num(n) + " KD");
      const badge = (on, cls, txt) => (on ? ` <span class="badge ${cls}">${T(txt)}</span>` : "");
      const summary = `<div class="table-responsive"><table class="table table-sm table-bordered mb-3 align-middle">
        <thead class="table-light"><tr>
          <th>${T("Vendor")}</th><th class="text-end">${T("Landed total")}</th><th class="text-center">${T("Delivery")}</th>
          <th class="text-center">${T("Warranty")}</th><th>${T("Payment")}</th>
          <th class="text-center">${T("Rating")}</th><th class="text-center">${T("Score (0–5)")}</th><th class="text-center">${T("On-time %")}</th><th>${T("Compliance")}</th>
        </tr></thead><tbody>
        ${vendors.map((v) => `<tr class="${v.isRecommended ? "table-primary" : v.isLowest ? "table-success" : ""}">
          <td><b>${esc(v.vendorName || "—")}</b>${badge(v.isLowest, "badge-success", "lowest")}${badge(v.isFastest, "badge-info", "fastest")}${badge(v.isBestRated, "badge-warning", "best rated")}${badge(v.isRecommended, "badge-primary", "recommended")}</td>
          <td class="text-end"><b>${money(v.grandTotal)}</b></td>
          <td class="text-center">${v.deliveryDays != null ? v.deliveryDays + " " + T("days") : "—"}</td>
          <td class="text-center">${v.warrantyMonths != null ? v.warrantyMonths + " " + T("mo") : "—"}</td>
          <td>${esc(v.paymentTerms || "—")}</td>
          <td class="text-center">${v.rating ? num(v.rating) + "/5" : "—"}</td>
          <td class="text-center">${v.perfScore != null ? "<b>" + num(v.perfScore) + "</b>/5" : "—"}</td>
          <td class="text-center">${v.onTimePct != null ? num(v.onTimePct) + "%" : "—"}</td>
          <td class="fs-12">${esc(v.technicalCompliance || "—")}</td></tr>`).join("")}
        </tbody></table></div>`;

      const matrix = res.hasScope && rows.length ? `<h5 class="mb-2">${T("Item-by-item comparison")}</h5>
        <div class="table-responsive"><table class="table table-sm table-bordered mb-3">
        <thead class="table-light"><tr><th>${T("Scope item")}</th><th class="text-end">${T("Qty")}</th><th class="text-end">${T("Est. unit")}</th>
        ${vendors.map((v) => `<th class="text-end">${esc(v.vendorName || v.vendorQuoteNo)}</th>`).join("")}</tr></thead><tbody>
        ${rows.map((r) => `<tr><td>${esc(r.description)}</td><td class="text-end">${num(r.quantity)} ${esc(r.unit || "")}</td><td class="text-end text-muted">${r.estimatedUnitCost != null ? num(r.estimatedUnitCost) : "—"}</td>
          ${vendors.map((v) => { const c = (r.cells || []).find((x) => x.vendorQuotationId === v.vendorQuotationId); return `<td class="text-end ${c && c.isLowest ? "table-success" : ""}">${c && c.unitPrice != null ? num(c.unitPrice) : "—"}</td>`; }).join("")}
        </tr>`).join("")}</tbody></table></div>` : "";

      let awardPanel;
      if (rfq.status === "Approved") {
        awardPanel = `<div class="alert alert-success mb-0"><i class="fa fa-check-circle me-1"></i>${T("Awarded")}${recm && recm.justification ? ` — <b>${T("Justification")}:</b> ${esc(recm.justification)}` : ""}${recm && recm.purchaseOrderId ? ` · <a href="#purchase-orders/${recm.purchaseOrderId}">${T("Open the purchase order")}</a>` : ""}</div>`;
      } else if (rfq.status === "UnderReview") {
        awardPanel = `<div class="alert alert-info mb-0"><i class="fa fa-hourglass-half me-1"></i>${T("Award submitted — awaiting approval on the money-approval matrix. The purchase order is generated only when the approval completes.")}${recm && recm.justification ? `<div class="mt-1 fs-12"><b>${T("Justification")}:</b> ${esc(recm.justification)}</div>` : ""}</div>`;
      } else if (!canEdit) {
        awardPanel = "";
      } else {
        const isProject = !!rfq.projectId;
        let ccs = [];
        if (isProject) { try { ccs = ((await ctx.api(`/cost-codes?projectId=${rfq.projectId}`)).data || []).filter((c) => c.projectId === rfq.projectId || c.isTemplate); } catch (e) { /* ignore */ } }
        const vSel = `<select id="rw-award-vq" class="form-control form-control-sm">${vendors.map((v) => `<option value="${v.vendorQuotationId}">${esc((v.vendorName || v.vendorQuoteNo) + " — " + num(v.grandTotal) + " KD")}</option>`).join("")}</select>`;
        awardPanel = `<div class="card"><div class="card-body">
          <h5 class="mb-2">${T("Recommend & award")}</h5>
          <div class="row g-2">
            <div class="col-md-6"><label class="form-label fs-12 mb-1">${T("Winning quotation")}</label>${vSel}</div>
            ${isProject ? `<div class="col-md-6"><label class="form-label fs-12 mb-1">${T("Bill the PO to cost code")}</label>
              ${ccs.length ? `<select id="rw-cc" class="form-control form-control-sm">${ccs.map((c) => `<option value="${c.id}">${esc(c.code + " · " + c.name)}</option>`).join("")}</select>` : `<div class="text-danger fs-12">${T("No cost code available for this project")}</div>`}</div>
            <div class="col-md-3"><label class="form-label fs-12 mb-1">${T("Cost type")}</label>
              <select id="rw-ct" class="form-control form-control-sm">${["Material", "Labour", "Equipment", "Subcontract", "Overhead", "Other"].map((t) => `<option value="${t}">${T(t)}</option>`).join("")}</select></div>` : ""}
            <div class="col-12"><label class="form-label fs-12 mb-1">${T("Justification")} <span class="text-danger">*</span></label><textarea id="rw-just" class="form-control form-control-sm" rows="2" placeholder="${T("Why this vendor (price, delivery, quality, terms)…")}"></textarea></div>
          </div>
          <div class="text-end mt-2"><button id="rw-award" class="btn btn-primary btn-sm"${isProject && !ccs.length ? " disabled" : ""}>${T("Submit award for approval")}</button></div>
          <p class="text-muted fs-12 mb-0 mt-1">${isProject
            ? T("The award routes through the approval matrix; the budget is validated at approval and the purchase order is generated only after it completes.")
            : T("Tender award: on approval the winning prices flow into the client quotation's costing — no purchase order yet (that comes after the project is won).")}</p>
        </div></div>`;
      }

      body.innerHTML = summary + matrix + awardPanel;
      const awardBtn = body.querySelector("#rw-award");
      if (awardBtn) awardBtn.onclick = async () => {
        const just = (body.querySelector("#rw-just").value || "").trim();
        if (!just) return G.toastMsg(T("Please add a short justification for the award."), true);
        const cc = body.querySelector("#rw-cc");
        const payload = { costCodeId: cc ? Number(cc.value) : null, costType: body.querySelector("#rw-ct") ? body.querySelector("#rw-ct").value : "Material", justification: just };
        awardBtn.disabled = true;
        try { await ctx.api(`/rfqs/${id}/award/${body.querySelector("#rw-award-vq").value}`, { method: "POST", body: payload });
          G.toastMsg(T("Award submitted for approval.")); reloadPage(); }
        catch (e) { G.toastMsg(e.message, true); awardBtn.disabled = false; }
      };
    }

    // ── Clarifications: the tender Q&A (inline) ──
    function renderClar() {
      body.innerHTML = `<div class="card"><div class="card-body" id="rw-clar-host"></div></div>`;
      // Reuse the polished Q&A modal content inline is heavy — the modal itself is one click and battle-tested.
      const host = body.querySelector("#rw-clar-host");
      host.innerHTML = `<p class="text-muted mb-2">${T("Questions raised during the tender window and their answers — the audit trail of what was agreed.")}</p>
        <button id="rw-clar-open" class="btn btn-sm btn-primary">${T("Open clarifications (Q&A)")}</button>
        <div id="rw-clar-list" class="mt-3"></div>`;
      host.querySelector("#rw-clar-open").onclick = () => G.rfqActions.clarifications(rfq, ctx);
      ctx.api(`/rfqs/${id}/clarifications`).then((res) => {
        const rows = res.data || [];
        host.querySelector("#rw-clar-list").innerHTML = rows.length ? rows.map((c) => `
          <div class="border rounded p-2 mb-2"><b>${esc(c.question)}</b>${c.vendorName ? ` <span class="badge badge-light">${esc(c.vendorName)}</span>` : ""}
          <div class="text-muted fs-12">${esc(c.askedBy || "")} · ${dt(c.askedAtUtc)}</div>
          ${c.answer ? `<div class="mt-1 ps-2 border-start border-2 text-success"><i class="fa fa-reply me-1"></i>${esc(c.answer)}</div>` : `<div class="text-warning fs-12 mt-1">${T("Awaiting answer")}</div>`}</div>`).join("")
          : `<div class="text-muted">${T("No clarifications yet — questions raised during the tender window appear here.")}</div>`;
      }).catch(() => {});
    }

    // ── Activity: the full audit trail for this RFQ ──
    async function renderActivity() {
      let logs = [];
      try { logs = (await ctx.api(`/audit-logs?entityType=Rfq&entityId=${id}&pageSize=100`)).data || []; } catch (e) { /* ignore */ }
      body.innerHTML = `<div class="card"><div class="card-body">
        <h4 class="card-title">${T("Activity")}</h4>
        ${logs.length ? `<div class="table-responsive"><table class="table table-sm table-hover mb-0">
          <thead class="table-light"><tr><th>${T("When")}</th><th>${T("Who")}</th><th>${T("Action")}</th><th>${T("Module")}</th></tr></thead>
          <tbody>${logs.map((l) => `<tr><td class="fs-12">${dt(l.whenUtc || l.when)}</td><td>${esc(l.userName || l.user || "—")}</td><td>${esc(l.action)}</td><td class="fs-12 text-muted">${esc(l.module || "")}</td></tr>`).join("")}</tbody></table></div>`
          : `<p class="text-muted mb-0">${T("No recorded activity yet.")}</p>`}
      </div></div>`;
    }

    // ── "What's next?" banner — ONE obvious action per state, written for non-technical users. ──
    function renderNextStep(recm) {
      const host = container.querySelector("#rw-next");
      if (!host) return;
      const goTab = (k) => { const a = container.querySelector(`#rw-tabs [data-tab="${k}"]`); if (a) a.click(); };
      let icon = "fa-circle-info", cls = "alert-info", text = "", btnLabel = null, btnRun = null;
      if (["Draft", "Returned"].includes(rfq.status)) {
        if (rfq.lineCount === 0) { text = T("This request has no items yet. Add the items you need prices for."); btnLabel = T("Add items"); btnRun = () => { const b = container.querySelector("#rw-edit"); if (b) b.click(); }; }
        else if (rfq.vendorCount === 0) { text = T("Items are ready, but no vendors are invited yet."); btnLabel = T("Invite vendors"); btnRun = () => { const b = container.querySelector("#rw-edit"); if (b) b.click(); }; }
        else { text = T("Everything is ready — this request has NOT been sent to the vendors yet."); btnLabel = T("Issue to vendors"); btnRun = () => { const b = container.querySelector("#rw-issue"); if (b) b.click(); }; cls = "alert-warning"; icon = "fa-paper-plane"; }
      } else if (rfq.status === "Submitted") {
        if (rfq.quotationCount === 0) { text = T("Sent to the vendors. As each reply arrives, record their prices here."); btnLabel = T("Record a vendor quote"); btnRun = () => { goTab("vendors"); setTimeout(() => { const b = document.querySelector("#rw-recq"); if (b) b.click(); }, 600); }; }
        else if (rfq.quotationCount < rfq.vendorCount) { text = T("Quotes received:") + ` ${rfq.quotationCount}/${rfq.vendorCount}. ` + T("Record the remaining replies — or compare now if you don't want to wait."); btnLabel = T("Compare & choose the winner"); btnRun = () => goTab("compare"); }
        else { text = T("All vendors have replied. Compare them and choose the winner."); btnLabel = T("Compare & choose the winner"); btnRun = () => goTab("compare"); cls = "alert-warning"; icon = "fa-scale-balanced"; }
      } else if (rfq.status === "UnderReview") {
        text = T("The award is waiting for management approval — nothing for you to do here. You'll be notified when it's decided."); icon = "fa-hourglass-half";
      } else if (rfq.status === "Approved") {
        cls = "alert-success"; icon = "fa-check-circle";
        if (recm && recm.purchaseOrderId) { text = T("Done — awarded, and the purchase order is ready."); btnLabel = T("Open the purchase order"); btnRun = () => { location.hash = "#purchase-orders/" + recm.purchaseOrderId; }; }
        else { text = T("Done — awarded. The winning prices were placed into the client quotation's costing automatically."); }
      }
      if (!text) { host.innerHTML = ""; return; }
      host.innerHTML = `<div class="alert ${cls} d-flex justify-content-between align-items-center flex-wrap mb-3" style="gap:8px;">
        <span><i class="fa ${icon} me-2"></i><b>${T("What's next?")}</b> ${text}</span>
        ${btnLabel ? `<button id="rw-next-btn" class="btn btn-sm btn-primary">${btnLabel}</button>` : ""}</div>`;
      const b = host.querySelector("#rw-next-btn"); if (b && btnRun) b.onclick = btnRun;
    }

    renderTab("scope");
    renderNextStep(null);
    // Load the comparison quietly once to light up the PO chip + refine the banner with the award state.
    ctx.api(`/rfqs/${id}/comparison`).then((res) => {
      const recm = res.recommendation, poChip = container.querySelector("#rw-po-chip");
      if (poChip && recm && recm.purchaseOrderId)
        poChip.innerHTML = `<a class="badge badge-success border me-1" style="font-size:12px;" href="#purchase-orders/${recm.purchaseOrderId}"><i class="fa fa-file-signature me-1"></i>${T("Purchase order")}</a>`;
      renderNextStep(recm);
    }).catch(() => {});
    return true;
  };
})();
