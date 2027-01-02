using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A <c>TAXI</c> that names no runway assigns none at OAK, whether it ends at a runway's bar or holds short of it, and keeps the departure
/// runway assigned before. With none assigned a bare <c>CTO</c> or <c>LUAW</c> asks for the runway, and one naming either end of the bar's
/// runway is taken for that end.
/// </summary>
public sealed class OakTaxiAssignsNoRunwayTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    private const string HoldShortTaxi = "TAXI D J HS 28R";

    /// <summary>A taxi whose route ends at 28R's bar on J with no hold short given; <see cref="Command"/> puts the bar's node in.</summary>
    private const string TaxiToTheBar = "TAXI D J #bar";

    [Theory]
    [InlineData(HoldShortTaxi)]
    [InlineData(TaxiToTheBar)]
    public void ATaxiNamingNoRunway_AssignsNone_AndABareClearanceAtTheBarAsksForIt(string taxi)
    {
        SimulationEngine engine = Assert.IsType<SimulationEngine>(NewPrefixEngine());
        string? departureRunwayBefore = engine.FindAircraft(Callsign)!.Procedure.DepartureRunway;
        Assert.True(engine.SendCommand(Callsign, Command(engine, taxi)).Success);
        AssertRunways(engine, null, departureRunwayBefore);

        AtTheBar(engine);

        AssertAsksForTheRunway(engine, "CTO", departureRunwayBefore);
        AssertAsksForTheRunway(engine, "LUAW", departureRunwayBefore);
    }

    [Theory]
    [InlineData(HoldShortTaxi, "CTO 28R", "28R")]
    [InlineData(HoldShortTaxi, "CTO 10L", "10L")]
    [InlineData(HoldShortTaxi, "LUAW 28R", "28R")]
    [InlineData(HoldShortTaxi, "LUAW 10L", "10L")]
    [InlineData(TaxiToTheBar, "CTO 28R", "28R")]
    [InlineData(TaxiToTheBar, "CTO 10L", "10L")]
    public void AtTheBar_AClearanceNamingEitherEnd_IsTakenForIt(string taxi, string clearance, string runway)
    {
        SimulationEngine engine = Assert.IsType<SimulationEngine>(NewPrefixEngine());
        Assert.True(engine.SendCommand(Callsign, Command(engine, taxi)).Success);
        AtTheBar(engine);
        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.AssignedRunway);

        SendCto(engine, clearance);

        AssertRunways(engine, runway, runway);
    }

    [Theory]
    [InlineData(HoldShortTaxi)]
    [InlineData(TaxiToTheBar)]
    public void ARunwayAssignedBefore_IsKept_AndABareClearanceIsForIt(string taxi)
    {
        SimulationEngine engine = EngineTaxiing("TAXI D J RWY 28R");
        Assert.True(engine.SendCommand(Callsign, "RWY 28R").Success);

        Assert.True(engine.SendCommand(Callsign, Command(engine, taxi)).Success);
        AssertRunways(engine, "28R", "28R");

        SendCto(AtTheBar(engine), "CTO");
        AssertRunways(engine, "28R", "28R");
    }

    [Theory]
    [InlineData("CTO", "28R")]
    [InlineData("CTO", "10L")]
    [InlineData("LUAW", "28R")]
    [InlineData("LUAW", "10L")]
    public void Taxiing_ABareClearanceIsRefused_AndOneNamingEitherEndIsStoredForIt(string clearance, string runway)
    {
        SimulationEngine engine = EngineTaxiing(HoldShortTaxi);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        string? departureRunwayBefore = aircraft.Procedure.DepartureRunway;

        AssertAsksForTheRunway(engine, clearance, departureRunwayBefore);
        Assert.Null(aircraft.Phases?.DepartureClearance);

        SendCto(engine, $"{clearance} {runway}");
        Assert.NotNull(aircraft.Phases?.DepartureClearance);
        AssertRunways(engine, runway, runway);
    }

    /// <summary>A runway that is not the bar's draws the pilot's query, and nothing is assigned.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClearanceNamingAnotherRunway_IsQueried_AndAssignsNothing(bool atTheBar)
    {
        SimulationEngine engine = EngineTaxiing(HoldShortTaxi);
        string? departureRunwayBefore = engine.FindAircraft(Callsign)!.Procedure.DepartureRunway;
        if (atTheBar)
        {
            AtTheBar(engine);
        }

        AssertRefusedSaying(engine, "CTO 28L", "confirm runway two eight left");

        AssertRunways(engine, null, departureRunwayBefore);
        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.DepartureClearance);
    }

    [Theory]
    [InlineData("CTO 28R", "28R")]
    [InlineData("CTO 10L", "10L")]
    [InlineData("LUAW 28R", "28R")]
    public void InPositionOnThePavement_AClearanceNamingTheRunway_IsTaken(string clearance, string runway)
    {
        SimulationEngine engine = InPositionOn28R();

        SendCto(engine, clearance);

        AssertRunways(engine, runway, runway);
    }

    [Theory]
    [InlineData("CTO")]
    [InlineData("CTO 33")]
    public void InPositionOnThePavement_AClearanceNotNamingTheRunway_IsRefused_AndAssignsNothing(string clearance)
    {
        SimulationEngine engine = InPositionOn28R();
        string? departureRunwayBefore = engine.FindAircraft(Callsign)!.Procedure.DepartureRunway;

        Assert.False(engine.SendCommand(Callsign, clearance).Success);

        AssertRunways(engine, null, departureRunwayBefore);
        Assert.IsType<HoldingInPositionPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);
    }

    /// <summary>A line-up clearance refused at a taxiway hold short leaves the aircraft held there.</summary>
    [Fact]
    public void AtATaxiwayHold_ARefusedLineUp_KeepsTheAircraftHeld()
    {
        SimulationEngine engine = EngineTaxiing("TAXI D C E HS J RWY 28R");
        TickUntil(engine, a => IsHoldingShortOf(a, "J"), TaxiToHoldLimitSeconds, "holding short of J");
        engine.FindAircraft(Callsign)!.Phases!.AssignedRunway = null;

        AssertAsksForTheRunway(engine, "LUAW", engine.FindAircraft(Callsign)!.Procedure.DepartureRunway);
        TickUnableHoldCheck(engine);

        Assert.True(IsHoldingShortOf(engine.FindAircraft(Callsign)!, "J"));
    }

    /// <summary>Also at a taxiway that may not reach the runway itself, such as C here: the clearance is then stored for the route's bar.</summary>
    [Theory]
    [InlineData("J", "CTO 28R", "28R")]
    [InlineData("J", "CTO 10L", "10L")]
    [InlineData("J", "LUAW 10L", "10L")]
    [InlineData("C", "CTO 28R", "28R")]
    [InlineData("C", "LUAW 10L", "10L")]
    public void AtATaxiwayHold_AClearanceNamingEitherEnd_IsTakenForIt(string taxiway, string clearance, string runway)
    {
        SimulationEngine engine = EngineTaxiing($"TAXI D C E HS {taxiway} RWY 28R");
        TickUntil(engine, a => IsHoldingShortOf(a, taxiway), TaxiToHoldLimitSeconds, $"holding short of {taxiway}");
        engine.FindAircraft(Callsign)!.Phases!.AssignedRunway = null;

        SendCto(engine, clearance);

        AssertRunways(engine, runway, runway);
        Assert.NotNull(engine.FindAircraft(Callsign)!.Phases?.DepartureClearance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InSolo_ThePilotAsksWhichRunway(bool atTheBar)
    {
        SimulationEngine engine = EngineTaxiing(HoldShortTaxi);
        engine.Scenario!.SoloTrainingMode = true;
        if (atTheBar)
        {
            AtTheBar(engine);
        }

        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.PendingPilotTransmissions.Clear();
        Assert.False(engine.SendCommand(Callsign, "CTO").Success);

        string spoken = Assert.Single(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback).SpeechText;
        Output.WriteLine(spoken);
        Assert.Contains("which runway?", spoken);
        string[] place = ["two eight right", "one zero left", "at juliett"];
        Assert.All(place, part => Assert.Equal(atTheBar, spoken.Contains(part, StringComparison.Ordinal)));
    }

    /// <summary><paramref name="taxi"/> with the node of 28R's bar on J nearest the aircraft for its <c>#bar</c>.</summary>
    private static string Command(SimulationEngine engine, string taxi)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        GroundNode bar = aircraft
            .Ground.Layout!.GetNodesOnTaxiway("J")
            .Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is { } runway) && runway.Contains("28R"))
            .MinBy(n => GeoMath.DistanceNm(n.Position, aircraft.Position))!;
        return taxi.Replace("#bar", $"#{bar.Id}", StringComparison.Ordinal);
    }

    private SimulationEngine AtTheBar(SimulationEngine engine)
    {
        TickUntil(
            engine,
            a => (a.Phases?.CurrentPhase is HoldingShortPhase holding) && (DepartureClearanceHandler.HeldShortRunway(a, holding) is not null),
            TaxiToHoldLimitSeconds,
            "holding short of 28R"
        );
        return engine;
    }

    /// <summary>N45912 holding in position where J meets 28R's centreline, with no runway assigned.</summary>
    private SimulationEngine InPositionOn28R()
    {
        SimulationEngine engine = Assert.IsType<SimulationEngine>(NewPrefixEngine());
        Assert.True(engine.SendCommand(ExitingTrafficOnE, "DEL").Success);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("OAK", "28R"));
        GroundNode onRunway = aircraft.Ground.Layout!.GetNodesOnTaxiway("J").First(n => RunwayOccupancy.IsWithinPavement(n.Position, runway));
        Assert.True(engine.SendCommand(Callsign, $"WARPG #{onRunway.Id}").Success);
        Assert.IsType<HoldingInPositionPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases.AssignedRunway);
        return engine;
    }

    /// <summary>The bare <paramref name="clearance"/> is refused, naming both ends and both ways to give the runway, and assigns nothing.</summary>
    private void AssertAsksForTheRunway(SimulationEngine engine, string clearance, string? departureRunwayBefore)
    {
        CommandResult result = engine.SendCommand(Callsign, clearance);
        Output.WriteLine($"[{clearance}] success={result.Success} message={result.Message}");
        Assert.False(result.Success, $"{clearance} was accepted: {result.Message}");
        Assert.Contains($"{clearance} 28R/10L", result.Message);
        Assert.Contains("RWY 28R/10L", result.Message);
        AssertRunways(engine, null, departureRunwayBefore);
    }

    private static void AssertRunways(SimulationEngine engine, string? assigned, string? departure)
    {
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal(assigned, aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal(departure, aircraft.Procedure.DepartureRunway);
    }
}
