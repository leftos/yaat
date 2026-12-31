using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The TAXI readback of an aircraft leaving a runway by its exit says nothing of the bar it leaves that runway by, as the controller's
/// words say nothing of it, unless the controller did clear it across that runway. A crossing under way is said, once. At KOAK, on B:
/// 28R is north of 28L.
/// </summary>
public class TaxiLeavingBarReadbackTests(ITestOutputHelper output)
{
    private AircraftState? _aircraft;

    public enum Leaving
    {
        Exiting,
        HoldingAfterExit,
        MidCrossing,
    }

    [Theory]
    [InlineData(Leaving.Exiting)]
    [InlineData(Leaving.HoldingAfterExit)]
    public void ExitingArrival_TaxiReadbackSaysNothingOfTheRunwayItLeaves(Leaving leaving) => AssertSaysNothingOf28R(leaving);

    [Fact]
    public void MidCrossing_TaxiReadbackSaysTheCrossingOnce() => AssertSaidOnce(IssueAndReadBack(Leaving.MidCrossing, true, "TAXI B C"), "28R");

    [Fact]
    public void TaxiWithCrossKeyword_SaysTheCrossing() =>
        AssertSaidOnce(IssueAndReadBack(Leaving.HoldingAfterExit, true, "TAXI B C, CROSS 28R"), "28R");

    [Fact]
    public void TaxiThenCross_SaysTheCrossingOnce() => AssertSaidOnce(IssueAndReadBack(Leaving.HoldingAfterExit, true, "TAXI B C; CROSS 28R"), "28R");

    /// <summary>Clear of 28R on its south side, the route goes back across it: a crossing that the TAXI does not clear.</summary>
    [Fact]
    public void RouteBackOverTheRunwayJustLeft_SaysHoldShortOfIt()
    {
        PilotTransmission readback = IssueAndReadBack(Leaving.HoldingAfterExit, false, "TAXI B C", clearOfRunway: true);
        Assert.Contains("hold short of runway 28R", readback.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("cross runway 28R", readback.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AutoCrossedOtherRunway_IsSaid()
    {
        PilotTransmission readback = IssueAndReadBack(Leaving.HoldingAfterExit, false, "TAXI B W", autoCross: AutoCrossRunwayMode.All);
        AssertSaidOnce(readback, "28L");
        Assert.DoesNotContain("28R", readback.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("two eight right", readback.SpeechText, StringComparison.Ordinal);
    }

    private void AssertSaysNothingOf28R(Leaving leaving)
    {
        PilotTransmission readback = IssueAndReadBack(leaving, true, "TAXI B C");
        // The route does start across 28R's own bar: there is a crossing the readback could have said.
        TaxiRoute route = Assert.IsType<TaxiRoute>(_aircraft?.Ground.AssignedTaxiRoute);
        Assert.Contains(route.HoldShortPoints, bar => HoldShortAnnotator.TargetMatches(bar.TargetName, "28R"));
        Assert.DoesNotContain("28R", readback.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("two eight right", readback.SpeechText, StringComparison.Ordinal);
    }

    private static void AssertSaidOnce(PilotTransmission readback, string runway)
    {
        string spoken = "cross runway two eight " + (runway.EndsWith('R') ? "right" : "left");
        Assert.Single(readback.SpeechText.Split(spoken).Skip(1));
        Assert.Single(readback.Text.Split(runway).Skip(1));
    }

    /// <summary>
    /// An aircraft on B leaving 28R, northbound or southbound, is given <paramref name="command"/>; the pilot's readback. It is on
    /// the runway side of its exit bar unless <paramref name="clearOfRunway"/> puts it beyond the bar.
    /// </summary>
    private PilotTransmission IssueAndReadBack(
        Leaving leaving,
        bool northbound,
        string command,
        bool clearOfRunway = false,
        AutoCrossRunwayMode autoCross = AutoCrossRunwayMode.Off
    )
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = groundData.GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");
        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, autoCross);
        AircraftState aircraft = OnBLeaving28R(layout, leaving, northbound, clearOfRunway);
        engine.World.AddAircraft(aircraft);
        _aircraft = aircraft;

        CommandResult result = engine.SendCommand(aircraft.Callsign, command);

        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
        output.WriteLine($"message: {result.Message}");
        PilotTransmission readback = Assert.Single(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        output.WriteLine($"readback: {readback.Text} / {readback.SpeechText}");
        return readback;
    }

    private static AircraftState OnBLeaving28R(AirportGroundLayout layout, Leaving leaving, bool northbound, bool clearOfRunway)
    {
        List<GroundNode> bars =
        [
            .. layout
                .Nodes.Values.Where(node => node.Type == GroundNodeType.RunwayHoldShort)
                .Where(node => (node.RunwayId is { } id) && id.Contains("28R") && node.Edges.Any(edge => edge.MatchesTaxiway("B")))
                .OrderBy(node => node.Position.Lat),
        ];
        Assert.Equal(2, bars.Count);
        (GroundNode entry, GroundNode exit) = northbound ? (bars[0], bars[1]) : (bars[1], bars[0]);
        // Just past the centreline toward the exit bar, or beyond the bar.
        double along = clearOfRunway ? 1.25 : 0.55;
        var position = new LatLon(
            entry.Position.Lat + ((exit.Position.Lat - entry.Position.Lat) * along),
            entry.Position.Lon + ((exit.Position.Lon - entry.Position.Lon) * along)
        );
        var heading = new TrueHeading(GeoMath.BearingTo(entry.Position, exit.Position));
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R");
        Phase phase = leaving switch
        {
            Leaving.Exiting => new RunwayExitPhase(),
            Leaving.HoldingAfterExit => new HoldingAfterExitPhase("28R", "B", exit.Id, heldShortOfRunway: null),
            Leaving.MidCrossing => new CrossingRunwayPhase(entry.Id, exit.Id, "28R"),
            _ => throw new ArgumentOutOfRangeException(nameof(leaving), leaving, null),
        };
        var aircraft = new AircraftState
        {
            Callsign = "N1259",
            AircraftType = "C172",
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "LAX", Destination = "OAK" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = "B";
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return aircraft;
    }
}
