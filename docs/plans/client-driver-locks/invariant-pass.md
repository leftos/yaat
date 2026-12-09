# Client-driver app locks: invariant pass for YAAT-3651 and YAAT-3645

Oracle pass against yaat-server 0dacd4a8 (no driver change since df413fdb). Files: yaat-server `tools/Yaat.ClientDriver.Mcp/Session/AppLocks.cs`, `SessionKeeper.cs`, `AppCloser.cs`, `SessionStore.cs`, `Tools/ProcessTools.cs`, `Crc/CrcSession.cs`; tests `tests/Yaat.ClientDriver.Mcp.Tests/AppLocksTests.cs`, `SessionKeeperTests.cs`. The earlier map is [map-3629.md](map-3629.md).

Messages (`Refusal`, AppLocks.cs ~582-593): PID(S,M) "YAAT is in use by the client-driver session in {label} (front pid S, started HH:MM; YAAT pid M)"; CLOSING(S) "... it is closing its apps; retry in a few seconds"; LAUNCHING(S) "... YAAT launching"; NOTHELD "YAAT's lock is not held by this session, so its launch cannot be marked" (~619).

## Actors

- Session front (its pid+ticks are the lock's ownerKey): liveness picks live-holder vs dead-holder path (~285-299); Unknown counts as held.
- Driver (MCP server; swapped on install, killed by the 5 s stdin-EOF backstop or by the keeper after 15 s): AcquireAsync, MarkLaunching/ClearLaunching, TakeOverAsync (closes leftovers outside the guard, up to 10 s each, AppCloser ~44,47). Its liveness keeps a Launching marker in force (~385-386).
- Keeper (one per session): closes launched apps (SessionKeeper ~230-265), then Release(ownerKey) (~116), then deletes the record (~117). Acquirers wait up to 15 s for it (AppLocks ~143-147, 336-340).
- Apps (YAAT, CRC): IsLive (~383: Matches or Unknown) decides held / takeover / record kept. Launched entries get closed; attached never (~380-381).
- Guard + files (`Local\Yaat.ClientDriverMcp.State`, `locks/*.json`, `sessions/*.json`): each read-modify-write is one synchronous StateGuard.Run, never held across an await; a wait over 10 s is "client-driver state busy; retry".

## Invariants

- I1. A lock names a live holder (live front with a live instance, a running launch marker, or a takeover in progress now) or a recorded survivor (dead owner whose record or TakingOver chain lists a live launched entry of that app). Anything else is free.
- I2. Nobody is told CLOSING by something not closing: only while a dead holder's keeper runs or a claimer's driver is inside TakeOverAsync.
- I3. No ended session's live launched app is untracked: each is reachable from `locks/<app>.json` (owner or TakingOver) and its record exists.
- I4. A launch marker is written only in the guard run that takes (or completes taking) its lock.
- I5. The keeper releases only what is already free: it deletes `locks/X` only if the lock names its session, TakingOver is empty, no launch marker is running, and the record lists no live launched X; it deletes the record only if no launched entry of any app is live, independent of whether Release succeeded.
- I6. "Dead holder + surviving app" has one representation: owner = the ended session, the rest in TakingOver, Launching = null.
- I7. A close that throws is judged by re-checking identity, not by the throw (Kill(true) throws AggregateException when only a descendant resisted; CloseMainWindow throws InvalidOperationException on an exited process; AppCloser.CloseAsync calls CloseMainWindow without an exit check, ~52).
- I8. Every guarded write after an await re-reads the lock and writes only if it is still this driver's own claim: it names this session and is still a takeover in progress (a same-session driver may have finished the takeover meanwhile).
- I9. Attached entries (Launched=false) never keep a lock or record alive after their session ends.

## Decisions (orchestrator, not owner rulings; settled on YAAT-3651 and YAAT-3645)

1. A refused takeover hands the lock back (option b): on the survivor branch (~448) and on any failure out of the close loop, one guard run; if the lock still names the claimer, write {OwnerKey = deadKeys[0], TakingOver = deadKeys[1..], Launching = null}, OwnerKind/Label from the record naming deadKeys[0] else that session's record else the key; then throw BlockedCheck's PID refusal. A failed hand-back write is logged and the refusal still thrown. Reason: the keeper's survivor state (YAAT-3651) and a refused takeover leave the same file contents (I6), so the existing dead-holder path enforces the owner ruling unchanged. Rejected (a), a blocked pid on a live claim: two states, and other sessions stay refused after the survivor exits until the claimer acquires again.
2. Acquire-for-launch: AcquireForLaunchAsync(app, owner, driver) with a required driver writes Launching = driver in TakeGuarded's Take branch and in CompleteTakeOver's guard run; AcquireAsync stays for attach and adoption; ClaimRecord carries no marker; MarkLaunching and OwnLock are removed. Rejected: mapping NOTHELD at each launch site (the lock excludes nobody in the window; one site catching it too broadly runs two instances).
3. I7: CloseLeftoverAsync catches the process-failure family and re-checks identity; this reverses YAAT-3644's "a close failure during a takeover propagates and leaves the marker" (an orchestrator decision; no tool calls the lock yet, so nothing user-visible changes).

## Sites

| Site | Verdict |
|---|---|
| AppLocks AcquireAsync (~140-159) | add AcquireForLaunchAsync beside it |
| TakeGuarded (~229-248) / TakeRecord (~396-405) | write the caller's marker (today ~404 carries over only a same-session running launch; the caller's marker now wins) |
| MarkLaunching (~162-168) / OwnLock (~614-623) | remove |
| ClearLaunching (~171-179) | obeys |
| EvaluateLiveHolder (~301-314), EvaluateDeadHolder (~316-333), BlockedCheck (~487-506) | obey |
| TakeOverAsync (~432-454) | hand the lock back before throwing (decision 1) |
| CloseLeftoverAsync (~459-483) | catch process failures, re-check identity (I7) |
| CompleteTakeOver (~508-549) | write the marker at ~536-537 for a launch acquire, never replacing a running marker of the same session (RunningLaunching(ours) ?? driver) |
| Release / ReleaseOne (~188-219) | I5 predicate (YAAT-3651) |
| SessionKeeper.RunAsync (~95-123) | keep a survivor's lock and the record (YAAT-3651); delete the record only when no launched entry is live, independent of Release's result |
| ProcessTools LaunchYaatAsync, StopProcessAsync; CrcSession.LaunchAsync; SessionAdoption/CrcAdoption; PipeDirectory; UIA sites | not reached until YAAT-3645 wires them (acquire-for-launch right before Start, clear the marker on any throw before RecordLaunch and inside RecordApp's guard run; adoption takes plainly) |

## Case table (tests in yaat-server tests/Yaat.ClientDriver.Mcp.Tests)

| # | Test | Expected lock state | Others see |
|---|---|---|---|
| 1 | SessionKeeperTests.OwnerExits_EveryLaunchedAppCloses_ReleasesBothLocksAndDeletesTheRecord | both locks and the record deleted | next takes at once; during the keeper, wait up to 15 s then CLOSING(A) |
| 2 | SessionKeeperTests.OwnerExits_ASurvivingApp_KeepsItsLockAndRecord_AndReleasesTheClosedAppsLock; AppLocksTests.AKeepersSurvivor_RefusesEachNextSessionWithItsPid | YAAT {owner A, TakingOver [], Launching null}; CRC lock deleted; A.json kept listing M | B: PID(A,M) after its close attempt, lock handed back; third during B's close CLOSING(B), after it PID(A,M) |
| 2u | SessionKeeperTests.AnAppWhoseIdentityCannotBeChecked_KeepsItsLockAndRecord | as row 2 | PID(A,M) without the 10 s wait |
| 3 | SessionKeeperTests.ACloseThatThrows_IsJudgedByWhetherTheAppStillRuns | gone: as 1; alive: as 2 | as 1 or 2 |
| 4 | AppLocksTests.ASurvivingLeftover_HandsTheLockBackToTheEndedSession (rewrite of ASurvivingLeftover_KeepsTheMarkerAndRefusesTheTakeover) | {owner A, TakingOver [], Launching null}; A.json lists M | B: PID(A,M); third during close CLOSING(B), after PID(A,M), never CLOSING |
| 5 | AppLocksTests.ALeftoversCloseThatThrows_IsJudgedByItsIdentity | gone: B holds; alive: as 4 | success or PID(A,M) |
| 6 | AppLocksTests.AnAcquireForLaunch_RefusesASecondSessionAtOnce; ATakeoverForLaunch_WritesItsMarkerOnCompletion; ARefusedTakeoverForLaunch_HandsBackNoMarker | {owner K, Launching D} from the take | second: LAUNCHING(K) |
| 7 | AppLocksTests.AKeepersSurvivorThatExits_FreesTheLock_AndTheNextAcquireDeletesTheEndedRecord | {owner C}; A.json deleted; no close attempted | C: success |
| 8b | AppLocksTests.AHandBackAfterASameSessionDriverTookTheLock_WritesNothing | {owner B, TakingOver [], Launching d2}; A.json deleted | d1 (the session's old driver) gets the PID refusal and writes nothing |
| 8 | AppLocksTests.AClaimerWhoseFrontDiesMidClose_LeavesTheTakeoverToTheNextSession | all closed: C holds, records deleted; M survives: {owner B, TakingOver [A]} | CLOSING(B) before B dies; then C succeeds or gets PID(A,M); B's late driver writes nothing |

## At-risk tests

- AppLocksTests: ASurvivingLeftover_KeepsTheMarkerAndRefusesTheTakeover flips (owner = holder, TakingOver empty; the CLOSING-during-close assertion stays; rename per row 4); AnInheritedTakeover_KeepsRefusingUntilTheDeepestLeftoverIsGone: its mid-state assertion becomes owner = claimer, TakingOver = [deep], messages and final success unchanged; ALaunchInFlight_HoldsTheLockOnlyWhileItsDriverRuns, ALockTakenOver_DoesNotCopyADeadLaunchingMarker_ButKeepsTheSameSessionsRunningOne, ClearingTheLaunchMarker_FreesTheLockAtOnce: rewrite onto AcquireForLaunchAsync (the caller's marker wins over the same-session carry-over). Every other AppLocksTests case: keep green unedited.
- SessionKeeperTests: AnAppWhoseIdentityCannotBeChecked_IsSkippedWithAWarning flips (record kept; row 2u replaces it); AnAttachedEntry_AndOneFailingTheIdentityCheck_AreNeverTouched stays green only if the keep-record check skips attached entries (I9); ALockReleaseThatFails_IsLoggedWithItsDetailAndTheRecordStillDeleted stays green only if record deletion is independent of Release's result (I5); the ThrowingLocks helper is edited for any IAppLocks change. Every other case: keep green unedited.

## Not covered (booked)

- F1: a driver killed mid-takeover while its front lives leaves a claim reading CLOSING indefinitely; fix by recording the claimant driver on the claim and checking it like Launching.
- F2: EvaluateDeadHolder (~324) skips the keeper wait when TakingOver is non-empty, so an heir can close a dead claimer's apps at the same time as its keeper; I7 covers the resulting throw.
- F3: one acquire can take about 25 s before its refusal (15 s keeper wait plus 10 s close); the tool texts should not promise faster.
