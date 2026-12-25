# Logging & Observability: SimLog and AppLog

> Read this before adding a logger to a new class, before changing how a project initializes logging, or before debugging "my log lines don't
> show up." Every YAAT class logs through one of two static facades — `SimLog` (in `Yaat.Sim`, shared) or `AppLog` (in `Yaat.Client.Core`,
> desktop-only). The per-class incantation is mandatory and the threading model behind `SimLog` is non-obvious; this doc is the single source for both.

## Two facades, one sink

There are two static logger facades:

- **`SimLog`** (`src/Yaat.Sim/SimLog.cs`) — used by everything in `Yaat.Sim`, which both `Yaat.Client` and `yaat-server` share. It has no
  filesystem opinion of its own; whoever hosts `Yaat.Sim` (the client, the server, a tool, a test) wires an `ILoggerFactory` into it at startup.
- **`AppLog`** (`src/Yaat.Client.Core/Logging/AppLog.cs`, namespace `Yaat.Client.Logging`) — the desktop client's facade. It owns the file sink
  and, critically, calls `SimLog.Initialize(_factory)` (`AppLog.cs:28`) so that **Sim log lines land in the same `yaat-client.log` file**. There is
  one factory, two front doors.

A class picks its facade by project: code in `Yaat.Sim` uses `SimLog`; code in `Yaat.Client` uses `AppLog`. They are not interchangeable —
`SimLog.CreateLogger` returns a *deferred* logger (see below) while `AppLog.CreateLogger` returns a concrete one, and that difference matters for
static fields.

## The mandatory per-class pattern

Every Yaat.Sim class that logs declares, as a `private static readonly` field:

```csharp
private static readonly ILogger Log = SimLog.CreateLogger("ClassName");
```

This is **not optional** (CLAUDE.md, Error Handling). Real examples: `FlightPhysics.Log`, `GroundConflictDetector.cs:60`,
`AircraftProfileDatabase.cs:12`. Two details that trip people up:

- **The category is a string literal, not `typeof(T).Name`.** Most loggers live in `static` classes (`FlightPhysics`, `GroundConflictDetector`)
  where there is no instance type `T` to reflect on, so the category is written out by hand: `SimLog.CreateLogger("FlightPhysics")`. The category
  string is what the test-capture filter and `LayoutInspector`'s `--debug-*` flags match against, so keep it equal to the class name.
- **`SimLog.CreateLogger<T>()` exists** (it returns a logger whose category is `typeof(T).Name`) but the string overload is the
  convention for the static-class case so the category is visible at the call site.

`AppLog` follows the same shape in `Yaat.Client`: `private static readonly ILogger Log = AppLog.CreateLogger<MyWindow>();`
(`ArrivalGeneratorsEditorWindow.axaml.cs:12`) or the string overload (`FlightPlanEditorManager.cs:12`). See the footguns section for why static
`AppLog` fields are safe in the client but would not be in Sim.

## LoggerMessage

In a folder converted to LoggerMessage, a log call goes through a `[LoggerMessage]` source-generated extension method on `ILogger`, not `LogDebug`, `LogInformation`, `LogWarning` and the like. The `Log` field above stays as it is. Each file's methods sit in a class at the end of that file:

```csharp
Log.CouldNotDeleteTheTemporaryFile(ex, tmpPath);

internal static partial class StoreFilesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the temporary file {Path}")]
    internal static partial void CouldNotDeleteTheTemporaryFile(this ILogger logger, Exception ex, string path);
}
```

- **Class name**: the file stem without its non-alphanumerics, plus `Log` (`FlightPhysics.CommandQueue.cs` → `FlightPhysicsCommandQueueLog`).
- **Adding a log call**: add a method to the file's `<Stem>Log` class (create the class if the file has none) and call it as `Log.<Name>(args)`. Give the method a name no other log method in the namespace has. No event ids.
- **`IsEnabled` guards**: the generated method checks the level itself, so do not guard a call whose arguments are cheap (locals, fields, properties). Keep the guard when building an argument costs something (a method call, LINQ, string formatting).
- **Where it is enforced**: CA1848 is `warning`, so an error under `TreatWarningsAsErrors`, in the folders with their own CA1848 section in `.editorconfig` (each converted folder gets its own section, so `.editorconfig` is the list). It is off under `tests/` and for `build/sherpa/EnsureSherpaNatives.cs`, and a `suggestion` elsewhere.
- **Converting a folder**: `tools/Yaat.LoggerMessageCodemod`, a throwaway Roslyn tool outside `yaat.slnx`, rewrites the calls; run it from the repo root with `--dry-run` first. It may put a large file's log class in a sibling `<Stem>.Log.cs`.

  A `Log(LogLevel, …)` call with a level chosen at run time becomes a method taking `LogLevel level` first (one with a nullable or collection argument is skipped for hand conversion, since the generator prints null there as an empty string, not `(null)`), and a `Message =` line past 150 characters is split into `+`-joined literals.

  It has no `--exclude`: select a folder minus a subfolder with one `--include` per remaining item, each glob single-quoted, since Git Bash expands an unquoted `**` and the tool then prints its usage line.

  A method whose body was only a dropped guard and a log call, and that holds a comment, is left as a block body, which IDE0022 refuses: rewrite it as an expression body by hand. A dropped guard that sat in an `else` branch leaves an unbraced `else` before the log call, which IDE0011 refuses: add the braces by hand.

  Two log classes in one namespace can get methods of the same name, which CS0121 refuses as an ambiguous call where one project sees the other's internals: rename one side's methods with a prefix naming its type. In a `.axaml.cs` file the codemod names the class from the file name (`MainWindowaxamlLog`): rename it to `{Type}Log`. It passes over a null-conditional `logger?.LogWarning(…)` call without a SKIP line, so only the build's CA1848 errors show it: convert it by hand, keeping the `?.`. Add the folder's `.editorconfig` section with the conversion.

```bash
dotnet run --project tools/Yaat.LoggerMessageCodemod -c Release -- --project <csproj> --include <repo-relative glob> [--include <glob>...] [--dry-run]
```

It prints a `CONVERT` or `SKIP` line per call and a `TOTAL`, and exits 3 when the restore fails or the project does not compile.

## SimLog's deferred-resolution model

The subtle part of `SimLog` is that those `static readonly Log` fields are constructed at **class-load time** — which, for many classes, happens
*before* any `Initialize` call has run (a test references `FlightPhysics`, triggering its static ctor, before the test wires up its factory). A
naive facade would capture whatever factory existed at that moment (none) and log to nothing forever.

`SimLog.CreateLogger` dodges this by returning a `DeferredLogger` (`SimLog.DeferredLogger`) that holds only the **category string**, not a resolved logger.
Every `Log(...)`, `IsEnabled(...)`, and `BeginScope(...)` call re-resolves the current factory at call time via `DeferredLogger.Resolve`:

```csharp
var factory = _scopedFactory.Value ?? _staticFactory ?? NullLoggerFactory.Instance;
return factory.CreateLogger(category);
```

So the resolution order is **AsyncLocal scoped → process-wide static → `NullLoggerFactory`**. A static field created at class-load picks up the real
factory as soon as one is installed, because it never cached anything.

## The AsyncLocal-vs-static split

`SimLog` keeps **two** factory slots:

```csharp
private static ILoggerFactory? _staticFactory;
private static readonly AsyncLocal<ILoggerFactory?> _scopedFactory = new();
```

The two `Initialize` entry points set them differently:

| Method | Sets `_staticFactory` | Sets `_scopedFactory` (AsyncLocal) | Used by |
|---|---|---|---|
| `Initialize(factory)` | yes | yes | Production startup (server, client, tools) |
| `InitializeForTest(factory)` | **no** | yes | Tests only (via `SimLogBuilder`) |

The reason for the split is spelled out in the source comments (above the factory fields and on `SimLog.InitializeForTest`):

- **Tests run in parallel** (xUnit). Each test wires its own `ITestOutputHelper`. If a test set the process-wide static factory, it would leak its
  output helper into unrelated parallel tests — and when that helper is disposed at the test's end, the others get NREs writing to it.
  `InitializeForTest` writes **only** the AsyncLocal slot, which flows with the test's `ExecutionContext` and stays private to that test.
- **The server** dispatches work onto thread-pool workers whose `ExecutionContext` may not carry the AsyncLocal value set during host startup. The
  process-wide static is the unconditional fallback that every thread sees regardless of context flow. That's why production `Initialize` sets
  *both*: AsyncLocal for whoever inherits the startup context, static for everyone else.

## Production init sites

Each host installs a factory exactly once at startup:

- **Server** — `ServerApp.cs:127` (yaat-server): `SimLog.Initialize(app.Services.GetRequiredService<ILoggerFactory>())`. It hands the ASP.NET DI
  `ILoggerFactory` to `SimLog` after `builder.Build()`, so Sim logs flow through the same provider stack as server logs.
- **Desktop client** — `Program.cs:25-26` (yaat): `YaatPaths.Initialize("yaat")` then `AppLog.Initialize("yaat-client.log")`. `AppLog.Initialize`
  builds a `FileLoggerProvider`, wraps it in a `LoggerFactory` at `LogLevel.Debug`, and forwards it to `SimLog.Initialize` (`AppLog.cs:17-29`).
- **LayoutInspector** — `Bootstrap.cs:94`: builds a `LoggerFactory` (default `LogLevel.Warning`, bumped per category by `--debug-fillets` /
  `--debug-exits`, `Bootstrap.cs:81-92`) and calls `SimLog.Initialize`.
- **WASM strips tool** — `tools/Yaat.VStrips.Web/Program.cs:28-33`: inlines a `ConsoleLineLoggerProvider` factory and calls `SimLog.Initialize`
  directly. (`AppLog.InitializeForBrowser` — `AppLog.cs:39` — exists for this purpose but is unused; the WASM client no longer references
  `Yaat.Client.Core`, so the tool builds the provider itself.)
- **TDLS web tool** — `tools/Yaat.VTdls.Web/Program.cs:31`.

`AppLog.Initialize` is called **once** (from `Program.cs`); there is no second production call site.

## The sinks

Two `ILoggerProvider` implementations exist, both in `Yaat.Client.Core` / `Yaat.Client.Strips`:

### `FileLoggerProvider` / `FileLogger` (desktop)

`src/Yaat.Client.Core/Logging/FileLoggerProvider.cs`:

- **Rolls the previous session aside on every launch**: `yaat-client.log` → `.log.1` → `.log.2` → `.log.3`, oldest dropped
  (`RotatePreviousLogs`). The live log is then opened with `FileMode.Create`, so the current session always starts clean while the
  last three sessions survive. This exists so a user who hits a freeze or crash and *then* reopens YAAT to collect their log still has
  the failing session on disk — before rotation, relaunching destroyed the only record of the failure.
- A bug report bundle (Save Bug Report Bundle, File Bug Report) carries the rotated sessions too, as `yaat-client.1.log` … `.3.log` (`FileLoggerProvider.PreviousLogs`), so a relaunch before saving does not lose the reported session. The bundle's copies are scrubbed by `ClientLogScrubber` (people → the server log's pseudonyms, or `??` where the list misses them; user folder, private servers, secrets; the bundle's recording is pseudonymised on the server, see [`snapshots-and-replay.md`](snapshots-and-replay.md)); the files on disk are never changed.
- Rotation is best-effort: if the files can't be moved (most often a second client instance holding a handle), the failure is written
  as the first line of the new log rather than thrown, and the log still opens.
- `FileShare.ReadWrite | FileShare.Delete` so the file is readable (and deletable) while the app holds it open — you can tail it live.
- `StreamWriter { AutoFlush = true }` (`FileLoggerProvider.cs:20`) and a process-wide `lock (WriteLock)` around each write (`FileLoggerProvider.cs:71`) so
  concurrent log calls don't interleave.
- Line format is ``$"{yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {category}: {message}"`` using **local time with its UTC offset** (`DateTimeOffset.Now`, `FileLogger.Log`), with the level
  rendered as the four-char tags `trce`/`dbug`/`info`/`warn`/`fail`/`crit`. An attached `Exception` is written on its own following line.
- `FileLogger.IsEnabled` returns `logLevel != LogLevel.None` — the sink does **not** filter by level. Level/category filtering is the
  `LoggerFactory`'s job (the factory `AppLog` builds is set to `LogLevel.Debug` minimum), not the sink's.

### `ConsoleLineLoggerProvider` (WASM)

`src/Yaat.Client.Strips/Logging/ConsoleLineLoggerProvider.cs` — used by the browser/WASM strips client, where there is no filesystem. It writes one
line per entry to `Console.Out` (or `Console.Error` for `Warning` and above, `ConsoleLineLoggerProvider.cs:49-56`); Mono-WASM forwards those to the browser
DevTools console. Its format is **not** the same as the file sink despite the docstring's claim that it "mirrors" it: it is
`[HH:mm:ss.fff TAG category] message` using **UTC** (`DateTime.UtcNow`) and three-char tags `TRC`/`DBG`/`INF`/`WRN`/`ERR`/`CRT`
(`ConsoleLineLoggerProvider.cs:34-44`). Like the file sink, `IsEnabled` only rejects `LogLevel.None`.

## Where the logs land

Read these files first before speculating about a runtime error:

- **Client**: `%LOCALAPPDATA%/yaat/yaat-client.log`. The path is `YaatPaths.Combine("yaat-client.log")` (`AppLog.cs:19`), and `YaatPaths.AppDataRoot`
  honors the `YAAT_APPDATA_DIR` env override (`YaatPaths.cs:23-36`) — so a test or sandbox can redirect it without touching your real profile.
- **Server**: `yaat-server.log` at `AppContext.BaseDirectory` (`ServerApp.cs:54`), which in a Debug build resolves to
  `src/Yaat.Server/bin/Debug/net10.0/yaat-server.log` relative to the yaat-server repo root. The server logs the resolved path at startup
  (`ServerApp.cs:130`). In the container `Yaat:LogPath` puts it on the `yaat-logs` volume instead.

### Server log retention

Server log lines carry CIDs, and a refused CRC socket's IP, so no line is kept past `Yaat:LogRetentionDays` (default 90, at least 3) ([data-handling.md](data-handling.md)):

- `RollingLogWriter` rolls the live file to `yaat-server.log.1` (older generations shift up; there is no fixed count, and gaps left by pruning are tolerated) at process start, past 50 MB, and at the first write after a UTC day change, so no rolled file spans more than one UTC day.
- After every roll it deletes rolled files last written more than `retention - 2 days` ago (one day for the span of a file, one for the daily pass's phase), then the oldest while the rolled set exceeds 450 MB. Each delete is tried on its own, so one locked file does not keep the rest. Age is the file's last-write time: copy the volume with times preserved.
- yaat-server's `DataRetentionHostedService` calls `FileLoggerProvider.EnforceRetention()` once a day, so a server that writes nothing still rolls and prunes.
- A roll that fails (a handle blocking the move, on Windows) is retried on the next write or daily pass, and the live file keeps the date it was opened on; if it would outlive the retention that way, it is truncated.
- When `Yaat:LogPath` is set (the container), the console provider is filtered to Critical: Docker's json-file stdout stream has no age limit, so `docker compose logs` must not hold the lines the cap covers. The file on the volume is the log; `tools/fetch-server-logs.ps1 -Files` fetches it.

## Hub calls rejected before the hub runs

A `/hubs/training` call whose arguments do not bind to the hub method (no such method, or a different argument count or types, as when the client and the server are built from different versions) is answered by SignalR before `TrainingHub` or any hub filter runs. The client sees only `Failed to invoke '<Method>' due to an error on the server.`, and the hub's own log lines for the call are absent. The framework logs the refusal at Debug under `Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher`, which the shipped `"Microsoft.AspNetCore": "Warning"` rule drops.

yaat-server's `BindingFailureLoggingHubProtocol` (installed by `ServerApp.AddTrainingHubSignalR`) logs a Warning for each such call, with the exception attached: `Hub call {Target} (invocation {InvocationId}) refused: this server has no such method.` or `... refused before it ran: its arguments do not match this server's method.`, each ending with the advice to update the older of client and server. A refused stream item logs `Hub stream item for stream {StreamId} refused ...`. Target and ids are cut to 128 characters with control characters shown as `?`, and the arguments are never logged. See [training-hub-contract.md](training-hub-contract.md#changing-a-hub-methods-parameters).

Turning `Microsoft.AspNetCore.SignalR` up to Debug (`-- --Logging:LogLevel:Microsoft.AspNetCore.SignalR=Debug` on a source-run server) is a diagnosis-only switch: it also logs every invocation with its arguments, a whole `LoadScenario` JSON included, into the 90-day server log. Switch it back off afterwards.

## Seeing logs in tests

By default, `SimLog`'s fallback is `NullLoggerFactory` — so in a test that hasn't wired anything, **every Yaat.Sim log line is silently discarded.**
If you expected log output and see none, this is why; do not conclude logging is broken or reach for ad-hoc print statements.

Wire xUnit output through `SimLogBuilder` (`tests/Yaat.Sim.Tests/Helpers/SimLogBuilder.cs`):

```csharp
SimLogBuilder.CreateForTest(output)            // ITestOutputHelper
    .EnableCategory("FlightPhysics", LogLevel.Debug)
    .InitializeSimLog();                        // calls SimLog.InitializeForTest(Build())
```

Behavior to know:

- **Default level is `Warning`+** for categories you don't explicitly enable (`SimLogBuilder.cs:16`). Your class's `Debug`/`Info` lines stay invisible
  until you `EnableCategory(...)` it. Change the floor for unlisted categories with `WithDefaultLevel(...)` (`SimLogBuilder.cs:26`).
- **`EnableCategory` is a case-insensitive substring match** against the logger category (`SimLogBuilder.cs:62`), not an exact match — `"Physics"`
  catches `FlightPhysics`.
- `InitializeSimLog()` routes through `SimLog.InitializeForTest` (`SimLogBuilder.cs:80`), so it sets only the AsyncLocal scoped factory and never the
  process-wide static — this is what keeps parallel tests isolated.
- The builder depends on `MartinCostello.Logging.XUnit.v3` (`builder.AddXUnit(output)`, `SimLogBuilder.cs:53`).

Captured output reaches the console only when the test project runs as a process (`dotnet test` shows summaries and failures only): `dotnet run --project tests/Yaat.Sim.Tests -c Release -- --filter-method "*<TestName>*" --show-live-output on 2>&1 | tee .tmp/test.log`. See [test-harness.md](test-harness.md#running-tests).

Some test classes wire a factory directly instead of using the builder (e.g. `AtFixTriggerDuringPhasesTests.cs:39-40` builds an `AddXUnit` factory at
`LogLevel.Debug` and calls `SimLog.InitializeForTest`). That is fine — the rule is only that tests use **`InitializeForTest`**, never `Initialize`.

## Diagnosing UI freezes and crashes (client)

The desktop client runs `UiThreadWatchdog` (`Services/UiThreadWatchdog.cs`, started from `App.OnFrameworkInitializationCompleted`): a background
thread posts a heartbeat to the dispatcher every 500 ms, and when the UI thread cannot service it for more than ~2 s the watchdog escalates through
three log signatures. It measures the **UI** thread only — a saturated *render* thread never trips it.

1. **`UI thread STALLED`** — logged with a snapshot (`workingSet`, `managedHeap`, `memLoad%`, `lastGCPause`, thread count), followed on recovery by
   `UI thread responsive again after N ms … GC during stall: gen0+X gen1+Y gen2+Z`. Read the pair together:
   a **gen0 storm with `gen2+0`, `lastGCPause=0ms` and low `memLoad`** is a UI-thread allocation storm (some handler doing O(n) work per event),
   not a GC pause and not memory pressure. A large `lastGCPause` with a gen2 increment is a genuine full-GC stall.
2. **`UI thread FROZEN`** with no `responsive again` line — a hard freeze. On Windows the watchdog then (a) writes a minidump
   (`FreezeDumpWriter`, `yaat-freeze-<timestamp>.dmp` next to the log, three kept), (b) shows a native "stopped responding" message box, and
   (c) self-attaches via ClrMD (`ManagedStackCapture.TryCaptureAllThreads`) and logs **`Managed stacks at freeze (UI thread first)`**. The block
   marked `[UI THREAD]` is the wedged stack — start there. The managed capture stops at native transitions, so a freeze inside a P/Invoke
   (a native teardown wait, a blocking hook) is only visible in the `.dmp`. Non-Windows platforms get the log line only.
3. **Freeze with no matching terminal traffic** — if SignalR reconnects on a background thread while the UI stays frozen and no terminal message
   accompanies it, the freeze happened *before* server teardown, i.e. inside `MainWindow.OnClosing` or another shutdown path
   (see `client-mainviewmodel.md` → Shutdown protocol).

Other rules for freeze/crash triage:

- **After a relaunch the crash session is no longer `yaat-client.log`.** The log rotates per launch (`FileLoggerProvider`, three previous
  sessions kept as `.1` … `.3`), so the live file after a relaunch is the post-crash session and the crash is in `yaat-client.log.1` — or gone
  after four launches. Ask for the whole set *and* the `.dmp` immediately, or analyze the dump instead:
  `dotnet tool install -g dotnet-dump`, then `dotnet-dump analyze <dmp> -c "clrthreads"` (the thread with an exception in the last column),
  `-c "setthread <DBG#>" -c "clrstack" -c "printexception <objaddr>"`. An STA thread running `Avalonia.Rendering.Composition.*` frames is the
  compositor render thread; an `ExecutionEngineException` there with SkiaSharp frames on the stack is a native use-after-free (see
  `ground-rendering.md` → Pitfalls, the `SKImage` dispose rule).
- **macOS system reports never symbolicate JIT frames.** `.cpu_resource.diag`, `.hang`, and Activity Monitor `sample` show managed methods as
  `??? (in <unknown binary>)`; only native frames resolve (`libSkiaSharp`, `libAvaloniaNative`, the GC/allocator such as `RhpNewObject` /
  `WKS::gc_heap`). That is enough to tell *which thread* and *what class of work* — render-thread CPU burn looks like `libSkiaSharp` →
  `GLEngine` → `AppleMetalOpenGLRenderer` → Metal, a UI-thread hang looks like the main thread in `PlatformThreadingInterface::RunLoop` →
  CFRunLoop observers → allocation with the render thread idle in `InternalWaitForMultipleObjectsEx` — but not the C# line. `.hang` is a
  full-system spindump; filter to the `Yaat.Client` process. Naming the managed method needs a repro under `dotnet-trace`.
- **Headless UI tests cannot reproduce native close wedges.** Headless Avalonia tolerates re-entrant `Close()` and has no native hook teardown, so
  the window-lifecycle tests pin the state contract only; a hang in a native `Dispose` on the shutdown path shows up only in the `.dmp`/managed
  stacks from a real run.

## Footguns / Pitfalls

- **Sim log lines vanish in tests by default.** `SimLog` falls back to `NullLoggerFactory`, so without a `SimLogBuilder.InitializeSimLog()` call every
  `Yaat.Sim` log line is dropped. Wire the builder before assuming logging is broken.
- **`SimLogBuilder`'s default is `Warning`+.** `Debug`/`Info` from your class is silent until you `EnableCategory("YourClass", LogLevel.Debug)`
  (substring, case-insensitive). Forgetting this looks identical to "logging is off."
- **Never call `SimLog.Initialize` from a test — use `InitializeForTest`.** `Initialize` sets the *process-wide static* factory, leaking the test's
  `ITestOutputHelper` into unrelated parallel tests; when that helper is disposed at the originating test's end, the others throw. Always go through
  `SimLogBuilder` (which calls `InitializeForTest`).
- **Static-singleton races compound logging confusion.** Tests reading `TestVnasData`-populated singletons can race when run alongside profile-loading
  classes; symptoms can look like flaky log/value mismatches. (A dedicated test-harness reference doc is planned but not yet written; for now see
  CLAUDE.md's "Static singleton races" rule for the `TestVnasData.EnsureInitialized()` fix.)
- **`AppLog.CreateLogger` does NOT defer.** It returns a concrete logger resolved against `_factory` at call time (`AppLog.cs:49-67`); if `_factory`
  is still null it returns a `NullLogger` *permanently*. A `static readonly ILogger Log = AppLog.CreateLogger<T>()` field captured before
  `AppLog.Initialize` runs would log to nothing forever. This is safe in `Yaat.Client` only because those types (Avalonia windows, services) are not
  class-loaded until after `Program.cs` has run `AppLog.Initialize`. Unlike `SimLog`, there is no `DeferredLogger` safety net here.
- **The `[TryTaxi] … route resolved` server log line never lists route warnings.** A TAXI's warnings (`Taxiing M1 against one-way direction`, `M1 not in clearance`, an occupied stand) reach the RPO on the result line or the amber warning line (`GroundCommandHandler.RouteWarningsFor`), so a bundle's silence about them in that log line is not evidence the route carried none.
- **Only the last three sessions are retained** (`yaat-client.log.1` … `.3`). A user who relaunches four times after a failure has
  overwritten the interesting log; ask for it early. Note the rotation is per *launch*, not per day or per size.
- **AsyncLocal resolution depends on `ExecutionContext` flow.** Code that breaks the context (a raw `new Thread`, certain `Task.Run` continuations on
  the server) may fall through to the static factory instead of a scoped one. Usually harmless in production (the static is set), but in a test it can
  mean your scoped `InitializeForTest` factory is bypassed and the line goes to `NullLoggerFactory` instead.
- **The WASM console format is not the file format.** Despite the `ConsoleLineLoggerProvider` docstring, the DevTools-console output uses UTC and
  three-char tags, while the file uses local time and four-char tags. Don't assume timestamps from the two sinks are comparable.

## File map

One entry per file; paths are relative to `src/Yaat.Client.Core/`.

```
Logging/
  AppLog.cs                     # Static logger factory; Initialize(logFileName) called by each desktop app's Program.cs. Wraps SimLog; both Initialize paths also register RecentErrors (AppLog.RecentErrors, the RecentErrorLog). WASM has its own inline init in Program.cs that wires SimLog directly.
  RecentErrorLog.cs             # ILoggerProvider keeping the last 200 Error/Critical entries (RecentErrorEntry) with ever-growing sequence numbers; Since(sequence, max) reads the newer ones. Registered by AppLog as AppLog.RecentErrors
  FileLoggerProvider.cs         # Writes to YaatPaths.AppDataRoot/<logFileName> (yaat-client.log); rotates the previous 3 sessions to .log.1/.2/.3 on launch so a relaunch can't destroy a crash/freeze log (PreviousLogs lists them for bug report bundles); lines are stamped with date, time and UTC offset
  ClientLogScrubber.cs          # Scrubs a client log's text for a bug report bundle (never the file on disk): participants → the server log's pseudonyms (SessionLogAnonymizer), structural passes (terminal initials slot, (from XX), the who of a [Terminal] [System] room line, RPO pull names, CRC lobby entries, CALLSIGN (Name), a CRC client's bare real name in its event, kick and message lines; a token looking like a pseudonym is kept only when the list issued it) → pseudonym or ??; one-word saved-server hosts only where a host stands, user folder → %USERPROFILE% / {user}, user and machine names, the user's own server hosts (ServerHostsOf: connected + saved, minus official and loopback) → {server}, non-loopback IPv4/IPv6 → {ip}, emails and tokens → placeholders. Scrubbing runs off the UI thread
```
