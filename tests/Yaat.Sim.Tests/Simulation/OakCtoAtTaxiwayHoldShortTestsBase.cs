using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The harness the OAK hold-short takeoff and line-up tests share: the S1-OAK-P recording, the engine
/// builders, the traffic placement and the tick and read-back assertions. Each test class derives from it
/// and owns one scenario group, so the groups run as parallel collections.
/// </summary>
public abstract class OakCtoAtTaxiwayHoldShortTestsBase(ITestOutputHelper output)
{
    /// <summary>The test's output, where the route and traffic traces are written.</summary>
    protected ITestOutputHelper Output { get; } = output;

    protected const string RecordingPath = "TestData/oak-hs-directional-hint-recording.zip";

    protected const string Callsign = "N45912";

    protected const int JustBeforeTaxi = 1363;

    /// <summary>The arrival that exits 28R onto E while N45912 taxis out, and stops on E.</summary>
    protected const string ExitingTrafficOnE = "N314WN";

    /// <summary>Hang guard for the taxi to the hold short of E, in simulated seconds.</summary>
    protected const int TaxiToHoldLimitSeconds = 900;

    /// <summary>Hang guard for the taxi onto E, the line-up and the start of the roll, in simulated seconds.</summary>
    protected const int CtoToTakeoffLimitSeconds = 900;

    /// <summary>How far (ft) from 28R's bar on E the aircraft may be when its takeoff roll starts: the line-up's length.</summary>
    protected const double TakeoffStartNearBarFt = 700;

    /// <summary>
    /// How far (ft) past the turn off C onto E the traffic standing on E is placed: on the first segment on E, which runs about 53 ft
    /// from the end of the C-E fillet to 28R's bar, so short of the bar.
    /// </summary>
    protected const double PastTheTurnFt = 20.0;

    /// <summary>How far (ft) behind N45912 on C the traffic standing there is placed.</summary>
    protected const double BehindOnCFt = 150.0;

    /// <summary>The taxiing traffic's speed (kt): well above at rest.</summary>
    protected const double TaxiingTrafficKts = 15.0;

    /// <summary>The airborne traffic's altitude (ft MSL) and speed (kt) over E.</summary>
    protected const double AirborneTrafficAltitudeFt = 500.0;

    protected const double AirborneTrafficKts = 90.0;

    /// <summary>How long (simulated s) an aircraft that said unable is watched to stay held short of E.</summary>
    protected const int UnableHoldCheckSeconds = 30;

    /// <summary>Below this indicated airspeed (kt) the aircraft counts as stopped.</summary>
    protected const double StoppedIasKts = 0.5;

    /// <summary>The oldest roll clock (s) a takeoff roll first sampled can show and still have started from a standstill.</summary>
    protected const double StandingStartRollClockSeconds = 1.0;

    protected static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    protected SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("a CTO at a taxiway hold short becoming an intersection departure");
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    protected void LogRoute(string label, TaxiRoute? route)
    {
        if (route is null)
        {
            Output.WriteLine($"[{label}] route=<null>");
            return;
        }

        Output.WriteLine(
            $"[{label}] taxiways=[{string.Join(", ", route.Segments.Select(s => s.TaxiwayName).Distinct(StringComparer.OrdinalIgnoreCase))}]"
        );
        Output.WriteLine($"[{label}] warnings=[{string.Join(" | ", route.Warnings)}]");
        foreach (HoldShortPoint hs in route.HoldShortPoints)
        {
            Output.WriteLine($"[{label}]   HS node={hs.NodeId} target={hs.TargetName} reason={hs.Reason} cleared={hs.IsCleared}");
        }
    }

    protected static bool IsHoldingShortOfE(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.TargetName: { } target }
        && string.Equals(target, "E", StringComparison.OrdinalIgnoreCase);

    protected void AssertCtoAtHoldShortOfEDepartsFrom28RAtE(string clearance, string ctoCommand, string terminalLead, string spoken)
    {
        SimulationEngine? engine = EngineHoldingShortOfE(clearance);
        if (engine is null)
        {
            return;
        }

        CommandResult cto = SendCto(engine, ctoCommand);
        Assert.StartsWith(terminalLead, cto.PilotReadback?.Speech.Terminal ?? "");
        Assert.Contains(spoken, cto.PilotReadback?.Speech.Tts ?? "");
        LatLon barPosition = AssertRouteEndsAt28RBarOnE(engine);

        AircraftState aircraft = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, CtoToTakeoffLimitSeconds, "in TakeoffPhase");
        double fromBarFt = GeoMath.DistanceNm(aircraft.Position, barPosition) * GeoMath.FeetPerNm;
        Output.WriteLine($"[takeoff] pos=({aircraft.Position.Lat:F6}, {aircraft.Position.Lon:F6}) {fromBarFt:F0} ft from the 28R bar on E");
        Assert.True(fromBarFt < TakeoffStartNearBarFt, $"{Callsign} began its takeoff roll {fromBarFt:F0} ft from 28R's bar on E");
        Assert.Equal("28R", aircraft.Procedure.DepartureRunway);
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
    }

    protected void AssertUnableWithTrafficOnE(string command)
    {
        SimulationEngine? engine = EngineHeldShortOfEWithTrafficOnE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        Assert.NotNull(engine.FindAircraft(ExitingTrafficOnE));
        TaxiRoute? routeBefore = aircraft.Ground.AssignedTaxiRoute;
        int eSegmentsBefore = CountESegments(routeBefore);

        CommandResult result = engine.SendCommand(Callsign, command);
        Output.WriteLine($"[{command}] success={result.Success} message={result.Message}");
        Output.WriteLine($"[{command}] unable terminal={result.PilotUnable?.Terminal} spoken={result.PilotUnable?.Tts}");
        Assert.False(result.Success, $"{command} with N314WN on E was accepted: {result.Message}");
        Assert.NotNull(result.PilotUnable);
        Assert.Equal("unable, traffic on E", result.PilotUnable.Terminal);
        Assert.Contains("unable, traffic on echo", result.PilotUnable.Tts);

        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState? after = engine.FindAircraft(Callsign);
        Assert.NotNull(after);
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.True(IsHoldingShortOfE(after), $"{Callsign} is no longer holding short of E: {after.Phases?.CurrentPhase?.Name}");
        Assert.Null(after.Phases?.DepartureClearance);
        Assert.Same(routeBefore, after.Ground.AssignedTaxiRoute);
        Assert.Equal(eSegmentsBefore, CountESegments(after.Ground.AssignedTaxiRoute));
    }

    protected void AssertCtoAcceptedWithTraffic(Func<SimulationEngine, (LatLon Position, double AlongDeg)> place, bool acrossE, TrafficState state)
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        (LatLon position, double alongDeg) = place(engine);
        AddTraffic(engine, position, acrossE ? alongDeg + 90.0 : alongDeg, state);
        CommandResult cto = SendCto(engine, "CTO");
        Assert.Null(cto.PilotUnable);
    }

    protected enum TrafficState
    {
        AtRest,
        Taxiing,
        Airborne,
    }

    protected static void AddTraffic(SimulationEngine engine, LatLon position, double headingDeg, TrafficState state) =>
        engine.World.AddAircraft(
            new AircraftState
            {
                Callsign = "N200TR",
                AircraftType = "B738",
                Position = position,
                TrueHeading = new TrueHeading(headingDeg),
                Altitude = state == TrafficState.Airborne ? AirborneTrafficAltitudeFt : 6,
                IndicatedAirspeed = state switch
                {
                    TrafficState.AtRest => 0,
                    TrafficState.Taxiing => TaxiingTrafficKts,
                    _ => AirborneTrafficKts,
                },
                IsOnGround = state != TrafficState.Airborne,
                FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            }
        );

    /// <summary>The implicit taxi's route onto E from where N45912 holds, resolved without installing it.</summary>
    protected static TaxiRoute ImplicitRouteOntoE(SimulationEngine engine)
    {
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        Assert.NotNull(aircraft.Ground.Layout);
        TaxiRoute? route = GroundCommandHandler.ResolveTaxiRoute(
            aircraft,
            new TaxiCommand(["E"], [], Expedite: false, DestinationRunway: "28R"),
            aircraft.Ground.Layout,
            TestDispatch.EmptyTaxi
        );
        Assert.NotNull(route);
        return route;
    }

    /// <summary>
    /// The implicit route's first segment on E that starts ahead of N45912 (the turn off C onto E, past the fillet it is held on),
    /// and the segment's far end.
    /// </summary>
    protected static (LatLon Turn, LatLon Along) FirstESegment(SimulationEngine engine)
    {
        TaxiRoute route = ImplicitRouteOntoE(engine);
        AircraftState held = engine.FindAircraft(Callsign)!;
        AirportGroundLayout layout = held.Ground.Layout!;
        TaxiRouteSegment first = route.Segments.First(s =>
            string.Equals(s.TaxiwayName, "E", StringComparison.OrdinalIgnoreCase)
            && (
                Math.Abs(
                    GeoMath.SignedBearingDifference(held.TrueHeading.Degrees, GeoMath.BearingTo(held.Position, layout.Nodes[s.FromNodeId].Position))
                ) < 90.0
            )
        );
        return (layout.Nodes[first.FromNodeId].Position, layout.Nodes[first.ToNodeId].Position);
    }

    /// <summary>The midpoint of the implicit route's last segment on E, and the segment's bearing.</summary>
    protected static (LatLon Position, double AlongDeg) MidpointOfLastESegment(SimulationEngine engine)
    {
        TaxiRoute route = ImplicitRouteOntoE(engine);
        AirportGroundLayout layout = engine.FindAircraft(Callsign)!.Ground.Layout!;
        TaxiRouteSegment last = route.Segments.Last(s => string.Equals(s.TaxiwayName, "E", StringComparison.OrdinalIgnoreCase));
        LatLon from = layout.Nodes[last.FromNodeId].Position;
        LatLon to = layout.Nodes[last.ToNodeId].Position;
        double bearing = GeoMath.BearingTo(from, to);
        double halfNm = GeoMath.DistanceNm(from, to) / 2.0;
        return (GeoMath.ProjectPoint(from, new TrueHeading(bearing), halfNm), bearing);
    }

    protected static StateSnapshotDto RoundTrip(StateSnapshotDto snapshot) =>
        Assert.IsType<StateSnapshotDto>(
            JsonSerializer.Deserialize<StateSnapshotDto>(
                JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default),
                RecordingJsonOptions.Default
            )
        );

    /// <summary>
    /// Sends LUAW at the hold short of E, checks the "at E" readback and the route onto E, and ticks the aircraft until it is lined up and
    /// waiting on 28R within the line-up's length of 28R's bar on E.
    /// </summary>
    protected void LineUpAtE(SimulationEngine engine)
    {
        CommandResult luaw = SendCto(engine, "LUAW");
        Assert.StartsWith("line up and wait runway 28R at E", luaw.PilotReadback?.Speech.Terminal ?? "");
        Assert.Contains("line up and wait runway two eight right at echo", luaw.PilotReadback?.Speech.Tts ?? "");
        LatLon barPosition = AssertRouteEndsAt28RBarOnE(engine);

        AircraftState aircraft = TickUntil(
            engine,
            a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase,
            CtoToTakeoffLimitSeconds,
            "lined up and waiting"
        );
        double fromBarFt = GeoMath.DistanceNm(aircraft.Position, barPosition) * GeoMath.FeetPerNm;
        Output.WriteLine($"[lined up] {fromBarFt:F0} ft from the 28R bar on E");
        Assert.True(fromBarFt < TakeoffStartNearBarFt, $"{Callsign} lined up {fromBarFt:F0} ft from 28R's bar on E");
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>
    /// The readback the pilot gives for a bare CTO that <paramref name="cto"/> answered: the handler's own when it built one, else the
    /// clause read from the aircraft as the dispatch left it (<see cref="PilotResponder.BuildReadbackAsApplied"/>).
    /// </summary>
    protected static PilotSpeechText AppliedCtoReadback(SimulationEngine engine, CommandResult cto)
    {
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        var compound = new CompoundCommand([new ParsedBlock(null, [new ClearedForTakeoffCommand(new DefaultDeparture())])]);
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(compound, cto, aircraft, PilotSpeechContext.Canonical, ActiveRunways.Empty);
        Assert.NotNull(readback);
        return readback;
    }

    protected static bool IsTaxiingOnE(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is TaxiingPhase
        && aircraft.Ground.AssignedTaxiRoute is { } route
        && (route.CurrentSegmentIndex >= 0)
        && (route.CurrentSegmentIndex < route.Segments.Count)
        && string.Equals(route.Segments[route.CurrentSegmentIndex].TaxiwayName, "E", StringComparison.OrdinalIgnoreCase);

    protected static int CountESegments(TaxiRoute? route) =>
        route?.Segments.Count(s => string.Equals(s.TaxiwayName, "E", StringComparison.OrdinalIgnoreCase)) ?? 0;

    /// <summary>Replays to the taxi, clears N45912 and ticks it to the hold short of E, then removes the traffic standing on E.</summary>
    protected SimulationEngine? EngineHoldingShortOfE(string clearance)
    {
        SimulationEngine? engine = EngineHeldShortOfEWithTrafficOnE(clearance);
        if (engine is null)
        {
            return null;
        }

        // The traffic N45912 holds short of: N314WN exits 28R onto E and stops there, holding after its exit, at 28R's bar on E.
        // With no controller to taxi it in, it would block E for good; it is removed so E is clear for the departure.
        CommandResult clearE = engine.SendCommand(ExitingTrafficOnE, "DEL");
        Assert.True(clearE.Success, $"DEL {ExitingTrafficOnE} refused: {clearE.Message}");
        return engine;
    }

    /// <summary>Replays to the taxi, clears N45912 and ticks it to the hold short of E; N314WN still stands on E at 28R's bar.</summary>
    protected SimulationEngine? EngineHeldShortOfEWithTrafficOnE(string clearance)
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return null;
        }

        engine.Replay(recording, JustBeforeTaxi);
        CommandResult taxi = engine.SendCommand(Callsign, clearance);
        Assert.True(taxi.Success, $"{clearance} refused: {taxi.Message}");

        AircraftState aircraft = TickUntil(engine, IsHoldingShortOfE, TaxiToHoldLimitSeconds, "holding short of E");
        LogRoute("before CTO", aircraft.Ground.AssignedTaxiRoute);
        return engine;
    }

    protected CommandResult SendCto(SimulationEngine engine, string ctoCommand)
    {
        CommandResult cto = engine.SendCommand(Callsign, ctoCommand);
        Output.WriteLine($"[{ctoCommand}] success={cto.Success} message={cto.Message}");
        Output.WriteLine($"[{ctoCommand}] readback terminal={cto.PilotReadback?.Speech.Terminal} spoken={cto.PilotReadback?.Speech.Tts}");
        Assert.True(cto.Success, $"{ctoCommand} refused: {cto.Message}");
        return cto;
    }

    /// <summary>The route the CTO installed drives E and ends at 28R's bar on E; returns the bar's position.</summary>
    protected LatLon AssertRouteEndsAt28RBarOnE(SimulationEngine engine)
    {
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        LogRoute("after CTO", route);
        Assert.NotNull(route);
        AirportGroundLayout? layout = aircraft.Ground.Layout;
        Assert.NotNull(layout);

        Assert.Contains(route.Segments, s => string.Equals(s.TaxiwayName, "E", StringComparison.OrdinalIgnoreCase));
        HoldShortPoint bar = Assert.Single(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.DestinationRunway);
        Assert.Equal("E", RunwayEntryPoint.Resolve(layout, bar.NodeId, "28R", null));
        return layout.Nodes[bar.NodeId].Position;
    }

    protected AircraftState TickUntil(SimulationEngine engine, Func<AircraftState, bool> reached, int limitSeconds, string what)
    {
        for (int t = 0; t <= limitSeconds; t++)
        {
            AircraftState? aircraft = engine.FindAircraft(Callsign);
            Assert.NotNull(aircraft);
            if (reached(aircraft))
            {
                Output.WriteLine($"{Callsign} {what} after {t}s");
                return aircraft;
            }

            engine.TickOneSecond();
        }

        AircraftState? last = engine.FindAircraft(Callsign);
        Assert.Fail(
            $"hung: {Callsign} never {what} within {limitSeconds}s: phase={last?.Phases?.CurrentPhase?.Name ?? "(none)"} "
                + $"pos=({last?.Position.Lat:F6}, {last?.Position.Lon:F6})"
        );
        return null!;
    }

    protected static RunwayInfo Oak28R() =>
        TestRunwayFactory.Make(designator: "28R", airportId: "OAK", heading: 280, elevationFt: 6, thresholdLat: 37.727, thresholdLon: -122.218);

    /// <summary>
    /// A C172 held short of an explicit hold short on E, on a route that goes on to 28R's hold short, with no ground layout: the
    /// implicit <c>TAXI E RWY 28R</c> cannot be resolved.
    /// </summary>
    protected static (AircraftState Aircraft, HoldingShortPhase Holding) HeldShortOfEWithoutLayout(RunwayInfo? assignedRunway)
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "C172",
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Route = "" },
            Phases = new PhaseList { AssignedRunway = assignedRunway },
        };
        var holdE = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = "E",
        };
        ac.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                holdE,
                new HoldShortPoint
                {
                    NodeId = 11,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                },
            ],
        };
        var holding = new HoldingShortPhase(holdE, HoldShortArrival.HeldShort);
        ac.Phases.Add(holding);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return (ac, holding);
    }

    protected CommandResult DispatchCto(AircraftState ac)
    {
        CommandResult result = CommandDispatcher.Dispatch(
            new ClearedForTakeoffCommand(new DefaultDeparture()),
            ac,
            TestDispatch.Context(Random.Shared)
        );
        Output.WriteLine($"[CTO] success={result.Success} message={result.Message}");
        Output.WriteLine($"[CTO] readback terminal={result.PilotReadback?.Speech.Terminal} spoken={result.PilotReadback?.Speech.Tts}");
        return result;
    }

    /// <summary>Ticks the aircraft 10 s with no layout and asserts it is still in <paramref name="holding"/>.</summary>
    protected static void AssertStillHeldAfterTenSeconds(AircraftState ac, HoldingShortPhase holding, RunwayInfo runway)
    {
        for (int i = 0; i < 10; i++)
        {
            var ctx = new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = ac,
                Targets = ac.Targets,
                Category = AircraftCategorization.Categorize(ac.AircraftType),
                DeltaSeconds = 1.0,
                Runway = runway,
                FieldElevation = runway.ElevationFt,
                GroundLayout = null,
                Logger = NullLogger.Instance,
            };
            FlightPhysics.Update(ac, ctx.DeltaSeconds);
            PhaseRunner.Tick(ac, ctx);
        }

        Assert.Same(holding, ac.Phases!.CurrentPhase);
    }

    // ---- CTO {runway}: a takeoff clearance naming a runway (7110.65 3-9-10.d/.e) ----
    /// <summary>Hang guard for a CTO naming another runway to reach its takeoff roll, in simulated seconds.</summary>
    protected const int NamedRunwayTakeoffLimitSeconds = 300;

    /// <summary>How far (ft) an aircraft that stays held may drift from where it stood when the clearance was refused.</summary>
    protected const double StillStandingFt = 1.0;

    /// <summary>
    /// Sends <paramref name="command"/> and asserts the pilot refused it through the unable channel, then that over
    /// <see cref="UnableHoldCheckSeconds"/> the aircraft stays held short of <paramref name="taxiway"/> where it stood, with its assigned
    /// runway, route and (absent) departure clearance unchanged.
    /// </summary>
    protected CommandResult AssertRefusedAndStillHeld(SimulationEngine engine, string taxiway, string command)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        TaxiRoute? routeBefore = aircraft.Ground.AssignedTaxiRoute;
        LatLon positionBefore = aircraft.Position;
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);

        CommandResult result = engine.SendCommand(Callsign, command);
        Output.WriteLine($"[{command}] success={result.Success} message={result.Message}");
        Output.WriteLine($"[{command}] unable terminal={result.PilotUnable?.Terminal} spoken={result.PilotUnable?.Tts}");
        Assert.False(result.Success, $"{command} held short of {taxiway} was accepted: {result.Message}");
        Assert.NotNull(result.PilotUnable);
        Assert.Equal(result.PilotUnable.Terminal, result.Message);

        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.True(IsHoldingShortOf(after, taxiway), $"{Callsign} is no longer holding short of {taxiway}");
        Assert.Same(routeBefore, after.Ground.AssignedTaxiRoute);
        Assert.Null(after.Phases?.DepartureClearance);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
        Assert.Equal("28R", after.Procedure.DepartureRunway);
        double movedFt = GeoMath.DistanceNm(positionBefore, after.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt < StillStandingFt, $"{Callsign} moved {movedFt:F1} ft from the hold short of {taxiway}");
        return result;
    }

    protected static bool IsHoldingShortOf(AircraftState aircraft, string taxiway) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.TargetName: { } target }
        && string.Equals(target, taxiway, StringComparison.OrdinalIgnoreCase);

    /// <summary>Replays to the taxi, clears N45912 <c>TAXI D C HS {taxiway} RWY 28R</c>, ticks it to that hold short and deletes N314WN.</summary>
    protected SimulationEngine EngineHoldingShortOf(string taxiway)
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        Assert.NotNull(recording);
        Assert.NotNull(engine);
        engine.Replay(recording, JustBeforeTaxi);
        string clearance = $"TAXI D C HS {taxiway} RWY 28R";
        CommandResult taxi = engine.SendCommand(Callsign, clearance);
        Assert.True(taxi.Success, $"{clearance} refused: {taxi.Message}");
        TickUntil(engine, a => IsHoldingShortOf(a, taxiway), TaxiToHoldLimitSeconds, $"holding short of {taxiway}");
        Assert.True(engine.SendCommand(ExitingTrafficOnE, "DEL").Success);
        return engine;
    }

    /// <summary>Replays to the taxi, clears N45912 with <paramref name="clearance"/>, deletes N314WN and ticks it to its runway hold short.</summary>
    protected SimulationEngine EngineHoldingShortOfRunway(string clearance) =>
        EngineHoldingShortOfRunway(clearance, HoldShortReason.DestinationRunway);

    /// <summary>
    /// Replays to the taxi, deletes N314WN, clears N45912 with <paramref name="clearance"/> and ticks it to its first runway hold short
    /// held for <paramref name="reason"/>.
    /// </summary>
    protected SimulationEngine EngineHoldingShortOfRunway(string clearance, HoldShortReason reason)
    {
        SimulationEngine engine = EngineTaxiing(clearance);
        TickUntil(
            engine,
            a => a.Phases?.CurrentPhase is HoldingShortPhase holding && (holding.HoldShort.Reason == reason),
            TaxiToHoldLimitSeconds,
            $"holding short ({reason})"
        );
        return engine;
    }

    /// <summary>Replays to the taxi, deletes N314WN and clears N45912 with <paramref name="clearance"/>.</summary>
    protected SimulationEngine EngineTaxiing(string clearance)
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        Assert.NotNull(recording);
        Assert.NotNull(engine);
        engine.Replay(recording, JustBeforeTaxi);
        Assert.True(engine.SendCommand(ExitingTrafficOnE, "DEL").Success);
        CommandResult taxi = engine.SendCommand(Callsign, clearance);
        Assert.True(taxi.Success, $"{clearance} refused: {taxi.Message}");
        return engine;
    }

    /// <summary>Sends <paramref name="command"/>, asserts the pilot refused it with <paramref name="spoken"/>, and returns the result.</summary>
    protected CommandResult AssertRefusedSaying(SimulationEngine engine, string command, string spoken)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        Output.WriteLine($"[{command}] success={result.Success} message={result.Message} spoken={result.PilotUnable?.Tts}");
        Assert.False(result.Success, $"{command} was accepted: {result.Message}");
        Assert.Contains(spoken, result.PilotUnable?.Tts ?? "");
        return result;
    }

    protected static void TickUnableHoldCheck(SimulationEngine engine)
    {
        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }
    }

    /// <summary>Asserts the takeoff clearance <paramref name="cto"/> answered reads back "cleared for takeoff runway 28R at J".</summary>
    protected static void AssertReadsBack28RAtJ(SimulationEngine engine, CommandResult cto)
    {
        PilotSpeechText readback = AppliedCtoReadback(engine, cto);
        Assert.StartsWith("cleared for takeoff runway 28R at J", readback.Terminal);
        Assert.Contains("cleared for takeoff runway two eight right at juliett", readback.Tts);
    }

    /// <summary>The hold N45912 stands at: an explicit hold short of the 28R/10L runway (re-armed by <c>HS 28R</c>), not a taxiway.</summary>
    protected static HoldingShortPhase AssertHeldShortOfExplicitRunwayHold(SimulationEngine engine)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, holding.HoldShort.Reason);
        Assert.Null(GroundCommandHandler.HeldShortTaxiway(aircraft));
        Assert.Contains("28R", holding.HoldShort.TargetName ?? "");
        return holding;
    }

    protected static TaxiRoute? ImplicitRoute(SimulationEngine engine, string taxiway, string runway)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        return GroundCommandHandler.ResolveTaxiRoute(
            aircraft,
            new TaxiCommand([taxiway], [], Expedite: false, DestinationRunway: runway),
            aircraft.Ground.Layout!,
            TestDispatch.EmptyTaxi with
            {
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            }
        );
    }

    /// <summary>
    /// Ticks <paramref name="engine"/> until N45912's route holds short of 28L as its destination, and returns each distinct route it
    /// held on the way (<see cref="RouteSignature"/>), the last being the route to 28L.
    /// </summary>
    protected List<string> RoutesUntilTaxiingFor28L(SimulationEngine engine, string run)
    {
        List<string> routes = [];
        for (int t = 0; t <= TaxiToHoldLimitSeconds + CtoToTakeoffLimitSeconds; t++)
        {
            AircraftState aircraft = engine.FindAircraft(Callsign)!;
            TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
            string signature = RouteSignature(route);
            if ((routes.Count == 0) || (routes[^1] != signature))
            {
                Output.WriteLine($"[{run} {t}s] phase={aircraft.Phases?.CurrentPhase?.Name} queue=[{DescribeQueue(aircraft)}]");
                LogRoute($"{run} route at {t}s", route);
                routes.Add(signature);
            }

            if (route?.HoldShortPoints.Exists(Is28LDestination) == true)
            {
                return routes;
            }

            engine.TickOneSecond();
        }

        AircraftState last = engine.FindAircraft(Callsign)!;
        Assert.Fail(
            $"hung: the {run} run never installed the route to 28L: phase={last.Phases?.CurrentPhase?.Name} ias={last.IndicatedAirspeed:F1} "
                + $"pos=({last.Position.Lat:F6}, {last.Position.Lon:F6}) segment={last.Ground.AssignedTaxiRoute?.CurrentSegmentIndex} "
                + $"queue=[{DescribeQueue(last)}]"
        );
        return routes;
    }

    /// <summary>
    /// Replaces each of <paramref name="aircraft"/>'s queued blocks, none yet applied, by its snapshot round-tripped through JSON, as a
    /// snapshot restore leaves it: the engine rebuilds each one from its serialized facts on the next tick.
    /// </summary>
    protected static void RestoreQueuedBlocksFromTheirSnapshot(AircraftState aircraft)
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        Assert.Equal(2, blocks.Count);
        Assert.All(blocks, b => Assert.False(b.IsApplied, $"{b.Description} already applied before the restore"));
        for (int i = 0; i < blocks.Count; i++)
        {
            string json = JsonSerializer.Serialize(blocks[i].ToSnapshot(), RecordingJsonOptions.Default);
            blocks[i] = CommandBlock.FromSnapshot(JsonSerializer.Deserialize<CommandBlockDto>(json, RecordingJsonOptions.Default)!);
        }
    }

    protected static string DescribeQueue(AircraftState aircraft) =>
        string.Join(" | ", aircraft.Queue.Blocks.Select(b => $"{b.Description} applied={b.IsApplied}"));

    /// <summary>The route's taxiways and hold shorts (target, reason, cleared), or "(none)".</summary>
    protected static string RouteSignature(TaxiRoute? route) =>
        route is null
            ? "(none)"
            : string.Join(" ", route.Segments.Select(s => s.TaxiwayName).Distinct(StringComparer.OrdinalIgnoreCase))
                + " | "
                + string.Join(" ", route.HoldShortPoints.Select(hs => $"{hs.TargetName}:{hs.Reason}:{hs.IsCleared}"));

    protected static bool Is28LDestination(HoldShortPoint hs) =>
        (hs.Reason == HoldShortReason.DestinationRunway) && (hs.TargetName is { } target) && RunwayIdentifier.Parse(target).Contains("28L");

    /// <summary>The installed route runs along J to 28L's bar, its crossing of 28R cleared and no other crossing cleared.</summary>
    protected void AssertImplicitRouteTo28LCrosses28RCleared(SimulationEngine engine)
    {
        TaxiRoute? route = engine.FindAircraft(Callsign)!.Ground.AssignedTaxiRoute;
        LogRoute("implicit taxi to 28L", route);
        Assert.NotNull(route);
        Assert.Contains(route.HoldShortPoints, Is28LDestination);
        Assert.Contains(route.Segments, s => string.Equals(s.TaxiwayName, "J", StringComparison.OrdinalIgnoreCase));
        List<HoldShortPoint> crossings = route.HoldShortPoints.FindAll(hs => hs.Reason == HoldShortReason.RunwayCrossing);
        HoldShortPoint crossing28R = Assert.Single(crossings);
        Assert.Contains("28R", crossing28R.TargetName ?? "");
        Assert.True(crossing28R.IsCleared, "the crossing of 28R on the way to 28L is not cleared");
    }

    /// <summary>
    /// Sends <paramref name="command"/> and asserts it was refused to the controller with no pilot transmission, then that the
    /// aircraft stays held short of <paramref name="taxiway"/> with its queue, route, runway and (absent) clearance unchanged.
    /// </summary>
    protected CommandResult AssertTransmissionRefusedAndStillHeld(SimulationEngine engine, string taxiway, string command)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        TaxiRoute? routeBefore = aircraft.Ground.AssignedTaxiRoute;
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        int queuedBefore = aircraft.Queue.Blocks.Count;

        CommandResult result = engine.SendCommand(Callsign, command);
        Output.WriteLine($"[{command}] success={result.Success} message={result.Message}");
        Assert.False(result.Success, $"{command} held short of {taxiway} was accepted: {result.Message}");
        Assert.Null(result.PilotUnable);
        TickUnableHoldCheck(engine);

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.True(IsHoldingShortOf(after, taxiway), $"{Callsign} is no longer holding short of {taxiway}");
        Assert.Same(routeBefore, after.Ground.AssignedTaxiRoute);
        Assert.Equal(queuedBefore, after.Queue.Blocks.Count);
        Assert.Null(after.Phases?.DepartureClearance);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
        return result;
    }
}
