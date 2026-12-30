using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Training;

/// <summary>
/// Whether a solo session can be graded. A session in which the student had traffic of their own and issued no command is
/// not: with nothing done there is nothing to score, and full marks would read as a perfect session. Both facts are latched
/// for the whole session, and saved in a snapshot, since a restore does not replay what came before it.
/// </summary>
public sealed class SessionGradability
{
    /// <summary>Whether any aircraft was the student's traffic (<see cref="IsStudentTraffic"/>) at any evaluation.</summary>
    public bool StudentHadTraffic { get; private set; }

    /// <summary>Whether the student issued an accepted command, or an accepted track or handoff action on the scope.</summary>
    public bool StudentIssuedCommand { get; private set; }

    /// <summary>The student had traffic and did nothing with it.</summary>
    public bool StudentIssuedNothing => (StudentHadTraffic) && (!StudentIssuedCommand);

    internal void ObserveTraffic(List<AircraftState> aircraft, SoloTrainingServiceContext serviceContext) =>
        StudentHadTraffic = (StudentHadTraffic) || (aircraft.Exists(ac => IsStudentTraffic(ac, serviceContext)));

    /// <summary>
    /// Records an accepted command to a pilot unless it was judged someone else's. The mode it is given in does not matter: solo
    /// training can be turned on later in the session.
    /// </summary>
    internal void RecordPilotCommand(bool? issuedByStudent) => StudentIssuedCommand = (StudentIssuedCommand) || (issuedByStudent != false);

    /// <summary>
    /// Records an accepted track or handoff action, in any mode, when it is the student's. A CRC entry carries no verdict on its
    /// issuer, so an action without one is the student's when it acts as the student's position: by callsign, since the
    /// positions of a tower cab share one TCP.
    /// </summary>
    internal void RecordTrackAction(TrackOwner? studentPosition, bool? issuedByStudent, TrackOwner? identity)
    {
        bool actsAsStudent = (studentPosition is not null) && (identity?.IsSamePositionByCallsign(studentPosition) == true);
        StudentIssuedCommand = (StudentIssuedCommand) || (issuedByStudent ?? actsAsStudent);
    }

    public void Reset()
    {
        StudentHadTraffic = false;
        StudentIssuedCommand = false;
    }

    /// <summary>The two latches, or null when there is nothing to keep: outside solo training with neither set.</summary>
    internal SessionGradabilityDto? ToSnapshot(bool soloTrainingMode) =>
        (soloTrainingMode) || (StudentHadTraffic) || (StudentIssuedCommand)
            ? new SessionGradabilityDto { StudentHadTraffic = StudentHadTraffic, StudentIssuedCommand = StudentIssuedCommand }
            : null;

    /// <summary>
    /// Restores the latches. A solo snapshot without them predates them and cannot say whether a command was issued, so its
    /// session is graded; outside solo training their absence is read as neither set, which an older snapshot may have wrong.
    /// </summary>
    internal void Restore(SessionGradabilityDto? dto, bool soloTrainingMode)
    {
        StudentHadTraffic = dto?.StudentHadTraffic ?? false;
        StudentIssuedCommand = dto?.StudentIssuedCommand ?? soloTrainingMode;
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/> is the student's traffic now: its track is owned by a position the student works, or,
    /// after its first contact, it is tuned to one (a null <see cref="AircraftState.TunedPosition"/> is the student's own
    /// frequency). Every scored separation, runway, rejected-takeoff and approach finding counts only for the student's traffic.
    /// </summary>
    internal static bool IsStudentTraffic(AircraftState aircraft, SoloTrainingServiceContext serviceContext)
    {
        if ((aircraft.Track.Owner is { } owner) && (IsWorkedByStudent(owner, serviceContext)))
        {
            return true;
        }

        if (!aircraft.HasMadeInitialContact)
        {
            return false;
        }

        return (aircraft.TunedPosition is not { } tuned) || (IsWorkedByStudent(tuned, serviceContext));
    }

    /// <summary>
    /// Whether the student works <paramref name="position"/>: it is the student's own, or its level is in the "Positions you work"
    /// range at its airport (<see cref="StudentWorkedRange.Works"/>, the airport read from the callsign's prefix) and no AI
    /// position staffs it. With no range set, only the student's own position.
    /// </summary>
    private static bool IsWorkedByStudent(TrackOwner position, SoloTrainingServiceContext serviceContext)
    {
        if ((serviceContext.StudentPosition is { } student) && (position.IsSamePositionByCallsign(student)))
        {
            return true;
        }

        PilotContactRoster roster = serviceContext.PilotContacts;
        return (roster.StudentRange is { } range)
            && (AtcPositionLevels.LevelOf(position.Callsign) is { } level)
            && (range.Works(level, AirportPrefixOf(position.Callsign)))
            && (!roster.Positions.Any(p => (p.Agent == PilotAnsweringAgent.ControllerAi) && (p.Owner?.IsSamePositionByCallsign(position) == true)));
    }

    private static string? AirportPrefixOf(string callsign)
    {
        int underscore = callsign.IndexOf('_');
        return underscore > 0 ? callsign[..underscore] : null;
    }
}
