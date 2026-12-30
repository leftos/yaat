using Yaat.Sim.Data.Airspace;

namespace Yaat.Sim.Training;

/// <summary>
/// The radar minimum an IFR pair is scored against by who works it (7110.65 §5-5-4): 5 NM for a pair a center student works,
/// 3 NM for every other. Remembers which aircraft came from an approach control, because two of them may still be growing
/// from 3 NM to 5 NM.
/// </summary>
internal sealed class IfrSeparationMinima
{
    public const double TerminalHorizontalNm = 3.0;
    public const double EnRouteHorizontalNm = 5.0;
    public const double VerticalFt = 1000.0;

    // How far ahead the projection looks to tell what the distance does at this moment: two aircraft that close and pass within
    // the 30-second lookahead are farther apart at its end without growing now.
    private const double MomentSeconds = 1.0;

    // Projecting two aircraft that hold their distance changes it by rounding alone; less than this in one moment is not closing.
    private const double ClosureNoiseNm = 0.0001;

    // The least gain by the 30-second lookahead that counts as "constantly increasing" (7110.65 §5-5-4). The order gives no rate:
    // the figure, about 6 knots of opening speed, is a judgement.
    private const double GrowthNm = 0.05;

    public static readonly SoloTrainingEvaluator.SeparationRequirement Terminal = Requirement(
        TerminalHorizontalNm,
        "Maintain at least 3 NM radar separation or 1,000 ft vertical separation between IFR aircraft."
    );

    public static readonly SoloTrainingEvaluator.SeparationRequirement EnRoute = Requirement(
        EnRouteHorizontalNm,
        "Maintain at least 5 NM radar separation or 1,000 ft vertical separation between IFR aircraft."
    );

    private readonly HashSet<string> _fromApproach = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ownedByCenter = new(StringComparer.OrdinalIgnoreCase);

    public void Reset()
    {
        _fromApproach.Clear();
        _ownedByCenter.Clear();
    }

    /// <summary>
    /// Whether the aircraft is given IFR separation. VFR-on-top is an IFR flight (AIM §4-4-8) but is never provided IFR
    /// separation (7110.65 §7-3-1 NOTE 2), so it is a VFR party for every minimum.
    /// </summary>
    public static bool IsSeparatedAsIfr(AircraftState aircraft) => (!aircraft.FlightPlan.IsVfr) && (!aircraft.FlightPlan.Altitude.IsVfrOnTop);

    /// <summary>
    /// Whether a center student's 5 NM applies: both aircraft are IFR and at least one is not owned by a STARS position. Two
    /// aircraft an approach control owns keep its 3 NM, also for a center student who works that position too.
    /// </summary>
    public static bool IsCenterWorked(AircraftState a, AircraftState b, SoloTrainingServiceContext context) =>
        (IsCenterStudent(context)) && (IsSeparatedAsIfr(a)) && (IsSeparatedAsIfr(b)) && ((!IsOwnedByApproach(a)) || (!IsOwnedByApproach(b)));

    /// <summary>
    /// Records who owns each track. An aircraft comes from an approach control when a STARS position owned it before any ERAM
    /// position did: an arrival the center hands down does not, nor does an overflight no approach control worked.
    /// </summary>
    public void ObserveOwners(List<AircraftState> aircraft)
    {
        foreach (AircraftState ac in aircraft)
        {
            if (ac.Track.Owner?.OwnerType == TrackOwnerType.Eram)
            {
                _ownedByCenter.Add(ac.Callsign);
            }
            else if ((IsOwnedByApproach(ac)) && (!_ownedByCenter.Contains(ac.Callsign)))
            {
                _fromApproach.Add(ac.Callsign);
            }
        }
    }

    /// <summary>
    /// Ends the memory of each aircraft that has grown clear of the traffic it shares 5 NM with. One its approach control still
    /// owns is kept, because its handover is yet to come.
    /// </summary>
    public void ForgetCleared(List<AircraftState> airborne, SoloTrainingServiceContext context)
    {
        if ((_fromApproach.Count == 0) || (!IsCenterStudent(context)))
        {
            return;
        }

        foreach (AircraftState aircraft in airborne)
        {
            if (
                (_fromApproach.Contains(aircraft.Callsign))
                && ((!IsOwnedByApproach(aircraft)) || (_ownedByCenter.Contains(aircraft.Callsign)))
                && (IsClearOfCenterWorkedTraffic(aircraft, airborne, context))
            )
            {
                _fromApproach.Remove(aircraft.Callsign);
            }
        }
    }

    /// <summary>
    /// Whether a center-worked pair is excused from 5 NM: both aircraft came from an approach control, they are at least 3 NM
    /// apart, and the distance is growing (7110.65 §5-5-4, "3 miles increasing to 5 miles or greater").
    /// </summary>
    public bool IsSparedHandover(AircraftState a, AircraftState b)
    {
        if ((!_fromApproach.Contains(a.Callsign)) || (!_fromApproach.Contains(b.Callsign)))
        {
            return false;
        }

        double nowNm = HorizontalNm(a, b, lookaheadSeconds: 0.0);
        return (nowNm >= TerminalHorizontalNm)
            && (HorizontalNm(a, b, MomentSeconds) > nowNm)
            && (HorizontalNm(a, b, SoloTrainingEvaluator.WarningLookaheadSeconds) >= nowNm + GrowthNm);
    }

    /// <summary>Whether the distance between the two shrinks at this moment.</summary>
    public static bool IsClosing(AircraftState a, AircraftState b) =>
        HorizontalNm(a, b, MomentSeconds) < HorizontalNm(a, b, lookaheadSeconds: 0.0) - ClosureNoiseNm;

    private static bool IsCenterStudent(SoloTrainingServiceContext context) => context.InitialContactEligibility.StudentPositionType is "CTR";

    private static bool IsOwnedByApproach(AircraftState aircraft) => aircraft.Track.Owner?.OwnerType == TrackOwnerType.Stars;

    // Vertical spacing never clears two aircraft from approach of each other inside 5 NM: a departure passing below levels off or
    // climbs into the other's altitude while the two still grow apart. Other traffic is never spared with this one, so it keeps
    // the memory only while the pair would raise something.
    private bool IsClearOfCenterWorkedTraffic(AircraftState aircraft, List<AircraftState> airborne, SoloTrainingServiceContext context) =>
        !airborne.Any(other =>
            (!ReferenceEquals(other, aircraft))
            && (IsCenterWorked(aircraft, other, context))
            && (
                ((_fromApproach.Contains(other.Callsign)) && (HorizontalNm(aircraft, other, lookaheadSeconds: 0.0) < EnRouteHorizontalNm))
                || (SoloTrainingEvaluator.RaisesUnderCenter(aircraft, other))
            )
        );

    private static double HorizontalNm(AircraftState a, AircraftState b, double lookaheadSeconds) =>
        SoloTrainingEvaluator.ComputeSeparation(a, b, lookaheadSeconds).HorizontalNm;

    private static SoloTrainingEvaluator.SeparationRequirement Requirement(double horizontalNm, string coachingText) =>
        new("IFR radar separation", SoloTrainingEventCategory.Separation, "7110.65 §5-5-4, §5-5-5, §4-5-1", horizontalNm, VerticalFt, coachingText);
}

/// <summary>A pair's requirement now and at the two lookaheads; it differs where the pair enters or leaves airspace.</summary>
internal readonly record struct PairRequirements(
    SoloTrainingEvaluator.SeparationRequirement? Now,
    SoloTrainingEvaluator.SeparationRequirement? AtWarning,
    SoloTrainingEvaluator.SeparationRequirement? AtCoach
)
{
    public static PairRequirements EnRoute =>
        new(IfrSeparationMinima.EnRoute, IfrSeparationMinima.EnRoute, IfrSeparationMinima.EnRoute) { WarnsOnlyWhileClosing = true };

    // Center traffic is legal, and common, at exactly 1,000 ft or a steady 5 NM and a little: neither is a risk by itself.
    private bool WarnsOnlyWhileClosing { get; init; }

    /// <summary>Whether the present spacing is close enough to the minimum to warn about, the minimum itself being kept.</summary>
    public bool IsWithinWarningMargin(AircraftState a, AircraftState b, double horizontalNm, double verticalFt)
    {
        if ((Now is null) || (horizontalNm >= Now.RequiredHorizontalNm * SoloTrainingEvaluator.WarningMargin))
        {
            return false;
        }

        return WarnsOnlyWhileClosing
            ? (verticalFt < Now.RequiredVerticalFt) && (IfrSeparationMinima.IsClosing(a, b))
            : verticalFt < Now.RequiredVerticalFt * SoloTrainingEvaluator.WarningMargin;
    }

    public static PairRequirements Resolve(AircraftState a, AircraftState b, AirspaceDatabase airspace) =>
        new(
            SoloTrainingEvaluator.ResolveRequirement(a, b, airspace, lookaheadSeconds: 0.0),
            SoloTrainingEvaluator.ResolveRequirement(a, b, airspace, SoloTrainingEvaluator.WarningLookaheadSeconds),
            SoloTrainingEvaluator.ResolveRequirement(a, b, airspace, SoloTrainingEvaluator.CoachLookaheadSeconds)
        );
}
