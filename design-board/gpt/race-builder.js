'use strict';

(function (global) {
  const esc = (v) => String(v).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
  const clone = (v) => JSON.parse(JSON.stringify(v));

  const GATE_TYPES = [
    { id: 'standard', label: 'Air', name: 'Air Gate', key: '1' },
    { id: 'start', label: 'Arch', name: 'Start / Finish', key: '2' },
    { id: 'dive', label: 'Dive', name: 'Dive Halo', key: '3' },
    { id: 'ring', label: 'Ring', name: 'Speed Ring', key: '4' }
  ];

  const CAMERA_MODES = [
    { id: 'freecam', label: 'Free-Cam 3D' },
    { id: 'orbit', label: 'Orbit Gate' },
    { id: 'topdown', label: 'Top-Down Map' },
    { id: 'fpv', label: 'FPV Chase' }
  ];

  const TOOL_ICONS = {
    select: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M5 3l14 9-6.5 1.8L10.2 20 5 3z"/></svg>',
    standard: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M4 19L6.5 6h11L20 19H4z"/><path d="M9 12.5l3-2.5 3 2.5"/></svg>',
    start: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M5 20V7a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2v13"/><path d="M5 9h14M9 5v4m6-4v4"/></svg>',
    dive: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><ellipse cx="12" cy="11" rx="8" ry="4.2"/><path d="M12 15.5v5m0 0l-3-2.5m3 2.5l3-2.5" stroke-linecap="round" stroke-linejoin="round"/></svg>',
    ring: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="7.5"/><circle cx="12" cy="12" r="3.2" stroke-dasharray="3 2"/></svg>',
    delete: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M9 7V4h6v3m-8 0l1 13h8l1-13M10 11v5m4-5v5"/></svg>',
    smooth: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M3 16c4-9 8-9 10 0s5 4 8-5"/><circle cx="6" cy="12" r="1.5" fill="currentColor"/><circle cx="18" cy="12" r="1.5" fill="currentColor"/></svg>',
    undo: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 14L4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/></svg>',
    redo: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M15 14l5-5-5-5"/><path d="M20 9H9.5a5.5 5.5 0 0 0 0 11H13"/></svg>'
  };

  function createInitialCourses() {
    return [
      {
        id: 'portofino-harbor-loop',
        name: 'Portofino Harbor Loop',
        placeId: 'portofino',
        isLap: true,
        bestLapSeconds: 24.8,
        gates: [
          { x: 10, z: -22, agl: 16, yaw: 34, pitch: 0, width: 11, height: 8, type: 'start', isStart: true, isFinish: true },
          { x: 42, z: 12, agl: 20, yaw: 28, pitch: 0, width: 10, height: 7.5, type: 'standard', isStart: false, isFinish: false },
          { x: 56, z: 54, agl: 28, yaw: -32, pitch: 0, width: 10, height: 8, type: 'ring', isStart: false, isFinish: false },
          { x: 14, z: 92, agl: 34, yaw: -98, pitch: 0, width: 10, height: 7.5, type: 'standard', isStart: false, isFinish: false },
          { x: -34, z: 72, agl: 38, yaw: -145, pitch: 64, width: 11, height: 8, type: 'dive', isStart: false, isFinish: false },
          { x: -50, z: 18, agl: 19, yaw: 154, pitch: 0, width: 10, height: 7.5, type: 'standard', isStart: false, isFinish: false },
          { x: -24, z: -18, agl: 15, yaw: 96, pitch: 0, width: 10, height: 7.5, type: 'ring', isStart: false, isFinish: false }
        ]
      },
      {
        id: 'cliffside-dive-sprint',
        name: 'Cliffside Dive Sprint',
        placeId: 'portofino',
        isLap: false,
        bestLapSeconds: 17.4,
        gates: [
          { x: -48, z: 96, agl: 48, yaw: 135, pitch: 0, width: 11, height: 8, type: 'start', isStart: true, isFinish: false },
          { x: -26, z: 68, agl: 42, yaw: 142, pitch: 64, width: 11, height: 8, type: 'dive', isStart: false, isFinish: false },
          { x: -16, z: 26, agl: 22, yaw: 122, pitch: 0, width: 10, height: 7.5, type: 'ring', isStart: false, isFinish: false },
          { x: 24, z: 6, agl: 18, yaw: 112, pitch: 0, width: 10, height: 7.5, type: 'standard', isStart: false, isFinish: false },
          { x: 54, z: -18, agl: 14, yaw: 128, pitch: 0, width: 11, height: 8, type: 'start', isStart: false, isFinish: true }
        ]
      }
    ];
  }

  function normalizeRoles(course) {
    const gates = course.gates;
    if (!gates.length) return;
    let start = gates.findIndex((g) => g.isStart);
    if (start < 0) start = 0;
    let finish = gates.findIndex((g) => g.isFinish);
    if (course.isLap) finish = start;
    else if (gates.length >= 2 && (finish < 0 || finish === start)) finish = start === gates.length - 1 ? 0 : gates.length - 1;
    else if (finish < 0) finish = start;
    gates.forEach((g, i) => {
      g.isStart = i === start;
      g.isFinish = i === finish;
    });
  }

  // Persistent session state across tab switches inside the Design Board
  const store = {
    courses: createInitialCourses(),
    activeCourseId: 'portofino-harbor-loop',
    selectedIndex: 0,
    tool: 'select',
    cameraMode: 'freecam',
    inspectorCollapsed: false,
    expanded: false,
    hudHidden: false,
    managerOpen: false,
    confirmDeleteId: null,
    overlays: { flightLine: true, tethers: true, grid: false },
    undoStack: [],
    redoStack: []
  };

  let mounted = null;

  function activeCourse() {
    return store.courses.find((c) => c.id === store.activeCourseId) || store.courses[0];
  }

  function pushUndo() {
    const c = activeCourse();
    if (!c) return;
    store.undoStack.push({ courseId: c.id, course: clone(c), selectedIndex: store.selectedIndex });
    if (store.undoStack.length > 40) store.undoStack.shift();
    store.redoStack = [];
  }

  function formatCoords(place, world) {
    const baseCoords = place?.coords || '44.3030, 9.2090';
    const match = baseCoords.match(/(-?\d+\.\d+)\s*,\s*(-?\d+\.\d+)/);
    const lat0 = match ? parseFloat(match[1]) : 44.303;
    const lon0 = match ? parseFloat(match[2]) : 9.209;
    const lat = lat0 + ((world?.z || 0) / 111320);
    const lon = lon0 + ((world?.x || 0) / (111320 * Math.cos(lat0 * Math.PI / 180)));
    const agl = world ? Math.max(0, Math.round((world.y || 18) - global.LiftoffRace3D.terrainHeight(world.x || 0, world.z || 0))) : 16;
    return `LAT <strong>${lat.toFixed(4)}°</strong> · LON <strong>${lon.toFixed(4)}°</strong> · AGL <strong>${agl}m</strong>`;
  }

  function mount(container, bridge) {
    unmount();
    const course = activeCourse();
    if (course && store.selectedIndex >= course.gates.length) store.selectedIndex = course.gates.length - 1;

    container.innerHTML = buildShellMarkup(bridge.getPlace());
    const shell = container.querySelector('.rb-shell');
    const viewport = container.querySelector('.rb-viewport');
    const canvas = container.querySelector('.rb-canvas');
    const radarCanvas = container.querySelector('.rb-mini-radar canvas');
    const terrain3d = container.querySelector('.rb-terrain-3d');
    const terrainTop = container.querySelector('.rb-terrain-topdown');
    const passFlash = container.querySelector('.rb-pass-flash');
    const toastEl = container.querySelector('.rb-toast');

    let toastTimer = null;
    const showToast = (msg) => {
      if (!toastEl) return;
      toastEl.textContent = msg;
      toastEl.classList.add('is-visible');
      clearTimeout(toastTimer);
      toastTimer = setTimeout(() => toastEl.classList.remove('is-visible'), 2200);
    };

    const engine = new global.LiftoffRace3D.RaceBuilder3D({
      viewport,
      canvas,
      radarCanvas,
      terrain3d,
      terrainTop,
      passFlash,
      getState: () => ({
        course: activeCourse(),
        selectedIndex: store.selectedIndex,
        tool: store.tool,
        cameraMode: store.cameraMode,
        overlays: store.overlays,
        hudHidden: store.hudHidden
      }),
      callbacks: {
        onSelectGate: (index) => {
          store.selectedIndex = index;
          syncInspector();
          syncTopAndBars();
        },
        onPlaceGate: ({ x, z, type }) => {
          const c = activeCourse();
          if (!c) return;
          pushUndo();
          const prev = c.gates[c.gates.length - 1];
          const yaw = prev ? Math.round(Math.atan2(x - prev.x, z - prev.z) * 180 / Math.PI) : 20;
          c.gates.push({
            x, z,
            agl: type === 'dive' ? 32 : 18,
            yaw,
            pitch: type === 'dive' ? 82 : 0,
            width: type === 'start' ? 11 : 10,
            height: type === 'start' ? 8 : 7.5,
            type,
            isStart: c.gates.length === 0,
            isFinish: false
          });
          normalizeRoles(c);
          store.selectedIndex = c.gates.length - 1;
          syncAll();
          showToast(`Placed Gate #${String(c.gates.length).padStart(2, '0')} (${type})`);
        },
        onDeleteGate: (index) => {
          const c = activeCourse();
          if (!c || index < 0 || index >= c.gates.length) return;
          pushUndo();
          c.gates.splice(index, 1);
          normalizeRoles(c);
          store.selectedIndex = Math.min(store.selectedIndex, c.gates.length - 1);
          syncAll();
          showToast(`Removed Gate #${String(index + 1).padStart(2, '0')}`);
        },
        onBeginDragMutation: () => pushUndo(),
        onUpdateGateLive: (index, patch) => {
          const c = activeCourse();
          if (!c || !c.gates[index]) return;
          Object.assign(c.gates[index], patch);
          syncInspectorValuesOnly();
          syncTopStatsOnly();
        },
        onEndDragMutation: () => syncAll(),
        onNudgeSelectedAgl: (delta) => {
          const c = activeCourse();
          const g = c?.gates[store.selectedIndex];
          if (!g) return;
          g.agl = Math.max(4, Math.min(90, Math.round(g.agl + delta)));
          syncInspector();
          syncTopStatsOnly();
          showToast(`Gate #${String(store.selectedIndex + 1).padStart(2, '0')} · ${g.agl}m AGL`);
        },
        onCursorTelemetry: (world) => {
          const el = container.querySelector('[data-rb-telemetry]');
          if (el) el.innerHTML = formatCoords(bridge.getPlace(), world);
        },
        onFpvUpdate: (snap) => syncFpvHud(snap)
      }
    });

    function syncTopStatsOnly() {
      const c = activeCourse();
      const metrics = global.LiftoffRace3D.computeCourseMetrics(c);
      const pill = container.querySelector('[data-rb-stats]');
      if (!pill) return;
      const statusHtml = metrics.ready
        ? (metrics.warnings.length ? `<span class="rb-status-warn">${metrics.warnings.length} Warn</span>` : '<span class="rb-status-ready">Ready</span>')
        : '<span class="rb-status-warn">Need 2+ Gates</span>';
      pill.innerHTML = `${c.gates.length} Gates<span class="rb-stats-sep">·</span>${metrics.lengthM}m<span class="rb-stats-sep">·</span>Est. ${metrics.estSec}s<span class="rb-stats-sep">·</span>${statusHtml}`;
      const flyBtn = container.querySelector('[data-rb-action="test-fly"]');
      if (flyBtn) flyBtn.disabled = !metrics.ready;
    }

    function syncTopAndBars() {
      const c = activeCourse();
      const titleInput = container.querySelector('[data-rb-input="course-name"]');
      if (titleInput && document.activeElement !== titleInput) titleInput.value = c.name;

      container.querySelectorAll('[data-rb-mode]').forEach((btn) => {
        btn.setAttribute('aria-pressed', String((btn.dataset.rbMode === 'lap') === c.isLap));
      });
      container.querySelectorAll('[data-tool]').forEach((btn) => {
        btn.setAttribute('aria-pressed', String(btn.dataset.tool === store.tool));
      });
      container.querySelectorAll('[data-rb-camera]').forEach((btn) => {
        btn.setAttribute('aria-pressed', String(btn.dataset.rbCamera === store.cameraMode));
      });
      container.querySelectorAll('[data-rb-overlay]').forEach((btn) => {
        const key = btn.dataset.rbOverlay;
        btn.setAttribute('aria-pressed', String(key === 'hud' ? store.hudHidden : Boolean(store.overlays[key])));
      });

      const undoBtn = container.querySelector('[data-rb-action="undo"]');
      const redoBtn = container.querySelector('[data-rb-action="redo"]');
      if (undoBtn) undoBtn.disabled = store.undoStack.length === 0;
      if (redoBtn) redoBtn.disabled = store.redoStack.length === 0;

      const expandBtn = container.querySelector('[data-rb-action="toggle-expand"]');
      if (expandBtn) {
        expandBtn.setAttribute('aria-pressed', String(store.expanded));
        expandBtn.textContent = store.expanded ? '⤢ Collapse' : '⤢ Expand';
      }

      shell.classList.toggle('is-expanded', store.expanded);
      viewport.dataset.camera = engine.testFly.active ? 'fpv' : store.cameraMode;
      viewport.classList.toggle('is-hud-hidden', store.hudHidden);
      viewport.classList.toggle('is-testfly', engine.testFly.active);
      canvas.classList.toggle('is-placing', ['standard', 'start', 'dive', 'ring'].includes(store.tool));
      syncTopStatsOnly();
    }

    function syncInspectorValuesOnly() {
      const c = activeCourse();
      const g = c?.gates[store.selectedIndex];
      if (!g) return;
      const setSlider = (field, val, fmt) => {
        const input = container.querySelector(`[data-rb-slider="${field}"]`);
        const out = container.querySelector(`[data-rb-out="${field}"]`);
        if (input && document.activeElement !== input) input.value = val;
        if (out) out.textContent = fmt;
      };
      setSlider('agl', Math.round(g.agl), `${Math.round(g.agl)} m`);
      setSlider('yaw', Math.round(g.yaw), `${Math.round(g.yaw)}°`);
      setSlider('pitch', Math.round(g.pitch), `${Math.round(g.pitch)}°`);
      setSlider('size', Math.round(g.width), `${Math.round(g.width)}×${Math.round(g.height)}m`);
    }

    function syncInspector() {
      const insp = container.querySelector('.rb-inspector');
      const body = container.querySelector('.rb-inspector-body');
      const collapseBtn = container.querySelector('[data-rb-action="toggle-inspector"]');
      if (!insp || !body) return;
      insp.classList.toggle('is-collapsed', store.inspectorCollapsed);
      if (collapseBtn) collapseBtn.textContent = store.inspectorCollapsed ? '‹' : '›';

      const c = activeCourse();
      const metrics = global.LiftoffRace3D.computeCourseMetrics(c);
      const idx = store.selectedIndex;
      const g = idx >= 0 ? c.gates[idx] : null;

      let selectedHtml = '';
      if (g) {
        const roleLabel = g.isStart && g.isFinish ? 'START / FINISH' : g.isStart ? 'START' : g.isFinish ? 'FINISH' : 'CHECKPOINT';
        const roleClass = g.isStart ? 'is-start' : g.isFinish ? 'is-finish' : '';
        selectedHtml = `<div class="rb-card">
          <div class="rb-card-head">
            <strong>Gate #${String(idx + 1).padStart(2, '0')}</strong>
            <span class="rb-pill-role ${roleClass}">${roleLabel}</span>
          </div>
          <div class="rb-type-pills" role="group" aria-label="Gate type">
            ${GATE_TYPES.map((t) => `<button type="button" data-rb-action="set-type" data-type="${t.id}" aria-pressed="${g.type === t.id}">${t.label}</button>`).join('')}
          </div>
          <div class="rb-sliders-grid">
            <div class="rb-slider-row">
              <div class="rb-slider-label"><span>AGL</span><output data-rb-out="agl">${Math.round(g.agl)} m</output></div>
              <input type="range" min="4" max="90" step="1" value="${Math.round(g.agl)}" data-rb-slider="agl" aria-label="Gate altitude AGL">
            </div>
            <div class="rb-slider-row">
              <div class="rb-slider-label"><span>Aperture</span><output data-rb-out="size">${Math.round(g.width)}×${Math.round(g.height)}m</output></div>
              <input type="range" min="6" max="18" step="1" value="${Math.round(g.width)}" data-rb-slider="size" aria-label="Gate aperture width">
            </div>
            <div class="rb-slider-row">
              <div class="rb-slider-label"><span>Yaw</span><output data-rb-out="yaw">${Math.round(g.yaw)}°</output></div>
              <input type="range" min="-180" max="180" step="1" value="${Math.round(g.yaw)}" data-rb-slider="yaw" aria-label="Gate yaw heading">
            </div>
            <div class="rb-slider-row">
              <div class="rb-slider-label"><span>Pitch</span><output data-rb-out="pitch">${Math.round(g.pitch)}°</output></div>
              <input type="range" min="-45" max="90" step="1" value="${Math.round(g.pitch)}" data-rb-slider="pitch" aria-label="Gate pitch">
            </div>
          </div>
          <div class="rb-mini-row three">
            <button type="button" class="rb-mini-btn" data-rb-action="yaw-nudge" data-delta="-15">−15°</button>
            <button type="button" class="rb-mini-btn" data-rb-action="auto-aim">Auto-Aim</button>
            <button type="button" class="rb-mini-btn" data-rb-action="yaw-nudge" data-delta="15">+15°</button>
          </div>
          <div class="rb-mini-row">
            <button type="button" class="rb-mini-btn ${g.isStart ? 'is-active' : ''}" data-rb-action="set-start">Set Start</button>
            <button type="button" class="rb-mini-btn ${g.isFinish ? 'is-active' : ''}" data-rb-action="set-finish">Set Finish</button>
          </div>
          <div class="rb-mini-row">
            <button type="button" class="rb-mini-btn" data-rb-action="duplicate-gate">Duplicate</button>
            <button type="button" class="rb-mini-btn" data-rb-action="delete-selected" style="color:#ffb1ae;border-color:rgba(255,128,124,.35)">Delete</button>
          </div>
        </div>`;
      } else {
        selectedHtml = `<div class="rb-card"><div class="rb-card-head"><strong>No Gate Selected</strong></div><small style="color:var(--muted)">Click a 3D gate or select tools 1–4 to place a new gate.</small></div>`;
      }

      const warnHtml = metrics.warnings.length
        ? `<div class="rb-warn-banner">⚠ ${esc(metrics.warnings[0])}</div>`
        : '';

      const seqRows = c.gates.map((gate, i) => {
        const typeObj = GATE_TYPES.find((t) => t.id === gate.type) || GATE_TYPES[0];
        const roleTag = gate.isStart && gate.isFinish ? ' · S/F' : gate.isStart ? ' · START' : gate.isFinish ? ' · FIN' : '';
        const warn = metrics.gateWarnings.has(i) ? '<span class="rb-seq-warn" title="Check spacing or altitude">⚠</span>' : '';
        return `<li class="rb-seq-item ${i === idx ? 'is-selected' : ''}">
          <button type="button" class="rb-seq-main" data-rb-action="select-gate" data-index="${i}">
            <span class="rb-seq-num">#${String(i + 1).padStart(2, '0')}</span>
            <span class="rb-seq-meta">
              <strong>${typeObj.name}${roleTag}</strong>
              <small>${Math.round(gate.agl)}m AGL · ${Math.round(gate.width)}×${Math.round(gate.height)}m</small>
            </span>
            ${warn}
          </button>
          <div class="rb-seq-order">
            <button type="button" data-rb-action="reorder-gate" data-index="${i}" data-dir="-1" ${i === 0 ? 'disabled' : ''} aria-label="Move gate up">▲</button>
            <button type="button" data-rb-action="reorder-gate" data-index="${i}" data-dir="1" ${i === c.gates.length - 1 ? 'disabled' : ''} aria-label="Move gate down">▼</button>
          </div>
        </li>`;
      }).join('');

      body.innerHTML = `${selectedHtml}${warnHtml}<div class="rb-card">
        <div class="rb-card-head">
          <strong>Gate Sequence (${c.gates.length})</strong>
          <button type="button" class="rb-mini-btn" data-rb-action="place-ahead">+ Place (Space)</button>
        </div>
        <ol class="rb-seq-list" aria-label="Gate sequence">${seqRows || '<li style="font-size:.72rem;color:var(--muted);padding:4px">No gates placed yet.</li>'}</ol>
      </div>`;
    }

    function syncManager() {
      let backdrop = container.querySelector('.rb-manager-backdrop');
      if (!store.managerOpen) {
        if (backdrop) backdrop.remove();
        return;
      }
      if (!backdrop) {
        backdrop = document.createElement('div');
        backdrop.className = 'rb-manager-backdrop';
        viewport.appendChild(backdrop);
      }
      const place = bridge.getPlace();
      const rows = store.courses.map((c) => {
        const m = global.LiftoffRace3D.computeCourseMetrics(c);
        const isActive = c.id === store.activeCourseId;
        const confirming = store.confirmDeleteId === c.id;
        return `<div class="rb-manager-row ${isActive ? 'is-active' : ''}">
          <div class="rb-manager-info">
            <strong>${esc(c.name)} ${isActive ? '<span class="rb-pill-role" style="margin-left:6px">ACTIVE</span>' : ''}</strong>
            <small>${c.gates.length} gates · ${c.isLap ? 'Lap' : 'Point-to-Point'} · ${m.lengthM}m${c.bestLapSeconds ? ` · Best ${c.bestLapSeconds.toFixed(1)}s` : ''}</small>
          </div>
          <div class="rb-manager-actions">
            <button type="button" class="rb-btn" data-rb-action="mgr-mode" data-id="${esc(c.id)}">${c.isLap ? 'Lap' : 'P2P'}</button>
            <button type="button" class="rb-btn" data-rb-action="mgr-edit" data-id="${esc(c.id)}">Edit</button>
            <button type="button" class="rb-btn rb-btn-primary" data-rb-action="mgr-fly" data-id="${esc(c.id)}" ${c.gates.length < 2 ? 'disabled' : ''}>▶ Test Fly</button>
            <button type="button" class="rb-btn" data-rb-action="mgr-dup" data-id="${esc(c.id)}">Duplicate</button>
            <button type="button" class="rb-btn rb-btn-danger" data-rb-action="mgr-del" data-id="${esc(c.id)}" ${store.courses.length <= 1 ? 'disabled' : ''}>${confirming ? 'Confirm Delete' : 'Delete'}</button>
          </div>
        </div>`;
      }).join('');

      backdrop.innerHTML = `<div class="rb-manager-panel rb-glass" role="dialog" aria-label="Race Manager">
        <div class="rb-manager-head">
          <div>
            <h3>${esc(place?.name || 'Portofino')} · Race Courses</h3>
            <small style="color:var(--muted)">${store.courses.length} saved courses · Select a course to edit in 3D or Test Fly</small>
          </div>
          <button type="button" class="rb-btn rb-btn-primary" data-rb-action="mgr-new">+ New Race</button>
        </div>
        <div class="rb-manager-list">${rows}</div>
        <div class="rb-manager-foot">
          <button type="button" class="rb-btn" data-rb-action="exit-pause">Back to Pause</button>
          <button type="button" class="rb-btn" data-rb-action="close-manager">Return to 3D Editor</button>
        </div>
      </div>`;
    }

    function syncFpvHud(snap) {
      const hud = container.querySelector('.rb-fpv-hud');
      if (!hud) return;
      viewport.classList.toggle('is-testfly', Boolean(snap?.active));
      viewport.dataset.camera = snap?.active ? 'fpv' : store.cameraMode;
      if (!snap?.active) return;

      const lapEl = hud.querySelector('[data-fpv="lap"]');
      const gateEl = hud.querySelector('[data-fpv="gate"]');
      const timerEl = hud.querySelector('[data-fpv="timer"]');
      const deltaEl = hud.querySelector('[data-fpv="delta"]');
      const bannerEl = hud.querySelector('[data-fpv="banner"]');
      const speedEl = hud.querySelector('[data-fpv="speed"]');
      const altEl = hud.querySelector('[data-fpv="alt"]');
      const pauseBtn = hud.querySelector('[data-rb-action="fpv-pause"]');

      if (lapEl) {
        lapEl.style.display = snap.isLap ? 'flex' : 'none';
        lapEl.querySelector('strong').textContent = String(snap.lap);
      }
      if (gateEl) gateEl.textContent = `${String(snap.gateDisplay).padStart(2, '0')} / ${String(snap.gateTotal).padStart(2, '0')}`;
      if (timerEl) timerEl.textContent = global.LiftoffRace3D.formatTimer(snap.elapsed);
      if (deltaEl) {
        const sign = snap.splitDelta <= 0 ? '' : '+';
        deltaEl.textContent = `${sign}${snap.splitDelta.toFixed(2)}s`;
        deltaEl.style.color = snap.splitDelta <= 0 ? '#82f0c0' : '#ffbe73';
      }
      if (bannerEl) bannerEl.textContent = snap.banner || '';
      if (speedEl) speedEl.textContent = String(snap.speedKmh);
      if (altEl) altEl.textContent = String(snap.altAgl);
      if (pauseBtn) pauseBtn.textContent = snap.paused ? '▶ Resume' : '⏸ Pause';
      hud.querySelectorAll('[data-rb-fpv-speed]').forEach((b) => {
        b.setAttribute('aria-pressed', String(Number(b.dataset.rbFpvSpeed) === snap.speedMul));
      });
    }

    function syncAll() {
      syncTopAndBars();
      syncInspector();
      syncManager();
    }

    function placeGateAhead() {
      const c = activeCourse();
      if (!c) return;
      pushUndo();
      const n = c.gates.length;
      const last = c.gates[n - 1];
      let x = 0, z = 10, yaw = 15, agl = 18;
      if (last) {
        const rad = (last.yaw + 22) * Math.PI / 180;
        x = Math.round(Math.max(-96, Math.min(96, last.x + Math.sin(rad) * 34)));
        z = Math.round(Math.max(-56, Math.min(115, last.z + Math.cos(rad) * 34)));
        yaw = Math.round(Math.atan2(x - last.x, z - last.z) * 180 / Math.PI);
        agl = last.agl;
      }
      const type = ['standard', 'start', 'dive', 'ring'].includes(store.tool) ? store.tool : 'standard';
      c.gates.push({
        x, z, agl, yaw,
        pitch: type === 'dive' ? 82 : 0,
        width: type === 'start' ? 11 : 10,
        height: type === 'start' ? 8 : 7.5,
        type,
        isStart: n === 0,
        isFinish: false
      });
      normalizeRoles(c);
      store.selectedIndex = c.gates.length - 1;
      syncAll();
      showToast(`Placed Gate #${String(c.gates.length).padStart(2, '0')} ahead`);
    }

    function performUndo() {
      const snap = store.undoStack.pop();
      if (!snap) return;
      const cur = activeCourse();
      store.redoStack.push({ courseId: cur.id, course: clone(cur), selectedIndex: store.selectedIndex });
      const idx = store.courses.findIndex((c) => c.id === snap.courseId);
      if (idx >= 0) store.courses[idx] = snap.course;
      store.activeCourseId = snap.courseId;
      store.selectedIndex = snap.selectedIndex;
      syncAll();
      showToast('Undid last change');
    }

    function performRedo() {
      const snap = store.redoStack.pop();
      if (!snap) return;
      const cur = activeCourse();
      store.undoStack.push({ courseId: cur.id, course: clone(cur), selectedIndex: store.selectedIndex });
      const idx = store.courses.findIndex((c) => c.id === snap.courseId);
      if (idx >= 0) store.courses[idx] = snap.course;
      store.activeCourseId = snap.courseId;
      store.selectedIndex = snap.selectedIndex;
      syncAll();
      showToast('Redid change');
    }

    function saveCurrentCourse() {
      const c = activeCourse();
      if (!c) return;
      bridge.onSaveCourse?.({
        id: c.id,
        name: c.name.trim() || 'Untitled course',
        count: c.gates.length,
        type: c.isLap ? 'Lap' : 'Point-to-Point',
        place: bridge.getPlace()?.id || 'portofino'
      });
      showToast(`Saved "${c.name}" (${c.gates.length} gates)`);
    }

    const onClick = (e) => {
      const el = e.target.closest('button, .rb-mini-radar');
      if (!el || el.disabled) return;

      if (el.classList.contains('rb-mini-radar')) {
        if (engine.testFly.active) return;
        store.cameraMode = store.cameraMode === 'topdown' ? 'freecam' : 'topdown';
        syncTopAndBars();
        return;
      }

      const { rbAction, tool, rbMode, rbCamera, rbOverlay, rbFpvSpeed, type, index, dir, delta, id } = el.dataset;
      const c = activeCourse();

      if (tool) {
        if (tool === 'smooth') {
          if (!c || c.gates.length < 2) return;
          pushUndo();
          global.LiftoffRace3D.autoAlignGates(c);
          syncAll();
          showToast('Auto-aligned gate headings along flight spline');
          return;
        }
        store.tool = tool;
        syncTopAndBars();
        const names = { select: 'Select & Drag tool', standard: 'Click terrain to place Standard Air Gate', start: 'Click terrain to place Start/Finish Arch', dive: 'Click terrain to place Dive Gate', ring: 'Click terrain to place Speed Ring', delete: 'Click any gate to remove it' };
        showToast(names[tool] || tool);
        return;
      }

      if (rbMode) {
        if (!c) return;
        pushUndo();
        c.isLap = rbMode === 'lap';
        normalizeRoles(c);
        syncAll();
        showToast(c.isLap ? 'Mode: Closed Lap Circuit' : 'Mode: Point-to-Point Sprint');
        return;
      }

      if (rbCamera) {
        store.cameraMode = rbCamera;
        if (rbCamera === 'freecam') engine.resetCamera();
        if (rbCamera === 'orbit' && c?.gates[store.selectedIndex]) engine.focusGate(c.gates[store.selectedIndex]);
        syncTopAndBars();
        return;
      }

      if (rbOverlay) {
        if (rbOverlay === 'hud') store.hudHidden = !store.hudHidden;
        else store.overlays[rbOverlay] = !store.overlays[rbOverlay];
        syncTopAndBars();
        return;
      }

      if (rbFpvSpeed) {
        engine.setTestFlySpeed(Number(rbFpvSpeed));
        return;
      }

      if (!rbAction) return;
      switch (rbAction) {
        case 'open-manager':
          store.managerOpen = true;
          store.confirmDeleteId = null;
          syncManager();
          break;
        case 'close-manager':
          store.managerOpen = false;
          syncManager();
          break;
        case 'exit-pause':
          store.expanded = false;
          engine.stopTestFly();
          bridge.onExitToPause?.();
          break;
        case 'undo': performUndo(); break;
        case 'redo': performRedo(); break;
        case 'save': saveCurrentCourse(); break;
        case 'toggle-expand':
          store.expanded = !store.expanded;
          syncTopAndBars();
          requestAnimationFrame(() => engine.resize());
          break;
        case 'restore-hud':
          store.hudHidden = false;
          syncTopAndBars();
          break;
        case 'toggle-inspector':
          store.inspectorCollapsed = !store.inspectorCollapsed;
          syncInspector();
          break;
        case 'test-fly':
          if (engine.startTestFly()) syncTopAndBars();
          break;
        case 'fpv-exit':
          engine.stopTestFly();
          syncTopAndBars();
          break;
        case 'fpv-restart':
          engine.startTestFly();
          break;
        case 'fpv-pause':
          engine.toggleTestFlyPause();
          break;
        case 'select-gate': {
          store.selectedIndex = Number(index);
          if (store.cameraMode === 'orbit') engine.focusGate(c.gates[store.selectedIndex]);
          syncInspector();
          break;
        }
        case 'set-type': {
          const g = c?.gates[store.selectedIndex];
          if (!g || g.type === type) return;
          pushUndo();
          g.type = type;
          g.pitch = type === 'dive' ? 82 : 0;
          syncAll();
          break;
        }
        case 'yaw-nudge': {
          const g = c?.gates[store.selectedIndex];
          if (!g) return;
          pushUndo();
          g.yaw = Math.round(((g.yaw + Number(delta) + 540) % 360) - 180);
          syncAll();
          break;
        }
        case 'auto-aim': {
          if (!c || c.gates.length < 2 || store.selectedIndex < 0) return;
          pushUndo();
          const i = store.selectedIndex;
          const next = c.gates[c.isLap ? (i + 1) % c.gates.length : Math.min(c.gates.length - 1, i + 1)];
          if (next && next !== c.gates[i]) {
            c.gates[i].yaw = Math.round(Math.atan2(next.x - c.gates[i].x, next.z - c.gates[i].z) * 180 / Math.PI);
          }
          syncAll();
          showToast(`Aimed Gate #${String(i + 1).padStart(2, '0')} toward next gate`);
          break;
        }
        case 'set-start': {
          if (!c || store.selectedIndex < 0) return;
          pushUndo();
          c.gates.forEach((g, i) => { g.isStart = i === store.selectedIndex; if (c.isLap) g.isFinish = i === store.selectedIndex; });
          normalizeRoles(c);
          syncAll();
          break;
        }
        case 'set-finish': {
          if (!c || store.selectedIndex < 0) return;
          pushUndo();
          if (c.isLap) c.isLap = false;
          c.gates.forEach((g, i) => { g.isFinish = i === store.selectedIndex; });
          normalizeRoles(c);
          syncAll();
          break;
        }
        case 'duplicate-gate': {
          const g = c?.gates[store.selectedIndex];
          if (!g) return;
          pushUndo();
          const copy = { ...g, x: Math.min(100, g.x + 14), z: Math.min(115, g.z + 10), isStart: false, isFinish: false };
          c.gates.splice(store.selectedIndex + 1, 0, copy);
          store.selectedIndex += 1;
          normalizeRoles(c);
          syncAll();
          showToast(`Duplicated Gate #${String(store.selectedIndex + 1).padStart(2, '0')}`);
          break;
        }
        case 'delete-selected': {
          if (!c || store.selectedIndex < 0) return;
          pushUndo();
          c.gates.splice(store.selectedIndex, 1);
          normalizeRoles(c);
          store.selectedIndex = Math.min(store.selectedIndex, c.gates.length - 1);
          syncAll();
          break;
        }
        case 'place-ahead':
          placeGateAhead();
          break;
        case 'reorder-gate': {
          const from = Number(index), to = from + Number(dir);
          if (!c || to < 0 || to >= c.gates.length) return;
          pushUndo();
          [c.gates[from], c.gates[to]] = [c.gates[to], c.gates[from]];
          if (store.selectedIndex === from) store.selectedIndex = to;
          else if (store.selectedIndex === to) store.selectedIndex = from;
          normalizeRoles(c);
          syncAll();
          break;
        }
        case 'mgr-new': {
          const num = store.courses.length + 1;
          const next = {
            id: `race-${Date.now()}`,
            name: `Portofino Course ${num}`,
            placeId: bridge.getPlace()?.id || 'portofino',
            isLap: true,
            bestLapSeconds: 0,
            gates: [
              { x: -12, z: -8, agl: 18, yaw: 24, pitch: 0, width: 11, height: 8, type: 'start', isStart: true, isFinish: true },
              { x: 24, z: 32, agl: 22, yaw: 18, pitch: 0, width: 10, height: 7.5, type: 'standard', isStart: false, isFinish: false }
            ]
          };
          store.courses.unshift(next);
          store.activeCourseId = next.id;
          store.selectedIndex = 0;
          store.managerOpen = false;
          syncAll();
          showToast(`Created "${next.name}"`);
          break;
        }
        case 'mgr-edit':
          store.activeCourseId = id;
          store.selectedIndex = activeCourse().gates.length ? 0 : -1;
          store.managerOpen = false;
          syncAll();
          break;
        case 'mgr-fly':
          store.activeCourseId = id;
          store.selectedIndex = 0;
          store.managerOpen = false;
          syncAll();
          engine.startTestFly();
          syncTopAndBars();
          break;
        case 'mgr-mode': {
          const target = store.courses.find((item) => item.id === id);
          if (!target) return;
          target.isLap = !target.isLap;
          normalizeRoles(target);
          syncAll();
          break;
        }
        case 'mgr-dup': {
          const src = store.courses.find((item) => item.id === id);
          if (!src) return;
          const dup = clone(src);
          dup.id = `race-${Date.now()}`;
          dup.name = `${src.name} Copy`;
          store.courses.push(dup);
          syncManager();
          showToast(`Duplicated "${src.name}"`);
          break;
        }
        case 'mgr-del': {
          if (store.courses.length <= 1) return;
          if (store.confirmDeleteId !== id) {
            store.confirmDeleteId = id;
            syncManager();
            return;
          }
          store.courses = store.courses.filter((item) => item.id !== id);
          if (store.activeCourseId === id) {
            store.activeCourseId = store.courses[0].id;
            store.selectedIndex = 0;
          }
          store.confirmDeleteId = null;
          syncAll();
          break;
        }
      }
    };

    const onInput = (e) => {
      const t = e.target;
      const c = activeCourse();
      if (!c) return;
      if (t.dataset.rbInput === 'course-name') {
        c.name = t.value;
        return;
      }
      const field = t.dataset.rbSlider;
      const g = c.gates[store.selectedIndex];
      if (!field || !g) return;
      const val = Number(t.value);
      if (field === 'agl') g.agl = val;
      else if (field === 'yaw') g.yaw = val;
      else if (field === 'pitch') g.pitch = val;
      else if (field === 'size') {
        g.width = val;
        g.height = Math.max(5, Math.round(val * 0.75));
      }
      syncInspectorValuesOnly();
      syncTopStatsOnly();
    };

    const onKeyDown = (e) => {
      if (e.target.matches('input, textarea, select')) return;
      const k = e.key.toLowerCase();
      if ((e.metaKey || e.ctrlKey) && k === 'z') {
        e.preventDefault();
        if (e.shiftKey) performRedo();
        else performUndo();
        return;
      }
      if (e.metaKey || e.ctrlKey || e.altKey) return;

      if (k === 'escape') {
        if (engine.testFly.active) {
          e.preventDefault();
          engine.stopTestFly();
          syncTopAndBars();
        } else if (store.managerOpen) {
          e.preventDefault();
          store.managerOpen = false;
          syncManager();
        } else if (store.expanded) {
          e.preventDefault();
          store.expanded = false;
          syncTopAndBars();
          requestAnimationFrame(() => engine.resize());
        }
        return;
      }

      if (engine.testFly.active) {
        if (k === 'r') { e.preventDefault(); engine.startTestFly(); }
        else if (k === ' ') { e.preventDefault(); engine.toggleTestFlyPause(); }
        return;
      }

      if (k === ' ') {
        e.preventDefault();
        placeGateAhead();
      } else if (k === 'v') { store.tool = 'select'; syncTopAndBars(); }
      else if (k === '1') { store.tool = 'standard'; syncTopAndBars(); }
      else if (k === '2') { store.tool = 'start'; syncTopAndBars(); }
      else if (k === '3') { store.tool = 'dive'; syncTopAndBars(); }
      else if (k === '4') { store.tool = 'ring'; syncTopAndBars(); }
      else if (k === 'x' || k === 'delete' || k === 'backspace') {
        if (store.selectedIndex >= 0 && activeCourse()?.gates.length) {
          e.preventDefault();
          pushUndo();
          activeCourse().gates.splice(store.selectedIndex, 1);
          normalizeRoles(activeCourse());
          store.selectedIndex = Math.min(store.selectedIndex, activeCourse().gates.length - 1);
          syncAll();
        }
      } else if (k === 'h') {
        store.hudHidden = !store.hudHidden;
        syncTopAndBars();
      } else if (k === 'f') {
        e.preventDefault();
        if (engine.startTestFly()) syncTopAndBars();
      }
    };

    container.addEventListener('click', onClick);
    container.addEventListener('input', onInput);
    window.addEventListener('keydown', onKeyDown);
    syncAll();

    mounted = {
      dispose() {
        clearTimeout(toastTimer);
        container.removeEventListener('click', onClick);
        container.removeEventListener('input', onInput);
        window.removeEventListener('keydown', onKeyDown);
        engine.dispose();
      }
    };
  }

  function unmount() {
    if (mounted) {
      mounted.dispose();
      mounted = null;
    }
  }

  function buildShellMarkup(place) {
    const placeName = esc(place?.name || 'Portofino');
    return `<div class="rb-shell" aria-label="3D In-Game Race Builder">
      <div class="rb-viewport" data-camera="${store.cameraMode}">
        <div class="rb-terrain-layer rb-terrain-3d" aria-hidden="true"></div>
        <div class="rb-terrain-layer rb-terrain-topdown" aria-hidden="true"></div>
        <div class="rb-vignette" aria-hidden="true"></div>
        <canvas class="rb-canvas" aria-label="3D Race Course Viewport"></canvas>
        <div class="rb-pass-flash" aria-hidden="true"></div>

        <div class="rb-hud-layer">
          <header class="rb-top-bar rb-glass">
            <div class="rb-top-group">
              <button type="button" class="rb-btn" data-rb-action="open-manager">← Races</button>
              <div class="rb-title-wrap">
                <input type="text" class="rb-title-input" maxlength="48" aria-label="Course name" data-rb-input="course-name" value="">
                <span class="rb-place-chip"><i class="rb-place-dot"></i>${placeName}</span>
              </div>
            </div>
            <div class="rb-top-group rb-top-center">
              <div class="rb-seg" role="group" aria-label="Course mode">
                <button type="button" data-rb-mode="lap" aria-pressed="true">Lap</button>
                <button type="button" data-rb-mode="p2p" aria-pressed="false">Point-to-Point</button>
              </div>
              <div class="rb-stats-pill" data-rb-stats aria-live="polite"></div>
            </div>
            <div class="rb-top-group rb-top-right">
              <button type="button" class="rb-btn rb-btn-icon" data-rb-action="undo" title="Undo (Ctrl+Z)" aria-label="Undo">${TOOL_ICONS.undo}</button>
              <button type="button" class="rb-btn rb-btn-icon" data-rb-action="redo" title="Redo (Ctrl+Shift+Z)" aria-label="Redo">${TOOL_ICONS.redo}</button>
              <button type="button" class="rb-btn" data-rb-action="save">Save</button>
              <button type="button" class="rb-btn" data-rb-action="toggle-expand" aria-pressed="false">⤢ Expand</button>
              <button type="button" class="rb-btn rb-btn-primary" data-rb-action="test-fly">▶ Test Fly</button>
              <button type="button" class="rb-btn" data-rb-action="exit-pause" title="Exit to Pause">Exit</button>
            </div>
          </header>

          <aside class="rb-tool-dock rb-glass" role="toolbar" aria-label="Course building tools">
            <button type="button" class="rb-tool-btn" data-tool="select" title="Select / Move Gate (V)" aria-pressed="true">${TOOL_ICONS.select}<span class="rb-tool-key">V</span></button>
            <div class="rb-tool-divider"></div>
            <button type="button" class="rb-tool-btn" data-tool="standard" title="Place Standard Air Gate (1)" aria-pressed="false">${TOOL_ICONS.standard}<span class="rb-tool-key">1</span></button>
            <button type="button" class="rb-tool-btn" data-tool="start" title="Place Start / Finish Arch (2)" aria-pressed="false">${TOOL_ICONS.start}<span class="rb-tool-key">2</span></button>
            <button type="button" class="rb-tool-btn" data-tool="dive" title="Place Dive / Horizontal Gate (3)" aria-pressed="false">${TOOL_ICONS.dive}<span class="rb-tool-key">3</span></button>
            <button type="button" class="rb-tool-btn" data-tool="ring" title="Place Split-S / Speed Ring (4)" aria-pressed="false">${TOOL_ICONS.ring}<span class="rb-tool-key">4</span></button>
            <div class="rb-tool-divider"></div>
            <button type="button" class="rb-tool-btn" data-tool="delete" title="Delete Gate (X)" aria-pressed="false">${TOOL_ICONS.delete}<span class="rb-tool-key">X</span></button>
            <button type="button" class="rb-tool-btn" data-tool="smooth" title="Auto-Align &amp; Smooth Headings" aria-pressed="false">${TOOL_ICONS.smooth}</button>
          </aside>

          <aside class="rb-inspector rb-glass" aria-label="Gate inspector and sequence">
            <div class="rb-inspector-head">
              <span class="rb-inspector-title">Gate Inspector</span>
              <button type="button" class="rb-btn rb-btn-icon" style="width:24px;height:24px;border-radius:6px" data-rb-action="toggle-inspector" aria-label="Toggle inspector">›</button>
            </div>
            <div class="rb-inspector-body"></div>
          </aside>

          <div class="rb-bottom-bar rb-glass">
            <div class="rb-telemetry-readout" data-rb-telemetry>${formatCoords(place, { x: 10, y: 16, z: -22 })}</div>
            <div class="rb-seg" role="group" aria-label="Camera mode">
              ${CAMERA_MODES.map((m) => `<button type="button" data-rb-camera="${m.id}" aria-pressed="${m.id === store.cameraMode}">${m.label}</button>`).join('')}
            </div>
            <div class="rb-overlay-toggles">
              <button type="button" class="rb-chip-toggle" data-rb-overlay="flightLine" aria-pressed="true">Flight Line</button>
              <button type="button" class="rb-chip-toggle" data-rb-overlay="tethers" aria-pressed="true">Drop Tethers</button>
              <button type="button" class="rb-chip-toggle" data-rb-overlay="grid" aria-pressed="false">Terrain Grid</button>
              <button type="button" class="rb-chip-toggle" data-rb-overlay="hud" aria-pressed="false">Hide HUD</button>
            </div>
          </div>

          <div class="rb-mini-radar" role="button" tabindex="0" title="Click to toggle Top-Down Map">
            <div class="rb-mini-radar-bg"></div>
            <canvas aria-label="Course mini radar"></canvas>
            <span class="rb-mini-radar-tag">RADAR · N↑</span>
          </div>

          <div class="rb-hint-strip" aria-hidden="true">
            <span><kbd>WASD/QE</kbd> Fly</span>
            <span><kbd>Shift</kbd> Fast</span>
            <span><kbd>Right-Drag</kbd> Look</span>
            <span><kbd>Drag</kbd> Move / AGL</span>
            <span><kbd>Scroll</kbd> AGL</span>
            <span><kbd>Space</kbd> Place Gate</span>
            <span><kbd>1–4</kbd> Gate Types</span>
            <span><kbd>F</kbd> Test Fly</span>
            <span><kbd>H</kbd> Hide HUD</span>
          </div>

          <button type="button" class="rb-btn rb-hud-restore" data-rb-action="restore-hud">Show HUD (H)</button>
        </div>

        <div class="rb-fpv-hud" aria-label="Test Fly FPV HUD">
          <div class="rb-fpv-top rb-glass">
            <div class="rb-fpv-metric" data-fpv="lap"><small>LAP</small><strong>1</strong></div>
            <div class="rb-fpv-metric"><small>GATE</small><strong data-fpv="gate">01 / 07</strong></div>
            <div class="rb-fpv-timer" data-fpv="timer">00:00.00</div>
            <span class="rb-fpv-delta" data-fpv="delta">-0.00s</span>
            <button type="button" class="rb-btn" data-rb-action="fpv-restart">Restart</button>
            <button type="button" class="rb-btn rb-btn-primary" data-rb-action="fpv-exit">■ Exit Test Fly</button>
          </div>
          <div class="rb-fpv-banner" data-fpv="banner"></div>
          <div class="rb-fpv-telemetry">
            <div class="rb-fpv-telem-block"><strong data-fpv="speed">94</strong><small>KM/H</small></div>
            <div class="rb-fpv-telem-block is-alt"><strong data-fpv="alt">16</strong><small>M AGL</small></div>
          </div>
          <div class="rb-fpv-bottom">
            <div class="rb-seg rb-glass" role="group" aria-label="Playback speed">
              <button type="button" data-rb-fpv-speed="0.7" aria-pressed="false">0.7×</button>
              <button type="button" data-rb-fpv-speed="1" aria-pressed="true">1.0×</button>
              <button type="button" data-rb-fpv-speed="1.4" aria-pressed="false">1.4×</button>
            </div>
            <button type="button" class="rb-btn rb-glass" data-rb-action="fpv-pause">⏸ Pause</button>
          </div>
        </div>

        <div class="rb-toast" role="status" aria-live="polite"></div>
      </div>
    </div>`;
  }

  global.LiftoffRaceBuilder = { mount, unmount };
})(window);
