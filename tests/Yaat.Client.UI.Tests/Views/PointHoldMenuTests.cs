using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Where the point menu offers Hold at {point}…: after Direct to and before the two 360s, as a strip button, as a text row with the
/// icons off and among an airborne aircraft's rows on the ground view; and when it is not offered at all.
/// </summary>
public class PointHoldMenuTests
{
    private const string Callsign = "AAL202";
    private const string Frd = "OAK106035";

    /// <summary>The strip an airborne aircraft gets at a map point, in order.</summary>
    internal static readonly string[] AirborneStrip =
    [
        MenuIds.PointFlyHeading,
        MenuIds.PointDirectTo,
        MenuIds.PointHoldPattern,
        MenuIds.PointHoldLeft,
        MenuIds.PointHoldRight,
        MenuIds.PointWarpHere,
    ];

    private static readonly string[] AirborneRows =
    [
        $"Direct to {Frd}",
        $"Append direct to {Frd}",
        $"Hold at {Frd}…",
        $"Left 360s at {Frd}",
        $"Right 360s at {Frd}",
    ];

    private static readonly MenuPoint MapPoint = new(new LatLon(37.6, -121.9), null, null, [], null);

    public PointHoldMenuTests() => TestVnasData.EnsureInitialized();

    [AvaloniaTheory]
    [InlineData("IFR")]
    [InlineData("VFR")]
    public void MapPoint_StripOffersTheHoldBetweenDirectToAndThe360s(string flightRules)
    {
        AircraftModel ac = Airborne();
        ac.FlightRules = flightRules;

        Assert.Equal(AirborneStrip, StripIds(Build(ac, MapPoint, Host(Frd))));
    }

    [AvaloniaFact]
    public void MapPoint_IconsOff_ListsTheHoldInTheSameOrder()
    {
        RecordingMenuHost host = Host(Frd);
        host = new RecordingMenuHost("") { PointDescription = Frd, Session = host.Session with { ShowQuickCommandIcons = false } };

        ContextMenu menu = Build(Airborne(), MapPoint, host);

        Assert.Equal(AirborneRows, PointRows(menu));
    }

    [AvaloniaFact]
    public void GroundViewNode_AirborneAircraft_ListsTheHoldInTheSameOrder()
    {
        var node = new GroundNodeDto(7, 37.7210, -122.2200, "TaxiwayIntersection", null, null, null, null);
        var point = new MenuPoint(new LatLon(node.Latitude, node.Longitude), node, null, [], null);

        Assert.Equal(AirborneRows, PointRows(Build(Airborne(), point, Host(Frd))));
    }

    /// <summary>A point more than 50 nm from every anchor has no name, so nothing could be sent.</summary>
    [AvaloniaFact]
    public void PointWithNoName_OffersNoHold()
    {
        ContextMenu menu = Build(Airborne(), MapPoint, Host(null));

        Assert.Equal([MenuIds.PointFlyHeading], StripIds(menu));
    }

    /// <summary>
    /// The hold is offered where its neighbours are: to an airborne live-traffic shadow, which a command assumes, but not to one
    /// on the surface, which nothing controls.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    public void OnTheGroundOrALiveTrafficShadow_IsOfferedAsDirectToIs(bool onGround, bool shadow, bool offered)
    {
        AircraftModel ac = Airborne();
        ac.IsOnGround = onGround;
        ac.IsLiveTraffic = shadow;

        Assert.Equal(offered, IsOffered(MenuIds.PointHoldPattern, ac, MapPoint));
        Assert.Equal(offered, IsOffered(MenuIds.PointDirectTo, ac, MapPoint));
    }

    [AvaloniaFact]
    public void NothingSelectedOrNoPoint_OffersNoHold()
    {
        Assert.True(IsOffered(MenuIds.PointHoldPattern, Airborne(), MapPoint));
        Assert.False(IsOffered(MenuIds.PointHoldPattern, null, MapPoint));
        Assert.False(IsOffered(MenuIds.PointHoldPattern, Airborne(), null));
    }

    private static bool IsOffered(string id, AircraftModel? ac, MenuPoint? point)
    {
        MenuContext context = TestMenuContext.Create(Callsign, "AB", null, false, VfrCommandsForIfr.None) with
        {
            Click = new MenuClick(Callsign, null, point, []),
        };
        return MenuCatalog.Get(id).IsApplicable(ac, context);
    }

    private static RecordingMenuHost Host(string? name) => new("") { PointDescription = name };

    private static ContextMenu Build(AircraftModel ac, MenuPoint point, IMenuHost host) =>
        AircraftMenuBuilder.Build(ac, new MenuClick(Callsign, null, point, []), host, _ => []);

    private static string[] StripIds(ContextMenu menu)
    {
        MenuItem strip = Assert.Single(menu.Items.OfType<MenuItem>(), QuickCommandStrip.IsStrip);
        return [.. QuickCommandStrip.Buttons(strip).Select(button => (string)button.Tag!)];
    }

    /// <summary>The rows naming the point, in menu order, without Warp here.</summary>
    private static string[] PointRows(ContextMenu menu) =>
        [
            .. menu
                .Items.OfType<MenuItem>()
                .Where(item => item.IsEnabled)
                .Select(item => MenuItemText.Of(item) ?? "")
                .Where(text => text.Contains(Frd, StringComparison.Ordinal) && !text.StartsWith("Warp", StringComparison.Ordinal)),
        ];

    private static AircraftModel Airborne() =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            CurrentPhase = "",
            Position = new LatLon(37.5, -121.7),
            Heading = new TrueHeading(120),
            Altitude = 11000,
            IndicatedAirspeed = 280,
            NavigatingTo = "SUNOL",
        };
}
