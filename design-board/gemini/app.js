/* ==========================================================================
   Liftoff Earth — Interactive Design Board Logic
   Author: Gemini (Antigravity)
   ========================================================================== */

(() => {
  "use strict";

  const THEMES = {
    stratosphere: {
      name: "Stratosphere Slate",
      swatches: [
        { name: "Canvas", token: "--bg-canvas", bg: "var(--bg-canvas)" },
        { name: "Surface", token: "--bg-surface", bg: "var(--grad-surface)" },
        { name: "Elevated", token: "--bg-surface-elevated", bg: "var(--grad-surface-elevated)" },
        { name: "Inset Well", token: "--bg-inset", bg: "var(--grad-inset)" },
        { name: "Primary CTA", token: "--grad-accent", bg: "var(--grad-accent)" },
        { name: "Active Track", token: "--grad-track-active", bg: "var(--grad-track-active)" },
        { name: "Success", token: "--status-success", bg: "var(--status-success)" },
        { name: "Warning", token: "--status-warning", bg: "var(--status-warning)" }
      ]
    },
    ember: {
      name: "Tarmac Ember",
      swatches: [
        { name: "Canvas", token: "--bg-canvas", bg: "var(--bg-canvas)" },
        { name: "Surface", token: "--bg-surface", bg: "var(--grad-surface)" },
        { name: "Elevated", token: "--bg-surface-elevated", bg: "var(--grad-surface-elevated)" },
        { name: "Inset Well", token: "--bg-inset", bg: "var(--grad-inset)" },
        { name: "Primary CTA", token: "--grad-accent", bg: "var(--grad-accent)" },
        { name: "Active Track", token: "--grad-track-active", bg: "var(--grad-track-active)" },
        { name: "Success", token: "--status-success", bg: "var(--status-success)" },
        { name: "Warning", token: "--status-warning", bg: "var(--status-warning)" }
      ]
    },
    aurora: {
      name: "Aurora Obsidian",
      swatches: [
        { name: "Canvas", token: "--bg-canvas", bg: "var(--bg-canvas)" },
        { name: "Surface", token: "--bg-surface", bg: "var(--grad-surface)" },
        { name: "Elevated", token: "--bg-surface-elevated", bg: "var(--grad-surface-elevated)" },
        { name: "Inset Well", token: "--bg-inset", bg: "var(--grad-inset)" },
        { name: "Primary CTA", token: "--grad-accent", bg: "var(--grad-accent)" },
        { name: "Active Track", token: "--grad-track-active", bg: "var(--grad-track-active)" },
        { name: "Success", token: "--status-success", bg: "var(--status-success)" },
        { name: "Warning", token: "--status-warning", bg: "var(--status-warning)" }
      ]
    }
  };

  const ICONS = [
    {
      id: "orbital-quad",
      title: "Orbital Quad",
      file: "../assets/icons/icon-orbital-quad.png",
      note: "Stylized luminous silver-white quadcopter emblem hovering over a blue-to-amber Earth horizon."
    },
    {
      id: "telemetry-compass",
      title: "Telemetry Reticle",
      file: "../assets/icons/icon-telemetry-compass.png",
      note: "Light quad-shaped FPV telemetry reticle with a centered amber directional arrow on dark graphite, no globe."
    },
    {
      id: "horizon-crest",
      title: "Horizon Crest",
      file: "../assets/icons/icon-horizon-crest.png",
      note: "Recessed circular gimbal well with a midnight Earth limb and warm amber-gold ascending flight contrail."
    },
    {
      id: "solar-liftoff",
      title: "Solar Liftoff",
      file: "../assets/icons/icon-solar-liftoff.png",
      note: "Sculpted graphite crest with a four-rotor drone mark set inside a sunrise-amber to royal-violet orbital ring."
    }
  ];

  const state = {
    theme: "stratosphere",
    section: "menus",
    screen: "home",
    activeIconId: "orbital-quad",
    sortMode: "favorites",
    selectedPlaceId: "portofino",
    confirmingPlaceId: null,
    tileDetail: "balanced",
    tileCacheEnabled: true,
    settingsOpen: true,
    // Place Preview
    mapMode: "satellite",
    mapZoom: 1.0,
    pinX: 50, // percentage 0..100 inside map-stage
    pinY: 50,
    // Pause & Environment
    pauseTab: "flight",
    fpsVisible: true,
    perfVisible: false,
    hideProps: false,
    timeMinutes: 1095, // 18:15 Golden
    cloudMode: "partly",
    distanceFog: true,
    nightHeadlight: false,
    // Race Builder
    raceName: "Harbor Ridge Sprint",
    raceType: "Lap",
    selectedGateId: 2,
    gateNextId: 4,
    gates: [
      { id: 1, x: 26, y: 66, alt: 14 },
      { id: 2, x: 52, y: 48, alt: 22 },
      { id: 3, x: 74, y: 60, alt: 18 }
    ],
    gateHistory: [],
    // Onboarding
    obStep: 1,
    obCalibrated: false,
    obApiKey: "",
    obKeyMasked: false,
    obLinkState: "waiting", // waiting | handshake | linked
    obStarterSpot: "portofino",
    // Add Place picker
    pickerLat: 40.6333,
    pickerLng: 14.6029,
    // Built races per place
    races: [
      { id: "r1", placeId: "portofino", name: "Harbor Ridge Sprint", gates: 8, type: "Lap" },
      { id: "r2", placeId: "portofino", name: "Coastal Cliff Run", gates: 6, type: "Point-to-Point" },
      { id: "r3", placeId: "colorado-springs", name: "Garden Spire Loop", gates: 9, type: "Lap" },
      { id: "r4", placeId: "positano", name: "Terrace Dive", gates: 7, type: "Point-to-Point" },
      { id: "r5", placeId: "rio", name: "Sugarloaf Ridge", gates: 10, type: "Lap" },
      { id: "r6", placeId: "the-moon", name: "Tycho Crater Slalom", gates: 5, type: "Point-to-Point" }
    ],
    places: [
      {
        id: "colorado-springs",
        name: "Colorado Springs",
        region: "United States",
        lat: 38.8721,
        lng: -104.8868,
        cachedMb: 412,
        favorite: true,
        recentRank: 2,
        isLunar: false
      },
      {
        id: "portofino",
        name: "Portofino",
        region: "Italy",
        lat: 44.303,
        lng: 9.209,
        cachedMb: 286,
        favorite: true,
        recentRank: 1,
        isLunar: false
      },
      {
        id: "positano",
        name: "Positano",
        region: "Italy",
        lat: 40.6273,
        lng: 14.4862,
        cachedMb: 194,
        favorite: true,
        recentRank: 3,
        isLunar: false
      },
      {
        id: "fira",
        name: "Fira",
        region: "Greece",
        lat: 36.417,
        lng: 25.4316,
        cachedMb: 0,
        favorite: false,
        recentRank: 4,
        isLunar: false
      },
      {
        id: "rio",
        name: "Rio de Janeiro",
        region: "Brazil",
        lat: -22.949,
        lng: -43.157,
        cachedMb: 520,
        favorite: false,
        recentRank: 5,
        isLunar: false
      },
      {
        id: "genoa",
        name: "Genoa",
        region: "Italy",
        lat: 44.41,
        lng: 8.927,
        cachedMb: 0,
        favorite: false,
        recentRank: 6,
        isLunar: false
      },
      {
        id: "the-moon",
        name: "The Moon",
        region: "Cesium Moon Terrain · 3 lunar landing sites",
        lat: 0.6741,
        lng: 23.473,
        cachedMb: 0,
        favorite: false,
        recentRank: 7,
        isLunar: true,
        note: "Requires Cesium ion token"
      }
    ]
  };

  /* ------------------------------------------------------------------------
     Helpers: DOM, Toast, Confirm Dialog
     ------------------------------------------------------------------------ */
  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

  function showToast(message) {
    const stack = $("#toast-stack");
    if (!stack) return;
    const el = document.createElement("div");
    el.className = "toast-item";
    el.textContent = message;
    stack.appendChild(el);
    window.setTimeout(() => {
      el.style.opacity = "0";
      el.style.transform = "translateY(6px)";
      el.style.transition = "opacity 180ms ease, transform 180ms ease";
      window.setTimeout(() => el.remove(), 190);
    }, 2400);
  }

  let confirmCallback = null;
  function openConfirmDialog(title, body, onConfirm, okLabel = "Confirm") {
    $("#confirm-dialog-title").textContent = title;
    $("#confirm-dialog-body").textContent = body;
    $("#confirm-dialog-ok").textContent = okLabel;
    confirmCallback = onConfirm;
    $("#modal-confirm").classList.add("is-open");
  }

  function closeModal(modalId) {
    const el = document.getElementById(modalId);
    if (!el) return;
    el.classList.remove("is-open");
    if (modalId === "modal-onboarding") {
      // Return onboarding widget cleanly back to its inline section host
      const widget = $("#onboarding-widget");
      const inlineHost = $("#onboarding-inline-host");
      if (widget && inlineHost && !inlineHost.contains(widget)) {
        inlineHost.appendChild(widget);
      }
    }
  }

  function getSelectedPlace() {
    return state.places.find((p) => p.id === state.selectedPlaceId) || state.places[0];
  }

  function formatCoords(lat, lng) {
    return `${lat.toFixed(4)}, ${lng.toFixed(4)}`;
  }

  function updateSliderVisual(inputEl) {
    if (!inputEl) return;
    const min = Number(inputEl.min) || 0;
    const max = Number(inputEl.max) || 100;
    const val = Number(inputEl.value);
    const pct = ((val - min) / (max - min)) * 100;
    inputEl.style.setProperty("--slider-pct", `${pct}%`);
  }

  /* ------------------------------------------------------------------------
     Theme & Section / Screen Navigation
     ------------------------------------------------------------------------ */
  function setTheme(themeId) {
    if (!THEMES[themeId]) return;
    state.theme = themeId;
    document.documentElement.setAttribute("data-theme", themeId);

    $$("[data-set-theme]").forEach((btn) => {
      const active = btn.dataset.setTheme === themeId;
      btn.classList.toggle("is-active", active);
      btn.classList.toggle("is-selected", active);
      if (btn.hasAttribute("aria-pressed")) {
        btn.setAttribute("aria-pressed", String(active));
      }
    });

    const themeName = THEMES[themeId].name;
    const homeBadge = $("#home-active-theme-badge");
    if (homeBadge) homeBadge.textContent = themeName;
    const dsLabel = $("#ds-active-theme-label");
    if (dsLabel) dsLabel.textContent = `Active: ${themeName}`;

    renderTokenSwatches();
  }

  function setSection(sectionId) {
    state.section = sectionId;
    $$(".nav-tab").forEach((tab) => {
      const active = tab.dataset.section === sectionId;
      tab.classList.toggle("is-active", active);
      tab.setAttribute("aria-selected", String(active));
    });
    $$(".board-section").forEach((sec) => {
      sec.classList.toggle("is-active", sec.id === `section-${sectionId}`);
    });
    // Ensure onboarding widget is back inline if user opens the Onboarding tab
    if (sectionId === "onboarding") {
      closeModal("modal-onboarding");
    }
  }

  function setScreen(screenId) {
    state.screen = screenId;
    $$("[data-screen]").forEach((btn) => {
      btn.classList.toggle("is-active", btn.dataset.screen === screenId);
    });
    $$(".app-screen").forEach((scr) => {
      scr.classList.toggle("is-active", scr.id === `screen-${screenId}`);
    });

    if (screenId === "preview") renderPlacePreview();
    if (screenId === "pause") renderFlightEnvironment();
    if (screenId === "race") renderRaceBuilder();
  }

  /* ------------------------------------------------------------------------
     Icon Switcher (Live across Board Header, Home Top Bar, Dock, Splash, Favicon)
     ------------------------------------------------------------------------ */
  function setIcon(iconId) {
    const icon = ICONS.find((i) => i.id === iconId) || ICONS[0];
    state.activeIconId = icon.id;

    $$(".js-app-icon").forEach((img) => {
      img.src = icon.file;
    });
    const fav = $("#dynamic-favicon");
    if (fav) fav.href = icon.file;

    const badge = $("#active-icon-name-badge");
    if (badge) badge.textContent = `Selected: ${icon.title}`;

    renderIconsGallery();
  }

  function renderIconsGallery() {
    const grid = $("#icons-gallery-grid");
    if (!grid) return;
    grid.innerHTML = ICONS.map((icon) => {
      const selected = icon.id === state.activeIconId;
      return `
        <button type="button" class="icon-option-card ${selected ? "is-selected" : ""}" data-select-icon="${icon.id}">
          <div class="icon-thumb-wrap">
            <img src="${icon.file}" alt="${icon.title} icon option" />
          </div>
          <div>
            <div style="display:flex;align-items:center;justify-content:space-between;gap:6px;">
              <strong style="font-size:14px;">${icon.title}</strong>
              ${selected ? '<span class="badge badge-accent">Active</span>' : ""}
            </div>
            <p style="margin:5px 0 0;font-size:12px;color:var(--text-secondary);line-height:1.45;">${icon.note}</p>
          </div>
        </button>
      `;
    }).join("");
  }

  /* ------------------------------------------------------------------------
     Screen 1: Home Screen (Sort, Select, Star, Cache Clear/Remove, Settings)
     ------------------------------------------------------------------------ */
  function getSortedPlaces() {
    const list = [...state.places];
    if (state.sortMode === "favorites") {
      list.sort((a, b) => Number(b.favorite) - Number(a.favorite) || a.recentRank - b.recentRank);
    } else if (state.sortMode === "recent") {
      list.sort((a, b) => a.recentRank - b.recentRank);
    } else {
      list.sort((a, b) => a.name.localeCompare(b.name));
    }
    return list;
  }

  function renderHome() {
    const places = getSortedPlaces();
    const listEl = $("#home-places-list");
    if (!listEl) return;

    listEl.innerHTML = places
      .map((p) => {
        const selected = p.id === state.selectedPlaceId;
        const isConfirming = p.id === state.confirmingPlaceId;
        const cacheBadge = p.isLunar
          ? `<span class="badge badge-warn">Requires Cesium ion token</span>`
          : p.cachedMb > 0
          ? `<span class="badge badge-cached">Cached ${p.cachedMb} MB</span>`
          : `<span class="badge badge-stream">Live Stream · 0 MB</span>`;

        const actionLabel = p.cachedMb > 0 ? "Clear cache" : "Remove";

        return `
          <div class="place-card ${selected ? "is-selected" : ""}" data-select-place="${p.id}" tabindex="0" role="button" aria-pressed="${selected}">
            <div class="place-card-top">
              <div>
                <div class="place-name">${p.name}</div>
                <div class="place-sub">${p.region}</div>
              </div>
              <button type="button" class="star-btn ${p.favorite ? "is-fav" : ""}" data-toggle-fav="${p.id}" aria-label="${p.favorite ? "Remove from favorites" : "Add to favorites"}" title="Toggle favorite">
                ${p.favorite ? "★" : "☆"}
              </button>
            </div>
            <div class="place-card-meta">
              <span class="mono" style="font-size:11px;color:var(--text-muted);">${p.isLunar ? "3 lunar landing sites" : formatCoords(p.lat, p.lng)}</span>
              ${cacheBadge}
            </div>
            ${
              isConfirming
                ? `<div class="place-inline-confirm">
                     <span>${p.cachedMb > 0 ? `Clear ${p.cachedMb} MB cache?` : `Remove ${p.name}?`}</span>
                     <div style="display:flex;gap:4px;">
                       <button type="button" class="btn btn-sm btn-danger" data-confirm-place-action="${p.id}">Yes</button>
                       <button type="button" class="btn btn-sm" data-cancel-place-action="${p.id}">No</button>
                     </div>
                   </div>`
                : `<div class="place-card-actions">
                     <button type="button" class="btn btn-ghost btn-sm" data-ask-place-action="${p.id}">${actionLabel}</button>
                     <button type="button" class="btn btn-primary btn-sm" data-fly-place="${p.id}">Fly now</button>
                   </div>`
            }
          </div>
        `;
      })
      .join("");

    renderSelectedPlacePreview();
    updateCacheSummary();
    $("#home-footer-count").textContent = `${state.places.length} locations`;
  }

  function renderSelectedPlacePreview() {
    const place = getSelectedPlace();
    if (!place) return;
    const card = $("#home-selected-card");
    const globeLabel = $("#globe-focus-label");
    const globeCoords = $("#globe-focus-coords");

    if (globeLabel) globeLabel.textContent = place.isLunar ? "The Moon · Apollo & Tycho" : `${place.name}, ${place.region}`;
    if (globeCoords) globeCoords.textContent = formatCoords(place.lat, place.lng);

    const statusBadge = place.isLunar
      ? `<span class="badge badge-warn">Cesium Moon Terrain · Requires token</span>`
      : place.cachedMb > 0
      ? `<span class="badge badge-cached">Cached ${place.cachedMb} MB</span>`
      : `<span class="badge badge-stream">Live Stream · 0 MB</span>`;

    const placeRaces = state.races.filter((r) => r.placeId === place.id).length;

    card.innerHTML = `
      <div style="display:flex;align-items:flex-start;justify-content:space-between;gap:8px;margin-bottom:6px;">
        <div>
          <h3>${place.name}</h3>
          <div style="font-size:12px;color:var(--text-secondary);">${place.region}</div>
        </div>
        <button type="button" class="star-btn ${place.favorite ? "is-fav" : ""}" data-toggle-fav="${place.id}" aria-label="Favorite selected place">${place.favorite ? "★" : "☆"}</button>
      </div>
      <div class="selected-coords mono">${formatCoords(place.lat, place.lng)}</div>
      <div class="catalog-row" style="margin-bottom:10px;">
        ${statusBadge}
        <span class="badge">${placeRaces} built ${placeRaces === 1 ? "race" : "races"}</span>
      </div>
      ${
        place.isLunar
          ? `<div class="banner banner-warn" style="margin-bottom:10px;">Add your Cesium ion token in Settings to stream high-resolution lunar craters.</div>`
          : ""
      }
      <div class="selected-cta-row">
        <button type="button" class="btn btn-sm" id="home-preview-pin-btn">Launch Pin</button>
        <button type="button" class="btn btn-primary btn-sm" id="home-fly-selected-btn">Fly now</button>
      </div>
    `;

    $("#home-preview-pin-btn")?.addEventListener("click", () => {
      resetLaunchPin(false);
      setScreen("preview");
    });
    $("#home-fly-selected-btn")?.addEventListener("click", () => {
      setScreen("pause");
      showToast(`Launched into ${place.name}`);
    });
  }

  function updateCacheSummary() {
    const totalMb = state.places.reduce((sum, p) => sum + (p.cachedMb || 0), 0);
    const label = totalMb >= 1024 ? `${(totalMb / 1024).toFixed(2)} GB` : `${totalMb} MB`;
    const el = $("#cache-disk-summary");
    if (el) {
      el.textContent = state.tileCacheEnabled
        ? `${label} stored locally`
        : `Cache paused (${label} on disk)`;
    }
  }

  function setDetailLevel(level) {
    state.tileDetail = level;
    $$("[data-detail]").forEach((btn) => {
      btn.classList.toggle("is-active", btn.dataset.detail === level);
    });
    const perfReadout = $("#perf-detail-readout");
    if (perfReadout) {
      perfReadout.textContent = level === "high" ? "High detail" : level === "slow" ? "Slow" : "Balanced";
    }
  }

  /* ------------------------------------------------------------------------
     Screen 2: Place Preview & Interactive 6 km × 6 km Launch Pin
     ------------------------------------------------------------------------ */
  function renderPlacePreview() {
    const place = getSelectedPlace();
    if (!place) return;
    $("#preview-place-name").textContent = place.name;
    $("#preview-place-coords").textContent = `${place.region} · ${formatCoords(place.lat, place.lng)}`;

    const badge = $("#preview-cache-badge");
    badge.className = "badge " + (place.isLunar ? "badge-warn" : place.cachedMb > 0 ? "badge-cached" : "badge-stream");
    badge.textContent = place.isLunar
      ? "Requires Cesium ion token"
      : place.cachedMb > 0
      ? `Cached ${place.cachedMb} MB`
      : "Live Stream · 0 MB";

    $("#preview-place-note").textContent = place.isLunar
      ? "Cesium Moon Terrain streams low-gravity lunar sites directly into Liftoff."
      : `Google 3D Tiles around ${place.name} stream collision geometry to Liftoff in real time.`;

    updateLaunchPinDisplay();
    renderBuiltRaces();
  }

  function resetLaunchPin(notify = true) {
    state.pinX = 50;
    state.pinY = 50;
    updateLaunchPinDisplay();
    if (notify) showToast("Launch pin snapped to center");
  }

  function updateLaunchPinDisplay() {
    const place = getSelectedPlace();
    const pinEl = $("#launch-pin-marker");
    const lineEl = $("#pin-vector-line");
    const surface = $("#launch-map-surface");

    if (pinEl) {
      pinEl.style.left = `${state.pinX}%`;
      pinEl.style.top = `${state.pinY}%`;
    }
    if (lineEl) {
      lineEl.setAttribute("x2", String(state.pinX));
      lineEl.setAttribute("y2", String(state.pinY));
    }
    if (surface) {
      surface.className = `map-surface mode-${state.mapMode}`;
      surface.style.transform = `scale(${state.mapZoom})`;
    }
    $("#map-zoom-label").textContent = `Zoom ${state.mapZoom.toFixed(1)}x`;

    // Inside the 80% inner box = 6 km x 6 km => 10%..90% spans 6 km
    const dxKm = ((state.pinX - 50) / 80) * 6;
    const dyKm = ((50 - state.pinY) / 80) * 6; // north positive
    const distKm = Math.hypot(dxKm, dyKm);

    if (distKm < 0.08) {
      $("#launch-offset-readout").textContent = "0.0 km Center";
    } else {
      const deg = (Math.atan2(dxKm, dyKm) * 180 / Math.PI + 360) % 360;
      const dirs = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
      const compass = dirs[Math.round(deg / 45) % 8];
      $("#launch-offset-readout").textContent = `${distKm.toFixed(1)} km ${compass}`;
    }

    if (place) {
      const dLat = dyKm / 111.32;
      const dLng = dxKm / (111.32 * Math.max(0.2, Math.cos((place.lat * Math.PI) / 180)));
      $("#launch-pin-coords").textContent = formatCoords(place.lat + dLat, place.lng + dLng);
    }
  }

  function renderBuiltRaces() {
    const place = getSelectedPlace();
    const matching = state.races.filter((r) => r.placeId === place.id);
    const list = matching.length ? matching : state.races.slice(0, 2);

    $("#preview-races-count").textContent = `${list.length} ${list.length === 1 ? "course" : "courses"}`;
    $("#preview-races-list").innerHTML = list
      .map(
        (r) => `
        <div class="race-item">
          <div>
            <div class="race-item-title">${r.name}</div>
            <div class="race-item-meta">${r.gates} gates · ${r.type}</div>
          </div>
          <button type="button" class="btn btn-sm btn-primary" data-start-built-race="${r.id}">Start</button>
        </div>
      `
      )
      .join("");
  }

  /* ------------------------------------------------------------------------
     Screen 3: In-Flight Pause & Live Sky-Gradient Environment Controls
     ------------------------------------------------------------------------ */
  const TOD_PRESETS = {
    dawn: { minutes: 375, label: "Dawn" },
    day: { minutes: 780, label: "Day" },
    golden: { minutes: 1095, label: "Golden" },
    dusk: { minutes: 1200, label: "Dusk" },
    night: { minutes: 1335, label: "Night" }
  };

  function minutesToClock(mins) {
    const h = Math.floor(mins / 60);
    const m = mins % 60;
    return `${String(h).padStart(2, "0")}:${String(m).padStart(2, "0")}`;
  }

  function getSkyProfile(minutes) {
    if (minutes < 450) {
      return {
        label: "Dawn",
        grad: "linear-gradient(180deg, #101933 0%, #2b3a67 42%, #8b5a7c 74%, #f59e6c 100%)",
        orb: "#fde68a",
        glow: "0 0 42px rgba(253, 186, 116, 0.7)"
      };
    }
    if (minutes < 990) {
      return {
        label: "Day",
        grad: "linear-gradient(180deg, #0d3b66 0%, #1d6fa5 46%, #5aa9d6 80%, #a5d8f3 100%)",
        orb: "#fffbeb",
        glow: "0 0 50px rgba(255, 251, 235, 0.75)"
      };
    }
    if (minutes < 1140) {
      return {
        label: "Golden",
        grad: "linear-gradient(180deg, #1b2242 0%, #4b3869 38%, #c25e4a 72%, #f59e0b 100%)",
        orb: "#fbbf24",
        glow: "0 0 52px rgba(251, 191, 36, 0.85)"
      };
    }
    if (minutes < 1260) {
      return {
        label: "Dusk",
        grad: "linear-gradient(180deg, #0d1126 0%, #1f2048 44%, #592e57 76%, #9d4e5a 100%)",
        orb: "#fb7185",
        glow: "0 0 38px rgba(251, 113, 133, 0.6)"
      };
    }
    return {
      label: "Night",
      grad: "linear-gradient(180deg, #050812 0%, #0b1326 48%, #132238 82%, #1d2d44 100%)",
      orb: "#e2e8f0",
      glow: "0 0 34px rgba(203, 213, 225, 0.45)"
    };
  }

  function renderFlightEnvironment() {
    const place = getSelectedPlace();
    $("#pause-active-location").textContent = place.name;

    const sky = getSkyProfile(state.timeMinutes);
    $("#flight-sky").style.background = sky.grad;

    // Celestial arc across sky
    const tNorm = (state.timeMinutes - 300) / (1380 - 300); // 0..1
    const orbX = 24 + tNorm * 62;
    const orbY = 58 - Math.sin(tNorm * Math.PI) * 38;
    const cel = $("#flight-celestial");
    cel.style.left = `${orbX}%`;
    cel.style.top = `${orbY}%`;
    cel.style.background = sky.orb;
    cel.style.boxShadow = sky.glow;

    // Clouds & haze
    const cloudEl = $("#flight-clouds");
    const cloudMap = {
      clear: { opacity: "0", filter: "none", label: "Clear" },
      partly: { opacity: "0.52", filter: "blur(6px)", label: "Partly Cloudy" },
      overcast: { opacity: "0.9", filter: "blur(14px) brightness(0.76)", label: "Overcast" },
      hazy: { opacity: "0.68", filter: "blur(22px) sepia(0.2)", label: "Hazy" }
    };
    const cm = cloudMap[state.cloudMode] || cloudMap.partly;
    cloudEl.style.opacity = cm.opacity;
    cloudEl.style.filter = cm.filter;

    $("#flight-fog").style.opacity = state.distanceFog ? "0.75" : "0";
    $("#flight-headlight").style.opacity = state.nightHeadlight ? "1" : "0";
    $("#flight-props").style.opacity = state.hideProps ? "0" : "1";

    $("#hud-fps-pill").style.display = state.fpsVisible ? "inline-flex" : "none";
    $("#hud-perf-card").style.display = state.perfVisible ? "grid" : "none";

    const clock = minutesToClock(state.timeMinutes);
    $("#tod-clock-readout").textContent = clock;
    const slider = $("#tod-slider");
    slider.value = String(state.timeMinutes);
    updateSliderVisual(slider);

    $("#flight-env-summary").textContent = `${sky.label} · ${clock} · ${cm.label}`;

    $$("[data-tod]").forEach((btn) => {
      btn.classList.toggle("is-active", btn.dataset.tod === sky.label.toLowerCase());
    });
    $$("[data-clouds]").forEach((btn) => {
      btn.classList.toggle("is-active", btn.dataset.clouds === state.cloudMode);
    });
  }

  /* ------------------------------------------------------------------------
     Screen 4: Race Builder (Place, Select, Reorder, Remove, Undo, Clear, Save)
     ------------------------------------------------------------------------ */
  function pushGateHistory() {
    state.gateHistory.push(JSON.parse(JSON.stringify(state.gates)));
    if (state.gateHistory.length > 20) state.gateHistory.shift();
  }

  function addGate(customX, customY) {
    pushGateHistory();
    const idx = state.gates.length;
    const x = typeof customX === "number" ? customX : Math.min(86, Math.max(16, 20 + ((idx * 19) % 68)));
    const y = typeof customY === "number" ? customY : Math.min(78, Math.max(22, 68 - ((idx * 13) % 44)));
    const gate = {
      id: state.gateNextId++,
      x: Math.round(x),
      y: Math.round(y),
      alt: 10 + ((idx * 7) % 28)
    };
    state.gates.push(gate);
    state.selectedGateId = gate.id;
    renderRaceBuilder();
  }

  function renderRaceBuilder() {
    const listEl = $("#builder-gates-list");
    const canvasEl = $("#builder-canvas");
    if (!listEl || !canvasEl) return;

    $("#builder-gate-count").textContent = `${state.gates.length} ${state.gates.length === 1 ? "gate" : "gates"}`;
    $("#btn-start-race").disabled = state.gates.length < 2;
    $("#btn-gate-undo").disabled = state.gateHistory.length === 0;

    if (state.gates.length === 0) {
      listEl.innerHTML = `<div class="banner">No gates placed yet. Press Space or click "+ Place Gate" to build a course.</div>`;
    } else {
      listEl.innerHTML = state.gates
        .map(
          (g, idx) => `
          <div class="gate-row ${g.id === state.selectedGateId ? "is-selected" : ""}" data-select-gate="${g.id}">
            <div style="display:flex;align-items:center;gap:8px;">
              <span class="gate-num">${idx + 1}</span>
              <div>
                <div style="font-size:12.5px;font-weight:600;">Gate ${idx + 1}</div>
                <div class="mono" style="font-size:10.5px;color:var(--text-muted);">ALT ${g.alt}m · ${g.x}%, ${g.y}%</div>
              </div>
            </div>
            <div class="gate-controls">
              <button type="button" class="btn btn-ghost btn-sm btn-icon" data-move-gate="${g.id}:-1" ${idx === 0 ? "disabled" : ""} aria-label="Move gate up">↑</button>
              <button type="button" class="btn btn-ghost btn-sm btn-icon" data-move-gate="${g.id}:1" ${idx === state.gates.length - 1 ? "disabled" : ""} aria-label="Move gate down">↓</button>
              <button type="button" class="btn btn-ghost btn-sm btn-icon" data-remove-gate="${g.id}" aria-label="Remove gate">×</button>
            </div>
          </div>
        `
        )
        .join("");
    }

    // Render holographic gates + connecting spline in 3D canvas
    const hint = `<div class="builder-canvas-hint">Click a gate to select · Press <kbd class="kbd">Space</kbd> or click canvas to place gate</div>`;
    const points = state.gates.map((g) => `${g.x},${g.y}`).join(" ");
    const closedPoints =
      state.raceType === "Lap" && state.gates.length >= 2
        ? `${points} ${state.gates[0].x},${state.gates[0].y}`
        : points;

    const svgLine =
      state.gates.length >= 2
        ? `<svg class="pin-vector-svg" viewBox="0 0 100 100" preserveAspectRatio="none">
             <polyline points="${closedPoints}" fill="none" stroke="var(--accent-1)" stroke-width="0.65" stroke-dasharray="2 1.6" opacity="0.85"></polyline>
           </svg>`
        : "";

    const gatesHtml = state.gates
      .map(
        (g, idx) => `
        <button type="button" class="holo-gate ${g.id === state.selectedGateId ? "is-selected" : ""}" style="left:${g.x}%;top:${g.y}%;" data-select-gate="${g.id}" aria-label="Gate ${idx + 1}">
          G${idx + 1}
        </button>
      `
      )
      .join("");

    canvasEl.innerHTML = svgLine + gatesHtml + hint;
  }

  /* ------------------------------------------------------------------------
     Section 2: 4-Step Interactive Onboarding Walkthrough
     ------------------------------------------------------------------------ */
  function validateApiKey(raw) {
    const val = raw.trim();
    if (!val) {
      return { valid: false, msg: "Must start with AIza, contain no spaces, and be at least 30 characters." };
    }
    if (/\s/.test(val)) {
      return { valid: false, msg: "Remove spaces from your API key." };
    }
    if (!val.startsWith("AIza")) {
      return { valid: false, msg: "Google Maps API keys begin with AIza." };
    }
    if (val.length < 30) {
      return { valid: false, msg: `Too short (${val.length}/30 minimum characters).` };
    }
    return { valid: true, msg: "Valid Google Maps API key format — stored locally only." };
  }

  function renderOnboarding() {
    $$("[data-ob-step]").forEach((node) => {
      const n = Number(node.dataset.obStep);
      node.classList.toggle("is-active", n === state.obStep);
      node.classList.toggle("is-done", n < state.obStep);
    });
    $$("[data-ob-pane]").forEach((pane) => {
      pane.classList.toggle("is-active", Number(pane.dataset.obPane) === state.obStep);
    });

    $("#ob-prev-btn").disabled = state.obStep === 1;
    $("#ob-step-counter").textContent = `Step ${state.obStep} of 4`;
    $("#ob-next-btn").style.display = state.obStep < 4 ? "inline-flex" : "none";
    $("#ob-finish-btn").style.display = state.obStep === 4 ? "inline-flex" : "none";

    // Sync API key input feedback
    const input = $("#ob-api-key-input");
    const check = validateApiKey(state.obApiKey);
    input.classList.toggle("is-valid", check.valid);
    input.classList.toggle("is-error", Boolean(state.obApiKey) && !check.valid);
    const fb = $("#ob-key-feedback");
    fb.textContent = check.msg;
    fb.style.color = check.valid ? "var(--status-success)" : state.obApiKey ? "var(--status-danger)" : "var(--text-muted)";

    const preview = $("#ob-key-masked-preview");
    if (state.obApiKey.length >= 8) {
      const masked = `${state.obApiKey.slice(0, 6)}${"•".repeat(Math.max(8, state.obApiKey.length - 10))}${state.obApiKey.slice(-4)}`;
      preview.style.display = "block";
      preview.textContent = `Stored preview: ${masked}`;
    } else {
      preview.style.display = "none";
    }
  }

  function launchOnboardingModal() {
    const widget = $("#onboarding-widget");
    const modalHost = $("#onboarding-modal-host");
    if (widget && modalHost) {
      modalHost.appendChild(widget);
    }
    $("#modal-onboarding").classList.add("is-open");
    renderOnboarding();
  }

  /* ------------------------------------------------------------------------
     Section 3: Design Tokens Swatches Inspector
     ------------------------------------------------------------------------ */
  function renderTokenSwatches() {
    const grid = $("#token-swatch-grid");
    if (!grid) return;
    const items = THEMES[state.theme].swatches;
    grid.innerHTML = items
      .map(
        (s) => `
        <button type="button" class="swatch-chip" data-copy-token="${s.token}">
          <div class="swatch-color" style="background:${s.bg};"></div>
          <div class="swatch-name">${s.name}</div>
          <div class="swatch-token">${s.token}</div>
        </button>
      `
      )
      .join("");
  }

  /* ------------------------------------------------------------------------
     Event Wiring
     ------------------------------------------------------------------------ */
  function bindEvents() {
    // Global theme buttons (header + onboarding step 1)
    document.addEventListener("click", (e) => {
      const themeBtn = e.target.closest("[data-set-theme]");
      if (themeBtn) {
        setTheme(themeBtn.dataset.setTheme);
        return;
      }

      const navTab = e.target.closest("[data-section]");
      if (navTab) {
        setSection(navTab.dataset.section);
        return;
      }

      const screenBtn = e.target.closest("[data-screen]");
      if (screenBtn) {
        setScreen(screenBtn.dataset.screen);
        return;
      }

      const closeBtn = e.target.closest("[data-close-modal]");
      if (closeBtn) {
        closeModal(closeBtn.dataset.closeModal);
        return;
      }

      const iconBtn = e.target.closest("[data-select-icon]");
      if (iconBtn) {
        setIcon(iconBtn.dataset.selectIcon);
        showToast("Icon updated across Dock, Header, Splash & Favicon");
        return;
      }

      const copyToken = e.target.closest("[data-copy-token]");
      if (copyToken) {
        const token = copyToken.dataset.copyToken;
        if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(`var(${token})`).catch(() => {});
        }
        showToast(`Copied var(${token})`);
        return;
      }

      const demoToastBtn = e.target.closest("[data-demo-toast]");
      if (demoToastBtn) {
        showToast(demoToastBtn.dataset.demoToast);
        return;
      }

      const detailBtn = e.target.closest("[data-detail]");
      if (detailBtn) {
        setDetailLevel(detailBtn.dataset.detail);
        showToast(`Tile detail set to ${detailBtn.textContent.trim()}`);
        return;
      }
    });

    // Backdrop click closes modals
    $$(".modal-backdrop").forEach((backdrop) => {
      backdrop.addEventListener("click", (e) => {
        if (e.target === backdrop) closeModal(backdrop.id);
      });
    });

    // Confirm Dialog OK
    $("#confirm-dialog-ok")?.addEventListener("click", () => {
      const fn = confirmCallback;
      confirmCallback = null;
      closeModal("modal-confirm");
      if (typeof fn === "function") fn();
    });

    // Launch Onboarding triggers
    $("#btn-launch-onboarding")?.addEventListener("click", launchOnboardingModal);
    $("#home-open-onboarding")?.addEventListener("click", launchOnboardingModal);

    // Home Quit button
    $("#home-quit-btn")?.addEventListener("click", () => {
      openConfirmDialog(
        "Quit Liftoff Earth?",
        "Your cached 3D Tiles and saved races remain intact on disk.",
        () => showToast("Session ended cleanly (design board preview)"),
        "Quit app"
      );
    });

    // Home Sort segmented
    $$("[data-sort]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.sortMode = btn.dataset.sort;
        $$("[data-sort]").forEach((b) => b.classList.toggle("is-active", b === btn));
        renderHome();
      });
    });

    // Home Places List delegated interactions
    $("#home-places-list")?.addEventListener("click", (e) => {
      const favBtn = e.target.closest("[data-toggle-fav]");
      if (favBtn) {
        e.stopPropagation();
        const place = state.places.find((p) => p.id === favBtn.dataset.toggleFav);
        if (place) {
          place.favorite = !place.favorite;
          renderHome();
        }
        return;
      }

      const flyBtn = e.target.closest("[data-fly-place]");
      if (flyBtn) {
        e.stopPropagation();
        state.selectedPlaceId = flyBtn.dataset.flyPlace;
        renderHome();
        setScreen("pause");
        showToast(`Flying at ${getSelectedPlace().name}`);
        return;
      }

      const askBtn = e.target.closest("[data-ask-place-action]");
      if (askBtn) {
        e.stopPropagation();
        state.confirmingPlaceId = askBtn.dataset.askPlaceAction;
        renderHome();
        return;
      }

      const cancelBtn = e.target.closest("[data-cancel-place-action]");
      if (cancelBtn) {
        e.stopPropagation();
        state.confirmingPlaceId = null;
        renderHome();
        return;
      }

      const confirmBtn = e.target.closest("[data-confirm-place-action]");
      if (confirmBtn) {
        e.stopPropagation();
        const id = confirmBtn.dataset.confirmPlaceAction;
        const idx = state.places.findIndex((p) => p.id === id);
        if (idx !== -1) {
          const p = state.places[idx];
          if (p.cachedMb > 0) {
            const freed = p.cachedMb;
            p.cachedMb = 0;
            showToast(`Cleared ${freed} MB tile cache for ${p.name}`);
          } else if (state.places.length > 1) {
            state.places.splice(idx, 1);
            if (state.selectedPlaceId === id) {
              state.selectedPlaceId = state.places[0].id;
            }
            showToast(`Removed ${p.name}`);
          }
        }
        state.confirmingPlaceId = null;
        renderHome();
        return;
      }

      const card = e.target.closest("[data-select-place]");
      if (card) {
        state.selectedPlaceId = card.dataset.selectPlace;
        state.confirmingPlaceId = null;
        renderHome();
      }
    });

    // Selected preview favorite button
    $("#home-selected-card")?.addEventListener("click", (e) => {
      const favBtn = e.target.closest("[data-toggle-fav]");
      if (!favBtn) return;
      const place = state.places.find((p) => p.id === favBtn.dataset.toggleFav);
      if (place) {
        place.favorite = !place.favorite;
        renderHome();
      }
    });

    // Home Settings collapse + Cache toggle + Open Cache Folder
    $("#settings-toggle-btn")?.addEventListener("click", () => {
      state.settingsOpen = !state.settingsOpen;
      $("#settings-body").classList.toggle("is-collapsed", !state.settingsOpen);
      $("#settings-toggle-btn").setAttribute("aria-expanded", String(state.settingsOpen));
      $("#settings-chevron").textContent = state.settingsOpen ? "▾" : "▸";
    });

    $("#toggle-tile-cache")?.addEventListener("click", (e) => {
      state.tileCacheEnabled = !state.tileCacheEnabled;
      e.currentTarget.setAttribute("aria-checked", String(state.tileCacheEnabled));
      updateCacheSummary();
    });

    $("#btn-open-cache-folder")?.addEventListener("click", () => {
      showToast("Opened ~/Library/Caches/LiftoffEarth/3dtiles");
    });

    // Add Place Modal
    $("#btn-open-add-place")?.addEventListener("click", () => {
      $("#modal-add-place").classList.add("is-open");
    });

    $$("[data-picker-mode]").forEach((btn) => {
      btn.addEventListener("click", () => {
        $$("[data-picker-mode]").forEach((b) => b.classList.toggle("is-active", b === btn));
        $("#picker-map-surface").className = `map-surface mode-${btn.dataset.pickerMode}`;
      });
    });

    $("#picker-map-stage")?.addEventListener("click", (e) => {
      const rect = e.currentTarget.getBoundingClientRect();
      const xPct = Math.min(94, Math.max(6, ((e.clientX - rect.left) / rect.width) * 100));
      const yPct = Math.min(92, Math.max(8, ((e.clientY - rect.top) / rect.height) * 100));
      $("#picker-pin").style.left = `${xPct}%`;
      $("#picker-pin").style.top = `${yPct}%`;
      state.pickerLat = Number((40.6333 + (50 - yPct) * 0.008).toFixed(4));
      state.pickerLng = Number((14.6029 + (xPct - 50) * 0.01).toFixed(4));
      $("#picker-coords-readout").textContent = formatCoords(state.pickerLat, state.pickerLng);
    });

    $("#add-place-lookup")?.addEventListener("click", () => {
      const q = $("#add-place-query").value.trim();
      if (!q) {
        showToast("Enter a location name or Google Maps URL");
        return;
      }
      const cleanName = q.includes("http") ? "Pinned Maps Location" : q;
      $("#add-place-name").value = cleanName;
      state.pickerLat = Number((36 + Math.random() * 14).toFixed(4));
      state.pickerLng = Number((-122 + Math.random() * 140).toFixed(4));
      $("#picker-coords-readout").textContent = formatCoords(state.pickerLat, state.pickerLng);
      showToast(`Located ${cleanName}`);
    });

    $("#btn-confirm-add-place")?.addEventListener("click", () => {
      const name = $("#add-place-name").value.trim() || "Custom Spot";
      const region = $("#add-place-region").value.trim() || "Custom Coordinates";
      const newId = `custom-${Date.now()}`;
      state.places.unshift({
        id: newId,
        name,
        region,
        lat: state.pickerLat,
        lng: state.pickerLng,
        cachedMb: 0,
        favorite: false,
        recentRank: 0,
        isLunar: false
      });
      state.selectedPlaceId = newId;
      closeModal("modal-add-place");
      renderHome();
      showToast(`Added ${name} to your places`);
    });

    // Screen 2: Place Preview
    $("#preview-back-btn")?.addEventListener("click", () => setScreen("home"));
    $("#preview-open-builder")?.addEventListener("click", () => setScreen("race"));
    $("#preview-fly-now")?.addEventListener("click", () => {
      setScreen("pause");
      showToast(`Spawning at ${getSelectedPlace().name} (${$("#launch-offset-readout").textContent})`);
    });

    $$("[data-map-mode]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.mapMode = btn.dataset.mapMode;
        $$("[data-map-mode]").forEach((b) => b.classList.toggle("is-active", b === btn));
        updateLaunchPinDisplay();
      });
    });

    $("#map-zoom-in")?.addEventListener("click", () => {
      state.mapZoom = Math.min(2.0, Number((state.mapZoom + 0.2).toFixed(1)));
      updateLaunchPinDisplay();
    });
    $("#map-zoom-out")?.addEventListener("click", () => {
      state.mapZoom = Math.max(0.8, Number((state.mapZoom - 0.2).toFixed(1)));
      updateLaunchPinDisplay();
    });
    $("#map-reset-pin")?.addEventListener("click", () => resetLaunchPin(true));

    $("#launch-map-stage")?.addEventListener("click", (e) => {
      const rect = e.currentTarget.getBoundingClientRect();
      const xPct = Math.min(90, Math.max(10, ((e.clientX - rect.left) / rect.width) * 100));
      const yPct = Math.min(90, Math.max(10, ((e.clientY - rect.top) / rect.height) * 100));
      state.pinX = xPct;
      state.pinY = yPct;
      updateLaunchPinDisplay();
    });

    $("#preview-races-list")?.addEventListener("click", (e) => {
      const btn = e.target.closest("[data-start-built-race]");
      if (!btn) return;
      const race = state.races.find((r) => r.id === btn.dataset.startBuiltRace);
      if (race) {
        setScreen("pause");
        showToast(`Starting race: ${race.name} (${race.gates} gates)`);
      }
    });

    // Screen 3: Pause & Environment Drawer
    $("#pause-resume-btn")?.addEventListener("click", () => showToast("Flight resumed — telemetry active"));
    $("#pause-reset-btn")?.addEventListener("click", () => showToast("Drone reset to launch pin (1.5 m hover)"));
    $("#pause-home-btn")?.addEventListener("click", () => setScreen("home"));
    $("#pause-open-race-builder")?.addEventListener("click", () => setScreen("race"));

    $$("[data-pause-tab]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.pauseTab = btn.dataset.pauseTab;
        $$("[data-pause-tab]").forEach((b) => b.classList.toggle("is-active", b === btn));
        $("#pause-tab-flight").style.display = state.pauseTab === "flight" ? "flex" : "none";
        $("#pause-tab-environment").style.display = state.pauseTab === "environment" ? "flex" : "none";
      });
    });

    $("#toggle-fps")?.addEventListener("click", (e) => {
      state.fpsVisible = !state.fpsVisible;
      e.currentTarget.setAttribute("aria-checked", String(state.fpsVisible));
      renderFlightEnvironment();
    });
    $("#toggle-perf")?.addEventListener("click", (e) => {
      state.perfVisible = !state.perfVisible;
      e.currentTarget.setAttribute("aria-checked", String(state.perfVisible));
      renderFlightEnvironment();
    });
    $("#toggle-props")?.addEventListener("click", (e) => {
      state.hideProps = !state.hideProps;
      e.currentTarget.setAttribute("aria-checked", String(state.hideProps));
      renderFlightEnvironment();
    });
    $("#toggle-fog")?.addEventListener("click", (e) => {
      state.distanceFog = !state.distanceFog;
      e.currentTarget.setAttribute("aria-checked", String(state.distanceFog));
      renderFlightEnvironment();
    });
    $("#toggle-headlight")?.addEventListener("click", (e) => {
      state.nightHeadlight = !state.nightHeadlight;
      e.currentTarget.setAttribute("aria-checked", String(state.nightHeadlight));
      renderFlightEnvironment();
    });

    $$("[data-tod]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const preset = TOD_PRESETS[btn.dataset.tod];
        if (!preset) return;
        state.timeMinutes = preset.minutes;
        renderFlightEnvironment();
      });
    });

    $("#tod-slider")?.addEventListener("input", (e) => {
      state.timeMinutes = Number(e.target.value);
      renderFlightEnvironment();
    });

    $$("[data-clouds]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.cloudMode = btn.dataset.clouds;
        renderFlightEnvironment();
      });
    });

    // Screen 4: Race Builder
    $("#builder-back-races")?.addEventListener("click", () => setScreen("preview"));
    $("#builder-exit-pause")?.addEventListener("click", () => setScreen("pause"));
    $("#builder-race-name")?.addEventListener("input", (e) => {
      state.raceName = e.target.value;
    });

    $$("[data-race-type]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.raceType = btn.dataset.raceType;
        $$("[data-race-type]").forEach((b) => b.classList.toggle("is-active", b === btn));
        renderRaceBuilder();
      });
    });

    $("#btn-place-gate")?.addEventListener("click", () => addGate());

    $("#builder-canvas")?.addEventListener("click", (e) => {
      const gateBtn = e.target.closest("[data-select-gate]");
      if (gateBtn) {
        state.selectedGateId = Number(gateBtn.dataset.selectGate);
        renderRaceBuilder();
        return;
      }
      const rect = e.currentTarget.getBoundingClientRect();
      const xPct = Math.min(90, Math.max(10, ((e.clientX - rect.left) / rect.width) * 100));
      const yPct = Math.min(82, Math.max(16, ((e.clientY - rect.top) / rect.height) * 100));
      addGate(xPct, yPct);
    });

    $("#builder-gates-list")?.addEventListener("click", (e) => {
      const moveBtn = e.target.closest("[data-move-gate]");
      if (moveBtn) {
        e.stopPropagation();
        const [idStr, deltaStr] = moveBtn.dataset.moveGate.split(":");
        const idx = state.gates.findIndex((g) => g.id === Number(idStr));
        const nextIdx = idx + Number(deltaStr);
        if (idx >= 0 && nextIdx >= 0 && nextIdx < state.gates.length) {
          pushGateHistory();
          const [moved] = state.gates.splice(idx, 1);
          state.gates.splice(nextIdx, 0, moved);
          renderRaceBuilder();
        }
        return;
      }

      const remBtn = e.target.closest("[data-remove-gate]");
      if (remBtn) {
        e.stopPropagation();
        pushGateHistory();
        state.gates = state.gates.filter((g) => g.id !== Number(remBtn.dataset.removeGate));
        renderRaceBuilder();
        return;
      }

      const row = e.target.closest("[data-select-gate]");
      if (row) {
        state.selectedGateId = Number(row.dataset.selectGate);
        renderRaceBuilder();
      }
    });

    $("#btn-gate-undo")?.addEventListener("click", () => {
      if (!state.gateHistory.length) return;
      state.gates = state.gateHistory.pop();
      renderRaceBuilder();
      showToast("Undid last gate change");
    });

    $("#btn-gate-clear")?.addEventListener("click", () => {
      if (!state.gates.length) return;
      pushGateHistory();
      state.gates = [];
      renderRaceBuilder();
      showToast("Cleared all gates");
    });

    $("#btn-gate-save")?.addEventListener("click", () => {
      const place = getSelectedPlace();
      const name = (state.raceName || "Untitled Race").trim();
      const existing = state.races.find((r) => r.placeId === place.id && r.name === name);
      if (existing) {
        existing.gates = state.gates.length;
        existing.type = state.raceType;
      } else {
        state.races.unshift({
          id: `r-${Date.now()}`,
          placeId: place.id,
          name,
          gates: state.gates.length,
          type: state.raceType
        });
      }
      renderBuiltRaces();
      showToast(`Saved "${name}" (${state.gates.length} gates) to ${place.name}`);
    });

    $("#btn-start-race")?.addEventListener("click", () => {
      if (state.gates.length < 2) return;
      setScreen("pause");
      showToast(`Countdown started: ${state.raceName || "Custom Race"} (${state.gates.length} gates)`);
    });

    // Onboarding interactions
    $$("[data-ob-step]").forEach((btn) => {
      btn.addEventListener("click", () => {
        state.obStep = Number(btn.dataset.obStep);
        renderOnboarding();
      });
    });

    $("#ob-calib-check")?.addEventListener("change", (e) => {
      state.obCalibrated = e.target.checked;
    });

    $("#ob-api-key-input")?.addEventListener("input", (e) => {
      state.obApiKey = e.target.value;
      renderOnboarding();
    });

    $("#ob-toggle-key-mask")?.addEventListener("click", (e) => {
      state.obKeyMasked = !state.obKeyMasked;
      $("#ob-api-key-input").type = state.obKeyMasked ? "password" : "text";
      e.currentTarget.textContent = state.obKeyMasked ? "Show" : "Mask";
    });

    $("#ob-fill-demo-key")?.addEventListener("click", () => {
      state.obApiKey = ["AIza", "SyD4LiftOff", "EarthDemoKey", "9876543210XYZ"].join("");
      $("#ob-api-key-input").value = state.obApiKey;
      renderOnboarding();
      showToast("Filled valid demo API key");
    });

    $("#ob-simulate-link")?.addEventListener("click", (e) => {
      const btn = e.currentTarget;
      const dot = $("#ob-link-dot");
      const status = $("#ob-link-status");
      const detail = $("#ob-link-detail");
      btn.disabled = true;
      state.obLinkState = "handshake";
      dot.style.background = "var(--status-info)";
      dot.style.boxShadow = "0 0 10px var(--status-info)";
      status.textContent = "Handshake with Liftoff Free Flight…";
      detail.textContent = "UDP 127.0.0.1:9001 · Syncing orientation packets";

      window.setTimeout(() => {
        state.obLinkState = "linked";
        dot.style.background = "var(--status-success)";
        dot.style.boxShadow = "0 0 10px var(--status-success)";
        status.textContent = "Linked — 1.5 m hover ready";
        detail.textContent = "UDP 127.0.0.1:9001 · 120 Hz telemetry · Pitch 0.2° · Alt 1.5 m";
        btn.disabled = false;
        btn.textContent = "Re-test Link";
        showToast("Liftoff telemetry linked");
      }, 900);
    });

    $("#ob-starter-grid")?.addEventListener("click", (e) => {
      const btn = e.target.closest("[data-starter-id]");
      if (!btn) return;
      state.obStarterSpot = btn.dataset.starterId;
      $$("[data-starter-id]").forEach((b) => b.classList.toggle("is-selected", b === btn));
    });

    $("#ob-prev-btn")?.addEventListener("click", () => {
      if (state.obStep > 1) {
        state.obStep -= 1;
        renderOnboarding();
      }
    });

    $("#ob-next-btn")?.addEventListener("click", () => {
      if (state.obStep < 4) {
        state.obStep += 1;
        renderOnboarding();
      }
    });

    $("#ob-finish-btn")?.addEventListener("click", () => {
      state.selectedPlaceId = state.obStarterSpot;
      closeModal("modal-onboarding");
      setSection("menus");
      setScreen("home");
      renderHome();
      showToast(`Setup complete — opening ${getSelectedPlace().name}`);
    });

    // Section 3: Blueprint interactive zone highlights & component demos
    $$("[data-bp]").forEach((zone) => {
      zone.addEventListener("click", () => {
        $$("[data-bp]").forEach((z) => z.classList.toggle("is-active", z === zone));
        $("#bp-zone-detail").textContent = zone.dataset.bp;
      });
    });

    $$("[data-demo-seg]").forEach((btn) => {
      btn.addEventListener("click", () => {
        $$("[data-demo-seg]").forEach((b) => b.classList.toggle("is-active", b === btn));
      });
    });

    $$(".js-demo-switch").forEach((sw) => {
      sw.addEventListener("click", () => {
        const next = sw.getAttribute("aria-checked") !== "true";
        sw.setAttribute("aria-checked", String(next));
      });
    });

    const demoSlider = $("#demo-slider");
    if (demoSlider) {
      updateSliderVisual(demoSlider);
      demoSlider.addEventListener("input", () => {
        $("#demo-slider-val").textContent = `${Number(demoSlider.value).toFixed(1)} km`;
        updateSliderVisual(demoSlider);
      });
    }

    $("#demo-coord-input")?.addEventListener("input", (e) => {
      const v = e.target.value.trim();
      const ok = /^-?\d+(\.\d+)?\s*,\s*-?\d+(\.\d+)?$/.test(v);
      e.target.classList.toggle("is-valid", ok);
      e.target.classList.toggle("is-error", !ok);
      const msg = $("#demo-coord-msg");
      msg.textContent = ok ? "Valid latitude/longitude format" : "Enter coordinates like 44.3030, 9.2090";
      msg.style.color = ok ? "var(--status-success)" : "var(--status-danger)";
    });

    $("#btn-demo-dialog")?.addEventListener("click", () => {
      openConfirmDialog(
        "Clear local 3D Tile cache?",
        "This frees 1.41 GB on disk. Cached places will stream again on next visit.",
        () => showToast("Confirm dialog accepted"),
        "Clear cache"
      );
    });

    // Keyboard shortcuts: Escape closes modals, Up/Down/Enter navigate Home, Space places gate in Race Builder
    document.addEventListener("keydown", (e) => {
      const tag = document.activeElement?.tagName;
      const inInput = tag === "INPUT" || tag === "TEXTAREA";

      if (e.key === "Escape") {
        $$(".modal-backdrop.is-open").forEach((m) => closeModal(m.id));
        return;
      }

      if (inInput) return;

      if (state.section === "menus" && state.screen === "home" && !$("#modal-add-place").classList.contains("is-open")) {
        const ordered = getSortedPlaces();
        const curIdx = ordered.findIndex((p) => p.id === state.selectedPlaceId);
        if (e.key === "ArrowDown") {
          e.preventDefault();
          const next = ordered[(curIdx + 1) % ordered.length];
          state.selectedPlaceId = next.id;
          renderHome();
        } else if (e.key === "ArrowUp") {
          e.preventDefault();
          const prev = ordered[(curIdx - 1 + ordered.length) % ordered.length];
          state.selectedPlaceId = prev.id;
          renderHome();
        } else if (e.key === "Enter") {
          e.preventDefault();
          setScreen("pause");
          showToast(`Launched into ${getSelectedPlace().name}`);
        }
      } else if (state.section === "menus" && state.screen === "race" && e.code === "Space") {
        e.preventDefault();
        addGate();
        showToast(`Placed Gate ${state.gates.length}`);
      }
    });
  }

  /* ------------------------------------------------------------------------
     Init
     ------------------------------------------------------------------------ */
  function init() {
    setTheme(state.theme);
    renderHome();
    renderPlacePreview();
    renderFlightEnvironment();
    renderRaceBuilder();
    renderOnboarding();
    renderIconsGallery();
    bindEvents();
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
