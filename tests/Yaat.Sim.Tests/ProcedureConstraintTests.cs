using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

public class ProcedureConstraintTests
{
    private static AircraftState CreateAircraft(double altitude = 5000, double ias = 250)
    {
        return new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = altitude,
            IndicatedAirspeed = ias,
        };
    }

    private static NavigationTarget MakeTarget(CifpAltitudeRestriction? alt = null, CifpSpeedRestriction? spd = null)
    {
        return new NavigationTarget
        {
            Name = "TESTFIX",
            Position = new LatLon(37.5, -122.0),
            AltitudeRestriction = alt,
            SpeedRestriction = spd,
        };
    }

    [Fact]
    public void SidViaMode_AtOrAbove_ClimbsToRestriction()
    {
        AircraftState aircraft = CreateAircraft(altitude: 3000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void SidViaMode_AtOrAbove_AlreadyAbove_NoChange()
    {
        AircraftState aircraft = CreateAircraft(altitude: 7000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Null(aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ClimbViaExceptMaintain_CapsAltitude()
    {
        AircraftState aircraft = CreateAircraft(altitude: 3000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";
        // The state "CVIA 100" leaves: its "except maintain" and the climb via's top altitude.
        aircraft.Procedure.SidViaCeiling = 10000;
        aircraft.Procedure.ClimbViaTargetFt = 10000;

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 15000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void StarViaMode_AtOrBelow_DescendsToRestriction()
    {
        AircraftState aircraft = CreateAircraft(altitude: 15000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 12000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(12000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void StarViaMode_AtOrBelow_AlreadyBelow_NoChange()
    {
        AircraftState aircraft = CreateAircraft(altitude: 10000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 12000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Null(aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void StarViaMode_AtOrAbove_DescendsToRestriction()
    {
        AircraftState aircraft = CreateAircraft(altitude: 9000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // STAR via mode: AtOrAbove 5000 means "descend to 5000" (the depicted altitude)
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void StarViaMode_WithFloor_PreventsOverDescent()
    {
        AircraftState aircraft = CreateAircraft(altitude: 15000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";
        aircraft.Procedure.StarViaFloor = 10000;

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 8000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ViaMode_AtRestriction_SetsExactAltitude()
    {
        AircraftState aircraft = CreateAircraft(altitude: 5000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 8000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(8000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ViaMode_BetweenRestriction_TooHigh_DescendsToLower()
    {
        AircraftState aircraft = CreateAircraft(altitude: 15000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 12000, 10000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // STAR via: always target lower bound — upper is permissiveness
        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ViaMode_BetweenRestriction_TooLow_ClimbsToUpper()
    {
        AircraftState aircraft = CreateAircraft(altitude: 8000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 12000, 10000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // SID via: target upper bound — pilots want to get high fast
        Assert.Equal(12000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ViaMode_BetweenRestriction_WithinRange_DescendsToLowerBound()
    {
        AircraftState aircraft = CreateAircraft(altitude: 11000);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        NavigationTarget target = MakeTarget(alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 12000, 10000));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // STAR via mode: when within range, target the lower bound to continue descent
        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void SpeedRestriction_Applied()
    {
        AircraftState aircraft = CreateAircraft();
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(spd: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(210, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void NoViaMode_PublishedAltitudeNotInForce_SpeedStillApplied()
    {
        AircraftState aircraft = CreateAircraft(altitude: 3000);
        // No via mode set: a published altitude is not in force (AIM 5-2-9.h.6(c), 5-4-1.a.2), while its published speed
        // still applies
        double? targetBefore = aircraft.Targets.TargetAltitude;

        NavigationTarget target = MakeTarget(
            alt: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 8000),
            spd: new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow)
        );
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(targetBefore, aircraft.Targets.TargetAltitude);
        Assert.Equal(210, aircraft.Targets.TargetSpeed);
    }

    // --- 14 CFR 91.117: 250 KIAS below 10,000 ft ---

    [Fact]
    public void UpdateSpeed_Below10000_CapsAt250()
    {
        AircraftState aircraft = CreateAircraft(altitude: 5000, ias: 250);
        aircraft.Targets.TargetSpeed = 300;

        FlightPhysics.Update(aircraft, 1.0);

        // Should be decelerating toward 250 (the capped goal), not accelerating toward 300
        Assert.True(aircraft.IndicatedAirspeed <= 250);
    }

    [Fact]
    public void UpdateSpeed_Above10000_NoSpeedCap()
    {
        AircraftState aircraft = CreateAircraft(altitude: 12000, ias: 280);
        aircraft.Targets.TargetSpeed = 300;

        FlightPhysics.Update(aircraft, 1.0);

        // Should be accelerating toward 300 (no cap above 10,000 ft)
        Assert.True(aircraft.IndicatedAirspeed > 280);
    }

    [Fact]
    public void UpdateSpeed_OnGround_NoSpeedCap()
    {
        AircraftState aircraft = CreateAircraft(altitude: 100, ias: 30);
        aircraft.IsOnGround = true;
        aircraft.Targets.TargetSpeed = 300;

        FlightPhysics.Update(aircraft, 1.0);

        // Ground ops are not subject to 250 KIAS rule
        Assert.True(aircraft.IndicatedAirspeed > 30);
    }

    [Fact]
    public void ApplyFixConstraints_SpeedRestrictionCappedBelow10000()
    {
        AircraftState aircraft = CreateAircraft(altitude: 5000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(spd: new CifpSpeedRestriction(280, CifpSpeedRestrictionType.AtOrBelow));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // Speed restriction of 280 should be capped to 250 below 10,000 ft
        Assert.Equal(250, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void ApplyFixConstraints_SpeedRestrictionNotCappedAbove10000()
    {
        AircraftState aircraft = CreateAircraft(altitude: 12000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "PORTE3";

        NavigationTarget target = MakeTarget(spd: new CifpSpeedRestriction(280, CifpSpeedRestrictionType.Mandatory));
        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // Above 10,000 ft — no cap
        Assert.Equal(280, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void ProcedureState_ClearedOnRouteCompletion()
    {
        AircraftState aircraft = CreateAircraft(altitude: 5000);
        aircraft.Procedure.ActiveSidId = "PORTE3";
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.SidViaCeiling = 10000;
        aircraft.Procedure.ActiveStarId = "BDEGA3";
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.StarViaFloor = 5000;

        // Place aircraft near the last fix so it will be reached
        aircraft.Position = new LatLon(37.5, -122.0);

        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "LASTFIX", Position = new LatLon(37.5, -122.0) });

        // Run a physics tick — aircraft is at the fix, route will empty
        FlightPhysics.Update(aircraft, 1.0);

        Assert.Null(aircraft.Procedure.ActiveSidId);
        Assert.Null(aircraft.Procedure.ActiveStarId);
        Assert.False(aircraft.Procedure.SidViaMode);
        Assert.False(aircraft.Procedure.StarViaMode);
        Assert.Null(aircraft.Procedure.SidViaCeiling);
        Assert.Null(aircraft.Procedure.StarViaFloor);
    }

    [Fact]
    public void ConstraintsApplied_WhenAdvancingToNextFix()
    {
        AircraftState aircraft = BuildAircraftNearFix1(new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrBelow));
        AircraftState control = BuildAircraftNearFix1(fix2Speed: null);

        // Run physics — aircraft reaches FIX1, advances to FIX2, applies constraints
        FlightPhysics.Update(aircraft, 1.0);
        FlightPhysics.Update(control, 1.0);

        Assert.Equal(7000, aircraft.Targets.TargetAltitude);
        // FIX2's published 230 is a slowdown below the present speed, so sequencing onto it leaves the slowdown to the
        // planner's deceleration window rather than targeting it at once (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2).
        // The control is the same aircraft without FIX2's restriction.
        Assert.Equal(control.Targets.TargetSpeed, aircraft.Targets.TargetSpeed);
        Assert.Equal(230, aircraft.Targets.NavigationRoute[0].SpeedRestriction?.SpeedKts);
        Assert.Single(aircraft.Targets.NavigationRoute);
        Assert.Equal("FIX2", aircraft.Targets.NavigationRoute[0].Name);

        static AircraftState BuildAircraftNearFix1(CifpSpeedRestriction? fix2Speed)
        {
            AircraftState built = CreateAircraft(altitude: 3000);
            built.Procedure.SidViaMode = true;
            built.Procedure.ActiveSidId = "PORTE3";

            // Place aircraft near the first fix
            built.Position = new LatLon(37.1, -122.0);

            built.Targets.NavigationRoute.Add(new NavigationTarget { Name = "FIX1", Position = new LatLon(37.1, -122.0) });
            built.Targets.NavigationRoute.Add(
                new NavigationTarget
                {
                    Name = "FIX2",
                    Position = new LatLon(38.0, -122.0),
                    AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 7000),
                    SpeedRestriction = fix2Speed,
                }
            );
            return built;
        }
    }
}
