using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

/// <summary>
/// The crossings of a direct the cleared approach keeps on the final approach course (<see cref="ApproachDirectTo"/>):
/// on the final, or inside the final approach fix on the approach's legs. There is no chain fix to write them on, so
/// each is judged where the aircraft is when the direct is issued
/// (<see cref="IsInsideFaf(AircraftState, AirportGroundLayout?)"/>, never what it flew before). Inside the final
/// approach fix the aircraft is established (7110.65 4-8-1.b NOTE 3) and descends on the final approach path: a
/// crossing the 3-degree path meets within <see cref="PathBandFt"/> is honoured with nothing written, and any other is
/// unable with the approach unchanged: on an approach with vertical guidance the guidance, not the minimum, protects
/// the descent (AIM 5-4-5.b.5); on one without, the unable is a sim convention (continuous stabilised descent). A
/// crossing at a fix past the FAF is judged on that path from outside it too. Outside the FAF, a crossing at the FAF or
/// before it is flown: it replaces a held altitude (AIM 4-4-10.g) and, unless the present altitude already meets it, is
/// held until the FAF releases it (AIM 4-4-10.a; AIM 5-4-7.f). A published minimum is never broken (AIM 5-4-5.b.1): at
/// the crossing's fix (<see cref="ApproachDirectCrossings.Judge"/>, whose restriction, the published floor folded in,
/// is the one held or judged) nor, for a descent, at a fix still ahead through the FAF. An accepted crossing speed is
/// flown as a speed assignment; one at a fix within <see cref="FinalApproachFix.SpeedAdjustLimitNm"/> of the threshold is
/// unable, speed control ending at the final approach fix or five miles out, whichever is closer (7110.65 5-7-1.b.4), and
/// the altitude is judged as before. A crossing at
/// a fix not ahead on the final is unable as a CFIX off the route is. Anywhere else the crossings are written on the
/// chain (<see cref="ApproachDirectCrossings.Stamp"/>).
/// </summary>
internal static class ApproachFinalCrossings
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachFinalCrossings");

    /// <summary>
    /// How far the final approach path may lie from a crossing's altitude at its fix and still meet it, inclusive: a sim
    /// convention, not an FAA tolerance.
    /// </summary>
    internal const double PathBandFt = 100.0;

    /// <summary>The most a fix ahead on the final may lie off the final approach course seen from the aircraft (as the keep).</summary>
    private const double AheadMaxDeg = 30.0;

    /// <summary>
    /// Where the direct was issued, taken before it re-points the chain: the chain before it, which says why a fix not ahead
    /// is not, and whether the aircraft was inside the FAF (<see cref="IsInsideFaf(AircraftState, AirportGroundLayout?)"/>).
    /// </summary>
    internal sealed record Issue(ApproachDirectCrossings.ChainBefore Before, bool InsideFaf);

    /// <summary>The final the crossings are judged on: the clearance's procedure, the runway, the airport map, and whether inside the FAF.</summary>
    private sealed record FinalCourse(
        ApproachClearance Clearance,
        CifpApproachProcedure Procedure,
        RunwayInfo Runway,
        AirportGroundLayout? Layout,
        bool Inside
    );

    /// <summary>
    /// With the kept direct applied, judges its crossings on the final when the aircraft is on it or inside the FAF, else
    /// writes them on the chain (<see cref="ApproachDirectCrossings.Stamp"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft whose approach the direct kept.</param>
    /// <param name="crossings">The direct's crossings (<see cref="ApproachDirectCrossings.CrossingsOf"/>).</param>
    /// <param name="issue">Where the direct was issued: the chain before it, and whether inside the FAF.</param>
    /// <param name="ctx">The dispatch's context.</param>
    /// <param name="maintainedFt">The maintain given earlier in the direct's block, or null.</param>
    /// <returns>The echo and the unables of the crossings.</returns>
    internal static ApproachDirectCrossings.Stamped Write(
        AircraftState aircraft,
        List<ApproachDirectCrossings.Crossing> crossings,
        Issue issue,
        DispatchContext ctx,
        int? maintainedFt
    )
    {
        if ((crossings.Count == 0) || (FinalOf(aircraft, ctx.GroundLayout, issue.InsideFaf) is not { } final))
        {
            return ApproachDirectCrossings.Stamp(aircraft, crossings, issue.Before, ctx, maintainedFt);
        }

        var stamped = new ApproachDirectCrossings.Stamped([], []);
        foreach (ApproachDirectCrossings.Crossing crossing in crossings)
        {
            if (JudgeOne(aircraft, final, crossing, issue.Before, ctx) is { } refusal)
            {
                stamped.Unables.Add(new CrossingUnable(crossing.Source, refusal.Speech));
                stamped.Echoes.Add(refusal.Echo);
            }
            else
            {
                Accept(aircraft, final, crossing, ctx, stamped);
            }
        }

        return stamped;
    }

    /// <summary>
    /// Whether the aircraft is inside the final approach fix of its cleared approach: inside the published FAF's distance
    /// (<see cref="FinalApproachFix.IsInsidePublishedFaf"/>), or on the final approach course, within
    /// <see cref="AirborneFollowHelper.OnFinalMaxCrossTrackNm"/> of it, nearer the runway than the procedure's FAF fix. Where
    /// the aircraft is, never what it flew: a sequenced FAF survives a breakout and a new clearance. False with no cleared
    /// approach and runway.
    /// </summary>
    internal static bool IsInsideFaf(AircraftState aircraft, AirportGroundLayout? layout) =>
        (aircraft.Phases is { ActiveApproach: { } clearance, AssignedRunway: { } runway })
        && (ProcedureOf(clearance) is { } procedure)
        && IsInsideFaf(aircraft, procedure, runway, layout);

    /// <summary>
    /// A crossing whose altitude was accepted: its CFIX is echoed, and its speed is flown as a speed assignment on the final
    /// is (<see cref="FlightCommandHandler.ApplySpeed"/>), so the readback's speed is true. A speed at a fix within
    /// <see cref="FinalApproachFix.SpeedAdjustLimitNm"/> of the threshold is unable instead, "unable crossing {FIX}, speed control
    /// ends five miles out" ("... ends at the final approach fix" when the FAF is the closer limit), and not flown (7110.65
    /// 5-7-1.b.4).
    /// </summary>
    private static void Accept(
        AircraftState aircraft,
        FinalCourse final,
        ApproachDirectCrossings.Crossing crossing,
        DispatchContext ctx,
        ApproachDirectCrossings.Stamped stamped
    )
    {
        AirportGroundLayout? layout = aircraft.Ground.Layout;
        double limitNm = FinalApproachFix.SpeedAdjustLimitNm(final.Runway, layout);
        if ((crossing.SpeedKts is not null) && IsInsideSpeedGate(final, crossing.FixName, limitNm, layout))
        {
            string fix = PhraseologyVerbalizer.FixDisplayTextUpper(crossing.FixName);
            string ends = FinalApproachFix.SpeedAdjustLimitIsFaf(limitNm) ? "at the final approach fix" : "five miles out";
            var refusal = ApproachDirectCrossings.Refusal.Said($"unable crossing {fix}, speed control ends {ends}");
            stamped.Unables.Add(new CrossingUnable(crossing.Source, refusal.Speech));
            stamped.Echoes.Add(refusal.Echo);
            return;
        }

        if (crossing.Source is CrossFixCommand cfix)
        {
            stamped.Echoes.Add(NavigationCommandHandler.CrossFixReadback(cfix));
        }

        if (
            (crossing.SpeedKts is { } speed)
            && (FlightCommandHandler.ApplySpeed(new SpeedCommand(speed), aircraft, ctx) is { Success: false } refused)
        )
        {
            Log.ApproachFinalCrossingsCrossingSpeedNotApplied(aircraft.Callsign, speed, refused.Message);
        }
    }

    /// <summary>
    /// How far (nm) past <see cref="FinalApproachFix.SpeedAdjustLimitNm"/> a fix still counts as inside it: the fix that sets the
    /// limit (the FAF) sits on it, and its along-final distance and the published one may differ in the last digits.
    /// </summary>
    private const double FixOnLimitToleranceNm = 0.05;

    /// <summary>
    /// Whether the crossing's fix lies within <paramref name="limitNm"/> (<see cref="FinalApproachFix.SpeedAdjustLimitNm"/>) of the
    /// landing threshold along the final — the along-final distance from the pavement threshold plus the published displacement
    /// in <paramref name="layout"/>, the datum the limit is measured to; the FAF itself, when it sets the limit, is inside.
    /// </summary>
    private static bool IsInsideSpeedGate(FinalCourse final, string fixName, double limitNm, AirportGroundLayout? layout) =>
        (IndexOnFinal(final.Procedure, fixName) is { } index)
        && (PositionOf(final.Procedure.CommonLegs[index]) is { } fix)
        && (
            AirborneFollowHelper.AlongFinalNm(fix, final.Runway) + FinalApproachFix.DisplacementNm(final.Runway, layout)
            <= limitNm + FixOnLimitToleranceNm
        );

    /// <summary>
    /// Whether the final approach path, at <paramref name="pathFt"/> over the crossing's fix, meets the crossing within
    /// <see cref="PathBandFt"/>: an "at" within the band either side, an "at or above" no lower than the band under it, an "at
    /// or below" no higher than the band over it, a window between its bounds widened by the band.
    /// </summary>
    internal static bool PathMeets(CifpAltitudeRestriction crossing, double pathFt) =>
        crossing.Type switch
        {
            CifpAltitudeRestrictionType.At => Math.Abs(pathFt - crossing.Altitude1Ft) <= PathBandFt,
            CifpAltitudeRestrictionType.AtOrBelow => pathFt <= crossing.Altitude1Ft + PathBandFt,
            CifpAltitudeRestrictionType.Between => (pathFt <= crossing.Altitude1Ft + PathBandFt)
                && (pathFt >= (crossing.Altitude2Ft ?? crossing.Altitude1Ft) - PathBandFt),
            _ => pathFt >= crossing.Altitude1Ft - PathBandFt,
        };

    /// <summary>
    /// The final approach path's altitude over <paramref name="fixName"/> of the cleared approach's final legs, for the
    /// aircraft's category; null when the aircraft has no cleared approach and runway or the fix is not on those legs.
    /// </summary>
    internal static double? PathAltitudeAtFixFt(AircraftState aircraft, string fixName, AirportGroundLayout? layout)
    {
        if (
            (aircraft.Phases is not { ActiveApproach: { } clearance, AssignedRunway: { } runway })
            || (ProcedureOf(clearance) is not { } procedure)
            || (IndexOnFinal(procedure, fixName) is not { } index)
            || (PositionOf(procedure.CommonLegs[index]) is not { } fix)
        )
        {
            return null;
        }

        return PathAltitudeFt(aircraft, runway, fix, layout);
    }

    /// <summary>The final the crossings are judged on, or null when the aircraft is neither on the final nor inside the FAF.</summary>
    private static FinalCourse? FinalOf(AircraftState aircraft, AirportGroundLayout? layout, bool inside)
    {
        if (
            (aircraft.Phases is not { ActiveApproach: { } clearance, AssignedRunway: { } runway, CurrentPhase: { } phase })
            || !ApproachAltitudeHold.IsApproachPhase(phase)
            || (ProcedureOf(clearance) is not { } procedure)
        )
        {
            return null;
        }

        return ((phase is FinalApproachPhase) || inside) ? new FinalCourse(clearance, procedure, runway, layout, inside) : null;
    }

    private static bool IsInsideFaf(AircraftState aircraft, CifpApproachProcedure procedure, RunwayInfo runway, AirportGroundLayout? layout) =>
        FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, layout)
        || (
            (FafIndex(procedure) is { } faf)
            && (PositionOf(procedure.CommonLegs[faf]) is { } fafFix)
            && (AirborneFollowHelper.AlongFinalNm(aircraft.Position, runway) < AirborneFollowHelper.AlongFinalNm(fafFix, runway))
            && (FinalApproachFix.CrossTrackNm(aircraft, runway) <= AirborneFollowHelper.OnFinalMaxCrossTrackNm)
        );

    /// <summary>One crossing judged on the final: the refusal when it is unable, else null.</summary>
    private static ApproachDirectCrossings.Refusal? JudgeOne(
        AircraftState aircraft,
        FinalCourse final,
        ApproachDirectCrossings.Crossing crossing,
        ApproachDirectCrossings.ChainBefore before,
        DispatchContext ctx
    )
    {
        int? index = IndexOnFinal(final.Procedure, crossing.FixName);
        CifpAltitudeRestriction? published = (index is { } i) ? final.Procedure.CommonLegs[i].Altitude : null;
        ApproachDirectCrossings.Judged judged = ApproachDirectCrossings.Judge(aircraft, crossing, published, ctx);
        if (judged is not { Altitude: { } altitude })
        {
            return judged.Unable;
        }

        if ((index is not { } at) || (AheadPosition(aircraft, final, at) is not { } fix))
        {
            return NotAhead(aircraft, crossing.FixName, index is not null, before);
        }

        return (final.Inside || IsPastFaf(final.Procedure, at))
            ? JudgeOnPath(aircraft, final, crossing.FixName, altitude, fix)
            : CarryToFaf(aircraft, final, crossing.FixName, altitude, at);
    }

    /// <summary>The position of the final leg at <paramref name="index"/> when it is ahead of the aircraft, else null.</summary>
    private static LatLon? AheadPosition(AircraftState aircraft, FinalCourse final, int index) =>
        (PositionOf(final.Procedure.CommonLegs[index]) is { } fix) && IsAhead(aircraft, final, fix) ? fix : null;

    /// <summary>A crossing at a fix of the final behind the aircraft was passed; one off the final is not ahead as a CFIX's.</summary>
    private static ApproachDirectCrossings.Refusal NotAhead(
        AircraftState aircraft,
        string fixName,
        bool onTheFinal,
        ApproachDirectCrossings.ChainBefore before
    )
    {
        NavigationCommandHandler.FixNotAhead reason = onTheFinal
            ? NavigationCommandHandler.FixNotAhead.Passed
            : ApproachDirectCrossings.NotAheadReason(aircraft, fixName, before);
        return ApproachDirectCrossings.Refusal.Said(NavigationCommandHandler.FixNotAheadUnable(fixName, reason));
    }

    /// <summary>
    /// Established inside the FAF: a crossing the path meets is honoured, nothing written; any other is unable
    /// (<see cref="EstablishedUnable"/>). On an approach with vertical guidance the guidance, not the minimum, protects the
    /// descent inside the FAF (AIM 5-4-5.b.5). On one without it (a minimum descent altitude, stepdowns), answering unable to
    /// a crossing under the path but at or above the stepdown minimum is a sim convention, a continuous stabilised descent
    /// on the path, not AIM 5-4-5.b.5.
    /// </summary>
    private static ApproachDirectCrossings.Refusal? JudgeOnPath(
        AircraftState aircraft,
        FinalCourse final,
        string fixName,
        CifpAltitudeRestriction altitude,
        LatLon fix
    )
    {
        double pathFt = PathAltitudeFt(aircraft, final.Runway, fix, final.Layout);
        bool meets = PathMeets(altitude, pathFt);
        LogOnPath(aircraft, fixName, altitude, pathFt, meets);
        return meets ? null : EstablishedUnable(fixName, final.Procedure);
    }

    /// <summary>
    /// The unable of a crossing inside the FAF, naming the guidance the approach flies: "established on the glideslope" on an
    /// ILS, "on the glidepath" on a GLS, RNAV (GPS) or RNAV (RNP) approach, "on the final approach course" on any other.
    /// </summary>
    internal static ApproachDirectCrossings.Refusal EstablishedUnable(string fixName, CifpApproachProcedure procedure)
    {
        string fixText = PhraseologyVerbalizer.FixDisplayTextUpper(fixName);
        string guidance = procedure.TypeCode switch
        {
            'I' => "glideslope",
            'J' or 'R' or 'H' => "glidepath",
            _ => "final approach course",
        };
        return ApproachDirectCrossings.Refusal.Said($"unable crossing {fixText}, established on the {guidance}");
    }

    /// <summary>
    /// Outside the FAF: the crossing, as judged, replaces a held altitude and, unless the present altitude meets it, is held
    /// until the FAF; a descent below a published minimum at a fix still ahead through the FAF is unable, nothing changed.
    /// </summary>
    private static ApproachDirectCrossings.Refusal? CarryToFaf(
        AircraftState aircraft,
        FinalCourse final,
        string fixName,
        CifpAltitudeRestriction altitude,
        int index
    )
    {
        double? targetFt = TargetFt(altitude, aircraft.Altitude);
        if (
            (targetFt is { } descent)
            && (descent < aircraft.Altitude)
            && (HigherMinimumAhead(final.Procedure, index, descent, leg => IsAheadOnFinal(aircraft, final, leg)) is { } stepdown)
        )
        {
            return MinimumUnable(stepdown.FixName, stepdown.FloorFt);
        }

        ApproachAltitudeHold.Release(aircraft, $"crossing at {fixName}");
        if (targetFt is { } held)
        {
            ApproachAltitudeHold.HoldAssignedAltitude(aircraft, held);
        }

        return null;
    }

    /// <summary>
    /// The altitude a crossing has the aircraft fly to from <paramref name="altitudeFt"/>: an "at" its altitude, any other
    /// its nearer bound when the aircraft is outside it; null when the present altitude already meets it.
    /// </summary>
    private static double? TargetFt(CifpAltitudeRestriction crossing, double altitudeFt) =>
        crossing.Type switch
        {
            CifpAltitudeRestrictionType.At => crossing.Altitude1Ft,
            CifpAltitudeRestrictionType.AtOrBelow => DescentTo(crossing.Altitude1Ft, altitudeFt),
            CifpAltitudeRestrictionType.Between => DescentTo(crossing.Altitude1Ft, altitudeFt)
                ?? ClimbTo(crossing.Altitude2Ft ?? crossing.Altitude1Ft, altitudeFt),
            _ => ClimbTo(crossing.Altitude1Ft, altitudeFt),
        };

    /// <summary>The ceiling when the aircraft is above it, else null.</summary>
    private static double? DescentTo(int ceilingFt, double altitudeFt) => (altitudeFt > ceilingFt) ? ceilingFt : null;

    /// <summary>The floor when the aircraft is below it, else null.</summary>
    private static double? ClimbTo(int floorFt, double altitudeFt) => (altitudeFt < floorFt) ? floorFt : null;

    /// <summary>
    /// The first fix of <paramref name="procedure"/>'s final legs, through the later of the crossing's fix and the FAF, that is
    /// still ahead (<paramref name="isAhead"/>) and publishes a floor above <paramref name="targetFt"/>, with that floor; null
    /// when none does. A descent to the crossing must not take the aircraft under it (AIM 5-4-5.b.1).
    /// </summary>
    internal static (string FixName, int FloorFt)? HigherMinimumAhead(
        CifpApproachProcedure procedure,
        int crossingIndex,
        double targetFt,
        Func<CifpLeg, bool> isAhead
    )
    {
        int through = Math.Max(crossingIndex, FafIndex(procedure) ?? crossingIndex);
        for (int i = 0; i <= through; i++)
        {
            CifpLeg leg = procedure.CommonLegs[i];
            if ((ApproachDirectCrossings.PublishedFloorFt(leg.Altitude) is { } floor) && (floor > targetFt) && isAhead(leg))
            {
                return (leg.FixIdentifier, floor);
            }
        }

        return null;
    }

    /// <summary>The unable of a crossing below a published minimum, in the words <see cref="ApproachDirectCrossings.Judge"/> gives.</summary>
    private static ApproachDirectCrossings.Refusal MinimumUnable(string fixName, int floorFt)
    {
        string fix = PhraseologyVerbalizer.FixDisplayTextUpper(fixName);
        string floor = string.Create(CultureInfo.InvariantCulture, $"{floorFt:N0}");
        return ApproachDirectCrossings.Refusal.Said($"unable, the minimum altitude at {fix} is {floor}");
    }

    private static bool IsAheadOnFinal(AircraftState aircraft, FinalCourse final, CifpLeg leg) =>
        (PositionOf(leg) is { } fix) && IsAhead(aircraft, final, fix);

    private static bool IsAhead(AircraftState aircraft, FinalCourse final, LatLon fix) =>
        new TrueHeading(GeoMath.BearingTo(aircraft.Position, fix)).AbsAngleTo(final.Clearance.FinalApproachCourse) <= AheadMaxDeg;

    private static bool IsPastFaf(CifpApproachProcedure procedure, int index) => (FafIndex(procedure) is { } faf) && (index > faf);

    private static double PathAltitudeFt(AircraftState aircraft, RunwayInfo runway, LatLon fix, AirportGroundLayout? layout)
    {
        double distanceNm = GeoMath.DistanceNm(fix, LandingThreshold.Resolve(runway, layout));
        return GlideSlopeGeometry.AltitudeAtDistance(distanceNm, runway.ElevationFt, AircraftCategorization.Categorize(aircraft.AircraftType));
    }

    /// <summary>The clearance's procedure; a clearance that carries none is looked up again.</summary>
    private static CifpApproachProcedure? ProcedureOf(ApproachClearance clearance) =>
        clearance.Procedure ?? NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId);

    private static int? IndexOnFinal(CifpApproachProcedure procedure, string fixName)
    {
        for (int i = 0; i < procedure.CommonLegs.Count; i++)
        {
            if (procedure.CommonLegs[i].FixIdentifier.Equals(fixName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return null;
    }

    private static int? FafIndex(CifpApproachProcedure procedure)
    {
        for (int i = 0; i < procedure.CommonLegs.Count; i++)
        {
            if (procedure.CommonLegs[i].FixRole == CifpFixRole.FAF)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>The position of <paramref name="procedure"/>'s final approach fix; null when it codes none or its fix does not resolve.</summary>
    internal static LatLon? FafPosition(CifpApproachProcedure procedure) =>
        (FafIndex(procedure) is { } faf) ? PositionOf(procedure.CommonLegs[faf]) : null;

    private static LatLon? PositionOf(CifpLeg leg) =>
        (leg.ResolveFixPosition(NavigationDatabase.Instance) is { } position) ? new LatLon(position.Lat, position.Lon) : null;

    private static void LogOnPath(AircraftState aircraft, string fixName, CifpAltitudeRestriction altitude, double pathFt, bool meets) =>
        Log.ApproachFinalCrossingsCrossingAgainstThePath(
            aircraft.Callsign,
            fixName,
            altitude.Type,
            altitude.Altitude1Ft,
            pathFt,
            meets ? "met" : "unable"
        );
}

internal static partial class ApproachFinalCrossingsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "[ApproachFinalCrossings] {Callsign}: crossing speed {Speed} not applied: {Reason}")]
    internal static partial void ApproachFinalCrossingsCrossingSpeedNotApplied(this ILogger logger, string callsign, int speed, string? reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ApproachFinalCrossings] {Callsign}: crossing {Fix} {Type} {Altitude} against the path {Path:F0}: {Verdict}"
    )]
    internal static partial void ApproachFinalCrossingsCrossingAgainstThePath(
        this ILogger logger,
        string callsign,
        string fix,
        CifpAltitudeRestrictionType type,
        int altitude,
        double path,
        string verdict
    );
}
