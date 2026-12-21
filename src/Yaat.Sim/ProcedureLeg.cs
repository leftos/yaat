using System.Diagnostics.CodeAnalysis;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// ARINC 424 path terminator preserved at runtime. Fix-bearing legs (IF/TF/DF/CF) carry
/// <see cref="FixName"/> + <see cref="FixPosition"/>; pure heading/course legs (VA/VI/VM/CA)
/// carry only <see cref="CourseMagnetic"/> (plus <see cref="TargetAltitudeFt"/> for the
/// altitude-terminated ones). Course tracking onto a fix and the next-leg intercept
/// relationship are both expressed here so a phase can fly the coded path rather than
/// collapsing every leg to a fix position.
/// </summary>
public enum ProcedureLegType
{
    /// <summary>IF — initial fix; fly direct to the fix.</summary>
    InitialFix,

    /// <summary>TF — track to fix between the previous and this fix.</summary>
    TrackToFix,

    /// <summary>DF — direct to fix from the current position.</summary>
    DirectToFix,

    /// <summary>CF — course to fix: intercept and track the published course onto the fix.</summary>
    CourseToFix,

    /// <summary>VA — fly the heading until reaching the target altitude.</summary>
    HeadingToAltitude,

    /// <summary>CA — fly the ground track (course) until reaching the target altitude.</summary>
    CourseToAltitude,

    /// <summary>VI — fly the heading until intercepting the next leg's course.</summary>
    HeadingToIntercept,

    /// <summary>CI — fly the ground track until intercepting the next leg's course.</summary>
    CourseToIntercept,

    /// <summary>VM / FM — fly the heading/course until a manual termination (ATC vectors).</summary>
    HeadingToManual,

    /// <summary>Pre-expanded RF/AF arc waypoint; fly direct to the position.</summary>
    Arc,

    /// <summary>
    /// CD/FD/FC — track the ground course until reaching <see cref="TerminationDistanceNm"/> from
    /// <see cref="TerminationReferencePosition"/> (a DME navaid for CD/FD, the origin fix for FC).
    /// </summary>
    CourseToDistance,

    /// <summary>VD — fly the raw heading until reaching a DME distance from the reference navaid.</summary>
    HeadingToDistance,

    /// <summary>
    /// CR — track the ground course until crossing the <see cref="TerminationRadialMagnetic"/>
    /// radial from <see cref="TerminationReferencePosition"/>.
    /// </summary>
    CourseToRadial,

    /// <summary>VR — fly the raw heading until crossing a radial from the reference navaid.</summary>
    HeadingToRadial,

    /// <summary>
    /// HA — an obstacle departure's climb in the holding pattern at <see cref="ProcedureLeg.FixName"/>, left on a crossing of the
    /// fix at or above <see cref="ProcedureLeg.TargetAltitudeFt"/> (the exit altitude). <see cref="ProcedureLeg.Turn"/> is the
    /// hold's turn direction, <see cref="ProcedureLeg.CourseMagnetic"/> its published inbound course.
    /// </summary>
    HoldToAltitude,

    /// <summary>
    /// VCOA — an obstacle departure's climb in visual conditions over the airport: an orbit of <see cref="ProcedureLeg.OrbitRadiusNm"/>
    /// that passes over the airport reference point (<see cref="ProcedureLeg.FixPosition"/>; no <see cref="ProcedureLeg.FixName"/>),
    /// turning <see cref="ProcedureLeg.Turn"/>, until at <see cref="ProcedureLeg.TargetAltitudeFt"/>, then the crossing of the field,
    /// on <see cref="ProcedureLeg.CrossingCourseMagnetic"/> within 45 degrees when one is published.
    /// </summary>
    ClimbOverAirport,
}

/// <summary>
/// A single resolved procedure leg flown by <c>DepartureProcedurePhase</c> /
/// <c>ArrivalProcedurePhase</c>. Built from <see cref="CifpLeg"/> by <c>ProcedureLegResolver</c>.
/// </summary>
public sealed class ProcedureLeg
{
    /// <summary>A leg its initializer sets field by field.</summary>
    public ProcedureLeg() { }

    /// <summary>A copy of <paramref name="source"/>, every field of it; an initializer then changes the fields it names.</summary>
    [SetsRequiredMembers]
    internal ProcedureLeg(ProcedureLeg source)
    {
        Type = source.Type;
        FixName = source.FixName;
        FixPosition = source.FixPosition;
        CourseMagnetic = source.CourseMagnetic;
        TargetAltitudeFt = source.TargetAltitudeFt;
        TerminatesOnNextLegIntercept = source.TerminatesOnNextLegIntercept;
        Turn = source.Turn;
        AltitudeRestriction = source.AltitudeRestriction;
        TerminationReferencePosition = source.TerminationReferencePosition;
        TerminationDistanceNm = source.TerminationDistanceNm;
        TerminationRadialMagnetic = source.TerminationRadialMagnetic;
        RadialDeclinationDeg = source.RadialDeclinationDeg;
        SpeedRestriction = source.SpeedRestriction;
        IsFlyOver = source.IsFlyOver;
        OnCourseTurn = source.OnCourseTurn;
        JoinsRouteAhead = source.JoinsRouteAhead;
        HoldInboundTrueDeg = source.HoldInboundTrueDeg;
        HoldLegMinutes = source.HoldLegMinutes;
        OrbitRadiusNm = source.OrbitRadiusNm;
        RemainWithinNm = source.RemainWithinNm;
        CrossingCourseMagnetic = source.CrossingCourseMagnetic;
        AirportId = source.AirportId;
        SpeedLimit = source.SpeedLimit;
        CrossingAtOrAboveFt = source.CrossingAtOrAboveFt;
        UnplannedCrossingHold = source.UnplannedCrossingHold;
        EndsAfterTurn = source.EndsAfterTurn;
    }

    public required ProcedureLegType Type { get; init; }

    /// <summary>Terminating fix name (IF/TF/DF/CF/Arc). Null for VA/VI/VM/CA.</summary>
    public string? FixName { get; init; }

    /// <summary>Terminating fix position. Null for VA/VI/VM/CA.</summary>
    public LatLon? FixPosition { get; init; }

    /// <summary>Published course/heading (magnetic degrees), from <see cref="CifpLeg.OutboundCourse"/>.</summary>
    public double? CourseMagnetic { get; init; }

    /// <summary>Climb/descent target (ft MSL) for VA/CA legs, derived from the altitude restriction.</summary>
    public double? TargetAltitudeFt { get; init; }

    /// <summary>VI/CI: the leg terminates when the next leg's course is intercepted.</summary>
    public bool TerminatesOnNextLegIntercept { get; init; }

    /// <summary>
    /// Coded turn direction (ARINC position 43). Null means shortest turn. On a <see cref="ProcedureLegType.HoldToAltitude"/> leg,
    /// the hold's turn direction ("L" or "R" in the snapshot).
    /// </summary>
    public TurnDirection? Turn { get; init; }

    /// <summary>Crossing altitude restriction at the terminating fix (e.g. CF ≥16000).</summary>
    public CifpAltitudeRestriction? AltitudeRestriction { get; init; }

    /// <summary>
    /// Reference point for a distance/radial termination: the DME navaid (CD/VD/FD/CR/VR) or the
    /// origin fix (FC). Null for all other leg types.
    /// </summary>
    public LatLon? TerminationReferencePosition { get; init; }

    /// <summary>DME/along-track distance (nm) that terminates a CourseToDistance/HeadingToDistance leg.</summary>
    public double? TerminationDistanceNm { get; init; }

    /// <summary>Magnetic radial from the reference navaid that terminates a CourseToRadial/HeadingToRadial leg.</summary>
    public double? TerminationRadialMagnetic { get; init; }

    /// <summary>
    /// The declination <see cref="TerminationRadialMagnetic"/> was charted against — the reference navaid's variation
    /// of record (P/CG RADIAL; AIM 1-1-17b.5(j)(1)), east-positive degrees, as
    /// <see cref="Yaat.Sim.Data.NavigationDatabase.GetPublishedCourseDeclination"/> reports it. Null for every other
    /// leg type, and for a radial leg restored from a pre-V43 snapshot, which recorded neither the navaid nor its
    /// declination: that one converts with the aircraft's live declination, as that snapshot's flight did.
    /// </summary>
    public double? RadialDeclinationDeg { get; init; }

    /// <summary>Crossing speed restriction at the terminating fix.</summary>
    public CifpSpeedRestriction? SpeedRestriction { get; init; }

    /// <summary>Overfly the fix before turning to the next leg.</summary>
    public bool IsFlyOver { get; init; }

    /// <summary>
    /// The turn onto course after an obstacle departure procedure's last leg ("before turning right"); null for a shortest turn,
    /// and on every other leg.
    /// </summary>
    public TurnDirection? OnCourseTurn { get; init; }

    /// <summary>
    /// Set on an obstacle departure procedure's last leg when the procedure ends on course: the hand-over drops the route fixes
    /// already behind the aircraft and joins the route ahead. False on every other leg.
    /// </summary>
    public bool JoinsRouteAhead { get; init; }

    /// <summary>
    /// The inbound course of a <see cref="ProcedureLegType.HoldToAltitude"/> leg's hold in true whole degrees: the published
    /// magnetic inbound course (<see cref="CourseMagnetic"/>) turned true with the declination a published course is read with at
    /// the hold fix. Null on every other leg.
    /// </summary>
    public int? HoldInboundTrueDeg { get; init; }

    /// <summary>
    /// The published leg time in minutes of a <see cref="ProcedureLegType.HoldToAltitude"/> leg's hold; null for the standard by
    /// altitude (AIM 5-3-8.j.4.a), and on every other leg.
    /// </summary>
    public double? HoldLegMinutes { get; init; }

    /// <summary>
    /// The radius in nautical miles of a <see cref="ProcedureLegType.ClimbOverAirport"/> leg's orbit: the radius at the aircraft's
    /// planned climb speed and the standard rate, or the 30-degree-bank rate when that is lower, capped at half the distance from the
    /// airport the VCOA allows (<see cref="RemainWithinNm"/>). Null on every other leg.
    /// </summary>
    public double? OrbitRadiusNm { get; init; }

    /// <summary>
    /// A climb-over-airport leg's distance limit from the airport, NM (7110.65 4-3-2.c.2's remain-within): the VCOA's published
    /// remain-within distance, else 0.869 x the published VCOA visibility; null on any other leg.
    /// </summary>
    public double? RemainWithinNm { get; init; }

    /// <summary>
    /// The magnetic course a <see cref="ProcedureLegType.ClimbOverAirport"/> leg crosses the airport on, from the VCOA's published
    /// crossing direction ("eastbound" 090), null when it publishes none or crosses a fix off the field; on a
    /// <see cref="ProcedureLegType.DirectToFix"/> leg, the course a VCOA crosses its navaid or fix on, which marks the leg as that
    /// crossing (<see cref="Phases.Tower.VcoaClimbSteering.IsVcoaCrossing"/>). Null on every other leg.
    /// </summary>
    public double? CrossingCourseMagnetic { get; init; }

    /// <summary>
    /// The airport a <see cref="ProcedureLegType.ClimbOverAirport"/> leg climbs over, as the obstacle departure request names it: its
    /// runways are where the crossing of the field is judged. Null on every other leg.
    /// </summary>
    public string? AirportId { get; init; }

    /// <summary>
    /// An obstacle departure leg's speed limit and what ends it, which the procedure holds the aircraft to (AIM 5-2-9.h.11); null
    /// on every other leg.
    /// </summary>
    public ProcedureSpeedLimit? SpeedLimit { get; init; }

    /// <summary>
    /// An obstacle departure crossing at this leg's fix: the altitude in feet the procedure crosses it at or above ("cross GLL at
    /// or above the MEA/MCA for the route of flight"), resolved for the filed route; null on every other leg, and where a climb
    /// hold at the fix is flown, which leaves the fix at or above it.
    /// </summary>
    public int? CrossingAtOrAboveFt { get; init; }

    /// <summary>
    /// Set on a <see cref="ProcedureLegType.HoldToAltitude"/> leg the departure inserted in flight at a crossing fix
    /// (<see cref="CrossingAtOrAboveFt"/>) the aircraft reached below the crossing: no hold is published there, so the pilot says so
    /// on entering it and on leaving it. False on every other leg.
    /// </summary>
    public bool UnplannedCrossingHold { get; init; }

    /// <summary>
    /// Set on a SID's direct-to-fix leg with a published turn that directly follows its opening coded legs (YAAT-4008): the
    /// departure procedure flies only the turn onto it, ends the leg once the turn is complete, and hands over with the leg's fix
    /// still the route's first target, which the route then flies with its restrictions. False on every other leg.
    /// </summary>
    public bool EndsAfterTurn { get; init; }

    public ProcedureLegDto ToSnapshot() =>
        new()
        {
            Type = (int)Type,
            FixName = FixName,
            FixPosition = FixPosition,
            CourseMagnetic = CourseMagnetic,
            TargetAltitudeFt = TargetAltitudeFt,
            TerminatesOnNextLegIntercept = TerminatesOnNextLegIntercept,
            Turn = Turn switch
            {
                TurnDirection.Left => "L",
                TurnDirection.Right => "R",
                _ => null,
            },
            AltitudeRestriction = AltitudeRestriction is not null
                ? new AltitudeRestrictionDto
                {
                    Type = (int)AltitudeRestriction.Type,
                    Altitude1 = AltitudeRestriction.Altitude1Ft,
                    Altitude2 = AltitudeRestriction.Altitude2Ft,
                    Source = (int)AltitudeRestriction.Source,
                }
                : null,
            SpeedRestriction = SpeedRestriction is not null
                ? new SpeedRestrictionDto { Type = SpeedRestrictionDto.ToTypeCode(SpeedRestriction.Type), Speed = SpeedRestriction.SpeedKts }
                : null,
            IsFlyOver = IsFlyOver,
            TerminationReferencePosition = TerminationReferencePosition,
            TerminationDistanceNm = TerminationDistanceNm,
            TerminationRadialMagnetic = TerminationRadialMagnetic,
            RadialDeclinationDeg = RadialDeclinationDeg,
            OnCourseTurn = OnCourseTurn switch
            {
                TurnDirection.Left => "L",
                TurnDirection.Right => "R",
                _ => null,
            },
            JoinsRouteAhead = JoinsRouteAhead ? true : null,
            HoldInboundTrueDeg = HoldInboundTrueDeg,
            HoldLegMinutes = HoldLegMinutes,
            OrbitRadiusNm = OrbitRadiusNm,
            RemainWithinNm = RemainWithinNm,
            CrossingCourseMagnetic = CrossingCourseMagnetic,
            AirportId = AirportId,
            SpeedLimit = SpeedLimitDto(SpeedLimit),
            CrossingAtOrAboveFt = CrossingAtOrAboveFt,
            UnplannedCrossingHold = UnplannedCrossingHold ? true : null,
            EndsAfterTurn = EndsAfterTurn ? true : null,
        };

    public static ProcedureLeg FromSnapshot(ProcedureLegDto dto) =>
        new()
        {
            Type = (ProcedureLegType)dto.Type,
            FixName = dto.FixName,
            FixPosition = dto.FixPosition,
            CourseMagnetic = dto.CourseMagnetic,
            TargetAltitudeFt = dto.TargetAltitudeFt,
            TerminatesOnNextLegIntercept = dto.TerminatesOnNextLegIntercept,
            Turn = dto.Turn switch
            {
                "L" => TurnDirection.Left,
                "R" => TurnDirection.Right,
                _ => null,
            },
            AltitudeRestriction = dto.AltitudeRestriction is not null
                ? new CifpAltitudeRestriction(
                    (CifpAltitudeRestrictionType)dto.AltitudeRestriction.Type,
                    dto.AltitudeRestriction.Altitude1,
                    dto.AltitudeRestriction.Altitude2
                )
                {
                    Source = (CifpAltitudeRestrictionSource)dto.AltitudeRestriction.Source,
                }
                : null,
            SpeedRestriction = dto.SpeedRestriction is not null
                ? new CifpSpeedRestriction(dto.SpeedRestriction.Speed, SpeedRestrictionDto.FromTypeCode(dto.SpeedRestriction.Type))
                : null,
            IsFlyOver = dto.IsFlyOver,
            TerminationReferencePosition = dto.TerminationReferencePosition,
            TerminationDistanceNm = dto.TerminationDistanceNm,
            TerminationRadialMagnetic = dto.TerminationRadialMagnetic,
            RadialDeclinationDeg = dto.RadialDeclinationDeg,
            OnCourseTurn = dto.OnCourseTurn switch
            {
                "L" => TurnDirection.Left,
                "R" => TurnDirection.Right,
                _ => null,
            },
            JoinsRouteAhead = dto.JoinsRouteAhead == true,
            HoldInboundTrueDeg = dto.HoldInboundTrueDeg,
            HoldLegMinutes = dto.HoldLegMinutes,
            OrbitRadiusNm = dto.OrbitRadiusNm,
            RemainWithinNm = dto.RemainWithinNm,
            CrossingCourseMagnetic = dto.CrossingCourseMagnetic,
            AirportId = dto.AirportId,
            SpeedLimit = SpeedLimitOf(dto.SpeedLimit),
            CrossingAtOrAboveFt = dto.CrossingAtOrAboveFt,
            UnplannedCrossingHold = dto.UnplannedCrossingHold == true,
            EndsAfterTurn = dto.EndsAfterTurn == true,
        };

    private static ProcedureSpeedLimitDto? SpeedLimitDto(ProcedureSpeedLimit? limit) =>
        (limit is null)
            ? null
            : new ProcedureSpeedLimitDto
            {
                MaxKias = limit.MaxKias,
                End = limit.End.ToString(),
                AltitudeFt = limit.AltitudeFt,
            };

    private static ProcedureSpeedLimit? SpeedLimitOf(ProcedureSpeedLimitDto? dto) =>
        (dto is null) ? null : new ProcedureSpeedLimit(dto.MaxKias, Enum.Parse<ProcedureSpeedLimitEnd>(dto.End), dto.AltitudeFt);
}
