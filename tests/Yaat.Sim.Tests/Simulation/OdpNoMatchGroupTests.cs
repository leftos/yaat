using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3918: a route that matches none of a clause's groups. TEX 27 holds only for a route that leaves ETL on V382 bound southeast;
/// any other route flies the shared legs (heading 276, ETL) then the filed route. RAP 32 opens a course outside its group's sector
/// to a type whose still-air climb meets 244 ft/NM to 8,800, which flies the filed route; a type below it is refused. Real navdata.
/// </summary>
public class OdpNoMatchGroupTests
{
    private readonly ITestOutputHelper _output;

    public OdpNoMatchGroupTests(ITestOutputHelper output)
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

    private CommandResult Cto(AircraftState ac, string text)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static LatLon FixPosition(string name)
    {
        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
        Assert.True(pos is not null, $"no position for {name}");
        return new LatLon(pos.Value.Lat, pos.Value.Lon);
    }

    /// <summary>
    /// ETL's two neighbours on V382, from the navdata: the one whose magnetic bearing from ETL lies within 90 degrees of 135
    /// (southeast bound), and the other.
    /// </summary>
    private (string Southeast, string Northwest) EtlNeighboursOnV382()
    {
        IReadOnlyList<string>? fixes = NavigationDatabase.Instance.GetAirwayFragmentWith("V382", "ETL");
        Assert.True(fixes is not null, "V382 is not in the navdata");
        _output.WriteLine($"V382: {string.Join(' ', fixes)}");
        int at = fixes.ToList().FindIndex(f => string.Equals(f, "ETL", StringComparison.OrdinalIgnoreCase));
        Assert.True((at > 0) && (at + 1 < fixes.Count), "ETL is not an inner fix of V382");
        LatLon etl = FixPosition("ETL");
        string[] neighbours = [fixes[at - 1], fixes[at + 1]];
        double[] bearings = [.. neighbours.Select(n => OdpGroupSelector.MagneticBearing("ETL", etl, FixPosition(n)))];
        _output.WriteLine($"from ETL: {neighbours[0]} {bearings[0]:F0}, {neighbours[1]} {bearings[1]:F0}");
        int se = OdpGroupSelector.WithinNinety(bearings[0], 135) ? 0 : 1;
        Assert.True(OdpGroupSelector.WithinNinety(bearings[se], 135), "ETL has no southeast neighbour on V382");
        Assert.False(OdpGroupSelector.WithinNinety(bearings[1 - se], 135));
        return (neighbours[se], neighbours[1 - se]);
    }

    private AircraftState Telluride27(string route)
    {
        AircraftState ac = Spawn("KTEX", "I L T 27 ETL DH8D");
        ac.FlightPlan.Route = route;
        CommandResult result = Cto(ac, "CTO ODP27");
        Assert.True(result.Success, result.Message);
        return ac;
    }

    private void AssertFliesTheSharedLegsThenTheRoute(AircraftState ac, string routeFix)
    {
        InitialClimbPhase climb = Climb(ac);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        _output.WriteLine(string.Join(", ", legs.Select(l => $"{l.Type} {l.FixName}")));
        _output.WriteLine(string.Join(" ", climb.DepartureRoute.Select(t => t.Name)));
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.HeadingToIntercept, legs[0].Type);
        Assert.Equal(276, legs[0].CourseMagnetic);
        Assert.Equal("ETL", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
        Assert.Contains(routeFix, climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Telluride27_RouteLeavingEtlOnV382Southeast_FliesTheClimbHoldAtEtl()
    {
        (string southeast, _) = EtlNeighboursOnV382();

        AircraftState ac = Telluride27($"ETL V382 {southeast}");

        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("ETL", hold.FixName);
    }

    [Fact]
    public void Telluride27_RouteDirectSoutheastWithNoAirway_FliesHeading276AndEtlThenTheFiledRoute()
    {
        (string southeast, _) = EtlNeighboursOnV382();

        AircraftState ac = Telluride27($"ETL {southeast}");

        AssertFliesTheSharedLegsThenTheRoute(ac, southeast);
    }

    [Fact]
    public void Telluride27_RouteLeavingEtlOnV382Northwest_FliesHeading276AndEtlThenTheFiledRoute()
    {
        (_, string northwest) = EtlNeighboursOnV382();

        AircraftState ac = Telluride27($"ETL V382 {northwest}");

        AssertFliesTheSharedLegsThenTheRoute(ac, northwest);
    }

    /// <summary>The magnetic bearing from the RAP airport (the group's anchor: RAP 32 has no shared legs) to the fix.</summary>
    private static int CourseFromRap(OdpRequest request, string fix)
    {
        (double Lat, double Lon)? apt = NavigationDatabase.Instance.GetAirportPosition(request.Airport);
        Assert.NotNull(apt);
        return (int)Math.Round(OdpGroupSelector.MagneticBearing(null, new LatLon(apt.Value.Lat, apt.Value.Lon), FixPosition(fix)));
    }

    /// <summary>RAP 32's group covers courses 255 clockwise to 140; the rest are covered by the clause's gradient.</summary>
    private static bool InsideTheGroup(int course) => OdpRouteResolver.InRange(255, 140, true, course);

    /// <summary>ARCOT (N44 51.9 W104 01.8), about 313 magnetic from KRAP: inside 255 CW 140, so the VA 324 leg is flown.</summary>
    [Fact]
    public void RapidCity32_RouteInsideTheGroupsSector_FliesHeading324To3700()
    {
        AircraftState ac = Spawn("KRAP", "I L J 32 ARCOT B738");
        int course = CourseFromRap(OdpRequest.From(ac), "ARCOT");
        _output.WriteLine($"ARCOT from RAP: {course}");
        Assert.True(InsideTheGroup(course));

        CommandResult result = Cto(ac, "CTO ODP32");

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal(ProcedureLegType.HeadingToAltitude, leg.Type);
        Assert.Equal(3700, leg.TargetAltitudeFt);
    }

    /// <summary>
    /// RULER (N43 53.0 W103 22.6), about 228 magnetic from KRAP: outside 255 CW 140. A B738 meets 244 ft/NM to 8,800, so it flies
    /// no clause leg and joins the filed route.
    /// </summary>
    [Fact]
    public void RapidCity32_RouteOutsideTheGroupsSector_B738MeetsTheGradientAndFliesTheFiledRoute()
    {
        AircraftState ac = Spawn("KRAP", "I L J 32 RULER B738");
        int course = CourseFromRap(OdpRequest.From(ac), "RULER");
        _output.WriteLine($"RULER from RAP: {course}");
        Assert.False(InsideTheGroup(course));

        CommandResult result = Cto(ac, "CTO ODP32");

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.Empty(climb.DepartureProcedureLegs ?? []);
        Assert.Equal("RULER", climb.DepartureRoute[0].Name);
    }

    /// <summary>
    /// RULER, outside 255 CW 140. No bundled candidate (C172, PA28, BE20, DHC6) falls below RAP 32's 244 ft/NM to 8,800 on the
    /// course (each margin is printed, and each type is accepted), so the refusal is proven end to end on a copy of the RAP
    /// catalog whose runway 32 gradient is raised to 1,000 ft/NM, which a C172's still-air climb falls below.
    /// </summary>
    [Fact]
    public void RapidCity32_RouteOutsideTheGroupsSector_TypeBelowTheGradientIsRefused()
    {
        var request = OdpRequest.From(Spawn("KRAP", "I L J 32 RULER B738"));
        int course = CourseFromRap(request, "RULER");
        OdpClimbGradient published = Assert.Single(
            OdpClimbGradient.From(Assert.Single(NavigationDatabase.Instance.Odps.For("RAP")!.ClausesFor("32")).Notes)
        );
        Assert.Equal((OdpGradientKind.Other, 244, 8800), (published.Kind, published.FtPerNm, published.ToFt));
        var start = OdpPredictionStart.At(request.Airport, "32", request.DeclinationDeg);
        Assert.NotNull(start);
        List<ProcedureLeg> legs = OdpClimbPerformance.ClimbLegs(OdpRouteResolver.CourseClimbPath(course, published.ToFt), start, request.Airport);
        foreach (string candidate in new[] { "C172", "PA28", "BE20", "DHC6" })
        {
            List<OdpClimbSample> samples = OdpClimbPredictor.AltitudeAlongTrack(legs, start, candidate, AircraftCategorization.Categorize(candidate));
            _output.WriteLine($"{candidate} on {course} at RAP 32: worst margin {WorstMarginFt(samples, start, published):F0} ft");
            OdpJudgement judged = OdpRouteResolver.Judge(request with { AircraftType = candidate }, new OdpDeparture("32", null));
            Assert.True(judged.Accepted is not null, judged.Refusal);
        }

        string root = Path.Combine(Path.GetTempPath(), $"yaat-odp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            OdpJudgement steep = JudgeWithSteepRap32(request with { AircraftType = "C172" }, root);

            Assert.Equal("Unable 1000 feet per mile to 8,800 on the runway 32 obstacle departure at RAP", steep.Refusal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Judges RAP 32 with a copy of the shipped RAP catalog, written under <paramref name="root"/>, whose runway 32 climb gradient
    /// is 1,000 ft/NM to 8,800 in place of 244, installed with <see cref="NavigationDatabase.WithOdps"/> for the judgement only.
    /// </summary>
    private static OdpJudgement JudgeWithSteepRap32(OdpRequest request, string root)
    {
        const string Published = "\"ft_per_nm\": 244,";
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs", "ZDV", "Odps", "RAP.json"));
        Assert.Equal(2, json.Split(Published).Length);
        string odps = Path.Combine(root, "ZDV", "Odps");
        Directory.CreateDirectory(odps);
        File.WriteAllText(Path.Combine(odps, "RAP.json"), json.Replace(Published, "\"ft_per_nm\": 1000,", StringComparison.Ordinal));
        OdpCatalog catalog = OdpLoader.LoadAll(root, NavigationDatabase.NormalizeAirport);
        using IDisposable _ = NavigationDatabase.ScopedOverride(NavigationDatabase.Instance.WithOdps(catalog));
        Assert.Equal(
            1000,
            Assert.Single(OdpClimbGradient.From(Assert.Single(NavigationDatabase.Instance.Odps.For("RAP")!.ClausesFor("32")).Notes)).FtPerNm
        );
        return OdpRouteResolver.Judge(request, new OdpDeparture("32", null));
    }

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
}
