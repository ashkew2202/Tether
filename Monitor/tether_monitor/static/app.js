// Tether Monitor dashboard: state, API calls, WebSocket feed and wiring.
import { LineChart } from "./charts.js";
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
const SOURCES = { human: "Participant", agent: "Agent", operator: "Operator", system: "System" };
const MAX_EVENTS = 400;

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
  head: new LineChart($("ch-head"), { series: [{ key: "v", color: "--c-head" }], minRange: 0.5, decimals: 2 }),
  ang: new LineChart($("ch-ang"), { series: [{ key: "v", color: "--c-ang" }], minRange: 60 }),
  ctrl: new LineChart($("ch-ctrl"), { series: [{ key: "l", color: "--c-left" }, { key: "r", color: "--c-right" }],
    minRange: 0.5, decimals: 2 }),
};
const map = new IslandMap($("map"));
const now = () => performance.now() / 1000;

function onSample(m) {
  const t = now();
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
  S.paused = false;
  renderEvents();
}

// ------------------------------------------------------------------ events
function addEvent(m) {
  if (m.event === "app_paused") S.paused = true;
  if (m.event === "app_resumed") S.paused = false;
  S.events.unshift({ ...m, _at: new Date() });
  if (S.events.length > MAX_EVENTS) S.events.length = MAX_EVENTS;
  if (S.filter === "all" || m.action_source === S.filter) {
    const list = $("ev-list");
    const li = eventRow(S.events[0]);
    li.classList.add("fresh");
    list.prepend(li);
    while (list.children.length > MAX_EVENTS) list.lastChild.remove();
    $("ev-empty").hidden = true;
  }
  if (m.event === "app_paused" || m.event === "app_resumed") renderSession();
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
  b.textContent = name.charAt(0).toUpperCase() + name.slice(1);
  body.append(b);
  let extra = e.object_id || "";
  if (e.event === "trial_marked_bad") {
    try { extra = JSON.parse(e.details_json || "{}").reason || ""; } catch { /* keep */ }
  }
  if (extra) {
    const o = document.createElement("span");
    o.className = "obj";
    o.textContent = extra;
    body.append(o);
  }
  const src = document.createElement("span");
  const s = SOURCES[e.action_source] ? e.action_source : "system";
  src.className = `src ${s}`;
  src.textContent = SOURCES[s];
  li.append(t, body, src);
  return li;
}

function renderEvents() {
  const list = $("ev-list");
  list.replaceChildren(...S.events
    .filter((e) => S.filter === "all" || e.action_source === S.filter)
    .map(eventRow));
  $("ev-empty").hidden = list.children.length > 0;
  $("ev-empty").textContent = S.events.length ? "No events from this source yet." : "No events yet.";
}

$("ev-filters").addEventListener("click", (e) => {
  const chip = e.target.closest(".chip");
  if (!chip) return;
  S.filter = chip.dataset.src;
  for (const c of $("ev-filters").children) c.classList.toggle("on", c === chip);
  renderEvents();
});

// ------------------------------------------------------------------ rendering
function applyState(st) {
  const { type, ...rest } = st;
  S.server = rest;
  // Headset status comes only from live WS "status" messages (~1/s): the server keeps the last
  // status after a disconnect, so the copy in /api/state can be stale.
  const s = rest.session;
  const key = s ? `${s.participant_id}/${s.session_id}` : null;
  if (key && key !== S.sessionKey && !s.ended) clearLive();
  S.sessionKey = key;
  renderAll();
}

function renderAll() {
  renderConnection();
  renderStatus();
  renderSession();
  renderBanner();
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
  $("pair-code").textContent = st?.pair || "----";
  document.querySelector(".pair").classList.toggle("connected", connected);
  $("pair-hint").textContent = connected ? "Headset paired." : "Enter this code on the headset to connect.";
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
  } else { fps.textContent = "-"; fps.className = "big"; }
  if (st && typeof st.tracking_lost_pct === "number") {
    lost.textContent = st.tracking_lost_pct.toFixed(1);
    lost.className = `big ${st.tracking_lost_pct > 20 ? "bad" : st.tracking_lost_pct > 5 ? "meh" : ""}`;
  } else { lost.textContent = "-"; lost.className = "big"; }
  $("conn-input").textContent = st ? INPUTS[st.input_mode] || st.input_mode || "-" : "-";
  map.setInputMode(st?.input_mode || null);
  if (st?.hands_tracked) setHandLights(!!st.hands_tracked.left, !!st.hands_tracked.right);
  else if (!st) setHandLights(false, false);

  $("p-phase").textContent = st ? PHASES[st.phase] || st.phase || "-" : "-";
  $("p-cond").textContent = st ? CONDITIONS[st.condition_id] || st.condition_id || "-" : "-";
  $("p-task").textContent = st ? TASKS[st.task_id] || st.task_id || "-" : "-";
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
const OP_RE = /^OP[0-9]{2}$/;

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
  $("f-operator").value = localStorage.getItem("tether.operator") || "";
  $("f-participant").addEventListener("change", onParticipantChange);
  $("f-new-pid").addEventListener("input", () => {
    const v = $("f-new-pid").value.trim().toUpperCase();
    $("f-new-pid").classList.toggle("invalid", v.length >= 4 && !PID_RE.test(v));
    resetOrder();
  });
  $("f-operator").addEventListener("input", () => {
    const v = $("f-operator").value.trim().toUpperCase();
    $("f-operator").classList.toggle("invalid", v.length >= 4 && !OP_RE.test(v));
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
  const op = $("f-operator").value.trim().toUpperCase();
  if (!PID_RE.test(pid)) return showMsg("setup-msg", "Participant ID must be the letter P and 3 digits, e.g. P001. Do not use names.", "err");
  if (!OP_RE.test(op)) return showMsg("setup-msg", "Operator ID must be OP and 2 digits, e.g. OP01. Do not use names.", "err");
  localStorage.setItem("tether.operator", op);
  const body = {
    participant_id: pid, operator_id: op, session_kind: $("f-kind").value,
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

// ------------------------------------------------------------------ boot
initSetup();
initControls();
initAfter();
renderAll();
renderEvents();
refreshState();
loadParticipants();
connectWS();
setInterval(refreshState, 4000);
requestAnimationFrame(loop);
