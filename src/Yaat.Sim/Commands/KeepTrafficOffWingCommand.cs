using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>
/// <c>KEEP L|R [callsign]</c>: a VFR aircraft keeps the traffic off its <paramref name="Side"/> wing, then goes back on its way.
/// </summary>
/// <param name="Side">The wing the traffic is kept off.</param>
/// <param name="TargetCallsign">The traffic; null for the one last reported in sight.</param>
public record KeepTrafficOffWingCommand(WingSide Side, string? TargetCallsign) : ParsedCommand
{
    /// <summary>The command as typed, <c>KEEP L N123AB</c>.</summary>
    internal string DescribeCanonical()
    {
        string side = (Side == WingSide.Left) ? "L" : "R";
        return (TargetCallsign is null) ? $"KEEP {side}" : $"KEEP {side} {TargetCallsign}";
    }

    /// <summary>The instruction in words, "Keep N123AB off the left wing".</summary>
    internal string DescribeNatural() => $"Keep {TargetCallsign ?? "the traffic"} off the {TrafficSidePassPhase.SideWord(Side)} wing";
}
