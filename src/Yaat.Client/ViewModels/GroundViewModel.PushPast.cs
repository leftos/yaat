using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim.Commands;

namespace Yaat.Client.ViewModels;

/// <summary>The points behind a stopped aircraft a tug can push it back past, as the simulation lists them.</summary>
public partial class GroundViewModel
{
    /// <summary>The distances shown are rounded to this, feet.</summary>
    private const double PushPastRoundingFt = 10.0;

    /// <summary>
    /// The points behind <paramref name="ac"/> it can be pushed back past (<see cref="GroundCommandHandler.FindPushPastOffers"/>);
    /// <see cref="PushPastMenu.Empty"/> without a layout, or when no push back starts from where it stands or from its phase.
    /// </summary>
    public PushPastMenu GetPushPast(AircraftModel ac) =>
        ((_domainLayout is { } layout) && (PushPastStanceOf(ac) is { } stance))
            ? PushPastMenuOf(GroundCommandHandler.FindPushPastOffers(layout, stance))
            : PushPastMenu.Empty;

    /// <summary>The one row for node <paramref name="nodeId"/> (<see cref="GroundCommandHandler.FindPushPastOfferAt"/>), else empty.</summary>
    public PushPastMenu GetPushPastAt(AircraftModel ac, int nodeId) =>
        ((_domainLayout is { } layout) && (PushPastStanceOf(ac) is { } stance))
            ? PushPastMenuOf(GroundCommandHandler.FindPushPastOfferAt(layout, stance, nodeId))
            : PushPastMenu.Empty;

    /// <summary>How <paramref name="ac"/> stands; null in a phase <c>PUSHP</c> is refused in, wherever it stands.</summary>
    private static PushPastStance? PushPastStanceOf(AircraftModel ac)
    {
        bool holds = (ac.CurrentPhase == "Holding In Position") || HoldShortMenuHelper.IsNonRunwayBar(ac.CurrentPhase);

        // A taxi still rolling is refused only until it stops, so it keeps its rows.
        return (holds || (ac.CurrentPhase is "Taxiing" or "Holding After Pushback" or "At Parking"))
            ? new PushPastStance(ac.Position, ac.Heading, ac.AircraftType, holds)
            : null;
    }

    private static PushPastMenu PushPastMenuOf(PushPastOffers? offers) =>
        offers is null
            ? PushPastMenu.Empty
            : new PushPastMenu(
                offers.Taxiway,
                offers.FacingWord,
                [.. offers.Offers.Select(o => new PushPastRow(o.Label, RoundedPushPastFt(o.DistanceFt), o.Command, o.Goal))]
            );

    private static int RoundedPushPastFt(double distanceFt) =>
        (int)(Math.Round(distanceFt / PushPastRoundingFt, MidpointRounding.AwayFromZero) * PushPastRoundingFt);
}
