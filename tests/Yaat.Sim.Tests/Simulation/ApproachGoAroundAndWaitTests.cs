using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A bare WAIT on an approach leg keeps the approach; a go-around outside the final approach fix is never refused: it ends the
/// approach and flies the given heading, else the present heading, to the given altitude, else the higher of the present
/// altitude and 2,000 ft above the airport, whether issued now or fired later from a WAIT or a condition; a bare go-around
/// inside the final approach fix still flies the missed approach. Real KOAK, KCCR and KACV navdata.
/// </summary>
public class ApproachGoAroundAndWaitTests(ITestOutputHelper output)
{
    private const string Callsign = "APCH1";

    /// <summary>The approach leg an aircraft is flying when the command arrives.</summary>
    public enum ApproachLeg
    {
        InterceptCourse,
        ApproachNavigation,
        ProcedureTurn,
        HoldInLieu,
        FinalOutsideFaf,
        FinalInsideFaf,
    }

    private SimulationEngine BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).EnableCategory("CommandDispatcher", LogLevel.Debug).InitializeSimLog();

        return new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
    }

    internal static AircraftState OnLeg(SimulationEngine engine, ApproachLeg leg) =>
        leg switch
        {
            ApproachLeg.InterceptCourse => WithIlsClearance(FollowSequenceRefusalTests.AddApproachFollower(engine, 6.0)),
            ApproachLeg.ApproachNavigation => WithIlsClearance(FollowSequenceRefusalTests.AddApproachNavigationFollower(engine)),
            ApproachLeg.ProcedureTurn => AddClearedForApproach<ProcedureTurnPhase>(engine, KccrX19RFromSouth),
            ApproachLeg.HoldInLieu => AddClearedForApproach<HoldingPatternPhase>(engine, KacvR01DctSegve()),
            ApproachLeg.FinalOutsideFaf => AddOnFinal(engine, 8.0),
            ApproachLeg.FinalInsideFaf => AddOnCenterlineFinal(engine, 3.0),
            _ => throw new ArgumentOutOfRangeException(nameof(leg), leg, "no setup for this approach leg"),
        };

    internal static RunwayInfo Oak28R() =>
        NavigationDatabase.Instance.GetRunway("KOAK", "28R") ?? throw new InvalidOperationException("KOAK 28R missing from navdata");

    /// <summary>The follower flies IFR on the real KOAK ILS 28R clearance, its published missed approach included.</summary>
    internal static AircraftState WithIlsClearance(AircraftState ac)
    {
        RunwayInfo rwy = Oak28R();
        CifpApproachProcedure procedure =
            NavigationDatabase.Instance.GetApproach("KOAK", "I28R") ?? throw new InvalidOperationException("KOAK I28R missing from CIFP");
        ac.FlightPlan.FlightRules = "IFR";
        ac.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28R",
            AirportCode = "KOAK",
            RunwayId = "28R",
            FinalApproachCourse = rwy.TrueHeading,
            Procedure = procedure,
            MissedApproachFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, rwy),
        };
        return ac;
    }

    /// <summary>The KOAK 28R intercept follower advanced onto its final, <paramref name="distanceNm"/> from the threshold.</summary>
    private static AircraftState AddOnFinal(SimulationEngine engine, double distanceNm)
    {
        AircraftState ac = WithIlsClearance(FollowSequenceRefusalTests.AddApproachFollower(engine, distanceNm));
        ac.Phases!.AdvanceToNext(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        FinalApproachPhase final = Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase);
        final.DistanceToThresholdNm = distanceNm;
        return ac;
    }

    /// <summary>The final follower moved onto the 28R extended centerline, <paramref name="distanceNm"/> from the threshold.</summary>
    private static AircraftState AddOnCenterlineFinal(SimulationEngine engine, double distanceNm)
    {
        AircraftState ac = AddOnFinal(engine, distanceNm);
        RunwayInfo rwy = Oak28R();
        ac.Position = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), distanceNm);
        return ac;
    }

    /// <summary>Where and how an aircraft built by <see cref="AddClearedForApproach{T}"/> is cleared.</summary>
    internal sealed record ApproachSetup(
        string Airport,
        string ApproachId,
        string DctFix,
        LatLon Position,
        TrueHeading Heading,
        double Altitude,
        double Declination
    );

    /// <summary>KCCR LDA RWY 19R from south-west of KTLIN, direct KTLIN: the chain engages the procedure turn at KTLIN.</summary>
    private static readonly ApproachSetup KccrX19RFromSouth = new(
        "KCCR",
        "X19R",
        "KTLIN",
        new LatLon(37.88, -122.28),
        new TrueHeading(41.0),
        6000,
        13.0
    );

    /// <summary>A KACV RNAV (GPS) RWY 1 clearance direct SEGVE from south-west of it: the chain flies the hold-in-lieu at SEGVE.</summary>
    private static ApproachSetup KacvR01DctSegve()
    {
        (double Lat, double Lon) segve = NavigationDatabase.Instance.GetFixPosition("SEGVE") ?? throw new InvalidOperationException("SEGVE missing");
        return new ApproachSetup("KACV", "R01", "SEGVE", new LatLon(segve.Lat - 0.15, segve.Lon - 0.1), new TrueHeading(30.0), 4000, 15.0);
    }

    /// <summary>A C172 cleared for the approach (the real CAPP chain), its phase list advanced to the first <typeparamref name="T"/>.</summary>
    internal static AircraftState AddClearedForApproach<T>(SimulationEngine engine, ApproachSetup setup)
        where T : Phase
    {
        (double Lat, double Lon) fix =
            NavigationDatabase.Instance.GetFixPosition(setup.DctFix) ?? throw new InvalidOperationException($"{setup.DctFix} missing");
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            Position = setup.Position,
            TrueHeading = setup.Heading,
            TrueTrack = setup.Heading,
            Altitude = setup.Altitude,
            IndicatedAirspeed = 110,
            IsOnGround = false,
            Declination = setup.Declination,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = setup.Airport,
                Destination = setup.Airport,
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(2000),
                CruiseSpeed = 110,
            },
            Procedure = new AircraftProcedure(),
        };
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = setup.DctFix, Position = new LatLon(fix.Lat, fix.Lon) });
        var cmd = new ClearedApproachCommand(
            setup.ApproachId,
            setup.Airport,
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: setup.DctFix,
            DctFixLat: fix.Lat,
            DctFixLon: fix.Lon,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult capp = ApproachCommandHandler.TryClearedApproach(cmd, ac, 0);
        Assert.True(capp.Success, capp.Message);
        engine.World.AddAircraft(ac);

        PhaseList phases = ac.Phases!;
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        if (phases.CurrentPhase is { Status: PhaseStatus.Pending })
        {
            phases.Start(ctx);
        }

        while ((phases.CurrentPhase is not null) && (phases.CurrentPhase is not T))
        {
            phases.AdvanceToNext(ctx);
        }

        Assert.IsType<T>(phases.CurrentPhase);
        return ac;
    }

    private static DispatchContext Context() => TestDispatch.Context(new SerializableRandom(42));

    /// <summary>
    /// Inside the FAF as the go-around reads it: <see cref="PatternCommandHandler.OutsideTheFinalApproachFixRunway"/> finds no runway.
    /// </summary>
    private static bool InsideFaf(AircraftState ac) => PatternCommandHandler.OutsideTheFinalApproachFixRunway(ac, null) is null;

    private CommandResult Dispatch(AircraftState ac, CompoundCommand compound, DispatchContext ctx)
    {
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, ctx);
        output.WriteLine($"on {ac.Phases?.CurrentPhase?.GetType().Name}: success={result.Success} — {result.Message}");
        return result;
    }

    private CommandResult Dispatch(AircraftState ac, string command) => Dispatch(ac, Parse(command), Context());

    private static CompoundCommand Parse(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    private (AircraftState Aircraft, PhaseList Phases, Phase Current, ApproachClearance Approach) Establish(ApproachLeg leg)
    {
        AircraftState ac = OnLeg(BuildEngine(), leg);
        return (ac, ac.Phases!, ac.Phases!.CurrentPhase!, ac.Phases!.ActiveApproach!);
    }

    /// <summary>The approach's phase list, current phase and clearance are the ones the aircraft had before, and nothing was cancelled.</summary>
    private static void AssertApproachKept(AircraftState ac, PhaseList phases, Phase current, ApproachClearance approach)
    {
        Assert.Same(phases, ac.Phases);
        Assert.Same(current, ac.Phases!.CurrentPhase);
        Assert.Same(approach, ac.Phases.ActiveApproach);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("cancelled by", StringComparison.Ordinal));
    }

    /// <summary>The higher of the aircraft's altitude and 2,000 ft above its assigned runway's airport, as whole feet.</summary>
    private static int PresentOrTwoThousandAboveTheAirport(AircraftState ac) =>
        (int)Math.Ceiling(Math.Max(ac.Altitude, ac.Phases!.AssignedRunway!.AirportElevationFt + 2000.0));

    /// <summary>
    /// The go-around was accepted, ended the approach clearance and flies <paramref name="heading"/> (magnetic) to
    /// <paramref name="altitudeFt"/>.
    /// </summary>
    private static void AssertGoesAroundOnHeadingAndEndsTheApproach(AircraftState ac, CommandResult result, MagneticHeading heading, int altitudeFt)
    {
        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Null(ac.Phases.ActiveApproach);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
        MagneticHeading flown = Assert.IsType<MagneticHeading>(goAround.AssignedMagneticHeading);
        Assert.Equal(heading.Degrees, flown.Degrees, 6);
        Assert.Equal(altitudeFt, goAround.TargetAltitude);
    }

    // ─── A bare WAIT keeps the approach ───

    public static TheoryData<ApproachLeg, bool> BareWaitOnEveryApproachLeg()
    {
        var data = new TheoryData<ApproachLeg, bool>();
        foreach (
            ApproachLeg leg in new[]
            {
                ApproachLeg.InterceptCourse,
                ApproachLeg.ApproachNavigation,
                ApproachLeg.ProcedureTurn,
                ApproachLeg.HoldInLieu,
                ApproachLeg.FinalOutsideFaf,
            }
        )
        {
            data.Add(leg, false);
            data.Add(leg, true);
        }

        return data;
    }

    /// <summary>A bare WAIT (time or distance, nothing chained) is queued and the approach flies on.</summary>
    [Theory]
    [MemberData(nameof(BareWaitOnEveryApproachLeg))]
    public void BareWait_KeepsTheApproach(ApproachLeg leg, bool byDistance)
    {
        (AircraftState ac, PhaseList phases, Phase current, ApproachClearance approach) = Establish(leg);
        ParsedCommand wait = byDistance ? new WaitDistanceCommand(2) : new WaitCommand(30);

        CommandResult result = Dispatch(ac, new CompoundCommand([new ParsedBlock(null, [wait])]), Context());

        Assert.True(result.Success, result.Message);
        AssertApproachKept(ac, phases, current, approach);
    }

    // ─── A go-around outside the FAF is never refused ───

    public static TheoryData<ApproachLeg> OutsideTheFaf() =>
        [ApproachLeg.ProcedureTurn, ApproachLeg.HoldInLieu, ApproachLeg.InterceptCourse, ApproachLeg.FinalOutsideFaf];

    /// <summary>
    /// Outside the FAF a bare go-around ends the approach and flies the present heading to the higher of the present altitude
    /// and 2,000 ft above the airport.
    /// </summary>
    [Theory]
    [MemberData(nameof(OutsideTheFaf))]
    public void BareGoAround_OutsideTheFaf_FliesPresentHeading_AndEndsTheApproach(ApproachLeg leg)
    {
        (AircraftState ac, _, _, _) = Establish(leg);
        Assert.False(InsideFaf(ac));
        (MagneticHeading heading, int altitudeFt) = (ac.MagneticHeading, PresentOrTwoThousandAboveTheAirport(ac));

        CommandResult result = Dispatch(ac, "GA");

        AssertGoesAroundOnHeadingAndEndsTheApproach(ac, result, heading, altitudeFt);
        Assert.Equal("Go around", result.Message);
    }

    /// <summary>Ticks a flown go-around may take before the test calls it hung.</summary>
    private const int HangGuardTicks = 300;

    /// <summary>
    /// Outside the FAF a bare go-around, ticked on a scenario engine, targets the magnetic heading it had at issue (turned true)
    /// and the higher of its altitude and 2,000 ft above the airport, and flies them: its heading settles on the target, it
    /// never descends, and it reaches the target altitude, the aircraft moving all the while. The KOAK final, low, climbs to
    /// 2,000 ft above the field; the KCCR procedure turn at 6,000, already above that, targets its own altitude and holds it.
    /// </summary>
    [Theory]
    [InlineData(ApproachLeg.FinalOutsideFaf, "OAK", true)]
    [InlineData(ApproachLeg.ProcedureTurn, "CCR", false)]
    public void BareGoAround_OutsideTheFaf_FliesPresentHeadingAndTheClimb_WhenTicked(ApproachLeg leg, string airport, bool climbsToFieldPlus2000)
    {
        _ = BuildEngine();
        SimulationEngine engine = DctKeepsApproachTestKit.NewEngine(airport);
        AircraftState ac = OnLeg(engine, leg);
        Assert.False(InsideFaf(ac));
        (MagneticHeading heading, int altitudeFt, double startFt, LatLon start) = (
            ac.MagneticHeading,
            PresentOrTwoThousandAboveTheAirport(ac),
            ac.Altitude,
            ac.Position
        );
        TrueHeading targetTrue = heading.ToTrue(ac.Declination);

        Assert.True(Dispatch(ac, "GA").Success);

        string callsign = ac.Callsign;
        double offDeg = double.MaxValue;
        int expectedFt = climbsToFieldPlus2000
            ? (int)Math.Ceiling(ac.Phases!.AssignedRunway!.AirportElevationFt + 2000.0)
            : (int)Math.Ceiling(startFt);
        Assert.Equal(expectedFt, altitudeFt);
        int goAroundTicks = 0;
        for (int t = 1; (t <= 30) || (offDeg > 1.0) || (ac.Altitude < altitudeFt - 50); t++)
        {
            Assert.True(
                t <= HangGuardTicks,
                $"heading {ac.TrueHeading.Degrees:F1} for {targetTrue.Degrees:F1}, {ac.Altitude:F0} ft for {altitudeFt}: never settled"
            );
            // A tick the go-around phase ran; one already at its target (the KCCR row) completes on its first.
            goAroundTicks += (ac.Phases?.CurrentPhase is GoAroundPhase) ? 1 : 0;
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
            Assert.True(ac.Altitude >= startFt - 50, $"t={t}: descended to {ac.Altitude:F0} from {startFt:F0}");
            // The go-around's heading stands after it completes (nothing follows it once the approach has ended); its altitude
            // target is the go-around's until then, and cleared, the aircraft level there, once it completes.
            TrueHeading target = Assert.IsType<TrueHeading>(ac.Targets.TargetTrueHeading);
            Assert.True(target.AbsAngleTo(targetTrue) <= 0.5, $"t={t}: target heading {target.Degrees:F1}, not {targetTrue.Degrees:F1}");
            Assert.True(
                (ac.Targets.TargetAltitude is null) || (ac.Targets.TargetAltitude == altitudeFt),
                $"t={t}: target altitude {ac.Targets.TargetAltitude}, not {altitudeFt}"
            );

            offDeg = ac.TrueHeading.AbsAngleTo(targetTrue);
        }

        output.WriteLine($"heading {ac.TrueHeading.Degrees:F1} on {targetTrue.Degrees:F1}, {ac.Altitude:F0} ft for {altitudeFt}");
        Assert.True(goAroundTicks >= 1, "never flew a tick in the go-around phase");
        Assert.True(GeoMath.DistanceNm(start, ac.Position) > 0.5, "the aircraft never moved: the engine did not tick it");
    }

    public static TheoryData<ApproachLeg, bool> AltitudeOnlyGoAroundOutsideTheFaf()
    {
        var data = new TheoryData<ApproachLeg, bool>();
        foreach (ApproachLeg leg in new[] { ApproachLeg.ProcedureTurn, ApproachLeg.InterceptCourse, ApproachLeg.FinalOutsideFaf })
        {
            data.Add(leg, false);
            data.Add(leg, true);
        }

        return data;
    }

    /// <summary>
    /// Outside the FAF a go-around with an altitude alone (its own, or a climb-and-maintain folded into it) ends the approach and
    /// flies the present heading to that altitude: the published missed approach is kept only inside the FAF.
    /// </summary>
    [Theory]
    [MemberData(nameof(AltitudeOnlyGoAroundOutsideTheFaf))]
    public void AltitudeOnlyGoAround_OutsideTheFaf_FliesPresentHeading_AtTheGivenAltitude(ApproachLeg leg, bool climbMaintainFolded)
    {
        (AircraftState ac, _, _, _) = Establish(leg);
        Assert.False(InsideFaf(ac));
        MagneticHeading heading = ac.MagneticHeading;
        CompoundCommand command = climbMaintainFolded
            ? Parse("CM 070, GA")
            : new CompoundCommand([new ParsedBlock(null, [new GoAroundCommand(null, 7000, null, RunwayHeading: false)])]);

        CommandResult result = Dispatch(ac, command, Context());

        AssertGoesAroundOnHeadingAndEndsTheApproach(ac, result, heading, 7000);
    }

    /// <summary>
    /// On the approach navigation leg within the published FAF's distance along the final (off the course, not yet on final), a
    /// bare go-around is inside the FAF: it keeps the approach and queues the published missed approach. The join to the course
    /// is proven by
    /// <see cref="Yaat3815GoAroundRulesTests.BareGoAround_InsideTheFafOffTheCourse_JoinsTheCourseToTheMap_ThenFliesThePublishedMissed"/>.
    /// </summary>
    [Fact]
    public void BareGoAround_OnApproachNavigationWithinTheFafDistance_FliesTheMissedApproach()
    {
        (AircraftState ac, _, _, ApproachClearance approach) = Establish(ApproachLeg.ApproachNavigation);
        Assert.True(InsideFaf(ac));

        CommandResult result = Dispatch(ac, "GA");

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Same(approach, ac.Phases.ActiveApproach);
        Assert.Contains(ac.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
    }

    /// <summary>Inside the FAF a bare go-around still flies the published missed approach.</summary>
    [Fact]
    public void BareGoAround_InsideTheFaf_FliesTheMissedApproach()
    {
        (AircraftState ac, _, _, _) = Establish(ApproachLeg.FinalInsideFaf);
        Assert.True(InsideFaf(ac));

        CommandResult result = Dispatch(ac, "GA");

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Contains(ac.Phases.Phases, p => p is ApproachNavigationPhase);
    }

    /// <summary>A visual approach has no final approach fix and no published missed approach: a bare go-around 6 nm out stands.</summary>
    [Fact]
    public void BareGoAround_OnVisualApproachOutsideFiveMiles_GoesAround()
    {
        AircraftState ac = OnVisualApproach(AddOnFinal(BuildEngine(), 6.0));
        Assert.False(FinalApproachFix.IsInside(ac, ac.Phases!.AssignedRunway!, null));

        CommandResult result = Dispatch(ac, "GA");

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
    }

    // ─── A go-around with a heading or an altitude is accepted and ends the approach ───

    public static TheoryData<ApproachLeg, string> AssignedGoAroundOutsideTheFaf()
    {
        var data = new TheoryData<ApproachLeg, string>();
        foreach (ApproachLeg leg in new[] { ApproachLeg.ProcedureTurn, ApproachLeg.InterceptCourse })
        {
            data.Add(leg, "GA 270");
            data.Add(leg, "GA RH 30");
            data.Add(leg, "GA RH");
        }

        return data;
    }

    /// <summary>A go-around with the controller's heading or altitude replaces the approach: accepted, and the clearance ends.</summary>
    [Theory]
    [MemberData(nameof(AssignedGoAroundOutsideTheFaf))]
    public void AssignedGoAround_OutsideTheFaf_IsAcceptedAndEndsTheApproach(ApproachLeg leg, string command)
    {
        (AircraftState ac, _, _, _) = Establish(leg);
        Assert.False(InsideFaf(ac));

        CommandResult result = Dispatch(ac, command);

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Null(ac.Phases.ActiveApproach);
    }

    /// <summary>A go-around on runway heading reads back the runway heading.</summary>
    [Fact]
    public void RunwayHeadingGoAround_ReadsBackRunwayHeading()
    {
        (AircraftState ac, _, _, _) = Establish(ApproachLeg.InterceptCourse);

        CommandResult result = Dispatch(ac, "GA RH");

        Assert.True(result.Success, result.Message);
        Assert.Equal("Go around, fly runway heading", result.Message);
    }

    /// <summary>
    /// A go-around with a heading and no altitude on the KCCR VOR RWY 19R procedure turn at 4,000 climbs to the highest of its
    /// altitude, the published missed-approach altitude and 2,000 ft above the field: it never descends.
    /// </summary>
    [Fact]
    public void GoAroundWithHeading_FromTheProcedureTurnAt4000_DoesNotDescend()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = OnLeg(engine, ApproachLeg.ProcedureTurn);
        ac.Altitude = 4000;

        CommandResult result = Dispatch(ac, "GA 270");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        output.WriteLine($"go-around target {goAround.TargetAltitude}");
        Assert.True(goAround.TargetAltitude >= 4000, $"go-around target {goAround.TargetAltitude} is below 4,000");

        double lowest = ac.Altitude;
        for (int t = 1; t <= 120; t++)
        {
            engine.TickOneSecond();
            ac = engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} left the world");
            lowest = Math.Min(lowest, ac.Altitude);
        }

        output.WriteLine($"lowest {lowest:F0}, now {ac.Altitude:F0}");
        Assert.True(lowest >= 4000 - 50, $"descended to {lowest:F0} after the go-around");
    }

    /// <summary>
    /// A go-around with a heading and no altitude on a visual approach (KOAK 28R, 6 nm, below the climb-out) targets the base
    /// climb-out of <see cref="GoAroundHelper.ResolveClimbOutAltitude"/>, or field elevation + 2,000 ft when it has none.
    /// </summary>
    [Fact]
    public void GoAroundWithHeading_OnAVisualApproach_KeepsTheClimbOutAltitude()
    {
        AircraftState ac = OnVisualApproach(AddOnFinal(BuildEngine(), 6.0));
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        int? climbOut = GoAroundHelper.ResolveClimbOutAltitude(ctx, ac.Phases!.TrafficDirection is not null, []);
        int expected = (int)Math.Ceiling(climbOut ?? (ctx.FieldElevation + 2000));
        output.WriteLine($"alt={ac.Altitude:F0} climb-out {climbOut} field {ctx.FieldElevation:F0}: expected {expected}");
        Assert.True(ac.Altitude < expected, $"already at or above the climb-out {expected} ({ac.Altitude:F0})");

        CommandResult result = Dispatch(ac, "GA 270");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        output.WriteLine($"go-around target {goAround.TargetAltitude}");
        Assert.Equal(expected, goAround.TargetAltitude);
    }

    /// <summary>
    /// A go-around with a heading and no altitude on a visual approach (KOAK 28R, 8 nm) at 3,000 ft, above the base climb-out:
    /// it never descends, its target at or above 3,000.
    /// </summary>
    [Fact]
    public void GoAroundWithHeading_OnAVisualApproach_AboveTheClimbOut_NeverDescends()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = OnVisualApproach(AddOnFinal(engine, 8.0));
        ac.Altitude = 3000;
        double atGoAround = ac.Altitude;

        CommandResult result = Dispatch(ac, "GA 270");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        output.WriteLine($"go-around target {goAround.TargetAltitude}");
        Assert.True(goAround.TargetAltitude >= atGoAround, $"go-around target {goAround.TargetAltitude} is below {atGoAround:F0}");

        string callsign = ac.Callsign;
        double lowest = ac.Altitude;
        for (int t = 1; t <= 30; t++)
        {
            engine.TickOneSecond();
            ac = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
            lowest = Math.Min(lowest, ac.Altitude);
        }

        output.WriteLine($"lowest {lowest:F0}, now {ac.Altitude:F0}");
        Assert.True(lowest >= atGoAround - 1.0, $"descended to {lowest:F0} after the go-around at {atGoAround:F0}");
    }

    /// <summary>
    /// A go-around with a traffic-pattern direction on a visual approach (KOAK 28R, 6 nm) is an instruction: it ends the approach
    /// clearance, and the aircraft goes around to re-enter left traffic.
    /// </summary>
    [Fact]
    public void GoAroundMakeLeftTraffic_OnAVisualApproach_EndsTheApproachClearance()
    {
        AircraftState ac = OnVisualApproach(AddOnFinal(BuildEngine(), 6.0));

        CommandResult result = Dispatch(ac, "GA MLT");

        Assert.True(result.Success, result.Message);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Null(ac.Phases.ActiveApproach);
        Assert.True(goAround.ReenterPattern);
        Assert.Equal(PatternDirection.Left, ac.Phases.TrafficDirection);
    }

    /// <summary>
    /// A go-around with a traffic-pattern direction from a VFR aircraft in the KCCR VOR RWY 19R procedure turn is an instruction:
    /// it ends the instrument approach clearance, as a go-around with a heading does.
    /// </summary>
    [Fact]
    public void GoAroundMakeLeftTraffic_VfrInTheProcedureTurn_EndsTheApproachClearance()
    {
        AircraftState ac = OnLeg(BuildEngine(), ApproachLeg.ProcedureTurn);
        Assert.True(ac.FlightPlan.IsVfr);
        Assert.False(VisualApproachHelper.IsOnVisualApproach(ac));

        CommandResult result = Dispatch(ac, "GA MLT");

        Assert.True(result.Success, result.Message);
        Assert.IsType<GoAroundPhase>(ac.Phases!.CurrentPhase);
        Assert.Null(ac.Phases.ActiveApproach);
    }

    /// <summary>The aircraft's approach clearance replaced by a visual approach to KOAK 28R (no procedure, no missed approach).</summary>
    private static AircraftState OnVisualApproach(AircraftState ac)
    {
        RunwayInfo rwy = Oak28R();
        ac.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = $"VIS{rwy.Designator}",
            AirportCode = rwy.AirportId,
            RunwayId = rwy.Designator,
            FinalApproachCourse = rwy.TrueHeading,
            Procedure = null,
        };
        Assert.True(VisualApproachHelper.IsOnVisualApproach(ac));
        return ac;
    }

    // ─── A queued or conditional bare go-around outside the FAF flies the present heading when it fires ───

    /// <summary>A bare go-around behind a WAIT fires outside the FAF as a typed one does: present heading, approach ended.</summary>
    [Fact]
    public void BareGoAround_FiredFromWait_OutsideTheFaf_FliesPresentHeading_AndEndsTheApproach()
    {
        (AircraftState ac, _, _, _) = Establish(ApproachLeg.ProcedureTurn);
        Assert.True(Dispatch(ac, "WAIT 5; GA").Success);
        DeferredDispatch deferred = Assert.Single(ac.DeferredDispatches);
        (MagneticHeading heading, int altitudeFt) = (ac.MagneticHeading, PresentOrTwoThousandAboveTheAirport(ac));

        CommandResult fired = Dispatch(ac, deferred.Payload, Context() with { PreserveConditionals = true });

        AssertGoesAroundOnHeadingAndEndsTheApproach(ac, fired, heading, altitudeFt);
    }

    /// <summary>A bare go-around queued behind a condition fires outside the FAF as a typed one does: present heading, approach ended.</summary>
    [Fact]
    public void BareGoAround_FiredFromCondition_OutsideTheFaf_FliesPresentHeading_AndEndsTheApproach()
    {
        (AircraftState ac, _, _, _) = Establish(ApproachLeg.ProcedureTurn);
        Assert.True(Dispatch(ac, "AT KTLIN GA").Success);
        CommandBlock block = Assert.Single(ac.Queue.Blocks);
        (MagneticHeading heading, int altitudeFt) = (ac.MagneticHeading, PresentOrTwoThousandAboveTheAirport(ac));

        CommandResult fired = block.ApplyAction!(ac, true);

        AssertGoesAroundOnHeadingAndEndsTheApproach(ac, fired, heading, altitudeFt);
    }
}
