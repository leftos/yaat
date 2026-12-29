using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Wake turbulence behind what a leader last did on a runway, whatever it does now.</summary>
public partial class TakeoffGateTests
{
    /// <summary>A low approach or go-around has no takeoff roll: at full length the full-length interval runs from the threshold.</summary>
    [Theory]
    [InlineData("28R", "B77W", "B738", "3-9-6.f", 120)]
    [InlineData("28R", "A388", "B738", "3-9-6.f", 180)]
    [InlineData("28L", "B77W", "B738", "3-9-6.f", 120)]
    [InlineData("28R", "B752", "C172", "3-9-6.g.1", 120)]
    [InlineData("28R", "B738", "C172", null, 0)]
    [InlineData("28L", "B738", "C172", null, 0)]
    [InlineData("28R", "B738", "B738", null, 0)]
    public void LowApproachLeader_IsTimedFromTheThreshold(string leadRunway, string leadType, string type, string? rule, double seconds)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", leadRunway);
        AircraftState lead = Climbout(own, "UAL1", leadType, 0);
        lead.LastRunwayUse = Use(own, null, 100);
        AircraftState departure = InPosition(runway, type);
        double opensAt = 100 + seconds;
        AssertClosesOnly(rule is not null, Evaluate(departure, runway, 150, lead), new GateBlock(GateBlockKind.Wake, "UAL1", rule ?? "", opensAt));
        Assert.True(Evaluate(departure, runway, opensAt, lead).IsOpen);
    }

    /// <summary>From an intersection, a category I behind a go-around it would owe nothing at full length waits 3 minutes (3-9-7.a.1).</summary>
    [Fact]
    public void GoAroundLeader_HoldsOnlyTheIntersectionDeparture()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(runway, "UAL1", "B738", 0);
        lead.LastRunwayUse = Use(runway, null, 100);

        Assert.Empty(Evaluate(InPosition(runway, "C172"), runway, 150, lead).Blocks);
        AssertOnly(Evaluate(InPositionAt(runway, "C172", 2500), runway, 150, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-7.a.1", 280));
    }

    /// <summary>Level thresholds: a full-length departure owes the roll interval behind a lead off the parallel from an intersection.</summary>
    [Fact]
    public void LevelParallelsBehindAnIntersectionLead_AreTimedFromTheRoll()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "28L");
        Assert.False(RollStart.AreApart(own, 0, runway, 0), "the 28L and 28R thresholds are offset");
        AircraftState lead = RolledFrom(Climbout(own, "UAL1", "B77W", 0), 1500);

        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 100, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", 120));
    }

    [Theory]
    [InlineData("28R", "B763", true)]
    [InlineData("28L", "B763", true)]
    [InlineData("28L", "B738", false)]
    public void TouchAndGoLeaderOnTheRunway_OwesWakeWithNoOpeningTime(string leadRunway, string type, bool closes)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", leadRunway);
        AircraftState lead = Aircraft("UAL1", type, own, Along(own, 2500));
        lead.IndicatedAirspeed = 100;
        lead.Phases = WithPhase(own, new TouchAndGoPhase());
        lead.LastRunwayUse = Use(own, null, null);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, 100, lead);
        IEnumerable<GateBlock> wake = result.Blocks.Where(block => block.Kind == GateBlockKind.Wake);
        Assert.Equal(closes ? [new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null)] : [], wake);
        Assert.Equal(leadRunway == "28R", result.Blocks.Any(block => block.Kind == GateBlockKind.PrecedingDeparture));
        Assert.Null(result.OpensAtSeconds);
    }

    /// <summary>The interval runs from the roll the lead left on, the one its record holds.</summary>
    [Fact]
    public void LeaderThatRolledAgain_IsTimedFromTheSecondRoll()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(runway, "UAL1", "B763", 600);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 650, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", 720));
    }

    /// <summary>A rejected takeoff at rest has no recorded use: it owes no wake.</summary>
    [Fact]
    public void LeaderThatRejected_OwesNoWake()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = AtHoldShort(runway, "B763", "UAL1");
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 150, lead).IsOpen);
    }

    /// <summary>Close parallels whose starts lie 500 ft or more apart owe the intersection interval at full length (3-9-7.a.3).</summary>
    [Theory]
    [InlineData("SFO", "19L", "19R")]
    [InlineData("SFO", "19R", "19L")]
    [InlineData("OAK", "10L", "10R")]
    [InlineData("OAK", "10R", "10L")]
    public void CloseParallelsWithOffsetStarts_AreTimedFromLiftoff(string airport, string leadRunway, string departureRunway)
    {
        RunwayInfo runway = Runway(airport, departureRunway);
        RunwayInfo own = Runway(airport, leadRunway);
        Assert.True(RollStart.AreApart(own, 0, runway, 0), $"{airport} {leadRunway} and {departureRunway} have level thresholds");
        AircraftState lead = Climbout(own, "UAL1", "B77W", 0);
        double opensAt = GateTiming.SecondsToAirborne("B77W", headwindKts: 0) + 180;
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 130, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-7.a.3", opensAt));
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, opensAt, lead).IsOpen);

        lead.LastRunwayUse = Use(own, 0, null);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 20, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-7.a.3", null));
    }

    [Theory]
    [InlineData("28L", "28R", "B77W", "3-9-6.f")]
    [InlineData("19L", "19R", "B77W", "3-9-7.a.3")]
    [InlineData("28L", "28R", "B738", null)]
    public void LeaderClearedOnACloseParallelAndNotRolling_Closes(string leadRunway, string departureRunway, string type, string? rule)
    {
        RunwayInfo runway = Runway("SFO", departureRunway);
        RunwayInfo own = Runway("SFO", leadRunway);
        AircraftState stored = HoldingOutside();
        stored.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        AircraftState inPosition = Aircraft("UAL1", type, own, Along(own, 50));
        inPosition.Phases = WithPhase(own, ClearedInPosition());
        AircraftState reacting = HoldingOutside();
        Defer(reacting, isReactionDelay: true, new ClearedForTakeoffCommand(new DefaultDeparture()));
        foreach (AircraftState lead in new[] { stored, inPosition, reacting })
        {
            GateResult result = Evaluate(InPosition(runway, "B738"), runway, 100, lead);
            AssertClosesOnly(rule is not null, result, new GateBlock(GateBlockKind.Wake, "UAL1", rule ?? "", null));
        }

        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 100, HoldingOutside()).IsOpen);

        // On the side away from the departure's runway, so it fouls neither.
        AircraftState HoldingOutside()
        {
            AircraftState aircraft = AtHoldShort(own, type, "UAL1");
            aircraft.Position = Abeam(own, 0, -600);
            return aircraft;
        }
    }

    [Fact]
    public void LeaderTurnedAwayWithItsPhasesCleared_StillOwesItsOwnRunway()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = Climbout(runway, "UPS1", "B752", 0);
        lead.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + 100);
        lead.TrueHeading = lead.TrueTrack;
        lead.Phases = null;
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.1", 120));
    }

    /// <summary>With no phases left, the way an airborne leader went is read from its track; the runway it left never is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PhaselessLeaderOffTheParallel_HoldsNobodyGoingStraightOut(bool recorded)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = Climbout(Runway("OAK", "28L"), "UPS1", "B752", 0);
        lead.Phases = null;
        lead.LastRunwayUse = recorded ? lead.LastRunwayUse : null;
        Assert.True(Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 60, lead).IsOpen);
    }

    [Fact]
    public void LeaderWithNoRecordOverTheRunway_OwesWakeWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = JustAirborne(runway, "UAL1", "B77W", 9000);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 100, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null));
        AircraftState parallel = JustAirborne(Runway("SFO", "28L"), "UAL1", "B77W", 9000);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 100, parallel), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null));
    }

    [Fact]
    public void LanderRollingOutOnTheParallel_OwesNoWake()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "28L");
        AircraftState lander = Aircraft("UAL1", "B77W", own, Along(own, 4000));
        lander.IndicatedAirspeed = 90;
        lander.Phases = WithPhase(own, new LandingPhase());
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 100, lander).IsOpen);
    }

    /// <summary>Oakland and San Francisco both have a 28R.</summary>
    [Fact]
    public void LeaderAtAnotherAirport_NeverCounts()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(Runway("OAK", "28R"), "UAL1", "B77W", 0);
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 60, lead).IsOpen);
        lead.Phases = null;
        lead.TrueTrack = runway.TrueHeading;
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 60, lead).IsOpen);
    }

    [Theory]
    [InlineData("10L", "B77W", "B738", 0, "3-9-6.j", 180)]
    [InlineData("10R", "A388", "B738", 0, "3-9-6.j", 240)]
    [InlineData("10L", "B752", "C172", 0, "3-9-6.k", 180)]
    [InlineData("10L", "B738", "C172", 0, "3-9-6.m", 180)]
    [InlineData("10R", "B738", "C172", 0, null, 0)]
    [InlineData("10L", "H", "C172", 2500, "3-9-7.a.1", 180)]
    [InlineData("10L", "H", "C172", 0, null, 0)]
    public void OppositeLeaderGone_NamesTheParagraphThatApplies(
        string otherEnd,
        string leadType,
        string type,
        double alongFt,
        string? rule,
        double seconds
    )
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", otherEnd);
        AircraftState lead = Climbout(own, "UAL1", (leadType == "H") ? CategoryHType() : leadType, 0);
        lead.LastRunwayUse = Use(own, null, 100);
        AircraftState departure = InPosition(runway, type);
        departure.Position = Along(runway, alongFt);
        double opensAt = 100 + seconds;
        AssertClosesOnly(
            rule is not null,
            Evaluate(departure, runway, 150, lead),
            new GateBlock(GateBlockKind.OppositeDirection, "UAL1", rule ?? "", opensAt)
        );
        Assert.True(Evaluate(departure, runway, opensAt, lead).IsOpen);
    }

    /// <summary>A real type of wake category H.</summary>
    private static string CategoryHType()
    {
        string[] candidates = ["C25C", "BE40", "C560", "C56X", "LJ35", "LJ45", "LJ60", "PRM1", "ASTR", "FA10", "FA20", "SW4", "E120", "B190", "H25B"];
        return candidates.First(type => RunwayDepartureSeparation.CwtCategoryOf(type) == CwtCategory.H);
    }
}
