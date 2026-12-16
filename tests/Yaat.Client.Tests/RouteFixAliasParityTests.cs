using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// The client and the simulator's own command arm pick the flown-route aliases of one line alike: the same text goes on, with the
/// same aliases left standing, or the same words refuse it.
/// </summary>
public sealed class RouteFixAliasParityTests : IDisposable
{
    private const string Callsign = "UAL1";

    private readonly NavigationDatabase _navDb;
    private readonly IDisposable _navDbScope;

    public RouteFixAliasParityTests()
    {
        TestVnasData.EnsureInitialized();
        _navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        _navDbScope = NavigationDatabase.ScopedOverride(_navDb);
    }

    public void Dispose() => _navDbScope.Dispose();

    private AircraftState Flying(params string[] fixes)
    {
        var aircraft = new AircraftState { Callsign = Callsign, AircraftType = "B738" };
        foreach (string fix in fixes)
        {
            (double lat, double lon) = Assert.NotNull(_navDb.GetFixPosition(fix));
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix, Position = new LatLon(lat, lon) });
        }

        return aircraft;
    }

    private void AssertAlike(string line, AircraftState aircraft, string? expected, string? refusal)
    {
        var scheme = CommandScheme.Default();
        var model = new AircraftModel
        {
            Callsign = Callsign,
            Departure = aircraft.FlightPlan.Departure,
            Destination = aircraft.FlightPlan.Destination,
            NavigationRoute = FlownRouteFixes.NamesOf(aircraft.Targets),
        };
        var reader = new RouteFixAliases.AliasReader(model, _navDb, scheme);

        bool byClient = RouteFixAliases.TryPickOnSending(line, reader, out string clientText, out string? clientRefusal);
        bool bySimulator = RouteFixAliasText.TryPickOnSending(line, scheme, aircraft, out string simulatorText, out string? simulatorRefusal);

        Assert.Equal((bySimulator, simulatorText, simulatorRefusal), (byClient, clientText, clientRefusal));
        Assert.Equal((expected ?? line, refusal), (clientText, clientRefusal));
    }

    [Theory]
    [InlineData("DCT &nav2", "DCT COLLI")]
    [InlineData("DCT &NAV, SPD 210", "DCT SUNOL COLLI SAC, SPD 210")]
    [InlineData("DCT &nav1; DCT &nav9", "DCT SUNOL; DCT &nav9")]
    [InlineData("DCT &nav1 THEN DCT &nav2", "DCT SUNOL ; DCT &nav2")]
    [InlineData("AT &nav2 DCT &nav1", "AT COLLI DCT &nav1")]
    [InlineData("SPD 210 UNTIL &nav2", "SPD 210 UNTIL COLLI")]
    [InlineData("SAY wait for &nav1", "SAY wait for SUNOL")]
    [InlineData("NOTE at wait; then &nav1", "NOTE at wait; then SUNOL")]
    [InlineData("AN 3 wait 5 &nav1", "AN 3 wait 5 SUNOL")]
    [InlineData("AN 3 rv then &nav1", "AN 3 rv then SUNOL")]
    [InlineData("AN 3 rv, at &nav1", "AN 3 rv, at SUNOL")]
    [InlineData("CM 090; AN 3 wait 5 &nav1", null)]
    [InlineData("WAIT 60 DCT &nav2", null)]
    [InlineData("WAITD 5, DCT &nav2", null)]
    [InlineData("WAIT 60 SAY next &nav1", null)]
    [InlineData("AT SUNOL DCT &nav1", null)]
    [InlineData("LV 090 DCT &nav9", null)]
    [InlineData("SQ 1234; DCT &nav2", null)]
    [InlineData("CTO; DCT &nav2", null)]
    [InlineData("FH 270", null)]
    public void ALine_IsPickedAlike(string line, string? expected) => AssertAlike(line, Flying("SUNOL", "COLLI", "SAC"), expected, null);

    // CFBMS is a terminal waypoint of KBCT alone, so the line splits only when it is read with the arrival's airports.
    [Theory]
    [InlineData("SP1 ABC; CFIX CFBMS 1400; AT CFBMS DCT &nav1")]
    public void ALineSplitByATerminalWaypointOfTheArrival_KeepsTheAliasAlike(string line)
    {
        AircraftState aircraft = Flying("SUNOL", "COLLI", "SAC");
        aircraft.FlightPlan.Departure = "KBWI";
        aircraft.FlightPlan.Destination = "KBCT";

        AssertAlike(line, aircraft, null, null);
    }

    [Theory]
    [InlineData("DCT &nav9", "&nav9: UAL1 has 3 fixes left to fly")]
    [InlineData("CM 090; AT &nav9 SPD 180", "&nav9: UAL1 has 3 fixes left to fly")]
    [InlineData("WAIT 60 DCT &nav0", "&nav0: fixes count from 1")]
    public void ALine_IsRefusedAlike(string line, string refusal) => AssertAlike(line, Flying("SUNOL", "COLLI", "SAC"), null, refusal);

    [Theory]
    [InlineData("DCT &nav1", "&nav1: UAL1 is not flying a route")]
    [InlineData("WAIT 60 DCT &nav1", null)]
    public void WithNoRoute_OnlyAPartThatActsAtOnceIsRefused(string line, string? refusal) => AssertAlike(line, Flying(), null, refusal);
}
