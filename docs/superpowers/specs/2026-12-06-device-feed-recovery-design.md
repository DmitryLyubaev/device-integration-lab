# Device feed recovery: design

Status: approved by the owner on 2026-12-06.

## Intent

A small C#/.NET 10 work sample showing how a browser recovers a live device feed after its
connection drops: it reconnects, sends the last sequence it applied, receives a replay of what
it missed, discards the one deliberate duplicate, and continues live, with no gaps, no
duplicates and no reading lost in the switch from replay to live.

It belongs on the owner's personal GitHub account (`DmitryLyubaev/device-integration-lab`),
private until the owner reviews it for publication. Everything is written from scratch with
synthetic readings and generic identifiers (`reader-01`). No client or workplace details.

## Goals

- A simulated location reader emits `{deviceId, seq, x, y, t}` along a repeatable path.
- A browser viewer plots each reading, shows connection status and the last accepted reading,
  and has a demo control that drops the connection while the reader keeps emitting.
- On reconnect the viewer sends its last applied sequence; the service replays from that
  sequence (inclusive) and resumes the live stream.
- The viewer discards the duplicate and plots each new reading once, in order.
- Visible states: connected (live) → disconnected → replaying → recovered.
- Another developer can run and understand it in a few minutes.

## Non-goals

Multiple devices, authentication, persistence across restarts, running several server
instances (the README notes this would need a shared log), page-reload resume, mobile layout.

## Anti-goals

- Tests that depend on sleeps or wall-clock timing.
- Library features that hide the recovery mechanism (SignalR stateful reconnect).
- Drawing points the viewer never received across a gap.
- Any client, employer or workplace detail.

## Approaches considered

| | Raw WebSockets (chosen) | SignalR | Server-Sent Events |
|---|---|---|---|
| Browser side | Native `WebSocket` | ~50 KB client, negotiation | Native `EventSource` |
| Reconnect | ~30 lines we own | Built in; still must re-invoke the stream with `lastSeq` | Automatic, not controllable |
| Visibility | Readable JSON frames in DevTools | Inside the hub protocol | Readable |
| Problem | None for this scope | Stateful reconnect hides the mechanism and doesn't survive reload/restart | `Last-Event-ID` is last *received*, not last *applied* |

With any transport, replay lives on the server (rolling log) and duplicate handling lives in
the browser, which alone knows what it has applied. Raw WebSockets keep the protocol visible
and dependency-free. SignalR would win with many clients, groups or scale-out; the README says so.

Viewer: plain TypeScript (chosen) over Blazor. Blazor Server has its own SignalR circuit, so a
network drop shows Blazor's reconnect UI instead of ours; Blazor WebAssembly adds megabytes and
a project for no gain.

## Design

### Process

One ASP.NET Core process (`DeviceLab.Server`): reader background service, in-memory
`ReadingLog`, WebSocket endpoint `/feed`, static viewer in `wwwroot` (TypeScript compiled by
`tsc`), demo endpoints.

### Path

`PathModel.At(seq)` is a pure function: a figure-eight on a 100 × 60 m floor with a period of
120 readings, coordinates rounded to 2 decimals. Tests compute expected coordinates from it;
the viewer draws the expected path faintly underneath.

### Reader

Emits 5 readings per second in normal runs. In test mode (`Reader:Mode = Manual`) it emits
nothing on its own; tests call `EmitNext()` / the demo emit endpoint.

### Reading log and the replay-to-live transition

- Ring buffer of the most recent `Feed:ReplayWindow` readings (default 50 = 10 s).
- `Append` assigns the next `seq`, stores it and writes it to every subscriber's queue, all
  under one lock.
- `Subscribe(fromSeq)` takes the same lock, writes the history from `fromSeq` (inclusive) into
  the new subscriber's ordered queue, writes a `live` marker, then registers the subscriber,
  before releasing the lock.

So every reading is in exactly one of {replayed history, live updates}. The naive orders are
wrong: snapshot-then-subscribe loses readings emitted in between; subscribe-then-snapshot can
deliver a live reading before or twice alongside the replay.

Each connection has one sender that drains its queue to the socket (WebSocket sends are not
safe from concurrent threads). Queues are bounded; when one is full the subscriber is closed
and the browser recovers through a normal resume.

### Protocol (JSON text frames)

Browser → server: `{type:"resume", deviceId, streamId, lastSeq}`. First connection omits
`streamId`/`lastSeq` and starts from the newest reading.

Server → browser:

- `hello {streamId, oldestSeq, latestSeq}`
- `replay {fromSeq, toSeq}`
- `reading {deviceId, seq, x, y, t}`
- `live {afterSeq}`
- `gap {missingFrom, missingTo}` when `lastSeq` is older than the window
- `reset {streamId}` when the browser's `streamId` belongs to an earlier server run

`streamId` is random per server start, so a restarted server (which counts from 1 again) is
not mistaken for a stream of duplicates.

Gap rule: if `lastSeq >= oldest` the replay starts at `lastSeq` (overlap of one). If
`lastSeq == oldest - 1` nothing is missing but there is no overlap reading. If
`lastSeq < oldest - 1` the server sends `gap {lastSeq+1, oldest-1}` and replays from `oldest`.

### Viewer

- State machine: `connecting`, `live`, `disconnected`, `replaying`, `recovered`, exposed as
  `data-state` and as a status badge.
- Sequencing: `seq <= lastApplied` → discard and count; `seq == lastApplied + 1` → apply;
  greater → record gap (never silently joined).
- Panels: status with counters (replayed, duplicates discarded, gaps), last accepted reading,
  SVG plot (expected path faint, live points blue, replayed amber, unavailable ranges as a
  dashed grey labelled segment), event log of transitions.
- Controls: "Drop connection" closes the socket and holds off for 3 s (`?hold=manual` waits
  for a Reconnect button, used by tests); "Drop past window" holds long enough to exceed the
  window. Unplanned drops reconnect after 0.5, 1, 2, then 4 s.
- After the window has passed the status reads "Recovered with gap" and the plot shows the
  labelled dashed segment "readings A–B unavailable (outside replay window)".

### Tests (no sleeps; the reader is driven by explicit emits)

1. xUnit: `PathModel` coordinates.
2. xUnit: `ReadingLog` history + live without gaps or duplicates; transition race test that
   emits from another thread during `Subscribe` (via a test-only hook) and asserts the reading
   arrives once, after the `live` marker; the same test against a deliberately naive log is
   expected to detect the lost reading.
3. xUnit protocol tests with the in-memory test server's WebSocket client: normal connection;
   controlled drop (1–10, drop, emit 11–20, resume with 10 → exactly 10–20 then `live`);
   transition emit; gap; restart (`reset`).
4. One Playwright (.NET) test run by xUnit against the app on a random Kestrel port: states go
   live → disconnected → replaying → recovered; applied sequence is exactly 1–20; one
   duplicate discarded; zero gaps.

## Builder's calls (made by the assistant, owner may revise)

- Playwright for .NET so everything runs under `dotnet test`; Node is needed only for `tsc`.
- MIT licence; `global.json` pinned to the .NET 10 SDK feature band.
- GitHub Actions workflow on the private repo: build and all tests.
- Demo: recorded by a Playwright demo run; README gets a short animation and live /
  disconnected / recovered screenshots.
- Commits use the personal Gmail identity, set on the repo and checked before every push.
