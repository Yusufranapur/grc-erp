// G&R Enterprise — Site Survey (Pro) custom page.
// Structured pre-construction survey: checklist by section, measurement lines, photo evidence,
// GPS + dual sign-off, PDF report, and "Create BOQ from measurements". Uses helpers on window.GRC.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});
  const esc = (s) => G.esc(s);
  const t = (s) => (G.t ? G.t(s) : s);
  const can = (ctx, code) => G.can ? G.can(ctx, code) : true;
  const ANSWERS = [["Yes", "success"], ["No", "danger"], ["NotApplicable", "secondary"]];
  const ANS_LABEL = { Yes: "Yes", No: "No", NotApplicable: "N/A", Unanswered: "—" };

  // ── Mapping helpers (Leaflet self-hosted under /vendor/leaflet — the strict CSP stays intact;
  //    only the OSM tile images and the two keyless APIs below are allowed out) ──
  const KUWAIT = [29.3759, 47.9774];
  let leafletReady = null;
  function loadLeaflet() {
    if (window.L) return Promise.resolve();
    if (leafletReady) return leafletReady;
    leafletReady = new Promise((resolve, reject) => {
      const css = document.createElement("link");
      css.rel = "stylesheet"; css.href = "/vendor/leaflet/leaflet.css";
      document.head.appendChild(css);
      const js = document.createElement("script");
      js.src = "/vendor/leaflet/leaflet.js";
      js.onload = () => {
        L.Icon.Default.mergeOptions({ iconUrl: "/vendor/leaflet/images/marker-icon.png", iconRetinaUrl: "/vendor/leaflet/images/marker-icon-2x.png", shadowUrl: "/vendor/leaflet/images/marker-shadow.png" });
        resolve();
      };
      js.onerror = () => reject(new Error("Map library failed to load"));
      document.head.appendChild(js);
    });
    return leafletReady;
  }
  function osmTiles(map) {
    L.tileLayer("https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png", { maxZoom: 19, attribution: "© OpenStreetMap" }).addTo(map);
  }
  // Planar shoelace with metres-per-degree scaling — accurate to well under 1% at plot scale.
  function polygonAreaM2(pts) {
    if (!pts || pts.length < 3) return 0;
    const latAvg = pts.reduce((a, p) => a + p[0], 0) / pts.length * Math.PI / 180;
    const mx = 111320 * Math.cos(latAvg), my = 110540;
    let a = 0;
    for (let i = 0; i < pts.length; i++) {
      const [y1, x1] = pts[i], [y2, x2] = pts[(i + 1) % pts.length];
      a += (x1 * mx) * (y2 * my) - (x2 * mx) * (y1 * my);
    }
    return Math.abs(a / 2);
  }
  // WMO weather codes → short site-log text (open-meteo "current" endpoint).
  const WMO = { 0: "Clear", 1: "Mostly clear", 2: "Partly cloudy", 3: "Overcast", 45: "Fog", 48: "Fog", 51: "Drizzle", 61: "Rain", 63: "Rain", 65: "Heavy rain", 80: "Showers", 95: "Thunderstorm" };
  async function fetchWeather(lat, lng) {
    const r = await fetch(`https://api.open-meteo.com/v1/forecast?latitude=${lat}&longitude=${lng}&current=temperature_2m,weather_code,wind_speed_10m`);
    const j = await r.json();
    const c = j.current || {};
    return `${WMO[c.weather_code] || "—"} · ${Math.round(c.temperature_2m)}°C · ${t("wind")} ${Math.round(c.wind_speed_10m)} km/h`;
  }
  async function reverseGeocode(lat, lng) {
    const r = await fetch(`https://nominatim.openstreetmap.org/reverse?format=jsonv2&lat=${lat}&lon=${lng}&accept-language=en`);
    const j = await r.json();
    return j.display_name || "";
  }

  G.renderSiteSurvey = function (cfg, container, ctx) {
    if (ctx.deepId) { const id = Number(ctx.deepId); ctx.deepId = null; if (id > 0) return detail(id, container, ctx); }
    return list(container, ctx);
  };

  // ── List ──
  async function list(container, ctx) {
    container.innerHTML = `<div class="form-head d-md-flex mb-3 align-items-start">
        <div class="me-auto"><h2 class="text-black font-w600 mb-1">${t("Site Surveys")}</h2><p class="mb-0">${t("Pre-construction site visits")}</p></div>
        <div>
          <button class="btn btn-outline-primary me-1" id="ss-mapview"><i class="fa fa-map-location-dot me-2"></i>${t("Map")}</button>
          ${can(ctx, "SiteSurveys.Create") ? `<button class="btn btn-primary" id="ss-new"><i class="fa fa-plus me-2"></i>${t("New survey")}</button>` : ""}
        </div>
      </div>
      <div class="card" id="ss-listmap-card" style="display:none"><div class="card-body"><div id="ss-listmap" style="height:380px;border-radius:8px"></div></div></div>
      <div class="card"><div class="card-body"><div class="table-responsive"><table class="table table-hover verticle-middle">
        <thead><tr><th>${t("No.")}</th><th>${t("Inquiry")}</th><th>${t("Date")}</th><th>${t("Status")}</th><th class="text-end">${t("Open issues")}</th><th class="text-end"></th></tr></thead>
        <tbody id="ss-rows"><tr><td colspan="6" class="text-center text-muted py-4">${t("Loading…")}</td></tr></tbody>
      </table></div></div></div>`;
    if (can(ctx, "SiteSurveys.Create")) container.querySelector("#ss-new").onclick = () => detail(0, container, ctx);
    let res; try { res = await ctx.api("/site-surveys?pageSize=100"); } catch (e) { container.querySelector("#ss-rows").innerHTML = `<tr><td colspan="6" class="text-danger">${esc(e.message)}</td></tr>`; return; }
    const rows = res.data || [];
    container.querySelector("#ss-rows").innerHTML = rows.length ? rows.map((s) => `<tr data-open="${s.id}" style="cursor:pointer">
        <td class="fw-bold text-primary">${esc(s.surveyNo)}</td><td>${esc(s.inquiryName || "—")}</td>
        <td>${esc((s.surveyDate || "").slice(0, 10))}</td><td>${G.cell(s.status === "Approved" ? "Approved" : "Draft", "status")}</td>
        <td class="text-end">${s.openIssues > 0 ? `<span class="badge badge-warning">${s.openIssues}</span>` : "0"}</td>
        <td class="text-end"><button class="btn btn-xs btn-outline-primary" data-open="${s.id}"><i class="fa fa-folder-open me-1"></i>${t("Open")}</button></td></tr>`).join("")
      : `<tr><td colspan="6" class="text-center text-muted py-4">${t("No site surveys yet.")}</td></tr>`;
    container.querySelectorAll("[data-open]").forEach((el) => el.onclick = () => detail(Number(el.dataset.open), container, ctx));

    // Map view: every survey with a site pin, colored by status; click a pin to open it.
    let listMap = null;
    container.querySelector("#ss-mapview").onclick = async () => {
      const card = container.querySelector("#ss-listmap-card");
      const show = card.style.display === "none";
      card.style.display = show ? "" : "none";
      if (!show || listMap) return;
      try { await loadLeaflet(); } catch (e) { return G.toast(e.message, true); }
      const pinned = rows.filter((s) => s.siteLat != null && s.siteLng != null);
      listMap = L.map(container.querySelector("#ss-listmap")).setView(pinned[0] ? [pinned[0].siteLat, pinned[0].siteLng] : KUWAIT, pinned.length ? 12 : 10);
      osmTiles(listMap);
      const pts = [];
      pinned.forEach((s) => {
        const mk = L.circleMarker([s.siteLat, s.siteLng], { radius: 9, weight: 2, color: "#fff", fillOpacity: 0.9, fillColor: s.status === "Approved" ? "#3AC977" : "#2E7BF6" }).addTo(listMap);
        mk.bindPopup(`<b>${esc(s.surveyNo)}</b><br>${esc(s.inquiryName || "")}<br><a href="#site-surveys/${s.id}">${t("Open")}</a>`);
        pts.push([s.siteLat, s.siteLng]);
      });
      if (pts.length > 1) listMap.fitBounds(pts, { padding: [30, 30] });
      if (!pts.length) G.toast(t("No surveys have a site pin yet — open a survey and pin it on the map."), true);
    };
    return true;
  }

  // ── Detail / editor ──
  async function detail(id, container, ctx) {
    const isNew = !id;
    let s = null, inquiries = [], people = [];
    try {
      inquiries = (await ctx.api("/inquiries?pageSize=1000")).data || [];
      try { people = (await ctx.api("/users/approvers")).data || []; } catch (e) { people = []; }
      if (!isNew) s = await ctx.api("/site-surveys/" + id);
    } catch (e) { container.innerHTML = `<div class="alert alert-danger">${esc(e.message)}</div>`; return; }

    // Working model (mutated in place; saved on Save).
    const m = s ? JSON.parse(JSON.stringify(s)) : {
      inquiryId: inquiries[0] ? inquiries[0].id : null, surveyDate: new Date().toISOString().slice(0, 10),
      weather: "", siteAccessNotes: "", participants: "", clientRepName: "", notes: "",
      checklist: [], measurementLines: [], status: "Draft",
    };
    const locked = m.status === "Approved";
    const editable = !locked && can(ctx, isNew ? "SiteSurveys.Create" : "SiteSurveys.Edit");

    const back = () => list(container, ctx);
    container.innerHTML = `
      <div class="form-head d-md-flex mb-3 align-items-start">
        <div class="me-auto">
          <button class="btn btn-light btn-sm mb-2" id="ss-back"><i class="fa fa-arrow-left me-1"></i>${t("Site Surveys")}</button>
          <h2 class="text-black font-w600 mb-0">${esc(m.surveyNo || t("New survey"))} ${G.cell(locked ? "Approved" : "Draft", "status")}</h2>
          ${m.completedAtUtc ? `<p class="mb-0 text-muted">${t("Signed off")} · ${esc((m.completedAtUtc || "").slice(0, 16).replace("T", " "))}${m.gpsLat ? " · GPS " + (+m.gpsLat).toFixed(5) + ", " + (+m.gpsLng).toFixed(5) : ""}</p>` : ""}
        </div>
        <div class="mt-2" id="ss-actions"></div>
      </div>
      <div id="ss-body"></div>`;
    container.querySelector("#ss-back").onclick = back;
    const body = container.querySelector("#ss-body");
    const actions = container.querySelector("#ss-actions");

    // Action buttons.
    const btns = [];
    if (editable) btns.push(`<button class="btn btn-primary me-1" id="ss-save"><i class="fa fa-save me-1"></i>${t("Save")}</button>`);
    if (!isNew && editable && !locked) btns.push(`<button class="btn btn-success me-1" id="ss-complete"><i class="fa fa-signature me-1"></i>${t("Complete & sign")}</button>`);
    if (!isNew) btns.push(`<button class="btn btn-outline-primary me-1" id="ss-pdf"><i class="fa fa-file-pdf me-1"></i>${t("PDF report")}</button>`);
    if (!isNew) btns.push(`<button class="btn btn-outline-secondary me-1" id="ss-photos"><i class="fa fa-camera me-1"></i>${t("Photos")}</button>`);
    if (!isNew && can(ctx, "Boq.Create")) btns.push(`<button class="btn btn-outline-info me-1" id="ss-boq"><i class="fa fa-list-ol me-1"></i>${t("Create BOQ")}</button>`);
    if (!isNew && locked && ctx.user && ctx.user.isSuperAdmin) btns.push(`<button class="btn btn-outline-warning" id="ss-reopen"><i class="fa fa-lock-open me-1"></i>${t("Reopen")}</button>`);
    actions.innerHTML = btns.join("");

    const dis = editable ? "" : "disabled";
    const inqOpts = inquiries.map((i) => `<option value="${i.id}" ${m.inquiryId == i.id ? "selected" : ""}>${esc(i.inquiryNo + " · " + (i.projectName || ""))}</option>`).join("");
    body.innerHTML = `
      <div class="card"><div class="card-body">
        <div class="row">
          <div class="col-md-4 mb-3"><label class="form-label">${t("Inquiry")}</label><select id="f-inq" class="form-control" ${dis} ${isNew ? "" : "disabled"}>${inqOpts}</select></div>
          <div class="col-md-2 mb-3"><label class="form-label">${t("Survey date")}</label><input id="f-date" type="date" class="form-control" value="${esc((m.surveyDate || "").slice(0, 10))}" ${dis}></div>
          <div class="col-md-3 mb-3"><label class="form-label">${t("Weather")}</label><input id="f-weather" class="form-control" value="${esc(m.weather || "")}" placeholder="${t("e.g. Clear, 38°C")}" ${dis}></div>
          <div class="col-md-3 mb-3"><label class="form-label">${t("Client representative")}</label><input id="f-rep" class="form-control" value="${esc(m.clientRepName || "")}" ${dis}></div>
          <div class="col-md-6 mb-3"><label class="form-label">${t("Attended by (employees)")}</label>
            <div class="d-flex">
              <select id="f-people" class="form-control me-1" ${dis}><option value="">${t("Select an employee…")}</option></select>
              ${editable ? `<button type="button" class="btn btn-outline-primary" id="f-people-add">+</button>` : ""}
            </div>
            <div id="f-people-chips" class="mt-1"></div>
          </div>
          <div class="col-md-6 mb-3"><label class="form-label">${t("Other attendees (external)")}</label><input id="f-part" class="form-control" value="${esc(m.participants || "")}" placeholder="${t("Consultant, client engineer…")}" ${dis}></div>
          <div class="col-md-6 mb-3"><label class="form-label">${t("Site access notes")}</label><input id="f-access" class="form-control" value="${esc(m.siteAccessNotes || "")}" placeholder="${t("Access route, parking, offloading…")}" ${dis}></div>
        </div>
      </div></div>

      <div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2 flex-wrap">
          <h4 class="card-title mb-0">${t("Site location")}</h4>
          ${editable ? `<div>
            <button class="btn btn-xs btn-light me-1" id="ss-gps"><i class="fa fa-location-crosshairs me-1"></i>${t("Use my location")}</button>
            <button class="btn btn-xs btn-light me-1" id="ss-weather"><i class="fa fa-cloud-sun me-1"></i>${t("Fetch weather")}</button>
            <button class="btn btn-xs btn-light me-1" id="ss-boundary"><i class="fa fa-draw-polygon me-1"></i>${t("Draw boundary")}</button>
            <button class="btn btn-xs btn-outline-danger" id="ss-clearb"><i class="fa fa-eraser me-1"></i>${t("Clear boundary")}</button>
          </div>` : ""}
        </div>
        <p class="text-muted fs-12 mb-2">${t("Tap the map to pin the site — the address fills itself. Draw the plot boundary to get its area as a measurement.")}</p>
        <div id="ss-map" style="height:320px;border-radius:8px"></div>
        <div class="row mt-2">
          <div class="col-md-8"><input id="f-siteaddr" class="form-control" value="${esc(m.siteAddress || "")}" placeholder="${t("Site address (auto-filled from the pin)")}" ${dis}></div>
          <div class="col-md-4 d-flex align-items-center text-muted" id="ss-map-info"></div>
        </div>
      </div></div>

      <div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">${t("Survey checklist")}</h4>
          ${editable ? `<button class="btn btn-xs btn-light" id="ss-add-item"><i class="fa fa-plus me-1"></i>${t("Add item")}</button>` : ""}</div>
        <div id="ss-checklist"></div>
      </div></div>

      <div class="card"><div class="card-body">
        <div class="d-flex justify-content-between align-items-center mb-2"><h4 class="card-title mb-0">${t("Measurements")}</h4>
          ${editable ? `<button class="btn btn-xs btn-light" id="ss-add-meas"><i class="fa fa-plus me-1"></i>${t("Add measurement")}</button>` : ""}</div>
        <div class="table-responsive"><table class="table table-sm"><thead><tr>
          <th>${t("Element / location")}</th><th class="text-end" style="width:90px">${t("L")}</th><th class="text-end" style="width:90px">${t("W")}</th><th class="text-end" style="width:90px">${t("H")}</th>
          <th class="text-end" style="width:100px">${t("Qty")}</th><th style="width:90px">${t("Unit")}</th><th>${t("Remarks")}</th><th style="width:36px"></th></tr></thead>
          <tbody id="ss-meas"></tbody></table></div>
      </div></div>

      <div class="card"><div class="card-body">
        <label class="form-label">${t("Notes")}</label><textarea id="f-notes" class="form-control" rows="3" ${dis}>${esc(m.notes || "")}</textarea>
      </div></div>`;

    // ── Site map: pin (click or GPS) → reverse-geocoded address; boundary draw → live m² → measurement line ──
    let boundary = [];
    try { boundary = m.boundaryJson ? JSON.parse(m.boundaryJson) : []; } catch (e) { boundary = []; }

    // ── Attendees: mapped employees (chips, stored as ids so renames stay correct) + external free text ──
    let attendees = (m.participantIds || "").split(",").map((x) => Number(x)).filter((x) => x > 0);
    const peopleSel = body.querySelector("#f-people");
    peopleSel.innerHTML = `<option value="">${t("Select an employee…")}</option>` +
      people.map((p) => `<option value="${p.id}">${esc(p.fullName)}</option>`).join("");
    // Server-resolved names (index-aligned with the saved ids) cover users the picker list doesn't carry.
    const serverNames = {};
    (m.participantIds || "").split(",").filter(Boolean).forEach((idStr, i) => { serverNames[Number(idStr)] = (m.participantNames || [])[i]; });
    function drawAttendees() {
      const nameOf = (uid) => { const p = people.find((x) => x.id === uid); return p ? p.fullName : (serverNames[uid] || "#" + uid); };
      body.querySelector("#f-people-chips").innerHTML = attendees.map((uid) =>
        `<span class="badge badge-light border me-1 mb-1">${esc(nameOf(uid))}${editable ? ` <a href="#" data-rm="${uid}" class="text-danger ms-1">×</a>` : ""}</span>`).join("");
      body.querySelectorAll("[data-rm]").forEach((a) => a.onclick = (ev) => { ev.preventDefault(); attendees = attendees.filter((x) => x !== Number(a.dataset.rm)); drawAttendees(); });
    }
    drawAttendees();
    const addBtn2 = body.querySelector("#f-people-add");
    if (addBtn2) addBtn2.onclick = () => {
      const uid = Number(peopleSel.value);
      if (uid > 0 && !attendees.includes(uid)) { attendees.push(uid); drawAttendees(); peopleSel.value = ""; }
    };

    drawChecklist();
    drawMeasurements();
    initMap();

    async function initMap() {
      try { await loadLeaflet(); } catch (e) { body.querySelector("#ss-map").innerHTML = `<div class="text-muted p-3">${esc(e.message)}</div>`; return; }
      const hasPin = m.siteLat != null && m.siteLng != null;
      const map = L.map(body.querySelector("#ss-map")).setView(hasPin ? [m.siteLat, m.siteLng] : KUWAIT, hasPin ? 16 : 10);
      osmTiles(map);
      let pin = null, poly = null, drawing = false;
      const info = body.querySelector("#ss-map-info");

      function refreshInfo() {
        const bits = [];
        if (m.siteLat != null) bits.push(`${(+m.siteLat).toFixed(5)}, ${(+m.siteLng).toFixed(5)}`);
        if (boundary.length >= 3) {
          const a = polygonAreaM2(boundary);
          bits.push(`${t("area")} ≈ ${a.toFixed(1)} m²` + (editable ? ` <button class="btn btn-xxs btn-outline-info ms-1" id="ss-addarea">${t("Add as measurement")}</button>` : ""));
        }
        info.innerHTML = bits.join(" · ");
        const add = info.querySelector("#ss-addarea");
        if (add) add.onclick = () => {
          m.measurementLines.push({ description: t("Plot boundary (from map)"), quantity: +polygonAreaM2(boundary).toFixed(2), unit: "m²", remarks: "" });
          drawMeasurements(); G.toast(t("Boundary area added to measurements"));
        };
      }
      function setPin(lat, lng, geocode) {
        m.siteLat = lat; m.siteLng = lng;
        if (pin) pin.setLatLng([lat, lng]); else { pin = L.marker([lat, lng], { draggable: editable }).addTo(map); if (editable) pin.on("dragend", () => { const p = pin.getLatLng(); setPin(p.lat, p.lng, true); }); }
        refreshInfo();
        if (geocode) reverseGeocode(lat, lng).then((addr) => { if (addr) body.querySelector("#f-siteaddr").value = addr; }).catch(() => {});
      }
      function drawPoly() {
        if (poly) { map.removeLayer(poly); poly = null; }
        if (boundary.length >= 2) poly = L.polygon(boundary, { color: "#2E7BF6", weight: 2, fillOpacity: 0.15 }).addTo(map);
        refreshInfo();
      }
      if (hasPin) setPin(m.siteLat, m.siteLng, false);
      // The sign-off GPS (where signatures were captured) shows as a small green dot for cross-checking.
      if (m.gpsLat != null && m.gpsLng != null) L.circleMarker([m.gpsLat, m.gpsLng], { radius: 7, color: "#fff", weight: 2, fillColor: "#3AC977", fillOpacity: 0.9 }).addTo(map).bindTooltip(t("Signed off here"));
      drawPoly();

      if (!editable) return;
      map.on("click", (ev) => {
        if (drawing) { boundary.push([+ev.latlng.lat.toFixed(6), +ev.latlng.lng.toFixed(6)]); drawPoly(); }
        else setPin(+ev.latlng.lat.toFixed(6), +ev.latlng.lng.toFixed(6), true);
      });
      body.querySelector("#ss-gps").onclick = () => {
        if (!navigator.geolocation) return G.toast(t("This browser has no location support"), true);
        navigator.geolocation.getCurrentPosition(
          (p) => { setPin(+p.coords.latitude.toFixed(6), +p.coords.longitude.toFixed(6), true); map.setView([p.coords.latitude, p.coords.longitude], 17); },
          () => G.toast(t("Could not read your location — allow location access and try again"), true), { enableHighAccuracy: true, timeout: 10000 });
      };
      body.querySelector("#ss-weather").onclick = async () => {
        if (m.siteLat == null) return G.toast(t("Pin the site on the map first"), true);
        try { body.querySelector("#f-weather").value = await fetchWeather(m.siteLat, m.siteLng); G.toast(t("Weather filled from the site pin")); }
        catch (e) { G.toast(t("Weather service unavailable right now"), true); }
      };
      const bBtn = body.querySelector("#ss-boundary");
      bBtn.onclick = () => {
        drawing = !drawing;
        bBtn.classList.toggle("btn-info", drawing); bBtn.classList.toggle("btn-light", !drawing);
        G.toast(drawing ? t("Boundary mode: tap the plot corners on the map") : t("Boundary mode off"));
      };
      body.querySelector("#ss-clearb").onclick = () => { boundary = []; drawPoly(); };
    }

    // ── Checklist rendering (grouped by section) ──
    function drawChecklist() {
      const host = body.querySelector("#ss-checklist");
      if (!m.checklist.length) { host.innerHTML = `<p class="text-muted mb-0">${t("No checklist items.")}</p>`; return; }
      const sections = [...new Set(m.checklist.map((c) => c.section || "General"))];
      host.innerHTML = sections.map((sec) => `
        <div class="mb-3"><div class="fw-w600 text-primary mb-1" style="font-weight:600">${esc(sec)}</div>
          ${m.checklist.map((c, idx) => (c.section || "General") !== sec ? "" : `
            <div class="d-flex align-items-center mb-1" style="gap:8px" data-ci="${idx}">
              <div class="flex-grow-1">${editable ? `<input class="form-control form-control-sm ss-item" value="${esc(c.item)}" data-ci="${idx}">` : esc(c.item)}</div>
              <div class="btn-group btn-group-sm" role="group">
                ${ANSWERS.map(([a, tone]) => `<button type="button" class="btn btn-${c.answer === a ? tone : "outline-" + tone} ss-ans" data-ci="${idx}" data-a="${a}" ${editable ? "" : "disabled"}>${t(ANS_LABEL[a])}</button>`).join("")}
              </div>
              <input class="form-control form-control-sm ss-note" style="max-width:220px" placeholder="${t("Note")}" value="${esc(c.note || "")}" data-ci="${idx}" ${dis}>
              ${editable ? `<button class="btn btn-xs btn-outline-danger ss-del-item" data-ci="${idx}"><i class="fa fa-times"></i></button>` : ""}
            </div>`).join("")}
        </div>`).join("");
      host.querySelectorAll(".ss-ans").forEach((b) => b.onclick = () => { m.checklist[+b.dataset.ci].answer = b.dataset.a; drawChecklist(); });
      host.querySelectorAll(".ss-item").forEach((i) => i.onchange = () => m.checklist[+i.dataset.ci].item = i.value);
      host.querySelectorAll(".ss-note").forEach((i) => i.onchange = () => m.checklist[+i.dataset.ci].note = i.value);
      host.querySelectorAll(".ss-del-item").forEach((b) => b.onclick = () => { m.checklist.splice(+b.dataset.ci, 1); drawChecklist(); });
    }
    if (editable) body.querySelector("#ss-add-item").onclick = async () => {
      const sec = prompt(t("Section (e.g. Utilities):"), "General"); if (sec === null) return;
      const item = prompt(t("Checklist item:"), ""); if (!item) return;
      m.checklist.push({ section: sec || "General", item, answer: "Unanswered", note: "" }); drawChecklist();
    };

    // ── Measurement lines ──
    function num(v) { return v == null || v === "" ? "" : v; }
    function drawMeasurements() {
      const host = body.querySelector("#ss-meas");
      host.innerHTML = m.measurementLines.length ? m.measurementLines.map((r, idx) => `<tr data-mi="${idx}">
          <td><input class="form-control form-control-sm ss-m" data-f="description" data-mi="${idx}" value="${esc(r.description || "")}" ${dis}></td>
          <td><input class="form-control form-control-sm text-end ss-m ss-dim" data-f="length" data-mi="${idx}" type="number" step="any" value="${num(r.length)}" ${dis}></td>
          <td><input class="form-control form-control-sm text-end ss-m ss-dim" data-f="width" data-mi="${idx}" type="number" step="any" value="${num(r.width)}" ${dis}></td>
          <td><input class="form-control form-control-sm text-end ss-m ss-dim" data-f="height" data-mi="${idx}" type="number" step="any" value="${num(r.height)}" ${dis}></td>
          <td><input class="form-control form-control-sm text-end ss-m" data-f="quantity" data-mi="${idx}" type="number" step="any" value="${num(r.quantity)}" ${dis}></td>
          <td><input class="form-control form-control-sm ss-m" data-f="unit" data-mi="${idx}" value="${esc(r.unit || "")}" placeholder="m²" ${dis}></td>
          <td><input class="form-control form-control-sm ss-m" data-f="remarks" data-mi="${idx}" value="${esc(r.remarks || "")}" ${dis}></td>
          <td class="text-end">${editable ? `<button class="btn btn-xs btn-outline-danger ss-del-m" data-mi="${idx}"><i class="fa fa-times"></i></button>` : ""}</td></tr>`).join("")
        : `<tr><td colspan="8" class="text-center text-muted py-2">${t("No measurements.")}</td></tr>`;
      host.querySelectorAll(".ss-m").forEach((i) => i.onchange = () => {
        const r = m.measurementLines[+i.dataset.mi]; const f = i.dataset.f;
        r[f] = i.type === "number" ? (i.value === "" ? null : +i.value) : i.value;
        if (i.classList.contains("ss-dim")) { // auto-qty from dimensions when qty not typed
          const dims = [r.length, r.width, r.height].filter((d) => d > 0);
          if (dims.length) { r.quantity = dims.reduce((a, b) => a * b, 1); drawMeasurements(); }
        }
      });
      host.querySelectorAll(".ss-del-m").forEach((b) => b.onclick = () => { m.measurementLines.splice(+b.dataset.mi, 1); drawMeasurements(); });
    }
    if (editable) body.querySelector("#ss-add-meas").onclick = () => { m.measurementLines.push({ description: "", length: null, width: null, height: null, quantity: 0, unit: "", remarks: "" }); drawMeasurements(); };

    // Collect the form into the model.
    function collect() {
      m.inquiryId = Number(body.querySelector("#f-inq").value);
      m.surveyDate = body.querySelector("#f-date").value;
      m.weather = body.querySelector("#f-weather").value;
      m.clientRepName = body.querySelector("#f-rep").value;
      m.participants = body.querySelector("#f-part").value;
      m.siteAccessNotes = body.querySelector("#f-access").value;
      m.notes = body.querySelector("#f-notes").value;
      m.siteAddress = body.querySelector("#f-siteaddr").value;
      m.participantIds = attendees.join(",");
    }
    function payload() {
      return {
        inquiryId: m.inquiryId, surveyDate: m.surveyDate, weather: m.weather, siteAccessNotes: m.siteAccessNotes,
        participants: m.participants, clientRepName: m.clientRepName, notes: m.notes,
        participantIds: m.participantIds || null,
        siteLat: m.siteLat, siteLng: m.siteLng, siteAddress: m.siteAddress,
        boundaryJson: boundary.length >= 3 ? JSON.stringify(boundary) : null,
        checklist: m.checklist.map((c) => ({ section: c.section, item: c.item, answer: c.answer, note: c.note })),
        measurementLines: m.measurementLines.filter((r) => (r.description || "").trim()).map((r) => ({ description: r.description, length: r.length, width: r.width, height: r.height, quantity: r.quantity || 0, unit: r.unit, remarks: r.remarks })),
      };
    }

    // Actions.
    if (editable) { const ssSave = container.querySelector("#ss-save"); ssSave.onclick = async () => {
      if (ssSave.disabled) return;                 // guard against a double-click creating two surveys
      collect();
      if (!m.inquiryId) return G.toast(t("Select an inquiry first"), true);
      ssSave.disabled = true;
      try {
        const saved = isNew ? await ctx.api("/site-surveys", { method: "POST", body: payload() })
                            : await ctx.api("/site-surveys/" + id, { method: "PUT", body: payload() });
        G.toast(t("Survey saved")); detail(saved.id, container, ctx);
      } catch (e) { G.toast(e.message, true); ssSave.disabled = false; }
    }; }
    if (!isNew) {
      const pdfBtn = container.querySelector("#ss-pdf"); if (pdfBtn) pdfBtn.onclick = () => G.openDocPdf("/site-surveys/" + id + "/pdf", ctx);
      const phBtn = container.querySelector("#ss-photos"); if (phBtn) phBtn.onclick = () => G.attachments({ id }, ctx, "SiteSurvey");
      const boqBtn = container.querySelector("#ss-boq"); if (boqBtn) boqBtn.onclick = () => createBoq(m, ctx);
      const cBtn = container.querySelector("#ss-complete"); if (cBtn) cBtn.onclick = () => { collect(); signOff(id, m, container, ctx); };
      const rBtn = container.querySelector("#ss-reopen"); if (rBtn) rBtn.onclick = async () => {
        if (!confirm(t("Reopen this signed-off survey for editing?"))) return;
        try { await ctx.api("/site-surveys/" + id + "/reopen", { method: "POST" }); G.toast(t("Survey reopened")); detail(id, container, ctx); } catch (e) { G.toast(e.message, true); }
      };
    }
    return true;
  }

  // ── Sign-off dialog: surveyor (required) + client (optional) signatures + GPS capture ──
  function signOff(id, m, container, ctx) {
    const html = `
      <p class="text-muted fs-13">${t("Signing off locks the survey and captures your location. Draw the signatures below.")}</p>
      <div class="row">
        <div class="col-md-6 mb-2"><label class="form-label">${t("Surveyor signature")} *</label>
          <canvas id="sig-sv" width="320" height="120" style="border:1px solid #ccc;border-radius:6px;width:100%;touch-action:none;background:#fff"></canvas>
          <button class="btn btn-xs btn-light mt-1" data-clear="sig-sv">${t("Clear")}</button></div>
        <div class="col-md-6 mb-2"><label class="form-label">${t("Client signature")}</label>
          <canvas id="sig-cl" width="320" height="120" style="border:1px solid #ccc;border-radius:6px;width:100%;touch-action:none;background:#fff"></canvas>
          <button class="btn btn-xs btn-light mt-1" data-clear="sig-cl">${t("Clear")}</button></div>
      </div>
      <div class="form-group mb-2"><label class="form-label">${t("Client representative")}</label><input id="sig-rep" class="form-control" value="${esc(m.clientRepName || "")}"></div>
      <div id="sig-gps" class="fs-13 text-muted">${t("Location will be captured when you sign off.")}</div>`;
    const mod = G.modal(t("Complete & sign survey"), html, "modal-lg");
    let gps = { lat: null, lng: null };
    const pads = {};
    ["sig-sv", "sig-cl"].forEach((cid) => pads[cid] = signaturePad(mod.el.querySelector("#" + cid)));
    mod.el.querySelectorAll("[data-clear]").forEach((b) => b.onclick = () => pads[b.dataset.clear].clear());
    // Try to grab GPS immediately (non-blocking).
    if (navigator.geolocation) navigator.geolocation.getCurrentPosition(
      (pos) => { gps = { lat: pos.coords.latitude, lng: pos.coords.longitude }; const el = mod.el.querySelector("#sig-gps"); if (el) el.textContent = t("Location captured") + ": " + gps.lat.toFixed(5) + ", " + gps.lng.toFixed(5); },
      () => { const el = mod.el.querySelector("#sig-gps"); if (el) el.textContent = t("Location unavailable (permission denied or unsupported)."); }, { timeout: 8000 });

    const save = mod.find("#crud-save"); save.textContent = t("Sign off"); save.className = "btn btn-success";
    save.onclick = async () => {
      if (pads["sig-sv"].isEmpty()) return mod.error(t("The surveyor signature is required."));
      try {
        await ctx.api("/site-surveys/" + id + "/complete", { method: "POST", body: {
          surveyorSignature: pads["sig-sv"].dataUrl(), clientSignature: pads["sig-cl"].isEmpty() ? null : pads["sig-cl"].dataUrl(),
          clientRepName: mod.el.querySelector("#sig-rep").value, gpsLat: gps.lat, gpsLng: gps.lng,
        } });
        mod.close(); G.toast(t("Survey signed off")); detail(id, container, ctx);
      } catch (e) { mod.error(e.message); }
    };
  }

  // Minimal canvas signature pad (mouse + touch).
  function signaturePad(canvas) {
    const cx = canvas.getContext("2d"); cx.lineWidth = 2; cx.lineCap = "round"; cx.strokeStyle = "#0A2540";
    let drawing = false, dirty = false;
    const pt = (e) => { const r = canvas.getBoundingClientRect(); const src = e.touches ? e.touches[0] : e; return { x: (src.clientX - r.left) * (canvas.width / r.width), y: (src.clientY - r.top) * (canvas.height / r.height) }; };
    const down = (e) => { drawing = true; dirty = true; const p = pt(e); cx.beginPath(); cx.moveTo(p.x, p.y); e.preventDefault(); };
    const move = (e) => { if (!drawing) return; const p = pt(e); cx.lineTo(p.x, p.y); cx.stroke(); e.preventDefault(); };
    const up = () => { drawing = false; };
    canvas.addEventListener("mousedown", down); canvas.addEventListener("mousemove", move); window.addEventListener("mouseup", up);
    canvas.addEventListener("touchstart", down); canvas.addEventListener("touchmove", move); canvas.addEventListener("touchend", up);
    return { clear: () => { cx.clearRect(0, 0, canvas.width, canvas.height); dirty = false; }, isEmpty: () => !dirty, dataUrl: () => canvas.toDataURL("image/png") };
  }

  // Create a BOQ pre-filled from the survey's measurement lines (BOQ is scope-only: description·unit·qty).
  async function createBoq(m, ctx) {
    const lines = (m.measurementLines || []).filter((r) => (r.description || "").trim());
    if (!lines.length) return G.toast(t("Add measurement lines first — they become the BOQ items."), true);
    if (!confirm(t("Create a BOQ from these {n} measurement lines?").replace("{n}", lines.length))) return;
    try {
      const boq = await ctx.api("/boqs", { method: "POST", body: {
        inquiryId: m.inquiryId,
        lines: lines.map((r) => ({ description: r.description, unit: r.unit || "no.", quantity: r.quantity || 0, rate: null })),
      } });
      G.toast(t("BOQ created") + (boq.boqNo ? " — " + boq.boqNo : ""));
      location.hash = "#boq/" + boq.id;
    } catch (e) { G.toast(e.message, true); }
  }
})();
