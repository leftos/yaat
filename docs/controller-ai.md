# Controller AI

The controller AI (`src/Yaat.ControllerAi/` and `src/Yaat.Sim/ControllerAi/`) staffs positions the room leaves open: identity, the position resolver, staffing and jurisdiction, the anomaly ledger, the service and its sinks, and the ground brain with its taxi and crossing rules, pacing and runway-in-use resolver, the coordination bus between AI positions, the Local brain with its crossing approvals and departure transfer, and the Tower's takeoff and landing gates.

An AI position issues only what a student on it could say or enter at the scope: every command sink asks `StudentSpeech` before it dispatches.

Its design and open work are in [plans/controller-ai/README.md](plans/controller-ai/README.md). Its files are mapped in the parts below; its task rows are in [architecture/controller-ai.md](architecture/controller-ai.md) and the layers in [architecture.md](architecture.md).

## Running in a room

A room runs the AI only when its host sets `RoomEngine.MayRunControllerAi` (yaat-server): a headless room does, and so do the rooms of a local server whose `Yaat:ControllerAi` setting allows it ([plans/controller-ai/09-live-attach.md](plans/controller-ai/09-live-attach.md)).

Before each live second `RoomEngine.EnsureControllerAi` builds the service from `SimScenarioState.ControllerAi`, with one brain per position from `PositionBrains.BrainFor`, and publishes the staffing (`SimulationEngine.PublishAiStaffing`), so pilots find the AI's positions in the first second, before it has ticked. A live room that may not run the AI turns its configuration off, as a recorded setting change.

`RoomAiStaffing` leaves a position out while the solo student or a CRC client holds it. When the position comes back, its brain starts with no memory. In a room that is not solo, it also answers that a person works an unstaffed tower (`IAiStaffing.PersonWorksUnstaffedTower`, from the constructor argument `roomWorksTower`), so AI Ground there asks Tower for crossings and hands departures to it. The soak runner passes false. `RoomEngine.DispatchPendingAiCommandsAsync` sends the queued commands after each second, and leaving a playback resets the whole service.

## What the controller says and why

Under each command an AI position gives, the terminal shows what it says (kind `ControllerSay`, a SAY line with initials AI) and why (kind `Why`, the command's `AiIntent.Rationale`), all with one timestamp, for a refused command too. A command with no words shows its reason alone. Only a room that runs the AI has these lines, and a solo room shows them to the student too.

`RoomEngine.DispatchPendingAiCommandsAsync` asks `TransmissionWords.For` before it dispatches, since the dispatch changes what the words are read from; the wording is [pilot-phraseology.md](pilot-phraseology.md) (The controller's words). A standby's reason travels in `AiCommandRequest.StandbyWords`, from `AiRuleScope.TryStandBy` or from `AiRuleScope.SendAnswer` with an `Instruction.Standby`.

`AircraftState.AiSpokenToByPositionIds` remembers which AI positions have spoken to an aircraft, so only a first transmission names the position. It is snapshotted, and a position's `CT` takes its id out again.

## What counts as a wait

An aircraft waits for another when it yields to it by itself, holds after an order to give way, or has a deferred order that waits for it now (`DeferredDispatch.AircraftWaitedFor`):

- a command behind it (`BEHIND`): that aircraft;
- a command in the pilot's reaction delay: what the block that applies when the delay ends names, the first after the leading contact and squawk blocks. A `BEHIND` condition on that block counts; a `GIVEWAY` in it counts when the block has no condition; no later block counts;
- a command behind a `WAIT` or a distance: nothing of it until it fires.

A conditional taxi AI Ground has just issued (`GIVEWAY`, `BEHIND`) counts too, before the command shows the order.

Orders in the command queue are not read.

The ground conflict detector also records whom it stopped an aircraft for (`AircraftGroundOps.WaitBlockersLastPass`), which can be the only sign of a wait: one stopped behind a taxier that the detector itself stopped gets no yield target.

The picture and the wait graph count that record for an aircraft that does not roll and has no yield target and no hold (`PictureBuilder.UnlabelledWaitsOf`): the picture says it is held up by each of them and knows no time when it drives on. The crossing check and the soak runner's circles count the record of any aircraft.

The picture the core decides from, the wait graph (`GroundWaitGraph.Reach`), the soak runner's circles of waits (`GroundStandstill`) and the crossing check (`GroundWaitChain.WaitsOn`) all read these from what each aircraft carries; none of them is stored apart. The crossing check counts a deferred order only while the aircraft stands still.

## Problems the AI notices

The brains and the service record problems in the scenario's anomaly log (`SimScenarioState.AiAnomalies`). In a hosted room, `RoomEngine.ReportAiAnomaliesAsync` empties it after each sim-second and shows each newly opened one in the words of `AiAnomalyReport`: a warning line in the terminal (initials AI), `{position callsign}: {phrase}: {detail}`, and a timeline bookmark, `AI {position callsign}: {phrase}`. A `ForgottenHold` gets the bookmark alone, since the simulation has said its line already.

A problem that closes and reopens within one sim-second gives no new line. A conflict alert's note adds the pair, a stalled departure queue's the runway end, a failed rule's the rule name and a knowledge conflict's the airport. No bookmark is added when one with the same note and aircraft lies within 600 sim-seconds; the line still shows. The soak runner reads the log itself and never calls this method.

A rule that throws costs that tick its AI commands, the brains their memory and the coordination bus its requests and approvals; the runway-in-use choice stays. `AiControllerService.Tick` sends none of the commands, opens `RuleFailed` for the rule, resets every brain, clears the bus and rethrows. A brain names the rule it is running in `AiTickContext.CurrentRule`. The hosted loop catches what `AiControllerService.IsRuleFault` recognizes, logs it and goes on with the room.

## Parts

- [controller-ai/core.md](controller-ai/core.md): the core, how `Yaat.Sim` hosts it, and the files of `src/Yaat.ControllerAi/`.
- [controller-ai/host.md](controller-ai/host.md): the files of `src/Yaat.Sim/ControllerAi/` itself and its `Host/`.
- [controller-ai/rules-and-gates.md](controller-ai/rules-and-gates.md): the files of its `Rules/`, `Brains/`, `Gates/` and `Knowledge/`.
