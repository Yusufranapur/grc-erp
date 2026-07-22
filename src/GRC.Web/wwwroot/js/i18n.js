// G&R Construction ERP — UI localization + RTL engine.
// Strategy: the ENGLISH UI string is the key; /i18n/<lang>.json maps English → that language.
// A DOM-translation layer walks rendered text nodes (+ a MutationObserver for dynamic content),
// so every screen is localized without touching the CRUD engine or the 60 module configs.
// Adding a language later = drop in /i18n/<code>.json and list it in LANGS — no code/DB change.
(() => {
  "use strict";
  const G = (window.GRC = window.GRC || {});

  // Registered languages. label = how it shows in the switcher; rtl = needs right-to-left.
  const LANGS = [
    { code: "en", label: "English", rtl: false },
    { code: "ar", label: "العربية", rtl: true },
    // Future: { code: "hi", label: "हिन्दी", rtl: false }, { code: "fr", label: "Français", rtl: false },
  ];
  G.LANGS = LANGS;

  const DICTS = {};                                   // code → { englishString: translation }
  let lang = localStorage.getItem("grc.lang") || "en";
  if (!LANGS.some((l) => l.code === lang)) lang = "en";
  G.lang = lang;

  const meta = (code) => LANGS.find((l) => l.code === code) || LANGS[0];
  G.isRtl = () => meta(G.lang).rtl;
  G.dir = () => (G.isRtl() ? "rtl" : "ltr");

  // Translatable attributes (user-facing text carried on attributes).
  const ATTRS = ["placeholder", "title", "aria-label", "data-bs-original-title"];

  // Translate one trimmed English string via the active dictionary. Beyond exact matches, a few
  // deterministic COMPOSITION patterns cover the strings the CRUD engine builds from an entity name:
  //   "Add X" / "Edit X"            → dict[Add|Edit] + dict[X]
  //   "Delete this X?"             → dict["Delete this ?"] with X spliced in (question templates)
  //   "Approve this X?" / "Reject this X?" / "Submit this X for approval?"
  //   "Are you sure you want to delete this X? This cannot be undone."
  function lookup(key, dict) {
    if (!dict) return null;
    if (dict[key]) return dict[key];
    let m = key.match(/^(Add|Edit) (.+)$/);
    if (m && dict[m[1]] && dict[m[2]]) return dict[m[1]] + " " + dict[m[2]];
    const TEMPLATES = [
      [/^Delete this (.+)\?$/, "Delete this {x}?"],
      [/^Approve this (.+)\?$/, "Approve this {x}?"],
      [/^Reject this (.+)\?$/, "Reject this {x}?"],
      [/^Submit this (.+) for approval\?$/, "Submit this {x} for approval?"],
      [/^Are you sure you want to delete this (.+)\? This cannot be undone\.$/, "Are you sure you want to delete this {x}? This cannot be undone."],
    ];
    for (const [re, tpl] of TEMPLATES) {
      m = key.match(re);
      if (m && dict[tpl]) {
        const entity = dict[m[1]] || m[1];
        return dict[tpl].replace("{x}", entity);
      }
    }
    return null;
  }

  // Public string translator — use in JS for text set via .textContent (which the observer can't see).
  G.t = function (s) {
    if (s == null || G.lang === "en") return s;
    const dict = DICTS[G.lang];
    const key = String(s).trim();
    const hit = lookup(key, dict);
    return hit ? String(s).replace(key, hit) : s;
  };

  // Translate a DOM subtree in place: text nodes + select attributes. No-op in English.
  function translate(root) {
    if (G.lang === "en") return;
    const dict = DICTS[G.lang];
    if (!dict || !root) return;
    // Text nodes
    if (root.nodeType === 3) { translateTextNode(root, dict); return; }
    if (root.nodeType !== 1 && root.nodeType !== 9 && root.nodeType !== 11) return;
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, null);
    const texts = [];
    for (let n = walker.nextNode(); n; n = walker.nextNode()) texts.push(n);
    texts.forEach((tn) => translateTextNode(tn, dict));
    // Attributes
    const els = root.querySelectorAll ? root.querySelectorAll("*") : [];
    (root.matches ? [root] : []).concat([].slice.call(els)).forEach((el) => {
      if (!el.getAttribute) return;
      ATTRS.forEach((a) => {
        const v = el.getAttribute(a);
        if (v == null || v === "") return;
        const hit = lookup(v.trim(), dict);
        if (hit) el.setAttribute(a, v.replace(v.trim(), hit));
      });
    });
  }
  function translateTextNode(tn, dict) {
    const raw = tn.nodeValue;
    if (!raw) return;
    const key = raw.trim();
    if (!key || key.length > 160) return;            // skip empties + very long free text (data/paragraphs); help texts fit under 160
    const hit = lookup(key, dict);
    if (hit && hit !== key) tn.nodeValue = raw.replace(key, hit);
  }
  G.applyI18n = (root) => translate(root || document.body);

  // Re-translate dynamically-added content (CRUD re-renders, modals, toasts) when in a non-English language.
  let observer = null;
  function startObserver() {
    if (observer || G.lang === "en") return;
    observer = new MutationObserver((muts) => {
      muts.forEach((mu) => {
        mu.addedNodes && mu.addedNodes.forEach((node) => {
          if (node.nodeType === 1 || node.nodeType === 3) translate(node);
        });
      });
    });
    observer.observe(document.body, { childList: true, subtree: true });
  }

  // Apply <html dir/lang>, body class, and chart defaults for the active language.
  function applyDir() {
    const html = document.documentElement;
    html.setAttribute("lang", G.lang);
    html.setAttribute("dir", G.dir());
    // The Omah theme's RTL rules are compound selectors like [data-sidebar-style="compact"][direction="rtl"];
    // data-sidebar-style lives on <body>, so `direction` must be on <body> too (and <html>) or they never match.
    html.setAttribute("direction", G.dir());
    if (document.body) {
      document.body.setAttribute("direction", G.dir());
      document.body.classList.toggle("grc-rtl", G.isRtl());
    }
    if (window.Chart && Chart.defaults) {
      try {
        Chart.defaults.plugins.legend.rtl = G.isRtl();
        Chart.defaults.plugins.legend.textDirection = G.dir();
        Chart.defaults.plugins.tooltip.rtl = G.isRtl();
        Chart.defaults.plugins.tooltip.textDirection = G.dir();
      } catch (e) { /* charts optional */ }
    }
  }

  // Switch language: persist + reload so the whole app re-renders cleanly in the new language + direction.
  G.setLang = function (code) {
    if (!LANGS.some((l) => l.code === code)) code = "en";
    if (code === G.lang) return;
    localStorage.setItem("grc.lang", code);
    location.reload();
  };

  async function loadDict(code) {
    if (code === "en") return {};                    // English is the source — identity
    if (DICTS[code]) return DICTS[code];
    try {
      const r = await fetch("/i18n/" + code + ".json", { cache: "no-cache" });
      DICTS[code] = r.ok ? await r.json() : {};
    } catch (e) { DICTS[code] = {}; }
    return DICTS[code];
  }

  // Ready before the app renders: load the dictionary, set direction, translate static shell, observe.
  G.i18nReady = (async () => {
    DICTS[G.lang] = await loadDict(G.lang);
    applyDir();
    if (G.isRtl()) { translate(document.body); startObserver(); }
  })();

  // The Omah theme drives the content offset off the LEFT sidebar (margin-left: var(--dz-sidebar-width))
  // and its RTL CSS doesn't reliably flip it for the compact sidebar. Mirror the sidebar's actual width
  // to the content's RIGHT margin (inline !important always wins, regardless of theme cascade).
  function fixRtlLayout() {
    const cb = document.querySelector(".content-body");
    if (!cb) return;
    if (!G.isRtl()) { cb.style.removeProperty("margin-right"); cb.style.removeProperty("margin-left"); return; }
    const dz = document.querySelector(".deznav");
    if (window.innerWidth >= 992 && dz) {
      const w = Math.round(dz.getBoundingClientRect().width);
      if (w > 0 && w < 400) {
        cb.style.setProperty("margin-right", w + "px", "important");
        cb.style.setProperty("margin-left", "0", "important");
      }
    } else {                                   // mobile: full-width content, off-canvas drawer
      cb.style.removeProperty("margin-right");
      cb.style.removeProperty("margin-left");
    }
  }
  G.fixRtlLayout = fixRtlLayout;
  let rtlTimer = null;
  const scheduleFix = () => { if (rtlTimer) clearTimeout(rtlTimer); rtlTimer = setTimeout(fixRtlLayout, 120); };
  window.addEventListener("resize", scheduleFix);              // re-run after the theme's own resize handler

  document.addEventListener("DOMContentLoaded", () => {
    applyDir();
    if (G.isRtl()) { translate(document.body); startObserver(); }
    fixRtlLayout(); setTimeout(fixRtlLayout, 350); setTimeout(fixRtlLayout, 900);   // follow the theme as it settles
  });
})();
