---
name: yaat-nextup
description: Profile for the user-level `nextup` skill in the yaat / yaat-server repos — loaded by `nextup` at its step 0 for this project's plan convention, agents, gates, docs map and landing path. Not a loop of its own; invoke `/nextup`.
---

# yaat profile for `nextup`

The generic loop is the user-level `nextup` skill; this file supplies only what is yaat-specific.

## Plan and tracker

- siblings: ../yaat-server
- linear: yaat
- The plan lives in Linear: every task is a Linear issue in team YAAT, per `~/.claude/docs/plan-operations.md`; `docs/plans/MAIN.md` is its generated snapshot, never edited by hand, and `docs/plans/README.md` says what each design folder holds.

  The open release fences the slice as the user-level CLAUDE.md's "An open release fences the work" says (`vNext+1` never counts).

  `vHotfix` is the first fence: while it holds an open issue it fences ahead of `vNext`, its items are worked first, and the owner adds one with `linear release add yaat --hotfix <ID>`; `prepare-release` ships them as a hotfix.

  Within the fence, the project order below decides. The only items pulled into the release without the owner asking are user submissions (next paragraph) and their blockers.

  **Releases are cut around user submissions.** `vNext` holds the user submissions, their blockers and what the owner pulls in; internal planning work (programmes, solo-training and controller-AI items, analyzer and hygiene passes) waits in `vNext+1` and joins a release only once it is done in time for it.

  A **user submission** is a bug report or feature request from a person other than the owner: a defect they hit or a feature they asked for (a Discord thread, a named reporter, an attached bug bundle or recording), whoever filed it, an agent included. A defect or idea only an agent, a nightly review or an audit found does not count.

  The Discord bot labels `/create-issue` reports `bug`; an unlabelled issue (agent-filed, Linear-synced) is judged from its body. **Triage** places each user submission in `Bug reports and feature requests` and adds it to the open release, and no release is cut while a user-reported bug is open unless the user explicitly agreed to defer it (`prepare-release` step 2.5).

  **An owner's release placement stands.** A user submission the owner has already put in a release slot (`vNext+1` or later, or `vHotfix`) stays where it is: the owner places one past `vNext` on purpose, when it is too large or too low in priority to hold up the cut. Triage and every later step leave its slot alone; a session that thinks it belongs in `vNext` asks the owner with `AskUserQuestion` before moving it.

  **An item that blocks one in the open release joins it too**: whenever an **add**, a **split** or a ruling makes an open issue wait on another (a sub-issue of a release item, a tool or fix the release item needs first), add the blocker to the open release and record the relation (`linear edit <blocker ID> --blocks <the release item ID>`), so the release's issue list shows everything it waits on.

  Adding to the open release is `linear release add yaat <ID>...` (`--next` for `vNext+1`, the release after, which never fences work; `--hotfix` for `vHotfix`, the owner's call alone); never the MCP's `addReleases: ["vNext"]`, since every pipeline names its open release `vNext` and the name is ambiguous.

  `vNext` and `vNext+1` are standing placeholders that keep their ids across cuts: `linear release complete` moves what shipped into a new release named after the version, and moves `vNext+1`'s issues into `vNext`.

  Project order, which is the order the queue is worked (Linear's project order is the record; `linear list` prints it): the feature-branch projects (each named `… (feat/<name>)`), `Bug reports and feature requests`, `Context-menu quick commands (#471)`, the background programmes (`Say again`, `Taxi append`, `Programmes`; they release with a non-hotfix), `STT tuning`.

  After them come the **subsystem outcomes**, ground first (`Hold shorts and runway crossings`, `Runway exits and landing rollout`, `Taxi navigator: speed, braking and turns`, …) through `Docs, agent tooling and repo hygiene`, then `Backlog`. Each outcome owns one subsystem's files and review gate (its record in the project's content) and has the same three milestones: `1 Defects`, `2 Refinements and rulings`, `3 Hygiene and tests`. A new issue goes to the outcome owning the files it changes, in the milestone its kind of work names.
- **Feature showcase** (`docs/CONTEXT.md`, "Releases"): the open release ships a screenshot **feature showcase** (`docs/releases/whats-new-next.md`); when a major user-visible feature lands in it, its section is part of that item's docs sweep. `prepare-release` step 2.11 checks it. Releases carry no videos: no sizzle reels or montages are planned or recorded.
- `../yaat-server` has no plan or changelog of its own: team YAAT plans it, and its `docs/plans/live-traffic-swim/` is linked from the issues that use it.
- Pre-loop hook: **trade client-driver lessons with the other projects.** Before the queue is read, run its status check from yaat-server's main checkout (the client driver and its `docs/DRIVING_CONVENTIONS.md` live there): `uv run --no-project ~/.claude/skills/conventions-sync/scripts/conventions_sync.py status --stack driving`. Exit 0 (`in-sync`) is the whole hook: say so in one line and do not load the skill. Otherwise load the user-level `conventions-sync` skill and run it with `--stack driving` from yaat-server's main checkout. When it changed anything, yaat-server's `docs/DRIVING_CONVENTIONS.md` and `docs/.conventions-sync-driving.json` land on yaat-server's main as their own `docs:` commit, staged by name, before the first worktree is cut; the skill commits its side of `~/.claude` itself.
- Pre-loop hook: **trade test and .NET lessons with the other projects.** Before the queue is read, run its status check from yaat's main checkout: `uv run --no-project ~/.claude/skills/conventions-sync/scripts/conventions_sync.py status --stack testing,dotnet`. Exit 0 (`in-sync`) is the whole hook: say so in one line and do not load the skill. Otherwise load the user-level `conventions-sync` skill and run it with `--stack testing,dotnet` from yaat's main checkout.

  When it changed anything, yaat's `docs/TESTING_CONVENTIONS.md`, `docs/DOTNET_CONVENTIONS.md`, `docs/.conventions-sync-testing.json` and `docs/.conventions-sync-dotnet.json` land on yaat's main as their own `docs:` commit, staged by name, before the first worktree is cut; the skill commits its side of `~/.claude` itself.
- Pre-loop hook: **ask whether to repin the test navdata once a newer AIRAC cycle is out.** Before the queue is read, run `uv run --no-project python tools/airac-pin-status.py --state ~/.claude/handoffs/nextup-yaat.state.json` from yaat's main checkout. Exit 0 (in sync, or the newer cycle was declined) is the whole hook: say its line and go on. Exit 2 is a failed check: say its line and go on.

  Exit 10 means the FAA has published the CIFP for a cycle newer than the committed pin (`tests/Yaat.Sim.Tests/TestData/*manifest.json`). While its line says vNAS NavData for that cycle is not out yet, say the line and go on, without asking: `python tools/refresh-navdata.py` repins both files to the NavData's cycle, so the work cannot start before vNAS publishes it.

  Once the line says the NavData is out too, ask the owner with `AskUserQuestion`, quoting the line: when an open `Move the test pin to AIRAC {cycle}` issue exists, whether to start it now (which release it joins); otherwise whether to repin.

  On a yes to repin, **add** `Move the test pin to AIRAC {cycle} and fix what it breaks` in `Test fixtures and harness`, milestone `1 Defects`, `--kind improvement`, naming the repin command and that renamed procedures (NUEVO8 to NUEVO9), moved fixes and changed altitudes surface as test failures. On a no, run the same command with `--decline {cycle}`, which records it in the state file so the hook asks again only for a still newer cycle.
- An item **land**s after its commit; finished subplans are deleted (git history is the archive). Review findings the item does not fix get an **add**, in the project that shares their files, else in `Backlog`.
- Pre-loop hook: **ask whether to refresh the textual ODPs once a newer d-TPP edition is out.** Before the queue is read, run `uv run tools/odp-cycle-status.py --state ~/.claude/handoffs/nextup-yaat.state.json` from yaat's main checkout. Exit 0 (in sync, or the newer cycle was declined) or exit 2 (a failed check) is the whole hook: say its line and go on. Exit 10: ask the owner with `AskUserQuestion`, quoting the line; on a yes **add** `Refresh the textual ODPs to cycle {cycle}` in `SIDs, STARs and climb/descend via`, `--kind improvement`, naming `uv run tools/odp/refresh_odps.py` and that the export's summary (removed files, unresolved referrals, unknown altitudes, off-radial legs) is read before the commit; on a no, run the same command with `--decline {cycle}`.
- Tracker: **triage** as plan-operations says (GitHub issues reach the team through Linear's sync and arrive in Triage), each placed in the project that shares its files, using `triage-open-issues` for the reading.

  **A vague title is renamed at triage.** A user submission titled broadly ("taxi issues", "That doesn't look like its holding short...") is renamed to say what goes wrong, where, and the command or view involved ("Ground View MAP and GND draw KOAK hold-short bars in different places"), so it can be found again beside the rest of the board. Rename it with `linear edit <ID> --title "<title>"`: the GitHub sync carries the title to the GitHub issue. The reporter's own words stay in the description.

  Commits in either repo cite a GitHub issue as `Refs https://github.com/leftos/yaat/issues/N`, never with a closing keyword (`Closes`, `Fixes`, `Resolves`): GitHub closes a yaat issue on push when a yaat commit says `Closes #N`, ahead of the **land**, and the sync then reopens it.
- Pull requests: `gh pr list --repo leftos/yaat --state open --json number,title,author`, and the same with `--repo leftos/yaat-server`. A PR is planned when its title, body or branch names an issue id; an unplanned one gets an **add**, its review and landing: a person's PR in `Bug reports and feature requests`, a bot's dependency bump in `Backlog`, each naming the files, whether the checks pass and whether it merges cleanly.
- Hotspots (the largest source files; two items touching one wait on each other): `PatternCommandHandler.cs`, `MainViewModel.cs`, `CommandParser.cs`, `MainWindow.axaml.cs`, `GroundCommandHandler.cs`. `CommandDispatcher`, `FlightPhysics` and `GroundNavigator` are split into partial files by responsibility; two items wait on each other only when they touch the same part file.

## Scopes

A session invoked with a scope argument (`scope: <name>`, as `/nextup-controller-ai` passes it) works that scope alone, in place of the release fence. Every other rule of this profile, `nextup` and `orchestrator` holds.

- **`controller-ai`.** The queue holds only controller-AI items: open issues in the projects `Controller AI (feat/controller-ai)` and `Controller-AI coaching`, and the open descendants of YAAT-25 and YAAT-4122. Read the queue with `linear next yaat` and keep only those rows, from `ready` and `held` alike.

  The release fence does not apply: a held row whose only reason is `outside the release` counts as ready, and `vHotfix` and `vNext` items outside the scope are not worked. Hold reasons other than the fence (blocked by an open issue, already In Progress in a tree) stand.

  All five implementer slots go to the scope. The two standing slots (Ground, Local/Tower; "Concurrency" above) are refilled first, then the other three from the scope's ready items: radio-model slices on main, extractions and detectors on `feat/controller-ai`.

  Triage, the inbox and pending CI still run in a full start, since they keep the board true; their new items join the plan but not this session's slice unless they fall in the scope.

  The hand-off line is `Run /clear, then /nextup-controller-ai to continue.`, and the checkpoint handoff's `## Queue` lists the scope's items only.

## Agents and gates

- Explore: the user-level `Explore` (docs-first). Domain ruling: `aviation-sim-expert` with the local-FAA-references preamble from `aviation-review-gate`, which also decides when it is owed. Attachments: `multimodal-looker` (a Discord "*[empty message]*" is a forward; files sit under `message_snapshots`).
- Reviewers: `csharp-reviewer` for anything beyond a one-file change; `aviation-sim-expert` for aviation behaviour.
- Brief shape: `test-fix` (red test first, real navdata, never synthetic). Every `dotnet` command wrapped as `pwsh tools/gate.ps1 -Log .tmp/<name>.log -TimeoutSeconds <seconds> -Slot heavy -- <command…>` (heavy for every yaat call, a filtered test run included since it builds first), 30 on filtered test runs (a ceiling on the gate's load-adjusted clock; `~/.claude/docs/gate.md` says how to read a `STALLED`, `TIMED OUT` or `BACKSTOP` kill).

  **An item runs the full suite once, on its final state** (owner ruling), and once more after each red run: the orchestrator calls a bare `pwsh tools/test-all.ps1` (both repos; it gates itself, never wrapped in `tools/gate.ps1`) from the pair after the last review round and the rebase, before the item lands. A brief's last gate is never the full suite: it is `test-all.ps1 -BuildOnly`, the reached and at-risk classes, and the convention tests, as `docs/agents/implementer.md` ("Build and test") lists them.

  `dotnet format style … --include` takes paths relative to the working directory: absolute paths match nothing and the check passes on an empty set.

  **A brief that touches yaat-server names its owning doc(s) first in its read list**, such as `server-rooms-and-hub.md`, `crc-display-state.md` or `live-traffic.md`, taken from the task's row in yaat's area doc (`docs/architecture/<area>.md`, found through the Areas table of `docs/architecture.md`), or in yaat-server's Task Index for a server-only change. The implementer reads the doc before opening source, instead of rediscovering the file set the doc already names.

  **A brief that changes sim behaviour names its at-risk tests, with a ruling for each.** Sim behaviour is a phase, a pass, a detector, a planner rule or a navdata refresh. At-risk tests are the tests outside the brief's own file list that pin the behaviour being changed: the class or method names it touches, the scenario or recording it affects, the numbers it produces. Find them by searching the base for those names; where the search cannot bound the set, run the affected test project on the base branch.

  Each at-risk test gets one ruling: *update the expectation, because the change explains it* (and say what explains it), *keep it green unedited* (a constraint on the change), or *stop and report*. A test outside the list that goes red still stops the run. Without the list, the implementer stops `blocked` at the full-suite step and the round trip costs 60–100 of its calls.

  Worked example (YAAT-552, the FOLLOWG arc gated on the follower's turn radius): "At-risk: `CutCorner_TrailLoopingBackToTheCorner_KeepsTheLoop`, keep green unedited (the arc swap must keep a looping trail's loop); the two KOAK corner-352 jet tests, keep green unedited (arc r 50.2 ft passes a jet's 25 ft gate); every test through `FollowRoundTheC_J_Corner`, keep green by passing \"C172\" for both types; any other `*Follow*` test that turns red, stop and report."
- A before/after comparison against the base, a reviewer's probe and any other run that must not touch the item's tree goes into a throwaway pair of worktrees (`git worktree add --detach <base>` for yaat, the same for yaat-server beside it), never into a copy of the tree in a scratchpad: a copy outside git cannot route and holds this PC. It runs gated and routed, never with `--local` or `--no-build`, and the pair is removed afterwards: the gate snapshots and routes a base checkout like any tree, and the logs (`--log`) and TRX files (`--report-xunit-trx`, default location) come back for comparison here.
- Parent-side gate: `git -C <wt> status --short` in both halves of the pair, and the same in both main checkouts: yaat's is `$(cd "$(git rev-parse --path-format=absolute --git-common-dir)/.." && pwd)` also from a worktree, and yaat-server's is its sibling.

## Traps

- **The precompute cache is never regenerated in an item.** Iterative work keeps touching its hashed source sets, so entries go stale within minutes and a refresh (about 12 minutes of heavy CPU) is wasted; stale entries only make the runtime compute, and CI merely warns. It is regenerated at an AIRAC cycle and by `prepare-release` (`src/Yaat.Sim/Data/PrecomputeCache/README.md`). No brief carries a refresh or `--check` step, and a tree whose `src/Yaat.Sim/Data/PrecomputeCache/` changed is restored before it lands.

- `git -C ../yaat-server` from a lone yaat worktree (no pair beside it) walks up to the nearest `.git` and silently operates on yaat; resolve `$SERVER` from the main checkout first (the recipe is in `prepare-release`).
- A partial commit stashes the rest of yaat; if yaat-server's on-disk code depends on a stashed `Yaat.Sim` change, prek's build hook fails with `CS0246` from the sibling — stash yaat-server first ([`ship.md`](ship.md), "prek's build hook is cross-repo").
- `dotnet format`: never bare, never `-v q`; CSharpier formats nothing under a dot-directory worktree, so format in the main checkout after the patch is applied.
- **The commit hook restores for itself**: the `dotnet-format-style` hook is `gate csharp format`, which runs `dotnet restore` when a project's `obj/project.assets.json` is missing or stale, so a fresh worktree needs no restore by hand before its first commit.

## Concurrency

- Worktrees: every item gets a pair, `../yaat.wt/<slug>/yaat` and `../yaat.wt/<slug>/yaat-server`, both on branch `<slug>` from `<base>` (from the yaat main checkout: `git worktree add ../yaat.wt/<slug>/yaat -b <slug> <base> && git -C ../yaat-server worktree add "$(cd .. && pwd)/yaat.wt/<slug>/yaat-server" -b <slug> <base>`, where yaat-server uses its `main` when it has no `<base>`).
  Then `branch.<slug>.base` / `branch.<slug>.landOn` are recorded in each half as the user-level `nextup` §3 **Base and target** says.

  The pair mirrors the main layout, so yaat-server's `../yaat/src/Yaat.Sim` reference, yaat-server's `tools/Yaat.GuideCapture` (which finds the yaat checkout as `../yaat`) and `tools/test-all.ps1`'s default `-ServerDir` all resolve inside it, and `/ship-to-main` (with `## Ship` below) lands it as a paired session. A yaat-only item still gets both halves, since its `Yaat.Sim` gate builds the server.
- **Controller AI holds two standing slots (owner ruling).** Its issues carry the `ships-when-ready` label (parent YAAT-25). Of the five implementer slots, one is always held by a Ground AI item and one by a Local/Tower AI item, each a standing client slot (the user-level `nextup` §3 refill rule: a freed standing slot first takes its own chain's next ready item); the other three work the release fence (`vHotfix`, then `vNext`). A standing slot whose chain has nothing ready (blocked, or waiting on the owner) takes release work until its chain has a ready item again. Soak-harness and detector items count as Ground until a Local/Tower brain exists to soak. Approach and Center items wait until Ground and Local/Tower are done. Brains, the coordination bus and the detectors are built on the long-lived `feat/controller-ai` pair (its own worktrees, so overlap with release work never holds it); the radio model is built on main in release-sized slices through the normal queue.
- **Airport-life gets controller-AI notes.** Until airport-life adapts yaat's controller AI in place of its own rudimentary ground and tower controllers, every controller-AI breakthrough, milestone, or lesson useful to a simple rule-based controller is sent to its repo inbox as it lands (`pwsh -NoProfile -File ~/.claude/tools/inbox/inbox.ps1 send -To airport-life -Subject "<yaat controller-AI note: …>" -BodyFile <file>`): what yaat built (paths, commits), what went wrong before it worked, and the advice for a simple controller. Short notes, one per milestone; its own questions are answered as they arrive.
- Ceiling: five implementers. Each works and gates in its own pair (the gate routes its builds and tests to the builders); only the cross-repo gate a `Yaat.Sim` ship runs on `main` serializes, at landing.
- Context: the figure the status bar shows is read at every landing with `bash ~/.claude/tools/context-usage/context-usage.sh` (the user-level CLAUDE.md's "Context usage is measured" rule; never a scratchpad path taken from a task's output, which after `/clear` names an earlier session), and past the user-level `nextup`'s refill line it stops refilling: the slot a landing frees stays empty, an exploration already running is written into the plan, and the checkpoint follows the in-flight items.
- Depends on, where yaat's file lists hide it: a `Yaat.Sim` signature, `AircraftState` field or `CanonicalCommandType` one item adds and another item's client or yaat-server work consumes; a hub method or `AircraftUpdated` field (`docs/training-hub-contract.md`) one item adds and another renders; two items that each change the snapshot schema (`SnapshotSchemaMigrator` orders the migrations).

## Docs map

| What changed | Owning docs |
|---|---|
| Any command added, renamed, aliased or changed | `COMMANDS.md`, `docs/command-cheatsheet.json` → `node tools/build-cheatsheet.mjs` |
| Anything an instructor or RPO sees or does | `USER_GUIDE.md` (screenshots via yaat-server's `tools/Yaat.GuideCapture`, run separately from the yaat-server checkout); `SOLO_TRAINING.md` for solo mode |
| A file added, moved or removed; a subsystem's shape | the owning subsystem doc's File map (`docs/README.md` "Subsystem docs" lists them; the `architecture-updater` agent checks it); a task row in the `docs/architecture/<area>.md` that owns its first file for a new kind of change; `docs/architecture.md` Layers for a new project |
| A hub method or `AircraftUpdated` field | `docs/training-hub-contract.md` |
| A client-driver lesson (the MCP server, the automation pipe, how agents drive the client) | yaat-server `docs/client-driver-mcp.md`, and the rule in yaat-server `docs/DRIVING_CONVENTIONS.md` |
| A lesson on tests or .NET that would hold in another repo | `docs/TESTING_CONVENTIONS.md` (any language) or `docs/DOTNET_CONVENTIONS.md` |
| A yaat-server file added, moved or removed; a server subsystem's shape | the owning subsystem doc's File map (yaat-server `docs/README.md` lists them: `server-file-map/<area>.md`, `server-live-traffic-file-map.md`, `server-tools.md`, `client-driver-mcp.md`, `guide-capture-tool.md`); a task row in yaat-server's `docs/architecture/<area>.md`, or its `docs/architecture.md` Layers, when a task or a project changes |
| A CRC wire DTO or MessagePack layout | yaat-server `docs/crc-wire/` (regenerated per `docs/crc-update.md`), yaat `docs/crc-display-state.md` |
| A sidecar field or `Data/ARTCCs` category, a GeoJSON property YAAT reads, or a vNAS ARTCC-config/scenario field YAAT reads | `ARTCC_CUSTOMIZATION.md` (synced to Discord), `src/Yaat.Sim/Data/ARTCCs/README.md` for sidecar schemas |
| Live traffic / SWIM behaviour | yaat-server `docs/plans/live-traffic-swim/` (the subplan the item cites), yaat `docs/live-traffic.md` |
| Everything user-visible | `CHANGELOG.md` under the unreleased heading, one bullet per change |
| A major user-visible feature (one a release would showcase) | `docs/releases/whats-new-next.md`, its section and screenshot (`docs/releases/img/`) |

## Landing

- Orchestrator writes docs and the changelog bullet **in the worktree**, commits there with a `Refs: YAAT-<n>` trailer per issue, then `/ship-to-main` (with `## Ship` below).

  `/ship-to-main` does this: land `base..<slug>` onto the recorded `landOn` (`ship-to-main` Phase 2), gate there when it was a real cherry-pick, push both repos together every time, yaat first then yaat-server as `ship.md`'s push order says (owner ruling: yaat-server is exempt from the user-level metered-repo rule, since yaat's CI builds and tests yaat-server's pushed `main` against each yaat commit; the owner pays its Actions minutes), post nothing on the GitHub issue: `linear land` has moved the issue to Done, joined it to `vNext` and commented that the fix ships in the next release, and the move to Done closes the GitHub issue through the sync (`ship-to-main` Phase 5, `#N closed by land`). Then in each repo remove its half of the pair and its branch once landed, by the user-level `nextup` §4 step 6 check.
- An item under a feature marker (`branch: feat/<name>`, user-level `nextup` §3 "Feature branches") lands the same way onto the feature pair (`../yaat.wt/feat-<name>/yaat` and `/yaat-server`), whose `landOn` is `feat/<name>`; `/ship-to-main` then pushes yaat's feature branch and watches its feature PR without merging it; yaat-server's `feat/<name>` is pushed together with yaat's on every push. The item is **land**ed as a branch landing, `linear land <ID> --sha <sha> --branch feat/<name> --pr <N>` (it moves to Done and joins no release; the feature's `Merge feat/<name> to main (#N)` sub-issue stays open until `/ship-to-main` Phase 2F merges the feature PRs, which lands each item again on `main`, joining it to the release and telling its filer, then the merge sub-issue).
- The main checkout hosts at most one implementer, and none while a gate runs there.

## Changelog

Read by the user-level `changelog-and-commit`: the rules live in [`changelog.md`](changelog.md) beside this file. Read that file whole before Step 0; `nextup` never needs it.

## Ship

Read by the user-level `ship-to-main`: the rules live in [`ship.md`](ship.md) beside this file. Read that file whole before Phase 0; `nextup` never needs it.
