using System.Globalization;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Local rule: an IFR aeroplane that left one of the position's fields is sent to the position that works it next, once it
/// has reached its transfer point (7110.65 §3-9-3.b.1). A military turboprop or turbojet other than a transport or cargo type
/// also waits for <see cref="MilitaryMinHeightFt"/> above the runway (§3-9-3.b.2). A departure is watched until it is
/// <see cref="WatchRadiusNm"/> from its runway. With no next position known, nothing is said.
/// </summary>
internal sealed class HandToDeparture : IControllerRule
{
    /// <summary>Distance from the departure runway at which a departure is no longer watched.</summary>
    public const double WatchRadiusNm = 10;

    /// <summary>Height above the runway below which a military turboprop or turbojet is not transferred (7110.65 §3-9-3.b.2).</summary>
    public const double MilitaryMinHeightFt = 2500;

    public string Name => "hand-to-departure";

    public void Evaluate(TrafficPicture picture, string positionId, Desk desk)
    {
        PictureCheck.Check(picture);
        PositionPicture position = picture.PositionOf(positionId);
        if ((position.By != StaffedBy.Ai) || !position.Roles.HasFlag(CabRoles.Local))
        {
            return;
        }

        foreach (AircraftPicture aircraft in picture.Aircraft)
        {
            if ((aircraft.Departing is { } departing) && IsDue(position, aircraft.Kind, departing))
            {
                Consider(aircraft.Id, departing, desk);
            }
            else
            {
                desk.Forget(Name, aircraft.Id);
            }
        }
    }

    /// <summary>A kind the tower transfers: filed IFR and no helicopter.</summary>
    /// <param name="kind">The aircraft's kind.</param>
    /// <returns>True for a kind the rule sends to departure.</returns>
    public static bool IsTransferredKind(AircraftKind kind) => kind.IsIfr && !kind.IsHelicopter;

    /// <summary>Whether the position should transfer the departure now, wherever it goes next.</summary>
    /// <param name="position">The tower position.</param>
    /// <param name="kind">The aircraft's kind.</param>
    /// <param name="departing">Its departure.</param>
    /// <returns>True once the transfer is due and the pilot is not with the next position yet.</returns>
    public static bool IsDue(PositionPicture position, AircraftKind kind, DepartureOut departing) =>
        IsTransferredKind(kind)
        && position.FieldIds.Contains(departing.FieldId, StringComparer.Ordinal)
        && (departing.ClearOfRunwayNm < WatchRadiusNm)
        && departing.AtTransferPoint
        && !departing.AlreadyWithNext
        && (!kind.IsMilitaryTurbine || (departing.HeightAboveRunwayFt >= MilitaryMinHeightFt));

    private void Consider(string aircraftId, DepartureOut departing, Desk desk)
    {
        if ((departing.NextPosition is not { } next) || !desk.CanAct(Name, aircraftId))
        {
            return;
        }

        desk.Notice(Name, aircraftId);
        string detail = string.Create(
            CultureInfo.InvariantCulture,
            $"{departing.ClearOfRunwayNm:F2} nm clear of runway {departing.RunwayEnd}: transferred to {next} ({departing.NextPositionWhy})"
        );
        desk.TryIssue(aircraftId, new Instruction.Contact(next), new Reason(Name, detail));
    }
}
