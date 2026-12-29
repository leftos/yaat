using Xunit;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>What an airborne check-in says, as decided before any of it is worded.</summary>
public class AirborneCheckInDecisionTests
{
    // West of the SFO Class B at 7,500 ft: heading east the track enters it, heading west it does not.
    private static readonly LatLon WestOfTheBravo = new(37.62, -122.916);

    private static readonly LatLon Oak = new(37.7213, -122.2208);
    private static readonly LatLon Sfo = new(37.6213, -122.3790);

    public AirborneCheckInDecisionTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Aircraft(double altitude) =>
        new()
        {
            Callsign = "AAL123",
            AircraftType = "B738",
            Position = WestOfTheBravo,
            Altitude = altitude,
        };

    private static Name Procedure(string id)
    {
        (string written, string spoken) = PhraseologyVerbalizer.ProcedureName(id);
        return new Name(written, spoken);
    }

    /// <summary>A departure on CNDEL5 whose climb via has its top at <paramref name="topFt"/>.</summary>
    private static AircraftState ClimbVia(double altitude, int topFt, int? exceptMaintainFt, int? cruiseFt)
    {
        AircraftState aircraft = Aircraft(altitude);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "CNDEL5";
        aircraft.Procedure.DepartureRunway = "30";
        aircraft.Procedure.ClimbViaTargetFt = topFt;
        aircraft.Procedure.SidViaCeiling = exceptMaintainFt;
        aircraft.ClimbViaCruiseCapFt = cruiseFt;
        return aircraft;
    }

    private static AircraftState DescendVia(double altitude, double? assignedFt)
    {
        AircraftState aircraft = Aircraft(altitude);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "RAZRR5";
        aircraft.Targets.AssignedAltitude = assignedFt;
        return aircraft;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void VerticalState_AtNoReportableAltitude_IsNone(int altitudeFt)
    {
        AircraftState aircraft = DescendVia(altitudeFt, 9000);

        Assert.Null(PilotResponder.VerticalStateOf(aircraft, altitudeFt));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(9000.0, 9000)]
    [InlineData(9049.0, 9000)]
    [InlineData(40.0, null)]
    [InlineData(0.0, null)]
    public void VerticalState_UnderADescendVia_NamesTheArrivalAndTheAssignedAltitude(double? assignedFt, int? forFt) =>
        Assert.Equal(
            new VerticalState.Via(15000, forFt, false, Procedure("RAZRR5")),
            PilotResponder.VerticalStateOf(DescendVia(15000, assignedFt), 15000)
        );

    [Fact]
    public void VerticalState_UnderBothVias_IsTheArrivals()
    {
        AircraftState aircraft = ClimbVia(15000, 19000, null, null);
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.ActiveStarId = "RAZRR5";

        Assert.Equal(new VerticalState.Via(15000, null, false, Procedure("RAZRR5")), PilotResponder.VerticalStateOf(aircraft, 15000));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void VerticalState_UnderADescendViaWithNoStar_IsThePlainTrend(string? starId)
    {
        AircraftState aircraft = DescendVia(15000, 9000);
        aircraft.Procedure.ActiveStarId = starId;

        Assert.Equal(new VerticalState.Leaving(15000, false, 9000), PilotResponder.VerticalStateOf(aircraft, 15000));
    }

    [Theory]
    [InlineData(14000, null, null, null)]
    [InlineData(12000, 12000, null, 12000)]
    [InlineData(14000, null, 8000, 8000)]
    [InlineData(12000, 12000, 8000, 8000)]
    [InlineData(12000, 12000, 20000, 12000)]
    public void VerticalState_UnderAClimbVia_NamesTheDepartureAndAnAssignedTop(int topFt, int? exceptMaintainFt, int? cruiseFt, int? forFt)
    {
        AircraftState aircraft = ClimbVia(3000, topFt, exceptMaintainFt, cruiseFt);
        aircraft.Targets.AssignedAltitude = 5000;

        Assert.Equal(new VerticalState.Via(3000, forFt, true, Procedure("CNDEL5")), PilotResponder.VerticalStateOf(aircraft, 3000));
    }

    [Fact]
    public void VerticalState_LevelBelowTheClearedTop_IsLevel()
    {
        AircraftState aircraft = ClimbVia(8000, 14000, null, 8000);

        VerticalState? state = PilotResponder.VerticalStateOf(aircraft, 8000);

        Assert.Equal(new VerticalState.Level(8000), state);
        Assert.True(PilotResponder.IsDepartureCheckIn(aircraft, state));
    }

    [Fact]
    public void VerticalState_LevelAtTheClearedTop_KeepsTheVia() =>
        Assert.Equal(
            new VerticalState.Via(14000, null, true, Procedure("CNDEL5")),
            PilotResponder.VerticalStateOf(ClimbVia(14000, 14000, null, null), 14000)
        );

    [Theory]
    [InlineData(8201.0, null, true, 8200)]
    [InlineData(7799.0, null, false, 7800)]
    [InlineData(null, 14000.0, true, null)]
    [InlineData(null, 5000.0, false, null)]
    [InlineData(0.0, null, false, null)]
    public void VerticalState_AwayFromTheAltitudeHeld_IsLeaving(double? assignedFt, double? targetFt, bool climbing, int? towardFt)
    {
        AircraftState aircraft = Aircraft(8000);
        aircraft.Targets.AssignedAltitude = assignedFt;
        aircraft.Targets.TargetAltitude = targetFt;

        Assert.Equal(new VerticalState.Leaving(8000, climbing, towardFt), PilotResponder.VerticalStateOf(aircraft, 8000));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(8200.0, null)]
    [InlineData(7800.0, null)]
    [InlineData(8000.0, 14000.0)]
    public void VerticalState_WithinTheDeadband_IsLevel(double? assignedFt, double? targetFt)
    {
        AircraftState aircraft = Aircraft(8000);
        aircraft.Targets.AssignedAltitude = assignedFt;
        aircraft.Targets.TargetAltitude = targetFt;

        Assert.Equal(new VerticalState.Level(8000), PilotResponder.VerticalStateOf(aircraft, 8000));
    }

    [Fact]
    public void VerticalState_OnASidUnderAMaintain_ClimbsToTheInitialAltitude()
    {
        AircraftState aircraft = Aircraft(3000);
        aircraft.Procedure.SidViaMode = true;
        aircraft.Procedure.ActiveSidId = "CNDEL5";
        aircraft.Procedure.SidInitialAltitudeFt = 5000;

        Assert.Equal(new VerticalState.Leaving(3000, true, 5000), PilotResponder.VerticalStateOf(aircraft, 3000));
    }

    [Fact]
    public void IsDepartureCheckIn_IsAClimbOnly()
    {
        AircraftState aircraft = Aircraft(8000);

        Assert.False(PilotResponder.IsDepartureCheckIn(aircraft, null));
        Assert.False(PilotResponder.IsDepartureCheckIn(aircraft, new VerticalState.Level(8000)));
        Assert.True(PilotResponder.IsDepartureCheckIn(aircraft, new VerticalState.Leaving(8000, true, null)));
        Assert.False(PilotResponder.IsDepartureCheckIn(aircraft, new VerticalState.Leaving(8000, false, null)));
        Assert.True(PilotResponder.IsDepartureCheckIn(aircraft, new VerticalState.Via(8000, null, true, Procedure("CNDEL5"))));
        Assert.False(PilotResponder.IsDepartureCheckIn(aircraft, new VerticalState.Via(8000, null, false, Procedure("RAZRR5"))));
    }

    [Theory]
    [InlineData("APP", 6000, false, true)]
    [InlineData("APP", 6000, true, false)]
    [InlineData("APP", 23000, false, true)]
    [InlineData("CTR", 17900, false, true)]
    [InlineData("CTR", 18000, false, false)]
    [InlineData("CTR", 6000, true, false)]
    public void Atis_IsDroppedByADepartureAndByACenterFlightLevel(string position, int altitudeFt, bool isDeparture, bool stated) =>
        Assert.Equal(stated, PilotResponder.CheckInStatesAtis(position, altitudeFt, isDeparture));

    private static ControlTargets Speeds(double? speed, double? floor, double? ceiling) =>
        new()
        {
            HasExplicitSpeedCommand = true,
            AssignedSpeed = speed,
            SpeedFloor = floor,
            SpeedCeiling = ceiling,
        };

    [Theory]
    [InlineData(210.0, null, null, SpeedBound.None)]
    [InlineData(210.0, 210.0, null, SpeedBound.OrGreater)]
    [InlineData(210.0, null, 210.0, SpeedBound.OrLess)]
    [InlineData(210.0, 210.0, 210.0, SpeedBound.OrGreater)]
    [InlineData(210.4, 210.0, null, SpeedBound.None)]
    public void AssignedSpeed_TakesTheFloorBeforeTheCeiling(double speed, double? floor, double? ceiling, SpeedBound bound) =>
        Assert.Equal(new AssignedSpeed.Knots(210, bound), PilotResponder.AssignedSpeedOf(Speeds(speed, floor, ceiling)));

    [Fact]
    public void AssignedSpeed_TakesMaximumForwardThenKnotsThenMach()
    {
        ControlTargets targets = Speeds(280, null, null);
        targets.TargetMach = 0.78;
        targets.SpeedMaxHeld = true;
        Assert.Equal(new AssignedSpeed.MaximumForward(), PilotResponder.AssignedSpeedOf(targets));

        targets.SpeedMaxHeld = false;
        Assert.Equal(new AssignedSpeed.Knots(280, SpeedBound.None), PilotResponder.AssignedSpeedOf(targets));

        targets.AssignedSpeed = null;
        Assert.Equal(new AssignedSpeed.Mach(0.78), PilotResponder.AssignedSpeedOf(targets));

        targets.TargetMach = null;
        Assert.Null(PilotResponder.AssignedSpeedOf(targets));
    }

    [Fact]
    public void AssignedSpeed_WithNoExplicitCommand_IsNone()
    {
        ControlTargets targets = Speeds(280, null, null);
        targets.HasExplicitSpeedCommand = false;

        Assert.Null(PilotResponder.AssignedSpeedOf(targets));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(270.0, 270)]
    [InlineData(89.6, 90)]
    public void AssignedVector_RoundsTheHeading(double? heading, int? expected)
    {
        ControlTargets targets = Speeds(210, null, null);
        targets.AssignedMagneticHeading = heading is { } degrees ? new MagneticHeading(degrees) : null;

        Assert.Equal(new AssignedVector(expected, new AssignedSpeed.Knots(210, SpeedBound.None)), PilotResponder.AssignedVectorOf(targets));
    }

    [Theory]
    [InlineData(0.2, 1)]
    [InlineData(1.49, 1)]
    [InlineData(1.5, 2)]
    [InlineData(2.5, 2)]
    [InlineData(12.0, 12)]
    public void Position_IsAtLeastOneWholeMile(double distanceNm, int miles) =>
        Assert.Equal((miles, CompassPoint.North), PilotResponder.CheckInPosition(distanceNm, 0));

    [Theory]
    [InlineData(22.4, CompassPoint.North)]
    [InlineData(22.5, CompassPoint.Northeast)]
    [InlineData(112.5, CompassPoint.Southeast)]
    [InlineData(202.5, CompassPoint.Southwest)]
    [InlineData(292.5, CompassPoint.Northwest)]
    [InlineData(337.5, CompassPoint.North)]
    public void Position_OnASectorEdge_TakesTheClockwisePoint(double bearing, CompassPoint direction) =>
        Assert.Equal((5, direction), PilotResponder.CheckInPosition(5, bearing));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Type_WhenNotKnown_IsNone(string? type) => Assert.Null(PilotResponder.CheckInTypeName(type));

    [Theory]
    [InlineData(" c172 ", "C172", "skyhawk")]
    [InlineData("XYZ1", "XYZ1", "xray yankee zulu one")]
    public void Type_IsItsSpokenNameElseItsLetters(string type, string written, string spoken) =>
        Assert.Equal(new Name(written, spoken), PilotResponder.CheckInTypeName(type));

    private static VfrIntent Intent(string position, double heading, string destination, string primary)
    {
        AircraftState aircraft = Aircraft(7500);
        aircraft.FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = destination };
        aircraft.TrueHeading = new TrueHeading(heading);
        aircraft.TrueTrack = new TrueHeading(heading);
        aircraft.IndicatedAirspeed = 120;
        var scenario = new SimScenarioState
        {
            ScenarioId = "test",
            ScenarioName = "test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = primary,
            StudentPositionType = position,
        };
        return PilotResponder.VfrIntentOf(aircraft, scenario, new PilotResponder.VfrCheckInAirspace(AirspaceDatabase.Default, Lookup));
    }

    private static LatLon? Lookup(string airport) =>
        airport switch
        {
            "OAK" or "KOAK" => Oak,
            "SFO" or "KSFO" => Sfo,
            _ => null,
        };

    private static Name Airport(string id) => new(PhraseologyVerbalizer.SpellAirportName(id), PhraseologyVerbalizer.SpellAirportName(id));

    [Fact]
    public void VfrIntent_BoundForThePrimaryAirport_IsALandingExceptToCenter()
    {
        Assert.Equal(new VfrIntent.InboundForLanding(), Intent("TWR", 90, "KSFO", "SFO"));
        Assert.Equal(new VfrIntent.RequestLanding(), Intent("APP", 90, "SFO", "KSFO"));
        Assert.Equal(new VfrIntent.FollowingTo(Airport("KSFO")), Intent("CTR", 270, "KSFO", "SFO"));
    }

    [Fact]
    public void VfrIntent_ToATower_IsATransitionEvenWithTheBravoAhead()
    {
        Assert.Equal(new VfrIntent.Transition(CompassPoint.East, Airport("KMOD")), Intent("TWR", 90, "KMOD", "SFO"));
        Assert.Equal(new VfrIntent.Transition(CompassPoint.West, null), Intent("TWR", 270, "", "SFO"));
    }

    [Theory]
    [InlineData("APP")]
    [InlineData("CTR")]
    public void VfrIntent_ToRadar_IsABravoTransitionOrFlightFollowing(string position)
    {
        Assert.Equal(new VfrIntent.BravoTransition(CompassPoint.East, Airport("KMOD")), Intent(position, 90, "KMOD", "SFO"));
        Assert.Equal(new VfrIntent.BravoTransition(CompassPoint.East, null), Intent(position, 90, "", "SFO"));
        Assert.Equal(new VfrIntent.FollowingTo(Airport("KSFO")), Intent(position, 90, "KSFO", "OAK"));
        Assert.Equal(new VfrIntent.FollowingTo(Airport("KMOD")), Intent(position, 270, "KMOD", "SFO"));
        Assert.Equal(new VfrIntent.FollowingVfr(CompassPoint.West), Intent(position, 270, "", "SFO"));
    }

    [Theory]
    [InlineData(44.9, CompassPoint.North)]
    [InlineData(45, CompassPoint.East)]
    [InlineData(135, CompassPoint.South)]
    [InlineData(225, CompassPoint.West)]
    [InlineData(315, CompassPoint.North)]
    public void VfrIntent_NamesOneOfFourDirections(double heading, CompassPoint bound) =>
        Assert.Equal(new VfrIntent.Transition(bound, null), Intent("TWR", heading, "", "OAK"));
}
