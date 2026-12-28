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

    private static SimulationEngine RecordEngine(AircraftState shadow)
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
        SimulationEngine engine = RecordEngine(shadow);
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
}
