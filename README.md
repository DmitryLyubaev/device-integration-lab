# device-integration-lab

A small C#/.NET 10 lab that shows how a browser recovers a live device feed after its
connection drops. It reconnects, says which reading it applied last, receives a replay of
what it missed, discards a deliberate duplicate, and switches back to the live feed.
When the missed readings are still in the replay window, the viewer catches up without
gaps or duplicates. When older readings have expired, the viewer marks the missing range.

![Demo: live feed, a dropped connection, replay, and a drop longer than the replay window](docs/media/demo.gif)

*Blue dots are live readings. Amber dots were replayed after a reconnect. The dashed grey line
marks readings that were older than the replay window and could not be recovered.*

Everything here is synthetic: one simulated reader (`reader-01`) following a figure-eight
around a 100 × 60 m floor.

## Run it in two minutes

You need the .NET 10 SDK and Node.js (Node is used only to compile the TypeScript viewer).

```
npm ci
dotnet run --project src/DeviceLab.Server
```

Open <http://localhost:5045> and try two things:

- **Drop connection** drops the socket for 3 s. The status goes from Live to Disconnected,
  then Replaying, then Recovered.
- **Drop past window** stays away longer than the 10 s replay window. The status ends at
  "Recovered with gap", and the plot labels the missing readings.

## How recovery works

```mermaid
sequenceDiagram
    participant R as Reader (5/s)
    participant L as ReadingLog
    participant B as Browser
    B->>L: resume {lastSeq: null}
    L-->>B: hello, reading #20, live
    R->>L: #21 … #34
    L-->>B: #21 … #34 (applied)
    Note over B: Drop: socket closed, last applied = #34
    R->>L: #35 … #49 (the browser is away)
    B->>L: resume {streamId, lastSeq: 34}
    L-->>B: replay 34–49, #34 … #49, live
    Note over B: #34 is a duplicate: discarded<br/>#35 … #49 applied in order
    R->>L: #50 …
    L-->>B: #50 … (live)
```

- **The server keeps history.** `ReadingLog` holds the last 50 readings (10 s) in memory.
- **The browser decides what's a duplicate.** Only the browser knows what it has drawn.
  Its `Sequencer` applies the next reading in line, discards anything at or below the last
  applied reading, and reports anything further ahead as a gap.
- **The replay overlaps by one on purpose.** The replay starts *at* the browser's last
  reading, not after it. That makes duplicate handling something the demo actually exercises
  on every reconnect, not just a theory.

### The switch from replay to live

This is the step that is easy to get wrong:

- **Copy the history, then subscribe:** any reading emitted between the two steps is lost.
- **Subscribe, then copy the history:** a live reading can go out before the replay finishes,
  so it arrives out of order or twice.

The fix: `Append` (the reader) and `Subscribe` (a joining browser) take **the same lock**.
While holding it, `Subscribe` puts the history and a `live` marker into the browser's own
queue, then registers the browser for new readings. Every reading therefore ends up in the
history or in the live updates, never both and never neither. One loop per connection
drains that queue to the socket, which also respects the rule that WebSocket sends must not
overlap.

`TransitionRaceTests` proves this by appending a reading from another thread at the worst
possible moment. The same test runs against a deliberately naive log and catches it losing
that reading.

### When the browser has been away too long

If the browser's last reading is older than the window:

- The server sends `gap {missingFrom, missingTo}`, then replays what it still has.
- The viewer counts the missing readings and shows **Recovered with gap**.
- The plot draws a dashed, labelled jump across the missing range. It never invents points
  it didn't receive.

Each server run has a random `streamId`. If the server restarts, its sequence numbers start
from 1 again. The browser's old `streamId` makes the server send `reset`, so the viewer
starts a new path instead of discarding every new reading as a duplicate.

## Protocol

The feed uses JSON text frames on `/feed`:

| Direction | Frame |
|---|---|
| browser → server | `{"type":"resume","deviceId":"reader-01","streamId":"…"\|null,"lastSeq":34\|null}` |
| server → browser | `hello {streamId, oldestSeq, latestSeq}` |
| | `reset {streamId}` |
| | `replay {fromSeq, toSeq}` |
| | `reading {deviceId, seq, x, y, t}` |
| | `live {afterSeq}` |
| | `gap {missingFrom, missingTo}` |

The server closes a connection in these cases:

| Code | When |
|---|---|
| 1008 | The first frame is missing, malformed, more than 4 KB, later than 5 s, or names an unknown device |
| 4001 | The browser's queue overflowed (it fell too far behind); the browser reconnects and resumes |

## Why raw WebSockets, not SignalR (or SSE)

| | Raw WebSockets (used) | SignalR | Server-Sent Events |
|---|---|---|---|
| Browser side | Built-in `WebSocket`, no library | ~50 KB client, protocol negotiation | Built-in `EventSource` |
| Reconnect | ~30 lines in `connection.ts` | Built in, but you still re-call the stream with `lastSeq` | Automatic and not controllable |
| What you can see | Readable JSON frames in DevTools | Wrapped in the hub protocol | Readable |
| Problem for this demo | None | "Stateful reconnect" buffers across short drops, which hides the mechanism and doesn't survive a reload or restart | `Last-Event-ID` is the last *received* event, not the last *applied* one |

With any of these, replay belongs on the server and duplicate handling in the browser.
SignalR would be the better choice with many clients, groups, or several server instances.

## Tests

As of 6 Dec 2026, `dotnet test` runs 38 xUnit tests and 1 Playwright test, all passing. (The demo recorder also shows as a passing test; it does nothing unless `DEMO_RECORD=1` is set.) None
of them depend on timing: in tests the reader emits only when a test tells it to, and tests
wait for messages and DOM states rather than delays.

| Test | What it proves |
|---|---|
| `PathModelTests` | Each sequence number maps to the expected coordinates. |
| `ReadingLogTests` | The replay starts at `lastSeq`, the gap and window rules hold, a slow browser is cut off without affecting others, and disposing a subscription unsubscribes it. |
| `TransitionRaceTests` | A reading emitted during the switch arrives once, after the `live` marker. The naive log loses it. |
| `FeedProtocolTests` | Covers a normal connection; a controlled drop (1–10, drop, 11–20, resume at 10 gives exactly 10–20 then `live`); the switch from replay to live; the gap and reset cases; malformed, silent and unknown clients; a browser that vanishes mid-replay; and a plain HTTP request to `/feed`. |
| `RecoveryFlowTest` (Playwright) | In a real browser: live, then drop, then readings 11–20 while away, then reconnect. The viewer has exactly readings 1–20, one duplicate discarded, no gaps, and its status went connecting → live → disconnected → connecting → replaying → recovered. |

To run the tests:

```
npm ci
dotnet build
pwsh tests/DeviceLab.BrowserTests/bin/Debug/net10.0/playwright.ps1 install chromium
dotnet test
```

To re-record the demo (about 30 s, with the reader on its timer):

```
$env:DEMO_RECORD = "1"; dotnet test tests/DeviceLab.BrowserTests --filter Record_Demo
npm run demo:gif
```

## Layout

```
src/DeviceLab.Server/
  Reader/   PathModel (seq → position), Reader, ReaderLoop (timer or manual)
  Feed/     ReadingLog (history + subscribers under one lock), FeedEndpoint (/feed), Messages
  Demo/     /demo/emit, /demo/config, /demo/path
  viewer/   TypeScript: connection, sequencer, plot, main  →  compiled to wwwroot/js
tests/DeviceLab.Tests/         xUnit: path, log, race, protocol
tests/DeviceLab.BrowserTests/  Playwright: recovery flow, demo recording
```

## Limits

This is a teaching lab, not a production service:

- **One process, in memory.** Readings are lost on restart. Running several servers would need
  a shared log (for example Redis Streams or Kafka offsets) instead of `ReadingLog`.
- **One device, no sign-in.** The `/demo` endpoints are open.
- **Nothing measured under load.** The README makes no claims about throughput or latency.
- **A slow browser is closed, not throttled**, and then recovers through a normal resume.
- **Reloading the page starts fresh.** The last applied reading lives only in memory.

## Licence

MIT
