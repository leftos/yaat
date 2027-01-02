# YAAT rules for an implementer

What an implementer applies in this repository and in `yaat-server`. The root `CLAUDE.md` is the orchestrating session's file: everything in it that an implementer needs is here or linked here. A brief wins over this file where the two differ.

## Read for the paths you edit

These files do not load by themselves in a worktree. Read each one whose row matches the brief, under the worktree root, before the first edit.

| You edit | Read first |
|---|---|
| anything under `tests/` | [`tests/CLAUDE.md`](../../tests/CLAUDE.md), then [`test-harness.md`](../test-harness.md) for a Sim or UI test |
| `src/Yaat.Sim/Commands/`, `COMMANDS.md` | [`.claude/rules/commands.md`](../../.claude/rules/commands.md) |
| `src/Yaat.Client*/`, `tools/Yaat.*.Web/`, any `.axaml` | [`.claude/rules/client-ui.md`](../../.claude/rules/client-ui.md) |
| a text the user reads in a window (`src/Yaat.Client*/`, the web tools, `src/Yaat.Sim/Authoring/`) | [`ui-text.md`](../ui-text.md) |
| `src/Yaat.Sim/Data/Vnas/` | [`.claude/rules/cifp-parser.md`](../../.claude/rules/cifp-parser.md) and `tools/Yaat.CifpInspector/CLAUDE.md` |
| `RouteExpander`, `NavigationDatabase*` | [`.claude/rules/route-expansion.md`](../../.claude/rules/route-expansion.md) |
| `AircraftCategory.cs`, `src/Yaat.Sim/Phases/Ground/` | [`.claude/rules/aviation-constants.md`](../../.claude/rules/aviation-constants.md) |
| Python under `tools/` or `docs/` | [`.claude/rules/python-tools.md`](../../.claude/rules/python-tools.md) |
| an airport's ground graph | `tools/Yaat.LayoutInspector/CLAUDE.md`; take LayoutInspector's flags from it, never from memory |

For the subsystem itself, go from the Areas table of [`architecture.md`](../architecture.md) to the area doc's task row and the subsystem doc it names.

## Constraints

- **Stack**: .NET 10, C# (nullable, implicit usings), Avalonia UI, CommunityToolkit.Mvvm, SignalR, MessagePack for CRC. `Yaat.Sim` has no UI dependency; SkiaSharp arrives through `Avalonia.Skia`, never as a direct package reference.- **Reference direction**: `Yaat.Client` → `Yaat.Client.Core` → `Yaat.Client.Tdls` → `Yaat.Client.Strips` → `Yaat.Sim` → `Yaat.Phraseology`. A client type a web front-end also uses goes in Strips or Tdls.
- **Thin server**: `yaat-server` relays between the simulation and the clients. State and decisions belong in `Yaat.Sim`.
- **Determinism**: a recording replays exactly. AI brains never run in a replay, and the same seed gives the same run byte for byte. No wall clock and no unseeded randomness in simulation code; new state a replay or restore needs goes into the snapshot ([`snapshots-and-replay.md`](../snapshots-and-replay.md)).
- **Aviation facts are not guessed.** Rates, distances, phraseology and procedures come from the brief or from the local FAA files under `.claude/reference/faa/`, never from memory or the web. A gap is reported, not filled.
- **A scope or strip entry never flies an aircraft**: ERAM and STARS entries are data, and pilots follow controller commands alone.

## Patterns

- **SignalR**: JSON on `/hubs/training`; the client's DTO records are in `src/Yaat.Client.Core/Services/ServerConnection.cs`, the server's methods in the `TrainingHub` partials (`Hubs/TrainingHub*.cs`). Callbacks reach the UI through `Dispatcher.UIThread.Post()`.
- **MVVM**: `[ObservableProperty]` and `[RelayCommand]`; a `_camelCase` field becomes a `PascalCase` property.
- **NavigationDatabase** is a static singleton. Tests install another one only through `ScopedOverride`.
- **No dependency injection in the client**: `MainWindow` creates `MainViewModel`.
- `SimulationWorld.GetSnapshot()` returns a shallow copy: read it, never change it.
- **Per-user paths** go through `YaatPaths.AppDataRoot` or `YaatPaths.Combine`, never `Environment.GetFolderPath`.

## Build and test

Every `dotnet` build, test or run goes through the gate, as a call of its own, never inside `pwsh -Command`. From `X:/dev/yaat`, for a worktree:

```bash
pwsh tools/gate.ps1 run --cd <worktree>/yaat --log .tmp/<name>.log --timeout <seconds> --slot heavy -- dotnet test --project tests/<Project> -- --filter-class "*.<Class>"
```

- **Timeouts**: 30 for a filtered test, 300 for a build, 660 for one whole test project. They are counted on a clock adjusted for load. `~/.claude/docs/gate.md` says how to read a `STALLED`, `TIMED OUT` or `BACKSTOP` verdict.
- Never pass `--local`: the run belongs on a builder. A test that needs Windows (`Yaat.ClientDriver.Mcp.Tests`: process handles, windows) takes `--os windows`, which keeps it off the Mac. Paths after `--` are relative to the worktree root.
- **A one-off script that builds, tests or measures** goes in `.tmp/routed/<name>/` of the worktree half it runs from, in either repository, and is run from that root as `pwsh -NoProfile -File .tmp/routed/<name>/<script>.ps1` through the gate. It then routes to a builder, `--os windows` included; a one-off script in `tools/` is refused. It uses only paths inside the worktree.
- **The last gate of a run** is three things, and never the whole suite: `pwsh tools/test-all.ps1 -BuildOnly` (both repositories build; a signature change that breaks `yaat-server` does not show in a yaat build), the test classes the change reaches, the at-risk ones of the brief included, and the **convention tests**, which fail for a change anywhere:
  - yaat: `--filter-class "*.RecordingCorpusRoutingCensusTests" "*.GroundPhaseConvention*" "*.PrecomputeSourceHashesTests" "*.SplitBlockPreservationTests" "*.ClassifyCommandCompletenessTests" "*.SnapshotSchema*" "*.TickPerformanceRegressionTests"` on `tests/Yaat.Sim.Tests`;
  - `yaat-server`: `--filter-class "*.ScenarioLoadPrepareCommitTests"` on `tests/Yaat.Server.Tests`.
- **The whole suite of both repositories** is `pwsh tools/test-all.ps1`, called bare from the worktree's yaat root: it gates itself. An item runs it once, on its final state, and once more after a red one. That run is the orchestrator's, at the landing; run it only when the brief says so.
- Before renaming or re-signing a public `Yaat.Sim` member, search its name in `../yaat-server` and edit that side too.
- **Runner options** come after `--` (Microsoft.Testing.Platform): `--filter-method "*Name*"`, `--filter-class "*.Class"`, `--filter-trait "Category=Nightly"`, `--report-xunit-trx`. The VSTest forms (`--filter`, `--logger`) are refused.
- Never pass `-q` to a `dotnet` command.
- **Format** each file you touched from the worktree's own root, with relative paths: `dotnet csharpier format <files>` for the layout, then `pwsh tools/gate.ps1 csharp format <files>` for the style rules, which runs `dotnet format style` and not CSharpier. For CSharpier an absolute path, or one into another worktree, may match nothing and still exit 0. Then `dotnet csharpier check <files>`. No bare `dotnet format`, and no `prek run`: the orchestrator's commit runs the hooks.
- `src/Yaat.Sim/Data/PrecomputeCache/` is never regenerated in an item. In `yaat-server`, `extern/yaat` is never bumped.
- A server started from source listens on `http://localhost:5130`. Stop what you started, and close the client before a build that needs its DLLs.

## Tests

- **Red first**, for a fix, a new behaviour and a changed one: quote the red run. The case is staged on real navdata and real layouts, never on a synthetic stub.
- A bug that came with a bundle gets a test that replays the bundle, beside any smaller one.
- Other missing test data skips in silence; missing navdata or CIFP stops the run. A test that passed without its layout has proved nothing: check that it ran.

## Code style

- Style is a build gate: a `warning` in `.editorconfig` breaks the build, an unused `using` included, and CI also fails on info-level findings and on CSharpier.
- Put parentheses round mixed conditions: `(a.X) || (b.Y >= c + d)`.
- A DTO field is never given a second meaning: add a field with a clear name, and remove a dead one entirely.
- No optional parameter that only spares a call site, and no default that hides a failed lookup: both come back as review findings.
- Comments say why, never what, and name no issue, plan or milestone.

## Errors and logging

- A static class in `Yaat.Sim` has `private static readonly ILogger Log = SimLog.CreateLogger("ClassName");`.
- A log call goes through a `[LoggerMessage]` method in the file's `<Stem>Log` class ([`logging.md`](../logging.md)).
- While investigating, add debug log lines freely and read them, rather than reasoning from the code. For a runtime fault, read the log first: the client's is `%LOCALAPPDATA%/yaat/yaat-client.log`, the server's `src/Yaat.Server/bin/Debug/net10.0/yaat-server.log`.
- A fix tried twice without success is reported with its evidence, not tried a third way.
