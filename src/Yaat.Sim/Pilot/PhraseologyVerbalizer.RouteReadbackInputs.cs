using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Pilot;

public static partial class PhraseologyVerbalizer
{
    /// <summary>
    /// What a route readback reads off a resolved route: the route from <see cref="StartSegment"/>, the taxiway names it
    /// may say (<see cref="TaxiwayNamed"/>: a leg the clearance left out is driven silently), each named taxiway's turn
    /// hint, the runway designators the clearance named, which pick the end a two-ended runway is read as, the runways
    /// crossed "without delay" (<see cref="ExpeditedRunways"/>), the cleared bars read as uncleared
    /// (<see cref="UnclearedBars"/>, matched by reference): a bar another command's own clause crosses, which ends the walk
    /// silently, read neither as a crossing nor as a hold short, with nothing past it, and what picks the end of a runway the
    /// clearance did not name (<see cref="UnnamedEnd"/>).
    /// </summary>
    public sealed record TaxiRouteReadbackInputs(
        TaxiRoute Route,
        int StartSegment,
        Func<string, bool> TaxiwayNamed,
        IReadOnlyDictionary<string, TurnDirection>? TurnHints,
        IReadOnlyCollection<string> NamedRunways,
        IReadOnlyCollection<string> ExpeditedRunways,
        IReadOnlyCollection<HoldShortPoint> UnclearedBars,
        RunwayEndChooser UnnamedEnd
    )
    {
        /// <summary>
        /// Cleared bars the walk passes without reading a crossing: the bar of the runway the aircraft stands on and leaves.
        /// </summary>
        public IReadOnlyCollection<HoldShortPoint> SilentBars { get; init; } = [];

        /// <summary>
        /// The runway an approved back-taxi already names ("back-taxi on runway 28R, …"), so the route's leading leg on it is
        /// not said again and the next leg leads the route ("taxi via L"). Null when the readback approves no back-taxi.
        /// </summary>
        public string? BackTaxiRunway { get; init; }

        /// <summary>
        /// The runway the aircraft stands on, whose leading roll the readback leaves out when the clearance does not name it
        /// (<see cref="TaxiRouteFormatter.IsUnsaidStandingRunwayLead"/>). Null off every runway.
        /// </summary>
        public string? StandingRunway { get; init; }

        /// <summary>
        /// The end, as a pilot names it, of the runway the aircraft is crossing when the route has no hold short at its first bar of
        /// that runway to read the crossing from. Null otherwise.
        /// </summary>
        public string? UnderwayCrossing { get; init; }
    }

    /// <summary>
    /// Puts <see cref="TaxiRouteReadbackInputs.UnderwayCrossing"/> into <paramref name="crossings"/> ahead of the further crossings,
    /// which begin at <paramref name="startCrossings"/>: it is under way, so it comes before any other. Not when the walk already
    /// read a crossing of that runway.
    /// </summary>
    private static void AddUnderwayCrossing(List<RunwayCrossing> crossings, int startCrossings, TaxiRouteReadbackInputs inputs)
    {
        if (inputs.UnderwayCrossing is not { } underway)
        {
            return;
        }

        var runway = RunwayIdentifier.Parse(underway);
        if (!crossings.Exists(c => RunwayIdentifier.Parse(c.Runway).Overlaps(runway)))
        {
            bool expedite = inputs.ExpeditedRunways.Any(named => runway.Overlaps(RunwayIdentifier.Parse(named)));
            crossings.Insert(startCrossings, new RunwayCrossing(underway, expedite));
        }
    }
}
