using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A TAXI that does not name the taxiway the aircraft stands on: N1560U, a C172 held short of 15/33 on D at OAK, facing 264.
/// D and F share no junction and meet only straight over 15/33, so <c>TAXI F</c> reads as <c>TAXI D F</c>; the answer once said
/// "Holding short of K" while the route turned round and drove K.
/// </summary>
public sealed partial class TaxiFromTheOccupiedTaxiwayTests(ITestOutputHelper output)
{
    private const string BundlePath = "TestData/oak-taxi-f-from-d-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N1560U";
    private const int SnapshotSeconds = 1265;
    private const double HeldHeadingDeg = 264.0;
    private const int MaxSeconds = 600;

    private sealed record Held(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout, int BarNodeId);

    private Held RestoreAtTheDBar()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        using RecordingArchive archive =
            RecordingLoader.OpenArchive(BundlePath) ?? throw new InvalidOperationException($"{BundlePath} is not present");
        var groundData = RecordingGroundData.VersionPinned(BundlePath, "the restored hold and its route name the recorded layout's nodes");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        TimedSnapshot snapshot = Assert.IsType<TimedSnapshot>(archive.ReadSnapshotAt(SnapshotSeconds));
        Assert.Equal(SnapshotSeconds, (int)snapshot.ElapsedSeconds);
        engine.RestoreFromSnapshot(snapshot.State);

        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(aircraft.Ground.Layout);
        Assert.Equal("D", aircraft.Ground.CurrentTaxiway);
        Assert.Contains("33", hold.HoldShort.TargetName, StringComparison.Ordinal);
        Assert.InRange(GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, HeldHeadingDeg), 0.0, 15.0);
        return new Held(engine, aircraft, layout, hold.HoldShort.NodeId);
    }

    private CommandResult Send(Held held, string command)
    {
        CommandResult result = held.Engine.SendCommand(Callsign, command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        return result;
    }

    private static bool DrivesStraight(TaxiRouteSegment segment, string taxiway) =>
        (segment.Edge.Edge is not GroundArc) && segment.Edge.Edge.MatchesTaxiway(taxiway);

    /// <summary>D, then the virtual straight-over leg, then F, to OLD1, with K nowhere on it.</summary>
    private TaxiRoute AssertStraightOverToOld1(Held held, CommandResult result)
    {
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("Holding short of K", result.Message, StringComparison.Ordinal);
        TaxiRoute route = Assert.IsType<TaxiRoute>(held.Aircraft.Ground.AssignedTaxiRoute);
        output.WriteLine($"{route.ToSummary()}: {string.Join(" ", route.Segments.Select(s => $"{s.TaxiwayName}@{s.ToNodeId}"))}");

        int lastD = route.Segments.FindLastIndex(s => s.Edge.Edge.MatchesTaxiway("D"));
        int over = route.Segments.FindIndex(s => VirtualNode.IsVirtualEdge(s.Edge.Edge));
        int firstF = route.Segments.FindIndex(s => DrivesStraight(s, "F"));
        Assert.True((lastD >= 0) && (over >= 0) && (over < firstF), $"D ends at {lastD}, straight over at {over}, F starts at {firstF}");
        Assert.True(lastD < firstF, $"D is driven at {lastD}, after F starts at {firstF}");
        Assert.DoesNotContain(route.Segments, s => s.Edge.Edge.MatchesTaxiway("K"));
        Assert.Equal(held.Layout.FindParkingByName("OLD1")?.Id, route.Segments[^1].ToNodeId);
        return route;
    }

    [Fact]
    public void CrossTaxiF_FromTheDBar_GoesStraightOverOntoF()
    {
        Held held = RestoreAtTheDBar();

        TaxiRoute route = AssertStraightOverToOld1(held, Send(held, "CROSS, TAXI F @OLD1"));

        HoldShortPoint cleared = Assert.Single(route.HoldShortPoints, h => (h.Reason == HoldShortReason.RunwayCrossing) && h.IsCleared);
        Assert.Equal(held.BarNodeId, cleared.NodeId);

        int leadIn = route.Segments.FindLastIndex(s => DrivesStraight(s, "F")) + 1;
        int firstF = route.Segments.FindIndex(s => DrivesStraight(s, "F"));
        double widestTurnDeg = 0.0;
        bool reached = false;
        for (int second = 0; (second < MaxSeconds) && !reached; second++)
        {
            held.Engine.TickOneSecond();
            int segment = held.Aircraft.Ground.AssignedTaxiRoute?.CurrentSegmentIndex ?? route.Segments.Count;
            if (segment < firstF)
            {
                widestTurnDeg = Math.Max(widestTurnDeg, GeoMath.AbsBearingDifference(held.Aircraft.TrueHeading.Degrees, HeldHeadingDeg));
            }

            reached = segment >= leadIn;
        }

        output.WriteLine($"widest turn off {HeldHeadingDeg:F0} before F: {widestTurnDeg:F1} deg; reached OLD1's lead-in: {reached}");
        Assert.True(reached, $"not on OLD1's lead-in after {MaxSeconds} s; phase {held.Aircraft.Phases?.CurrentPhase?.Name}");
        Assert.InRange(widestTurnDeg, 0.0, 90.0);
    }

    /// <summary>In a solo session, where a TAXI alone never clears the crossing the aircraft holds at.</summary>
    [Fact]
    public void TaxiF_FromTheDBar_InASoloSession_StaysHeldShortOf1533()
    {
        Held held = RestoreAtTheDBar();
        held.Engine.Scenario!.SoloTrainingMode = true;
        LatLon before = held.Aircraft.Position;

        TaxiRoute route = AssertStraightOverToOld1(held, Send(held, "TAXI F @OLD1"));

        Assert.DoesNotContain(route.HoldShortPoints, h => h.IsCleared);
        for (int second = 0; second < 30; second++)
        {
            held.Engine.TickOneSecond();
        }

        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(held.Aircraft.Phases?.CurrentPhase);
        Assert.Equal(held.BarNodeId, hold.HoldShort.NodeId);
        Assert.Contains("33", hold.HoldShort.TargetName, StringComparison.Ordinal);
        Assert.InRange(GeoMath.DistanceNm(before, held.Aircraft.Position) * GeoMath.FeetPerNm, 0.0, 5.0);
    }

    /// <summary>
    /// B and E are reached only by turning round on D and driving C, which the clearance does not name. F lies straight over
    /// 15/33, so what 28R lacks is the way on from F. D and B share no junction, so naming D first does not join them.
    /// </summary>
    [Theory]
    [InlineData("TAXI B RWY 28R", "Unable, route to B from D needs C, not in clearance")]
    [InlineData("TAXI E RWY 28R", "Unable, route to E from D needs C, not in clearance")]
    [InlineData("TAXI F RWY 28R", "Unable, route to RWY 28R needs C, not in clearance")]
    [InlineData("TAXI D B RWY 28R", "Unable, D and B do not connect, request taxi instructions")]
    public void TaxiOnlyByTurningBack_FromTheDBar_IsRefusedAndStays(string command, string refusal)
    {
        Held held = RestoreAtTheDBar();
        TaxiRoute? routeBefore = held.Aircraft.Ground.AssignedTaxiRoute;
        LatLon before = held.Aircraft.Position;

        CommandResult result = Send(held, command);

        Assert.False(result.Success, result.Message);
        Assert.StartsWith(refusal, result.Message, StringComparison.Ordinal);
        Assert.Same(routeBefore, held.Aircraft.Ground.AssignedTaxiRoute);
        for (int second = 0; second < 30; second++)
        {
            held.Engine.TickOneSecond();
        }

        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(held.Aircraft.Phases?.CurrentPhase);
        Assert.Equal(held.BarNodeId, hold.HoldShort.NodeId);
        Assert.False(hold.HoldShort.IsCleared);
        Assert.InRange(GeoMath.DistanceNm(before, held.Aircraft.Position) * GeoMath.FeetPerNm, 0.0, 5.0);
    }

    /// <summary>Whether the route starts off behind the aircraft and drives a taxiway neither cleared nor occupied before the cleared one.</summary>
    private static bool TurnsBackOverUnnamed(Held held, TaxiRoute route, string cleared, MovementAreaClassification classification)
    {
        var named = new HashSet<string>([cleared, "D"], StringComparer.OrdinalIgnoreCase);
        bool turnsBack = GeoMath.AbsBearingDifference(held.Aircraft.TrueHeading.Degrees, route.Segments[0].Edge.DepartureBearing) > 90.0;
        return turnsBack
            && route
                .Segments.TakeWhile(s => !DrivesStraight(s, cleared))
                .Where(s => s.Edge.Edge is not GroundArc)
                .SelectMany(s => SegmentExpander.EdgeNames(s.Edge.Edge))
                .Any(name => SegmentExpander.IsUnclearedMovementAreaName(name, named, classification));
    }

    /// <summary>
    /// Every movement-area taxiway of OAK cleared alone from the D bar, to OLD1 and to 28R: an accepted answer that names a
    /// taxiway as not in the clearance never comes with a route that drives it, and no accepted route turns the aircraft back
    /// over a taxiway neither cleared nor occupied to reach the cleared one.
    /// </summary>
    [Fact]
    public void AnyTaxiwayFromTheDBar_NeverDrivesTheTaxiwayItHoldsShortOf()
    {
        Held held = RestoreAtTheDBar();
        var classification = MovementAreaClassification.For(held.Layout);
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> taxiways =
        [
            .. held
                .Layout.AllTaxiwayNames.Where(name => !name.Contains(" - "))
                .Where(name => SegmentExpander.IsUnclearedMovementAreaName(name, none, classification))
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
        Assert.Contains("F", taxiways);

        int heldShort = 0;
        List<string> offenders = [];
        foreach (string taxiway in taxiways)
        {
            var toStand = new TaxiCommand(Path: [taxiway], HoldShorts: [], Expedite: false, DestinationParking: "OLD1");
            var toRunway = new TaxiCommand(Path: [taxiway], HoldShorts: [], Expedite: false, DestinationRunway: "28R");
            foreach (TaxiCommand taxi in new[] { toStand, toRunway })
            {
                var copy = AircraftState.FromSnapshot(held.Aircraft.ToSnapshot(), held.Layout);
                CommandResult result = GroundCommandHandler.TryTaxi(copy, taxi, held.Layout);
                TaxiRoute? route = result.Success ? copy.Ground.AssignedTaxiRoute : null;
                string row =
                    $"TAXI {taxiway} {taxi.DestinationParking ?? taxi.DestinationRunway}: {result.Success} | {result.Message} | "
                    + string.Join(" ", route?.Segments.Select(s => $"{s.TaxiwayName}@{s.ToNodeId}") ?? []);
                output.WriteLine(row);
                if ((route is not null) && TurnsBackOverUnnamed(held, route, taxiway, classification))
                {
                    offenders.Add($"turns back: {row}");
                }

                if ((route is null) || (NotInClearance().Match(result.Message ?? "") is not { Success: true } match))
                {
                    continue;
                }

                heldShort++;
                if (route.Segments.Any(s => DrivesStraight(s, match.Groups[1].Value)))
                {
                    offenders.Add(row);
                }
            }
        }

        output.WriteLine($"{heldShort} answers hold short of a taxiway not in the clearance");
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
        Assert.True(heldShort > 0, "no accepted answer holds short of a taxiway, so none was checked");
    }

    private static AirportGroundLayout LayoutOf(string airport)
    {
        TestVnasData.EnsureInitialized();
        return Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));
    }

    private CommandResult Taxi(AircraftState aircraft, TaxiCommand taxi)
    {
        CommandResult result = GroundCommandHandler.TryTaxi(aircraft, taxi, aircraft.Ground.Layout);
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        output.WriteLine($"{string.Join(" ", taxi.Path)}: success={result.Success} message={result.Message} route={route?.ToSummary()}");
        return result;
    }

    /// <summary>
    /// Nose-in on MTN5, facing away from the way out: B is reached only over R, which the clearance does not name. An aircraft on a
    /// stand has to turn round to leave it, so that is no reason to refuse; it holds before R.
    /// </summary>
    [Fact]
    public void NoseInOnAStand_NeedingAnUnnamedTaxiway_HoldsShortOfIt()
    {
        AirportGroundLayout layout = LayoutOf("OAK");
        GroundNode stand = Assert.IsType<GroundNode>(layout.FindParkingByName("MTN5"));
        double noseInDeg = Assert.IsType<TrueHeading>(stand.TrueHeading).Degrees;
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "OAK", stand, noseInDeg);
        aircraft.Ground.ParkingSpot = stand.Name;

        CommandResult result = Taxi(aircraft, new TaxiCommand(Path: ["B"], HoldShorts: [], Expedite: false, DestinationParking: "MTN7"));

        Assert.True(result.Success, result.Message);
        Assert.Contains("Holding short of R: route to @MTN7 needs R, not in clearance", result.Message, StringComparison.Ordinal);
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        Assert.True(GeoMath.AbsBearingDifference(noseInDeg, route.Segments[0].Edge.DepartureBearing) > 90.0, "the route does not turn the aircraft");
        Assert.DoesNotContain(route.Segments, s => DrivesStraight(s, "R"));
    }

    /// <summary>
    /// MIA's L11 and M11 lie across a runway from each other with no straight-over leg between them, so <c>TAXI M11</c> is not read as
    /// <c>TAXI L11 M11</c>, which would run along the centreline.
    /// </summary>
    [Fact]
    public void TaxiM11_FromL11AtMiami_IsNotReadAsL11M11()
    {
        AirportGroundLayout layout = LayoutOf("MIA");
        GroundNode spot = layout.GetNodesOnTaxiway("L11").Single(n => n.Type == GroundNodeType.Spot);
        IGroundEdge along = spot.Edges.Single(e => (e is GroundEdge) && e.MatchesTaxiway("L11"));
        double heading = GeoMath.BearingTo(spot.Position, along.OtherNode(spot).Position);
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "MIA", spot, heading);
        aircraft.Ground.CurrentTaxiway = "L11";

        CommandResult result = Taxi(aircraft, new TaxiCommand(Path: ["M11"], HoldShorts: [], Expedite: false, DestinationParking: null));

        Assert.False(result.Success, result.Message);
        Assert.StartsWith("Cannot taxi via M11 from the aircraft's position", result.Message, StringComparison.Ordinal);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
    }

    /// <summary>
    /// On B, 20 ft past its end on W and rolling away from it: W leaves that end square to the nose, but the aircraft has to turn
    /// back to get there.
    /// </summary>
    [Fact]
    public void JustPastAJunction_NeedingTheUnnamedTaxiwayBehind_IsRefused()
    {
        AirportGroundLayout layout = LayoutOf("OAK");
        GroundNode junction = layout.Nodes[18];
        GroundEdge ahead = junction.Edges.OfType<GroundEdge>().Single(e => e.MatchesTaxiway("B"));
        double heading = GeoMath.BearingTo(junction.Position, ahead.OtherNode(junction).Position);
        Assert.Contains(
            junction.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway("W")),
            e => GeoMath.AbsBearingDifference(heading, GeoMath.BearingTo(junction.Position, e.OtherNode(junction).Position)) <= 90.0
        );
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "OAK", junction, heading);
        aircraft.Position = GeoMath.ProjectPoint(junction.Position, new TrueHeading(heading), 20.0 / GeoMath.FeetPerNm);
        aircraft.Ground.CurrentTaxiway = "B";

        CommandResult result = Taxi(aircraft, new TaxiCommand(Path: ["W4"], HoldShorts: [], Expedite: false, DestinationParking: null));

        Assert.False(result.Success, result.Message);
        Assert.StartsWith("Unable, route to W4 from B needs W, not in clearance", result.Message, StringComparison.Ordinal);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
    }

    /// <summary>
    /// Nosed away from W4 on W, just past its junction with W5: W5's own end stands beside the first feet of W, and the way back is
    /// judged there as it is further on. A B738 has no room to turn about on W; a C172 has, and the route says it does.
    /// </summary>
    [Theory]
    [InlineData("B738", 24)]
    [InlineData("B738", 34)]
    [InlineData("B738", 44)]
    [InlineData("C172", 24)]
    [InlineData("C172", 34)]
    [InlineData("C172", 44)]
    public void TurningBackOnW_BesideW5_IsJudgedAsFurtherOn(string type, int feetPastW5)
    {
        AirportGroundLayout layout = LayoutOf("OAK");

        string beside = TaxiW4FromPastW5(layout, type, feetPastW5);
        string furtherOn = TaxiW4FromPastW5(layout, type, 60);

        Assert.Equal(furtherOn, beside);
        Assert.Contains(type == "B738" ? "no room to turn around on W" : nameof(TaxiTurnAboutShape.FromFarEnd), beside, StringComparison.Ordinal);
    }

    private string TaxiW4FromPastW5(AirportGroundLayout layout, string type, int feetPastW5)
    {
        GroundNode junction = layout.Nodes[20];
        Assert.Contains(junction.Edges, e => e.MatchesTaxiway("W5"));
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "OAK", junction, 310.0);
        aircraft.AircraftType = type;
        aircraft.Position = GeoMath.ProjectPoint(junction.Position, aircraft.TrueHeading, feetPastW5 / GeoMath.FeetPerNm);
        aircraft.Ground.CurrentTaxiway = "W";

        CommandResult result = Taxi(aircraft, new TaxiCommand(Path: ["W4"], HoldShorts: [], Expedite: false, DestinationParking: null));
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        return $"{result.Success} {result.Message} | {route?.TurnAboutShape} toward {route?.TurnAboutTargetNodeId} {route?.ToSummary()}";
    }

    /// <summary>
    /// On L, with L named first: naming it clears turning about on it, so the F it needs on the way to F1 is no reason to refuse. The
    /// aircraft taxis along L and holds before F.
    /// </summary>
    [Fact]
    public void OccupiedTaxiwayNamedFirst_NeedingAnUnnamedOneFurtherOn_HoldsShortOfIt()
    {
        AirportGroundLayout layout = LayoutOf("SFO");
        GroundNode behind = layout.Nodes[319];
        GroundEdge along = behind.Edges.OfType<GroundEdge>().Single(e => e.MatchesTaxiway("L") && (e.OtherNode(behind).Id == 318));
        double heading = GeoMath.BearingTo(behind.Position, along.OtherNode(behind).Position);
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "SFO", behind, heading);
        aircraft.Position = GeoMath.ProjectPoint(behind.Position, new TrueHeading(heading), 20.0 / GeoMath.FeetPerNm);
        aircraft.Ground.CurrentTaxiway = "L";

        CommandResult result = Taxi(aircraft, new TaxiCommand(Path: ["L", "F1"], HoldShorts: [], Expedite: false, DestinationRunway: "28L"));

        Assert.True(result.Success, result.Message);
        Assert.Contains("Holding short of F: route to RWY 28L needs F, not in clearance", result.Message, StringComparison.Ordinal);
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        Assert.DoesNotContain(route.Segments, s => DrivesStraight(s, "F"));
        Assert.Contains(route.HoldShortPoints, h => (h.NodeId == route.Segments[^1].ToNodeId) && !h.IsCleared);
    }

    [GeneratedRegex(@"Holding short of [^:]+: route to .+? needs (\S+), not in clearance")]
    private static partial Regex NotInClearance();
}
