using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3918: an obstacle departure's leg speed limits are flown (AIM 5-2-9.h.11): from liftoff as a ceiling, until the end each
/// limit names (established on the leg, an altitude, the climb in the hold), slowing early for a later leg's limit; a controller
/// speed above the limit is refused and one below it is flown and outlives it; a lateral instruction ends the limit, and a
/// snapshot under the limit restores it. Aircraft are spawned lined up on the runway on real navdata, as
/// <see cref="CtoOdpTests"/> spawns them.
/// </summary>
public sealed class OdpSpeedLimitFlightTests
{
    private const int MaxSeconds = 1_800;

    private readonly ITestOutputHelper _output;

    public OdpSpeedLimitFlightTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Iza8_E75L_HoldsAt150FromLiftoffUntilEstablishedOnR307_ThenAccelerates()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        var watch = new LimitWatch();
        double maxIas = 0;
        bool airborne = false;
        ProcedureLeg? releaseLeg = null;
        double releaseCrossTrackNm = double.NaN;
        double? ceilingAfterRelease = -1;
        int? fasterAt = null;
        string maxWhere = "";

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                airborne |= !ac.IsOnGround;
                if (airborne && (watch.ReleasedAt is null || watch.ReleasedAt == t) && (ac.IndicatedAirspeed > maxIas))
                {
                    maxIas = ac.IndicatedAirspeed;
                    maxWhere = $"t={t} in {ac.Phases!.CurrentPhase?.Name} at {ac.Altitude:F0} ft, target {ac.Targets.TargetSpeed}";
                }

                if (watch.ReleasedAt == t)
                {
                    releaseLeg = watch.Phase!.Legs[Math.Min(watch.Phase.ActiveLegIndex, watch.Phase.Legs.Count - 1)];
                    releaseCrossTrackNm = CrossTrackNm(ac, releaseLeg);
                    ceilingAfterRelease = ac.Targets.SpeedCeiling;
                }

                if ((watch.ReleasedAt is { } released) && (ac.IndicatedAirspeed > 155))
                {
                    fasterAt = t - released;
                    return true;
                }

                return (watch.ReleasedAt is { } r) && (t - r > 180);
            }
        );

        _output.WriteLine(
            $"held={watch.Held} released at {watch.ReleasedAt} on {releaseLeg?.FixName} xt={releaseCrossTrackNm:F2} max={maxIas:F1} ({maxWhere})"
        );
        Assert.True(watch.ReleasedAt is not null, $"the limit was never held and released (held: {watch.Held})");
        Assert.True(maxIas <= 150.5, $"flew {maxIas:F1} KIAS under the 150 KIAS limit");
        Assert.Equal("ORCUT", releaseLeg?.FixName);
        Assert.Equal(ProcedureLegType.CourseToFix, releaseLeg?.Type);
        Assert.True(Math.Abs(releaseCrossTrackNm) <= 0.5, $"released {releaseCrossTrackNm:F2} nm off the course to ORCUT");
        Assert.Null(ceilingAfterRelease);
        Assert.True(fasterAt is <= 180, $"not above 155 KIAS within 180 s of the release ({fasterAt})");
    }

    [Fact]
    public void Djt10R_E75L_ReleasesOnceEstablishedOnTheAssignedHeading()
    {
        AircraftState ac = Cleared("KDJT", "I L J 10R ORL E75L", "CTO ODP10R 200");
        var watch = new LimitWatch();
        double maxIas = 0;
        double headingOffDeg = double.NaN;

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                if (!ac.IsOnGround && (watch.ReleasedAt is null))
                {
                    maxIas = Math.Max(maxIas, ac.IndicatedAirspeed);
                }

                if (watch.ReleasedAt == t)
                {
                    ProcedureLeg leg = watch.Phase!.Legs[Math.Min(watch.Phase.ActiveLegIndex, watch.Phase.Legs.Count - 1)];
                    headingOffDeg = ac.TrueHeading.AbsAngleTo(new MagneticHeading(leg.CourseMagnetic!.Value).ToTrue(ac.Declination));
                }

                return watch.ReleasedAt is not null;
            }
        );

        _output.WriteLine($"held={watch.Held} released at {watch.ReleasedAt} heading off {headingOffDeg:F1} max={maxIas:F1}");
        Assert.True(watch.ReleasedAt is not null, $"the limit was never held and released (held: {watch.Held})");
        Assert.True(maxIas <= 150.5, $"flew {maxIas:F1} KIAS under the 150 KIAS limit");
        Assert.True(headingOffDeg < 10, $"released {headingOffDeg:F1}° off the assigned heading");
    }

    [Fact]
    public void TwelveN21_E75L_ReleasesAt1700()
    {
        AircraftState ac = Cleared("12N", "I L J 21 SAX E75L", "CTO ODP21 300");
        var watch = new LimitWatch();
        double previousAltitude = double.NaN;
        double altitudeBefore = double.NaN;
        double altitudeAtRelease = double.NaN;

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                if (watch.ReleasedAt == t)
                {
                    altitudeBefore = previousAltitude;
                    altitudeAtRelease = ac.Altitude;
                }

                previousAltitude = ac.Altitude;
                return watch.ReleasedAt is not null;
            }
        );

        _output.WriteLine($"held={watch.Held} released at {watch.ReleasedAt}: {altitudeBefore:F0} -> {altitudeAtRelease:F0} ft");
        Assert.True(watch.ReleasedAt is not null, $"the limit was never held and released (held: {watch.Held})");
        Assert.True(altitudeAtRelease >= 1700, $"released at {altitudeAtRelease:F0} ft");
        Assert.True(altitudeBefore < 1700, $"still held at {altitudeBefore:F0} ft the tick before the release");
    }

    [Fact]
    public void Iza8_E75L_SpdAboveTheLimitIsRefused_BelowIsFlownAndOutlivesTheLimit()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        var watch = new LimitWatch();
        CommandResult? above = null;
        CommandResult? below = null;
        var offAfterRelease = new List<string>();
        double? ceilingAfterRelease = -1;

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                if ((above is null) && (watch.Phase is not null))
                {
                    above = Send(ac, "SPD 200");
                    below = Send(ac, "SPD 140");
                }

                if (watch.ReleasedAt is not { } released)
                {
                    return false;
                }

                ceilingAfterRelease = ac.Targets.SpeedCeiling;
                if (Math.Abs(ac.IndicatedAirspeed - 140) > 2)
                {
                    offAfterRelease.Add($"t={t}: {ac.IndicatedAirspeed:F1}");
                }

                return t - released >= 60;
            }
        );

        Assert.NotNull(above);
        Assert.False(above.Success, "SPD 200 above the 150 KIAS limit was accepted");
        Assert.Equal("Unable, departure procedure speed limit 150 knots", above.Message);
        Assert.True(below!.Success, below.Message);
        Assert.True(watch.ReleasedAt is not null, $"the limit was never held and released (held: {watch.Held})");
        Assert.Empty(offAfterRelease);
        Assert.Null(ceilingAfterRelease);
    }

    [Fact]
    public void Iza8_E75L_HeadingOffTheOdp_EndsTheLimit()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        var watch = new LimitWatch();
        double? prior = -1;
        double? ceilingUnderTheLimit = null;
        double? ceilingAfterTheHeading = -1;
        double? ceilingNextTick = -1;
        int? headingAt = null;

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                if (watch.Phase is null)
                {
                    // The ceiling before the limit: the limit is held as the ceiling from liftoff.
                    prior = ac.IsOnGround ? ac.Targets.SpeedCeiling : prior;
                    return false;
                }

                if (headingAt is { } sent)
                {
                    ceilingNextTick = ac.Targets.SpeedCeiling;
                    return t > sent;
                }

                if (t - watch.StartedAt < 10)
                {
                    return false;
                }

                ceilingUnderTheLimit = ac.Targets.SpeedCeiling;
                Assert.True(Send(ac, "FH 300").Success);
                ceilingAfterTheHeading = ac.Targets.SpeedCeiling;
                headingAt = t;
                return false;
            }
        );

        Assert.Equal(150, ceilingUnderTheLimit);
        Assert.Equal(prior, ceilingAfterTheHeading);
        Assert.Equal(prior, ceilingNextTick);
    }

    [Fact]
    public void Iza8_E75L_SnapshotUnderTheLimit_RestoresAsATwin()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        AircraftState twin = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        PhaseContext ctx = Context(ac);
        PhaseContext twinCtx = Context(twin);
        var watch = new LimitWatch();
        int restoredAt = -1;
        var diverged = new List<string>();

        for (int t = 0; t < MaxSeconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            PhaseRunner.Tick(twin, twinCtx);
            watch.Observe(ac, t);
            if ((restoredAt < 0) && (watch.Phase is { } phase) && (t - watch.StartedAt >= 10))
            {
                string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
                Assert.Contains("SpeedLimitKts", json, StringComparison.Ordinal);
                var restored = DepartureProcedurePhase.FromSnapshot(
                    Assert.IsType<DepartureProcedurePhaseDto>(
                        JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
                    )
                );
                ac.Phases!.Phases[ac.Phases.Phases.IndexOf(phase)] = restored;
                restoredAt = t;
            }

            if ((restoredAt >= 0) && !SameFlight(ac, twin))
            {
                diverged.Add(
                    $"t={t}: ias {ac.IndicatedAirspeed:F3}/{twin.IndicatedAirspeed:F3} alt {ac.Altitude:F3}/{twin.Altitude:F3} "
                        + $"ceiling {ac.Targets.SpeedCeiling}/{twin.Targets.SpeedCeiling}"
                );
            }

            if ((restoredAt >= 0) && (t - restoredAt >= 240))
            {
                break;
            }

            FlightPhysics.Update(ac, 1.0);
            FlightPhysics.Update(twin, 1.0);
        }

        Assert.True(restoredAt >= 0, "setup: the departure procedure never started");
        Assert.Empty(diverged);
    }

    [Fact]
    public void TwelveN21_VcoaE75L_ClimbCeilingIsTheFitFromLiftoff()
    {
        AircraftState ac = Cleared("12N", "I L J 21 SAX E75L", "CTO VCOA21");
        var wrong = new List<string>();
        var heldIn = new HashSet<string>();
        int onTheClimb = 0;
        double maxIas = 0;

        Fly(
            ac,
            t =>
            {
                if ((!ac.IsOnGround) && (ac.Altitude < 1800))
                {
                    maxIas = Math.Max(maxIas, ac.IndicatedAirspeed);
                    Phase? current = ac.Phases!.CurrentPhase;
                    if (current is TakeoffPhase or InitialClimbPhase)
                    {
                        heldIn.Add(current.GetType().Name);
                        if ((ac.Targets.SpeedCeiling is not { } held) || (Math.Abs(held - 156) > 1))
                        {
                            wrong.Add($"t={t}: {current.GetType().Name} alt {ac.Altitude:F0} ceiling {ac.Targets.SpeedCeiling}");
                        }
                    }
                }

                if (
                    (ac.Phases!.CurrentPhase is not DepartureProcedurePhase phase)
                    || (phase.ActiveLegIndex >= phase.Legs.Count)
                    || (phase.Legs[phase.ActiveLegIndex].Type != ProcedureLegType.ClimbOverAirport)
                )
                {
                    return onTheClimb > 0;
                }

                if ((!ac.IsOnGround) && (ac.Altitude < 1800))
                {
                    onTheClimb++;
                    heldIn.Add(nameof(DepartureProcedurePhase));
                    if ((ac.Targets.SpeedCeiling is not { } held) || (Math.Abs(held - 156) > 1))
                    {
                        wrong.Add($"t={t}: procedure alt {ac.Altitude:F0} ceiling {ac.Targets.SpeedCeiling}");
                    }
                }

                return false;
            }
        );

        Assert.True(onTheClimb > 0, "setup: the climb over the airport never flew below 1800 ft");
        Assert.Equal([nameof(DepartureProcedurePhase), nameof(InitialClimbPhase), nameof(TakeoffPhase)], heldIn.Order());
        Assert.Empty(wrong);
        Assert.True(maxIas <= 157.5, $"flew {maxIas:F1} KIAS below 1800 ft under the 156 KIAS fit ceiling");
    }

    [Fact]
    public void Iza8_E75L_SpdnIsFlownOverTheLimit() => AssertForcedSpeedFlownOverTheLimit("SPDN 200");

    [Fact]
    public void Iza8_E75L_SpeedfIsFlownOverTheLimit() => AssertForcedSpeedFlownOverTheLimit("SPEEDF 200");

    [Fact]
    public void Iza8_E75L_SpdAboveTheLimitIsRefused_InTheTakeoffAndTheInitialClimb()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        CommandResult? inTheTakeoff = null;
        CommandResult? inTheInitialClimb = null;

        Fly(
            ac,
            t =>
            {
                Phase? current = ac.Phases!.CurrentPhase;
                if ((inTheTakeoff is null) && (current is TakeoffPhase) && (!ac.IsOnGround))
                {
                    inTheTakeoff = Send(ac, "SPD 200");
                }

                if ((inTheInitialClimb is null) && (current is InitialClimbPhase))
                {
                    inTheInitialClimb = Send(ac, "SPD 200");
                }

                return (inTheInitialClimb is not null) || (current is DepartureProcedurePhase);
            }
        );

        Assert.True(inTheTakeoff is not null, "setup: the takeoff never flew airborne");
        Assert.False(inTheTakeoff.Success, "SPD 200 above the 150 KIAS limit was accepted in the takeoff");
        Assert.Equal("Unable, departure procedure speed limit 150 knots", inTheTakeoff.Message);
        Assert.True(inTheInitialClimb is not null, "setup: the initial climb never flew");
        Assert.False(inTheInitialClimb.Success, "SPD 200 above the 150 KIAS limit was accepted in the initial climb");
        Assert.Equal("Unable, departure procedure speed limit 150 knots", inTheInitialClimb.Message);
    }

    [Fact]
    public void Iza8_E75L_ExactSpdAtTheLimit_IsFlownWithNoCeiling_UntilResumeNormalSpeed()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        DepartureProcedurePhase phase = FlyIntoTheProcedure(ac, 5);
        Assert.True(Send(ac, "SPD 150").Success);
        var notExact = new List<string>();
        int ticks = 0;

        Fly(
            ac,
            t =>
            {
                Assert.True(phase.SpeedLimitKts == 150, $"setup: the limit ended {ticks} s after SPD 150");
                ControlTargets targets = ac.Targets;
                // What the say-speed readback and the scenario exporter read: an assignment equal to neither bound is exact.
                if ((targets.SpeedCeiling is not null) || (targets.AssignedSpeed != 150) || (targets.SpeedFloor == targets.AssignedSpeed))
                {
                    notExact.Add($"t={t}: assigned {targets.AssignedSpeed} floor {targets.SpeedFloor} ceiling {targets.SpeedCeiling}");
                }

                return ++ticks >= 15;
            }
        );

        Assert.Empty(notExact);
        Assert.True(Send(ac, "RNS").Success);
        double? ceilingAfterResume = -1;
        Fly(
            ac,
            _ =>
            {
                ceilingAfterResume = ac.Targets.SpeedCeiling;
                return true;
            }
        );
        Assert.Equal(150, ceilingAfterResume);
    }

    [Fact]
    public void Iza8_E75L_CrossingSpeedUnderTheLimit_ThenAHeading_PutsBackThePreLimitCeiling()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        double? prior = ac.Targets.SpeedCeiling;
        DepartureProcedurePhase phase = FlyIntoTheProcedure(ac, 5);
        Assert.Equal(150, ac.Targets.SpeedCeiling);
        Assert.True(Send(ac, $"CFIX {CrossingFix(phase)} 100 140").Success);
        Assert.True(Send(ac, "FH 300").Success);
        double? ceilingAfterTheHeading = ac.Targets.SpeedCeiling;
        double? ceilingNextTick = -1;
        Fly(
            ac,
            _ =>
            {
                ceilingNextTick = ac.Targets.SpeedCeiling;
                return true;
            }
        );

        Assert.Null(prior);
        Assert.Equal(prior, ceilingAfterTheHeading);
        Assert.Equal(prior, ceilingNextTick);
    }

    [Fact]
    public void Iza8_E75L_CrossingSpeedAboveTheLimit_AtTheLimitedLegsFix_IsRefused()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        FlyIntoTheProcedure(ac, 5);

        CommandResult result = Send(ac, "CFIX ORCUT 100 200");

        Assert.False(result.Success, "a crossing speed above the 150 KIAS limit at the limited leg's fix was accepted");
        Assert.Equal("Unable, departure procedure speed limit 150 knots", result.Message);
    }

    [Fact]
    public void Iza8_E75L_CrossingSpeedAboveTheLimit_OnTheRouteBeyondTheProcedure_IsAccepted_UnderTheLimit()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        DepartureProcedurePhase phase = FlyIntoTheProcedure(ac, 5);

        CommandResult result = Send(ac, $"CFIX {CrossingFix(phase)} 100 200");
        double? ceilingNextTick = -1;
        Fly(
            ac,
            _ =>
            {
                ceilingNextTick = ac.Targets.SpeedCeiling;
                return true;
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.Equal(150, ceilingNextTick);
    }

    [Fact]
    public void Iza8_E75L_CrossingSpeedAboveTheLimit_AirborneInTheTakeoff_IsRefused_AndTheProcedureStays()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        CommandResult? result = null;
        string? fix = null;

        Fly(
            ac,
            _ =>
            {
                if ((ac.IsOnGround) || (ac.Phases!.CurrentPhase is not TakeoffPhase))
                {
                    return !ac.IsOnGround;
                }

                Assert.Equal(150, ac.Targets.SpeedCeiling);
                // A fix on the route after the procedure: accepting a crossing here would clear the takeoff and the climb behind it.
                fix = Assert.Single(ac.Phases.Phases.OfType<InitialClimbPhase>()).DepartureRoute.Last().Name;
                result = Send(ac, $"CFIX {fix} 100 200");
                return true;
            }
        );

        Assert.True(result is not null, "setup: the takeoff never flew airborne");
        Assert.False(result.Success, $"a crossing at {fix} above the 150 KIAS limit was accepted in the takeoff");
        Assert.Equal("Unable, departure procedure speed limit 150 knots", result.Message);
        Assert.Equal(150, ac.Targets.SpeedCeiling);
        Assert.IsType<TakeoffPhase>(ac.Phases!.CurrentPhase);
        Assert.Contains(ac.Phases.Phases, p => (p is InitialClimbPhase { Status: PhaseStatus.Pending }));
    }

    [Fact]
    public void Iza8_E75L_CrossingSpeedAtTheLimit_LeavesNoCeilingEqualToTheAssignment()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        DepartureProcedurePhase phase = FlyIntoTheProcedure(ac, 5);
        Assert.Equal(150, ac.Targets.SpeedCeiling);
        Assert.True(Send(ac, $"CFIX {CrossingFix(phase)} 100 150").Success);
        var equal = new List<string>();
        int ticks = 0;

        Fly(
            ac,
            t =>
            {
                Assert.True(phase.SpeedLimitKts == 150, $"setup: the limit ended {ticks} s after the crossing");
                if ((ac.Targets.AssignedSpeed is { } assigned) && (ac.Targets.SpeedCeiling == assigned))
                {
                    equal.Add($"t={t}: assigned {assigned} ceiling {ac.Targets.SpeedCeiling}");
                }

                return ++ticks >= 15;
            }
        );

        Assert.Empty(equal);
    }

    [Fact]
    public void Iza8_E75L_RouteAmendedInTheTakeoff_PutsBackThePreLimitCeilingAtTheRelease() =>
        AssertAmendedInTheTakeoffPutsBackThePreLimitCeiling(DepartureClearanceHandler.RefreshPendingInitialClimbPhases);

    [Fact]
    public void Iza8_E75L_FiledAltitudeAmendedInTheTakeoff_PutsBackThePreLimitCeilingAtTheRelease() =>
        AssertAmendedInTheTakeoffPutsBackThePreLimitCeiling(DepartureClearanceHandler.RefreshPendingInitialClimbCruiseAltitude);

    [Fact]
    public void Iza8_E75L_InitialClimbSnapshotUnderTheLiftoffLimit_RoundTripsEveryHoldField()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        Fly(
            ac,
            _ =>
            {
                if (ac.IsOnGround)
                {
                    // A ceiling standing before the liftoff, saved as the limit's prior.
                    ac.Targets.SpeedCeiling = 250;
                }

                return (!ac.IsOnGround) || (ac.Phases!.CurrentPhase is not TakeoffPhase);
            }
        );
        InitialClimbPhase climb = Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());
        JsonNode node = Assert.IsType<JsonNode>(
            JsonNode.Parse(JsonSerializer.Serialize(Assert.IsType<InitialClimbPhaseDto>(climb.ToSnapshot()), RecordingJsonOptions.Default)),
            exactMatch: false
        );
        Assert.Equal(150, (double?)node["OdpSpeedLimitKts"]);
        Assert.Equal(250, (double?)node["OdpPriorSpeedCeilingKts"]);
        Assert.Equal(150, (double?)node["OdpOwnedSpeedCeilingKts"]);
        // Not reachable together with a held limit in flight; set here so every field is non-default.
        node["OdpSpeedLimitCancelled"] = true;
        InitialClimbPhaseDto dto = Assert.IsType<InitialClimbPhaseDto>(
            JsonSerializer.Deserialize<InitialClimbPhaseDto>(node.ToJsonString(), RecordingJsonOptions.Default)
        );
        string expected = JsonSerializer.Serialize(dto, RecordingJsonOptions.Default);

        string restored = JsonSerializer.Serialize(
            Assert.IsType<InitialClimbPhaseDto>(InitialClimbPhase.FromSnapshot(dto).ToSnapshot()),
            RecordingJsonOptions.Default
        );

        Assert.Contains("OdpSpeedLimitCancelled", expected, StringComparison.Ordinal);
        Assert.Equal(expected, restored);
    }

    [Fact]
    public void Iza8_E75L_HoldsTheLimitAsTheSpeedCeilingFromLiftoffToTheProcedure()
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        double defaultSpeed = AircraftPerformance.DefaultSpeed("E75L", AircraftCategorization.Categorize("E75L"), 1_000, 5_000);
        _output.WriteLine($"E75L default speed climbing through 1000 ft: {defaultSpeed:F0} KIAS");
        Assert.True(defaultSpeed > 150, $"setup: the E75L's default speed at 1000 ft is {defaultSpeed:F0} KIAS, not above the limit");
        var wrong = new List<string>();
        bool airborne = false;
        double maxIas = 0;

        Fly(
            ac,
            t =>
            {
                if (ac.Phases!.CurrentPhase is DepartureProcedurePhase)
                {
                    return true;
                }

                airborne |= !ac.IsOnGround;
                if (!airborne)
                {
                    return false;
                }

                maxIas = Math.Max(maxIas, ac.IndicatedAirspeed);
                if (ac.Targets.SpeedCeiling != 150)
                {
                    wrong.Add($"t={t} in {ac.Phases.CurrentPhase?.Name} at {ac.Altitude:F0} ft: ceiling {ac.Targets.SpeedCeiling}");
                }

                return false;
            }
        );

        Assert.True(airborne, "setup: the aircraft never lifted off");
        Assert.Empty(wrong);
        Assert.True(maxIas <= 150.5, $"flew {maxIas:F1} KIAS from liftoff to the procedure under the 150 KIAS limit");
    }

    private void AssertForcedSpeedFlownOverTheLimit(string command)
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        DepartureProcedurePhase phase = FlyIntoTheProcedure(ac, 5);
        Assert.Equal(150, phase.SpeedLimitKts);
        Assert.True(Send(ac, command).Success);
        double maxUnderTheLimit = 0;

        Fly(
            ac,
            t =>
            {
                if ((phase.SpeedLimitKts is null) || (phase.Status != PhaseStatus.Active))
                {
                    return true;
                }

                maxUnderTheLimit = Math.Max(maxUnderTheLimit, ac.IndicatedAirspeed);
                return t >= 60;
            }
        );

        Assert.True(maxUnderTheLimit > 160, $"{command} flew no faster than {maxUnderTheLimit:F1} KIAS under the 150 KIAS limit");
    }

    /// <summary>
    /// Amends the flight plan (<paramref name="amend"/>, which rebuilds the pending initial climb) airborne in the takeoff, then
    /// flies to the limit's release: the ceiling is then the one before the liftoff.
    /// </summary>
    private void AssertAmendedInTheTakeoffPutsBackThePreLimitCeiling(Action<AircraftState> amend)
    {
        AircraftState ac = Cleared("KIZA", "I L J 8 GVO E75L", "CTO ODP8");
        var watch = new LimitWatch();
        double? prior = -1;
        bool amended = false;
        double? ceilingAtRelease = -1;

        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                if (ac.IsOnGround)
                {
                    prior = ac.Targets.SpeedCeiling;
                    return false;
                }

                if ((!amended) && (ac.Phases!.CurrentPhase is TakeoffPhase))
                {
                    Assert.Equal(150, ac.Targets.SpeedCeiling);
                    amend(ac);
                    amended = true;
                }

                if (watch.ReleasedAt == t)
                {
                    ceilingAtRelease = ac.Targets.SpeedCeiling;
                    return true;
                }

                return false;
            }
        );

        _output.WriteLine($"prior {prior}, released at {watch.ReleasedAt} with ceiling {ceilingAtRelease}");
        Assert.True(amended, "setup: the takeoff never flew airborne");
        Assert.True(watch.ReleasedAt is not null, $"the limit was never held and released (held: {watch.Held})");
        Assert.Equal(prior, ceilingAtRelease);
    }

    /// <summary>Flies until the departure procedure has flown <paramref name="seconds"/> seconds; the procedure.</summary>
    private static DepartureProcedurePhase FlyIntoTheProcedure(AircraftState ac, int seconds)
    {
        var watch = new LimitWatch();
        Fly(
            ac,
            t =>
            {
                watch.Observe(ac, t);
                return (watch.Phase is not null) && (t - watch.StartedAt >= seconds);
            }
        );
        return Assert.IsType<DepartureProcedurePhase>(watch.Phase);
    }

    /// <summary>The first fix of the route after the coded legs that no coded leg ends at: one a crossing there stamps.</summary>
    private string CrossingFix(DepartureProcedurePhase phase)
    {
        string fix = phase.PostRoute.First(f => !phase.Legs.Exists(l => l.FixName == f.Name)).Name;
        _output.WriteLine($"post-route {string.Join(" ", phase.PostRoute.Select(f => f.Name))}: crossing at {fix}");
        return fix;
    }

    /// <summary>The departure procedure the aircraft flies and when its speed limit is held and released (the tick it reads null).</summary>
    private sealed class LimitWatch
    {
        public DepartureProcedurePhase? Phase { get; private set; }

        public int StartedAt { get; private set; } = -1;

        public bool Held { get; private set; }

        public int? ReleasedAt { get; private set; }

        public void Observe(AircraftState ac, int t)
        {
            if ((Phase is null) && (ac.Phases!.CurrentPhase is DepartureProcedurePhase phase))
            {
                Phase = phase;
                StartedAt = t;
            }

            if ((Phase is null) || (ReleasedAt is not null))
            {
                return;
            }

            if (Phase.SpeedLimitKts is not null)
            {
                Held = true;
            }
            else if (Held)
            {
                ReleasedAt = t;
            }
        }
    }

    private AircraftState Cleared(string airport, string spawn, string cto)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        CommandResult result = CommandDispatcher.Dispatch(
            Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(cto).Value),
            ac,
            TestDispatch.Context(new Random(1))
        );
        _output.WriteLine($"{cto}: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        return ac;
    }

    private CommandResult Send(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            Assert.IsType<CompoundCommand>(parsed.Value),
            ac,
            TestDispatch.Context(new Random(1))
        );
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static PhaseContext Context(AircraftState ac)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        return new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
    }

    /// <summary>
    /// Flies the aircraft one second a tick, running <paramref name="afterPhases"/> with the tick's second after its phases and
    /// before its physics, until it returns true or <see cref="MaxSeconds"/> have passed, for the test's own assertions to say what never
    /// happened.
    /// </summary>
    private static void Fly(AircraftState ac, Func<int, bool> afterPhases)
    {
        PhaseContext ctx = Context(ac);
        for (int t = 0; t < MaxSeconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            if (afterPhases(t))
            {
                return;
            }

            FlightPhysics.Update(ac, 1.0);
        }
    }

    /// <summary>The aircraft's cross-track distance from a course-to-fix leg's course line through its fix; NaN for another leg.</summary>
    private static double CrossTrackNm(AircraftState ac, ProcedureLeg leg) =>
        ((leg.FixPosition is { } fix) && (leg.CourseMagnetic is { } course))
            ? GeoMath.SignedCrossTrackDistanceNm(ac.Position, fix, new MagneticHeading(course).ToTrue(ac.Declination))
            : double.NaN;

    private static bool SameFlight(AircraftState a, AircraftState b) =>
        (a.IndicatedAirspeed == b.IndicatedAirspeed) && (a.Altitude == b.Altitude) && (a.Targets.SpeedCeiling == b.Targets.SpeedCeiling);
}
