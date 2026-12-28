using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-4404: a deferred <c>BEHIND X PUSH ...</c> or <c>BEHIND X FOLLOWG Y</c> releases only once X has passed the held aircraft's
/// planned path along X's own route (7110.65 3-7-2.a), as <c>BEHIND X TAXI</c> already does, never on the 60-120 degree heading
/// test. At KOAK an A319 parked on gate 15 (nose 053) pushes onto T, which runs 127/307 past the gate's lead-in; the taxier comes
/// down T from the S junction toward U, perpendicular to the parked aircraft. Nodes are found by geometry and taxiway name, since
/// node ids follow the layout build.
/// </summary>
public class BehindPushPathTests(ITestOutputHelper output)
{
    private const string Held = "DAL2150";
    private const string Taxier = "SWA100";
    private const string Lead = "SWA200";
    private const string TaxierRoute = "TAXI T U W RWY 30";

    /// <summary>T's bearing down past gate 15, toward U, degrees true.</summary>
    private const double DownTDeg = 127.0;

    /// <summary>How far (ft) up T from gate 15's T node the taxier starts, toward the S junction.</summary>
    private const double UpTFt = 390.0;

    /// <summary>How far (ft) down T from gate 15's T node a taxier already past it starts.</summary>
    private const double DownTFt = 130.0;

    /// <summary>The longest (s) a scenario is ticked: a hang guard, never a release time.</summary>
    private const int MaxSeconds = 300;

    /// <summary>How long (s) a target that never moves is watched for a release.</summary>
    private const int StillTargetSeconds = 90;

    /// <summary>Toward, then past: the hold lasts while the taxier comes down T and ends once its tail is past gate 15's T node.</summary>
    [Fact]
    public void PushOntoT_TaxierComingDownT_HoldsUntilItsTailHasPassedThePushPath()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        AircraftState taxier = TaxiDownTFrom(oak, Taxier, -UpTFt);
        Send(oak, Held, $"BEHIND {Taxier} PUSH T");

        double tailPastFt = RunUntilReleased(oak, held, taxier, Gate15OnT(oak), DownTDeg);
        Assert.True(tailPastFt >= 0.0, $"{Held}'s push released with {Taxier}'s tail {-tailPastFt:F0} ft short of gate 15's T node");
    }

    /// <summary>Behind X: a taxier already past the push path on T is no reason to wait.</summary>
    [Fact]
    public void PushOntoT_TaxierAlreadyPastThePushPath_ReleasesAtOnce()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        TaxiDownTFrom(oak, Taxier, DownTFt);
        Send(oak, Held, $"BEHIND {Taxier} PUSH T");

        oak.Engine.TickOneSecond();
        Assert.False(IsHeld(held), $"{Held} still waits on {Taxier}, which is already past its push path");
    }

    /// <summary>
    /// Not at all: a push straight back to the stand's own nose (planned, its goal naming no node) stops on gate 15's lead-in,
    /// short of T, so the taxier never meets its path.
    /// </summary>
    [Fact]
    public void PushFacingStraightBack_PathNeverMeetsTheTaxiersRoute_ReleasesAtOnce()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        TaxiDownTFrom(oak, Taxier, -UpTFt);
        Send(oak, Held, $"BEHIND {Taxier} PUSH FACE NE");

        oak.Engine.TickOneSecond();
        Assert.False(IsHeld(held), $"{Held}'s straight-back push waits on {Taxier}, whose route never meets its path");
    }

    /// <summary>
    /// The planned tow of a push naming no node (<c>PUSH FACE NE</c> off gate 15) is previewed as a path from the stand to the
    /// gate's lead-in node, where the tow ends.
    /// </summary>
    [Fact]
    public void PreviewDeferredHeldPath_PushFacingOffGate15_EndsAtTheLeadInNode()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        ParsedCommand push = Assert.IsType<PushbackCommand>(CommandParser.Parse("PUSH FACE NE").Value);
        TaxiRoute path = Assert.IsType<TaxiRoute>(oak.Engine.PreviewDeferredHeldPath(held, push));
        output.WriteLine($"path: {Describe(path)}");
        GroundNode stand = Gate15(oak);
        Assert.NotEmpty(path.Segments);
        Assert.Equal(stand.Id, path.Segments[0].FromNodeId);
        Assert.Equal(LeadInOf(stand).Id, path.Segments[^1].ToNodeId);
    }

    /// <summary>
    /// The FOLLOWG twin: gate 15's follow of a lead already down T joins it across T, so the follow waits for the taxier coming
    /// down T to pass gate 15's T node, perpendicular as it is.
    /// </summary>
    [Fact]
    public void FollowG_TaxierComingDownT_HoldsUntilItsTailHasPassedTheFollowPath()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        TaxiDownTFrom(oak, Lead, DownTFt);
        AircraftState taxier = TaxiDownTFrom(oak, Taxier, -UpTFt);
        Send(oak, Held, $"BEHIND {Taxier} FOLLOWG {Lead}");

        double tailPastFt = RunUntilReleased(oak, held, taxier, Gate15OnT(oak), DownTDeg);
        Assert.True(tailPastFt >= 0.0, $"{Held}'s follow released with {Taxier}'s tail {-tailPastFt:F0} ft short of gate 15's T node");
    }

    /// <summary>
    /// FOLLOWG with its lead parked: the lead has no path to join yet, so the follow keeps waiting while the taxier comes down T
    /// past gate 15 perpendicular to it, which the heading test took as no conflict.
    /// </summary>
    [Fact]
    public void FollowG_LeadParked_KeepsTheHoldAsTheTaxierPasses()
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        ParkAt(oak, Lead, "B737", "14");
        AircraftState taxier = TaxiDownTFrom(oak, Taxier, -UpTFt);
        Send(oak, Held, $"BEHIND {Taxier} FOLLOWG {Lead}");

        for (int t = 1; t <= StillTargetSeconds; t++)
        {
            oak.Engine.TickOneSecond();
            Assert.True(IsHeld(held), $"{Held}'s follow of parked {Lead} released at t+{t} behind {Taxier}");
        }

        double tailPastFt = TailPastFt(taxier, Gate15OnT(oak), DownTDeg);
        output.WriteLine($"after {StillTargetSeconds} s {Taxier}'s tail is {tailPastFt:F0} ft past gate 15's T node");
        Assert.True(tailPastFt > 0.0, $"{Taxier} never passed gate 15 ({tailPastFt:F0} ft), so the hold was never tested");
    }

    /// <summary>
    /// Parked or holding: a target that drives no route shows nothing passing, so the push keeps waiting however its heading
    /// lies (both sit 60-120 degrees off the held aircraft's nose, which the heading test took as no conflict).
    /// </summary>
    [Theory]
    [InlineData("parked")]
    [InlineData("holding")]
    public void PushOntoT_TargetNotMovingUnderARoute_KeepsTheHold(string kind)
    {
        if (NewOak() is not { } oak)
        {
            return;
        }

        AircraftState held = ParkAt(oak, Held, "A319", "15");
        _ = (kind == "parked") ? ParkAt(oak, Taxier, "B737", "14") : HoldOnT(oak, Taxier, -UpTFt);
        Send(oak, Held, $"BEHIND {Taxier} PUSH T");

        for (int t = 1; t <= StillTargetSeconds; t++)
        {
            oak.Engine.TickOneSecond();
            Assert.True(IsHeld(held), $"{Held}'s push released at t+{t} behind {kind} {Taxier}, which never moved");
        }
    }

    private sealed record Oak(SimulationEngine Engine, AirportGroundLayout Layout);

    private Oak? NewOak()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-behind-push-path",
                ScenarioName = "OAK BEHIND push path",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.All,
            },
        };
        return new Oak(engine, layout);
    }

    private void Send(Oak oak, string callsign, string command)
    {
        CommandResult result = oak.Engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {result.Success} — {result.Message}");
        Assert.True(result.Success, $"'{command}' to {callsign} was refused: {result.Message}");
    }

    /// <summary>Whether <paramref name="held"/> still waits behind its traffic.</summary>
    private static bool IsHeld(AircraftState held) => held.DeferredDispatches.Exists(d => d.GiveWayTarget is not null);

    private static string Describe(TaxiRoute path) => string.Join(", ", path.Segments.Select(g => $"{g.FromNodeId}-{g.ToNodeId} {g.TaxiwayName}"));

    /// <summary>
    /// Ticks until <paramref name="held"/> is released, checking the hold first holds; returns how far (ft) the taxier's tail was
    /// past <paramref name="meet"/> along <paramref name="alongDeg"/> then.
    /// </summary>
    private double RunUntilReleased(Oak oak, AircraftState held, AircraftState taxier, GroundNode meet, double alongDeg)
    {
        Assert.True(TailPastFt(taxier, meet, alongDeg) < 0.0, $"{Taxier} starts with its tail already past node {meet.Id}");
        for (int t = 1; t <= MaxSeconds; t++)
        {
            oak.Engine.TickOneSecond();
            if (!IsHeld(held))
            {
                output.WriteLine($"released at t+{t}: {Taxier}'s tail {TailPastFt(taxier, meet, alongDeg):F0} ft past node {meet.Id}");
                return TailPastFt(taxier, meet, alongDeg);
            }
        }

        double tailPastFt = TailPastFt(taxier, meet, alongDeg);
        Assert.Fail($"{Held} was never released (hang guard {MaxSeconds} s); {Taxier}'s tail ends {tailPastFt:F0} ft past node {meet.Id}");
        return double.NaN;
    }

    /// <summary>How far (ft) <paramref name="taxier"/>'s tail is past <paramref name="meet"/> along <paramref name="alongDeg"/>.</summary>
    private static double TailPastFt(AircraftState taxier, GroundNode meet, double alongDeg) =>
        (GeoMath.AlongTrackDistanceNm(taxier.Position, meet.Position, new TrueHeading(alongDeg)) * GeoMath.FeetPerNm)
        - (AircraftLength.ResolveFt(taxier.AircraftType) / 2.0);

    private static GroundNode Gate15(Oak oak) =>
        oak.Layout.FindParkingByName("15") ?? throw new InvalidOperationException("OAK layout has no parking named '15'");

    /// <summary>The node at the far end of <paramref name="stand"/>'s lead-in edge.</summary>
    private static GroundNode LeadInOf(GroundNode stand) => Assert.Single(stand.Edges).OtherNode(stand);

    /// <summary>The T node gate 15's lead-in reaches: the node a straight edge from the lead-in node joins that carries T.</summary>
    private static GroundNode Gate15OnT(Oak oak)
    {
        GroundNode stand = Gate15(oak);
        GroundNode leadIn = LeadInOf(stand);
        return leadIn
                .Edges.OfType<GroundEdge>()
                .Select(e => e.OtherNode(leadIn))
                .Where(n => (n.Id != stand.Id) && n.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway("T")))
                .MinBy(n => GeoMath.DistanceNm(n.Position, leadIn.Position))
            ?? throw new InvalidOperationException("gate 15's lead-in joins no T node");
    }

    /// <summary>
    /// The node on <paramref name="taxiway"/> nearest <paramref name="ft"/> from <paramref name="from"/> toward
    /// <paramref name="bearingDeg"/>, within 25 degrees of that bearing.
    /// </summary>
    private static GroundNode NodeAlong(Oak oak, GroundNode from, string taxiway, double bearingDeg, double ft) =>
        oak.Layout.Nodes.Values.Where(n =>
                (n.Id != from.Id)
                && n.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway(taxiway))
                && (GeoMath.AbsBearingDifference(GeoMath.BearingTo(from.Position, n.Position), bearingDeg) <= 25.0)
            )
            .MinBy(n => Math.Abs((GeoMath.DistanceNm(from.Position, n.Position) * GeoMath.FeetPerNm) - ft))
        ?? throw new InvalidOperationException($"no {taxiway} node {ft:F0} ft from node {from.Id} toward {bearingDeg:F0}");

    /// <summary>The T node <paramref name="offsetFt"/> down T (negative: up T) from gate 15's T node.</summary>
    private static GroundNode OnT(Oak oak, double offsetFt) =>
        NodeAlong(oak, Gate15OnT(oak), "T", (offsetFt >= 0.0) ? DownTDeg : DownTDeg + 180.0, Math.Abs(offsetFt));

    private static AircraftState ParkAt(Oak oak, string callsign, string type, string stand)
    {
        GroundNode parking = oak.Layout.FindParkingByName(stand) ?? throw new InvalidOperationException($"OAK layout has no parking named '{stand}'");
        AircraftState aircraft = NewAircraft(callsign, type, parking.Position, parking.TrueHeading ?? new TrueHeading(0));
        aircraft.Phases!.Add(new AtParkingPhase());
        aircraft.Ground.ParkingSpot = stand;
        return Start(oak, aircraft);
    }

    /// <summary>A B737 holding on T <paramref name="offsetFt"/> from gate 15's T node (<see cref="OnT"/>), facing down T.</summary>
    private static AircraftState HoldOnT(Oak oak, string callsign, double offsetFt)
    {
        GroundNode node = OnT(oak, offsetFt);
        AircraftState aircraft = NewAircraft(callsign, "B737", node.Position, DownTFrom(node));
        aircraft.Phases!.Add(new HoldingInPositionPhase());
        return Start(oak, aircraft);
    }

    private AircraftState TaxiDownTFrom(Oak oak, string callsign, double offsetFt)
    {
        AircraftState aircraft = HoldOnT(oak, callsign, offsetFt);
        Send(oak, callsign, TaxierRoute);
        return aircraft;
    }

    /// <summary>The heading down T at <paramref name="node"/>: toward its T neighbour nearer U.</summary>
    private static TrueHeading DownTFrom(GroundNode node)
    {
        GroundNode next = node
            .Edges.OfType<GroundEdge>()
            .Where(e => e.MatchesTaxiway("T"))
            .Select(e => e.OtherNode(node))
            .MinBy(n => GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, n.Position), DownTDeg))!;
        return new TrueHeading(GeoMath.BearingTo(node.Position, next.Position));
    }

    private static AircraftState NewAircraft(string callsign, string type, LatLon position, TrueHeading heading) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = position,
            TrueHeading = heading,
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };

    private static AircraftState Start(Oak oak, AircraftState aircraft)
    {
        aircraft.Phases!.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, oak.Layout));
        aircraft.Ground.Layout = oak.Layout;
        oak.Engine.World.AddAircraft(aircraft);
        return aircraft;
    }
}
