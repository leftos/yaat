namespace Yaat.Sim.Commands;

/// <summary>What one route-fix alias came to.</summary>
/// <param name="Fixes">The fixes it names, separated by spaces; empty when it is refused.</param>
/// <param name="Refusal">Why it names none; null when it names one.</param>
public readonly record struct AliasPick(string Fixes, string? Refusal)
{
    /// <summary>The pick of an alias that names nothing, for <paramref name="reason"/>.</summary>
    public static AliasPick Refused(string reason) => new("", reason);
}

/// <summary>
/// The fixes the flown-route aliases (<c>&amp;nav</c>, <c>&amp;navN</c>) count and how one is picked, here and for the filed route's
/// (<c>&amp;rte</c>, <c>&amp;rteN</c>). The client reads the same names off the route the server projects to it.
/// </summary>
public static class FlownRouteFixes
{
    /// <summary>
    /// The named fixes left on the route being flown, in order: arc vertices (<see cref="NavigationTarget.IsSyntheticArcName"/>)
    /// and unnamed points are left out.
    /// </summary>
    public static List<string> NamesOf(ControlTargets targets) =>
        [.. targets.NavigationRoute.Select(fix => fix.Name).Where(name => (name.Length > 0) && !NavigationTarget.IsSyntheticArcName(name))];

    /// <summary>Picks the fix or fixes a flown-route alias names.</summary>
    /// <param name="alias">The alias as its refusal names it, its <c>&amp;</c> included.</param>
    /// <param name="position">The fix it names, counted from 1; null for every fix.</param>
    /// <param name="fixes">The fixes left to fly.</param>
    /// <param name="callsign">The aircraft, for the refusal.</param>
    public static AliasPick Pick(string alias, int? position, IReadOnlyList<string> fixes, string callsign) =>
        PickAmong(fixes, alias, position, $"{callsign} is not flying a route", $"{callsign} has {FixCount(fixes.Count)} left to fly");

    /// <summary>Picks the fix or fixes a filed-route alias names, as <see cref="Pick"/> does for the route being flown.</summary>
    /// <param name="alias">The alias as its refusal names it, its <c>&amp;</c> included.</param>
    /// <param name="position">The fix it names, counted from 1; null for every fix.</param>
    /// <param name="fixes">The fixes of the filed route; empty when none is filed.</param>
    /// <param name="callsign">The aircraft, for the refusal.</param>
    public static AliasPick PickFiled(string alias, int? position, IReadOnlyList<string> fixes, string callsign) =>
        PickAmong(fixes, alias, position, $"{callsign} has no filed route", $"{callsign}'s filed route has {FixCount(fixes.Count)}");

    private static AliasPick PickAmong(IReadOnlyList<string> fixes, string alias, int? position, string noRoute, string pastTheEnd)
    {
        if (position == 0)
        {
            return AliasPick.Refused($"{alias}: fixes count from 1");
        }

        if (fixes.Count == 0)
        {
            return AliasPick.Refused($"{alias}: {noRoute}");
        }

        if (position is not { } number)
        {
            return new AliasPick(string.Join(' ', fixes), null);
        }

        return (number > fixes.Count) ? AliasPick.Refused($"{alias}: {pastTheEnd}") : new AliasPick(fixes[number - 1], null);
    }

    private static string FixCount(int count) => (count == 1) ? "1 fix" : $"{count} fixes";
}
