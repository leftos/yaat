# Solo-Training Pilot Speech Pipeline

Reference for how solo-training mode produces pilot transmissions — both the terminal-visible radio transcripts and the optional Piper TTS audio. Read this before touching `src/Yaat.Sim/Pilot/`, `AircraftState.PendingPilotTransmissions`, `SimulationWorld.Frequencies`, or `src/Yaat.Client/Services/PilotVoiceService.cs`.

For the controller-side STT (PTT → canonical command), see [`speech-recognition-pipeline.md`](speech-recognition-pipeline.md). The two pipelines share nothing beyond the radio metaphor.

## Why a queue at all

Solo training puts one student on every frequency, playing every controller role. A compound command issued to one aircraft used to push the entire readback into `PendingNotifications` synchronously, so a busy session would draw orange-bracket notification text faster than any real pilot could speak. Worse, every aircraft on the frequency could "talk over" each other in the same tick.

The pipeline now serializes pilot speech the way a real radio works:

- A pilot can be **awaited** for a readback — the controller just spoke to them, so the next mic key on the frequency is theirs (with a bounded wait, not a freeze — see below).
- Other pilots' proactive calls (ready-to-taxi, holding short, on final, going around, position reports) wait their turn.
- Each transmission consumes airtime proportional to its word count. The next dequeue can't happen until the current transmission's airtime has elapsed.

The end result: solo training feels like one frequency with many aircraft, not a controller looking at a notification firehose.

## Per-aircraft typed queue

`AircraftState.PendingPilotTransmissions` is a `List<PilotTransmission>` (transient — not snapshot-serialized; the frequency's own queue is, see below). A snapshot taken between a command and the next tick can lose a line still staged here (YAAT-1788).

```csharp
public sealed record PilotTransmission(
    string Callsign,
    string Text,         // compact terminal form, no callsign — the SAY column carries it ("cleared to land runway 28R")
    string SpeechText,   // TTS form ("cleared to land runway two eight right, november one two three alpha bravo")
    string SourceKind,   // "Response" or "SayReadback" — drives terminal channel
    PilotTransmissionKind Kind  // Readback / Proactive / Report / SayReadback
);
```

Builders push entries via `PilotResponder.QueueSoloPilotTransmission` (Readback/Proactive/Report) or `QueueSoloPilotReadback` (SayReadback). **Don't push directly to `PendingNotifications` from solo-mode pilot code paths.** The queue is what makes airtime serialization work; bypassing it is the bug.

## Frequency airtime serialization

`SimulationWorld.Frequencies` holds one `FrequencyState` per position, each with its own queue, gates, airtime and activity meter. The key is `SimulationWorld.FrequencyKeyFor(AircraftState.TunedPosition)`: the position's callsign, or `DefaultFrequencyKey` for none, which is the student's frequency (`DefaultFrequency`). `TrackOwner.Elsewhere` has a key of its own.

A `CT` or `MON` naming the student's position, the student's own included, leaves `TunedPosition` null, so that pilot takes turns with the student's other pilots. Pilots on different keys never wait for each other, and frequencies are walked in key order so a replay speaks in the same order.

Each tick, the spine's pilot-transmissions step (`SimulationEngine.DrainPilotTransmissionsInto`) calls `World.DrainReadyPilotTransmissions`, which drains, then dequeues frequency by frequency:

1. **Drain.** Move every aircraft's `PendingPilotTransmissions` onto the frequency it is tuned to; a read-back that a frequency awaits goes onto that frequency instead, else a line that names its frequency (`PilotTransmission.FrequencyKey`: a transfer's read-back or a SAY answer) goes onto that one. An aircraft a transfer has moved then releases the controller-response gate it held on its old frequency.
2. **Awaited-readback gate.** `FrequencyState` holds awaited readbacks in FIFO order, as the `AwaitingReadback` entries of its `ExchangeState` list (the exact `PilotTransmission` awaited and the second it was added; every readback gets its own entry).

   While any is left, the head's readback gets airtime priority — if it's already in the queue, dequeue it first; if it isn't, hold other transmissions back so it can land. Two instructions outstanding therefore both come back, in instruction order, before any third pilot speaks.

   The gate has an `AwaitedTimeoutSeconds` ceiling (8 s); past that, it releases the frequency to FIFO so a missing readback (deleted aircraft, future bug, etc.) can never silence the airport indefinitely. The 8 s counts from the later of the instruction and the frequency's next free second, so a readback waiting on airtime behind a long transmission keeps its priority. A timed-out entry leaves the FIFO — if its readback arrives later, it dequeues normally without veto power over the rest.
3. **Airtime gate.** A transmission can only dequeue when `elapsedSeconds >= _nextAvailableAtSeconds`. After dequeue, set the next slot to `now + (~0.25 s/word, min 1 s)` (`FrequencyState.EstimateAirtimeSeconds`, the one estimate behind the gate and the meter's durations).
4. **Activity meter.** `FrequencyActivityMeter` records each transmission as an interval (`FrequencyTransmission(Start, Duration)`) and judges the frequency by `DeadAirShare(elapsed)`, the share of the last 60 s that no transmission occupied: Quiet at 70% or more, Normal from 35% to under 70%, Busy under 35%. Overlapping intervals count once, and an interval still on air counts only up to now, so a transmission adds nothing to the band stamped on it at the second it keys.

   Each transmission lasts 0.25 s per word, 1 s minimum, counted from the canonical spoken (TTS) text, never the load-varied text, so a busy pilot's shorter readback cannot make the frequency read quieter (`PilotTransmission.CanonicalAirtimeSeconds`). Placement:

   - A pilot transmission runs [dequeue, dequeue + d].
   - A controller dispatch, human or AI, runs [dispatch − d, dispatch] with d estimated from the canonical readback of the instruction as issued (`SimulationWorld.RecordControllerTransmission`, called by `SimulationEngine.ApplyPostDispatch` before the readback is built), once per successful dispatch however many commands it chained.

      A student's instruction counts on the student's frequency and an AI controller's on the one the pilot was tuned to when the dispatch began (`PreDispatchCapture.FrequencyKey`).
   - A solo SAY-channel answer counts as airtime from the second it is emitted when its callsign names an aircraft (`SimulationEngine.RecordSoloSayAnswer`); a scenario timer reminder, global or naming an aircraft, never counts (`ProcessTimers` emits it without metering).
   - A queued but unspoken call does not count.

   **The student's push-to-talk is airtime too.** The sim must know when the student holds push-to-talk, so no pilot keys over a human transmission: a pilot line waits while the student is on the air, as it waits for another pilot's line. The airtime gate above covers only transmissions the sim itself queues or records, so this is a rule the gate is to follow, not a state the client reports today.

   `FrequencyState.GetLoadBand` trims the window and returns the three-way `FrequencyLoadBand`. `SimulationEngine.ApplyPostDispatch` reads the band into the `PilotSpeechContext` the readback builders take (see Activity-aware readback shortening).

   The recorded intervals are snapshotted per frequency (`StateSnapshotDto.Frequencies`, restored by `FrequencyActivityMeter.Restore`), so a rewind or restore resumes in the load band the run was in: see [snapshots-and-replay.md](snapshots-and-replay.md). `SimulationEngine.LoadScenario` clears every frequency (`SimulationWorld.ClearFrequencies`: queues, gates and meters), so a reload replayed from zero never keeps lines, gates or intervals from later in the run.

**Last line spoken.** `SimulationWorld.DrainReadyPilotTransmissions` calls `RecordLastPilotTransmission` for every line it dequeues: the speaking aircraft's `LastPilotTransmission` becomes that line (text, spoken text, kind, source kind, canonical airtime, and the dequeue second). A line with `PilotTransmission.IsRepeat` set is a re-queued copy of that content: dequeuing it clears the aircraft's `PendingRepeat` and keeps `LastPilotTransmission` as it was. A line whose aircraft is gone, or that went out garbled (Colliding calls, below), is broadcast but recorded nowhere. `DiscardAllPilotTransmissions` also clears `PendingRepeat`. Both members are snapshot-serialized, unlike the transient queue; see [snapshots-and-replay.md](snapshots-and-replay.md).

### Say again

The student's `AGAIN` / `AGAIN CS` (`SayAgainCommand(CallsignOnly)`, `PilotRepeat.HandleSayAgain`) only sets `AircraftState.PendingRepeat` or `PendingRepeatCallsignOnly`; it is refused outside solo training and for an aircraft that has left the student's frequency, and a second request while one is pending is a no-op. Each drain, before dequeuing, `SimulationWorld.MaterializePendingRepeats` turns a flag into one queued line (`PilotRepeat.BuildPendingRepeat`, marked `IsRepeat`) once the aircraft has no line of its own still waiting on any frequency (`FrequencyState.HasPendingFrom`), so the repeat comes after the pilot's own line and one flag yields one copy. The line is the stored `LastPilotTransmission` word for word with its original kind (so it arms the gates the original did), the full callsign alone for `AGAIN CS`, or "I didn't say anything" when the aircraft has not spoken. It uses no RNG, and the flags are snapshotted, so a restored flag re-materialises on the next drain. An aircraft that leaves the student's frequency drops the request and any copy still queued, on whichever frequency (`FrequencyState.RemoveRepeatsFrom`).

The unaddressed form (`AGAINU` / `AGAINU CS`, `SayAgainUnaddressedCommand`, a Global verb the client sends for a typed `AGAIN CS`, for a bare `AGAIN` with nothing selected and for "BLOCKED, SAY AGAIN"; `BLOCKED` is its alias) names no aircraft. With no blocked call waiting (Answering a garble, below), `ActionArms.SayAgainUnaddressed` picks one with `PilotRepeat.PickUnaddressedTarget`, among the aircraft still on the student's frequency: the one whose call awaits a controller response on the student's frequency (`FrequencyState.AwaitingControllerResponseTo`), else the one whose `LastPilotTransmission` is latest, ties to the ordinal-lower callsign. It then runs the addressed say again's dispatch and post-dispatch path on that aircraft, so every rule above applies. The result names the pilot (`Say again → {callsign}`, `Say again callsign → {callsign}`, `Say again already requested ({callsign})` when a repeat is pending), `Say again: no pilot has called` when none can be picked, and outside solo training the same refusal as `AGAIN`. The pick reads only snapshotted state, so a replay or a rewind picks the same pilot.

A say-again-only compound answers nothing: `SimulationEngine.AnswerAcceptedCommand` skips the pending-request resolution and `AcknowledgeControllerResponse` (the pilot's call stays unanswered and its response gate stays armed), though the controller's transmission still counts on the frequency, and `RecordStudentCommand` skips two-way-comms registration and the evaluator's record. `ReactionDelayPolicy` treats it as a pure comm, never delayed.

**Design rulings.** The 7110.65 Pilot/Controller Glossary defines SAY AGAIN as a request to repeat the last transmission, usually naming the transmission or the portion not understood ("Say again all after ABRAM VOR"). The sim repeats whole transmissions only: the callsign-only repeat is the one partial form, and an "all after" or "all before" request repeats the whole line.

The repeat is re-queued in the Sim, not replayed by the client. A say-again is a recorded command, so with the last line and the pending flag in snapshotted state a replay or a rewind reproduces it, and the copy takes airtime and arms the gates as any pilot line does. Every pilot line on the frequency counts as the last transmission: readbacks, proactive calls, reports and "unable" replies. The repeat does not replace it, since its text is the same.

The verb works in solo training only, because in an RPO room the RPO is the pilot, and it is neutral to solo scoring. Neither ATCTrainer's nor VICE's command list has a say-again verb, so `AGAIN` is YAAT's own; `SA` was already another command's alias. The `SAY*` report family was rejected as the model for the repeat: it writes terminal entries outside the frequency (`SALT` alone queues its answer on the frequency in solo, as a `SayReadback` after the readbacks of the commands before it), and a repeat has to queue on the frequency and obey its gates.

Drained transmissions become terminal entries with kind `SayReadback` (for readbacks) or `SayPilot` (for proactive/reports). The client renders both as green SAY lines and routes them to `PilotVoiceService` if Piper is installed. The terminal line carries `Voiced` (true only for these lines, which the server also voices with `PilotTransmissionBroadcast`; an RPO readback and a directly sent SAY are not), which the SAY sound cue reads to stay silent when the voice speaks.

Every line a pilot spoke on a frequency, voiced or not, also carries `Frequency`, its frequency key (`TerminalEntry.FrequencyKey` for a SAY answer); see [training-hub-contract.md](training-hub-contract.md). In a solo session the client voices only the student's frequency (`SoundCueRules.IsOnTheStudentsFrequency`) and plays no cue for a line on another one (`SoundCueRules.IsHeard`); the terminal shows every line.

When solo mode is OFF, `World.DiscardAllPilotTransmissions()` runs each tick to keep RPO/test state clean.

## Awaited readback after dispatch

The readback text itself comes from `PilotResponder.BuildReadbackAsApplied` — when the dispatch rewrote the command (`CommandResult.EffectiveCommand`, e.g. a TAXI whose gate lead-out lane was dropped, or a TAXIAUTO `@GATE` that picked a stand in a remark's parking area, read back as the area), the pilot reads back the route it will actually taxi, prefixed "unable <lane>," — see [pilot-phraseology.md](pilot-phraseology.md#readback-of-a-rewritten-clearance).

`PreDispatchCapture.BeforeDispatch` records which `Readback` entries the aircraft already had pending; after the dispatch, `ApplyPostDispatch` calls `World.ExpectPilotReadback` when a `Readback` entry it did not have before is now pending. Whichever site queued it arms the gate: the applied readback, the pilot's "unable" after a refused command, a contact/handoff (CT/FCA) readback or a pattern-size reply. A reply the pilot had already queued on its own does not arm it.

A deferred command (`WAIT`, `WAITD`, `BEHIND`, the reaction delay) is awaited the same way when it fires: `FireReadyDeferral` arms the gate for any `Readback` the fire queued (`AwaitFiredReadbacks`). A fire refused part-way still arms what it queued before the refusal (`CT X; DVIA` with no STAR to descend via). A scenario preset's deferral arms nothing, since no controller spoke it.

A queued block that fires from the command queue (`FH 270; CT X`) is awaited too: `ApplyQueueFiredBlock` arms the gate through `DispatchContext.AwaitReadbacks` for any `Readback` the block queued, refused or not. A scenario preset's block arms nothing.

The gate is armed on the frequency the instruction was spoken on, and the reply is spoken there even when the instruction retuned the pilot. For a student's instruction that is the student's frequency, whatever the pilot is tuned to, and for an AI controller's the one the pilot was tuned to when the dispatch began, or for a deferred command or queued block the one it was tuned to before it fired (`SimulationWorld.AwaitedReadbackKey`).

One frequency awaits a read-back, the first that armed it: a later arm of the same one, even on another frequency, adds nothing (`SimulationWorld.ExpectPilotReadback`).

Arming on the instruction's frequency matters where the tuned-away refusal is off (a standalone engine or a non-solo room), and its activity and load band count there too.

A `CT`, `MON` or `FCA` read-back that no frequency awaits (such as a scenario preset's) is spoken on the frequency the pilot was on before the switch, also when the command fires late (`ContactCommandHandler.RouteReadback`). An awaited one is spoken on the frequency that awaits it, so a reaction-delayed compound with a contact (`FH 270, CT X`) has that read-back on the student's frequency, though the pilot is marked `TrackOwner.Elsewhere` while the delay runs.

In normal operation the readback emerges on the very next drain (1 s) and its entry leaves the FIFO immediately, so the gate is invisible. Two consecutive controller commands to two different aircraft queue both readbacks; the second readback waits for the first.

An aircraft that leaves the world (`SimulationWorld.RemoveAircraft`) or is replaced by a same-callsign spawn (`AddAircraft`'s replace path) has its awaited readbacks dropped and the controller-response gate it holds released at once, on every frequency (`FrequencyState.ForgetAircraft`, `ReleaseControllerResponseFrom`), so the next pilot speaks on the next drain.

If the awaited readback never arrives otherwise — an instruction whose readback never queues, or a future bug that calls `ExpectReadback` without a paired enqueue — the gate releases after `AwaitedTimeoutSeconds` (8 s) and other pilots resume mic'ing up under FIFO. The pending queue and both gates are snapshotted (`FrequencyState.ToSnapshot` / `Restore`, `StateSnapshotDto.Frequencies`), so a rewind resumes the queued lines, the awaited read-backs and the next free second exactly: see [snapshots-and-replay.md](snapshots-and-replay.md). **The gate is best-effort ordering, not a hard lock.** Real pilots get impatient too.

## Awaiting controller response after a proactive call

The mirror-image gate: when a pilot keys up proactively (initial check-in, ready-for-departure, midfield-downwind reminder, etc.), the controller is expected to respond. Other pilots' proactive/report transmissions hold back so they don't step on the unanswered call.

`FrequencyState` arms an `AwaitingResponse` exchange (read as `AwaitingControllerResponseTo`) on every `Proactive` or `Report` line that airs cleanly (`AirClean`, from `DequeueReady`), released by `SimulationEngine.SendCommand` calling `World.AcknowledgeControllerResponse(callsign)` after a successful dispatch, on whichever frequency holds it, and by a transfer to another frequency. The same 8-second `AwaitedTimeoutSeconds` ceiling applies — past that, FIFO resumes so a non-responsive controller never silences the airport.

**The timer starts at end-of-airtime, not start** — so the timeout means "8 seconds of silence after the pilot stops talking", not "8 seconds total including the pilot's transmission". Otherwise the airtime (3-5 s) would eat into the controller's response window.

What still passes the gate:

- The awaiting pilot's own follow-up calls (same callsign).
- Any `Readback` or `SayReadback` from any pilot — those are responses to controller-issued commands, not new requests.

For commands that *produce* a readback, both gates run sequentially: dispatch releases the `AwaitingResponse` exchange (controller has spoken) and adds an `AwaitingReadback` one (waiting for the reply). For commands that don't produce a readback (e.g. `ROGER`/`STBY` via `AcknowledgePilotContactCommand`), the controller-response gate clears and other pilots can mic up immediately.

### Check-in butt-in

While the gate waits on an airborne or pattern initial-contact check-in (`PilotTransmission.IsInitialContact`, passed as the required `initialContact` of `PilotResponder.QueueSoloPilotTransmission`), a second pilot's own initial-contact check-in may key up early instead of waiting the full 8 s. It gets one draw, `SpokenFormDraws.DrawCheckInButtIn`: 10% (`CheckInButtInPercent`), seeded by the callsign, the second the first call's airtime ended and the scenario seed through `VariantPick`, so a replay draws the same.

On a win it keys up once 3 s of silence have passed (`CheckInButtInDelaySeconds`), counted from the end of the most recent transmission and never earlier than the end of the first check-in. A butt-in never keys over another transmission and never goes ahead of a pending readback, and it does not happen if the controller answered first. A losing draw, or any other call, waits up to 8 s as before.

After a butt-in the gate waits on the butting pilot, so the next call queues behind that check-in. Ground and departure first calls (ready to taxi, pushback, clearance, taxi-in, release request, ready for departure) are not initial contacts and never butt in. The required `rngSeed` of `FrequencyState.DequeueReady` and `SimulationWorld.DrainReadyPilotTransmissions` carries the seed.

With collisions on, two check-ins from different pilots that both win in the same window key together and garble (below).

### Colliding calls

`SimScenarioState.RadioCollisions` lets two waiting pilots key together. It is off by default in the Sim, and the server turns it on for a fresh live load; a restart, rewind, recording load or checkpoint restore keeps the recorded value. Snapshots and recordings carry it ([snapshots-and-replay.md](snapshots-and-replay.md)).

**What can collide.** Only a pilot's own call: a call-up, check-in, request, report or ready call (`Proactive` or `Report`). A read-back, a SAY read-back and a say-again repeat never do, and no collision is drawn while a read-back is awaited.

**When.** On a frequency that goes quiet with no exchange holding it, or whose controller-response wait has just timed out, the first call due to key and the next eligible one from another pilot collide on one draw (`SpokenFormDraws.DrawCollision`). The chance is 5% for each pair of pilots with an eligible call waiting, `1 - 0.95^C(n,2)`, capped at 25%.

The draw is stateless: it is keyed on the frequency, the two callsigns, the second the frequency came free and the scenario seed, so a replay draws the same and a call that keyed cleanly is never drawn again. A butt-in pair takes no second draw.

**The garble.** Both lines are handed back marked `PilotTransmission.IsGarbled` and logged as `BLOCKED`. Neither arms or consumes a gate, neither becomes its pilot's `LastPilotTransmission` (so a say again cannot repeat it), and the frequency stays busy for the longer of the two airtimes.

**What each viewer sees.** `TickProcessor.BroadcastGarbledLine` sends one terminal line per garbled call, under that aircraft's callsign: the solo student gets `(blocked)` (`PilotTransmissionLines.BlockedStudentLine`), the instructor and RPO get the RPO form, else the pilot form, followed by `(garbled)`, and nothing is voiced. A room with no identifiable student (no CRC session at the student position) sends `(blocked)` to everyone. The recorded terminal log keeps the `(garbled)` form, so a replayed recording shows it, and so do the headless and soak logs.

**The re-call.** Each pilot queues the same words again at the head of the queue, with `PilotTransmission.EarliestKeySeconds` set 3 to 8 s after the garbled airtime ends (`SpokenFormDraws.DrawRecallDelaySeconds`, seeded by callsign and garble second). A pilot's newer call waits behind its own re-call; a read-back does not.

The other pilots' calls wait too, until the earliest re-call is due or a controller transmits on that frequency (AIM 4-2-2, listen before calling); an answered garble holds them longer (below).

**What removes a re-call.** An accepted command to the pilot removes a blocked initial contact, and the re-call of a request the command closed or put on standby (`SimulationWorld.CancelPilotRecalls`). Any other re-call keys after the read-back. A say-again-only compound removes none. A re-call whose pilot has retuned or left the world is dropped at the next drain.

When the command answered the very request the dropped re-call voiced, that request stops counting as unheard; a re-call dropped for another reason leaves it unheard until a re-ask airs clean.

**Answering a garble.** The controller's say again or stand by moves the waiting re-calls (`FrequencyState.AnswerRecalls`), replacing the second each had. A say again keys each one 1 to 4 s after the answer (`SpokenFormDraws.DrawRecallReleaseSeconds`), a stand by 20 to 30 s after it (`DrawStandByHoldSeconds`), each draw seeded by callsign and answer second. The other pilots' own calls then wait until every re-call has aired, even if the controller transmits again or the re-calls collide again.

- A say-again-only compound (`AGAIN` / `AGAIN CS`) to a blocked pilot releases that pilot's re-call alone. The re-call says the line, so the pending repeat is dropped.
- An `AGAIN` chained with other commands leaves the re-call on its second and drops the pending repeat (`SimulationEngine.KeepGarbledLineOnce`).
- `AGAINU` / `BLOCKED` with re-calls waiting on the student's frequency releases every blocked pilot and names them (`Say again → {callsigns}`); no pilot is picked to repeat.
- `STBYU` with re-calls waiting holds every blocked pilot (`Stand by → {callsigns}`).

**Unaddressed stand by.** `STBYU` (`SayStandByUnaddressedCommand`, a Global verb the client sends for a bare `STBY` or `STANDBY` with nothing selected) with nothing blocked tells one pilot to stand by (`ActionArms.SayStandByUnaddressed`): the one whose call awaits a controller response, else the one whose own call (`Proactive` or `Report`, never a read-back) went out latest.

A stand by answers a call, so with neither it is refused (`Stand by: no pilot has called`). Outside solo training it is refused too.

`SimulationEngine.StandByUnaddressedCaller` puts that pilot's open request on standby (an initial contact excepted), releases the response gate and holds the pilot's own calls 20 to 30 s (`FrequencyState.StandByCaller`); read-backs, repeats and re-calls still air, and other pilots may call. It does not establish two-way communications, since the reply names no callsign (AIM 3-2-4).

**Unheard requests.** When the garbled line is the one that voices the pilot's open request, `PilotPendingRequest.Unheard` is set until that line airs cleanly, by its re-call or a later reminder, a command answering the request drops its re-call, or the room discards pilot transmissions (nobody answering pilots).

**Heard requests.** `PilotRequestTracker.RecordRequest` sets `PilotPendingRequest.AwaitingAir` when the request's line is queued, and its first clean airing stamps `HeardAtSeconds` with the second that airing ends (its start plus `FrequencyState.EstimateAirtimeSeconds`); a later re-ask does not move it.

The controller AI does not answer a request until `IsHeardBy` holds: not unheard, not awaiting the air, and the airing over. A request that waits for no airing, a monitoring pilot's silent call among them, counts as heard from when it was asked.

`PilotPendingRequest.HasBeenHeardBy` says whether a controller has heard the request at least once, whatever became of a later repeat. AI Ground's warnings about an unanswered or a long-waiting pilot (`UnansweredPilotRequestRule`, `LongWaitRule`) go by it, so a garbled repeat neither closes nor reopens one.

The training DTO hides what the student has not heard: `PendingPilotRequest` is null while the request is unheard, and `HasMadeInitialContact` is false for an unacknowledged contact while `AircraftState.HasQueuedRecall` is set ([training-hub-contract.md](training-hub-contract.md)).

## Activity-aware readback shortening

`PilotPersonality.Varied` unlocks a rule's `PhraseologyRule.PilotVariants` (a `PilotVariantSet`: Quiet, Normal and Busy lists of `PilotVariant(Template, PilotVariantTags)` rows, a template over the rule pattern's own `{capture}` placeholders), in the spoken form only: the Terminal and RPO readback text in a Varied session is always the canonical (verbatim) form. The pilot's effective band picks the rows (`PhraseologyVerbalizer.BandRows`): Quiet and Normal speak the canonical or one of the band's rows, every candidate equally likely; Busy speaks only its rows, or the canonical when it has none or none can be spoken ("two eighty" instead of "fly heading two eight zero" at Busy). A busy speed readback, for instance, is "two five zero knots", "speed two five zero", "two fifty knots" or "speed two fifty".

Speeds are separate digits ("two five zero knots", `PhraseologyVerbalizer.SpeedWords`) in the canonical and in every band, the cross-fix readback with a speed included; the group form ("two fifty", `SpeedGroupWords`) is spoken only by a busy row, and always with "knots" or "speed". A row speaks a value in group form through the capture modifier `{spd:group}` / `{alt:group}` (`PilotVariant.GroupFormSuffix`), rendered from the same value as the plain capture; for altitudes the group form differs from the digits only from 10,000 to 17,999 ft ("eleven thousand", `AltitudeGroupWords`), so those rows carry `GroupFormRange` and are candidates only in that range. A flight level is never spoken in group form. The Normal band also speaks "left/right heading {hdg}", "{deg} degrees left/right", "heading {hdg}", "direct {fix}", "{spd} knots" and, at a flight level, "climbing to / descending to flight level …"; Busy speaks those rows too, and may also drop the climb/descend verb, say "climbing / descending {alt}", say "present heading" for FPH and "mach point seven eight" for Mach.

`PhraseologyVerbalizer.PickVariant` draws uniformly among the band's renderable rows with `VariantPick.Index(callsign, "readback-variant:" + canonical, second, seed, count)`, not shortest-first. A row is renderable when every placeholder resolves and, if tagged `FlightLevelOnly`, the command's altitude is a flight level (`AtcNumberParser.IsFlightLevel`: at least 18000 ft and a multiple of 100). So "up to / down to / climbing to / descending to" are candidates only at or above FL180, and below it a busy pilot reads back "climb/descend and maintain {alt}". With no renderable row the canonical is spoken. Terminal is always canonical. `PhraseologyVerbalizer.SpokenCandidates(cmd, aircraft, band, currentIndicatedAirspeed)` lists the texts the pick chooses among, builder-rendered clauses included (an altitude restriction, an expedite, a cross-fix without a speed: the canonical plus the builder set's rows for the band, chosen by the same dispatch the readback uses; a CVA naming its runway and an airborne FOLLOW are covered too, while the airport-level CVA, whose runway is the pilot's pick resolved at dispatch, is carried only by the handler readback; a held-canonical clause, such as an at-or-above/below cross-fix with a speed or any military route clearance, returns its canonical only; texts come before the readback's final `NormalizeForTts` cleanup), and `RenderSpokenVariant(cmd, template)` renders one template over the command's captures with no band or tag filter.

`PilotResponder.BuildReadback*` take a `PilotSpeechContext(Personality, Band, RngSeed, ElapsedSecond)` plus the required `ShortenCallsign`, `GroupContactFrequency` and `CurrentIndicatedAirspeed` (the aircraft's `IndicatedAirspeed`, null when unknown) members, and `PhraseologyVerbalizer.Verbalize(cmd, callsign, context)` takes the whole `PilotSpeechContext` (`VerbalizeTerminal(cmd)` takes none, so the Terminal never varies). `SimulationEngine.PilotSpeechContextFor` builds the context (for `ApplyPostDispatch` and, through `DispatchContext.SpeechContextFor`, for the CT and FCA readbacks `ContactCommandHandler` builds) from `PilotPersonality.Varied`, the pilot's effective band (the load band of that frequency's meter, shifted by the pilot's trait), the scenario's `RngSeed`, the whole elapsed second and the two spoken-form draws below, so shortening is automatic on the live path; with no pilot answering it returns `PilotSpeechContext.Canonical`. Tests that need stable output use the parameterless `BuildReadback(compound, aircraft)` overload, which passes `Canonical`: Verbatim, Normal, seed 0, second 0, full callsign, digit frequency, no current speed.

Quiet rows replace the quiet flavour on the readbacks they cover. The family-1 rules (TL/TR, RELL/RELR, FH, FPH, CM/DM, SPD, RNS, DCT, TLDCT/TRDCT) carry Quiet rows, so a readback with a clause spoken from one of them skips `ApplyQuietFlavor` and speaks the canonical or a Quiet row, whose wording carries the courtesy.

Clause builders render their own canonical text instead of reading a rule, so their rows live in `BuilderVariantSet`s (`PhraseologyRules.BuilderVariantSets`): the approach readbacks (clearance, straight-in clearance, join, expect; built by `ApproachCommandHandler` and carried on the `HandlerReadback`'s `Variants` / `Captures`, so only the final clause varies), the PTAC readback (by turn direction or fly heading and climb, descend or maintain; `ApproachCommandHandler.PtacVariants`, also dispatched from `PilotResponder.VariedBuilderClause`, so `SpokenCandidates` covers it), the altitude restriction ("maintain [VFR] at or above|at or below {alt}", by VFR and direction), the expedite (climb or descend with an altitude, bare climb or descent, ground taxi, runway exit) and the cross-fix restriction with no speed (at, at or above, at or below). The builder returns its canonical with its set, and `PilotResponder.VaryBuilderClause` calls `PhraseologyVerbalizer.VerbalizeBuilderClause`, which picks among the canonical and the band's rows as a rule's rows are picked and reports `OfferedQuietRows` the same way, so a quiet readback of these clauses takes no "alright, " / ", thanks" flavour.

A chained readback, two or more commands (a CAPP with a route or crossing before it included), is never chatty: `PilotResponder.IsChained` marks it, a quiet frequency speaks the normal-band words in every clause with no quiet flavour, and a busy one keeps its terse rows on every clause. A single command, conditioned or not, keeps its band.

A cross-fix restriction with a speed ("cross sunol at or above four thousand nine hundred at two five zero knots", Terminal "cross SUNOL at or above 4900 at 250 knots") and the military-route at-or-below stay canonical in every band; the speed follows the altitude for at, at or above and at or below alike.

`PhraseologyVerbalizer.VerbalizeClause` returns a `ClauseVerbalization` whose `OfferedQuietRows` says whether the Quiet pick offered at least one row beside the canonical after filtering; the skip follows that, so a readback whose Quiet rows were all filtered out (a compound, a later speed block) keeps the flavour. Three row kinds depend on the readback around them:

- **Speed change.** Quiet and Normal SPD rows tagged `SlowingOnly`, `SpeedingOnly` or `MaintainingOnly` say "slowing to / speeding up to N knots" when `CurrentIndicatedAirspeed` is more than 10 kt (`PilotVariant.SpeedChangeThresholdKnots`) above / below the assigned speed and "maintaining N knots" within 10 kt (AIM 4-4-12.c).

  They are candidates only for a speed with no modifier and no "until", in the readback's first block with no condition (`PilotResponder.SpeedChangeIsNow`); any other speed readback gets a null current speed and speaks no such row.
- **Bare "wilco".** Busy RNS, RPS and RFAS rows are `IsBareWilco` ("wilco" with at most the callsign), a candidate only when the command is the whole readback (a single, unconditioned command, `PilotResponder.IsSingleUnconditionedCommand`); never in a compound or an "until" form. DSR keeps its words (7110.65 5-7-4.a NOTE against 5-7-4.d).
- **Callsign inside the row.** A row may place the callsign itself (`{cs}`, `PilotVariant.PlacesCallsign`: "left heading two seven zero, {cs}, thanks"), again only in a whole single readback; the readback fills it with the same callsign form it would otherwise close with, and a multi-clause readback closes with the callsign once.

An implicit "cleared into/through the bravo" clause sits right before the readback's last callsign, and a trailing ", thanks" gives way to it.

Under `RMOB` for a Class B, a vector or direct into it grants nothing: `AppliedCompound.NotClearedIntoBravo` (found by `ImplicitBravoClearance.FindRemainOutsideConflict` in `ApplyPostDispatch`) replaces that command's clause with the "takes us into the bravo, we're not cleared" advisory, the other clauses reading back in order. The `RMOB` clause itself is `BuildRemainOutsideBravoClause`. See [airspace-database.md](airspace-database.md) "Solo Class B request and implicit clearance".

Two deterministic draws sit beside the band, derived on each call and never stored, so a replay or rewind reproduces them. `PilotTraits.For(callsign, rngSeed)` gives the pilot's `PilotTrait`: terse 25%, normal 50%, chatty 25%, from `DeterministicHash.Mix` over `Fnv1a("pilot-trait:{seed}:", callsign)`. `PilotTraits.EffectiveBand(band, trait)` is the band the pilot speaks at: terse one band busier, chatty one quieter, clamped to Quiet..Busy. `VariantPick.Index(callsign, canonicalBody, elapsedSecond, rngSeed, count)` picks among a phrase's variants for one pilot, one canonical body and one second. The spoken form reads both: the trait shifts the band the context carries (the speech-rate nudge still uses the raw band), and the pick chooses the quiet flavour (for a readback with no Quiet-row clause) and the variant row.

`SpokenFormDraws` holds the two spoken-form draws, each a `VariantPick.Index` pick. The abbreviated callsign: a readback's closing callsign, and the CT and FCA readbacks' callsign, is "november" plus the last three characters ("november three alpha bravo" for N123AB; `CallsignParser.ShortenedNNumberSpoken`, `PilotResponder.SpokenReadbackCallsign`, the heavy/super suffix kept) in terse 80%, normal 50% and chatty 15% of readbacks (body `"callsign-form"`). `CanShortenCallsign` gates it, from AIM 4-2-4.a.1 to a.3 and 7110.65 2-4-9: only for `N` + digit callsigns of at least five characters, only once the controller has acknowledged the pilot's contact (so never on the readback to the acknowledging transmission, including a compound with STBY/ROGER), only while the aircraft is still on the student's frequency, and not while another aircraft that is not shadow, completed or left has a callsign ending in the same two characters. Proactive calls, check-ins, requests and unable replies keep the full callsign, and the Class B clause stays before the callsign.

The grouped contact frequency: a spoken CT readback drops the leading 1 and pairs the digits ("twenty five thirty five" for 125.35; one decimal keeps "point": "twenty one point five") in 75% of readbacks at the pilot's effective Busy band, 15% at Normal, never at Quiet (`DrawGroupedContactFrequency`, `PhraseologyVerbalizer.FrequencyToWords(double, bool grouped)`). Only 110 to 199 MHz with a first decimal other than 0 groups, and the Terminal keeps "125.35". The no-frequency CT readback carries the heavy/super suffix like every other.

The quiet flavour (`PilotResponder.ApplyQuietFlavor`) is picked by `VariantPick.Index` over the canonical Terminal body, so a pilot's flavour does not change with the band's wording, and is never added where it could mislead, nor to a readback with a clause spoken from a rule that has Quiet rows (above). "alright, " is not added when the body says left or right, cleared, cancel, cross or crossing, follow, behind, bravo, option, line up and wait, touch and go, stop and go, low approach, go around, hold position, holding position, hold short or holding short, or names a runway with a side (28R). ", thanks" is not added to go around, cancel, hold position, holding position, or a LAHSO (land and hold short) clearance.

`AviationFloor.HoldsTemplate(canonicalPattern, CanonicalCommandType, PilotVariant, band)` is the value floor every `PilotVariants` row must pass. It is enforced at test time over every rule row (`PhraseologyRules_EveryVariant_HoldsTheFloor`) and every `BuilderVariantSet` row, not at speak time. It compares the variant with the rule's pattern by value: the same captures in the same order, and the same ordered keyword classes: heading, degrees, knots (knots and speed merge), mach, squawk, runway, left/right; climb/descend ("up to" and "down to" only as phrases, "speeding up" and "slowing down" carry no class); hold short, cross, expedite; the qualifiers at or above, at or below, at, cruise, VFR, except maintain, until; the verbs cleared, land, takeoff, line up and wait, go around, hold position, follow; and expect, not, via, when able, immediately, and the speed qualifiers or less, or greater, between, maximum, minimum. Only a Busy row may drop climb/descend (never swap it), and the word runway only on a runway clearance (takeoff, land, line up and wait, touch and go, stop and go, low approach, option, the approach clearances; never right after hold short or cross). An expedite row may also drop the direction word right after expedite in any band ("expediting" for "expedite climb"), never the verb before an altitude, and a row that drops "VFR" from a VFR canonical is refused. A group-form placeholder (`{alt:group}`, `{spd:group}`) counts as its plain capture (`alt`, `spd`), since both render from one value, and the floor refuses it outside the Busy band.

The floor also ties each speed-change verb to its tag (a tagged row sits on the speed rule outside Busy, says its own verb and "knots" right after the speed; an untagged row never says "slowing" or "speeding"), refuses any capture or keyword-class word after `{cs}` and a second `{cs}`, and allows a bare "wilco" only for RNS and RFAS in the Busy band (`WilcoTypes`).

`AviationFloor.Holds(string, string)` is the text floor, kept for clause builders that only produce strings: the variant carries the same ordered anchors as the canonical clause (digit-leading tokens including runway designators; the keywords heading, degrees, knots, mach, squawk and runway; left/right and climb/descend; hold short; cross) and the same ordered altitude unit words (flight level, thousand, hundred). Its summary lists what it does not enforce.

The invariants both floors serve, F1 to F14 with their cites, are in [pilot-phraseology.md](pilot-phraseology.md#variant-floor).

**Design rulings.** Variation exists because pilots hear how busy the frequency is: on a busy one they read back laconically, on a quiet one they are more relaxed. It is both per pilot (the trait) and per transmission (the pick).

The pick hashes the callsign, the canonical body and the sim second, so two identical readbacks a minute apart can differ while a replay speaks the same words. Each family's rows are ruled by `aviation-sim-expert` against the floor before they ship, and a family with no rows speaks its canonical in every band.

"Unable" replies never vary, so a refusal stays unmistakable. A busy shortcut that drops a meaning word is refused: a relative turn keeps "degrees" ("{deg} degrees left", never "{deg} left"), and the busy row of a route-less `TAXI` keeps "taxi".

**Rejected alternatives.** The ICAO shortening of a registration callsign (first letter plus last two, D-IACG to "Delta Charlie Golf") is not modelled: in US airspace 7110.65 2-4-9.b.3 forbids abbreviating a foreign aircraft that uses its foreign registration, so only the FAA N-number form above exists.

The 7110.65 2-4-20 rule that a pilot abbreviates its callsign only after the controller has is deliberately not modelled either; the abbreviation waits for the controller's acknowledgement of the pilot's contact instead (`SpokenFormDraws.CanShortenCallsign`).

## Dual-output builders (terminal vs TTS)

> **Wording, output forms, and routing-by-mode live in [`pilot-phraseology.md`](pilot-phraseology.md).** This section covers only what the queue/airtime plumbing needs.

Every builder returns a `PilotSpeechText` whose `Terminal` (compact, no callsign) and `Tts`
(spelled, ends with the spoken callsign) forms are built **independently** — never by regex-stripping
the TTS string. A third `RpoTerminal` form carries instructor-only diagnostics (the lead/target
callsign in traffic & follow calls). When a transmission lands in `PendingPilotTransmissions`, its
`PilotTransmission.Text` is the terminal form and `SpeechText` is the TTS form; the drain emits
`Text` to the SAY transcript and `SpeechText` to the voice broadcast. `PilotTransmission.RpoText` carries `RpoTerminal` when it differs from `Text`; the server sends the SAY line to the student's connection with `Text` and to every other connection with `RpoText`, and records `Text`.

`PilotResponder` has two student-position routers — `RouteRpoSayReadback`,
`RouteRpoTransmission` (two overloads) — that pick the channel from `(soloTrainingMode, rpoShowPilotSpeech, studentPositionType)`.
The full mode → channel matrix (and how `RpoTerminal` is resolved per branch) is in
[`pilot-phraseology.md`](pilot-phraseology.md#routing-the-forms-by-mode).

`PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting, text)` (`Pilot/PilotReportRouting.cs`) is the further router, for every sim-initiated report, which follows the pilot's tuning rather than the student's position: the not-clear and holding calls of `CrossingRunwayPhase`, `ClearRunwayPhase`, `HoldingInPositionPhase` and `FollowingPhase` (the follow's holding-short / not-clear call, lost-traffic call and no-route call), and the tower-cab Phases/Tower reports: the going-around call, LAHSO holding short, S-turns for spacing, approaching minimums without landing clearance, the short-final reminder (solo VFR pattern traffic keeps its delayed pilot speech), stopped on the runway after a rejected takeoff, the rejected-takeoff call, unable to hold short and unable to exit, and `DepartureProcedurePhase`'s unable-to-cross and leaving calls for the climb hold it flies at an obstacle departure's crossing fix. `PilotReportRouting.From(ctx)` (or `From(SimScenarioState)` for a tick with no phase context) carries `(SoloTrainingMode, RpoShowPilotSpeech, StudentPosition, Contacts)`. In solo training the report is spoken (`PendingPilotTransmissions`) when the pilot is not tuned away from the student (`AircraftState.IsTunedAwayFrom`) or is tuned to an AI-staffed position of the `PilotContactRoster`; tuned to any other position nobody in the room hears it, so it is only a terminal warning, which the instructor sees. An RPO room speaks it into `PendingPilotSpeech` with show-pilot-speech, else a warning. The ground-surface reports are converted too (clear of the runway, not clear, unable to exit with or without the back-taxi request, unable to hold short, holding short with traffic ahead, holding short for the follow traffic, the turn-about refusal), so a Ground student hears them; a pilot with no tuned position counts as on the student's frequency, and one tuned to a position the room does not staff (`Elsewhere` included) gets the terminal warning only. The approach, visual and pattern reports (n-mile final and at-fix, turning-leg and midfield-downwind, pattern crosses runway, lost sight of traffic, unable visual, S-turns, VFR-follow refusals, intercept refusal) route the same way, so a GND or CTR student hears a pilot with no tuned position.

Stored follow-up lines re-queued by `PilotRequestTracker` keep **both** forms on the pending
request — `PilotPendingRequest.LastPilotLine` (terminal) and `LastPilotLineTts` (spoken), both
snapshot-serialized — and re-queue through the `PilotSpeechText` overload, so a reminder reads
identically to the original call (issue #297). The one remaining string overload is
`QueueSoloPilotReadback`, used for notification-style SAY readbacks ("looking for the field");
it strips the bracketed callsign prefix for the terminal form and normalizes the TTS form.

## Position reports vs intent declarations

Towered-field pilots do not self-announce every pattern leg on entry. Two kinds of transmission with different triggers:

- **Position reports are no-clearance-driven.** Midfield-downwind and short-final calls fire from `OnTick`, gated on still being uncleared (`!HasLandingClearance`), so a pilot only "reminds tower" when a clearance is overdue. They never fire on phase entry.
- **Intent declarations are entry-driven.** Initial-contact statements ("request closed traffic", "ready for departure") fire from `OnStart` on first contact — they are not position reports and must happen up front, not after a delay.

Output channel follows the usual split: solo mode lands in `PendingNotifications` (gray pilot speech, AI voices the pilot); RPO mode lands in `PendingWarnings` (orange controller-facing nag) unless `RpoShowPilotSpeech` routes it to `PendingPilotSpeech`, a `List<PilotSpeechText>` whose drain broadcasts the written `TerminalForRpo` line as a green `PilotSpeech` terminal entry (terminal, speech bubble, terminal history). RPO has no TTS consumer: the client voices pilots only in solo (`MainViewModel.OnPilotTransmissionReceived` gates on `SessionSoloTrainingMode`), so the `Tts` form in `PendingPilotSpeech` is never spoken. Never delete the `PendingWarnings` text — it is the default fallback when pilot-speech mode is off.

## Who the pilot calls — `PilotContactRoster` (`Pilot/PilotContactRoster.cs`)

Pilot-initiated calls are addressed to whoever **answers** pilots this session, not to solo mode as such. The roster (`SimScenarioState.PilotContacts`, memoized on solo mode / student position / lowest worked level / the scenario's ATC positions / AI staffing version / ARTCC config, and handed to phases as `PhaseContext.PilotContacts`) is rebuilt when one of those changes.

It holds every AI-staffed position (`SimScenarioState.AiStaffedPositions`, published by the host that runs the controller AI, or by a replay from the recorded controller-AI configuration) plus the solo student.

The initial-contact sites resolve their addressee with `ResolveFor(aircraft, expectedPositionType, atAirportId, eligibility, checkEligibility)`:

| Site | Wants | At airport | SOP eligibility check |
|---|---|---|---|
| Initial call-up, ready to taxi (`InitialCallupCall.TryMake`, from `AtParkingPhase`, `HoldingAfterPushbackPhase`, `HoldingInPositionPhase`, `HoldingShortPhase`) | `GND`; an uncleared IFR departure from the airport asks the student for its clearance first: a student who works delivery there (`StudentWorksDeliveryAt`), else the student answering ground when nobody else covers delivery (`DeliveryCoveredByAnother`) | `PilotContactRoster.SurfaceAirportOf` (ground layout, else spawn airport) | yes (`CanInitiateWith`; `CanInitiateWithStudent` for the delivery student) |
| `HoldingShortPhase` ready for departure (on an AI Ground frequency with a Tower to send to, once sent or after 60 s at the bar) | `TWR` | `SurfaceAirportOf` | no (as before) |
| `LinedUpAndWaitingPhase` lined-up reminder | `TWR` | the departure runway's airport | no (as before) |
| `LinedUpAndWaitingPhase` release request (`RunwaySpawnCall.TryRequestRelease`) | the student's `APP` or `CTR` | the runway's airport | no |
| `FinalApproachPhase` spawn-on-final check-in | `TWR` | the runway's airport, else the approach clearance's | yes |
| `PatternEntryPhase` closed-traffic request | `TWR` | the pattern runway's airport | yes |
| `HoldingAfterExitPhase` / `HoldingInPositionPhase` / `HoldingAfterPushbackPhase` taxi-in call (`Pilot/TaxiInRequest.cs`) | `GND` | `SurfaceAirportOf` | no — a landed aircraft is the cab's already |

Resolution order: an AI position of the wanted type covering the aircraft first; else the student, when solo training is on and the student's worked range takes in the wanted type at the airport (`StudentAnswers`; with no range set the student answers every type).

Else, for a **ground** call only, an AI local position covering the airport — a tower working the cab alone works ground too, and is addressed by the generic word like a tower-only student; else null — nobody to call, so no call and no `PilotPendingRequest`, which is the pre-roster instructor-mode behavior.

Coverage for a **tower-cab** AI position (GND/TWR) is the airport the call is physically made at, never the filed destination — an OAK departure filed to SFO calls Oakland Ground even with AI SFO Ground staffed; radar-role AI positions match the destination/current/primary candidates (`PilotInitialContactEligibility.CandidateAirportIds`).

**The addressee is the position the pilot is tuned to.** Pilot reports, check-ins and readbacks go to the position the aircraft is tuned to (`AircraftState.TunedPosition`, see CONTEXT.md "Tuned position"), not to a hardcoded GND/TWR set, so a pilot handed to a radar or an AI position calls that position. The rule is the roster's design target; the sites in the table above still name their wanted type. Routing pilot reports by the tuned position is built for every sim-initiated report (`PilotResponder.RouteByTunedPosition`); the approach, visual and pattern reports route the same way. The tuning itself, and the not-heard refusal for a pilot tuned elsewhere, are built.

**A pilot waiting on an AI position's transfer stays quiet.** With no warning, `TickAirborneCheckIn` waits (`PilotProactive.IsWaitingOnAnAiPosition`) while the AI position the pilot is tuned to could still transfer it: an AI Tower's IFR departure inside the hand-to-departure rule's watch radius, or a departure an AI controller's `CT` moved to an AI radar position, inside the same radius.

**The airborne check-in keeps the SOP timing and holds for a pilot tuned elsewhere.** `PilotProactive.TickAirborneCheckIn` still waits for the facility SOP call-in timing (`PilotInitialContactEligibility.CanInitiateWithStudent`: a handoff initiated or no handoff necessary). A pilot tuned to its own track owner calls the student whenever that gate passes, and the call retunes it to the student.

A pilot tuned to an AI-staffed position (`PilotResponder.IsTunedToAiStaffedPosition`) still calls the student, unless it waits on that position's transfer.

A pilot tuned to a position that is neither the student's, an AI-staffed one nor its track owner (sent away by `FCA`, or a `CT` or `MON` to another unstaffed position) makes no check-in while no handoff to the student is pending (`IsHeldOffTheStudentsFrequency`). The instructor gets one warning, `check-in held, tuned to {callsign}: {check-in line}` (`tuned to another frequency` after `FCA` or an unresolved `CT`), latched by `AircraftState.AirborneCheckInHeldWarned`.

The check-in stays owed until the pilot is retuned to the student (accepting the handoff, or its contact), then it is made as usual. A pilot told to leave whose contact still waits (`AircraftState.IsToldToLeave`) makes no check-in and draws no warning, even with a handoff pending. Tests: `M102AirborneCheckInTests`.

Where the site asks for the SOP check, it applies to **every** candidate (`PilotInitialContactEligibility.CanInitiateWith(aircraft, position, type, ctx)`): an arrival still owned by approach with no handoff inbound does not call the tower whoever staffs it — the transferring controller hands the pilot over (7110.65 §2-1-17), the pilot never self-initiates with the next position.

An AI entry whose callsign is the student's own position is dropped while solo training is on (compare by callsign: tower-cab positions share a TCP). `PilotResponder.ResolveAnsweringCallName` picks the addressee's vNAS radio name only when its type matches the call — a tower-only student still gets "ground, ready to taxi" — exactly the old `StudentRadioName` rule.

**The positions the student works.** A solo student works its own position and every position type below it, down to `SimScenarioState.StudentLowestWorkedLevel` (CTR > APP > TWR > GND > DEL; `StudentWorkedRange`, kept on the roster as `PilotContactRoster.StudentRange`).

`StudentWorkedRange.Works(level, airport)` is true when the level is inside that span and no online scenario position of that level covers the airport: a scenario `atc` position with `AutoConnect` counts as online, and an online DEL, GND or TWR covers only its own airport while an online APP or CTR covers every airport. An AI-staffed position of the wanted type still answers first.

The lowest level is seeded when a solo scenario loads or a loaded one turns solo: the room's carried answer for the scenario, else the ARTCC sidecar's `studentLowestPosition`, else the student's own level ([scenario-loading-and-generation.md](scenario-loading-and-generation.md)).

A null level means no range: the student answers every call type, `StudentWorksDeliveryAt` falls back to the student's own `…_DEL` callsign at the airport, `StudentWorksTowerAt` to "the student's position type is not APP or CTR", and no tower is simulated.

**The silent simulated tower.** `PilotContactRoster.TowerIsSimulatedAt(airport)` is true when the airport has a tower (`ToweredAirports`, the ARTCC config's tower-cab rule), the student has a range that does not take in the tower there, and no AI-staffed tower covers the airport.

Then no tower-type call reaches the student (`ResolveFor` finds nobody for `TWR`, so the ready-for-departure call, the lined-up reminder, the final-approach check-in and the closed-traffic request are never made), and the simulation plays the tower without a word:

- **Departures** (`SimulationEngine.ProcessDueDepartures`, in `TickPrePhysics` right after `ProcessRunwaySpawnAutoTakeoffs`, solo rooms only). A ground departure the student transferred is cleared for takeoff (`AutoIssueTakeoffClearance`, scripted, terminal note "[Sim tower] Cleared for takeoff, runway 28R").

  It must be at its departure runway (holding short of it, lined up with its release, or standing on it after its pilot declined lined up), `SimulatedTowerCtoDelaySeconds` after the transfer, and `SimulatedTowerRunwayGuard.ReasonToWait` must find the runway clear. The delay is 5–20 s, an FNV-1a draw on the callsign salted `simulated-tower-cto:` (replay-safe).

  A departure the student never transferred holds, unless it refused a takeoff clearance it had: `AircraftGroundOps.RefusedTakeoff` (its `AtSeconds`) then stands in for the transfer (the earlier of the two when it has both) until a `TAXI`, `RTAXI` or `TAXIAUTO` ends it. It is then due at any bar of its departure runway, even one its route only crosses or it was told to hold short of.

  A pilot who declined his takeoff clearance lined up ("unable, traffic on the runway", [phases.md](phases.md) "Rejected takeoff") is cleared again where he stands on the runway (`RejectedTakeoff.AwaitsAnotherClearance`), transferred or not and released or not.

  His delay runs from that refusal, never from an earlier transfer or release. The guard counts him as lined up and waiting, so he and the departures behind him do not wait for each other. A pilot who gave up a roll is not cleared on the runway; the tower orders him off it (**Taxi-off after a rejected takeoff**, below).

  The tower's next clearance repeats the refused one's heading, circuit, exit and altitude; a refused clearance for another runway is not repeated, and the tower gives a plain one.

  A departure held for release is not cleared, and a released one is due by its release instead of a transfer ([hold-for-release.md](hold-for-release.md)).

**Clearance taken back.** `AircraftGroundOps.AwaitsWordAfterTakeBack` is set when `CTOC` (before the roll), a runway `HS` or `HOLD` takes back a line-up or takeoff clearance, held or waiting. While it is set in a solo room, no automatic clearance is due: not the transfer, the release or the repeat after a refusal, not a field with no tower (`ProcessDueDepartures`), and not the runway spawn's own (`TryAutoTakeoffAtCallPoint`).

A taxi, `LUAW`, takeoff clearance or `RES` ends it as it is carried out (`CommandDispatcher.EndTakeoffRefusal`), and so does leaving the ground. A later `REL` or `CT` does not. At the departure bar `RES` is accepted while it is set (`GroundCommandHandler.TryResumeAfterTakeBack`): it ends a `HOLD`, the pilot reads back the hold short and stays there.

  Released and transferred departures are judged in one pass, earlier release or transfer first, then callsign, so a clearance just given holds the next one.
- **Taxi-off after a rejected takeoff** (`SimulationEngine.ProcessTaxiBacks`, at the head of `ProcessDueDepartures`, solo rooms only). A pilot who peaked below 100 kt (`HotBrakesKts`) and still stands on the runway he gave up his takeoff on is ordered off it 30 s after he stopped (`TaxiBackReadySeconds`).

  The order waits for `TaxiBackPlanner.Plan` to find a way off and back, and for nobody to be on the runway between him and that exit or to move on the way off it; a lander on final is no reason. An exit with an aircraft standing on its way off is passed by for the next one. System lines: "[Sim tower] Taxi off at {taxiway}, contact ground" and "[Sim tower] Taxi off at {taxiway}, back to runway {runway}".

  He also waits for everyone cleared across his runway or onto it at a bar between him and that exit who has not entered yet (`ClearedRunwayEntry`), however far from the bar and whatever keeps it there. The tower coordinates the cancellation with a student on Ground: "[Sim tower] Cancel SWA300's crossing of runway 28R at E, traffic taxiing off the runway", or "[Sim tower] Cancel SWA300's clearance onto runway 28R at E, traffic taxiing off the runway" for one cleared to line up or take off.

  The line comes when he is otherwise ready, again every 120 s (`CancelRepeatSeconds`) while the clearance stands, and at once for a clearance given ahead of him while he taxies off.

  The student's `HS 28R` takes a crossing's clearance back, one given for later behind `WAIT`, `WAITD`, `BEHIND`, `AT` or in a queued block included (a crossing carried on a queued line-up or takeoff clearance too), as `HS 28R` or `CTOC` does a line-up or takeoff clearance not yet begun, and the order comes within the next second or two; no aircraft holds short by itself.

  `HS 28R@E` takes back a crossing at E alone. A crossing that belongs to a taxi not carried out yet may be at any bar on the aircraft's side, and so may a `CROSS 28R` or `RES CROSS 28R` that waits beside such a taxi, whichever was given first. He goes on waiting for it at the others.

  With AI Ground or nobody on Ground there is no line, and from 300 s after his stop (`StandsForGoodSeconds`) a cleared aircraft that stands still no longer counts.

  With somebody on Ground (the student or AI Ground) he leaves by that exit, changes to Ground once off the runway and asks for taxi back: `San Francisco Ground, clear of runway 28R at N, request taxi back to runway 28R.` (`PilotResponder.BuildTaxiBackRequest`, a `Taxi` request with no parking). Ground taxis him, and a student on Ground transfers him to the tower again. A released departure gets its release back.

  With nobody on Ground he taxis back by the planned route; once he is taxiing to the beginning of his runway the rejected takeoff becomes a `RefusedTakeoff`, so the tower clears him again at the bar with what his clearance said.

  He waits where he stopped, as before, after a peak of 100 kt or more, with no way off and back, or when the way back crosses a runway and nobody is on Ground.
- **The transfer** is `AircraftGroundOps.LeftStudentFrequencyAtSeconds`, stamped by `ContactCommandHandler` on the first `CT` or `MON` to a tower-type position, or `FCA`, given to an aircraft on the ground (scenario-scripted commands and a `CT` or `MON` to a ground position do not stamp it; a later transfer keeps the first stamp).
- **The runway guard** waits while anyone else is departing, landing, on, crossing, on short final to or fouling the same physical runway at either end, or an arrival to it is inside the controller-AI crossing gate's final gate.

  Another aircraft lining up at either end of the runway also holds it, as does one that has just taken, or is about to react to, a line-up or takeoff clearance for either end. A line-up clearance merely stored on a hold the aircraft cannot leave yet does not count.

  An aircraft standing at or behind a lined-up departure that waits for its clearance (the one being judged or another) holds no departure from that runway, cleared or not: lining up, lined up, holding in position, or in its takeoff and not yet moving. It holds nobody on a crossing or parallel runway either, unless it also stands on the departure's own pavement, as at the crossing itself. It holds once it rolls.

  "Behind" also covers one lining up from the same end without room to get ahead: the room is half of both wingspans, `GroundOutlineSweep.WingtipBufferFt` and the line-up turn radius (`RollStart.LineUpAdvanceFt`).

  So of two lined up from one end, the one ahead goes first; nose to nose, each is ahead of the other and both wait. Tail to tail, one taking off or cleared for takeoff from the other end holds, and one not cleared does not.

  An aircraft taxiing or crossing with a takeoff clearance stored for either end holds it once within 90 s of taxi of its departure bar (`StoredTakeoffReachSeconds`). When it would owe a wake interval behind the departure on the departure's own runway, the reach is that interval plus the time to the departure's liftoff (its line-up, if still to do, and its roll) plus 30 s, if that is more.

  One that cannot use the clearance does not count: held for release, with no route to a departure bar, short of a runway bar it is not cleared past, or behind a departure that waits for its own clearance. Behind here means bound for the same departure bar, bound for a start without room ahead of the lined-up one, giving way to it, or standing still for it, directly or through others. One still rolling along behind another is not stuck behind it.

  It also waits on a runway crossing it ahead of the departure's start (3-9-8): while traffic departing, landing or on it has not passed the intersection, while anyone is cleared for takeoff there (from the clearance on) or is on the way there with a stored takeoff clearance within the 90 s reach, or while an arrival to it is inside the final gate.

  An aircraft lining up or lined up there without a takeoff clearance does not count, nor does one whose pilot declined it lined up and still stands there, nor does a takeoff whose roll starts beyond the intersection. A departure that starts beyond the intersection waits for nothing on that runway.

  It waits as well for every aircraft of the kinds a pilot at the bar refuses a clearance for, whether or not that pilot would notice it (`DepartureBarRefusal.InTheWay`, below), giving the reason "{callsign} on final ({rwy})", "{callsign} coming the other way ({rwy})" or "{callsign} yet to leave the runway ({rwy})".

  It is checked every second and the reason is logged at debug level once per change.

  It waits too while a wake turbulence interval behind any earlier departure has not run, by the controller-AI takeoff gate's rules (`WakeOwed.Behind`, which applies `DepartureWake.BlockBehind` and `OppositeDirection.WakeBlockBy`; 7110.65 3-9-6, 3-9-7). That covers the same runway and parallels, in either direction.

  A departure is judged by the takeoff clearance it is about to get (`IntendedDeparture`), so parallels 2,500 ft or more apart whose paths do not cross owe nothing. A leader cleared for takeoff from the other end of a close parallel, about to make it and not yet rolling, holds it with no time. For a leader still on its way to its runway, holding short with nothing just taken or pending, or standing behind a lined-up departure that waits for its clearance, the takeoff to come is left out; the wake of a departure it already made still counts. Of several intervals, the reason names the one that ends last.

  The times come from the leader's `AircraftState.LastRunwayUse`: its start of takeoff roll, or its liftoff where the rule says so (no takeoff roll, as in a touch-and-go or go-around; an intersection start; offset thresholds on a close parallel; the opposite end).

  A go-around or low approach ended short of the threshold counts from the second it crosses it (`LastRunwayUse.ToCome` until then). A second takeoff replaces the record, and a rejected takeoff clears it; a turn away short of the threshold marks it broken off. None is owed behind a rejected takeoff or a broken-off use. Wake behind live traffic is not timed yet, nor is wake behind a departure from a crossing runway.
- **Arrivals** land without a clearance and are sent around when the runway is not clear: `SimScenarioState.IsAutoClearedToLandFor` is the room's auto-cleared-to-land toggle or a simulated tower at the assigned runway's airport, and `BuildPhaseContext` derives `PhaseContext.AutoClearedToLand` from it per aircraft (7110.65 3-10-3.a). A simulated tower obeys the "Automatic go-arounds" setting like any room: with Runway occupied off, its arrival cleared to land lands on an occupied runway.

  Takeoffs and landings at such an airport are the simulated tower's operations and `SoloTrainingEvaluator` does not score them.
- **After landing** the aircraft calls the student for taxi-in, below.

**Which spawns make the first call.** The scenario loader classifies every ground and runway spawn once, at load, into `AircraftGroundOps.InitialCallup` (an `InitialCallupPlan`, from `InitialCallupClassifier.Classify`); nothing else arms a call, so an aircraft that taxis to a stand, a warped or generated aircraft, one the instructor adds, or an airborne spawn keeps the default `None` and never calls.

The classifier parses each timed preset with `CommandParser.ParseCompound` (so `WAIT n TAXI …` and `RWY x …` count as taxis; a preset that does not parse is skipped with a warning) and decides, first match wins:

1. A runway spawn (`OnRunway`): a takeoff preset (`CTO`, `CTOPP`) → `None`; else a `SAY` preset → `RunwaySayOnly`; else `RunwayNoPreset` (see **Runway spawns** below).
2. An airport with no taxi graph (no layout, or one with no nodes, as the SJC, FAT and RNO maps are: they carry runway features only) → `None`; a `SAY` preset is still said, and the aircraft makes no call of its own.
3. A `TAXI`, `TAXIAUTO` or `ATXI` preset to a runway → `None`: a scripted taxi never calls while it runs, and at the runway the tower call takes over. A runway hold short counts as the destination when it is the route's last stop (no spot or parking destination, and no spot hold short listed after it), so `TAXI B HS 28L $5` is not a taxi to a runway.
4. A taxi preset to parking (a stand or helipad) → `None`.
5. A `FOLLOWG` preset → `None`: a scripted follow ends wherever its leader leads.
6. Any other taxi preset → `AfterTaxiArrival` when it names the stop the call is made at, kept as `AircraftGroundOps.PresetTaxiStop` (a `PresetTaxiStop`): its `$spot` destination, else a trailing spot hold short, else its first taxiway hold short, else, for a taxi with no destination, the last taxiway of its path. A taxi that names none of these → `None`.
7. A `PUSH` or `PUSHM` preset and no taxi → `AfterPush`.
8. Otherwise → `StandCall`.

A coordinate ground spawn is **on a taxiway** when the taxi edge `GroundSpawnSnap.Apply` found, measured from where the aircraft stood before the snap, is within 150 ft (`RampLaneReposition.CurrentLaneMaxFt`), names a movement-area taxiway, and no parking or helipad node and no straight ramp connector edge is nearer (`GroundSpawnSnap.SpawnTaxiwayAt`): a stand within a lane's width of a taxiway is at the stand.

The taxiway's name is kept as `AircraftGroundOps.SpawnTaxiway`; a parking spawn never has one.

**The ground calls.** Each call waits its own delay and then goes through `InitialCallupCall.TryMake`: the pacing rate must be above zero, someone must answer ground at the airport, and a pacing slot must be free (otherwise it retries next tick); the call queues the line, records a `Taxi` pending request and marks the decision processed (`InitialCallupDecisionProcessed`).

- **Stand call** (`StandCall`, `AtParkingPhase`): 5 s after the phase starts (`ReadyToTaxiDelaySeconds`), from the stand ("at gate F8", "at parking GA13"), else from the spawn taxiway ("on taxiway K"), else "at the ramp".

  A jet or turboprop on a `PushBack` stand (`ParkedStandDeparture.Of`) asks for a push instead (`InitialCallupCall.RequestsPushback`): "request pushback", recorded as a `Pushback` pending request. An uncleared IFR departure whose call goes to the student asks for its clearance first and requests the push 30 s after it is answered (below). The plan re-arms as `AfterPush` with the decision still open, so the after-push ready-to-taxi call follows the push.

  A piston, a helicopter and any aircraft on an `Either` or `TaxiOut` stand still call "ready to taxi". AI Ground answers the request with a recorded `PUSH`; a `TAXI` straight off the stand answers it too, and `AtParkingPhase.OnEnd` then drops the owed after-push call.
- **After-push call** (`AfterPush`): the crew's post-push setup delay — jet 90 s, turboprop 60 s, piston and helicopter 30 s (`InitialCallupCall.PostPushSetupDelaySeconds`) — from the start of `HoldingAfterPushbackPhase`, naming the spot the tow ended on ("at spot 5") or the stand it left ("pushed back from gate F8").

  A tow that ends on another stand calls from `AtParkingPhase` there after the same delay, as a stand call from the new stand; an after-push aircraft still at its spawn stand never calls.

  `GroundCommandHandler.InstallTugMove` runs `InitialCallupCall.BeforeTow` / `AfterTow` around every tug move: they record `AircraftGroundOps.PushedBackFrom` (kept through a further tow from the alley) and `PushEndSpot`, carry an uncalled after-push call over a further tow, and turn an uncalled stand call into an after-push call when a controller pushes the aircraft first.

  `PushedBackFrom` is cleared when the aircraft parks with no after-push call owed (`AtParkingPhase.OnStart`) and when it taxis off a stand it waited on, after any owed call is dropped (`TaxiingPhase.EndStandWait`); a tow that ends on a stand keeps it until the after-push call.
- **After-taxi-arrival call** (`AfterTaxiArrival`): 10–20 s (10 s plus an FNV-1a draw on the callsign, `InitialCallupCall.AfterTaxiArrivalDelaySeconds`, replay-safe) after the aircraft comes to rest at its recorded stop: in `HoldingInPositionPhase` at the spot ("at spot 9") or at the end of a route with no destination on the recorded taxiway ("on taxiway K"), or in `HoldingShortPhase` at the recorded taxiway bar ("holding short of C at T41W") or spot bar; never at a runway bar. A stop taken beyond the bar makes its beyond report and the call-up still comes after the same delay, worded from the taxiway it stopped on ("on taxiway C, with information A, VFR to …, ready to taxi"), never "holding short".

  A controller's TAXI that takes the aircraft elsewhere never triggers it. At that bar the usual "holding short of C at T41W" report is not made when the call can come (`InitialCallupCall.CanCall`: someone answers and the pacing rate is above zero), so the pilot does not say it twice and never sits at the bar with neither.

An aircraft that leaves uncalled loses its call: `AtParkingPhase.OnEnd` drops a stand call (and an after-push call owed on a stand a tow ended on) when the aircraft leaves the stand, and `HoldingAfterPushbackPhase.OnEnd` drops an after-push call when the aircraft leaves the post-push hold; a tug move restores the call it carries over (`AfterTow`, above). A dropped plan is `None` for good.

A call from a taxiway by an aircraft whose filed destination is the field it is at asks for parking instead — "ground, on taxiway K, with information A, request taxi to parking." (`PilotResponder.RequestsTaxiToParking`) — and records the `Taxi` request with a parking the pilot has in mind, picked as an arrival's is (`ArrivalParkingPicker`), so the taxi-in path (`AnswerTaxiInRule`, which applies in `AtParkingPhase` too) answers it; a layout with no parking records the plain request.

**An uncleared IFR departure asks the student for its clearance first.**

The rule is top-down coverage, as on VATSIM: a stand call-up for an IFR departure goes to the lowest position the student works, for the first request it needs. When the solo student works clearance delivery at the aircraft's airport (`PilotContactRoster.StudentWorksDeliveryAt`) and the SOP lets the aircraft call them (`PilotInitialContactEligibility.CanInitiateWithStudent`), the first call — at whichever point the plan reaches — goes to the student as a clearance request, even when an AI ground answers there.

`StudentWorksDeliveryAt` is true, with a range, when delivery is inside it and no online scenario DEL and no AI-staffed `…_DEL` covers the airport; with no range, when the student's own callsign is that airport's `…_DEL`. A GND student whose lowest position is DEL gets the request too, addressed by the student's own radio name ("Oakland Clearance" for an OAK_DEL student, "Oakland Ground" for an OAK_GND student covering delivery).

With the student's lowest position at GND, an IFR departure from the airport with no clearance yet calls the student on ground for the clearance first, then requests pushback or taxi once it is answered (`InitialCallupCall.AsksForItsClearanceFirst`). The pilot knows delivery is offline, so the request is addressed "ground" when the student has no radio name there. Both clearance-first branches ask only from the stand call (`InitialCallup` still `StandCall`): an aircraft a scenario preset or a controller already pushed back or taxied counts as cleared and makes its ordinary ground call.

It applies only when nothing else covers delivery (`PilotContactRoster.DeliveryCoveredByAnother`: an online scenario DEL or an AI-staffed `…_DEL`) and the student, not an AI position, answers ground: an AI ground never gets the request, since nothing would answer it and the aircraft would wait forever. A VFR departure's ordinary ground call is unchanged. An aircraft on a taxiway makes the request only at its departure airport, on both branches (`DepartsFrom`).

IFR: "Oakland Clearance, at gate F8, with information A, IFR to Los Angeles Airport." (the addressee is the student's own radio name, "Oakland Ground" for a GND student); VFR, delivery student only: "Oakland Clearance, at gate F8, with information A, VFR departure to the north, at 4500."

(a direction of flight, never the destination, and the filed cruise altitude, left out when none is filed).

The direction (`VfrDepartureDirection.Choose`) is a cardinal whose ±45° sector has no other airport within 10 NM of the field, picked per callsign by an FNV-1a draw among the clear ones, else the cardinal whose nearest airport is farthest; it is chosen at the first request and kept on `AircraftGroundOps.VfrDepartureDirection`, so a follow-up repeats it.

The request is recorded as a `Clearance` pending request, and no other call-up goes out while it is open. It closes the decision, so no ready-to-taxi call follows, unless the student also answers ground at the airport.

Then the decision stays open, and once the request is answered (`AircraftGroundOps.ClearanceObtainedAtSeconds`, stamped by `PilotRequestTracker` on the beacon code or the PDC) the ordinary ground call (ready to taxi, or the pushback request from a push-back stand) goes to the same student `InitialCallupCall.TaxiCallAfterClearanceSeconds` (30 s) later, never a second clearance request. An IFR ready-to-taxi call after a clearance leaves out the "IFR to …" clause the request already gave.

A beacon code (`SQ <code>`, `RANDSQ`, `SQVFR`) answers it through `PilotRequestTracker.ApplyControllerResponse`; a PDC sent by `TDLSS` answers it in `TdlsCommandHandler.HandleSend` (`PilotRequestTracker.SatisfyOpenRequest`, plus `SimulationWorld.AcknowledgeControllerResponse`); a `TDLSS` in a scenario's timed preset sends no PDC and answers nothing (the dispatcher reports it unapplied). No AI position answers a clearance request (`UnansweredPilotRequestRule`).

**Runway spawns.** `LinedUpAndWaitingPhase` decides at its lined-up call point what a runway spawn does (`RunwaySpawnCall.Decide`). A `RunwaySayOnly` spawn stays silent: its `SAY` preset is what it says.

Under a student who does not work the tower at the runway's airport (`PilotContactRoster.StudentWorksTowerAt`: with a range, the tower is outside it or an online scenario TWR covers the airport; with no range, the student's `StudentPositionType` is `APP` or `CTR`), a `RunwayNoPreset` spawn does not make the lined-up call to a tower nobody staffs.

In an RPO room nothing below departs on its own: a towered or VFR spawn holds lined up with no lined-up call and no "[Auto]" line, a spawn released through the spawn gate holds too (its release clock is never started in an RPO room), as does one released by `REL` (`ProcessDueDepartures` clears its release clock), and each leaves on the RPO's `CTO` or its timed preset. In solo training:

- **Towered field** (the loaded ARTCC config has a tower-cab facility — `Atct`, `AtctTracon` or `AtctRapcon` — for the runway's airport, `AiPositionResolver.IsTowered`, evaluated by the engine and passed in as `PhaseContext.IsRunwaySpawnFieldTowered`).

  After `LinedUpReadyDelaySeconds` (90 s) the engine clears it for takeoff (`SimulationEngine.ProcessRunwaySpawnAutoTakeoffs` → `AutoIssueTakeoffClearance`, terminal note "[Auto] Towered field — cleared for takeoff by the simulated tower"), scripted, so the airborne check-in follows.
- **Untowered field, VFR**: after the same 90 s it departs on its own, the same way ("[Auto] Untowered field — VFR departure on its own"). One who declines that clearance for traffic on the runway goes by itself again (**At a field with no tower**, under "Refused takeoff clearance at the departure bar").
- **Untowered field, IFR**: it never departs on its own.

  Under a student working a radar position (`StudentPositionType` `APP` or `CTR`), 5–10 s after lining up (5 s plus an FNV-1a draw on the callsign, `RunwaySpawnCall.ReleaseRequestDelaySeconds`) it asks the student for its release — "NorCal Approach, runway 25 at {airport's spoken name}, ready for departure, request release." (`RunwaySpawnCall.TryRequestRelease` → `PilotResponder.BuildReleaseRequest`).

  It holds for release (`Ground.HeldForRelease`, so it shows in the release rundown and `REL` finds it) and records a `Release` pending request.

  Under `HFR` the spawn is held at its runway's lineup hold-short bar instead of lined up (a `SAY`-only one makes no ready call there), and asks from the bar the same way ([hold-for-release.md](hold-for-release.md)). `REL` or `HFROFF` answers it, and the departure then takes off on the line-up-and-wait auto-clearance after the 5–20 s release jitter ([hold-for-release.md](hold-for-release.md)). The request is not the pilot's initial contact (it does not call `MarkInitialContact`), so the airborne check-in still follows the takeoff. With no ARTCC config loaded the field counts as untowered.

  Under a student working neither a radar position nor the tower there (GND or DEL), the spawn makes no call and waits lined up, silent, for its release as a `CTO` from whoever works the overlying approach or center (the student working it, or the RPO).
- A spawn released through the hold-for-release spawn gate (`Ground.ReleasedAtSpawnGate`) already has its release and never asks for one: at an untowered field an IFR one starts the released departure's clock as soon as it is lined up and departs after the release jitter; a towered or VFR one departs as above.

Under a student who works the tower there a `RunwayNoPreset` spawn makes the lined-up call ("tower, runway 28R, ready.") after 90 s, as every other runway spawn without a takeoff clearance does. `ProcessRunwaySpawnAutoTakeoffs` closes the decision of a `RunwayNoPreset` spawn whose student works the tower there, or that has left `LinedUpAndWaitingPhase`, so the towered check is never evaluated for it again.

The solo pacing slider shows when any loaded aircraft's plan is one of the paced ground plans (`StandCall`, `AfterPush`, `AfterTaxiArrival`; `ScenarioLoadResult.HasParkingSpawns` — a runway spawn's calls are not paced).

The client's pre-load hint, `ScenarioDifficultyHelper.HasParkingSpawns`, runs the classifier's preset rules (`InitialCallupClassifier.ClassifyPresets`) over each `Parking` spawn and each `Coordinates` / `FixOrFrd` spawn with no altitude and no speed in the scenario JSON; the server's post-load value stays authoritative.

**The taxi-in call.** `RunwayExitPhase.CompleteExit` arms `AircraftGroundOps.AwaitingTaxiInCall`; the idle phase the exit ends in makes the call three seconds after stopping — `Oakland Ground, clear of runway 28R at W, taxi to gate 29.` (`PilotResponder.BuildTaxiInRequest`, AIM 4-3-21.c) — naming the parking the pilot asks for.

An arrival pushed back before it asked calls from `HoldingAfterPushbackPhase` once the push is over, with no runway or exit to name: `Oakland Ground, clear of the runway, taxi to parking 29.`

The pick is `ArrivalParkingPicker`, and the flight plan's parking remark comes first (`FlightPlanParking`), in every room and whatever the operator's usual parking: the stand it names, or with only an area a free stand of that area that fits the type (any of the area's when none fits).

A remark stand that another aircraft holds, that no taxi route reaches or that `nonGateParking` lists is passed over, as is an area with no such stand to give.

Otherwise the pick is a draw: the operator's own ramp when the layout names one, a cargo apron or numbered gate for an airline, a non-gate spot for a registration; occupied, taxied-to and already-requested spots skipped, unless every name in the layout is taken, when the taken ones go back in; an FNV draw on the callsign, so replays agree.

A drawn stand that `TAXIAUTO @{stand}` would find no route to from the aircraft's position (`GroundCommandHandler.TaxiReachesStand`, other traffic ignored) leaves the pool and the pilot draws again. After five such draws, or with the pool empty, it names no stand and asks for "parking".

A stand asked for stays taken for other arrivals, `@GATE` areas and `@{prefix}*` destinations after the request is answered too, until that aircraft parks, leaves the ground or holds a taxi route to another stand or to a runway (`PilotRequestTracker.RequestedStandHeldBy`); a route to a taxiway or spot keeps it. A stand named in a taxi command still inside the pilot's reaction delay counts as taken, in place of the one asked for.

It records a Taxi `PilotPendingRequest` carrying `ParkingName`, follows up every 120 s like the parking call, and any taxi clearance closes it. Nobody answering ⇒ the call waits.

While a *separately* staffed Local answers at the airport, the pilot stays with the tower until sent to ground (AIM 4-3-14.c, 4-3-21.c): a `CT` or `MON` to a ground position or an `FCA` sets `AircraftGroundOps.ReleasedToGround`, which the call consumes; a combined cab (one answering position under both hats) needs no release.

A silently simulated tower is no separate Local: under a GND student the aircraft the simulated tower landed calls the student for taxi without any `CT`, `MON` or `FCA` first.

A pilot who gave up his takeoff and was ordered off the runway makes this call for taxi back to that runway instead of parking, and picks none (**Taxi-off after a rejected takeoff**, above).

**Non-gate names stay out of arrival picks.** The airport sidecar's `nonGateParking` lists the names in a layout that are not stands, and `ArrivalParkingPicker`'s layout `Pick` drops them before any pool is drawn: SMF's digit-led markers off the concourses (`1`–`4`, `30`–`32`, `40`–`43`), FLL's terminal markers (`1`–`4`), and layout placeholders such as SMF's `FAA`, `GA` and `TEXT`. Sidecar `parkingAreas` stands and `@GATE` are not filtered.

A general-aviation arrival whose pool is empty picks nothing and never falls back to an airline gate. The taxi-in call then names no spot — "…, clear of runway 17L at X, taxi to parking." — and the Taxi request is recorded with `PilotPendingRequest.TaxiIn` set and no `ParkingName`. A taxiway spawn's "request taxi to parking" call with no spot that fits does the same. `AnswerTaxiInRule` leaves such a request for the instructor, and an AI ground never answers it as a departure taxi.

**`HasMadeInitialContact` stays student-scoped; the AI latch is per position.** A call answered by an AI position adds only that position's id to `AircraftState.AiInitialContactPositionIds` (`PilotAnsweringPosition.MarkInitialContact` / `HasInitialContact`).
So a departure handled by AI Ground and AI Local still makes its airborne check-in with a student radar position — the same rule scripted clearances follow (`IsScenarioScripted`) — and an aircraft that called AI Oakland Ground still makes a fresh call to AI San Francisco Local on final at SFO (AIM 4-2-3.a.1: each new facility or controller is a new initial contact).
The radar-side proactive calls (`TickAirborneCheckIn`, `TickArrivalApproachRequest`, `TickAirspaceBoundaryRespect`) stay student-only until AI radar positions exist. `TickAirborneCheckIn` also makes no call for traffic the tower still works (`PilotProactive.IsTheTowersAirborneTraffic`, read from `AircraftState.TowerPlan`):

- Pattern traffic the tower keeps (`AfterRunway.Keep`), while it still flies the pattern (`TowerCabPhases.IsStillFlyingThePattern`: its current phase is arrival-side, or a pattern leg is still ahead; a final or option still ahead does not count, so a pilot cleared for the option far out calls). A vector or direct that takes it out of the pattern releases the call to the radar student.
- An arrival only while its current phase is on the tower's arrival side (`TowerCabPhases.IsArrivalSide`: final, landing, pattern, go-around, tower maneuvers on final). A pilot flying an approach far out still calls, and one whose on-final call an AI tower answered does not call approach from a three-mile final (AIM 5-4-3.a).
- A departure short of its transfer point (`HandToDepartureRule.IsPastTheTransferPoint`): a pattern exit until an instruction that ends the exit legs, or the exit's completion, moves the point past the runway end (a conditional command that fires on the exit legs leaves it), and a missed approach until past the landing threshold and 1/2 mile clear.
- With no tower plan, an aircraft in an arrival-side phase.

Any other departure, one in its initial climb included, checks in with departure (AIM 5-2-9).

`TickPendingRequests` (follow-ups) and the `PendingPilotTransmissions` drain gate (`SimulationEngine.DrainPilotTransmissionsInto`) key on `PilotContacts.AnyAnswering`.

Known v1 limitations (tracked in `docs/plans/MAIN.md`): pilots with no tuned position share the student's frequency, whichever position answers them, and the voiced speech rate follows that frequency's load for every line; first-by-position-id wins between two same-type AI positions at one airport (no LC1/LC2 split).
Pilots holding short self-switch to the tower without a `CT` (AIM 4-3-14.a-conformant on the pilot side).

One still tuned to an AI Ground position of the airport waits for its §2-1-17 transfer while there is a tower to send it to (`PhaseContext.TowersForGround`; with none it calls at once): it calls once sent to Tower, or after `HoldingShortPhase.ReadyCallOnGroundWaitSeconds` at the bar if it never is.

## Monitoring pilots (`MON`)

`ContactCommandHandler.HandleMonitor` is `CT`'s transfer for an aircraft on the ground, then `AircraftState.StartMonitoring` marks the position (`MonitoringUntilAddressed`; FAA 7110.65 §2-1-17.e). Its read-back is `PilotResponder.BuildMonitorReadback`, and read-backs are never withheld.

These ground call sites in the table above make their call through `MonitoringCall.Make`: the initial call-up, the hold-line ready-for-departure call, the lined-up call and the taxi-in request. While the mark stands, `PilotRequestTracker.TryQueueFollowUp` also holds an open request's follow-up. `Make` decides in this order:

- A call to the student on a position other than the monitored one is made aloud (the delivery clearance request of a pilot monitoring an AI ground). The student holding the monitored position, or answering its calls, is that position.
- Otherwise, when the answering or monitored position is AI-staffed, the call is made and its transmission dropped, so the pending request is recorded, counts as heard at once, and the AI still serves the aircraft.
- Otherwise it is withheld and `MonitorWithheldCallAtSeconds` records when it would first have been made. The hold-line and taxi-in calls are made once, `MonitoringCall.UnpromptedCallDelaySeconds` later, with the mark still set.

`CT`, `FCA` and a new `MON` clear or replace the mark, as does `AircraftState.EndGroundMonitoring` on leaving the ground (`GroundFrame.LiftIntoAirTaxi`, a helicopter's air taxi, keeps it).

`MonitoringCall.ClearWhenAddressed`, called for an accepted command, clears it when the issuer is the monitored position or the one answering for it. A human command with no issuing position counts as the student position's. An instructor action or a timing gate alone clears nothing, and a compound carrying a `MON` leaves the mark to the `MON`.

A call withheld under a mark that has cleared is made once no reaction-delayed instruction is pending. `HoldingShortPhase` retries its own each tick (`ReadyCallWithheld` in its snapshot, which also marks a call waiting on AI Ground's transfer). Tests: `MonitorCommandTests`, `MonitorSilenceTests`.

## Initial contact and scripted clearances

`AircraftState.HasMadeInitialContact` gates the proactive check-ins (`PilotProactive.TickAirborneCheckIn` and the parking/pattern call-ups) — once set, the pilot has already established two-way comms with the student and won't volunteer another check-in. It is set two ways:

- The pilot makes the call (the proactive paths set it on success).
- The **student** issues a clearance to a ground aircraft. `CommandDispatcher.DispatchCompound` sets it on any successful command to an on-ground aircraft (the pilot read back the clearance the student spoke). This deliberately suppresses a redundant post-takeoff check-in for a departure the student cleared during taxi.

  `PilotInitialContactEligibility.RegisterControllerContact` additionally marks the controller side (`HasControllerAcknowledgedInitialContact`) and, for aircraft the pilot could never call first (owned by another position, no handoff inbound), the pilot side too.

**Scenario-scripted clearances are not the student talking.**

A `CTO` preset (`DispatchSinglePreset` / `ProcessTimedPresets`) and, in solo rooms only, the automated-tower auto-CTO flow through the same `DispatchCompound`. The auto-CTO is the one on a hold-for-release release, for a runway spawn under a student who does not work the tower there, or from the silent simulated tower (`AutoIssueTakeoffClearance`, from `ProcessRunwaySpawnAutoTakeoffs` and `ProcessDueDepartures`).

Both pass `DispatchContext.IsScenarioScripted = true`, so they do **not** set `HasMadeInitialContact`.

A runway-spawn CTO-preset departure (or a released held departure) handed to a non-tower student via auto-track therefore still makes its airborne check-in. The flag rides through deferral on `DeferredDispatch.IsScenarioScripted` (so a preset `WAIT … ; CTO` firing on the ground stays scripted), and across a snapshot restore on a queued `CommandBlock.IsScenarioScripted` (so a preset queued behind a trigger and restored by a rewind still neither sets `HasMadeInitialContact` nor marks its speed controller-issued); live and reaction-delay deferrals default to non-scripted. Live and replayed *controller* commands pass `IsScenarioScripted = false` and keep the suppression.

## A student instruction to a pilot tuned elsewhere is not heard

In solo training, `ActionArms.TryRefuseNotOnFrequency` refuses a student instruction to a pilot tuned to another position (`AircraftState.IsTunedAwayFrom(StudentPosition)`): nothing applies, no readback or "unable" is queued, and the instructor gets the terminal warning `{callsign} is not on your frequency (on {position})` (`PilotRepeat.NotOnFrequencyMessage`; it ends at "frequency" when the pilot is tuned `TrackOwner.Elsewhere` or to a position with no callsign). The warning is queued with `EmitTerminal`, so it follows the command's echo whether the sim is paused or live. The refusal itself carries no message, so the host prints no error line. `AGAIN` to such a pilot answers with the same text.

The refusal covers a compound holding any command `CompoundPolicy.IsRadioInstruction` accepts: every instruction whose registry definition `ProducesPilotUnable`, plus CT/MON/FCA, ROGER/STBY, the SAY* queries, squawk and ident, CLBRV, RFIS, RTIS, SAFAL, CWT and CIFR. Exempt (`IsNeverARadioInstruction`): the verbatim `SAY`, RFISF/RTISF, `APT`, scope, track and strip entries, and sim controls. A student instruction never retunes the pilot; only the events in CONTEXT.md "Tuned position" do.

A `CT`, `MON` or `FCA` held by the reaction delay takes the pilot off the student's frequency at issue (`SimulationEngine.TuneOnHumanInstruction`), so the refusal applies while the delay runs. Such a pilot is told to leave (`AircraftState.IsToldToLeave`, read from `DeferredDispatch.MarkedToldToLeave` on the pending deferral, which is snapshotted): `PilotContactRoster.ResolveFor` answers nobody for it, the delivery student's stand call (`InitialCallupCall.DeliveryStudentAt`) is withheld and `TickAirborneCheckIn` returns early, so it makes no call-up or check-in that would bring it back.

When the marked deferral fires without retuning the pilot, its contact never happened: `SimulationEngine.DropUnusedToldToLeaveMark` puts the pilot back on the student's side, even with another contact still waiting. A frequency change that took effect stands whatever is refused after it, and a payload overtaken whole keeps the mark. Tests: `PerPositionFrequencyTests`, `MonitorSilenceTests`, `M102AirborneCheckInTests`.

Who the student is, is the host's call, not the sim's: yaat-server decides it once per issued command (`StudentIssuer`, CONTEXT.md "Student"), carries it on `ActionInput.IssuedByStudent` and records it on `RecordedCommand.IssuedByStudent`.

A replay reads the verdict back through `BakedDraws.IssuedByStudent` (`ArmContext.IssuedByStudent`) instead of deciding again, because the CRC sessions are gone; null (the room cannot tell, older recordings, the standalone engine, AI and scripted dispatch) is heard. With no CRC session at the student position nothing is refused.

Solo scoring reads the same verdict: a successful human command is recorded for the evaluator unless the verdict is false (solo-training-evaluation.md).

## "Unable" routing on rejected commands

`CommandResult` carries the rejected `CanonicalCommandType` (`RejectedCommandType`). `CommandDispatcher.WithRejectedCommand` stamps the type onto every failure path before it returns. `SimulationEngine.QueueSoloUnableIfNeeded` then checks `CommandRegistry.Get(rejectedType)?.ProducesPilotUnable` and, if true, queues the handler's own `CommandResult.PilotUnable` or else `PilotResponder.BuildUnable(aircraft, result.Message)`.

A refusal about YAAT's own command forms is never voiced: the RPO-only commands refused in solo (FOLLOWF, CVAF, RFISF, RTISF, CLANDF) a bare RFIS / RTIS, a FOLLOW without a traffic-in-sight report ("Traffic not in sight — issue RTIS first") and HPP or HFIX on an airplane ("requires a helicopter — use HPPL or HPPR" and its HFIXL / HFIXR counterpart) are built with `CommandDispatcher.OperatorGuidanceRefusal`, which sets `CommandResult.IsOperatorGuidance`, and `QueueSoloUnableIfNeeded` returns before queuing anything. The student sees the terminal error only; no pilot says "unable, CLANDF is RPO-only", and the next readback is not queued behind one. A new solo-only refusal that tells the student which command form to use goes through the same factory.

`ProducesPilotUnable` is set on each `CommandDefinition` and defaults from category:

- **True**: Heading, Altitude / Speed, Navigation, Tower, Pattern, Hold, Helicopter, Ground, Approach.
- **False**: global commands and other categories. Tracking, coordination, flight-plan, scenario, etc. don't get a pilot "unable" — those failures are controller-side problems.

`PatternEntry`-built definitions are explicitly `true` regardless of category (every pattern-entry verb is pilot-aviated). When adding a new command, accept the category default unless the command demonstrably is or isn't pilot-aviated.

## Refused takeoff clearance at the departure bar

`Phases/Tower/DepartureBarRefusal`: a pilot cleared for takeoff with traffic that blocks the runway or is coming toward it, and that it notices, says only "unable" and where the traffic is, and gives the clearance back (`DepartureClearanceHandler.RevertDepartureClearance`).

The queued readback of that clearance alone is dropped: a readback carries the number of the transmission that gave its clearance (`PilotTransmission.TakeoffClearanceTransmission`), which the aircraft notes for the clearance it holds (`AircraftGroundOps.TakeoffClearedInTransmission`, `LineUpClearedInTransmission` for a line-up).

A line-up or takeoff clearance taken back by `CTOC`, `HS` or `HOLD` drops its unsaid readback the same way (`AircraftState.WithdrawnTakeoffReadbacks`). A `CTOC` that cancels only line-up clearances short of the runway is read back "hold short of runway 28R, line up and wait cancelled".

Two sets of traffic count, and the nearest noticed aircraft of either gives the words (`BarTraffic.PilotWords`) and the reason the tower and the log use (`BarTraffic.Reason`):

- "Yet to leave" the runway ahead (`DepartureBarRefusal`): lining up, lined up or in a takeoff not yet rolling on that pavement, or standing still over it, and not one the departure lines up ahead of (`LineUpRoom`).
- Coming toward it or unable to get clear (`DepartureBarTraffic.KindOf`): on the ground, one taking off or landing that rolls toward the entry point from either end; any aircraft past the hold line taxiing along the runway, except one behind the entry moving away; one braking after a rejected takeoff; a stop-and-go ahead before its second roll; a rollout ahead that will hold short; and live traffic (no phases) moving along the runway toward the entry.
- In the air: an arrival within `OccupiedRunwayGoAround.DecisionWindowSeconds` of its threshold that has yet to pass; a departure or go-around that has neither passed nor left the centreline; and a helicopter low over the pavement that comes toward the entry, or ahead of it hovers, lands or goes along the runway.

Traffic on final and opposite-direction traffic in the air are always noticed; anything else is asked of `RunwayTrafficNotice.Notices` from the bar ([phases.md](phases.md) "Rejected takeoff"). The simulated tower's `InTheWay` is not filtered.

"traffic on final" is an airborne arrival, "opposite direction traffic" a departure or go-around in the air from the other end, and "traffic on the runway" everything else.

A leader rolling ahead, a landing rollout or touch-and-go ahead that moves away, and an aircraft crossing do not count. A line-up clearance is never refused, and the `AutoRejectTakeoffOnOccupiedRunway` setting has no part in it. Which traffic counts, when the pilot notices it, and from when, is a judgement of what a pilot would accept, not a published rule.

A clearance given at the bar is judged there. One stored for the taxi is judged when the bar comes within stopping distance and the aircraft can still stop (`TaxiingPhase`, and `CrossingRunwayPhase` for a bar just past a crossing), or where the taxi would use it if the aircraft already stands at the bar.

`AircraftGroundOps.RefusedTakeoff` records the refusal (`Phases/Tower/RefusedTakeoff`: its second, departure instruction and altitude). After a refusal at a crossing bar the aircraft departs from the runway it was taxiing to.

A clearance declined lined up, before the roll, is recorded there too (`RejectedTakeoff.Decline`); that pilot stands on the runway rather than holding short, and makes no ready call.

Afterwards, where somebody answers for the tower, the `Takeoff` request is open again (`PilotRequestTracker.ReopenTakeoff`), so the ready call follows 120 s later; one refused while taxiing makes the ordinary ready call at the bar.

In an RPO room `HoldingShortPhase` repeats "tower, holding short runway 28R, ready for departure." at its departure bar only, every 120 s from the refusal, until a `CTO`, `LUAW`, new taxi, `HOLD` or `CROSS` clears the record or somebody answers for the tower. The silent simulated tower clears it again in its turn.

**At a field with no tower** nobody clears a VFR departure again: in a solo room he goes by himself (`SimulationEngine.ProcessDueDepartures`, `IsDueToGoByItself`), at the bar or standing on the runway after declining lined up. He goes `SimulatedTowerCtoDelaySeconds` after the refusal at the earliest, once `SimulatedTowerRunwayGuard` finds the runway free, with the terminal note "[Auto] Untowered field — VFR departure on its own". One told to `HOLD` stays until `RES`.

`MayGoByItself` leaves out an IFR departure, one held for release or released, a field where the student works the tower, and a field that the room's own ARTCC config or `ToweredAirports` (every loaded config) gives a tower.

## Pending-request reminders

`AircraftState.PendingPilotRequest` (snapshot-serialized — schema v5) tracks one open pilot request per aircraft. `PilotRequestTracker`:

- `RecordRequest(kind, nowSeconds, line, context)` — fired by the originating site (e.g. `InitialCallupCall`'s ready-to-taxi or clearance request, `RunwaySpawnCall`'s release request, `FinalApproachPhase`'s arrival check-in, `PilotProactive.TryRequestBravoClearance`'s Class B request and `TickRemainOutsideBravoAsk`'s "any estimate on the bravo?" — see [airspace-database.md](airspace-database.md) "Solo Class B request and implicit clearance"). Takes the builder's `PilotSpeechText` and stores both forms (`LastPilotLine` / `LastPilotLineTts`).
- `ApplyControllerResponse(compound, nowSeconds)` — maps command type to `Satisfied` / `Denied` / `Superseded` / `Standby` per request kind. Reached from `SimulationEngine.ApplyPostDispatch` on the user-issued path, from `ApplyRecordedCommand` on replay, from `RecordingManager.ApplyRecordedCommand` on snapshot reconstruction, and directly from `AutoIssueTakeoffClearance` / `ProcessTimedPresets` for clearances the automated tower or the scenario script issues.
- `ReopenRefused` — a command that answers a request when accepted and is refused when its reaction delay ends reopens it (`DeferredDispatch.ClosedRequest`). Nothing is transmitted then: the pilot calls again on the normal follow-up, or the standby one if it was on standby.

An initial contact does not reopen, since the pilot has read an instruction back. A request an earlier delayed command has already answered stays closed when a later one is refused. A landing request closes without a word once the aircraft is on the ground, going around or cleared to land. A descent or approach request that had used its re-asks is voiced once more after reopening.

  It stays closed when something else has answered it since, when the part of the command applied ahead of the refusal answers it, when the pilot already holds the Class B clearance asked for, or when a newer request has replaced it.
- `ReopenTakeoff(aircraft, nowSeconds, line, context)` — opens the takeoff request again after the pilot refused the clearance that answered it, recording one if the pilot had made none. Nothing is said then.
- `SatisfyOpenRequest(aircraft, kind)` — answers the open request of one kind by an action that is not an aircraft command and so never passes `ApplyControllerResponse`: a release (`REL`, `HFROFF`, in `HeldReleaseService`) answers a `Release` request, a PDC sent by `TDLSS` (`TdlsCommandHandler.HandleSend`) a `Clearance` request. An open request of any other kind is left alone.
- `TryQueueFollowUp(nowSeconds)` — called from `PilotProactive.TickPendingRequests` each tick. Re-queues both stored forms (`LastPilotLine` + `LastPilotLineTts`) via the `PilotSpeechText` overload after 120 s normally, 150 s after `STBY`/`ROGER` (`AcknowledgePilotContactCommand`). The longer STBY/ROGER delay reflects that the controller has said to wait.

  An unanswered `Descent` or `Approach` request stops after two repeats (`PilotRequestTracker.MaxFollowUps`); every other kind keeps repeating, and `FurtherClearance` keeps its 300 s. A capped request no longer holds back the pilot's other calls. A capped `Descent` request asked in the 1,000 ft band re-opens once, when the aircraft is in the 2,000 ft band (below) and at least 120 s after its last repeat; one asked in the 2,000 ft band never re-opens. `AircraftState.DescentRequestCap` remembers the cap per aircraft until the next descent clearance, so another request replacing it does not reset it.

  `Taxi`, `Pushback`, `Takeoff`, `Clearance` and `Release` are surface-only kinds: an airborne aircraft closes them as `Superseded` instead of following up, so no one re-announces "holding short … ready for departure" from 3000 ft.

  A `Taxi`, `Pushback` or `Clearance` request is also closed as `Superseded` once the aircraft is in any phase but one where a pilot still waits for a taxi clearance (`AtParkingPhase`, `HoldingAfterPushbackPhase`, `HoldingAfterExitPhase`, `HoldingInPositionPhase`, or `HoldingShortPhase` at a bar that protects no runway), so an aircraft taxiing or following never repeats "at parking GA16 … ready to taxi" from the taxiway.

The request kinds: `Descent` (below), `FurtherClearance` (below), `Taxi`, `Pushback` (a jet or turboprop on a push-back stand asking for a push; mapped as Taxi is), `Takeoff`, `Landing`, `Approach`, `AirspaceEntry`, `Clearance` (an IFR or VFR departure's request to the lowest position the student works), `Release` (an untowered runway spawn's release request), `InitialContact` (below) and `GiveWayStopped` (below).

### Holding for stopped traffic (`GiveWayStopped`)

A pilot holding under a `GIVEWAY` for traffic that stands still says "holding for {traffic}, it appears stopped, request instructions" (`StoppedGiveWayRequest.Make`, called from `TaxiingPhase`). The call is an open request, repeated on the normal follow-up, or the standby one after `STBY`/`ROGER`.

`RES`, `TAXI`, `TAXIAUTO`, `HOLD`, `GIVEWAY` and `FOLLOWG` answer it. `StoppedGiveWayRequest.CloseWhenMoot` closes it as `Superseded` once the hold it is about is gone or the traffic moves on; in the second case he may call again under the same `GIVEWAY`.

### Unanswered VFR check-in ("how do you hear me?")

A solo VFR pilot's airborne check-in (`PilotProactive.TickAirborneCheckIn`) is recorded as a pending request by `PilotProactive.RecordVfrCheckIn`: a check-in that asked for a Class B transition is that Class B's `AirspaceEntry` request (wording in `BravoWording`, so the pilot does not ask again), any other is an `InitialContact` request for the facility called (`PilotRequestContext.Facility`; shown as `INITIALCONTACT` in the scope check-in tag and the RPO queue). Unanswered, `PilotRequestTracker` re-calls once after `InitialContactFollowUpDelaySeconds` (45 s), the short `PilotResponder.BuildInitialContactRecall` "{facility}, {callsign}, how do you hear me?" instead of the whole call; the next follow-up closes it silently. Any controller transmission to the aircraft answers it (`ResolveResponse` returns Satisfied for any command, `STBY` and `ROGER` included, which on other kinds only post a standby); a scripted timed preset does not (`PilotRequestTracker.ApplyScriptedResponse`). It does not block other calls: `PilotProactive.CanRequestBravoClearance` ignores an open `InitialContact` request, so a Class B request still goes out and replaces it, and "unable to hold" is unaffected.

Each maps controller commands to terminal states (e.g. `ClearedForTakeoffCommand` → Satisfied for Takeoff; `FollowGroundCommand`, like any taxi or push, → Satisfied for Taxi; `SquawkCommand` / `RandomSquawkCommand` / `SquawkVfrCommand` → Satisfied for Clearance; `ExpectApproachCommand` → Satisfied for Approach; `LineUpAndWaitCommand` → Superseded for Takeoff). A `Release` request is answered only through `SatisfyOpenRequest`.

### Approach request ("request approach assignment")

`PilotProactive.TickArrivalApproachRequest` has an arrival with no approach assignment ask for one (`PilotResponder.BuildArrivalApproachRequest`), recorded as an `Approach` pending request.

- **Has an assignment, so does not ask.** An approach clearance, active or held (`PilotProactive.HasApproachClearance`: a `CAPP` or `AT fix CAPP` deferred until the route reaches the connecting fix), or an `EAPP` the student or a controller AI gave. A held clearance a later instruction drops lets the pilot ask again, unless it was given an `EAPP`. The same check keeps a pilot holding either kind of clearance from asking for lower.
- **The `EAPP` stamp.** `Approach.Expected` is seeded from the scenario's `primaryApproach`, so it cannot tell whether a controller issued an `EAPP`: `PilotRequestTracker.StampExpectedApproach` records it in `AircraftState.ExpectedApproachAdvisedAtSeconds`, called for the accepted command of the student or a controller AI. The seeded approach and scripted presets never stamp, so an arrival whose only expected approach is the `primaryApproach` still asks. An `EAPP` followed by an `APT` in one compound does not count for the new destination.
- **What clears the stamp.** An `RWY` to a runway other than the expected approach's lets the pilot ask again (the expected approach itself is kept); an `RWY` to the same runway changes nothing. A change of destination airport clears it.
- **Answered by** an `EAPP` given after the pilot asked (Satisfied, no "standby" re-ask) or any approach clearance, including a queued `AT fix CAPP` that fires later. An `EAPP` given before the request does not answer it: an "unable visual, request vectors" request stays open and is re-asked every 120 s even when the arrival had an `EAPP` before its visual.

### Descent request ("request lower")

`PilotProactive.TickDescentRequest` (called from `SimulationEngine.TickPilotProactive` after `TickArrivalApproachRequest`) has an IFR arrival ask the radar student for lower: `PilotResponder.BuildDescentRequest`, queued through `QueueSoloPilotTransmission` and recorded as a `Descent` pending request.

- **Who asks.** An IFR arrival with a filed destination whose elevation is known (otherwise a warning is logged and it stays silent), level with no descent clearance, whose check-in the controller has acknowledged, and whose student is an approach or center position.

  No solo call in RPO mode (an RPO room gets [its own lines](#start-down-lines-in-an-rpo-room)), for VFR, after leaving the student's frequency, in a hold, with an approach or landing clearance, in a departure phase, while climbing or under a climb via, or with a GND/TWR student.
- **When.** The pilot plans a descent profile of field elevation + 300 ft per NM of remaining route distance, with a published STAR altitude ahead as a second, lower line and the 10 NM slow-down allowance kept. A STAR altitude "at or above" is no altitude to be down at and gives no line; "at", "at or below" and a window's upper altitude do.

  It first asks once 1,000 ft above that profile (the 1,000 ft band). After a descent clearance from the student or a controller AI, once the aircraft has checked in, it waits at least 180 s and asks again only 2,000 ft above the profile (the 2,000 ft band); scripted presets and earlier controllers' descents do not start that wait.
- **Not asked** within 10 NM straight-line of the destination, or at or below field + 3,000 ft; an open request closes there so the approach request takes over.
- **Answered by** `DM`, `DVIA`, a `CFIX` or a constrained direct-to that takes the aircraft down, `CM` or `EXP` with an altitude, a forced altitude, or any approach clearance. `CT`, `FC` and `HOLD` close it as superseded; any other instruction leaves it open, and `STBY` moves the re-ask to 150 s (else 120 s). It stops after two repeats and re-opens once as described under the follow-up rules above.
- **A `CFIX` silences the call only when it takes the aircraft down** (`PilotProactive.IsCrossingDown`): one "at or above", or at or above the present altitude, leaves the pilot free to ask. `PilotProactive.CrossesDown` judges the command the same way, a `DCTF` with altitudes included: one that does not take the aircraft down neither answers an open request nor starts the 180 s wait, and nor does one still waiting behind an `AT` or a reaction delay.
- **Moot** (`PilotProactive.ShouldNotAskForLower`, read by `PilotRequestTracker`'s moot check): once a descent is authorised or queued (`AT`/`LV`/`WAIT` or a reaction delay), the aircraft climbs, is handed off, holds, or is cleared for an approach or to land. It is closed without a re-ask. A stepped-down arrival asks again only once it is 2,000 ft above the profile and 180 s have passed since the descent clearance.

### Start-down lines in an RPO room

`PilotProactive.TickRpoDescentPrompt` (`Pilot/PilotProactive.RpoDescent.cs`, called from the RPO branch of `SimulationEngine.Tick.cs`) has an IFR arrival tell the RPO that it needs to start down, so that the RPO can ask the controller for lower. It uses the descent request's profile and its reasons not to ask (`ShouldNotAskForLower`), and needs no check-in and no radar student.

- **Approaching.** "request lower, approaching top of descent." comes when level flight at the present ground speed puts the aircraft on its profile within 60 s. It needs a route to measure along and no assigned heading.
- **Past.** "request lower, past top of descent." comes 1,000 ft above the profile, or 2,000 ft above it once the aircraft has been stepped down. It may come without the first line.
- **Once per descent.** The aircraft remembers what it said in `AircraftState.RpoDescentPrompt`, which snapshots carry. The lines start afresh when it is level at an assigned altitude 500 ft or more below where it said the last one.
- **No pending request.** Nothing is recorded as a `PilotPendingRequest`, so nothing is re-asked and the solo request's memory is not touched.
- **Channel.** `PilotResponder.BuildRpoDescentPrompt` through `RouteRpoTransmission`: an orange warning, or green pilot speech with `RpoShowPilotSpeech` on.
- **Setting.** `SimScenarioState.PilotsSayWhenToDescend`, the room's "Pilots say when they need to start down". Off for a room until the client that loads a scenario sends its default for the student's position (APP off, CTR on, any other off: `UserPreferences.GetPilotsSayWhenToDescend`), and off in a snapshot or recording without it ([snapshots-and-replay.md](snapshots-and-replay.md)).

### Request higher on a SID leg

`PilotProactive.TickRequestHigher` (from `SimulationEngine.TickPilotProactive`) has a SID departure that has levelled below its first VA, CA or FA leg's altitude ask the radar student (DEP, APP or CTR) for higher once: `PilotResponder.BuildRequestHigher`, queued through `QueueSoloPilotTransmission`. It is not a pending request, so it is never re-asked. Screen "level 3,000, heading 095 until 4,000, request higher." (VA) or "level 3,000, course 095 until 4,000, request higher." (CA, FA); spoken "{facility}, {callsign}, level three thousand, heading zero niner five until four thousand, request higher."

- **When.** Immediately on levelling under a PDC/TDLS hold (a SID initial altitude, or a PDC "climb via SID except maintain"); 60 s after levelling under the controller's own altitude (a maintain, a CTO climb-to, an in-flight climb via, a crossing that assigns one), and any accepted altitude command restarts that wait. `DepartureProcedurePhase.AltitudeInForceForCall` and `LevelledBelowAltitudeLegEnd` decide both; `ControllerLevelOffSeconds` holds the level-off time and `RequestHigherMade` the once-only flag, both on the phase snapshot.
- **Not asked** for an ODP or VCOA departure, when the altitude in force is the filed altitude, or when a crossing or leg ceiling levels the aircraft. A pilot tuned away from the student's frequency calls once back.

### Further-clearance request (clearance limit)

`PilotProactive.TickFurtherClearanceRequest` (from `SimulationEngine.TickPilotProactive`) has an IFR aircraft with no clearance beyond its destination ask the radar student what to do, under the same eligibility as the descent request (`IsDescentRequestEligible`), recorded as a `FurtherClearance` pending request. A pilot tuned away from the student's frequency (`AircraftState.IsTunedAwayFrom`), to an AI position included, says none of these. The five-minute call or holding report goes once it is retuned, and an open request stays open, its re-ask held until then.

- **1 to 5 minutes out** (`FlightPhysics.FurtherClearanceRequestMinutes`, at the present ground speed) on the route-exhausted direct, or on a route ending at the cleared destination where the aircraft will hold (`FlightPhysics.IsLastTargetTheClearanceLimit`): `PilotResponder.BuildFurtherClearanceRequest` names the time to the field, rounded to the nearest whole minute and never below one: "two minutes from {airport}, request further clearance." ("one minute from …" singular; terminal "2 min from {airport}, request further clearance."). Not repeated while the aircraft is still on the direct. Under 1 minute out there is no call, and the holding report on arrival carries the request.
- **On arrival**, once per hold: `BuildHoldingAtClearanceLimitReport`, "holding over {airport}, {altitude}.", and the request is recorded with `BuildHoldingFurtherClearanceRequest` ("holding over {airport}, {altitude}, request further clearance.") as its re-ask. An open request does not hold the report back.
- **Re-ask** every 300 s (`PilotRequestTracker.FurtherClearanceFollowUpDelaySeconds`) while holding, stating the altitude in force when it is said (after `DM 070`: "holding over {airport}, 7,000, request further clearance."). Nothing is repeated before the holding report. A VFR aircraft (after a cancel of IFR in the hold) never asks or re-asks; the hold continues until an instruction ends it.
- **Ends** as moot, without a re-ask, once a lateral clearance has taken the aircraft off both the direct and the hold (`PilotProactive.IsAwaitingFurtherClearance`): approach clearance, `APT` to a different airport (an `APT` naming the same one keeps the hold), `DCT`, a heading, a route, a new hold. An altitude- or speed-only instruction is obeyed and the request stays open. A contact or frequency change closes it as superseded.

## `ApplyPostDispatch` — one hook, two hosts

`ApplyPostDispatch(aircraft, compound, result, DispatchOrigin origin, PreDispatchCapture capture)` takes what `ActionArms.Aviation` captures **before** dispatching (`PreDispatchCapture.BeforeDispatch`): the solo Class B wait state (`ImplicitBravoClearance.CaptureWait`; the dispatch can replace the phase list the wait is read from), the read-backs already pending, the frequency the pilot was tuned to and the issuer verdict.

It takes who issued the command
(`Commands/DispatchOrigin.cs`; hosts derive it from the connection id — `AiConnectionId.Format(positionId)` =
`"AI:{positionId}"` — so recorded AI commands replay with the same origin). The pilot-voice side (request resolution,
frequency-gate release, read-back, "unable") runs whenever `PilotContacts.AnyAnswering`; two-way-comms registration
(`RegisterControllerContact`) and solo-evaluator scoring run only for a `Human` origin (the evaluator record also needs an issuer verdict other than false). The `ActionRouter`'s aviation arm
derives the origin from the connection id on every run kind — fresh or recorded — and passes `IsScenarioScripted` for an AI
origin; the server's reconstruction and tape playback go through the same router, so they apply the same split.

Everything that happens *after* a user-issued command dispatches lives in `SimulationEngine.ApplyPostDispatch(aircraft, compound, result, origin, capture)`: two-way-comms registration, `SoloTrainingEvaluator.RecordControllerCommand`, `PilotRequestTracker.ApplyControllerResponse`, `SimulationWorld.AcknowledgeControllerResponse`, `QueueSoloUnableIfNeeded` on failure, and the pilot read-back.

The router's aviation arm calls it after every dispatch it makes, so a replayed command produces the same read-back and frequency-gate state the live one did (the host decides whether to broadcast the transmission).

**One caller** — the `ActionRouter`'s aviation arm, on every run kind (`SimulationEngine.SendCommand`, `RoomEngine.SendCommandAsync`, replay and reconstruction all route through it). The server used to carry its own partial copy of this block; the pending-request resolution and the frequency-gate release were missing from it, so in the real app no pilot request was ever satisfied and departed aircraft re-announced "ready for departure" every 120 s forever (issue #307).

A Yaat.Sim test driving `SendCommand` cannot catch that, and neither can a recording replay — `yaat-server/tests/Yaat.Server.Tests/PilotRequestResponseServerParityTests.cs` drives the real `RoomEngine` path instead.

## Solo pacing rates

Two scenario knobs control pilot-AI cadence (persisted via `RecordedSettingChange` so replay round-trips):

- `SoloParkingInitialCallupRatePercent` (0–200) — interval = 20 s × 100 / rate. Setting to 0 suppresses the ground spawns' initial call-up (ready to taxi or clearance request) entirely; aircraft sit on `InitialCallupDecisionProcessed = false` until rate goes positive, and an aircraft at its preset taxi's bar makes the usual hold-short report instead (`InitialCallupCall.CanCall`). A runway spawn's release request is not paced.
- `SoloArrivalGeneratorRatePercent` (0–100) — multiplier on each generator's `IntervalTime`. Setting to 0 suspends generators; generators reschedule from now when rate goes positive.

`SimulationEngine.ApplySoloPacingRates(parking, arrival, rescheduleFromNow)` is the only setter. Live UI changes pass `rescheduleFromNow=true`; scenario-load and replay pass `false`. `ScenarioPacing.TryReserveParkingInitialCallupSlot` is the slot-allocator threaded into `PhaseContext.TryReserveSoloParkingInitialCallupSlot`; `InitialCallupCall.TryMake` consults it before queueing any initial call-up, wherever it is made.

## Client-side TTS (optional)

`PilotVoiceService` (in `Yaat.Client`) consumes `PilotTransmissionBroadcastDto` from the server. The service is unbounded-channel-backed and runs a single worker. `MainViewModel.OnPilotTransmissionReceived` enqueues only lines on the student's frequency.

- **Synthesizer.** `SherpaOnnxPilotVoiceSynthesizer` loads the Piper LibriTTS-R medium voice pack (904 speakers). The voice pack is downloaded by `PiperVoiceInstaller` from the sherpa-onnx GitHub release into `YaatPaths.Combine("voices", ...)` so Velopack upgrades don't wipe it.
- **Warm-up.** `MainViewModel.WarmPilotVoiceIfDue` loads the voice in the background through `PilotVoiceService.WarmAsync` when pilot voices are on, solo training is on (the preference or the session flag) and the pack is installed (`ShouldWarmPilotVoice`), so the first transmission does not wait on the load. It runs at boot, on Settings Apply or close, when the session's solo flag changes and when a speech benchmark run ends, and never during a run. A failed warm is logged and the first speak retries the load; a pack removed afterwards leaves the loaded voice in place until restart.
- **Phonemization.** sherpa-onnx 2.0 has no text frontend for Piper, so `EspeakPhonemizer` turns the text into IPA codepoints first (NuGet `com.github.csukuangfj.piper.phonemize`, espeak-ng, GPL-3.0-or-later) and synthesis gets them as `OfflineTtsGenerationConfig.PhonemeCodepoints`.

  The phonemizer reads the voice pack's own `espeak-ng-data`. espeak-ng is process-global, so one data directory serves the whole process. Synthesis that yields no speech throws (`EspeakPhonemizer.RequireSpeech`); without the phonemes, 2.0 renders silence and raises no error.
- **Speaker assignment.** `PilotVoiceAssigner` (yaat-server) maps `(scenarioRngSeed, callsign)` → speaker id 0–903 deterministically. Same callsign in the same scenario keeps the same voice.
- **Speaking rate.** `UserPreferences.PilotVoiceSpeechRate` (0.75–1.5 in 0.05 steps, default 1.1) is read with volume and radio FX when `MainViewModel.OnPilotTransmissionReceived` enqueues a transmission, and becomes the synthesis call's `OfflineTtsGenerationConfig.Speed`, which shortens phoneme durations without shifting pitch.

  `OnPilotTransmissionReceived` first multiplies the setting by the broadcast's `SpeechRateFactor` (`PilotSpeechRateNudge.Apply`): the server sets it from the frequency's load band when the line went on air, 1.1 when busy and 1.0 when normal or quiet, so pilots never speak slower than the setting.

  The product is clamped to the setting's 0.75–1.5 range, and a non-finite or non-positive factor counts as 1.0. The prewarm call and the model's `LengthScale` stay at 1.0. The rate is client playback only: the server's airtime serialization does not read it.
- **Radio FX.** `RadioAudioFx` applies a band-pass (1450 Hz, Q=0.9), highpass at 200 Hz, soft tanh saturation, and a 120 ms squelch tail. Toggle via `UserPreferences.PilotVoiceRadioFxEnabled`.
- **Output.** `PortAudioFloatPlayer` writes mono float32 to the default output device.

The pipeline is silent and harmless if Piper isn't installed — `IsAvailable` returns false and `Enqueue` no-ops. The terminal SAY lines still render either way.

- **Missing-voice warning.** Solo students only enter commands and are meant to hear pilots, so `MainViewModel.PilotVoiceWarning.cs` flags a solo session (in a room, scenario loaded, `SessionSoloTrainingMode`) whose pilot voice is off or unavailable (`!(PilotVoiceEnabled && IsAvailable)`): a persistent banner, plus a once-per-session modal on the first student resume (`ConfirmResumeAsync`, gating `TogglePauseAsync`, typed `UNPAUSE` and `TogglePlayback`).

  The session flag resets on a scenario load (`ApplyScenarioResult`, `OnScenarioLoaded`), a recording load (`ApplyRecordingResult`) and a room change, not on a reconnect's `ApplyRoomState`.

## Benchmarking TTS models

`Yaat.SpeechSandbox --tts-bench` compares small TTS models (size, cold load, first-audio latency, real-time factor) on the pilot readbacks the solo pipeline speaks, and builds a listening page with each model's clips. Run it before swapping or adding a pilot voice model; the flags, screen thresholds and exit codes are in the Speech Sandbox Tool table of [speech-recognition-pipeline.md](speech-recognition-pipeline.md).

The findings are in `docs/research/2026-10-24-tts-benchmark/report.md`, the listening page in `docs/plans/canvases/tts-benchmark/` (`README.md`), and `RECIPE.md` there rebuilds the clips and the review copy. The client and the sandbox both run sherpa-onnx 2.0.1; the bench phonemizes the Piper, Kitten and Matcha rows through `EspeakPhonemizer` with each model archive's `espeak-ng-data`, and ZipVoice tokenizes through its own lexicon.

## Pitfalls

- **Don't push solo-mode pilot speech to `PendingNotifications`.** Use `QueueSoloPilotTransmission` / `QueueSoloPilotReadback`. Pre-queue paths bypass airtime serialization and can step on awaited readbacks.
- **Don't regex-strip the TTS form to recover the terminal form.** Builders that want different terminal/TTS output should return `PilotSpeechText` directly.
- **Wire new sim-control toggles through `RecordedSettingChange`.** `SimulationEngine.ApplySettingChange` must handle the new key, and the UI emitter must record one. Otherwise the bundle replays with stale values. The pacing rates, `RpoShowPilotSpeech` and `PilotsSayWhenToDescend` are the live examples.
- **`PilotPendingRequest.LastPilotLine` is replayed verbatim.** When the follow-up fires, the original line is re-queued — including any transient airport/runway IDs. Don't bake user-mutable identifiers into the line if they could change.
- **Two `ResolveAltitudeGoal` implementations.** `FlightPhysics.UpdateAltitude` uses `AltitudeSnapFt` hysteresis; `AirspaceDatabase.ProjectAltitude` doesn't (projection wants raw trajectory). Both are correct for their use cases — keep them in sync if you change the floor/ceiling resolution rules.

## File map

One entry per file, grouped by project.

### Yaat.Client (`src/Yaat.Client/`)

Paths are relative to `src/Yaat.Client/`.

```
Services/
  EspeakPhonemizer.cs           # Public static: text → IPA phoneme codepoints through piper-phonemize (espeak-ng, process-global, one data dir per process) for sherpa-onnx 2.0's PhonemeCodepoints; RequireSpeech throws on silent synthesis. Used by PilotVoiceService and the sandbox TTS paths.
  PilotVoicePack.cs             # Shared Piper voice-pack discovery/validation for installer and sherpa-onnx playback.
  PiperVoiceInstaller.cs        # Settings-driven Piper voice-pack downloader/extractor into YaatPaths app data.
  PilotVoiceService.cs          # Off-by-default solo-training pilot voice queue. Consumes PilotTransmissionBroadcastDto FIFO; synthesizes with sherpa-onnx/Piper, applies NAudio.Dsp radio FX, plays through PortAudio. WarmAsync loads the voice ahead of the first transmission (logged, never thrown; MainViewModel.WarmPilotVoiceIfDue decides when).
  SoundCueService.cs            # The SAY and WRN terminal sound cues, played through PortAudio. A SAY or PilotSpeech entry cues unless the pilot voice speaks it (SoundCueRules.IsSpokenAloud: voice speaking, volume above 0 and the entry Voiced); in a solo session a line off the student's frequency plays no cue (SoundCueRules.IsHeard); see docs/client-settings-and-menus.md.
```

### Yaat.Sim (`src/Yaat.Sim/`)

Paths are relative to `src/Yaat.Sim/`.

```
# Pilot/ — solo-training pilot AI (deterministic readbacks). Phraseology/forms reference: docs/pilot-phraseology.mdPilot/FrequencyActivityMeter.cs # Rolling 60-second record of pilot and controller transmissions as `FrequencyTransmission(Start, Duration)` intervals; DeadAirShare(elapsed) is the share of the window nobody occupied (overlaps count once) and gives the `FrequencyLoadBand`: Quiet at 70% or more, Normal from 35%, Busy below; its intervals are snapshotted.
Pilot/FrequencyState.cs        # One position's frequency queue (SimulationWorld.Frequencies). Serializes solo pilot SAY/audio transmissions, gives awaited command readbacks priority over proactive calls, and garbles and re-queues two calls keyed together when collisions are on (DequeueReady). AnswerRecalls applies the controller's say again or stand by to blocked calls, StandByCaller holds one stood-by pilot. HasPendingFrom(callsign) and RemoveRepeatsFrom(callsign) serve the say-again drain.
Pilot/PilotTransmission.cs     # Record: Callsign, Text, SpeechText, SourceKind, Kind, plus IsRepeat (a re-queued copy of the aircraft's last line, which does not replace it), LoadBand (the frequency's band when it went on air, set at dequeue) and CanonicalAirtimeSeconds (the airtime of the canonical spoken text, the duration the meter records), EarliestKeySeconds (set on a re-call), IsGarbled (set on a dequeued line that collided) and FrequencyKey (the frequency it is spoken on). Transient typed side queue for solo-training SAY/audio broadcasts.
Pilot/PilotTransmissionLines.cs # The terminal forms of a garbled line, shared by every host: BlockedStudentLine ("(blocked)"), MarkGarbled and GarbledRpoLine.
Pilot/AircraftLastPilotTransmission.cs # The latest line an aircraft spoke (Text, SpeechText, Kind, SourceKind, CanonicalAirtimeSeconds, AtSeconds), `AircraftState.LastPilotTransmission`, written at dequeue by `SimulationWorld.RecordLastPilotTransmission`; snapshot-serialized.
Pilot/PilotSpeechRate.cs       # Static LoadFactor(FrequencyLoadBand): the factor the client multiplies its Speech Speed by, 1.1 for Busy and 1.0 for Normal and Quiet.
Pilot/PilotPendingRequest.cs   # Snapshot-serialized pending pilot request model for solo-training follow-up reminders; Unheard marks a request whose line went out garbled; AwaitingAir and HeardAtSeconds say when a controller has heard it (IsHeardBy).
Pilot/ImplicitBravoClearance.cs # Solo only: decides whether a heading/DCT/pattern entry/approach clearance implies a Class B clearance (waiting pilot, 120/300 s level ray, airport inside a Bravo); CaptureWait runs before dispatch (ActionArms.Aviation), TryGrant in ApplyPostDispatch grants the Class B clearance (per Class B, AircraftState.GrantBravoClearance) and the readback clause; GrantExplicit / ResolveCleared serve CLBRV; ApplyRemainOutside / ResolveRemainOutside / FindRemainOutsideConflict serve RMOB. See docs/airspace-database.md.
Pilot/BravoCap.cs              # Record: the solo pilot's own cap beneath a Class B shelf while a phase runs (area, shelf volume id, cap ft MSL, prior ceiling and target altitude); `AircraftState.BravoCap` owns it and alone writes the ceiling for it. See docs/airspace-database.md "In-phase Class B cap".
Pilot/BravoCapScope.cs         # Static: who the cap applies to (airborne VFR, any running phase but a military route, aerial refuelling or the boundary hold; a surface-area departure is treated as cleared), the shelf it sits under (FindCappingVolume, ShelvesAlongTrack), the controller assignment it cannot let the pilot fly (ConflictingAssignment) and why it ends (ReleaseReason).
Pilot/BravoPathPredictor.cs    # Static: the path a running pattern or approach phase will fly (arcs at the turn rate, fly-by lead, vertical to the planned leg altitude), its first Class B entry (Predict, FirstEntry), the resume prediction a hold's self-release judges (PredictResume, KeepsClearOf, TurnMarginNm). See docs/airspace-database.md "Path lookahead and self-release".
Pilot/PilotRequestTracker.cs   # Records pilot-originated requests, applies controller responses (TAXI/TAXIAUTO/PUSH/FOLLOWG… satisfy a Taxi request, a beacon code a Clearance request), SatisfyOpenRequest for answers that are not aircraft commands (REL/HFROFF → Release, TDLSS → Clearance), and schedules normal/standby follow-up reminders.
Pilot/MonitoringCall.cs        # The calls a pilot withholds after a MON and what clears the mark (Make, ClearWhenAddressed; MonitorAddress is who an instruction came from); see Monitoring pilots
Pilot/TaxiInRequest.cs         # The arrival's call to ground after the runway exit (AIM 4-3-21.c): "clear of runway 28R at W, taxi to gate 29" from the post-exit idle phases, recorded as a Taxi request with the pilot's parking; after a rejected takeoff, the request for taxi back to the runway instead
Pilot/StoppedGiveWayRequest.cs # The request of a pilot holding under a GIVEWAY for stopped traffic: Make (the call and the GiveWayStopped request), AnswerOf (the commands that answer it), CloseWhenMoot
Pilot/GroundRequestPhases.cs   # IsWaitingForTaxi: the ground phases in which an open Taxi, Pushback or Clearance request still stands
Pilot/InitialCallupCall.cs     # The solo initial call-up shared by AtParkingPhase, HoldingAfterPushbackPhase, HoldingInPositionPhase and HoldingShortPhase: TryMake (pacing rate, answering GND, pacing slot → "ready to taxi" + Taxi request; an uncleared IFR departure instead asks the student for its clearance first (a student who works delivery there, else the student answering ground when nobody else covers delivery; a clearance request + Clearance request), and the ordinary ground call or pushback request follows to the same student 30 s after the clearance when it answers ground too), CanCall, the post-push and after-taxi-arrival delays, BeforeTow/AfterTow (call-up bookkeeping around a tug move)
Pilot/ReadyToTaxiLocation.cs   # Where a ready-to-taxi or clearance-request call is made from (Ramp / Stand / Spot / Taxiway / PushedBackFrom / HoldingShort); ForStandCall picks stand, spawn taxiway, else ramp
Pilot/RunwaySpawnCall.cs       # Runway-spawn rules at the lined-up call point (LinedUpCall / Silent / ReleaseRequest) for a student who does not work the tower there (only a radar student is asked for the IFR release; a GND or DEL student's spawn waits for a CTO); TryRequestRelease (IFR at an untowered field, 5–10 s after lining up: holds for release + Release request); IsAtAutoTakeoffPoint for SimulationEngine.ProcessRunwaySpawnAutoTakeoffs
Pilot/VfrDepartureDirection.cs # The cardinal a VFR departure names to a delivery student: a ±45° sector with no other airport within 10 NM, picked per callsign (DeterministicHash), else the one whose nearest airport is farthest
Pilot/ArrivalParkingPicker.cs  # The parking an arriving pilot asks for: the flight-plan remarks' stand or area when it can be had, else a draw over the operator's own ramp / cargo apron / numbered gate / non-gate spot by callsign, taken and unreachable stands skipped, an FNV-1a draw (replay-safe; `Choose` is the bare draw `@GATE` uses to pick a stand in a remark's parking area; `PrefixPool` is the pool of a `@{prefix}*` taxi destination, the stands starting with the prefix less `nonGateParking`; `AreaPool`, `PickFree` and `PickFreeStandInArea` are the free-stand pick `GroundCommandHandler.ResolveRemarkArea` and `TaxiingPhase.CompleteRoute` share)
Pilot/PilotContactRoster.cs    # Who answers pilot calls: AI-staffed positions (student stand-ins) + the solo student; ResolveFor(aircraft, GND|TWR, atAirportId, eligibility, checkEligibility) picks the addressee (tower-cab AI positions match the physical airport only; every candidate obeys the SOP transfer rules; ground calls fall back to an AI tower working alone); PilotAnsweringPosition.MarkInitialContact keeps HasMadeInitialContact student-scoped, tunes the pilot to the AI position called (to the student's side when it shares the student's callsign) and latches AI contact per position id; the student answers only the call types its StudentWorkedRange takes in (StudentWorksDeliveryAt, TowerIsSimulatedAt)
Pilot/StudentWorkedRange.cs    # AtcPositionLevel (DEL<GND<TWR<APP<CTR, numbers persisted in snapshots) + StudentWorkedRange: the solo student's own level down to SimScenarioState.StudentLowestWorkedLevel, less the AutoConnect scenario positions' types where they cover; null level = the student answers every type
Pilot/PilotReportRouting.cs    # Record `PilotReportRouting(SoloTrainingMode, RpoShowPilotSpeech, StudentPosition, Contacts)` + `From(PhaseContext)`: what `PilotResponder.RouteByTunedPosition` needs to route a sim-initiated report by the position the pilot is tuned to
Pilot/PilotProactive.cs        # Static: TickAirborneCheckIn(AircraftState, SimScenarioState, airportLookup) — fires once-per-aircraft when first ticked airborne in solo mode; skipped while the tower still works the aircraft (IsTheTowersAirborneTraffic: kept pattern traffic, an arrival in an arrival-side phase, a departure short of its transfer point) and while it waits on an AI position's transfer (IsWaitingOnAnAiPosition).
                               # TickArrivalApproachRequest asks an arrival for an approach; TickDescentRequest has an IFR arrival ask the radar student for lower once above its descent profile (a `Descent` pending request).
                               # Idempotent via HasMadeInitialContact. Called from SimulationEngine.TickPostPhysics. Also inserts solo-training VFR Class B/C boundary holds from FAA AIS airspace data, keeps the in-phase Class B cap (TickBravoCap) and its once-per-command unable call, and ticks pending-request reminders.
Pilot/PilotProactive.RpoDescent.cs # Partial: TickRpoDescentPrompt — the two start-down lines of an IFR arrival in an RPO room; also UpperBoundBelow / IsCrossingDown, which the solo request shares, and PilotResponder.BuildRpoDescentPrompt
Pilot/RpoDescentPrompt.cs      # Record: what an aircraft has said of those lines (last line, its altitude, whether stepped down since), on AircraftState and its snapshot
Pilot/PilotRepeat.cs           # Static: the controller's say again (AGAIN / AGAIN CS). PickUnaddressedTarget picks the pilot for the unaddressed AGAINU (awaiting a response, else the last to transmit, ties to the lower callsign). HandleSayAgain sets AircraftState.PendingRepeat or PendingRepeatCallsignOnly (solo only; refused once the aircraft has left the student's frequency); BuildPendingRepeat is the IsRepeat line SimulationWorld.MaterializePendingRepeats queues once the pilot's own line is gone (the stored last transmission, the callsign alone, or "I didn't say anything"); IsSayAgainOnly lets SimulationEngine.Commands skip the answering and student bookkeeping.
Pilot/PilotPersonality.cs      # Enum controlling readback variation. Verbatim emits textbook form; Varied enables activity-aware solo-training shortcuts.
Pilot/PilotSpeechContext.cs    # Record struct (Personality, Band, RngSeed, ElapsedSecond, ShortenCallsign, GroupContactFrequency, CurrentIndicatedAirspeed) every PilotResponder.BuildReadback* takes; Canonical = Verbatim, Normal, seed 0, second 0, full callsign, digit frequency, no current speed. Built by SimulationEngine.PilotSpeechContextFor (CurrentIndicatedAirspeed from aircraft.IndicatedAirspeed).
Pilot/PilotTrait.cs            # PilotTrait enum (Terse/Normal/Chatty) and PilotTraits: For(callsign, rngSeed) draws 25/50/25 per pilot, EffectiveBand(band, trait) shifts terse one band busier, chatty one quieter. Derived, never stored.
Pilot/AviationFloor.cs         # Static: HoldsTemplate(canonicalPattern, type, PilotVariant, band), the value floor every PhraseologyRule variant row passes (same ordered captures and keyword classes; enforced at test time over every rule row; it also ties speed-change verbs to their tags, bounds `{cs}`, and allows a bare "wilco" only for RNS/RFAS at Busy; VFR is a keyword class, and an expedite row may drop only the direction word after "expedite"; also enforced over every BuilderVariantSet row), and Holds(canonical, variant), the text floor for clause builders that only produce strings; its summary lists what it does not enforce.
```
