using System.Globalization;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Ground rule: a departure taxiing up to its runway, with every crossing behind it, is sent to the tower shortly before the
/// runway's bar (7110.65 §2-1-17.a), so that the pilot reports ready there. While nobody works the tower, nobody is sent. The
/// host ranks a due transfer among the position's other work, so the rule is run in parts: a pass over the position's aircraft,
/// then each transfer that is due when its turn comes.
/// </summary>
internal static class HandToLocal
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "hand-to-local";

    /// <summary>Distance along the route to the departure runway's bar at which the transfer is due (about forty seconds of taxi).</summary>
    public const double HandoffDistanceFt = 1200;

    /// <summary>
    /// How far before <see cref="HandoffDistanceFt"/> the think time starts (about 8 s of taxi at 30 kt, the longest think time),
    /// so that the transfer is ready when it is due.
    /// </summary>
    public const double NoticeFt = 400;

    /// <summary>
    /// Starts the think time for each of the position's aircraft within <see cref="NoticeFt"/> of its transfer, and forgets it for
    /// the others. A transfer that turns out due already, for an aircraft an earlier pass saw, needs no more thought.
    /// </summary>
    /// <param name="picture">The traffic.</param>
    /// <param name="positionId">The ground position.</param>
    /// <param name="desk">Its desk.</param>
    public static void BeginPass(TrafficPicture picture, string positionId, Desk desk)
    {
        PictureCheck.Check(picture);
        foreach (AircraftPicture aircraft in picture.Aircraft)
        {
            if (!string.Equals(aircraft.ResponsiblePositionId, positionId, StringComparison.Ordinal))
            {
                continue;
            }

            bool seenBefore = desk.MarkSeen(RuleName, aircraft.Id);
            if (DistanceWithin(picture, aircraft, desk, HandoffDistanceFt + NoticeFt) is not { } distanceFt)
            {
                desk.Forget(RuleName, aircraft.Id);
            }
            else if (seenBefore && (distanceFt <= HandoffDistanceFt))
            {
                desk.NoticeThoughtOver(RuleName, aircraft.Id);
            }
            else
            {
                desk.Notice(RuleName, aircraft.Id);
            }
        }
    }

    /// <summary>The distance to the departure runway's bar of an aircraft whose transfer is due.</summary>
    /// <param name="picture">The traffic.</param>
    /// <param name="aircraftId">The aircraft; it is in the picture.</param>
    /// <param name="desk">The desk of the position responsible for it.</param>
    /// <returns>Null when no transfer is due, or one was made and stands.</returns>
    public static double? DueAtFt(TrafficPicture picture, string aircraftId, Desk desk) =>
        DistanceWithin(picture, picture.AircraftOf(aircraftId), desk, HandoffDistanceFt);

    /// <summary>Sends the aircraft to the tower when its transfer is due, once the think time is over and the frequency is free.</summary>
    /// <param name="picture">The traffic.</param>
    /// <param name="aircraftId">The aircraft; it is in the picture.</param>
    /// <param name="desk">The desk of the position responsible for it.</param>
    /// <returns>True when the instruction was given.</returns>
    public static bool Serve(TrafficPicture picture, string aircraftId, Desk desk)
    {
        if (
            (DueAtFt(picture, aircraftId, desk) is not { } distanceFt)
            || (TowerFor(picture, picture.AircraftOf(aircraftId)) is not { } tower)
            || !desk.CanAct(RuleName, aircraftId)
        )
        {
            return false;
        }

        string detail = string.Create(
            CultureInfo.InvariantCulture,
            $"{distanceFt:F0} ft from the departure-runway bar, no crossing ahead: transferred to {tower}"
        );
        return desk.TryIssue(aircraftId, new Instruction.Contact(tower), new Reason(RuleName, detail));
    }

    private static double? DistanceWithin(TrafficPicture picture, AircraftPicture aircraft, Desk desk, double withinFt)
    {
        if (desk.IsStanding(RuleName, aircraft.Id) || (RouteAhead.DepartureBar(aircraft.Place, aircraft.Route) is not { } bar))
        {
            return null;
        }

        return ((bar.DistanceFt <= withinFt) && (TowerFor(picture, aircraft) is not null)) ? bar.DistanceFt : null;
    }

    private static string? TowerFor(TrafficPicture picture, AircraftPicture aircraft) =>
        (aircraft.FieldId is { } fieldId) ? picture.FieldOf(fieldId).TowerPosition : null;
}
