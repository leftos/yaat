using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases;

/// <summary>
/// Where an aircraft was going when a manoeuvre took it off its route, and the way back to it from where it is now: the next
/// fix ahead on the route it had, else the heading it was told to fly, else its destination, else the course it was on.
/// </summary>
public sealed class InterruptedCourse
{
    private int _passedFixes;

    /// <summary>Where the aircraft left its route: the start of the leg to the first fix.</summary>
    public required LatLon From { get; init; }

    /// <summary>The route it had, its own copy.</summary>
    public required IReadOnlyList<NavigationTarget> Route { get; init; }

    /// <summary>Its destination as a fix; null with none or one of unknown position.</summary>
    public required NavigationTarget? Destination { get; init; }

    /// <summary>The ground track of <see cref="Heading"/>, else the track it was on.</summary>
    public required double CourseTrueDeg { get; init; }

    /// <summary>The heading the controller gave, as a vector or in the takeoff clearance, if any.</summary>
    public required MagneticHeading? Heading { get; init; }

    /// <summary>The direction of a turn still under way.</summary>
    public required TurnDirection? Turn { get; init; }

    /// <summary>
    /// How many fixes of <see cref="Route"/>, and the destination after them, are behind. It only grows: on a leg that doubles
    /// back, a fix once passed would otherwise read as ahead again.
    /// </summary>
    public required int PassedFixes
    {
        get => _passedFixes;
        init => _passedFixes = value;
    }

    public static InterruptedCourse Of(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;
        MagneticHeading? heading = HeadingGiven(aircraft);
        double driftDeg = aircraft.TrueHeading.SignedAngleTo(aircraft.TrueTrack);
        TrueHeading course = (heading is { } given) ? given.ToTrue(aircraft.Declination) + driftDeg : aircraft.TrueTrack;
        var interrupted = new InterruptedCourse
        {
            From = aircraft.Position,
            Route = [.. targets.NavigationRoute.Select(Copy)],
            Destination = DestinationOf(aircraft),
            CourseTrueDeg = course.Degrees,
            Heading = heading,
            Turn = targets.PreferredTurnDirection,
            PassedFixes = 0,
        };
        interrupted.Advance(aircraft);
        return interrupted;
    }

    /// <summary>
    /// Counts the fixes the aircraft has passed: abeam along the leg into the fix, or within the distance the navigator
    /// sequences a fix at. A fix ahead counts as ahead however near it is.
    /// </summary>
    public void Advance(AircraftState aircraft)
    {
        while ((NextFix is { } fix) && IsPassed(aircraft.Position, fix.Position))
        {
            _passedFixes++;
        }
    }

    /// <summary>The true course back from where the aircraft is.</summary>
    public double CourseBackDeg(AircraftState aircraft) => (NextFix is { } fix) ? GeoMath.BearingTo(aircraft.Position, fix.Position) : CourseTrueDeg;

    /// <summary>Whether the way back is the heading itself, flown as a heading and not as a track.</summary>
    public bool GoesBackToHeading => (Heading is not null) && (NextFix is null);

    /// <summary>Puts the aircraft back on its way from where it is, past the fixes it has passed.</summary>
    /// <param name="ctx">The phase context of the aircraft.</param>
    /// <param name="overshootDeg">How far past the heading the manoeuvre can have taken the aircraft.</param>
    public void Resume(PhaseContext ctx, double overshootDeg)
    {
        ControlTargets targets = ctx.Targets;
        targets.NavigationRoute.Clear();
        targets.PreferredTurnDirection = null;
        targets.NavigationRoute.AddRange(Route.Skip(_passedFixes).Select(Copy));
        PassSkippedFixes(ctx.Aircraft);
        if (targets.NavigationRoute.Count > 0)
        {
            return;
        }

        if (Heading is { } given)
        {
            TrueHeading heading = given.ToTrue(ctx.Aircraft.Declination);
            targets.TargetTrueHeading = heading;
            targets.PreferredTurnDirection = TurnStillToFly(ctx.Aircraft.TrueHeading.SignedAngleTo(heading), overshootDeg);
        }
        else if (NextFix is { } destination)
        {
            targets.NavigationRoute.Add(Copy(destination));
        }
        else
        {
            double correction = FlightPhysics.WindCorrectionAngleDeg(ctx.Aircraft, ctx.Weather, CourseTrueDeg, ctx.ScenarioElapsedSeconds);
            targets.TargetTrueHeading = new TrueHeading(CourseTrueDeg + correction);
        }
    }

    /// <summary>The route is given up for good: the speeds its crossings replaced come back, as when a vector ends a route.</summary>
    public void Abandon(AircraftState aircraft) =>
        NavigationCommandHandler.ApplyTakenSpeedReverts(aircraft, NavigationCommandHandler.TakePendingSpeedReverts(Route));

    /// <summary>The next fix of the route, else the destination when no heading was given; null with neither ahead.</summary>
    private NavigationTarget? NextFix =>
        (_passedFixes < Route.Count) ? Route[_passedFixes]
        : ((_passedFixes == Route.Count) && (Heading is null)) ? Destination
        : null;

    private bool IsPassed(LatLon position, LatLon fix)
    {
        LatLon legStart = (_passedFixes == 0) ? From : Route[_passedFixes - 1].Position;
        var leg = new TrueHeading(GeoMath.BearingTo(legStart, fix));
        return (GeoMath.DistanceNm(position, fix) < FlightPhysics.NavArrivalNm) || (GeoMath.AlongTrackDistanceNm(position, fix, leg) >= 0.0);
    }

    /// <summary>
    /// The heading the controller gave: an assigned one, or with no route the one of the takeoff clearance, which stands only
    /// as the target heading, in the climb and after it, and after an earlier manoeuvre that went back to it. So does the heading
    /// held since a pass lost its traffic, while it is still the one flown.
    /// </summary>
    private static MagneticHeading? HeadingGiven(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;
        if ((targets.AssignedMagneticHeading is not null) || (targets.NavigationRoute.Count > 0))
        {
            return targets.AssignedMagneticHeading;
        }

        return (targets.TargetTrueHeading is { } flown) && (aircraft.Phases?.Phases.Exists(phase => StandsOnHeading(phase, flown)) ?? false)
            ? flown.ToMagnetic(aircraft.Declination)
            : null;
    }

    private static bool StandsOnHeading(Phase phase, TrueHeading flown) =>
        phase switch
        {
            InitialClimbPhase climb => climb.Departure is FlyHeadingDeparture or RelativeTurnDeparture or RunwayHeadingDeparture,
            TrafficSidePassPhase pass => (pass.Interrupted.Heading is not null) || (pass.HeldHeadingDeg == flown.Degrees),
            _ => false,
        };

    /// <summary>A direct to a passed fix is finished, and its speed reverts apply.</summary>
    private void PassSkippedFixes(AircraftState aircraft)
    {
        List<NavigationTarget> skipped = [.. Route.Take(_passedFixes)];
        foreach (NavigationTarget fix in skipped)
        {
            aircraft.Targets.RecordSequencedFix(fix);
            aircraft.Queue.MarkReachedFix(fix.Name, aircraft.Targets.NavigationRoute.Select(t => t.Name));
        }

        NavigationCommandHandler.ApplyTakenSpeedReverts(aircraft, NavigationCommandHandler.TakePendingSpeedReverts(skipped));
    }

    /// <summary>
    /// The direction of the turn still under way at the start, unless the manoeuvre took the aircraft past the heading: the
    /// old direction would then take it round almost a full circle.
    /// </summary>
    private TurnDirection? TurnStillToFly(double shortestTurnDeg, double overshootDeg)
    {
        bool shortestIsRight = shortestTurnDeg >= 0.0;
        bool overshot = (shortestIsRight != (Turn == TurnDirection.Right)) && (Math.Abs(shortestTurnDeg) <= overshootDeg);
        return overshot ? null : Turn;
    }

    /// <summary>The cleared destination, else the filed one, as a plain fix: a VFR aircraft has no clearance limit to hold at.</summary>
    private static NavigationTarget? DestinationOf(AircraftState aircraft)
    {
        string? destination = string.IsNullOrEmpty(aircraft.ClearedDestination) ? aircraft.FlightPlan.Destination : aircraft.ClearedDestination;
        if (string.IsNullOrWhiteSpace(destination) || (NavigationDatabase.Instance.GetAirportPosition(destination) is not { } position))
        {
            return null;
        }

        return new NavigationTarget { Name = destination, Position = new LatLon(position.Lat, position.Lon) };
    }

    private static NavigationTarget Copy(NavigationTarget target) => NavigationTarget.FromSnapshot(target.ToSnapshot());
}
