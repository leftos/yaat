using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Wake turbulence by where the two takeoff rolls start and which way each departure turns.</summary>
public partial class TakeoffGateTests
{
    /// <summary>Category E's place in <see cref="TypeByCategory"/>.</summary>
    private const int E = CwtCategory.E - CwtCategory.A;

    /// <summary>Category I's place in <see cref="TypeByCategory"/>.</summary>
    private const int I = CwtCategory.I - CwtCategory.A;

    /// <summary>How far down the runway from its bar a departure's roll begins after the line-up turn.</summary>
    private const double LineUpFt = 100;

    /// <summary>A real type of each wake category, A to I.</summary>
    private static readonly string[] TypeByCategory = ["A388", "B77W", "B763", "B78X", "B752", "B738", "CRJ2", "BE40", "C172"];

    /// <summary>
    /// The interval from the lead's roll at full length (3-9-6.f to .h), a row per lead A to I and a column per follower A to I;
    /// 0 where none is owed.
    /// </summary>
    private static readonly int[][] RollSeconds =
    [
        [0, 180, 180, 180, 180, 180, 180, 180, 180],
        [0, 120, 120, 120, 120, 120, 120, 120, 120],
        [0, 0, 0, 0, 120, 120, 120, 120, 120],
        [0, 120, 120, 120, 120, 120, 120, 120, 120],
        [0, 0, 0, 0, 0, 0, 0, 0, 120],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
    ];

    public static TheoryData<int, int> CategoryPairs()
    {
        var pairs = new TheoryData<int, int>();
        for (int lead = 0; lead < TypeByCategory.Length; lead++)
        {
            for (int follower = 0; follower < TypeByCategory.Length; follower++)
            {
                pairs.Add(lead, follower);
            }
        }

        return pairs;
    }

    /// <summary>Two departures from the same taxiway owe each other the full-length interval, whatever the lead (3-9-7.b.2).</summary>
    [Theory]
    [MemberData(nameof(CategoryPairs))]
    public void SameIntersection_OwesTheFullLengthInterval(int lead, int follower)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = RolledFrom(Climbout(runway, "UAL1", TypeOf(lead), 0), 2500);
        int seconds = RollSeconds[lead][follower];
        string rule = lead == E ? "3-9-6.g.1" : "3-9-6.f";
        AssertClosesOnly(
            seconds > 0,
            Evaluate(InPositionAt(runway, TypeOf(follower), 2500), runway, 60, leader),
            new GateBlock(GateBlockKind.Wake, "UAL1", rule, seconds)
        );
    }

    /// <summary>
    /// Off parallels 3,000 ft apart with crossing paths and starts 1,000 ft apart, a departure at full length owes the full-length
    /// interval from the roll: 3-9-6.g.2 behind a category E, else 3-9-6.h, since 3-9-7.a.3 ends at 2,500 ft.
    /// </summary>
    [Theory]
    [MemberData(nameof(CategoryPairs))]
    public void OffsetStartsOnAWideParallel_OwesTheFullLengthInterval(int lead, int follower)
    {
        var pair = WidePair.Of(Runway("JFK", "04L"), Runway("JFK", "04R"));
        string leadType = TypeOf(lead);
        AircraftState leader = RolledFrom(Climbout(pair.Lead, "UAL1", leadType, 0), pair.LeadStartFt);
        AircraftState departure = InPositionAt(pair.Departure, TypeOf(follower), pair.StartFt);
        departure.Phases!.DepartureClearance = LinedUpWith(TurnToward(pair.Departure, pair.Lead));
        int seconds = RollSeconds[lead][follower];
        bool behindE = lead == E;
        var expected = new GateBlock(GateBlockKind.Wake, "UAL1", behindE ? "3-9-6.g.2" : "3-9-6.h", seconds);
        AssertClosesOnly(seconds > 0, Evaluate(departure, pair.Departure, 30, leader), expected);
    }

    /// <summary>
    /// Head-on off parallels 3,000 ft apart, only a category I behind a category E waits (3-9-6.k.2; 3-9-6.j ends at 2,500 ft), and
    /// only when the lead's first turn is toward the other runway or cannot be told.
    /// </summary>
    [Theory]
    [MemberData(nameof(CategoryPairs))]
    public void OppositeLeadOnAWideParallel_OwesOnlyBehindEWithCrossingPaths(int lead, int follower)
    {
        RunwayInfo runway = Runway("JFK", "04R");
        RunwayInfo own = Runway("JFK", "22R");
        string leadType = TypeOf(lead);
        bool owes = (lead == E) && (follower == I);
        double opensAt = GateTiming.SecondsToAirborne(leadType, headwindKts: 0) + 180;
        GateBlock expected = Opposite("UAL1") with { Rule = "3-9-6.k", OpensAtSeconds = opensAt };
        foreach (DepartureInstruction? turn in new[] { TurnToward(own, runway), null })
        {
            AircraftState across = Climbout(own, "UAL1", leadType, 0);
            across.Phases = WithPhase(own, new InitialClimbPhase { Departure = turn });
            AssertClosesOnly(owes, EvaluateStraightOut(across), expected);
        }

        Assert.Empty(EvaluateStraightOut(Climbout(own, "UAL1", leadType, 0)).Blocks);

        GateResult EvaluateStraightOut(AircraftState leader) =>
            Evaluate(InPosition(runway, TypeOf(follower), new RunwayHeadingDeparture()), runway, 60, leader);
    }

    /// <summary>
    /// SFO 10R and 28R are 750 ft apart: head-on, a category I behind a category E waits only when a first turn is toward the other
    /// runway (3-9-6.k.2).
    /// </summary>
    [Fact]
    public void OppositeLeadOnAParallel700FtOrMore_OwesOnlyWithCrossingPaths()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "10R");
        Assert.InRange(RunwayGeometry.CenterlineSeparationNm(own, runway) * GeoMath.FeetPerNm, 700, 800);
        double opensAt = GateTiming.SecondsToAirborne("B752", headwindKts: 0) + 180;
        GateBlock expected = Opposite("UAL1") with { Rule = "3-9-6.k", OpensAtSeconds = opensAt };
        AircraftState leader = Climbout(own, "UAL1", "B752", 0);

        Assert.Empty(Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 100, leader).Blocks);
        AssertOnly(Evaluate(InPosition(runway, "C172", TurnToward(runway, own)), runway, 100, leader), expected);

        leader.Phases = WithPhase(own, new InitialClimbPhase { Departure = TurnToward(own, runway) });
        AssertOnly(Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 100, leader), expected);
    }

    /// <summary>Head-on, the departure's own first turn toward the lead's runway crosses the paths too.</summary>
    [Fact]
    public void OppositeLeadOnAWideParallel_CountsTheDeparturesOwnTurn()
    {
        RunwayInfo runway = Runway("JFK", "04R");
        RunwayInfo own = Runway("JFK", "22R");
        AircraftState leader = Climbout(own, "UPS1", "B752", 0);
        DepartureInstruction toward = TurnToward(runway, own);
        DepartureInstruction away = new RelativeTurnDeparture(90, Opposite(((RelativeTurnDeparture)toward).Direction));
        Assert.False(Evaluate(InPosition(runway, "C172", toward), runway, 60, leader).IsOpen);
        Assert.True(Evaluate(InPosition(runway, "C172", away), runway, 60, leader).IsOpen);
    }

    /// <summary>A category I at Oakland's E behind an F or G waits only when the leader started somewhere else.</summary>
    [Theory]
    [InlineData("B738")]
    [InlineData("CRJ2")]
    public void DepartureFromTheLeadersIntersection_OwesNoWake(string leadType)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        double atE = AlongOfBarOn(runway, "E");
        Assert.True(atE > 500, $"E is {atE:F0} ft down 28R");
        AircraftState lead = Climbout(runway, "SWA2", leadType, 0);
        Assert.Empty(Evaluate(InPositionAt(runway, "C172", atE), runway, 60, RolledFrom(lead, atE)).Blocks);

        double opensAt = GateTiming.SecondsToAirborne(leadType, headwindKts: 0) + 180;
        var closed = new GateBlock(GateBlockKind.IntersectionDeparture, "SWA2", "3-9-7.a.1", opensAt);
        foreach (double? start in new double?[] { 0, null })
        {
            lead.LastRunwayUse = lead.LastRunwayUse! with { RollStartedAlongFt = start };
            AssertOnly(Evaluate(InPositionAt(runway, "C172", atE), runway, 60, lead), closed);
        }
    }

    /// <summary>At full length behind a leader that left from an intersection, the departure is no intersection departure.</summary>
    [Fact]
    public void FullLengthBehindAnIntersectionLeader_OwesTheFullLengthInterval()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = RolledFrom(Climbout(runway, "UPS1", "B752", 0), 3000);
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.1", 120));
    }

    /// <summary>On the parallel too the starts are compared, not the departure's distance from its own full length.</summary>
    [Theory]
    [InlineData("B752", "C172", 0, "3-9-6.g.2")]
    [InlineData("B752", "C172", 1000, "3-9-7.a.2")]
    [InlineData("B77W", "B738", 0, "3-9-6.f")]
    [InlineData("B77W", "B738", 1000, "3-9-7.a.3")]
    public void IntersectionAbeamTheLeadersStartOnTheParallel_OwesTheFullLengthInterval(
        string leadType,
        string type,
        double startsApartFt,
        string rule
    )
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "28L");
        double abeamFt = GateTraffic.AlongFt(Along(runway, 3000), own);
        AircraftState lead = RolledFrom(Climbout(own, "UPS1", leadType, 0), abeamFt + startsApartFt);
        AircraftState departure = InPositionAt(runway, type, 3000);
        departure.Phases!.DepartureClearance = LinedUpWith(new RelativeTurnDeparture(90, TurnDirection.Left));
        double opensAt = startsApartFt > 0 ? GateTiming.SecondsToAirborne(leadType, headwindKts: 0) + 180 : 120;
        AssertOnly(Evaluate(departure, runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UPS1", rule, opensAt));
    }

    /// <summary>A leader cleared and not rolling yet is taken to start where it stands.</summary>
    [Fact]
    public void LeaderClearedAtTheIntersectionAbeam_OwesTheFullLengthInterval()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "28L");
        AircraftState lead = Aircraft("UPS1", "B77W", own, Along(own, GateTraffic.AlongFt(Along(runway, 3000), own)));
        lead.Phases = WithPhase(own, ClearedInPosition());
        AssertOnly(Evaluate(InPositionAt(runway, "B738", 3000), runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.f", null));
    }

    /// <summary>A leader that has gone across the departure's runway owes its wake, whatever it flies now.</summary>
    [Theory]
    [InlineData(1500, true)]
    [InlineData(300, true)]
    [InlineData(200, false)]
    [InlineData(-1500, false)]
    public void LeaderStandingOffItsCentreline_CrossesOnThatSide(double rightFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "28L");
        AircraftState lead = Climbout(own, "UPS1", "B752", 0);
        lead.Position = Abeam(own, own.PavementLengthFt + (3 * GeoMath.FeetPerNm), rightFt);
        lead.Phases = null;
        AssertClosesOnly(
            closes,
            Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 60, lead),
            new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.2", 120)
        );
    }

    /// <summary>Each thing an airborne leader flies by counts on its own, its climb phase still on runway heading.</summary>
    [Theory]
    [InlineData("heading", 60, true)]
    [InlineData("heading", -60, false)]
    [InlineData("track", 20, true)]
    [InlineData("track", -20, false)]
    [InlineData("fix", 60, true)]
    [InlineData("fix", -60, false)]
    [InlineData("none", 0, false)]
    public void LeaderGivenATurnDuringItsClimb_CrossesOnThatSide(string by, double turnDeg, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "28L");
        AircraftState lead = Climbout(own, "UPS1", "B752", 0);
        var turned = new TrueHeading(own.TrueHeading.Degrees + turnDeg);
        switch (by)
        {
            case "heading":
                lead.Targets.AssignedMagneticHeading = turned.ToMagnetic(lead.Declination);
                break;
            case "track":
                lead.TrueTrack = turned;
                break;
            case "fix":
                lead.Targets.NavigationRoute.Add(new NavigationTarget { Name = "FIXXX", Position = Move(lead.Position, turned, 30000) });
                break;
            default:
                break;
        }

        AssertClosesOnly(
            closes,
            Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 60, lead),
            new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.2", 120)
        );
    }

    /// <summary>
    /// A departure at the next bar past full length starts from an intersection, holding short there or lined up from there: its
    /// start is measured as the leader's is, after the line-up turn.
    /// </summary>
    [Theory]
    [InlineData("28R", "C", "C2", false)]
    [InlineData("28R", "C", "C2", true)]
    [InlineData("28L", "F", "F2", false)]
    [InlineData("28L", "F", "F2", true)]
    public void NextBarPastFullLength_OwesTheIntersectionInterval(string designator, string fullLength, string intersection, bool linedUp)
    {
        RunwayInfo runway = Runway("SFO", designator);
        AircraftState lead = RolledFrom(Climbout(runway, "UAL1", "B77W", 0), AlongOfBarOn(runway, fullLength) + LineUpFt);
        double atBar = AlongOfBarOn(runway, intersection);
        AircraftState departure = linedUp ? InPositionAt(runway, "B738", atBar + LineUpFt) : HoldingAt(runway, "B738", atBar);
        double opensAt = GateTiming.SecondsToAirborne("B77W", headwindKts: 0) + 180;
        AssertOnly(Evaluate(departure, runway, 60, lead), new GateBlock(GateBlockKind.IntersectionDeparture, "UAL1", "3-9-7.a.3", opensAt));
    }

    [Fact]
    public void FullLengthBehindTheParallelsFullLength_OwesTheFullLengthInterval()
    {
        RunwayInfo runway = Runway("SFO", "10L");
        RunwayInfo own = Runway("SFO", "10R");
        AircraftState lead = RolledFrom(Climbout(own, "UAL1", "B77W", 0), FirstBarFt(own) + LineUpFt);
        AircraftState departure = HoldingAt(runway, "B738", FirstBarFt(runway));
        AssertOnly(Evaluate(departure, runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", 120));
    }

    /// <summary>A departure holding short beside <paramref name="runway"/>, abeam the point <paramref name="alongFt"/> down it.</summary>
    private static AircraftState HoldingAt(RunwayInfo runway, string type, double alongFt)
    {
        AircraftState departure = AtHoldShort(runway, type, DepartureCallsign);
        departure.Position = Abeam(runway, alongFt, 300);
        return departure;
    }

    /// <summary>Feet down <paramref name="runway"/> of its first hold short bar: its full length.</summary>
    private static double FirstBarFt(RunwayInfo runway) =>
        Layout(runway.AirportId)
            .Nodes.Values.Where(node => (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } own) && own.Overlaps(runway.Id))
            .Min(node => GateTraffic.AlongFt(node.Position, runway));

    private static string TypeOf(int category)
    {
        string type = TypeByCategory[category];
        Assert.Equal(CwtCategory.A + category, RunwayDepartureSeparation.CwtCategoryOf(type));
        return type;
    }

    private static AircraftState RolledFrom(AircraftState lead, double alongFt)
    {
        lead.LastRunwayUse = lead.LastRunwayUse! with { RollStartedAlongFt = alongFt };
        return lead;
    }

    private static AircraftState InPositionAt(RunwayInfo runway, string type, double alongFt)
    {
        AircraftState departure = InPosition(runway, type);
        departure.Position = Along(runway, alongFt);
        return departure;
    }

    private static DepartureClearanceInfo LinedUpWith(DepartureInstruction instruction) =>
        new() { Type = ClearanceType.LineUpAndWait, Departure = instruction };

    private static TurnDirection Opposite(TurnDirection direction) => direction == TurnDirection.Left ? TurnDirection.Right : TurnDirection.Left;

    /// <summary>A right-angle turn off <paramref name="from"/> toward the parallel <paramref name="to"/>.</summary>
    private static RelativeTurnDeparture TurnToward(RunwayInfo from, RunwayInfo to)
    {
        bool right = GeoMath.SignedCrossTrackDistanceNm(Along(to, 0), Along(from, 0), from.TrueHeading) > 0;
        return new RelativeTurnDeparture(90, right ? TurnDirection.Right : TurnDirection.Left);
    }

    /// <summary>Feet down <paramref name="runway"/> of its hold short bar on <paramref name="taxiway"/>.</summary>
    private static double AlongOfBarOn(RunwayInfo runway, string taxiway)
    {
        GroundNode bar = Layout(runway.AirportId)
            .Nodes.Values.Where(node => (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } own) && own.Overlaps(runway.Id))
            .First(node => node.Edges.Any(edge => string.Equals(edge.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase)));
        return GateTraffic.AlongFt(bar.Position, runway);
    }

    /// <summary>Two parallels 2,500 ft or more apart, with a start on each that lie 1,000 ft apart along the lead's.</summary>
    private sealed record WidePair(RunwayInfo Lead, double LeadStartFt, RunwayInfo Departure, double StartFt)
    {
        public static WidePair Of(RunwayInfo lead, RunwayInfo departure)
        {
            Assert.InRange(RunwayGeometry.CenterlineSeparationNm(lead, departure) * GeoMath.FeetPerNm, 2900, 3100);
            double offsetFt = GateTraffic.AlongFt(Along(departure, 0), lead);
            return offsetFt >= 0 ? new WidePair(lead, offsetFt + 1000, departure, 0) : new WidePair(lead, 1000, departure, -offsetFt);
        }
    }
}
