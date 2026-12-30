using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>What a TAXI's route readback is read from.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// What a TAXI's route readback is read from (<see cref="RouteReadback"/>): the route, its layout, the clearance as the
    /// controller worded it, whether the route ends short of its destination, the aircraft reading it back, and the room's
    /// active runways, which pick the end of a runway the clearance did not name.
    /// </summary>
    internal sealed record TaxiRouteReadbackSource(
        TaxiRoute Route,
        AirportGroundLayout Layout,
        TaxiCommand AsCleared,
        bool EndsShort,
        AircraftState Aircraft,
        ActiveRunways ActiveRunways
    )
    {
        /// <summary>
        /// The bar the aircraft leaves the runway it was on when cleared by, carried as cleared and left unread: it leaves that runway,
        /// it does not cross it (<see cref="PhraseologyVerbalizer.TaxiRouteReadbackInputs.SilentBars"/>). Null otherwise.
        /// </summary>
        public HoldShortPoint? LeftRunwayBar { get; init; }

        /// <summary>The clearance named no route (a TAXIAUTO), so the readback says none of its taxiways.</summary>
        public bool NamesNoRoute { get; init; }

        /// <summary>
        /// The runway the aircraft stood on when cleared (<see cref="StandingRunwayOf"/>), whose leading roll the readback leaves out
        /// unless the clearance names it (<see cref="PhraseologyVerbalizer.TaxiRouteReadbackInputs.StandingRunway"/>). Null otherwise.
        /// </summary>
        public string? StandingRunway { get; init; }

        /// <summary>
        /// The runway whose crossing is under way and carried with no hold short on the route to read it from
        /// (<see cref="UnreadCrossing"/>), as the response writes it ("28R/10L"). Null otherwise.
        /// </summary>
        public string? UnderwayCrossing { get; init; }
    }

    /// <summary>
    /// <paramref name="crossLabel"/>, the crossing the TAXI carries, when <paramref name="route"/> has no hold short at the first bar
    /// of that runway, so the readback's walk would not read it. Null otherwise.
    /// </summary>
    private static string? UnreadCrossing(TaxiRoute route, AirportGroundLayout layout, string? crossLabel) =>
        (crossLabel is null) || ((FirstBarOf(route, layout, crossLabel) is { } first) && route.HoldShortPoints.Exists(h => h.NodeId == first.NodeId))
            ? null
            : crossLabel;
}
