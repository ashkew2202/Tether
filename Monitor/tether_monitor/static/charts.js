// Scrolling line charts on <canvas>: last WINDOW_S seconds, no library.
// Time is the browser's receive time, so the chart keeps scrolling even when samples stop
// (a flat gap then shows the operator that data is not arriving).

export const WINDOW_S = 30;
const GAP_S = 0.6;          // break the line when samples are further apart than this
const MAX_POINTS = 2000;    // ~20 Hz * 30 s plus headroom

export function cssVar(name) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim();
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
   * @param {{series: {key: string, color: string}[], minRange: number, decimals?: number}} opts
   *   color is a CSS custom property name (e.g. "--c-head") so the theme can change live.
   */
  constructor(canvas, opts) {
    this.canvas = canvas;
    this.ctx = canvas.getContext("2d");
    this.series = opts.series.map((s) => ({ ...s, pts: [] }));
    this.minRange = opts.minRange;
    this.decimals = opts.decimals ?? 1;
    this.w = this.h = 0;
    new ResizeObserver(() => this.resize()).observe(canvas);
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

  push(key, t, v) {
    if (typeof v !== "number" || !Number.isFinite(v)) return;
    const s = this.series.find((x) => x.key === key);
    if (!s) return;
    s.pts.push([t, v]);
    if (s.pts.length > MAX_POINTS) s.pts.splice(0, s.pts.length - MAX_POINTS);
  }

  clear() { for (const s of this.series) s.pts.length = 0; }

  draw(now) {
    const { ctx, w, h } = this;
    if (w < 2 || h < 2) return;
    const t0 = now - WINDOW_S;
    for (const s of this.series) {
      let i = 0;
      while (i < s.pts.length && s.pts[i][0] < t0 - 1) i++;
      if (i) s.pts.splice(0, i);
    }
    let vmax = 0;
    for (const s of this.series) for (const [t, v] of s.pts) if (t >= t0 && v > vmax) vmax = v;
    const top = niceCeil(Math.max(this.minRange, vmax * 1.1));

    const padL = 34, padR = 6, padT = 6, padB = 16;
    const pw = w - padL - padR, ph = h - padT - padB;
    const X = (t) => padL + ((t - t0) / WINDOW_S) * pw;
    const Y = (v) => padT + ph - (Math.min(v, top) / top) * ph;

    ctx.clearRect(0, 0, w, h);
    ctx.font = "11px Segoe UI, system-ui, sans-serif";
    ctx.lineWidth = 1;
    ctx.strokeStyle = cssVar("--c-grid");
    ctx.fillStyle = cssVar("--ink-3");
    ctx.textBaseline = "middle";
    ctx.textAlign = "right";
    for (const f of [0, 0.5, 1]) {
      const y = Math.round(Y(top * f)) + 0.5;
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(w - padR, y); ctx.stroke();
      ctx.fillText((top * f).toFixed(top * f >= 10 || f === 0 ? 0 : this.decimals), padL - 5, y);
    }
    ctx.textAlign = "center";
    ctx.textBaseline = "alphabetic";
    for (const ago of [30, 20, 10, 0]) {
      const x = Math.round(X(now - ago)) + 0.5;
      ctx.beginPath(); ctx.moveTo(x, padT); ctx.lineTo(x, padT + ph); ctx.stroke();
      ctx.fillText(ago ? `-${ago}s` : "now", Math.min(Math.max(x, padL + 10), w - 14), h - 3);
    }

    ctx.save();
    ctx.beginPath(); ctx.rect(padL, 0, pw, h); ctx.clip();
    ctx.lineWidth = 2;
    ctx.lineJoin = "round";
    for (const s of this.series) {
      ctx.strokeStyle = cssVar(s.color);
      ctx.beginPath();
      let prev = null;
      for (const [t, v] of s.pts) {
        if (prev === null || t - prev > GAP_S) ctx.moveTo(X(t), Y(v));
        else ctx.lineTo(X(t), Y(v));
        prev = t;
      }
      ctx.stroke();
    }
    ctx.restore();
  }
}
