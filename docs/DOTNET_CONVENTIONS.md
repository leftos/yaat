# .NET conventions

Rules for the C# of yaat and yaat-server and for their test projects. What holds for tests in any language is in [TESTING_CONVENTIONS.md](TESTING_CONVENTIONS.md). Code style, the build gate and the commit hooks are in the root `CLAUDE.md`, and the figures and decisions about the suites in [test-suite-speed.md](test-suite-speed.md).

The rules are traded with the owner's other .NET projects by the user-level `conventions-sync` skill (`--stack dotnet`). A rule's slug comment is its identity for that skill, and `scope: project` keeps a rule here. A rule whose `Source:` line says `Seen: 0 here` came from elsewhere, and its numbers were measured there.

## Initialisers

### Static initialisers run in textual order, so name array literals above their reader
<!-- rule: static-init-order -->

Static field and property initialisers run in textual order within one file (across the parts of a partial type the order is unspecified), so a `static readonly` that an initialiser reaches is declared above it. A constant array literal (an array of constants, which is what CA1861 flags; an array built from locals or instance members cannot become a `static readonly`) used as a call's receiver or argument is never left inline but named, PascalCase, above its first reader.

`dotnet format analyzers`' CA1861 fix places its field after the type's last field or property, so a static initializer above it that reaches the array reads null (the type fails to load when the initializer uses the array, and silently holds null when it only stores it); this was reproduced with SDK 10.0.403. CA1861 is a `warning` here and so breaks the build; its site is fixed by hand, never with the code fix.

Source: the CA1861 code fix in `dotnet format analyzers`, SDK 10.0.403. Seen: 0 here (seeded from career-driver).

## Hooks

### The style check runs at the push, and its fixer is `gate csharp format`
<!-- rule: gate-csharp-format -->

`dotnet format style` loads the whole solution even for one file, so no commit runs it. At the push of `main` or a `feat/` branch the hook `dotnet-format-style` runs it over the solution, beside the build, the unused usings and the analyzers, all started through `tools/hooks/push-check.ps1`.

Its findings are fixed before the commit with `pwsh -NoProfile -File tools/gate.ps1 csharp format <the changed files>`, never with a `dotnet format` call of your own.

`dotnet format --no-restore` on a project with no restored `obj` exits 0 and runs without its source generators, so IDE0044 marks each CommunityToolkit.Mvvm `[ObservableProperty]` field `readonly`, and once that is committed the next build fails with CS0191 in the generated code. The same gap gives spurious IDE0060 findings.

The gate subcommand restores when `obj/project.assets.json` is missing or older than the project file or a `Directory.Packages.props`, `Directory.Build.props`, `Directory.Build.targets` or `global.json` at or above it, formats in a 3-pass loop, and fails on IDE0059 and IDE0060 findings.

It is built into `gate.exe`; with no `gate.exe` the launcher refuses with exit 1.

Source: the routed-commit `readonly` failure in yaat, CommunityToolkit.Mvvm generators, gate's `csharp format`. Seen: 1 here.

## Tests

### On xunit.v3 4.0.2 or later, run tests in parallel inside a class too
<!-- rule: xunit-parallel-all -->

The default runs each class's tests one after another, so a big class sets the suite's length. In an assembly whose tests share no mutable state, set `[assembly: Parallelization(Mode = ParallelMode.All)]`, and opt the exceptions out with `DisableParallelization = true` on the class or collection definition. Before 4.0.2, tests marked as not parallel could still run in parallel.

On 3.x, split the longest-running class instead: a class is the smallest unit that runs in parallel there. Fixtures are then used by several tests at once.

Split a class once it holds more than the total work divided by the lanes: from there on that one class sets the suite's length, and below that a split gains nothing. Simulated on `Yaat.Sim.Tests`, splitting its five longest classes took the run from 260 to 175 s at 32 lanes and gained nothing at 16. Where expensive setup is kept once per process, a split costs only about 0.1 s for each extra fixture.

No published figure exists for the gain, so measure it, in processor time too. For one test project of another repo it cut the wall time by about two fifths and cost 2.9 and 4.3 times the processor time, and for another it cut the wall time by a fifth to a quarter and cost 1.2 and 1.4 times. Both made much garbage, which may be why; that was not measured. On a shared machine mend the garbage first and then try it again.

This repo stays on xunit.v3 3.2.2 ([test-suite-speed.md](test-suite-speed.md), "Decisions"), so the part on 3.x is the one that applies: split the class.

Source: https://xunit.net/docs/running-tests-in-parallel, https://xunit.net/releases/v3/4.0.2; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rule 1. Seen: 1 here (seeded from research).

### Share expensive read-only state in an assembly fixture, not a collection fixture
<!-- rule: assembly-fixture-read-only -->

A collection fixture puts every class that uses it into one lane. An assembly fixture (`[assembly: AssemblyFixture(typeof(T))]`, taken as a constructor argument) does not change what runs in parallel, so a loaded dataset, a built map or a server host belongs there, built lazily and never changed by a test. Replacing two collection fixtures took one suite from 9.9 to 5.5 seconds.

Navdata and the airport layouts need no fixture here: they are static and loaded once per process.

Source: https://xunit.net/docs/shared-context, https://github.com/Abblix/Oidc.Server/pull/157; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rule 3. Seen: 0 here (seeded from research).

### Cap test modules, xUnit threads and CsCheck threads together
<!-- rule: cap-dotnet-test-threads -->

Each defaults to every logical processor: `--max-parallel-test-modules`, `maxParallelThreads` and `CsCheck_Threads`. On a shared machine set all three so that their product fits the run's share. A `maxParallelThreads` multiplier needs xunit.v3 4.0.2, since a small one could round to 0 before, which means no limit.

None of these is set here, and no project uses CsCheck: a run takes the whole machine inside its heavy gate slot.

Source: https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test-mtp, https://github.com/AnthonyLloyd/CsCheck/blob/master/README.md; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rule 2. Seen: 0 here (seeded from research).

### Keep Avalonia headless tests in their own project on xunit.v3 3.2.2
<!-- rule: avalonia-headless-on-3x -->

Avalonia.Headless.XUnit up to 12.2.2 builds against xunit.v3 4.x and then fails every `[AvaloniaFact]` at discovery; 12.1.x and 12.2.0 do not even declare the limit. Move that project to 4.x only with a release that says it supports it. View models are tested as plain facts in the main project.

`[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]` stops the application from being rebuilt for each test, once the tests clean up what they change.

All of yaat's test projects are on 3.2.2, and `Yaat.Client.Tests`, `Yaat.Client.UI.Tests` and `Yaat.Client.UI.Render.Tests` are the headless ones. None sets the isolation level yet.

Source: https://github.com/AvaloniaUI/Avalonia/issues/22510; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rule 7. Seen: 0 here (seeded from research).

### Give a filtered run a minimum test count, and set the hang dump's time
<!-- rule: filtered-run-has-floor -->

Under Microsoft.Testing.Platform a filtered run passes `--minimum-expected-tests 1`, so that a mistyped name fails instead of running nothing. `--hangdump` waits 30 minutes by default and writes a full dump: pass `--hangdump-timeout 5m --hangdump-type Mini`, above the longest quiet test.

Every awaited call that takes a token gets `TestContext.Current.CancellationToken`, so that a test that timed out also stops.

A test program of this repo already ends with exit code 8 when its filter matches nothing, so read the exit code and not only the last line. No project references the hang-dump extension yet; the gate's timeout and the `test-all` watchdog end a hung run.

Source: https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-crash-hang-dumps; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rules 6 and 8. Seen: 0 here (seeded from research).

### Rank tests by reported time before speeding a suite up
<!-- rule: rank-dotnet-tests-first -->

`--show-slowest-tests 20` (Microsoft.Testing.Platform 2.4, xunit.v3 4.0.1) or a TRX report gives the times. The first test of a class carries its fixture's time, so a slow first test points at the fixture.

`dotnet test --affected-tests` is still experimental and fell back to the whole suite in nearly every reported run; choose by project reference and filter until that changes.

On this repo's 3.2.2 the times come from `--report-xunit-trx`.

Source: https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-cli-options, https://github.com/dotnet/sdk/issues/57332; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rules 10 and 11. Seen: 0 here (seeded from research).

### Run Stryker.NET with `-t mtp -c 1` on changed code, and check one survivor by hand
<!-- rule: stryker-one-at-a-time -->

With xUnit v3 the default VSTest runner miscounts kills, and the same code scored 70.59% at concurrency 1 and 14.71 to 20.59% at 8. Before strengthening tests for survivors, apply one by hand and see whether the suite really misses it.

Stryker is not set up here; breaking the code by hand proves a new test.

Source: https://github.com/stryker-mutator/stryker-net/issues/3832; `docs/research/2026-12-31-testing-dotnet.md` in claude-config, rule 13. Seen: 0 here (seeded from research).

### Run a test project that cannot run in parallel as several processes
<!-- rule: shard-serial-test-project -->

UI tests share a dispatcher, a preferences file or other state of the process, so they run one after another. Once the other projects of a solution run in parallel, that one project sets the length of the whole run: look for it first. Separate processes give the isolation for free. Three of them took `Yaat.Client.UI.Tests` from 461 to 201 s, for 18% more processor time.

More is not better, since each process pays its start-up and its JIT again: four cost 51% more processor time than one, and the fourth bought little.

`tools/test-all.ps1` divides `Yaat.Client.UI.Tests` into three and `Yaat.Client.Tests` into two by the class-name prefixes of `tools/test-shards.json`.

Each process but the last gets its prefixes with `--filter-class "<prefix>*"`, and the last excludes all of them with `--filter-not-class`, so a new class lands there and none is dropped. The run refuses prefixes that overlap; after a change to the file, compare the number of tests with the undivided run. Look for a start-up sweep that deletes the folder of a sibling process.

Source: measured in a suite pass, xunit.v3 3.2.2 on Microsoft.Testing.Platform. Seen: 1 here.

## Speed

### Keep the cells of a grid without limits in blocks, not in a dictionary by column and row
<!-- rule: grid-cells-in-blocks -->

A dictionary keyed by (column, row) pays for a hash and an entry with every cell. Square blocks of 64 by 64 cells, one byte a cell, are made when a cell of theirs is first set, and only the blocks stand in a dictionary. One sum over the ground of a large map took 157 ms and 76 MB of garbage before and 28 ms and 1.2 MB after, with the same result.

Keep the last block at hand, since most cells are asked for beside the one before. Find the block by a shift and the cell by a mask: a division rounds toward zero, so the cells on either side of the origin would fall into one block.

Where the bounds are known and small, one plain array is simpler. Blocks are for bounds without a limit, where an array would grow with the distance between two far pieces. A few scattered cells stay in a dictionary, since each block takes 4 KB however little of it is used.

Source: measured on a shared Windows build machine, .NET 10, medians of 30 runs. Seen: 0 here (seeded from airport-life).

### Use `Int128` only where a `long` cannot hold the product, and decide it once for each shape
<!-- rule: int128-only-where-needed -->

Whether a point lies left or right of a side takes the difference of two products of lengths. Reject a point outside the shape's box first: then no length is over the box's side, and where no side of the box is over `int.MaxValue` a `long` holds the difference, since 2 · (2³¹ - 1)² is less than 2⁶³ - 1. Check that once, when the shape is made, and keep `Int128` for a wider one.

The sum of `grid-cells-in-blocks` took 28 ms with `Int128` throughout, 24 with the lengths checked anew at every side, and 20.5 with the box first and one check for each shape. These steps also took a modulo out of the loop, and the machine was shared, so the gain is of all of it together.

Hold the quick way against the wide one on random shapes on either side of the limit. Where the code is not hot, `Int128` throughout is right, since it needs no proof.

Source: measured on a shared Windows build machine, .NET 10, medians of 30 runs. Seen: 0 here (seeded from airport-life).

### Make no text, closure or interface enumerator in a loop that runs every tick
<!-- rule: no-garbage-in-the-tick-loop -->

What a loop makes for a failure that hardly ever comes is garbage in every tick: a text that names the running system, a closure round the body, a delegate made anew, an enumerator over a list seen as an interface. Keep the running object itself and word it in the `catch`, put the `try` round a direct call, make the delegate once and walk the list by index. An idle tick of another simulation then made 48 bytes instead of 208 to 752.

Measure a tick of real content as well: there only 5 to 8% less garbage was made, and the processor time showed no clear change. A profile that counts inlined callees with their caller had laid half of all garbage to this loop, while most of it was made elsewhere. Code that runs on a click or once a day keeps its plain form.

Here the loop is `SimulationEngine.RunSegment` over the spine's steps, and `TickPerformanceRegressionTests` fails when a simulated second allocates over 10% more than its baseline.

Source: measured on a shared Windows build machine, .NET 10, two rounds before and after. Seen: 0 here (seeded from airport-life).

### Hand over what is already built, and take it only for the very same input
<!-- rule: hand-over-what-is-built -->

Where one layer has built an expensive value and the next would build it again from the same input, pass the value along together with its input. The receiver takes it only when that input is the same object by reference, and builds its own for any other, so that a wrong hand-over costs time and never gives a wrong answer. Nothing may change the value afterwards, and a test pins that.

On a large map of another project the first answer took 263 ms before and 157 after, and the command that followed, which built the value once more, 107 ms before and under 1 after. On a small map the first answer showed no clear gain, so do this for a value that is expensive to build, and not for every argument.

Source: measured on a shared Windows build machine, .NET 10, medians of 20 runs. Seen: 0 here (seeded from airport-life).

### Measure the garbage collector's settings for each test project
<!-- rule: collector-per-test-project -->

Tests that make much garbage stand still while it is collected: for 42 to 60% of the wall time in the three test projects of another repo. Which collector helps differs from project to project. Since .NET 9 `ServerGarbageCollection` brings an adaptive heap mode (DATAS), which keeps the heap small, and `GarbageCollectionAdaptationMode` 0 turns it off.

Two rounds of each setting gave, in seconds of processor time, for one project: 165 and 165 on the default collector, 328 and 210 on the server collector, 163 and 120 on it without the adaptive mode. For another they gave 263 and 287, 393 and 363, 368 and 329: every server setting cost more, though the wall time fell. For the third the adaptive mode off was no clear gain.

Measure on the whole project, not on a few of its classes. For `Yaat.Sim.Tests` a benchmark on a subset had shown the server collector to be faster; on the full parallel suite, on 16 threads, it gave no gain in wall time, and the workstation collector used 12 to 15% less processor time. It stays on the server collector by decision ([test-suite-speed.md](test-suite-speed.md)).

So run the settings in turn, twice, and compare processor time, pauses and peak memory, which without the adaptive mode rose to about five times that of the default collector. Where other runs share the machine, take a setting only when it lowers the processor time. First mend what makes the garbage.

Source: measured on a shared Windows build machine, .NET 10; https://learn.microsoft.com/dotnet/core/runtime-config/garbage-collector. Seen: 1 here (seeded from airport-life).
