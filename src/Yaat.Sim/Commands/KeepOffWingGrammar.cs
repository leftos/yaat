using Yaat.Sim.Phases;
using PR = Yaat.Sim.Commands.ParseResult<Yaat.Sim.Commands.ParsedCommand>;

namespace Yaat.Sim.Commands;

/// <summary>The words of <c>KEEP</c> (<see cref="KeepTrafficOffWingCommand"/>): its registry row and its parser.</summary>
internal static class KeepOffWingGrammar
{
    private const string Usage = "KEEP needs L or R, then an optional callsign";

    private static readonly CommandParameter Left = Side("L");
    private static readonly CommandParameter Right = Side("R");
    private static readonly CommandParameter Callsign = new("callsign", "traffic callsign", false);

    internal static CommandDefinition Definition { get; } =
        new(
            CanonicalCommandType.KeepTrafficOffWing,
            "Keep Traffic Off a Wing",
            "Approach",
            false,
            ["KEEP"],
            [
                new CommandOverload("Left", [Left], "Keep last-reported traffic in sight off the left wing"),
                new CommandOverload("Right", [Right], "Keep last-reported traffic in sight off the right wing"),
                new CommandOverload("Left, target", [Left, Callsign], "Keep specific traffic off the left wing"),
                new CommandOverload("Right, target", [Right, Callsign], "Keep specific traffic off the right wing"),
            ]
        )
        {
            ProducesPilotUnable = true,
            QueuedDimension = CommandDimension.Lateral,
            FiredDimension = CommandDimension.Lateral,
        };

    internal static PR Parse(string? arg)
    {
        string[] tokens = (arg ?? "").ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if ((tokens.Length is 0 or > 2) || (SideOf(tokens[0]) is not { } side))
        {
            return PR.Fail(Usage);
        }

        return PR.Ok(new KeepTrafficOffWingCommand(side, (tokens.Length == 2) ? tokens[1] : null));
    }

    private static CommandParameter Side(string letter) => new(letter, "literal", false, IsLiteral: true);

    private static WingSide? SideOf(string token) =>
        token switch
        {
            "L" or "LEFT" => WingSide.Left,
            "R" or "RIGHT" => WingSide.Right,
            _ => null,
        };
}
