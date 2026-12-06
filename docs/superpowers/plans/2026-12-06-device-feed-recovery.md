# Device Feed Recovery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A one-process ASP.NET Core lab where a browser viewer recovers a simulated device feed after a dropped WebSocket, replaying missed readings with zero gaps and zero duplicates.

**Architecture:** A reader appends synthetic readings to an in-memory `ReadingLog` (ring buffer + subscribers under one lock). `/feed` is a raw WebSocket: the browser sends `resume {lastSeq}`, the log copies history into a per-connection bounded queue, adds a `live` marker and registers the subscriber atomically, and one sender drains the queue. A plain TypeScript viewer sequences, deduplicates and plots readings.

**Tech Stack:** .NET 10 (ASP.NET Core, System.Text.Json, System.Threading.Channels), xUnit, Microsoft.AspNetCore.Mvc.Testing 10.0.x, Microsoft.Playwright (.NET), TypeScript compiled by `tsc` (Node 24), `gifenc` + `pngjs` for the README animation, GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-06-device-feed-recovery-design.md`

## Global Constraints

- Personal GitHub repo `DmitryLyubaev/device-integration-lab`. Use the owner's GitHub-provided `noreply` address for commits.
- Synthetic data and generic identifiers only: device `reader-01`, no client, employer or workplace names anywhere (code, docs, screenshots).
- .NET 10 SDK pinned in `global.json` (`10.0.100`, `rollForward: latestFeature`); `Nullable` and `TreatWarningsAsErrors` on.
- Defaults: reader 5 readings/s, path period 120 readings, replay window 50, subscriber capacity 256, viewer hold 3000 ms, unplanned-drop backoff 500/1000/2000/4000 ms.
- Tests never assert on sleeps; manual reader mode plus explicit emits drive them. Proving "nothing else arrived" uses a sentinel reading, not a wait.
- Replay starts at `lastSeq` inclusive (deliberate one-reading overlap).
- No SignalR, no Blazor, no stateful reconnect.

## Review Focus

1. **Server restarted while the viewer is open** (new `streamId`, seq back to 1): expect `reset`, then a fresh baseline, not every reading discarded as a duplicate. Test in Task 4.
2. **First frame missing or malformed** (`"hello?"`, wrong `type`, no frame within 5 s): expect close 1008 and no subscriber left registered. Test in Task 4.
3. **Browser vanishes mid-replay** (socket aborted): expect the subscription disposed and `SubscriberCount` back to 0. Test in Task 4.
4. **Slow consumer** fills its queue: expect it removed from the log and its socket closed with 4001, other subscribers unaffected. Test in Task 2.
5. **`lastSeq` ahead of the log in the same stream** (e.g. 99 when latest is 20): expect `live {afterSeq: 20}` only, no exception, no replay. Test in Task 2.

---

## File Structure

```
device-integration-lab/
  DeviceLab.slnx, global.json, Directory.Build.props, .gitignore, LICENSE (MIT), README.md
  package.json, package-lock.json, tsconfig.json          # tsc only; compiles viewer/ -> wwwroot/js/
  src/DeviceLab.Server/
    DeviceLab.Server.csproj                               # BuildViewer target runs tsc
    Program.cs                                            # DI, websockets, static files, endpoints
    appsettings.json
    Reader/PathModel.cs        Reader/ReaderOptions.cs    Reader/Reader.cs    Reader/ReaderLoop.cs
    Feed/Messages.cs           # ServerMessage hierarchy, Resume, FeedJson
    Feed/IReadingLog.cs        Feed/ReadingLog.cs         Feed/Subscription.cs
    Feed/FeedOptions.cs        Feed/FeedHooks.cs          Feed/FeedEndpoint.cs
    Demo/DemoEndpoints.cs
    viewer/protocol.ts  viewer/sequencer.ts  viewer/plot.ts  viewer/connection.ts  viewer/main.ts
    wwwroot/index.html  wwwroot/styles.css  (wwwroot/js/ is generated, git-ignored)
  tests/DeviceLab.Tests/
    PathModelTests.cs  ReadingLogTests.cs  NaiveReadingLog.cs  TransitionRaceTests.cs
    LabFactory.cs  FeedClient.cs  FeedProtocolTests.cs  DemoEndpointTests.cs
  tests/DeviceLab.BrowserTests/
    KestrelLab.cs  RecoveryFlowTest.cs  DemoRecording.cs
  scripts/make-gif.mjs
  docs/media/                                             # demo.gif, live.png, disconnected.png, recovered.png
  .github/workflows/ci.yml
```

---

### Task 1: Scaffold and path model

**Files:**
- Create: root files above (except README, package files), `src/DeviceLab.Server/{DeviceLab.Server.csproj,Program.cs,appsettings.json}`, `src/DeviceLab.Server/Reader/PathModel.cs`
- Test: `tests/DeviceLab.Tests/PathModelTests.cs`

**Interfaces:**
- Produces: `public static class PathModel { public const int Period = 120; public static (double X, double Y) At(long seq); }`; `public partial class Program` (for `WebApplicationFactory<Program>`).

- [ ] **Step 1: Scaffold.** `dotnet new sln -n DeviceLab` (gives `.slnx`), `dotnet new web -o src/DeviceLab.Server`, `dotnet new xunit -o tests/DeviceLab.Tests`, add both to the solution, test project references the server project and `Microsoft.AspNetCore.Mvc.Testing` 10.0.x. `.gitignore` from `dotnet new gitignore` plus `node_modules/`, `src/DeviceLab.Server/wwwroot/js/`, `artifacts/`. MIT `LICENSE` with "Copyright (c) 2026 Dmitry Lyubaev".

- [ ] **Step 2: Write the failing tests**

```csharp
[Theory]
[InlineData(1, 52.09, 32.09)]
[InlineData(15, 78.28, 50.00)]
[InlineData(30, 90.00, 30.00)]
[InlineData(120, 50.00, 30.00)]
public void At_ReturnsFigureEightPoint(long seq, double x, double y)
    => Assert.Equal((x, y), PathModel.At(seq));

[Fact]
public void At_RepeatsEveryPeriod() => Assert.Equal(PathModel.At(7), PathModel.At(7 + PathModel.Period));
```

- [ ] **Step 3: Run** `dotnet test --filter PathModelTests` — Expected: FAIL (does not compile, `PathModel` missing).

- [ ] **Step 4: Implement `PathModel.At`.** θ = 2π·(seq mod 120)/120; x = 50 + 40·sin θ; y = 30 + 20·sin 2θ; each rounded to 2 decimals with `MidpointRounding.AwayFromZero`.

- [ ] **Step 5: Run** `dotnet test` — Expected: PASS.

- [ ] **Step 6: Commit** the scaffold: `git commit -m "chore: scaffold solution and figure-eight path model"` (spec and plan are already committed).

---

### Task 2: Reading log and the replay-to-live transition

**Files:**
- Create: `src/DeviceLab.Server/Feed/{Messages.cs,IReadingLog.cs,ReadingLog.cs,Subscription.cs,FeedOptions.cs,FeedHooks.cs}`
- Test: `tests/DeviceLab.Tests/{ReadingLogTests.cs,NaiveReadingLog.cs,TransitionRaceTests.cs}`

**Interfaces:**
- Consumes: `PathModel.At` (as the position function in tests).
- Produces:

```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]  // + [JsonDerivedType] per subtype, lower-case names
public abstract record ServerMessage;
public sealed record Hello(string StreamId, long OldestSeq, long LatestSeq) : ServerMessage;   // "hello"
public sealed record Reset(string StreamId) : ServerMessage;                                    // "reset"
public sealed record Replay(long FromSeq, long ToSeq) : ServerMessage;                          // "replay"
public sealed record Reading(string DeviceId, long Seq, double X, double Y, DateTimeOffset T) : ServerMessage; // "reading"
public sealed record Live(long AfterSeq) : ServerMessage;                                       // "live"
public sealed record Gap(long MissingFrom, long MissingTo) : ServerMessage;                     // "gap"
public sealed record Resume(string DeviceId, string? StreamId, long? LastSeq);                  // client frame, "type":"resume"

public static class FeedJson {   // camelCase, AllowOutOfOrderMetadataProperties = true
    public static string Serialize(ServerMessage m);
    public static ServerMessage Deserialize(string json);
    public static Resume? TryParseResume(string json);   // null unless valid JSON with "type":"resume" and a deviceId
}

public interface IReadingLog {
    string DeviceId { get; }  string StreamId { get; }
    long OldestSeq { get; }   long LatestSeq { get; }   // both 0 when empty
    int SubscriberCount { get; }
    Reading Append(Func<long, (double X, double Y)> positionFor);
    Subscription Subscribe(long? lastSeq);
}
public sealed class Subscription(ChannelReader<ServerMessage> messages, Action onDispose) : IDisposable {
    public ChannelReader<ServerMessage> Messages { get; }   // completes with SubscriberOverflowException on overflow
}
public sealed class SubscriberOverflowException : Exception;
public sealed class FeedOptions { public int ReplayWindow { get; set; } = 50; public int SubscriberCapacity { get; set; } = 256; }
public sealed class FeedHooks { public Action? AfterHistoryCopied { get; set; } }   // test seam, null in production
public sealed class ReadingLog(string deviceId, int replayWindow, int subscriberCapacity,
                               TimeProvider time, FeedHooks hooks, string? streamId = null) : IReadingLog;
```

`Subscribe(lastSeq)` writes, under the lock that `Append` also takes, in this order, then registers:

| Case | Messages queued before registering |
|---|---|
| `lastSeq` null, log empty | `Live(0)` |
| `lastSeq` null, log non-empty | `Reading(latest)`, `Live(latest)` |
| log empty, `lastSeq` given | `Live(0)` |
| `lastSeq > latest` | `Live(latest)` |
| `oldest <= lastSeq <= latest` | `Replay(lastSeq, latest)`, readings `lastSeq..latest`, `Live(latest)` |
| `lastSeq == oldest - 1` | `Replay(oldest, latest)`, readings `oldest..latest`, `Live(latest)` |
| `lastSeq < oldest - 1` | `Gap(lastSeq+1, oldest-1)`, `Replay(oldest, latest)`, readings, `Live(latest)` |

`hooks.AfterHistoryCopied?.Invoke()` runs after the history and the `Live` marker are queued and before registering, still inside the lock. `streamId` defaults to 12 hex characters from a new GUID. `Append` assigns `LatestSeq + 1`, evicts beyond the window, and `TryWrite`s to each subscriber; a failed write completes that subscriber with `SubscriberOverflowException` and removes it.

- [ ] **Step 1: Write the failing log tests** (`ReadingLogTests`), each building `new ReadingLog("reader-01", 50, 256, TimeProvider.System, new FeedHooks())` and draining with a helper that reads until a predicate:

```csharp
Fresh_EmptyLog_GetsLiveZero()                 // [Live(0)]
Fresh_NonEmpty_StartsFromNewest()             // append 5 -> [Reading seq 5, Live(5)]
Resume_InsideWindow_ReplaysFromLastSeqInclusive() // append 20, Subscribe(10) -> Replay(10,20), seqs 10..20, Live(20)
Resume_ThenAppend_DeliversLiveOnce()          // after Live(20), append -> next message is Reading seq 21
Resume_OutsideWindow_SendsGapThenOldest()     // window 50, append 100, Subscribe(10) -> Gap(11,50), Replay(51,100), seqs 51..100, Live(100)
Resume_JustBeforeOldest_NoGapNoOverlap()      // append 100, Subscribe(50) -> Replay(51,100), no Gap
Resume_AheadOfLatest_LiveOnly()               // Review Focus 5: append 20, Subscribe(99) -> [Live(20)]
Append_CoordinatesComeFromPositionFunction()  // Append(PathModel.At) seq 15 -> X 78.28, Y 50.00
SlowSubscriber_IsRemovedWithOverflow()        // Review Focus 4: capacity 56, window 50; subscribe A and B fresh;
                                              // loop 60 times { append; read one message from B } (A is never read)
                                              // -> A.Messages.Completion faults with SubscriberOverflowException,
                                              // SubscriberCount == 1, B received Live(0) then seqs 1..60 in order
Dispose_Unsubscribes()                        // SubscriberCount 1 -> 0
```

- [ ] **Step 2: Run** `dotnet test --filter ReadingLogTests` — Expected: FAIL (types missing).

- [ ] **Step 3: Implement** `Messages.cs`, `FeedJson`, `Subscription`, `FeedOptions`, `FeedHooks`, `ReadingLog` per the table. Bounded channels: `BoundedChannelOptions(capacity) { SingleReader = true, FullMode = Wait }` so `TryWrite` returns false when full.

- [ ] **Step 4: Run** `dotnet test --filter ReadingLogTests` — Expected: PASS.

- [ ] **Step 5: Write the race tests** (`TransitionRaceTests`) and `NaiveReadingLog : IReadingLog` (test-only: copies history under the lock, releases it, invokes `AfterHistoryCopied`, then registers: the snapshot-then-subscribe bug).

```csharp
// Shared arrange: append 20; hook = () => { var t = Task.Run(() => log.Append(PathModel.At)); appendFinished = t.Wait(500); };
// act: Subscribe(10); read until Live; then append a sentinel and read until the sentinel.
[Fact] public void ReadingLog_TransitionEmit_ArrivesOnceAfterLive()
// Assert.False(appendFinished)          // Append was held by the lock: the transition is atomic
// Assert seqs after Live == [21, 22(sentinel)]; seq 21 appears exactly once overall
[Fact] public void NaiveLog_TransitionEmit_IsLost()
// Assert.True(appendFinished); seqs after Live == [22]; 21 never delivered (proves the test detects the bug)
```

- [ ] **Step 6: Run** `dotnet test --filter TransitionRaceTests` — Expected: PASS for both (the naive test passes by observing the loss).

- [ ] **Step 7: Commit** `git commit -m "feat: reading log with atomic replay-to-live transition"`.

---

### Task 3: Reader, configuration and demo endpoints

**Files:**
- Create: `src/DeviceLab.Server/Reader/{ReaderOptions.cs,Reader.cs,ReaderLoop.cs}`, `src/DeviceLab.Server/Demo/DemoEndpoints.cs`, `tests/DeviceLab.Tests/LabFactory.cs`
- Modify: `src/DeviceLab.Server/Program.cs`, `appsettings.json`
- Test: `tests/DeviceLab.Tests/DemoEndpointTests.cs`

**Interfaces:**
- Consumes: `IReadingLog`, `ReadingLog`, `FeedOptions`, `FeedHooks`, `PathModel`.
- Produces:
  - `public enum ReaderMode { Timer, Manual }`
  - `public sealed class ReaderOptions { DeviceId = "reader-01"; Mode = Timer; RatePerSecond = 5 }` (section `Reader`; `FeedOptions` is section `Feed`, validated on start: `SubscriberCapacity >= ReplayWindow + 3`, window ≥ 1)
  - `public sealed class Reader(IReadingLog log) { public Reading EmitNext(); }`
  - `ReaderLoop : BackgroundService`: `PeriodicTimer` at `1/RatePerSecond`, calls `EmitNext`; returns immediately in `Manual`
  - Singletons: `TimeProvider.System`, `FeedHooks`, `IReadingLog` (factory from options), `Reader`
  - `POST /demo/emit?count=N` (1–1000, default 1) → `200 {"latestSeq":n}`, otherwise 400
  - `GET /demo/config` → `{"deviceId","mode","ratePerSecond","replayWindow"}`
  - `GET /demo/path` → 120 items `{"seq","x","y"}` for seq 1..120
  - Test helper `LabFactory : WebApplicationFactory<Program>` with ctor `(int replayWindow = 50, int subscriberCapacity = 256)`, sets `Reader:Mode=Manual` and those values via `UseSetting`; exposes `Reader`, `Log` (`IReadingLog`), `Hooks` from `Services`. One factory per test so each test has a fresh log.

- [ ] **Step 1: Write failing tests** `Emit_AppendsReadingsAndReturnsLatest` (emit 3 → `latestSeq` 3, `Log.LatestSeq` 3), `Emit_RejectsCountOutOfRange` (0 and 1001 → 400), `Config_ReportsManualModeAndWindow` (`mode` "Manual", `replayWindow` 50), `Path_ReturnsOnePeriod` (120 items, item 15 is x 78.28 y 50.00), `ManualMode_EmitsNothingOnItsOwn` (fresh factory, `Log.LatestSeq` == 0 after host start).

- [ ] **Step 2: Run** `dotnet test --filter DemoEndpointTests` — Expected: FAIL.

- [ ] **Step 3: Implement** the reader, loop, options binding and validation, DI and endpoints. `appsettings.json` carries the `Reader` and `Feed` defaults.

- [ ] **Step 4: Run** `dotnet test` — Expected: PASS.

- [ ] **Step 5: Commit** `git commit -m "feat: simulated reader and demo endpoints"`.

---

### Task 4: WebSocket feed endpoint and protocol tests

**Files:**
- Create: `src/DeviceLab.Server/Feed/FeedEndpoint.cs`, `tests/DeviceLab.Tests/FeedClient.cs`
- Modify: `src/DeviceLab.Server/Program.cs` (`UseWebSockets` with 15 s keep-alive, `app.Map("/feed", FeedEndpoint.HandleAsync)`)
- Test: `tests/DeviceLab.Tests/FeedProtocolTests.cs`

**Interfaces:**
- Consumes: `IReadingLog`, `FeedJson`, `Resume`, messages, `LabFactory`.
- Produces: `public static class FeedEndpoint { public static Task HandleAsync(HttpContext context, IReadingLog log); }`. Wire behaviour the viewer relies on:
  1. Not a WebSocket request → 400.
  2. First text frame within 5 s, ≤ 4 KB, parsed with `TryParseResume`; invalid or none → close `1008` "expected resume". Wrong device → close `1008` "unknown device".
  3. Send `Hello(streamId, oldest, latest)`. If the client's `StreamId` is non-null and differs, send `Reset(log.StreamId)` and treat `LastSeq` as null.
  4. `Subscribe(lastSeq)`; one loop sends each message as a JSON text frame; a concurrent receive loop watches for close. On client close/abort: cancel and dispose the subscription. On `SubscriberOverflowException`: close `4001` "subscriber too slow". On host shutdown: close `1001`.
- Test helper `FeedClient : IAsyncDisposable`: `static Task<FeedClient> ConnectAsync(LabFactory f, Resume resume)` (via `f.Server.CreateWebSocketClient()`, `ws://localhost/feed`), `Task<ServerMessage> NextAsync()` (fails after 5 s), `Task<List<ServerMessage>> UntilAsync(Func<ServerMessage, bool> stop)`, `Task SendRawAsync(string text)`, `Task<WebSocketCloseStatus?> ClosedStatusAsync()`, `void Abort()`.

- [ ] **Step 1: Write failing protocol tests**

```csharp
NormalConnection_ShowsExpectedSequenceAndCoordinates()
// connect fresh (empty log) -> Hello, Live(0); emit 5 -> seqs 1..5, each (X,Y) == PathModel.At(seq), DeviceId "reader-01"
ControlledDisconnect_ReplaysExactMissingRangeWithOneOverlap()
// fresh, emit 10, receive 1..10, close; emit 10 more; resume(lastSeq 10, same streamId)
// -> Hello, Replay(10,20), seqs 10..20, Live(20); emit sentinel -> next message is seq 21
TransitionEmit_ArrivesOnceAndInOrder()
// emit 20; Hooks.AfterHistoryCopied = one-shot () => Task.Run(() => Reader.EmitNext()).Wait(500)
// resume(10) -> ..., Live(20), seq 21; sentinel seq 22 next; 21 seen exactly once
OutsideWindow_SendsGap()
// LabFactory(replayWindow: 50); emit 100; resume(10) -> Hello, Gap(11,50), Replay(51,100), ..., Live(100)
StaleStreamId_SendsResetThenFreshBaseline()        // Review Focus 1
// emit 5; resume(streamId "old-run", lastSeq 400) -> Hello, Reset(log.StreamId), Reading seq 5, Live(5)
MalformedFirstFrame_ClosesWithPolicyViolation()    // Review Focus 2: "hello?" and {"type":"other"} -> 1008; Log.SubscriberCount == 0
UnknownDevice_ClosesWithPolicyViolation()          // deviceId "reader-99" -> 1008
AbortMidReplay_ReleasesSubscription()              // Review Focus 3: emit 50, resume(1), read 3 messages, Abort()
// -> poll-free check: await a TaskCompletionSource signalled when SubscriberCount hits 0 (expose a
//    test hook FeedHooks.SubscriptionDisposed : Action?), 5 s limit
NonWebSocketRequest_Returns400()
```

Add `public Action? SubscriptionDisposed { get; set; }` to `FeedHooks`; `FeedEndpoint` invokes it after disposing.

- [ ] **Step 2: Run** `dotnet test --filter FeedProtocolTests` — Expected: FAIL.

- [ ] **Step 3: Implement `FeedEndpoint.HandleAsync`.**

- [ ] **Step 4: Run** `dotnet test` — Expected: all PASS.

- [ ] **Step 5: Commit** `git commit -m "feat: websocket feed with resume, replay, gap and reset"`.

---

### Task 5: Browser viewer and the Playwright recovery test

**Files:**
- Create: `package.json` (devDependency `typescript`, script `build: tsc -p tsconfig.json`), `tsconfig.json` (strict, `target`/`module` ES2022, `rootDir` `src/DeviceLab.Server/viewer`, `outDir` `src/DeviceLab.Server/wwwroot/js`), `viewer/*.ts`, `wwwroot/index.html`, `wwwroot/styles.css`, `tests/DeviceLab.BrowserTests/{DeviceLab.BrowserTests.csproj,KestrelLab.cs,RecoveryFlowTest.cs}`
- Modify: `DeviceLab.Server.csproj` (target `BuildViewer`, `BeforeTargets="Build"`, `Inputs` = `viewer/*.ts`, `Outputs` = `wwwroot/js/main.js`; runs `npm run build` from the repo root; errors "Run npm ci in the repository root first" when `node_modules` is missing), `Program.cs` (`UseDefaultFiles`, `UseStaticFiles`)

**Interfaces:**
- Consumes: `/feed` protocol (Task 4), `/demo/config`, `/demo/path`, `/demo/emit` (Task 3).
- Produces, in the TypeScript modules:
  - `protocol.ts`: `ServerMessage` discriminated union mirroring the C# records (camelCase), `ResumeMessage`.
  - `sequencer.ts`: `class Sequencer { lastApplied: number | null; offer(seq: number): "apply" | "duplicate" | "gap"; reset(): void }` (null baseline applies anything; `<= lastApplied` duplicate; `== +1` apply; greater → gap, then applies and moves on).
  - `plot.ts`: `class Plot(svg: SVGSVGElement) { drawExpected(points: {x:number;y:number}[]); addPoint(x, y, kind: "live" | "replayed"); addGap(from, to, label: string); clear() }` (viewBox 0 0 100 60, y flipped).
  - `connection.ts`: `class FeedConnection` owning the `WebSocket`, sending `resume {deviceId, streamId, lastSeq}` on open, emitting parsed messages and `open`/`closed` callbacks; `drop(holdMs: number | "manual")` closes with code 4000 "demo drop"; `reconnectNow()`; unplanned close retries after 500/1000/2000/4000 ms, reset on `hello`.
  - `main.ts`: state machine `connecting → live | replaying → recovered`, any close → `disconnected`. Fresh `Live` → `live`; `Replay` → `replaying`; `Live` after a replay → `recovered`; `Reset` → clear plot, `sequencer.reset()`, log event.
- DOM contract (used by the Playwright test and the demo):
  - `#status[data-state]`, `#status-text` ("Live", "Disconnected", "Replaying #A–#B", "Recovered", "Recovered with gap")
  - `#counter-replayed` (readings applied during replay), `#counter-duplicates`, `#counter-gaps` (missing readings)
  - `#last-seq`, `#last-x`, `#last-y`, `#last-t`
  - `#btn-drop`, `#btn-drop-long` (hold = `replayWindow / ratePerSecond * 1000 + 2000` ms), `#btn-reconnect` (shown only with `?hold=manual` while disconnected)
  - `svg#plot`; `ol#events > li[data-event]` with `data-event` ∈ `connected|live|dropped|replay|duplicate|gap|reset|recovered`
  - Query `?hold=manual` or `?hold=<ms>` (default 3000)
  - `window.viewer = { appliedSeqs(): number[]; stateHistory(): string[] }`
  - Gap drawing: dashed grey segment from last applied point to first new point, labelled "readings A–B unavailable (outside replay window)"

- [ ] **Step 1: Browser test project.** `dotnet new xunit -o tests/DeviceLab.BrowserTests`, add `Microsoft.Playwright` and `Microsoft.AspNetCore.Mvc.Testing` 10.0.x, reference the server. `KestrelLab : WebApplicationFactory<Program>` sets `Reader:Mode=Manual`, calls .NET 10's `UseKestrel(0)` + `StartServer()` (check the exact API in the 10.0 package) and exposes `BaseAddress` and `HttpClient`. Install Chromium with `pwsh tests/DeviceLab.BrowserTests/bin/Debug/net10.0/playwright.ps1 install chromium`.

- [ ] **Step 2: Write the failing test**

```csharp
[Fact] public async Task Viewer_RecoversDroppedFeed_WithoutGapsOrDuplicates()
// goto {base}/?hold=manual; expect #status data-state "live"
// POST /demo/emit?count=10; expect #last-seq "10"
// click #btn-drop; expect data-state "disconnected"
// POST /demo/emit?count=10
// click #btn-reconnect; expect data-state "recovered"; expect #last-seq "20"
// appliedSeqs() == 1..20; #counter-duplicates "1"; #counter-gaps "0"; #counter-replayed "10"
// stateHistory() == ["connecting","live","disconnected","connecting","replaying","recovered"]
// li[data-event] order contains live, dropped, replay, duplicate, recovered
```

Waits use Playwright `Expect(...).ToHaveAttributeAsync / ToHaveTextAsync` (event-driven), never fixed delays.

- [ ] **Step 3: Run** `dotnet test tests/DeviceLab.BrowserTests` — Expected: FAIL (no page).

- [ ] **Step 4: Implement the viewer.** `npm i -D typescript`, write the modules, `index.html`, `styles.css` (status colours: live green, disconnected red, replaying amber, recovered green with amber outline; replayed points amber, live points blue, expected path light grey).

- [ ] **Step 5: Run** `dotnet test` (whole solution) — Expected: all PASS.

- [ ] **Step 6: Manual check.** `dotnet run --project src/DeviceLab.Server`, open the page, press Drop (3 s) and Drop past window, and confirm both recoveries look right. Screenshot to the scratchpad, not the repo.

- [ ] **Step 7: Commit** `git commit -m "feat: typescript viewer and playwright recovery test"`.

---

### Task 6: Demo, README and CI

**Files:**
- Create: `tests/DeviceLab.BrowserTests/DemoRecording.cs`, `scripts/make-gif.mjs`, `docs/media/*`, `README.md`, `.github/workflows/ci.yml`
- Modify: `package.json` (devDependencies `gifenc`, `pngjs`; script `demo:gif: node scripts/make-gif.mjs artifacts/demo-frames docs/media/demo.gif`)

**Interfaces:**
- Consumes: the DOM contract and `KestrelLab` from Task 5 (in Timer mode for the recording: `UseSetting("Reader:Mode","Timer")`).

- [ ] **Step 1: Demo recording.** `DemoRecording.Record_Demo` runs only when env `DEMO_RECORD=1` (otherwise returns early). Viewport 1000×700. Scenario: live for ~4 s → Drop (3 s hold) → wait `recovered` → ~3 s live → Drop past window → wait `recovered` → ~2 s. It saves a frame every 200 ms to `artifacts/demo-frames/0001.png…` and stills `docs/media/live.png`, `disconnected.png`, `recovered.png` (recovered after the short drop) and `recovered-gap.png`.

- [ ] **Step 2: `scripts/make-gif.mjs <framesDir> <out>`** decodes the PNGs with `pngjs`, scales them to 640 px wide, quantises them with `gifenc`, uses a 200 ms frame delay and loops. Run `$env:DEMO_RECORD=1; dotnet test --filter Record_Demo; npm run demo:gif`. Expected: `docs/media/demo.gif` under 5 MB. Look at the stills, and confirm they show only synthetic data.

- [ ] **Step 3: README.md** (short). Cover:
  - what it shows (opening with the GIF) and a "Run it in two minutes" section (`npm ci`, `dotnet run --project src/DeviceLab.Server`, open the URL, press Drop)
  - a Mermaid sequence diagram of drop → resume → replay → live
  - the transition bug and the one-lock fix
  - the window-exceeded behaviour and `streamId` reset
  - a WebSockets vs SignalR (and SSE) table
  - which test proves what
  - limits: one process, in-memory, one device, no load figures measured

  Any number quoted (test counts, GIF timings) is measured and dated 2026-12.

- [ ] **Step 4: CI** `ci.yml`: on push and pull_request to `main`, `ubuntu-latest`, `actions/setup-dotnet` 10.0.x, `actions/setup-node` 24, then:
  1. `npm ci`
  2. `dotnet build -c Release`
  3. `pwsh tests/DeviceLab.BrowserTests/bin/Release/net10.0/playwright.ps1 install --with-deps chromium`
  4. `dotnet test -c Release --no-build`

  Use `permissions: contents: read`.

- [ ] **Step 5: Run** `dotnet test` locally once more — Expected: all PASS.

- [ ] **Step 6: Commit** `git commit -m "docs: README, demo media and CI"`.

---

### Task 7: Review and push to the private repo

- [ ] **Step 1: Whole-branch review** with a fresh reviewer against the spec and the Review Focus list. Fix findings with tests.
- [ ] **Step 2: Scrub check.** Search tracked files and commit history for workplace and client references. Confirm every commit uses the owner's GitHub-provided `noreply` address.
- [ ] **Step 3: Create and push.** `gh repo create DmitryLyubaev/device-integration-lab --private --source . --push`. Expected: `gh repo view DmitryLyubaev/device-integration-lab --json visibility` → `PRIVATE`.
- [ ] **Step 4: Report** the CI result from the first run once (no background watching without the owner's go-ahead), then hand over for publication review.
