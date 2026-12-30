using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A pilot at its departure bar, cleared for takeoff, refuses for traffic that comes toward it or cannot get clear, says where that traffic is,
/// and goes for traffic that moves away.
/// </summary>
[Collection("NavDbMutator")]
public class DepartureBarMovingTrafficTests
{
    private const string OnFinal = "unable, traffic on final";
    private const string Opposite = "unable, opposite direction traffic";
    private const string OnRunway = "unable, traffic on the runway";
    private const string RollWarning = "begins its takeoff roll on runway 28R with SWA300 still on it: same runway separation is not met";
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";

    public DepartureBarMovingTrafficTests() => TestVnasData.EnsureInitialized();

    /// <summary>
    /// The pilot at a bar at least so far down the runway, the other aircraft in the named state, and what the pilot says; null when it goes.
    /// </summary>
    [Theory]
    [InlineData("SFO", "28R", 2000, "rolling ahead", null)]
    [InlineData("SFO", "28R", 2000, "rolling from behind", OnRunway)]
    [InlineData("SFO", "28R", 0, "rolling head-on", OnRunway)]
    [InlineData("SFO", "28R", 2000, "airborne from the other end", Opposite)]
    [InlineData("SFO", "28R", 2000, "airborne from the other end, turned away", null)]
    [InlineData("SFO", "28R", 2000, "airborne from the other end, past the runway end", null)]
    [InlineData("SFO", "28R", 5000, "airborne from behind", OnRunway)]
    [InlineData("SFO", "28R", 2000, "airborne ahead", null)]
    [InlineData("SFO", "28R", 2000, "airborne from the other end, its phases over", Opposite)]
    [InlineData("SFO", "28R", 2000, "airborne from the other end, its phases over, long ago", null)]
    [InlineData("SFO", "28R", 5000, "going around from behind", OnRunway)]
    [InlineData("SFO", "28R", 0, "arrival 20 s out", OnFinal)]
    [InlineData("SFO", "28R", 2000, "arrival 20 s out", OnFinal)]
    [InlineData("OAK", "30", 0, "arrival 20 s out", OnFinal)]
    [InlineData("SFO", "28R", 2000, "arrival 40 s out", null)]
    [InlineData("SFO", "28R", 2000, "arrival to the other end 20 s out", OnFinal)]
    [InlineData("SFO", "28R", 2000, "arrival to 28L 20 s out", null)]
    [InlineData("SFO", "28R", 2000, "arrival to hold short, 20 s out", OnFinal)]
    [InlineData("SFO", "28R", 5000, "flaring behind", OnFinal)]
    [InlineData("SFO", "28R", 2000, "flaring ahead", null)]
    [InlineData("SFO", "28R", 2000, "flaring ahead to hold short", OnFinal)]
    [InlineData("SFO", "28R", 5000, "rolling out behind", OnRunway)]
    [InlineData("SFO", "28R", 0, "rolling out head-on", OnRunway)]
    [InlineData("SFO", "28R", 2000, "rolling out ahead at 100 kt", null)]
    [InlineData("SFO", "28R", 2000, "rolling out ahead at 15 kt", null)]
    [InlineData("SFO", "28R", 2000, "rolling out ahead, stopped", OnRunway)]
    [InlineData("SFO", "28R", 2000, "rolling out ahead to hold short", OnRunway)]
    [InlineData("SFO", "28R", 2000, "stop-and-go ahead, braking", OnRunway)]
    [InlineData("SFO", "28R", 2000, "stop-and-go ahead, on its second roll", null)]
    [InlineData("SFO", "28R", 2000, "stop-and-go ahead, braking, told MLT 28L", OnRunway)]
    [InlineData("SFO", "28R", 2000, "touch-and-go ahead", null)]
    [InlineData("SFO", "28R", 5000, "touch-and-go on 28L behind, told MRT 28R", null)]
    [InlineData("SFO", "28R", 2000, "back-taxiing ahead, toward", OnRunway)]
    [InlineData("OAK", "30", 0, "back-taxiing ahead, toward", OnRunway)]
    [InlineData("SFO", "28R", 2000, "back-taxiing ahead, away", OnRunway)]
    [InlineData("SFO", "28R", 5000, "back-taxiing behind, away", null)]
    [InlineData("SFO", "28R", 5000, "back-taxiing behind, toward", OnRunway)]
    [InlineData("SFO", "28R", 2000, "exit behind it, back-taxiing", OnRunway)]
    [InlineData("SFO", "28R", 2000, "turning off ahead", null)]
    [InlineData("SFO", "28R", 2000, "route along the runway, short of the hold line", null)]
    [InlineData("SFO", "28R", 2000, "route along the runway, past the hold line", OnRunway)]
    [InlineData("SFO", "28R", 2000, "route across with a jog along the centreline", null)]
    [InlineData("SFO", "28R", 2000, "route across with a run just longer than a jog", OnRunway)]
    [InlineData("SFO", "28R", 2000, "crossing ahead", null)]
    [InlineData("SFO", "28R", 2000, "rejected takeoff ahead", OnRunway)]
    [InlineData("SFO", "28R", 5000, "rejected takeoff behind", OnRunway)]
    [InlineData("SFO", "28R", 5000, "rejected takeoff behind, stopped", null)]
    [InlineData("SFO", "28R", 2000, "helicopter hovering ahead at 50 ft", OnRunway)]
    [InlineData("SFO", "28R", 2000, "helicopter air-taxiing away ahead at 50 ft", OnRunway)]
    [InlineData("OAK", "28R", 0, "helicopter air-taxiing away ahead at its own height", OnRunway)]
    [InlineData("SFO", "28R", 5000, "helicopter that took off here, hovering abeam at 500 ft", null)]
    [InlineData("SFO", "28R", 5000, "helicopter that took off here, hovering behind", null)]
    [InlineData("SFO", "28R", 2000, "helicopter crossing ahead at 50 ft", null)]
    [InlineData("SFO", "28R", 2000, "helicopter hovering ahead at 200 ft", null)]
    [InlineData("SFO", "28R", 2000, "helicopter climbing out ahead", null)]
    [InlineData("SFO", "28R", 5000, "helicopter coming from behind at 50 ft", OnRunway)]
    public void ClearedAtTheBar(string airport, string designator, double minBarFt, string state, string? words)
    {
        if (LoadAt(airport) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, designator, minBarFt);
        room.Send(Pilot, "CTO");
        Stage(room, designator, pilot, state);
        room.Engine.TickOneSecond();

        if (words is not null)
        {
            DepartureBarRefusalTests.AssertRefused(room, pilot, designator, words);
            return;
        }

        Assert.True(pilot.Phases?.CurrentPhase is LineUpPhase, $"{pilot.Phases?.CurrentPhase?.Name}, heard {room.Heard(Pilot)}");
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    [Theory]
    [InlineData("rolling from behind")]
    [InlineData("rolling out head-on")]
    [InlineData("arrival 20 s out")]
    [InlineData("back-taxiing ahead, toward")]
    [InlineData("rejected takeoff ahead")]
    public void LineUpClearance_IsNeverRefused(string state)
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 5000);
        room.Send(Pilot, "LUAW");
        Stage(room, "28R", pilot, state);
        room.Engine.TickOneSecond();

        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    /// <summary>A clearance stored for the taxi is refused before the bar for an arrival close in.</summary>
    [Fact]
    public void StoredClearance_WithAnArrivalOnFinal_IsRefusedOnTheWay()
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", 5);
        PutOnFinal(room.Layout, room.Aircraft(Other), SfoDepartureRoom.Runway("28R"), 20);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 30), "never got to the bar");
        DepartureBarRefusalTests.AssertRefused(room, pilot, "28R", OnFinal);
        Assert.Equal(HoldShortArrival.HeldShort, ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).Arrival);
    }

    /// <summary>The simulated tower says which of the three it waits for.</summary>
    [Theory]
    [InlineData("airborne from the other end", "coming the other way")]
    [InlineData("helicopter hovering ahead at 50 ft", "yet to leave the runway")]
    public void SimulatedTower_NamesWhatThePilotWouldRefuseFor(string state, string reason)
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 2000);
        Stage(room, "28R", pilot, state);

        Assert.Contains($"{Other} {reason}", room.ReasonToWait(pilot, "28R"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A person clears an intersection departure with an arrival close in: refused once, ready again later, and off on a new clearance.
    /// </summary>
    [Fact]
    public void StudentTower_ArrivalOnFinal_IsRefused_AndGoesOnceItIsClear()
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 2000);
        Stage(room, "28R", pilot, "arrival 20 s out");
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, OnFinal) > 0, 10), $"never refused: {room.Heard(Pilot)}");
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
        Assert.Null(pilot.Phases?.DepartureClearance);
        Assert.True(pilot.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Takeoff }, "asks for nothing");
        int before = pilot.PendingPilotRequest.FollowUpsVoiced;
        Assert.True(room.TickUntil(() => pilot.PendingPilotRequest!.FollowUpsVoiced > before, 200), $"never called again: {room.Heard(Pilot)}");

        AircraftState arrival = room.Aircraft(Other);
        Assert.True(arrival.IsOnGround, "the arrival never landed");
        Assert.False(RunwayOccupancy.IsOnPavement(arrival, SfoDepartureRoom.Runway("28R")), "the arrival is still on the runway");
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), $"never took off: {room.Heard(Pilot)}");
        Assert.Equal(1, room.TimesSaid(Pilot, "unable"));
    }

    /// <summary>One he is too far from to notice costs him nothing, while the simulated tower still waits for it.</summary>
    [Fact]
    public void StandingFarDownTheRunway_IsNotNoticedAtTheBar_ButKeepsTheTowerWaiting()
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway("28R")) + 9000);
        Assert.Contains(Other, room.ReasonToWait(pilot, "28R"), StringComparison.Ordinal);

        room.Send(Pilot, "CTO");
        room.Engine.TickOneSecond();

        Assert.True(pilot.Phases?.CurrentPhase is LineUpPhase, $"{pilot.Phases?.CurrentPhase?.Name}, heard {room.Heard(Pilot)}");
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    /// <summary>On the way to the bar, and standing at it with a clearance stored for the taxi, he refuses only for one he notices.</summary>
    [Theory]
    [InlineData("on the way", 3000, true)]
    [InlineData("on the way", 9000, false)]
    [InlineData("at the bar", 3000, true)]
    [InlineData("at the bar", 9000, false)]
    public void StoredClearance_IsRefusedOnlyForOneHeNotices(string where, double aheadFt, bool refuses)
    {
        if (LoadAt("SFO") is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", where == "on the way" ? 5 : 0);
        if (where == "at the bar")
        {
            pilot.IndicatedAirspeed = 0;
        }

        room.LineUpAt(Other, "28R", GateTraffic.AlongFt(room.DepartureBarOf(pilot).Position, SfoDepartureRoom.Runway("28R")) + aheadFt);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 30), "never got to the bar");
        if (refuses)
        {
            DepartureBarRefusalTests.AssertRefused(room, pilot, "28R", OnRunway);
            return;
        }

        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    [Fact]
    public void RollBegunBehindALanderTooFarToNotice_LiftsOff_WithOneWarning()
    {
        if (RollingBehindALander(8000, rejects: true) is not var (room, pilot, warnings))
        {
            return;
        }

        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 90), $"never lifted off: {room.Heard(Pilot)}");
        Assert.Single(warnings, warning => warning.Contains(RollWarning, StringComparison.Ordinal));
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
        Assert.Equal(0, room.TimesSaid(Pilot, "aborting takeoff"));
    }

    /// <summary>The first tick of a rolling line-up is still before the roll: he declines, as from a standstill.</summary>
    [Fact]
    public void RollingLineUpBehindALanderHeNotices_SaysUnable_AndStopsLinedUp()
    {
        if (RollingBehindALander(4000, rejects: true) is not var (room, pilot, warnings))
        {
            return;
        }

        room.Engine.TickOneSecond();
        Assert.True(Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase).AutoTriggered);
        Assert.True(pilot.IndicatedAirspeed < 13, $"still speeding up: {pilot.IndicatedAirspeed:F1} kt");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingInPositionPhase, 30), $"never stopped: {room.Heard(Pilot)}");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, OnRunway) > 0, 30), $"heard {room.Heard(Pilot)}");
        room.TickUntil(() => false, 10);

        Assert.Equal(0, pilot.IndicatedAirspeed);
        Assert.InRange(GeoMath.AbsBearingDifference(pilot.TrueHeading.Degrees, SfoDepartureRoom.Runway("28R").TrueHeading.Degrees), 0, 2);
        Assert.Equal(1, room.TimesSaid(Pilot, OnRunway));
        Assert.Equal(0, room.TimesSaid(Pilot, "aborting takeoff"));
        Assert.DoesNotContain(warnings, warning => warning.Contains(RollWarning, StringComparison.Ordinal));
    }

    [Fact]
    public void WithAutomaticRejectsOff_HeRolls_WithOneWarning()
    {
        if (RollingBehindALander(4000, rejects: false) is not var (room, pilot, warnings))
        {
            return;
        }

        room.TickUntil(() => false, 10);

        Assert.IsType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.True(pilot.IndicatedAirspeed > 30, $"at {pilot.IndicatedAirspeed:F0} kt");
        Assert.Single(warnings, warning => warning.Contains(RollWarning, StringComparison.Ordinal));
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    [Fact]
    public void RestoredInTheRoll_ItsStartIsNotJudgedAgain()
    {
        if (RollingBehindALander(8000, rejects: true) is not var (room, _, warnings))
        {
            return;
        }

        room.TickUntil(() => false, 3);
        Assert.Single(warnings, warning => warning.Contains(RollWarning, StringComparison.Ordinal));
        room.Engine.RestoreFromSnapshot(room.Engine.CaptureSnapshot());

        Assert.True(room.TickUntil(() => !room.Aircraft(Pilot).IsOnGround, 90), $"never lifted off: {room.Heard(Pilot)}");
        Assert.Single(warnings, warning => warning.Contains(RollWarning, StringComparison.Ordinal));
        Assert.Equal(0, room.TimesSaid(Pilot, "unable"));
    }

    /// <summary>
    /// The pilot comes out of a rolling line-up at 13 kt at the start of SFO 28R, its takeoff phase not begun, with a B738 rolling out at 100 kt
    /// so many feet ahead. The list collects the warnings given for the pilot from here on.
    /// </summary>
    private static (SfoDepartureRoom Room, AircraftState Pilot, List<string> Warnings)? RollingBehindALander(double aheadFt, bool rejects)
    {
        if (LoadAt("SFO") is not { } room)
        {
            return null;
        }

        room.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = rejects;
        room.Engine.Scenario.RpoShowPilotSpeech = true;
        RunwayInfo runway = SfoDepartureRoom.Runway("28R");
        AircraftState other = room.Aircraft(Other);
        other.Ground.Layout = room.Layout;
        Put(other, runway, new LandingPhase(), (aheadFt, 0, 100));
        AircraftState pilot = room.LineUpAt(Pilot, "28R", 0);
        pilot.IndicatedAirspeed = 13;
        pilot.Phases = new PhaseList { AssignedRunway = runway };
        pilot.Phases.Add(new TakeoffPhase());
        pilot.Phases.Add(Climb());
        var warnings = new List<string>();
        room.Engine.WarningEmitted += (callsign, warning) =>
        {
            if (callsign == Pilot)
            {
                warnings.Add(warning);
            }
        };
        return (room, pilot, warnings);
    }

    private static SfoDepartureRoom? LoadAt(string airport) =>
        SfoDepartureRoom.LoadAt(airport, airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["25", "27", "29", "31"], null);

    private static void Stage(SfoDepartureRoom room, string designator, AircraftState pilot, string state)
    {
        RunwayInfo runway = room.RunwayHere(designator);
        AircraftState other = room.Aircraft(Other);
        other.Ground.Layout = room.Layout;
        double barFt = GateTraffic.AlongFt(pilot.Position, runway);
        if (state.Contains(", told ", StringComparison.Ordinal))
        {
            StageToldAnotherRunway(room, other, (runway, barFt), state);
        }
        else if (state.StartsWith("arrival", StringComparison.Ordinal))
        {
            StageArrival(room, other, runway, state);
        }
        else if (state.StartsWith("helicopter", StringComparison.Ordinal))
        {
            StageHelicopter(other, runway, barFt, state);
        }
        else if (state.StartsWith("route across", StringComparison.Ordinal))
        {
            // A jog is a run no longer than the runway's half width and the lateral slack of its pavement test.
            double jogFt = (runway.WidthFt / 2) + RunwayOccupancy.LateralSlackFt;
            double runFt = state.EndsWith("longer than a jog", StringComparison.Ordinal) ? jogFt + 10 : jogFt - 10;
            StageOnARouteAcross(room, other, runway, (barFt, runFt));
        }
        else if (state.StartsWith("route", StringComparison.Ordinal))
        {
            StageOnARouteAlong(room, other, runway, (barFt, state.EndsWith("past the hold line", StringComparison.Ordinal)));
        }
        else if (state.Contains("airborne", StringComparison.Ordinal) || state.StartsWith("going around", StringComparison.Ordinal))
        {
            StageAirborne(other, runway, barFt, state);
        }
        else
        {
            StageOnTheRunway(other, runway, barFt, state);
        }
    }

    /// <summary>
    /// On its roll on one runway, told to fly its next circuit for the parallel: its assigned runway changes, the one it rolls on does not.
    /// </summary>
    private static void StageToldAnotherRunway(SfoDepartureRoom room, AircraftState other, (RunwayInfo Runway, double BarFt) at, string state)
    {
        if (state == "stop-and-go ahead, braking, told MLT 28L")
        {
            Put(other, at.Runway, new StopAndGoPhase(), (at.BarFt + 2500, 0, 60));
            room.Send(Other, "MLT 28L");
            Assert.Equal("28L", other.Phases?.AssignedRunway?.Designator);
            return;
        }

        Put(other, SfoDepartureRoom.Runway("28L"), new TouchAndGoPhase(), (at.BarFt - 1500, 0, 120));
        room.Send(Other, "MRT 28R");
        Assert.Equal("28R", other.Phases?.AssignedRunway?.Designator);
    }

    private static void StageArrival(SfoDepartureRoom room, AircraftState other, RunwayInfo runway, string state)
    {
        RunwayInfo end = state switch
        {
            "arrival to the other end 20 s out" => RunwayClearance.OtherEndOf(runway),
            "arrival to 28L 20 s out" => SfoDepartureRoom.Runway("28L"),
            _ => runway,
        };
        PutOnFinal(room.Layout, other, end, state.Contains("40 s", StringComparison.Ordinal) ? 40 : 20);
        if (state.Contains("to hold short", StringComparison.Ordinal))
        {
            LandToHoldShortAt(other, end, 7000);
        }
    }

    private static void LandToHoldShortAt(AircraftState other, RunwayInfo end, double alongFt)
    {
        LatLon point = GateTraffic.PointAlong(end, alongFt);
        other.Phases!.LahsoHoldShort = new LahsoTarget
        {
            Lat = point.Lat,
            Lon = point.Lon,
            DistFromThresholdNm = alongFt / GeoMath.FeetPerNm,
            CrossingRunwayId = "01L/19R",
        };
    }

    /// <summary>Puts the aircraft on final to <paramref name="end"/>, cleared to land, so many seconds from the threshold.</summary>
    internal static void PutOnFinal(AirportGroundLayout layout, AircraftState other, RunwayInfo end, double seconds)
    {
        const double Kts = 140;
        Put(other, end, new FinalApproachPhase { SkipInterceptCheck = true }, (0, 1000, Kts));
        double distanceNm = seconds * other.GroundSpeed / 3600;
        other.Position = GeoMath.ProjectPoint(LandingThreshold.Resolve(end, layout), end.TrueHeading.ToReciprocal(), distanceNm);
        other.Altitude = end.ElevationFt + 50 + (distanceNm * 318);
        other.VerticalSpeed = -700;
        other.Phases!.LandingClearance = ClearanceType.ClearedToLand;
        other.Phases.ClearedRunwayId = end.Designator;
        other.Phases.Add(new LandingPhase());
        other.Phases.Add(new RunwayExitPhase());
        other.Phases.Add(new HoldingAfterExitPhase());
    }

    private static void StageHelicopter(AircraftState other, RunwayInfo runway, double barFt, string state)
    {
        other.AircraftType = "EC35";
        var hover = new VfrHoldPhase();
        switch (state)
        {
            case "helicopter hovering ahead at 50 ft":
                Put(other, runway, hover, (barFt + 1500, 50, 0));
                break;
            case "helicopter hovering ahead at 200 ft":
                Put(other, runway, hover, (barFt + 1500, 200, 0));
                break;
            case "helicopter air-taxiing away ahead at 50 ft":
                LatLon target = GateTraffic.PointAlong(runway, barFt + 4000);
                Put(other, runway, new AirTaxiPhase(target.Lat, target.Lon, null), (barFt + 1500, 50, 30));
                break;
            case "helicopter air-taxiing away ahead at its own height":
                LatLon far = GateTraffic.PointAlong(runway, barFt + 4000);
                Put(other, runway, new AirTaxiPhase(far.Lat, far.Lon, null), (barFt + 1500, 100, 30));
                other.Altitude = runway.AirportElevationFt + CategoryPerformance.AirTaxiAltitudeAgl(AircraftCategory.Helicopter);
                break;
            case "helicopter that took off here, hovering abeam at 500 ft":
                Put(other, runway, hover, (barFt - 1500, 500, 0));
                other.Position = GeoMath.ProjectPoint(other.Position, new TrueHeading(runway.TrueHeading.Degrees + 90), 1000 / GeoMath.FeetPerNm);
                other.LastRunwayUse = TookOff(runway, 0);
                break;
            case "helicopter that took off here, hovering behind":
                Put(other, runway, hover, (barFt - 1500, 50, 0));
                other.LastRunwayUse = TookOff(runway, 0);
                break;
            case "helicopter coming from behind at 50 ft":
                LatLon beyond = GateTraffic.PointAlong(runway, barFt + 1000);
                Put(other, runway, new AirTaxiPhase(beyond.Lat, beyond.Lon, null), (barFt - 1500, 50, 30));
                break;
            case "helicopter crossing ahead at 50 ft":
                // The nose along the runway and the track across it: the track decides.
                Put(other, runway, hover, (barFt + 1500, 50, 30));
                other.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + 90);
                break;
            case "helicopter climbing out ahead":
                Put(other, runway, new HelicopterTakeoffPhase(), (barFt + 1500, 0, 0));
                other.Altitude = runway.ElevationFt + 50;
                other.VerticalSpeed = 600;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "no such state");
        }
    }

    private static void StageAirborne(AircraftState other, RunwayInfo runway, double barFt, string state)
    {
        RunwayInfo end = RunwayClearance.OtherEndOf(runway);
        double lengthFt = runway.PavementLengthFt;
        switch (state)
        {
            case "airborne from the other end":
            case "airborne from the other end, turned away":
            case "airborne from the other end, its phases over":
            case "airborne from the other end, its phases over, long ago":
                Put(other, end, Climb(), (lengthFt - barFt - 3000, 450, 160));
                break;
            case "airborne from the other end, past the runway end":
                Put(other, end, Climb(), (lengthFt + 500, 900, 160));
                break;
            case "airborne from behind":
                Put(other, runway, Climb(), (barFt - 1500, 450, 160));
                break;
            case "airborne ahead":
                Put(other, runway, Climb(), (barFt + 1500, 450, 160));
                break;
            case "going around from behind":
                Put(other, runway, new GoAroundPhase(), (barFt - 1500, 300, 150));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "no such state");
        }

        other.VerticalSpeed = 2000;
        if (state.Contains("its phases over", StringComparison.Ordinal))
        {
            other.Phases = null;
            other.LastRunwayUse = TookOff(end, state.EndsWith("long ago", StringComparison.Ordinal) ? -LastRunwayUse.LongestWakeSeconds - 60 : 0);
        }

        if (state.EndsWith("turned away", StringComparison.Ordinal))
        {
            other.TrueHeading = new TrueHeading(end.TrueHeading.Degrees + 45);
            other.TrueTrack = other.TrueHeading;
        }
    }

    private static LastRunwayUse TookOff(RunwayInfo end, double airborneAtSeconds) =>
        new(end.AirportId, end.Designator, airborneAtSeconds - 30, airborneAtSeconds, 0);

    private static InitialClimbPhase Climb() => new() { Departure = new DefaultDeparture(), CruiseAltitude = 35000 };

    private static void StageOnTheRunway(AircraftState other, RunwayInfo runway, double barFt, string state)
    {
        RunwayInfo otherEnd = RunwayClearance.OtherEndOf(runway);
        bool fromTheOtherEnd = state is "rolling head-on" or "rolling out head-on" or "back-taxiing ahead, toward" or "back-taxiing behind, away";
        bool behind = state.Contains("behind", StringComparison.Ordinal) && (state != "exit behind it, back-taxiing");
        double fromTheBarFt = behind ? -1500 : (state.Contains("head-on", StringComparison.Ordinal) ? 6000 : 2500);
        RunwayInfo end = fromTheOtherEnd ? otherEnd : runway;
        double alongFt = fromTheOtherEnd ? runway.PavementLengthFt - barFt - fromTheBarFt : barFt + fromTheBarFt;
        (Phase phase, double agl, double kts) = OnTheRunway(state, end);
        Put(other, end, phase, (alongFt, agl, kts));
        if (state.EndsWith("to hold short", StringComparison.Ordinal))
        {
            LandToHoldShortAt(other, end, alongFt + 3000);
        }
        else if (state == "crossing ahead")
        {
            other.TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90);
            other.TrueTrack = other.TrueHeading;
        }
    }

    private static (Phase Phase, double AglFt, double Kts) OnTheRunway(string state, RunwayInfo end) =>
        state switch
        {
            "rolling ahead" or "rolling from behind" or "rolling head-on" => (new TakeoffPhase(), 0, 80),
            "flaring behind" or "flaring ahead" or "flaring ahead to hold short" => (new LandingPhase(), 20, 135),
            "rolling out behind" or "rolling out head-on" or "rolling out ahead at 100 kt" or "rolling out ahead to hold short" => (
                new LandingPhase(),
                0,
                100
            ),
            "rolling out ahead at 15 kt" => (new LandingPhase(), 0, 15),
            "rolling out ahead, stopped" => (new LandingPhase(), 0, 0),
            "stop-and-go ahead, braking" => (new StopAndGoPhase(), 0, 60),
            "stop-and-go ahead, on its second roll" => (SecondRoll(end), 0, 60),
            "touch-and-go ahead" => (new TouchAndGoPhase(), 0, 120),
            "exit behind it, back-taxiing" => (BacktrackingExit(end), 0, 10),
            "turning off ahead" => (ExitPhaseFixture.ExitOffTheCentreline(end), 0, 15),
            "rejected takeoff ahead" or "rejected takeoff behind" => (new RejectedTakeoffPhase(15), 0, 90),
            "rejected takeoff behind, stopped" => (new HoldingInPositionPhase(), 0, 0),
            _ => (new TaxiingPhase(), 0, 15),
        };

    private static StopAndGoPhase SecondRoll(RunwayInfo runway) =>
        StopAndGoPhase.FromSnapshot(
            new StopAndGoPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 40,
                FieldElevation = runway.ElevationFt,
                RunwayHeadingDeg = runway.TrueHeading.Degrees,
                ThresholdLat = runway.ThresholdLatitude,
                ThresholdLon = runway.ThresholdLongitude,
                PauseDuration = 5,
                PauseElapsed = 5,
                Stopped = true,
                Reaccelerating = true,
                Airborne = false,
                GoTriggered = false,
                RollElapsedSeconds = 15,
            }
        );

    private static RunwayExitPhase BacktrackingExit(RunwayInfo runway) =>
        RunwayExitPhase.FromSnapshot(
            new RunwayExitPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 20,
                ReachedExitNode = false,
                ExitSpeed = 10,
                TimeSinceLastLog = 0,
                RunwayId = runway.Designator,
                RunwayHeadingDeg = runway.TrueHeading.ToReciprocal().Degrees,
                ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
                Backtracking = true,
            },
            groundLayout: null
        );

    /// <summary>
    /// Taxis the aircraft at a bar farther down with a route onto the runway and down it, its nose short of the hold line or its middle past it.
    /// </summary>
    private static void StageOnARouteAlong(SfoDepartureRoom room, AircraftState other, RunwayInfo runway, (double BarFt, bool IsPast) at)
    {
        GroundNode bar = room.Bar(runway.Designator, at.BarFt + 1000);
        PutAtABar(other, runway, bar, at.IsPast);
        other.Ground.AssignedTaxiRoute = RouteAlong(bar, runway);
    }

    /// <summary>
    /// Taxis the aircraft past the hold line of a bar farther down, on a route onto the centreline, along it for <c>RunFt</c> and off the far side.
    /// </summary>
    private static void StageOnARouteAcross(SfoDepartureRoom room, AircraftState other, RunwayInfo runway, (double BarFt, double RunFt) at)
    {
        GroundNode bar = room.Bar(runway.Designator, at.BarFt + 1000);
        PutAtABar(other, runway, bar, isPast: true);
        double onFt = GateTraffic.AlongFt(bar.Position, runway);
        GroundNode on = Node(-1, GateTraffic.PointAlong(runway, onFt));
        GroundNode off = Node(-2, GateTraffic.PointAlong(runway, onFt + at.RunFt));
        GroundNode beyond = Node(-3, GeoMath.ProjectPoint(off.Position, other.TrueHeading, 400 / GeoMath.FeetPerNm));
        other.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments =
            [
                Segment(Edge("X", bar, on), bar, on),
                Segment(Edge($"RWY{runway.Id}", on, off), on, off),
                Segment(Edge("X", off, beyond), off, beyond),
            ],
            HoldShortPoints = [],
        };
    }

    private static GroundNode Node(int id, LatLon position) =>
        new()
        {
            Id = id,
            Position = position,
            Type = GroundNodeType.TaxiwayIntersection,
        };

    private static GroundEdge Edge(string name, GroundNode from, GroundNode to) =>
        new()
        {
            Nodes = [from, to],
            TaxiwayName = name,
            DistanceNm = GeoMath.DistanceNm(from.Position, to.Position),
        };

    /// <summary>Taxiing across the hold line at <paramref name="bar"/> toward the runway, its middle past the line or its nose short of it.</summary>
    private static void PutAtABar(AircraftState other, RunwayInfo runway, GroundNode bar, bool isPast)
    {
        Put(other, runway, new TaxiingPhase(), (0, 0, 10));
        LatLon abeam = GateTraffic.PointAlong(runway, GateTraffic.AlongFt(bar.Position, runway));
        var inward = new TrueHeading(GeoMath.BearingTo(bar.Position, abeam));
        double inwardFt = isPast ? 50 : -((AircraftBody.Of(other.AircraftType).LengthFt / 2) + 40);
        other.Position = GeoMath.ProjectPoint(bar.Position, inwardFt > 0 ? inward : inward.ToReciprocal(), Math.Abs(inwardFt) / GeoMath.FeetPerNm);
        other.TrueHeading = inward;
        other.TrueTrack = inward;
    }

    /// <summary>From <paramref name="bar"/> the shortest way to the centreline of <paramref name="runway"/>, then down it for 1,000 ft.</summary>
    private static TaxiRoute RouteAlong(GroundNode bar, RunwayInfo runway)
    {
        bool IsCentreline(IGroundEdge edge) => edge.IsRunwayCenterline && edge.MatchesRunway(runway.Designator);
        var cameFrom = new Dictionary<int, TaxiRouteSegment?> { [bar.Id] = null };
        var queue = new Queue<GroundNode>([bar]);
        GroundNode at = bar;
        while (queue.TryDequeue(out GroundNode? node))
        {
            at = node;
            if (node.Edges.Exists(IsCentreline))
            {
                break;
            }

            foreach (IGroundEdge edge in node.Edges)
            {
                GroundNode next = edge.Nodes[0].Id == node.Id ? edge.Nodes[1] : edge.Nodes[0];
                if (cameFrom.TryAdd(next.Id, Segment(edge, node, next)))
                {
                    queue.Enqueue(next);
                }
            }
        }

        var segments = new List<TaxiRouteSegment>();
        for (TaxiRouteSegment? step = cameFrom[at.Id]; step is not null; step = cameFrom[step.FromNodeId])
        {
            segments.Insert(0, step);
        }

        double startFt = GateTraffic.AlongFt(at.Position, runway);
        while (GateTraffic.AlongFt(at.Position, runway) < startFt + 1000)
        {
            GroundNode from = at;
            (IGroundEdge edge, at) = from
                .Edges.Where(IsCentreline)
                .Select(edge => (edge, edge.Nodes[0].Id == from.Id ? edge.Nodes[1] : edge.Nodes[0]))
                .MaxBy(step => GateTraffic.AlongFt(step.Item2.Position, runway));
            segments.Add(Segment(edge, from, at));
        }

        return new TaxiRoute { Segments = segments, HoldShortPoints = [] };
    }

    private static TaxiRouteSegment Segment(IGroundEdge edge, GroundNode from, GroundNode to) =>
        new()
        {
            Edge = new DirectionalEdge
            {
                Edge = edge,
                FromNode = from,
                ToNode = to,
            },
            TaxiwayName = edge.TaxiwayName,
        };

    /// <summary>
    /// Puts the aircraft over the centreline of <paramref name="end"/>, pointing down it, with <paramref name="phase"/> started unless it runs
    /// already.
    /// </summary>
    internal static void Put(AircraftState other, RunwayInfo end, Phase phase, (double AlongFt, double AglFt, double Kts) at)
    {
        other.Position = GateTraffic.PointAlong(end, at.AlongFt);
        other.TrueHeading = end.TrueHeading;
        other.TrueTrack = end.TrueHeading;
        other.Altitude = end.ElevationFt + at.AglFt;
        other.IsOnGround = at.AglFt <= 0;
        other.VerticalSpeed = 0;
        other.IndicatedAirspeed = at.Kts;
        other.Ground.AssignedTaxiRoute = null;
        other.LastRunwayUse = null;
        other.Phases = new PhaseList { AssignedRunway = end };
        other.Phases.Add(phase);
        if (phase.Status == PhaseStatus.Pending)
        {
            other.Phases.Start(CommandDispatcher.BuildMinimalContext(other, ActiveRunways.Empty));
        }
    }
}
