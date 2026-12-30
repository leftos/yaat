using Microsoft.Extensions.Logging;
using Yaat.ControllerAi;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// The pure-engine command sink: dispatches each request synchronously through
/// <see cref="SimulationEngine.DispatchAiCommand"/> (the same pipeline a human command takes, under
/// <c>DispatchOrigin.ControllerAi</c>) and keeps the outcome for the next AI tick. Tests and the non-room soak path
/// use it; a live room uses the server's queueing sink instead. A command no student could say (<see cref="StudentSpeech"/>) is
/// not dispatched: its outcome is a failure.
/// </summary>
public sealed class EngineAiCommandSink(SimulationEngine engine) : IAiCommandSink
{
    private static readonly ILogger Log = SimLog.CreateLogger("EngineAiCommandSink");

    private readonly List<AiCommandOutcome> _outcomes = [];

    public void Issue(AiCommandRequest request)
    {
        if (!StudentSpeech.CanSay(request.Canonical))
        {
            Log.RefusedNotStudentSpeech(request.From.Callsign, request.Callsign, request.Canonical);
            _outcomes.Add(new AiCommandOutcome(request, ReportKind.Refused, StudentSpeech.Refusal));
            return;
        }

        CommandResult result = engine.DispatchAiCommand(request.From, request.Callsign, request.Canonical);
        ReportKind kind = ReportKind.Refused;
        if (result.Success)
        {
            kind = engine.NoteAiAccepted(request.Callsign, request.Canonical, request.Number) ? ReportKind.Accepted : ReportKind.Carried;
        }

        _outcomes.Add(new AiCommandOutcome(request, kind, result.Success ? null : result.Message));
    }

    public IReadOnlyList<AiCommandOutcome> DrainOutcomes()
    {
        var drained = _outcomes.ToList();
        _outcomes.Clear();
        return drained;
    }
}

internal static partial class EngineAiCommandSinkLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Position}: {Canonical} for {Callsign} not dispatched, not something a student could say")]
    internal static partial void RefusedNotStudentSpeech(this ILogger logger, string position, string callsign, string canonical);
}
