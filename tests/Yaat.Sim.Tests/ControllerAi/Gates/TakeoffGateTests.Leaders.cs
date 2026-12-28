using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Which runway a leader is on and what it does there: cleared, passing low over it, going around, or long gone.</summary>
public partial class TakeoffGateTests
{
    /// <summary>Two aircraft lined up side by side leave each other's gate open until one is cleared for takeoff.</summary>
    [Theory]
    [InlineData("28R", "28L")]
    [InlineData("28L", "28R")]
    public void LeaderLinedUpOnACloseParallel_ClosesOnlyOnceClearedForTakeoff(string leadRunway, string departureRunway)
    {
        RunwayInfo runway = Runway("SFO", departureRunway);
        RunwayInfo own = Runway("SFO", leadRunway);
        AircraftState lead = Aircraft("UAL1", "B77W", own, Along(own, 50));
        lead.Phases = WithPhase(own, new LinedUpAndWaitingPhase());
        Assert.Empty(Evaluate(InPosition(runway, "B77W"), runway, 100, lead).Blocks);

        lead.Phases = WithPhase(own, ClearedInPosition());
        var wake = new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null);
        AssertOnly(Evaluate(InPosition(runway, "B77W"), runway, 100, lead), wake);

        lead.Phases = WithPhase(own, new LinedUpAndWaitingPhase());
        Defer(lead, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()));
        AssertOnly(Evaluate(InPosition(runway, "B77W"), runway, 100, lead), wake);
    }

    /// <summary>A rolling takeoff clearance puts the takeoff right behind the line-up, with no wait in position between.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeaderLiningUpOnACloseParallel_ClosesOnlyOnceClearedForTakeoff(bool cleared)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "28L");
        AircraftState lead = Aircraft("UAL1", "B763", own, Along(own, 50));
        lead.Phases = WithPhase(own, new LineUpPhase());
        if (!cleared)
        {
            lead.Phases.Add(new LinedUpAndWaitingPhase());
        }

        lead.Phases.Add(new TakeoffPhase());
        AssertClosesOnly(
            cleared,
            Evaluate(InPosition(runway, "B738"), runway, 100, lead),
            new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null)
        );
    }

    [Theory]
    [InlineData("28R", "28R")]
    [InlineData("28R", null)]
    [InlineData("28R/10L", "28R")]
    [InlineData("28R/10L", null)]
    public void PendingTakeoffClearanceWithNoAssignedRunway_IsALineUpOperation(string bar, string? named)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState other = AtHoldShort(runway, "C172", "N152SP");
        other.Phases = WithPhase(runway, HoldShort(HoldShortReason.DestinationRunway, bar, cleared: false));
        other.Phases.AssignedRunway = null;
        Assert.Empty(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other).Blocks);
        Defer(other, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()) { Runway = named });
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other), LineUp("N152SP"));
    }

    [Fact]
    public void PendingTakeoffClearanceForTheOtherEnd_IsOppositeDirection()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState other = AtHoldShort(runway, "C172", "N152SP");
        other.Phases!.AssignedRunway = null;
        Defer(other, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()) { Runway = "10L" });
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other), Opposite("N152SP"));
    }

    /// <summary>Cleared to land on another runway, a low approach stays on the one it is over until its phase ends.</summary>
    [Fact]
    public void LowApproachRetargetedPastTheThreshold_IsAPrecedingDepartureOnTheRunwayItIsOver()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState leader = LowApproachRetargeted(runway, Runway("OAK", "33"), 2000);
        leader.LastRunwayUse = Use(runway, null, 90);
        GateResult result = Evaluate(InPosition(runway, "C172"), runway, 100, leader);
        Assert.Equal((GateBlockKind.PrecedingDeparture, "N152SP"), (Assert.Single(result.Blocks).Kind, result.Blocks[0].AircraftId));
    }

    /// <summary>Short of the threshold nothing is recorded yet: the phase keeps the runway, and it is head-on traffic there.</summary>
    [Fact]
    public void LowApproachRetargetedBeforeTheThreshold_IsOppositeTrafficOnBothRunways()
    {
        RunwayInfo over = Runway("OAK", "28R");
        AircraftState leader = LowApproachRetargeted(over, Runway("OAK", "33"), -3000);
        foreach (string departureRunway in new[] { "10L", "15" })
        {
            RunwayInfo runway = Runway("OAK", departureRunway);
            AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, leader), Opposite("N152SP"));
        }
    }

    /// <summary>Low over 28R and past 28L's threshold as well, a C172 cleared to 28L is no departure on 28L yet.</summary>
    [Fact]
    public void LowApproachRetargetedToTheParallel_IsNoDepartureThere()
    {
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState leader = LowApproachRetargeted(Runway("OAK", "28R"), parallel, 2000);
        leader.LastRunwayUse = Use(Runway("OAK", "28R"), null, 90);
        Assert.Empty(Evaluate(InPosition(parallel, "C172"), parallel, 100, leader).Blocks);
    }

    /// <summary>A pattern runway change on the ground leaves a touch-and-go rolling on the runway it touched down on.</summary>
    [Fact]
    public void TouchAndGoRetargetedOnTheGround_StaysOnItsRunway()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState leader = Aircraft("N152SP", "C172", runway, Along(runway, 1500));
        leader.IndicatedAirspeed = 45;
        leader.Phases = WithPhase(parallel, new TouchAndGoPhase());
        leader.LastRunwayUse = Use(runway, null, null);
        AssertOnly(
            Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, leader),
            new GateBlock(GateBlockKind.PrecedingDeparture, "N152SP", "3-9-6.a", null)
        );
        Assert.Empty(Evaluate(InPosition(parallel, "C172"), parallel, 100, leader).Blocks);
    }

    /// <summary>Nor does its liftoff, told the other runway, move it there: the use it opened on touchdown is the one that ends.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RetargetedLiftoff_StaysOnTheRunwayItRolledOn(bool stopAndGo)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState leader = Aircraft("N152SP", "C172", runway, Along(runway, 1500));
        leader.Phases = WithPhase(parallel, stopAndGo ? new StopAndGoPhase() : new TouchAndGoPhase());
        leader.LastRunwayUse = Use(runway, null, null);

        GroundFrame.LiftOff(leader, 60, parallel, 95);
        leader.Altitude = runway.ElevationFt + 50;
        leader.VerticalSpeed = 500;

        GateBlock block = Assert.Single(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, leader).Blocks);
        Assert.Equal((GateBlockKind.PrecedingDeparture, "N152SP"), (block.Kind, block.AircraftId));
        Assert.Empty(Evaluate(InPosition(parallel, "C172"), parallel, 100, leader).Blocks);
    }

    /// <summary>
    /// A go-around past the threshold is a departure at any height, climbing or level, beside the pavement or over it (3-8-2),
    /// until it is past the runway end or has turned away.
    /// </summary>
    [Theory]
    [InlineData(true, 1700, 1000, 0, 0, true)]
    [InlineData(false, 2000, 3000, 0, 0, true)]
    [InlineData(false, 2000, 3000, 600, 0, true)]
    [InlineData(false, 2000, 12500, 0, 0, false)]
    [InlineData(true, 2000, 3000, 0, 30, false)]
    [InlineData(false, 2000, 3000, 0, 30, false)]
    public void GoAroundPastTheThreshold_IsAPrecedingDeparture(
        bool inPhase,
        double aglFt,
        double alongFt,
        double besideFt,
        double turnedDeg,
        bool closes
    )
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", 0);
        leader.Position = Abeam(runway, alongFt, besideFt);
        leader.Altitude = runway.ElevationFt + aglFt;
        leader.VerticalSpeed = 0;
        leader.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + turnedDeg);
        leader.Phases = inPhase ? WithPhase(runway, new GoAroundPhase()) : null;
        leader.LastRunwayUse = Use(runway, null, 90);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, 100, leader);
        Assert.Equal(closes ? [GateBlockKind.PrecedingDeparture] : [], result.Blocks.Select(block => block.Kind));
    }

    /// <summary>A use from ten minutes ago is no departure, however the aircraft flies back over the runway.</summary>
    [Theory]
    [InlineData(3000, 0)]
    [InlineData(1000, 1500)]
    public void LongGoneDepartureFlyingBackOverTheRunway_IsOpen(double aglFt, double verticalFpm)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState other = JustAirborne(runway, "UAL1", "B738", 3000);
        other.Altitude = runway.ElevationFt + aglFt;
        other.VerticalSpeed = verticalFpm;
        other.Phases = null;
        other.LastRunwayUse = Use(runway, 0, 30);
        Assert.Empty(Evaluate(InPosition(runway, "C172"), runway, 630, other).Blocks);
    }

    /// <summary>A lined-up phase whose takeoff clearance has been given.</summary>
    private static LinedUpAndWaitingPhase ClearedInPosition()
    {
        var phase = new LinedUpAndWaitingPhase();
        phase.SatisfyClearance(ClearanceType.ClearedForTakeoff);
        return phase;
    }

    /// <summary>A C172 low over <paramref name="over"/>, its low approach begun there, since cleared to land on another runway.</summary>
    private static AircraftState LowApproachRetargeted(RunwayInfo over, RunwayInfo clearedTo, double alongFt)
    {
        AircraftState leader = JustAirborne(over, "N152SP", "C172", alongFt);
        leader.IndicatedAirspeed = 70;
        leader.VerticalSpeed = 0;
        var pass = new LowApproachPhase();
        leader.Phases = WithPhase(over, pass);
        pass.OnStart(
            new PhaseContext
            {
                Aircraft = leader,
                ActiveRunways = ActiveRunways.Empty,
                Targets = leader.Targets,
                Category = AircraftCategorization.Categorize(leader.AircraftType),
                DeltaSeconds = 1,
                Runway = over,
                FieldElevation = over.ElevationFt,
                Logger = NullLogger.Instance,
                ScenarioElapsedSeconds = 80,
            }
        );
        leader.Phases.AssignedRunway = clearedTo;
        leader.Phases.LandingClearance = ClearanceType.ClearedToLand;
        return leader;
    }
}
