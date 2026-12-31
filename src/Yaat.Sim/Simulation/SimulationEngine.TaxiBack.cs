using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>The simulated tower's order to a pilot who gave up his takeoff: off the runway, and back to its beginning.</summary>
public sealed partial class SimulationEngine
{
    /// <summary>How long after his stop a pilot is ready to taxi, seconds.</summary>
    private const double TaxiBackReadySeconds = 30;

    /// <summary>From this groundspeed on a rejected takeoff leaves the brakes too hot for a taxi straight back.</summary>
    private const double HotBrakesKts = 100;

    /// <summary>
    /// Takes every pilot with a rejected takeoff (<see cref="AircraftGroundOps.RejectedTakeoff"/>) at a simulated tower one step further, by
    /// callsign: ordered off the runway he stands on, put on Ground's frequency once clear of it, or, with nobody on Ground, due for another
    /// takeoff clearance once he taxis back. Reads only snapshotted state and records nothing, as <see cref="ProcessDueDepartures"/> does.
    /// </summary>
    private void ProcessTaxiBacks(List<AircraftState> traffic)
    {
        List<AircraftState> gaveUp = traffic.FindAll(ac =>
            (ac.Ground.RejectedTakeoff is not null) && Scenario!.PilotContacts.TowerIsSimulatedAt(PilotContactRoster.SurfaceAirportOf(ac))
        );
        gaveUp.Sort((a, b) => string.CompareOrdinal(a.Callsign, b.Callsign));
        var pass = new TaxiBackPass(traffic, new Lazy<HashSet<int>>(() => [.. ComputeOccupiedHoldShortNodes()]), []);
        foreach (AircraftState ac in gaveUp)
        {
            if ((ac.Ground.Layout ?? ResolveGroundLayout(ac)) is { } layout)
            {
                TakeOneStepFurther(ac, layout, pass);
            }
        }

        ForgetSettledCancelRequests(pass);
    }

    /// <summary>What one second's pass over the pilots who gave up a takeoff shares.</summary>
    /// <param name="Traffic">Every aircraft.</param>
    /// <param name="OccupiedBars">The holding positions taken, those of the exits ordered in this pass included.</param>
    /// <param name="AskedToCancel">The pilots and the aircraft in their way whose clearance the student is to cancel.</param>
    private sealed record TaxiBackPass(
        List<AircraftState> Traffic,
        Lazy<HashSet<int>> OccupiedBars,
        HashSet<(string Pilot, string Other)> AskedToCancel
    );

    private void TakeOneStepFurther(AircraftState ac, AirportGroundLayout layout, TaxiBackPass pass)
    {
        if (RunwayStoodOnAfterReject(ac, layout) is { } runway)
        {
            OrderOffTheRunway(new PilotOnRunway(ac, runway, layout), pass);
        }
        else if (RunwayTaxiedOffAfterReject(ac, layout) is { } left)
        {
            WatchTheWayOff(new PilotOnRunway(ac, left, layout), pass);
        }
        else if (GroundAnswering(ac) is { } ground)
        {
            ChangeToGround(ac, layout, ground);
        }
        else if ((ac.Phases?.CurrentPhase is TaxiingPhase) && (ac.Ground.AssignedTaxiRoute is { } route))
        {
            AwaitAnotherClearance(ac, layout, route);
        }
    }

    /// <summary>A pilot who gave up his takeoff on <paramref name="Runway"/> and is still on it, standing where he stopped or taxiing off.</summary>
    private readonly record struct PilotOnRunway(AircraftState Aircraft, RunwayInfo Runway, AirportGroundLayout Layout);

    /// <summary>The runway he gave up his takeoff on when he still stands on its pavement; null once he has been moved, or overran it.</summary>
    private static RunwayInfo? RunwayStoodOnAfterReject(AircraftState ac, AirportGroundLayout layout) =>
        (ac.Phases?.CurrentPhase is HoldingInPositionPhase)
        && GroundWaitChain.StandsStill(ac)
        && (NavigationDatabase.Instance.GetRunway(layout.AirportId, ac.Ground.RejectedTakeoff!.Runway) is { } runway)
        && RunwayOccupancy.IsOnPavement(ac, runway)
            ? runway
            : null;

    /// <summary>The runway he gave up his takeoff on while he taxies off it with any part still over it; null before and after.</summary>
    private static RunwayInfo? RunwayTaxiedOffAfterReject(AircraftState ac, AirportGroundLayout layout) =>
        (ac.Phases?.CurrentPhase is RunwayExitPhase)
        && (NavigationDatabase.Instance.GetRunway(layout.AirportId, ac.Ground.RejectedTakeoff!.Runway) is { } runway)
        && IsOnOrOver(ac, runway, layout)
            ? runway
            : null;

    private void OrderOffTheRunway(PilotOnRunway pilot, TaxiBackPass pass)
    {
        AircraftState ac = pilot.Aircraft;
        bool toGround = GroundAnswering(ac) is not null;
        string? reason = ReasonNotReady(ac.Ground.RejectedTakeoff!);
        TaxiBackPlan? plan = reason is null ? PlanPastStandingAircraft(pilot, pass) : null;
        reason ??= ReasonAgainst(plan, toGround) ?? InTheWay(pilot, plan!, pass);
        if (reason is not null)
        {
            LogSimulatedTowerWait(ac.Callsign, reason);
            return;
        }

        _simulatedTowerWaitReasons.Remove(ac.Callsign);
        StartTheExit(pilot, plan!, toGround);
        // The next pilot ordered off in this second must not be sent to the same bar.
        pass.OccupiedBars.Value.Add(plan!.ExitPath[^1].Id);
        string then = toGround ? "contact ground" : $"back to runway {pilot.Runway.Designator}";
        EmitTerminal("System", ac.Callsign, $"[Sim tower] Taxi off at {plan.Exit.Taxiway}, {then}");
    }

    /// <summary>
    /// The plan by the first exit nobody stands on the way off at; null when none is left. One that stands there may itself wait for the runway to be
    /// free, while one that moves there will be gone.
    /// </summary>
    private static TaxiBackPlan? PlanPastStandingAircraft(PilotOnRunway pilot, TaxiBackPass pass)
    {
        var passedBy = new HashSet<int>(pass.OccupiedBars.Value);
        while (TaxiBackPlanner.Plan(pilot.Aircraft, pilot.Layout, passedBy) is { } plan)
        {
            List<LatLon> wayOff = WayOffFor(pilot, plan);
            if (!pass.Traffic.Exists(other => IsInTheWayOff(pilot, wayOff, other) && GroundWaitChain.StandsStill(other)))
            {
                return plan;
            }

            if (!passedBy.Add(plan.ExitPath[^1].Id))
            {
                return null;
            }
        }

        return null;
    }

    private string? ReasonNotReady(RejectedTakeoffRecord record)
    {
        if (record.PeakGroundSpeedKts >= HotBrakesKts)
        {
            return "brakes";
        }

        return Scenario!.ElapsedSeconds - record.StoppedAtSeconds < TaxiBackReadySeconds ? "not ready to taxi yet" : null;
    }

    /// <summary>Why the plan cannot be ordered; Ground, where it is worked, clears the crossings on the way back itself.</summary>
    private static string? ReasonAgainst(TaxiBackPlan? plan, bool toGround)
    {
        if (plan is null)
        {
            return "no way off and back";
        }

        return !toGround && plan.Route.HoldShortPoints.Exists(bar => bar.Reason == HoldShortReason.RunwayCrossing)
            ? "crossing on the way back"
            : null;
    }

    /// <summary>
    /// Has him leave by the planned exit and, with nobody on Ground, taxi on by the planned route. It is no taxi clearance to his runway: one
    /// given on the runway ends at the bar of the exit he leaves by, where he would be cleared for takeoff again.
    /// </summary>
    private void StartTheExit(PilotOnRunway pilot, TaxiBackPlan plan, bool toGround)
    {
        var phases = new PhaseList { AssignedRunway = pilot.Runway, RequestedExit = plan.Exit };
        if (!toGround)
        {
            phases.TaxiRoute = plan.Route;
            phases.StoredTaxiDestinationRunway = pilot.Runway.Designator;
        }

        phases.Add(new RunwayExitPhase());
        pilot.Aircraft.Phases = phases;
        phases.Start(BuildPhaseContext(pilot.Aircraft, 0.0));
    }

    /// <summary>
    /// Who is on the runway between him and the exit, moves on the way off, or is cleared onto the runway there (<see cref="WaitsForCleared"/>);
    /// null when nobody is. A lander on final is no reason.
    /// </summary>
    private string? InTheWay(PilotOnRunway pilot, TaxiBackPlan plan, TaxiBackPass pass)
    {
        List<LatLon> wayOff = WayOffFor(pilot, plan);
        LatLon exitEnd = FarEndOf(pilot, plan.ExitPath);
        // Looked for first, whoever else is in the way, since the student is asked about each.
        AircraftState? cleared = WaitsForCleared(pilot, exitEnd, pass);
        foreach (AircraftState other in pass.Traffic)
        {
            if (IsOnTheRunwayBefore(pilot, exitEnd, other))
            {
                return $"{other.Callsign} on the runway before {plan.Exit.Taxiway}";
            }

            if (IsInTheWayOff(pilot, wayOff, other))
            {
                return $"{other.Callsign} on the way off at {plan.Exit.Taxiway}";
            }
        }

        return cleared is null ? null : $"{cleared.Callsign} cleared onto the runway before {plan.Exit.Taxiway}";
    }

    /// <summary>
    /// The end of an exit that lies farther down the runway: where he turns off, or, on an exit that leads onward, the bar he leaves by. An
    /// aircraft that crosses at that bar meets him on his way off.
    /// </summary>
    private static LatLon FarEndOf(PilotOnRunway pilot, IReadOnlyList<GroundNode> exitPath)
    {
        LatLon turnOff = exitPath[0].Position;
        LatLon bar = exitPath[^1].Position;
        return GateTraffic.AlongFt(bar, pilot.Runway) > GateTraffic.AlongFt(turnOff, pilot.Runway) ? bar : turnOff;
    }

    /// <summary>On the runway between him and <paramref name="exitEnd"/>, or past its bar on the way across it there.</summary>
    private static bool IsOnTheRunwayBefore(PilotOnRunway pilot, LatLon exitEnd, AircraftState other) =>
        !ReferenceEquals(other, pilot.Aircraft) && other.IsOnGround && IsAheadUpTo(pilot, exitEnd, other, other.Position) && HasEntered(other, pilot);

    private static bool HasEntered(AircraftState other, PilotOnRunway pilot) =>
        IsOnOrOver(other, pilot.Runway, pilot.Layout) || ClearedRunwayEntry.IsCrossing(other, pilot.Runway, pilot.Layout);

    private static bool IsInTheWayOff(PilotOnRunway pilot, List<LatLon> wayOff, AircraftState other) =>
        !ReferenceEquals(other, pilot.Aircraft) && other.IsOnGround && IsBodyOn(wayOff, other);

    private static List<LatLon> WayOffFor(PilotOnRunway pilot, TaxiBackPlan plan) =>
        WayOff(plan, AircraftFootprint.FromType(pilot.Aircraft.AircraftType).LengthFt);

    /// <summary>
    /// Whether <paramref name="other"/>, were it at <paramref name="at"/>, is ahead of him and its tail not yet past <paramref name="exitEnd"/>.
    /// </summary>
    private static bool IsAheadUpTo(PilotOnRunway pilot, LatLon exitEnd, AircraftState other, LatLon at)
    {
        double otherFt = GateTraffic.AlongFt(at, pilot.Runway);
        double halfLengthFt = AircraftFootprint.FromType(other.AircraftType).LengthFt / 2;
        return (otherFt > GateTraffic.AlongFt(pilot.Aircraft.Position, pilot.Runway))
            && (otherFt - halfLengthFt <= GateTraffic.AlongFt(exitEnd, pilot.Runway));
    }

    /// <summary>
    /// Whether an aircraft on the ground uses the runway (<see cref="RunwayOccupancy.Classify"/>) or has any part over its pavement, which a
    /// moving leaver may have without using it.
    /// </summary>
    private static bool IsOnOrOver(AircraftState other, RunwayInfo runway, AirportGroundLayout layout) =>
        (RunwayOccupancy.Classify(other, runway, layout) is not null)
        || RunwayOccupancy.AnyPartOverStrictPavement(
            AircraftBody.Of(other.AircraftType),
            AircraftBody.AllParts,
            (other.Position, other.TrueHeading.Degrees),
            runway
        );

    /// <summary>The exit from the centreline to its bar, and on by the way back for <paramref name="beyondFt"/>.</summary>
    private static List<LatLon> WayOff(TaxiBackPlan plan, double beyondFt)
    {
        List<LatLon> points = [.. plan.ExitPath.Select(node => node.Position)];
        double leftFt = beyondFt;
        foreach (TaxiRouteSegment segment in plan.Route.Segments)
        {
            if (leftFt <= 0)
            {
                break;
            }

            LatLon from = points[^1];
            LatLon to = segment.Edge.ToNode.Position;
            double segmentFt = GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
            points.Add(
                segmentFt <= leftFt ? to : GeoMath.ProjectPoint(from, new TrueHeading(GeoMath.BearingTo(from, to)), leftFt / GeoMath.FeetPerNm)
            );
            leftFt -= segmentFt;
        }

        return points;
    }

    /// <summary>Whether the fuselage, wing or tailplane of <paramref name="other"/> lies across or along <paramref name="way"/>.</summary>
    private static bool IsBodyOn(List<LatLon> way, AircraftState other)
    {
        var frame = new GroundOutlineFrame(way[0]);
        var size = GroundOutlineSize.Of(AircraftFootprint.FromType(other.AircraftType), towedNoseFirst: false);
        var body = GroundOutline.At(frame.ToLocal(other.Position), other.TrueHeading.Degrees, size);
        for (int i = 1; i < way.Count; i++)
        {
            var line = new OutlineSegment(frame.ToLocal(way[i - 1]), frame.ToLocal(way[i]));
            if (GroundOutline.Clearance(body, new GroundOutline(line, line, line)) <= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Who answers for Ground where he is; null for nobody.</summary>
    private PilotAnsweringPosition? GroundAnswering(AircraftState ac)
    {
        SimScenarioState scenario = Scenario!;
        var eligibility = new InitialContactEligibilityContext(
            scenario.StudentPosition,
            scenario.StudentPositionType,
            scenario.ArtccId,
            scenario.PrimaryAirportId,
            scenario.InitialContactTransfers
        );
        return scenario.PilotContacts.ResolveFor(ac, "GND", PilotContactRoster.SurfaceAirportOf(ac), eligibility, checkEligibility: false);
    }

    /// <summary>
    /// Puts him on Ground's frequency, once, as soon as his exit has ended off the runway, whether he holds there or goes on to a parallel
    /// runway. The stamp of his transfer to the tower ends when the student is Ground, who sends him to the tower again; an AI Ground has no
    /// tower to send him to, so there he counts as transferred now. A departure that was released gets its release back.
    /// </summary>
    private void ChangeToGround(AircraftState ac, AirportGroundLayout layout, PilotAnsweringPosition ground)
    {
        if (ac.Ground.ReleasedToGround || !HasLeftTheRunway(ac, layout))
        {
            return;
        }

        if (IsTheStudent(ground))
        {
            ac.TuneToStudent();
        }
        else
        {
            ac.TunedPosition = ground.Owner;
        }

        ac.Ground.ReleasedToGround = true;
        ac.Ground.LeftStudentFrequencyAtSeconds = ground.Agent == PilotAnsweringAgent.ControllerAi ? Scenario!.ElapsedSeconds : null;
        ac.Ground.ReleasedForDeparture = ac.Ground.ReleasedAtSeconds > 0;
    }

    private static bool HasLeftTheRunway(AircraftState ac, AirportGroundLayout layout) =>
        (ac.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingInPositionPhase or HoldingShortPhase or TaxiingPhase)
        && (NavigationDatabase.Instance.GetRunway(layout.AirportId, ac.Ground.RejectedTakeoff!.Runway) is { } runway)
        && !RunwayOccupancy.IsOnPavement(ac, runway);

    /// <summary>
    /// Once he taxis back by <paramref name="route"/>, his rejected takeoff becomes a refused one, by which the simulated tower clears him at the
    /// bar with what his clearance said; a departure that was released gets its release back.
    /// </summary>
    private void AwaitAnotherClearance(AircraftState ac, AirportGroundLayout layout, TaxiRoute route)
    {
        if (!TaxiBackPlanner.LeadsBack(ac, layout, route))
        {
            return;
        }

        RejectedTakeoffRecord record = ac.Ground.RejectedTakeoff!;
        ac.Ground.RefusedTakeoff = new RefusedTakeoff(Scenario!.ElapsedSeconds, record.Departure, record.AssignedAltitude);
        ac.Ground.RejectedTakeoff = null;
        ac.Ground.ReleasedForDeparture = ac.Ground.ReleasedAtSeconds > 0;
    }
}
