---
name: bug-bundle
description: "Inspect, extract, install, and validate YAAT v4 bug bundles. Use when a *.yaat-bug-report-bundle.zip or *-recording.zip path appears in conversation, when triaging a YAAT controller bug report or recording-driven complaint, when correlating in-game behavior with recorded snapshots / actions / logs, or when fetching GitHub issue attachments into tests/Yaat.Sim.Tests/TestData/. Start with `info` for an overview, then `history --callsign X` for per-aircraft chronology."
---

# Bug Bundle Tool

Python CLI that makes v4 bug bundles (`*.yaat-bug-report-bundle.zip`,
`*-recording.zip`) easy to triage, install into TestData, and validate.

Requires `brotli` to read bundles. With no `brotli` installed, run the tool as `uv run --with brotli python tools/bug_bundle.py …`: every `python tools/bug_bundle.py` command below works the same with that prefix.

## Usage

When the user attaches a bug bundle, asks about the contents of a recording,
or wants an issue's recording placed into `tests/Yaat.Sim.Tests/TestData/`,
reach for this tool instead of writing throwaway C# or manual unzip scripts.

### Common Queries

**Triage summary (duration, ARTCC, aircraft at t=0):**
```bash
python tools/bug_bundle.py info <bundle.zip> > .tmp/bb-info.log 2>&1; tail -n 20 .tmp/bb-info.log
```

**Dump snapshot nearest to a bug time:**
```bash
python tools/bug_bundle.py snapshot <bundle.zip> --at 182 --out .tmp/bb-snap-182.json
```

**Filter snapshot to one aircraft:**
```bash
python tools/bug_bundle.py snapshot <bundle.zip> --at 182 --callsign UAL238 --out .tmp/bb-ual238-182.json
```

**Timeline of recorded user actions:**
```bash
python tools/bug_bundle.py actions <bundle.zip> > .tmp/bb-actions.log 2>&1; tail -n 20 .tmp/bb-actions.log
```

**What the room bookmarked or flagged, by time:**
```bash
python tools/bug_bundle.py bookmarks <bundle.zip>
```

**Per-callsign chronological story (commands + phase / route / target / approach changes):**
```bash
python tools/bug_bundle.py history <bundle.zip> --callsign N42416 --out .tmp/bb-hist-N42416.log
```
This is usually the first thing to run when triaging a single-aircraft complaint — it shows everything that was issued to and happened to one aircraft in one sweep, so you don't have to walk multiple `snapshot --at` calls.

**Just the phase-transition timeline:**
```bash
python tools/bug_bundle.py phases <bundle.zip> --callsign N9225L --out .tmp/bb-phases-N9225L.log
```

**Just the commands issued to one aircraft:**
```bash
python tools/bug_bundle.py commands <bundle.zip> --callsign N42416 --out .tmp/bb-cmds-N42416.log
```

**The room's broadcast terminal log, or SubRip captions to burn over a replay video:**
```bash
python tools/bug_bundle.py terminal-log <bundle.zip> --callsign N42416 --kind Response
python tools/bug_bundle.py terminal-log <bundle.zip> --from 300 --to 420 --srt --offset 2.5 --out .tmp/captions.srt
```
The terminal log is the room's broadcast stream — commands, responses, SAY, warnings, chat — each line carrying its sim-elapsed `t=` and a kind (`Command`, `Response`, `Error`, `Say`, `SayReadback`, `Warning`, `Strip`, `System`, `Chat`). `--callsign` / `--kind` are repeatable and case-insensitive; `--from/--to` filter by sim-elapsed second.

`--json` dumps the filtered entries verbatim (the archive's field names), `--srt` prints SubRip captions (`--hold S` default 4.0, `--offset S`) for the FOLLOW montage. `--exclude-kind K` (repeatable) drops kinds.

`--captions` is the video-caption preset: it drops `Command`, `Response` and `Strip` echoes and the `Solo Coach/Warning/Safety:` notices, skips a line whose text repeats one kept within the last 30 s, and with `--srt` times each cue by reading speed (words / 2.5 s, clamped to 1.5–6.0 s, cut by the next cue, never under 1.0 s; `--hold` is ignored).

`info` reports whether the archive has one (`HasTerminalLog`); an archive recorded before the feature prints `no terminal log in …` and exits 1.

**Time-series of aircraft state, with selectable columns (`--fields`):**
```bash
# default columns: phase / alt / vs / ias / target-speed / assigned-alt / following
python tools/bug_bundle.py track <bundle.zip> --callsigns BXR1960 --start 3050 --end 3130
# heading + navigation debugging preset (hdg, mhdg, trk, bank, target/assigned hdg, turn dir, next fix, off-nose)
python tools/bug_bundle.py track <bundle.zip> --callsigns BXR1960 --fields nav
# pick exact columns, or a preset: default, nav, vert, pos, proc, full
python tools/bug_bundle.py track <bundle.zip> --callsigns N42416 --fields phase,hdg,sid,nextfix,offnose
```
`--fields` shapes only the text table; `--json` always emits every field. Reach for the `nav` preset on "turned the wrong way / didn't follow the SID/STAR" bugs: `offnose` is the bearing to the next nav fix minus true heading (negative = fix is left of the nose), `turn` is the commanded turn direction (L/R), and an empty `nextfix` means no route waypoint is loaded.

Field keys: `phase, alt, vs, ias, hdg, mhdg, trk, bank, thdg, ahdg, turn, tgt_spd, aspd, aalt, talt, following, lat, lon, nextfix, offnose, sid, star, deprwy` (`mhdg`/`ahdg` are magnetic; `hdg`/`trk`/`thdg` are true).

**Did any two aircraft collide / taxi through each other? (all-pairs minimum-separation scan):**
```bash
python tools/bug_bundle.py proximity <bundle.zip> > .tmp/bb-proximity.log 2>&1; tail -n 20 .tmp/bb-proximity.log
python tools/bug_bundle.py proximity <bundle.zip> --callsign DAL802 --start 850 --end 930
```
Ranks every on-ground pair by closest approach in feet (interpolated between snapshots, so a fast transient pass-through can't hide between the ~5 s samples), with each aircraft's phase and speed at that moment. A genuine pass-through shows a near-zero minimum at the top; ~100 ft is normal queueing proximity.

Run this before assuming a "drove through each other" report is real, and before hand-picking pairs for `track --pair`. `--airborne` includes airborne aircraft (gaps stay lateral-only — a departure climbing over ground traffic shows a small "gap"); `--max-gap-ft` filters; `--top N` (default 20).

**One-line summary of every aircraft in the scenario (callsign / type / dep-dest / start / presets):**
```bash
python tools/bug_bundle.py scenario <bundle.zip> --show summary > .tmp/bb-scen-summary.log 2>&1; tail -n 20 .tmp/bb-scen-summary.log
```

**Preset commands for one or more aircraft:**
```bash
python tools/bug_bundle.py scenario <bundle.zip> --aircraft N346G --show presets
python tools/bug_bundle.py scenario <bundle.zip> --aircraft N346G N172SP --show presets
```

**Starting conditions (parking spot / fix / coordinates) for one or more aircraft:**
```bash
python tools/bug_bundle.py scenario <bundle.zip> --aircraft N346G --show spawns
```

**Full scenario block for one aircraft (everything: type, FP, presets, autotrack, etc.):**
```bash
python tools/bug_bundle.py scenario <bundle.zip> --aircraft N346G
```

**Extract logs to `.tmp/`:**
```bash
python tools/bug_bundle.py logs <bundle.zip>
```

**Trim a bundle to a shorter time window (in place):**
```bash
python tools/bug_bundle.py trim <bundle.zip> --max-seconds 90
python tools/bug_bundle.py trim <bundle.zip> --max-snapshots 60 --out .tmp/trimmed.zip
python tools/bug_bundle.py trim <bundle.zip> --keep-at 634,2098 --out .tmp/trimmed.zip
```
Drops snapshots past `--max-seconds N` (keeps snapshots whose `ElapsedSeconds <= N`), keeps only the first `--max-snapshots N` in index order, or, with `--keep-at T1,T2,...`, keeps for each time the latest snapshot at or before it (the one a restore at that time reads), plus always the first snapshot (the session's starting state). `--keep-at` cuts the middle of a recording; a time before the first snapshot is an error. Exactly one of the three flags is allowed. The kept snapshots are renumbered from `000` in order, and the manifest matches; it prints `keeping N/M snapshots (t=…s), dropping K`. Actions, scenario, weather, ARTCC config, layouts, and logs are preserved unchanged; the manifest's `Snapshots` index is rewritten to match. With `--out` writes a new file; without `--out` overwrites the input bundle. Use it to:
- Shrink a TestData fixture to just the snapshots needed to reproduce a bug, so the test starts replaying from the relevant time window faster.
- Cut a large recording (50+ MB) into a focused fixture before committing it to `tests/Yaat.Sim.Tests/TestData/`.
- Isolate "pre-bug" state when the recording captures minutes of unrelated taxi/cruise time before the moment of interest. Pair with `history --callsign X` to pick a cutoff just past the symptom.
- Pre-trim before `install --issue N` to keep TestData lean. Always verify the trimmed bundle with `validate` afterwards.
- `install` names the fixture from its *input* filename: the result is `[issue{N}-]{desc}-recording.zip` unless the input still carries the `.yaat-bug-report-bundle` suffix. A plain `--out .tmp/trimmed.zip` drops the suffix, and a plan that named the suffixed fixture then fails on a missing path — when the fixture should keep it, trim with `--out .tmp/<name>.yaat-bug-report-bundle.zip`.

**Before installing a bundle for an issue, check whether the fix already
exists.** The nightly-review bot files a fix PR alongside the issue it opens, so
starting from the issue text alone can duplicate work that is already on a
branch:

```bash
gh issue view <N> --repo leftos/yaat --json title,body,closedByPullRequestsReferences
gh pr list --repo leftos/yaat --search "<N>" --state all
```

If a PR is linked, land it via the `land-bot-pr` skill instead of reimplementing.

**Install into TestData (local path):**
```bash
python tools/bug_bundle.py install <local.zip> --issue 134 --desc oak-runway-exit
```

**Install with a custom (non-issue-numbered) name:**
```bash
python tools/bug_bundle.py install <local.zip> --desc sa-armed-for-downwind
```
Omitting `--issue` produces `{desc}-recording[.yaat-bug-report-bundle].zip` —
useful when the bundle isn't yet tied to a GitHub issue.

**Install from a GitHub issue (uses `gh`):**
```bash
python tools/bug_bundle.py install --issue 134 --desc oak-runway-exit
```
The GitHub-fetch path still requires `--issue`.

**Format integrity check:**
```bash
python tools/bug_bundle.py validate <bundle.zip>
```

### Subcommands Reference

| Command | Purpose |
|---------|---------|
| `info` | Manifest summary + aircraft callsigns at t=0 and the bookmark count (`--json`); a `ScenarioSidecar:` line says whether the bundle stored a Test in Room sidecar |
| `snapshot` | Snapshot nearest to `--at <seconds>`, optional `--callsign X` |
| `track` | Time-series per callsign across snapshots. Columns via `--fields` (keys or presets `default`/`nav`/`vert`/`pos`/`proc`/`full`; `--json` emits all). Also `--callsigns A B`, `--pair A B`, `--start/--end` |
| `proximity` | All-pairs minimum-separation scan, interpolated between snapshots — ranks pairs by closest approach in feet with phase/speed at that moment (`--callsign X`, `--start/--end`, `--top N`, `--max-gap-ft F`, `--airborne`, `--json`) |
| `actions` | Recorded user actions timeline (`--json`) |
| `terminal-log` | Room broadcast terminal log (commands, responses, SAY, warnings, chat) with each line's sim-elapsed `t=`. Filters: `--callsign X` / `--kind K` (repeatable, case-insensitive), `--from/--to S`. `--json` dumps the filtered entries verbatim; `--srt` prints SubRip captions (`--hold S` default 4.0, `--offset S`) for burning over a replay video; `--exclude-kind K` drops kinds; `--captions` is the caption preset (no command/response/strip echoes or solo notices, 30 s repeat skip, reading-speed cue timing). An archive without one prints `no terminal log in …` and exits 1 |
| `bookmarks` | Timeline bookmarks and `FLAG` notes by time: time, callsign, name, creator (`--json`, `--out`). An archive without `bookmarks.json` prints `no bookmarks in …` and exits 1 |
| `history` | Per-callsign chronological events: commands + phase / route / target / approach / track / runway changes (`--callsign X`, `--start/--end`, `--include-global`, `--json`) |
| `live-status` | Live-traffic feed health over the session (`LiveTrafficStatus` actions: wall clock, connected, message age, in-scope count) and the real-world UTC window to slice the SWIM raw log by (`--callsign X` narrows it to that shadow's observations and names the feed facility; `--pad` minutes, `--all`, `--start/--end`). Prints the `swim-slice.ps1` line to run (yaat `docs/live-traffic.md`, *Reproducing a report*) |
| `phases` | Per-callsign phase-transition timeline only (`--callsign X`, `--start/--end`, `--json`) |
| `phase-state` | The current phase's full snapshot DTO each time it changes (`--callsign X`, `--start/--end`, `--json`): one block per change, de-duplicated on the phase index and its fields except `ElapsedSeconds` (still printed); phases whose fields move every tick, such as Taxiing's navigator, print every snapshot |
| `commands` | Actions filtered to one recipient callsign (`--callsign X`, `--start/--end`, `--json`) |
| `scenario` | Pretty-print `scenario.json.br`. Optional `--aircraft CS [CS ...]` filter and `--show {full,presets,spawns,summary}` (default `full`). |
| `weather` | Print `weather.json` if present |
| `layouts` | List airport IDs, `--airport X` to dump one, `--all --out-dir D` for all |
| `logs` | Extract `yaat-client.log`, the previous client sessions `yaat-client.1.log`–`.3.log` (`.1` newest; the session being reported when the user relaunched YAAT before saving) and `yaat-server.log` to `.tmp/` |
| `trim` | Shrink a bundle by dropping late snapshots (`--max-seconds N`, `--max-snapshots N` or `--keep-at T1,T2,...`, optional `--out`; `--keep-at` keeps the latest snapshot at or before each time plus the first, renumbered from 000); preserves actions/scenario/weather/logs and rewrites the manifest's snapshot index |
| `install` | Copy into TestData as `[issue{N}-]{desc}-recording[.yaat-bug-report-bundle].zip` — the bundle suffix is kept only when the input filename carries it (`--issue` optional for local installs), then run yaat-server's `Yaat.RecordingUpgrader` on it in place (current snapshot schema + retired-canonical rewrite such as `HSE` → `HSA`) |
| `validate` | Manifest + Brotli decompression integrity check (a stored `scenario-sidecar.json.br` must decompress and parse as JSON) |

### Tips

- `info` is the first thing to run; it tells you duration, aircraft involved, ARTCC, and whether logs are included. Its `Server:` line is the manifest's `ServerName`, else the host of the bundle's `server.json` URL, else `(unknown)` (`(unreadable server.json)` when malformed).
- `info`'s Duration can be shorter than the last action's `t`: the last actions may sit past the recorded span, so pick restore points from `actions`/`history`, not Duration.
- The bundle's `yaat-server.log` is only the room-scoped slice: a tick-loop or connection problem needs the full server log from the host `Server:` names (targets in `deploy-targets.ps1`). Actions sharing one `t` across unpaused wall-clock seconds mean the tick loop stopped.
- For single-aircraft triage, `history --callsign X` is the second thing to run. It collapses 5+ targeted `snapshot --at` calls into one chronological view.
- **A bundle's snapshots are reconstructions, not live captures — the embedded `yaat-server.log` is the live truth.** Export regenerates every snapshot by replaying the action log from t=0 through a temp room.

  When `history`/`track` disagree with the log for the same aircraft and `t=` (a phase the log still names is `null` in the snapshot; a command the log accepted has no effect in the snapshot), you have found a replay-fidelity defect — a recorded action the reconstruction applies differently from live — not a second live bug.

  Triage it as its own defect, and choose replay-test restore points before the divergence or after the two re-converge; never use the diverged window as the repro for the reported symptom. `history` tags server-recorded CRC/STARS echoes `CRC` (`Initials: CRC`, empty `ConnectionId`) — they are not instructor commands.
- **Sim-elapsed time comes from `history` / `actions` / `snapshot --at`, never from log wall-clock timestamps.** The client and server logs carry human wall-clock times; replay and snapshots are indexed by sim-elapsed `t=`.

  A PAUSE/UNPAUSE or sim-rate change (common in instructor recordings) breaks any linear wall-clock→`t` mapping by the total paused time, which the log alone cannot show. For "replay to just before command C on aircraft X", read the `t=NNN CMD …` line from `history --callsign X` and replay to just under that.
- ASDE-X alerts standing under 5 s never appear in snapshots; find them in the server log's `ASDE-X Safety Logic alert at` lines.
- `snapshot --at T` uses the same nearest-at-or-before-T rule as the C# `RecordingArchive.ReadSnapshotAt` — so `--at 60` returns the snapshot whose `ElapsedSeconds` is the largest value ≤ 60.
- Live-traffic actions render with `LIVE` (sample: `via=<facility> utc=<observed>`), `LIVERM` (removal) and `LIVEST` (feed status) tags.
- `history` event tags: `CMD` (action), `CRC` (a STARS/CRC echo the server recorded with `Initials: CRC` — not an instructor command), `PHASES` (chain installed/rebuilt), `PHASE+` (current phase advanced), `PHASE-` (chain cleared), `ROUTE` (NavigationRoute changed), `TGT` (assigned alt/spd/hdg changed), `APPR` (Approach state), `TRACK` (ownership), `RWY` (DestinationRunway), `SPAWN`/`DESPAWN`.

  The derived records a CRC handler wrote (not instructor commands) carry these tags: `SHARED` (per-TCP shared display state), `CLR` (clearance), `HOLD` (hold annotation), `ERAM` (an ERAM keyboard entry), `CRR` (CRR group), `STRIP` (a manual strip request with its baked id), `ASDXSL` (ASDE-X safety-logic config).

  The derived records also include `ATTEND` (the CRC positions attended from that second on — a recorded input, not a controller action) and `AUTOTRK` (a CRC `.AUTOTRACK` delta — which position auto-tracks which airports from that second on; also a recorded input).

  Output is ASCII-only (no unicode arrows) so it survives Windows cp1252 stdout.
- `install` upgrades the archive in place via `../yaat-server/tools/Yaat.RecordingUpgrader` (needs the sibling checkout + dotnet; prints `upgraded: … MIGRATED/up-to-date`), then validates it; a post-install validation warning usually means the bundle is truncated. A missing-upgrader warning means the bundle keeps its recorded schema and any retired canonicals — run the upgrader by hand before relying on strip-command replay.
- Output goes to stdout by default (pipeable). Use `--out <path>` to write a file; `logs` always writes files and prints paths.
- `scenario`, `weather`, `artcc-config`, and `layouts` always pretty-print the JSON they emit (indent=2). Falls back to raw text if the payload isn't valid JSON.

### Extend the tool when you find yourself doing repeat custom work

If you write more than two ad-hoc Python/C# snippets that pull the same kind of data from a bundle, layout, or snapshot — coordinate vs runway centerline, all exits with current occupancy, two-aircraft positional comparison over a range — turn that snippet into a subcommand of `tools/bug_bundle.py` or `tools/Yaat.LayoutInspector/` first, then use it.

The next agent will have the same investigation; bake the lookup into the tool. Keep custom snippets only for genuinely one-off questions.
