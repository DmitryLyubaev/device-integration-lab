import { FeedConnection, type Hold } from "./connection.js";
import { Plot } from "./plot.js";
import type { DemoConfig, PathPoint, Reading, ServerMessage } from "./protocol.js";
import { Sequencer } from "./sequencer.js";

type State = "connecting" | "live" | "disconnected" | "replaying" | "recovered";
type EventName = "connected" | "live" | "dropped" | "replay" | "duplicate" | "gap" | "reset" | "recovered";

declare global {
  interface Window {
    viewer: { appliedSeqs(): number[]; stateHistory(): string[] };
  }
}

const MAX_EVENTS = 200;
const $ = <T extends Element>(selector: string) => document.querySelector(selector) as T;

const statusEl = $<HTMLElement>("#status");
const statusText = $<HTMLElement>("#status-text");
const eventsEl = $<HTMLOListElement>("#events");
const reconnectBtn = $<HTMLButtonElement>("#btn-reconnect");
const plot = new Plot($<SVGSVGElement>("#plot"));
const sequencer = new Sequencer();

const applied: number[] = [];
const history: State[] = [];
const counters = { replayed: 0, duplicates: 0, gaps: 0 };

let state: State | null = null;
let streamId: string | null = null;
let replaying = false;
let recoveryHadGap = false;
let windowGap: { from: number; to: number } | null = null;

window.viewer = { appliedSeqs: () => [...applied], stateHistory: () => [...history] };

function setState(next: State, text: string): void {
  if (next !== state) history.push(next);
  state = next;
  statusEl.dataset.state = next;
  statusText.textContent = text;
  reconnectBtn.hidden = !(next === "disconnected" && holdParam() === "manual");
}

function logEvent(name: EventName, text: string): void {
  const li = document.createElement("li");
  li.dataset.event = name;
  const time = document.createElement("time");
  time.textContent = clock(new Date());
  li.append(time, " ", text);
  eventsEl.append(li);
  while (eventsEl.children.length > MAX_EVENTS) eventsEl.firstElementChild?.remove();
  eventsEl.scrollTop = eventsEl.scrollHeight;
}

function renderCounters(): void {
  $("#counter-replayed").textContent = String(counters.replayed);
  $("#counter-duplicates").textContent = String(counters.duplicates);
  $("#counter-gaps").textContent = String(counters.gaps);
}

function renderLast(r: Reading): void {
  $("#last-seq").textContent = String(r.seq);
  $("#last-x").textContent = r.x.toFixed(2);
  $("#last-y").textContent = r.y.toFixed(2);
  $("#last-t").textContent = clock(new Date(r.t));
}

function clock(d: Date): string {
  const pad = (n: number, w = 2) => String(n).padStart(w, "0");
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)}`;
}

function onReading(r: Reading): void {
  const previous = sequencer.lastApplied;
  const verdict = sequencer.offer(r.seq);

  if (verdict === "duplicate") {
    counters.duplicates++;
    logEvent("duplicate", `discarded duplicate #${r.seq}`);
    renderCounters();
    return;
  }

  if (verdict === "gap" && previous !== null) {
    const from = previous + 1;
    const to = r.seq - 1;
    counters.gaps += to - from + 1;
    recoveryHadGap = true;
    const why = windowGap ? " (outside replay window)" : "";
    plot.addGap(r, `readings ${from}–${to} unavailable${why}`);
    windowGap = null;
  }

  plot.addPoint(r, replaying ? "replayed" : "live");
  applied.push(r.seq);
  if (replaying) counters.replayed++;
  renderLast(r);
  renderCounters();
}

function onMessage(m: ServerMessage): void {
  switch (m.type) {
    case "hello":
      streamId = m.streamId;
      logEvent("connected", `connected to stream ${m.streamId}`);
      break;
    case "reset":
      streamId = m.streamId;
      sequencer.reset();
      plot.clear();
      applied.length = 0;
      logEvent("reset", "server restarted: starting a new path");
      break;
    case "replay":
      replaying = true;
      recoveryHadGap = false;
      setState("replaying", `Replaying #${m.fromSeq}–#${m.toSeq}`);
      logEvent("replay", `replay #${m.fromSeq}–#${m.toSeq}`);
      break;
    case "gap":
      windowGap = { from: m.missingFrom, to: m.missingTo };
      logEvent("gap", `readings #${m.missingFrom}–#${m.missingTo} unavailable (outside replay window)`);
      break;
    case "reading":
      onReading(m);
      break;
    case "live":
      if (replaying) {
        replaying = false;
        setState("recovered", recoveryHadGap ? "Recovered with gap" : "Recovered");
        logEvent("recovered", `recovered: live from #${m.afterSeq + 1}`);
      } else {
        setState("live", "Live");
        logEvent("live", `live from #${m.afterSeq + 1}`);
      }
      break;
  }
}

function holdParam(): Hold {
  const raw = new URLSearchParams(location.search).get("hold");
  if (raw === "manual") return "manual";
  const ms = Number(raw);
  return raw !== null && Number.isFinite(ms) && ms >= 0 ? ms : 3000;
}

async function start(): Promise<void> {
  const [config, path] = await Promise.all([
    fetch("/demo/config").then((r) => r.json() as Promise<DemoConfig>),
    fetch("/demo/path").then((r) => r.json() as Promise<PathPoint[]>),
  ]);
  $("#device-id").textContent = config.deviceId;
  $("#window-info").textContent = `replay window ${config.replayWindow} readings`;
  plot.drawExpected(path);
  renderCounters();

  const scheme = location.protocol === "https:" ? "wss" : "ws";
  const connection = new FeedConnection(
    `${scheme}://${location.host}/feed`,
    () => ({ type: "resume", deviceId: config.deviceId, streamId, lastSeq: sequencer.lastApplied }),
    {
      connecting: () => setState("connecting", "Connecting…"),
      message: onMessage,
      closed: () => {
        replaying = false;
        setState("disconnected", "Disconnected");
        logEvent("dropped", `dropped after #${sequencer.lastApplied ?? "–"}`);
      },
    },
  );

  const hold = holdParam();
  const longHold = (config.replayWindow / config.ratePerSecond) * 1000 + 2000;
  $<HTMLButtonElement>("#btn-drop").onclick = () => connection.drop(hold);
  $<HTMLButtonElement>("#btn-drop-long").onclick = () => connection.drop(hold === "manual" ? "manual" : longHold);
  reconnectBtn.onclick = () => connection.reconnectNow();

  connection.connect();
}

void start();
