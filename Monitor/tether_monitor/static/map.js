// Top-down map of the sky island: Unity world metres, x to the right, z forward (up on screen).
import { cssVar } from "./charts.js";

// ---------------------------------------------------------------------------------------------
// All map geometry lives here. Zone positions are PLACEHOLDERS: Tasks 12/13 decide the real
// layout; update these numbers to match the Unity scene (world metres, play area centred at 0,0).
// ---------------------------------------------------------------------------------------------
export const MAP_CONFIG = {
  viewHalfSize: 3.0,                    // metres from the map centre to its edge
  playArea: { halfX: 1.0, halfZ: 1.0 }, // the 2 x 2 m tracked play area
  island: [                             // outline, smoothed when drawn
    [-0.2, 2.6], [0.9, 2.75], [1.9, 2.2], [2.35, 1.2], [2.75, 0.3], [2.45, -0.9], [2.65, -1.7],
    [1.7, -2.5], [0.5, -2.35], [-0.6, -2.75], [-1.8, -2.25], [-2.45, -1.2], [-2.7, 0.1],
    [-2.25, 1.15], [-2.5, 2.0], [-1.3, 2.45],
  ],
  zones: [
    { n: 1, label: "Manipulation", x: 0.0, z: 0.7, r: 0.42 },
    { n: 2, label: "Navigation", x: -0.6, z: -0.45, r: 0.42 },
    { n: 3, label: "Collaboration", x: 0.6, z: -0.45, r: 0.42 },
  ],
  trailSeconds: 8,       // faded path behind the participant
  gazeRayMax: 2.5,       // ray length (m, on the ground plane) when the gaze hits nothing
  staleAfterS: 2,        // grey out the participant when no sample arrives for this long
};

function forwardFromQuat(r) {
  // rotate (0, 0, 1) by quaternion (x, y, z, w); returns the ground-plane components
  const [x, y, z, w] = r;
  return [2 * (x * z + w * y), 1 - 2 * (x * x + y * y)];
}

export class IslandMap {
  constructor(canvas, cfg = MAP_CONFIG) {
    this.canvas = canvas;
    this.ctx = canvas.getContext("2d");
    this.cfg = cfg;
    this.sample = null;
    this.seenAt = 0;
    this.inputMode = null;
    this.trail = [];
    // view: zoom (1 = whole island), pan offset in world metres, optional follow-the-participant
    this.zoom = 1;
    this.pan = [0, 0];
    this.follow = false;
    this.layers = { trail: true, gaze: true, hands: true, controllers: true, zones: true, grid: true };
    this.hover = null;      // canvas px of the pointer
    this.onView = null;     // callback when zoom/pan/follow changes
    new ResizeObserver(() => { this.resize(); this.draw(); }).observe(canvas);
    this.resize();
    this._bindPointer();
  }

  _bindPointer() {
    const c = this.canvas;
    let drag = null;
    c.addEventListener("wheel", (e) => {
      e.preventDefault();
      const before = this._toWorld(e.offsetX, e.offsetY);
      this.zoom = Math.min(6, Math.max(0.6, this.zoom * Math.exp(-e.deltaY * 0.0015)));
      if (!this.follow) { // keep the point under the cursor still
        const after = this._toWorld(e.offsetX, e.offsetY);
        this.pan = [this.pan[0] + before[0] - after[0], this.pan[1] + before[1] - after[1]];
      }
      this.onView?.();
    }, { passive: false });
    c.addEventListener("pointerdown", (e) => {
      drag = { x: e.clientX, y: e.clientY, pan: [...this.pan] };
      c.setPointerCapture(e.pointerId);
      c.classList.add("dragging");
    });
    c.addEventListener("pointermove", (e) => {
      this.hover = [e.offsetX, e.offsetY];
      if (!drag) return;
      const { s } = this._xf();
      const dx = (e.clientX - drag.x) / s, dz = (e.clientY - drag.y) / s;
      if (Math.abs(dx) + Math.abs(dz) > 0.02 && this.follow) { this.follow = false; this.onView?.(); }
      if (!this.follow) this.pan = [drag.pan[0] - dx, drag.pan[1] + dz];
    });
    const end = () => { drag = null; c.classList.remove("dragging"); };
    c.addEventListener("pointerup", end);
    c.addEventListener("pointercancel", end);
    c.addEventListener("pointerleave", () => { this.hover = null; });
    c.addEventListener("dblclick", () => this.resetView());
  }

  resetView() { this.zoom = 1; this.pan = [0, 0]; this.follow = false; this.onView?.(); }

  setFollow(on) { this.follow = on; if (on && this.zoom < 1.6) this.zoom = 1.8; this.onView?.(); }

  zoomBy(f) { this.zoom = Math.min(6, Math.max(0.6, this.zoom * f)); this.onView?.(); }

  _center() {
    const p = this.sample?.head?.p;
    return this.follow && p ? [p[0], p[2]] : this.pan;
  }

  _toWorld(px, py) {
    const { s } = this._xf();
    const [cx0, cz0] = this._center();
    return [cx0 + (px - this.w / 2) / s, cz0 - (py - this.h / 2) / s];
  }

  resize() {
    const dpr = window.devicePixelRatio || 1;
    const r = this.canvas.getBoundingClientRect();
    this.w = r.width; this.h = r.height;
    this.canvas.width = Math.max(1, Math.round(r.width * dpr));
    this.canvas.height = Math.max(1, Math.round(r.height * dpr));
    this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  setSample(sample, now) {
    this.sample = sample;
    this.seenAt = now;
    const p = sample?.head?.p;
    if (p) {
      this.trail.push([now, p[0], p[2]]);
      while (this.trail.length && this.trail[0][0] < now - this.cfg.trailSeconds) this.trail.shift();
    }
  }

  setInputMode(mode) { this.inputMode = mode; }

  clear() { this.sample = null; this.trail.length = 0; }

  // world (x, z) -> canvas px
  _xf() {
    const s = (Math.min(this.w, this.h) / (2 * this.cfg.viewHalfSize)) * (this.zoom || 1);
    const cx = this.w / 2, cy = this.h / 2;
    const [ox, oz] = this._center();
    return { s, P: (x, z) => [cx + (x - ox) * s, cy - (z - oz) * s] };
  }

  _smoothPath(pts, P) {
    const ctx = this.ctx;
    const n = pts.length;
    const mid = (a, b) => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
    ctx.beginPath();
    const m0 = P(...mid(pts[n - 1], pts[0]));
    ctx.moveTo(m0[0], m0[1]);
    for (let i = 0; i < n; i++) {
      const c = P(...pts[i]);
      const m = P(...mid(pts[i], pts[(i + 1) % n]));
      ctx.quadraticCurveTo(c[0], c[1], m[0], m[1]);
    }
    ctx.closePath();
  }

  draw(now = performance.now() / 1000) {
    const { ctx, w, h, cfg } = this;
    if (!w || !h) return;
    const { s, P } = this._xf();
    const L = this.layers;
    const ink = cssVar("--ink"), ink2 = cssVar("--ink-2"), ink3 = cssVar("--ink-3"), card = cssVar("--card");
    const UI = "'Segoe UI Variable Text', 'Segoe UI', system-ui, sans-serif";
    const MONO = "'Cascadia Mono', Consolas, ui-monospace, monospace";
    ctx.clearRect(0, 0, w, h);

    // background: fine dot grid for the "sky"
    ctx.fillStyle = cssVar("--c-sky");
    ctx.fillRect(0, 0, w, h);
    ctx.fillStyle = cssVar("--c-grid");
    const gs = 0.25 * s;
    if (gs > 6) {
      const [ox, oy] = P(0, 0);
      for (let x = ((ox % gs) + gs) % gs; x < w; x += gs)
        for (let y = ((oy % gs) + gs) % gs; y < h; y += gs) ctx.fillRect(x - 0.5, y - 0.5, 1.2, 1.2);
    }

    // island: offset shadow (cliff), then the top
    ctx.save();
    ctx.translate(0, Math.max(5, s * 0.12));
    this._smoothPath(cfg.island, P);
    ctx.fillStyle = cssVar("--c-island-edge");
    ctx.fill();
    ctx.restore();
    this._smoothPath(cfg.island, P);
    ctx.fillStyle = cssVar("--c-island");
    ctx.fill();
    ctx.lineWidth = 1.25;
    ctx.strokeStyle = ink;
    ctx.stroke();

    // 0.5 m grid inside the island
    if (L.grid) {
      ctx.save();
      this._smoothPath(cfg.island, P);
      ctx.clip();
      ctx.strokeStyle = cssVar("--c-grid");
      ctx.lineWidth = 1;
      const R = cfg.viewHalfSize;
      for (let v = -R; v <= R + 1e-6; v += 0.5) {
        const [x1, y1] = P(v, -R), [x2, y2] = P(v, R);
        ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
        const [a1, b1] = P(-R, v), [a2, b2] = P(R, v);
        ctx.beginPath(); ctx.moveTo(a1, b1); ctx.lineTo(a2, b2); ctx.stroke();
      }
      ctx.restore();
    }

    // play area
    const { halfX, halfZ } = cfg.playArea;
    const [ax, ay] = P(-halfX, halfZ), [bx, by] = P(halfX, -halfZ);
    ctx.setLineDash([4, 4]);
    ctx.strokeStyle = ink2;
    ctx.lineWidth = 1;
    ctx.strokeRect(ax, ay, bx - ax, by - ay);
    ctx.setLineDash([]);
    ctx.fillStyle = ink3;
    ctx.font = `10px ${MONO}`;
    ctx.textAlign = "left"; ctx.textBaseline = "bottom";
    ctx.fillText("PLAY AREA 2×2 m", ax + 2, ay - 3);

    // zones (hover highlights; hovered zone is filled solid)
    const hw = this.hover ? this._toWorld(...this.hover) : null;
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    if (L.zones) for (const z of cfg.zones) {
      const [zx, zy] = P(z.x, z.z);
      const hot = hw && Math.hypot(hw[0] - z.x, hw[1] - z.z) < z.r;
      ctx.beginPath(); ctx.arc(zx, zy, z.r * s, 0, Math.PI * 2);
      ctx.fillStyle = hot ? cssVar("--c-zone-hot") : cssVar("--c-zone"); ctx.fill();
      ctx.lineWidth = hot ? 1.75 : 1; ctx.strokeStyle = ink; ctx.stroke();
      const br = Math.max(9, s * 0.085);
      const by2 = zy - z.r * s * 0.35;
      ctx.beginPath(); ctx.arc(zx, by2, br, 0, Math.PI * 2);
      ctx.fillStyle = ink; ctx.fill();
      ctx.fillStyle = card;
      ctx.font = `700 ${Math.round(br * 1.1)}px ${MONO}`;
      ctx.fillText(String(z.n), zx, by2 + 0.5);
      ctx.fillStyle = hot ? ink : ink2;
      ctx.font = `600 ${Math.max(11, Math.min(15, Math.round(s * 0.08)))}px ${UI}`;
      ctx.fillText(z.label, zx, zy + z.r * s * 0.3);
    }

    // orientation, scale, zoom
    ctx.fillStyle = ink3;
    ctx.font = `600 11px ${MONO}`;
    ctx.textAlign = "left";
    ctx.textBaseline = "top";
    ctx.fillText("↑ +Z FORWARD", 12, 12);
    ctx.textAlign = "right";
    ctx.fillText(`${this.zoom.toFixed(1)}×${this.follow ? " · FOLLOW" : ""}`, w - 12, 12);
    const [s0x, s0y] = [12, h - 14];
    ctx.strokeStyle = ink2; ctx.lineWidth = 1.5;
    ctx.beginPath(); ctx.moveTo(s0x, s0y); ctx.lineTo(s0x + s, s0y);
    ctx.moveTo(s0x, s0y - 4); ctx.lineTo(s0x, s0y + 4); ctx.moveTo(s0x + s, s0y - 4); ctx.lineTo(s0x + s, s0y + 4);
    ctx.stroke();
    ctx.textAlign = "left"; ctx.textBaseline = "bottom";
    ctx.fillText("1 m", s0x + 2, s0y - 5);

    // pointer position readout
    if (hw) {
      ctx.textAlign = "right"; ctx.textBaseline = "bottom";
      ctx.fillText(`x ${hw[0].toFixed(2)}  z ${hw[1].toFixed(2)} m`, w - 12, h - 10);
    }

    const smp = this.sample;
    if (!smp?.head?.p) {
      ctx.textAlign = "center"; ctx.textBaseline = "middle";
      ctx.font = `500 13px ${UI}`;
      ctx.fillStyle = ink3;
      ctx.fillText("Waiting for live position", w / 2, h - 28);
      return;
    }
    const stale = now - this.seenAt > cfg.staleAfterS;

    // trail
    if (L.trail && this.trail.length > 1) {
      ctx.lineWidth = 2; ctx.lineCap = "round";
      ctx.strokeStyle = ink;
      for (let i = 1; i < this.trail.length; i++) {
        const a = this.trail[i - 1], b = this.trail[i];
        ctx.globalAlpha = Math.max(0, 0.04 + 0.45 * (1 - (now - b[0]) / cfg.trailSeconds));
        const [x1, y1] = P(a[1], a[2]), [x2, y2] = P(b[1], b[2]);
        ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
      }
      ctx.globalAlpha = 1;
    }

    const [hx, , hz] = smp.head.p;
    const [px, py] = P(hx, hz);

    // head-gaze ray: solid to a hit, dashed into nothing
    const g = smp.gaze;
    if (L.gaze && g?.o && g?.d) {
      const flat = Math.hypot(g.d[0], g.d[2]);
      if (flat > 1e-3) {
        const hit = !!g.hit;
        const along = hit && typeof g.dist === "number" ? Math.min(g.dist * flat, (cfg.viewHalfSize * 0.9) / this.zoom) : cfg.gazeRayMax;
        const ex = g.o[0] + (g.d[0] / flat) * along, ez = g.o[2] + (g.d[2] / flat) * along;
        const [ox, oy] = P(g.o[0], g.o[2]), [qx, qy] = P(ex, ez);
        ctx.strokeStyle = ink; ctx.lineWidth = 1.25;
        ctx.setLineDash(hit ? [] : [3, 4]);
        ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(qx, qy); ctx.stroke();
        ctx.setLineDash([]);
        if (hit) {
          ctx.beginPath(); ctx.moveTo(qx - 6, qy); ctx.lineTo(qx + 6, qy); ctx.moveTo(qx, qy - 6); ctx.lineTo(qx, qy + 6);
          ctx.stroke();
          ctx.beginPath(); ctx.arc(qx, qy, 3.5, 0, Math.PI * 2); ctx.stroke();
          const label = String(g.hit);
          ctx.font = `600 11px ${MONO}`;
          const tw = ctx.measureText(label).width + 10;
          const lx = Math.min(qx + 10, w - tw - 4);
          ctx.fillStyle = ink; ctx.fillRect(lx, qy - 9, tw, 18);
          ctx.fillStyle = card; ctx.textAlign = "left"; ctx.textBaseline = "middle";
          ctx.fillText(label, lx + 5, qy + 0.5);
        }
      }
    }

    // controllers: filled squares; palms: rings
    const mark = (p, shape) => {
      const [x, y] = P(p[0], p[2]);
      ctx.beginPath();
      if (shape === "square") { ctx.rect(x - 4.5, y - 4.5, 9, 9); ctx.fillStyle = ink; ctx.fill(); }
      else { ctx.arc(x, y, 5.5, 0, Math.PI * 2); ctx.fillStyle = card; ctx.fill(); ctx.lineWidth = 2; ctx.strokeStyle = ink; ctx.stroke(); }
    };
    if (L.controllers && this.inputMode !== "hands") {
      for (const side of ["left", "right"]) if (smp[side]?.p) mark(smp[side].p, "square");
    }
    if (L.hands) for (const side of ["left", "right"]) {
      const hd = smp.hands?.[side];
      if (hd?.tracked && hd.palm) mark(hd.palm, "ring");
    }

    // participant + heading wedge
    const [fx, fz] = smp.head.r ? forwardFromQuat(smp.head.r) : [0, 1];
    const ang = Math.atan2(-fz, fx);
    const R = Math.max(8, Math.min(16, s * 0.1));
    ctx.save();
    ctx.translate(px, py);
    ctx.rotate(ang);
    ctx.beginPath(); ctx.moveTo(0, 0); ctx.arc(0, 0, R * 3.2, -0.42, 0.42); ctx.closePath();
    ctx.fillStyle = cssVar("--c-fov"); ctx.fill();
    ctx.beginPath();
    ctx.moveTo(R * 2, 0); ctx.lineTo(R * 0.55, -R * 0.7); ctx.lineTo(R * 0.55, R * 0.7); ctx.closePath();
    ctx.fillStyle = stale ? ink3 : ink; ctx.fill();
    ctx.restore();
    if (!stale) { // live pulse ring
      const ph = (now * 1.2) % 1;
      ctx.beginPath(); ctx.arc(px, py, R + ph * R * 1.6, 0, Math.PI * 2);
      ctx.globalAlpha = (1 - ph) * 0.5; ctx.lineWidth = 1.25; ctx.strokeStyle = ink; ctx.stroke();
      ctx.globalAlpha = 1;
    }
    ctx.beginPath(); ctx.arc(px, py, R, 0, Math.PI * 2);
    ctx.fillStyle = stale ? card : ink; ctx.fill();
    ctx.lineWidth = stale ? 1.5 : 3; ctx.strokeStyle = stale ? ink3 : card; ctx.stroke();
    if (stale) {
      ctx.font = `600 11px ${MONO}`;
      ctx.textAlign = "center"; ctx.textBaseline = "top";
      ctx.fillStyle = ink2;
      ctx.fillText("NO LIVE DATA", px, py + R + 6);
    }
  }
}
