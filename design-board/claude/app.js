/* =====================================================================
   Liftoff Earth — Design Board interactions (Claude · Claude Code CLI)
   Plain script (no modules, no fetch) so it runs over http:// and file://.
   ===================================================================== */
(function () {
  "use strict";

  /* -------------------------------------------------------------------
     Helpers
     ------------------------------------------------------------------- */
  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var root = document.documentElement;
  var reduceMotionQuery = window.matchMedia ? window.matchMedia("(prefers-reduced-motion: reduce)") : { matches: false };
  function reduced() { return !!reduceMotionQuery.matches; }
  function clamp(v, lo, hi) { return Math.max(lo, Math.min(hi, v)); }
  function lerp(a, b, t) { return a + (b - a) * t; }
  function easeInOut(t) { return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2; }
  function escapeHTML(s) {
    return String(s).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }
  function fmtCoord(n) { return n.toFixed(4); }
  function fmtMB(mb) { return mb >= 1000 ? (mb / 1000).toFixed(2) + " GB" : mb + " MB"; }
  function pad2(n) { return (n < 10 ? "0" : "") + n; }
  function fmtTime(min) { var h = Math.floor(min / 60), m = Math.round(min % 60); if (m === 60) { h += 1; m = 0; } return pad2(h) + ":" + pad2(m); }

  var store = {
    get: function (k, d) {
      try { var v = window.localStorage.getItem("loe-claude:" + k); return v === null ? d : JSON.parse(v); }
      catch (e) { return d; }
    },
    set: function (k, v) {
      try { window.localStorage.setItem("loe-claude:" + k, JSON.stringify(v)); } catch (e) { /* file:// in some browsers */ }
    }
  };

  /* Deterministic PRNG so each place gets a stable terrain and stable default races */
  function mulberry32(seed) {
    return function () {
      seed |= 0; seed = (seed + 0x6D2B79F5) | 0;
      var t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }
  function hashStr(s) { var h = 2166136261; for (var i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); } return h >>> 0; }

  /* Colour helpers for the live sky */
  function hexToRgb(h) { h = h.replace("#", ""); if (h.length === 3) h = h.replace(/./g, "$&$&"); var n = parseInt(h, 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; }
  function rgbToHex(c) { return "#" + c.map(function (v) { var s = Math.round(clamp(v, 0, 255)).toString(16); return s.length < 2 ? "0" + s : s; }).join(""); }
  function mix(a, b, t) { var A = hexToRgb(a), B = hexToRgb(b); return rgbToHex([lerp(A[0], B[0], t), lerp(A[1], B[1], t), lerp(A[2], B[2], t)]); }
  function luminance(hex) {
    var c = hexToRgb(hex).map(function (v) { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); });
    return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
  }
  function contrast(a, b) { var x = luminance(a), y = luminance(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); }

  /* -------------------------------------------------------------------
     Data
     ------------------------------------------------------------------- */
  var THEMES = { aurora: "Midnight Aurora", ember: "Ember Forge", verdigris: "Verdigris Telemetry" };

  var ICONS = [
    { id: "orbital-quad", file: "../assets/icons/icon-orbital-quad.png", title: "Orbital Quad",
      note: "Stylized luminous silver-white quadcopter hovering above a smooth blue-to-amber Earth horizon." },
    { id: "telemetry-compass", file: "../assets/icons/icon-telemetry-compass.png", title: "Telemetry Reticle",
      note: "Light quad-shaped FPV telemetry reticle with a centered warm directional arrow on dark graphite, no globe." },
    { id: "horizon-crest", file: "../assets/icons/icon-horizon-crest.png", title: "Horizon Crest",
      note: "Recessed circular well with a midnight Earth limb and a warm amber-gold ascending contrail." },
    { id: "solar-liftoff", file: "../assets/icons/icon-solar-liftoff.png", title: "Solar Liftoff",
      note: "Sculpted graphite badge: 4-rotor drone emblem inside a sunrise-amber to royal-violet orbital ring." }
  ];

  var now = Date.now();
  var HOUR = 3600 * 1000;
  var DEFAULT_PLACES = [
    { id: "cos", name: "Colorado Springs", country: "United States", lat: 38.8721, lng: -104.8868, cacheMB: 412, fav: true, last: now - 30 * HOUR, kind: "earth" },
    { id: "portofino", name: "Portofino", country: "Italy", lat: 44.3030, lng: 9.2090, cacheMB: 286, fav: true, last: now - 2 * HOUR, kind: "earth" },
    { id: "positano", name: "Positano", country: "Italy", lat: 40.6273, lng: 14.4862, cacheMB: 194, fav: true, last: now - 80 * HOUR, kind: "earth" },
    { id: "fira", name: "Fira", country: "Greece", lat: 36.4170, lng: 25.4316, cacheMB: 0, fav: false, last: now - 6 * HOUR, kind: "earth" },
    { id: "rio", name: "Rio de Janeiro", country: "Brazil", lat: -22.9490, lng: -43.1570, cacheMB: 520, fav: false, last: now - 50 * HOUR, kind: "earth" },
    { id: "genoa", name: "Genoa", country: "Italy", lat: 44.4100, lng: 8.9270, cacheMB: 0, fav: false, last: now - 120 * HOUR, kind: "earth" },
    { id: "moon", name: "The Moon", country: "Cesium Moon Terrain", lat: 0.6741, lng: 23.4730, cacheMB: 0, fav: false, last: now - 200 * HOUR, kind: "moon",
      sites: "3 lunar landing sites" }
  ];
  var places = DEFAULT_PLACES.map(function (p) { return Object.assign({}, p); });
  function placeById(id) { for (var i = 0; i < places.length; i++) if (places[i].id === id) return places[i]; return null; }

  var GAZETTEER = [
    ["lake bled", 46.3683, 14.1146, "Slovenia", "Lake Bled"],
    ["zermatt", 46.0207, 7.7491, "Switzerland", "Zermatt"],
    ["yosemite", 37.7456, -119.5936, "United States", "Yosemite Valley"],
    ["queenstown", -45.0312, 168.6626, "New Zealand", "Queenstown"],
    ["cinque terre", 44.1461, 9.6439, "Italy", "Cinque Terre"],
    ["manarola", 44.1067, 9.7290, "Italy", "Manarola"],
    ["dubrovnik", 42.6507, 18.0944, "Croatia", "Dubrovnik"],
    ["hong kong", 22.3193, 114.1694, "China", "Hong Kong"],
    ["banff", 51.1784, -115.5708, "Canada", "Banff"],
    ["monaco", 43.7384, 7.4246, "Monaco", "Monaco"],
    ["cape town", -33.9249, 18.4241, "South Africa", "Cape Town"],
    ["reykjavik", 64.1466, -21.9426, "Iceland", "Reykjavík"],
    ["sedona", 34.8697, -111.7610, "United States", "Sedona"],
    ["lofoten", 68.2340, 14.5680, "Norway", "Lofoten"]
  ];

  /* Gate generator (svg units: 1000 × 600 course space, 1 unit ≈ 0.5 m) */
  function makeGates(count, rnd) {
    var gates = [];
    for (var i = 0; i < count; i++) gates.push(nextGate(gates, rnd));
    return gates;
  }
  var gateSerial = 1;
  function nextGate(gates, rnd) {
    rnd = rnd || Math.random;
    var g = { id: "g" + (gateSerial++), h: Math.round((2 + rnd() * 4) * 2) / 2, yaw: 0 };
    if (!gates.length) { g.x = 520; g.y = 500; return g; }
    var last = gates[gates.length - 1], prev = gates[gates.length - 2];
    var ang = prev ? Math.atan2(last.y - prev.y, last.x - prev.x) : -Math.PI / 2 - 0.6;
    ang += (rnd() - 0.5) * 1.3;
    var step = 90 + rnd() * 40, tries = 0, nx, ny;
    do {
      nx = last.x + Math.cos(ang) * step;
      ny = last.y + Math.sin(ang) * step * 0.65;
      if (nx < 360 || nx > 900 || ny < 215 || ny > 540) ang = Math.atan2(380 - last.y, 640 - last.x) + (rnd() - 0.5) * 0.9;
      tries++;
    } while ((nx < 360 || nx > 900 || ny < 215 || ny > 540) && tries < 8);
    g.x = clamp(nx, 360, 900); g.y = clamp(ny, 215, 540);
    g.yaw = Math.round((Math.atan2(g.y - last.y, g.x - last.x) * 180 / Math.PI + 90) / 15) * 15;
    return g;
  }
  var races = {};
  function seedRaces(p) {
    var rnd = mulberry32(hashStr(p.id + "races"));
    if (p.kind === "moon") {
      races[p.id] = [{ id: "r" + hashStr(p.id + "1"), name: "Tranquility Crater Loop", mode: "lap", gates: makeGates(5, rnd) }];
      return;
    }
    races[p.id] = [
      { id: "r" + hashStr(p.id + "1"), name: "Harbor Ridge Sprint", mode: "lap", gates: makeGates(8, rnd) },
      { id: "r" + hashStr(p.id + "2"), name: "Coastal Cliff Run", mode: "p2p", gates: makeGates(6, rnd) }
    ];
  }
  places.forEach(seedRaces);

  /* -------------------------------------------------------------------
     State
     ------------------------------------------------------------------- */
  var state = {
    view: "menus",
    screen: "home",
    theme: store.get("theme", "aurora"),
    icon: store.get("icon", "orbital-quad"),
    depth: store.get("depth", 100),
    sort: "fav",
    selected: "portofino",
    detail: "balanced",
    // Tile cache is opt-in in the real Viewer, so the mock starts with it off.
    toggles: { cache: false, fps: true, perf: false, props: false, fog: true, headlight: false },
    minutes: 780,
    sky: "clear",
    paused: true,
    goggles: true,
    camAngle: 20,
    flightPlace: "portofino",
    ionToken: false,
    mapMode: "sat",
    zoomIdx: 0,
    pins: {},
    builder: null,
    activeRace: null,
    ob: { step: 1, maxStep: 1, keyValid: false, linked: false, linking: false, pre: { offline: false, gfx: false, free: false }, spot: "portofino" }
  };
  var ZOOMS = [1, 1.5, 2, 3];

  /* -------------------------------------------------------------------
     Toasts & confirm dialog
     ------------------------------------------------------------------- */
  var toastStack = $("#toasts");
  function toast(msg, kind, ms) {
    var el = document.createElement("div");
    el.className = "toast" + (kind ? " toast--" + kind : "");
    el.textContent = msg;
    toastStack.appendChild(el);
    while (toastStack.children.length > 4) toastStack.removeChild(toastStack.firstChild);
    window.setTimeout(function () {
      el.classList.add("is-leaving");
      window.setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 260);
    }, ms || 3200);
  }

  var confirmDialog = $("#confirmDialog");
  var confirmResolve = null;
  function confirmAsk(opts) {
    $("#confirmTitle").textContent = opts.title;
    $("#confirmMsg").textContent = opts.msg || "";
    var yes = $("#confirmYes");
    yes.textContent = opts.confirm || "Confirm";
    yes.className = "btn " + (opts.danger === false ? "btn--cta" : "btn--danger");
    var icon = $("#confirmIcon");
    icon.textContent = opts.danger === false ? "i" : "!";
    icon.classList.toggle("is-info", opts.danger === false);
    confirmDialog.returnValue = "";
    return new Promise(function (resolve) {
      confirmResolve = resolve;
      openDialog(confirmDialog);
      $("[data-confirm='no']", confirmDialog).focus();
    });
  }
  confirmDialog.addEventListener("close", function () {
    if (confirmResolve) { var r = confirmResolve; confirmResolve = null; r(confirmDialog.returnValue === "yes"); }
  });
  $$("[data-confirm]", confirmDialog).forEach(function (b) {
    b.addEventListener("click", function () { confirmDialog.close(b.getAttribute("data-confirm")); });
  });

  function openDialog(dlg) {
    if (dlg.open) return;
    if (typeof dlg.showModal === "function") dlg.showModal();
    else dlg.setAttribute("open", "");
  }
  // Click on the backdrop closes a dialog
  $$("dialog").forEach(function (dlg) {
    dlg.addEventListener("click", function (e) { if (e.target === dlg) dlg.close(); });
  });

  /* -------------------------------------------------------------------
     Theme, depth, icon
     ------------------------------------------------------------------- */
  function setTheme(name) {
    if (!THEMES[name]) name = "aurora";
    state.theme = name;
    root.setAttribute("data-theme", name);
    document.body.setAttribute("data-theme", name);
    $$("[data-theme-set]").forEach(function (b) {
      var on = b.getAttribute("data-theme-set") === name;
      b.setAttribute("aria-checked", String(on));
      b.tabIndex = on ? 0 : -1;
    });
    $("#activeThemeName").textContent = THEMES[name];
    $("#tokThemeBadge").textContent = THEMES[name];
    store.set("theme", name);
    renderTokens();
    window.requestAnimationFrame(function () { $$(".seg").forEach(placeThumb); });
  }

  function setDepth(v) {
    state.depth = v;
    root.style.setProperty("--depth", String(v / 100));
    $("#depthOut").textContent = v + "%";
    var s = $("#depthSlider"); s.value = v; fillSlider(s);
    store.set("depth", v);
  }

  function iconById(id) { for (var i = 0; i < ICONS.length; i++) if (ICONS[i].id === id) return ICONS[i]; return ICONS[0]; }
  function setIcon(id, quiet) {
    var ic = iconById(id);
    state.icon = ic.id;
    $$("img[data-live-icon]").forEach(function (img) { img.src = ic.file; });
    var fav = $("#favicon"); if (fav) fav.href = ic.file;
    $$(".icon-option").forEach(function (b) {
      var on = b.getAttribute("data-icon") === ic.id;
      b.setAttribute("aria-checked", String(on)); b.tabIndex = on ? 0 : -1;
    });
    drawFavZoom(ic.file);
    store.set("icon", ic.id);
    if (!quiet) { toast(ic.title + " applied to header, Home, onboarding and favicon", "success"); runSplash(); }
  }
  function drawFavZoom(src) {
    var canvas = $("#favZoom"); if (!canvas || !canvas.getContext) return;
    var img = new Image();
    img.onload = function () {
      var ctx = canvas.getContext("2d");
      ctx.clearRect(0, 0, 16, 16);
      ctx.imageSmoothingEnabled = true;
      if ("imageSmoothingQuality" in ctx) ctx.imageSmoothingQuality = "high";
      ctx.drawImage(img, 0, 0, 16, 16);
    };
    img.src = src;
  }

  /* -------------------------------------------------------------------
     Board views (tabs)
     ------------------------------------------------------------------- */
  function setView(v) {
    state.view = v;
    $$(".board-nav__tab").forEach(function (t) {
      var on = t.getAttribute("data-view") === v;
      t.setAttribute("aria-selected", String(on)); t.tabIndex = on ? 0 : -1;
    });
    $$("[data-view-panel]").forEach(function (p) { p.hidden = p.getAttribute("data-view-panel") !== v; });
    if (v === "icons") runSplash();
    if (v === "system") renderTokens();
    window.requestAnimationFrame(function () { $$(".seg").forEach(placeThumb); });
  }

  /* -------------------------------------------------------------------
     Segmented controls (generic) & toggles (generic)
     ------------------------------------------------------------------- */
  function placeThumb(seg) {
    var on = seg.querySelector(".seg__opt[aria-checked='true']");
    if (!on || !on.offsetWidth) return;
    seg.style.setProperty("--thumb-x", on.offsetLeft + "px");
    seg.style.setProperty("--thumb-w", on.offsetWidth + "px");
  }
  var segHandlers = {};
  function segSet(name, value, silent) {
    $$(".seg[data-seg='" + name + "']").forEach(function (seg) {
      $$(".seg__opt", seg).forEach(function (o) {
        var on = o.getAttribute("data-value") === value;
        o.setAttribute("aria-checked", String(on)); o.tabIndex = on ? 0 : -1;
      });
      placeThumb(seg);
    });
    if (!silent && segHandlers[name]) segHandlers[name](value);
  }
  if (window.ResizeObserver) {
    var segRO = new ResizeObserver(function (entries) { entries.forEach(function (en) { placeThumb(en.target); }); });
    $$(".seg").forEach(function (s) { segRO.observe(s); });
  }

  var toggleHandlers = {};
  function setToggle(name, on, silent) {
    if (name in state.toggles) state.toggles[name] = on;
    $$(".toggle[data-toggle='" + name + "']").forEach(function (t) { t.setAttribute("aria-checked", String(on)); });
    if (!silent && toggleHandlers[name]) toggleHandlers[name](on);
  }

  function fillSlider(s) {
    var min = +s.min || 0, max = +s.max || 100;
    s.style.setProperty("--fill", ((+s.value - min) / (max - min) * 100) + "%");
  }

  /* -------------------------------------------------------------------
     HOME · place list
     ------------------------------------------------------------------- */
  var placeList = $("#placeList");
  var SVG_STAR = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="M10 2.6l2.2 4.6 5 .6-3.7 3.5.9 5-4.4-2.4-4.4 2.4.9-5L2.8 7.8l5-.6z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';
  var SVG_CLEAR = '<svg viewBox="0 0 20 20" aria-hidden="true"><ellipse cx="10" cy="5" rx="6" ry="2.4" fill="none" stroke="currentColor" stroke-width="1.5"/><path d="M4 5v5c0 1.3 2.7 2.4 6 2.4M16 5v3.5" fill="none" stroke="currentColor" stroke-width="1.5"/><path d="M12.5 12.5l4 4m0-4l-4 4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>';
  var SVG_TRASH = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="M4 6h12M8 6V4h4v2m-6 0l.7 10h6.6L14 6" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" stroke-linecap="round"/></svg>';

  function bgPos(lat, lng, sx, sy) {
    var u = (lng + 180) / 360, v = (90 - lat) / 180;
    return { x: ((u * sx - 0.5) / (sx - 1) * 100).toFixed(2) + "%", y: ((v * sy - 0.5) / (sy - 1) * 100).toFixed(2) + "%" };
  }
  function cacheBadge(p) {
    if (p.kind === "moon") return '<span class="badge badge--moon">Requires Cesium ion token</span>';
    if (p.cacheMB > 0) return '<span class="badge badge--cache">Cached ' + p.cacheMB + " MB</span>";
    return '<span class="badge badge--live">Live Stream · 0 MB</span>';
  }
  function metaLine(p) {
    if (p.kind === "moon") return escapeHTML(p.country) + " · " + escapeHTML(p.sites || "");
    return escapeHTML(p.country) + " · " + fmtCoord(p.lat) + ", " + fmtCoord(p.lng);
  }
  function placeCardHTML(p, i, selected) {
    var pos = bgPos(p.lat, p.lng, 14, 7);
    var name = escapeHTML(p.name);
    return '' +
      '<article class="place-card' + (selected ? " is-selected" : "") + '" role="listitem" data-place="' + p.id + '" style="animation-delay:' + (i * 40) + 'ms">' +
        '<div class="place-card__top">' +
          '<button type="button" class="place-card__select" data-action="select-place" aria-pressed="' + selected + '">' +
            '<span class="place-card__thumb' + (p.kind === "moon" ? " place-card__thumb--moon" : "") + '" style="--tx:' + pos.x + ";--ty:" + pos.y + '" aria-hidden="true"></span>' +
            '<span class="place-card__text"><span class="place-card__name">' + name + '</span><span class="place-card__meta">' + metaLine(p) + "</span></span>" +
          "</button>" +
          '<button type="button" class="icon-btn icon-btn--star" data-action="fav" aria-pressed="' + p.fav + '" aria-label="Favorite ' + name + '" title="Favorite">' + SVG_STAR + "</button>" +
        "</div>" +
        '<div class="place-card__bottom">' + cacheBadge(p) +
          (p.cacheMB > 0 ? '<button type="button" class="icon-btn" data-action="clear-cache" aria-label="Clear cache for ' + name + '" title="Clear cache">' + SVG_CLEAR + "</button>" : "") +
          '<button type="button" class="icon-btn icon-btn--danger" data-action="remove-place" aria-label="Remove ' + name + '" title="Remove place">' + SVG_TRASH + "</button>" +
          '<button type="button" class="btn btn--cta btn--fly" data-action="fly-place" aria-label="Fly now at ' + name + '">Fly now</button>' +
        "</div>" +
      "</article>";
  }
  function sortedPlaces() {
    var arr = places.slice();
    if (state.sort === "az") arr.sort(function (a, b) { return a.name.localeCompare(b.name); });
    else if (state.sort === "recent") arr.sort(function (a, b) { return b.last - a.last; });
    else arr.sort(function (a, b) { return (b.fav - a.fav) || (b.last - a.last); });
    return arr;
  }
  function renderPlaces() {
    var list = sortedPlaces();
    placeList.innerHTML = list.map(function (p, i) { return placeCardHTML(p, i, p.id === state.selected); }).join("");
    $("#placeCount").textContent = places.length + (places.length === 1 ? " place" : " places");
    renderCacheMeter();
  }
  function selectPlace(id, opts) {
    opts = opts || {};
    var p = placeById(id); if (!p) return;
    state.selected = id;
    $$(".place-card", placeList).forEach(function (c) {
      var on = c.getAttribute("data-place") === id;
      c.classList.toggle("is-selected", on);
      var b = $(".place-card__select", c); if (b) b.setAttribute("aria-pressed", String(on));
    });
    setTerrain(p);
    renderPreviewCard();
    spinGlobeTo(p, opts.instant);
    if (opts.focus) {
      var card = $(".place-card[data-place='" + id + "'] .place-card__select", placeList);
      if (card) { card.focus({ preventScroll: true }); card.closest(".place-card").scrollIntoView({ block: "nearest", behavior: reduced() ? "auto" : "smooth" }); }
    }
  }
  function moveSelection(dir) {
    var list = sortedPlaces();
    var idx = -1;
    for (var i = 0; i < list.length; i++) if (list[i].id === state.selected) idx = i;
    var next = list[clamp(idx + dir, 0, list.length - 1)];
    if (next) selectPlace(next.id, { focus: true });
  }

  function renderPreviewCard() {
    var p = placeById(state.selected), el = $("#previewCard");
    if (!p) { el.innerHTML = '<p class="field-hint">Add a place to get started.</p>'; return; }
    var rc = (races[p.id] || []).length;
    var ago = Math.max(1, Math.round((Date.now() - p.last) / HOUR));
    var lastTxt = ago < 24 ? ago + " h ago" : Math.round(ago / 24) + " d ago";
    el.innerHTML =
      '<div class="preview-card__art">' +
        '<svg viewBox="0 0 600 375" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><rect y="-112" width="600" height="600" filter="url(#' + (p.kind === "moon" ? "f-moon" : "f-sat") + ')"/></svg>' +
        '<span class="preview-card__pin" aria-hidden="true"></span>' +
        '<span class="preview-card__label">' + (p.kind === "moon" ? "Mare Tranquillitatis" : fmtCoord(p.lat) + ", " + fmtCoord(p.lng)) + "</span>" +
      "</div>" +
      '<div><p class="eyebrow">Selected place</p><h3 class="preview-card__name">' + escapeHTML(p.name) + '</h3><p class="preview-card__sub">' + metaLine(p) + "</p></div>" +
      '<div class="cat-row">' + cacheBadge(p) + (p.fav ? '<span class="badge badge--fav">★ Favorite</span>' : "") + "</div>" +
      '<div class="preview-card__stats">' +
        '<div class="stat"><b>' + (p.cacheMB ? fmtMB(p.cacheMB) : "Live") + '</b><span>Cache</span></div>' +
        '<div class="stat"><b>' + rc + '</b><span>Races</span></div>' +
        '<div class="stat"><b>' + lastTxt + '</b><span>Flown</span></div>' +
      "</div>" +
      (p.kind === "moon" && !state.ionToken ? '<p class="preview-card__note">Needs a Cesium ion token before first flight.</p>' : "") +
      '<div class="preview-card__actions">' +
        '<button type="button" class="btn btn--secondary btn--sm" data-action="open-preview">Launch pin</button>' +
        '<button type="button" class="btn btn--cta btn--sm" data-action="fly-selected">Fly now</button>' +
      "</div>";
  }

  function renderCacheMeter() {
    var total = places.reduce(function (s, p) { return s + p.cacheMB; }, 0);
    $("#cacheSize").textContent = fmtMB(total);
    var fill = $("#cacheFill");
    fill.style.width = clamp(total / 4000 * 100, 0, 100) + "%";
    fill.style.opacity = state.toggles.cache ? "1" : ".35";
    $("#cacheHint").textContent = state.toggles.cache
      ? "On: revisited places load from disk. Stored on this computer only."
      : "Off by default: tiles stream live each flight. Existing caches stay until cleared.";
  }

  /* ---------- Globe (JS-driven so it can spin to the selected place) ---------- */
  var globe = { el: $("#homeGlobe"), map: $("#homeGlobe .globe__map"), marker: $("#globeMarker"), lng: 9, from: 0, delta: 0, t0: 0, dur: 1400, animating: false, holdUntil: 0, last: 0 };
  function spinGlobeTo(p, instant) {
    globe.el.classList.toggle("is-moon", p.kind === "moon");
    globe.marker.style.setProperty("--my", (p.kind === "moon" ? 50 : (90 - p.lat) / 180 * 100) + "%");
    var delta = ((p.lng - globe.lng + 540) % 360) - 180;
    if (instant || reduced()) { globe.lng = p.lng; globe.animating = false; globe.holdUntil = performance.now() + 8000; applyGlobe(); globe.marker.classList.add("is-on"); return; }
    globe.from = globe.lng; globe.delta = delta; globe.t0 = performance.now(); globe.animating = true;
    globe.marker.classList.remove("is-on");
  }
  function applyGlobe() {
    var D = globe.el.clientWidth || 400;
    var u = (globe.lng + 180) / 360;
    var off = D / 2 - u * 2 * D;
    off = ((off % (2 * D)) + 2 * D) % (2 * D);
    globe.map.style.backgroundPosition = off.toFixed(1) + "px 50%";
  }
  function globeFrame(t) {
    var visible = state.view === "menus" && state.screen === "home" && !document.hidden;
    if (visible) {
      if (globe.animating) {
        var k = clamp((t - globe.t0) / globe.dur, 0, 1);
        globe.lng = globe.from + globe.delta * easeInOut(k);
        if (k >= 1) { globe.animating = false; globe.holdUntil = t + 7000; globe.marker.classList.add("is-on"); }
      } else if (t > globe.holdUntil && !reduced()) {
        globe.lng -= (t - (globe.last || t)) * 0.004;
        globe.marker.classList.remove("is-on");
      }
      applyGlobe();
    }
    globe.last = t;
    window.requestAnimationFrame(globeFrame);
  }

  /* ---------- Fly ---------- */
  function flyTo(id, opts) {
    opts = opts || {};
    var p = placeById(id); if (!p) return;
    if (p.kind === "moon" && !state.ionToken) {
      confirmAsk({ title: "The Moon needs a Cesium ion token", msg: "Lunar terrain streams from Cesium ion. Add your token in Settings, or use a demo token to try this board.", confirm: "Use demo token", danger: false })
        .then(function (ok) {
          if (!ok) return;
          state.ionToken = true; renderPreviewCard();
          toast("Demo Cesium ion token stored locally", "success");
          flyTo(id, opts);
        });
      return;
    }
    p.last = Date.now();
    state.flightPlace = id;
    state.activeRace = opts.race || null;
    if (state.sort === "recent") renderPlaces();
    setScreen("flight");
    setPaused(false);
    var off = state.pins[id] ? describeOffset(state.pins[id]) : "launch spot";
    toast(opts.race ? "Race “" + opts.race.name + "” · Gate 1 of " + opts.race.gates.length + " · Esc pauses"
      : "Linked · 1.5 m hover at " + p.name + " (" + off + ") · Esc pauses", "success", 3800);
  }

  /* ---------- Settings ---------- */
  var DETAIL_HINTS = {
    slow: "Slow: lightest load, softer distance. Best for older GPUs.",
    balanced: "Balanced: sharp near the drone, lighter on the horizon.",
    high: "High detail: crisp to the horizon. Needs a strong GPU and fast network."
  };

  /* -------------------------------------------------------------------
     Add place dialog
     ------------------------------------------------------------------- */
  var addDlg = $("#addPlaceDialog");
  var pick = { lat: null, lng: null, country: "Custom pin" };
  function openAddPlace() {
    pick = { lat: null, lng: null, country: "Custom pin" };
    $("#pickSearch").value = ""; $("#pickName").value = "";
    $("#pickCoords").textContent = "—";
    $("#pickPin").classList.remove("is-on");
    setPickMsg("Click the map or search to drop a pin.", "");
    updateConfirmPlace();
    openDialog(addDlg);
    $("#pickSearch").focus();
  }
  function setPickMsg(msg, kind) {
    var m = $("#pickMsg"); m.textContent = msg;
    m.classList.toggle("is-error", kind === "error"); m.classList.toggle("is-ok", kind === "ok");
  }
  function setPick(lat, lng, name, country) {
    pick.lat = lat; pick.lng = lng; pick.country = country || "Custom pin";
    var pin = $("#pickPin");
    pin.style.left = ((lng + 180) / 360 * 100) + "%";
    pin.style.top = ((90 - lat) / 180 * 100) + "%";
    pin.classList.add("is-on");
    $("#pickCoords").textContent = fmtCoord(lat) + ", " + fmtCoord(lng);
    if (name) $("#pickName").value = name;
    else if (!$("#pickName").value.trim()) $("#pickName").value = "Pinned spot";
    updateConfirmPlace();
  }
  function updateConfirmPlace() {
    $("#confirmPlaceBtn").disabled = !(pick.lat !== null && $("#pickName").value.trim().length >= 2);
  }
  function parseLocation(q) {
    q = q.trim(); if (!q) return { error: "Type a place, a Google Maps URL, or coordinates." };
    var at = q.match(/@(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?)/) || q.match(/[?&](?:q|ll|query)=(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?)/);
    var plain = q.match(/^(-?\d+(?:\.\d+)?)\s*[, ]\s*(-?\d+(?:\.\d+)?)$/);
    var m = at || plain;
    if (m) {
      var lat = parseFloat(m[1]), lng = parseFloat(m[2]);
      if (Math.abs(lat) > 90 || Math.abs(lng) > 180) return { error: "Coordinates out of range: latitude ±90, longitude ±180." };
      return { lat: lat, lng: lng, name: null, country: "Custom pin", via: at ? "Google Maps URL" : "coordinates" };
    }
    var key = q.toLowerCase();
    for (var i = 0; i < GAZETTEER.length; i++) {
      var g = GAZETTEER[i];
      if (g[0].indexOf(key) === 0 || key.indexOf(g[0]) !== -1) return { lat: g[1], lng: g[2], name: g[4], country: g[3], via: "search" };
    }
    return { error: "No match in the demo geocoder. Try “Zermatt”, “Lake Bled”, a Google Maps URL, or “46.02, 7.75”." };
  }
  function pickSearch() {
    var r = parseLocation($("#pickSearch").value);
    if (r.error) { setPickMsg(r.error, "error"); return; }
    setPick(r.lat, r.lng, r.name, r.country);
    setPickMsg("Pinned from " + r.via + ". Adjust by clicking the map.", "ok");
  }
  function confirmPlace() {
    if ($("#confirmPlaceBtn").disabled) return;
    var name = $("#pickName").value.trim();
    var p = { id: "p" + Date.now().toString(36), name: name, country: pick.country, lat: pick.lat, lng: pick.lng, cacheMB: 0, fav: false, last: Date.now(), kind: "earth" };
    places.push(p); races[p.id] = [];
    addDlg.close();
    renderPlaces();
    selectPlace(p.id, { focus: true });
    toast("Added " + name + " · streams live on first flight", "success");
  }

  /* -------------------------------------------------------------------
     PLACE PREVIEW · launch pin map
     ------------------------------------------------------------------- */
  var mapEl = $("#launchMap");
  function setTerrain(p) {
    var seed = (hashStr(p.id + p.name) % 900) + 1;
    ["#turbSat", "#turbMap", "#turbMoon"].forEach(function (s) { var t = $(s); if (t) t.setAttribute("seed", String(seed)); });
    var rnd = mulberry32(seed), out = [];
    for (var i = 0; i < 6; i++) {
      var y0 = rnd() * 600, y1 = rnd() * 600, c1 = rnd() * 600, c2 = rnd() * 600;
      var major = i === 0;
      out.push('<path class="' + (major ? "major" : "") + '" stroke-width="' + (major ? 7 : 3.5) + '" d="M-20 ' + y0.toFixed(0) + " C 200 " + c1.toFixed(0) + ", 400 " + c2.toFixed(0) + ", 620 " + y1.toFixed(0) + '"/>');
      if (i % 2) out.push('<path stroke-width="2.5" d="M' + (rnd() * 600).toFixed(0) + " -20 Q " + (rnd() * 600).toFixed(0) + " 300, " + (rnd() * 600).toFixed(0) + ' 620"/>');
    }
    $("#mapRoads").innerHTML = p.kind === "moon" ? "" : out.join("");
  }
  function currentPreviewPlace() { return placeById(state.selected) || places[0]; }
  function pinFor(id) { if (!state.pins[id]) state.pins[id] = { x: 0, y: 0 }; return state.pins[id]; }
  function describeOffset(pin) {
    var d = Math.hypot(pin.x, pin.y);
    if (d < 0.05) return "Center · 0.0 km";
    var b = (Math.atan2(pin.x, pin.y) * 180 / Math.PI + 360) % 360;
    var dirs = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
    return d.toFixed(1) + " km " + dirs[Math.round(b / 45) % 8];
  }
  function renderPreviewScreen() {
    var p = currentPreviewPlace(); if (!p) return;
    $("#pvName").textContent = p.name;
    $("#pvCoords").textContent = p.kind === "moon" ? "Cesium Moon Terrain · " + fmtCoord(p.lat) + ", " + fmtCoord(p.lng) : p.country + " · " + fmtCoord(p.lat) + ", " + fmtCoord(p.lng);
    var badge = $("#pvBadge");
    if (p.kind === "moon") { badge.className = "badge badge--moon"; badge.textContent = state.ionToken ? "Cesium ion ready" : "Needs Cesium ion token"; }
    else if (p.cacheMB > 0) { badge.className = "badge badge--cache"; badge.textContent = "Cached " + p.cacheMB + " MB"; }
    else { badge.className = "badge badge--live"; badge.textContent = "Live Stream"; }
    $("#terrainRect").setAttribute("filter", "url(#" + (p.kind === "moon" ? "f-moon" : (state.mapMode === "map" ? "f-map" : "f-sat")) + ")");
    mapEl.setAttribute("data-mode", state.mapMode);
    renderPin();
    renderRaceList();
  }
  function renderPin() {
    var p = currentPreviewPlace(); if (!p) return;
    var pin = pinFor(p.id);
    var w = mapEl.clientWidth, h = mapEl.clientHeight; if (!w) return;
    var zoom = ZOOMS[state.zoomIdx];
    var km = Math.min(w, h) / 6 * zoom;
    mapEl.style.setProperty("--km", km + "px");
    mapEl.style.setProperty("--zoom", String(zoom));
    var x = w / 2 + pin.x * km, y = h / 2 - pin.y * km;
    var pinEl = $("#mapPin"); pinEl.style.left = x + "px"; pinEl.style.top = y + "px";
    var teth = $("#mapTether");
    teth.style.width = (Math.hypot(pin.x, pin.y) * km) + "px";
    teth.style.transform = "rotate(" + (Math.atan2(-pin.y, pin.x) * 180 / Math.PI) + "deg)";
    var half = zoom >= 2;
    $("#mapScaleBar").style.width = (half ? km / 2 : km) + "px";
    $("#mapScaleLabel").textContent = half ? "500 m" : "1 km";
    $("#zoomOut").textContent = zoom + "×";
    $("#offsetOut").textContent = describeOffset(pin);
    var lat = p.lat + pin.y / 110.574;
    var lng = p.lng + pin.x / (111.32 * Math.cos(p.lat * Math.PI / 180));
    $("#pinCoordsOut").textContent = fmtCoord(lat) + ", " + fmtCoord(lng);
    $("[data-action='zoom-out']").disabled = state.zoomIdx === 0;
    $("[data-action='zoom-in']").disabled = state.zoomIdx === ZOOMS.length - 1;
  }
  function setPinFromEvent(e) {
    var p = currentPreviewPlace(); if (!p) return;
    var r = mapEl.getBoundingClientRect();
    var km = Math.min(r.width, r.height) / 6 * ZOOMS[state.zoomIdx];
    var x = (e.clientX - r.left - r.width / 2) / km;
    var y = -(e.clientY - r.top - r.height / 2) / km;
    var pin = pinFor(p.id);
    pin.x = Math.round(clamp(x, -3, 3) * 20) / 20;
    pin.y = Math.round(clamp(y, -3, 3) * 20) / 20;
    renderPin();
  }
  function renderRaceList() {
    var p = currentPreviewPlace(), list = races[p.id] || [], ul = $("#raceList");
    if (!list.length) { ul.innerHTML = '<li class="race-row__empty">No races yet. Build one with ＋ New.</li>'; return; }
    ul.innerHTML = list.map(function (r, i) {
      return '<li class="race-row" style="animation-delay:' + (i * 50) + 'ms">' +
        '<span class="race-row__text"><span class="race-row__name">' + escapeHTML(r.name) + '</span>' +
        '<span class="race-row__meta">' + r.gates.length + " gates · " + (r.mode === "lap" ? "Lap" : "Point-to-Point") + "</span></span>" +
        '<button type="button" class="icon-btn" data-action="edit-race" data-race="' + r.id + '" aria-label="Edit ' + escapeHTML(r.name) + '" title="Edit"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="M13.5 3.5l3 3L7 16H4v-3z" fill="none" stroke="currentColor" stroke-width="1.5"/></svg></button>' +
        '<button type="button" class="btn btn--primary btn--sm" data-action="start-built-race" data-race="' + r.id + '"' + (r.gates.length < 2 ? " disabled" : "") + ">Start</button>" +
        "</li>";
    }).join("");
  }
  function raceById(placeId, raceId) {
    var list = races[placeId] || [];
    for (var i = 0; i < list.length; i++) if (list[i].id === raceId) return list[i];
    return null;
  }

  /* -------------------------------------------------------------------
     IN-FLIGHT
     ------------------------------------------------------------------- */
  var flightScreen = $(".screen--flight");
  var sky = $("#sky");
  function setPaused(p) {
    state.paused = p;
    flightScreen.classList.toggle("is-paused", p);
    $("#resumeHint").hidden = p;
    $("#pauseDrawer").setAttribute("aria-hidden", String(!p));
    $("#pauseDrawer").inert = !p;
  }
  function renderFlightPlace() {
    var p = placeById(state.flightPlace) || placeById(state.selected) || places[0]; if (!p) return;
    state.flightPlace = p.id;
    $("#flightPlace").textContent = p.name;
    $("#flightCoords").textContent = p.kind === "moon" ? "Cesium Moon Terrain · no cloud layer" : p.country + " · " + fmtCoord(p.lat) + ", " + fmtCoord(p.lng);
    updateSky();
    var chip = $("#raceChip");
    if (state.activeRace) { chip.hidden = false; state.raceStart = Date.now(); state.raceElapsed = 0; }
    else chip.hidden = true;
  }

  var SKY_KEYS = [
    [300, "#0b1030", "#2a2552", "#6b4a6e", 0.06],
    [360, "#24345f", "#7a6a93", "#f2a07a", 0.32],
    [420, "#3a62a0", "#8fb0d8", "#ffd0a0", 0.62],
    [540, "#2f6fc4", "#79aee6", "#cfe6fa", 0.95],
    [780, "#2a78d8", "#6aa9e8", "#d6ecff", 1],
    [990, "#3474c6", "#86b2dc", "#f0dfb8", 0.95],
    [1080, "#41528f", "#c98a6a", "#ffb35c", 0.72],
    [1170, "#25234f", "#8a4a6a", "#f2705a", 0.36],
    [1260, "#0e1230", "#2b2a52", "#4a3a62", 0.1],
    [1380, "#04060f", "#0b0f22", "#151a33", 0.03]
  ];
  function skyAt(m) {
    for (var i = 0; i < SKY_KEYS.length - 1; i++) {
      var a = SKY_KEYS[i], b = SKY_KEYS[i + 1];
      if (m <= b[0]) {
        var t = clamp((m - a[0]) / (b[0] - a[0]), 0, 1);
        return { top: mix(a[1], b[1], t), mid: mix(a[2], b[2], t), hor: mix(a[3], b[3], t), L: lerp(a[4], b[4], t) };
      }
    }
    var z = SKY_KEYS[SKY_KEYS.length - 1];
    return { top: z[1], mid: z[2], hor: z[3], L: z[4] };
  }
  function todFor(m) { return m < 420 ? "dawn" : m < 1020 ? "day" : m < 1140 ? "golden" : m < 1230 ? "dusk" : "night"; }
  var TOD_MIN = { dawn: 375, day: 780, golden: 1080, dusk: 1170, night: 1290 };

  function updateSky() {
    var m = state.minutes, s = skyAt(m), L = s.L;
    var p = placeById(state.flightPlace);
    var moon = p && p.kind === "moon";
    var st = sky.style;
    var dark = "#05070c";
    if (moon) {
      st.setProperty("--sky-top", "#000003"); st.setProperty("--sky-mid", "#04050b"); st.setProperty("--sky-hor", "#10121b");
      st.setProperty("--t-far", "#55565e"); st.setProperty("--t-mid", "#76777f"); st.setProperty("--t-near", "#9a9ba2"); st.setProperty("--t-sea", "#66676f");
      st.setProperty("--star-o", "1"); st.setProperty("--sun-o", "1"); st.setProperty("--moon-o", "0");
      st.setProperty("--sun-x", "78%"); st.setProperty("--sun-y", "22%");
      st.setProperty("--fog-c", "#10121b");
      sky.setAttribute("data-sky", "none");
    } else {
      st.setProperty("--sky-top", s.top); st.setProperty("--sky-mid", s.mid); st.setProperty("--sky-hor", s.hor);
      var lightK = 0.12 + 0.88 * L;
      st.setProperty("--t-far", mix(dark, mix(s.hor, "#5d7690", 0.55), 0.35 + 0.65 * L));
      st.setProperty("--t-mid", mix(dark, "#46654f", lightK));
      st.setProperty("--t-sea", mix(dark, mix("#2a5f8f", s.hor, 0.25), lightK));
      st.setProperty("--t-near", mix(dark, "#2b3f2f", lightK));
      var sunT = (m - 360) / (1200 - 360);
      st.setProperty("--sun-x", (8 + 84 * clamp(sunT, 0, 1)) + "%");
      st.setProperty("--sun-y", (72 - Math.sin(Math.PI * clamp(sunT, 0, 1)) * 58) + "%");
      st.setProperty("--sun-o", String(clamp(Math.sin(Math.PI * sunT) * 3, 0, 1)));
      st.setProperty("--moon-o", String(clamp((0.35 - L) / 0.25, 0, 1)));
      st.setProperty("--star-o", String(clamp((0.45 - L) / 0.4, 0, 1)));
      var lit = mix("#ffffff", s.hor, 0.35);
      var cloud = state.sky === "overcast" ? mix("#2b3040", mix("#d9dee6", s.hor, 0.2), L) : mix("#2a3045", lit, L);
      st.setProperty("--cloud", cloud);
      st.setProperty("--cloud-shade", mix(cloud, state.sky === "overcast" ? "#4a5060" : "#7f8aa0", 0.35));
      st.setProperty("--fog-c", mix(s.hor, "#b8c2cf", 0.25));
      sky.setAttribute("data-sky", state.sky);
    }
    st.setProperty("--hl-o", state.toggles.headlight ? String(clamp(0.2 + (1 - (moon ? 0.4 : L)) * 0.9, 0, 1)) : "0");
    sky.classList.toggle("has-fog", state.toggles.fog);
    var slider = $("#timeSlider");
    slider.value = String(m); fillSlider(slider);
    slider.setAttribute("aria-valuetext", fmtTime(m));
    $("#timeOut").textContent = fmtTime(m);
  }
  var todTween = null;
  function tweenMinutes(target) {
    if (todTween) window.cancelAnimationFrame(todTween);
    if (reduced()) { state.minutes = target; updateSky(); return; }
    var from = state.minutes, t0 = performance.now(), dur = 700;
    function step(t) {
      var k = clamp((t - t0) / dur, 0, 1);
      state.minutes = lerp(from, target, easeInOut(k));
      updateSky();
      if (k < 1) todTween = window.requestAnimationFrame(step); else todTween = null;
    }
    todTween = window.requestAnimationFrame(step);
  }

  /* FPS / perf / OSD simulation */
  var frameTimes = [];
  function tick() {
    if (state.view !== "menus" || state.screen !== "flight") return;
    var base = { slow: 72, balanced: 58, high: 44 }[state.detail] - (state.toggles.perf ? 1 : 0);
    var jitter = state.paused ? 1 : 4;
    var fps = Math.round(base + (Math.random() - 0.5) * jitter * 2);
    var low = Math.round(fps - 8 - Math.random() * 3);
    var ms = (1000 / fps).toFixed(1);
    var bar = $("#fpsBar");
    bar.textContent = fps + " FPS · 1% " + low + " · " + ms + "ms";
    bar.classList.toggle("is-warn", fps < 50);
    frameTimes.push(+ms); if (frameTimes.length > 40) frameTimes.shift();
    if (state.toggles.perf) {
      $("#perfCpu").textContent = (ms * 0.55 + Math.random()).toFixed(1) + " ms";
      $("#perfGpu").textContent = (ms * 0.82 + Math.random()).toFixed(1) + " ms";
      var tiles = { slow: 180, balanced: 312, high: 540 }[state.detail];
      $("#perfTiles").textContent = (tiles + Math.round(Math.random() * 20)) + " / " + Math.round(Math.random() * 9) + " loading";
      var pts = frameTimes.map(function (v, i) { return (i * 120 / 39).toFixed(1) + "," + clamp(28 - (v - 10) * 1.6, 1, 27).toFixed(1); });
      $("#perfSpark").setAttribute("points", pts.join(" "));
    }
    if (!state.paused) {
      $("#osdAlt").textContent = (12 + Math.random() * 30).toFixed(1);
      $("#osdSpd").textContent = String(Math.round(40 + Math.random() * 60));
      $$(".stick i").forEach(function (s) { s.style.transform = "translate(" + ((Math.random() - 0.5) * 22).toFixed(0) + "px," + ((Math.random() - 0.5) * 22).toFixed(0) + "px)"; });
      if (state.activeRace) {
        state.raceElapsed = (state.raceElapsed || 0) + 0.5;
        var r = state.activeRace, gate = Math.min(r.gates.length, 1 + Math.floor(state.raceElapsed / 4));
        $("#raceChip").textContent = "🏁 " + r.name + " · Gate " + gate + "/" + r.gates.length + " · " + state.raceElapsed.toFixed(1) + " s";
      }
    } else if (state.activeRace) {
      $("#raceChip").textContent = "🏁 " + state.activeRace.name + " · paused · " + (state.raceElapsed || 0).toFixed(1) + " s";
    }
  }

  /* -------------------------------------------------------------------
     RACE BUILDER
     ------------------------------------------------------------------- */
  function cloneGates(g) { return g.map(function (x) { return Object.assign({}, x); }); }
  function openBuilder(raceId) {
    var p = currentPreviewPlace();
    var r = raceId ? raceById(p.id, raceId) : null;
    state.builder = {
      placeId: p.id,
      raceId: r ? r.id : null,
      name: r ? r.name : "New Race " + ((races[p.id] || []).length + 1),
      mode: r ? r.mode : "lap",
      gates: r ? cloneGates(r.gates) : [],
      sel: r && r.gates.length ? 0 : -1,
      undo: []
    };
    $("#raceName").value = state.builder.name;
    segSet("racemode", state.builder.mode, true);
    setScreen("race");
    renderBuilder();
  }
  function snapshot() {
    var b = state.builder;
    b.undo.push({ gates: cloneGates(b.gates), sel: b.sel });
    if (b.undo.length > 50) b.undo.shift();
  }
  function placeGate() {
    var b = state.builder; if (!b) return;
    snapshot();
    var g = nextGate(b.gates);
    b.gates.push(g); b.sel = b.gates.length - 1;
    renderBuilder(g.id);
  }
  function gateDist(a, b) { return Math.round(Math.hypot(a.x - b.x, (a.y - b.y) / 0.65) * 0.5); }
  function renderBuilder(newId) {
    var b = state.builder; if (!b) return;
    var gl = $("#gateList");
    $("#gateCount").textContent = b.gates.length + (b.gates.length === 1 ? " gate" : " gates");
    if (!b.gates.length) {
      gl.innerHTML = '<li class="gate-empty">No gates yet. Press <kbd class="kbd kbd--sm">Space</kbd> or ＋ Place Gate to drop one ahead of the drone.</li>';
    } else {
      gl.innerHTML = b.gates.map(function (g, i) {
        var from = i ? gateDist(g, b.gates[i - 1]) + " m from G" + i : "Start gate";
        return '<li class="gate-row' + (i === b.sel ? " is-selected" : "") + '" data-gate="' + i + '">' +
          '<button type="button" class="gate-row__select" data-action="select-gate" aria-pressed="' + (i === b.sel) + '">' +
            '<span class="gate-row__num">' + (i + 1) + '</span>' +
            '<span class="gate-row__text"><b>Gate ' + (i + 1) + '</b><small>' + from + " · " + g.h.toFixed(1) + " m</small></span>" +
          "</button>" +
          '<button type="button" class="icon-btn" data-action="gate-up" aria-label="Move gate ' + (i + 1) + ' up"' + (i === 0 ? " disabled" : "") + ">↑</button>" +
          '<button type="button" class="icon-btn" data-action="gate-down" aria-label="Move gate ' + (i + 1) + ' down"' + (i === b.gates.length - 1 ? " disabled" : "") + ">↓</button>" +
          '<button type="button" class="icon-btn icon-btn--danger" data-action="gate-remove" aria-label="Remove gate ' + (i + 1) + '">✕</button>' +
          "</li>";
      }).join("");
      var selRow = $(".gate-row.is-selected", gl);
      if (selRow) selRow.scrollIntoView({ block: "nearest" });
    }
    $("#undoBtn").disabled = !b.undo.length;
    $("#clearBtn").disabled = !b.gates.length;
    var canStart = b.gates.length >= 2;
    $("#startRaceBtn").disabled = !canStart;
    $("#startHint").textContent = canStart ? (b.mode === "lap" ? "Lap: finish through Gate 1 again." : "Point-to-Point: finish at Gate " + b.gates.length + ".") : "Place at least 2 gates to start.";
    drawCourse(newId);
    renderInspector();
  }
  function drawCourse(newId) {
    var b = state.builder, svg = $("#courseSvg"); if (!b) { svg.innerHTML = ""; return; }
    var g = b.gates, out = [];
    if (g.length > 1) {
      var d = "M" + g[0].x + " " + g[0].y;
      for (var i = 1; i < g.length; i++) {
        var mx = (g[i - 1].x + g[i].x) / 2, my = (g[i - 1].y + g[i].y) / 2;
        d += " Q" + g[i - 1].x + " " + g[i - 1].y + " " + mx + " " + my;
      }
      d += " L" + g[g.length - 1].x + " " + g[g.length - 1].y;
      out.push('<path class="course__path" d="' + d + '"/>');
      if (b.mode === "lap" && g.length > 2) out.push('<path class="course__path course__path--loop" d="M' + g[g.length - 1].x + " " + g[g.length - 1].y + " L" + g[0].x + " " + g[0].y + '"/>');
    }
    var order = g.map(function (x, i) { return i; }).sort(function (a, c) { return g[a].y - g[c].y; });
    order.forEach(function (i) {
      var gt = g[i], s = 0.45 + (gt.y - 180) / 420 * 0.8;
      var w = 74 * s, h = 54 * s, lift = (gt.h * 6) * s;
      var top = -h - lift;
      out.push('<g class="gate' + (i === b.sel ? " is-selected" : "") + (gt.id === newId ? " is-new" : "") + '" data-gate-idx="' + i + '" transform="translate(' + gt.x.toFixed(1) + " " + gt.y.toFixed(1) + ')">' +
        '<ellipse class="gate__shadow" cx="0" cy="2" rx="' + (w * 0.6).toFixed(1) + '" ry="' + (6 * s).toFixed(1) + '"/>' +
        '<line class="gate__pole" x1="' + (-w / 2).toFixed(1) + '" y1="0" x2="' + (-w / 2).toFixed(1) + '" y2="' + (top + h).toFixed(1) + '"/>' +
        '<line class="gate__pole" x1="' + (w / 2).toFixed(1) + '" y1="0" x2="' + (w / 2).toFixed(1) + '" y2="' + (top + h).toFixed(1) + '"/>' +
        '<g transform="rotate(' + (gt.yaw % 180 === 0 ? 0 : (gt.yaw % 90 ? 6 : 0)) + ')">' +
          '<rect class="gate__inner" x="' + (-w / 2).toFixed(1) + '" y="' + top.toFixed(1) + '" width="' + w.toFixed(1) + '" height="' + h.toFixed(1) + '" rx="' + (6 * s).toFixed(1) + '"/>' +
          '<rect class="gate__frame" x="' + (-w / 2).toFixed(1) + '" y="' + top.toFixed(1) + '" width="' + w.toFixed(1) + '" height="' + h.toFixed(1) + '" rx="' + (6 * s).toFixed(1) + '"/>' +
        "</g>" +
        '<text class="gate__label" x="0" y="' + (top - 8).toFixed(1) + '">' + (i + 1) + "</text>" +
        "</g>");
    });
    svg.innerHTML = out.join("");
  }
  function renderInspector() {
    var b = state.builder, el = $("#gateInspector");
    if (!b || b.sel < 0 || !b.gates[b.sel]) {
      el.innerHTML = '<h4>Selected gate</h4><p class="field-hint">Select a gate in the list or the scene to edit it. <kbd class="kbd kbd--sm">Space</kbd> places a gate ahead of the drone.</p>';
      return;
    }
    var g = b.gates[b.sel];
    el.innerHTML =
      '<div class="panel__head"><h4>Gate ' + (b.sel + 1) + '</h4><span class="panel__count">of ' + b.gates.length + "</span></div>" +
      "<dl><dt>Position</dt><dd>" + Math.round((g.x - 500) * 0.5) + " m, " + Math.round((540 - g.y) * 0.77) + " m</dd>" +
      "<dt>Height</dt><dd>" + g.h.toFixed(1) + " m</dd><dt>Heading</dt><dd>" + ((g.yaw % 360 + 360) % 360) + "°</dd></dl>" +
      '<label class="field-label" for="gateHeight">Height <output class="mono">' + g.h.toFixed(1) + ' m</output></label>' +
      '<input type="range" class="slider" id="gateHeight" min="1" max="12" step="0.5" value="' + g.h + '">' +
      '<div class="gate-inspector__row">' +
        '<button type="button" class="btn btn--secondary btn--sm" data-action="gate-rot" data-deg="-15">⟲ 15°</button>' +
        '<button type="button" class="btn btn--secondary btn--sm" data-action="gate-rot" data-deg="15">⟳ 15°</button>' +
      "</div>";
    fillSlider($("#gateHeight"));
  }
  function saveRace(quiet) {
    var b = state.builder; if (!b) return null;
    var name = $("#raceName").value.trim() || "Untitled Race";
    b.name = name; $("#raceName").value = name;
    var list = races[b.placeId] || (races[b.placeId] = []);
    var r = b.raceId ? raceById(b.placeId, b.raceId) : null;
    if (!r) { r = { id: "r" + Date.now().toString(36) }; list.unshift(r); b.raceId = r.id; }
    r.name = name; r.mode = b.mode; r.gates = cloneGates(b.gates);
    renderRaceList(); renderPreviewCard();
    if (!quiet) toast("Saved “" + name + "” · " + r.gates.length + " gates · " + (r.mode === "lap" ? "Lap" : "Point-to-Point"), "success");
    return r;
  }

  /* -------------------------------------------------------------------
     Screen switching
     ------------------------------------------------------------------- */
  var stage = $("#stage");
  function setScreen(s) {
    state.screen = s;
    stage.setAttribute("data-screen", s);
    $$("[data-screen-panel]").forEach(function (p) { p.hidden = p.getAttribute("data-screen-panel") !== s; });
    segSet("screen", s, true);
    if (s === "preview") renderPreviewScreen();
    if (s === "flight") { renderFlightPlace(); tick(); }
    if (s === "race" && !state.builder) {
      var p = currentPreviewPlace(), list = races[p.id] || [];
      openBuilder(list.length ? list[0].id : null);
      return;
    }
    if (s === "race") renderBuilder();
    window.requestAnimationFrame(function () { $$(".seg").forEach(placeThumb); if (s === "preview") renderPin(); });
  }

  /* -------------------------------------------------------------------
     ONBOARDING
     ------------------------------------------------------------------- */
  var OB_TITLES = ["", "Welcome to Liftoff Earth", "Connect Google's 3D world", "Link Liftoff (offline Free Flight)", "Pick your first launch spot"];
  var onboard = $("#onboard"), obDialog = $("#onboardDialog");
  function obGate(n) {
    var ob = state.ob;
    if (n === 1 && !$("#calibCheck").checked) return "Confirm the depth check to continue.";
    if (n === 2 && !ob.keyValid) return "Enter a valid key, or use Fill Demo Key.";
    if (n === 3) {
      var pre = ob.pre;
      if (!(pre.offline && pre.gfx && pre.free)) return "Tick all three checklist items.";
      if (!ob.linked) return "Simulate the Liftoff link to continue.";
    }
    return "";
  }
  function showStep(n) {
    var ob = state.ob;
    ob.step = n; ob.maxStep = Math.max(ob.maxStep, n);
    $$(".ob-step", onboard).forEach(function (s) { s.hidden = +s.getAttribute("data-step") !== n; });
    $$(".stepper__step", onboard).forEach(function (b) {
      var k = +b.getAttribute("data-goto");
      b.classList.toggle("is-current", k === n);
      b.classList.toggle("is-done", k < n || (k < ob.maxStep && k !== n));
      b.disabled = k > ob.maxStep;
      if (k === n) b.setAttribute("aria-current", "step"); else b.removeAttribute("aria-current");
    });
    $("#obProgress").style.width = (n / 4 * 100) + "%";
    $("#obStepNum").textContent = "Step " + n + " of 4";
    $("#obTitle").textContent = OB_TITLES[n];
    $("#obBack").style.visibility = n === 1 ? "hidden" : "visible";
    $("#obNext").hidden = n === 4;
    $("#obFinish").hidden = n !== 4;
    updateObGate();
    window.requestAnimationFrame(function () { $$(".seg").forEach(placeThumb); });
  }
  function updateObGate() {
    var msg = obGate(state.ob.step);
    $("#obGate").textContent = msg;
    $("#obNext").disabled = !!msg;
  }
  function launchOnboarding() {
    $("#onboardDialogHost").appendChild(onboard);
    openDialog(obDialog);
    var first = $(".ob-step:not([hidden]) button, .ob-step:not([hidden]) input", onboard);
    if (first) first.focus();
  }
  obDialog.addEventListener("close", function () { $("#onboardHost").appendChild(onboard); });

  function validateKey() {
    var v = $("#apiKey").value, has = v.length > 0;
    var rules = { prefix: v.indexOf("AIza") === 0, spaces: has && !/\s/.test(v), length: v.length >= 30 };
    Object.keys(rules).forEach(function (k) {
      var li = $("#keyRules [data-rule='" + k + "']");
      li.classList.toggle("is-ok", rules[k]);
      li.classList.toggle("is-bad", has && !rules[k]);
    });
    var ok = rules.prefix && rules.spaces && rules.length;
    state.ob.keyValid = ok;
    var input = $("#apiKey");
    input.classList.toggle("is-valid", ok);
    input.classList.toggle("is-invalid", has && !ok);
    input.setAttribute("aria-invalid", String(has && !ok));
    var mask = "—";
    if (has) mask = v.length <= 8 ? new Array(v.length + 1).join("•") : v.slice(0, 4) + new Array(Math.min(v.length - 7, 28) + 1).join("•") + v.slice(-3);
    $("#keyMask").textContent = mask;
    updateObGate();
  }
  function demoKey() {
    var chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_", s = "AIzaSy";
    while (s.length < 39) s += chars.charAt(Math.floor(Math.random() * chars.length));
    return s;
  }
  function setLink(stateName) {
    var badge = $("#linkBadge");
    badge.setAttribute("data-state", stateName);
    var copy = {
      waiting: ["Waiting for Liftoff", "Start a Free Flight to begin", "—", "—"],
      handshake: ["Handshake…", "Checking protocol version and offline mode", "—", "syncing"],
      linked: ["Linked", "1.5 m hover ready · collision streaming", "1.50 m", "48 meshes"]
    }[stateName];
    $("#linkTitle").textContent = copy[0]; $("#linkSub").textContent = copy[1];
    $("#telAlt").textContent = copy[2]; $("#telCol").textContent = copy[3];
    var order = ["waiting", "handshake", "linked"], idx = order.indexOf(stateName);
    $$(".link-steps span").forEach(function (s, i) { s.classList.toggle("is-on", i <= idx); });
    $$(".link-steps i").forEach(function (s, i) { s.classList.toggle("is-on", i < idx); });
    var btn = $("#simLinkBtn");
    btn.disabled = stateName === "handshake";
    btn.textContent = stateName === "linked" ? "Re-run link test" : stateName === "handshake" ? "Linking…" : "Simulate Liftoff Link";
  }
  function simulateLink() {
    var ob = state.ob; if (ob.linking) return;
    ob.linking = true; ob.linked = false; updateObGate();
    setLink("handshake");
    window.setTimeout(function () {
      ob.linking = false; ob.linked = true;
      setLink("linked"); updateObGate();
    }, reduced() ? 400 : 1500);
  }
  var SPOTS = ["portofino", "cos", "fira", "moon"];
  function renderSpots() {
    var host = $("#spotCards");
    host.innerHTML = SPOTS.map(function (id) {
      var p = placeById(id) || DEFAULT_PLACES.filter(function (d) { return d.id === id; })[0];
      var pos = bgPos(p.lat, p.lng, 9, 4.5), on = state.ob.spot === id;
      return '<button type="button" class="spot-card" role="radio" aria-checked="' + on + '" tabindex="' + (on ? 0 : -1) + '" data-spot="' + id + '">' +
        '<span class="spot-card__art' + (p.kind === "moon" ? " spot-card__art--moon" : "") + '" style="--tx:' + pos.x + ";--ty:" + pos.y + '" aria-hidden="true"></span>' +
        "<strong>" + escapeHTML(p.name) + "</strong><small>" + (p.kind === "moon" ? "3 lunar sites · Cesium ion" : escapeHTML(p.country) + " · " + (p.cacheMB ? "Cached" : "Live")) + "</small></button>";
    }).join("");
  }
  function finishOnboarding() {
    var id = state.ob.spot;
    if (!placeById(id)) {
      var d = DEFAULT_PLACES.filter(function (x) { return x.id === id; })[0];
      if (d) { places.push(Object.assign({}, d, { last: Date.now() })); seedRaces(d); }
    }
    if (obDialog.open) obDialog.close();
    setView("menus");
    setScreen("home");
    renderPlaces();
    selectPlace(id, { focus: true });
    var p = placeById(id);
    stage.scrollIntoView({ block: "start", behavior: reduced() ? "auto" : "smooth" });
    toast("Welcome aboard. " + p.name + " is selected: press Enter to fly.", "success", 4200);
  }

  /* -------------------------------------------------------------------
     DESIGN SYSTEM · tokens inspector
     ------------------------------------------------------------------- */
  var SWATCHES = ["--bg-0", "--bg-1", "--surface-1", "--surface-2", "--surface-3", "--surface-inset", "--text-1", "--text-2", "--text-3", "--accent-1", "--accent-2", "--accent-3", "--success", "--warning", "--danger", "--info"];
  var GRADS = ["--grad-cta", "--grad-track", "--grad-status", "--grad-surface", "--grad-glow", "--hairline-accent"];
  function renderTokens() {
    var cs = window.getComputedStyle(root);
    var surface = cs.getPropertyValue("--surface-1").trim();
    var sw = $("#tokSwatches");
    if (!sw.children.length) {
      sw.innerHTML = SWATCHES.map(function (n) {
        return '<button type="button" class="swatch" data-copy="var(' + n + ')" title="Copy var(' + n + ')">' +
          '<span class="swatch__chip" style="background: var(' + n + ')"></span>' +
          '<span class="swatch__name">' + n + '</span><span class="swatch__val" data-val="' + n + '"></span></button>';
      }).join("");
      $("#tokGradients").innerHTML = GRADS.map(function (n) {
        var bg = n === "--grad-glow" ? "var(--grad-glow), var(--bg-0)" : "var(" + n + ")";
        return '<button type="button" class="grad-chip" style="background: ' + bg + '" data-copy="var(' + n + ')" title="Copy var(' + n + ')"><code>' + n + "</code></button>";
      }).join("");
    }
    $$("[data-val]", sw).forEach(function (el) {
      var n = el.getAttribute("data-val"), v = cs.getPropertyValue(n).trim();
      var txt = v;
      if (/^--text/.test(n) && /^#/.test(v) && /^#/.test(surface)) {
        var c = contrast(v, surface);
        txt = v + " · " + c.toFixed(1) + ":1 " + (c >= 7 ? "AAA" : c >= 4.5 ? "AA" : "Large");
      }
      el.textContent = txt;
    });
    $$("#tokRadii [data-tok]").forEach(function (el) { el.textContent = cs.getPropertyValue(el.getAttribute("data-tok")).trim(); });
  }
  function copyText(t) {
    function done() { toast("Copied " + t, "success", 1800); }
    if (navigator.clipboard && window.isSecureContext) {
      navigator.clipboard.writeText(t).then(done, function () { toast("Token: " + t, "", 2400); });
    } else {
      var ta = document.createElement("textarea");
      ta.value = t; ta.setAttribute("readonly", ""); ta.style.position = "fixed"; ta.style.opacity = "0";
      document.body.appendChild(ta); ta.select();
      var ok = false; try { ok = document.execCommand("copy"); } catch (e) { ok = false; }
      document.body.removeChild(ta);
      if (ok) done(); else toast("Token: " + t, "", 2400);
    }
  }

  /* Demo place card in the catalog (isolated from real data) */
  var demoPlace = { id: "demo", name: "Portofino", country: "Italy", lat: 44.3030, lng: 9.2090, cacheMB: 286, fav: true, last: now, kind: "earth" };
  function renderDemoCard(selected) {
    $("#demoPlaceCard").innerHTML = placeCardHTML(demoPlace, 0, !!selected);
  }

  /* -------------------------------------------------------------------
     ICONS · gallery & splash
     ------------------------------------------------------------------- */
  function renderIconGallery() {
    $("#iconGallery").innerHTML = ICONS.map(function (ic, i) {
      return '<button type="button" class="icon-option" role="radio" aria-checked="false" tabindex="-1" data-icon="' + ic.id + '">' +
        '<span class="icon-option__check" aria-hidden="true">✓</span>' +
        '<span class="icon-option__well"><img src="' + ic.file + '" alt="" width="150" height="150"></span>' +
        '<span class="eyebrow">Option ' + (i + 1) + "</span><strong>" + ic.title + "</strong><p>" + ic.note + "</p>" +
        '<code class="icon-option__file">' + ic.file.split("/").pop() + "</code></button>";
    }).join("");
  }
  var splashTimer = null;
  function runSplash() {
    if (splashTimer) window.clearInterval(splashTimer);
    var fill = $("#splashFill"), bar = $("#splashBar"), status = $("#splashStatus"), pct = 0;
    var steps = [[0, "Linking Liftoff…"], [25, "Streaming 3D tiles…"], [60, "Building collision meshes…"], [90, "Ready for takeoff"]];
    function paint() {
      fill.style.width = pct + "%"; bar.setAttribute("aria-valuenow", String(Math.round(pct)));
      for (var i = steps.length - 1; i >= 0; i--) if (pct >= steps[i][0]) { status.textContent = steps[i][1]; break; }
    }
    if (reduced()) { pct = 100; paint(); return; }
    paint();
    splashTimer = window.setInterval(function () {
      pct = Math.min(100, pct + 3 + Math.random() * 6);
      paint();
      if (pct >= 100) { window.clearInterval(splashTimer); splashTimer = null; }
    }, 120);
  }

  /* -------------------------------------------------------------------
     Wire up: segment & toggle handlers
     ------------------------------------------------------------------- */
  segHandlers.screen = function (v) { setScreen(v); if (v === "flight") setPaused(true); };
  segHandlers.sort = function (v) { state.sort = v; renderPlaces(); };
  segHandlers.detail = function (v) {
    state.detail = v; $("#detailHint").textContent = DETAIL_HINTS[v];
    tick();
    if (state.screen === "flight") toast("Detail Level: " + { slow: "Slow", balanced: "Balanced", high: "High detail" }[v] + " · tiles reload", "", 2000);
  };
  segHandlers.mapmode = function (v) { state.mapMode = v; renderPreviewScreen(); };
  segHandlers.tod = function (v) { tweenMinutes(TOD_MIN[v]); };
  segHandlers.skypreset = function (v) { state.sky = v; updateSky(); };
  segHandlers.racemode = function (v) { if (state.builder) { state.builder.mode = v; renderBuilder(); } };
  segHandlers.pickmode = function (v) { $("#picker").setAttribute("data-mode", v); };

  toggleHandlers.fps = function (on) { $("#fpsBar").hidden = !on; };
  toggleHandlers.perf = function (on) { $("#perfCard").hidden = !on; if (on) tick(); };
  toggleHandlers.props = function (on) { $(".fpv").classList.toggle("props-hidden", on); };
  toggleHandlers.fog = function () { updateSky(); };
  toggleHandlers.headlight = function () { updateSky(); };
  toggleHandlers.cache = function (on) { renderCacheMeter(); toast(on ? "Tile cache on · stored on this computer only" : "Tile cache off · tiles stream live", "", 2400); };

  /* -------------------------------------------------------------------
     Wire up: click delegation
     ------------------------------------------------------------------- */
  var actions = {
    "launch-onboarding": launchOnboarding,
    "close-onboarding": function () { if (obDialog.open) obDialog.close(); },
    "close-dialog": function (el) { var d = el.closest("dialog"); if (d) d.close(); },
    "quit": function () {
      confirmAsk({ title: "Quit Liftoff Earth?", msg: "Liftoff keeps running. The drone is unlinked and the Viewer closes.", confirm: "Quit", danger: true })
        .then(function (ok) { if (ok) toast("The Viewer would close here (design board stays open).", "", 2800); });
    },
    "add-place": openAddPlace,
    "toggle-settings": function (el) {
      var open = el.getAttribute("aria-expanded") !== "true";
      el.setAttribute("aria-expanded", String(open));
      $("#settingsBody").hidden = !open;
      if (open) window.requestAnimationFrame(function () { $$("#settingsBody .seg").forEach(placeThumb); });
    },
    "open-cache": function () { toast("Opened the tile cache folder in Finder / Explorer", "", 2600); },
    "select-place": function (el) {
      var card = el.closest(".place-card");
      if (card.closest("#demoPlaceCard")) { renderDemoCard(!card.classList.contains("is-selected")); return; }
      selectPlace(card.getAttribute("data-place"));
    },
    "fav": function (el) {
      var card = el.closest(".place-card");
      if (card.closest("#demoPlaceCard")) { demoPlace.fav = !demoPlace.fav; renderDemoCard(card.classList.contains("is-selected")); return; }
      var p = placeById(card.getAttribute("data-place")); p.fav = !p.fav;
      el.setAttribute("aria-pressed", String(p.fav));
      toast(p.fav ? "★ " + p.name + " added to Favorites" : p.name + " removed from Favorites", "", 1800);
      if (state.sort === "fav") { renderPlaces(); var b = $(".place-card[data-place='" + p.id + "'] .icon-btn--star", placeList); if (b) b.focus(); }
      renderPreviewCard();
    },
    "clear-cache": function (el) {
      var card = el.closest(".place-card");
      var demo = !!card.closest("#demoPlaceCard");
      var p = demo ? demoPlace : placeById(card.getAttribute("data-place"));
      confirmAsk({ title: "Clear cache for " + p.name + "?", msg: p.cacheMB + " MB will be freed. Tiles stream again on the next flight.", confirm: "Clear cache" })
        .then(function (ok) {
          if (!ok) return;
          if (demo) { toast("Demo card: cache would be cleared", "", 2000); return; }
          p.cacheMB = 0; renderPlaces(); renderPreviewCard();
          toast("Cleared cache for " + p.name, "success");
        });
    },
    "remove-place": function (el) {
      var card = el.closest(".place-card");
      var demo = !!card.closest("#demoPlaceCard");
      var p = demo ? demoPlace : placeById(card.getAttribute("data-place"));
      confirmAsk({ title: "Remove " + p.name + "?", msg: "The place, its launch pin and its saved races are removed" + (p.cacheMB ? ", and " + p.cacheMB + " MB of cache is cleared." : "."), confirm: "Remove place" })
        .then(function (ok) {
          if (!ok) return;
          if (demo) { toast("Demo card: place would be removed", "", 2000); return; }
          card.classList.add("is-removing");
          window.setTimeout(function () {
            places = places.filter(function (x) { return x.id !== p.id; });
            delete races[p.id];
            if (state.selected === p.id && places.length) state.selected = sortedPlaces()[0].id;
            if (state.flightPlace === p.id) state.flightPlace = state.selected;
            renderPlaces();
            if (places.length) selectPlace(state.selected); else renderPreviewCard();
            toast("Removed " + p.name, "", 2200);
          }, reduced() ? 0 : 300);
        });
    },
    "fly-place": function (el) {
      var card = el.closest(".place-card");
      if (card.closest("#demoPlaceCard")) { toast("Demo card: would fly to Portofino", "", 2000); return; }
      var id = card.getAttribute("data-place");
      selectPlace(id); flyTo(id);
    },
    "fly-selected": function () { flyTo(state.selected); },
    "open-preview": function () { setScreen("preview"); },
    "back-home": function () { setScreen("home"); },
    "zoom-in": function () { state.zoomIdx = Math.min(ZOOMS.length - 1, state.zoomIdx + 1); renderPin(); },
    "zoom-out": function () { state.zoomIdx = Math.max(0, state.zoomIdx - 1); renderPin(); },
    "reset-pin": function () { var p = currentPreviewPlace(); state.pins[p.id] = { x: 0, y: 0 }; renderPin(); },
    "fly-preview": function () { flyTo(currentPreviewPlace().id); },
    "new-race": function () { openBuilder(null); },
    "edit-race": function (el) { openBuilder(el.getAttribute("data-race")); },
    "start-built-race": function (el) {
      var p = currentPreviewPlace(), r = raceById(p.id, el.getAttribute("data-race"));
      if (r) flyTo(p.id, { race: r });
    },
    "resume": function () { setPaused(false); },
    "pause": function () { setPaused(true); var b = $("[data-action='resume']"); if (b) b.focus(); },
    "reset-drone": function () { setPaused(false); toast("Drone back at the launch spot · 1.5 m hover", "success", 2200); },
    "go-home": function () { state.activeRace = null; setScreen("home"); toast("Unlinked · back Home", "", 1800); },
    "open-race-builder": function () {
      var p = placeById(state.flightPlace);
      if (p) selectPlace(p.id, { instant: true });
      if (!state.builder || state.builder.placeId !== state.selected) state.builder = null;
      setScreen("race");
    },
    "race-back": function () { setScreen("preview"); },
    "exit-to-pause": function () {
      state.flightPlace = state.builder ? state.builder.placeId : state.flightPlace;
      setScreen("flight"); setPaused(true);
    },
    "place-gate": placeGate,
    "select-gate": function (el) { state.builder.sel = +el.closest(".gate-row").getAttribute("data-gate"); renderBuilder(); },
    "gate-up": function (el) { moveGate(+el.closest(".gate-row").getAttribute("data-gate"), -1); },
    "gate-down": function (el) { moveGate(+el.closest(".gate-row").getAttribute("data-gate"), 1); },
    "gate-remove": function (el) { removeGate(+el.closest(".gate-row").getAttribute("data-gate")); },
    "gate-rot": function (el) {
      var b = state.builder, g = b.gates[b.sel]; if (!g) return;
      snapshot(); g.yaw += +el.getAttribute("data-deg"); renderBuilder();
    },
    "undo-gate": function () {
      var b = state.builder; if (!b || !b.undo.length) return;
      var s = b.undo.pop(); b.gates = s.gates; b.sel = s.sel; renderBuilder();
      toast("Undone", "", 1200);
    },
    "clear-gates": function () {
      var b = state.builder; if (!b || !b.gates.length) return;
      confirmAsk({ title: "Clear all " + b.gates.length + " gates?", msg: "You can undo this until you leave the builder.", confirm: "Clear gates" })
        .then(function (ok) { if (ok) { snapshot(); b.gates = []; b.sel = -1; renderBuilder(); } });
    },
    "save-race": function () { saveRace(false); },
    "start-race": function () {
      var b = state.builder; if (!b || b.gates.length < 2) return;
      var r = saveRace(true);
      state.flightPlace = b.placeId;
      flyTo(b.placeId, { race: r });
    },
    "ob-back": function () { if (state.ob.step > 1) showStep(state.ob.step - 1); },
    "ob-next": function () { if (!obGate(state.ob.step) && state.ob.step < 4) showStep(state.ob.step + 1); },
    "ob-finish": finishOnboarding,
    "fill-demo-key": function () { var i = $("#apiKey"); i.value = demoKey(); validateKey(); i.focus(); toast("Demo key filled (fake, never stored)", "", 2000); },
    "clear-key": function () { var i = $("#apiKey"); i.value = ""; validateKey(); i.focus(); },
    "simulate-link": simulateLink,
    "pick-search": pickSearch,
    "confirm-place": confirmPlace,
    "demo-loading": function (el) {
      el.classList.add("is-loading");
      window.setTimeout(function () { el.classList.remove("is-loading"); toast("Race saved", "success", 1600); }, 1400);
    },
    "demo-toast": function (el) {
      var k = el.getAttribute("data-kind");
      toast(k === "warn" ? "Disk cache 92% full · oldest places clear first" : "Linked · drone holding a 1.5 m hover", k);
    },
    "demo-dialog": function () {
      confirmAsk({ title: "Clear tile cache for Portofino?", msg: "286 MB will be freed. Tiles stream again on the next flight.", confirm: "Clear cache" })
        .then(function (ok) { toast(ok ? "Confirmed" : "Cancelled", ok ? "success" : "", 1600); });
    },
    "replay-splash": runSplash
  };

  function moveGate(i, dir) {
    var b = state.builder, j = i + dir; if (j < 0 || j >= b.gates.length) return;
    snapshot();
    var t = b.gates[i]; b.gates[i] = b.gates[j]; b.gates[j] = t; b.sel = j;
    renderBuilder();
    var btn = $(".gate-row[data-gate='" + j + "'] [data-action='" + (dir < 0 ? "gate-up" : "gate-down") + "']");
    if (btn && !btn.disabled) btn.focus(); else { var s = $(".gate-row[data-gate='" + j + "'] .gate-row__select"); if (s) s.focus(); }
  }
  function removeGate(i) {
    var b = state.builder; if (!b.gates[i]) return;
    snapshot();
    b.gates.splice(i, 1);
    b.sel = b.gates.length ? clamp(i, 0, b.gates.length - 1) : -1;
    renderBuilder();
    toast("Gate " + (i + 1) + " removed · Undo available", "", 1600);
  }

  document.addEventListener("click", function (e) {
    var t = e.target;
    // theme switch (header chips + onboarding style cards)
    var th = t.closest("[data-theme-set]");
    if (th) { setTheme(th.getAttribute("data-theme-set")); return; }
    // board nav
    var tab = t.closest(".board-nav__tab");
    if (tab) { setView(tab.getAttribute("data-view")); return; }
    // segmented
    var opt = t.closest(".seg__opt");
    if (opt) { var seg = opt.closest(".seg"); segSet(seg.getAttribute("data-seg"), opt.getAttribute("data-value")); return; }
    // toggles
    var tg = t.closest(".toggle[data-toggle]");
    if (tg && !tg.disabled) { setToggle(tg.getAttribute("data-toggle"), tg.getAttribute("aria-checked") !== "true"); return; }
    // pause tabs
    var pt = t.closest("[data-ptab]");
    if (pt) { setPauseTab(pt.getAttribute("data-ptab")); return; }
    // onboarding stepper
    var st = t.closest(".stepper__step");
    if (st && !st.disabled) { showStep(+st.getAttribute("data-goto")); return; }
    // onboarding spots
    var sp = t.closest(".spot-card");
    if (sp) {
      state.ob.spot = sp.getAttribute("data-spot");
      $$(".spot-card").forEach(function (c) { var on = c === sp; c.setAttribute("aria-checked", String(on)); c.tabIndex = on ? 0 : -1; });
      return;
    }
    // icon gallery
    var io = t.closest(".icon-option");
    if (io) { setIcon(io.getAttribute("data-icon")); return; }
    // token copy
    var cp = t.closest("[data-copy]");
    if (cp) { copyText(cp.getAttribute("data-copy")); return; }
    // course gates in the scene
    var gate = t.closest(".gate[data-gate-idx]");
    if (gate && state.builder) { state.builder.sel = +gate.getAttribute("data-gate-idx"); renderBuilder(); return; }
    // generic actions
    var a = t.closest("[data-action]");
    if (a && !a.disabled && actions[a.getAttribute("data-action")]) { actions[a.getAttribute("data-action")](a, e); }
  });

  function setPauseTab(name) {
    $$("[data-ptab]").forEach(function (b) {
      var on = b.getAttribute("data-ptab") === name;
      b.setAttribute("aria-selected", String(on)); b.tabIndex = on ? 0 : -1;
    });
    $("#ppanel-flight").hidden = name !== "flight";
    $("#ppanel-env").hidden = name !== "env";
    window.requestAnimationFrame(function () { $$(".pause-drawer .seg").forEach(placeThumb); });
  }

  /* Launch map & picker clicks (pointer-based) */
  mapEl.addEventListener("click", setPinFromEvent);
  mapEl.addEventListener("keydown", function (e) {
    var p = currentPreviewPlace(), pin = pinFor(p.id), step = e.shiftKey ? 0.5 : 0.1, used = true;
    if (e.key === "ArrowLeft") pin.x -= step;
    else if (e.key === "ArrowRight") pin.x += step;
    else if (e.key === "ArrowUp") pin.y += step;
    else if (e.key === "ArrowDown") pin.y -= step;
    else if (e.key === "0" || e.key === "Home") { pin.x = 0; pin.y = 0; }
    else used = false;
    if (used) {
      e.preventDefault(); e.stopPropagation();
      pin.x = Math.round(clamp(pin.x, -3, 3) * 20) / 20; pin.y = Math.round(clamp(pin.y, -3, 3) * 20) / 20;
      renderPin();
    }
  });
  $("#picker").addEventListener("click", function (e) {
    var r = this.getBoundingClientRect();
    var lng = (e.clientX - r.left) / r.width * 360 - 180;
    var lat = 90 - (e.clientY - r.top) / r.height * 180;
    setPick(Math.round(lat * 10000) / 10000, Math.round(lng * 10000) / 10000, null, "Custom pin");
    setPickMsg("Pin dropped. Search refines it, or name it and confirm.", "ok");
  });
  $("#pickSearch").addEventListener("keydown", function (e) { if (e.key === "Enter") { e.preventDefault(); pickSearch(); } });
  $("#pickName").addEventListener("input", updateConfirmPlace);
  $("#pickName").addEventListener("keydown", function (e) { if (e.key === "Enter") { e.preventDefault(); confirmPlace(); } });

  /* Inputs */
  document.addEventListener("input", function (e) {
    var t = e.target;
    if (t.classList && t.classList.contains("slider")) fillSlider(t);
    if (t.id === "timeSlider") {
      if (todTween) { window.cancelAnimationFrame(todTween); todTween = null; }
      state.minutes = +t.value; updateSky(); segSet("tod", todFor(state.minutes), true);
    } else if (t.id === "depthSlider") setDepth(+t.value);
    else if (t.id === "apiKey") validateKey();
    else if (t.id === "demoSlider") { var v = +t.value; $("#demoSliderOut").textContent = (v > 0 ? "+" : "") + v + "°"; }
    else if (t.id === "demoInput") {
      var ok = t.value.trim().length >= 2, has = t.value.length > 0, msg = $("#demoInputMsg");
      t.classList.toggle("is-valid", ok); t.classList.toggle("is-invalid", has && !ok);
      msg.textContent = ok ? "Looks good." : has ? "Name needs at least 2 characters." : "At least 2 characters.";
      msg.classList.toggle("is-ok", ok); msg.classList.toggle("is-error", has && !ok);
    } else if (t.id === "gateHeight" && state.builder) {
      var g = state.builder.gates[state.builder.sel];
      if (g) {
        g.h = +t.value; drawCourse();
        var out = t.previousElementSibling && t.previousElementSibling.querySelector("output");
        if (out) out.textContent = g.h.toFixed(1) + " m";
        var row = $(".gate-row.is-selected small");
        if (row) row.textContent = row.textContent.replace(/[\d.]+ m$/, g.h.toFixed(1) + " m");
      }
    }
  });
  document.addEventListener("change", function (e) {
    var t = e.target;
    if (t.id === "calibCheck") updateObGate();
    if (t.hasAttribute && t.hasAttribute("data-pre")) { state.ob.pre[t.getAttribute("data-pre")] = t.checked; updateObGate(); }
    if (t.id === "gateHeight" && state.builder) renderBuilder();
  });

  /* Race name: Enter saves, Esc reverts */
  var raceName = $("#raceName");
  raceName.addEventListener("keydown", function (e) {
    if (e.key === "Enter") { e.preventDefault(); if (state.builder) { state.builder.name = raceName.value.trim() || state.builder.name; raceName.value = state.builder.name; } raceName.blur(); toast("Race renamed · Save to keep it", "", 1600); }
    else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); if (state.builder) raceName.value = state.builder.name; raceName.blur(); }
  });

  /* Blueprint hover/focus tracing */
  function hotRegion(r) {
    $$("[data-region]").forEach(function (el) { el.classList.toggle("is-hot", el.getAttribute("data-region") === r); });
    $$("[data-region-btn]").forEach(function (el) { el.classList.toggle("is-hot", el.getAttribute("data-region-btn") === r); });
  }
  $$("[data-region], [data-region-btn]").forEach(function (el) {
    var r = el.getAttribute("data-region") || el.getAttribute("data-region-btn");
    el.addEventListener("mouseenter", function () { hotRegion(r); });
    el.addEventListener("focus", function () { hotRegion(r); });
    el.addEventListener("mouseleave", function () { hotRegion(null); });
    el.addEventListener("blur", function () { hotRegion(null); });
  });

  /* -------------------------------------------------------------------
     Keyboard: radio groups, tab lists, and in-stage shortcuts
     ------------------------------------------------------------------- */
  var NAV_KEYS = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 };
  document.addEventListener("keydown", function (e) {
    var t = e.target;

    // Roving focus for radio groups (segmented, theme chips, style/spot/icon cards)
    if (t.getAttribute && t.getAttribute("role") === "radio" && NAV_KEYS[e.key]) {
      var group = t.closest("[role='radiogroup']");
      if (group) {
        var radios = $$("[role='radio']", group).filter(function (r) { return !r.disabled; });
        var i = radios.indexOf(t), next = radios[(i + NAV_KEYS[e.key] + radios.length) % radios.length];
        e.preventDefault(); next.focus(); next.click();
        return;
      }
    }
    // Roving focus for tab lists
    if (t.getAttribute && t.getAttribute("role") === "tab" && (e.key === "ArrowRight" || e.key === "ArrowLeft")) {
      var tabs = $$("[role='tab']", t.closest("[role='tablist']"));
      var k = tabs.indexOf(t), nt = tabs[(k + (e.key === "ArrowRight" ? 1 : -1) + tabs.length) % tabs.length];
      e.preventDefault(); nt.focus(); nt.click();
      return;
    }

    if (document.querySelector("dialog[open]")) return;
    if (state.view !== "menus") return;
    var tag = t.tagName;
    if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT" || t.isContentEditable) return;

    var inStage = t === document || t === document.body || stage.contains(t);
    if (!inStage) return;

    // Undo in the race builder
    if ((e.metaKey || e.ctrlKey) && (e.key === "z" || e.key === "Z") && state.screen === "race") { e.preventDefault(); actions["undo-gate"](); return; }
    if (e.metaKey || e.ctrlKey || e.altKey) return;

    var onButton = tag === "BUTTON";

    if (state.screen === "home") {
      if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); moveSelection(e.key === "ArrowDown" ? 1 : -1); }
      else if (e.key === "Enter" && (!onButton || t.classList.contains("place-card__select"))) { e.preventDefault(); flyTo(state.selected); }
    } else if (state.screen === "preview") {
      if (e.key === "Escape") { e.preventDefault(); setScreen("home"); }
      else if (e.key === "Enter" && !onButton) { e.preventDefault(); flyTo(currentPreviewPlace().id); }
    } else if (state.screen === "flight") {
      var key = e.key.length === 1 ? e.key.toLowerCase() : e.key;
      switch (key) {
        case "Escape": e.preventDefault(); if (state.paused) setPaused(false); else actions.pause(); break;
        case "r": actions["reset-drone"](); break;
        case "t": toast("Turtle recovery · drone flipped upright", "", 1800); break;
        case "p": setToggle("props", !state.toggles.props); toast(state.toggles.props ? "Propellers hidden" : "Propellers shown", "", 1400); break;
        case "b": actions["open-race-builder"](); break;
        case "g":
          state.goggles = !state.goggles; $(".fpv").style.opacity = state.goggles ? "1" : "0";
          toast(state.goggles ? "Goggles on" : "Goggles off · external view", "", 1600); break;
        case "l": toast("Linked manually at " + (placeById(state.flightPlace) || {}).name, "success", 1800); break;
        case "u": toast("Unlinked manually · Liftoff keeps flying its own map", "warn", 2000); break;
        case "F5": e.preventDefault(); toast("Retrying the map…", "", 1600); break;
        case "ArrowUp":
        case "ArrowDown":
          if (onButton && t.closest("[role='radiogroup']")) break;
          e.preventDefault();
          state.camAngle = clamp(state.camAngle + (key === "ArrowUp" ? 5 : -5), -45, 60);
          toast("Camera angle offset " + (state.camAngle > 0 ? "+" : "") + state.camAngle + "°", "", 1200);
          break;
      }
    } else if (state.screen === "race") {
      if (e.key === " " && !onButton) { e.preventDefault(); placeGate(); }
      else if (e.key === "Escape") { e.preventDefault(); actions["exit-to-pause"](); }
      else if ((e.key === "Delete" || e.key === "Backspace") && state.builder && state.builder.sel >= 0) { e.preventDefault(); removeGate(state.builder.sel); }
      else if (e.key === "Tab" && !onButton && state.builder && state.builder.gates.length) {
        e.preventDefault(); state.builder.sel = (state.builder.sel + 1) % state.builder.gates.length; renderBuilder();
      }
    }
  });

  /* -------------------------------------------------------------------
     Init
     ------------------------------------------------------------------- */
  function init() {
    renderIconGallery();
    setTheme(state.theme);
    setDepth(state.depth);
    setIcon(state.icon, true);
    Object.keys(state.toggles).forEach(function (k) { setToggle(k, state.toggles[k], true); });
    toggleHandlers.fps(state.toggles.fps);
    toggleHandlers.perf(state.toggles.perf);
    renderPlaces();
    selectPlace(state.selected, { instant: true });
    renderDemoCard(false);
    renderSpots();
    renderPreviewScreen();
    $$(".slider").forEach(fillSlider);
    updateSky();
    setPaused(true);
    setLink("waiting");
    validateKey();
    showStep(1);
    setView("menus");
    setScreen("home");
    window.setInterval(tick, 500);
    window.requestAnimationFrame(globeFrame);
    if (window.ResizeObserver) new ResizeObserver(function () { if (state.screen === "preview") renderPin(); }).observe(mapEl);
    window.addEventListener("resize", function () { applyGlobe(); });
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(function () { $$(".seg").forEach(placeThumb); });
  }

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", init);
  else init();
})();
