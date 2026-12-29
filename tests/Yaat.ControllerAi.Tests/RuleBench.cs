using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>One rule of one position, run picture by picture at a real desk; the host reports each instruction carried on the next tick.</summary>
internal sealed class RuleBench(IControllerRule rule, PositionPicture position)
{
    /// <summary>The longest gap the controller leaves between two transmissions.</summary>
    public const double GapSeconds = Pacing.MinGapSeconds + Pacing.GapJitterSeconds;

    private readonly Desk _desk = new(position.Id, new Pacing(1, position.Id), new InstructionNumbers(), new AircraftMemories());
    private IReadOnlyList<InstructionReport> _reports = [];

    /// <summary>What the controller says at that instant, over those aircraft.</summary>
    public IReadOnlyList<IssuedInstruction> At(double nowSeconds, params AircraftPicture[] aircraft) =>
        At(Pictures.Traffic(nowSeconds, [position], aircraft));

    /// <summary>What the controller says over that picture.</summary>
    public IReadOnlyList<IssuedInstruction> At(TrafficPicture picture)
    {
        _desk.BeginTick(picture.NowSeconds, Desk.EffectGraceSeconds);
        _desk.Settle(_reports);
        rule.Evaluate(picture, position.Id, _desk);
        IssuedInstruction[] said = [.. _desk.IssuedThisTick];
        _reports = [.. said.Select(issued => new InstructionReport(issued.Number, ReportKind.Carried, null))];
        return said;
    }
}
