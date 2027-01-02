---
name: dotnet-test-suite-profiling
description: "Profile the YAAT .NET test suite with dotnet-trace: collect a sampled CPU trace of the MTP test executable, rank threads by CPU (not wall) and find the hot leaf frames, then attribute allocations to the nearest Yaat.* frame with a gc-verbose trace. Ships both aggregation scripts. Use when the user says 'profile the test suite', 'why is Sim.Tests slow', 'the tests take too long', 'where is the test time going', or asks to speed up the tests — and before optimising anything in a test, since the guardrails on what may be trimmed live here."
---

# Profiling the .NET Test Suite

Two measurements answer almost every "why is the suite slow" question: where
CPU goes, and where allocations come from. Both are collected with
`dotnet-trace` against the test **executable** (the Microsoft.Testing.Platform
runner produces one), and both need an aggregation step, because the raw views
are misleading in a specific way documented in `collect.md`.

## Guardrails — read before changing any test

These are checklist items, not advice. They are the parts most likely to be
dropped when the method is re-derived from a paragraph.

- [ ] **Re-profile before optimising.** A finding from a previous pass describes
      a tree that has since moved. Collect first, then decide.
- [ ] **Never trim a fixed-budget replay loop that asserts an invariant over its
      window.** `Replay(recording, N)` loops look like padding and are not: the
      window is the assertion. Every costly loop in this suite has been audited
      and found to be a window invariant. Shortening one silently deletes
      coverage while the test still passes.
- [ ] **Know what sets the wall before choosing a target.** On `tools/test-all.ps1` it is the client assemblies, run as processes, and the longest Sim classes. The Sim schedule is near its limit at 16 lanes, so wins there come from per-test CPU; at 32 lanes or more the longest class sets it. `tools/analyze-test-schedule.py` LPT-packs a TRX under a per-class and a per-test scheduler.

      `CollectionWeightOrderer` starts the heaviest collections first, and a class missing from `tests/Yaat.Sim.Tests/collection-weights.json` first of all. Refresh the table at every suite pass with `uv run --no-project python tools/refresh-sim-collection-weights.py <trx>` (its docstring carries the TRX command).

      Server GC on the test projects gives no wall gain on the whole suite and costs CPU; it stays by decision. What else was tried and did not help is in `docs/test-suite-speed.md` (Ruled out).
- [ ] **CPU/wall is not core utilisation, and not scheduling efficiency.** It
      measures how CPU-bound the tests are. It fell from 14.8× to 8.6× of 16
      cores while the schedule stayed just as full, because the
      optimisations removed CPU work (−64%) faster than wall time (−38%).
      Reading that drop as "41% of the machine is idle" nearly reversed a
      recommendation. To ask whether the *scheduler* is leaving capacity on the
      table, extract per-test durations from a TRX and simulate the packing with
      `tools/analyze-test-schedule.py` — never infer it from a ratio.
- [ ] **Price a framework migration by shape before converting anything.** When
      the deciding cost depends on the suite's dimensions (class, method and
      parameter-row counts) rather than on what the tests do — compile time under
      a source generator, runner startup — generate a throwaway project of the
      same shape in both frameworks and measure that. Measured:
      incremental rebuild 2.1 s vs 7.2 s, gap growing linearly with class count,
      which killed the migration in an hour instead of after 840 files. Compare
      deltas, not absolutes; the stand-in is faithful in shape, not in size.

## Step 1: Collect and aggregate in a subagent

Trace collection and the two aggregation passes produce output that the main
session only needs as ranked tables, so they run in a forked context. Dispatch
one `general-purpose` agent with a prompt of this shape:

> Read `.claude/skills/dotnet-test-suite-profiling/collect.md` and follow it end
> to end for the test filter `--filter-class "*.<ClassName>"` in the repo at
> `<absolute repo root>`. Return exactly what its Step D asks for.

Pass the class or method filter, never "the whole suite": a whole-suite trace is
large and slow to aggregate, and the per-test shape is what you are after
anyway. If the agent reports `dotnet-trace` missing, install it
(`dotnet tool install --global dotnet-trace`) and re-dispatch.

`collect.md` carries the mechanics: absolute executable path (a relative one
fails with exit 3), Release build only, CPU-not-wall thread ranking via
`scripts/speedscope_cpu.py`, and allocation attribution to the nearest `Yaat.*`
frame via `scripts/alloc_ticks.cs` (a sampled estimate, roughly one tick per
100 KB; rank by it, do not quote it as exact).

## Step 2: Read the tables the agent returned

The ratio column in the thread ranking is the point: the top-CPU thread is not
the top-wall thread, often by an order of magnitude, because idle thread-pool
waits span the whole run doing nothing. Work from the busiest thread's self-CPU
frames and from the allocation rows with the most ticks.

`speedscope_cpu.py` counts the idle finalizer thread as CPU, and `PollGCWorker` with it: leave both out before reading a share.

## Step 3: Report and act

Write findings — with the numbers and the trace paths — to
`docs/test-suite-speed.md` rather than to memory: present figures with their
machine and lanes, and what was tried and did not help, with why.

Then, before you change a test, re-read the guardrails at the top of this file.
The invariant-window rule is the one that gets violated, because a costly loop
looks exactly like a wasteful one.

## Where the output goes

Everything lands in `.tmp/prof/` (untracked) and is described in `collect.md`.
Delete the traces when the pass is done; keep the numbers in `docs/test-suite-speed.md`.
