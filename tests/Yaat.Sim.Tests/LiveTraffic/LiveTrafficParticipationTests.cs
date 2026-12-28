using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests.LiveTraffic;

/// <summary>
/// Shadows are first-class runway and ground-conflict participants: obstacles that simulated
/// aircraft yield to (never subjects themselves), occupants for the 3-9-4 / 3-10-5 advisories,
/// traffic on final for 3-9-4.d, same-runway lead aircraft for the solo evaluator, and a landing
/// stamps <see cref="CompletionReason.Landed"/> on the room's primary airport.
/// </summary>
public class LiveTrafficParticipationTests
{
    private static readonly RunwayInfo Runway28R = NavigationDatabase.Instance.GetRunway("OAK", "28R")!;

    public LiveTrafficParticipationTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static LatLon OnRunway(double alongFt) =>
        GeoMath.ProjectPoint(
            new LatLon(Runway28R.ThresholdLatitude, Runway28R.ThresholdLongitude),
            Runway28R.TrueHeading,
            alongFt / GeoMath.FeetPerNm
        );

    private static LatLon OnFinal(double nm) =>
        GeoMath.ProjectPoint(new LatLon(Runway28R.ThresholdLatitude, Runway28R.ThresholdLongitude), Runway28R.TrueHeading.ToReciprocal(), nm);

    private static AircraftState Shadow(string callsign, LatLon pos, double altFt, double gs, double track, double vs, LiveTrafficSource source) =>
        LiveTrafficKinematics.CreateShadow(
            callsign,
            "B738",
            new LiveTrafficSample(0, pos.Lat, pos.Lon, altFt, gs, track, vs, source, 4521),
            new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Departure = "KLAX",
                Destination = "KOAK",
            }
        );

    private static AircraftState Simulated(string callsign, LatLon pos, double heading, double gs, bool onGround, Phase? phase)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = pos,
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = onGround ? Runway28R.ElevationFt : Runway28R.ElevationFt + 1200,
            IndicatedAirspeed = gs,
            IsOnGround = onGround,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Departure = "KOAK",
                Destination = "KLAX",
            },
            Phases = new PhaseList { AssignedRunway = Runway28R },
        };
        if (phase is not null)
        {
            ac.Phases.Add(phase);
            ac.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        }

        return ac;
    }

    // --- ground conflict ---

    [Fact]
    public void GroundConflict_ShadowIsAnObstacle_NeverASubject()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        AircraftState shadow = Shadow("LIVE1", OnRunway(2000), Runway28R.ElevationFt, 15, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        shadow.Position = GeoMath.ProjectPoint(shadow.Position, Runway28R.TrueHeading + 90, 0.2);
        shadow.TrueHeading = Runway28R.TrueHeading;
        LatLon ahead = GeoMath.ProjectPoint(shadow.Position, Runway28R.TrueHeading, 150 / GeoMath.FeetPerNm);
        AircraftState taxiing = Simulated("SIM1", ahead, Runway28R.TrueHeading.Degrees + 180, 10, onGround: true, new TaxiingPhase());

        GroundConflictDetector.ApplySpeedLimits([shadow, taxiing], layout, 0.25);

        Assert.Null(shadow.Ground.SpeedLimit);
        Assert.NotNull(taxiing.Ground.SpeedLimit);
    }

    [Fact]
    public void GroundConflict_CoastingSurfaceShadow_StopsBeingAnObstacle()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        AircraftState shadow = Shadow("LIVE1", OnRunway(2000), Runway28R.ElevationFt, 15, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        shadow.Position = GeoMath.ProjectPoint(shadow.Position, Runway28R.TrueHeading + 90, 0.2);
        shadow.LiveTraffic!.IsCoasting = true;
        shadow.LiveTraffic.DeliverySilenceSeconds =
            (LiveTrafficKinematics.CoastGraceFraction * LiveTrafficKinematics.RemovalAfterSeconds(LiveTrafficSource.Asdex)) + 1;
        LatLon ahead = GeoMath.ProjectPoint(shadow.Position, Runway28R.TrueHeading, 150 / GeoMath.FeetPerNm);
        AircraftState taxiing = Simulated("SIM1", ahead, Runway28R.TrueHeading.Degrees + 180, 10, onGround: true, new TaxiingPhase());

        GroundConflictDetector.ApplySpeedLimits([shadow, taxiing], layout, 0.25);

        Assert.Null(taxiing.Ground.SpeedLimit);
    }

    [Fact]
    public void GroundConflict_ShadowOnTheRunway_HasPriorityOverACrosser()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        Assert.NotNull(layout);
        AircraftState rolling = Shadow("LIVE1", OnRunway(3000), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        LatLon ahead = GeoMath.ProjectPoint(rolling.Position, Runway28R.TrueHeading, 120 / GeoMath.FeetPerNm);
        AircraftState crosser = Simulated("SIM1", ahead, Runway28R.TrueHeading.Degrees + 90, 8, onGround: true, new TaxiingPhase());

        GroundConflictDetector.ApplySpeedLimits([rolling, crosser], layout, 0.25);

        Assert.True(rolling.Ground.ExternalOnRunway);
        Assert.Null(rolling.Ground.SpeedLimit);
        Assert.Equal(0.0, crosser.Ground.SpeedLimit);
    }

    // --- runway safety advisories ---

    private static DispatchContext Ctx(params AircraftState[] all) => TestDispatch.Context(new Random(1), listAircraft: () => all);

    [Fact]
    public void LandingClearance_WarnsForAShadowLinedUpOnTheRunway()
    {
        AircraftState linedUp = Shadow("LIVE1", OnRunway(300), Runway28R.ElevationFt, 0, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, linedUp));

        string warning = Assert.Single(arrival.PendingWarnings);
        Assert.Contains("LIVE1", warning);
        Assert.Contains("3-10-5.e", warning);
        Assert.DoesNotContain("3-10-3.a.1", warning);
    }

    [Fact]
    public void LandingClearance_WarnsForAShadowStillInTheAirOverTheRunway()
    {
        // Over the pavement below threshold-crossing height the shadow has not touched down and is not clear of the
        // runway (P/CG CLEAR OF THE RUNWAY) — for a rotorcraft that descent can last a minute.
        AircraftState flaring = Shadow(
            "LIVE1",
            OnRunway(300),
            Runway28R.ElevationFt + 30,
            130,
            Runway28R.TrueHeading.Degrees,
            -300,
            LiveTrafficSource.Stars
        );
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, flaring));

        Assert.Contains(arrival.PendingWarnings, w => w.Contains("LIVE1", StringComparison.Ordinal));
    }

    [Fact]
    public void LandingClearance_WarnsForALiveDepartureRollingOnTheRunway_WithTheLandmarkWording()
    {
        AircraftState rolling = Shadow("LIVE1", OnRunway(300), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, rolling));

        string warning = Assert.Single(arrival.PendingWarnings);
        Assert.Contains("LIVE1", warning);
        Assert.Contains("3-10-3.a.2", warning);
    }

    private const string CoastingOccupantWarning =
        "live traffic on runway 28R (LIVE1 [coasting])"
        + " — the runway is not clear; withhold the landing/option clearance until it is (7110.65 3-10-3.a, 3-10-5.e, 3-6-3.c)";

    private static AircraftState CoastingOnRunway(string callsign, double alongFt, double gs, double silenceSeconds)
    {
        AircraftState shadow = Shadow(
            callsign,
            OnRunway(alongFt),
            Runway28R.ElevationFt,
            gs,
            Runway28R.TrueHeading.Degrees,
            0,
            LiveTrafficSource.Asdex
        );
        shadow.LiveTraffic!.IsCoasting = true;
        shadow.LiveTraffic.DeliverySilenceSeconds = silenceSeconds;
        return shadow;
    }

    [Fact]
    public void LandingClearance_CoastingShadowPastTheGroundGrace_StillOccupiesTheRunway()
    {
        // 50 s of ASDE-X silence: past the coast and the 36 s ground-conflict grace, before the 60 s removal. The runway
        // is not shown clear until the track is gone, so the surface warning ignores the grace.
        AircraftState coasting = CoastingOnRunway("LIVE1", 300, 0, 50);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, coasting));

        Assert.Equal(CoastingOccupantWarning, Assert.Single(arrival.PendingWarnings));
    }

    [Fact]
    public void LandingClearance_CoastingAndFreshLinedUpShadows_ShareOneOccupantWarning_NoteOnTheCoastingOnly()
    {
        AircraftState coasting = CoastingOnRunway("LIVE1", 300, 0, 20);
        AircraftState fresh = Shadow("LIVE2", OnRunway(1500), Runway28R.ElevationFt, 0, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, coasting, fresh));

        Assert.Equal(
            "live traffic on runway 28R (LIVE1 [coasting], LIVE2)"
                + " — the runway is not clear; withhold the landing/option clearance until it is (7110.65 3-10-3.a, 3-10-5.e, 3-6-3.c)",
            Assert.Single(arrival.PendingWarnings)
        );
    }

    [Fact]
    public void LandingClearance_CoastingShadowAndFreshRollingShadow_DrawSeparateWarnings()
    {
        AircraftState coasting = CoastingOnRunway("LIVE1", 300, 0, 20);
        AircraftState rolling = Shadow("LIVE2", OnRunway(3000), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, coasting, rolling));

        Assert.Equal(
            [
                CoastingOccupantWarning,
                "live departure rolling on runway 28R (LIVE2) — the arrival may not cross the threshold until it has crossed the runway end"
                    + " or is airborne past the same-runway landmark (7110.65 3-10-3.a.2)",
            ],
            arrival.PendingWarnings
        );
    }

    [Fact]
    public void LandingClearance_CoastingShadowInTheAirOverTheRunway_WarnsPlainTrafficOnRunway()
    {
        // Classified Landing (over the pavement below threshold-crossing height), but a coasting position cannot say it
        // is landing: the plain occupant warning, never "live arrival landing".
        AircraftState flaring = Shadow(
            "LIVE1",
            OnRunway(300),
            Runway28R.ElevationFt + 30,
            130,
            Runway28R.TrueHeading.Degrees,
            -300,
            LiveTrafficSource.Stars
        );
        flaring.LiveTraffic!.IsCoasting = true;
        Assert.Equal(RunwayUseKind.Landing, RunwayOccupancy.Classify(flaring, Runway28R, null)?.Kind);
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, flaring));

        Assert.Equal(CoastingOccupantWarning, Assert.Single(arrival.PendingWarnings));
    }

    [Fact]
    public void LandingClearance_CoastingShadowOnRunway_StillWarnsWithCoastingNote()
    {
        // 7110.65 §3-6-3.c: a coasting track still occupies the runway until shown clear; it is named with a note.
        AircraftState linedUp = Shadow("LIVE1", OnRunway(300), Runway28R.ElevationFt, 0, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        linedUp.LiveTraffic!.IsCoasting = true;
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, linedUp));

        Assert.Equal(CoastingOccupantWarning, Assert.Single(arrival.PendingWarnings));
    }

    [Fact]
    public void LandingClearance_CoastingRollingShadow_WarnsPlainTrafficOnRunway()
    {
        // A dead-reckoned position cannot say the roll is still under way: no "rolling" wording, only the plain occupant.
        AircraftState rolling = Shadow("LIVE1", OnRunway(300), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        rolling.LiveTraffic!.IsCoasting = true;
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, rolling));

        Assert.Equal(CoastingOccupantWarning, Assert.Single(arrival.PendingWarnings));
    }

    [Fact]
    public void LandingClearance_CoastingLandedShadow_WarnsPlainTrafficOnRunway()
    {
        AircraftState rollout = Shadow("LIVE1", OnRunway(2500), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        rollout.LiveTraffic!.LandedOnRunway = true;
        rollout.LiveTraffic.IsCoasting = true;
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, rollout));

        Assert.Equal(CoastingOccupantWarning, Assert.Single(arrival.PendingWarnings));
    }

    [Fact]
    public void LandingClearance_DesignatorOnly_WarnsForAShadowOnTheRunwaySurface()
    {
        AircraftState rollout = Shadow("LIVE1", OnRunway(2500), Runway28R.ElevationFt, 60, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        rollout.LiveTraffic!.LandedOnRunway = true;
        AircraftState arrival = Simulated("ARR1", OnFinal(6), Runway28R.TrueHeading.Degrees, 150, onGround: false, new FinalApproachPhase());
        arrival.FlightPlan.Destination = "KOAK";

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, "28R", Ctx(arrival, rollout));

        string warning = Assert.Single(arrival.PendingWarnings);
        Assert.Contains("LIVE1", warning);
        Assert.Contains("3-10-3.a.1", warning);
    }

    [Fact]
    public void LandingClearance_AShadowOnShortFinalIsSequencing_NotAnOccupant()
    {
        AircraftState shortFinal = Shadow(
            "LIVE1",
            OnFinal(1.2),
            Runway28R.ElevationFt + 400,
            130,
            Runway28R.TrueHeading.Degrees,
            -600,
            LiveTrafficSource.Stars
        );
        AircraftState arrival = Simulated("ARR1", OnFinal(6), Runway28R.TrueHeading.Degrees, 150, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, shortFinal));

        Assert.Empty(arrival.PendingWarnings);
    }

    [Fact]
    public void LineUpAndWait_OnFinalAdvisory_ReportsTheClosestRunwayOnly_ForParallels()
    {
        RunwayInfo runway28L = NavigationDatabase.Instance.GetRunway("OAK", "28L")!;
        var threshold28L = new LatLon(runway28L.ThresholdLatitude, runway28L.ThresholdLongitude);
        LatLon on28L = GeoMath.ProjectPoint(threshold28L, runway28L.TrueHeading.ToReciprocal(), 4);
        AircraftState shadow = Shadow(
            "LIVE1",
            on28L,
            runway28L.ElevationFt + 1300,
            140,
            runway28L.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());

        RunwaySafetyAdvisor.WarnIfTrafficOnFinal(departure, Runway28R, Ctx(departure, shadow));

        Assert.Empty(departure.PendingWarnings);
    }

    [Fact]
    public void LandingClearance_IgnoresAShadowCrossingTheRunway()
    {
        AircraftState crossing = Shadow(
            "LIVE1",
            OnRunway(6000),
            Runway28R.ElevationFt,
            15,
            Runway28R.TrueHeading.Degrees + 90,
            0,
            LiveTrafficSource.Asdex
        );
        AircraftState arrival = Simulated("ARR1", OnFinal(4), Runway28R.TrueHeading.Degrees, 140, onGround: false, new FinalApproachPhase());

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(arrival, Runway28R, Ctx(arrival, crossing));

        Assert.Empty(arrival.PendingWarnings);
    }

    [Fact]
    public void LineUpAndWait_WarnsForLiveTrafficOnFinal_WithinSixMiles()
    {
        AircraftState onFinal = Shadow(
            "LIVE1",
            OnFinal(4.5),
            Runway28R.ElevationFt + 1400,
            150,
            Runway28R.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        AircraftState farOut = Shadow(
            "LIVE2",
            OnFinal(9),
            Runway28R.ElevationFt + 2800,
            170,
            Runway28R.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());

        RunwaySafetyAdvisor.WarnIfTrafficOnFinal(departure, Runway28R, Ctx(departure, onFinal, farOut));

        string warning = Assert.Single(departure.PendingWarnings);
        Assert.Contains("traffic, LIVE1, 4.5 mile final", warning);
        Assert.DoesNotContain("LIVE2", warning);
        Assert.Contains("3-9-4.d", warning);
    }

    private static AircraftState CoastingOnFinal(double silenceSeconds)
    {
        AircraftState onFinal = Shadow(
            "LIVE1",
            OnFinal(4.5),
            Runway28R.ElevationFt + 1400,
            150,
            Runway28R.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        onFinal.LiveTraffic!.IsCoasting = true;
        onFinal.LiveTraffic.DeliverySilenceSeconds = silenceSeconds;
        return onFinal;
    }

    private static double StarsCoastGraceSeconds =>
        LiveTrafficKinematics.CoastGraceFraction * LiveTrafficKinematics.RemovalAfterSeconds(LiveTrafficSource.Stars);

    [Fact]
    public void LineUpAndWait_CoastingShadowOnFinal_IsNamedWithCoastingNote()
    {
        AircraftState onFinal = CoastingOnFinal(StarsCoastGraceSeconds - 1);
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());

        RunwaySafetyAdvisor.WarnIfTrafficOnFinal(departure, Runway28R, Ctx(departure, onFinal));

        Assert.Equal(
            "live traffic on final runway 28R"
                + " — issue traffic before line up and wait: \"traffic, LIVE1, 4.5 mile final\" (LIVE1 position coasting) (7110.65 3-9-4.d)",
            Assert.Single(departure.PendingWarnings)
        );
    }

    [Fact]
    public void LineUpAndWait_ShadowCoastingPastTheGrace_IsNotNamed()
    {
        AircraftState onFinal = CoastingOnFinal(StarsCoastGraceSeconds + 1);
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());

        RunwaySafetyAdvisor.WarnIfTrafficOnFinal(departure, Runway28R, Ctx(departure, onFinal));

        Assert.Empty(departure.PendingWarnings);
    }

    [Fact]
    public void LineUpAndWait_CoastingShadowDeadReckonedPastTheThreshold_IsNotNamed()
    {
        // Inside the grace (30 s of silence, STARS grace 54 s) but its dead-reckoned position has crossed the 28R threshold.
        AircraftState onFinal = Shadow(
            "LIVE1",
            OnFinal(0.3),
            Runway28R.ElevationFt + 100,
            150,
            Runway28R.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        onFinal.LiveTraffic!.SourceCoasting = true;
        LiveTrafficKinematics.Advance(onFinal, 30, null, 30, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(onFinal.LiveTraffic.IsCoasting);
        Assert.False(LiveTrafficKinematics.IsPastCoastGrace(onFinal.LiveTraffic));
        Assert.True(RunwayOccupancy.DistanceToLandingThresholdNm(onFinal, Runway28R, null) < 0);
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());

        RunwaySafetyAdvisor.WarnIfTrafficOnFinal(departure, Runway28R, Ctx(departure, onFinal));

        Assert.Empty(departure.PendingWarnings);
    }

    [Fact]
    public void LineUpAndWait_ThroughTheDispatcher_CarriesTheOnFinalAdvisory()
    {
        AircraftState onFinal = Shadow(
            "LIVE1",
            OnFinal(3),
            Runway28R.ElevationFt + 950,
            140,
            Runway28R.TrueHeading.Degrees,
            -700,
            LiveTrafficSource.Stars
        );
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, null);
        departure.Position = GeoMath.ProjectPoint(OnRunway(0), Runway28R.TrueHeading - 90, 300 / GeoMath.FeetPerNm);
        departure.Phases = new PhaseList();
        departure.Phases.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = Runway28R.Id.ToString(),
                },
                HoldShortArrival.HeldShort
            )
        );
        departure.Phases.Start(CommandDispatcher.BuildMinimalContext(departure, ActiveRunways.Empty));

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("LUAW");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, departure, Ctx(departure, onFinal));

        Assert.True(result.Success, result.Message);
        Assert.Contains(
            departure.PendingWarnings,
            w => w.Contains("LIVE1", StringComparison.Ordinal) && w.Contains("3-9-4.d", StringComparison.Ordinal)
        );
    }

    // --- solo evaluator ---

    [Fact]
    public void Evaluator_DepartureBehindALiveArrivalStillOnTheRunway_RecordsTheWakeEvent()
    {
        AircraftState lead = Shadow("LIVE1", OnRunway(1500), Runway28R.ElevationFt, 40, Runway28R.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex);
        lead.AircraftType = "C172";
        lead.LiveTraffic!.LandedOnRunway = true;
        AircraftState follower = Simulated("N222BB", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());
        follower.AircraftType = "C172";
        follower.FlightPlan.FlightRules = "VFR";
        follower.HasMadeInitialContact = true;
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        follower.Phases = new PhaseList { AssignedRunway = Runway28R };
        follower.Phases.Add(new TakeoffPhase());
        follower.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        follower.IndicatedAirspeed = 40;

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, follower], scenarioElapsedSeconds: 21, AirspaceDatabase.Default);

        SoloTrainingEvent notice = Assert.Single(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
        Assert.Contains("clear of the runway", notice.RequiredText);
    }

    [Fact]
    public void Evaluator_ArrivalBehindAJustDepartedShadow_IsScoredAfterLiftoff()
    {
        // The departure latch keeps the shadow a Departing on 28R after liftoff, inside the §3-9-6 landmarks.
        AircraftState lead = Shadow(
            "LIVE1",
            OnRunway(2500),
            Runway28R.ElevationFt + 150,
            150,
            Runway28R.TrueHeading.Degrees,
            1_500,
            LiveTrafficSource.Stars
        );
        lead.LiveTraffic!.DepartedOnRunway = true;
        lead.LiveTraffic.LatchedRunwayAirport = "OAK";
        lead.LiveTraffic.LatchedRunwayDesignator = "28R";
        lead.LiveTraffic.LastRunwayUse = RunwayUseKind.Departing;
        AircraftState arrival = Simulated("AAL2", OnFinal(0.6), Runway28R.TrueHeading.Degrees, 130, onGround: false, new FinalApproachPhase());
        arrival.Altitude = Runway28R.ElevationFt + 200;
        arrival.HasMadeInitialContact = true;
        var evaluator = new SoloTrainingEvaluator();
        evaluator.Evaluate([lead, arrival], scenarioElapsedSeconds: 20, AirspaceDatabase.Default);

        arrival.Position = OnRunway(100);
        arrival.Altitude = Runway28R.ElevationFt + 20;
        arrival.Phases = new PhaseList { AssignedRunway = Runway28R, LandingClearance = ClearanceType.ClearedToLand };
        arrival.Phases.Add(new LandingPhase());
        arrival.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        List<SoloTrainingEvent> notices = evaluator.Evaluate([lead, arrival], scenarioElapsedSeconds: 21, AirspaceDatabase.Default);

        Assert.Contains(notices, e => e.Category == SoloTrainingEventCategory.RunwayWake);
    }

    // --- completion ---

    [Fact]
    public void ShadowLanding_StampsLanded_AndRemovalRecordsTheCompletion()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "KOAK",
            },
        };
        LatLon overThreshold = OnRunway(200);
        AircraftState spawn = Shadow(
            "LIVE1",
            overThreshold,
            Runway28R.ElevationFt + 30,
            130,
            Runway28R.TrueHeading.Degrees,
            -300,
            LiveTrafficSource.Stars
        );
        engine.World.AddAircraft(spawn);

        engine.TickOneSecond();
        Assert.Equal(RunwayUseKind.Landing, spawn.LiveTraffic!.LastRunwayUse);
        Assert.Equal(CompletionReason.Active, spawn.CompletionReason);

        LiveTrafficKinematics.Apply(
            spawn,
            new LiveTrafficSample(
                2,
                OnRunway(1500).Lat,
                OnRunway(1500).Lon,
                Runway28R.ElevationFt,
                80,
                Runway28R.TrueHeading.Degrees,
                0,
                LiveTrafficSource.Asdex,
                4521
            )
        );
        engine.TickOneSecond();

        Assert.Equal(CompletionReason.Landed, spawn.CompletionReason);
        Assert.True(spawn.LiveTraffic!.LandedOnRunway);
        Assert.Equal(RunwayUseKind.OnSurface, spawn.LiveTraffic.LastRunwayUse);
        Assert.Equal("28R", spawn.LiveTraffic.LatchedRunwayDesignator);
        Assert.True(engine.RemoveLiveTraffic("LIVE1", LiveTrafficRemovalReason.Dropped));
        Assert.Contains(engine.World.GetCompletedAircraft(), r => r.Callsign == "LIVE1");
    }

    // --- runway-use record ---

    private static SimulationEngine RecordEngine(AircraftState shadow, string primaryAirportId)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = primaryAirportId,
            },
        };
        engine.World.AddAircraft(shadow);
        return engine;
    }

    /// <summary>A shadow of `LIVE1` as its first sample shows it, its first second ticked.</summary>
    private static (SimulationEngine Engine, AircraftState Shadow) Observed(
        LatLon pos,
        double aboveFieldFt,
        double gs,
        double vs,
        LiveTrafficSource source
    )
    {
        AircraftState shadow = Shadow("LIVE1", pos, Runway28R.ElevationFt + aboveFieldFt, gs, Runway28R.TrueHeading.Degrees, vs, source);
        SimulationEngine engine = RecordEngine(shadow, "KOAK");
        engine.TickOneSecond();
        return (engine, shadow);
    }

    /// <summary>One more sample, delivered now, and the second that observes it.</summary>
    private static void Feed(SimulationEngine engine, LatLon pos, double aboveFieldFt, double gs, double vs, LiveTrafficSource source)
    {
        var sample = new LiveTrafficSample(
            engine.Scenario!.ElapsedSeconds,
            pos.Lat,
            pos.Lon,
            Runway28R.ElevationFt + aboveFieldFt,
            gs,
            Runway28R.TrueHeading.Degrees,
            vs,
            source,
            4521
        );
        Assert.True(engine.ApplyLiveTrafficSample("LIVE1", sample, null));
        engine.TickOneSecond();
    }

    private static LatLon PastTheEnd(double nm) =>
        GeoMath.ProjectPoint(new LatLon(Runway28R.EndLatitude, Runway28R.EndLongitude), Runway28R.TrueHeading, nm);

    /// <summary>The wake a B738 lined up at the full length of 28R owes behind <paramref name="lead"/> now.</summary>
    private static double? WakeOpensAt(SimulationEngine engine, AircraftState lead)
    {
        AircraftState departure = Simulated("DEP1", OnRunway(0), Runway28R.TrueHeading.Degrees, 0, onGround: true, new LinedUpAndWaitingPhase());
        var inputs = new GateInputs
        {
            Runway = Runway28R,
            Layout = null,
            Aircraft = [lead, departure],
            AirportRunways = RunwayOccupancy.AirportRunways("OAK"),
            NowSeconds = engine.Scenario!.ElapsedSeconds,
            LagSeconds = 5,
            Wind = null,
        };
        var start = RollStart.Of(departure, inputs);
        return DepartureWake.BlockBehind(lead, departure, start, OppositeDirection.PavementsOf(inputs), inputs)?.OpensAtSeconds;
    }

    [Fact]
    public void ShadowDeparture_IsRecordedAndOwesWake()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        shadow.AircraftType = "B77W";
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        double rollStart = engine.Scenario!.ElapsedSeconds;
        Assert.Equal(new LastRunwayUse("OAK", "28R", rollStart, null, null), shadow.LastRunwayUse);

        Feed(engine, OnRunway(3000), 0, 140, 0, LiveTrafficSource.Asdex);
        Feed(engine, PastTheEnd(0.3), 800, 170, 2_000, LiveTrafficSource.Stars);

        Assert.Equal(new LastRunwayUse("OAK", "28R", rollStart, engine.Scenario.ElapsedSeconds, null), shadow.LastRunwayUse);
        Assert.Equal(rollStart + 120, WakeOpensAt(engine, shadow));
    }

    [Fact]
    public void ShadowRejectedTakeoff_ClearsTheRecord()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        Assert.NotNull(shadow.LastRunwayUse);

        Feed(engine, OnRunway(2000), 0, 0, 0, LiveTrafficSource.Asdex);

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowFullStopLanding_ClearsTheRecord()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(200), 30, 130, -300, LiveTrafficSource.Stars);
        shadow.LastRunwayUse = new LastRunwayUse("OAK", "28R", null, 0, null);

        Feed(engine, OnRunway(1500), 0, 80, 0, LiveTrafficSource.Asdex);

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowTouchAndGo_RecordsAirborneOnly()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(200), 30, 130, -300, LiveTrafficSource.Stars);
        Feed(engine, OnRunway(1500), 0, 110, 0, LiveTrafficSource.Asdex);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnRunway(3500), 100, 140, 800, LiveTrafficSource.Stars);

        Assert.Equal(new LastRunwayUse("OAK", "28R", null, engine.Scenario!.ElapsedSeconds, null), shadow.LastRunwayUse);
    }

    [Fact]
    public void CoastingShadow_WritesNoRecord()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);

        LatLon rolling = OnRunway(900);
        var coast = new LiveTrafficSample(
            engine.Scenario!.ElapsedSeconds,
            rolling.Lat,
            rolling.Lon,
            Runway28R.ElevationFt,
            80,
            Runway28R.TrueHeading.Degrees,
            0,
            LiveTrafficSource.Asdex,
            4521
        )
        {
            SourceCoasting = true,
        };
        Assert.True(engine.ApplyLiveTrafficSample("LIVE1", coast, null));
        engine.TickOneSecond();

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowFirstSeenAirborneOffTheRunway_IsRecordedWithAnEstimatedRoll()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(PastTheEnd(0.3), 600, 160, 2_000, LiveTrafficSource.Stars);

        double now = engine.Scenario!.ElapsedSeconds;
        double rollStart = now - GateTiming.SecondsToAirborne("B738", headwindKts: 0);
        Assert.Equal(new LastRunwayUse("OAK", "28R", rollStart, now, null), shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowGoingAround_RecordsAirborneOnly()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnFinal(0.6), 500, 140, -700, LiveTrafficSource.Stars);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnRunway(3000), 200, 150, 1_000, LiveTrafficSource.Stars);

        Assert.Equal(new LastRunwayUse("OAK", "28R", null, engine.Scenario!.ElapsedSeconds, null), shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowFirstSeenBeyondTheWindow_WritesNoRecord()
    {
        (_, AircraftState shadow) = Observed(PastTheEnd(2), 1_200, 180, 2_000, LiveTrafficSource.Stars);

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ArrivalOverTheThreshold_WritesNoRecord()
    {
        (_, AircraftState shadow) = Observed(OnRunway(200), 30, 130, -300, LiveTrafficSource.Stars);

        Assert.Null(shadow.LastRunwayUse);
    }

    // --- a surface report that says "on the ground" up to 400 ft above the field ---

    /// <summary>A place beside 28R, <paramref name="rightFt"/> right of its centreline.</summary>
    private static LatLon BesideRunway(double alongFt, double rightFt) =>
        GeoMath.ProjectPoint(OnRunway(alongFt), Runway28R.TrueHeading + 90, rightFt / GeoMath.FeetPerNm);

    /// <summary>A shadow flagged on the ground on short final, then over the threshold: its landing edge, and no use recorded.</summary>
    private static (SimulationEngine Engine, AircraftState Shadow) FlaggedOverTheThreshold(bool seenAirborneFirst)
    {
        (SimulationEngine engine, AircraftState shadow) = seenAirborneFirst
            ? Observed(OnFinal(1.0), 500, 135, -700, LiveTrafficSource.Stars)
            : Observed(OnFinal(0.5), 300, 130, -700, LiveTrafficSource.Asdex);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnFinal(0.2), 300, 130, -700, LiveTrafficSource.Asdex);
        Assert.Null(shadow.LastRunwayUse);
        Assert.False(shadow.LiveTraffic!.LandedOnRunway);

        Feed(engine, OnRunway(500), 100, 130, -700, LiveTrafficSource.Asdex);
        AssertRollingOutUnstamped(shadow);
        return (engine, shadow);
    }

    private static void AssertRollingOutUnstamped(AircraftState shadow)
    {
        Assert.Null(shadow.LastRunwayUse);
        Assert.True(shadow.LiveTraffic!.LandedOnRunway);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    private static void AssertStampedLanded(AircraftState shadow, double atSeconds)
    {
        Assert.Null(shadow.LastRunwayUse);
        Assert.Equal(CompletionReason.Landed, shadow.CompletionReason);
        Assert.Equal(atSeconds, shadow.CompletedAtSeconds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShadowFlaggedOnTheGroundOnFinal_LandsOnce_AndIsStampedWhenSlow(bool seenAirborneFirst)
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst);
        Feed(engine, OnRunway(2500), 0, 90, 0, LiveTrafficSource.Asdex);
        AssertRollingOutUnstamped(shadow);

        Feed(engine, OnRunway(4000), 0, 30, 0, LiveTrafficSource.Asdex);
        double slowAt = engine.Scenario!.ElapsedSeconds;
        AssertStampedLanded(shadow, slowAt);
        Assert.True(shadow.LiveTraffic!.LandedOnRunway);

        Feed(engine, BesideRunway(4200, 400), 0, 15, 0, LiveTrafficSource.Asdex);
        Feed(engine, BesideRunway(4200, 450), 0, 15, 0, LiveTrafficSource.Asdex);

        AssertStampedLanded(shadow, slowAt);
        Assert.False(shadow.LiveTraffic.LandedOnRunway);
    }

    [Fact]
    public void ShadowLeavingByAHighSpeedExit_RecordsNoLiftoff_AndIsStampedOnceSlow()
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst: true);
        Feed(engine, OnRunway(3000), 0, 60, 0, LiveTrafficSource.Asdex);
        Feed(engine, BesideRunway(3300, 300), 0, 60, 0, LiveTrafficSource.Asdex);
        AssertRollingOutUnstamped(shadow);

        Feed(engine, BesideRunway(3400, 400), 0, 20, 0, LiveTrafficSource.Asdex);
        double slowAt = engine.Scenario!.ElapsedSeconds;
        AssertStampedLanded(shadow, slowAt);

        Feed(engine, BesideRunway(3400, 450), 0, 20, 0, LiveTrafficSource.Asdex);

        AssertStampedLanded(shadow, slowAt);
    }

    [Fact]
    public void ShadowTouchAndGoFlaggedPastTheEnd_RecordsItsLiftoffWhenTheFlagTurns()
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst: true);
        Feed(engine, OnRunway(3000), 0, 120, 0, LiveTrafficSource.Asdex);
        Feed(engine, PastTheEnd(0.05), 100, 120, 1_000, LiveTrafficSource.Asdex);
        Assert.Equal(new LastRunwayUse("OAK", "28R", null, engine.Scenario!.ElapsedSeconds, null), shadow.LastRunwayUse);
        Assert.True(shadow.LiveTraffic!.LandedOnRunway);

        Feed(engine, PastTheEnd(0.5), 600, 140, 1_500, LiveTrafficSource.Stars);

        Assert.Equal(new LastRunwayUse("OAK", "28R", null, engine.Scenario!.ElapsedSeconds, null), shadow.LastRunwayUse);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    [Fact]
    public void ShadowDepartureFlaggedPastTheEnd_KeepsItsRoll_AndOwesWakeThroughout()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        shadow.AircraftType = "B77W";
        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        double rollStart = engine.Scenario!.ElapsedSeconds;
        var rolling = new LastRunwayUse("OAK", "28R", rollStart, null, null);

        (LatLon Position, double AboveFieldFt)[] flagged =
        [
            (OnRunway(3500), 0),
            (PastTheEnd(0.05), 100),
            (PastTheEnd(0.1), 200),
            (PastTheEnd(0.15), 300),
        ];
        foreach ((LatLon position, double aboveFieldFt) in flagged)
        {
            Feed(engine, position, aboveFieldFt, 150, 1_500, LiveTrafficSource.Asdex);
            Assert.Equal(rolling, shadow.LastRunwayUse);
            Assert.Equal(rollStart + 120, WakeOpensAt(engine, shadow));
        }

        Feed(engine, PastTheEnd(0.4), 600, 160, 1_500, LiveTrafficSource.Stars);

        Assert.Equal(rolling with { AirborneAtSeconds = engine.Scenario.ElapsedSeconds }, shadow.LastRunwayUse);
        Assert.Equal(rollStart + 120, WakeOpensAt(engine, shadow));
    }

    [Fact]
    public void ShadowRejectedTakeoffLeavingSlowly_ClearsTheRecord()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(900), 0, 60, 0, LiveTrafficSource.Asdex);
        Assert.NotNull(shadow.LastRunwayUse);

        Feed(engine, OnRunway(1500), 0, 20, 0, LiveTrafficSource.Asdex);
        Feed(engine, BesideRunway(1600, 400), 0, 15, 0, LiveTrafficSource.Asdex);

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowDepartureFlickeringBackToTheGround_KeepsItsUse()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(3500), 100, 150, 1_500, LiveTrafficSource.Stars);
        LastRunwayUse? departed = shadow.LastRunwayUse;
        Assert.Equal(engine.Scenario!.ElapsedSeconds, departed?.AirborneAtSeconds);

        Feed(engine, OnRunway(4000), 100, 150, 1_500, LiveTrafficSource.Asdex);
        Assert.Equal(departed, shadow.LastRunwayUse);
        Assert.False(shadow.LiveTraffic!.LandedOnRunway);

        Feed(engine, OnRunway(4500), 200, 150, 1_500, LiveTrafficSource.Stars);
        Assert.Equal(departed, shadow.LastRunwayUse);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    [Fact]
    public void ShadowDepartureDriftingTowardACloseParallel_KeepsItsFirstRunway()
    {
        RunwayInfo runway28L = NavigationDatabase.Instance.GetRunway("SFO", "28L")!;
        double track = runway28L.TrueHeading.Degrees;
        LatLon On28L(double alongFt, double rightFt)
        {
            var threshold = new LatLon(runway28L.ThresholdLatitude, runway28L.ThresholdLongitude);
            LatLon along = GeoMath.ProjectPoint(threshold, runway28L.TrueHeading, alongFt / GeoMath.FeetPerNm);
            return GeoMath.ProjectPoint(along, runway28L.TrueHeading + 90, rightFt / GeoMath.FeetPerNm);
        }

        AircraftState shadow = Shadow("LIVE1", On28L(500, 0), runway28L.ElevationFt, 10, track, 0, LiveTrafficSource.Asdex);
        SimulationEngine engine = RecordEngine(shadow, "KSFO");
        engine.TickOneSecond();
        void FeedSfo(LatLon pos, double aboveFieldFt, double gs, double vs, LiveTrafficSource source)
        {
            double now = engine.Scenario!.ElapsedSeconds;
            var sample = new LiveTrafficSample(now, pos.Lat, pos.Lon, runway28L.ElevationFt + aboveFieldFt, gs, track, vs, source, 4521);
            Assert.True(engine.ApplyLiveTrafficSample("LIVE1", sample, null));
            engine.TickOneSecond();
        }

        FeedSfo(On28L(1000, 0), 0, 80, 0, LiveTrafficSource.Asdex);
        FeedSfo(On28L(7000, 0), 300, 160, 2_000, LiveTrafficSource.Stars);
        LastRunwayUse? departed = shadow.LastRunwayUse;
        Assert.Equal("28L", departed?.Designator);
        Assert.NotNull(departed?.AirborneAtSeconds);

        FeedSfo(On28L(9000, 700), 600, 170, 2_000, LiveTrafficSource.Stars);

        Assert.Equal(departed, shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowClimbingOverTheWholeRunway_WritesNoRecord()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnFinal(0.5), 300, 150, 1_000, LiveTrafficSource.Stars);
        Feed(engine, OnRunway(1000), 400, 150, 1_000, LiveTrafficSource.Stars);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnRunway(4500), 600, 150, 1_000, LiveTrafficSource.Stars);

        Assert.Null(shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowDescendingToTwoHundredFeetThenClimbing_RecordsAirborneOnly()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnFinal(0.6), 500, 140, -700, LiveTrafficSource.Stars);
        Feed(engine, OnFinal(0.1), 200, 140, -700, LiveTrafficSource.Stars);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, OnRunway(1500), 300, 150, 1_000, LiveTrafficSource.Stars);
        var liftedOff = new LastRunwayUse("OAK", "28R", null, engine.Scenario!.ElapsedSeconds, null);
        Assert.Equal(liftedOff, shadow.LastRunwayUse);

        Feed(engine, OnRunway(3500), 500, 150, 1_000, LiveTrafficSource.Stars);

        Assert.Equal(liftedOff, shadow.LastRunwayUse);
    }

    [Fact]
    public void ShadowReadLowerByAnotherSourceWhileClimbing_HasNotDescended()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(PastTheEnd(0.05), 300, 150, 1_500, LiveTrafficSource.Asdex);
        Assert.Null(shadow.LastRunwayUse);

        Feed(engine, PastTheEnd(0.3), 200, 160, 2_000, LiveTrafficSource.Stars);

        double now = engine.Scenario!.ElapsedSeconds;
        double rollStart = now - GateTiming.SecondsToAirborne("B738", headwindKts: 0);
        Assert.Equal(new LastRunwayUse("OAK", "28R", rollStart, now, null), shadow.LastRunwayUse);
    }

    // --- snapshot and replay ---

    private static AircraftLiveTraffic RoundTripped(AircraftLiveTraffic lt) =>
        AircraftLiveTraffic.FromSnapshot(JsonSerializer.Deserialize<AircraftLiveTrafficDto>(JsonSerializer.Serialize(lt.ToSnapshot()))!);

    [Fact]
    public void Snapshot_KeepsTheAirLatchAndEachHistoryPointsSource()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnFinal(1.0), 500, 135, -700, LiveTrafficSource.Stars);
        Feed(engine, OnFinal(0.2), 300, 130, -700, LiveTrafficSource.Asdex);
        Assert.True(shadow.LiveTraffic!.CameFromTheAir);

        AircraftLiveTraffic restored = RoundTripped(shadow.LiveTraffic);

        Assert.True(restored.CameFromTheAir);
        Assert.Equal([LiveTrafficSource.Stars, LiveTrafficSource.Asdex], restored.History.Select(point => point.Source));
    }

    [Fact]
    public void Snapshot_WithoutHistorySources_ReadsThemAsTheShadowsOwn()
    {
        var old = new AircraftLiveTrafficDto
        {
            Source = (int)LiveTrafficSource.Asdex,
            History = [new LiveTrafficHistoryPointDto { AltitudeFt = 300 }],
        };

        var restored = AircraftLiveTraffic.FromSnapshot(old);

        Assert.Equal(LiveTrafficSource.Asdex, Assert.Single(restored.History).Source);
        Assert.False(restored.CameFromTheAir);
    }

    private sealed record ShadowRecord(LastRunwayUse? Use, bool Landed, double? CompletedAtSeconds);

    private static ShadowRecord RecordOf(SimulationEngine engine)
    {
        AircraftState shadow = engine.World.FindAircraft("LIVE1")!;
        return new ShadowRecord(shadow.LastRunwayUse, shadow.LiveTraffic!.LandedOnRunway, shadow.CompletedAtSeconds);
    }

    private static LiveTrafficSample SampleAt(double seconds, LatLon pos, double aboveFieldFt, double gs, LiveTrafficSource source) =>
        new(seconds, pos.Lat, pos.Lon, Runway28R.ElevationFt + aboveFieldFt, gs, Runway28R.TrueHeading.Degrees, null, source, 4521);

    /// <summary>One sample a second from second 0: an arrival flagged on the ground from 300 ft, or a departure flagged past the end.</summary>
    private static LiveTrafficSample[] FlaggedPass(bool arrives) =>
        arrives
            ?
            [
                SampleAt(0, OnFinal(1.0), 500, 135, LiveTrafficSource.Stars),
                SampleAt(1, OnFinal(0.2), 300, 130, LiveTrafficSource.Asdex),
                SampleAt(2, OnRunway(500), 100, 130, LiveTrafficSource.Asdex),
                SampleAt(3, OnRunway(2500), 0, 90, LiveTrafficSource.Asdex),
                SampleAt(4, OnRunway(4000), 0, 30, LiveTrafficSource.Asdex),
                SampleAt(5, BesideRunway(4200, 400), 0, 15, LiveTrafficSource.Asdex),
            ]
            :
            [
                SampleAt(0, OnRunway(500), 0, 10, LiveTrafficSource.Asdex),
                SampleAt(1, OnRunway(900), 0, 80, LiveTrafficSource.Asdex),
                SampleAt(2, OnRunway(3500), 0, 140, LiveTrafficSource.Asdex),
                SampleAt(3, PastTheEnd(0.05), 100, 150, LiveTrafficSource.Asdex),
                SampleAt(4, PastTheEnd(0.4), 600, 160, LiveTrafficSource.Stars),
                SampleAt(5, PastTheEnd(0.5), 700, 160, LiveTrafficSource.Stars),
            ];

    private static SimulationEngine FirstSeenAs(LiveTrafficSample first)
    {
        AircraftState shadow = LiveTrafficKinematics.CreateShadow(
            "LIVE1",
            "B738",
            first,
            new AircraftFlightPlan { HasFlightPlan = true, Destination = "KOAK" }
        );
        SimulationEngine engine = RecordEngine(shadow, "KOAK");
        engine.TickOneSecond();
        return engine;
    }

    /// <summary>The pass flown live: what is recorded after each second, and the engine whose action log holds its samples.</summary>
    private static (SimulationEngine Engine, List<ShadowRecord> Records) FlyLive(LiveTrafficSample[] pass)
    {
        SimulationEngine engine = FirstSeenAs(pass[0]);
        List<ShadowRecord> records = [RecordOf(engine)];
        foreach (LiveTrafficSample sample in pass.Skip(1))
        {
            Assert.True(engine.ApplyLiveTrafficSample("LIVE1", sample, null));
            engine.TickOneSecond();
            records.Add(RecordOf(engine));
        }

        return (engine, records);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplayedSamples_GiveTheSameRecords(bool arrives)
    {
        LiveTrafficSample[] pass = FlaggedPass(arrives);
        (SimulationEngine live, List<ShadowRecord> expected) = FlyLive(pass);
        Assert.Equal(arrives, expected[^1].CompletedAtSeconds is not null);
        Assert.Equal(arrives, expected[^1].Use is null);

        SimulationEngine replay = FirstSeenAs(pass[0]);
        List<ShadowRecord> replayed = [RecordOf(replay)];
        foreach (RecordedLiveTrafficSample recorded in live.Scenario!.ActionLog.OfType<RecordedLiveTrafficSample>())
        {
            Assert.Equal(recorded.ElapsedSeconds, replay.Scenario!.ElapsedSeconds);
            replay.ApplyRecordedLiveTrafficSample(recorded);
            replay.TickOneSecond();
            replayed.Add(RecordOf(replay));
        }

        Assert.Equal(expected, replayed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PassRestoredFromASnapshotAtAnySecond_GivesTheSameRecords(bool arrives)
    {
        LiveTrafficSample[] pass = FlaggedPass(arrives);
        (_, List<ShadowRecord> expected) = FlyLive(pass);

        for (int cut = 1; cut < pass.Length; cut++)
        {
            (SimulationEngine before, _) = FlyLive(pass[..cut]);
            AircraftState shadow = before.World.FindAircraft("LIVE1")!;
            SimulationEngine after = RecordEngine(AircraftState.FromSnapshot(shadow.ToSnapshot(), null), "KOAK");
            after.Scenario!.ElapsedSeconds = before.Scenario!.ElapsedSeconds;
            for (int i = cut; i < pass.Length; i++)
            {
                Assert.True(after.ApplyLiveTrafficSample("LIVE1", pass[i], null));
                after.TickOneSecond();
                Assert.Equal(expected[i], RecordOf(after));
            }
        }
    }

    // --- past the far end, and landed after all ---

    private static LatLon On(RunwayInfo runway, double alongFt, double rightFt)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        LatLon along = GeoMath.ProjectPoint(threshold, runway.TrueHeading, alongFt / GeoMath.FeetPerNm);
        return GeoMath.ProjectPoint(along, runway.TrueHeading + 90, rightFt / GeoMath.FeetPerNm);
    }

    private static double LengthFt(RunwayInfo runway) =>
        GeoMath.FeetPerNm
        * GeoMath.DistanceNm(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), new LatLon(runway.EndLatitude, runway.EndLongitude));

    /// <summary>How far along <paramref name="runway"/>'s centreline, extended, that of <paramref name="other"/> crosses it.</summary>
    private static double CrossingAlongFt(RunwayInfo runway, RunwayInfo other)
    {
        var otherThreshold = new LatLon(other.ThresholdLatitude, other.ThresholdLongitude);
        double atStart = GeoMath.SignedCrossTrackDistanceNm(On(runway, 0, 0), otherThreshold, other.TrueHeading);
        double atEnd = GeoMath.SignedCrossTrackDistanceNm(On(runway, LengthFt(runway), 0), otherThreshold, other.TrueHeading);
        return LengthFt(runway) * atStart / (atStart - atEnd);
    }

    /// <summary>How far one observed second carries a shadow past its sample.</summary>
    private static double SecondFt(double gs) => gs * GeoMath.FeetPerNm / 3600;

    private static LiveTrafficSample SampleOver(
        RunwayInfo runway,
        double seconds,
        LatLon pos,
        double aboveFieldFt,
        double gs,
        LiveTrafficSource source
    ) => new(seconds, pos.Lat, pos.Lon, runway.ElevationFt + aboveFieldFt, gs, runway.TrueHeading.Degrees, null, source, 4521);

    private static (SimulationEngine Engine, AircraftState Shadow) FirstSeenOver(RunwayInfo runway, string type, LiveTrafficSample first)
    {
        var plan = new AircraftFlightPlan { HasFlightPlan = true, Destination = "K" + runway.AirportId };
        AircraftState shadow = LiveTrafficKinematics.CreateShadow("LIVE1", type, first, plan);
        SimulationEngine engine = RecordEngine(shadow, "K" + runway.AirportId);
        engine.TickOneSecond();
        return (engine, shadow);
    }

    private static void FeedOver(SimulationEngine engine, RunwayInfo runway, LatLon pos, double aboveFieldFt, double gs, LiveTrafficSource source)
    {
        LiveTrafficSample sample = SampleOver(runway, engine.Scenario!.ElapsedSeconds, pos, aboveFieldFt, gs, source);
        Assert.True(engine.ApplyLiveTrafficSample("LIVE1", sample, null));
        engine.TickOneSecond();
    }

    /// <summary>A touch-and-go flagged on the ground from 300 ft on final to the last of the runway.</summary>
    private static (SimulationEngine Engine, AircraftState Shadow) FlaggedAlongTheWholeRunway(RunwayInfo runway, string type)
    {
        LiveTrafficSample first = SampleOver(runway, 0, On(runway, -3000, 0), 300, 130, LiveTrafficSource.Asdex);
        (SimulationEngine engine, AircraftState shadow) = FirstSeenOver(runway, type, first);
        FeedOver(engine, runway, On(runway, 500, 0), 100, 130, LiveTrafficSource.Asdex);
        FeedOver(engine, runway, On(runway, LengthFt(runway) - 1000, 0), 0, 130, LiveTrafficSource.Asdex);
        AssertRollingOutUnstamped(shadow);
        return (engine, shadow);
    }

    /// <summary>When the wake <paramref name="lead"/> owes a B738 lined up at the full length of <paramref name="runway"/> ends.</summary>
    private static double? WakeOpensAt(SimulationEngine engine, AircraftState lead, RunwayInfo runway)
    {
        AircraftState departure = Simulated("DEP1", On(runway, 0, 0), runway.TrueHeading.Degrees, 0, onGround: true, null);
        departure.Phases = new PhaseList { AssignedRunway = runway };
        departure.Phases.Add(new LinedUpAndWaitingPhase());
        departure.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        var inputs = new GateInputs
        {
            Runway = runway,
            Layout = null,
            Aircraft = [lead, departure],
            AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
            NowSeconds = engine.Scenario!.ElapsedSeconds,
            LagSeconds = 5,
            Wind = null,
        };
        var start = RollStart.Of(departure, inputs);
        return DepartureWake.BlockBehind(lead, departure, start, OppositeDirection.PavementsOf(inputs), inputs)?.OpensAtSeconds;
    }

    [Fact]
    public void ShadowTouchAndGoOverACrossingRunwayPastTheEnd_LiftsOffItsOwnRunway()
    {
        RunwayInfo runway36C = NavigationDatabase.Instance.GetRunway("MEM", "36C")!;
        RunwayInfo runway09 = NavigationDatabase.Instance.GetRunway("MEM", "09")!;
        (SimulationEngine engine, AircraftState shadow) = FlaggedAlongTheWholeRunway(runway36C, "B738");
        double crossingFt = CrossingAlongFt(runway36C, runway09);
        Assert.InRange(crossingFt - LengthFt(runway36C), 500, 3000);

        FeedOver(engine, runway36C, On(runway36C, LengthFt(runway36C) + 100, 0), 0, 130, LiveTrafficSource.Asdex);
        FeedOver(engine, runway36C, On(runway36C, crossingFt - SecondFt(130), 0), 100, 130, LiveTrafficSource.Asdex);
        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(shadow, runway09, null)?.Kind);
        Assert.Equal("36C", shadow.LiveTraffic!.LatchedRunwayDesignator);

        FeedOver(engine, runway36C, On(runway36C, crossingFt + 1500, 0), 500, 140, LiveTrafficSource.Stars);

        Assert.Equal(new LastRunwayUse(runway36C.AirportId, "36C", null, engine.Scenario!.ElapsedSeconds, null), shadow.LastRunwayUse);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    [Fact]
    public void ShadowHeavyTouchAndGoFlaggedPastTheEnd_OwesWakeOnBothParallels()
    {
        RunwayInfo runway28R = NavigationDatabase.Instance.GetRunway("SFO", "28R")!;
        RunwayInfo runway28L = NavigationDatabase.Instance.GetRunway("SFO", "28L")!;
        (SimulationEngine engine, AircraftState shadow) = FlaggedAlongTheWholeRunway(runway28R, "B77W");

        FeedOver(engine, runway28R, On(runway28R, LengthFt(runway28R) + 100, 0), 100, 140, LiveTrafficSource.Asdex);
        double pastTheEnd = engine.Scenario!.ElapsedSeconds;
        for (int second = 0; second < 3; second++)
        {
            Assert.Equal(new LastRunwayUse(runway28R.AirportId, "28R", null, pastTheEnd, null), shadow.LastRunwayUse);
            Assert.Equal(pastTheEnd + 180, WakeOpensAt(engine, shadow, runway28R));
            Assert.Equal(pastTheEnd + 180, WakeOpensAt(engine, shadow, runway28L));
            FeedOver(engine, runway28R, On(runway28R, LengthFt(runway28R) + 400 + (second * 250), 0), 200, 140, LiveTrafficSource.Asdex);
        }

        FeedOver(engine, runway28R, On(runway28R, LengthFt(runway28R) + 1500, 0), 500, 150, LiveTrafficSource.Stars);

        double flagTurned = engine.Scenario.ElapsedSeconds;
        Assert.Equal(new LastRunwayUse(runway28R.AirportId, "28R", null, flagTurned, null), shadow.LastRunwayUse);
        Assert.Equal(flagTurned + 180, WakeOpensAt(engine, shadow, runway28R));
        Assert.Equal(flagTurned + 180, WakeOpensAt(engine, shadow, runway28L));
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    /// <summary>From 90 kt on the runway, flagged on the ground: slows, exits; landed once, when slow, and no use left.</summary>
    private static void AssertSlowsAndIsStampedOnce(SimulationEngine engine, AircraftState shadow)
    {
        Feed(engine, OnRunway(3000), 0, 90, 0, LiveTrafficSource.Asdex);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);

        TickSeconds(engine, 6);
        Feed(engine, OnRunway(4000), 0, 30, 0, LiveTrafficSource.Asdex);
        double slowAt = engine.Scenario!.ElapsedSeconds;
        AssertStampedLanded(shadow, slowAt);
        Assert.True(shadow.LiveTraffic!.LandedOnRunway);

        Feed(engine, BesideRunway(4200, 400), 0, 15, 0, LiveTrafficSource.Asdex);
        AssertStampedLanded(shadow, slowAt);
        Assert.False(shadow.LiveTraffic.LandedOnRunway);
    }

    /// <summary>Seconds in which the feed says nothing new.</summary>
    private static void TickSeconds(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    [Fact]
    public void ShadowArrivalWithOneAirborneSampleOverTheRunway_HasLandedOnceSlow()
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst: true);
        Feed(engine, OnRunway(1500), 100, 120, -300, LiveTrafficSource.Stars);

        AssertSlowsAndIsStampedOnce(engine, shadow);
    }

    [Fact]
    public void ShadowArrivalReadHigherByItsSecondAirborneSample_HasLandedOnceSlow()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 130, 0, LiveTrafficSource.Stars);
        Feed(engine, OnRunway(1500), 100, 120, 600, LiveTrafficSource.Stars);
        Assert.NotNull(shadow.LastRunwayUse);

        AssertSlowsAndIsStampedOnce(engine, shadow);
    }

    [Fact]
    public void ShadowArrivalTurningOffAtTheFarEnd_RecordsNoLiftoff()
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst: true);
        double lengthFt = LengthFt(Runway28R);
        Feed(engine, OnRunway(lengthFt - 1000), 0, 60, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(lengthFt - 300), 0, 30, 0, LiveTrafficSource.Asdex);
        double slowAt = engine.Scenario!.ElapsedSeconds;
        AssertStampedLanded(shadow, slowAt);

        Feed(engine, OnRunway(lengthFt + 100), 0, 25, 0, LiveTrafficSource.Asdex);
        Feed(engine, BesideRunway(lengthFt + 150, 300), 0, 15, 0, LiveTrafficSource.Asdex);

        AssertStampedLanded(shadow, slowAt);
    }

    [Fact]
    public void ShadowRollOverACrossingRunway_KeepsItsRollAndItsLatchedRunway()
    {
        RunwayInfo runway28R = NavigationDatabase.Instance.GetRunway("SFO", "28R")!;
        LiveTrafficSample first = SampleOver(runway28R, 0, On(runway28R, 500, 0), 0, 10, LiveTrafficSource.Asdex);
        (SimulationEngine engine, AircraftState shadow) = FirstSeenOver(runway28R, "B738", first);
        FeedOver(engine, runway28R, On(runway28R, 900, 0), 0, 80, LiveTrafficSource.Asdex);
        LastRunwayUse? rolling = shadow.LastRunwayUse;
        Assert.Equal("28R", rolling?.Designator);

        foreach (string designator in new[] { "01R", "01L" })
        {
            RunwayInfo crossed = NavigationDatabase.Instance.GetRunway("SFO", designator)!;
            LatLon besideTheCrossing = On(runway28R, CrossingAlongFt(runway28R, crossed) - SecondFt(140), 160);
            FeedOver(engine, runway28R, besideTheCrossing, 0, 140, LiveTrafficSource.Asdex);

            Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(shadow, crossed, null)?.Kind);
            Assert.Null(RunwayOccupancy.Classify(shadow, runway28R, null));
            Assert.Equal(rolling, shadow.LastRunwayUse);
            Assert.Equal("28R", shadow.LiveTraffic!.LatchedRunwayDesignator);
        }
    }

    // --- a surface sample no real aircraft could give ---

    /// <summary>A roll on 28R seen from its start, and its liftoff over the runway.</summary>
    private static (SimulationEngine Engine, AircraftState Shadow, LastRunwayUse Departed) DepartedOver28R()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        double rollStart = engine.Scenario!.ElapsedSeconds;
        Feed(engine, OnRunway(3500), 0, 140, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(4000), 100, 150, 1_500, LiveTrafficSource.Stars);
        var departed = new LastRunwayUse("OAK", "28R", rollStart, engine.Scenario.ElapsedSeconds, null);
        Assert.Equal(departed, shadow.LastRunwayUse);
        Assert.True(shadow.LiveTraffic!.DepartedOnRunway);
        return (engine, shadow, departed);
    }

    private static void AssertStillDeparted(AircraftState shadow, LastRunwayUse departed)
    {
        Assert.Equal(departed, shadow.LastRunwayUse);
        Assert.False(shadow.LiveTraffic!.LandedOnRunway);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShadowDepartureWithOneStoppedSurfaceSample_KeepsItsUse(bool overThePavement)
    {
        (SimulationEngine engine, AircraftState shadow, LastRunwayUse departed) = DepartedOver28R();

        Feed(engine, overThePavement ? OnRunway(4700) : PastTheEnd(0.1), 0, 0, 0, LiveTrafficSource.Asdex);
        AssertStillDeparted(shadow, departed);

        Feed(engine, PastTheEnd(0.2), 400, 155, 1_500, LiveTrafficSource.Stars);
        AssertStillDeparted(shadow, departed);
    }

    [Fact]
    public void ShadowDepartureWithTwoStoppedSurfaceSamplesInARow_KeepsItsUse()
    {
        (SimulationEngine engine, AircraftState shadow, LastRunwayUse departed) = DepartedOver28R();

        Feed(engine, OnRunway(4700), 0, 0, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(4700), 0, 0, 0, LiveTrafficSource.Asdex);
        AssertStillDeparted(shadow, departed);

        Feed(engine, PastTheEnd(0.2), 400, 155, 1_500, LiveTrafficSource.Stars);
        AssertStillDeparted(shadow, departed);
    }

    [Fact]
    public void ShadowDepartureWithOneStoppedSurfaceSample_StaysInItsDepartureWindow()
    {
        (SimulationEngine engine, AircraftState shadow, _) = DepartedOver28R();

        Feed(engine, OnRunway(4700), 0, 0, 0, LiveTrafficSource.Asdex);
        Assert.True(shadow.LiveTraffic!.DepartedOnRunway);

        Feed(engine, PastTheEnd(0.2), 400, 155, 1_500, LiveTrafficSource.Stars);
        Assert.True(shadow.LiveTraffic.DepartedOnRunway);
    }

    [Fact]
    public void ShadowRollPastTheEndWithOneStoppedSurfaceSample_KeepsItsRoll()
    {
        (SimulationEngine engine, AircraftState shadow) = Observed(OnRunway(500), 0, 10, 0, LiveTrafficSource.Asdex);
        Feed(engine, OnRunway(900), 0, 80, 0, LiveTrafficSource.Asdex);
        var rolling = new LastRunwayUse("OAK", "28R", engine.Scenario!.ElapsedSeconds, null, null);
        Feed(engine, PastTheEnd(0.05), 100, 150, 1_500, LiveTrafficSource.Asdex);

        Feed(engine, PastTheEnd(0.1), 0, 0, 0, LiveTrafficSource.Asdex);
        AssertStillDeparted(shadow, rolling);

        Feed(engine, PastTheEnd(0.2), 400, 155, 1_500, LiveTrafficSource.Stars);
        AssertStillDeparted(shadow, rolling with { AirborneAtSeconds = engine.Scenario.ElapsedSeconds });
    }

    [Fact]
    public void ShadowStoppingFromLandingSpeedOverFifteenSeconds_HasLanded()
    {
        (SimulationEngine engine, AircraftState shadow) = FlaggedOverTheThreshold(seenAirborneFirst: true);
        Feed(engine, OnRunway(1200), 100, 130, -300, LiveTrafficSource.Stars);
        Feed(engine, OnRunway(1500), 0, 130, 0, LiveTrafficSource.Asdex);
        Assert.NotNull(shadow.LastRunwayUse);

        TickSeconds(engine, 14);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
        Feed(engine, OnRunway(4500), 0, 0, 0, LiveTrafficSource.Asdex);

        AssertStampedLanded(shadow, engine.Scenario!.ElapsedSeconds);
    }

    /// <summary>From final to past the end, flagged on the ground throughout: a liftoff booked on this runway, and no landing.</summary>
    private static void FlyFlaggedTouchAndGo(SimulationEngine engine, AircraftState shadow, RunwayInfo runway)
    {
        FeedOver(engine, runway, On(runway, -2000, 0), 200, 130, LiveTrafficSource.Asdex);
        FeedOver(engine, runway, On(runway, 500, 0), 100, 130, LiveTrafficSource.Asdex);
        AssertRollingOutUnstamped(shadow);
        FeedOver(engine, runway, On(runway, LengthFt(runway) - 1000, 0), 0, 130, LiveTrafficSource.Asdex);
        FeedOver(engine, runway, On(runway, LengthFt(runway) + 100, 0), 100, 130, LiveTrafficSource.Asdex);

        var liftedOff = new LastRunwayUse(runway.AirportId, runway.Designator, null, engine.Scenario!.ElapsedSeconds, null);
        Assert.Equal(liftedOff, shadow.LastRunwayUse);
        Assert.Equal(CompletionReason.Active, shadow.CompletionReason);
    }

    [Theory]
    [InlineData("28R")]
    [InlineData("28L")]
    public void ShadowFlaggedRoundThePattern_LiftsOffAgainOnEachPass(string thirdRunway)
    {
        RunwayInfo runway28R = NavigationDatabase.Instance.GetRunway("SFO", "28R")!;
        RunwayInfo third = NavigationDatabase.Instance.GetRunway("SFO", thirdRunway)!;
        LiveTrafficSample first = SampleOver(runway28R, 0, On(runway28R, -3000, 0), 300, 130, LiveTrafficSource.Asdex);
        (SimulationEngine engine, AircraftState shadow) = FirstSeenOver(runway28R, "B738", first);
        FlyFlaggedTouchAndGo(engine, shadow, runway28R);

        foreach (RunwayInfo next in new[] { runway28R, third })
        {
            for (int leg = 0; leg < 13; leg++)
            {
                TickSeconds(engine, 9);
                FeedOver(engine, next, On(next, -8000, 6000), 300, 130, LiveTrafficSource.Asdex);
            }

            FlyFlaggedTouchAndGo(engine, shadow, next);
        }
    }
}
