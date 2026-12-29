using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Arrivals to a runway that crosses the departure's path (7110.65 3-10-4.a), and San Francisco's cut-offs.</summary>
public partial class TakeoffGateTests
{
    private const string Crosser = "UAL1";

    /// <summary>At 140 kt the time test closes the gate where the cut-off alone would not; a slow arrival shows the cut-off by itself.</summary>
    [Theory]
    [InlineData("1L", "28R", "in position", 140, 2.5, 1.5, true)]
    [InlineData("1L", "28R", "in position", 140, 1.6, 1.5, false)]
    [InlineData("1L", "28R", "in position", 140, 1.4, 1.5, false)]
    [InlineData("1L", "28R", "in position", 80, 1.6, 1.5, true)]
    [InlineData("1L", "28R", "in position", 80, 1.4, 1.5, false)]
    [InlineData("1L", "28R", "hold short", 140, 2.4, 2.5, false)]
    [InlineData("1L", "28R", "hold short", 100, 2.4, 2.5, false)]
    [InlineData("1L", "28R", "hold short", 100, 2.6, 2.5, true)]
    [InlineData("1L", "28R", "lining up", 100, 2.4, 2.5, false)]
    [InlineData("1L", "28R", "lining up", 100, 2.6, 2.5, true)]
    [InlineData("10L", "19L", "in position", 100, 2.4, 2.5, false)]
    [InlineData("10L", "19L", "in position", 100, 2.6, 2.5, true)]
    [InlineData("10R", "19L", "in position", 100, 2.4, 2.5, false)]
    [InlineData("10L", "19R", "in position", 100, 2.4, 1.5, true)]
    public void SfoCrossingArrival_ClosesByTimeAndByTheCutoff(
        string own,
        string landing,
        string standing,
        double groundSpeedKts,
        double distanceNm,
        double cutoffNm,
        bool open
    )
    {
        RunwayInfo runway = Runway("SFO", own);
        AircraftState departure = Standing(runway, standing);
        AircraftState arrival = OnFinalTo(Runway("SFO", landing), "B738", distanceNm, groundSpeedKts);

        CrossingArrival row = ArrivalRow(departure, runway, arrival);
        Assert.Equal(cutoffNm, row.CutoffNm);
        Assert.Equal(distanceNm, row.ThresholdDistanceNm!.Value, 0.01);
        Assert.Equal(row.ThresholdSeconds, row.EarliestSeconds);
        AssertClosesOnly(!open, Evaluate(departure, runway, Now, arrival), Arriving());
    }

    /// <summary>The distances are for jet finals, so a light aircraft goes by time alone.</summary>
    [Fact]
    public void SfoCrossingArrivalOfALightAircraft_HasNoCutoff()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        Assert.Null(ArrivalRow(InPosition(runway, "B738"), runway, OnFinalTo(Runway("SFO", "28R"), "C172", 3, 65)).CutoffNm);
    }

    /// <summary>
    /// 33's traffic crosses the paths of the 28s before its landing threshold, by 727 ft and 1,990 ft, and is measured to there. The aircraft is
    /// placed a mile before where the navdata starts the runway, which is that threshold.
    /// </summary>
    [Theory]
    [InlineData("28R", 727)]
    [InlineData("28L", 1990)]
    public void Oak33Arrival_IsTimedToWhereItCrossesThePathBeforeItsThreshold(string own, double beforeThresholdFt)
    {
        RunwayInfo runway = Runway("OAK", own);
        AircraftState arrival = AirborneAt(Runway("OAK", "33"), "C172", -GeoMath.FeetPerNm, 65, new FinalApproachPhase());

        CrossingArrival row = ArrivalRow(AtHoldShort(runway, "C172", DepartureCallsign), runway, arrival);

        double toPathFt = row.EarliestSeconds!.Value * arrival.GroundSpeed * GateTiming.KtSecondsToFt;
        Assert.Equal(GeoMath.FeetPerNm - beforeThresholdFt, toPathFt, 30.0);
        Assert.True(row.EarliestSeconds < row.ThresholdSeconds);
        Assert.Null(row.CutoffNm);
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, arrival), Arriving());
    }

    [Fact]
    public void Oak33ArrivalFarOut_LeavesTheGateOpenUntilItsTimeIsUp()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        AircraftState arrival = AirborneAt(Runway("OAK", "33"), "C172", -6 * GeoMath.FeetPerNm, 65, new FinalApproachPhase());
        CrossingArrival row = ArrivalRow(departure, runway, arrival);

        GateResult result = Evaluate(departure, runway, Now, arrival);

        Assert.True(result.IsOpen);
        double latestStart = LagSeconds + TakeoffTiming.LatestLineUpSeconds;
        double needed = latestStart + row.PassAfterRollSeconds!.Value + TakeoffTiming.NextArrivalSpareSeconds;
        Assert.Equal(Now + row.EarliestSeconds!.Value - needed, result.ClosesAtSeconds!.Value, 6);
        Assert.Equal([Crosser], result.TrafficToTell);
    }

    /// <summary>The departure's tail, not its middle, is what must be past the far edge.</summary>
    [Fact]
    public void PassTime_IsWhenTheTailIsPastTheFarEdge()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState departure = InPosition(runway, "B738");
        double passFt = 5291 + (Runway("SFO", "28R").WidthFt / 2) + (AircraftLengthFt("B738") / 2);
        double pass = ArrivalRow(departure, runway, OnFinalTo(Runway("SFO", "28R"), "B738", 5, 140)).PassAfterRollSeconds!.Value;
        double expected = GateTiming.SecondsToDistance("B738", passFt, headwindKts: 0);
        Assert.InRange(pass, expected - 0.2, expected + 1.2);
    }

    /// <summary>The paths meet miles past 30's end, and the 28s are behind the start of a departure from 33.</summary>
    [Theory]
    [InlineData("30", "B738")]
    [InlineData("33", "C172")]
    public void OakDepartureThatCrossesNo28_HasNoRow(string own, string type)
    {
        RunwayInfo runway = Runway("OAK", own);
        AssertNoRow(AtHoldShort(runway, type, DepartureCallsign), runway, OnFinalTo(Runway("OAK", "28R"), "C172", 1, 65));
    }

    [Theory]
    [InlineData(-0.3, false)]
    [InlineData(0.3, true)]
    public void DownwindToACrossingRunway_CountsFromAbeam(double pastAbeamNm, bool counts)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo landing = Runway("OAK", "33");
        AircraftState arrival = AirborneAt(landing, "C172", 0, 90, new FinalApproachPhase());
        arrival.Position = FollowTestHelpers.OffFinal(landing, pastAbeamNm, 0.8);
        FollowTestHelpers.PutOnCircuit(arrival, landing, PatternEntryLeg.Downwind);
        arrival.TrueHeading = arrival.TrueTrack = landing.TrueHeading.ToReciprocal();

        Assert.Equal(counts, Row(AtHoldShort(runway, "C172", DepartureCallsign), runway, arrival)?.Arrival is not null);
    }

    [Fact]
    public void ArrivalWithNoGroundSpeed_KeepsItsRowAndCloses()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = InPosition(runway, "C172");
        AircraftState arrival = OnFinalTo(Runway("OAK", "33"), "C172", 5, 0);

        CrossingArrival row = ArrivalRow(departure, runway, arrival);

        Assert.Null(row.EarliestSeconds);
        Assert.Null(row.ThresholdSeconds);
        AssertOnly(Evaluate(departure, runway, Now, arrival), Arriving());
    }

    /// <summary>From the middle of the runway the crossing is behind the departure, and its traffic is none of its business.</summary>
    [Fact]
    public void CrossingBehindTheStartOfTheRoll_HasNoRow()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = OnFinalTo(Runway("SFO", "1L"), "B738", 1, 140);
        Assert.NotNull(Row(InPositionAt(runway, "B738", 5000), runway, arrival));
        AssertNoRow(InPositionAt(runway, "B738", 6000), runway, arrival);
    }

    /// <summary>On the final to one runway and just cleared to the other, it gets the numbers that keep the departure waiting longer.</summary>
    [Fact]
    public void ArrivalToTwoCrossingRunways_GetsTheWorseNumbers()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState departure = InPosition(runway, "B738");
        AircraftState arrival = OnFinalTo(Runway("SFO", "28R"), "B738", 4, 140);
        CrossingArrival to28R = ArrivalRow(departure, runway, arrival);
        arrival.Phases!.AssignedRunway = Runway("SFO", "28L");
        CrossingArrival to28L = ArrivalRow(departure, runway, arrival);
        arrival.Phases.AssignedRunway = Runway("SFO", "28R");
        Defer(arrival, isReactionDelay: true, new ClearedToLandCommand { RunwayId = "28L" });

        CrossingArrival row = ArrivalRow(departure, runway, arrival);

        Assert.NotEqual(to28R, to28L);
        Assert.Equal(Spare(to28R) <= Spare(to28L) ? to28R : to28L, row);

        static double Spare(CrossingArrival arrival) => arrival.EarliestSeconds!.Value - arrival.PassAfterRollSeconds!.Value;
    }

    /// <summary>Past the path before it is over its threshold, it has nothing left to cross.</summary>
    [Theory]
    [InlineData(-600, true)]
    [InlineData(-100, false)]
    public void Oak33ArrivalPastThePath_StaysForFiveSecondsAsReleased(double alongFt, bool hasRow)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = AirborneAt(Runway("OAK", "33"), "C172", alongFt, 60, new FinalApproachPhase());
        CrossingTrafficRow? row = Row(AtHoldShort(runway, "C172", DepartureCallsign), runway, arrival);
        Assert.Null(row?.Arrival);
        Assert.Equal(hasRow, row?.Ahead is not null);
        if (hasRow)
        {
            Assert.InRange(row!.Ahead!.ReleasedInSeconds!.Value, -5, 0);
        }
    }

    [Fact]
    public void CrossingRows_AreSortedAndOneAnAircraft()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState[] others = [Named("ZZZ1", 0), Named("AAA1", 1), Named("MMM1", 2)];
        TakeoffQuestion question = Question(InPosition(runway, "B738"), runway, Now, others);
        Assert.Equal("AAA1 MMM1 ZZZ1", string.Join(' ', question.Crossing.Select(row => row.AircraftId)));

        static AircraftState Named(string callsign, int place)
        {
            AircraftState arrival = OnFinalTo(Runway("SFO", place == 1 ? "28L" : "28R"), "B738", 3 + place, 140);
            arrival.Callsign = callsign;
            return arrival;
        }
    }

    private static GateBlock Arriving() => new(GateBlockKind.IntersectingRunway, Crosser, "3-10-4.a", null);

    private static double AircraftLengthFt(string type) => Yaat.Sim.Data.Faa.AircraftLength.ResolveFt(type);

    private static AircraftState Standing(RunwayInfo runway, string where)
    {
        if (where == "hold short")
        {
            return AtHoldShort(runway, "B738", DepartureCallsign);
        }

        AircraftState departure = InPosition(runway, "B738");
        if (where == "lining up")
        {
            departure.Phases = WithPhase(runway, new LineUpPhase());
        }

        return departure;
    }

    /// <summary>An aircraft on the final to <paramref name="landing"/>, <paramref name="distanceNm"/> before its landing threshold.</summary>
    private static AircraftState OnFinalTo(RunwayInfo landing, string type, double distanceNm, double groundSpeedKts)
    {
        double thresholdFt = LandingThreshold.DisplacementFt(landing, Layout(landing.AirportId));
        return AirborneAt(landing, type, thresholdFt - (distanceNm * GeoMath.FeetPerNm), groundSpeedKts, new FinalApproachPhase());
    }

    /// <summary>An aircraft in the air over the centreline of <paramref name="own"/>, at a ground speed in still air.</summary>
    private static AircraftState AirborneAt(RunwayInfo own, string type, double alongFt, double groundSpeedKts, Phase phase)
    {
        AircraftState aircraft = Aircraft(Crosser, type, own, Along(own, alongFt));
        aircraft.IsOnGround = false;
        aircraft.Altitude = own.ElevationFt + 100 + (Math.Max(0, -alongFt) / 20);
        aircraft.IndicatedAirspeed = groundSpeedKts * 100 / WindInterpolator.IasToTas(100, aircraft.Altitude);
        aircraft.VerticalSpeed = phase is FinalApproachPhase ? -500 : 700;
        aircraft.Phases = WithPhase(own, phase);
        return aircraft;
    }

    private static CrossingArrival ArrivalRow(AircraftState departure, RunwayInfo runway, AircraftState arrival)
    {
        CrossingTrafficRow? row = Row(departure, runway, arrival);
        Assert.NotNull(row);
        Assert.Null(row.Ahead);
        Assert.Null(row.Wake);
        Assert.NotNull(row.Arrival);
        return row.Arrival;
    }

    private static void AssertNoRow(AircraftState departure, RunwayInfo runway, AircraftState other) =>
        Assert.Empty(Question(departure, runway, Now, other).Crossing);

    private static CrossingTrafficRow? Row(AircraftState departure, RunwayInfo runway, AircraftState other)
    {
        IReadOnlyList<CrossingTrafficRow> rows = Question(departure, runway, Now, other).Crossing;
        Assert.True(rows.Count <= 1);
        return rows.SingleOrDefault();
    }

    private static TakeoffQuestion Question(AircraftState departure, RunwayInfo runway, double now, params AircraftState[] others) =>
        TakeoffRows.QuestionOf(
            departure,
            new GateInputs
            {
                Runway = runway,
                Layout = Layout(runway.AirportId),
                Aircraft = [.. others, departure],
                AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
                NowSeconds = now,
                LagSeconds = LagSeconds,
                Wind = null,
            }
        );
}
