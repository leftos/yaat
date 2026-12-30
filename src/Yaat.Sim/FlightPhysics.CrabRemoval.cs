namespace Yaat.Sim;

/// <summary>
/// The removal of the crab after a crabbed touchdown: the nose swings onto the steering target while the aircraft rolls along
/// that target.
/// </summary>
public static partial class FlightPhysics
{
    /// <summary>
    /// Whether the crab is being taken out this tick (<see cref="AircraftGroundOps.CrabRemovalSecondsLeft"/>). The removal ends
    /// here when the aircraft has left the ground, has stopped or has no steering target.
    /// </summary>
    private static bool IsRemovingCrab(AircraftState aircraft)
    {
        if (aircraft.Ground.CrabRemovalSecondsLeft is null)
        {
            return false;
        }

        if (aircraft.IsOnGround && !IsStationaryOnGround(aircraft) && (aircraft.Targets.TargetTrueHeading is not null))
        {
            return true;
        }

        aircraft.Ground.CrabRemovalSecondsLeft = null;
        return false;
    }

    /// <summary>
    /// One tick of the nose's swing onto <paramref name="target"/>, an equal share of what is left for each second left, so the
    /// nose is on it when the time is up even if it moves. The rudder and the wheels swing it, so the ground turn rates do not
    /// bound it, and no turn rate carries over into the steering that follows.
    /// </summary>
    private static void SwingNoseOutOfCrab(AircraftState aircraft, double deltaSeconds, TrueHeading target)
    {
        double secondsLeft = aircraft.Ground.CrabRemovalSecondsLeft ?? 0;
        aircraft.BankAngle = 0;
        aircraft.AppliedTurnRateDegPerSec = null;
        if (secondsLeft <= deltaSeconds)
        {
            aircraft.TrueHeading = target;
            aircraft.Ground.CrabRemovalSecondsLeft = null;
            return;
        }

        double swingDeg = aircraft.TrueHeading.SignedAngleTo(target) * deltaSeconds / secondsLeft;
        aircraft.TrueHeading = new TrueHeading(aircraft.TrueHeading.Degrees + swingDeg);
        aircraft.Ground.CrabRemovalSecondsLeft = secondsLeft - deltaSeconds;
    }

    /// <summary>The direction the wheels roll in: the steering target while the crab is being taken out, the nose otherwise.</summary>
    private static TrueHeading GroundTrack(AircraftState aircraft) =>
        (IsRemovingCrab(aircraft) ? aircraft.Targets.TargetTrueHeading : null) ?? aircraft.TrueHeading;
}
