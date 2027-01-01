using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// The pilot's answer to the REPORT REACHING / LEAVING (<see cref="Trigger"/>, <see cref="AltitudeFt"/>) in a reaction-delayed
/// transmission's first block, judged when the transmission is issued: the readback says <see cref="Answer"/>, and the
/// handler obeys it when the delay fires, whatever the aircraft has done since. <see cref="IssueAltitudeFt"/> is the
/// aircraft's altitude at issue, the first sample of the report it arms, so a crossing during the delay is caught.
/// </summary>
public sealed record ReportPledge(ReportTrigger Trigger, int AltitudeFt, PilotProactive.ReportAltitudeAnswer Answer, double IssueAltitudeFt)
{
    /// <summary>Whether <paramref name="report"/> is the report this answers: the same trigger and altitude.</summary>
    public bool Matches(ReportCommand report) => (report.Trigger == Trigger) && (report.AltitudeFt == AltitudeFt);

    public ReportPledgeDto ToSnapshot() =>
        new()
        {
            Trigger = Trigger,
            AltitudeFt = AltitudeFt,
            Answer = Answer,
            IssueAltitudeFt = IssueAltitudeFt,
        };

    /// <summary>The answers a snapshot's deferral carries (<see cref="ToSnapshot"/>); empty when it carries none.</summary>
    public static IReadOnlyList<ReportPledge> FromSnapshots(IReadOnlyList<ReportPledgeDto>? dtos) =>
        dtos is null ? [] : [.. dtos.Select(dto => new ReportPledge(dto.Trigger, dto.AltitudeFt, dto.Answer, dto.IssueAltitudeFt))];
}
