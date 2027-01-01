using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>Two aircraft taxied at each other with no controller to hold either.</summary>
[Collection("GroundConflictDebugSink")]
public partial class PushHeadOnStandoffTests
{
    /// <summary>How far on the ground the released aircraft's stop may move away from it between two passes, feet.</summary>
    private const double StopMayMoveOnFt = 1.0;

    /// <summary>How far an aircraft that counts as standing still may move between two passes, feet.</summary>
    private const double StandsStillFt = 0.01;

    /// <summary>
    /// Nobody holds either aircraft: the simulation itself keeps them from driving through each other. While one is held where it
    /// stands, the point the other is to stop at never moves on from one detector pass to the next.
    /// </summary>
    [Theory]
    [InlineData("SFO A", "B738", "A320")]
    [InlineData("OAK T", "B738", "B738")]
    [InlineData("OAK T", "C172", "B738")]
    [InlineData("OAK D", "C172", "C172")]
    public void TaxiedAtEachOther_NeverTouch(string place, string pushedType, string partnerType)
    {
        if (Meet(PlaceNamed(place), pushedType, partnerType) is not { } meeting)
        {
            return;
        }

        (double closestFt, string[] movedOn) = WatchToRest(meeting, _ => { });
        Assert.True(closestFt > 0.0, $"{Pushed} and {Partner} drove through each other");
        Assert.True(movedOn.Length == 0, string.Join("\n", movedOn));
    }

    /// <summary>
    /// Ticks until both are at rest, each second followed by <paramref name="eachSecond"/> with its number, and reads the released
    /// aircraft's stops.
    /// </summary>
    /// <returns>The closest the two came, feet, and what is wrong with any two stops in a row.</returns>
    private (double ClosestFt, string[] MovedOn) WatchToRest(Meeting meeting, Action<int> eachSecond)
    {
        double closestFt = double.MaxValue;
        var stops = new List<GoerStop>();
        GroundConflictDetector.DebugSink = line => NoteGoerStop(meeting, line, stops);
        try
        {
            for (int second = 0; (second < BudgetSeconds) && !BothAtRest(meeting, RestSeconds); second++)
            {
                Tick(meeting);
                closestFt = Math.Min(closestFt, ClearanceFt(meeting));
                eachSecond(second);
            }
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        output.WriteLine($"closest {closestFt:F2} ft; {stops.Count} stops; {Describe(meeting)}");
        return (closestFt, [.. stops.Zip(stops.Skip(1)).Select(MovedOn).OfType<string>()]);
    }

    /// <summary>One pass's stop for the released aircraft: how far ahead of it, and where the two were.</summary>
    private sealed record GoerStop(int Pass, string Goer, double AheadFt, LatLon GoerAt, LatLon HeldAt);

    /// <summary>The detector passes seen so far by the case running, counted by their first classification line.</summary>
    private int _passes;

    private void NoteGoerStop(Meeting meeting, string line, List<GoerStop> stops)
    {
        if (line.Contains($"[Classify] {Pushed}:", StringComparison.Ordinal))
        {
            _passes++;
        }

        Match match = GoerStopPattern().Match(line);
        if (!match.Success)
        {
            return;
        }

        (AircraftState goer, AircraftState held) =
            (match.Groups[1].Value == Pushed) ? (meeting.Pushed, meeting.Partner) : (meeting.Partner, meeting.Pushed);
        double aheadFt = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        stops.Add(new GoerStop(_passes, goer.Callsign, aheadFt, goer.Position, held.Position));
    }

    /// <summary>What is wrong with two stops on consecutive passes, or null.</summary>
    private static string? MovedOn((GoerStop First, GoerStop Second) pair)
    {
        (GoerStop first, GoerStop second) = pair;
        bool comparable =
            (second.Pass == first.Pass + 1) && (second.Goer == first.Goer) && (DistanceFt(first.HeldAt, second.HeldAt) <= StandsStillFt);
        double onFt = second.AheadFt + DistanceFt(first.GoerAt, second.GoerAt) - first.AheadFt;
        return (comparable && (onFt > StopMayMoveOnFt))
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"pass {second.Pass}: {second.Goer}'s stop moved on {onFt:F1} ft, " + $"{first.AheadFt:F1} to {second.AheadFt:F1} ft ahead"
            )
            : null;
    }

    [GeneratedRegex(@"\[GoerFoul\] (\S+) fouls \S+ both held, \S+ stops (\d+\.\d)ft ahead")]
    private static partial Regex GoerStopPattern();
}
