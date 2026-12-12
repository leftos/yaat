namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The automatic go-arounds a room lets its simulated pilots fly on their own, by reason: the "Automatic go-arounds" setting.
/// The go-around for no landing clearance (at minimums or 200 ft AGL) is not gated here, and neither is the solo pilot-decision
/// roll, which keeps its own percentage setting.
/// </summary>
[Flags]
public enum AutoGoAroundReasons
{
    None = 0,

    /// <summary>
    /// The occupied-runway go-around (<see cref="OccupiedRunwayGoAround"/>), and a late base break-off fired only because the
    /// lead is still occupying the runway.
    /// </summary>
    RunwayOccupied = 1,

    /// <summary>
    /// The spacing break-offs on final, on base and late on base ("unable to maintain separation"), and lost visual reference
    /// when the traffic to follow is lost from sight.
    /// </summary>
    TrafficSpacing = 2,

    /// <summary>
    /// Unstable approach, too high at the missed approach point, not aligned with the runway, and lost visual reference when
    /// the field is lost from sight.
    /// </summary>
    ApproachQuality = 4,
}

/// <summary>The named sets of <see cref="AutoGoAroundReasons"/> and its parsing.</summary>
public static class AutoGoAroundReasonsExtensions
{
    /// <summary>Every reason: the user-facing default, pushed from the client preference at scenario load.</summary>
    public const AutoGoAroundReasons All =
        AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality;

    /// <summary>
    /// The simulation's default, what a recording made before the setting did: the occupied-runway go-around off (its old
    /// switch defaulted off) and the rest, which nothing gated then, on.
    /// </summary>
    public const AutoGoAroundReasons SimDefault = AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality;

    /// <summary>
    /// Parses <paramref name="value"/> in the <see cref="Enum.ToString()"/> form ("RunwayOccupied, ApproachQuality", "None"),
    /// keeping only the defined reasons. False when it does not parse.
    /// </summary>
    public static bool TryParse(string? value, out AutoGoAroundReasons reasons)
    {
        bool parsed = Enum.TryParse(value, out AutoGoAroundReasons raw);
        reasons = parsed ? raw & All : AutoGoAroundReasons.None;
        return parsed;
    }

    /// <summary>
    /// The reasons set, lower case in the setting's order ("runway occupied, traffic spacing, approach quality"), or "none".
    /// </summary>
    public static string Describe(AutoGoAroundReasons reasons)
    {
        List<string> names = [];
        AddIfSet(names, reasons, AutoGoAroundReasons.RunwayOccupied, "runway occupied");
        AddIfSet(names, reasons, AutoGoAroundReasons.TrafficSpacing, "traffic spacing");
        AddIfSet(names, reasons, AutoGoAroundReasons.ApproachQuality, "approach quality");
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }

    private static void AddIfSet(List<string> names, AutoGoAroundReasons reasons, AutoGoAroundReasons reason, string name)
    {
        if ((reasons & reason) != 0)
        {
            names.Add(name);
        }
    }
}
