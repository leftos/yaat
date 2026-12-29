using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Every phase an airborne aircraft assigned to 28R can be in, uncleared and cleared to land: its leg, or ignored (null).</summary>
public partial class ArrivalTrafficTests
{
    [Theory]
    [InlineData("final", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("base", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("downwind past abeam", nameof(ArrivalLeg.Downwind), nameof(ArrivalLeg.Downwind))]
    [InlineData("downwind before abeam", null, nameof(ArrivalLeg.Downwind))]
    [InlineData("short approach before the trigger", nameof(ArrivalLeg.Downwind), nameof(ArrivalLeg.Downwind))]
    [InlineData("short approach after the trigger", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("crosswind", null, null)]
    [InlineData("upwind short of the threshold", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("upwind past the threshold", null, null)]
    [InlineData("upwind short of the threshold, turned away", null, null)]
    [InlineData("go-around short of the threshold", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("go-around past the threshold", null, null)]
    [InlineData("low approach short of the threshold", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("low approach past the threshold", null, null)]
    [InlineData("touch-and-go before liftoff", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("touch-and-go after liftoff", null, null)]
    [InlineData("entry to the downwind", null, nameof(ArrivalLeg.Inbound))]
    [InlineData("entry to the base", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("entry to the final", nameof(ArrivalLeg.Inbound), nameof(ArrivalLeg.Inbound))]
    [InlineData("midfield crossing", null, nameof(ArrivalLeg.Inbound))]
    [InlineData("360 on the downwind past abeam", nameof(ArrivalLeg.Downwind), nameof(ArrivalLeg.Downwind))]
    [InlineData("360 begun past abeam, carried back before it", nameof(ArrivalLeg.Downwind), nameof(ArrivalLeg.Downwind))]
    [InlineData("360 on the downwind before abeam", null, nameof(ArrivalLeg.Downwind))]
    [InlineData("270 to the base", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("360 on the base", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("360 on the final", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("360 on the crosswind", null, null)]
    [InlineData("S-turns on the downwind", nameof(ArrivalLeg.Base), nameof(ArrivalLeg.Base))]
    [InlineData("S-turns on the base", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("S-turns on the final", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("S-turns on the approach navigation", nameof(ArrivalLeg.Inbound), nameof(ArrivalLeg.Inbound))]
    [InlineData("approach navigation inbound", nameof(ArrivalLeg.Inbound), nameof(ArrivalLeg.Inbound))]
    [InlineData("missed approach short of the threshold", nameof(ArrivalLeg.Final), nameof(ArrivalLeg.Final))]
    [InlineData("missed approach past the threshold", null, null)]
    [InlineData("vectors", null, nameof(ArrivalLeg.Inbound))]
    [InlineData("following", null, nameof(ArrivalLeg.Inbound))]
    public void EachPhase_HasItsLeg(string state, string? uncleared, string? cleared)
    {
        Assert.Equal(uncleared, LegOf(Stage(state)));
        Assert.Equal(cleared, LegOf(Cleared(Stage(state))));
    }

    /// <summary>S-turns and orbits with a base to come and no circuit to measure it on give no time, so they close the gate.</summary>
    [Fact]
    public void ManoeuvreBeforeAnUnmeasurableBase_HasNoTime()
    {
        AircraftState arrival = OnFinal(2, 65, new BasePhase());
        arrival.Phases!.Phases.Insert(0, new MakeTurnPhase { Direction = TurnDirection.Left, TargetDegrees = 270 });
        Assert.Equal(new ArrivalEstimate(Callsign, ArrivalLeg.Base, null, null, null), Assert.Single(To(Runway, null, arrival)));
    }

    /// <summary>The orbit itself is not credited: the time is that of an aircraft that broke it off now.</summary>
    [Fact]
    public void Manoeuvre_IsNeverLaterThanTheSameLegFlownOn()
    {
        AircraftState arrival = OnDownwind(0.1, 90);
        double flownOn = Assert.Single(To(Runway, null, arrival)).DistanceNm!.Value;
        Assert.True(PatternCommandHandler.TryMakeTurn(arrival, TurnDirection.Right, 360).Success);
        Assert.InRange(Assert.Single(To(Runway, null, arrival)).DistanceNm!.Value, 0.8, flownOn + 0.001);

        AircraftState sTurning = OnBase(0.7, 0.5, 65);
        Assert.True(PatternCommandHandler.TryMakeSTurns(sTurning, TurnDirection.Left, 2).Success);
        Assert.InRange(Assert.Single(To(Runway, null, sTurning)).DistanceNm!.Value, 0.7, 1.2);
    }

    private static string? LegOf(AircraftState aircraft) => To(Runway, null, aircraft).SingleOrDefault()?.Leg.ToString();

    private static AircraftState Cleared(AircraftState aircraft)
    {
        if (aircraft.Phases is null)
        {
            Defer(aircraft, null, new ClearedToLandCommand { RunwayId = "28R" });
            return aircraft;
        }

        aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;
        aircraft.Phases.ClearedRunwayId = "28R";
        return aircraft;
    }

    private static AircraftState Stage(string state) =>
        state switch
        {
            "final" => OnFinal(3, 65, new FinalApproachPhase()),
            "base" => OnBase(0.7, 0.5, 65),
            "downwind past abeam" => OnDownwind(0.1, 90),
            "downwind before abeam" => OnDownwind(-0.4, 90),
            "short approach before the trigger" => Told(OnDownwind(-0.4, 90), PatternCommandHandler.TryMakeShortApproach),
            "short approach after the trigger" => Told(OnBase(0.2, 0.6, 65), PatternCommandHandler.TryMakeShortApproach),
            "crosswind" => OnLeg(-2, 0.2, PatternEntryLeg.Crosswind),
            "upwind short of the threshold" => OnLeg(1.1, 0, PatternEntryLeg.Upwind),
            "upwind past the threshold" => OnLeg(-0.5, 0, PatternEntryLeg.Upwind),
            "upwind short of the threshold, turned away" => Turned(OnLeg(1.1, 0, PatternEntryLeg.Upwind), 40),
            "go-around short of the threshold" => OnFinal(1, 80, new GoAroundPhase()),
            "go-around past the threshold" => OnFinal(-0.2, 80, new GoAroundPhase()),
            "low approach short of the threshold" => OnFinal(1, 80, new LowApproachPhase()),
            "low approach past the threshold" => OnFinal(-0.2, 80, new LowApproachPhase()),
            "touch-and-go before liftoff" => OnFinal(0, 60, TouchAndGo(airborne: false)),
            "touch-and-go after liftoff" => OnFinal(-0.4, 60, TouchAndGo(airborne: true)),
            "entry to the downwind" => Entering(PatternEntryLeg.Downwind, PatternEntryKind.FortyFive, OffThreshold(-0.8, 0.8)),
            "entry to the base" => Entering(PatternEntryLeg.Base, PatternEntryKind.Base, OffThreshold(0.7, 0.8)),
            "entry to the final" => Entering(PatternEntryLeg.Final, PatternEntryKind.Final, OffThreshold(3, 0)),
            "midfield crossing" => Crossing(),
            "360 on the downwind past abeam" => Orbiting(OnDownwind(0.1, 90)),
            "360 begun past abeam, carried back before it" => MovedTo(Orbiting(OnDownwind(0.1, 90)), OffThreshold(-0.2, 1.1)),
            "360 on the downwind before abeam" => Orbiting(OnDownwind(-0.4, 90)),
            "270 to the base" => Told(OnDownwind(0.1, 90), ac => PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Left, 270)),
            "360 on the base" => Orbiting(OnBase(0.7, 0.5, 65)),
            "360 on the final" => Turned(Orbiting(OnFinal(3, 65, new FinalApproachPhase())), 120),
            "360 on the crosswind" => Orbiting(OnLeg(-2, 0.2, PatternEntryLeg.Crosswind)),
            "S-turns on the downwind" => STurning(OnDownwind(0.1, 90)),
            "S-turns on the base" => STurning(OnBase(0.7, 0.5, 65)),
            "S-turns on the final" => Turned(STurning(OnFinal(3, 65, new FinalApproachPhase())), 30),
            "S-turns on the approach navigation" => STurning(Navigating(missed: false, outNm: 8)),
            "approach navigation inbound" => Navigating(missed: false, outNm: 8),
            "missed approach short of the threshold" => Navigating(missed: true, outNm: 1),
            "missed approach past the threshold" => Navigating(missed: true, outNm: -0.5),
            "vectors" => Vectored(),
            "following" => Following(),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "no such state"),
        };

    private static AircraftState Told(AircraftState aircraft, Func<AircraftState, CommandResult> command)
    {
        CommandResult result = command(aircraft);
        Assert.True(result.Success, result.Message);
        return aircraft;
    }

    private static AircraftState Orbiting(AircraftState aircraft) =>
        Told(aircraft, ac => PatternCommandHandler.TryMakeTurn(ac, TurnDirection.Right, 360));

    private static AircraftState STurning(AircraftState aircraft)
    {
        Told(aircraft, ac => PatternCommandHandler.TryMakeSTurns(ac, TurnDirection.Left, 2));
        Assert.IsType<STurnPhase>(aircraft.Phases!.CurrentPhase);
        return aircraft;
    }

    private static AircraftState Turned(AircraftState aircraft, double byDeg)
    {
        aircraft.TrueHeading = aircraft.TrueTrack = Runway.TrueHeading + byDeg;
        return aircraft;
    }

    private static AircraftState MovedTo(AircraftState aircraft, LatLon position)
    {
        aircraft.Position = position;
        return aircraft;
    }

    private static AircraftState OnLeg(double outNm, double rightNm, PatternEntryLeg leg)
    {
        AircraftState aircraft = Airborne(OffThreshold(outNm, rightNm), 80);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, leg);
        return aircraft;
    }

    private static AircraftState Entering(PatternEntryLeg leg, PatternEntryKind kind, LatLon join)
    {
        AircraftState aircraft = Airborne(OffThreshold(2, 3), 90);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, leg);
        aircraft.TrueHeading = aircraft.TrueTrack = Runway.TrueHeading - 90;
        aircraft.Phases!.Phases.Insert(0, Entry(join, kind));
        return aircraft;
    }

    private static AircraftState Crossing()
    {
        AircraftState aircraft = Airborne(OffThreshold(-0.8, -1), 90);
        FollowTestHelpers.PutOnCircuit(aircraft, Runway, PatternEntryLeg.Downwind);
        aircraft.TrueHeading = aircraft.TrueTrack = Runway.TrueHeading + 90;
        PatternWaypoints? waypoints = ((DownwindPhase)aircraft.Phases!.CurrentPhase!).Waypoints;
        aircraft.Phases.Phases.Insert(0, new MidfieldCrossingPhase { Waypoints = waypoints, Status = PhaseStatus.Active });
        return aircraft;
    }

    private static AircraftState Navigating(bool missed, double outNm)
    {
        LatLon fix = OffThreshold(missed ? -5 : 5, 0);
        AircraftState aircraft = OnFinal(
            outNm,
            120,
            new ApproachNavigationPhase { Fixes = [new ApproachFix("FIX", fix.Lat, fix.Lon)], IsMissedApproach = missed }
        );
        if (!missed)
        {
            aircraft.Position = OffThreshold(outNm, 3);
            Turned(aircraft, 60);
        }

        return aircraft;
    }

    private static AircraftState Vectored() => Turned(Airborne(OffThreshold(6, 3), 120), 90);

    private static AircraftState Following()
    {
        AircraftState aircraft = Airborne(OffThreshold(-1, 2), 90);
        aircraft.Phases = WithPhase(Runway, new VfrFollowPhase("N1", patternReturn: null));
        return aircraft;
    }

    private static TouchAndGoPhase TouchAndGo(bool airborne) =>
        TouchAndGoPhase.FromSnapshot(
            new TouchAndGoPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 1,
                FieldElevation = Runway.ElevationFt,
                RunwayHeadingDeg = Runway.TrueHeading.Degrees,
                ThresholdLat = Runway.ThresholdLatitude,
                ThresholdLon = Runway.ThresholdLongitude,
                RolloutDuration = 6,
                RolloutElapsed = 6,
                Reaccelerating = airborne,
                Airborne = airborne,
            }
        );
}
