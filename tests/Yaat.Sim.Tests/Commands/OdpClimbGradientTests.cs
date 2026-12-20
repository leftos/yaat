using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The climb gradient a heading-range obstacle departure publishes for the headings outside its ranges, or for every departure
/// (<see cref="OdpClimbPerformance.RefuseHeadingGradient"/>, <see cref="OdpClimbPerformance.RefuseAllGradients"/>), judged against
/// the type's still-air climb (<see cref="OdpClimbPredictor.AltitudeAlongTrack"/>), and LVS 32's climb in hold barred to jets, on
/// real navigation data and the shipped sidecars.
/// </summary>
public class OdpClimbGradientTests
{
    private readonly ITestOutputHelper _output;

    public OdpClimbGradientTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static OdpRequest Request(string airport, string spawn, string type) =>
        OdpRequest.From(Spawn(airport, spawn)) with
        {
            AircraftType = type,
        };

    private static OdpDeparture Departure(string runway, int? heading) => new(runway, (heading is { } h) ? new MagneticHeading(h) : null);

    private static OdpProcedure Clause(string airport, string runway) =>
        Assert.Single(NavigationDatabase.Instance.Odps.For(airport)!.ClausesFor(runway));

    /// <summary>The type's climb on the heading, climbed to the gradient's altitude as the judge flies it, and the climb's start.</summary>
    private static (List<OdpClimbSample> Samples, OdpPredictionStart Start) HeadingClimb(
        OdpRequest request,
        OdpProcedure clause,
        OdpDeparture odp,
        OdpClimbGradient gradient
    )
    {
        var start = OdpPredictionStart.At(request.Airport, odp.Runway, request.DeclinationDeg);
        Assert.NotNull(start);
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, null);
        List<ProcedureLeg> legs = OdpClimbPerformance.ClimbLegs(
            OdpRouteResolver.HeadingClimbPath(clause, path, odp, gradient.ToFt),
            start,
            request.Airport
        );
        string type = request.AircraftType;
        return (OdpClimbPredictor.AltitudeAlongTrack(legs, start, type, AircraftCategorization.Categorize(type)), start);
    }

    /// <summary>
    /// The lowest predicted altitude less the gradient's line, over the samples up to where either reaches the gradient's altitude.
    /// </summary>
    private static double WorstMarginFt(List<OdpClimbSample> samples, OdpPredictionStart start, OdpClimbGradient gradient)
    {
        double worst = double.MaxValue;
        foreach (OdpClimbSample sample in samples)
        {
            double line = OdpClimbPerformance.GradientLineFt(start.DerElevationFt, gradient, sample.DistanceNm);
            worst = Math.Min(worst, sample.AltitudeFt - line);
            if ((sample.AltitudeFt >= gradient.ToFt) || (line >= gradient.ToFt))
            {
                break;
            }
        }

        return worst;
    }

    [Fact]
    public void Modesto28L_B738OnAHeadingOutsideTheRange_MeetsTheGradientAndFliesIt()
    {
        OdpRequest request = Request("KMOD", "I L J 28L ECA", "B738");
        OdpDeparture odp = Departure("28L", 200);
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(Clause("MOD", "28L").Notes));
        Assert.Equal((OdpGradientKind.Other, 230, 5000), (gradient.Kind, gradient.FtPerNm, gradient.ToFt));

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>
    /// X51 10 climbs on a heading between 096 and 275 clockwise, or 512 ft/NM to 2,500 for headings 276 through 095. A B744's
    /// still-air climb on heading 300 falls about 480 ft below the line, so heading 300 is refused naming the gradient.
    /// </summary>
    [Fact]
    public void Homestead10_B744OnAHeadingTheGradientCovers_FallsBelowTheLineAndIsRefused()
    {
        OdpRequest request = Request("X51", "I H J 10 DHP", "B744");
        OdpDeparture odp = Departure("10", 300);
        OdpProcedure clause = Clause("X51", "10");
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(clause.Notes));
        Assert.Equal((OdpGradientKind.Headings, 512, 2500), (gradient.Kind, gradient.FtPerNm, gradient.ToFt));
        (List<OdpClimbSample> samples, OdpPredictionStart start) = HeadingClimb(request, clause, odp, gradient);

        double margin = WorstMarginFt(samples, start, gradient);
        _output.WriteLine($"B744 on heading 300 at X51 10: worst margin {margin:F0} ft against 512 ft/NM to 2,500");
        Assert.True(margin < 0, $"margin {margin:F0}");
        Assert.False(OdpClimbPerformance.MeetsGradient(samples, start.DerElevationFt, gradient));

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.Equal(
            $"Unable heading 300, we can't make 512 feet per mile to 2,500 on the runway 10 obstacle departure at {request.Airport}",
            judged.Refusal
        );
    }

    /// <summary>NYG 2's 302 ft/NM to 600 applies to every departure ("for" null); a B738 meets it inside the authorised sector.</summary>
    [Fact]
    public void Quantico2_EveryDepartureGradient_B738MeetsItAndFlies()
    {
        OdpRequest request = Request("KNYG", "I L J 2 BRV", "B738");
        OdpDeparture odp = Departure("2", 90);
        OdpProcedure clause = Clause("NYG", "2");
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(clause.Notes));
        Assert.Equal((OdpGradientKind.All, 302, 600), (gradient.Kind, gradient.FtPerNm, gradient.ToFt));
        (List<OdpClimbSample> samples, OdpPredictionStart start) = HeadingClimb(request, clause, odp, gradient);
        Assert.True(OdpClimbPerformance.MeetsGradient(samples, start.DerElevationFt, gradient));

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>NYG 2: a heading outside the authorised sector stays refused; the every-departure gradient does not open it.</summary>
    [Fact]
    public void Quantico2_HeadingOutsideTheAuthorisedSector_StaysRefused()
    {
        OdpRequest request = Request("KNYG", "I L J 2 BRV", "B738");

        OdpJudgement judged = OdpRouteResolver.Judge(request, Departure("2", 300));

        Assert.StartsWith($"Heading 300 is outside the runway 2 obstacle departure at {request.Airport}", judged.Refusal, StringComparison.Ordinal);
    }

    /// <summary>
    /// NRS 27's 600 ft/NM to 2,000 is for noise abatement: a PA28 falls below its line along the clause's heading leg, yet the
    /// gradient is never judged, and the clause's own refusal (not fully coded) names no gradient.
    /// </summary>
    [Fact]
    public void ImperialBeach27_NoiseAbatementGradient_IsNeverJudged()
    {
        OdpRequest request = Request("KNRS", "I S P 27 MZB", "PA28");
        OdpDeparture odp = Departure("27", null);
        OdpProcedure clause = Clause("NRS", "27");
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(clause.Notes));
        Assert.Equal(OdpGradientKind.NoiseAbatement, gradient.Kind);
        var start = OdpPredictionStart.At(request.Airport, "27", request.DeclinationDeg);
        Assert.NotNull(start);
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, null);
        List<ProcedureLeg> legs = OdpClimbPerformance.PredictedLegs(clause, path, odp, start, request.Airport);
        List<OdpClimbSample> samples = OdpClimbPredictor.AltitudeAlongTrack(legs, start, "PA28", AircraftCategorization.Categorize("PA28"));
        Assert.False(OdpClimbPerformance.MeetsGradient(samples, start.DerElevationFt, gradient));
        var place = new OdpRouteResolver.OdpPlace(request.Airport, "27");

        Assert.Null(OdpClimbPerformance.RefuseAllGradients(request, clause, odp, place, path));
        string? refusal = OdpRouteResolver.Judge(request, odp).Refusal;
        Assert.DoesNotContain("feet per mile", refusal ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// X51 10, heading 180, inside the clause's own range: the B744, which would fall below the 512 ft/NM line on that heading, is
    /// not judged against it and flies.
    /// </summary>
    [Fact]
    public void Homestead10_HeadingInsideTheRange_IsNotJudgedAndFlies()
    {
        OdpRequest request = Request("X51", "I H J 10 DHP", "B744");
        OdpDeparture odp = Departure("10", 180);
        OdpProcedure clause = Clause("X51", "10");
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(clause.Notes));
        (List<OdpClimbSample> samples, OdpPredictionStart start) = HeadingClimb(request, clause, odp, gradient);
        Assert.False(OdpClimbPerformance.MeetsGradient(samples, start.DerElevationFt, gradient));

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>LVS 32's predicted altitude at FTI for the type on the path the route selects, and the hold's resolved altitude.</summary>
    private static (double? AtFti, double? HoldFt, OdpJudgement Judged) LvsAtFti(OdpRequest request)
    {
        OdpDeparture odp = Departure("32", null);
        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);
        Assert.NotNull(judged.Path);
        var start = OdpPredictionStart.At(request.Airport, "32", request.DeclinationDeg);
        Assert.NotNull(start);
        List<ProcedureLeg> legs = OdpClimbPerformance.PredictedLegs(judged.Clause!, judged.Path, odp, start, request.Airport);
        int hold = legs.FindIndex(l => l.Type == ProcedureLegType.HoldToAltitude);
        if (hold < 1)
        {
            return (null, null, judged);
        }

        double holdFt = legs[hold].TargetAltitudeFt!.Value;
        List<ProcedureLeg> toFti = [.. legs.Take(hold - 1), new ProcedureLeg(legs[hold - 1]) { CrossingAtOrAboveFt = (int)holdFt }];
        string type = request.AircraftType;
        return (OdpClimbPredictor.AltitudeAtCrossing(toFti, start, type, AircraftCategorization.Categorize(type)), holdFt, judged);
    }

    /// <summary>
    /// LVS 32 via J18 to ABQ (R-216 CW R-360, the branch direct FTI and climb in the hold to the J18 MEA, 18,000): a B738 is
    /// predicted at FTI about 11,700, below the hold's altitude, so it would climb in the hold, which is not authorized for jets.
    /// </summary>
    [Fact]
    public void LasVegasNm32_JetReachingFtiBelowTheHold_IsRefused()
    {
        OdpRequest request = Request("KLVS", "I L J 32 FTI.J18.ABQ", "B738");

        (double? atFti, double? holdFt, OdpJudgement judged) = LvsAtFti(request);

        _output.WriteLine($"B738 at FTI {atFti:F0} ft, hold {holdFt:F0}");
        Assert.NotNull(atFti);
        Assert.True(atFti < holdFt, $"at FTI {atFti:F0}, hold {holdFt:F0}");
        Assert.Equal($"Unable the runway 32 obstacle departure at {request.Airport}, climb in hold not authorized for jets", judged.Refusal);
    }

    /// <summary>
    /// LVS 32 via V263 to SAF (hold to 12,700): a GLF5 is predicted at FTI about 13,600, at or above the hold's altitude, and flies.
    /// </summary>
    [Fact]
    public void LasVegasNm32_JetReachingFtiAtOrAboveTheHold_Flies()
    {
        OdpRequest request = Request("KLVS", "I L J 32 FTI.V263.SAF", "GLF5");

        (double? atFti, double? holdFt, OdpJudgement judged) = LvsAtFti(request);

        _output.WriteLine($"GLF5 at FTI {atFti:F0} ft, hold {holdFt:F0}");
        Assert.True(atFti >= holdFt, $"at FTI {atFti:F0}, hold {holdFt:F0}");
        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>LVS 32 via V263 to SAF: a DH8D, a turboprop, reaches FTI below the hold's altitude and climbs in the hold.</summary>
    [Fact]
    public void LasVegasNm32_TurbopropReachingFtiBelowTheHold_FliesTheHold()
    {
        OdpRequest request = Request("KLVS", "I L T 32 FTI.V263.SAF", "DH8D");

        (double? atFti, double? holdFt, OdpJudgement judged) = LvsAtFti(request);

        Assert.True(atFti < holdFt, $"at FTI {atFti:F0}, hold {holdFt:F0}");
        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>LVS 32 via J76 to TCC (R-001 CW R-215): the branch climbs on course with no hold, so a B738 flies it.</summary>
    [Fact]
    public void LasVegasNm32_JetOnTheClimbOnCourseBranch_Flies()
    {
        OdpRequest request = Request("KLVS", "I L J 32 FTI.J76.TCC", "B738");

        (double? atFti, _, OdpJudgement judged) = LvsAtFti(request);

        Assert.Null(atFti);
        Assert.True(judged.Accepted is not null, judged.Refusal);
    }

    /// <summary>
    /// ABE 13 climbs left on a heading between 315 and 100 clockwise, or 415 ft/NM to 1,600 for 101 through 314. A B738 meets the
    /// gradient on heading 280: the heading is flown as a plain vectored heading, not the range's left turn to a VA.
    /// </summary>
    [Fact]
    public void Abe13_B738OnAHeadingOutsideTheRange_FliesAPlainVectoredHeading()
    {
        OdpRequest request = Request("KABE", "I L J 13 FJC", "B738");
        OdpDeparture odp = Departure("13", 280);
        OdpProcedure clause = Clause("ABE", "13");

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
        OdpPath flown = OdpRouteResolver.FlownPath(clause, judged.Accepted!.Path, odp);
        Assert.False(flown.OnCourse);
        OdpLegEntry leg = Assert.Single(flown.Legs);
        Assert.Equal("VM", leg.Type);
        Assert.Equal(280, leg.Heading);
        Assert.Null(leg.Turn);
        Assert.Null(leg.Altitude);
        Assert.Null(leg.SpeedMaxKias);
    }

    /// <summary>ABE 13 on heading 280 turning right: the controller's turn binds an opened heading; the range's left turn does not.</summary>
    [Fact]
    public void Abe13_OpenedHeadingWithARightTurn_TurnsRight()
    {
        OdpRequest request = Request("KABE", "I L J 13 FJC", "B738");
        OdpDeparture odp = Departure("13", 280) with { Turn = TurnDirection.Right };
        OdpProcedure clause = Clause("ABE", "13");

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
        OdpLegEntry leg = Assert.Single(OdpRouteResolver.FlownPath(clause, judged.Accepted!.Path, odp).Legs);
        Assert.Equal("R", leg.Turn);
    }

    /// <summary>
    /// D76 6's range climbs to 3,800; its gradient alternative (320 ft/NM to 2,500 for 287 clockwise to 243) publishes no altitude,
    /// so a B738 on heading 200 flies with 3,000 assigned instead of being refused as below 3,800; the flown heading is a plain VM.
    /// </summary>
    [Fact]
    public void D76_6_B738OnAnOpenedHeading_IsNotRefusedAsBelowTheRangeAltitude()
    {
        AircraftState ac = Spawn("D76", "I L J 6 B738");
        OdpDeparture odp = Departure("6", 200);
        OdpRequest request = Request("D76", "I L J 6 B738", "B738");
        OdpProcedure clause = Clause("D76", "6");

        OdpResolution resolved = OdpRouteResolver.Resolve(ac, odp, 3000);

        Assert.Null(resolved.Refusal);
        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);
        Assert.True(judged.Accepted is not null, judged.Refusal);
        OdpPath flown = OdpRouteResolver.FlownPath(clause, judged.Accepted!.Path, odp);
        Assert.False(flown.OnCourse);
        OdpLegEntry leg = Assert.Single(flown.Legs);
        Assert.Equal(("VM", 200), (leg.Type, leg.Heading));
        Assert.Null(leg.Altitude);
    }

    /// <summary>
    /// The climb gradient on ABE 13's opened heading 280 is judged on a VA on 280 to the gradient's 1,600, turning the controller's
    /// way or the shorter way, with no speed limit.
    /// </summary>
    [Fact]
    public void Abe13_HeadingClimbPath_FliesTheOpenedHeadingsTurnToTheGradientsAltitude()
    {
        OdpProcedure clause = Clause("ABE", "13");
        OdpClimbGradient gradient = Assert.Single(OdpClimbGradient.From(clause.Notes));
        Assert.Equal(1600, gradient.ToFt);
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, null);

        OdpLegEntry straight = Assert.Single(OdpRouteResolver.HeadingClimbPath(clause, path, Departure("13", 280), gradient.ToFt).Legs);
        Assert.Equal(("VA", 280, (int?)1600), (straight.Type, straight.Heading, straight.Altitude?.AtOrAbove?.Feet));
        Assert.Null(straight.Turn);
        Assert.Null(straight.SpeedMaxKias);

        OdpDeparture right = Departure("13", 280) with { Turn = TurnDirection.Right };
        OdpLegEntry turning = Assert.Single(OdpRouteResolver.HeadingClimbPath(clause, path, right, gradient.ToFt).Legs);
        Assert.Equal("R", turning.Turn);
    }

    /// <summary>ABE 13 on heading 330, inside its range: the range's left turn is unchanged.</summary>
    [Fact]
    public void Abe13_HeadingInsideTheRange_KeepsTheRangeTurn()
    {
        OdpRequest request = Request("KABE", "I L J 13 FJC", "B738");
        OdpDeparture odp = Departure("13", 330);
        OdpProcedure clause = Clause("ABE", "13");

        OdpJudgement judged = OdpRouteResolver.Judge(request, odp);

        Assert.True(judged.Accepted is not null, judged.Refusal);
        OdpLegEntry leg = Assert.Single(OdpRouteResolver.FlownPath(clause, judged.Accepted!.Path, odp).Legs);
        Assert.Equal("L", leg.Turn);
    }
}
