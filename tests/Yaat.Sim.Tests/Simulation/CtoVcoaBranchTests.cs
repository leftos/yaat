using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4001: a VCOA whose notes branch by the course of flight from the fix after the climb over the airport flies the branch that
/// course matches: Craig (CHE radials, the CHE hold's sector altitudes), El Monte (PDZ radials), Arlington and Snohomish (WATON
/// bearings), Troutdale (the BTG hold's sector altitudes). The course is the magnetic bearing from the anchor to the next filed fix
/// after it, else to the destination. Milford 34 (V235 or V21 southbound) and Aurora (V23) name their branches by airway: those match
/// on the airway the filed route leaves by, never by bearing, and a route with no airway flies "all others". Real navdata and the
/// shipped sidecars, spawned as <see cref="CtoVcoaTests"/> spawns them.
/// </summary>
public class CtoVcoaBranchTests
{
    private readonly ITestOutputHelper _output;

    public CtoVcoaBranchTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Spawn(string airport, string spawn, string route)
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
        ac.FlightPlan.Route = route;
        ac.FlightPlan.Altitude = PlannedAltitude.None;
        return ac;
    }

    private CommandResult Send(AircraftState ac, string text, int? altitude)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        if (altitude is not null)
        {
            cto = cto with { AssignedAltitude = altitude };
        }

        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

    private void AssertRefused(AircraftState ac, string text, string expected, int? altitude)
    {
        List<Phase> before = [.. ac.Phases!.Phases];

        CommandResult result = Send(ac, text, altitude);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, ac.Phases.Phases, ReferenceEqualityComparer.Instance);
        Assert.Null(Climb(ac).Departure);
        Assert.Null(ac.Phases.DepartureClearance);
    }

    /// <summary>A VCOA cleared and flown: the legs after the climb over the airport, which leads them.</summary>
    private List<ProcedureLeg> AssertFlies(AircraftState ac, string text, int? altitude)
    {
        CommandResult result = Send(ac, text, altitude);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Assert.IsType<List<ProcedureLeg>>(Climb(ac).DepartureProcedureLegs);
        _output.WriteLine(string.Join(", ", legs.Select(l => $"{l.Type} {l.FixName} {l.AltitudeRestriction}")));
        Assert.Equal(ProcedureLegType.ClimbOverAirport, legs[0].Type);
        return legs;
    }

    private static void AssertTypes(List<ProcedureLeg> legs, params ProcedureLegType[] types) =>
        Assert.Equal([ProcedureLegType.ClimbOverAirport, .. types], legs.Select(l => l.Type));

    /// <summary>The on-course branch: the climb over the airport, the course to the anchor, then the filed route.</summary>
    private static void AssertOnCourseAt(List<ProcedureLeg> legs, string anchor)
    {
        AssertTypes(legs, ProcedureLegType.CourseToFix);
        Assert.Equal(anchor, legs[1].FixName);
        Assert.True(legs[^1].JoinsRouteAhead);
    }

    /// <summary>The hold branch: the climb over the airport, the course to the anchor, then the climb hold there.</summary>
    private static ProcedureLeg AssertHoldsAt(List<ProcedureLeg> legs, string anchor, int feet)
    {
        AssertTypes(legs, ProcedureLegType.CourseToFix, ProcedureLegType.HoldToAltitude);
        Assert.Equal(anchor, legs[1].FixName);
        Assert.Equal(anchor, legs[2].FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, feet), legs[2].AltitudeRestriction);
        return legs[2];
    }

    private static LatLon FixPosition(string fix)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(fix) ?? throw new InvalidOperationException($"no {fix}");
        return new LatLon(lat, lon);
    }

    private void AssertBearingFromIn(string fix, string to, int from, int last)
    {
        double bearing = OdpGroupSelector.MagneticBearing(fix, FixPosition(fix), FixPosition(to));
        _output.WriteLine($"magnetic bearing from {fix} to {to}: {bearing:F1}");
        Assert.True(OdpRouteResolver.InRange(from, last, true, (int)Math.Round(bearing)), $"{bearing:F1} is not in {from:000} CW {last:000}");
    }

    [Theory]
    [InlineData("7")]
    [InlineData("25")]
    public void Craig_RouteFromCheInTheR214ToR296Sector_ClimbsOverTheAirportThenCheAndOnCourse(string runway)
    {
        AssertBearingFromIn("CHE", "VEL", 214, 296);
        AircraftState ac = Spawn("KCAG", $"I S P {runway} CHE", "CHE VEL");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        AssertOnCourseAt(legs, "CHE");
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
    }

    [Theory]
    [InlineData("7", "CYS", 297, 76, 11500)]
    [InlineData("7", "DEN", 77, 114, 10200)]
    [InlineData("7", "MTJ", 115, 213, 11600)]
    [InlineData("25", "DEN", 77, 114, 10200)]
    public void Craig_RouteFromCheInAHoldSector_ClimbsInTheCheHoldToThatSectorsAltitude(string runway, string next, int from, int to, int feet)
    {
        AssertBearingFromIn("CHE", next, from, to);
        AircraftState ac = Spawn("KCAG", $"I S P {runway} CHE", $"CHE {next}");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        AssertHoldsAt(legs, "CHE", feet);
    }

    [Fact]
    public void Craig7_NoRouteFixAfterCheAndNoDestination_IsRefusedWithNoBranchForTheFiledRoute()
    {
        AircraftState ac = Spawn("KCAG", "I S P 7 CHE", "");
        ac.FlightPlan.Destination = "";

        AssertRefused(ac, "CTO VCOA7", $"The runway 7 VCOA at {AirportOf(ac)} has no branch for the filed route", null);
    }

    [Fact]
    public void ElMonte1_RouteFromPdzInTheR078ToR292Sector_ClimbsOverTheAirportThenPdzAndOnCourse()
    {
        AssertBearingFromIn("PDZ", "OCN", 78, 292);
        AircraftState ac = Spawn("KEMT", "I S P 1 PDZ", "PDZ OCN");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA1", null);

        AssertOnCourseAt(legs, "PDZ");
    }

    [Fact]
    public void ElMonte1_RouteFromPdzOutsideTheOnCourseSector_ClimbsInThePdzHold()
    {
        AssertBearingFromIn("PDZ", "HEC", 293, 77);
        AircraftState ac = Spawn("KEMT", "I S P 1 PDZ", "PDZ HEC");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA1", 9000);

        AssertHoldsAt(legs, "PDZ", 9000);
    }

    [Theory]
    [InlineData("KAWO", "11")]
    [InlineData("KAWO", "34")]
    [InlineData("S43", "15L")]
    public void Arlington_RouteFromWatonOnBearings150To340_ClimbsOverTheAirportThenWatonAndOnCourse(string airport, string runway)
    {
        AssertBearingFromIn("WATON", "SEA", 150, 340);
        AircraftState ac = Spawn(airport, $"I S P {runway} WATON", "WATON SEA");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        AssertOnCourseAt(legs, "WATON");
    }

    [Theory]
    [InlineData("KAWO", "16")]
    [InlineData("KAWO", "29")]
    [InlineData("S43", "33R")]
    public void Arlington_RouteFromWatonOnBearings340To150_ClimbsInTheWatonHoldTo4500(string airport, string runway)
    {
        AssertBearingFromIn("WATON", "ELN", 340, 150);
        AircraftState ac = Spawn(airport, $"I S P {runway} WATON", "WATON ELN");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        ProcedureLeg hold = AssertHoldsAt(legs, "WATON", 4500);
        Assert.Equal(TurnDirection.Left, hold.Turn);
    }

    /// <summary>MLF's neighbour on the airway, from the navdata, whose magnetic bearing from MLF lies within 90 degrees of 180.</summary>
    private string MlfSouthNeighbourOn(string airway)
    {
        IReadOnlyList<string>? fixes = NavigationDatabase.Instance.GetAirwayFragmentWith(airway, "MLF");
        Assert.True(fixes is not null, $"{airway} is not in the navdata");
        _output.WriteLine($"{airway}: {string.Join(' ', fixes)}");
        int at = fixes.ToList().FindIndex(f => string.Equals(f, "MLF", StringComparison.OrdinalIgnoreCase));
        Assert.True(at >= 0, $"MLF is not on {airway}");
        LatLon mlf = FixPosition("MLF");
        string[] neighbours = [.. new[] { at - 1, at + 1 }.Where(i => (i >= 0) && (i < fixes.Count)).Select(i => fixes[i])];
        string south = Assert.Single(
            neighbours,
            n => OdpGroupSelector.WithinNinety(OdpGroupSelector.MagneticBearing("MLF", mlf, FixPosition(n)), 180)
        );
        _output.WriteLine($"south of MLF on {airway}: {south}");
        return south;
    }

    [Theory]
    [InlineData("V21")]
    [InlineData("V235")]
    public void Milford34_RouteLeavingMlfSouthboundOnV21OrV235_ClimbsOverTheAirportThenMlfAndOnCourse(string airway)
    {
        string south = MlfSouthNeighbourOn(airway);
        AircraftState ac = Spawn("KMLF", "I S P 34 MLF", $"MLF {airway} {south}");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA34", null);

        AssertOnCourseAt(legs, "MLF");
    }

    /// <summary>The "all other aircraft" branch: R-168 to 11000, direct MLF, then the MLF climb hold.</summary>
    private static void AssertMilfordAllOthers(List<ProcedureLeg> legs)
    {
        AssertTypes(
            legs,
            ProcedureLegType.CourseToFix,
            ProcedureLegType.CourseToAltitude,
            ProcedureLegType.DirectToFix,
            ProcedureLegType.HoldToAltitude
        );
        Assert.Equal(11000, legs[2].TargetAltitudeFt);
        Assert.Equal("MLF", legs[3].FixName);
        Assert.Equal("MLF", legs[4].FixName);
    }

    [Fact]
    public void Milford34_RouteLeavingMlfNorthboundOnV21_FliesTheR168ClimbAndTheMlfHold()
    {
        AircraftState ac = Spawn("KMLF", "I S P 34 MLF", "MLF V21 DTA");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA34", 13000);

        AssertMilfordAllOthers(legs);
    }

    [Fact]
    public void Milford34_DirectRouteSouthWithNoAirway_IsAllOthers()
    {
        AircraftState ac = Spawn("KMLF", "I S P 34 MLF", "MLF BLD");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA34", 13000);

        AssertMilfordAllOthers(legs);
    }

    [Theory]
    [InlineData("17")]
    [InlineData("35")]
    public void Aurora_RouteOnV23_ClimbsOverTheAirportAndJoinsTheRoute(string runway)
    {
        AircraftState ac = Spawn("KUAO", $"I S P {runway} CANBY", "CANBY V23 EUG");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        AssertTypes(legs);
        Assert.True(legs[^1].JoinsRouteAhead);
    }

    [Fact]
    public void Aurora17_RouteWithNoAirway_ClimbsInTheUbgHold()
    {
        AircraftState ac = Spawn("KUAO", "I S P 17 UBG", "UBG CVO");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA17", 6000);

        AssertTypes(legs, ProcedureLegType.DirectToFix, ProcedureLegType.HoldToAltitude);
        Assert.Equal("UBG", legs[1].FixName);
        Assert.Equal("UBG", legs[2].FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 6000), legs[2].AltitudeRestriction);
        Assert.Equal(TurnDirection.Left, legs[2].Turn);
    }

    /// <summary>
    /// A course of exactly 150 or 340 from WATON lies in both published ranges (150 CW 340 on course, 340 CW 150 the hold): the
    /// hold group, the more restrictive, is preferred whichever was chosen first.
    /// </summary>
    [Theory]
    [InlineData(150)]
    [InlineData(340)]
    public void Arlington11_CourseOnASharedEnd_TakesTheHoldGroup(int course)
    {
        OdpVcoaEntry vcoa = Assert.IsType<OdpVcoaEntry>(NavigationDatabase.Instance.Odps.For("KAWO")!.ClausesFor("11")[0].Vcoa);
        IReadOnlyList<OdpGroupEntry> groups = OdpVcoaGroups.Groups(vcoa);
        _output.WriteLine(string.Join(" | ", groups.Select(g => $"{g.When} {g.Sector?.From}-{g.Sector?.To} on course {g.OnCourse}")));

        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.True(OdpRouteResolver.InRange((int)g.Sector!.From, (int)g.Sector.To, true, course)));
        Assert.Equal(1, OdpGroupSelector.Preferred(groups, 0, 1));
        Assert.Equal(1, OdpGroupSelector.Preferred(groups, 1, 0));
    }

    /// <summary>
    /// Choose itself takes the hold group at a shared end: for the real KAWO 11 groups (150 CW 340 on course, then 340 CW 150 the
    /// hold), a course of exactly 150 or 340 matches both, and the second, the hold, is flown.
    /// </summary>
    [Theory]
    [InlineData(150)]
    [InlineData(340)]
    public void Arlington11_ChooseOnASharedEnd_ReturnsTheHoldGroup(int course)
    {
        OdpVcoaEntry vcoa = Assert.IsType<OdpVcoaEntry>(NavigationDatabase.Instance.Odps.For("KAWO")!.ClausesFor("11")[0].Vcoa);
        IReadOnlyList<OdpGroupEntry> groups = OdpVcoaGroups.Groups(vcoa);
        int hold = groups.ToList().FindIndex(g => g.OnCourse != true);
        Assert.Equal(1, hold);

        Assert.Equal(hold, OdpGroupSelector.ChooseFor(groups, course, OdpGroupSelector.MatchRules.Vcoa));
    }

    /// <summary>
    /// A VCOA whose groups match nothing and that has no fallback is refused: the KAWO 11 VCOA without its "340 CW 150" branch
    /// covers only 150 CW 340, and a route from WATON toward ELN (116.9) gets null, not the shared legs then the filed route.
    /// </summary>
    [Fact]
    public void Arlington11_VcoaWithNoMatchingGroupAndNoFallback_SelectsNoPath()
    {
        AssertBearingFromIn("WATON", "ELN", 341, 149);
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For("KAWO")!.ClausesFor("11")[0];
        OdpVcoaEntry vcoa = Assert.IsType<OdpVcoaEntry>(clause.Vcoa);
        var trimmed = new OdpVcoaEntry
        {
            Airport = vcoa.Airport,
            AtOrAbove = vcoa.AtOrAbove,
            CrossDirection = vcoa.CrossDirection,
            Minimums = vcoa.Minimums,
            Text = vcoa.Text,
            Legs = vcoa.Legs,
            OnCourse = vcoa.OnCourse,
            Notes = [.. (vcoa.Notes ?? []).Where(n => !IsHoldSectorBranch(n))],
            Unparsed = vcoa.Unparsed,
        };
        OdpProcedure vcoaClause = OdpVcoaGroups.Clause(clause, trimmed);
        OdpGroupEntry only = Assert.Single(vcoaClause.Groups);
        Assert.Equal(150, only.Sector?.From);
        AircraftState ac = Spawn("KAWO", "I S P 11 WATON", "WATON ELN");
        var request = OdpRequest.From(ac);

        Assert.Null(OdpGroupSelector.SelectVcoa(request, vcoaClause, request.Airport));
    }

    private static bool IsHoldSectorBranch(IReadOnlyDictionary<string, System.Text.Json.JsonElement> note) =>
        note.TryGetValue("branch", out System.Text.Json.JsonElement value)
        && (value.ValueKind == System.Text.Json.JsonValueKind.Object)
        && value.TryGetProperty("when", out System.Text.Json.JsonElement when)
        && (OdpVcoaGroups.SectorIn(when.GetString())?.From == 340);

    [Theory]
    [InlineData("7", "YKM", 355, 55, 5000)]
    [InlineData("25", "EUG", 116, 354, 2500)]
    public void Troutdale_RouteFromBtgInASectorAltitude_ClimbsOverTheAirportThenBtgAndItsHold(string runway, string next, int from, int to, int feet)
    {
        AssertBearingFromIn("BTG", next, from, to);
        AircraftState ac = Spawn("KTTD", $"I S P {runway} BTG", $"BTG {next}");

        List<ProcedureLeg> legs = AssertFlies(ac, $"CTO VCOA{runway}", null);

        ProcedureLeg hold = AssertHoldsAt(legs, "BTG", feet);
        Assert.Equal(TurnDirection.Right, hold.Turn);
    }
}
