// G&R Construction ERP — Gantt / Critical Path view (Phase 2). Renders the WBS schedule as an SVG
// timeline over /projects/{id}/schedule (server computes CPM float + critical flags). Read-only chart;
// tasks/dependencies are edited in the WBS/Schedule screen.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const esc = (s) => G.esc(s);
  const DAY = 86400000;
  const PX = 22;        // px per day
  const ROW = 30;       // row height
  const HEAD = 46;      // timeline header height
  const PADD = 2;       // days of padding each side

  const d = (v) => (v ? new Date(v) : null);
  const dfmt = (dt) => dt.toLocaleDateString(undefined, { day: "2-digit", month: "short" });
  const daysBetween = (a, b) => Math.round((b - a) / DAY);

  G.renderGantt = async function (cfg, container, ctx) {
    container.innerHTML = `
      <div class="form-head mb-4"><h2 class="text-black font-w600 mb-1">Gantt / Critical Path</h2><p class="mb-0">WBS schedule timeline · critical path (CPM) · G&amp;R Enterprise</p></div>
      <div class="card"><div class="card-body">
        <div class="row g-2 align-items-end">
          <div class="col-md-5"><label class="form-label mb-1">Project</label><select id="gt-proj" class="form-control"><option value="">Select a project…</option></select></div>
          <div class="col-md-auto"><button id="gt-baseline" class="btn btn-outline-secondary" disabled><i class="fa fa-flag me-1"></i>Capture baseline</button></div>
          <div class="col-md-auto ms-auto">
            <span class="badge" style="background:#3B4CB8">&nbsp;</span> Planned
            <span class="badge ms-2" style="background:#E74C3C">&nbsp;</span> Critical
            <span class="badge ms-2" style="background:#c9ced9">&nbsp;</span> Baseline
          </div>
        </div>
      </div></div>
      <div id="gt-out" class="mt-3"></div>`;

    const out = container.querySelector("#gt-out");
    const sel = container.querySelector("#gt-proj");
    const baseBtn = container.querySelector("#gt-baseline");

    let projects = [];
    try { projects = await ctx.api("/projects").then((r) => r.data || r || []); }
    catch (e) { out.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return true; }
    sel.innerHTML += projects.map((p) => `<option value="${p.id}">${esc((p.projectNo || "") + " · " + (p.name || ""))}</option>`).join("");

    async function load(pid) {
      out.innerHTML = `<div class="text-center py-4 text-muted">Loading schedule…</div>`;
      baseBtn.disabled = !pid;
      if (!pid) { out.innerHTML = ""; return; }
      try { draw(await ctx.api("/projects/" + pid + "/schedule")); }
      catch (e) { out.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; }
    }

    function draw(s) {
      const tasks = s.tasks || [];
      if (!tasks.length) { out.innerHTML = `<div class="card"><div class="card-body text-muted">No WBS tasks for this project yet. Add them in the <strong>WBS / Schedule</strong> screen, then return here.</div></div>`; return; }
      const dated = tasks.filter((t) => t.plannedStart && t.plannedEnd);
      if (!dated.length) { out.innerHTML = `<div class="card"><div class="card-body text-muted">These WBS tasks have no planned start/end dates yet — set them in the WBS / Schedule screen to see the timeline.</div></div>`; return; }

      // Date range across planned + baseline dates.
      let min = null, max = null;
      for (const t of tasks) {
        for (const v of [t.plannedStart, t.plannedEnd, t.baselineStart, t.baselineFinish]) {
          const x = d(v); if (!x) continue;
          if (!min || x < min) min = x; if (!max || x > max) max = x;
        }
      }
      min = new Date(min - PADD * DAY); max = new Date(+max + PADD * DAY);
      const totalDays = Math.max(1, daysBetween(min, max));
      const chartW = totalDays * PX;
      const x = (dt) => daysBetween(min, d(dt)) * PX;
      const byId = {}; tasks.forEach((t) => (byId[t.id] = t));
      const depth = (t) => (t.wbsCode ? t.wbsCode.split(".").length - 1 : 0);

      // ── Left label column (HTML) ──
      const critCount = tasks.filter((t) => t.isCritical).length;
      const labelRows = tasks.map((t, i) => {
        const fl = s.hasDependencies ? (t.isCritical ? `<span class="text-danger fw-bold">critical</span>` : `${t.totalFloatDays}d float`) : "";
        return `<div style="height:${ROW}px;line-height:${ROW}px;padding:0 8px;border-bottom:1px solid #f1f2f6;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;${t.isCritical ? "background:#fdf0ef" : ""}">
          <span style="padding-left:${depth(t) * 14}px"></span>
          <span class="text-muted" style="font-size:11px">${esc(t.wbsCode || "")}</span>
          <span class="fw-semibold ms-1">${esc(t.name)}</span>
          <span class="float-end text-muted" style="font-size:11px">${fl}</span></div>`;
      }).join("");

      // ── Timeline SVG ──
      const svgH = HEAD + tasks.length * ROW;
      const today = new Date(); today.setHours(0, 0, 0, 0);
      let grid = "", ticks = "";
      // month/week gridlines
      const cur = new Date(min); cur.setHours(0, 0, 0, 0);
      for (let dd = 0; dd <= totalDays; dd++) {
        const dt = new Date(+min + dd * DAY);
        const gx = dd * PX;
        const isMonthStart = dt.getDate() === 1;
        const isWeekStart = dt.getDay() === 1; // Monday
        if (isMonthStart || isWeekStart) {
          grid += `<line x1="${gx}" y1="${HEAD}" x2="${gx}" y2="${svgH}" stroke="${isMonthStart ? "#d4d7e0" : "#eef0f4"}" stroke-width="1"/>`;
        }
        if (isMonthStart) ticks += `<text x="${gx + 3}" y="16" font-size="11" font-weight="600" fill="#555">${dt.toLocaleDateString(undefined, { month: "short", year: "numeric" })}</text>`;
        if (isWeekStart) ticks += `<text x="${gx + 2}" y="34" font-size="9" fill="#99a">${dfmt(dt)}</text>`;
      }
      // today marker
      let todayLine = "";
      if (today >= min && today <= max) { const tx = x(today); todayLine = `<line x1="${tx}" y1="${HEAD - 8}" x2="${tx}" y2="${svgH}" stroke="#F39C12" stroke-width="1.5" stroke-dasharray="4 3"/><text x="${tx + 3}" y="${HEAD - 1}" font-size="9" fill="#F39C12">today</text>`; }

      // task bars + baseline + progress
      let bars = "";
      tasks.forEach((t, i) => {
        const y = HEAD + i * ROW;
        // baseline underlay
        if (t.baselineStart && t.baselineFinish) {
          const bx = x(t.baselineStart), bw = Math.max(2, x(t.baselineFinish) - bx);
          bars += `<rect x="${bx}" y="${y + ROW - 8}" width="${bw}" height="4" rx="2" fill="#c9ced9"/>`;
        }
        if (!t.plannedStart || !t.plannedEnd) return;
        const bx = x(t.plannedStart), bw = Math.max(3, x(t.plannedEnd) - bx);
        const col = t.isCritical ? "#E74C3C" : "#3B4CB8";
        const barY = y + 6, barH = 15;
        bars += `<rect x="${bx}" y="${barY}" width="${bw}" height="${barH}" rx="3" fill="${col}" opacity="0.28"/>`;
        const pct = Math.max(0, Math.min(100, Number(t.percentComplete) || 0));
        if (pct > 0) bars += `<rect x="${bx}" y="${barY}" width="${bw * pct / 100}" height="${barH}" rx="3" fill="${col}"/>`;
        bars += `<title>${esc(t.name)} — ${dfmt(d(t.plannedStart))} → ${dfmt(d(t.plannedEnd))} (${t.durationDays}d, ${pct}%)</title></rect>`;
      });

      // dependency connectors (predecessor finish → successor start)
      let links = "";
      const rowY = (id) => { const i = tasks.findIndex((t) => t.id === id); return i < 0 ? null : HEAD + i * ROW + 13; };
      (s.dependencies || []).forEach((dep) => {
        const p = byId[dep.predecessorTaskId], su = byId[dep.successorTaskId];
        if (!p || !su || !p.plannedEnd || !su.plannedStart) return;
        const y1 = rowY(p.id), y2 = rowY(su.id); if (y1 == null || y2 == null) return;
        const x1 = x(p.plannedEnd), x2 = x(su.plannedStart);
        const crit = p.isCritical && su.isCritical;
        const c = crit ? "#E74C3C" : "#9aa0b3";
        links += `<path d="M ${x1} ${y1} L ${x1 + 8} ${y1} L ${x1 + 8} ${y2} L ${Math.max(x1 + 8, x2 - 4)} ${y2}" fill="none" stroke="${c}" stroke-width="1"/>`;
        links += `<path d="M ${x2} ${y2} l -5 -3 l 0 6 z" fill="${c}"/>`;
      });

      out.innerHTML = `
        <div class="card"><div class="card-body p-0">
          <div style="display:flex;border:1px solid #eef0f4;border-radius:6px;overflow:hidden">
            <div style="flex:0 0 300px;width:300px;border-right:1px solid #eef0f4">
              <div style="height:${HEAD}px;border-bottom:1px solid #e6e8ef;padding:0 8px;display:flex;align-items:center;font-weight:600;color:#555;font-size:12px">
                Task${s.hasDependencies ? ` · ${critCount} critical` : ""}</div>
              ${labelRows}
            </div>
            <div style="overflow-x:auto;flex:1">
              <svg width="${chartW}" height="${svgH}" style="display:block;min-width:100%">
                <rect x="0" y="0" width="${chartW}" height="${HEAD}" fill="#fbfbfd"/>
                ${grid}${ticks}${todayLine}${links}${bars}
              </svg>
            </div>
          </div>
        </div></div>
        ${s.hasDependencies ? "" : `<p class="text-muted mt-2 fs-12"><i class="fa fa-info-circle me-1"></i>No task dependencies defined — add them in the WBS / Schedule screen to compute the critical path.</p>`}`;
    }

    sel.onchange = () => load(sel.value);
    baseBtn.onclick = async () => {
      if (!sel.value) return;
      if (!confirm(G.t("Capture a baseline snapshot of the current planned dates for this project?"))) return;
      try { const r = await ctx.api("/projects/" + sel.value + "/baselines", { method: "POST" }); G.toast(`Baseline v${r.version} captured (${r.taskCount} tasks)`); load(sel.value); }
      catch (e) { G.toast(e.message, true); }
    };
  };
})();
