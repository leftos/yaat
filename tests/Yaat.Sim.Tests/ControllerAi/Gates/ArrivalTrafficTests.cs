using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Who is an arrival to OAK 28R, and when it reaches the landing threshold.</summary>
[Collection("NavDbMutator")]
public partial class ArrivalTrafficTests
{
    private const string Callsign = "N152SP";

    public ArrivalTrafficTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static RunwayInfo Runway => Named("OAK", "28R");

    [Theory]
    [InlineData(2.0)]
    [InlineData(6.0)]
    public void OnFinal_ByDistanceOverGroundSpeed(double outNm)
    {
        AircraftState arrival = OnFinal(outNm, 65, new FinalApproachPhase());
        AssertRow(arrival, ArrivalLeg.Final, outNm);
    }

    /// <summary>The distance runs to the landing threshold, 300 ft past the pavement end on SFO 28R.</summary>
    [Fact]
    public void OnFinal_IsMeasuredToTheDisplacedThreshold()
    {
        RunwayInfo runway = Named("SFO", "28R");
        AircraftState arrival = Airborne(GeoMath.ProjectPoint(FollowTestHelpers.Threshold(runway), runway.TrueHeading.ToReciprocal(), 3), 140);
        arrival.TrueHeading = arrival.TrueTrack = runway.TrueHeading;
        arrival.Phases = WithPhase(runway, new FinalApproachPhase());
        double displacedNm = LandingThreshold.DisplacementFt(runway, Layout("SFO")) / GeoMath.FeetPerNm;
        Assert.True(displacedNm > 0);
        Assert.Equal(3 + displacedNm, Assert.Single(To(runway, null, arrival)).DistanceNm!.Value, 2);
    }

    /// <summary>3-10-3 protects the threshold from any arrival, so no landing clearance is needed on the base or final.</summary>
    [Fact]
    public void AssignedAndNotCleared_OnFinal_Counts()
    {
        AircraftState arrival = OnFinal(3, 90, new FinalApproachPhase());
        Assert.Null(arrival.Phases!.LandingClearance);
        AssertRow(arrival, ArrivalLeg.Final, 3);
    }

    [Fact]
    public void Unassigned_OnThisFinal_Counts()
    {
        AircraftState arrival = OnFinal(3, 90, new FinalApproachPhase());
        arrival.Phases = null;
        AssertRow(arrival, ArrivalLeg.Final, 3);
        Assert.Empty(To(Named("OAK", "28L"), null, arrival));
    }

    [Fact]
    public void OnBase_ByPath()
    {
        // 1.2 NM with a square corner, less (2 - pi/2) turn radii of 0.207 NM.
        ArrivalEstimate row = AssertRow(OnBase(0.7, 0.5, 65), ArrivalLeg.Base, 1.111);
        Assert.Equal(61.5, row.SecondsAtPresentSpeed!.Value, 0.6);
    }

    /// <summary>
    /// Inside one turn radius (0.207 NM at 65 kt) the arc that is left is measured: 59 degrees of it from 0.1 NM off the final. Rolling
    /// out past the threshold, it reads the straight line.
    /// </summary>
    [Theory]
    [InlineData(0.7, 0.1, 0.7355)]
    [InlineData(0.05, 0.1, 0.1118)]
    public void OnBaseInsideTheTurnRadius_ByTheArcLeft(double outNm, double rightNm, double pathNm)
    {
        ArrivalEstimate row = Assert.Single(To(Runway, null, OnBase(outNm, rightNm, 65)));
        Assert.Equal(ArrivalLeg.Base, row.Leg);
        Assert.Equal(pathNm, row.DistanceNm!.Value, 0.002);
    }

    /// <summary>An entry straight down the base, a 360 on it and S-turns on it read no later than the base flown on.</summary>
    [Fact]
    public void EntryAndManoeuvresOnTheBase_AreNoLaterThanTheBase()
    {
        double baseNm = Assert.Single(To(Runway, null, OnBase(0.7, 1.5, 90))).DistanceNm!.Value;
        AircraftState entering = OnBase(0.7, 1.5, 90);
        entering.Phases!.Phases.Insert(0, Entry(OffThreshold(0.7, 0.8), PatternEntryKind.Base));
        Assert.Equal(baseNm, Assert.Single(To(Runway, null, entering)).DistanceNm!.Value, 0.002);

        AircraftState orbiting = Orbiting(OnBase(0.7, 1.5, 90));
        Assert.Equal(baseNm, Assert.Single(To(Runway, null, orbiting)).DistanceNm!.Value, 0.002);

        AircraftState sTurning = STurning(OnBase(0.7, 1.5, 90));
        double straightNm = GeoMath.DistanceNm(sTurning.Position, FollowTestHelpers.Threshold(Runway));
        Assert.InRange(Assert.Single(To(Runway, null, sTurning)).DistanceNm!.Value, straightNm - 0.001, baseNm);
    }

    [Fact]
    public void TurningFinal_Counts()
    {
        AircraftState arrival = OnFinal(0.7, 65, new FinalApproachPhase());
        arrival.TrueHeading = arrival.TrueTrack = Runway.TrueHeading + 60;
        AssertRow(arrival, ArrivalLeg.Final, 0.7);
    }

    [Fact]
    public void EnteringTheBase_ByPath()
    {
        AircraftState arrival = OnBase(0.7, 1.5, 90);
        LatLon join = OffThreshold(0.7, 0.8);
        arrival.Phases!.Phases.Insert(0, Entry(join, PatternEntryKind.Base));

        // 2.2 NM with a square corner, less (2 - pi/2) radii of the turn at the base's planned speed.
        double radiusNm = BasePhase.TurnRadiusNm(AircraftPerformance.BaseSpeed("C172", AircraftCategory.Piston), AircraftCategory.Piston);
        double pathNm = 0.7 + 1.5 - ((2 - (Math.PI / 2)) * radiusNm);
        TestContext.Current.TestOutputHelper?.WriteLine($"{pathNm:F3} NM");
        AssertRow(arrival, ArrivalLeg.Base, pathNm);
    }

    [Fact]
    public void OnBase_PathUnmeasurable_HasNoTimeAndNoDistance()
    {
        AircraftState arrival = OnBase(0.7, 0.5, 65);
        arrival.Phases = WithPhase(Runway, new BasePhase());
        Assert.Equal(new ArrivalEstimate(Callsign, ArrivalLeg.Base, null, null, null), Assert.Single(To(Runway, null, arrival)));
    }

    [Fact]
    public void NoGroundSpeed_HasNoTime()
    {
        ArrivalEstimate row = Assert.Single(To(Runway, null, OnFinal(1, 0, new FinalApproachPhase())));
        Assert.Null(row.SecondsAtPresentSpeed);
        Assert.Null(row.LatestSeconds);
        Assert.Equal(1, row.DistanceNm!.Value, 2);
    }

    /// <summary>Told a short approach, the base comes right after the numbers, sooner than the circuit's own base turn.</summary>
    [Theory]
    [InlineData(-0.3)]
    [InlineData(0.4)]
    public void ShortApproach_CountsBeforeAbeamToo_ByItsShortPath(double pastAbeamNm)
    {
        AircraftState arrival = OnDownwind(pastAbeamNm, 90);
        Assert.True(PatternCommandHandler.TryMakeShortApproach(arrival).Success);
        ArrivalEstimate row = Assert.Single(To(Runway, null, arrival));
        Assert.Equal(ArrivalLeg.Downwind, row.Leg);
        if (pastAbeamNm < 0.1)
        {
            Assert.True(row.DistanceNm < Assert.Single(To(Runway, null, Cleared(OnDownwind(pastAbeamNm, 90)))).DistanceNm);
        }
    }

    [Fact]
    public void ShortApproachStillInTheReactionDelay_CountsBeforeAbeam()
    {
        AircraftState arrival = OnDownwind(-0.3, 90);
        Defer(arrival, null, new MakeShortApproachCommand());
        Assert.Equal(ArrivalLeg.Downwind, Assert.Single(To(Runway, null, arrival)).Leg);
    }

    [Fact]
    public void DownwindPastAbeam_ByPath()
    {
        ArrivalEstimate row = Assert.Single(To(Runway, null, OnDownwind(0.1, 90)));
        Assert.Equal(ArrivalLeg.Downwind, row.Leg);
        Assert.InRange(row.DistanceNm!.Value, 0.8, AirborneFollowHelper.SequenceRemainingPathNm(OnDownwind(0.1, 90), Runway));
    }

    [Fact]
    public void DownwindBeforeAbeam_NotCleared_IsIgnored() => Assert.Empty(To(Runway, null, OnDownwind(-0.3, 90)));

    [Theory]
    [InlineData(ClearanceType.ClearedToLand)]
    [InlineData(ClearanceType.ClearedForOption)]
    [InlineData(ClearanceType.ClearedTouchAndGo)]
    public void DownwindBeforeAbeam_Cleared_ByPath(ClearanceType clearance)
    {
        AircraftState arrival = OnDownwind(-0.3, 90);
        arrival.Phases!.LandingClearance = clearance;
        Assert.Equal(ArrivalLeg.Downwind, Assert.Single(To(Runway, null, arrival)).Leg);
    }

    [Fact]
    public void DownwindBeforeAbeam_ClearedAheadOfItsEntry_Counts()
    {
        AircraftState arrival = OnDownwind(-0.3, 90);
        arrival.Pattern.PendingLandingClearance = new PendingLandingClearance(ClearanceType.ClearedToLand, "28R", null, null, null, false);
        Assert.Single(To(Runway, null, arrival));
        Assert.Empty(To(Named("OAK", "28L"), null, arrival));
    }

    public static TheoryData<ParsedCommand> LandingFamily =>
        [
            new ClearedToLandCommand(),
            new ClearedToLandCommand { RunwayId = "28R" },
            new LandAndHoldShortCommand("33"),
            new ForceLandingCommand(),
            new ClearedForOptionCommand(null, null, null),
            new TouchAndGoCommand("28R", null, null, null),
            new StopAndGoCommand(null, null, null),
            new LowApproachCommand(null, null, null),
        ];

    [Theory]
    [MemberData(nameof(LandingFamily))]
    public void PendingLandingClearance_CountsAsIssued(ParsedCommand command)
    {
        AircraftState arrival = OnDownwind(-0.3, 90);
        Defer(arrival, null, command);
        Assert.Equal(ArrivalLeg.Downwind, Assert.Single(To(Runway, null, arrival)).Leg);
    }

    [Fact]
    public void PendingClearanceBehindAWaitOrACondition_IsNoClearance()
    {
        AircraftState waiting = OnDownwind(-0.3, 90);
        Defer(waiting, null, new WaitCommand(30), new ClearedToLandCommand());
        AircraftState conditional = OnDownwind(-0.3, 90);
        Defer(conditional, new LevelCondition(500), new ClearedToLandCommand());
        Assert.Empty(To(Runway, null, waiting));
        Assert.Empty(To(Runway, null, conditional));
    }

    [Fact]
    public void PendingGoAroundOrCancel_ReleasesNothing()
    {
        foreach (ParsedCommand command in new ParsedCommand[] { new GoAroundCommand(null, null, null, false), new CancelLandingClearanceCommand() })
        {
            AircraftState arrival = OnFinal(2, 90, new FinalApproachPhase());
            arrival.Phases!.LandingClearance = ClearanceType.ClearedToLand;
            Defer(arrival, null, command);
            AssertRow(arrival, ArrivalLeg.Final, 2);
        }
    }

    [Fact]
    public void StraightInEntry_ByPath()
    {
        AircraftState arrival = OnFinal(0, 90, new FinalApproachPhase());
        arrival.Position = OffThreshold(5, 2);
        arrival.TrueHeading = arrival.TrueTrack = Runway.TrueHeading + 90;
        arrival.Phases!.Phases.Insert(0, Entry(OffThreshold(3, 0), PatternEntryKind.Final));
        AssertRow(arrival, ArrivalLeg.Inbound, GeoMath.DistanceNm(arrival.Position, OffThreshold(3, 0)) + 3);
    }

    [Fact]
    public void InstrumentApproachNotYetOnFinal_ByDistance()
    {
        LatLon threshold = FollowTestHelpers.Threshold(Runway);
        AircraftState arrival = Airborne(OffThreshold(6, 3), 170);
        arrival.TrueHeading = arrival.TrueTrack = Runway.TrueHeading + 30;
        arrival.Phases = WithPhase(
            Runway,
            new InterceptCoursePhase
            {
                FinalApproachCourse = Runway.TrueHeading,
                ThresholdLat = threshold.Lat,
                ThresholdLon = threshold.Lon,
                AssignedInterceptHeading = null,
            }
        );
        AssertRow(arrival, ArrivalLeg.Inbound, GeoMath.DistanceNm(arrival.Position, threshold));
    }

    /// <summary>Cleared to a runway it is not assigned to while it follows traffic, it has no path yet: the straight line is never longer.</summary>
    [Fact]
    public void FollowerClearedToLand_ByTheStraightLine()
    {
        AircraftState arrival = Airborne(OffThreshold(-1, 2), 90);
        arrival.Phases = new PhaseList();
        arrival.Phases.Add(new VfrFollowPhase("N1", patternReturn: null) { Status = PhaseStatus.Active });
        Assert.Empty(To(Runway, null, arrival));
        arrival.Phases.LandingClearance = ClearanceType.ClearedToLand;
        arrival.Phases.ClearedRunwayId = "28R";
        AssertRow(arrival, ArrivalLeg.Inbound, GeoMath.DistanceNm(arrival.Position, FollowTestHelpers.Threshold(Runway)));
    }

    [Theory]
    [InlineData(PatternEntryLeg.Upwind)]
    [InlineData(PatternEntryLeg.Crosswind)]
    public void UpwindAndCrosswind_AreIgnored(PatternEntryLeg leg)
    {
        AircraftState aircraft = Airborne(OffThreshold(-2, 0.2), 80);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, leg);
        aircraft.Phases!.LandingClearance = ClearanceType.ClearedToLand;
        Assert.Empty(To(Runway, null, aircraft));
    }

    /// <summary>Past the threshold and still in the air it is there now, not far away.</summary>
    [Fact]
    public void PastTheThresholdAirborne_IsThereNow()
    {
        ArrivalEstimate row = AssertRow(OnFinal(-0.1, 65, new LandingPhase()), ArrivalLeg.Final, 0);
        Assert.Equal(0, row.LatestSeconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoAroundOrLowApproach_CountsUntilTheThreshold(bool goAround)
    {
        AircraftState arrival = OnFinal(1, 80, goAround ? new GoAroundPhase { ReenterPattern = true } : new LowApproachPhase());
        AssertRow(arrival, ArrivalLeg.Final, 1);
        arrival.Position = OffThreshold(-0.2, 0);
        Assert.Empty(To(Runway, null, arrival));
    }

    [Fact]
    public void LowApproachOverThisRunway_ClearedToAnother_CountsHereOnly()
    {
        var pass = new LowApproachPhase();
        AircraftState arrival = OnFinal(1, 80, pass);
        pass.OnStart(Context(arrival));
        RunwayInfo parallel = Named("OAK", "28L");
        arrival.Phases!.AssignedRunway = parallel;
        arrival.Phases.LandingClearance = ClearanceType.ClearedToLand;
        AssertRow(arrival, ArrivalLeg.Final, 1);
        Assert.Empty(To(parallel, null, arrival));
    }

    [Fact]
    public void AnotherAirportsRunwayOfTheSameName_IsIgnored()
    {
        AircraftState arrival = OnFinal(3, 90, new FinalApproachPhase());
        arrival.Phases!.AssignedRunway = Named("SFO", "28R");
        arrival.Phases.LandingClearance = ClearanceType.ClearedToLand;
        Assert.Empty(To(Runway, null, arrival));
    }

    /// <summary>The one that must be gone first is not credited with the speed it still has to lose, nor with a headwind it will meet.</summary>
    [Fact]
    public void LatestSeconds_IsTheLaterOfPresentAndLandingSpeed()
    {
        double landingKts = AircraftPerformance.ApproachSpeed("C172", AircraftCategory.Piston);
        AircraftState fast = OnFinal(5, landingKts + 40, new FinalApproachPhase());
        ArrivalEstimate row = Assert.Single(To(Runway, null, fast));
        Assert.Equal(5 / landingKts * 3600, row.LatestSeconds!.Value, 0.6);
        Assert.True(row.SecondsAtPresentSpeed < row.LatestSeconds);

        var wind = new SurfaceWind(Runway.TrueHeading.ToMagnetic(fast.Declination).Degrees, 15, 40, Variable: false);
        Assert.Equal(5 / (landingKts - 15) * 3600, Assert.Single(To(Runway, wind, fast)).LatestSeconds!.Value, 0.6);
        Assert.Equal(row, Assert.Single(To(Runway, wind with { Variable = true }, fast)));

        ArrivalEstimate slow = Assert.Single(To(Runway, null, OnFinal(5, landingKts - 10, new FinalApproachPhase())));
        Assert.Equal(slow.SecondsAtPresentSpeed, slow.LatestSeconds);
    }

    private static ArrivalEstimate AssertRow(AircraftState arrival, ArrivalLeg leg, double distanceNm)
    {
        ArrivalEstimate row = Assert.Single(To(Runway, null, arrival));
        Assert.Equal((arrival.Callsign, leg), (row.Callsign, row.Leg));
        Assert.Equal(distanceNm, row.DistanceNm!.Value, 0.01);
        Assert.Equal(distanceNm / arrival.GroundSpeed * 3600, row.SecondsAtPresentSpeed!.Value, 0.6);
        return row;
    }

    private static IReadOnlyList<ArrivalEstimate> To(RunwayInfo runway, SurfaceWind? wind, params AircraftState[] aircraft) =>
        ArrivalTraffic.To(
            new GateInputs
            {
                Runway = runway,
                Layout = Layout(runway.AirportId),
                Aircraft = aircraft,
                AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
                NowSeconds = 100,
                LagSeconds = 5,
                Wind = wind,
            }
        );

    private static AirportGroundLayout Layout(string airport) =>
        new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"no layout for {airport}");

    private static RunwayInfo Named(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    /// <summary>The point <paramref name="outNm"/> before 28R's threshold and <paramref name="rightNm"/> to the right of its final.</summary>
    private static LatLon OffThreshold(double outNm, double rightNm) => FollowTestHelpers.OffFinal(Runway, outNm, rightNm);

    /// <summary>A C172 700 ft above the field on the runway heading, at <paramref name="groundSpeedKts"/> in still air.</summary>
    private static AircraftState Airborne(LatLon position, double groundSpeedKts)
    {
        AircraftState aircraft = FollowTestHelpers.MakeVfr(Callsign, position, Runway.TrueHeading, 700, 0);
        aircraft.AirportId = "OAK";
        aircraft.VerticalSpeed = -500;
        aircraft.IndicatedAirspeed = groundSpeedKts * 100 / WindInterpolator.IasToTas(100, 700);
        return aircraft;
    }

    private static AircraftState OnFinal(double outNm, double groundSpeedKts, Phase phase)
    {
        AircraftState aircraft = Airborne(OffThreshold(outNm, 0), groundSpeedKts);
        aircraft.Phases = WithPhase(Runway, phase);
        return aircraft;
    }

    /// <summary>On 28R's right base, <paramref name="rightNm"/> from the final it will join <paramref name="outNm"/> out.</summary>
    private static AircraftState OnBase(double outNm, double rightNm, double groundSpeedKts)
    {
        AircraftState aircraft = Airborne(OffThreshold(outNm, rightNm), groundSpeedKts);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, PatternEntryLeg.Base);
        aircraft.TrueHeading = aircraft.TrueTrack = Runway.TrueHeading - 90;
        return aircraft;
    }

    /// <summary>On 28R's right downwind, its leg ticked once where it is so that it knows whether it is past abeam.</summary>
    private static AircraftState OnDownwind(double pastAbeamNm, double groundSpeedKts)
    {
        AircraftState aircraft = Airborne(OffThreshold(pastAbeamNm, 0.8), groundSpeedKts);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, PatternEntryLeg.Downwind);
        aircraft.TrueHeading = aircraft.TrueTrack = Runway.TrueHeading.ToReciprocal();
        aircraft.Phases!.CurrentPhase!.OnTick(Context(aircraft));
        return aircraft;
    }

    private static PatternEntryPhase Entry(LatLon join, PatternEntryKind kind) =>
        new()
        {
            EntryLat = join.Lat,
            EntryLon = join.Lon,
            PatternAltitude = 1000,
            Kind = kind,
            Status = PhaseStatus.Active,
        };

    private static PhaseList WithPhase(RunwayInfo runway, Phase phase)
    {
        var phases = new PhaseList { AssignedRunway = runway };
        phase.Status = PhaseStatus.Active;
        phases.Add(phase);
        return phases;
    }

    private static PhaseContext Context(AircraftState aircraft) =>
        new()
        {
            Aircraft = aircraft,
            ActiveRunways = ActiveRunways.Empty,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1,
            Runway = Runway,
            FieldElevation = Runway.ElevationFt,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = 80,
        };

    private static void Defer(AircraftState aircraft, BlockCondition? condition, params ParsedCommand[] commands) =>
        aircraft.DeferredDispatches.Add(
            new DeferredDispatch(4, new CompoundCommand([new ParsedBlock(condition, [.. commands])])) { IsReactionDelay = true }
        );
}
