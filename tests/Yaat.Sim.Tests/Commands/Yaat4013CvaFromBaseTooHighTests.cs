using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-4013: N172YY (C172, S3-FAT-7) on a base heading for KFAT 29L, `FH 030` (about 97 degrees off the 29L final, 293
/// magnetic), still at 3,800 ft about 2.5 nm out and 3 nm left of the final when cleared `CVA` (t=2282). The clearance
/// was judged a pattern entry (more than 90 degrees off the final) and `CvaPatternEntry` case D kept the lead-in entry:
/// the pilot turned left onto about 312 magnetic, flew up the runway's south side to a point 1.5 nm past the threshold
/// and reversed onto a 0.75 nm downwind, saying nothing. A pilot who cannot make the descent from a base keeps the
/// heading, says unable and requests vectors. The state is the bundle's reconstructed one (its snapshots end at t=968),
/// staged on real navdata.
/// </summary>
public sealed class Yaat4013CvaFromBaseTooHighTests(ITestOutputHelper output)
{
    private const string Callsign = "N172YY";

    /// <summary>Along the final from the 29L threshold at the clearance (negative: on the approach side), nm.</summary>
    private const double AlongTrackNm = -2.45;

    /// <summary>Across the final at the clearance (negative: left, south), nm.</summary>
    private const double CrossTrackNm = -3.01;

    private const double AltitudeMslFt = 3800.0;
    private const double HeadingMagDeg = 42.0;
    private const double AssignedMagDeg = 30.0;
    private const double IasKts = 98.0;

    /// <summary>How far off the assigned heading the aircraft may swing while it holds it, deg.</summary>
    private const double HoldToleranceDeg = 15.0;

    /// <summary>A heading this close to the runway heading, flown this far off the centerline, is flying the upwind way.</summary>
    private const double UpwindHeadingDeg = 45.0;

    private const double OffCenterlineNm = 0.6;

    /// <summary>The pilot's call when the base join is too high (the owner ruling's wording).</summary>
    private const string TooHighCall = "unable, too high for runway 29L, request vectors.";

    /// <summary>The spoken form of the call: the runway spelled as PhraseologyVerbalizer.SpellRunway spells it.</summary>
    private const string TooHighCallSpoken = "unable, too high for runway two nine left, request vectors.";

    /// <summary>
    /// An assigned heading more than 120 degrees off the 29L final (293 magnetic): 060 magnetic, about 127 degrees off, still
    /// meets the centerline ahead (about 4.7 nm out), so the join is judged from it and is a pattern entry.
    /// </summary>
    private const double PastJoinLimitAssignedMagDeg = 60.0;

    private const string LeadCallsign = "N456";

    /// <summary>
    /// The same spot at a height the base-descent check rates Feasible (Good): 3,000 ft MSL, about 2,670 ft above the 29L
    /// threshold, against N172YY's 3,800 ft that rates Marginal.
    /// </summary>
    private const double LowEnoughAltitudeMslFt = 3000.0;

    /// <summary>Cross-track beyond which an aircraft joining the final directly is still holding its heading, nm.</summary>
    private const double HoldingHeadingBeyondNm = 1.0;

    /// <summary>Within this of the centerline and of the runway heading, the aircraft has joined the final (nm, deg).</summary>
    private const double JoinedCrossTrackNm = 0.3;

    private const double JoinedHeadingDeg = 15.0;

    private static RunwayInfo Fat29L =>
        NavigationDatabase.Instance.GetRunway("FAT", "29L") ?? throw new InvalidOperationException("KFAT 29L missing");

    /// <summary>The issue's expected behaviour: unable, request vectors, and the heading held.</summary>
    [Fact]
    public void CvaOnABaseHeadingTooHigh_SaysUnableRequestVectors_AndHoldsTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(AltitudeMslFt, AssignedMagDeg);

        CommandResult result = engine.SendCommand(Callsign, "CVA");
        output.WriteLine($"CVA -> success={result.Success} '{result.Message}' unable='{result.PilotUnable?.Terminal}'");
        List<string> said = Said(ac);
        if (result.PilotUnable is { } unable)
        {
            said.Add(unable.Terminal);
        }

        double maxOffDeg = 0.0;
        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
            AircraftState now = Aircraft(engine);
            said.AddRange(Said(now));
            double offDeg = GeoMath.AbsBearingDifference(now.TrueHeading.ToMagnetic(now.Declination).Degrees, AssignedMagDeg);
            maxOffDeg = Math.Max(maxOffDeg, offDeg);
        }

        Assert.False(result.Success);
        Assert.Equal(TooHighCall, result.PilotUnable?.Terminal);
        Assert.EndsWith(TooHighCallSpoken, result.PilotUnable?.Tts, StringComparison.Ordinal);
        Assert.Equal(1, said.Count(s => s == TooHighCall));
        Assert.Equal(AssignedMagDeg, ac.Targets.AssignedMagneticHeading?.Degrees);
        Assert.Null(ac.Phases?.ActiveApproach);

        Assert.True(
            maxOffDeg <= HoldToleranceDeg,
            $"heading swung up to {maxOffDeg:F0} deg off the assigned {AssignedMagDeg:000} in the 60 s after CVA"
        );
    }

    /// <summary>
    /// The flight path after the CVA: the pilot never turns to fly the upwind way, away from the final it was turned toward. No
    /// heading within 45 degrees of the runway heading while more than 0.6 nm off the centerline on the approach side.
    /// </summary>
    [Fact]
    public void CvaOnABaseHeadingTooHigh_NeverTurnsUpwindAwayFromTheFinal()
    {
        (SimulationEngine engine, _) = Build(AltitudeMslFt, AssignedMagDeg);
        RunwayInfo rwy = Fat29L;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);

        _ = engine.SendCommand(Callsign, "CVA");

        for (int t = 1; t <= 180; t++)
        {
            engine.TickOneSecond();
            AircraftState now = Aircraft(engine);
            double crossNm = GeoMath.SignedCrossTrackDistanceNm(now.Position, threshold, rwy.TrueHeading);
            double outNm = GeoMath.AlongTrackDistanceNm(now.Position, threshold, rwy.TrueHeading.ToReciprocal());
            double offRunwayDeg = now.TrueHeading.AbsAngleTo(rwy.TrueHeading);
            bool upwindAwayFromFinal = (outNm > 0.0) && (Math.Abs(crossNm) > OffCenterlineNm) && (offRunwayDeg < UpwindHeadingDeg);
            Assert.False(
                upwindAwayFromFinal,
                $"t+{t}s: heading {now.TrueHeading.ToMagnetic(now.Declination).Degrees:000} magnetic, {offRunwayDeg:F0} deg off the runway "
                    + $"heading, {Math.Abs(crossNm):F2} nm off the centerline {outNm:F2} nm out, phase {now.Phases?.CurrentPhase?.Name}"
            );
        }
    }

    /// <summary>CVAF (the RPO override) skips the height check: at the too-high geometry it is accepted, with no unable.</summary>
    [Fact]
    public void CvafOnABaseHeadingTooHigh_IsAccepted()
    {
        (SimulationEngine engine, AircraftState ac) = Build(AltitudeMslFt, AssignedMagDeg);

        CommandResult result = engine.SendCommand(Callsign, "CVAF");

        Assert.True(result.Success, result.Message);
        Assert.Null(result.PilotUnable);
        Assert.NotNull(ac.Phases?.ActiveApproach);
    }

    /// <summary>The follow form of the CVA bypasses the height check: at the too-high geometry it is accepted, with no unable.</summary>
    [Fact]
    public void CvaFollowOnABaseHeadingTooHigh_BypassesTheHeightCheck()
    {
        (SimulationEngine engine, AircraftState ac) = Build(AltitudeMslFt, AssignedMagDeg);
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Approach.LastReportedTrafficCallsign = LeadCallsign;

        CommandResult result = engine.SendCommand(Callsign, $"CVA 29L FOLLOW {LeadCallsign}");

        Assert.True(result.Success, result.Message);
        Assert.Null(result.PilotUnable);
        Assert.Equal(LeadCallsign, ac.Approach.FollowingCallsign);
    }

    /// <summary>
    /// An assigned heading more than 120 degrees off the final keeps the YAAT-3799 pattern entry, however high: no direct join
    /// (no intercept of the final from the heading) and no unable, a circuit with a base leg instead.
    /// </summary>
    [Fact]
    public void CvaOnAnAssignedHeadingBeyond120_StillEntersThePattern()
    {
        (SimulationEngine engine, AircraftState ac) = Build(AltitudeMslFt, PastJoinLimitAssignedMagDeg);

        CommandResult result = engine.SendCommand(Callsign, "CVA");

        Assert.True(result.Success, result.Message);
        Assert.Null(result.PilotUnable);
        Assert.DoesNotContain(PhaseList(ac), p => p is InterceptCoursePhase);
        Assert.Contains(PhaseList(ac), p => p is BasePhase);
    }

    /// <summary>
    /// Owner ruling: the same base heading at a height the base-descent check rates Good joins the final directly. The pilot
    /// holds 030 and turns final at the centerline, with no pattern entry and no downwind.
    /// </summary>
    [Fact]
    public void CvaOnABaseHeadingLowEnough_JoinsTheFinalDirectly_HoldingTheHeading()
    {
        (SimulationEngine engine, AircraftState ac) = Build(LowEnoughAltitudeMslFt, AssignedMagDeg);
        RunwayInfo rwy = Fat29L;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        Assert.Equal(BaseDescentFeasibility.Feasible, ApproachCommandHandler.EvaluateVisualJoinDescent(ac, rwy));

        CommandResult result = engine.SendCommand(Callsign, "CVA");
        Assert.True(result.Success, result.Message);
        Assert.Null(result.PilotUnable);

        double maxOffDeg = 0.0;
        bool joined = false;
        for (int t = 1; (t <= 240) && !joined; t++)
        {
            engine.TickOneSecond();
            AircraftState now = Aircraft(engine);
            Assert.DoesNotContain(PhaseList(now), p => p is PatternEntryPhase or DownwindPhase);
            double crossNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(now.Position, threshold, rwy.TrueHeading));
            if (crossNm > HoldingHeadingBeyondNm)
            {
                double offDeg = GeoMath.AbsBearingDifference(now.TrueHeading.ToMagnetic(now.Declination).Degrees, AssignedMagDeg);
                maxOffDeg = Math.Max(maxOffDeg, offDeg);
            }

            joined = (crossNm <= JoinedCrossTrackNm) && (now.TrueHeading.AbsAngleTo(rwy.TrueHeading) <= JoinedHeadingDeg);
        }

        Assert.True(
            joined && (maxOffDeg <= HoldToleranceDeg),
            $"joined the final: {joined}; heading swung up to {maxOffDeg:F0} deg off the assigned {AssignedMagDeg:000} before the centerline"
        );
    }

    private static List<Phase> PhaseList(AircraftState ac) => ac.Phases?.Phases ?? [];

    private static List<string> Said(AircraftState ac)
    {
        List<string> said =
        [
            .. ac.PendingPilotTransmissions.Select(t => t.Text),
            .. ac.PendingPilotSpeech.Select(s => s.Terminal),
            .. ac.PendingWarnings,
        ];
        ac.PendingPilotTransmissions.Clear();
        ac.PendingPilotSpeech.Clear();
        ac.PendingWarnings.Clear();
        return said;
    }

    private static AircraftState Aircraft(SimulationEngine engine) =>
        engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} is not in the world");

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(double altitudeMslFt, double assignedMagDeg)
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "4013",
                ScenarioName = "4013",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
            },
        };

        RunwayInfo rwy = Fat29L;
        LatLon onCenterline = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading, AlongTrackNm);
        LatLon position = GeoMath.ProjectPoint(onCenterline, rwy.TrueHeading + 90.0, CrossTrackNm);
        double declination = MagneticDeclination.GetDeclination(position, engine.Scenario.MagneticModelDateUtc);
        TrueHeading heading = new MagneticHeading(HeadingMagDeg).ToTrue(declination);
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = "C172",
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitudeMslFt,
            IndicatedAirspeed = IasKts,
            Position = position,
            Declination = declination,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SNS",
                Destination = "FAT",
                FlightRules = "IFR",
            },
        };
        ac.Targets.AssignedMagneticHeading = new MagneticHeading(assignedMagDeg);
        ac.Targets.TargetTrueHeading = new MagneticHeading(assignedMagDeg).ToTrue(declination);
        ac.Approach.HasReportedFieldInSight = true;
        ac.Approach.Expected = "VIS29L";
        ac.Procedure.SetDestinationRunway("29L", fromStar: false);
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }
}
