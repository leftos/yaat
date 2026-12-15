using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// The route-fix aliases: <c>&amp;rte</c> and <c>&amp;rteN</c> name the filed route's fixes, <c>&amp;nav</c> and <c>&amp;navN</c> those of
/// the route being flown, on the committed navdata. One alias with nothing to name refuses the whole text.
/// </summary>
public sealed class RouteFixAliasesTests : IDisposable
{
    private const string AirwayRoute = "OAK V6 SAC";
    private const string EmzohRoute = "RGOOD EMZOH4";

    private readonly NavigationDatabase _navDb;
    private readonly IDisposable _navDbScope;

    public RouteFixAliasesTests()
    {
        TestVnasData.EnsureInitialized();
        _navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        _navDbScope = NavigationDatabase.ScopedOverride(_navDb);
    }

    public void Dispose() => _navDbScope.Dispose();

    private static AircraftModel Filed(string route, string departure, string destination, string? expectedApproach) =>
        new()
        {
            Callsign = "UAL1",
            Route = route,
            Departure = departure,
            Destination = destination,
            ExpectedApproach = expectedApproach,
        };

    private static AircraftModel OnAirway() => Filed(AirwayRoute, "KOAK", "KSAC", null);

    private static AircraftModel Flying(params string[] fixes) => new() { Callsign = "UAL1", NavigationRoute = [.. fixes] };

    private string Substituted(string text, AircraftModel aircraft)
    {
        Assert.True(RouteFixAliases.TrySubstitute(text, aircraft, _navDb, out string substituted, out string? refusal), refusal);
        Assert.Null(refusal);
        return substituted;
    }

    private string? Refusal(string text, AircraftModel? aircraft)
    {
        Assert.False(RouteFixAliases.TrySubstitute(text, aircraft, _navDb, out string substituted, out string? refusal));
        Assert.Equal(text, substituted);
        return refusal;
    }

    [Theory]
    [InlineData("rte", true)]
    [InlineData("RTE1", true)]
    [InlineData("nav", true)]
    [InlineData("Nav12", true)]
    [InlineData("rte0", true)]
    [InlineData("rte99999999999999999999", true)]
    [InlineData("rte1x", false)]
    [InlineData("rtefoo", false)]
    [InlineData("rte_1", false)]
    [InlineData("route", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void IsAlias_IsTheFamilyNameAloneOrWithDigits(string name, bool expected) => Assert.Equal(expected, RouteFixAliasNames.IsAlias(name));

    [Theory]
    [InlineData("DCT &rte1", "DCT OAK")]
    [InlineData("DCT &rte3", "DCT COLLI")]
    [InlineData("DCT &RTE1", "DCT OAK")]
    [InlineData("DCT &rte", "DCT OAK FESIK COLLI PITTS RYMAR REJOY COUPS SAC")]
    [InlineData("DCT &rte1 &rte8, CM 050", "DCT OAK SAC, CM 050")]
    public void Filed_OnAnAirway_CountsEveryFix(string text, string expected) => Assert.Equal(expected, Substituted(text, OnAirway()));

    [Fact]
    public void Filed_TwoDigits_IsTheTwelfthFix() => Assert.Equal("DCT SWR", Substituted("DCT &rte12", Filed("OAK V6 FMG", "KOAK", "KRNO", null)));

    [Fact]
    public void Filed_Sid_CountsTheBodyAndTheFiledTransition() =>
        Assert.Equal("PORTE FFOIL LIBBO YYUNG", Substituted("&rte", Filed("CNDEL6 YYUNG", "KOAK", "KLAX", null)));

    [Fact]
    public void Filed_StarByItsEnrouteTransition_CountsTheTransitionAndTheBody() =>
        Assert.Equal("AVE PXN KARNN BORED BUSHY SUNOL", Substituted("&rte", Filed("AVE PXN6", "KLAX", "KOAK", null)));

    /// <summary>EMZOH4 splits after SKIZM; RW30's branch is MYRIB to MYSHN and RW12's EMAAA to HIRMO.</summary>
    [Fact]
    public void Filed_SplittingStar_WithNoExpectedApproach_StopsAtTheSplit()
    {
        Assert.NotNull(_navDb.GetStarRunwayTransitions("KOAK", "EMZOH4", "30"));
        Assert.NotNull(_navDb.GetStarRunwayTransitions("KOAK", "EMZOH4", "12"));

        Assert.Equal("RGOOD EMZOH MYJAW SKIZM", Substituted("&rte", Filed(EmzohRoute, "KLAX", "KOAK", null)));
    }

    [Theory]
    [InlineData("I30", "MYRIB MYHIP MYNEE MYSHN MYCAF FRNNY WUVON MITOE")]
    [InlineData("H12-Z", "EMAAA WNDML FOOTO KEENR LOHGN WHYEE HIRMO FREEM JENAY BEEEJ MNNTY PLAZA")]
    public void Filed_SplittingStar_TakesTheExpectedApproachsBranchAndTransition(string approach, string afterTheSplit)
    {
        Assert.NotNull(_navDb.GetApproach("KOAK", approach));

        Assert.Equal($"RGOOD EMZOH MYJAW SKIZM {afterTheSplit}", Substituted("&rte", Filed(EmzohRoute, "KLAX", "KOAK", approach)));
    }

    /// <summary>The CIFP files one branch for both parallels (<c>RW28B</c>), so an approach to 28R takes it.</summary>
    [Fact]
    public void Filed_SplittingStar_ABranchForBothParallelsServesEither() =>
        Assert.Equal(
            "RUSME OAKES GRUDG BANND TOOOL FFIST NAGVY SKYLN GROVE URZAF NIXDE CUVSA",
            Substituted("&rte", Filed("RUSME OAKES3", "KDEN", "KOAK", "I28R"))
        );

    /// <summary>No transition of R30-Y starts on WNDSR2, so only its common fixes before the missed approach point follow.</summary>
    [Fact]
    public void Filed_ExpectedApproachWithNoTransitionOnTheRoute_AddsOnlyItsCommonFixes() =>
        Assert.Equal(
            "SPAMY HUBRT WNDSR WEBRR BOYYS HOPTA ALLXX CRSEN WUVON MITOE",
            Substituted("&rte", Filed("SPAMY WNDSR2", "KRNO", "KOAK", "R30-Y"))
        );

    /// <summary>MYSHN starts a transition of I30, so the approach's own fixes follow a route that names no STAR.</summary>
    [Fact]
    public void Filed_NoStar_LastFixStartsAnApproachTransition_AddsTheTransitionAndTheCommonFixes() =>
        Assert.Equal("RGOOD MYSHN MYCAF FRNNY WUVON MITOE", Substituted("&rte", Filed("RGOOD MYSHN", "KLAX", "KOAK", "I30")));

    [Fact]
    public void Filed_NoStar_NoApproachTransitionOnTheRoute_AddsOnlyTheCommonFixes() =>
        Assert.Equal("AVE SUNOL WUVON MITOE", Substituted("&rte", Filed("AVE SUNOL", "KLAX", "KOAK", "I30")));

    [Fact]
    public void Filed_DepartureOnly_WithNoExpectedApproach_IsTheSidAlone() =>
        Assert.Equal("PORTE", Substituted("&rte", Filed("CNDEL6", "KOAK", "KLAX", null)));

    [Fact]
    public void Filed_LiteralDct_IsNoFix()
    {
        Assert.Equal("OAK SAC, DCT SAC", Substituted("&rte, DCT &rte2", Filed("OAK DCT SAC", "KOAK", "KSAC", null)));
        Assert.Equal("PORTE FFOIL LIBBO YYUNG", Substituted("&rte", Filed("CNDEL6 dct YYUNG", "KOAK", "KLAX", null)));
        Assert.Equal("&rte3: UAL1's filed route has 2 fixes", Refusal("DCT &rte3", Filed("OAK DCT SAC", "KOAK", "KSAC", null)));
        Assert.Equal("&rte1: UAL1 has no filed route", Refusal("DCT &rte1", Filed("DCT", "KOAK", "KOAK", "I30")));
    }

    /// <summary>A route fix named like the airport's FAA id is the navaid; only the airport's own identifier is dropped.</summary>
    [Fact]
    public void Filed_DropsTheAirports_AndKeepsANavaidOfTheSameName() =>
        Assert.Equal("OAK SAC", Substituted("&rte1 &rte8", Filed("KOAK OAK V6 SAC KSAC", "OAK", "SAC", null)));

    [Theory]
    [InlineData("DCT &nav1", "DCT SUNOL")]
    [InlineData("DCT &nav2", "DCT ECA")]
    [InlineData("DCT &NAV", "DCT SUNOL ECA SAC")]
    public void Flown_IsTheNavigationRoute(string text, string expected) => Assert.Equal(expected, Substituted(text, Flying("SUNOL", "ECA", "SAC")));

    [Theory]
    [InlineData("DCT &rte12", "&rte12: UAL1's filed route has 8 fixes")]
    [InlineData("DCT &RTE9", "&RTE9: UAL1's filed route has 8 fixes")]
    [InlineData("DCT &rte99999999999999999999", "&rte99999999999999999999: UAL1's filed route has 8 fixes")]
    [InlineData("DCT &rte0", "&rte0: fixes count from 1")]
    [InlineData("DCT &nav0", "&nav0: fixes count from 1")]
    [InlineData("DCT &nav1", "&nav1: UAL1 is not flying a route")]
    [InlineData("DCT &nav", "&nav: UAL1 is not flying a route")]
    [InlineData("DCT &rte1 &rte20 &nav1", "&rte20: UAL1's filed route has 8 fixes")]
    public void NothingToName_RefusesWithTheFirstRefusedAlias(string text, string expected) => Assert.Equal(expected, Refusal(text, OnAirway()));

    [Fact]
    public void Filed_OneFix_IsSingularInTheRefusal() =>
        Assert.Equal("&rte2: UAL1's filed route has 1 fix", Refusal("DCT &rte2", Filed("SUNOL", "KOAK", "KSAC", null)));

    [Theory]
    [InlineData("&rte")]
    [InlineData("&rte1")]
    public void Filed_EmptyRoute_Refuses(string alias) =>
        Assert.Equal($"{alias}: UAL1 has no filed route", Refusal($"DCT {alias}", Filed("", "KOAK", "KSAC", null)));

    [Fact]
    public void Flown_PastTheEnd_Refuses()
    {
        Assert.Equal("&nav4: UAL1 has 3 fixes left to fly", Refusal("DCT &nav4", Flying("SUNOL", "ECA", "SAC")));
        Assert.Equal("&nav2: UAL1 has 1 fix left to fly", Refusal("DCT &nav2", Flying("SUNOL")));
    }

    [Fact]
    public void NoAircraft_Refuses() => Assert.Equal("&rte1: no aircraft selected", Refusal("DCT &rte1", null));

    [Fact]
    public void NoNavigationData_RefusesTheFiledRoute_AndStillNamesTheFlownOne()
    {
        AircraftModel aircraft = OnAirway();
        aircraft.NavigationRoute = ["SUNOL"];

        Assert.False(RouteFixAliases.TrySubstitute("DCT &rte1", aircraft, null, out string _, out string? refusal));
        Assert.Equal("&rte1: navigation data is not loaded", refusal);
        Assert.True(RouteFixAliases.TrySubstitute("DCT &nav1", aircraft, null, out string substituted, out string? _));
        Assert.Equal("DCT SUNOL", substituted);
    }

    [Theory]
    [InlineData("DCT &rte1x")]
    [InlineData("DCT &rtefoo")]
    [InlineData("FH 270")]
    public void TextWithoutAnAlias_IsUnchanged_EvenWithNoAircraft(string text)
    {
        Assert.False(RouteFixAliases.ContainsAlias(text));
        Assert.True(RouteFixAliases.TrySubstitute(text, null, null, out string substituted, out string? refusal));
        Assert.Equal(text, substituted);
        Assert.Null(refusal);
    }

    [Fact]
    public void Placeholders_AreARealFixPerAlias_ThatTheTextDoesNotHold()
    {
        string[] aliases = [.. Enumerable.Range(1, 10).SelectMany(n => new[] { $"&rte{n}", $"&nav{n}" })];
        string text = $"DCT SUNOL {string.Join(' ', aliases)} &rte1";

        string[] fixes = RouteFixAliases.WithPlaceholders(text).Split(' ')[2..];

        Assert.Equal(fixes[0], fixes[^1]);
        Assert.Equal(aliases.Length, fixes.Distinct().Count());
        Assert.DoesNotContain("SUNOL", fixes);
        Assert.All(
            fixes,
            fix =>
            {
                Assert.Matches("^[A-Z]{5}$", fix);
                Assert.NotNull(_navDb.GetFixPosition(fix));
                Assert.Equal($"DCT {fix}", CommandSchemeParser.ParseCompound($"DCT {fix}", CommandScheme.Default())?.CanonicalString);
            }
        );
        Assert.Equal(text, RouteFixAliases.RestoreAliases(RouteFixAliases.WithPlaceholders(text), text));
    }

    [Fact]
    public void FavoriteFields_SkipAliases() => Assert.Equal(["1", "rte1x"], CommandFields.NamesIn("DCT &rte1 &nav, CM &1, DCT &rte1x"));

    [Fact]
    public void MacroWithAnAliasInItsText_TakesNoArgument_AndLeavesTheAlias()
    {
        List<MacroDefinition> macros = [new() { Name = "GO", Expansion = "DCT &rte1" }, new() { Name = "GC", Expansion = "DCT &nav1, CM &alt" }];

        Assert.Equal("DCT &rte1", MacroExpander.TryExpand("!GO", macros, out string? error));
        Assert.Null(error);
        Assert.Equal("DCT &nav1, CM 050", MacroExpander.TryExpand("!GC 050", macros, out error));
        Assert.Null(error);
    }

    [Fact]
    public void MacroDeclaringAnAliasName_KeepsItAsItsParameter()
    {
        List<MacroDefinition> macros = [new() { Name = "GO &rte", Expansion = "DCT &rte" }];

        Assert.Equal("DCT SUNOL", MacroExpander.TryExpand("!GO SUNOL", macros, out string? error));
        Assert.Null(error);
    }
}
