using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3884: the SID route assembly factored out of <see cref="DepartureClearanceHandler.TryResolveSidFromCifp"/> so an
/// obstacle departure that refers to a SID can fly it: the KOAK NIMI6 runway 28R result pinned through the filed-SID path, and the
/// KAUN YUBBA1 runway 07 legs built from a route that does not name the SID.
/// </summary>
public class SidRouteAssemblyTests
{
    private readonly ITestOutputHelper _output;

    public SidRouteAssemblyTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Departure(string airport, string route, string runway, double heading)
    {
        var ac = new AircraftState
        {
            Callsign = "SIDR1",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(heading),
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = airport,
                Destination = "KSAC",
                Route = route,
                Altitude = PlannedAltitude.Ifr(11000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList
            {
                AssignedRunway = TestRunwayFactory.Make(designator: runway, airportId: airport[1..], heading: heading, elevationFt: 6),
            },
        };
        return ac;
    }

    private void Dump(DepartureRouteResult result)
    {
        _output.WriteLine($"SidId={result.SidId} Hdg={result.DepartureHeadingMagnetic} Source={result.Source}");
        _output.WriteLine($"Defer={result.RvSidDeferHeadingUntilMinAlt} HoldRh={result.RvSidHoldRunwayHeading}");
        _output.WriteLine("Targets=" + string.Join(" ", result.Targets.Select(t => t.Name)));
        foreach (ProcedureLeg leg in result.ProcedureLegs ?? [])
        {
            _output.WriteLine(
                $"Leg {leg.Type} {leg.FixName} crs={leg.CourseMagnetic} alt={leg.TargetAltitudeFt} turn={leg.Turn} restr={leg.AltitudeRestriction}"
            );
        }
    }

    [Fact]
    public void Nimi6Runway28R_FiledSid_ResultIsUnchanged()
    {
        using IDisposable scope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        DepartureRouteResult? result = DepartureClearanceHandler.TryResolveSidFromCifp(Departure("KOAK", "NIMI6 OAK V6 SAC", "28R", 280));

        Assert.NotNull(result);
        Dump(result);
        Assert.Null(result.SidId);
        Assert.Equal(315, result.DepartureHeadingMagnetic);
        Assert.True(result.RvSidDeferHeadingUntilMinAlt);
        Assert.False(result.RvSidHoldRunwayHeading);
        Assert.Null(result.ProcedureLegs);
        Assert.Equal(new ProcedureSource(ProcedureSourceKind.ArtccCustom, "ZOA"), result.Source);
        Assert.Equal(["FESIK", "COLLI", "PITTS", "RYMAR", "REJOY", "COUPS", "SAC"], result.Targets.Select(t => t.Name));
    }

    [Fact]
    public void Yubba1Runway07_RouteWithoutTheSid_BuildsTheRunwayTransitionLegs()
    {
        using IDisposable scope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        CifpSidProcedure sid = Assert.IsType<CifpSidProcedure>(NavigationDatabase.Instance.GetSid("KAUN", "YUBBA1", out ProcedureSource? source));

        DepartureRouteResult? result = DepartureClearanceHandler.BuildSidRoute(Departure("KAUN", "MYV", "07", 68), sid, source, ["MYV"], -1);

        Assert.NotNull(result);
        Dump(result);
        Assert.Equal("YUBBA1", result.SidId);
        Assert.NotNull(result.ProcedureLegs);
        Assert.Collection(
            result.ProcedureLegs,
            va =>
            {
                Assert.Equal(ProcedureLegType.HeadingToAltitude, va.Type);
                Assert.Equal(68, va.CourseMagnetic!.Value, 0);
                Assert.Equal(2400, va.TargetAltitudeFt);
            },
            vi =>
            {
                Assert.Equal(ProcedureLegType.HeadingToIntercept, vi.Type);
                Assert.Equal(310, vi.CourseMagnetic!.Value, 1);
                Assert.Equal(TurnDirection.Left, vi.Turn);
            },
            cfMyv =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfMyv.Type);
                Assert.Equal("MYV", cfMyv.FixName);
                Assert.Equal(263, cfMyv.CourseMagnetic!.Value, 1);
            },
            cfYubba =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfYubba.Type);
                Assert.Equal("YUBBA", cfYubba.FixName);
                Assert.Equal(263.4, cfYubba.CourseMagnetic!.Value, 1);
            }
        );
    }

    [Theory]
    [InlineData("KAUN", "YUBBA", "YUBBA1")]
    [InlineData("KTRK", "TRUCK", "TRUCK5")]
    [InlineData("KOAK", "NOPE", null)]
    public void FindSidByBaseName_MatchesTheUnversionedName(string airport, string name, string? expected)
    {
        using IDisposable scope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

        CifpSidProcedure? sid = NavigationDatabase.Instance.FindSidByBaseName(airport, name, out _);

        Assert.Equal(expected, sid?.ProcedureId);
    }
}
