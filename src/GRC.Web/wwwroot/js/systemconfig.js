// System Configuration center (#system-config): one place for every third-party integration —
// status overview, per-section editing (persisted through the hardened /company-profile endpoint,
// so all its validation + encrypt-on-write rules apply unchanged), Test Connection per integration,
// audited secret reveal, and encrypted configuration backup / restore.
(function () {
  const G = (window.GRC = window.GRC || {});
  const esc = (s) => (G.esc ? G.esc(s) : s == null ? "" : String(s));
  const T = (s) => (G.t ? G.t(s) : s);

  const SECTIONS = [
    { key: "company",   icon: "fa-building",     title: "Company Settings" },
    { key: "branding",  icon: "fa-palette",      title: "Branding" },
    { key: "smtp",      icon: "fa-envelope",     title: "Email (SMTP)", test: "smtp" },
    { key: "microsoft", icon: "fa-windows",      title: "Microsoft Login", test: "microsoft", brand: true },
    { key: "payment",   icon: "fa-credit-card",  title: "Payment Gateway", test: "upayments" },
    { key: "turnstile", icon: "fa-shield-halved",title: "Cloudflare Turnstile", test: "turnstile" },
    { key: "mobile",    icon: "fa-mobile-screen",title: "Mobile App & Push", test: "firebase" },
    { key: "security",  icon: "fa-lock",         title: "Security (Login OTP)" },
    { key: "backup",    icon: "fa-box-archive",  title: "Backup & Restore" },
  ];

  G.renderSystemConfig = async function (cfg, container, ctx) {
    container.innerHTML = `<div class="text-center py-5 text-muted">Loading…</div>`;
    let profile, overview;
    try {
      // ?images=false: skip the ~1.6 MB of base64 logos — this screen never edits images.
      [profile, overview] = await Promise.all([ctx.api("/company-profile?images=false"), ctx.api("/system-config/overview")]);
    } catch (e) { container.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return true; }
    // same permission semantics as crud.js's local can(): super admin or exact code or module FullControl
    const can = (code) => !ctx.user || ctx.user.isSuperAdmin ||
      (ctx.user.permissions || []).includes(code) ||
      (ctx.user.permissions || []).includes(code.split(".")[0] + ".FullControl");
    const canEdit = can("SystemConfig.Edit");
    const canTest = can("SystemConfig.Approve");
    const canFull = can("SystemConfig.FullControl");

    const stateOf = (k) => (overview.sections || []).find((s) => s.key === k) || {};
    const chip = (s) => {
      if (!s.configured) return `<span class="badge badge-warning light">${T("Not configured")}</span>`;
      const en = s.enabled ? `<span class="badge badge-success light">${T("Enabled")}</span>` : `<span class="badge badge-secondary light">${T("Off")}</span>`;
      let t = "";
      if (s.lastTest) {
        const lt = s.lastTest;
        t = lt.ok ? ` <span class="badge badge-outline-success" title="${esc((lt.whenUtc || "").slice(0, 16).replace("T", " "))}">${T("Test OK")}</span>`
                  : ` <span class="badge badge-outline-danger" title="${esc(lt.error || "")}">${T("Test failed")}</span>`;
      }
      return en + t;
    };

    container.innerHTML = `
      <div class="form-head d-md-flex mb-3 align-items-start">
        <div class="me-auto">
          <h2 class="text-black font-w600 mb-1">${T("System Configuration")}</h2>
          <p class="mb-0 text-muted">${T("All third-party integrations, credentials and environment settings in one secure place. Secrets are encrypted at rest and never shown unless you reveal them (every reveal is recorded).")}</p>
        </div>
      </div>
      <div class="row">
        <div class="col-lg-3 mb-3">
          <div class="card mb-0"><div class="list-group list-group-flush" id="sc-nav">
            ${SECTIONS.map((s, i) => `<a href="javascript:void(0)" data-sec="${s.key}" class="list-group-item list-group-item-action d-flex justify-content-between align-items-center ${i === 0 ? "active" : ""}">
              <span><i class="fa ${s.brand ? "fa-brands" : "fa-solid"} ${s.icon} me-2"></i>${T(s.title)}</span>
              <span class="sc-chip" data-chip="${s.key}"></span></a>`).join("")}
          </div></div>
          <p class="small text-muted mt-2 mb-0">${T("Development and production are separate databases — every value here belongs to THIS environment only, so production credentials can never leak into development.")}</p>
        </div>
        <div class="col-lg-9"><div class="card"><div class="card-body" id="sc-body"></div></div></div>
      </div>`;

    const body = container.querySelector("#sc-body");
    const refreshChips = () => SECTIONS.forEach((s) => {
      const el = container.querySelector(`[data-chip="${s.key}"]`);
      if (el) el.innerHTML = chip(stateOf(s.key));
    });
    refreshChips();

    const input = (id, label, val, o = {}) => `
      <div class="mb-2 ${o.half ? "col-md-6" : "col-12"}">
        <label class="form-label mb-1">${T(label)}${o.help ? ` <small class="text-muted">— ${T(o.help)}</small>` : ""}</label>
        <input id="${id}" type="${o.type || "text"}" class="form-control form-control-sm" value="${esc(val ?? "")}" ${o.ph ? `placeholder="${esc(o.ph)}"` : ""} ${canEdit ? "" : "disabled"}>
      </div>`;
    const check = (id, label, val) => `
      <div class="form-check form-switch mb-2 col-12">
        <input id="${id}" class="form-check-input" type="checkbox" ${val ? "checked" : ""} ${canEdit ? "" : "disabled"}>
        <label class="form-check-label" for="${id}">${T(label)}</label>
      </div>`;
    // Secret field: value is never in the DOM until the admin explicitly reveals it (audited server-side).
    const secret = (id, label, isSet, field) => `
      <div class="mb-2 col-md-6">
        <label class="form-label mb-1">${T(label)}</label>
        <div class="input-group input-group-sm">
          <input id="${id}" type="password" class="form-control" placeholder="${isSet ? "••••••••  (" + T("saved") + ")" : T("not set")}" autocomplete="new-password" ${canEdit ? "" : "disabled"}>
          ${canFull && isSet ? `<button class="btn btn-outline-secondary" type="button" data-reveal="${field}" data-target="${id}" title="${T("Reveal (recorded in the activity log)")}"><i class="fa fa-eye"></i></button>
          <button class="btn btn-outline-secondary" type="button" data-copy="${id}" title="${T("Copy")}"><i class="fa fa-copy"></i></button>` : ""}
        </div>
        <small class="text-muted">${T("Leave blank to keep the saved value.")}</small>
      </div>`;
    const testBtn = (t) => canTest ? `<button class="btn btn-outline-primary btn-sm" data-test="${t}"><i class="fa fa-plug me-1"></i>${T("Test connection")}</button>` : "";
    const saveBtn = () => canEdit ? `<button class="btn btn-primary btn-sm me-2" data-save><i class="fa fa-save me-1"></i>${T("Save")}</button>` : "";
    const result = `<div id="sc-result" class="mt-3"></div>`;
    const v = (id) => body.querySelector("#" + id)?.value?.trim() || null;
    const b = (id) => !!body.querySelector("#" + id)?.checked;
    const n = (id, d) => { const x = parseFloat(body.querySelector("#" + id)?.value); return isNaN(x) ? d : x; };

    const show = (ok, msg) => {
      body.querySelector("#sc-result").innerHTML =
        `<div class="alert alert-${ok ? "success" : "danger"} py-2 mb-0">${esc(msg)}</div>`;
    };

    // Save = merge this section's edits into the FULL saved profile and PUT it (the endpoint
    // replaces the whole row). Secrets are only included when a fresh value was typed.
    async function saveProfile(patch) {
      const base = {
        name: profile.name, address: profile.address, taxNumber: profile.taxNumber, currency: profile.currency,
        defaultVatPct: profile.defaultVatPct, defaultRetentionPct: profile.defaultRetentionPct,
        phone: profile.phone, email: profile.email, website: profile.website, brandColor: profile.brandColor,
        // images deliberately ABSENT: the PUT treats a missing image field as "keep the stored one"
        backgroundLogoOpacity: profile.backgroundLogoOpacity,
        smtpEnabled: profile.smtpEnabled, smtpHost: profile.smtpHost, smtpPort: profile.smtpPort, smtpUseSsl: profile.smtpUseSsl,
        smtpUsername: profile.smtpUsername, smtpFromEmail: profile.smtpFromEmail, smtpFromName: profile.smtpFromName,
        microsoftAuthEnabled: profile.microsoftAuthEnabled, microsoftTenantId: profile.microsoftTenantId, microsoftClientId: profile.microsoftClientId,
        turnstileEnabled: profile.turnstileEnabled, turnstileSiteKey: profile.turnstileSiteKey, captchaFailThreshold: profile.captchaFailThreshold,
        otpEnabled: profile.otpEnabled, otpLength: profile.otpLength, otpExpiryMinutes: profile.otpExpiryMinutes,
        otpMaxAttempts: profile.otpMaxAttempts, otpMaxResends: profile.otpMaxResends, otpRememberDays: profile.otpRememberDays,
        budgetControlMode: profile.budgetControlMode, budgetWarnThresholdPct: profile.budgetWarnThresholdPct,
        pushEnabled: profile.pushEnabled,
        upayEnabled: profile.upayEnabled, upayBaseUrl: profile.upayBaseUrl, upayMultivendor: profile.upayMultivendor,
        upaySubMerchantIban: profile.upaySubMerchantIban, upayCommissionFixed: profile.upayCommissionFixed,
      };
      profile = await ctx.api("/company-profile", { method: "PUT", body: Object.assign(base, patch) });
      overview = await ctx.api("/system-config/overview");
      refreshChips();
    }

    async function runTest(t) {
      const btn = body.querySelector(`[data-test]`);
      if (btn) { btn.disabled = true; btn.innerHTML = `<span class="spinner-border spinner-border-sm me-1"></span>${T("Testing…")}`; }
      try {
        const r = await ctx.api(`/system-config/test/${t}`, { method: "POST", body: {} });
        show(r.ok, r.ok ? (r.note || r.to ? T("Test passed") + (r.to ? " → " + r.to : " — " + (r.note || "")) : T("Test passed")) : (r.error || T("Test failed")));
        overview = await ctx.api("/system-config/overview"); refreshChips();
      } catch (e) { show(false, e.message); }
      if (btn) { btn.disabled = false; btn.innerHTML = `<i class="fa fa-plug me-1"></i>${T("Test connection")}`; }
    }

    const renderers = {
      company: () => `
        <h4>${T("Company Settings")}</h4><div class="row">
        ${input("c-name", "Company name", profile.name, { half: 1 })}
        ${input("c-currency", "Currency", profile.currency, { half: 1 })}
        ${input("c-address", "Address", profile.address)}
        ${input("c-phone", "Phone", profile.phone, { half: 1 })}
        ${input("c-email", "Email", profile.email, { half: 1 })}
        ${input("c-website", "Website", profile.website, { half: 1 })}
        ${input("c-tax", "Tax number", profile.taxNumber, { half: 1 })}
        </div>${saveBtn()}${result}`,
      branding: () => `
        <h4>${T("Branding")}</h4>
        <p class="text-muted small">${T("Colors and identity used across the ERP, PDF documents and emails. Logo and stamp/signature image uploads stay on the Company & Branding screen.")}</p>
        <div class="row">
        ${input("br-color", "Brand color (hex)", profile.brandColor, { half: 1, ph: "#2E7BF6" })}
        ${input("br-opacity", "PDF background logo opacity (%)", profile.backgroundLogoOpacity, { half: 1, type: "number" })}
        </div>
        <a href="#settings" class="btn btn-outline-secondary btn-sm me-2">${T("Open Company & Branding (logos & images)")}</a>
        ${saveBtn()}${result}`,
      smtp: () => `
        <h4>${T("Email (SMTP)")}</h4><div class="row">
        ${check("sm-en", "Email sending enabled", profile.smtpEnabled)}
        ${input("sm-host", "SMTP server", profile.smtpHost, { half: 1 })}
        ${input("sm-port", "Port", profile.smtpPort, { half: 1, type: "number" })}
        ${check("sm-ssl", "Use SSL/TLS", profile.smtpUseSsl)}
        ${input("sm-user", "Username", profile.smtpUsername, { half: 1 })}
        ${secret("sm-pass", "Password", profile.smtpHasPassword, "SmtpPassword")}
        ${input("sm-from", "From email", profile.smtpFromEmail, { half: 1 })}
        ${input("sm-fromname", "From name", profile.smtpFromName, { half: 1 })}
        </div>${saveBtn()}${testBtn("smtp")}${result}`,
      microsoft: () => `
        <h4>${T("Microsoft Login")}</h4>
        <p class="text-muted small">${T("Sign in with Microsoft (Entra ID). Create an app registration in the Azure portal, then paste its details here.")}</p>
        <div class="row">
        ${check("ms-en", "Microsoft login enabled", profile.microsoftAuthEnabled)}
        ${input("ms-tenant", "Tenant ID", profile.microsoftTenantId, { half: 1, help: "GUID; blank = any organization" })}
        ${input("ms-client", "Client ID", profile.microsoftClientId, { half: 1 })}
        ${secret("ms-secret", "Client secret", profile.microsoftHasSecret, "MicrosoftClientSecret")}
        <div class="col-12"><small class="text-muted">${T("Redirect URL for the Azure portal")}: <code>${esc(location.origin)}/api/v1/auth/microsoft/callback</code></small></div>
        </div>${saveBtn()}${testBtn("microsoft")}${result}`,
      payment: () => `
        <h4>${T("Payment Gateway (UPayments)")}</h4><div class="row">
        ${check("up-en", "Online payments enabled", profile.upayEnabled)}
        ${input("up-url", "Gateway URL", profile.upayBaseUrl, { half: 1, help: "sandbox URL = test environment, live URL = production" , ph: "https://uapi.upayments.com/api/v1"})}
        ${secret("up-token", "API token", profile.upayHasToken, "UpayApiToken")}
        ${check("up-multi", "Multivendor split", profile.upayMultivendor)}
        ${input("up-iban", "Sub-merchant IBAN", profile.upaySubMerchantIban, { half: 1 })}
        ${input("up-comm", "Fixed commission (KD)", profile.upayCommissionFixed, { half: 1, type: "number" })}
        </div>${saveBtn()}${testBtn("upayments")}${result}`,
      turnstile: () => `
        <h4>${T("Cloudflare Turnstile")}</h4><div class="row">
        ${check("ts-en", "CAPTCHA on login enabled", profile.turnstileEnabled)}
        ${input("ts-site", "Site key", profile.turnstileSiteKey, { half: 1 })}
        ${secret("ts-secret", "Secret key", profile.turnstileHasSecret, "TurnstileSecretKey")}
        ${input("ts-thresh", "Show CAPTCHA after N failed logins (0 = always)", profile.captchaFailThreshold, { half: 1, type: "number" })}
        </div>${saveBtn()}${testBtn("turnstile")}${result}`,
      mobile: () => `
        <h4>${T("Mobile App & Push")}</h4><div class="row">
        ${check("mb-push", "Push notifications enabled", profile.pushEnabled)}
        <div class="col-12 mb-2"><small class="text-muted">${T("Server Firebase status")}: ${profile.pushConfigured ? `<span class="text-success">${T("configured")}</span>` : `<span class="text-danger">${T("service-account file missing on the server")}</span>`}</small></div>
        </div>
        <a href="#mobile-app-versions" class="btn btn-outline-secondary btn-sm me-2">${T("App versions & force-update gate")}</a>
        <a href="#mobile-devices" class="btn btn-outline-secondary btn-sm me-2">${T("Registered devices")}</a>
        ${saveBtn()}${testBtn("firebase")}${result}`,
      security: () => `
        <h4>${T("Security — Login OTP")}</h4><div class="row">
        ${check("ot-en", "Email OTP on login", profile.otpEnabled)}
        ${input("ot-len", "Code length", profile.otpLength, { half: 1, type: "number" })}
        ${input("ot-exp", "Code expiry (minutes)", profile.otpExpiryMinutes, { half: 1, type: "number" })}
        ${input("ot-att", "Max attempts", profile.otpMaxAttempts, { half: 1, type: "number" })}
        ${input("ot-res", "Max resends", profile.otpMaxResends, { half: 1, type: "number" })}
        ${input("ot-rem", "Trust this device (days)", profile.otpRememberDays, { half: 1, type: "number" })}
        </div>${saveBtn()}${result}`,
      backup: () => `
        <h4>${T("Backup & Restore")}</h4>
        <p class="text-muted small">${T("Exports contain EVERY setting including secrets, encrypted with this server's key — the file is unreadable anywhere else. A snapshot is taken automatically before every import or restore.")}</p>
        ${canFull ? `
        <button class="btn btn-primary btn-sm me-2" data-export><i class="fa fa-download me-1"></i>${T("Export configuration")}</button>
        <button class="btn btn-outline-primary btn-sm" data-importbtn><i class="fa fa-upload me-1"></i>${T("Import configuration")}</button>
        <input type="file" id="bk-file" accept=".grccfg" class="d-none">
        <h5 class="mt-4">${T("Snapshots")}</h5>
        <div id="bk-snaps" class="text-muted">${T("Loading…")}</div>` : `<div class="alert alert-secondary">${T("Backup and restore need full System Configuration control.")}</div>`}
        ${result}`,
    };

    const patches = {
      company: () => ({ name: v("c-name"), currency: v("c-currency"), address: v("c-address"), phone: v("c-phone"), email: v("c-email"), website: v("c-website"), taxNumber: v("c-tax") }),
      branding: () => ({ brandColor: v("br-color"), backgroundLogoOpacity: n("br-opacity", 50) }),
      smtp: () => ({ smtpEnabled: b("sm-en"), smtpHost: v("sm-host"), smtpPort: n("sm-port", 587), smtpUseSsl: b("sm-ssl"), smtpUsername: v("sm-user"), smtpPassword: v("sm-pass"), smtpFromEmail: v("sm-from"), smtpFromName: v("sm-fromname") }),
      microsoft: () => ({ microsoftAuthEnabled: b("ms-en"), microsoftTenantId: v("ms-tenant"), microsoftClientId: v("ms-client"), microsoftClientSecret: v("ms-secret") }),
      payment: () => ({ upayEnabled: b("up-en"), upayBaseUrl: v("up-url"), upayApiToken: v("up-token"), upayMultivendor: b("up-multi"), upaySubMerchantIban: v("up-iban"), upayCommissionFixed: n("up-comm", 0) }),
      turnstile: () => ({ turnstileEnabled: b("ts-en"), turnstileSiteKey: v("ts-site"), turnstileSecretKey: v("ts-secret"), captchaFailThreshold: n("ts-thresh", 0) }),
      mobile: () => ({ pushEnabled: b("mb-push") }),
      security: () => ({ otpEnabled: b("ot-en"), otpLength: n("ot-len", 6), otpExpiryMinutes: n("ot-exp", 10), otpMaxAttempts: n("ot-att", 5), otpMaxResends: n("ot-res", 3), otpRememberDays: n("ot-rem", 7) }),
    };

    let currentSection = "company";
    async function openSection(key) {
      currentSection = key;
      container.querySelectorAll("#sc-nav a").forEach((a) => a.classList.toggle("active", a.dataset.sec === key));
      body.innerHTML = renderers[key]();
      if (key === "backup" && canFull) loadSnapshots();
    }

    async function loadSnapshots() {
      const el = body.querySelector("#bk-snaps");
      try {
        const snaps = await ctx.api("/system-config/snapshots");
        el.innerHTML = !snaps.length ? T("No snapshots yet.") : `<table class="table table-sm"><tbody>
          ${snaps.map((s) => `<tr><td>${esc((s.takenAtUtc || "").slice(0, 16).replace("T", " "))} UTC</td>
            <td>${esc(T(s.reason))}</td><td>${esc(s.by)}</td>
            <td class="text-end"><button class="btn btn-outline-danger btn-xs" data-restore="${s.id}">${T("Restore")}</button></td></tr>`).join("")}
        </tbody></table>`;
      } catch (e) { el.innerHTML = `<span class="text-danger">${esc(e.message)}</span>`; }
    }

    container.addEventListener("click", async (ev) => {
      const nav = ev.target.closest("[data-sec]");
      if (nav) return openSection(nav.dataset.sec);
      const t = ev.target.closest("[data-test]");
      if (t) return runTest(t.dataset.test);
      const s = ev.target.closest("[data-save]");
      if (s) {
        s.disabled = true;
        try { await saveProfile(patches[currentSection]()); show(true, T("Saved.")); openSection(currentSection); }
        catch (e) { show(false, e.message); }
        s.disabled = false; return;
      }
      const r = ev.target.closest("[data-reveal]");
      if (r) {
        try {
          const res = await ctx.api("/system-config/reveal", { method: "POST", body: { field: r.dataset.reveal } });
          const inp = body.querySelector("#" + r.dataset.target);
          if (res.error) return show(false, res.error);
          if (inp && res.set) { inp.type = "text"; inp.value = res.value || ""; }
        } catch (e) { show(false, e.message); }
        return;
      }
      const c = ev.target.closest("[data-copy]");
      if (c) {
        const inp = body.querySelector("#" + c.dataset.copy);
        if (inp && inp.value) { try { await navigator.clipboard.writeText(inp.value); show(true, T("Copied.")); } catch { } }
        return;
      }
      const ex = ev.target.closest("[data-export]");
      if (ex) {
        try {
          const r2 = await ctx.api("/system-config/export");
          const a = document.createElement("a");
          a.href = URL.createObjectURL(new Blob([r2.blob], { type: "application/octet-stream" }));
          a.download = r2.fileName; a.click(); URL.revokeObjectURL(a.href);
          show(true, T("Configuration exported (encrypted)."));
        } catch (e) { show(false, e.message); }
        return;
      }
      const ib = ev.target.closest("[data-importbtn]");
      if (ib) return body.querySelector("#bk-file").click();
      const rs = ev.target.closest("[data-restore]");
      if (rs) {
        if (!confirm(T("Restore this snapshot? Current settings are snapshotted first, then replaced."))) return;
        try {
          const r3 = await ctx.api(`/system-config/snapshots/${rs.dataset.restore}/restore`, { method: "POST", body: {} });
          show(true, T("Restored.") + ` (${r3.applied})`);
          profile = await ctx.api("/company-profile");
          overview = await ctx.api("/system-config/overview"); refreshChips(); loadSnapshots();
        } catch (e) { show(false, e.message); }
        return;
      }
    });

    container.addEventListener("change", async (ev) => {
      if (ev.target.id !== "bk-file" || !ev.target.files?.length) return;
      const text = (await ev.target.files[0].text()).trim();
      ev.target.value = "";
      if (!confirm(T("Import this configuration? Current settings are snapshotted first, then replaced."))) return;
      try {
        const r = await ctx.api("/system-config/import", { method: "POST", body: { blob: text } });
        show(true, T("Imported.") + ` (${r.applied})`);
        profile = await ctx.api("/company-profile");
        overview = await ctx.api("/system-config/overview"); refreshChips(); loadSnapshots();
      } catch (e) { show(false, e.message); }
    });

    openSection("company");
    return true;
  };
})();
