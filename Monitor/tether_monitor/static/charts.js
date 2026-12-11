// Scrolling line charts on <canvas>: last N seconds, no library. Monochrome: series differ by
// dash pattern, not colour. Hover shows a crosshair and the values under the cursor; a click
// freezes the chart so a moment can be inspected (click again to follow live data).
// Time is the browser's receive time, so the chart keeps scrolling even when samples stop
// (a flat gap then shows the operator that data is not arriving).

export const WINDOWS = [10, 30, 60];
const MAX_WINDOW_S = 60;
const GAP_S = 0.6;          // break the line when samples are further apart than this
const MAX_POINTS = 4000;    // ~20 Hz * 60 s plus headroom
const FONT = "11px 'Cascadia Mono', Consolas, ui-monospace, monospace";

const _vars = new Map();
let _varsAt = -1;
/** CSS custom property, cached per animation frame (the theme can change at any time). */
export function cssVar(name) {
  const f = performance.now() >> 5;
  if (f !== _varsAt) { _vars.clear(); _varsAt = f; }
  let v = _vars.get(name);
  if (v === undefined) {
    v = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
    _vars.set(name, v);
  }
  return v;
}

function niceCeil(v) {
  if (v <= 0) return 1;
  const p = Math.pow(10, Math.floor(Math.log10(v)));
  for (const m of [1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10]) if (v <= m * p) return m * p;
  return 10 * p;
}

export class LineChart {
  /**
   * @param {HTMLCanvasElement} canvas
   * @param {{series: {key: string, label?: string, dash?: number[]}[], minRange: number,
   *   decimals?: number, unit?: string}} opts
   */
  constructor(canvas, opts) {
    this.canvas = canvas;
    this.ctx = canvas.getContext("2d");
    this.series = opts.series.map((s) => ({ dash: [], label: s.key, ...s, pts: [] }));
    this.minRange = opts.minRange;
    this.decimals = opts.decimals ?? 1;
    this.unit = opts.unit || "";
    this.window = 30;
    this.frozenAt = null;   // receive time the view is frozen at, or null when live
    this.hoverX = null;
    this.onFreeze = null;
    this.w = this.h = 0;
    new ResizeObserver(() => this.resize()).observe(canvas);
    this.resize();
    canvas.addEventListener("pointermove", (e) => { this.hoverX = e.offsetX; });
    canvas.addEventListener("pointerleave", () => { this.hoverX = null; });
    canvas.addEventListener("click", () => this.setFrozen(this.frozenAt === null ? this._lastNow : null));
  }

  setFrozen(t) {
    this.frozenAt = t ?? null;
    this.canvas.parentElement?.classList.toggle("frozen", this.frozenAt !== null);
    this.onFreeze?.(this.frozenAt !== null);
  }

  resize() {
    const dpr = window.devicePixelRatio || 1;
    const r = this.canvas.getBoundingClientRect();
    this.w = r.width; this.h = r.height;
    this.canvas.width = Math.max(1, Math.round(r.width * dpr));
    this.canvas.height = Math.max(1, Math.round(r.height * dpr));
    this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }

  push(key, t, v) {
    if (typeof v !== "number" || !Number.isFinite(v)) return;
    const s = this.series.find((x) => x.key === key);
    if (!s) return;
    // backfilled points can arrive out of order; keep the series sorted
    if (s.pts.length && t < s.pts[s.pts.length - 1][0]) {
      let i = s.pts.length;
      while (i > 0 && s.pts[i - 1][0] > t) i--;
      s.pts.splice(i, 0, [t, v]);
    } else s.pts.push([t, v]);
    if (s.pts.length > MAX_POINTS) s.pts.splice(0, s.pts.length - MAX_POINTS);
  }

  clear() { for (const s of this.series) s.pts.length = 0; this.setFrozen(null); }

  _valueAt(s, t) {
    let best = null, bd = Infinity;
    for (const p of s.pts) {
      const d = Math.abs(p[0] - t);
      if (d < bd) { bd = d; best = p; }
    }
    return best && bd < GAP_S ? best[1] : null;
  }

  draw(liveNow) {
    this._lastNow = liveNow;
    const { ctx, w, h } = this;
    if (w < 2 || h < 2) return;
    const now = this.frozenAt ?? liveNow;
    const W = this.window;
    const t0 = now - W;
    if (this.frozenAt === null) {
      for (const s of this.series) {
        let i = 0;
        while (i < s.pts.length && s.pts[i][0] < liveNow - MAX_WINDOW_S - 1) i++;
        if (i) s.pts.splice(0, i);
      }
    }
    let vmax = 0;
    for (const s of this.series) for (const [t, v] of s.pts) if (t >= t0 && t <= now && v > vmax) vmax = v;
    const top = niceCeil(Math.max(this.minRange, vmax * 1.1));

    const padL = 36, padR = 8, padT = 8, padB = 18;
    const pw = w - padL - padR, ph = h - padT - padB;
    const X = (t) => padL + ((t - t0) / W) * pw;
    const Y = (v) => padT + ph - (Math.min(v, top) / top) * ph;
    const ink = cssVar("--ink"), ink3 = cssVar("--ink-3"), grid = cssVar("--c-grid");

    ctx.clearRect(0, 0, w, h);
    ctx.font = FONT;
    ctx.lineWidth = 1;
    ctx.strokeStyle = grid;
    ctx.fillStyle = ink3;
    ctx.textBaseline = "middle";
    ctx.textAlign = "right";
    for (const f of [0, 0.5, 1]) {
      const y = Math.round(Y(top * f)) + 0.5;
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(w - padR, y); ctx.stroke();
      ctx.fillText((top * f).toFixed(top * f >= 10 || f === 0 ? 0 : this.decimals), padL - 6, y);
    }
    ctx.textAlign = "center";
    ctx.textBaseline = "alphabetic";
    const step = W / 3;
    for (let k = 3; k >= 0; k--) {
      const ago = Math.round(k * step);
      const x = Math.round(X(now - ago)) + 0.5;
      ctx.setLineDash([2, 4]);
      ctx.beginPath(); ctx.moveTo(x, padT); ctx.lineTo(x, padT + ph); ctx.stroke();
      ctx.setLineDash([]);
      ctx.fillText(ago ? `-${ago}s` : this.frozenAt !== null ? "frozen" : "now",
        Math.min(Math.max(x, padL + 12), w - 20), h - 4);
    }

    ctx.save();
    ctx.beginPath(); ctx.rect(padL, 0, pw, h); ctx.clip();
    ctx.lineJoin = "round";
    this.series.forEach((s, idx) => {
      // soft fill under the first series only, so overlapping series stay readable
      if (idx === 0 && s.pts.length > 1) {
        const g = ctx.createLinearGradient(0, padT, 0, padT + ph);
        g.addColorStop(0, cssVar("--c-fill"));
        g.addColorStop(1, "transparent");
        ctx.fillStyle = g;
        let started = false, prev = null, firstX = 0;
        ctx.beginPath();
        for (const [t, v] of s.pts) {
          if (t < t0 - 1 || t > now + 1) continue;
          if (!started || t - prev > GAP_S) {
            if (started) { ctx.lineTo(X(prev), Y(0)); ctx.lineTo(firstX, Y(0)); ctx.closePath(); }
            firstX = X(t); ctx.moveTo(firstX, Y(0)); started = true;
          }
          ctx.lineTo(X(t), Y(v));
          prev = t;
        }
        if (started) { ctx.lineTo(X(prev), Y(0)); ctx.lineTo(firstX, Y(0)); ctx.closePath(); ctx.fill(); }
      }
      ctx.strokeStyle = ink;
      ctx.lineWidth = 1.75;
      ctx.setLineDash(s.dash);
      ctx.beginPath();
      let prev = null;
      for (const [t, v] of s.pts) {
        if (t < t0 - 1 || t > now + 1) continue;
        if (prev === null || t - prev > GAP_S) ctx.moveTo(X(t), Y(v));
        else ctx.lineTo(X(t), Y(v));
        prev = t;
      }
      ctx.stroke();
      ctx.setLineDash([]);
    });
    ctx.restore();

    // crosshair + readout
    if (this.hoverX !== null && this.hoverX >= padL && this.hoverX <= w - padR) {
      const x = Math.round(this.hoverX) + 0.5;
      const t = t0 + ((this.hoverX - padL) / pw) * W;
      ctx.strokeStyle = ink;
      ctx.globalAlpha = 0.5;
      ctx.beginPath(); ctx.moveTo(x, padT); ctx.lineTo(x, padT + ph); ctx.stroke();
      ctx.globalAlpha = 1;
      const parts = [`${(now - t).toFixed(1)}s ago`];
      for (const s of this.series) {
        const v = this._valueAt(s, t);
        if (v !== null) {
          ctx.beginPath(); ctx.arc(x, Y(v), 3.5, 0, Math.PI * 2);
          ctx.fillStyle = cssVar("--card"); ctx.fill();
          ctx.lineWidth = 1.5; ctx.strokeStyle = ink; ctx.stroke();
        }
        const lab = this.series.length > 1 ? `${s.label} ` : "";
        parts.push(`${lab}${v === null ? "-" : v.toFixed(this.decimals)}${this.unit}`);
      }
      const text = parts.join("  ");
      ctx.font = FONT;
      const tw = ctx.measureText(text).width + 12;
      const bx = Math.min(Math.max(x - tw / 2, padL), w - padR - tw);
      ctx.fillStyle = ink;
      ctx.fillRect(bx, padT, tw, 18);
      ctx.fillStyle = cssVar("--card");
      ctx.textAlign = "left"; ctx.textBaseline = "middle";
      ctx.fillText(text, bx + 6, padT + 9.5);
    }
  }
}
