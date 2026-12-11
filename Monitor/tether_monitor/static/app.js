// Tether Monitor dashboard: state, API calls, WebSocket feed and wiring.
import { LineChart, WINDOWS } from "./charts.js";
import { IslandMap } from "./map.js";

const $ = (id) => document.getElementById(id);

// ------------------------------------------------------------------ plain-language labels
const PHASES = { waiting: "Waiting", instructions: "Instructions", practice: "Practice", task: "Task",
  break: "Break", questionnaire: "Questionnaire", end: "Finished" };
const CONDITIONS = { high: "High", low: "Low", none: "-" };
const TASKS = { none: "-", practice: "Practice", manipulation: "Manipulation", navigation: "Navigation",
  collab_human_only: "Collab: human only", collab_human_plus_agent: "Collab: human + agent",
  collab_agent_continuation: "Collab: agent continues alone" };
const COLLAB_SHORT = { collab_human_only: "Human only", collab_human_plus_agent: "Human + agent",
  collab_agent_continuation: "Agent continues alone" };
const COLLAB_IDS = ["collab_agent_continuation", "collab_human_only", "collab_human_plus_agent"]; // sorted
const INPUTS = { controllers: "Controllers", hands: "Hands" };
const SOURCES = { human: "Participant", agent: "Agent", operator: "Researcher", system: "System" };
const MAX_EVENTS = 400;
const ACTIVITY = { practice: "Practice", manipulation: "Sorting", navigation: "Markers",
  collab_human_only: "Tower · on their own", collab_human_plus_agent: "Tower · with Pip on request",
  collab_agent_continuation: "Tower · Pip continues alone" };
const ENVS = { high: "High immersion (island)", low: "Low immersion (room)", none: "No environment" };

// ------------------------------------------------------------------ state
const S = {
  server: null,          // last /api/state (or WS "state")
  status: null,          // last status message from the headset
  wsOpen: false,
  participants: [],
  paused: false,
  dismissedSession: sessionStorage.getItem("tether.dismissed"), // "P001/S01" once the after-session card is closed
  sessionKey: null,
  edited: false,         // order editor overrides the computed plan
  events: [],
  filter: "all",
  query: "",
  ctx: { env: "", input: "", task: "", sync: false },
  sessions: [],
  open: new Set(),       // expanded event rows (by key)
  reportIssuesOnly: true,
};

// ------------------------------------------------------------------ API
async function api(method, path, body) {
  let res;
  try {
    res = await fetch(path, {
      method, headers: body ? { "Content-Type": "application/json" } : {},
      body: body ? JSON.stringify(body) : undefined,
    });
  } catch {
    return { ok: false, status: 0, data: null, message: "Cannot reach the monitor program. Is it still running?" };
  }
  let data = null;
  try { data = await res.json(); } catch { /* empty body */ }
  let message = "";
  const d = data && data.detail;
  if (typeof d === "string") message = d;
  else if (Array.isArray(d)) message = d.map((x) => x.msg || String(x)).join("; ");
  else if (data && typeof data.message === "string") message = data.message;
  return { ok: res.ok, status: res.status, data, message };
}

async function refreshState() {
  const r = await api("GET", "/api/state");
  if (r.ok) applyState(r.data);
}

async function loadParticipants() {
  const r = await api("GET", "/api/participants");
  if (r.ok && Array.isArray(r.data)) S.participants = r.data;
  renderParticipantSelect();
}

// ------------------------------------------------------------------ WebSocket
let wsDelay = 500;
function connectWS() {
  const ws = new WebSocket(`${location.protocol === "https:" ? "wss:" : "ws:"}//${location.host}/ws`);
  ws.onopen = () => { S.wsOpen = true; wsDelay = 500; renderBanner(); };
  ws.onmessage = (e) => {
    let m;
    try { m = JSON.parse(e.data); } catch { return; }
    onMessage(m);
  };
  ws.onclose = () => {
    S.wsOpen = false;
    renderBanner();
    setTimeout(connectWS, wsDelay);
    wsDelay = Math.min(wsDelay * 2, 5000);
  };
}

function onMessage(m) {
  switch (m.type) {
    case "state": applyState(m); break;
    case "status": S.status = m; renderStatus(); break;
    case "sample": onSample(m); break;
    case "event": addEvent(m); break;
    case "connection":
      if (S.server) { S.server.connected = m.connected; S.server.device = m.device; }
      S.status = null;
      renderAll();
      refreshState();
      break;
    case "session_closed": refreshState(); break;
    default: break;
  }
}

// ------------------------------------------------------------------ live data
const charts = {
  head: new LineChart($("ch-head"), { series: [{ key: "v" }], minRange: 0.5, decimals: 2, unit: " m/s" }),
  ang: new LineChart($("ch-ang"), { series: [{ key: "v" }], minRange: 60, decimals: 0, unit: "°/s" }),
  ctrl: new LineChart($("ch-ctrl"), { series: [{ key: "l", label: "L" }, { key: "r", label: "R", dash: [5, 4] }],
    minRange: 0.5, decimals: 2, unit: "" }),
};
const map = new IslandMap($("map"));
const now = () => performance.now() / 1000;

function onSample(m, at) {
  const t = at ?? now();
  charts.head.push("v", t, m.head?.speed);
  charts.ang.push("v", t, m.head?.ang_speed);
  charts.ctrl.push("l", t, m.left?.speed);
  charts.ctrl.push("r", t, m.right?.speed);
  map.setSample(m, t);
  const f = (v, d) => (typeof v === "number" ? v.toFixed(d) : "-");
  $("now-head").textContent = `${f(m.head?.speed, 2)} m/s`;
  $("now-ang").textContent = `${f(m.head?.ang_speed, 0)} °/s`;
  $("now-ctrl").textContent = `L ${f(m.left?.speed, 2)} · R ${f(m.right?.speed, 2)} m/s`;
  $("gaze-target").textContent = m.gaze?.hit ? String(m.gaze.hit) : "Nothing";
  if (m.hands) setHandLights(!!m.hands.left?.tracked, !!m.hands.right?.tracked);
}

let frame = 0;
function loop() {
  if (frame++ % 2 === 0) { // ~30 fps is plenty for 20 Hz data
    const t = now();
    charts.head.draw(t); charts.ang.draw(t); charts.ctrl.draw(t);
    map.draw(t);
  }
  requestAnimationFrame(loop);
}

function clearLive() {
  Object.values(charts).forEach((c) => c.clear());
  map.clear();
  S.events = [];
  S.open.clear();
  S.paused = false;
  renderEvents();
}

// A reloaded page backfills the charts, map trail and event log from the monitor's live files.
async function backfill() {
  const r = await api("GET", "/api/recent");
  if (!r.ok || !r.data) return;
  const { samples = [], events = [], sample_age_s: age } = r.data;
  if (samples.length && typeof age === "number") {
    const last = samples[samples.length - 1].t;
    const t = now();
    for (const m of samples) if (typeof m.t === "number") onSample(m, t - age - (last - m.t));
  }
  if (events.length && !S.events.length) {
    for (const m of events) addEvent(m, typeof m.t_utc_ms === "number" ? new Date(m.t_utc_ms) : new Date());
    renderEvents();
    renderSession();
  }
}

// ------------------------------------------------------------------ events
let evSeq = 0;
function addEvent(m, at) {
  if (m.event === "app_paused") S.paused = true;
  if (m.event === "app_resumed") S.paused = false;
  S.events.unshift({ ...m, _at: at || new Date(), _k: ++evSeq });
  if (S.events.length > MAX_EVENTS) S.events.length = MAX_EVENTS;
  if (!at && eventMatches(S.events[0])) {
    const list = $("ev-list");
    const li = eventRow(S.events[0]);
    li.classList.add("fresh");
    list.prepend(li);
    while (list.children.length > MAX_EVENTS) list.lastChild.remove();
    $("ev-empty").hidden = true;
  }
  if (!at) renderEventCounts(true);
  if (m.event === "app_paused" || m.event === "app_resumed") renderSession();
}

function eventText(e) {
  return [e.event, e.object_id, e.action_source, e.task_id, e.phase, e.details_json].join(" ").toLowerCase();
}

function eventMatches(e) {
  const src = SOURCES[e.action_source] ? e.action_source : "system";
  if (!S.ctx.sync && e.event === "clock_sync") return false;
  if (S.ctx.env && e.condition_id !== S.ctx.env) return false;
  if (S.ctx.input && e.input_mode !== S.ctx.input) return false;
  if (S.ctx.task && e.task_id !== S.ctx.task) return false;
  return (S.filter === "all" || src === S.filter) && (!S.query || eventText(e).includes(S.query));
}

function ctxTags(e) {
  const wrap = document.createElement("span");
  wrap.className = "ctx";
  const add = (text, cls) => { if (!text) return; const t = document.createElement("span"); t.className = `ctag ${cls || ""}`; t.textContent = text; wrap.append(t); };
  if (e.condition_id && e.condition_id !== "none") add(e.condition_id === "high" ? "High" : "Low", `env-${e.condition_id}`);
  add(INPUTS[e.input_mode]);
  if (e.task_id && e.task_id !== "none") add(ACTIVITY[e.task_id] || e.task_id);
  else if (e.phase) add(PHASES[e.phase] || e.phase, "muted");
  return wrap;
}

function syncTaskOptions() {
  const sel = $("ev-task");
  const have = new Set([...sel.options].map((o) => o.value));
  for (const e of S.events) {
    if (e.task_id && e.task_id !== "none" && !have.has(e.task_id)) {
      have.add(e.task_id);
      sel.append(new Option(ACTIVITY[e.task_id] || e.task_id, e.task_id));
    }
  }
}

function renderEventCounts(bump) {
  const n = { all: S.events.length, human: 0, agent: 0, operator: 0, system: 0 };
  for (const e of S.events) n[SOURCES[e.action_source] ? e.action_source : "system"]++;
  for (const chip of $("ev-filters").children) {
    let c = chip.querySelector(".n");
    if (!c) { c = document.createElement("span"); c.className = "n"; chip.append(c); }
    c.textContent = n[chip.dataset.src] ?? 0;
  }
  const count = $("ev-count");
  count.textContent = S.events.length;
  if (bump) { count.classList.remove("bump"); void count.offsetWidth; count.classList.add("bump"); }
}

function highlight(el, text) {
  const q = S.query;
  const i = q ? text.toLowerCase().indexOf(q) : -1;
  if (i < 0) { el.textContent = text; return; }
  const mk = document.createElement("mark");
  mk.textContent = text.slice(i, i + q.length);
  el.append(text.slice(0, i), mk, text.slice(i + q.length));
}

function eventRow(e) {
  const li = document.createElement("li");
  const t = document.createElement("span");
  t.className = "t";
  t.textContent = e._at.toLocaleTimeString([], { hour12: false });
  const body = document.createElement("span");
  body.className = "e";
  const b = document.createElement("b");
  const name = String(e.event || "event").replace(/_/g, " ");
  highlight(b, name.charAt(0).toUpperCase() + name.slice(1));
  body.append(b);
  let extra = e.object_id || "";
  if (e.event === "trial_marked_bad") {
    try { extra = JSON.parse(e.details_json || "{}").reason || ""; } catch { /* keep */ }
  }
  if (extra) {
    const o = document.createElement("span");
    o.className = "obj";
    highlight(o, String(extra));
    body.append(o);
  }
  body.append(ctxTags(e));
  const src = document.createElement("span");
  const s = SOURCES[e.action_source] ? e.action_source : "system";
  src.className = `src ${s}`;
  src.textContent = SOURCES[s];
  li.append(t, body, src);
  li.title = "Select for details";
  li.tabIndex = 0;
  li.setAttribute("aria-expanded", "false");
  li.setAttribute("aria-label", `${t.textContent} ${b.textContent} ${extra || ""} by ${SOURCES[s]}${e.condition_id && e.condition_id !== "none" ? ", " + ENVS[e.condition_id] : ""}${e.input_mode ? ", " + (INPUTS[e.input_mode] || e.input_mode) : ""}`);
  const toggle = () => {
    const open = li.querySelector(".detail");
    if (open) { open.remove(); S.open.delete(e._k); li.setAttribute("aria-expanded", "false"); return; }
    S.open.add(e._k);
    li.setAttribute("aria-expanded", "true");
    const d = document.createElement("div");
    d.className = "detail";
    let details = e.details_json;
    try { details = JSON.stringify(JSON.parse(e.details_json || "{}"), null, 1); } catch { /* raw */ }
    const rows = [["phase", e.phase], ["task", e.task_id], ["immersion", e.condition_id], ["input", e.input_mode],
      ["object", e.object_id], ["delegation", e.delegation_permission], ["frame", e.frame],
      ["t_unity", typeof e.t_unity === "number" ? e.t_unity.toFixed(3) : e.t_unity]]
      .filter(([, v]) => v !== undefined && v !== "" && v !== null && v !== "none");
    d.textContent = rows.map(([k, v]) => `${k.padEnd(11)}${v}`).join("\n")
      + (details && details !== "{}" ? `\n${"details".padEnd(11)}${details}` : "");
    li.append(d);
  };
  li.addEventListener("click", toggle);
  li.addEventListener("keydown", (ev) => { if (ev.key === "Enter" || ev.key === " ") { ev.preventDefault(); toggle(); } });
  if (S.open.has(e._k)) toggle();
  return li;
}

function renderEvents() {
  syncTaskOptions();
  const list = $("ev-list");
  list.replaceChildren(...S.events.filter(eventMatches).map(eventRow));
  $("ev-empty").hidden = list.children.length > 0;
  $("ev-empty").textContent = !S.events.length ? "No events yet."
    : S.query ? `Nothing matches "${S.query}".` : "No events from this source yet.";
  renderEventCounts(false);
}

$("ev-search").addEventListener("input", (e) => {
  S.query = e.target.value.trim().toLowerCase();
  renderEvents();
});

$("ev-filters").addEventListener("click", (e) => {
  const chip = e.target.closest(".chip");
  if (!chip) return;
  S.filter = chip.dataset.src;
  for (const c of $("ev-filters").children) { c.classList.toggle("on", c === chip); c.setAttribute("aria-pressed", String(c === chip)); }
  renderEvents();
});

for (const [id, key] of [["ev-env", "env"], ["ev-input", "input"], ["ev-task", "task"]]) {
  $(id).addEventListener("input", (e) => { S.ctx[key] = e.target.value; renderEvents(); });
}
$("ev-sync").addEventListener("input", (e) => { S.ctx.sync = e.target.checked; renderEvents(); });

// ------------------------------------------------------------------ stored sessions
function sessionHref(pid, sid) { return `/session.html?pid=${encodeURIComponent(pid)}&sid=${encodeURIComponent(sid)}`; }

async function loadSessions() {
  const r = await api("GET", "/api/sessions");
  S.sessions = r.ok && Array.isArray(r.data) ? r.data : [];
  renderSessions();
}

function renderSessions() {
  const q = $("sess-filter").value.trim().toUpperCase();
  const live = S.server?.session && !S.server.session.ended ? `${S.server.session.participant_id}/${S.server.session.session_id}` : null;
  const rows = S.sessions.filter((r) => !q || `${r.participant_id} ${r.session_id} ${r.date || ""}`.toUpperCase().includes(q));
  const list = $("sess-list");
  list.replaceChildren(...rows.slice(0, 40).map((r) => {
    const li = document.createElement("li");
    const a = document.createElement("a");
    a.href = sessionHref(r.participant_id, r.session_id);
    a.className = "sess";
    const isLive = live === `${r.participant_id}/${r.session_id}`;
    const order = [r.condition_order === "HL" ? "High → Low" : r.condition_order === "LH" ? "Low → High" : "",
      r.input_order === "HC" ? "Hands first" : r.input_order === "CH" ? "Controllers first" : ""].filter(Boolean).join(" · ");
    a.innerHTML = "";
    const who = document.createElement("b"); who.textContent = `${r.participant_id} · ${r.session_id}`;
    const sub = document.createElement("span"); sub.className = "sub"; sub.textContent = [r.date, order].filter(Boolean).join(" · ");
    const st = document.createElement("span");
    st.className = `st ${isLive ? "rec" : r.status === "verified" ? "ok" : ""}`;
    st.textContent = isLive ? "recording" : r.status || "";
    a.append(who, sub, st);
    a.setAttribute("aria-label", `Open ${r.participant_id} session ${r.session_id}, ${sub.textContent}, ${st.textContent}`);
    li.append(a);
    return li;
  }));
  $("sess-empty").hidden = rows.length > 0;
}
$("sess-filter").addEventListener("input", renderSessions);
$("sess-refresh").addEventListener("click", loadSessions);

// ------------------------------------------------------------------ rendering
function applyState(st) {
  const { type, ...rest } = st;
  S.server = rest;
  // Headset status comes only from live WS "status" messages (~1/s): the server keeps the last
  // status after a disconnect, so the copy in /api/state can be stale.
  const s = rest.session;
  const key = s ? `${s.participant_id}/${s.session_id}` : null;
  if (key && key !== S.sessionKey && !s.ended) clearLive();
  const endedKey = s ? `${key}/${s.ended}` : null;
  if (endedKey !== S.sessionEndKey) { S.sessionEndKey = endedKey; loadSessions(); }  // a session started or ended
  S.sessionKey = key;
  renderAll();
}

function renderAll() {
  renderConnection();
  renderStatus();
  renderSession();
  renderBanner();
  if (S.sessions.length) renderSessions();
}

function setHandLights(left, right) {
  for (const [id, on] of [["light-left", left], ["light-right", right]]) {
    const el = $(id);
    el.classList.toggle("on", on);
    el.classList.toggle("dim", !on);
    el.firstElementChild.className = `dot ${on ? "on" : "off"}`;
    el.title = on ? "Tracked" : "Not tracked";
  }
}

function renderConnection() {
  const st = S.server;
  const connected = !!st?.connected;
  const code = st?.pair || "----";
  const pc = $("pair-code");
  if (pc.dataset.code !== code) { // animate each digit in when the code changes
    pc.dataset.code = code;
    pc.replaceChildren(...[...code].map((ch, i) => {
      const d = document.createElement("span");
      d.className = "d"; d.textContent = ch; d.style.animationDelay = `${i * 60}ms`;
      return d;
    }));
  }
  $("pair").classList.toggle("connected", connected);
  $("pair-hint").textContent = connected ? "Headset paired: the headset shows the same code." : "Put on the headset and start Tether: it pairs automatically and shows this code.";
  const status = $("conn-status");
  status.replaceChildren();
  const dot = document.createElement("span");
  dot.className = `dot ${connected ? "on" : "err"}`;
  status.append(dot, connected ? "Connected" : "Not connected");
  const d = st?.device;
  $("conn-device").textContent = d ? `${d.device_id} · ${d.device_model || "?"}` : "-";
  $("conn-device").title = d ? `App ${d.app_version || "?"}` : "";

  const pill = $("pill-headset");
  pill.className = `pill ${connected ? "on" : "off"}`;
  pill.textContent = connected ? `Headset: ${d?.device_id || "connected"}` : "Headset: not connected";
}

function renderStatus() {
  const st = S.server?.connected ? S.status : null;
  const fps = $("conn-fps"), lost = $("conn-lost");
  if (st && typeof st.fps === "number") {
    fps.textContent = Math.round(st.fps);
    fps.className = `big ${st.fps < 72 ? "bad" : st.fps < 85 ? "meh" : ""}`;
    $("m-fps").style.width = `${Math.min(100, (st.fps / 90) * 100)}%`;
  } else { fps.textContent = "-"; fps.className = "big"; $("m-fps").style.width = "0"; }
  if (st && typeof st.tracking_lost_pct === "number") {
    lost.textContent = st.tracking_lost_pct.toFixed(1);
    lost.className = `big ${st.tracking_lost_pct > 20 ? "bad" : st.tracking_lost_pct > 5 ? "meh" : ""}`;
    $("m-lost").style.width = `${Math.min(100, st.tracking_lost_pct)}%`;
  } else { lost.textContent = "-"; lost.className = "big"; $("m-lost").style.width = "0"; }
  $("conn-input").textContent = st ? INPUTS[st.input_mode] || st.input_mode || "-" : "-";
  map.setInputMode(st?.input_mode || null);
  if (st?.hands_tracked) setHandLights(!!st.hands_tracked.left, !!st.hands_tracked.right);
  else if (!st) setHandLights(false, false);

  $("p-phase").textContent = st ? PHASES[st.phase] || st.phase || "-" : "-";
  $("p-cond").textContent = st ? CONDITIONS[st.condition_id] || st.condition_id || "-" : "-";
  $("p-task").textContent = st ? TASKS[st.task_id] || st.task_id || "-" : "-";
  const s = S.server?.session;
  const now = $("now-line");
  const known = st || (S.server?.connected ? S.server.status : null);   // last status the server saw
  if (s && !s.ended && !known) {
    now.textContent = `${s.participant_id} · ${s.session_id} is recording; waiting for live status from the headset.`;
    now.className = "now";
  } else if (known && s && !s.ended) {
    const st = known;
    const env = ENVS[st.condition_id] || "";
    const what = st.task_id && st.task_id !== "none" ? (ACTIVITY[st.task_id] || st.task_id) : (PHASES[st.phase] || st.phase || "");
    const inp = INPUTS[st.input_mode] ? `using ${INPUTS[st.input_mode].toLowerCase()}` : "";
    const text = [`${s.participant_id} is on ${what}`, env && `in ${env}`, inp].filter(Boolean).join(", ") + (S.paused ? " (paused)" : "");
    const stale = !S.status ? " · last known" : "";
    if (now.textContent !== text + stale) now.textContent = text + stale;
    now.className = `now env-${st.condition_id || "none"}`;
  } else {
    now.textContent = s && s.ended ? `${s.participant_id} · ${s.session_id} has ended.` : "No session running.";
    now.className = "now";
  }
  const p = st && typeof st.progress === "number" ? Math.max(0, Math.min(1, st.progress)) : null;
  $("p-pct").textContent = p === null ? "-" : `${Math.round(p * 100)}%`;
  $("p-bar").style.width = `${(p || 0) * 100}%`;
}

function renderBanner() {
  const b = $("banner");
  const s = S.server?.session;
  if (!S.wsOpen) {
    b.textContent = "Lost contact with the monitor program. Reconnecting…";
    b.hidden = false;
  } else if (s && !s.ended && !S.server.connected) {
    b.textContent = "Headset disconnected. It keeps recording on its own; waiting for it to reconnect.";
    b.hidden = false;
  } else b.hidden = true;
}

function renderSession() {
  const s = S.server?.session;
  const key = s ? `${s.participant_id}/${s.session_id}` : null;
  const active = s && !s.ended;
  const after = s && s.ended && S.dismissedSession !== key;
  $("card-setup").hidden = active || after;
  $("card-controls").hidden = !active;
  $("card-after").hidden = !after;

  const pill = $("pill-session");
  if (active) {
    const unconfirmed = s.state !== "recording";
    pill.className = `pill ${unconfirmed ? "warn" : S.paused ? "paused" : "rec"}`;
    pill.textContent = `${unconfirmed ? "Starting" : S.paused ? "Paused" : "Recording"} ${s.participant_id} · ${s.session_id}`;
    $("ctl-who").textContent = `${s.participant_id} · ${s.session_id}`;
    $("ctl-open").href = sessionHref(s.participant_id, s.session_id);
    const tag = $("ctl-state");
    tag.textContent = unconfirmed ? "headset has not confirmed" : S.paused ? "paused" : "recording";
    tag.className = `tag ${unconfirmed ? "warn" : S.paused ? "warn" : "rec"}`;
    // Paused/recording is only known from events seen live (a reload or WS blip can miss them), so
    // both buttons stay usable; the headset acks a redundant pause/resume harmlessly.
    $("btn-resume").classList.toggle("primary", S.paused);
    $("btn-force").hidden = !!S.server.connected;
  } else if (s) {
    pill.className = "pill idle";
    pill.textContent = `Ended ${s.participant_id} · ${s.session_id}`;
    $("after-who").textContent = `${s.participant_id} · ${s.session_id}`;
    $("after-open").href = sessionHref(s.participant_id, s.session_id);
    renderSteps();
  } else {
    pill.className = "pill idle";
    pill.textContent = "No session";
  }
  $("btn-start").disabled = !S.server?.connected;
  $("btn-start").title = S.server?.connected ? "" : "Connect the headset first.";
}

function showMsg(id, text, kind = "ok") {
  const el = $(id);
  el.textContent = text;
  el.className = `msg ${kind}`;
  el.hidden = !text;
}

// ------------------------------------------------------------------ dialog
function ask({ title, body, ok = "OK", danger = false, reason = false }) {
  const dlg = $("dlg");
  $("dlg-title").textContent = title;
  $("dlg-body").textContent = body;
  $("dlg-ok").textContent = ok;
  $("dlg-ok").className = `btn ${danger ? "danger" : "primary"}`;
  $("dlg-reason-wrap").hidden = !reason;
  $("dlg-reason").value = "";
  return new Promise((resolve) => {
    // Resolve from the form submit (synchronous, carries the button pressed) rather than relying
    // only on the "close" event, which some Chromium builds do not always deliver.
    const form = dlg.querySelector("form");
    let done = false;
    const finish = (ok) => {
      if (done) return;
      done = true;
      form.removeEventListener("submit", onSubmit);
      dlg.removeEventListener("cancel", onCancel);
      dlg.removeEventListener("close", onClose);
      $("dlg-cancel").removeEventListener("click", onCancelClick);
      if (dlg.open) dlg.close(ok ? "ok" : "cancel");
      resolve({ ok, reason: $("dlg-reason").value.trim() });
    };
    // Cancel is type="button", so Enter (implicit submission, e.g. in the reason box) means OK.
    const onSubmit = (e) => { e.preventDefault(); finish(e.submitter ? e.submitter.value === "ok" : true); };
    const onCancelClick = () => finish(false);
    const onCancel = (e) => { e.preventDefault(); finish(false); };
    const onClose = () => finish(dlg.returnValue === "ok");
    form.addEventListener("submit", onSubmit);
    dlg.addEventListener("cancel", onCancel);
    dlg.addEventListener("close", onClose);
    $("dlg-cancel").addEventListener("click", onCancelClick);
    dlg.returnValue = "cancel";
    dlg.showModal();
    (reason ? $("dlg-reason") : $("dlg-cancel")).focus();
  });
}

async function busy(btn, fn) {
  btn.disabled = true;
  btn.classList.add("busy");
  try { return await fn(); } finally { btn.classList.remove("busy"); btn.disabled = false; renderSession(); }
}

// ------------------------------------------------------------------ session setup
function counterbalance(seq) { // mirrors store.counterbalance
  const cond = seq % 2 === 1 ? "HL" : "LH";
  const inp = Math.floor((seq - 1) / 2) % 2 === 0 ? "CH" : "HC";
  return { cond, inp, collab: permutations(COLLAB_IDS)[(seq - 1) % 6] };
}

function permutations(a) {
  if (a.length <= 1) return [a.slice()];
  return a.flatMap((x, i) => permutations([...a.slice(0, i), ...a.slice(i + 1)]).map((p) => [x, ...p]));
}

const PID_RE = /^P[0-9]{3}$/;


function selectedPid() {
  const v = $("f-participant").value;
  return v === "__new" ? $("f-new-pid").value.trim().toUpperCase() : v;
}

function computedPlan() {
  const pid = selectedPid();
  if (!PID_RE.test(pid)) return null;
  const row = S.participants.find((r) => r.participant_id === pid);
  return { pid, sn: Number(row?.next_session_number) || 1, ...counterbalance(Number(pid.slice(1))) };
}

function renderParticipantSelect() {
  const sel = $("f-participant");
  const prev = sel.value;
  const opts = S.participants.map((r) => {
    const o = document.createElement("option");
    o.value = r.participant_id;
    o.textContent = `${r.participant_id} · next session S${String(r.next_session_number).padStart(2, "0")}`
      + (r.last_status ? ` (last: ${r.last_status.replace(/_/g, " ")})` : "");
    return o;
  });
  const n = document.createElement("option");
  n.value = "__new";
  n.textContent = "+ New participant…";
  sel.replaceChildren(...opts, n);
  sel.value = [...sel.options].some((o) => o.value === prev) ? prev : (opts.length ? opts[opts.length - 1].value : "__new");
  if (!$("f-new-pid").value) {
    const used = S.participants.map((r) => Number(r.participant_id.slice(1))).filter((x) => x < 999);
    $("f-new-pid").placeholder = `P${String((used.length ? Math.max(...used) : 0) + 1).padStart(3, "0")}`;
  }
  onParticipantChange();
}

function collabLabel(order) { return order.map((t) => COLLAB_SHORT[t]).join(" → "); }

function onParticipantChange() {
  $("f-new-wrap").hidden = $("f-participant").value !== "__new";
  const row = S.participants.find((r) => r.participant_id === selectedPid());
  if (row) $("f-kind").value = Number(row.next_session_number) > 1 ? "follow_up" : "enrolment";
  resetOrder();
}

function resetOrder() {
  S.edited = false;
  const p = computedPlan();
  if (p) {
    $("o-cond").value = p.cond;
    $("o-input").value = p.inp;
    $("o-collab").value = p.collab.join(",");
    $("o-sn").value = p.sn;
  }
  renderPlan();
}

function currentOrder() {
  return { cond: $("o-cond").value, inp: $("o-input").value, collab: $("o-collab").value.split(","),
    sn: Number($("o-sn").value) };
}

function renderPlan() {
  const p = computedPlan();
  const view = $("order-view");
  $("order-pid").textContent = p ? p.pid : "-";
  if (!p) {
    $("order-sn").textContent = "-";
    const li = document.createElement("li");
    li.textContent = "Choose or type a participant ID to see the plan.";
    view.replaceChildren(li);
    $("order-edit").disabled = true;
    return;
  }
  $("order-edit").disabled = false;
  const o = S.edited ? currentOrder() : { cond: p.cond, inp: p.inp, collab: p.collab, sn: p.sn };
  $("order-sn").textContent = `S${String(o.sn).padStart(2, "0")}`;
  const line = (label, text, changed) => {
    const li = document.createElement("li");
    li.append(`${label}: `);
    const b = document.createElement("b");
    b.textContent = text;
    li.append(b);
    if (changed) {
      const e = document.createElement("span");
      e.className = "edited";
      e.textContent = "edited";
      li.append(e);
    }
    return li;
  };
  view.replaceChildren(
    line("Immersion", o.cond === "HL" ? "High → Low" : "Low → High", o.cond !== p.cond),
    line("Input", o.inp === "CH" ? "Controllers → Hands" : "Hands → Controllers", o.inp !== p.inp),
    line("Collaboration", collabLabel(o.collab), o.collab.join() !== p.collab.join()),
  );
}

function initSetup() {
  $("o-collab").replaceChildren(...permutations(COLLAB_IDS).map((perm) => {
    const o = document.createElement("option");
    o.value = perm.join(",");
    o.textContent = collabLabel(perm);
    return o;
  }));
  $("f-participant").addEventListener("change", onParticipantChange);
  $("f-new-pid").addEventListener("input", () => {
    const v = $("f-new-pid").value.trim().toUpperCase();
    $("f-new-pid").classList.toggle("invalid", v.length >= 4 && !PID_RE.test(v));
    resetOrder();
  });
  $("order-edit").addEventListener("click", () => {
    const ed = $("order-editor");
    ed.hidden = !ed.hidden;
    $("order-edit").textContent = ed.hidden ? "Edit" : "Done";
  });
  $("order-reset").addEventListener("click", resetOrder);
  for (const id of ["o-cond", "o-input", "o-collab", "o-sn"]) {
    $(id).addEventListener("input", () => { S.edited = true; renderPlan(); });
  }
  $("setup-form").addEventListener("submit", (e) => { e.preventDefault(); startSession(); });
}

async function startSession() {
  const pid = selectedPid();
  if (!PID_RE.test(pid)) return showMsg("setup-msg", "Participant ID must be the letter P and 3 digits, e.g. P001. Do not use names.", "err");
  const body = {
    participant_id: pid, session_kind: $("f-kind").value,
    short_instructions: $("f-short").checked, agent_continuation_enabled: $("f-agent").checked,
  };
  const p = computedPlan();
  if (S.edited && p) {
    const o = currentOrder();
    if (o.cond !== p.cond) body.condition_order = o.cond;
    if (o.inp !== p.inp) body.input_order = o.inp;
    if (o.collab.join() !== p.collab.join()) body.collab_order = o.collab;
    if (o.sn !== p.sn) {
      if (!Number.isInteger(o.sn) || o.sn < 1 || o.sn > 99) return showMsg("setup-msg", "Session number must be 1 to 99.", "err");
      body.session_number = o.sn;
    }
  }
  showMsg("setup-msg", "");
  await busy($("btn-start"), async () => {
    const r = await api("POST", "/api/session/start", body);
    if (r.ok) {
      clearLive();
      showMsg("setup-msg", "");
      showMsg("ctl-msg", `Session ${r.data.meta.session_id} started for ${pid}. Saving to ${r.data.raw_folder}.`, "ok");
    } else if (r.status === 504) {
      clearLive();
      showMsg("ctl-msg", `${r.message}`, "warn");
    } else {
      const prefix = { 409: "Cannot start: ", 422: "Please fix: ", 502: "" }[r.status] ?? "Could not start: ";
      showMsg("setup-msg", prefix + (r.message || `error ${r.status}`), "err");
    }
    await refreshState();
    loadParticipants();
  });
}

// ------------------------------------------------------------------ session controls
async function sessionAction(action, btn, body) {
  return busy(btn, async () => {
    const r = await api("POST", `/api/session/${action}`, body || {});
    if (r.ok && r.data?.ok !== false) {
      const done = { pause: "Paused.", resume: "Resumed.", skip_task: "Task skipped.", mark_bad: "Trial marked bad.",
        end: "Session ended." }[action];
      showMsg("ctl-msg", `Headset confirmed: ${done}${r.data?.message ? ` ${r.data.message}` : ""}`, "ok");
    } else if (r.ok) {
      showMsg("ctl-msg", `The headset refused: ${r.message || "no reason given"}.`, "err");
    } else {
      showMsg("ctl-msg", r.message || `Error ${r.status}`, r.status === 504 ? "warn" : "err");
    }
    await refreshState();
    return r;
  });
}

async function forceEnd() {
  const a = await ask({
    title: "Force end the session?",
    body: "Use this only when the headset is not responding (battery died, app closed, out of Wi-Fi).\n\n"
      + "The session is closed on this laptop. Everything already recorded on the headset is kept there; "
      + "pull and verify it once the headset is back.",
    ok: "Force end", danger: true,
  });
  if (!a.ok) return;
  const r = await api("POST", "/api/session/end", { force: true });
  showMsg("ctl-msg", r.ok ? r.data.message : r.message || `Error ${r.status}`, r.ok ? "warn" : "err");
  if (r.ok) showMsg("after-msg", `${r.data.message} The headset copy is kept.`, "warn");
  await refreshState();
}

function initControls() {
  $("btn-pause").addEventListener("click", (e) => sessionAction("pause", e.currentTarget));
  $("btn-resume").addEventListener("click", (e) => sessionAction("resume", e.currentTarget));
  $("btn-skip").addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    const task = TASKS[S.status?.task_id] || "the current task";
    const a = await ask({ title: "Skip this task?", body: `The headset moves on from ${task}. It is logged as skipped.`, ok: "Skip task" });
    if (a.ok) sessionAction("skip_task", btn);
  });
  $("btn-bad").addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    const a = await ask({ title: "Mark this trial as bad?",
      body: "The current trial is flagged in the data so it can be excluded later. Recording continues.",
      ok: "Mark bad", danger: true, reason: true });
    if (a.ok) sessionAction("mark_bad", btn, { reason: a.reason });
  });
  $("btn-end").addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    const s = S.server?.session;
    const a = await ask({ title: "End the session?",
      body: `This stops recording for ${s?.participant_id || "the participant"} ${s?.session_id || ""}. It cannot be resumed.`,
      ok: "End session", danger: true });
    if (!a.ok) return;
    const r = await sessionAction("end", btn);
    if (!r.ok && (r.status === 409 || r.status === 504) && S.server?.session && !S.server.session.ended) {
      $("btn-force").hidden = false;
      await forceEnd();
    }
  });
  $("btn-force").addEventListener("click", forceEnd);
}

// ------------------------------------------------------------------ after the session
const NOT_YET = "Available after the adb step (headset USB copy is not set up yet).";

function renderReport(rep) {
  $("report").hidden = false;
  const st = String(rep.status || "unknown");
  const badge = $("report-status");
  badge.textContent = st;
  badge.className = `badge ${st}`;
  const rank = (c) => (c.ok ? 2 : c.severity === "error" ? 0 : 1);
  const checks = (rep.checks || []).slice().sort((a, b) => rank(a) - rank(b));
  $("report-checks").replaceChildren(...checks.map((c) => {
    const li = document.createElement("li");
    li.className = c.ok ? "green" : c.severity === "error" ? "red" : "amber";
    const d = document.createElement("span");
    d.className = "dot";
    const txt = document.createElement("span");
    const b = document.createElement("b");
    b.textContent = String(c.name || "").replace(/_/g, " ");
    const m = document.createElement("span");
    m.className = "m";
    m.textContent = c.message || (c.ok ? "OK" : "");
    txt.append(b, m);
    li.append(d, txt);
    return li;
  }));
  $("btn-delete").hidden = st !== "verified";
  $("report").classList.toggle("issues-only", S.reportIssuesOnly && checks.some((c) => !c.ok));
  renderSteps();
}

function renderSteps() {
  const s = S.server?.session;
  const verified = s?.last_verify === "verified";
  const deleted = !!s?.headset_deleted;
  const set = (id, done, current) => { $(id).classList.toggle("done", done); $(id).classList.toggle("now", current); };
  set("step-pull", verified, !verified);
  set("step-delete", deleted, verified && !deleted);
  set("step-next", false, deleted);
}

function initAfter() {
  $("btn-pull").addEventListener("click", (e) => busy(e.currentTarget, async () => {
    // never let a Delete button from an earlier verified result survive a new attempt
    $("report").hidden = true;
    $("btn-delete").hidden = true;
    showMsg("after-msg", "Copying from the headset and checking the files…", "ok");
    const r = await api("POST", "/api/session/pull_verify", {});
    if (r.status === 501) return showMsg("after-msg", NOT_YET, "warn");
    if (!r.ok) return showMsg("after-msg", r.message || `Error ${r.status}`, "err");
    await refreshState();
    const rep = r.data?.report || r.data || {};
    renderReport(rep);
    const st = rep.status;
    const warned = (rep.checks || []).some((c) => !c.ok);
    showMsg("after-msg", st === "verified" ? (warned ? "Verified: the laptop copy is complete. Check the amber notes."
      : "All checks passed. The laptop copy is complete.")
      : st === "incomplete" ? "Some checks need a look (amber). The headset copy is kept."
        : "Verification failed. The headset copy is kept; do not delete it.", st === "verified" ? "ok" : st === "incomplete" ? "warn" : "err");
  }));
  $("btn-delete").addEventListener("click", async (e) => {
    const btn = e.currentTarget;
    const a = await ask({ title: "Delete the copy on the headset?",
      body: "The files were verified and are safe on this laptop. This removes them from the headset to free space. It cannot be undone.",
      ok: "Delete headset copy", danger: true });
    if (!a.ok) return;
    await busy(btn, async () => {
      const r = await api("POST", "/api/session/delete_headset_copy", {});
      if (r.status === 501) return showMsg("after-msg", NOT_YET, "warn");
      if (!r.ok) return showMsg("after-msg", r.message || `Error ${r.status}`, "err");
      showMsg("after-msg", r.data?.message || "Headset copy deleted.", "ok");
      btn.hidden = true;
      await refreshState();
      renderSteps();
    });
  });
  $("btn-new").addEventListener("click", () => {
    const s = S.server?.session;
    S.dismissedSession = s ? `${s.participant_id}/${s.session_id}` : null;
    sessionStorage.setItem("tether.dismissed", S.dismissedSession || "");
    $("report").hidden = true;
    $("btn-delete").hidden = true;
    showMsg("after-msg", "");
    showMsg("ctl-msg", "");
    loadParticipants();
    renderSession();
  });
}

// ------------------------------------------------------------------ interaction polish
function toast(text) {
  const t = document.createElement("div");
  t.className = "toast";
  t.textContent = text;
  $("toasts").append(t);
  setTimeout(() => { t.classList.add("out"); setTimeout(() => t.remove(), 300); }, 1800);
}

function setTheme(theme) {
  document.documentElement.dataset.theme = theme;
  try { localStorage.setItem("tether.theme", theme); } catch { /* private mode */ }
}
function toggleTheme() {
  const cur = document.documentElement.dataset.theme || "dark";
  setTheme(cur === "dark" ? "light" : "dark");
  toast(cur === "dark" ? "Light" : "Dark");
}

function setChartWindow(w) {
  for (const c of Object.values(charts)) c.window = w;
  for (const b of $("ch-window").children) b.classList.toggle("on", Number(b.dataset.w) === w);
  try { localStorage.setItem("tether.window", String(w)); } catch { /* ignore */ }
}

function toggleFreeze() {
  const frozen = Object.values(charts).some((c) => c.frozenAt !== null);
  const t = now();
  for (const c of Object.values(charts)) c.setFrozen(frozen ? null : t);
  toast(frozen ? "Charts live" : "Charts frozen");
}

function renderMapTools() { $("map-follow").classList.toggle("on", map.follow); }

function initInteractions() {
  $("btn-theme").addEventListener("click", toggleTheme);
  $("btn-keys").addEventListener("click", () => $("keys").showModal());
  $("keys-close").addEventListener("click", () => $("keys").close());
  $("keys").addEventListener("click", (e) => { if (e.target === $("keys")) $("keys").close(); });

  $("pair").addEventListener("click", async () => {
    const code = S.server?.pair;
    if (!code) return;
    try { await navigator.clipboard.writeText(code); toast(`Pairing code ${code} copied`); }
    catch { toast(`Pairing code: ${code}`); }
  });

  $("ch-window").addEventListener("click", (e) => {
    const b = e.target.closest("button");
    if (b) setChartWindow(Number(b.dataset.w));
  });
  const saved = Number(localStorage.getItem("tether.window"));
  setChartWindow(WINDOWS.includes(saved) ? saved : 30);

  map.onView = renderMapTools;
  $("map-in").addEventListener("click", () => map.zoomBy(1.35));
  $("map-out").addEventListener("click", () => map.zoomBy(1 / 1.35));
  $("map-reset").addEventListener("click", () => map.resetView());
  $("map-follow").addEventListener("click", () => map.setFollow(!map.follow));
  $("map-layers").addEventListener("click", (e) => {
    const b = e.target.closest(".layer");
    if (!b) return;
    const on = !b.classList.contains("on");
    b.classList.toggle("on", on);
    b.setAttribute("aria-pressed", String(on));
    map.layers[b.dataset.layer] = on;
  });

  $("report-filter").addEventListener("click", (e) => {
    const b = e.target.closest(".chip");
    if (!b) return;
    S.reportIssuesOnly = b.dataset.f === "issues";
    for (const c of $("report-filter").children) c.classList.toggle("on", c === b);
    $("report").classList.toggle("issues-only", S.reportIssuesOnly);
  });

  // pointer spotlight on cards, and a ripple on every button press
  document.addEventListener("pointermove", (e) => {
    const card = e.target.closest?.(".card");
    if (!card) return;
    const r = card.getBoundingClientRect();
    card.style.setProperty("--mx", `${e.clientX - r.left}px`);
    card.style.setProperty("--my", `${e.clientY - r.top}px`);
  });
  document.addEventListener("pointerdown", (e) => {
    const btn = e.target.closest?.(".btn");
    if (!btn || btn.disabled) return;
    const r = btn.getBoundingClientRect();
    const size = Math.max(r.width, r.height);
    const rp = document.createElement("span");
    rp.className = "ripple";
    rp.style.cssText = `width:${size}px;height:${size}px;left:${e.clientX - r.left - size / 2}px;top:${e.clientY - r.top - size / 2}px`;
    btn.append(rp);
    setTimeout(() => rp.remove(), 600);
  });

  // keyboard shortcuts (never while typing, never with a dialog open)
  document.addEventListener("keydown", (e) => {
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    const tag = e.target.tagName;
    if (tag === "INPUT" || tag === "SELECT" || tag === "TEXTAREA") {
      if (e.key === "Escape") e.target.blur();
      return;
    }
    if ($("dlg").open || $("keys").open) return;
    const active = !$("card-controls").hidden;
    const press = (id) => { const b = $(id); if (!b.disabled && !b.hidden) { b.click(); b.focus(); } };
    switch (e.key) {
      case "?": $("keys").showModal(); break;
      case "t": case "T": toggleTheme(); break;
      case "/": e.preventDefault(); $("ev-search").focus(); break;
      case " ": e.preventDefault(); toggleFreeze(); break;
      case "f": case "F": map.setFollow(!map.follow); break;
      case "+": case "=": map.zoomBy(1.35); break;
      case "-": case "_": map.zoomBy(1 / 1.35); break;
      case "0": map.resetView(); break;
      case "p": case "P": if (active) press("btn-pause"); break;
      case "r": case "R": if (active) press("btn-resume"); break;
      case "s": case "S": if (active) press("btn-skip"); break;
      case "b": case "B": if (active) press("btn-bad"); break;
      case "e": case "E": if (active) press("btn-end"); break;
      default: return;
    }
  });

  // clock + elapsed session time
  const pad = (n) => String(n).padStart(2, "0");
  setInterval(() => {
    const d = new Date();
    $("clock").textContent = `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
    const s = S.server?.session;
    if (s?.started_at && !s.ended) {
      const sec = Math.max(0, Math.floor(Date.now() / 1000 - s.started_at));
      const h = Math.floor(sec / 3600);
      $("ctl-elapsed").textContent = `${h ? `${h}:` : ""}${pad(Math.floor(sec / 60) % 60)}:${pad(sec % 60)}`;
    }
  }, 500);
}

// ------------------------------------------------------------------ boot
initSetup();
initControls();
initAfter();
initInteractions();
renderAll();
renderEvents();
refreshState().then(backfill);
loadParticipants();
loadSessions();
connectWS();
setInterval(refreshState, 4000);
requestAnimationFrame(loop);
