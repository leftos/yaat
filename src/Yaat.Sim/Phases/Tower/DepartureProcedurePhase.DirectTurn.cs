namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// A direct-to-fix leg's published turn ("climbing left turn direct LAA"), flown as published even the long way: armed when the leg
/// becomes active with the heading at least <see cref="HeadingEstablishedDeg"/> off the bearing to the fix, held each tick with the
/// heading until the heading comes within it, then never preferred again on that leg.
/// </summary>
public sealed partial class DepartureProcedurePhase
{
    /// <summary>
    /// The largest turn, in degrees from the heading to the bearing to the fix, a direct-to-fix leg's published turn is flown the
    /// published way; a larger one goes the shorter way. The same cap as the coded missed-approach turns
    /// (<see cref="Approach.ApproachNavigationPhase"/>'s coded-turn limit).
    /// </summary>
    private const double MaxPublishedTurnDeg = 270.0;

    /// <summary>Whether the active direct-to-fix leg's published turn is still being flown.</summary>
    private bool _directTurnPending;

    /// <summary>
    /// Arms the active direct-to-fix leg's published turn when the turn that way to the bearing to its fix is from
    /// <see cref="HeadingEstablishedDeg"/> to <see cref="MaxPublishedTurnDeg"/> (<see cref="ArmsPublishedTurn"/>), steering to the fix
    /// with the turn preferred; nothing for a leg with no turn, one already established, or a turn that way past the cap, which the
    /// navigation flies the shorter way.
    /// </summary>
    private void ArmDirectTurn(PhaseContext ctx, ProcedureLeg leg)
    {
        _directTurnPending =
            (leg.Turn is { } turn)
            && (leg.FixPosition is { } fix)
            && ArmsPublishedTurn(turn, ctx.Aircraft.TrueHeading.Degrees, GeoMath.BearingTo(ctx.Aircraft.Position, fix));
        if (_directTurnPending)
        {
            FlyToFix(ctx, leg);
            ctx.Targets.PreferredTurnDirection = leg.Turn;
        }
    }

    /// <summary>
    /// Flies a fix leg (<see cref="FlyToFix"/>) and, while its published turn is pending (<see cref="ArmDirectTurn"/>), the turn: the
    /// heading and the preferred turn are set together each tick, since the navigation clears a preference set without its heading.
    /// The first tick the heading is within <see cref="HeadingEstablishedDeg"/> of the bearing ends the turn. A VCOA's crossing of a
    /// navaid or fix (<see cref="VcoaClimbSteering.IsVcoaCrossing"/>) is flown by <see cref="FlyVcoaCrossing"/> instead.
    /// </summary>
    private bool FlyDirectLeg(PhaseContext ctx, ProcedureLeg leg)
    {
        if (VcoaClimbSteering.IsVcoaCrossing(leg))
        {
            return FlyVcoaCrossing(ctx, leg);
        }

        if (leg.EndsAfterTurn)
        {
            return FlyTurnOntoRoute(ctx, leg);
        }

        bool arrived = FlyToFix(ctx, leg);
        if (!_directTurnPending)
        {
            return arrived;
        }

        if ((leg.Turn is { } turn) && !DirectTurnDone(ctx, leg))
        {
            ctx.Targets.PreferredTurnDirection = turn;
            return arrived;
        }

        _directTurnPending = false;
        ctx.Targets.PreferredTurnDirection = null;
        return arrived;
    }

    /// <summary>
    /// Flies a SID's joined direct-to-fix leg (<see cref="ProcedureLeg.EndsAfterTurn"/>): only its published turn, as
    /// <see cref="FlyDirectLeg"/> flies it, ending the leg the first tick the heading is within <see cref="HeadingEstablishedDeg"/>
    /// of the bearing to the fix, or on reaching the fix, or at once when the turn was never armed (<see cref="ArmDirectTurn"/>).
    /// The hand-over then leaves the fix the route's first target (<see cref="LegFliesTo"/>), flown with its restrictions.
    /// </summary>
    private bool FlyTurnOntoRoute(PhaseContext ctx, ProcedureLeg leg)
    {
        if (!_directTurnPending)
        {
            return true;
        }

        bool arrived = FlyToFix(ctx, leg);
        if (arrived || DirectTurnDone(ctx, leg))
        {
            _directTurnPending = false;
            ctx.Targets.PreferredTurnDirection = null;
            return true;
        }

        ctx.Targets.PreferredTurnDirection = leg.Turn;
        return false;
    }

    /// <summary>
    /// Flies a VCOA's crossing of a navaid or fix (<see cref="VcoaClimbSteering.SteerToCrossing"/>); true on the crossing within
    /// 0.5 NM of the fix on the published course (<see cref="VcoaClimbSteering.CrossesFix"/>), so the leg sequences. A leg with no
    /// fix position ends at once.
    /// </summary>
    private static bool FlyVcoaCrossing(PhaseContext ctx, ProcedureLeg leg)
    {
        if (leg.FixPosition is not { } fix)
        {
            return true;
        }

        VcoaClimbSteering.SteerToCrossing(ctx, leg, fix);
        if (!VcoaClimbSteering.CrossesFix(ctx.Aircraft, leg, fix, ctx.DeltaSeconds))
        {
            return false;
        }

        VcoaClimbSteering.LogCrossedFix(ctx, leg);
        return true;
    }

    /// <summary>
    /// Whether a direct-to-fix leg's published <paramref name="turn"/> is armed from <paramref name="headingTrueDeg"/> toward the fix
    /// at <paramref name="bearingTrueDeg"/>: the turn that way, in [0, 360), is from <see cref="HeadingEstablishedDeg"/> to
    /// <see cref="MaxPublishedTurnDeg"/>, both included.
    /// </summary>
    internal static bool ArmsPublishedTurn(TurnDirection turn, double headingTrueDeg, double bearingTrueDeg)
    {
        double rightWay = (((bearingTrueDeg - headingTrueDeg) % 360.0) + 360.0) % 360.0;
        double codedWay = (turn == TurnDirection.Right) ? rightWay : ((360.0 - rightWay) % 360.0);
        return (codedWay >= HeadingEstablishedDeg) && (codedWay <= MaxPublishedTurnDeg);
    }

    /// <summary>Whether the heading is within <see cref="HeadingEstablishedDeg"/> of the bearing to the leg's fix (true with no fix).</summary>
    private static bool DirectTurnDone(PhaseContext ctx, ProcedureLeg leg) =>
        (leg.FixPosition is not { } fix)
        || (ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, fix))) < HeadingEstablishedDeg);
}
