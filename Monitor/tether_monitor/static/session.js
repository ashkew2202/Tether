// Researcher's session page: everything recorded in one session, read-only.
// Data: GET /api/sessions (switcher) and GET /api/sessions/<pid>/<sid>.

const $ = (id) => document.getElementById(id);
const PAGE = 300;

const ENV = { high: "High immersion", low: "Low immersion", none: "No environment" };
const INPUT = { hands: "Hands", controllers: "Controllers" };
const WHO = { human: "Participant", agent: "Pip (agent)", operator: "Researcher", system: "System" };
const PHASE = { waiting: "Waiting", instructions: "Instructions", practice: "Practice", task: "Activity",
  break: "Break", questionnaire: "Questions", end: "End" };
const TASK = { none: "—", practice: "Practice", manipulation: "Sorting", navigation: "Markers",
  collab_human_only: "Tower · on your own", collab_human_plus_agent: "Tower · with Pip on request",
  collab_agent_continuation: "Tower · Pip continues alone" };
const RESULT_LABELS = {
  duration_s: "Active time (s)", placed_correct: "Placed right", placed_incorrect: "Placed wrong", resets: "Resets",
  objects: "Objects", markers_reached: "Markers reached", distance_m: "Walked (m)", pieces_placed: "Pieces placed",
  by_human: "By participant", by_agent: "By Pip", agent_requests: "Asked Pip", reason: "Ended because",
};
const META_LABELS = {
  participant_id: "Participant", session_id: "Session", session_kind: "Session kind", date: "Date",
  started_utc: "Started (UTC)", ended_utc: "Ended (UTC)", condition_order: "Immersion order", input_order: "Input order",
  collab_order: "Tower order", agent_continuation_enabled: "Pip-continues task", short_instructions: "Short instructions",
  device_id: "Device", device_model: "Device model", app_version: "App version", unity_version: "Unity",
  openxr_runtime: "OpenXR runtime", xri_version: "XRI", refresh_rate_hz: "Refresh (Hz)",
  hand_tracking_available: "Hand tracking", eye_tracking_available: "Eye tracking", session_uid: "Session UID",
  device_serial_hash: "Device serial (hashed)", time_base: "Time base", task_config: "Task settings",
};

const S = { data: null, selected: null, shown: PAGE, t0: 0 };

const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const human = (s) => String(s || "").replace(/_/g, " ").replace(/^./, (c) => c.toUpperCase());
const fmtNum = (v, d = 1) => (v == null || Number.isNaN(v) ? "–" : Number(v).toFixed(d).replace(/\.0+$/, ""));
function clock(t) {
  if (t == null) return "–";
  const s = Math.max(0, t - S.t0);
  return `${String(Math.floor(s / 60)).padStart(2, "0")}:${(s % 60).toFixed(1).padStart(4, "0")}`;
}
function dur(s) {
  if (s == null) return "–";
  return s >= 60 ? `${Math.floor(s / 60)} min ${Math.round(s % 60)} s` : `${fmtNum(s, 1)} s`;
}
const ORDER = { HL: "High → Low", LH: "Low → High", CH: "Controllers → Hands", HC: "Hands → Controllers" };

function fmtMeta(k, v) {
  if (v == null || v === "") return "–";
  if (k === "condition_order" || k === "input_order") return ORDER[v] || v;
  if (k === "collab_order" && Array.isArray(v)) return v.map((x) => TASK[x] || x).join(" → ");
  if (typeof v === "boolean") return v ? "Yes" : "No";
  if (k === "task_config" && typeof v === "object") return Object.entries(v).map(([a, b]) => `${human(a)}: ${b}`).join(" · ");
  if (k === "session_kind") return v === "follow_up" ? "Follow-up" : "Enrolment";
  return typeof v === "object" ? JSON.stringify(v) : String(v);
}

function tags(e) {
  const t = [];
  if (e.condition) t.push(`<span class="tag env-${esc(e.condition)}">${esc(ENV[e.condition] || e.condition)}</span>`);
  if (e.input) t.push(`<span class="tag">${esc(INPUT[e.input] || e.input)}</span>`);
  if (e.task && e.task !== "none") t.push(`<span class="tag">${esc(TASK[e.task] || e.task)}</span>`);
  if (e.phase) t.push(`<span class="tag muted">${esc(PHASE[e.phase] || e.phase)}</span>`);
  return t.join("");
}

function detailsText(d) {
  const keys = Object.keys(d || {});
  if (!keys.length) return "";
  return keys.map((k) => {
    const v = d[k];
    return `<span class="kvp"><b>${esc(RESULT_LABELS[k] || human(k))}</b> ${esc(Array.isArray(v) ? v.join(", ") : typeof v === "object" ? JSON.stringify(v) : v)}</span>`;
  }).join("");
}

function outcomeClass(seg) {
  if (seg.outcome === "completed") return "ok";
  if (seg.skipped) return "skip";
  return "bad";
}
const OUTCOME = { completed: "Completed", time_cap: "Ran out of time", skipped: "Skipped", "not finished": "Not finished" };

// ------------------------------------------------------------------ render
function renderHeader(d) {
  const m = d.meta || {};
  $("s-title").textContent = `${d.participant_id} · ${d.session_id}`;
  document.title = `${d.participant_id} · ${d.session_id} · Tether`;
  const bits = [m.date, m.session_kind && fmtMeta("session_kind", m.session_kind),
    m.condition_order && ORDER[m.condition_order], m.input_order && ORDER[m.input_order]].filter(Boolean);
  $("s-sub").textContent = bits.join(" · ") || "Session";
  const st = d.verify_status || (d.sources.closed ? "closed" : "in progress");
  const pill = $("s-status");
  pill.textContent = d.verify_status ? `Check: ${st}` : human(st);
  pill.className = `pill ${d.verify_status === "verified" ? "on" : d.verify_status ? "warn" : d.sources.closed ? "idle" : "rec"}`;
}

function renderTiles(d) {
  const s = d.summary;
  const tiles = [
    ["Length", dur(s.duration_s)],
    ["Activities done", `${s.tasks_completed} / ${s.tasks}`],
    ["Input holds", s.input_holds, "Paused because the wrong input (hands / controllers) was in use"],
    ["Object resets", s.resets, "Objects that fell or were let go away from a target and went back"],
    ["Events", s.events],
    ["Hands seen", s.hands_seen_pct == null ? "–" : `${fmtNum(s.hands_seen_pct)} %`, "Share of live samples with at least one tracked hand"],
    ["Controllers seen", s.controllers_seen_pct == null ? "–" : `${fmtNum(s.controllers_seen_pct)} %`, "Share of live samples with at least one tracked controller"],
    ["Asked Pip", s.event_counts.agent_request || 0],
  ];
  $("tiles").innerHTML = tiles.map(([k, v, tip]) =>
    `<div class="tile"${tip ? ` title="${esc(tip)}"` : ""}><span class="label">${esc(k)}</span><b>${esc(v)}</b></div>`).join("");
  const src = d.sources;
  $("s-source").textContent = src.pulled
    ? "Events and answers come from the copy pulled off the headset; movement and tracking from the live stream."
    : "Not pulled off the headset yet: everything here comes from what streamed live to this laptop.";
}

function segId(i) { return `seg-${i}`; }

function renderTimeline(d) {
  const segs = d.segments.filter((s) => s.t0 != null);
  const total = segs.reduce((a, s) => a + Math.max(1, s.duration_s ?? 1), 0) || 1;
  $("timeline").innerHTML = d.blocks.map((b) => {
    const parts = b.segments.map((i) => {
      const s = d.segments[i];
      const w = Math.max(2.5, (100 * Math.max(1, s.duration_s ?? 1)) / total);
      return `<button type="button" role="listitem" class="tl-seg env-${esc(s.condition)} out-${outcomeClass(s)}" style="flex:${w} 1 0"
        data-seg="${i}" aria-pressed="false"
        aria-label="${esc(`${ENV[s.condition] || s.condition}, ${INPUT[s.input] || s.input}, ${s.label}: ${OUTCOME[s.outcome] || s.outcome}, ${dur(s.duration_s)}`)}">
        <span class="tl-name">${esc(s.label)}</span><span class="tl-dur">${esc(dur(s.duration_s))}</span></button>`;
    }).join("");
    return `<div class="tl-block"><div class="tl-head"><span class="tag env-${esc(b.condition)}">${esc(ENV[b.condition] || b.condition)}</span>
      <span class="tag">${esc(INPUT[b.input] || b.input)}</span></div><div class="tl-row">${parts}</div></div>`;
  }).join("") || `<p class="hint">No activities were started in this session.</p>`;
}

function renderBlocks(d) {
  $("blocks").innerHTML = d.blocks.map((b, bi) => {
    const rows = b.segments.map((i) => {
      const s = d.segments[i];
      const res = { ...s.result };
      delete res.reason;
      delete res.duration_s;   // the Time column already shows it
      return `<tr data-seg="${i}" tabindex="0" aria-label="Show ${esc(s.label)}">
        <th scope="row">${esc(s.label)}</th>
        <td><span class="out out-${outcomeClass(s)}">${esc(OUTCOME[s.outcome] || human(s.outcome))}</span></td>
        <td class="num">${esc(dur(s.duration_s))}</td>
        <td class="num">${esc(s.resets)}</td>
        <td class="num${s.input_holds ? " warnc" : ""}">${esc(s.input_holds)}</td>
        <td class="num${(s.tracking_lost_pct ?? 0) > 20 ? " warnc" : ""}">${s.tracking_lost_pct == null ? "–" : esc(fmtNum(s.tracking_lost_pct)) + " %"}</td>
        <td class="num">${s.head_distance_m == null ? "–" : esc(fmtNum(s.head_distance_m, 2)) + " m"}</td>
        <td class="rescell"><div class="res">${detailsText(res)}</div></td></tr>`;
    }).join("");
    const layers = (b.layers || []).map((l) => `<span class="tag muted">${esc(human(l))}</span>`).join("");
    return `<article class="card block" aria-labelledby="blk-${bi}">
      <div class="card-head"><h3 id="blk-${bi}" class="blk-title"><span class="tag env-${esc(b.condition)}">${esc(ENV[b.condition] || b.condition)}</span>
        <span>with ${esc((INPUT[b.input] || b.input).toLowerCase())}</span></h3>
        <span class="hint">${esc(dur(b.t1 != null && b.t0 != null ? b.t1 - b.t0 : null))}</span></div>
      ${layers ? `<p class="layers"><span class="label">Environment layers on</span> ${layers}</p>` : ""}
      <div class="table-wrap"><table class="seg-table">
        <caption class="sr">${esc(ENV[b.condition] || b.condition)} with ${esc(INPUT[b.input] || b.input)}: activities</caption>
        <thead><tr><th scope="col">Activity</th><th scope="col">Outcome</th><th scope="col">Time</th><th scope="col" title="Objects reset">Resets</th>
        <th scope="col" title="Paused for wrong input">Holds</th><th scope="col" title="Expected input not tracked">Tracking lost</th>
        <th scope="col" title="Head path length">Moved</th><th scope="col">Result</th></tr></thead>
        <tbody>${rows}</tbody></table></div></article>`;
  }).join("") || `<p class="hint">No activities yet.</p>`;
}

function pathSvg(path) {
  if (!path || path.length < 2) return `<p class="hint">No movement samples for this activity.</p>`;
  const xs = path.map((p) => p[1]), zs = path.map((p) => p[2]);
  const minX = Math.min(...xs), maxX = Math.max(...xs), minZ = Math.min(...zs), maxZ = Math.max(...zs);
  const span = Math.max(maxX - minX, maxZ - minZ, 0.5), pad = span * 0.08;
  const vb = [minX - pad, -(maxZ + pad), span + 2 * pad, span + 2 * pad];
  const pts = path.map((p) => `${p[1].toFixed(3)},${(-p[2]).toFixed(3)}`).join(" ");
  const sw = (span / 120).toFixed(4);
  const a = path[0], z = path[path.length - 1];
  return `<svg class="path" viewBox="${vb.join(" ")}" role="img" aria-label="Head path seen from above, ${fmtNum(span, 1)} m across">
    <polyline points="${pts}" fill="none" stroke="currentColor" stroke-width="${sw}" stroke-linejoin="round" stroke-linecap="round" opacity=".85"/>
    <circle cx="${a[1]}" cy="${-a[2]}" r="${sw * 3}" class="p-start"/><circle cx="${z[1]}" cy="${-z[2]}" r="${sw * 3}" class="p-end"/></svg>
    <p class="hint"><span class="dotk p-start"></span> start · <span class="dotk p-end"></span> end · seen from above, ${esc(fmtNum(span, 1))} m across</p>`;
}

function select(i) {
  const d = S.data;
  S.selected = i;
  document.querySelectorAll("[data-seg]").forEach((el) => {
    const on = Number(el.dataset.seg) === i;
    el.classList.toggle("sel", on);
    if (el.tagName === "BUTTON") el.setAttribute("aria-pressed", String(on));
  });
  const s = d.segments[i];
  if (!s) return;
  const evs = d.events.filter((e) => e.t != null && e.t >= s.t0 && (s.t1 == null || e.t <= s.t1) && e.event !== "clock_sync");
  const counts = Object.entries(s.counts || {}).filter(([k]) => k !== "clock_sync")
    .sort((a, b) => b[1] - a[1]).map(([k, v]) => `<span class="kvp"><b>${esc(human(k))}</b> ${v}</span>`).join("");
  $("detail").innerHTML = `
    <h3 class="det-title">${esc(s.label)}</h3>
    <p>${tags({ condition: s.condition, input: s.input })} <span class="out out-${outcomeClass(s)}">${esc(OUTCOME[s.outcome] || human(s.outcome))}</span></p>
    <dl class="kv small">
      <dt>From</dt><dd class="mono">${esc(clock(s.t0))}</dd><dt>To</dt><dd class="mono">${esc(clock(s.t1))}</dd>
      <dt>Time</dt><dd>${esc(dur(s.duration_s))}</dd>
      <dt>Hands seen</dt><dd>${s.hands_seen_pct == null ? "–" : esc(fmtNum(s.hands_seen_pct)) + " %"}</dd>
      <dt>Controllers seen</dt><dd>${s.controllers_seen_pct == null ? "–" : esc(fmtNum(s.controllers_seen_pct)) + " %"}</dd>
      <dt>Head moved</dt><dd>${s.head_distance_m == null ? "–" : esc(fmtNum(s.head_distance_m, 2)) + " m"}</dd>
      ${s.agent_requests ? `<dt>Asked Pip</dt><dd>${s.agent_requests}${s.ignored_requests ? ` (${s.ignored_requests} while busy)` : ""}</dd>` : ""}
      ${s.bad ? `<dt>Marked</dt><dd class="warnc">Bad trial</dd>` : ""}
    </dl>
    <div class="res">${detailsText(s.result)}</div>
    ${pathSvg(s.path)}
    <p class="label">What happened</p><div class="res">${counts || "–"}</div>
    <ol class="mini-log">${evs.slice(0, 200).map((e) => `<li><span class="mono">${esc(clock(e.t))}</span>
      <b>${esc(human(e.event))}</b> ${esc(e.object)} <span class="who src-${esc(e.source)}">${esc(WHO[e.source] || e.source)}</span></li>`).join("")}</ol>
    ${evs.length > 200 ? `<p class="hint">First 200 of ${evs.length}: use the event table below to see all.</p>` : ""}
    <button type="button" class="btn ghost" id="det-filter">Show these in the event table</button>`;
  $("det-filter").addEventListener("click", () => {
    $("f-task").value = s.task; $("f-env").value = s.condition; $("f-input").value = s.input;
    renderEvents(true);
    $("h-events").scrollIntoView({ behavior: "smooth", block: "start" });
  });
}

function renderMeta(d) {
  const m = { ...d.meta };
  const partial = m._partial;
  delete m._partial;
  const keys = [...Object.keys(META_LABELS).filter((k) => k in m), ...Object.keys(m).filter((k) => !(k in META_LABELS))];
  $("meta").innerHTML = keys.map((k) => `<dt>${esc(META_LABELS[k] || human(k))}</dt><dd>${esc(fmtMeta(k, m[k]))}</dd>`).join("")
    + (partial ? `<dt>Note</dt><dd class="hint">Plan details come from the folder name; the full record arrives when the headset copy is pulled.</dd>` : "");
}

function renderFiles(d) {
  const files = d.manifest && d.manifest.files;
  if (!files) {
    $("files").innerHTML = `<p class="hint">${d.sources.closed ? "No file list." : "The file list appears when the session closes."}</p>`;
    return;
  }
  const rows = Object.entries(files).map(([name, f]) => {
    const secs = f.last_t_unity != null && f.first_t_unity != null ? f.last_t_unity - f.first_t_unity : null;
    return `<tr><th scope="row" class="mono">${esc(name)}</th><td class="num">${esc((f.rows ?? 0).toLocaleString())}</td>
      <td class="num">${esc(fmtNum((f.bytes || 0) / 1048576, 1))} MB</td><td class="num">${esc(dur(secs))}</td>
      <td class="num">${secs > 0 ? esc(fmtNum(f.rows / secs, 0)) + " /s" : "–"}</td></tr>`;
  }).join("");
  $("files").innerHTML = `<div class="table-wrap"><table class="seg-table"><caption class="sr">Recorded files</caption>
    <thead><tr><th scope="col">File</th><th scope="col">Rows</th><th scope="col">Size</th><th scope="col">Covers</th><th scope="col">Rate</th></tr></thead>
    <tbody>${rows}</tbody></table></div>`;
}

function renderQuest(d) {
  const q = d.questionnaire || [];
  if (!q.length) { $("quest").innerHTML = `<p class="hint">No answers recorded.</p>`; return; }
  const by = {};
  q.forEach((a) => (by[a.condition] = by[a.condition] || []).push(a));
  $("quest").innerHTML = `<div class="q-grid">${Object.entries(by).map(([cond, list]) => {
    const mean = list.reduce((s, a) => s + (a.response || 0), 0) / list.length;
    return `<div class="q-col"><p><span class="tag env-${esc(cond)}">${esc(ENV[cond] || cond)}</span>
      <span class="hint">mean ${esc(fmtNum(mean, 2))} of 7</span></p>
      <table class="seg-table"><caption class="sr">Answers after ${esc(ENV[cond] || cond)}</caption>
      <thead><tr><th scope="col">Item</th><th scope="col">Answer</th><th scope="col">Response time</th></tr></thead><tbody>
      ${list.map((a) => `<tr><th scope="row" class="mono">${esc(a.item)}</th>
        <td><span class="bar" role="img" aria-label="${esc(a.response)} of 7"><i style="width:${(100 * (a.response || 0)) / 7}%"></i></span> <b>${esc(fmtNum(a.response, 0))}</b></td>
        <td class="num${a.rt_ms != null && a.rt_ms < 700 ? " warnc" : ""}" ${a.rt_ms != null && a.rt_ms < 700 ? 'title="Very fast answer"' : ""}>${a.rt_ms == null ? "–" : esc(fmtNum(a.rt_ms / 1000, 1)) + " s"}</td></tr>`).join("")}
      </tbody></table></div>`;
  }).join("")}</div>`;
}

function fillSelect(id, values, labels) {
  const sel = $(id);
  const keep = sel.value;
  sel.innerHTML = `<option value="">All</option>` + values.map((v) => `<option value="${esc(v)}">${esc(labels[v] || human(v))}</option>`).join("");
  sel.value = values.includes(keep) ? keep : "";
}

function setupFilters(d) {
  const uniq = (k) => [...new Set(d.events.map((e) => e[k]).filter((v) => v !== "" && v != null))];
  fillSelect("f-env", uniq("condition"), ENV);
  fillSelect("f-input", uniq("input"), INPUT);
  fillSelect("f-task", uniq("task").filter((t) => t !== "none"), TASK);
  fillSelect("f-phase", uniq("phase"), PHASE);
  fillSelect("f-event", uniq("event").sort(), {});
  fillSelect("f-src", uniq("source"), WHO);
}

function filtered() {
  const q = $("f-q").value.trim().toLowerCase();
  const f = { condition: $("f-env").value, input: $("f-input").value, task: $("f-task").value,
    phase: $("f-phase").value, event: $("f-event").value, source: $("f-src").value };
  const sync = $("f-sync").checked;
  return S.data.events.filter((e) => {
    if (!sync && e.event === "clock_sync" && f.event !== "clock_sync") return false;
    for (const k in f) if (f[k] && e[k] !== f[k]) return false;
    if (q && !`${e.event} ${e.object} ${JSON.stringify(e.details)} ${WHO[e.source] || ""}`.toLowerCase().includes(q)) return false;
    return true;
  });
}

function renderEvents(reset) {
  if (reset) S.shown = PAGE;
  const rows = filtered();
  const show = rows.slice(0, S.shown);
  $("ev-body").innerHTML = show.map((e) => `<tr class="src-${esc(e.source)}">
    <td class="mono">${esc(clock(e.t))}</td><td class="nowrap"><b>${esc(human(e.event))}</b></td><td class="mono">${esc(e.object)}</td>
    <td class="tags">${tags(e)}</td><td><span class="who src-${esc(e.source)}">${esc(WHO[e.source] || e.source)}</span></td>
    <td class="rescell"><div class="res">${detailsText(e.details)}</div></td></tr>`).join("")
    || `<tr><td colspan="6" class="hint">No events match these filters.</td></tr>`;
  $("ev-shown").textContent = rows.length;
  $("ev-live").textContent = `${rows.length} events match.`;
  $("ev-more").hidden = rows.length <= S.shown;
  $("ev-more").textContent = `Show more (${rows.length - S.shown} left)`;
}

function renderLog(d) {
  $("log").innerHTML = d.log && d.log.length ? `<table class="seg-table"><caption class="sr">Collection log entries</caption>
    <thead><tr><th scope="col">When (UTC)</th><th scope="col">Action</th><th scope="col">Notes</th></tr></thead><tbody>
    ${d.log.map((r) => `<tr><td class="mono">${esc(r.utc)}</td><td>${esc(human(r.action))}</td><td class="mono">${esc(r.notes)}</td></tr>`).join("")}
    </tbody></table>` : `<p class="hint">No log entries.</p>`;
}

function render(d) {
  S.data = d;
  const ts = d.events.map((e) => e.t).filter((t) => t != null);
  S.t0 = ts.length ? Math.min(...ts) : 0;
  renderHeader(d); renderTiles(d); renderTimeline(d); renderBlocks(d);
  renderMeta(d); renderFiles(d); renderQuest(d); setupFilters(d); renderEvents(true); renderLog(d);
  const first = d.segments.findIndex((s) => s.task !== "practice");
  if (first >= 0) select(first);
}

// ------------------------------------------------------------------ load
function params() {
  const u = new URLSearchParams(location.search);
  return { pid: (u.get("pid") || "").toUpperCase(), sid: (u.get("sid") || "").toUpperCase() };
}

async function loadList(cur) {
  try {
    const list = await (await fetch("/api/sessions")).json();
    const sel = $("s-switch");
    sel.innerHTML = list.map((r) => `<option value="${esc(r.participant_id)}/${esc(r.session_id)}">${esc(r.participant_id)} · ${esc(r.session_id)} — ${esc(r.date || "")} ${esc(r.status || "")}</option>`).join("");
    sel.value = `${cur.pid}/${cur.sid}`;
    if (!cur.pid && list.length) location.replace(`?pid=${list[0].participant_id}&sid=${list[0].session_id}`);
  } catch { /* switcher is optional */ }
}

async function load() {
  const p = params();
  loadList(p);
  if (!p.pid) { $("s-sub").textContent = "No session chosen."; return; }
  try {
    const r = await fetch(`/api/sessions/${encodeURIComponent(p.pid)}/${encodeURIComponent(p.sid)}`);
    if (!r.ok) throw new Error((await r.json().catch(() => ({}))).detail || `HTTP ${r.status}`);
    render(await r.json());
  } catch (e) {
    $("s-error").hidden = false;
    $("s-error").textContent = `Could not load ${p.pid} ${p.sid}: ${e.message}`;
    $("s-sub").textContent = "Not found";
  }
}

// ------------------------------------------------------------------ wire up
document.addEventListener("click", (e) => {
  const el = e.target.closest("[data-seg]");
  if (el) select(Number(el.dataset.seg));
});
document.addEventListener("keydown", (e) => {
  const row = e.target.closest && e.target.closest("tr[data-seg]");
  if (row && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); select(Number(row.dataset.seg)); }
  const typing = /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement?.tagName);
  if (typing) return;
  if (e.key === "/") { e.preventDefault(); $("f-q").focus(); }
  if (e.key === "t" || e.key === "T") toggleTheme();
  if ((e.key === "ArrowRight" || e.key === "ArrowLeft") && S.data && S.selected != null) {
    const n = S.selected + (e.key === "ArrowRight" ? 1 : -1);
    if (n >= 0 && n < S.data.segments.length) { select(n); document.querySelector(`.tl-seg[data-seg="${n}"]`)?.focus(); }
  }
});
for (const id of ["f-env", "f-input", "f-task", "f-phase", "f-event", "f-src", "f-sync"]) $(id).addEventListener("input", () => renderEvents(true));
let qt;
$("f-q").addEventListener("input", () => { clearTimeout(qt); qt = setTimeout(() => renderEvents(true), 120); });
$("f-clear").addEventListener("click", () => {
  for (const id of ["f-env", "f-input", "f-task", "f-phase", "f-event", "f-src", "f-q"]) $(id).value = "";
  $("f-sync").checked = false;
  renderEvents(true);
});
$("ev-more").addEventListener("click", () => { S.shown += PAGE; renderEvents(false); });
$("s-switch").addEventListener("change", (e) => {
  const [pid, sid] = e.target.value.split("/");
  location.href = `?pid=${pid}&sid=${sid}`;
});
function toggleTheme() {
  const cur = document.documentElement.dataset.theme || "dark";
  const next = cur === "dark" ? "light" : "dark";
  document.documentElement.dataset.theme = next;
  try { localStorage.setItem("tether.theme", next); } catch { /* private mode */ }
}
$("btn-theme").addEventListener("click", toggleTheme);
load();
