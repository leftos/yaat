using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>Which way a departure turns first after takeoff.</summary>
internal enum FirstTurn
{
    /// <summary>It cannot be told.</summary>
    Unknown,

    /// <summary>It keeps the runway heading.</summary>
    Straight,

    /// <summary>It turns left.</summary>
    Left,

    /// <summary>It turns right.</summary>
    Right,
}

/// <summary>Whether the projected flight paths of departures off two parallel runways cross, from each one's first turn.</summary>
internal static class DepartureTurn
{
    /// <summary>Heading change below which a departure still flies the runway heading.</summary>
    private const double StraightToleranceDeg = 5;

    /// <summary>
    /// The part of the runway spacing an airborne lead stands off its own extended centreline, toward the other runway, beyond which it
    /// has gone across, whatever it flies now.
    /// </summary>
    private const double AcrossSpacingFraction = 0.25;

    /// <summary>
    /// Whether either departure's first turn is toward the other runway. A turn that cannot be told counts as toward it, so the wake
    /// turbulence interval applies.
    /// </summary>
    /// <param name="lead">The aircraft ahead, on the ground or airborne.</param>
    /// <param name="leadRunway">The runway it departs from, oriented to the end it uses, which may be opposite to the other's.</param>
    /// <param name="departure">The judged departure, on the ground.</param>
    /// <param name="runway">Its runway, oriented to the end in use.</param>
    /// <param name="intended">The clearance about to be given the departure; null to read what it holds.</param>
    public static bool PathsCross(
        AircraftState lead,
        RunwayInfo leadRunway,
        AircraftState departure,
        RunwayInfo runway,
        IntendedDeparture? intended
    ) => LeadTurnsToward(lead, leadRunway, runway) || MayTurnToward(Judged(departure, runway, intended), RightOfNm(leadRunway, runway) > 0);

    /// <summary>
    /// Whether <paramref name="lead"/> may cross toward <paramref name="other"/>. On the ground its instruction decides. Airborne,
    /// anything it flies by that lies that way does: its instruction, its track, its assigned heading or its next fix, and so does
    /// standing across already. With its phases and instruction gone only what is known counts.
    /// </summary>
    private static bool LeadTurnsToward(AircraftState lead, RunwayInfo own, RunwayInfo other)
    {
        double spacingNm = RightOfNm(other, own);
        bool right = spacingNm > 0;
        bool instructionGone = !lead.IsOnGround && (lead.Phases?.CurrentPhase is null) && (InstructionOf(lead.Phases) is null);
        if (!instructionGone && MayTurnToward(Instructed(lead, own), right))
        {
            return true;
        }

        if (lead.IsOnGround)
        {
            return false;
        }

        double offNm = GeoMath.SignedCrossTrackDistanceNm(lead.Position, Threshold(own), own.TrueHeading);
        return HeadingsFlown(lead).Any(heading => MayTurnToward(FromAngle(own.TrueHeading.SignedAngleTo(heading)), right))
            || ((right ? offNm : -offNm) > Math.Abs(spacingNm) * AcrossSpacingFraction);
    }

    /// <summary>The headings an airborne aircraft flies or is about to: its track, its assigned heading and the way to its next fix.</summary>
    private static IEnumerable<TrueHeading> HeadingsFlown(AircraftState aircraft)
    {
        yield return aircraft.TrueTrack;
        if (aircraft.Targets.AssignedMagneticHeading is { } assigned)
        {
            yield return assigned.ToTrue(aircraft.Declination);
        }

        if (aircraft.Targets.NavigationRoute.Find(fix => !fix.IsClearanceLimitDirect) is { } next)
        {
            yield return new TrueHeading(GeoMath.BearingTo(aircraft.Position, next.Position));
        }
    }

    /// <summary>How far (nm) <paramref name="other"/> lies right of <paramref name="own"/> as its heading looks; negative to the left.</summary>
    private static double RightOfNm(RunwayInfo other, RunwayInfo own) =>
        GeoMath.SignedCrossTrackDistanceNm(Threshold(other), Threshold(own), own.TrueHeading);

    private static bool MayTurnToward(FirstTurn turn, bool right) =>
        turn switch
        {
            FirstTurn.Straight => false,
            FirstTurn.Left => !right,
            FirstTurn.Right => right,
            _ => true,
        };

    /// <summary>The first turn of <paramref name="aircraft"/> off <paramref name="runway"/>, from its climb phase or stored clearance.</summary>
    private static FirstTurn Instructed(AircraftState aircraft, RunwayInfo runway) =>
        TurnOf(InstructionOf(aircraft.Phases), PlanOf(aircraft.Phases), aircraft, runway);

    /// <summary>The judged departure's first turn: by the clearance about to be given it, else by what it holds.</summary>
    private static FirstTurn Judged(AircraftState departure, RunwayInfo runway, IntendedDeparture? intended) =>
        intended is null ? Instructed(departure, runway) : TurnOf(intended.Instruction, PlanOf(intended.Route), departure, runway);

    private static FirstTurn TurnOf(DepartureInstruction? instruction, SidPlan? plan, AircraftState aircraft, RunwayInfo runway) =>
        instruction switch
        {
            RunwayHeadingDeparture => FirstTurn.Straight,
            RelativeTurnDeparture turn => From(turn.Direction),
            FlyHeadingDeparture { Direction: { } direction } => From(direction),
            FlyHeadingDeparture fly => TowardHeading(fly.MagneticHeading, aircraft, runway),
            DirectFixDeparture { Direction: { } direction } => From(direction),
            DirectFixDeparture fix => TowardPoint(new LatLon(fix.Lat, fix.Lon), runway),
            ClosedTrafficDeparture closed => From(closed.Direction),
            PatternExitDeparture exit => From(exit.Direction),
            DefaultDeparture => OfDefault(plan, aircraft, runway),
            _ => FirstTurn.Unknown,
        };

    private static DepartureInstruction? InstructionOf(PhaseList? phases) => ClimbOf(phases)?.Departure ?? phases?.DepartureClearance?.Departure;

    private static InitialClimbPhase? ClimbOf(PhaseList? phases) => phases?.Phases.OfType<InitialClimbPhase>().FirstOrDefault();

    /// <summary>With no instruction a VFR departure flies runway heading, an IFR one its SID or filed route.</summary>
    private static FirstTurn OfDefault(SidPlan? plan, AircraftState aircraft, RunwayInfo runway)
    {
        if (aircraft.FlightPlan.IsVfr)
        {
            return FirstTurn.Straight;
        }

        return plan switch
        {
            { HeadingMagnetic: { } heading } => TowardHeading(new MagneticHeading(heading), aircraft, runway),
            { HoldsRunwayHeading: true } => FirstTurn.Straight,
            { HasLegs: false, FirstFix: { } fix } => TowardPoint(fix, runway),
            _ => FirstTurn.Unknown,
        };
    }

    private static SidPlan? PlanOf(DepartureRouteResult? route) =>
        route is null
            ? null
            : new SidPlan(
                route.DepartureHeadingMagnetic,
                route.RvSidHoldRunwayHeading,
                route.ProcedureLegs is not null,
                route.Targets.FirstOrDefault()?.Position
            );

    private static SidPlan? PlanOf(PhaseList? phases)
    {
        if (ClimbOf(phases) is { } climb)
        {
            return new SidPlan(
                climb.SidDepartureHeadingMagnetic,
                climb.RvSidHoldRunwayHeading,
                climb.DepartureProcedureLegs is not null,
                climb.DepartureRoute.FirstOrDefault()?.Position
            );
        }

        return phases?.DepartureClearance is { } clearance
            ? new SidPlan(
                clearance.SidDepartureHeadingMagnetic,
                clearance.RvSidHoldRunwayHeading,
                clearance.DepartureProcedureLegs is not null,
                clearance.DepartureRoute?.FirstOrDefault()?.Position
            )
            : null;
    }

    /// <summary>What an IFR departure flies first, as its clearance resolved the SID and route.</summary>
    /// <param name="HeadingMagnetic">The radar-vectors SID's heading, when it has one.</param>
    /// <param name="HoldsRunwayHeading">A radar-vectors SID flown on runway heading.</param>
    /// <param name="HasLegs">The SID starts with coded legs, whose first turn is not read here.</param>
    /// <param name="FirstFix">The first fix of the route.</param>
    private sealed record SidPlan(double? HeadingMagnetic, bool HoldsRunwayHeading, bool HasLegs, LatLon? FirstFix);

    private static FirstTurn TowardHeading(MagneticHeading heading, AircraftState aircraft, RunwayInfo runway) =>
        FromAngle(runway.TrueHeading.SignedAngleTo(heading.ToTrue(aircraft.Declination)));

    private static FirstTurn TowardPoint(LatLon point, RunwayInfo runway) =>
        FromAngle(
            GeoMath.SignedBearingDifference(runway.TrueHeading.Degrees, GeoMath.BearingTo(new LatLon(runway.EndLatitude, runway.EndLongitude), point))
        );

    private static FirstTurn FromAngle(double signedDeg)
    {
        if (Math.Abs(signedDeg) <= StraightToleranceDeg)
        {
            return FirstTurn.Straight;
        }

        return signedDeg > 0 ? FirstTurn.Right : FirstTurn.Left;
    }

    private static FirstTurn From(TurnDirection direction) => direction == TurnDirection.Left ? FirstTurn.Left : FirstTurn.Right;

    private static FirstTurn From(PatternDirection direction) => direction == PatternDirection.Left ? FirstTurn.Left : FirstTurn.Right;

    private static LatLon Threshold(RunwayInfo runway) => new(runway.ThresholdLatitude, runway.ThresholdLongitude);
}
