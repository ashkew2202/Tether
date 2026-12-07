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
    new ResizeObserver(() => { this.resize(); this.draw(); }).observe(canvas);
    this.resize();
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
    const s = Math.min(this.w, this.h) / (2 * this.cfg.viewHalfSize);
    const cx = this.w / 2, cy = this.h / 2;
    return { s, P: (x, z) => [cx + x * s, cy - z * s] };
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
    ctx.clearRect(0, 0, w, h);

    // sky
    const sky = ctx.createRadialGradient(w / 2, h / 2, 0, w / 2, h / 2, Math.max(w, h) * 0.75);
    sky.addColorStop(0, cssVar("--c-sky"));
    sky.addColorStop(1, cssVar("--card-2"));
    ctx.fillStyle = sky;
    ctx.fillRect(0, 0, w, h);

    // island: cliff shadow, then the top
    ctx.save();
    ctx.translate(0, Math.max(6, s * 0.14));
    this._smoothPath(cfg.island, P);
    ctx.fillStyle = cssVar("--c-island-edge");
    ctx.fill();
    ctx.restore();
    this._smoothPath(cfg.island, P);
    ctx.fillStyle = cssVar("--c-grass");
    ctx.fill();
    ctx.lineWidth = 2;
    ctx.strokeStyle = cssVar("--c-island-edge");
    ctx.stroke();

    // 0.5 m grid inside the island
    ctx.save();
    this._smoothPath(cfg.island, P);
    ctx.clip();
    ctx.strokeStyle = cssVar("--c-grid");
    ctx.lineWidth = 1;
    for (let v = -cfg.viewHalfSize; v <= cfg.viewHalfSize + 1e-6; v += 0.5) {
      const [x1, y1] = P(v, -cfg.viewHalfSize), [x2, y2] = P(v, cfg.viewHalfSize);
      ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
      const [a1, b1] = P(-cfg.viewHalfSize, v), [a2, b2] = P(cfg.viewHalfSize, v);
      ctx.beginPath(); ctx.moveTo(a1, b1); ctx.lineTo(a2, b2); ctx.stroke();
    }
    ctx.restore();

    // play area
    const { halfX, halfZ } = cfg.playArea;
    const [ax, ay] = P(-halfX, halfZ), [bx, by] = P(halfX, -halfZ);
    ctx.setLineDash([6, 5]);
    ctx.strokeStyle = cssVar("--c-area");
    ctx.lineWidth = 1.5;
    ctx.strokeRect(ax, ay, bx - ax, by - ay);
    ctx.setLineDash([]);

    // zones
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    for (const z of cfg.zones) {
      const [zx, zy] = P(z.x, z.z);
      ctx.beginPath(); ctx.arc(zx, zy, z.r * s, 0, Math.PI * 2);
      ctx.fillStyle = cssVar("--c-zone"); ctx.fill();
      ctx.lineWidth = 1.5; ctx.strokeStyle = cssVar("--c-zone-edge"); ctx.stroke();
      const br = Math.max(9, s * 0.09);
      const by2 = zy - z.r * s * 0.35;
      ctx.beginPath(); ctx.arc(zx, by2, br, 0, Math.PI * 2);
      ctx.fillStyle = cssVar("--coral"); ctx.fill();
      ctx.fillStyle = "#fff";
      ctx.font = `700 ${Math.round(br * 1.15)}px Segoe UI, system-ui, sans-serif`;
      ctx.fillText(String(z.n), zx, by2 + 0.5);
      ctx.fillStyle = cssVar("--ink-2");
      ctx.font = `600 ${Math.max(11, Math.round(s * 0.085))}px Segoe UI, system-ui, sans-serif`;
      ctx.fillText(z.label, zx, zy + z.r * s * 0.3);
    }

    // orientation and scale
    ctx.fillStyle = cssVar("--ink-3");
    ctx.font = "600 12px Segoe UI, system-ui, sans-serif";
    ctx.textAlign = "left";
    ctx.textBaseline = "top";
    ctx.fillText("▲ forward (+z)", 10, 10);
    const [s0x, s0y] = [12, h - 16];
    ctx.strokeStyle = cssVar("--ink-3"); ctx.lineWidth = 2;
    ctx.beginPath(); ctx.moveTo(s0x, s0y); ctx.lineTo(s0x + s, s0y);
    ctx.moveTo(s0x, s0y - 4); ctx.lineTo(s0x, s0y + 4); ctx.moveTo(s0x + s, s0y - 4); ctx.lineTo(s0x + s, s0y + 4);
    ctx.stroke();
    ctx.textBaseline = "bottom";
    ctx.fillText("1 m", s0x + s / 2 - 10, s0y - 5);

    const smp = this.sample;
    if (!smp?.head?.p) {
      ctx.textAlign = "center"; ctx.textBaseline = "middle";
      ctx.font = "600 14px Segoe UI, system-ui, sans-serif";
      ctx.fillStyle = cssVar("--ink-3");
      ctx.fillText("No live position yet", w / 2, h - 24);
      return;
    }
    const stale = now - this.seenAt > cfg.staleAfterS;

    // trail
    if (this.trail.length > 1) {
      ctx.lineWidth = 3; ctx.lineCap = "round";
      for (let i = 1; i < this.trail.length; i++) {
        const a = this.trail[i - 1], b = this.trail[i];
        ctx.globalAlpha = 0.05 + 0.4 * (1 - (now - b[0]) / cfg.trailSeconds);
        ctx.strokeStyle = cssVar("--c-head");
        const [x1, y1] = P(a[1], a[2]), [x2, y2] = P(b[1], b[2]);
        ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
      }
      ctx.globalAlpha = 1;
    }

    const [hx, , hz] = smp.head.p;
    const [px, py] = P(hx, hz);

    // head-gaze ray
    const g = smp.gaze;
    if (g?.o && g?.d) {
      const flat = Math.hypot(g.d[0], g.d[2]);
      if (flat > 1e-3) {
        const hit = !!g.hit;
        // far hits (sky, distant scenery) are cut at the map edge so the label stays visible
        const along = hit && typeof g.dist === "number" ? Math.min(g.dist * flat, cfg.viewHalfSize * 0.9) : cfg.gazeRayMax;
        const ex = g.o[0] + (g.d[0] / flat) * along, ez = g.o[2] + (g.d[2] / flat) * along;
        const [ox, oy] = P(g.o[0], g.o[2]), [qx, qy] = P(ex, ez);
        ctx.strokeStyle = cssVar("--c-gaze"); ctx.lineWidth = 2.5;
        if (!hit) ctx.setLineDash([5, 5]);
        ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(qx, qy); ctx.stroke();
        ctx.setLineDash([]);
        if (hit) {
          ctx.beginPath(); ctx.arc(qx, qy, 5, 0, Math.PI * 2);
          ctx.fillStyle = cssVar("--c-gaze"); ctx.fill();
          ctx.font = "600 12px Segoe UI, system-ui, sans-serif";
          ctx.textAlign = "left"; ctx.textBaseline = "middle";
          ctx.fillStyle = cssVar("--ink");
          ctx.fillText(String(g.hit), qx + 8, qy);
        }
      }
    }

    // controllers (controller mode) and palms (when hands are tracked)
    const dot = (p, color, shape) => {
      const [x, y] = P(p[0], p[2]);
      ctx.fillStyle = color;
      ctx.beginPath();
      if (shape === "square") ctx.rect(x - 5, y - 5, 10, 10);
      else ctx.arc(x, y, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.lineWidth = 2; ctx.strokeStyle = cssVar("--card"); ctx.stroke();
    };
    if (this.inputMode !== "hands") {
      for (const side of ["left", "right"]) if (smp[side]?.p) dot(smp[side].p, cssVar("--c-ctrl"), "square");
    }
    for (const side of ["left", "right"]) {
      const hd = smp.hands?.[side];
      if (hd?.tracked && hd.palm) dot(hd.palm, cssVar("--c-palm"), "circle");
    }

    // participant + heading arrow
    const [fx, fz] = smp.head.r ? forwardFromQuat(smp.head.r) : [0, 1];
    const ang = Math.atan2(-fz, fx); // canvas angle of the forward vector
    const R = Math.max(9, s * 0.12);
    const col = stale ? cssVar("--off") : cssVar("--c-head");
    ctx.save();
    ctx.translate(px, py);
    ctx.rotate(ang);
    ctx.beginPath();
    ctx.moveTo(R * 2.1, 0); ctx.lineTo(R * 0.6, -R * 0.75); ctx.lineTo(R * 0.6, R * 0.75); ctx.closePath();
    ctx.fillStyle = col; ctx.fill();
    ctx.restore();
    ctx.beginPath(); ctx.arc(px, py, R, 0, Math.PI * 2);
    ctx.fillStyle = col; ctx.fill();
    ctx.lineWidth = 3; ctx.strokeStyle = cssVar("--card"); ctx.stroke();
    if (stale) {
      ctx.font = "600 13px Segoe UI, system-ui, sans-serif";
      ctx.textAlign = "center"; ctx.textBaseline = "top";
      ctx.fillStyle = cssVar("--ink-2");
      ctx.fillText("no live data", px, py + R + 6);
    }
  }
}
