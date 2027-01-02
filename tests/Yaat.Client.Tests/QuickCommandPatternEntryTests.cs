using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Situation;

namespace Yaat.Client.Tests;

/// <summary>
/// The pattern entries among the quick commands of a VFR aircraft in flight following: shown while it has no destination,
/// when they are for the room's primary airport, and hidden while it is bound for a field it is not inbound to. Expect
/// approach is no longer among them.
/// </summary>
public class QuickCommandPatternEntryTests
{
    private static readonly string[] PatternEntries =
    [
        MenuIds.PatternEnterLeftDownwind,
        MenuIds.PatternEnterRightDownwind,
        MenuIds.PatternEnterLeftBase,
        MenuIds.PatternEnterRightBase,
        MenuIds.PatternEnterFinal,
    ];

    private static AircraftModel Cessna(AircraftSituation situation, string destination) =>
        new()
        {
            Callsign = "N655EX",
            AircraftType = "C172",
            CurrentPhase = "",
            IsOnGround = false,
            FlightRules = "VFR",
            Situation = situation,
            Destination = destination,
        };

    private static MenuContext Context(string? primaryAirport) =>
        new(
            new MenuClick("N655EX", null, null, []),
            new MenuSession(
                "XX",
                false,
                VfrCommandsForIfr.None,
                QuickCommandDefaults.For,
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: null,
                ActivePositionCallsign: null,
                ActiveTrackFacilityId: null,
                PrimaryAirportId: primaryAirport,
                Student: null
            )
        );

    private static List<string> ShownIds(AircraftModel aircraft)
    {
        QuickCommandResolution resolution = QuickCommandResolver.Resolve(aircraft, Context("KOAK"), _ => true);
        return [.. resolution.Strip.Select(item => item.Entry.Id), .. resolution.Text.Select(entry => entry.Id)];
    }

    [Fact]
    public void FlightFollowing_NoDestination_ShowsThePatternEntries_AndNoExpectApproach()
    {
        List<string> shown = ShownIds(Cessna(AircraftSituation.VfrFlightFollowing, destination: ""));

        Assert.Equal(PatternEntries, shown.Where(PatternEntries.Contains));
        Assert.DoesNotContain(MenuIds.ApproachExpect, shown);
    }

    [Fact]
    public void FlightFollowing_DestinationElsewhere_ShowsNeither()
    {
        List<string> shown = ShownIds(Cessna(AircraftSituation.VfrFlightFollowing, destination: "KSQL"));

        Assert.Empty(shown.Intersect(PatternEntries));
        Assert.DoesNotContain(MenuIds.ApproachExpect, shown);
    }

    [Fact]
    public void ArrivalInbound_WithADestination_KeepsThePatternEntries() =>
        Assert.Equal(PatternEntries, ShownIds(Cessna(AircraftSituation.VfrArrivalInbound, destination: "KOAK")).Where(PatternEntries.Contains));
}
