# 15 — Shared core: `src/Yaat.ControllerAi`

Part of [Controller AI + Soak Harness](README.md). The controller AI decides from a plain picture of the traffic and answers with structured instructions, in a C# project that references nothing of Yaat.Sim. Yaat.Sim fills the picture, answers two services, words the instructions and carries them out. airport-life can do the same.

Terms: the **core** is `Yaat.ControllerAi`. The **host** is whatever runs it: Yaat.Sim, or airport-life. A **row** is one record of the picture.

## Rulings this rests on

- The core is its own project from the start, and the compiler enforces the border.
- The core goes first: a new AI rule waits until the part it touches has moved.
- The AI says only what a student controller could say. The instruction types have no shortcut kind, so this holds by construction. `StudentSpeech` stays in both sinks as the second check.
- airport-life adapts the controller once it is robust.

## 1. What moves and what stays

The dividing question is: would a different game's controller need this decision? If yes, it moves. Reading yaat's world and watching for sim defects stay. Words go to a project of their own, [16 — Shared words](16-shared-words.md).

| Current file | Goes to | Note |
|---|---|---|
| `AiPacing`, `AiAircraftMemo`, `Brains/AircraftMemos`, `Rules/IDecisionRule` | Core | Become `Desk` and `AircraftMemory` |
| `Brains/GroundBrain`, `Brains/LocalBrain` | Core, last | They conduct from Yaat.Sim until their rules have moved. Built: Local's conductor (`Rules/LocalConductor`); `LocalBrain` runs the watchdogs, calls it, and words and sends what it returns |
| `GroundRequestQueue`, `GroundReservations` (with `GroundWaitGraph`), `AiCoordinationBus` | Core | Built: the wait graph (`Waits/WaitGraph`; Yaat.Sim keeps `GroundWaitGraph` as a shell that reads each aircraft's yields), the reservations (`Waits/Reservations`, with `GroundReservations` as its shell) and the bus, as `CrossingLedger` (`AiCoordinationBus` stays as its shell) |
| `TaxiRouteConflicts`, `Rules/TaxiChooser`, `ReservedTaxiHold`, `AnswerTaxiOutRule`, `AnswerTaxiInRule`, `HandToLocalRule`, `TaxiRouteProgress` | Core | Built: hand-to-Local and the reading of the next bar (Yaat.Sim keeps `HandToLocalRule` and `TaxiRouteProgress` as shells), the route conflicts (`Routes/RouteConflicts`; `TaxiRouteConflicts` puts its answers by aircraft and is read by tests only) the choice of taxi (`Rules/TaxiChoice`; `TaxiChooser` is its shell) and the two taxi rules with their reserved hold (`Rules/AnswerTaxiOut`, `Rules/AnswerTaxiIn`, `Rules/ReservedHold`; Yaat.Sim keeps `AnswerTaxiOutRule`, `AnswerTaxiInRule` and `ReservedTaxiHold` as shells) |
| `Rules/CabStaffing` | Stays | It reads the position catalog. The picture carries its answer as `FieldPicture.TowerPosition` |
| `Rules/PushOffStandRule` | Core | Target grading becomes the push check service. Built: the choice among targets (Yaat.Sim keeps the holds, the re-check and the rest of the rule until step 9) |
| `Rules/RunwayCrossingRule`, `ApproveCrossingRule`, `RunwayClaims`, `RunwayCrossingGate` | Core | Phase reading becomes `RunwayUser` rows. Built (Yaat.Sim keeps all four as shells) |
| `Gates/GateResult`, `TakeoffGate`, `ArrivalSpacing`, `DepartureSpacing`, `DepartureWake`, `LeadDeparture`, `OppositeDirection`, the constants of `GateTiming` | Core | Built: the takeoff gate's decision with every rule it holds (Yaat.Sim keeps `TakeoffGate` as a shell) and the constants, now `TakeoffTiming`. `DepartureSpacing`, `LeadDeparture` and `OppositeDirection` stay in Yaat.Sim as the code that fills leader rows |
| `Gates/GateTraffic`, `ArrivalTraffic`, `LanderClear`, `RollStart`, `RunwaySurface`, `RunwayClearance`, `DepartureTurn`, the performance half of `GateTiming` | Stay | They become the code that fills runway rows |
| `Rules/HandToDepartureRule` | Split | The decision moves, with the 10 NM watch radius and the 2,500 ft military minimum. The half-mile transfer-point geometry stays in the host, because `PilotProactive` calls it |
| `TaxiInstruction` | Stays | Becomes the route service |
| `GroundTrafficSaid`, `StudentSpeech`, `AiCommands`, `EngineAiCommandSink` | Stay | Wording and dispatch |
| `PositionJurisdiction`, `AiTickContext`, `AiControllerService`, `IAiStaffing` | Stay | The host side of the tick |
| `ControlRole`, `AiPositionConfig`, `AiPositionResolver`, `ControllerAiConfig`, `ToweredAirports`, `Rules/DeparturePosition` | Stay | vNAS identity |
| `RunwayInUse`, `Knowledge/*` | Stay | The core asks for the answer (`ITaxiAnswerHost.DepartureRunwayOf`) |
| `AiAnomaly`, `ObserverBrain`, `StuckAircraftRule`, `UnansweredPilotRequestRule`, `HandoffUnacceptedRule`, `ConflictAlertInAiJurisdictionRule`, `GroundWaitChain` | Stay | They watch the sim. The core reports findings, and the host keeps the ledger |

New host code goes in `src/Yaat.Sim/ControllerAi/Host/`, one file per kind of row, so parallel steps do not share a file.

**Rejected: moving jurisdiction.** It reads some fifteen phase types and track ownership, and airport-life has one controller per field. The picture says who is responsible for each aircraft.

**Rejected: moving runway in use and facility knowledge.** `ImpliedActiveRunways` shares them, they read navdata and weather, and in airport-life the player decides the runway.

**Rejected: moving the watchdogs.** They report sim defects, and airport-life has its own.

## 2. The shared small pieces

| Piece | Decision | Rejected |
|---|---|---|
| Position, geometry | New `FieldPoint` in a flat frame per field, in feet, and a small `FieldMath` | Moving `LatLon` and `GeoMath` down: they are used across Yaat.Sim, yaat-server and the clients, and `GeoMath.cs` feeds the precompute source hash |
| Direction | `FieldDirection`, a unit vector the host makes | Degrees: comparing them with positions needs sine and arctangent |
| Random numbers | None carried. Every draw is a pure function of seed, controller, and count or key | Moving or copying `SerializableRandom`: a consumed stream is state to save, and airport-life bans it |
| FNV-1a think time | Duplicate the ten lines | Calling `FinalApproachSpeedVariety` |
| Wake and runway categories | The core owns the enums, the wake interval table and the same-runway distance minima, all public. Yaat.Sim's `RunwayDepartureSeparation` and `SameRunwaySeparation` delegate to them | Two copies of a 7110.65 table |
| Type-to-category lookup | Stays in the host | It is aircraft data |
| Runway names, airport ids | Plain strings the host has normalised. The core compares them ordinally | Moving `RunwayIdentifier` |

**No platform trigonometry in the core.** Sine, arctangent, power and logarithm can differ in the last bit between machines, and airport-life bans them. The core uses arithmetic, `Math.Sqrt`, `Abs`, `Min`, `Max` and rounding.

`BannedSymbols.txt` with `Microsoft.CodeAnalysis.BannedApiAnalyzers` enforces this, and also bans the clock, `Stopwatch`, `Random` and `Guid.NewGuid`.

**Feet, not metres.** The regulation's distances are in feet, and so are the AI's constants. airport-life converts once, when it fills the picture.

**The jitter draw needs a real mixer.** FNV-1a of a text ending in a counter gives neighbouring values for neighbouring counts. Use the SplitMix64 finaliser over seed, FNV-64 of the controller id, and the transmission count. Rule names feed the think-time hash, so they never change.

## 3. The picture

- The host builds it once per tick, before any controller decides. Until `AiControllerService` builds that shared picture, `HandToDepartureRule` builds one for each active Local position, and the Ground brain's rule scope builds one on the first use in a tick (`AiRuleScope.Picture`).

  The shared one comes with step 2 or 3, whichever edits `AiControllerService`. `RunwayCrossingGate.IsClear` likewise builds a `RunwayPicture` of its one runway for each crossing it asks about, and `TakeoffGate.Evaluate` a `TakeoffQuestion` for the departure it judges.
- Lists are sorted as noted. Null means unknown or never. There is no infinity and no NaN.
- `...AtSeconds` is an instant on the host's clock. `...Seconds` is a duration from now.
- The number in a comment is the migration step that adds the property with its first reader. A property without a reader is not added.

```csharp
namespace Yaat.ControllerAi.Picture;

public readonly record struct FieldPoint(double EastFt, double NorthFt);
public readonly record struct FieldDirection(double East, double North);   // unit length

public sealed record TrafficPicture
{
    public required double NowSeconds { get; init; }                           // 1
    public required double ReactionSeconds { get; init; }                      // 3  longest delay from instruction to pilot acting
    public required IReadOnlyList<AircraftPicture> Aircraft { get; init; }     // 1  by Id, ordinal
    public required IReadOnlyList<PositionPicture> Positions { get; init; }    // 1  by Id, ordinal
    public required IReadOnlyList<FieldPicture> Fields { get; init; }          // 4  by Id, ordinal
}

[Flags] public enum CabRoles { None = 0, Ground = 1, Local = 2 }
public enum StaffedBy { Nobody, Ai, Human }
public sealed record PositionPicture(
    string Id, CabRoles Roles, StaffedBy By, IReadOnlyList<string> FieldIds,
    bool FrequencyBusy);                                                       // 3  somebody else is talking

public sealed record AircraftPicture
{
    public required string Id { get; init; }                                   // 1
    public required AircraftKind Kind { get; init; }                           // 1
    public required DepartureOut? Departing { get; init; }                     // 1  null unless an airborne departure the AI works, see below
    public required string? FieldId { get; init; }                             // 4
    public required string? ResponsiblePositionId { get; init; }               // 4
    public required Place Place { get; init; }                                 // 4
    public required FieldRoute? Route { get; init; }                           // 4  the one it drives, whole, with how much of it is driven
    public required int RouteNumber { get; init; }                             // 5  the assigned route's; changes with every new one, 0 = none
    public required IReadOnlyList<HeldUp> HeldUpBy { get; init; }              // 5  by (By, Cause)
    public required IReadOnlyList<PendingOrder> Told { get; init; }            // 5  issued, not done; in issue order
    public required PilotAsk? Ask { get; init; }                               // 6  open; null when it asks for nothing
    public required PushUnderWay? Push { get; init; }                          // 9
    public required FieldPoint? Position { get; init; }                        // 5  null in the air, or with no map of the field
    public required FieldDirection? Facing { get; init; }                      // 5  null when Position is
    public required bool? OnMovementArea { get; init; }                         // 5
    public required bool UsingRunway { get; init; }                            // 5  to land, roll out, line up or take off
    public required bool HeldForRelease { get; init; }                         // 11
    public Lazy<MapNode?> NearestNode { get; init; }                           // 7  looked up when first read; null in the air or with no map
    public bool TailInsideRunway { get; init; }                                // 7  still inside a runway's hold lines
    public bool StoppedOnRunwayExit { get; init; }                             // 7  an arrival stopped on its exit, or held just past it
}
public sealed record MapNode(int Number, FieldPoint Point);                    // 7

public sealed record AircraftKind(
    bool IsIfr, bool IsHelicopter, bool IsMilitaryTurbine,                     // 1
    double LengthFt, double WingspanFt, double TaxiSpeedKts,                   // 5
    WakeCategory Wake, RunwayCategory Category, bool IsSuperOrHeavy);          // 12

public sealed record DepartureOut(
    string FieldId, string RunwayEnd, double ClearOfRunwayNm, bool AtTransferPoint,
    double HeightAboveRunwayFt, string? NextPosition, string? NextPositionWhy, bool AlreadyWithNext);

public enum PlaceKind
{
    Stand, Pushing, HoldingAfterPush, Taxiing, Following, HoldingInPosition, HoldingShort,
    CrossingRunway, OnRunwayExit, OnRunway, Airborne, Other,
}
public sealed record Place(PlaceKind Kind, HoldBar? Bar);                      // 4  a bar exactly when HoldingShort
// Each with its first reader: GroundSpeedKts (a size, never negative, a push included), Stand, Taxiway.

public enum AskKind { TaxiOut, TaxiIn }
public sealed record PilotAsk(AskKind Kind)
{
    public bool Answered { get; init; }                                         // 7  with a standby
    public double HeardAtSeconds { get; init; }                                 // 7
    public double FirstAskedAtSeconds { get; init; }                            // 7  no later than heard; another time is another asking
}
// Pushback, when it was stood by, its goal and why that goal: with their first reader

public enum HoldCause { Yields, ToldToGiveWay }                                // Follows and StoppedFor: with their first reader
public sealed record HeldUp(string By, HoldCause Cause);

public enum OrderKind { Taxi, Other }                                          // Push, Cross, LineUp, Takeoff, Land: with their first reader
public sealed record PendingOrder(OrderKind Kind, string? WaitsForAircraft, bool FromAi);   // RunwayEnd: with its first reader
```

`FieldPicture` is listed for each field with an aircraft on its surface.

`Departing` is non-null while the aircraft's tower role is Departure. It is null for any other role, and for an aircraft on the ground, a shadow, or one assigned to a human.

`AlreadyWithNext` is true for a pilot tuned to any radar position, or on the student's frequency when the student is the next position.

### Field and routes

```csharp
public enum BarKind { RunwayCrossing, DepartureRunway, Taxiway }
public sealed record HoldBar(int Node, BarKind Kind, bool IsCleared);           // 4
public sealed record RouteLeg(int To, double EndFt)                             // 4  EndFt from the start of the route
{
    public int From { get; init; }                                              // 5
    public double LengthFt { get; init; }                                       // 5  its own length
    public IReadOnlyList<FieldPoint> Shape { get; init; }                       // 5  the line driven: an arc as a polyline, a straight edge through its intermediate points
    public int? CornerNode { get; init; }                                       // 5  the corner a fillet arc cuts
    public double? CornerFt { get; init; }                                      // 5  from the leg's start to that corner
}
public sealed record RouteBar(int Leg, HoldBar Bar);                            // 4  at the end of that leg
public sealed record FieldRoute(
    IReadOnlyList<RouteLeg> Legs, IReadOnlyList<RouteBar> Bars,                 // 4  bars by leg, at most one to a leg
    int LegsDriven, double DrivenFt)                                            // 4  how much is behind the aircraft
{
    public double? StartsInSeconds { get; init; }                               // 5  0 = moving; null = nothing says
    public double? LegLeftFt { get; init; }                                     // 5  straight to the end of the leg in progress
    public double? CornerLeftFt { get; init; }                                  // 5  straight to the corner that leg cuts
}
public sealed record FieldPicture(string Id, string? TowerPosition);            // 4  null while nobody works the tower

public readonly record struct TaxiGoal(string? RunwayEnd, string? Stand);
// Each with its first reader:
//   HoldBar: RunwayId, NameEnd, RunwayAlongFt
//   RouteLeg: Taxiway
//   FieldRoute: Goal
//   FieldPicture: Map (FieldMap), Runways (RunwayPicture)

public sealed record FieldMap                     // built once per layout, shared by every tick
{
    public required int Version { get; init; }                                        // 5  a new number when the field is redrawn
    public required IReadOnlyList<StandInfo> Stands { get; init; }                    // 9  by Name
    public required IReadOnlyList<(string A, string B)> SiblingLanes { get; init; }   // 9
    public required double RampRadiusFt { get; init; }                                // 9  600 in yaat; 0 = the push check alone decides
}
public sealed record StandInfo(string Name, int Node, FieldPoint Position, string? Lane, IReadOnlySet<int>? Alley);
public sealed record PushUnderWay(string? FromStand, string? Lane, IReadOnlyList<string> EndsOnLanes);
```

**Node numbers are names, not an order.** yaat's routes can hold virtual nodes whose numbers differ between runs. The core tests them for equality only.

**A place has one number, whichever way it is driven.** Two routes in opposite directions give the same two numbers swapped, which is how a head-on is found. A host whose graph has a node for each direction joins them when it fills the picture.

**A route's legs are built once.** They count from its start, so a host keeps them, and driving changes only how much of the route is behind the aircraft. The legs are built again when the route is extended or changed.

**A redrawn field gets a new `Version`.** The core then forgets all it remembers by node or push key: routes, reservations and pushes known unflyable. yaat's layouts never change, so its version is constant.

**The full node-and-edge graph is left out.** Searching it is the host's service, and every rule read so far works on routes, stands and alleys. Conflicting stretches come from comparing two routes. Two lanes too close for two large aircraft become a `FieldMap` list when airport-life brings the first reader.

**Flat frame, not earth positions.** airport-life's field is already flat. For yaat the host projects around the airport reference point navdata gives (`Host/FieldFrame`), one frame per ground layout; a layout navdata has no airport for is framed on its lowest-numbered node, with a warning logged.

Lengths along routes and runways, and times along runways, arrive as numbers that yaat has already worked out. Times along a route are the core's own, distance over `AircraftKind.TaxiSpeedKts` (`Routes/TimedRoute`). Point-to-route clearance, the 600 ft ramp radius, and the distance left on a leg the host gave none for are computed in the flat frame.

### Runways

```csharp
public enum WakeCategory { A, B, C, D, E, F, G, H, I }
public enum RunwayCategory { I, II, III }

public sealed record RunwayPicture
{
    public required string Id { get; init; }                                   // 10
    public required IReadOnlyList<string> InUseEnds { get; init; }             // 11 empty = not known; not built
    public required IReadOnlyList<RunwayUser> Users { get; init; }             // 10 by AircraftId
    public required bool OneAtATime { get; init; }                             // one user from hold line to hold line; false in yaat; not built
    public required string? TurningToEnd { get; init; }                        // 11 nobody new starts for the old end; null = no turn; not built
}

public enum RunwayUserKind
{
    LinedUp, TakeoffRoll, ClimbingOut, LowPass, Landing, RollingOut, TurningOff, AlongRunway, Crossing, Fouling, ShortFinal,
}
public sealed record RunwayUser(
    string AircraftId, RunwayUserKind Kind, string End,
    double AlongFt,                               // from the start of the pavement, in End's direction
    double LengthFt, double HalfSpanFt,
    bool TurnedAway, bool RollComplete,
    bool MayTurnBack,                             // nothing holds it to End's direction
    bool LeavesAhead, double? ExitAlongFt,
    double? ToThresholdNm,                        // on final only
    double? ToThresholdSeconds);                  // null = nothing says when

```

`MayTurnBack` covers a lander that is coming back or is forced and may backtrack on its own, and an aircraft departing or low over the runway with no end of this runway that it operates from, so nothing says where it goes next. It keeps either from releasing a crossing.

`ClearSeconds` on `RunwayUser`, and `InUseEnds`, `OneAtATime` and `TurningToEnd` on `RunwayPicture`, are not in the code: each comes with its first reader in a later step.

A takeoff is asked about with a question of its own, which `TakeoffGate.Judge` reads:

```csharp
public sealed record ArrivalRow(string AircraftId, RunwayCategory Category, double? EarliestSeconds, double? DistanceNm);

public sealed record DepartureRow
{
    public required string AircraftId { get; init; }
    public required bool HeldForRelease { get; init; }
    public required bool SuperOrHeavyInMotion { get; init; }
    public required bool CrossingLeft { get; init; }
    public required bool InPosition { get; init; }
    public required bool LiningUp { get; init; }
    public required double? SecondsToBar { get; init; }
    public required SeparationAfterRoll SeparationAfterRoll { get; init; }
}
public sealed record SeparationAfterRoll(double? CategoryI, double? CategoryII, double? CategoryIII);

public enum SurfaceUseKind { LiningUp, LanderOnPavement, LanderOffPavement, OnSurface, Fouling, Crossing }
public sealed record SurfaceUse(string AircraftId, SurfaceUseKind Kind, bool TurningOff, double? ClearSeconds);

public sealed record TakeoffRunway
{
    public required string End { get; init; }
    public required double? ArrivalCutoffNm { get; init; }                     // a local rule, SFO's 2 NM
    public required IReadOnlyList<ArrivalRow> Arrivals { get; init; }          // by AircraftId
    public required IReadOnlyList<SurfaceUse> Surface { get; init; }           // by AircraftId
    public IReadOnlyList<string> CrossingClaimants { get; init; }              // RunwayClaims.Of, sorted ordinal
}

public sealed record TakeoffQuestion
{
    public required double NowSeconds { get; init; }
    public required double LagSeconds { get; init; }
    public required DepartureRow Departure { get; init; }
    public required TakeoffRunway Runway { get; init; }
    public required IReadOnlyList<LeaderRow> Leaders { get; init; }            // by AircraftId
    public IReadOnlyList<CrossingTrafficRow> Crossing { get; init; }           // by AircraftId
}
```

`Leaders` holds the other aircraft that are, were or will be a departure, or use the runway from the other end. The core judges departures ahead, their wake turbulence and traffic from the other end from these rows.

`CrossingClaimants` closes the gate for each aircraft whose crossing claims the departure's runway. `Crossing` holds the other aircraft on runways whose pavement or flight path crosses the departure's; `Host/CrossingTrafficRows` fills it, with `Host/CrossingPrecedingRows` and `Host/CrossingWakeRows`, over the runway ends `Gates/CrossingPavements` finds.

```csharp
// IsThere: it holds nothing up, but the departure and it are told about each other.
public sealed record CrossingTrafficRow(string AircraftId, CrossingPreceding? Ahead, CrossingArrival? Arrival, CrossingWake? Wake)
{
    public bool IsThere { get; init; }
}
public enum CrossingPrecedingKind { Departure, Lander }
// Ahead stays for 5 s after the release, with a negative ReleasedInSeconds: one in position is cleared only then.
public sealed record CrossingPreceding(CrossingPrecedingKind Kind, double? ReleasedInSeconds);
// CutoffNm is null where no local rule applies, and for an arrival of same-runway category I or II.
public sealed record CrossingArrival(
    double? EarliestSeconds, double? ThresholdSeconds, double? ThresholdDistanceNm, double? PassAfterRollSeconds, double? CutoffNm);
// Wake is not read for a row with an Arrival and no Ahead: the departure goes before it.
public sealed record CrossingWake(
    WakeCategory Category, WakeCategory DepartureCategory, double? ClockStartedAtSeconds, bool OnGroundAtCrossing);
```

The takeoff gate's `SurfaceUse` rows and the crossing gate's `RunwayUser` rows are two lists of who uses a runway. Step 14 joins them.

```csharp
public sealed record LeaderRow
{
    public string AircraftId => Wake.AircraftId;
    public required LeaderWake Wake { get; init; }
    public required OtherEndUse UsesFromOtherEnd { get; init; }
    public required LeaderSpacing? Ahead { get; init; }                        // null = not a departure ahead
}
public enum OtherEndUse { None, SameRunway, CloseParallel }
public sealed record LeaderSpacing(double? DistanceSeconds);                   // null = nothing says when
public sealed record LeaderWake
{
    public required string AircraftId { get; init; }
    public required WakeCategory Category { get; init; }
    public required WakeCategory DepartureCategory { get; init; }
    public required bool FromIntersection { get; init; }
    public required LeaderRunway? Awaited { get; init; }
    public required LeaderRunway? AwaitedFromOtherEnd { get; init; }
    public required LeaderDeparture? Departed { get; init; }
}
public sealed record LeaderRunway(bool SamePavement, double CentrelineFt, bool PathsCross, bool StartsApart, bool ThresholdsOffset);
public sealed record LeaderDeparture(
    LeaderRunway Runway, bool FromOtherEnd, double? RollStartedAtSeconds, double? AirborneAtSeconds);
```

`WakeOwed.Behind` answers from `LeaderWake` rows alone, for a tower that judges the use of the runway in its own way: the simulated tower asks it.

A landing is asked about with a `LandingQuestion`, which `LandingGate.Judge` reads: a `LandingRow` for the arrival, and lists of `LandingLeader` (`ClearedDeparture`, `RollingDeparture`, `ArrivalAhead`, `InPosition`), `SurfaceUse`, crossing claimants and, for traffic from the other end, `LeaderRow`. `JudgedOperation` tells `OppositeDirection` whether a takeoff or a landing is judged.

`Yaat.Sim` fills it in `Host/LandingRows`, behind the shell `Gates/LandingGate`, without the `ArrivalAhead` leader. A departure cleared for takeoff and still on its way to the roll is a `ClearedDeparture`; one lined up or running up, told to line up and wait, or on the runway and not lining up is `InPosition`.

`ArrivalRow` is filled from the host's arrival estimate. Which leg the arrival is on, its latest time and its landing clearance come with their first reader, as do a departure's runway end, its roll's start point and its time to airborne. A host may call the core's public separation tables (`SameRunwayMinima`) to work out `LeaderSpacing.DistanceSeconds`.

**Left out until something reads it:** wind (the runway in use already reflects it), release windows, ceiling and visibility, and which runways cross. YAAT-4457 adds the last.

**Rejected: one ready answer per crossing ("blocked by X").** It is simpler for yaat, but airport-life would then have to write 7110.65 3-7-2 itself.

## 4. The two services

```csharp
namespace Yaat.ControllerAi.Services;

public sealed record RouteQuery(
    string AircraftId, TaxiGoal Goal, IReadOnlySet<(int From, int To)> ForbiddenMoves,
    int? BetweenEndsOf);                                      // an earlier route's ticket: search between its ends
public sealed record RouteInMind(int Ticket, FieldRoute Route);
public sealed record WordedRoute                              // required properties
{
    int Ticket;                                               // names the route the words give
    IReadOnlyList<string> Taxiways; FieldRoute Route;         // the words and the route they give
    bool AgainstTheFlow; IReadOnlyList<string> AvoidedTaxiways;
    FieldDirection? LeavesToward;                             // null when the route has no legs
}

public interface IRouteSearch
{
    /// The host router's route, from where the aircraft stands or between an earlier route's ends; null when there is none. Never issued as it is.
    RouteInMind? Find(RouteQuery query);
    /// The words for that route and the route the words give; null when no wording gives a route.
    WordedRoute? Word(RouteInMind route);
}

public enum PushVerdict { Clear, Blocked, Unflyable }
public sealed record PushOption(string Key, string? EndsOnLane, PushVerdict Verdict, IReadOnlyList<string> BlockedBy);

public interface IPushCheck
{
    /// The stand's ways out in the order preferred; null when it has no plan. `skip` holds keys known unflyable.
    IReadOnlyList<PushOption>? Check(string aircraftId, IReadOnlySet<string> skip);
    /// The one way out of a push already given; null when the stand has no plan or the plan has no such key.
    PushOption? CheckOne(string aircraftId, string key, IReadOnlySet<string> skip);
}
public sealed record FieldServices(IRouteSearch Routes, IPushCheck Pushes);
```

**As built so far:** `IRouteSearch` and its records are in the core, and `Host/RouteService` implements it for one tick; the core's `Rules/TaxiChoice` asks through it, and AI Ground calls that through `Rules/TaxiAnswer`, from `TaxiChooser`. The reroute cost and turn-about bounds are `Routes/RerouteBounds`.

A third interface, `ITaxiAnswerHost`, is what the two taxi rules ask while they serve a request (the route search, the departure runway, the arrival's stand and the rough route); `Host/TaxiAnswerHost` implements it.

`StandbyCause` (section 5) is built with the causes the taxi choice gives. `FieldServices` is not built.

- **Deterministic:** a service answers for the picture's instant, changes nothing, and gives the same answer to the same question within a tick. The core asks in a fixed order on one thread.
- **Tickets** name a host route for the current tick only and are never saved. A `Taxi` instruction carries the one that was chosen, good for the tick in which the host applies it, for a host that cannot find a route from names. What the core remembers is the `FieldRoute`.
- **Cheap:** the core searches a route only for a request it could answer this tick, or to test a reservation that exists. It checks a stand's ways out at most once per asking aircraft per tick, and grades the one target of a push already given with `CheckOne`, checking them all only when that one is no longer clear. The host may cache, as `PushReplanMemo` does, if results do not depend on the cache.
- The 750 ft rule on leaving out the current taxiway is wording, so it stays behind `Word`.

**Rejected: one `Find` that also words.** The reservation check needs a route without paying for the parse and the second resolution.

**Rejected: route search inside the core.** Both games have routers tuned to their own movement.

## 5. Instructions out, reports back

```csharp
namespace Yaat.ControllerAi;

public abstract record Instruction
{
    private Instruction() { }
    public sealed record Contact(string Position) : Instruction;                                 // 1
    public sealed record Taxi(IReadOnlyList<string> Taxiways, TaxiGoal Goal, int Ticket) : Instruction;   // 6
    public sealed record Standby(StandbyCause Cause, IReadOnlyList<string> Traffic, string? Stand) : Instruction;   // 6
    public sealed record Push(string OptionKey) : Instruction;                                   // 9
    public sealed record HoldPosition : Instruction;                                             // 9
    public sealed record Cross(string RunwayEnd) : Instruction;                                  // 11
}
public enum StandbyCause { NotSaid, TrafficOnRoute, SeveralOnRoute, NoRoute, PushingBehind, PushingAhead, TaxiingInAlley }

public sealed record Reason(string Rule, string Detail);          // for the developer, never spoken
public sealed record IssuedInstruction(long Number, string PositionId, string AircraftId, Instruction Instruction, Reason Why);

public enum ReportKind { Accepted, Carried, Refused, Dropped }
public sealed record InstructionReport(long Number, ReportKind Kind, string? Why);

public enum FindingKind { UnansweredRequest, CoordinationTimeout, PushbackHeld, NoWording }
public sealed record Finding(FindingKind Kind, string PositionId, string Subject, string Detail);

public enum CoordinationStep { Requested, Approved, Withdrawn }
public sealed record CoordinationSaid(CoordinationStep Step, string PositionId, string AircraftId, string RunwayEnd, string At);

public sealed record TickResult(
    IReadOnlyList<IssuedInstruction> Issued, IReadOnlyList<CoordinationSaid> Coordination, IReadOnlyList<Finding> OpenFindings);
```

**As built so far:** `Contact`, `Taxi`, `Standby` and `Cross` are the instructions; `Standby` carries its `Stand` for a push ahead. `IssuedInstruction`, `Reason`, `InstructionReport`, `ReportKind` and `InstructionNumbers`, the counter a run's positions share, are in the core. `CoordinationSaid` is in the core.

`Finding` is there with one case, `CoordinationTimeout(PositionId, AircraftId, RunwayEnd, AskedAtSeconds)`, which `RunwayCrossing` returns and the host words into its anomaly ledger; `FindingKind` and `TickResult` are not built yet.

`StandbyCause` has `TrafficOnRoute`, `SeveralOnRoute`, `NoRoute`, `PushingAhead` and `NotSaid`. `Rules/TaxiChoice` answers with a `TaxiChoice` (`Issue`, `Standby`, `Reserved`), from which `Rules/TaxiAnswer` makes `Taxi` or `Standby` and gives it at the desk; `Host/InstructionWords` words it, `Standby` with the reason the host words (`ForStandby`).

A rule that has not moved words its own command. It takes a number from the desk, and `AiCommandRequest` carries it, so every outcome is matched by number.

**Coming later for a departure** comes with the tower instructions: `ComeLater(double Seconds, string? ForAircraft)`, which a student says as "extend downwind" by sight and as a slower speed on instruments. Its rule brings the rows it reads: how much later an arrival may still come and how long it has the runway, when a departure can be at the runway, how long it needs it and how long it has stood, and whom it stands in the way of.

**Tower instructions** come with their first user, YAAT-4413: `LineUpAndWait`, `ClearedForTakeoff`, `CancelTakeoff`, `ClearedToLand`, `CancelLanding`, `Continue` and `GoAround`, each naming the runway end. `Taxi` carries an optional `TrafficCondition` (`GiveWay` or `Behind`, and the aircraft).

**Wording.** `Host/InstructionWords.cs` turns an instruction into canonical text: `Taxi` to `TAXI T U W 30`, `Standby` to `STBY` plus the reason from `GroundTrafficSaid`. A test words every kind and passes each through `StudentSpeech`. The words said on the radio, written and spoken, come from the shared words project ([16](16-shared-words.md)); airport-life takes them from there too.

**Reports.** The host answers each number:

| Report | Meaning | Effect on memory |
|---|---|---|
| `Accepted` | The pilot has it and has not acted | No longer in flight, now awaited. The retry count is unchanged |
| `Carried` | It took effect | Retry count cleared, unless the instruction was a standby |
| `Refused` | Refused at once or when its delay ended | Counted, backs off, may give up. A newer instruction in flight is not cleared. A refusal of the last one issued, in flight or accepted, clears the last intent |
| `Dropped` | Superseded or cancelled before it took effect | Neutral |

A command that waits out the pilot's reaction delay gets two reports on one number: the sink reports `Accepted`, and when the delay ends the engine notes `Carried`, `Refused` or `Dropped` (`SimulationEngine.NoteAiAccepted`, `SimScenarioState.AiCommandFates`), which `AiControllerService` takes on its next tick. An accepted command that no longer waits and never fired is reported `Dropped`. Any other command is reported `Carried` or `Refused` at once.

An instruction with no report at all by its deadline counts as refused. An accepted one has no deadline.

**Findings are the full list of what is wrong now.** The host's ledger opens and closes episodes by comparing lists. Refused commands stay the host's own anomaly.

**Rejected: a callback sink called during the tick.** It lets one controller's instruction change the world the next one judges, and the two yaat sinks already differ in this.

**Rejected: matching reports by text.** Two equal commands could not be told apart.

## 6. State

**As built so far:** a `Desk` per position holds its `Pacing` and reaches its `AircraftMemory` records through `IAircraftMemories`.

An `AircraftMemory` holds the thinking rule, the instruction in flight with its deadline, the awaited numbers, the retry ledger, the standing instruction, the rules that have seen the aircraft, the last intent (`AircraftIntent`), the bar and time of the crossing last cleared or asked for, the taxi issued that the aircraft has not been assigned yet (`RememberedTaxi`), the taxi request that waits (`RememberedStandby`) and when the request whose wait never ends was first made.

A standing instruction is one a core rule gave; its rule does not act for the aircraft again until it is refused, dropped or cleared. The "handed to Local" intent is read from it. `Desk.TryGive` gives an instruction that does not stand, as Ground's `Cross` is, and `Desk.TryAnswer` with an instruction gives one that answers a pilot's request, as `Taxi` and `Standby` do.

Yaat.Sim keeps each memory inside its `AiAircraftMemo` (`Host/MemoTable.cs`), beside what the rules outside the core read; the memo's `IssuedTaxi` keeps the route itself, and setting it is what writes the core's copy, and it keeps the words of the held taxi. `IAircraftMemories` goes at step 14. `TeamState` and saving are not built.

```csharp
public sealed record TeamState(
    long NextNumber, IReadOnlyList<ControllerState> Controllers, IReadOnlyList<CrossingRequest> Crossings);
public sealed record ControllerState(
    string PositionId, double? NextTransmitAtSeconds, long Transmissions,
    IReadOnlyList<AircraftMemory> Aircraft, IReadOnlyList<WaitEdge> Waits);
public sealed record WaitEdge(string Rule, string Waiter, IReadOnlyList<string> WaitsOn);
```

`AircraftMemory` holds only numbers, text and the records above:

- the last intent, the instruction in flight with its deadline, and the instructions awaited;
- refusals, next attempt time, and whether the controller gave up;
- which rule is thinking about the aircraft, and since when;
- the crossing asked for and when;
- the taxi issued and not yet driven, as a `FieldRoute` with the `RouteNumber` before it;
- the held taxi judgement, the circle-of-waits mark and the taxi deferral;
- the push wait: unflyable keys, blockers, and what it reserves.

`CrossingRequest` is in the core, held by `CrossingLedger`; `CoordinatedCrossing` is the host's form of it. The request queue is worked out each tick and never saved. The list of reservations is built afresh each tick too, but a held push's last reservation stays on its push wait and is made again on a pass that cannot decide it afresh, so it is part of what the push wait keeps.

**Save** gives a `TeamState` with sorted lists, fit for JSON. All its types and constructors are public, and a `ControllerTeam` built from a state that cannot be throws with the reason. Restoring it and going on gives the same decisions as not stopping.

**Reset** forgets everything except `NextNumber`, so a late report for an old number finds nothing. The transmission count restarts, so the gaps are drawn from the first one again.

yaat keeps resetting on a snapshot restore. airport-life must save, because its rules allow no hidden state.

**Rejected: a pure function from old state to new state.** The rules update memory mid-walk, and copying it at every update adds cost for the same guarantee.

## 7. The per-tick contract

```csharp
public sealed record ControllerSettings(string PositionId, CabRoles Roles);
public sealed record TeamSettings(ulong Seed, IReadOnlyList<ControllerSettings> Controllers);

public sealed class ControllerTeam
{
    public ControllerTeam(TeamSettings settings);
    public ControllerTeam(TeamSettings settings, TeamState saved);
    public TickResult Tick(TrafficPicture picture, FieldServices services, IReadOnlyList<InstructionReport> reports);
    public TeamState Save();
    public void Reset();
}
```

Once per second of game time, after movement:

1. **Collect reports** on instructions from earlier ticks, in the order they happened.
2. **Build the picture** from the world as it stands. Reuse the `FieldMap` until the layout changes.
3. **Call `Tick`.** Change nothing in the world until it returns.
4. **Apply** `Issued` in list order. Each gets a report, at the earliest on the next tick.
5. **Show** `Coordination` and compare `OpenFindings` with your ledger, if you have one.

**As built so far:** there is no `ControllerTeam` yet. Each Yaat.Sim brain starts its desk's tick and settles that position's outcomes on it, and each rule runs from the brain, except that Local's crossing and departure rules run from the core's `LocalConductor`, which `LocalBrain` calls. `AiControllerService` passes the seed and the `InstructionNumbers` in `AiTickContext`.

The gap after a transmission is a pure function of the seed, the position id and the position's transmission count, so no random stream is carried.

What the core does inside `Tick`: settle the reports, forget aircraft that are gone, prune crossing requests, then run each controller, Ground before Local and then by id. A controller transmits at most once per tick and leaves a gap of 5 s, give or take 2 s.

- **Who decides:** a position runs only when the picture says `StaffedBy.Ai`. With nobody or a human there, it does nothing.
- **One controller for both:** a position with both roles runs both rule sets on one frequency. It clears crossings on its own judgement and sends nobody to itself.
- **Threading:** a team is used by one thread at a time. Different teams share nothing that changes.
- **Time:** any steady clock in seconds. airport-life passes its tick number. Time never goes backwards without `Reset` or a restored state.
- **Ids:** any stable unique text. Ordinal order breaks ties, so an integer id is padded with zeros.
- **Nights:** the host may leave out ticks in which no position is `Ai`. A position that comes back to `Ai` starts with no memory of aircraft.
- **Errors:** a malformed picture (unsorted, duplicate id, a reference to nothing in it, NaN) throws. Whether its values are plausible is the host's to know. The core never repairs its input.
- **Cost:** no route search on a tick that cannot use one. Everything else is arithmetic over the lists.

## 8. The migration

**Method.** Rules move one at a time under a conductor that stays put. The old rule class keeps its name in Yaat.Sim as a thin shell: it builds rows, calls the core and passes the instruction on.

So the existing tests, which build `AircraftState` worlds and construct those classes, stay unchanged and become tests of adapter plus core. The core gets `InternalsVisibleTo` for Yaat.Sim until step 14.

**What proves behaviour did not change**

- Every existing AI test stays green, the Ground, Local and crossing E2E tests above all. An exception is named in its step.
- The determinism tests compare two runs of one build, and the one in this repo runs observer brains only. They prove determinism, not sameness.
- Step 2 therefore adds a comparison: the soak runner on the base commit and on the branch, same scenarios and seeds, command delay on and off. Recorded actions and `anomalies.jsonl` must be equal, with virtual node numbers normalised.
- A difference in steps 4 to 13 is a finding. It is explained by a named rounding threshold, or fixed.

YAAT-4445, YAAT-4453 and YAAT-4456 land before step 1.

| Step | Moves | Files, beside new core files and tests | After | Beside |
|---|---|---|---|---|
| **1. Slice** | Projects, banned symbols, first picture types, `Contact`, hand-to-departure | Two new `.csproj`, `yaat.slnx`, `Yaat.Sim.csproj`, `tools/yaat.tests.slnf`, `HandToDepartureRule`, `Host/{PictureBuilder, DepartureRows, InstructionWords}`, yaat-server `Dockerfile` | | 2 |
| **2. Decide, then dispatch** | The service holds issued commands until every brain has run. Adds the soak comparison script | `AiControllerService`, `tools/` | | 1 |
| **3. Desk** | Pacing, addressed jitter, memory, numbered instructions, reports | `AiPacing`, `AiAircraftMemo`, `AircraftMemos`, `IDecisionRule`, both brains | 1, 2 | 10 |
| **4. Field and routes** | `Place`, `FieldRoute`, progress along a route, hand-to-Local | `TaxiRouteProgress`, `HandToLocalRule`, `CabStaffing`, `Host/RouteRows` | 3 | 10, 12 |
| **5. Waits and conflicts** | Wait graph, route conflicts, the issued taxi as data | `GroundReservations` (graph half), `TaxiRouteConflicts`, `AiAircraftMemo` | 4 | 8, 10 to 13 |
| **6. Taxi choice** | Route service, taxi chooser, `Taxi`, `Standby` | `TaxiInstruction`, `TaxiChooser`, `Host/RouteService` | 5 | 8, 10 to 13 |
| **7. Taxi answers** | Reservations, reserved hold, both taxi rules | `GroundReservations`, `ReservedTaxiHold`, `AnswerTaxiOutRule`, `AnswerTaxiInRule` | 6 | 8, 10 to 13 |
| **8. Push options** | Push service, grading, choice among targets | `PushOffStandRule` (target half), `Host/PushService` | 4 | 5 to 7, 10 to 13 |
| **9. Push holds** | Ramp and alley holds, re-check, the rest of the rule | `PushOffStandRule` | 7, 8 | 10 to 13 |
| **10. Runway users** | `RunwayUser` rows, crossing gate | `RunwayCrossingGate`, `Host/RunwayUserRows` | 1 | 3 to 9 |
| **11. Crossings** | Requests, approvals, claims, both crossing rules, then the Local conductor | `AiCoordinationBus`, `RunwayCrossingRule`, `ApproveCrossingRule`, `RunwayClaims`, `LocalBrain` | 4, 10 | 5 to 9, 12, 13 |
| **12. Takeoff gate** | Gate results, arrivals, landers, the surface | `Gates/{GateResult, TakeoffGate, ArrivalSpacing, GateTiming}`, `Host/{ArrivalRows, TakeoffRows}` | 10 | 4 to 9, 11 |
| **13. Departures ahead** | Spacing, wake, opposite direction, shared tables | `Gates/{DepartureSpacing, DepartureWake, LeadDeparture, OppositeDirection}`, `RunwayDepartureSeparation`, `SameRunwaySeparation` | 12 | 5 to 9, 11 |
| **14. Close the border** | Request queue, Ground conductor, `ControllerTeam`, save and restore. Removes `IAircraftMemories` and `InternalsVisibleTo` | `GroundRequestQueue`, `GroundBrain`, `AiControllerService` | 9, 11, 13 | |

Notes on single steps:

- **Step 1** left the memory in Yaat.Sim; the desk and the memory are step 3's.
- **Step 1** needs two `COPY` lines for the new project in the server's `Dockerfile`, or the image build fails. The strips and TDLS web apps get the assembly through Yaat.Sim and need no edit.
- **Step 2** changes the pure engine only: Local no longer sees Ground's command within the same second. The server's sink already works this way. `EngineAiCommandSink` itself stays synchronous, so its tests hold.
- **Step 3** keeps the "handed to departure" mark as the standing instruction of `AircraftMemory`, which `HandToDepartureRule` clears when the role changes.
- **Step 3** changes the jitter's values, so the soak comparison restarts from its commit.
- **Step 4** keeps `HandToLocalRule` and `TaxiRouteProgress` as shells: the picture carries each aircraft's place and assigned route (`Host/RouteRows`), and the core reads the next bar (`Routes/RouteAhead`). `CabStaffing` stays in Yaat.Sim. The Ground request queue still ranks the transfer among the position's other work, so `HandToLocal` runs in parts: a pass over the position's aircraft, then each due transfer at its turn.
- **Step 5** is built, in parts. Part 1 is the wait graph, the flat geometry (`FieldPoint`, `FieldMath`, `Host/FieldFrame`) and the route leg's `From`, `LengthFt`, `Shape`, `CornerNode` and `CornerFt`.

  Part 2 is the picture carrying what the route check needs, and the core finding route conflicts (`Routes/RouteConflicts`, `Routes/TimedRoute`, the issued taxi as `IssuedRoute`). Part 3 makes `TaxiRouteConflicts` a shell over them and moves the issued taxi into `AircraftMemory`; the taxi time is the core's `RouteConflicts.TaxiSeconds`, and the leg a stopped aircraft blocks is `RouteConflict.Leg`.
- **Step 6** is built in four landings. The first is built: the route service (`Services/IRouteSearch`, `Host/RouteService`), `Picture/TaxiGoal` and `Routes/RerouteBounds`. The second is built: the core's choice (`Rules/TaxiChoice` over `Rules/TaxiQuestion`), `StandbyCause`, the picture's `PilotAsk` and the waiting request in `AircraftMemory`.

  The third is built: `TaxiChooser` is the shell over that choice, the held taxi and the wait that never ends are read from `AircraftMemory` while the memo keeps the words, and `Host/RouteService` words the routes. The fourth is built: `Taxi` and `Standby` are core instructions, given at the desk and worded by `Host/InstructionWords`.
- **Step 7** is built, in four landings. The first is built: the core judges the alley reservations (`Waits/Reservations`) over plain rows, with `GroundReservations` as its shell, and the picture carries `NearestNode`, `TailInsideRunway` and `StoppedOnRunwayExit`. The host looks the node up when it is first read and keeps it while the aircraft's layout and position are unchanged. The second is built: the core holds a taxi request for a reservation (`Rules/ReservedHold`) and keeps the plain standbys owed to requests passed over (`Rules/TaxiDeferrals`), with `ReservedTaxiHold` as a shell, and the picture's `PilotAsk` says whether the request is answered and when it was heard and first asked.

  The third is built: the core answers a taxi request (`Rules/TaxiAnswer`) with a `TaxiReply`, which `TaxiChooser` words and sends, and a wait that never ends is a `Finding` (`EndlessTaxiWait`). The fourth is built: both taxi rules are decided in the core (`Rules/AnswerTaxiOut` and `Rules/AnswerTaxiIn` over `Rules/TaxiRequestRule`), which asks the host through `ITaxiAnswerHost`, and the Yaat.Sim rules are shells.

  The runway in use is not put into the picture: the core asks for it (`ITaxiAnswerHost.DepartureRunwayOf`) only while it serves a taxi-out request. `RunwayInUseState` keeps its first answer, so asking earlier could pin another wind. `FieldMap` and `StandInfo` are not built here; they are left to step 9.
- **Step 8** is built. The core chooses among a stand's push targets (`Rules/PushChoice`, memory in `Rules/PushWait`) over `IPushCheck`, which `Host/PushService` answers. `PushOffStandRule` keeps the ramp and alley holds, the re-check and the rest until step 9. Whether a blocker never moves is a predicate the host fills until steps 6 and 9.
- **Step 10** keeps a `RunwayCrossingGate.IsClear` shell with today's signature, which the lander and back-taxi tests call.
- **Step 11** is done in parts. Part 1 is built: the ledger, runway claims, crossing safety and the approving rule are in the core (`Coordination/`, `Rules/ApproveCrossing`), with `Host/CrossingRows` filling their rows. Part 2 is built: Ground's asking rule is in the core (`Rules/RunwayCrossing`), with `Host/CrossingAskRows` and `Host/TickCrossingChecks` reading the traffic for it, and `RunwayCrossingRule` as its shell. Part 3 is built: the Local conductor is in the core (`Rules/LocalConductor`, with its `LocalTick`), running the approving rule and then hand-to-departure, which completes the step.
- **Step 12** keeps a `TakeoffGate.Evaluate` shell, which the takeoff gate tests in `Yaat.Sim.Tests` call. It added none of the `AircraftKind` properties marked 12: the rows carry what the gate reads.
- **Step 12** leaves two lists of who uses a runway (`SurfaceUse`, `RunwayUser`) for step 14 to join.
- **Step 13** is built. The core holds the rules and the tables; `Gates/{DepartureSpacing, LeadDeparture, OppositeDirection}` and `Host/LeaderRows` fill the leader rows.
- **The crossing-runway rows** are built (`Host/{CrossingTrafficRows, CrossingPrecedingRows, CrossingWakeRows}`), and an open gate names the traffic to tell (`GateResult.TrafficToTell`). No controller calls the takeoff gate yet.
- **The landing gate** is built in the core (`Runways/{LandingGate, LandingTraffic}`) for same-runway traffic, traffic from the other end and crossing claims. The `Yaat.Sim` rows (`Gates/LandingGate`, `Host/LandingRows`) are built without the arrivals ahead in the air (YAAT-4524). Traffic on crossing runways and full core alert are not built, and nothing calls it.
- **Steps 5, 8 and 9** are the largest. Split one at its listed halves if its brief runs past the limit.
- Each step updates the File maps in [core.md](../../controller-ai/core.md), [host.md](../../controller-ai/host.md) and [rules-and-gates.md](../../controller-ai/rules-and-gates.md). Step 1 adds the project to the layers in `architecture.md`.

### When the waiting rules resume

| Issue | After step | Why |
|---|---|---|
| YAAT-4448, delayed refusal: settling, giving up, standby | 3 | Reports and memory are in the core |
| YAAT-4448, taxiing an arrival clear of its exit | 7 | Needs the route service and the taxi answers |
| YAAT-4457, crossing-runway gate | 13 | Adds rows for runways that cross |
| YAAT-4441, landing gate | 13 | Reads arrivals, landers and leader rows |
| YAAT-4432, behind and give way | 7 | Extends the chooser and `Taxi` |
| YAAT-4413, plan layer slice 2 | 11 and 13 | Needs the Local conductor and all runway rows. It does not wait for Ground |

## 9. Tests in the core

`tests/Yaat.ControllerAi.Tests` references the core alone, so it needs no navdata, no layout and no engine. A `Pictures` helper gives valid defaults, and a test states only what matters:

```csharp
[Fact]
public void DepartureAtItsTransferPoint_IsSentToDeparture_AfterTheThinkTime()
{
    AircraftPicture departure = Pictures.Aircraft("SWA1234") with
    {
        Departing = new("OAK", "30", ClearOfRunwayNm: 0.55, AtTransferPoint: true, HeightAboveRunwayFt: 1400,
            NextPosition: "NCT_APP", NextPositionWhy: "catalog", AlreadyWithNext: false),
    };
    var tower = new RuleBench(new HandToDeparture(), Pictures.Tower("OAK_TWR", "OAK"));

    Assert.Empty(tower.At(600, departure));                    // noticed, still thinking
    IssuedInstruction said = Assert.Single(tower.At(608, departure));

    Assert.Equal(new Instruction.Contact("NCT_APP"), said.Instruction);
}
```

Every moved rule gets:

- its case table against hand-written pictures, including the nearest case where it must stay silent;
- a shuffle test: the host's sort makes the input order irrelevant, and an unsorted picture throws;
- after step 14, a save test: save, restore through JSON, go on, same instructions.

Fake services are tables from question to answer, and they fail on a question the test did not expect. Adapter tests stay in `Yaat.Sim.Tests` and check rows against real OAK and SFO layouts. Records that hold lists compare by reference, so tests compare members or JSON.

## 10. Risks

| Risk | Answer |
|---|---|
| The picture is shaped by yaat's rules and does not fit airport-life | Before step 4, airport-life's session reads sections 3 to 7 and fills one picture by hand from a saved run |
| A flat projection moves a value across a threshold | Lengths come in as numbers. The comparison shows the rest |
| The core's flat polyline gives another clearance than `GroundConflictDetector.EdgeClearanceFt`, which itself walks an arc as chords (`ArcClearanceSamples`) | Compared on every OAK and SFO edge and along router routes (`FieldFrameComparisonTests`): the core is within the frame's scale error of the true distance. Today's clearance is off by up to about 0.07% of the way along a segment, because `GeoMath` projects and measures with different Earth sizes (YAAT-4510), so the nearest leg now and then differs near a shared node |
| Two brains' worth of shells and `IAircraftMemories` outlive the migration | Step 14 removes them and `InternalsVisibleTo`. It is not optional |
| Parallel steps collide in `AircraftPicture` and `PictureBuilder` | One row file per step. A property is added only with its reader |
| The core tells an aircraft facing against a leg by a dot product in the flat frame | Accepted: within 0.01 degrees of square to the leg it may answer otherwise than a comparison of bearings |
| The crossing gate loses a case when phases become rows | Its existing lander, back-taxi and holder tests run through the shell unchanged |

## Owner decisions

1. **How airport-life takes the core.** Its `CLAUDE.md` allows yaat's ground movement code to be adapted, never reused verbatim, and says the controller AI is adapted once robust.
   - *Reference the project at a pinned commit (recommended).* Fixes reach both games, which is the point of the border. It needs an exception to that rule for this one project.
   - *Copy the project and change it.* It fits the rule as written, but fixes then travel by hand.
2. **Whether yaat saves the AI's memory in its snapshots.**
   - *Keep resetting on a restore (recommended).* Nothing changes for recordings, and replay never runs the brains.
   - *Save it.* A rewind would then continue exactly, at the price of a snapshot schema change.

## Read, and assumed

**Read in source:** the shell, both brains, the queue, reservations, wait graph, route conflicts, taxi chooser, crossing rule, jurisdiction, runway in use and hand-to-Local, with large parts of the push rule, the crossing gate and the tower gates, and `PushReplanMemo` (it plans a target again when the pose, stand, footprint or a neighbour in range has changed). Also both sinks, the server's `Dockerfile`, the precompute hash list, and airport-life's determinism rules, banned symbols and first controller.

**Read as uncommitted work:** the shapes of YAAT-4445 and YAAT-4456. Both may still change before they land.

**Assumed, to check in the step named:**

- Virtual node numbers differ between runs, inferred from the server determinism test that normalises them (step 4).
- `AreSiblingLanes` can be listed as pairs per field (step 9).
- Building the picture each second is cheap. Nothing was timed. The soak runner has a `--timings` option to check it with (step 4).
