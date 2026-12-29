using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// The staffing of a run whose AI is not ticked: every configured position is active except the solo student's and those a person
/// attends (<see cref="Attendance"/>), who hold them. It cannot tell whether somebody without a position works an unheld tower, and
/// says not: that is so only outside solo training, where no pilot has anyone to call at such a tower.
/// </summary>
public sealed class PublishedAiStaffing(IReadOnlyList<AiPositionConfig> configured, SimScenarioState scenario, Attendance attendance) : IAiStaffing
{
    private readonly HeadlessAiStaffing _unattended = new(configured, scenario);

    public IReadOnlyList<AiPositionConfig> ActivePositions { get; private set; } = [];

    public bool PersonWorksUnstaffedTower => false;

    public void Refresh()
    {
        _unattended.Refresh();
        ActivePositions = [.. _unattended.ActivePositions.Where(position => !IsAttended(position))];
    }

    public bool IsHumanHeld(TrackOwner owner) => _unattended.IsHumanHeld(owner) || attendance.IsOwnerAttended(owner);

    public bool IsHumanHeld(AiPositionConfig position) => _unattended.IsHumanHeld(position) || IsAttended(position);

    public bool IsAssignedToHuman(string callsign) => false;

    private bool IsAttended(AiPositionConfig position) => attendance.PositionIds.Contains(position.PositionId, StringComparer.Ordinal);
}
