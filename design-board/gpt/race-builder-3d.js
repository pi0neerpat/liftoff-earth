'use strict';

(function (global) {
  const DEG = Math.PI / 180;
  const RAD = 180 / Math.PI;
  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));
  const lerp = (a, b, t) => a + (b - a) * t;

  // Approximate Portofino 3D coastal terrain elevation (meters above sea level)
  // Matches preview-race-terrain-3d.jpg & preview-race-terrain-topdown.jpg:
  // harbor basin in foreground-center, waterfront mid-center, headland right, steep terraced cliffs left/back.
  function terrainHeight(x, z) {
    const harborDist = Math.hypot((x - 10) / 56, (z + 6) / 48);
    const harborFlat = clamp((harborDist - 0.85) / 0.5, 0, 1);
    const leftCliff = Math.max(0, (-x - 24) * 0.52) + Math.max(0, (-x - 52) * 0.35);
    const backRidge = Math.max(0, (z - 55) * 0.34) * clamp(1.15 - Math.max(0, x - 35) / 110, 0.25, 1.15);
    const headland = 30 * Math.exp(-(((x - 78) ** 2) / 1800 + ((z - 42) ** 2) / 1900));
    const village = 8 * Math.exp(-(((x - 2) ** 2) / 2200 + ((z - 46) ** 2) / 700));
    const seaCut = clamp(1 - Math.max(0, x - 62) / 90 + Math.max(0, z - 25) / 140, 0, 1);
    const raw = (leftCliff + backRidge + headland + village) * harborFlat * seaCut;
    return clamp(raw, 0, 95);
  }

  function gateCenter(g) {
    const ground = terrainHeight(g.x, g.z);
    return { x: g.x, y: ground + g.agl, z: g.z, ground };
  }

  function catmullRom(p0, p1, p2, p3, t) {
    const t2 = t * t;
    const t3 = t2 * t;
    return {
      x: 0.5 * ((2 * p1.x) + (-p0.x + p2.x) * t + (2 * p0.x - 5 * p1.x + 4 * p2.x - p3.x) * t2 + (-p0.x + 3 * p1.x - 3 * p2.x + p3.x) * t3),
      y: 0.5 * ((2 * p1.y) + (-p0.y + p2.y) * t + (2 * p0.y - 5 * p1.y + 4 * p2.y - p3.y) * t2 + (-p0.y + 3 * p1.y - 3 * p2.y + p3.y) * t3),
      z: 0.5 * ((2 * p1.z) + (-p0.z + p2.z) * t + (2 * p0.z - 5 * p1.z + 4 * p2.z - p3.z) * t2 + (-p0.z + 3 * p1.z - 3 * p2.z + p3.z) * t3)
    };
  }

  function buildSpline(gates, isLap, stepsPerSeg = 18) {
    const n = gates.length;
    if (n < 2) return { points: [], totalLength: 0, gateCumLen: [0] };
    const centers = gates.map(gateCenter);
    const segCount = isLap ? n : n - 1;
    const points = [];
    const gateCumLen = [0];
    let totalLength = 0;

    for (let s = 0; s < segCount; s++) {
      const i0 = isLap ? (s - 1 + n) % n : Math.max(0, s - 1);
      const i1 = s % n;
      const i2 = (s + 1) % n;
      const i3 = isLap ? (s + 2) % n : Math.min(n - 1, s + 2);
      const p0 = centers[i0], p1 = centers[i1], p2 = centers[i2], p3 = centers[i3];
      for (let k = 0; k < stepsPerSeg; k++) {
        const pt = catmullRom(p0, p1, p2, p3, k / stepsPerSeg);
        if (points.length) {
          const prev = points[points.length - 1];
          totalLength += Math.hypot(pt.x - prev.x, pt.y - prev.y, pt.z - prev.z);
        }
        pt.s = totalLength;
        pt.seg = s;
        points.push(pt);
      }
      const nextPt = centers[i2];
      const prev = points[points.length - 1];
      const segEndLen = totalLength + Math.hypot(nextPt.x - prev.x, nextPt.y - prev.y, nextPt.z - prev.z);
      gateCumLen.push(segEndLen);
    }

    const endPt = isLap ? centers[0] : centers[n - 1];
    const last = points[points.length - 1];
    totalLength += Math.hypot(endPt.x - last.x, endPt.y - last.y, endPt.z - last.z);
    points.push({ x: endPt.x, y: endPt.y, z: endPt.z, s: totalLength, seg: segCount });
    return { points, totalLength, gateCumLen };
  }

  function sampleSplineAtDist(spline, dist, isLap) {
    const pts = spline.points;
    if (pts.length < 2 || spline.totalLength <= 0.001) {
      return { pos: { x: 0, y: 20, z: 0 }, dir: { x: 0, y: 0, z: 1 }, nextDir: { x: 0, y: 0, z: 1 }, frac: 0 };
    }
    let d = isLap ? ((dist % spline.totalLength) + spline.totalLength) % spline.totalLength : clamp(dist, 0, spline.totalLength);
    let lo = 0, hi = pts.length - 1;
    while (lo < hi - 1) {
      const mid = (lo + hi) >> 1;
      if (pts[mid].s <= d) lo = mid;
      else hi = mid;
    }
    const a = pts[lo], b = pts[hi];
    const span = Math.max(0.0001, b.s - a.s);
    const t = clamp((d - a.s) / span, 0, 1);
    const pos = { x: lerp(a.x, b.x, t), y: lerp(a.y, b.y, t), z: lerp(a.z, b.z, t) };

    const lookDist = Math.min(14, spline.totalLength * 0.06);
    const ahead = samplePosOnly(spline, d + lookDist, isLap);
    const farAhead = samplePosOnly(spline, d + lookDist * 2.4, isLap);
    const dir = normalize3({ x: ahead.x - pos.x, y: ahead.y - pos.y, z: ahead.z - pos.z });
    const nextDir = normalize3({ x: farAhead.x - ahead.x, y: farAhead.y - ahead.y, z: farAhead.z - ahead.z });
    return { pos, dir, nextDir, frac: d / spline.totalLength };
  }

  function samplePosOnly(spline, dist, isLap) {
    const pts = spline.points;
    let d = isLap ? ((dist % spline.totalLength) + spline.totalLength) % spline.totalLength : clamp(dist, 0, spline.totalLength);
    let lo = 0, hi = pts.length - 1;
    while (lo < hi - 1) {
      const mid = (lo + hi) >> 1;
      if (pts[mid].s <= d) lo = mid;
      else hi = mid;
    }
    const a = pts[lo], b = pts[hi];
    const t = clamp((d - a.s) / Math.max(0.0001, b.s - a.s), 0, 1);
    return { x: lerp(a.x, b.x, t), y: lerp(a.y, b.y, t), z: lerp(a.z, b.z, t) };
  }

  function normalize3(v) {
    const m = Math.hypot(v.x, v.y, v.z) || 1;
    return { x: v.x / m, y: v.y / m, z: v.z / m };
  }

  function cross3(a, b) {
    return { x: a.y * b.z - a.z * b.y, y: a.z * b.x - a.x * b.z, z: a.x * b.y - a.y * b.x };
  }

  function dot3(a, b) {
    return a.x * b.x + a.y * b.y + a.z * b.z;
  }

  // Transform a local gate point into world space using yaw (deg around Y) and pitch (deg around X)
  function gateLocalToWorld(center, yawDeg, pitchDeg, lx, ly, lz) {
    const p = pitchDeg * DEG;
    const y = yawDeg * DEG;
    const cp = Math.cos(p), sp = Math.sin(p);
    const cy = Math.cos(y), sy = Math.sin(y);
    // Pitch around local X
    const py = ly * cp - lz * sp;
    const pz = ly * sp + lz * cp;
    // Yaw around world Y
    const wx = lx * cy + pz * sy;
    const wz = -lx * sy + pz * cy;
    return { x: center.x + wx, y: center.y + py, z: center.z + wz };
  }

  function makeCameraBasis(cam) {
    const y = cam.yaw * DEG;
    const p = cam.pitch * DEG;
    const r = (cam.roll || 0) * DEG;
    const cy = Math.cos(y), sy = Math.sin(y);
    const cp = Math.cos(p), sp = Math.sin(p);
    // Forward vector (pitch > 0 looks down)
    const fwd = { x: sy * cp, y: -sp, z: cy * cp };
    let right = { x: cy, y: 0, z: -sy };
    let up = cross3(fwd, right);
    if (Math.abs(r) > 0.0001) {
      const cr = Math.cos(r), sr = Math.sin(r);
      const r2 = { x: right.x * cr + up.x * sr, y: right.y * cr + up.y * sr, z: right.z * cr + up.z * sr };
      const u2 = { x: -right.x * sr + up.x * cr, y: -right.y * sr + up.y * cr, z: -right.z * sr + up.z * cr };
      right = r2;
      up = u2;
    }
    return { pos: cam.pos, fwd, right, up, fov: cam.fov || 58 };
  }

  class RaceBuilder3D {
    constructor(opts) {
      this.viewport = opts.viewport;
      this.canvas = opts.canvas;
      this.ctx = this.canvas.getContext('2d');
      this.radarCanvas = opts.radarCanvas;
      this.radarCtx = this.radarCanvas ? this.radarCanvas.getContext('2d') : null;
      this.terrain3d = opts.terrain3d;
      this.terrainTop = opts.terrainTop;
      this.passFlash = opts.passFlash;
      this.getState = opts.getState;
      this.callbacks = opts.callbacks || {};

      this.defaultCam = { pos: { x: -10, y: 68, z: -132 }, yaw: 6, pitch: 15.5, roll: 0, fov: 56 };
      this.cam = { pos: { ...this.defaultCam.pos }, yaw: this.defaultCam.yaw, pitch: this.defaultCam.pitch, roll: 0, fov: 56 };
      this.targetCam = { pos: { ...this.defaultCam.pos }, yaw: this.defaultCam.yaw, pitch: this.defaultCam.pitch, roll: 0, fov: 56 };
      this.orbitAngle = 0.55;
      this.keys = new Set();

      this.width = 960;
      this.height = 540;
      this.dpr = Math.min(window.devicePixelRatio || 1, 2);
      this.time = 0;
      this.lastFrame = 0;
      this.rafId = 0;
      this.disposed = false;

      // Pointer & gizmo interaction state
      this.hover = null; // { kind: 'gate'|'agl'|'yaw', index }
      this.cursorWorld = null;
      this.drag = null;
      this.hitTargets = []; // populated each render pass

      // Test Fly state
      this.testFly = {
        active: false,
        paused: false,
        speedMul: 1,
        dist: 0,
        elapsed: 0,
        lap: 1,
        nextGate: 0,
        lastGatePassed: -1,
        speedKmh: 108,
        altAgl: 18,
        roll: 0,
        fov: 68,
        splitDelta: 0,
        finished: false,
        banner: '',
        bannerUntil: 0,
        dronePos: { x: 0, y: 20, z: 0 },
        droneYaw: 0,
        trail: []
      };

      this._bindEvents();
      this.resize();
      this._ro = new ResizeObserver(() => this.resize());
      this._ro.observe(this.viewport);
      this.lastFrame = performance.now();
      this._loop(this.lastFrame);
    }

    dispose() {
      this.disposed = true;
      cancelAnimationFrame(this.rafId);
      this._ro?.disconnect();
      window.removeEventListener('pointermove', this._onPointerMove);
      window.removeEventListener('pointerup', this._onPointerUp);
      window.removeEventListener('keydown', this._onKeyDown);
      window.removeEventListener('keyup', this._onKeyUp);
      this.canvas.removeEventListener('pointerdown', this._onPointerDown);
      this.canvas.removeEventListener('wheel', this._onWheel);
      this.canvas.removeEventListener('contextmenu', this._onContextMenu);
      this.canvas.removeEventListener('pointerleave', this._onPointerLeave);
    }

    resize() {
      if (this.disposed) return;
      const rect = this.viewport.getBoundingClientRect();
      this.width = Math.max(320, Math.round(rect.width));
      this.height = Math.max(200, Math.round(rect.height));
      this.dpr = Math.min(window.devicePixelRatio || 1, 2);
      this.canvas.width = Math.round(this.width * this.dpr);
      this.canvas.height = Math.round(this.height * this.dpr);
      if (this.radarCanvas) {
        const rr = this.radarCanvas.getBoundingClientRect();
        const rw = Math.max(120, Math.round(rr.width || 146));
        const rh = Math.max(80, Math.round(rr.height || 100));
        this.radarCanvas.width = Math.round(rw * this.dpr);
        this.radarCanvas.height = Math.round(rh * this.dpr);
      }
    }

    resetCamera() {
      this.targetCam = {
        pos: { ...this.defaultCam.pos },
        yaw: this.defaultCam.yaw,
        pitch: this.defaultCam.pitch,
        roll: 0,
        fov: this.defaultCam.fov
      };
    }

    focusGate(gate) {
      if (!gate) return;
      const c = gateCenter(gate);
      this.orbitAngle = (gate.yaw + 150) * DEG;
      this.targetCam = {
        pos: { x: c.x + Math.sin(this.orbitAngle) * 58, y: c.y + 22, z: c.z + Math.cos(this.orbitAngle) * 58 },
        yaw: Math.atan2(c.x - (c.x + Math.sin(this.orbitAngle) * 58), c.z - (c.z + Math.cos(this.orbitAngle) * 58)) * RAD,
        pitch: 18,
        roll: 0,
        fov: 54
      };
    }

    startTestFly() {
      const st = this.getState();
      if (!st.course || st.course.gates.length < 2) return false;
      this.testFly.active = true;
      this.testFly.paused = false;
      this.testFly.dist = 0;
      this.testFly.elapsed = 0;
      this.testFly.lap = 1;
      this.testFly.nextGate = 0;
      this.testFly.lastGatePassed = -1;
      this.testFly.finished = false;
      this.testFly.splitDelta = 0;
      this.testFly.roll = 0;
      this.testFly.fov = 70;
      this.testFly.speedKmh = 108;
      this.testFly.trail = [];
      this.testFly.banner = 'Fly through the start gate';
      this.testFly.bannerUntil = this.time + 2.4;
      this.callbacks.onFpvUpdate?.(this.getFpvHudSnapshot());
      return true;
    }

    stopTestFly() {
      if (!this.testFly.active) return;
      this.testFly.active = false;
      this.testFly.paused = false;
      this.passFlash?.classList.remove('is-active');
      this.resetCamera();
    }

    toggleTestFlyPause() {
      if (!this.testFly.active) return;
      this.testFly.paused = !this.testFly.paused;
      this.callbacks.onFpvUpdate?.(this.getFpvHudSnapshot());
    }

    setTestFlySpeed(mul) {
      this.testFly.speedMul = mul;
      this.callbacks.onFpvUpdate?.(this.getFpvHudSnapshot());
    }

    getFpvHudSnapshot() {
      const st = this.getState();
      const total = st.course?.gates.length || 0;
      return {
        active: this.testFly.active,
        paused: this.testFly.paused,
        speedMul: this.testFly.speedMul,
        isLap: st.course?.isLap ?? true,
        lap: this.testFly.lap,
        gateDisplay: Math.min(total, this.testFly.nextGate + 1),
        gateTotal: total,
        elapsed: this.testFly.elapsed,
        splitDelta: this.testFly.splitDelta,
        speedKmh: Math.round(this.testFly.speedKmh),
        altAgl: Math.max(1, Math.round(this.testFly.altAgl)),
        finished: this.testFly.finished,
        banner: this.time < this.testFly.bannerUntil ? this.testFly.banner : ''
      };
    }

    _triggerPassFlash() {
      if (!this.passFlash) return;
      this.passFlash.classList.remove('is-active');
      void this.passFlash.offsetWidth;
      this.passFlash.classList.add('is-active');
      clearTimeout(this._flashTimer);
      this._flashTimer = setTimeout(() => this.passFlash?.classList.remove('is-active'), 240);
    }

    _bindEvents() {
      this._onPointerDown = (e) => this._handlePointerDown(e);
      this._onPointerMove = (e) => this._handlePointerMove(e);
      this._onPointerUp = (e) => this._handlePointerUp(e);
      this._onWheel = (e) => this._handleWheel(e);
      this._onContextMenu = (e) => e.preventDefault();
      this._onPointerLeave = () => { this.cursorWorld = null; if (!this.drag) this.hover = null; };
      this._onKeyDown = (e) => {
        if (e.target.matches('input, textarea, select')) return;
        const k = e.key.toLowerCase();
        if (['w', 'a', 's', 'd', 'q', 'e', 'shift'].includes(k)) this.keys.add(k);
      };
      this._onKeyUp = (e) => this.keys.delete(e.key.toLowerCase());

      this.canvas.addEventListener('pointerdown', this._onPointerDown);
      this.canvas.addEventListener('wheel', this._onWheel, { passive: false });
      this.canvas.addEventListener('contextmenu', this._onContextMenu);
      this.canvas.addEventListener('pointerleave', this._onPointerLeave);
      window.addEventListener('pointermove', this._onPointerMove);
      window.addEventListener('pointerup', this._onPointerUp);
      window.addEventListener('keydown', this._onKeyDown);
      window.addEventListener('keyup', this._onKeyUp);
    }

    _canvasXY(e) {
      const r = this.canvas.getBoundingClientRect();
      return { x: e.clientX - r.left, y: e.clientY - r.top };
    }

    // Projection helpers (perspective for 3D cameras, orthographic for topdown)
    _project(worldPt, cameraMode, basis) {
      if (cameraMode === 'topdown') {
        const spanX = 445;
        const spanZ = spanX * (this.height / this.width);
        const sx = this.width * 0.43 + ((worldPt.x - 2) / spanX) * this.width;
        const sy = this.height * 0.50 - ((worldPt.z - 42) / spanZ) * this.height;
        const scale = this.width / spanX;
        return { x: sx, y: sy, depth: 120 - worldPt.y * 0.2, scale, visible: true };
      }
      const dx = worldPt.x - basis.pos.x;
      const dy = worldPt.y - basis.pos.y;
      const dz = worldPt.z - basis.pos.z;
      const cz = dx * basis.fwd.x + dy * basis.fwd.y + dz * basis.fwd.z;
      if (cz <= 1.2) return { x: 0, y: 0, depth: cz, scale: 0, visible: false };
      const cx = dx * basis.right.x + dy * basis.right.y + dz * basis.right.z;
      const cy = dx * basis.up.x + dy * basis.up.y + dz * basis.up.z;
      const f = (this.height * 0.5) / Math.tan((basis.fov * 0.5) * DEG);
      return {
        x: this.width * 0.5 + (cx / cz) * f,
        y: this.height * 0.5 - (cy / cz) * f,
        depth: cz,
        scale: f / cz,
        visible: true
      };
    }

    // Near-plane clipped 3D line segment projection (prevents popping/distortion during FPV fly-through)
    _projectSegment(wA, wB, cameraMode, basis, nearZ = 2.0) {
      if (cameraMode === 'topdown') {
        return { a: this._project(wA, cameraMode, basis), b: this._project(wB, cameraMode, basis) };
      }
      const toCam = (w) => {
        const dx = w.x - basis.pos.x, dy = w.y - basis.pos.y, dz = w.z - basis.pos.z;
        return {
          x: dx * basis.right.x + dy * basis.right.y + dz * basis.right.z,
          y: dx * basis.up.x + dy * basis.up.y + dz * basis.up.z,
          z: dx * basis.fwd.x + dy * basis.fwd.y + dz * basis.fwd.z
        };
      };
      let cA = toCam(wA);
      let cB = toCam(wB);
      if (cA.z < nearZ && cB.z < nearZ) return null;
      if (cA.z < nearZ) {
        const t = (nearZ - cA.z) / (cB.z - cA.z);
        cA = { x: lerp(cA.x, cB.x, t), y: lerp(cA.y, cB.y, t), z: nearZ };
      } else if (cB.z < nearZ) {
        const t = (nearZ - cB.z) / (cA.z - cB.z);
        cB = { x: lerp(cB.x, cA.x, t), y: lerp(cB.y, cA.y, t), z: nearZ };
      }
      const f = (this.height * 0.5) / Math.tan((basis.fov * 0.5) * DEG);
      return {
        a: { x: this.width * 0.5 + (cA.x / cA.z) * f, y: this.height * 0.5 - (cA.y / cA.z) * f, depth: cA.z, scale: f / cA.z, visible: true },
        b: { x: this.width * 0.5 + (cB.x / cB.z) * f, y: this.height * 0.5 - (cB.y / cB.z) * f, depth: cB.z, scale: f / cB.z, visible: true }
      };
    }

    _strokeWorldPath(ctx, worldPts, cameraMode, basis) {
      ctx.beginPath();
      for (let i = 0; i < worldPts.length - 1; i++) {
        const seg = this._projectSegment(worldPts[i], worldPts[i + 1], cameraMode, basis, 2.0);
        if (!seg) continue;
        ctx.moveTo(seg.a.x, seg.a.y);
        ctx.lineTo(seg.b.x, seg.b.y);
      }
      ctx.stroke();
    }

    // Raycast screen point onto a horizontal plane y = planeY (or terrain)
    _screenToWorldXZ(sx, sy, planeY = null) {
      const st = this.getState();
      if (st.cameraMode === 'topdown') {
        const spanX = 445;
        const spanZ = spanX * (this.height / this.width);
        const x = clamp(2 + ((sx - this.width * 0.43) / this.width) * spanX, -115, 115);
        const z = clamp(42 - ((sy - this.height * 0.50) / this.height) * spanZ, -75, 130);
        return { x, z, y: planeY !== null ? planeY : terrainHeight(x, z) + 18 };
      }
      const basis = makeCameraBasis(this.cam);
      const f = (this.height * 0.5) / Math.tan((basis.fov * 0.5) * DEG);
      const nx = (sx - this.width * 0.5) / f;
      const ny = (this.height * 0.5 - sy) / f;
      const ray = normalize3({
        x: basis.fwd.x + basis.right.x * nx + basis.up.x * ny,
        y: basis.fwd.y + basis.right.y * nx + basis.up.y * ny,
        z: basis.fwd.z + basis.right.z * nx + basis.up.z * ny
      });
      const targetY = planeY !== null ? planeY : 20;
      if (Math.abs(ray.y) < 0.03) {
        const dist = 140;
        return { x: clamp(basis.pos.x + ray.x * dist, -110, 110), z: clamp(basis.pos.z + ray.z * dist, -70, 130), y: targetY };
      }
      let t = (targetY - basis.pos.y) / ray.y;
      if (t < 15 || t > 360) t = 145;
      const x = clamp(basis.pos.x + ray.x * t, -110, 110);
      const z = clamp(basis.pos.z + ray.z * t, -70, 130);
      // One terrain refinement step if placing on terrain
      if (planeY === null) {
        const h = terrainHeight(x, z) + 18;
        const t2 = clamp((h - basis.pos.y) / ray.y, 24, 290);
        const x2 = clamp(basis.pos.x + ray.x * t2, -108, 108);
        const z2 = clamp(basis.pos.z + ray.z * t2, -68, 128);
        return { x: x2, z: z2, y: terrainHeight(x2, z2) + 18 };
      }
      return { x, z, y: targetY };
    }

    _hitTest(sx, sy) {
      // Test gizmo handles first (AGL & Yaw), then gate bodies front-to-back
      for (const h of this.hitTargets) {
        if (h.kind === 'agl' || h.kind === 'yaw') {
          if (Math.hypot(sx - h.x, sy - h.y) <= h.r) return h;
        }
      }
      let best = null;
      let bestD = Infinity;
      for (const h of this.hitTargets) {
        if (h.kind !== 'gate') continue;
        const d = Math.hypot(sx - h.x, sy - h.y);
        if (d <= h.r && d < bestD) {
          bestD = d;
          best = h;
        }
      }
      return best;
    }

    _handlePointerDown(e) {
      if (this.testFly.active) return;
      const st = this.getState();
      const pt = this._canvasXY(e);

      // Right-click or middle-click always looks/orbits camera
      if (e.button === 2 || e.button === 1) {
        this.drag = { mode: 'look', startX: pt.x, startY: pt.y, startYaw: this.targetCam.yaw, startPitch: this.targetCam.pitch, startOrbit: this.orbitAngle };
        this.canvas.classList.add('is-dragging');
        return;
      }

      const hit = this._hitTest(pt.x, pt.y);
      const tool = st.tool;

      if (tool === 'delete') {
        if (hit && hit.kind === 'gate') this.callbacks.onDeleteGate?.(hit.index);
        return;
      }

      if (['standard', 'start', 'dive', 'ring'].includes(tool)) {
        const w = this._screenToWorldXZ(pt.x, pt.y, null);
        this.callbacks.onPlaceGate?.({ x: Math.round(w.x), z: Math.round(w.z), type: tool });
        return;
      }

      // Select / Move mode
      if (hit) {
        if (hit.kind === 'agl') {
          const gate = st.course.gates[hit.index];
          this.drag = { mode: 'agl', index: hit.index, startY: pt.y, startAgl: gate.agl, pxPerMeter: Math.max(2.2, hit.scale || 4), mutated: false };
          this.canvas.classList.add('is-dragging');
          return;
        }
        if (hit.kind === 'yaw') {
          const gate = st.course.gates[hit.index];
          this.drag = { mode: 'yaw', index: hit.index, centerX: hit.gateX, centerY: hit.gateY, startX: pt.x, startYaw: gate.yaw, mutated: false };
          this.canvas.classList.add('is-dragging');
          return;
        }
        if (hit.kind === 'gate') {
          this.callbacks.onSelectGate?.(hit.index);
          const gate = st.course.gates[hit.index];
          const c = gateCenter(gate);
          const worldStart = this._screenToWorldXZ(pt.x, pt.y, c.y);
          this.drag = {
            mode: 'move',
            index: hit.index,
            planeY: c.y,
            offsetX: gate.x - worldStart.x,
            offsetZ: gate.z - worldStart.z,
            startX: pt.x,
            startY: pt.y,
            mutated: false
          };
          this.canvas.classList.add('is-dragging');
          return;
        }
      }

      // Empty viewport drag looks/orbits
      this.drag = { mode: 'look', startX: pt.x, startY: pt.y, startYaw: this.targetCam.yaw, startPitch: this.targetCam.pitch, startOrbit: this.orbitAngle };
      this.canvas.classList.add('is-dragging');
    }

    _handlePointerMove(e) {
      if (this.testFly.active) return;
      const st = this.getState();
      const pt = this._canvasXY(e);

      if (this.drag) {
        if (this.drag.mode === 'look') {
          const dx = pt.x - this.drag.startX;
          const dy = pt.y - this.drag.startY;
          if (st.cameraMode === 'orbit') {
            this.orbitAngle = this.drag.startOrbit - dx * 0.008;
            this.targetCam.pitch = clamp(this.drag.startPitch + dy * 0.14, 6, 42);
          } else if (st.cameraMode !== 'topdown') {
            this.targetCam.yaw = clamp(this.drag.startYaw + dx * 0.06, -14, 26);
            this.targetCam.pitch = clamp(this.drag.startPitch + dy * 0.05, 7, 26);
          }
          return;
        }
        if (this.drag.mode === 'move') {
          if (!this.drag.mutated && Math.hypot(pt.x - this.drag.startX, pt.y - this.drag.startY) < 4) return;
          if (!this.drag.mutated) {
            this.drag.mutated = true;
            this.callbacks.onBeginDragMutation?.();
          }
          const w = this._screenToWorldXZ(pt.x, pt.y, this.drag.planeY);
          this.callbacks.onUpdateGateLive?.(this.drag.index, {
            x: Math.round(clamp(w.x + this.drag.offsetX, -108, 108)),
            z: Math.round(clamp(w.z + this.drag.offsetZ, -68, 128))
          });
          return;
        }
        if (this.drag.mode === 'agl') {
          if (!this.drag.mutated) {
            this.drag.mutated = true;
            this.callbacks.onBeginDragMutation?.();
          }
          const dy = this.drag.startY - pt.y;
          const nextAgl = Math.round(clamp(this.drag.startAgl + dy / this.drag.pxPerMeter, 4, 90));
          this.callbacks.onUpdateGateLive?.(this.drag.index, { agl: nextAgl });
          return;
        }
        if (this.drag.mode === 'yaw') {
          if (!this.drag.mutated) {
            this.drag.mutated = true;
            this.callbacks.onBeginDragMutation?.();
          }
          const dx = pt.x - this.drag.startX;
          let yaw = Math.round((this.drag.startYaw + dx * 1.4 + 540) % 360 - 180);
          this.callbacks.onUpdateGateLive?.(this.drag.index, { yaw });
          return;
        }
      }

      if (e.target === this.canvas && pt.x >= 0 && pt.x <= this.width && pt.y >= 0 && pt.y <= this.height) {
        this.hover = this._hitTest(pt.x, pt.y);
        const insideHudMargin = pt.y > 60 && pt.y < this.height - 96;
        this.cursorWorld = insideHudMargin ? this._screenToWorldXZ(pt.x, pt.y, null) : null;
        if (this.cursorWorld) this.callbacks.onCursorTelemetry?.(this.cursorWorld);
      } else {
        this.cursorWorld = null;
        if (!this.drag) this.hover = null;
      }
    }

    _handlePointerUp() {
      if (!this.drag) return;
      const mutated = this.drag.mutated;
      this.drag = null;
      this.canvas.classList.remove('is-dragging');
      if (mutated) this.callbacks.onEndDragMutation?.();
    }

    _handleWheel(e) {
      if (this.testFly.active) return;
      const st = this.getState();
      if (st.selectedIndex >= 0 && st.course?.gates[st.selectedIndex]) {
        e.preventDefault();
        const delta = e.deltaY < 0 ? 2 : -2;
        this.callbacks.onNudgeSelectedAgl?.(delta);
      }
    }

    _updateCamera(dt, st) {
      if (this.testFly.active) {
        this._updateTestFly(dt, st);
        return;
      }

      const mode = st.cameraMode;
      const gates = st.course?.gates || [];
      const selGate = st.selectedIndex >= 0 ? gates[st.selectedIndex] : gates[0];

      if (mode === 'freecam') {
        const fast = this.keys.has('shift') ? 2.1 : 1.0;
        const spd = 42 * fast * dt;
        const yRad = this.targetCam.yaw * DEG;
        const fx = Math.sin(yRad), fz = Math.cos(yRad);
        const rx = Math.cos(yRad), rz = -Math.sin(yRad);
        if (this.keys.has('w')) { this.targetCam.pos.x += fx * spd; this.targetCam.pos.z += fz * spd; }
        if (this.keys.has('s')) { this.targetCam.pos.x -= fx * spd; this.targetCam.pos.z -= fz * spd; }
        if (this.keys.has('d')) { this.targetCam.pos.x += rx * spd; this.targetCam.pos.z += rz * spd; }
        if (this.keys.has('a')) { this.targetCam.pos.x -= rx * spd; this.targetCam.pos.z -= rz * spd; }
        if (this.keys.has('e')) { this.targetCam.pos.y += spd * 0.7; }
        if (this.keys.has('q')) { this.targetCam.pos.y -= spd * 0.7; }
        this.targetCam.pos.x = clamp(this.targetCam.pos.x, -52, 34);
        this.targetCam.pos.y = clamp(this.targetCam.pos.y, 44, 96);
        this.targetCam.pos.z = clamp(this.targetCam.pos.z, -162, -96);
        this.targetCam.roll = 0;
        this.targetCam.fov = 56;
      } else if (mode === 'orbit' && selGate) {
        if (!this.drag || this.drag.mode !== 'look') this.orbitAngle += dt * 0.22;
        const c = gateCenter(selGate);
        const dist = 54;
        const ox = c.x + Math.sin(this.orbitAngle) * dist;
        const oz = c.z + Math.cos(this.orbitAngle) * dist;
        const oy = c.y + 18;
        this.targetCam.pos = { x: ox, y: oy, z: oz };
        this.targetCam.yaw = Math.atan2(c.x - ox, c.z - oz) * RAD;
        this.targetCam.pitch = clamp(Math.atan2(oy - c.y, dist) * RAD, 8, 36);
        this.targetCam.roll = 0;
        this.targetCam.fov = 52;
      } else if (mode === 'fpv' && gates.length >= 2) {
        const idx = clamp(st.selectedIndex >= 0 ? st.selectedIndex : 0, 0, gates.length - 1);
        const g = gates[idx];
        const c = gateCenter(g);
        const yRad = g.yaw * DEG;
        this.targetCam.pos = { x: c.x - Math.sin(yRad) * 34, y: c.y + 4, z: c.z - Math.cos(yRad) * 34 };
        this.targetCam.yaw = g.yaw;
        this.targetCam.pitch = clamp(g.pitch * 0.25 + 4, -12, 22);
        this.targetCam.roll = Math.sin(this.time * 0.9) * 3.5;
        this.targetCam.fov = 68;
      }

      const k = 1 - Math.exp(-8 * dt);
      this.cam.pos.x = lerp(this.cam.pos.x, this.targetCam.pos.x, k);
      this.cam.pos.y = lerp(this.cam.pos.y, this.targetCam.pos.y, k);
      this.cam.pos.z = lerp(this.cam.pos.z, this.targetCam.pos.z, k);
      this.cam.yaw = lerp(this.cam.yaw, this.targetCam.yaw, k);
      this.cam.pitch = lerp(this.cam.pitch, this.targetCam.pitch, k);
      this.cam.roll = lerp(this.cam.roll, this.targetCam.roll, k);
      this.cam.fov = lerp(this.cam.fov, this.targetCam.fov, k);
    }

    _updateTestFly(dt, st) {
      const course = st.course;
      const gates = course?.gates || [];
      if (gates.length < 2) { this.stopTestFly(); return; }
      const spline = buildSpline(gates, course.isLap, 22);
      const tf = this.testFly;

      if (!tf.paused && !tf.finished) {
        const sampleNow = sampleSplineAtDist(spline, tf.dist, course.isLap);
        const turnCross = sampleNow.dir.x * sampleNow.nextDir.z - sampleNow.dir.z * sampleNow.nextDir.x;
        const diveSlope = -sampleNow.dir.y;
        const targetSpeedMps = clamp((31.5 + diveSlope * 15 - Math.abs(turnCross) * 11) * tf.speedMul, 22, 46);
        tf.speedKmh = lerp(tf.speedKmh, targetSpeedMps * 3.6, 1 - Math.exp(-6 * dt));

        const prevDist = tf.dist;
        tf.dist += targetSpeedMps * dt;
        tf.elapsed += dt;

        // Detect gate crossings along cumulative spline distances
        const cum = spline.gateCumLen;
        if (course.isLap) {
          if (tf.dist >= spline.totalLength) {
            tf.dist -= spline.totalLength;
            tf.lap += 1;
            tf.nextGate = 0;
            tf.banner = `Lap ${tf.lap - 1} complete · ${formatTimer(tf.elapsed)}`;
            tf.bannerUntil = this.time + 2.5;
            tf.splitDelta = Number((-0.38 + (tf.lap % 3) * 0.14).toFixed(2));
            this._triggerPassFlash();
          } else {
            for (let i = 1; i < cum.length - 1; i++) {
              if (prevDist < cum[i] && tf.dist >= cum[i]) {
                tf.nextGate = i;
                tf.splitDelta = Number((Math.sin(i * 1.9) * 0.42 - 0.12).toFixed(2));
                tf.banner = `Gate #${String(i + 1).padStart(2, '0')} · Clean pass`;
                tf.bannerUntil = this.time + 1.4;
                this._triggerPassFlash();
              }
            }
          }
        } else {
          for (let i = 1; i < cum.length; i++) {
            if (prevDist < cum[i] && tf.dist >= cum[i]) {
              tf.nextGate = Math.min(gates.length - 1, i);
              this._triggerPassFlash();
              if (i === cum.length - 1) {
                tf.finished = true;
                tf.banner = `Finish · ${formatTimer(tf.elapsed)}`;
                tf.bannerUntil = this.time + 8;
              } else {
                tf.splitDelta = Number((Math.cos(i * 1.6) * 0.35 - 0.1).toFixed(2));
                tf.banner = `Gate #${String(i + 1).padStart(2, '0')} · Split`;
                tf.bannerUntil = this.time + 1.4;
              }
            }
          }
          if (tf.dist >= spline.totalLength) tf.dist = spline.totalLength;
        }
      }

      const s = sampleSplineAtDist(spline, tf.dist, course.isLap);
      const turn = clamp((s.dir.x * s.nextDir.z - s.dir.z * s.nextDir.x) * 62, -26, 26);
      tf.roll = lerp(tf.roll, turn, 1 - Math.exp(-6 * dt));
      tf.fov = lerp(tf.fov, clamp(64 + (tf.speedKmh - 75) * 0.24, 62, 82), 1 - Math.exp(-4 * dt));
      tf.dronePos = s.pos;
      tf.droneYaw = Math.atan2(s.dir.x, s.dir.z) * RAD;
      tf.altAgl = Math.max(2, s.pos.y - terrainHeight(s.pos.x, s.pos.z));
      if (!tf.trail.length || Math.hypot(s.pos.x - tf.trail[tf.trail.length - 1].x, s.pos.z - tf.trail[tf.trail.length - 1].z) > 3.5) {
        tf.trail.push({ x: s.pos.x, z: s.pos.z });
        if (tf.trail.length > 26) tf.trail.shift();
      }

      this.cam.pos = { x: s.pos.x, y: s.pos.y + 0.6, z: s.pos.z };
      this.cam.yaw = tf.droneYaw;
      this.cam.pitch = clamp(-Math.asin(clamp(s.dir.y, -0.85, 0.85)) * RAD, -38, 46);
      this.cam.roll = tf.roll;
      this.cam.fov = tf.fov;

      if (!this._lastHudEmit || this.time - this._lastHudEmit > 0.065) {
        this._lastHudEmit = this.time;
        this.callbacks.onFpvUpdate?.(this.getFpvHudSnapshot());
      }
    }

    _updateBackdropTransform(st) {
      if (!this.terrain3d) return;
      if (this.testFly.active) {
        const dx = clamp((this.cam.pos.x / 110) * -2.2, -3.5, 3.5);
        const dy = clamp(((this.cam.pitch - 12) / 35) * -3.0, -3.5, 3.5);
        const rot = clamp(-this.cam.roll * 0.28, -6.5, 6.5);
        const zoom = clamp(1.06 + (this.testFly.fov - 64) * 0.004, 1.04, 1.15);
        this.terrain3d.style.transform = `translate3d(${dx.toFixed(2)}%, ${dy.toFixed(2)}%, 0) rotate(${rot.toFixed(2)}deg) scale(${zoom.toFixed(3)})`;
        return;
      }
      if (st.cameraMode === 'topdown') {
        this.terrainTop.style.transform = 'translate3d(0, 0, 0) scale(1.02)';
        return;
      }
      const dx = clamp((this.cam.yaw - this.defaultCam.yaw) * -0.18 + (this.cam.pos.x - this.defaultCam.pos.x) * -0.04, -4.2, 4.2);
      const dy = clamp((this.cam.pitch - this.defaultCam.pitch) * -0.22 + (this.cam.pos.y - this.defaultCam.pos.y) * 0.04, -3.6, 3.6);
      const zoom = st.cameraMode === 'orbit' ? 1.08 : clamp(1.02 + (this.cam.pos.z - this.defaultCam.pos.z) * 0.0016, 1.0, 1.11);
      this.terrain3d.style.transform = `translate3d(${dx.toFixed(2)}%, ${dy.toFixed(2)}%, 0) scale(${zoom.toFixed(3)})`;
    }

    _loop(now) {
      if (this.disposed) return;
      const dt = Math.min(0.05, Math.max(0.001, (now - this.lastFrame) / 1000));
      this.lastFrame = now;
      this.time += dt;

      const st = this.getState();
      this._updateCamera(dt, st);
      this._updateBackdropTransform(st);
      this._render(st);
      this._renderMiniRadar(st);

      this.rafId = requestAnimationFrame((t) => this._loop(t));
    }

    _render(st) {
      const ctx = this.ctx;
      ctx.save();
      ctx.scale(this.dpr, this.dpr);
      ctx.clearRect(0, 0, this.width, this.height);

      const mode = this.testFly.active ? 'fpv' : st.cameraMode;
      const basis = makeCameraBasis(this.cam);
      const course = st.course;
      const gates = course?.gates || [];
      this.hitTargets = [];

      // 1. Optional Terrain Reference Grid
      if (st.overlays.grid && !this.testFly.active) {
        this._drawTerrainGrid(ctx, mode, basis);
      }

      // 2. FPV Speed Lines & Horizon Pitch Ladder during Test Fly
      if (this.testFly.active) {
        this._drawFpvOverlayCanvas(ctx);
      }

      // 3. Spline Racing Line + animated directional chevrons
      const spline = buildSpline(gates, course?.isLap ?? true, 18);
      if (st.overlays.flightLine && spline.points.length >= 2) {
        this._drawRacingSpline(ctx, spline, mode, basis);
      }

      // 4. Depth-sorted 3D Gates + Drop Tethers
      const sortedIndices = gates.map((g, idx) => {
        const c = gateCenter(g);
        const p = this._project(c, mode, basis);
        return { idx, g, c, p };
      }).filter((item) => item.p.visible && item.p.depth > 2.2)
        .sort((a, b) => b.p.depth - a.p.depth);

      for (const item of sortedIndices) {
        const isSelected = !this.testFly.active && item.idx === st.selectedIndex;
        const isNextFpv = this.testFly.active && item.idx === this.testFly.nextGate;
        const isHover = !this.testFly.active && this.hover?.kind === 'gate' && this.hover.index === item.idx;

        if (st.overlays.tethers && mode !== 'topdown') {
          this._drawDropTether(ctx, item.c, isSelected, mode, basis);
        }
        this._drawGate3D(ctx, item.g, item.idx, item.c, { isSelected, isNextFpv, isHover }, mode, basis);
      }

      // 5. Transform Gizmos on Selected Gate (AGL handle + Yaw handle)
      if (!this.testFly.active && st.selectedIndex >= 0 && gates[st.selectedIndex]) {
        this._drawGizmos(ctx, gates[st.selectedIndex], st.selectedIndex, mode, basis);
      }

      // 6. Live Ghost Gate Placement Preview when in placement tool
      if (!this.testFly.active && ['standard', 'start', 'dive', 'ring'].includes(st.tool) && this.cursorWorld) {
        this._drawGhostPlacement(ctx, st, mode, basis);
      }

      // 7. World-Space Gate Tags (drawn on top of geometry for crisp legibility)
      if (!this.testFly.active && !st.hudHidden) {
        for (const item of sortedIndices) {
          this._drawGateTag(ctx, item.g, item.idx, item.c, item.idx === st.selectedIndex, mode, basis);
        }
      }

      // 8. Next-gate FPV Reticle Diamond during Test Fly
      if (this.testFly.active && gates[this.testFly.nextGate]) {
        this._drawNextGateMarker(ctx, gates[this.testFly.nextGate], this.testFly.nextGate, basis);
      }

      ctx.restore();
    }

    _drawTerrainGrid(ctx, mode, basis) {
      ctx.save();
      ctx.strokeStyle = 'rgba(92, 200, 245, 0.16)';
      ctx.lineWidth = 1;
      for (let x = -100; x <= 100; x += 25) {
        ctx.beginPath();
        let started = false;
        for (let z = -60; z <= 120; z += 15) {
          const p = this._project({ x, y: terrainHeight(x, z) + 0.5, z }, mode, basis);
          if (!p.visible) { started = false; continue; }
          if (!started) { ctx.moveTo(p.x, p.y); started = true; }
          else ctx.lineTo(p.x, p.y);
        }
        ctx.stroke();
      }
      for (let z = -60; z <= 120; z += 20) {
        ctx.beginPath();
        let started = false;
        for (let x = -100; x <= 100; x += 15) {
          const p = this._project({ x, y: terrainHeight(x, z) + 0.5, z }, mode, basis);
          if (!p.visible) { started = false; continue; }
          if (!started) { ctx.moveTo(p.x, p.y); started = true; }
          else ctx.lineTo(p.x, p.y);
        }
        ctx.stroke();
      }
      ctx.restore();
    }

    _drawRacingSpline(ctx, spline, mode, basis) {
      const pts = spline.points;

      // Draw segmented glowing line with true near-plane clipping & blue-to-orange gradient
      ctx.save();
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';
      for (let i = 0; i < pts.length - 1; i++) {
        const seg = this._projectSegment(pts[i], pts[i + 1], mode, basis, 2.6);
        if (!seg) continue;
        const a = seg.a, b = seg.b;
        const frac = i / (pts.length - 1);
        const r = Math.round(lerp(92, 255, frac));
        const g = Math.round(lerp(200, 155, frac));
        const bl = Math.round(lerp(245, 66, frac));
        const depthFade = mode === 'topdown' ? 0.94 : clamp(1.25 - a.depth / 340, 0.34, 0.96);
        const coreW = mode === 'topdown' ? 2.6 : clamp((a.scale || 2) * 0.4, 1.4, 4.2);

        // Soft outer glow
        ctx.strokeStyle = `rgba(${r}, ${g}, ${bl}, ${(0.24 * depthFade).toFixed(3)})`;
        ctx.lineWidth = coreW * 3.1;
        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
        ctx.stroke();

        // Crisp luminous core
        ctx.strokeStyle = `rgba(${r}, ${g}, ${bl}, ${(0.9 * depthFade).toFixed(3)})`;
        ctx.lineWidth = coreW;
        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
        ctx.stroke();
      }

      // Animated traveling directional chevrons along the spline
      const chevronCount = Math.max(8, Math.min(24, Math.floor(spline.totalLength / 36)));
      const phase = (this.time * 0.24) % 1;
      for (let c = 0; c < chevronCount; c++) {
        const frac = (c / chevronCount + phase) % 1;
        const idx = Math.floor(frac * (pts.length - 2));
        const seg = this._projectSegment(pts[idx], pts[idx + 1], mode, basis, 4.0);
        if (!seg) continue;
        const a = seg.a, b = seg.b;
        const ang = Math.atan2(b.y - a.y, b.x - a.x);
        const sz = mode === 'topdown' ? 6.5 : clamp((a.scale || 2) * 1.1, 4, 9.5);
        ctx.save();
        ctx.translate(a.x, a.y);
        ctx.rotate(ang);
        ctx.strokeStyle = frac > 0.65 ? 'rgba(255, 214, 148, 0.96)' : 'rgba(204, 245, 255, 0.96)';
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(-sz * 0.65, -sz * 0.55);
        ctx.lineTo(sz * 0.45, 0);
        ctx.lineTo(-sz * 0.65, sz * 0.55);
        ctx.stroke();
        ctx.restore();
      }
      ctx.restore();
    }

    _drawDropTether(ctx, c, isSelected, mode, basis) {
      const top = this._project({ x: c.x, y: c.y - 3, z: c.z }, mode, basis);
      const ground = this._project({ x: c.x, y: c.ground, z: c.z }, mode, basis);
      if (!top.visible || !ground.visible) return;

      const fade = clamp(1.2 - ground.depth / 340, 0.28, 0.95);
      ctx.save();
      // Dashed altitude drop line
      ctx.setLineDash([4, 4]);
      ctx.strokeStyle = isSelected
        ? `rgba(255, 186, 98, ${(0.88 * fade).toFixed(2)})`
        : `rgba(126, 216, 255, ${(0.58 * fade).toFixed(2)})`;
      ctx.lineWidth = isSelected ? 1.8 : 1.2;
      ctx.beginPath();
      ctx.moveTo(top.x, top.y);
      ctx.lineTo(ground.x, ground.y);
      ctx.stroke();
      ctx.setLineDash([]);

      // Ground contact ring & shadow ellipse
      const rx = clamp(ground.scale * 3.8, 4.5, 22);
      const ry = rx * 0.38;
      ctx.fillStyle = `rgba(6, 12, 20, ${(0.42 * fade).toFixed(2)})`;
      ctx.beginPath();
      ctx.ellipse(ground.x, ground.y, rx * 1.15, ry * 1.15, 0, 0, Math.PI * 2);
      ctx.fill();

      ctx.strokeStyle = isSelected
        ? `rgba(255, 165, 76, ${(0.9 * fade).toFixed(2)})`
        : `rgba(92, 200, 245, ${(0.68 * fade).toFixed(2)})`;
      ctx.lineWidth = isSelected ? 1.8 : 1.25;
      ctx.beginPath();
      ctx.ellipse(ground.x, ground.y, rx, ry, 0, 0, Math.PI * 2);
      ctx.stroke();

      ctx.fillStyle = isSelected ? '#ffd28a' : '#8eeaff';
      ctx.beginPath();
      ctx.arc(ground.x, ground.y, isSelected ? 2.8 : 2, 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();
    }

    _drawGate3D(ctx, gate, index, c, flags, mode, basis) {
      const { isSelected, isNextFpv, isHover } = flags;
      const projCenter = this._project(c, mode, basis);
      if (!projCenter.visible) return;

      const fade = mode === 'topdown' ? 1 : clamp(1.24 - projCenter.depth / 360, 0.34, 1);
      const hw = (gate.width || 10) * 0.5;
      const hh = (gate.height || 7.5) * 0.5;
      const yaw = gate.yaw || 0;
      const pitch = gate.type === 'dive' ? (gate.pitch || 64) : (gate.pitch || 0);
      const localW = (lx, ly, lz = 0) => gateLocalToWorld(c, yaw, pitch, lx, ly, lz);
      const proj = (lx, ly, lz = 0) => this._project(localW(lx, ly, lz), mode, basis);

      // Register click hit target
      const hitRadius = clamp(projCenter.scale * Math.max(hw, hh) * 1.15, 18, 64);
      this.hitTargets.push({ kind: 'gate', index, x: projCenter.x, y: projCenter.y, r: hitRadius, scale: projCenter.scale });

      const isArch = gate.type === 'start' || gate.isStart || gate.isFinish;
      const primaryCol = isSelected ? '#ffb454'
        : isNextFpv ? '#7ee3b8'
          : isArch ? '#ff9b42'
            : gate.type === 'dive' ? '#a68eff'
              : '#5cc8f5';
      const glowCol = isSelected ? 'rgba(255, 168, 72, 0.55)'
        : isNextFpv ? 'rgba(126, 227, 184, 0.58)'
          : isArch ? 'rgba(255, 155, 66, 0.45)'
            : gate.type === 'dive' ? 'rgba(166, 142, 255, 0.48)'
              : 'rgba(92, 200, 245, 0.45)';

      ctx.save();
      ctx.globalAlpha = fade;

      if (mode === 'topdown') {
        this._drawGateTopDown(ctx, gate, projCenter, primaryCol, glowCol, isSelected);
        ctx.restore();
        return;
      }

      const strokeW = clamp(projCenter.scale * 0.62, 2.2, 8.2) * (isSelected || isNextFpv ? 1.25 : 1);
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';

      if (gate.type === 'ring') {
        const segs = 22;
        const r = Math.max(hw, hh) * 0.96;
        const frontW = [], backW = [];
        for (let i = 0; i <= segs; i++) {
          const a = (i / segs) * Math.PI * 2;
          frontW.push(localW(Math.cos(a) * r, Math.sin(a) * r, 0.75));
          backW.push(localW(Math.cos(a) * r, Math.sin(a) * r, -0.75));
        }
        // Subtle 3D rear carbon ring
        ctx.strokeStyle = 'rgba(22, 30, 44, 0.78)';
        ctx.lineWidth = strokeW * 1.15;
        this._strokeWorldPath(ctx, backW, mode, basis);

        // Outer neon bloom
        ctx.strokeStyle = glowCol;
        ctx.lineWidth = strokeW * 2.5;
        this._strokeWorldPath(ctx, frontW, mode, basis);

        // Dual-tone cyan-to-amber speed ring segments with near-plane clipping
        for (let i = 0; i < segs; i++) {
          const seg = this._projectSegment(frontW[i], frontW[i + 1], mode, basis, 2.0);
          if (!seg) continue;
          const t = (Math.sin((i / segs) * Math.PI * 2) + 1) * 0.5;
          ctx.strokeStyle = isSelected ? '#ffd28a' : isNextFpv ? '#7ee3b8' : (t > 0.5 ? '#ff9b42' : '#5cc8f5');
          ctx.lineWidth = strokeW;
          ctx.beginPath();
          ctx.moveTo(seg.a.x, seg.a.y);
          ctx.lineTo(seg.b.x, seg.b.y);
          ctx.stroke();
        }
      } else if (gate.type === 'dive') {
        const segs = 8;
        const r = hw * 1.12;
        const outerW = [], innerW = [], lowerW = [];
        for (let i = 0; i <= segs; i++) {
          const a = (i / segs) * Math.PI * 2 + Math.PI / 8;
          outerW.push(localW(Math.cos(a) * r, Math.sin(a) * r, 0.8));
          lowerW.push(localW(Math.cos(a) * r, Math.sin(a) * r, -0.8));
          innerW.push(localW(Math.cos(a) * r * 0.7, Math.sin(a) * r * 0.7, 0.8));
        }
        ctx.strokeStyle = 'rgba(22, 26, 46, 0.82)';
        ctx.lineWidth = strokeW * 1.25;
        this._strokeWorldPath(ctx, lowerW, mode, basis);

        ctx.strokeStyle = glowCol;
        ctx.lineWidth = strokeW * 2.6;
        this._strokeWorldPath(ctx, outerW, mode, basis);

        ctx.strokeStyle = primaryCol;
        ctx.lineWidth = strokeW;
        this._strokeWorldPath(ctx, outerW, mode, basis);

        ctx.strokeStyle = 'rgba(224, 245, 255, 0.84)';
        ctx.lineWidth = Math.max(1.3, strokeW * 0.45);
        this._strokeWorldPath(ctx, innerW, mode, basis);

        // Subtle downward dive indicator arrow below the halo
        const diveA = { x: c.x, y: c.y - 1.5, z: c.z };
        const diveB = { x: c.x, y: c.y - 8.5, z: c.z };
        const dSeg = this._projectSegment(diveA, diveB, mode, basis, 2.0);
        if (dSeg) {
          ctx.strokeStyle = 'rgba(216, 200, 255, 0.82)';
          ctx.lineWidth = Math.max(1.5, strokeW * 0.42);
          ctx.beginPath();
          ctx.moveTo(dSeg.a.x, dSeg.a.y);
          ctx.lineTo(dSeg.b.x, dSeg.b.y);
          ctx.moveTo(dSeg.b.x - 4, dSeg.b.y - 4);
          ctx.lineTo(dSeg.b.x, dSeg.b.y);
          ctx.lineTo(dSeg.b.x + 4, dSeg.b.y - 4);
          ctx.stroke();
        }
      } else if (gate.type === 'start') {
        // Double-pylon 3D Start / Finish Arch with extruded depth + checkered top banner
        const fPts = [localW(-hw, -hh * 1.15, 0.85), localW(-hw * 0.92, hh, 0.85), localW(hw * 0.92, hh, 0.85), localW(hw, -hh * 1.15, 0.85)];
        const bPts = [localW(-hw, -hh * 1.15, -0.85), localW(-hw * 0.92, hh, -0.85), localW(hw * 0.92, hh, -0.85), localW(hw, -hh * 1.15, -0.85)];

        // Back extruded carbon arch + corner depth struts
        ctx.strokeStyle = 'rgba(18, 22, 32, 0.88)';
        ctx.lineWidth = strokeW * 1.25;
        this._strokeWorldPath(ctx, bPts, mode, basis);
        for (let i = 0; i < 4; i++) this._strokeWorldPath(ctx, [fPts[i], bPts[i]], mode, basis);

        // Luminous arch glow
        ctx.strokeStyle = isNextFpv ? 'rgba(126, 227, 184, 0.55)' : 'rgba(255, 155, 66, 0.48)';
        ctx.lineWidth = strokeW * 2.8;
        this._strokeWorldPath(ctx, fPts, mode, basis);

        // Dark carbon anodized front chassis
        ctx.strokeStyle = '#1b2230';
        ctx.lineWidth = strokeW * 1.55;
        this._strokeWorldPath(ctx, fPts, mode, basis);

        // Glowing gold-amber outer LED strip
        ctx.strokeStyle = isSelected ? '#ffe2a6' : isNextFpv ? '#7ee3b8' : '#ff9b42';
        ctx.lineWidth = strokeW * 0.85;
        this._strokeWorldPath(ctx, fPts, mode, basis);

        // Top checkered racing stripe band
        const tl = proj(-hw * 0.92, hh, 0.85);
        const tr = proj(hw * 0.92, hh, 0.85);
        const tl2 = proj(-hw * 0.74, hh * 0.72, 0.85);
        const tr2 = proj(hw * 0.74, hh * 0.72, 0.85);
        if (tl.visible && tr.visible && tl2.visible && tr2.visible && tl.depth > 3.5 && tr.depth > 3.5) {
          const checks = 6;
          for (let i = 0; i < checks; i++) {
            const t0 = i / checks, t1 = (i + 1) / checks;
            const a = { x: lerp(tl.x, tr.x, t0), y: lerp(tl.y, tr.y, t0) };
            const b = { x: lerp(tl.x, tr.x, t1), y: lerp(tl.y, tr.y, t1) };
            const c2 = { x: lerp(tl2.x, tr2.x, t1), y: lerp(tl2.y, tr2.y, t1) };
            const d2 = { x: lerp(tl2.x, tr2.x, t0), y: lerp(tl2.y, tr2.y, t0) };
            ctx.fillStyle = i % 2 === 0 ? 'rgba(255, 244, 224, 0.94)' : 'rgba(20, 24, 34, 0.94)';
            ctx.beginPath();
            ctx.moveTo(a.x, a.y); ctx.lineTo(b.x, b.y); ctx.lineTo(c2.x, c2.y); ctx.lineTo(d2.x, d2.y);
            ctx.closePath();
            ctx.fill();
          }
        }
      } else {
        // Standard FPV Air Gate — extruded 3D carbon trapezoid frame + glowing cyan LED + inner chevron
        const chamfer = 0.86;
        const frontW = [
          localW(-hw, -hh, 0.75), localW(-hw * chamfer, hh, 0.75),
          localW(hw * chamfer, hh, 0.75), localW(hw, -hh, 0.75), localW(-hw, -hh, 0.75)
        ];
        const backW = [
          localW(-hw, -hh, -0.75), localW(-hw * chamfer, hh, -0.75),
          localW(hw * chamfer, hh, -0.75), localW(hw, -hh, -0.75), localW(-hw, -hh, -0.75)
        ];

        // Rear 3D frame & corner struts
        ctx.strokeStyle = 'rgba(18, 26, 38, 0.82)';
        ctx.lineWidth = strokeW * 1.1;
        this._strokeWorldPath(ctx, backW, mode, basis);
        for (let i = 0; i < 4; i++) this._strokeWorldPath(ctx, [frontW[i], backW[i]], mode, basis);

        // Outer neon bloom
        ctx.strokeStyle = glowCol;
        ctx.lineWidth = strokeW * 2.5;
        this._strokeWorldPath(ctx, frontW, mode, basis);

        // Dark metal chassis
        ctx.strokeStyle = '#182232';
        ctx.lineWidth = strokeW * 1.4;
        this._strokeWorldPath(ctx, frontW, mode, basis);

        // Bright anodized LED tube
        ctx.strokeStyle = isHover ? '#ffffff' : primaryCol;
        ctx.lineWidth = strokeW * 0.78;
        this._strokeWorldPath(ctx, frontW, mode, basis);

        // Corner accent nodes
        ctx.fillStyle = isSelected ? '#ffe5b4' : isNextFpv ? '#c9ffe6' : '#dff7ff';
        for (let i = 0; i < 4; i++) {
          const cp = this._project(frontW[i], mode, basis);
          if (!cp.visible || cp.depth < 3) continue;
          ctx.beginPath();
          ctx.arc(cp.x, cp.y, Math.max(2, strokeW * 0.42), 0, Math.PI * 2);
          ctx.fill();
        }
      }

      // Subtle forward direction arrow sticking through gate center (builder mode only)
      if (!this.testFly.active) {
        const fSeg = this._projectSegment(c, localW(0, 0, 5.2), mode, basis, 2.0);
        if (fSeg) {
          ctx.strokeStyle = isSelected ? 'rgba(255, 224, 160, 0.88)' : 'rgba(180, 236, 255, 0.56)';
          ctx.lineWidth = Math.max(1.2, strokeW * 0.35);
          ctx.beginPath();
          ctx.moveTo(fSeg.a.x, fSeg.a.y);
          ctx.lineTo(fSeg.b.x, fSeg.b.y);
          ctx.stroke();
        }
      }

      ctx.restore();
    }

    _drawGateTopDown(ctx, gate, p, primaryCol, glowCol, isSelected) {
      const yRad = (gate.yaw || 0) * DEG;
      const halfSpan = clamp((gate.width || 10) * 1.65, 13, 28);
      const rx = Math.cos(yRad) * halfSpan;
      const ry = Math.sin(yRad) * halfSpan;
      const fx = Math.sin(yRad) * 14;
      const fy = -Math.cos(yRad) * 14;

      // Halo glow
      ctx.strokeStyle = glowCol;
      ctx.lineWidth = isSelected ? 10 : 7;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(p.x - rx, p.y - ry);
      ctx.lineTo(p.x + rx, p.y + ry);
      ctx.stroke();

      // Gate bar or circle for dive/ring
      if (gate.type === 'dive' || gate.type === 'ring') {
        ctx.strokeStyle = primaryCol;
        ctx.lineWidth = isSelected ? 3.2 : 2.4;
        ctx.beginPath();
        ctx.arc(p.x, p.y, halfSpan * 0.62, 0, Math.PI * 2);
        ctx.stroke();
      } else {
        ctx.strokeStyle = primaryCol;
        ctx.lineWidth = isSelected ? 4.2 : 3.2;
        ctx.beginPath();
        ctx.moveTo(p.x - rx, p.y - ry);
        ctx.lineTo(p.x + rx, p.y + ry);
        ctx.stroke();
      }

      // Forward arrow
      ctx.strokeStyle = '#ffffff';
      ctx.lineWidth = 1.8;
      ctx.beginPath();
      ctx.moveTo(p.x, p.y);
      ctx.lineTo(p.x + fx, p.y + fy);
      ctx.stroke();
    }

    _drawGizmos(ctx, gate, index, mode, basis) {
      const c = gateCenter(gate);
      const pCenter = this._project(c, mode, basis);
      if (!pCenter.visible) return;

      ctx.save();
      // 1. Vertical AGL Altitude Handle (in 3D modes)
      if (mode !== 'topdown') {
        const handleTopWorld = { x: c.x, y: c.y + (gate.height || 7.5) * 0.5 + 8, z: c.z };
        const pTop = this._project(handleTopWorld, mode, basis);
        if (pTop.visible) {
          const isHoverAgl = this.hover?.kind === 'agl' || this.drag?.mode === 'agl';
          ctx.strokeStyle = isHoverAgl ? '#ffe1a8' : '#ff9b42';
          ctx.lineWidth = isHoverAgl ? 3 : 2.2;
          ctx.beginPath();
          ctx.moveTo(pCenter.x, pCenter.y);
          ctx.lineTo(pTop.x, pTop.y);
          ctx.stroke();

          // Draggable glowing altitude orb
          ctx.fillStyle = isHoverAgl ? '#ffe1a8' : '#ff9b42';
          ctx.beginPath();
          ctx.arc(pTop.x, pTop.y, isHoverAgl ? 8 : 6.5, 0, Math.PI * 2);
          ctx.fill();
          ctx.strokeStyle = '#18100a';
          ctx.lineWidth = 1.8;
          ctx.stroke();

          // Up/Down micro arrows + gate index inside selected altitude pill
          const role = gate.isStart && gate.isFinish ? ' S/F' : gate.isStart ? ' START' : gate.isFinish ? ' FIN' : '';
          const tag = `#${String(index + 1).padStart(2, '0')}${role} · ↕ ${Math.round(gate.agl)}m AGL`;
          this._drawMiniPill(ctx, pTop.x, pTop.y - 16, tag, '#ffd28a', 'rgba(28, 18, 10, 0.92)', '#ff9b42');
          this.hitTargets.push({ kind: 'agl', index, x: pTop.x, y: pTop.y, r: 15, scale: pCenter.scale });
        }
      }

      // 2. Yaw Rotation Handle sticking forward from gate
      const yawWorld = gateLocalToWorld(c, gate.yaw || 0, 0, 0, 0, 12);
      const pYaw = this._project(yawWorld, mode, basis);
      if (pYaw.visible) {
        const isHoverYaw = this.hover?.kind === 'yaw' || this.drag?.mode === 'yaw';
        ctx.setLineDash([3, 3]);
        ctx.strokeStyle = isHoverYaw ? '#dff7ff' : '#5cc8f5';
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(pCenter.x, pCenter.y);
        ctx.lineTo(pYaw.x, pYaw.y);
        ctx.stroke();
        ctx.setLineDash([]);

        ctx.fillStyle = isHoverYaw ? '#ffffff' : '#5cc8f5';
        ctx.beginPath();
        ctx.arc(pYaw.x, pYaw.y, isHoverYaw ? 7.5 : 6, 0, Math.PI * 2);
        ctx.fill();
        ctx.strokeStyle = '#0c1824';
        ctx.lineWidth = 1.6;
        ctx.stroke();

        if (this.drag?.mode === 'yaw' || isHoverYaw) {
          this._drawMiniPill(ctx, pYaw.x, pYaw.y + 18, `↻ ${Math.round(gate.yaw)}°`, '#9be7ff', 'rgba(12, 24, 38, 0.9)');
        }
        this.hitTargets.push({ kind: 'yaw', index, x: pYaw.x, y: pYaw.y, r: 14, gateX: pCenter.x, gateY: pCenter.y });
      }
      ctx.restore();
    }

    _drawGhostPlacement(ctx, st, mode, basis) {
      const w = this.cursorWorld;
      const ghost = {
        x: w.x,
        z: w.z,
        agl: st.tool === 'dive' ? 32 : 18,
        yaw: 0,
        pitch: st.tool === 'dive' ? 82 : 0,
        width: 10,
        height: 7.5,
        type: st.tool
      };
      const gates = st.course?.gates || [];
      if (gates.length > 0) {
        const prev = gates[gates.length - 1];
        ghost.yaw = Math.round(Math.atan2(ghost.x - prev.x, ghost.z - prev.z) * RAD);
        const pPrev = this._project(gateCenter(prev), mode, basis);
        const pGhost = this._project(gateCenter(ghost), mode, basis);
        if (pPrev.visible && pGhost.visible) {
          ctx.save();
          ctx.setLineDash([6, 5]);
          ctx.strokeStyle = 'rgba(126, 232, 255, 0.65)';
          ctx.lineWidth = 2;
          ctx.beginPath();
          ctx.moveTo(pPrev.x, pPrev.y);
          ctx.lineTo(pGhost.x, pGhost.y);
          ctx.stroke();
          ctx.restore();
        }
      }
      const c = gateCenter(ghost);
      ctx.save();
      ctx.globalAlpha = 0.62;
      if (st.overlays.tethers && mode !== 'topdown') this._drawDropTether(ctx, c, false, mode, basis);
      this._drawGate3D(ctx, ghost, -1, c, { isSelected: false, isNextFpv: false, isHover: true }, mode, basis);
      const p = this._project(c, mode, basis);
      if (p.visible) this._drawMiniPill(ctx, p.x, p.y - 24, `+ Place ${ghost.type.toUpperCase()} · ${ghost.agl}m`, '#dff7ff', 'rgba(14, 24, 38, 0.88)');
      ctx.restore();
    }

    _drawGateTag(ctx, gate, index, c, isSelected, mode, basis) {
      const topOffset = mode === 'topdown' ? 0 : (gate.height || 7.5) * 0.5 + 3.2;
      const p = this._project({ x: c.x, y: c.y + topOffset, z: c.z }, mode, basis);
      if (!p.visible) return;
      if (isSelected && mode !== 'topdown') return; // AGL gizmo pill already highlights selected gate cleanly
      const num = `#${String(index + 1).padStart(2, '0')}`;
      const role = gate.isStart && gate.isFinish ? ' S/F' : gate.isStart ? ' START' : gate.isFinish ? ' FIN' : '';
      const label = `${num}${role} · ${Math.round(gate.agl)}m`;
      const yOffset = mode === 'topdown' ? -18 : -10;
      const fg = gate.isStart || gate.isFinish ? '#ffd28a' : '#dff5ff';
      const bg = isSelected ? 'rgba(66, 40, 18, 0.92)' : 'rgba(12, 17, 27, 0.82)';
      this._drawMiniPill(ctx, p.x, p.y + yOffset, label, fg, bg, isSelected ? '#ff9b42' : 'rgba(92, 200, 245, 0.42)');
    }

    _drawMiniPill(ctx, x, y, text, color, bg, border = 'rgba(255, 190, 115, 0.55)') {
      ctx.save();
      ctx.font = '700 10.5px "SF Mono", Consolas, monospace';
      const tw = ctx.measureText(text).width;
      const pw = tw + 12;
      const ph = 18;
      const rx = x - pw * 0.5;
      const ry = y - ph * 0.5;
      ctx.fillStyle = bg;
      ctx.strokeStyle = border;
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.roundRect(rx, ry, pw, ph, 9);
      ctx.fill();
      ctx.stroke();
      ctx.fillStyle = color;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillText(text, x, y + 0.5);
      ctx.restore();
    }

    _drawFpvOverlayCanvas(ctx) {
      const cx = this.width * 0.5;
      const cy = this.height * 0.5;
      ctx.save();
      // Subtle FPV artificial horizon & center crosshair
      ctx.translate(cx, cy);
      ctx.rotate(-this.cam.roll * DEG * 0.85);
      const pitchPx = clamp(this.cam.pitch * 2.2, -50, 50);
      ctx.strokeStyle = 'rgba(204, 244, 255, 0.36)';
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.moveTo(-64, pitchPx); ctx.lineTo(-24, pitchPx);
      ctx.moveTo(24, pitchPx); ctx.lineTo(64, pitchPx);
      ctx.stroke();
      ctx.restore();

      // Center FPV reticle
      ctx.save();
      ctx.strokeStyle = 'rgba(255, 210, 138, 0.62)';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.moveTo(cx - 10, cy); ctx.lineTo(cx - 3, cy);
      ctx.moveTo(cx + 3, cy); ctx.lineTo(cx + 10, cy);
      ctx.moveTo(cx, cy - 8); ctx.lineTo(cx, cy - 3);
      ctx.stroke();

      // Subtle peripheral speed streaks proportional to speed
      const intensity = clamp((this.testFly.speedKmh - 70) / 70, 0.15, 0.85);
      ctx.strokeStyle = `rgba(174, 232, 255, ${(0.22 * intensity).toFixed(2)})`;
      ctx.lineWidth = 1.2;
      for (let i = 0; i < 12; i++) {
        const a = (i / 12) * Math.PI * 2 + Math.sin(this.time * 2 + i) * 0.04;
        const r0 = Math.min(this.width, this.height) * (0.42 + ((this.time * 1.4 + i * 0.17) % 0.18));
        const r1 = r0 + 26 * intensity;
        ctx.beginPath();
        ctx.moveTo(cx + Math.cos(a) * r0, cy + Math.sin(a) * r0);
        ctx.lineTo(cx + Math.cos(a) * r1, cy + Math.sin(a) * r1);
        ctx.stroke();
      }
      ctx.restore();
    }

    _drawNextGateMarker(ctx, gate, index, basis) {
      const c = gateCenter(gate);
      const distM = Math.round(Math.hypot(c.x - basis.pos.x, c.y - basis.pos.y, c.z - basis.pos.z));
      const p = this._project(c, 'fpv', basis);
      const pad = 28;
      let sx = p.x, sy = p.y;
      const offscreen = !p.visible || sx < pad || sx > this.width - pad || sy < pad || sy > this.height - pad;
      if (offscreen) {
        const cx = this.width * 0.5, cy = this.height * 0.5;
        let dx = p.visible ? sx - cx : cx - sx;
        let dy = p.visible ? sy - cy : cy - sy;
        const m = Math.hypot(dx, dy) || 1;
        dx /= m; dy /= m;
        const edge = Math.min((cx - pad) / Math.max(0.01, Math.abs(dx)), (cy - pad) / Math.max(0.01, Math.abs(dy)));
        sx = cx + dx * edge;
        sy = cy + dy * edge;
      }
      ctx.save();
      ctx.translate(sx, sy);
      ctx.rotate(Math.PI / 4);
      ctx.strokeStyle = '#7ee3b8';
      ctx.lineWidth = 2;
      ctx.strokeRect(-6, -6, 12, 12);
      ctx.restore();
      this._drawMiniPill(ctx, sx, sy - 16, `NEXT #${String(index + 1).padStart(2, '0')} · ${distM}m`, '#8df0c4', 'rgba(10, 22, 28, 0.88)', 'rgba(126, 227, 184, 0.65)');
    }

    _renderMiniRadar(st) {
      if (!this.radarCtx || !this.radarCanvas) return;
      const ctx = this.radarCtx;
      const w = this.radarCanvas.width / this.dpr;
      const h = this.radarCanvas.height / this.dpr;
      ctx.save();
      ctx.scale(this.dpr, this.dpr);
      ctx.clearRect(0, 0, w, h);

      const mapX = (x) => w * 0.5 + ((x - 2) / 185) * w;
      const mapY = (z) => h * 0.52 - ((z - 32) / 160) * h;
      const course = st.course;
      const gates = course?.gates || [];

      // Spline track silhouette
      const spline = buildSpline(gates, course?.isLap ?? true, 12);
      if (spline.points.length >= 2) {
        ctx.strokeStyle = 'rgba(92, 200, 245, 0.85)';
        ctx.lineWidth = 2;
        ctx.beginPath();
        spline.points.forEach((pt, i) => {
          const rx = mapX(pt.x), ry = mapY(pt.z);
          if (i === 0) ctx.moveTo(rx, ry);
          else ctx.lineTo(rx, ry);
        });
        ctx.stroke();
      }

      // Gate dots
      gates.forEach((g, i) => {
        const rx = mapX(g.x), ry = mapY(g.z);
        const sel = i === st.selectedIndex;
        ctx.fillStyle = sel ? '#ffd28a' : (g.isStart || g.isFinish) ? '#ff9b42' : '#8eeaff';
        ctx.beginPath();
        ctx.arc(rx, ry, sel ? 4.2 : 2.8, 0, Math.PI * 2);
        ctx.fill();
        if (sel) {
          ctx.strokeStyle = 'rgba(255, 190, 115, 0.75)';
          ctx.lineWidth = 1.5;
          ctx.beginPath();
          ctx.arc(rx, ry, 7, 0, Math.PI * 2);
          ctx.stroke();
        }
      });

      // Live drone trail & arrow in Test Fly OR camera frustum wedge in Builder
      if (this.testFly.active) {
        if (this.testFly.trail.length >= 2) {
          ctx.strokeStyle = 'rgba(255, 190, 115, 0.72)';
          ctx.lineWidth = 2.2;
          ctx.beginPath();
          this.testFly.trail.forEach((pt, i) => {
            const tx = mapX(pt.x), ty = mapY(pt.z);
            if (i === 0) ctx.moveTo(tx, ty);
            else ctx.lineTo(tx, ty);
          });
          ctx.stroke();
        }
        const dx = mapX(this.testFly.dronePos.x);
        const dy = mapY(this.testFly.dronePos.z);
        ctx.save();
        ctx.translate(dx, dy);
        ctx.rotate(this.testFly.droneYaw * DEG);
        ctx.fillStyle = '#ff9b42';
        ctx.strokeStyle = '#ffffff';
        ctx.lineWidth = 1.2;
        ctx.beginPath();
        ctx.moveTo(0, -6);
        ctx.lineTo(4.5, 5);
        ctx.lineTo(0, 2.5);
        ctx.lineTo(-4.5, 5);
        ctx.closePath();
        ctx.fill();
        ctx.stroke();
        ctx.restore();
      } else {
        const cx = clamp(mapX(this.cam.pos.x), 8, w - 8);
        const cy = clamp(mapY(this.cam.pos.z), 8, h - 8);
        ctx.save();
        ctx.translate(cx, cy);
        ctx.rotate(this.cam.yaw * DEG);
        ctx.fillStyle = 'rgba(255, 188, 108, 0.24)';
        ctx.beginPath();
        ctx.moveTo(0, 0);
        ctx.lineTo(-10, -18);
        ctx.lineTo(10, -18);
        ctx.closePath();
        ctx.fill();
        ctx.fillStyle = '#ffd28a';
        ctx.beginPath();
        ctx.arc(0, 0, 2.5, 0, Math.PI * 2);
        ctx.fill();
        ctx.restore();
      }
      ctx.restore();
    }

    _traceLoop(ctx, pts) {
      ctx.beginPath();
      let started = false;
      for (const p of pts) {
        if (!p.visible) continue;
        if (!started) { ctx.moveTo(p.x, p.y); started = true; }
        else ctx.lineTo(p.x, p.y);
      }
    }
  }

  function formatTimer(sec) {
    const s = Math.max(0, sec);
    const m = Math.floor(s / 60);
    const r = s - m * 60;
    return `${String(m).padStart(2, '0')}:${r.toFixed(2).padStart(5, '0')}`;
  }

  function computeCourseMetrics(course) {
    const gates = course?.gates || [];
    const spline = buildSpline(gates, course?.isLap ?? true, 16);
    const lengthM = Math.round(spline.totalLength);
    const estSec = gates.length >= 2 ? Math.max(4, Math.round(lengthM / 25.5)) : 0;
    const warnings = [];
    const gateWarnings = new Set();

    if (gates.length < 2) {
      warnings.push('Add at least 2 gates to validate course.');
    }
    for (let i = 0; i < gates.length; i++) {
      if (gates[i].agl < 6) {
        gateWarnings.add(i);
        warnings.push(`Gate #${i + 1} is low (${Math.round(gates[i].agl)}m AGL).`);
      }
      const nextIdx = (i + 1) % gates.length;
      if (!course.isLap && nextIdx === 0) continue;
      if (gates.length >= 2) {
        const d = Math.hypot(gates[nextIdx].x - gates[i].x, gates[nextIdx].z - gates[i].z);
        if (d < 16) {
          gateWarnings.add(i);
          gateWarnings.add(nextIdx);
          warnings.push(`Gates #${i + 1} & #${nextIdx + 1} are very close (${Math.round(d)}m).`);
        }
      }
    }
    return { lengthM, estSec, warnings, gateWarnings, ready: gates.length >= 2 };
  }

  function autoAlignGates(course) {
    const gates = course.gates;
    const n = gates.length;
    if (n < 2) return;
    for (let i = 0; i < n; i++) {
      const prev = gates[course.isLap ? (i - 1 + n) % n : Math.max(0, i - 1)];
      const next = gates[course.isLap ? (i + 1) % n : Math.min(n - 1, i + 1)];
      const dx = next.x - prev.x;
      const dz = next.z - prev.z;
      if (Math.hypot(dx, dz) > 1) {
        gates[i].yaw = Math.round(Math.atan2(dx, dz) * RAD);
      }
      if (gates[i].type !== 'dive') {
        gates[i].pitch = 0;
      }
    }
  }

  global.LiftoffRace3D = {
    RaceBuilder3D,
    terrainHeight,
    computeCourseMetrics,
    autoAlignGates,
    formatTimer
  };
})(window);
