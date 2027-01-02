using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Situation;

namespace Yaat.Client.Tests;

/// <summary>
/// Pins when the quick list offers a handoff to the student's position: a track another position owns, with no handoff
/// pending, that is no live-traffic shadow, in a room with a student position. Cancel handoff shows for any pending handoff
/// but one to the acting position.
/// </summary>
public class QuickCommandStudentHandoffTests
{
    private static readonly MenuStudent Student = new("OAK_APP", "NCT", "3Y");

    private static readonly IReadOnlyList<QuickCommandEntry> Rows =
    [
        new CatalogQuickCommandEntry(MenuIds.TrackCancelHandoff, null),
        new CatalogQuickCommandEntry(MenuIds.TrackHandoffToStudent, null),
    ];

    private static AircraftModel Owned(string callsign, string facility, string sector) =>
        new()
        {
            Callsign = "TST123",
            Situation = AircraftSituation.IfrEnroute,
            CurrentPhase = "",
            FlightRules = "IFR",
            Owner = callsign,
            OwnerFacilityId = facility,
            OwnerSectorCode = sector,
        };

    private static AircraftModel HandingOff(AircraftModel aircraft, string callsign, string sector)
    {
        aircraft.HandoffPeer = callsign;
        aircraft.HandoffPeerFacilityId = "NCT";
        aircraft.HandoffPeerSectorCode = sector;
        return aircraft;
    }

    /// <summary>A session acting as 2B (NCT_2B) in a room whose student position is <paramref name="student"/>.</summary>
    private static MenuContext Context(MenuStudent? student) =>
        new(
            new MenuClick("TST123", null, null, []),
            new MenuSession(
                "XX",
                false,
                VfrCommandsForIfr.None,
                QuickCommandDefaults.For,
                SoloAdvisoryPrefill.TrueValues,
                false,
                CommandScheme.Default(),
                ShowQuickCommandIcons: true,
                ActiveTcp: "2B",
                ActivePositionCallsign: "NCT_2B",
                ActiveTrackFacilityId: "NCT",
                PrimaryAirportId: null,
                Student: student
            )
        );

    private static string[] Shown(AircraftModel aircraft, MenuStudent? student)
    {
        QuickCommandResolution resolution = QuickCommandResolver.Resolve(Rows, aircraft, Context(student), _ => true);
        return [.. resolution.Strip.Select(item => item.Entry.Id).Concat(resolution.Text.Select(entry => entry.Id))];
    }

    [Fact]
    public void OwnedByAnotherPosition_OffersTheHandoff() =>
        Assert.Equal([MenuIds.TrackHandoffToStudent], Shown(Owned("NCT_2C", "NCT", "2C"), Student));

    [Fact]
    public void OwnedByTheStudentByCallsign_OffersNothing() => Assert.Empty(Shown(Owned("OAK_APP", "NCT", "3Y"), Student));

    [Fact]
    public void OwnedByTheStudentByFacilityAndSectorCode_OffersNothing() => Assert.Empty(Shown(Owned("OAK_X_APP", "NCT", "3Y"), Student));

    [Fact]
    public void Unowned_OffersNothing()
    {
        AircraftModel aircraft = Owned("NCT_2C", "NCT", "2C");
        aircraft.Owner = null;
        aircraft.OwnerSectorCode = null;

        Assert.Empty(Shown(aircraft, Student));
    }

    [Fact]
    public void PendingToTheStudent_OffersCancelOnly() =>
        Assert.Equal([MenuIds.TrackCancelHandoff], Shown(HandingOff(Owned("NCT_2C", "NCT", "2C"), "OAK_APP", "3Y"), Student));

    [Fact]
    public void PendingToAThirdPosition_OffersCancelOnly() =>
        Assert.Equal([MenuIds.TrackCancelHandoff], Shown(HandingOff(Owned("NCT_2C", "NCT", "2C"), "NCT_2D", "2D"), Student));

    [Fact]
    public void PendingToTheActingPosition_OffersNeither() => Assert.Empty(Shown(HandingOff(Owned("NCT_2C", "NCT", "2C"), "NCT_2B", "2B"), Student));

    [Fact]
    public void LiveTrafficShadow_OffersNothing()
    {
        AircraftModel shadow = Owned("NCT_2C", "NCT", "2C");
        shadow.IsLiveTraffic = true;

        Assert.Empty(Shown(shadow, Student));
    }

    [Fact]
    public void NoStudentPosition_OffersNothing() => Assert.Empty(Shown(Owned("NCT_2C", "NCT", "2C"), null));

    /// <summary>An ERAM sector code matches by callsign alone, as <c>TrackOwner.MatchesPosition</c> does.</summary>
    [Theory]
    [InlineData("ZOA_33_CTR", false)]
    [InlineData("ZOA_34_CTR", true)]
    public void EramStudent_IsMatchedByCallsign(string owner, bool offered)
    {
        var student = new MenuStudent("ZOA_33_CTR", "ZOA", "C33");

        Assert.Equal(offered, Shown(Owned(owner, "ZOA", "C33"), student).Contains(MenuIds.TrackHandoffToStudent));
    }
}
