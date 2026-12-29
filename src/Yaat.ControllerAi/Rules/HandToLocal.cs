using System.Globalization;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Ground rule: a departure is sent to the tower once its last runway crossing is done, since crossings stay on Ground's frequency
/// (7110.65 §3-1-3, §2-1-17.a; AIM 4-3-14.a): taxiing up to its runway, shortly before the runway's bar, or standing at that bar
/// when the last crossing ends there. A crossing already cleared still holds it back until it is driven. While nobody works the
/// tower, nobody is sent. The host ranks a due transfer among the position's other work, so the rule is run in parts: a pass over
/// the position's aircraft, then each transfer that is due when its turn comes.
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

        string detail = IsAtTheDepartureBar(picture.AircraftOf(aircraftId).Place)
            ? $"at the departure-runway bar, last crossing done: transferred to {tower}"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{distanceFt:F0} ft from the departure-runway bar, no crossing ahead: transferred to {tower}"
            );
        return desk.TryIssue(aircraftId, new Instruction.Contact(tower), new Reason(RuleName, detail));
    }

    private static double? DistanceWithin(TrafficPicture picture, AircraftPicture aircraft, Desk desk, double withinFt)
    {
        if (desk.IsStanding(RuleName, aircraft.Id) || HasCrossingLeft(aircraft) || (ToDepartureBarFt(aircraft) is not { } distanceFt))
        {
            return null;
        }

        return ((distanceFt <= withinFt) && (TowerFor(picture, aircraft) is not null)) ? distanceFt : null;
    }

    /// <summary>
    /// Whether a runway crossing on the route is still to be driven, cleared or not, one the route starts with included. None is once the
    /// aircraft stands at its departure bar, whatever the route says: one that followed another there drove none of its own.
    /// </summary>
    private static bool HasCrossingLeft(AircraftPicture aircraft) =>
        (aircraft.Route is { } route)
        && !IsAtTheDepartureBar(aircraft.Place)
        && (route.StartBarAhead || route.Bars.Any(bar => (bar.Bar.Kind == BarKind.RunwayCrossing) && (bar.Leg >= route.LegsDriven)));

    /// <summary>How far the departure runway's bar is, when the aircraft stops there next: 0 once it stands there.</summary>
    private static double? ToDepartureBarFt(AircraftPicture aircraft) =>
        IsAtTheDepartureBar(aircraft.Place) ? 0 : RouteAhead.DepartureBar(aircraft.Place, aircraft.Route)?.DistanceFt;

    private static bool IsAtTheDepartureBar(Place place) =>
        place is { Kind: PlaceKind.HoldingShort, Bar: { Kind: BarKind.DepartureRunway, IsCleared: false } };

    private static string? TowerFor(TrafficPicture picture, AircraftPicture aircraft) =>
        (aircraft.FieldId is { } fieldId) ? picture.FieldOf(fieldId).TowerPosition : null;
}
