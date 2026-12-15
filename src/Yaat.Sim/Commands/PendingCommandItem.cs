using System.Globalization;

namespace Yaat.Sim.Commands;

/// <summary>
/// One entry of an aircraft's conditional list (<see cref="ConditionalList.Items"/>) as the server sends it and the client
/// shows it: what it waits on, kept apart from what it does. <see cref="PendingCommandText"/> composes the display text.
/// </summary>
/// <param name="Number">1-based delete index; 0 for an active block.</param>
/// <param name="Reason">What the entry waits on ("at PANES", "after [1]"); empty when only its timer says it.</param>
/// <param name="Command">What it does, without its condition.</param>
/// <param name="FiresAtSeconds">The scenario second its running timer ends; null when no timer runs.</param>
public sealed record PendingCommandItem(int Number, string Reason, string Command, double? FiresAtSeconds);

/// <summary>
/// The display text of a <see cref="PendingCommandItem"/> at a scenario second. The client recomposes it as its clock moves,
/// so a countdown runs without the server re-sending the aircraft.
/// </summary>
public static class PendingCommandText
{
    internal const string ActiveReason = "active";
    internal const string NextReason = "next";
    private const string ActiveDetailPrefix = ActiveReason + ", ";

    /// <summary>What <paramref name="item"/> waits on: its reason, or the time left on its timer ("in 0:42", "active, 0:12 left").</summary>
    public static string ReasonText(PendingCommandItem item, double nowSeconds)
    {
        if (item.FiresAtSeconds is not { } firesAt)
        {
            return item.Reason;
        }

        string left = TimeLeft(firesAt, nowSeconds);
        return item.Reason == ActiveReason ? $"{ActiveDetailPrefix}{left} left" : $"in {left}";
    }

    /// <summary>The entry as one line: "[Active] …" for an active block, "[n] reason: …" for a numbered entry.</summary>
    public static string Line(PendingCommandItem item, double nowSeconds)
    {
        string reason = ReasonText(item, nowSeconds);
        if (item.Number != 0)
        {
            return $"[{item.Number}] {reason}: {item.Command}";
        }

        return reason.StartsWith(ActiveDetailPrefix, StringComparison.Ordinal)
            ? $"[Active] {reason[ActiveDetailPrefix.Length..]}: {item.Command}"
            : $"[Active] {item.Command}";
    }

    internal static string ActiveDistanceReason(double distanceNm) => $"{ActiveDetailPrefix}{Miles(distanceNm)} left";

    internal static string DistanceReason(double distanceNm) => $"in {Miles(distanceNm)}";

    private static string Miles(double distanceNm) => string.Create(CultureInfo.InvariantCulture, $"{distanceNm:0.#} nm");

    private static string TimeLeft(double firesAtSeconds, double nowSeconds)
    {
        int left = (int)Math.Max(0, Math.Ceiling(firesAtSeconds - nowSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{left / 60}:{left % 60:D2}");
    }
}
