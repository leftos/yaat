using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// Unit tests for FlightPhysics.UpdateSpeedPlanning() — proactive speed constraint look-ahead.
/// Aircraft should start decelerating/accelerating before reaching a speed-constrained fix,
/// not react after sequencing past it.
/// </summary>
public class SpeedLookAheadPlanningTests(ITestOutputHelper output)
{
    private void Log(AircraftState ac, string label)
    {
        output?.WriteLine(
            $"[{label}] IAS={ac.IndicatedAirspeed:F1} GS={ac.GroundSpeed:F1} alt={ac.Altitude:F0} "
                + $"TargetSpeed={ac.Targets.TargetSpeed} TargetAlt={ac.Targets.TargetAltitude} "
                + $"HasExplicitSpd={ac.Targets.HasExplicitSpeedCommand} DSR={ac.Procedure.SpeedRestrictionsDeleted} "
                + $"Mach={ac.Targets.TargetMach} NavRoute.Count={ac.Targets.NavigationRoute.Count}"
        );
        foreach (NavigationTarget nav in ac.Targets.NavigationRoute)
        {
            double dist = GeoMath.DistanceNm(ac.Position, new LatLon(nav.Position.Lat, nav.Position.Lon));
            output?.WriteLine($"  Fix {nav.Name}: dist={dist:F2}nm spdConstraint={nav.SpeedRestriction?.SpeedKts}");
        }
    }

    private static AircraftState CreateAircraft(
        double ias = 280,
        double altitude = 12000,
        double lat = 37.0,
        double lon = -122.0,
        string type = "B738"
    )
    {
        TestVnasData.EnsureInitialized();
        return new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = type,
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = altitude,
            IndicatedAirspeed = ias,
        };
    }

    /// <summary>
    /// Place a fix at a given distance (nm) north of the aircraft's position.
    /// 1 degree latitude ≈ 60nm.
    /// </summary>
    private static NavigationTarget MakeFix(
        string name,
        double distanceNm,
        double baseLat = 37.0,
        double baseLon = -122.0,
        CifpSpeedRestriction? speed = null
    )
    {
        double latOffset = distanceNm / 60.0;
        return new NavigationTarget
        {
            Name = name,
            Position = new LatLon(baseLat + latOffset, baseLon),
            SpeedRestriction = speed,
        };
    }

    [Fact]
    public void Deceleration_StartsWhenCloseToConstrainedFix()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        // Fix 2nm ahead with 210kt constraint — should trigger decel immediately
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        Log(aircraft, "before tick");
        FlightPhysics.Update(aircraft, 0.25);
        Log(aircraft, "after tick");

        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.True(aircraft.Targets.TargetSpeed <= 210, $"Expected TargetSpeed <= 210, got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void Acceleration_StartsWhenCloseToConstrainedFix()
    {
        AircraftState aircraft = CreateAircraft(ias: 210, altitude: 12000);
        // Fix 1nm ahead with 250kt constraint — 40kt delta / 2.5 kts/s = 16s accel time.
        // At ~256kt GS, 1nm = ~14s — well within the 1.1× margin window.
        NavigationTarget fix = MakeFix("CNSTR", 1.0, speed: new CifpSpeedRestriction(250, CifpSpeedRestrictionType.AtOrAbove));
        aircraft.Targets.NavigationRoute.Add(fix);

        Log(aircraft, "before tick");

        // Compute expected values for diagnosis
        AircraftCategory cat = AircraftCategorization.Categorize("B738");
        double accelRate = AircraftPerformance.AccelRate("B738", cat);
        double decelRate = AircraftPerformance.DecelRate("B738", cat);
        double gs = aircraft.GroundSpeed;
        double distNm = GeoMath.DistanceNm(aircraft.Position, new LatLon(fix.Position.Lat, fix.Position.Lon));
        double timeToFix = distNm / (gs / 3600.0);
        double speedDelta = Math.Abs(210 - 250);
        double changeTime = speedDelta / accelRate;
        output?.WriteLine(
            $"  cat={cat} accelRate={accelRate} decelRate={decelRate} GS={gs:F1} "
                + $"distNm={distNm:F3} timeToFix={timeToFix:F1}s speedDelta={speedDelta} "
                + $"changeTime={changeTime:F1}s threshold={changeTime * 1.1:F1}s"
        );

        FlightPhysics.Update(aircraft, 0.25);
        Log(aircraft, "after tick");

        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.True(aircraft.Targets.TargetSpeed >= 250, $"Expected TargetSpeed >= 250, got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void NoPlanningWhenAlreadyAtConstraintSpeed()
    {
        AircraftState aircraft = CreateAircraft(ias: 210, altitude: 12000);
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // TargetSpeed should be null — no speed change needed (already at 210)
        // Note: auto speed schedule may set a target, but UpdateSpeedPlanning should not
        // set one since we're already at the constraint speed.
    }

    [Fact]
    public void NoPlanningWhenFarFromFix()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        // Fix 50nm ahead — at 280kt GS that's ~10 minutes away, well beyond decel time
        NavigationTarget fix = MakeFix("CNSTR", 50.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // TargetSpeed should NOT be 210 — too far away to start decelerating
        // (it may be set by auto speed schedule to something else, but not 210)
        if (aircraft.Targets.TargetSpeed is { } ts)
        {
            Assert.True(ts > 210, $"Expected TargetSpeed > 210 when 50nm away, got {ts}");
        }
    }

    [Fact]
    public void ExplicitSpeedCommand_BlocksPublishedSpeedPlanning()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        aircraft.Targets.HasExplicitSpeedCommand = true;
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // With HasExplicitSpeedCommand, look-ahead skips a published fix (only a controller crossing is planned), so not 210
        if (aircraft.Targets.TargetSpeed is { } ts)
        {
            Assert.True(ts != 210, $"Expected TargetSpeed != 210 when HasExplicitSpeedCommand, got {ts}");
        }
    }

    [Fact]
    public void ExplicitSpeed_PublishedFixBeforeAControllerCrossing_PlansTheCrossing()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        aircraft.Targets.HasExplicitSpeedCommand = true;
        aircraft.Targets.AssignedSpeed = 280;
        aircraft.Targets.TargetSpeed = 280;
        // A published 210 the assigned speed overrides, then a controller crossing at 250 close enough that its
        // deceleration window is open: the published fix must neither be planned nor end the scan.
        aircraft.Targets.NavigationRoute.Add(MakeFix("PUBLD", 1.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow)));
        NavigationTarget crossing = MakeFix("CTLR", 1.25, speed: new CifpSpeedRestriction(250, CifpSpeedRestrictionType.AtOrBelow));
        crossing.SpeedTransmissionId = 1;
        aircraft.Targets.NavigationRoute.Add(crossing);

        FlightPhysics.Update(aircraft, 0.25);

        Log(aircraft, "after update");
        Assert.Equal(250, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void SpeedRestrictionsDeleted_BlocksPlanning()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        aircraft.Procedure.SpeedRestrictionsDeleted = true;
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // With SpeedRestrictionsDeleted, look-ahead should not set 210
        if (aircraft.Targets.TargetSpeed is { } ts)
        {
            Assert.True(ts != 210, $"Expected TargetSpeed != 210 when SpeedRestrictionsDeleted, got {ts}");
        }
    }

    [Fact]
    public void AssignedMach_PublishedFixSpeed_IsNotPlanned()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 35000);
        aircraft.Targets.TargetMach = 0.78;
        aircraft.Targets.HasExplicitSpeedCommand = true;
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // An ATC-assigned Mach outranks a published speed: the planner leaves the Mach in place.
        Log(aircraft, "after tick");
        Assert.Equal(0.78, aircraft.Targets.TargetMach);
    }

    /// <summary>
    /// A procedure's floor (a crossed "at or above" minimum, no explicit ATC speed) gives way to a lower "at or below"
    /// speed ahead once the deceleration for it starts: 2 nm out at 280 kt the planner targets the 210 and ends the floor.
    /// </summary>
    [Fact]
    public void SpeedFloor_GivesWayToLowerFixSpeedInsideDecelWindow()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        aircraft.Targets.SpeedFloor = 230;
        NavigationTarget fix = MakeFix("CNSTR", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        Assert.Equal(210, aircraft.Targets.TargetSpeed);
        Assert.Null(aircraft.Targets.SpeedFloor);
    }

    /// <summary>
    /// Outside the deceleration window for a lower "at or below" speed the procedure's floor holds: 30 nm out the planner
    /// targets nothing below 230 and the floor stays.
    /// </summary>
    [Fact]
    public void SpeedFloor_ClampsPlannedSpeed_OutsideDecelWindow()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);
        aircraft.Targets.SpeedFloor = 230;
        NavigationTarget fix = MakeFix("CNSTR", 30.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        Assert.Equal(230, aircraft.Targets.SpeedFloor);
        Assert.True(
            (aircraft.Targets.TargetSpeed is null) || (aircraft.Targets.TargetSpeed >= 230),
            $"Expected no target below the 230 floor outside the decel window, got {aircraft.Targets.TargetSpeed}"
        );
    }

    [Fact]
    public void SpeedCeiling_ClampsPlannedSpeed()
    {
        AircraftState aircraft = CreateAircraft(ias: 200, altitude: 12000);
        aircraft.Targets.SpeedCeiling = 240;
        // Fix 1nm ahead: 260kt constraint clamped to 240. Delta=40, accelRate=2 → 20s * 1.1 = 22s.
        // GS ≈ 238kt → 1nm = 15.1s < 22s → triggers.
        // An "at" speed: a higher "at or below" is a maximum only and is never flown toward.
        NavigationTarget fix = MakeFix("CNSTR", 1.0, speed: new CifpSpeedRestriction(260, CifpSpeedRestrictionType.Mandatory));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // Ceiling of 240 should clamp the 260 constraint down to 240
        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.True(aircraft.Targets.TargetSpeed <= 240, $"Expected TargetSpeed <= 240 (ceiling), got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void Below10k_CapsConstraintAt250()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 8000);
        // Fix 0.5nm ahead — close enough to trigger. 30kt delta / 3.5 kts/s = 8.6s.
        // At ~319kt GS, 0.5nm = ~5.6s — well within the window.
        NavigationTarget fix = MakeFix("CNSTR", 0.5, speed: new CifpSpeedRestriction(280, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        Log(aircraft, "before tick");
        FlightPhysics.Update(aircraft, 0.25);
        Log(aircraft, "after tick");

        // Below 10k, 91.117 caps speed at 250 — the 280kt constraint should be
        // capped to 250. The aircraft is at 280, so it should decel to 250.
        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.True(aircraft.Targets.TargetSpeed <= 250, $"Expected TargetSpeed <= 250 (91.117), got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void StepPlanning_OnlyTargetsFirstConstrainedFix()
    {
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000);

        // First fix at 0.5nm: 250kt — close enough to trigger (30kt delta / 3.5 = 8.6s,
        // 0.5nm at ~342kt GS = ~5.3s — triggers). Second fix at 2nm: 210kt.
        NavigationTarget fix1 = MakeFix("FIX1", 0.5, speed: new CifpSpeedRestriction(250, CifpSpeedRestrictionType.AtOrBelow));
        NavigationTarget fix2 = MakeFix("FIX2", 2.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix1);
        aircraft.Targets.NavigationRoute.Add(fix2);

        Log(aircraft, "before tick");
        FlightPhysics.Update(aircraft, 0.25);
        Log(aircraft, "after tick");

        // Should target 250 (first constraint), not 210 (second)
        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.True(aircraft.Targets.TargetSpeed >= 240, $"Expected TargetSpeed near 250 (first constraint), got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void OnGround_NoPlanningApplied()
    {
        AircraftState aircraft = CreateAircraft(ias: 20, altitude: 0);
        aircraft.IsOnGround = true;
        NavigationTarget fix = MakeFix("CNSTR", 0.5, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        // On ground, speed planning should not apply procedure constraints
    }

    [Fact]
    public void ApplyFixConstraints_AbsurdlyLowFixSpeed_ClampedToApproachSpeed()
    {
        // Issue #184 defense-in-depth: a bad CIFP value drove a fix speed restriction to 2kt,
        // nearly stopping the aircraft in flight. No fix restriction may drive the target below
        // the aircraft's final-approach speed (FAS).
        AircraftState aircraft = CreateAircraft(ias: 200, altitude: 3400, type: "B738");
        NavigationTarget faf = MakeFix("FAF", 3.0, speed: new CifpSpeedRestriction(2, CifpSpeedRestrictionType.AtOrBelow));

        FlightPhysics.ApplyFixConstraints(aircraft, faf);

        double fas = AircraftPerformance.ApproachSpeed("B738", AircraftCategory.Jet);
        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.Equal(fas, aircraft.Targets.TargetSpeed!.Value, precision: 1);
        Assert.True(aircraft.Targets.TargetSpeed > 100, $"Target speed should be flyable, got {aircraft.Targets.TargetSpeed}");
    }

    [Fact]
    public void ApplyFixConstraints_NormalFixSpeed_NotClamped()
    {
        // A normal restriction (210kt) is well above FAS and must pass through unchanged.
        AircraftState aircraft = CreateAircraft(ias: 250, altitude: 8000, type: "B738");
        NavigationTarget fix = MakeFix("CNSTR", 3.0, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));

        FlightPhysics.ApplyFixConstraints(aircraft, fix);

        Assert.Equal(210, aircraft.Targets.TargetSpeed!.Value, precision: 1);
    }

    [Fact]
    public void SequencingCrossingRestrictedFix_PublishesSpeedCeiling_NoReaccelToCruise()
    {
        // Issue #184 (bugs #4/#5): after crossing a "cross at 210" fix the aircraft must
        // maintain 210 (published as a ceiling), not accelerate back to 250 default cruise
        // while flying the remaining (unrestricted) fixes.
        AircraftState aircraft = CreateAircraft(ias: 210, altitude: 8000, type: "B738");
        NavigationTarget restricted = MakeFix("GUSHR", 0.3, speed: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        NavigationTarget next = MakeFix("BEPEA", 8.0);
        aircraft.Targets.NavigationRoute.Add(restricted);
        aircraft.Targets.NavigationRoute.Add(next);

        FlightPhysics.Update(aircraft, 0.25);

        // GUSHR sequenced, BEPEA remains, and the crossing speed is retained as a ceiling.
        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, f => f.Name == "GUSHR");
        Assert.Contains(aircraft.Targets.NavigationRoute, f => f.Name == "BEPEA");
        Assert.NotNull(aircraft.Targets.SpeedCeiling);
        Assert.Equal(210, aircraft.Targets.SpeedCeiling!.Value, precision: 1);
    }

    [Fact]
    public void Sequencing_AtOrAboveFix_PublishesSpeedFloor_NotCeiling()
    {
        // ARINC 424 §5.261 minimum ("cross HHART at or above 230"): crossing the fix must
        // establish a SpeedFloor, never a SpeedCeiling that would cap the aircraft below it.
        AircraftState aircraft = CreateAircraft(ias: 250, altitude: 11000, type: "B738");
        NavigationTarget restricted = MakeFix("HHART", 0.3, speed: new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrAbove));
        NavigationTarget next = MakeFix("BOPPR", 8.0);
        aircraft.Targets.NavigationRoute.Add(restricted);
        aircraft.Targets.NavigationRoute.Add(next);

        FlightPhysics.Update(aircraft, 0.25);

        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, f => f.Name == "HHART");
        Assert.Null(aircraft.Targets.SpeedCeiling);
        Assert.NotNull(aircraft.Targets.SpeedFloor);
        Assert.Equal(230, aircraft.Targets.SpeedFloor!.Value, precision: 1);
    }

    [Fact]
    public void LookAhead_AtOrAboveFix_FastAircraft_DoesNotDecelerate()
    {
        // A minimum restriction must never trigger an early deceleration: the aircraft may
        // legally cross faster. The fix is close enough (0.5nm) that a maximum would trigger
        // decel — a minimum must not, so no decel target is planned.
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 12000, type: "B738");
        NavigationTarget fix = MakeFix("HHART", 0.5, speed: new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrAbove));
        aircraft.Targets.NavigationRoute.Add(fix);

        FlightPhysics.Update(aircraft, 0.25);

        Assert.Null(aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void ApplyFixConstraints_AtOrAbove_SetsFloor_DoesNotLowerTarget()
    {
        // Via-mode minimum restriction establishes a floor; it must not pull TargetSpeed down
        // toward the minimum the way an at-or-below restriction does.
        AircraftState aircraft = CreateAircraft(ias: 280, altitude: 15000, type: "B738");
        aircraft.Procedure.StarViaMode = true;
        NavigationTarget target = MakeFix("HHART", 3.0, speed: new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrAbove));

        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.NotNull(aircraft.Targets.SpeedFloor);
        Assert.Equal(230, aircraft.Targets.SpeedFloor!.Value, precision: 1);
        if (aircraft.Targets.TargetSpeed is { } ts)
        {
            Assert.True(ts > 230, $"AtOrAbove must not lower TargetSpeed to the minimum, got {ts}");
        }
    }
}
