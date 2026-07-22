// G&R Construction ERP — SPA controller over the Omah (deznav) theme.
// Auth against our API, hash routing, active-menu sync, content rendering.
(() => {
  "use strict";
  const API = "/api/v1";
  const TOKEN_KEY = "grc.token";
  const REFRESH_KEY = "grc.refresh";   // legacy: the refresh token used to live here — read ONCE for migration, never written again
  const SESSION_KEY = "grc.sess";      // non-sensitive hint that a refresh-cookie session likely exists (drives silent restore)
  const PUSH_TOKEN_KEY = "grc.push";   // this browser's current FCM token (so we can unregister it on logout)
  const PUSH_DISMISS_KEY = "grc.push.dismissed"; // user clicked "Not now" on the notifications opt-in
  const $ = (id) => document.getElementById(id);
  const state = {
    token: localStorage.getItem(TOKEN_KEY) || null,
    user: null,
  };
  // The refresh token now lives in an HttpOnly cookie JS can't read; this flag tells us whether to ATTEMPT a silent refresh.
  const hasSession = () => !!(localStorage.getItem(SESSION_KEY) || localStorage.getItem(REFRESH_KEY));

  // ── Route metadata: slug → {title, group, phase} ─────────────────────────
  const ROUTES = {
    "dashboard":        { title: "Dashboard", group: "Overview" },
    "executive":        { title: "Executive Dashboard", group: "Overview", phase: 8 },
    "finance":          { title: "Finance Dashboard", group: "Overview", phase: 9 },
    "procurement-dashboard": { title: "Procurement Dashboard", group: "Overview", phase: 9 },
    "equipment-dashboard":   { title: "Equipment Dashboard", group: "Overview", phase: 9 },
    "reports":          { title: "Reports", group: "Overview", phase: 9 },
    "approvals":        { title: "Approval Center", group: "Workflow", phase: 7 },
    "notifications":    { title: "Notifications", group: "Workflow", phase: 9 },
    "items":            { title: "Item Library", group: "Sales", phase: 2 },
    "clients":          { title: "Clients", group: "Sales", phase: 2 },
    "inquiries":        { title: "Inquiries", group: "Sales", phase: 2 },
    "site-surveys":     { title: "Site Surveys", group: "Sales", phase: 2 },
    "boq":              { title: "Bill of Quantities", group: "Sales", phase: 2 },
    "estimation":       { title: "Estimation", group: "Sales", phase: 2 },
    "quotations":       { title: "Quotations", group: "Sales", phase: 2 },
    "delivery-terms":   { title: "Delivery Terms", group: "Sales", phase: 2 },
    "delivery-periods": { title: "Delivery Periods", group: "Sales", phase: 2 },
    "projects":         { title: "Projects", group: "Projects", phase: 3 },
    "cost-codes":       { title: "WBS / Cost Codes", group: "Projects", phase: 3 },
    "tasks":            { title: "WBS / Schedule", group: "Projects", phase: 9 },
    "gantt":            { title: "Gantt / Critical Path", group: "Projects", phase: 9 },
    "milestones":       { title: "Milestones", group: "Projects", phase: 3 },
    "progress":         { title: "Progress", group: "Projects", phase: 3 },
    "change-orders":    { title: "Change Orders", group: "Projects", phase: 3 },
    "material-requests":{ title: "Material Requests", group: "Procurement", phase: 4 },
    "rfqs":             { title: "RFQs", group: "Procurement", phase: 4 },
    "purchase-orders":  { title: "Purchase Orders", group: "Procurement", phase: 4 },
    "goods-receipts":   { title: "Goods Receipts", group: "Procurement", phase: 4 },
    "vendor-invoices":  { title: "Vendor Invoices", group: "Procurement", phase: 4 },
    "vendor-payments":  { title: "Vendor Payments", group: "Procurement", phase: 4 },
    "vendor-quotations":{ title: "Vendor Quotations", group: "Procurement", phase: 9 },
    "vendors":          { title: "Vendors", group: "Procurement", phase: 4 },
    "materials":        { title: "Materials", group: "Inventory", phase: 4 },
    "warehouses":       { title: "Warehouses", group: "Inventory", phase: 4 },
    "stock":            { title: "Stock", group: "Inventory", phase: 4 },
    "stock-transfers":  { title: "Stock Transfers", group: "Inventory", phase: 9 },
    "low-stock":        { title: "Low Stock Alerts", group: "Inventory", phase: 9 },
    "consumption":      { title: "Consumption", group: "Inventory", phase: 4 },
    "budgets":          { title: "Budgets", group: "Finance", phase: 3 },
    "invoices":         { title: "Client Invoices", group: "Finance", phase: 5 },
    "payments":         { title: "Client Payments", group: "Finance", phase: 5 },
    "retention-releases":{ title: "Retention Releases", group: "Finance", phase: 5 },
    "advances":         { title: "Advance Payments", group: "Finance", phase: 5 },
    "expenses":         { title: "Expenses", group: "Finance", phase: 5 },
    "custody":          { title: "Custody", group: "Finance", phase: 5 },
    "delegations":      { title: "Delegations", group: "System", phase: 2 },
    "report-schedules": { title: "Scheduled Reports", group: "System", phase: 9 },
    "system-config":    { title: "System Configuration", group: "System", phase: 9 },
    "mobile-app-versions": { title: "Mobile App Versions", group: "System", phase: 9 },
    "mobile-devices":   { title: "Mobile Devices", group: "System", phase: 9 },
    "expense-categories":{ title: "Expense Categories", group: "Finance", phase: 5 },
    "contracts":        { title: "Contracts", group: "Finance", phase: 9 },
    "resources":        { title: "Resources", group: "Projects", phase: 9 },
    "timesheets":       { title: "Timesheets", group: "Projects", phase: 9 },
    "equipment":        { title: "Equipment", group: "Equipment", phase: 6 },
    "equipment-categories":{ title: "Equipment Categories", group: "Equipment", phase: 6 },
    "allocations":      { title: "Equipment Allocations", group: "Equipment", phase: 6 },
    "utilization":      { title: "Equipment Utilization", group: "Equipment", phase: 6 },
    "fuel":             { title: "Fuel Logs", group: "Equipment", phase: 6 },
    "maintenance":      { title: "Maintenance", group: "Equipment", phase: 6 },
    "equipment-costs":  { title: "Equipment Costs", group: "Equipment", phase: 6 },
    "equipment-requests":{ title: "Equipment Requests", group: "Equipment", phase: 6 },
    "rfis":             { title: "RFIs", group: "Field", phase: 7 },
    "daily-logs":       { title: "Daily Logs", group: "Field", phase: 7 },
    "risks":            { title: "Risk Register", group: "Field", phase: 7 },
    "punch-items":      { title: "Punch List", group: "Field", phase: 7 },
    "documents":        { title: "Documents", group: "Field", phase: 7 },
    "users":            { title: "Users", group: "System", phase: 1 },
    "roles":            { title: "Roles & Permissions", group: "System", phase: 1 },
    "departments":      { title: "Departments", group: "System", phase: 1 },
    "designations":     { title: "Designations", group: "System", phase: 1 },
    "approval-matrix":  { title: "Approval Matrix", group: "System", phase: 2 },
    "approvals-register": { title: "Approvals Register", group: "System", phase: 2 },
    "pdf-templates":    { title: "PDF Templates", group: "System", phase: 2 },
    "activity-center":  { title: "Activity Center", group: "System", phase: 2 },
    "numbering":        { title: "Numbering", group: "System", phase: 1 },
    "audit":            { title: "Audit Log", group: "System", phase: 1 },
    "settings":         { title: "Company & Branding", group: "System", phase: 1 },
  };

  // ── API helper ───────────────────────────────────────────────────────────
  // Silent refresh: when the access token expires (401), exchange the refresh token for a new
  // pair and replay the request once. All concurrent 401s share ONE in-flight refresh (single-flight).
  // Resolves true (refreshed), false (genuinely dead → log out), or THROWS on a transient network
  // failure (so we neither log out nor revoke a still-valid token over a momentary blip).
  let refreshing = null;
  function refreshSession() {
    if (!refreshing) {
      refreshing = (async () => {
        // One-time migration off the old model: if a refresh token is still in localStorage (session created
        // before the cookie), POST it once so the server rotates it into the HttpOnly cookie — then drop it.
        const legacy = localStorage.getItem(REFRESH_KEY);
        for (let attempt = 0; attempt < 3; attempt++) {
          let res;
          try {
            res = await fetch(API + "/auth/refresh", {
              method: "POST",
              headers: { "Content-Type": "application/json" },
              credentials: "same-origin",                                      // send the HttpOnly refresh cookie
              body: attempt === 0 && legacy ? JSON.stringify({ refreshToken: legacy }) : "{}",
            });
          } catch (e) { throw new Error("network"); }                          // transient: caller must NOT log out
          if (res.status === 409) { await new Promise((r) => setTimeout(r, 300)); continue; } // sibling rotated; retry with the new cookie
          if (legacy) localStorage.removeItem(REFRESH_KEY);                    // consumed (or dead) — never keep it in JS storage again
          if (!res.ok) return false;                                          // explicit 401 → session is dead
          const d = await res.json();
          state.token = d.accessToken;
          localStorage.setItem(TOKEN_KEY, state.token);
          localStorage.setItem(SESSION_KEY, "1");
          if (d.user) state.user = d.user;
          return true;
        }
        if (legacy) localStorage.removeItem(REFRESH_KEY);
        return false;                                                         // exhausted concurrency retries
      })().finally(() => { refreshing = null; });
    }
    return refreshing;
  }

  async function api(path, opts = {}) { return _api(path, opts, true); }
  async function _api(path, { method = "GET", body, auth = true } = {}, allowRefresh = true) {
    const headers = { "Content-Type": "application/json" };
    if (auth && state.token) headers["Authorization"] = "Bearer " + state.token;
    const res = await fetch(API + path, { method, headers, body: body ? JSON.stringify(body) : undefined });
    if (res.status === 401 && auth) {
      if (allowRefresh && (state.token || hasSession())) {
        let ok = false;
        try { ok = await refreshSession(); }
        catch { throw new Error("Network problem — please try again."); } // transient: keep the session
        if (ok) return _api(path, { method, body, auth }, false); // replay once with the rotated token
      }
      logout(); throw new Error("Your session expired — please sign in again.");
    }
    const text = await res.text();
    const data = text ? JSON.parse(text) : null;
    // Server enforces "must change password": if any call is gated, jump straight to the change-password screen.
    if (res.status === 403 && data && data.code === "password_change_required") { forceChangePassword(""); throw new Error(data.title || "Password change required."); }
    if (!res.ok) { const err = new Error((data && (data.detail || data.title || data.error)) || res.statusText); err.data = data; err.status = res.status; throw err; }
    return data;
  }

  // ── View toggling ────────────────────────────────────────────────────────
  // Neutral restore splash so a page reload / deep-link with an existing session never flashes the login form
  // before the session is silently restored — the transition is straight from splash to the app shell.
  function showSplash() {
    if ($("grc-splash")) return;
    const d = document.createElement("div"); d.id = "grc-splash";
    d.style.cssText = "position:fixed;inset:0;z-index:3000;display:flex;align-items:center;justify-content:center;background:#f4f5f9";
    d.innerHTML = '<div class="spinner-border" style="color:#2E7BF6" role="status"><span class="visually-hidden">Loading…</span></div>';
    document.body.appendChild(d);
  }
  function hideSplash() {
    const d = $("grc-splash"); if (d) d.remove();
    const g = $("grc-resume-guard"); if (g) g.remove();   // release the pre-paint login-hide guard from index.html
  }

  function showLogin() {
    hideSplash();
    $("login-overlay").style.display = "flex";
    if (typeof showCard === "function") showCard("login-card");   // reset from any forgot/reset view
    initLoginSecurity();   // learn whether to show the Turnstile bot-check (no-op when disabled)
  }
  function showShell() {
    hideSplash();
    $("login-overlay").style.display = "none";
    const u = state.user || {};
    const name = u.fullName || u.userName || "User";
    $("hp-name").textContent = name;
    $("hp-role").textContent = (u.roles && u.roles[0]) || (u.isSuperAdmin ? "Super Admin" : "User");
    $("hp-avatar").textContent = initials(name);
    filterMenu();
    router();
    refreshApprovalBadge();
    refreshNotifBadge();
    if (!badgeTimer) badgeTimer = setInterval(() => { refreshApprovalBadge(); refreshNotifBadge(); freshenSession(); }, 60000);
    armIdleTimer();
    initPush();   // Web Push (FCM) — no-op unless enabled by an admin; prompts to opt in once
  }

  // ── Web Push (Firebase Cloud Messaging) ─────────────────────────────────────
  const FB_APP = "https://www.gstatic.com/firebasejs/10.12.2/firebase-app-compat.js";
  const FB_MSG = "https://www.gstatic.com/firebasejs/10.12.2/firebase-messaging-compat.js";
  const t8n = (s) => (window.GRC && window.GRC.t ? window.GRC.t(s) : s);
  function loadScriptOnce(src) {
    return new Promise((ok, err) => {
      if ([...document.scripts].some((s) => s.src === src)) return ok();
      const el = document.createElement("script"); el.src = src; el.onload = ok; el.onerror = err; document.head.appendChild(el);
    });
  }

  async function initPush() {
    // Needs a secure context (localhost counts) + SW + Notification API. Silent no-op otherwise.
    if (!("serviceWorker" in navigator) || !("Notification" in window) || !window.isSecureContext) return;
    let cfg; try { cfg = await api("/notifications/push-config"); } catch (e) { return; }
    if (!cfg || !cfg.enabled) return;
    if (Notification.permission === "granted") registerPushToken(cfg);
    else if (Notification.permission === "default" && !localStorage.getItem(PUSH_DISMISS_KEY)) showPushOptIn(cfg);
  }

  function showPushOptIn(cfg) {
    if (document.getElementById("push-optin")) return;
    const bar = document.createElement("div");
    bar.id = "push-optin";
    bar.style.cssText = "position:fixed;left:50%;transform:translateX(-50%);bottom:18px;z-index:10000;background:#0A2540;color:#fff;padding:12px 16px;border-radius:12px;box-shadow:0 8px 28px rgba(0,0,0,.25);display:flex;gap:12px;align-items:center;font-size:14px;max-width:92vw";
    const span = document.createElement("span"); span.textContent = t8n("Turn on desktop notifications for approvals and alerts?");
    const yes = document.createElement("button"); yes.className = "btn btn-sm btn-primary"; yes.textContent = t8n("Enable");
    const no = document.createElement("button"); no.className = "btn btn-sm btn-light"; no.textContent = t8n("Not now");
    yes.onclick = async () => { bar.remove(); try { const p = await Notification.requestPermission(); if (p === "granted") registerPushToken(cfg); } catch (e) {} };
    no.onclick = () => { bar.remove(); localStorage.setItem(PUSH_DISMISS_KEY, "1"); };
    bar.append(span, yes, no); document.body.appendChild(bar);
  }

  async function registerPushToken(cfg) {
    try {
      await loadScriptOnce(FB_APP); await loadScriptOnce(FB_MSG);
      const reg = await navigator.serviceWorker.register("/firebase-messaging-sw.js");
      if (!window.firebase.apps || !firebase.apps.length) firebase.initializeApp(cfg.config);
      const messaging = firebase.messaging();
      const token = await messaging.getToken({ vapidKey: cfg.vapidKey, serviceWorkerRegistration: reg });
      if (!token) return;
      localStorage.setItem(PUSH_TOKEN_KEY, token);
      await api("/notifications/device-token", { method: "POST", body: { token, userAgent: navigator.userAgent } });
      messaging.onMessage((payload) => {   // foreground: app is open, show a clickable toast
        const d = (payload && payload.data) || {};
        foregroundPush(d.title || "G&R Enterprise", d.body || "", d.url || "");
      });
      console.info("push: registered", token.slice(0, 12) + "…");
    } catch (e) { console.warn("push: registration failed —", e && e.message ? e.message : e); }
  }

  function foregroundPush(title, body, url) {
    if (window.GRC && window.GRC.toast) window.GRC.toast(title + (body ? " — " + body : ""));
    if (url) { try { const h = url.indexOf("#"); if (h >= 0) { location.hash = url.slice(h); } } catch (e) {} }
  }

  async function unregisterPushToken() {
    const token = localStorage.getItem(PUSH_TOKEN_KEY);
    if (!token) return;
    localStorage.removeItem(PUSH_TOKEN_KEY);
    try { await fetch(API + "/notifications/device-token?token=" + encodeURIComponent(token), { method: "DELETE", headers: state.token ? { Authorization: "Bearer " + state.token } : {} }); } catch (e) {}
  }

  // Pages every authenticated user may open regardless of module permissions (personal / cross-cutting).
  const ALWAYS_OPEN = new Set(["dashboard", "approvals", "notifications", "delegations"]);
  // Least-privilege UI: hide sidebar entries the user has no permission to open (server still enforces).
  function filterMenu() {
    const u = state.user || {};
    const menu = $("menu"); if (!menu) return;
    // Reset first (in case of re-login as a different user in the same tab).
    menu.querySelectorAll("li").forEach((li) => (li.style.display = ""));
    if (u.isSuperAdmin) return; // super-admin sees everything
    const perms = new Set(u.permissions || []);
    const has = (code) => perms.has(code) || perms.has(code.split(".")[0] + ".FullControl");
    const mods = (window.GRC && window.GRC.modules) || {};
    menu.querySelectorAll("a[href^='#']").forEach((a) => {
      const slug = a.getAttribute("href").slice(1);
      if (ALWAYS_OPEN.has(slug)) return;             // personal/cross-cutting pages always visible
      const mod = mods[slug];
      if (!mod || !mod.perm) return;                 // home/unknown items stay visible
      if (!has(mod.perm + ".Read")) { const li = a.closest("li"); if (li) li.style.display = "none"; }
    });
    // Hide a group header whose sub-items are now all hidden.
    menu.querySelectorAll(":scope > li").forEach((li) => {
      const sub = li.querySelector("ul");
      if (sub && !Array.from(sub.querySelectorAll("li")).some((c) => c.style.display !== "none")) li.style.display = "none";
    });
  }
  const initials = (s) => s.split(/\s+/).map((w) => w[0]).join("").slice(0, 2).toUpperCase();

  // ── Idle-session timeout: auto sign-out after 30 min of no activity (banking-grade). ──
  const IDLE_MS = 30 * 60 * 1000;
  let idleTimer = null;
  function resetIdle() {
    if (!state.token) return;
    if (idleTimer) clearTimeout(idleTimer);
    idleTimer = setTimeout(() => {
      if (state.token) { try { window.GRC && window.GRC.toast && window.GRC.toast("Signed out after 30 minutes of inactivity.", false); } catch (e) {} logout(); }
    }, IDLE_MS);
  }
  let idleArmed = false;
  function armIdleTimer() {
    resetIdle();
    if (idleArmed) return;
    idleArmed = true;
    ["mousemove", "keydown", "click", "scroll", "touchstart"].forEach((ev) =>
      window.addEventListener(ev, resetIdle, { passive: true }));
  }

  // ── Approval badge (header bell + sidebar) ──
  let badgeTimer = null;
  async function refreshApprovalBadge() {
    if (!state.token) return;
    try {
      const r = await api("/approvals/count");
      const b = $("approval-badge");
      if (b) { b.textContent = r.count; b.style.display = r.count > 0 ? "inline-block" : "none"; }
    } catch { /* badge is best-effort */ }
  }
  if (window.GRC) window.GRC.refreshApprovalBadge = refreshApprovalBadge;
  async function refreshNotifBadge() {
    if (!state.token) return;
    try {
      const r = await api("/notifications/count");
      const b = $("notif-badge");
      if (b) { b.textContent = r.unread; b.style.display = r.unread > 0 ? "inline-block" : "none"; }
    } catch { /* best-effort */ }
  }
  if (window.GRC) window.GRC.refreshNotifBadge = refreshNotifBadge;

  // ── Live permission freshness ──
  // Keep this session current without a manual reload. Re-read the profile (which the server reads live
  // from the DB, not from the stale token). If an admin changed this user's role/permissions, rotate the
  // access token so API calls also carry the fresh claims, then re-render the menu + current page. Cheap:
  // only /auth/me unless something actually changed. Fires on a timer and whenever the user returns to the tab.
  let lastFreshen = 0;
  const permSig = (u) => JSON.stringify((((u || {}).permissions) || []).slice().sort()) + "|" + (((u || {}).isSuperAdmin) ? 1 : 0);
  async function freshenSession() {
    if (!state.token || document.hidden) return;
    if (Date.now() - lastFreshen < 15000) return;    // throttle
    lastFreshen = Date.now();
    let me;
    try { me = await api("/auth/me"); } catch (e) { return; }
    const changed = permSig(me) !== permSig(state.user);
    state.user = me;
    if (changed) {
      try { await refreshSession(); } catch (e) {}   // rotate token → API layer gets the fresh claims too
      try { state.user = await api("/auth/me"); } catch (e) {}
      filterMenu(); router();
      try { window.GRC && window.GRC.toast && window.GRC.toast("Your access permissions were updated.", true); } catch (e) {}
    }
  }
  document.addEventListener("visibilitychange", freshenSession);
  window.addEventListener("focus", freshenSession);

  // Client-side route guard: block direct-URL/hash access to a module the user cannot read. Defense in
  // depth — the API still returns 403 — but this stops the page shell from rendering at all (the user's
  // requirement: "prevent direct URL access to restricted pages").
  function canOpen(slug) {
    const u = state.user || {};
    if (u.isSuperAdmin || ALWAYS_OPEN.has(slug)) return true;
    const mod = window.GRC && window.GRC.modules && window.GRC.modules[slug];
    if (!mod || !mod.perm) return true;              // unknown/ungated pages
    const perms = new Set(u.permissions || []);
    return perms.has(mod.perm + ".Read") || perms.has(mod.perm.split(".")[0] + ".FullControl");
  }
  function renderAccessDenied() {
    const el = $("app-content");
    if (el) el.innerHTML = card('<div style="text-align:center;padding:40px 14px">' +
      '<i class="fa fa-lock" style="font-size:2.2rem;color:#b02a37"></i>' +
      '<h3 style="margin:14px 0 6px">Access denied</h3>' +
      '<p style="color:#6b7280;margin:0;max-width:44ch;margin-inline:auto">You don\'t have permission to open this page. If you need it, ask an administrator to grant access to your role.</p></div>');
  }

  // ── Router ───────────────────────────────────────────────────────────────
  // Deep links: "#quotations/15" opens the Quotations page AND record 15 (Project Hub for
  // "#projects/6", the approval trail for "#approvals/123"). Unknown routes fall back to the
  // dashboard; module access is still permission-gated and the API enforces record-level scope.
  function router() {
    const raw = (location.hash || "#dashboard").replace(/^#/, "");
    let slug = raw, deepId = null;
    if (!ROUTES[slug]) {
      const ix = raw.indexOf("/");
      if (ix > 0 && ROUTES[raw.slice(0, ix)]) { slug = raw.slice(0, ix); deepId = raw.slice(ix + 1).split("?")[0]; }
      else slug = "dashboard";
    }
    const route = ROUTES[slug];
    $("page-title").textContent = (window.GRC && window.GRC.t) ? window.GRC.t(route.title) : route.title;
    setActive(slug);
    if (slug === "dashboard") renderDashboard();
    else if (!canOpen(slug)) renderAccessDenied();
    else if (window.GRC && window.GRC.modules && window.GRC.modules[slug]) {
      window.GRC.renderModule(slug, $("app-content"), { api, escapeHtml, user: state.user, deepId });
    } else renderPlaceholder(slug, route);
  }

  function setActive(slug) {
    const menu = $("menu");
    menu.querySelectorAll("li").forEach((li) => li.classList.remove("mm-active"));
    menu.querySelectorAll("ul").forEach((ul) => ul.classList.remove("mm-show"));
    menu.querySelectorAll("a").forEach((a) => a.classList.remove("active"));
    const link = menu.querySelector(`a[href="#${slug}"]`);
    if (!link) return;
    link.classList.add("active");
    let el = link;
    while (el && el !== menu) {
      if (el.tagName === "LI") el.classList.add("mm-active");
      if (el.tagName === "UL" && el.id !== "menu") el.classList.add("mm-show");
      el = el.parentElement;
    }
  }

  // ── Content renderers ──────────────────────────────────────────────────────
  function card(inner, cls = "") { return `<div class="card ${cls}"><div class="card-body">${inner}</div></div>`; }

  // Home: the Executive Dashboard is the landing page. Users without Reports access get a
  // simple welcome instead (the old internal development-progress page is gone).
  async function renderDashboard() {
    const u = state.user || {};
    const canReports = u.isSuperAdmin || (u.permissions || []).includes("Reports.Read") || (u.permissions || []).includes("Reports.FullControl");
    if (canReports && window.GRC && window.GRC.modules && window.GRC.modules.executive) {
      window.GRC.renderModule("executive", $("app-content"), { api, escapeHtml, user: state.user });
      return;
    }
    $("app-content").innerHTML = `
      <div class="form-head d-md-flex mb-4 align-items-start">
        <div class="me-auto">
          <h2 class="text-black font-w600 mb-1">Welcome, ${escapeHtml(u.fullName || u.userName || "")}</h2>
          <p class="mb-0">G&amp;R Enterprise</p>
        </div>
      </div>
      ${card(`<p class="mb-0 text-muted">Use the menu to open your modules — everything you have access to is listed there.</p>`)}`;
  }

  function renderPlaceholder(slug, route) {
    $("app-content").innerHTML = `
      <div class="form-head d-md-flex mb-4 align-items-start">
        <div class="me-auto">
          <h2 class="text-black font-w600 mb-1">${escapeHtml(route.title)}</h2>
          <p class="mb-0">${escapeHtml(route.group)}</p>
        </div>
      </div>
      <div class="row"><div class="col-xl-8">
        ${card(`
          <div class="text-center py-5">
            <span class="grc-stat-ic bg-primary text-white mb-3 mx-auto" style="width:64px;height:64px;font-size:28px;"><i class="flaticon-381-layer-1"></i></span>
            <h4 class="card-title d-block mb-2">${escapeHtml(route.title)}</h4>
            <p class="mb-1">This module is part of <strong>Phase ${route.phase || "—"}</strong> of the build.</p>
            <p class="text-muted mb-0">The data model and API for it already exist; the screen is being built next.</p>
          </div>`)}
      </div></div>`;
  }

  const escapeHtml = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  // ── Auth ───────────────────────────────────────────────────────────────────
  // ── Cloudflare Turnstile (bot protection) — reusable across auth/forms ──
  const turnstile = { siteKey: null, widgetId: null, scriptLoading: null };
  function loadTurnstileScript() {
    if (window.turnstile) return Promise.resolve();
    if (turnstile.scriptLoading) return turnstile.scriptLoading;
    turnstile.scriptLoading = new Promise((res, rej) => {
      const s = document.createElement("script");
      s.src = "https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit";
      s.async = true; s.defer = true; s.onload = res; s.onerror = () => rej(new Error("Could not load the security check."));
      document.head.appendChild(s);
    });
    return turnstile.scriptLoading;
  }
  // Render into a given box + track its widget under a key, so login AND the forgot form can each host a widget.
  async function showTurnstile(boxId, key) {
    boxId = boxId || "login-turnstile"; key = key || "widgetId";
    if (!turnstile.siteKey) return;
    const box = $(boxId); if (!box) return;
    box.style.display = "flex";
    try {
      await loadTurnstileScript();
      if (turnstile[key] != null) { window.turnstile.reset(turnstile[key]); return; }
      turnstile[key] = window.turnstile.render(box, { sitekey: turnstile.siteKey, theme: "light", appearance: "always" });
    } catch (e) { /* the server still enforces it; the widget just failed to render */ }
  }
  function turnstileToken(key) {
    key = key || "widgetId";
    try { return turnstile[key] != null && window.turnstile ? window.turnstile.getResponse(turnstile[key]) : ""; } catch { return ""; }
  }
  function resetTurnstile(key) { key = key || "widgetId"; try { if (turnstile[key] != null && window.turnstile) window.turnstile.reset(turnstile[key]); } catch {} }
  // On the login screen, learn whether a CAPTCHA is required and show it up-front when configured to always.
  // Also learns whether email-OTP verification is on (→ show the Remember-Me checkbox with the real day count).
  async function initLoginSecurity() {
    try {
      const cfg = await api("/auth/security-config", { auth: false });
      if (cfg && cfg.turnstileEnabled && cfg.siteKey) { turnstile.siteKey = cfg.siteKey; if (cfg.captchaAlways) await showTurnstile(); }
      const wrap = $("login-remember-wrap");
      if (wrap && cfg && cfg.otpEnabled) {
        wrap.style.display = "flex";
        const lbl = $("login-remember-label");
        const G = window.GRC;
        if (lbl) lbl.textContent = (G && G.t ? G.t("Remember me") : "Remember me") + " (" + (cfg.rememberDays || 7) + (G && G.lang === "ar" ? " أيام)" : " days)");
      }
    } catch { /* non-blocking */ }
  }

  // Shared "we're in" handler for password login, OTP verify and Microsoft exchange.
  function adoptSession(out, passwordForForceChange) {
    state.token = out.accessToken; state.user = out.user;
    localStorage.setItem(TOKEN_KEY, state.token);
    localStorage.setItem(SESSION_KEY, "1");   // the refresh token is in an HttpOnly cookie set by the server
    // Forced password change (admin reset / first login): block the app until a new password is set.
    if (out.mustChangePassword) { forceChangePassword(passwordForForceChange || ""); return; }
    if (!location.hash) location.hash = "#dashboard";
    showShell();
  }

  async function login(ev) {
    ev.preventDefault();
    const err = $("login-error"); err.style.display = "none";
    const btn = $("login-btn"); btn.disabled = true; const oldTxt = btn.textContent; btn.textContent = "Signing in…";
    try {
      const out = await api("/auth/login", {
        method: "POST", auth: false,
        body: { userName: $("login-user").value.trim(), password: $("login-pass").value, captchaToken: turnstileToken() || null },
      });
      // Email OTP step: the password was right but the sign-in finishes with the emailed code.
      if (out && out.requiresOtp) { showOtp(out); return; }
      adoptSession(out, $("login-pass").value);
    } catch (e) {
      err.textContent = e.message || "Login failed"; err.style.display = "block";
      // Risk escalated (server says a security check is now required) or the token was used — (re)show + reset the widget.
      if (e.data && e.data.captchaRequired) { turnstile.siteKey = turnstile.siteKey || (await api("/auth/security-config", { auth: false }).then((c) => c.siteKey).catch(() => null)); await showTurnstile(); }
      else resetTurnstile();
    } finally {
      btn.disabled = false; btn.textContent = oldTxt;
    }
  }

  // ── Email OTP verification (login second step) ──
  const otpState = { challengeToken: null, resendsLeft: 0, timer: null };
  function showOtp(ch) {
    otpState.challengeToken = ch.challengeToken;
    otpState.resendsLeft = ch.resendsLeft == null ? 3 : ch.resendsLeft;
    showCard("otp-card");
    $("otp-email").textContent = ch.maskedEmail || "your email";
    $("otp-error").style.display = "none"; $("otp-info").style.display = "none";
    $("otp-code").value = ""; $("otp-btn").disabled = false;
    startResendCooldown(30);
    setTimeout(() => { try { $("otp-code").focus(); } catch (e) { /* ignore */ } }, 150);
  }
  function startResendCooldown(seconds) {
    const link = $("otp-resend"); if (!link) return;
    if (otpState.timer) clearInterval(otpState.timer);
    if (otpState.resendsLeft <= 0) { link.style.display = "none"; return; }
    link.style.display = "";
    let left = seconds;
    const G = window.GRC, base = G && G.t ? G.t("Resend code") : "Resend code";
    const tick = () => {
      if (left > 0) { link.textContent = base + " (" + left + ")"; link.style.pointerEvents = "none"; link.style.opacity = ".55"; left--; }
      else { link.textContent = base; link.style.pointerEvents = ""; link.style.opacity = ""; clearInterval(otpState.timer); otpState.timer = null; }
    };
    tick(); otpState.timer = setInterval(tick, 1000);
  }
  async function otpVerify(ev) {
    ev.preventDefault();
    const err = $("otp-error"); err.style.display = "none";
    const btn = $("otp-btn"); btn.disabled = true;
    try {
      const out = await api("/auth/otp/verify", {
        method: "POST", auth: false,
        body: { challengeToken: otpState.challengeToken, code: $("otp-code").value.trim(), rememberMe: !!($("login-remember") && $("login-remember").checked) },
      });
      adoptSession(out, $("login-pass").value);
    } catch (e) {
      err.textContent = e.message || "That code isn’t right."; err.style.display = "block";
      btn.disabled = false;
      if (e.data && e.data.expired) setTimeout(backToLogin, 2200);   // challenge dead → start over
      if ((e.message || "").indexOf("locked") >= 0) setTimeout(backToLogin, 2600);
    }
  }
  async function otpResend(ev) {
    ev.preventDefault();
    const err = $("otp-error"), info = $("otp-info"); err.style.display = "none"; info.style.display = "none";
    try {
      const out = await api("/auth/otp/resend", { method: "POST", auth: false, body: { challengeToken: otpState.challengeToken } });
      otpState.resendsLeft = out.resendsLeft == null ? otpState.resendsLeft - 1 : out.resendsLeft;
      const G = window.GRC;
      info.textContent = (G && G.t ? G.t("A new code was sent.") : "A new code was sent.");
      info.style.display = "block";
      startResendCooldown(30);
    } catch (e) { err.textContent = e.message || "Could not resend the code."; err.style.display = "block"; }
  }

  // ── My trusted devices (Remember-Me management) ──
  async function trustedDevices() {
    const G = window.GRC;
    if (!G || !G.modal) return;
    let rows = [];
    try { rows = ((await api("/auth/trusted-devices")).data) || []; } catch (e) { if (G.toast) G.toast(e.message, true); return; }
    const fmtD = (d) => (d || "").slice(0, 10);
    const body = rows.length
      ? `<p class="text-muted mb-3" style="font-size:13px;">These browsers skip the login verification code until they expire. Remove any you don't recognise.</p>
         <div class="table-responsive"><table class="table table-sm"><thead><tr><th>Device</th><th>Added</th><th>Expires</th><th></th></tr></thead><tbody>` +
        rows.map((r) => `<tr><td>${r.deviceName || "Device"}${r.isCurrent ? ' <span class="badge badge-info">this device</span>' : ""}<br><small class="text-muted">${r.ip || ""}</small></td>` +
          `<td>${fmtD(r.createdUtc)}</td><td>${fmtD(r.expiresUtc)}</td>` +
          `<td class="text-end"><button class="btn btn-xs btn-outline-danger" data-td="${r.id}">Remove</button></td></tr>`).join("") +
        `</tbody></table></div><div class="text-end mt-2"><button id="td-revoke-all" class="btn btn-sm btn-outline-danger">Revoke all devices</button></div>`
      : `<p class="text-muted mb-0">No trusted devices — tick “Remember me” after your next login verification to add this browser.</p>`;
    const m = G.modal("My trusted devices", body, "modal-lg");
    const save = m.find("#crud-save"); if (save) save.remove();
    m.el.querySelectorAll("[data-td]").forEach((b) => (b.onclick = async () => {
      try { await api("/auth/trusted-devices/" + b.dataset.td, { method: "DELETE" }); m.close(); if (G.toast) G.toast("Device removed — it will need the verification code next time.", false); trustedDevices(); }
      catch (e) { m.error(e.message); }
    }));
    const all = m.el.querySelector("#td-revoke-all");
    if (all) all.onclick = async () => {
      try { await api("/auth/trusted-devices/revoke-all", { method: "POST", body: {} }); m.close(); if (G.toast) G.toast("All trusted devices revoked.", false); }
      catch (e) { m.error(e.message); }
    };
  }

  // ── Password recovery: forgot password / reset via link / forced change ──
  function showCard(which) {
    ["login-card", "otp-card", "forgot-card", "reset-card"].forEach((id) => { const el = $(id); if (el) el.style.display = id === which ? "" : "none"; });
  }
  function showForgot() {
    hideSplash();
    $("login-overlay").style.display = "flex";
    showCard("forgot-card");
    $("forgot-error").style.display = "none"; $("forgot-success").style.display = "none";
    $("forgot-form").style.display = ""; $("forgot-btn").disabled = false; $("forgot-id").value = "";
    // The forgot form always shows Turnstile when it's configured (a public, abuse-prone endpoint).
    (async () => {
      try { const c = await api("/auth/security-config", { auth: false }); if (c && c.turnstileEnabled && c.siteKey) { turnstile.siteKey = c.siteKey; await showTurnstile("forgot-turnstile", "forgotWidgetId"); } }
      catch { /* server still enforces it */ }
    })();
  }
  function backToLogin() {
    if ((location.hash || "").indexOf("reset-password") >= 0) history.replaceState(null, "", location.pathname + location.search);
    showCard("login-card"); initLoginSecurity();
  }
  async function forgot(ev) {
    ev.preventDefault();
    const err = $("forgot-error"), ok = $("forgot-success"); err.style.display = "none"; ok.style.display = "none";
    const btn = $("forgot-btn"); btn.disabled = true; const t = btn.textContent; btn.textContent = "Sending…";
    try {
      const out = await api("/auth/forgot-password", { method: "POST", auth: false, body: { userNameOrEmail: $("forgot-id").value.trim(), captchaToken: turnstileToken("forgotWidgetId") || null } });
      ok.textContent = (out && out.message) || "If the account exists, password recovery instructions have been sent."; ok.style.display = "block";
      $("forgot-form").style.display = "none";
    } catch (e) {
      err.textContent = e.message || "Something went wrong. Please try again."; err.style.display = "block";
      if (e.data && e.data.captchaRequired) { turnstile.siteKey = turnstile.siteKey || (await api("/auth/security-config", { auth: false }).then((c) => c.siteKey).catch(() => null)); await showTurnstile("forgot-turnstile", "forgotWidgetId"); }
      else resetTurnstile("forgotWidgetId");
    } finally { btn.disabled = false; btn.textContent = t; }
  }
  // The emailed link is "…/#reset-password?token=XXX" — pull the token out of the hash fragment.
  function resetTokenFromHash() {
    const h = location.hash || ""; const q = h.indexOf("?"); if (q < 0) return "";
    try { return new URLSearchParams(h.slice(q + 1)).get("token") || ""; } catch { return ""; }
  }
  async function showReset() {
    hideSplash();
    $("login-overlay").style.display = "flex";
    showCard("reset-card");
    const inv = $("reset-invalid"), frm = $("reset-form");
    inv.style.display = "none"; frm.style.display = "none";
    $("reset-error").style.display = "none"; $("reset-success").style.display = "none";
    let valid = false;
    try { const r = await api("/auth/reset-password/validate?token=" + encodeURIComponent(resetTokenFromHash()), { auth: false }); valid = !!(r && r.valid); } catch { valid = false; }
    if (valid) { frm.style.display = ""; $("reset-btn").disabled = false; $("reset-pass").value = ""; $("reset-pass2").value = ""; }
    else inv.style.display = "block";
  }
  async function doReset(ev) {
    ev.preventDefault();
    const err = $("reset-error"), ok = $("reset-success"); err.style.display = "none"; ok.style.display = "none";
    const p1 = $("reset-pass").value, p2 = $("reset-pass2").value;
    if (p1 !== p2) { err.textContent = "The passwords don’t match."; err.style.display = "block"; return; }
    const btn = $("reset-btn"); btn.disabled = true; const t = btn.textContent; btn.textContent = "Saving…";
    try {
      await api("/auth/reset-password", { method: "POST", auth: false, body: { token: resetTokenFromHash(), newPassword: p1 } });
      $("reset-form").style.display = "none";
      ok.textContent = "Your password has been reset. Redirecting to sign in…"; ok.style.display = "block";
      setTimeout(backToLogin, 1800);
    } catch (e) { err.textContent = e.message || "Could not reset the password."; err.style.display = "block"; btn.disabled = false; btn.textContent = t; }
  }
  // Forced password change after login (admin reset / first login): a non-dismissable modal over the login screen.
  function forceChangePassword(currentPassword) {
    const G = window.GRC;
    if (!G || !G.modal) { showShell(); return; }   // fail open rather than lock the user out
    // The just-typed login password is passed in on the login path. When the gate fires MID-SESSION
    // (an admin flags an already-signed-in user), we don't know it — so ask for the current password too,
    // otherwise the server (which always verifies it) rejects every attempt and the user is wedged.
    const needCurrent = !currentPassword;
    const m = G.modal("Set a new password", `
      <p class="text-muted mb-3" style="font-size:13.5px;">For your security you must set a new password before continuing.</p>
      ${needCurrent ? `<div class="mb-3"><label class="form-label">Current password</label><input type="password" id="fc-cur" class="form-control" autocomplete="current-password"></div>` : ""}
      <div class="mb-3"><label class="form-label">New password</label><input type="password" id="fc-new" class="form-control" autocomplete="new-password"><small class="text-muted">At least 8 characters with an uppercase letter, a lowercase letter, a number and a special character.</small></div>
      <div class="mb-1"><label class="form-label">Confirm new password</label><input type="password" id="fc-cf" class="form-control" autocomplete="new-password"></div>`, "");
    if (m.el) m.el.querySelectorAll("[data-bs-dismiss], .btn-close").forEach((b) => (b.style.display = "none"));   // non-dismissable
    const save = m.find("#crud-save"); if (!save) { showShell(); return; }
    save.textContent = "Set password";
    save.onclick = async () => {
      const nw = m.find("#fc-new").value, cf = m.find("#fc-cf").value;
      const cur = needCurrent ? m.find("#fc-cur").value : currentPassword;
      if (needCurrent && !cur) { m.error("Enter your current password."); return; }
      if (nw !== cf) { m.error("The passwords don’t match."); return; }
      try {
        const res = await api("/auth/change-password", { method: "POST", body: { currentPassword: cur, newPassword: nw } });
        if (res && res.accessToken) { state.token = res.accessToken; localStorage.setItem(TOKEN_KEY, res.accessToken); localStorage.setItem(SESSION_KEY, "1"); }
        m.close();
        if (G.toast) G.toast("Password set. Welcome!", false);
        if (!location.hash) location.hash = "#dashboard";
        showShell();
      } catch (e) { m.error(e.message || "Could not set the password."); }
    };
  }

  function changePassword() {
    const G = window.GRC;
    if (!G || !G.modal) return;
    const m = G.modal("Change my password", `
      <div class="mb-3"><label class="form-label">Current password</label><input type="password" id="cp-cur" class="form-control" autocomplete="current-password"></div>
      <div class="mb-3"><label class="form-label">New password</label><input type="password" id="cp-new" class="form-control" autocomplete="new-password"><small class="text-muted">At least 8 characters, with letters and numbers.</small></div>
      <div class="mb-1"><label class="form-label">Confirm new password</label><input type="password" id="cp-cf" class="form-control" autocomplete="new-password"></div>`);
    m.find("#crud-save").addEventListener("click", async () => {
      const cur = m.find("#cp-cur").value, nw = m.find("#cp-new").value, cf = m.find("#cp-cf").value;
      if (nw !== cf) { m.error("The new passwords don't match."); return; }
      try {
        const res = await api("/auth/change-password", { method: "POST", body: { currentPassword: cur, newPassword: nw } });
        // The server rotated our session; adopt the fresh tokens so we stay signed in.
        if (res && res.accessToken) {
          state.token = res.accessToken;
          localStorage.setItem(TOKEN_KEY, res.accessToken);
          localStorage.setItem(SESSION_KEY, "1");   // server rotated the session + reset the HttpOnly cookie
        }
        m.close();
        if (G.toast) G.toast("Password changed. Other devices were signed out.", false);
      } catch (e) { m.error(e.message || "Could not change the password."); }
    });
  }

  // ── Sign in with Microsoft (Entra ID) ──
  // On return, the server put a one-time handoff code (or an error) in the URL hash. Redeem it for the
  // real token pair, then clean the URL. Returns true when it handled a Microsoft return (boot should stop).
  async function handleMicrosoftReturn() {
    const h = location.hash || "";
    const errM = h.match(/(?:^#|&)msautherror=([^&]*)/);
    const okM = h.match(/(?:^#|&)msauth=([^&]*)/);
    const clearHash = () => history.replaceState(null, "", location.pathname + location.search);
    const fail = (msg) => { clearHash(); showLogin(); const el = $("login-error"); if (el) { el.textContent = msg; el.style.display = "block"; } };
    if (errM) { fail(decodeURIComponent(errM[1] || "Microsoft sign-in failed.")); return true; }
    if (okM) {
      const code = decodeURIComponent(okM[1] || "");
      clearHash();
      try {
        const out = await api("/auth/microsoft/exchange", { method: "POST", auth: false, body: { code } });
        state.token = out.accessToken; state.user = out.user;
        localStorage.setItem(TOKEN_KEY, state.token);
        localStorage.setItem(SESSION_KEY, "1");
        location.hash = "#dashboard";
        showShell();
      } catch (e) { fail(e.message || "Microsoft sign-in failed."); }
      return true;
    }
    return false;
  }

  // Wire the "Sign in with Microsoft" button and reveal it only when the feature is configured + enabled.
  async function wireMicrosoftButton() {
    const wrap = $("ms-login-wrap"), btn = $("ms-login-btn");
    if (!btn) return;
    btn.addEventListener("click", () => { window.location.href = API + "/auth/microsoft/start"; });
    try { const s = await api("/auth/microsoft/status", { auth: false }); if (s && s.enabled && wrap) wrap.style.display = ""; }
    catch (e) { /* leave the button hidden if status can't be read */ }
  }

  function logout() {
    unregisterPushToken();   // best-effort: stop pushing to this browser for the user who's leaving
    state.token = null; state.user = null;
    localStorage.removeItem(TOKEN_KEY);
    localStorage.removeItem(SESSION_KEY);
    localStorage.removeItem(REFRESH_KEY);   // clear any legacy token too
    // Best-effort server-side revocation (the HttpOnly cookie carries the token) + cookie clear; don't block the UI.
    fetch(API + "/auth/logout", {
      method: "POST", headers: { "Content-Type": "application/json" },
      credentials: "same-origin", body: "{}",
    }).catch(() => {});
    showLogin();
  }

  // ── Boot ───────────────────────────────────────────────────────────────────
  async function boot() {
    // Resuming an existing session? Hide the login form up front and show a neutral splash, so reload /
    // deep-link navigation transitions straight into the app instead of flashing the sign-in screen.
    if (state.token || hasSession()) { $("login-overlay").style.display = "none"; showSplash(); }
    if (window.GRC && window.GRC.i18nReady) { try { await window.GRC.i18nReady; } catch (e) { /* i18n is best-effort */ } }
    $("login-form").addEventListener("submit", login);
    // Show/hide password eye: the theme's own handler only targets #dz-password (an id we don't use),
    // so wire it generically — any .show-pass toggles the password input sharing its wrapper.
    document.addEventListener("click", (e) => {
      const eye = e.target && e.target.closest ? e.target.closest(".show-pass") : null;
      if (!eye) return;
      const wrap = eye.closest(".position-relative") || eye.parentElement;
      const inp = wrap ? wrap.querySelector("input[type=password], input[type=text]") : null;
      if (!inp) return;
      inp.type = inp.type === "password" ? "text" : "password";
      eye.classList.toggle("active", inp.type === "text");
    });
    $("logout-link").addEventListener("click", logout);
    const cpw = $("changepw-link"); if (cpw) cpw.addEventListener("click", changePassword);
    const tdl = $("trusted-link"); if (tdl) tdl.addEventListener("click", trustedDevices);
    // Password recovery wiring (forgot / reset screens on the login overlay).
    const fwire = (id, fn, ev) => { const el = $(id); if (el) el.addEventListener(ev || "click", fn); };
    // Login OTP wiring (verification screen on the login overlay).
    fwire("otp-form", otpVerify, "submit");
    fwire("otp-resend", otpResend);
    fwire("otp-back", (e) => { e.preventDefault(); backToLogin(); });
    fwire("forgot-link", (e) => { e.preventDefault(); showForgot(); });
    fwire("forgot-back", (e) => { e.preventDefault(); backToLogin(); });
    fwire("forgot-form", forgot, "submit");
    fwire("reset-form", doReset, "submit");
    fwire("reset-back", (e) => { e.preventDefault(); backToLogin(); });
    fwire("reset-req-new", (e) => { e.preventDefault(); history.replaceState(null, "", location.pathname + location.search); showForgot(); });
    // Cross-tab sync: when another tab rotates (or clears) the tokens, adopt them so this tab doesn't
    // later present a stale, server-revoked token and trip reuse-detection / get bounced to login.
    window.addEventListener("storage", (e) => {
      if (e.key === TOKEN_KEY) state.token = e.newValue || null;   // adopt a sibling tab's rotated token, or clear when it logs out
    });
    window.addEventListener("hashchange", () => {
      if ((location.hash || "").indexOf("reset-password") >= 0) { showReset(); return; }   // opened a reset link
      if (state.token) router();
    });
    // Mobile nav: tap the backdrop, or pick a menu item, to close the off-canvas drawer.
    const closeNav = () => { const w = $("main-wrapper"); if (w) w.classList.remove("menu-toggle"); };
    const bd = $("grc-nav-backdrop"); if (bd) bd.addEventListener("click", closeNav);
    $("menu").addEventListener("click", (e) => { if (e.target.closest("a[href^='#']") && window.innerWidth <= 991) closeNav(); });
    // Drive the off-canvas drawer position directly (beats the theme's overlay CSS reliably).
    const dz = document.querySelector(".deznav");
    const syncMobileNav = () => {
      const w = $("main-wrapper");
      if (!w || !dz) return;
      const rtl = !!(window.GRC && window.GRC.isRtl && window.GRC.isRtl());
      const side = rtl ? "right" : "left", off = rtl ? "left" : "right";
      dz.style.removeProperty(off);
      if (window.innerWidth <= 991) dz.style.setProperty(side, w.classList.contains("menu-toggle") ? "0px" : "-300px", "important");
      else dz.style.removeProperty(side);
    };
    if ($("main-wrapper")) new MutationObserver(syncMobileNav).observe($("main-wrapper"), { attributes: true, attributeFilter: ["class"] });
    window.addEventListener("resize", syncMobileNav);
    syncMobileNav();
    // A Microsoft sign-in return (handoff code / error in the hash) takes precedence over any stored session.
    if (await handleMicrosoftReturn()) return;
    wireMicrosoftButton();
    // A password-reset link (…/#reset-password?token=…) shows the reset screen regardless of any stored session.
    if ((location.hash || "").indexOf("reset-password") >= 0) { await showReset(); return; }
    if (state.token || hasSession()) {
      try {
        if (!state.token) {                       // no access token but a session likely exists → mint one from the cookie
          const ok = await refreshSession();
          if (ok !== true) { showLogin(); return; }
        }
        state.user = await api("/auth/me");
        showShell();
      } catch { showLogin(); }
    } else {
      showLogin();
    }
  }
  boot();
})();
