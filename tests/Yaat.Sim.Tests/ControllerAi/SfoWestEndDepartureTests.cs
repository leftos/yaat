using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Which aircraft over or on a 28 keep San Francisco's west end closed, whatever phase they are in.</summary>
public class SfoWestEndDepartureTests
{
    private const double Now = 1000.0;
    private const double ShortOfZFt = 8000.0;

    private readonly ITestOutputHelper _output;

    public SfoWestEndDepartureTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>What the other aircraft does.</summary>
    public enum Case
    {
        TouchAndGoOnTheUpwind,
        HelicopterTakeoff,
        LowApproachPastTheThreshold,
        GoAroundShortOfZ,
        ShadowRolling,
        ShadowAirborneShortOfZ,
        ShadowRollingOut,
        ShadowAboutToLand,
        PastZAndTurnedBackOverIt,
        PastZAndOnItsWayBackToIt,
        ComingBackAfterALongTurn,
        ComingBackAfterTheLongestWake,
        TurnedNinetyDegrees,
        LinedUpWithNoClearance,
        OnFinal,
        RollingOutAfterLanding,
        AirborneOffA01,
        RollingOnA01,
    }

    private static readonly (Case Case, bool Blocks)[] Cases =
    [
        (Case.TouchAndGoOnTheUpwind, true),
        (Case.HelicopterTakeoff, true),
        (Case.LowApproachPastTheThreshold, true),
        (Case.GoAroundShortOfZ, true),
        (Case.ShadowRolling, true),
        (Case.ShadowAirborneShortOfZ, true),
        (Case.ShadowRollingOut, false),
        (Case.ShadowAboutToLand, false),
        (Case.PastZAndTurnedBackOverIt, false),
        (Case.PastZAndOnItsWayBackToIt, false),
        (Case.ComingBackAfterALongTurn, true),
        (Case.ComingBackAfterTheLongestWake, false),
        (Case.TurnedNinetyDegrees, false),
        (Case.LinedUpWithNoClearance, false),
        (Case.OnFinal, false),
        (Case.RollingOutAfterLanding, false),
        (Case.AirborneOffA01, false),
        (Case.RollingOnA01, false),
    ];

    public static TheoryData<string, Case, bool> OnEach28()
    {
        var rows = new TheoryData<string, Case, bool>();
        foreach (string end in new[] { "28L", "28R" })
        {
            foreach ((Case what, bool blocks) in Cases)
            {
                rows.Add(end, what, blocks);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(OnEach28))]
    public void TheWestEnd_IsClosedByADeparture_WhateverItsPhase(string end, Case what, bool blocks)
    {
        SfoGround ground = Sfo();

        AssertJudged(ground, Staged(end, what, ground.Layout), Now, blocks);
    }

    /// <summary>A takeoff flown out by the engine, on a heading given with the clearance or while still low: its phases are then over.</summary>
    [Theory]
    [InlineData("28L", "CTO 285", null)]
    [InlineData("28R", "CTO 285", null)]
    [InlineData("28L", "CTO", "FH 285")]
    [InlineData("28R", "CTO", "FH 285")]
    public void ADepartureOnAHeading_ClosesTheWestEndUntilItIsPast(string end, string clearance, string? inTheAir)
    {
        SfoGround ground = Sfo();
        RunwayInfo runway = Runway(end);
        AircraftState departure = DepartureOn(end, WestEndDoing.LinedUpAndWaiting, ground.Layout);
        ground.Engine.World.AddAircraft(departure);
        Send(ground, clearance);
        AiTestFixture.TickUntil(ground.Engine, DepartureCallsign, aircraft => !aircraft.IsOnGround, 90);
        if (inTheAir is not null)
        {
            Send(ground, inTheAir);
        }

        AiTestFixture.TickUntil(
            ground.Engine,
            DepartureCallsign,
            aircraft =>
                (aircraft.Phases?.CurrentPhase is not (TakeoffPhase or InitialClimbPhase))
                && ((inTheAir is not null) || (aircraft.Altitude > runway.ElevationFt + 390.0)),
            60
        );
        double tailFt = GateTraffic.AlongFt(departure.Position, runway) - (AircraftLength.ResolveFt("B738") / 2.0);
        Assert.True(tailFt < PastFt(ground.Layout, runway), $"{tailFt:F0} ft along is past the west end already");
        AssertJudged(ground, departure, ground.Engine.Scenario!.ElapsedSeconds, blocks: true);

        AiTestFixture.TickUntil(
            ground.Engine,
            DepartureCallsign,
            aircraft => GateTraffic.AlongFt(aircraft.Position, runway) > PastFt(ground.Layout, runway) + 100.0,
            120
        );
        AssertJudged(ground, departure, ground.Engine.Scenario.ElapsedSeconds, blocks: false);
    }

    /// <summary>A departure for a 28 that is itself held short of the west end is in nobody's way, its takeoff clearance stored.</summary>
    [Theory]
    [InlineData("28L")]
    [InlineData("28R")]
    public void AClearedDepartureHeldShortOfTheWestEnd_DoesNotCloseIt(string end)
    {
        SfoGround ground = Sfo();
        AircraftState departure = SfoGroundHarness.SpawnParked(ground, DepartureCallsign, "B738", "41-12");
        Send(ground, "TAXI C Z B M1 1L HS Z");
        AiTestFixture.TickUntil(ground.Engine, DepartureCallsign, aircraft => aircraft.Ground.AssignedTaxiRoute is not null, 30);
        departure.Phases!.DepartureRunway = Runway(end);
        departure.Phases.DepartureClearance = Clearance(ClearanceType.ClearedForTakeoff);
        Assert.True(RunwayClearance.IsClearedForTakeoff(departure, Runway(end)));

        AssertJudged(ground, departure, Now, blocks: false);
    }

    private static AircraftState Staged(string end, Case what, AirportGroundLayout layout) =>
        what switch
        {
            Case.TouchAndGoOnTheUpwind => Airborne(end, ShortOfZFt, new UpwindPhase(), 10.0),
            Case.HelicopterTakeoff => LiftingHelicopter(end, layout),
            Case.LowApproachPastTheThreshold => Airborne(end, 6000.0, new LowApproachPhase(), 20.0),
            Case.GoAroundShortOfZ => Airborne(end, ShortOfZFt, new GoAroundPhase(), 30.0),
            Case.ShadowRolling => Shadow(Rolling(end, 3000.0), false),
            Case.ShadowAirborneShortOfZ => Shadow(Airborne(end, ShortOfZFt, null, null), false),
            Case.ShadowRollingOut => Shadow(Rolling(end, 3000.0), true),
            Case.ShadowAboutToLand => Landing(Shadow(Airborne(end, 1200.0, null, null), false)),
            Case.PastZAndTurnedBackOverIt => Turned(Airborne(end, ShortOfZFt, new InitialClimbPhase(), 100.0), 180.0),
            Case.PastZAndOnItsWayBackToIt => WithTrailPastZ(Turned(Airborne(end, ShortOfZFt, new InitialClimbPhase(), 120.0), 40.0), end),
            Case.ComingBackAfterALongTurn => Airborne(end, ShortOfZFt, new InitialClimbPhase(), 230.0),
            Case.ComingBackAfterTheLongestWake => Airborne(end, ShortOfZFt, new InitialClimbPhase(), 241.0),
            Case.TurnedNinetyDegrees => Turned(Airborne(end, ShortOfZFt, new InitialClimbPhase(), 20.0), 90.0),
            Case.LinedUpWithNoClearance => DepartureOn(end, WestEndDoing.LinedUpAndWaiting, layout),
            Case.OnFinal => Landing(Airborne(end, -6000.0, new FinalApproachPhase(), 230.0)),
            Case.RollingOutAfterLanding => With(Rolling(end, 5000.0), new LandingPhase()),
            Case.AirborneOffA01 => Airborne("1L", 5000.0, new InitialClimbPhase(), 10.0),
            Case.RollingOnA01 => DepartureOn("1R", WestEndDoing.Rolling, layout),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "no such case"),
        };

    /// <summary>A jet in the air along the runway; its use of the runway is as old as given, and there is none with no age.</summary>
    private static AircraftState Airborne(string end, double alongFt, Phase? phase, double? airborneForSeconds)
    {
        RunwayInfo runway = Runway(end);
        var aircraft = new AircraftState
        {
            Callsign = DepartureCallsign,
            AircraftType = "B738",
            Position = GateTraffic.PointAlong(runway, alongFt),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + 600.0,
            IndicatedAirspeed = 150.0,
            VerticalSpeed = 1800.0,
            IsOnGround = false,
            AirportId = "SFO",
        };
        if (airborneForSeconds is { } age)
        {
            aircraft.LastRunwayUse = new LastRunwayUse("SFO", end, null, Now - age, null);
        }

        return (phase is null) ? aircraft : With(aircraft, phase);
    }

    private static AircraftState With(AircraftState aircraft, Phase phase)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        return aircraft;
    }

    private static AircraftState Rolling(string end, double alongFt)
    {
        AircraftState aircraft = Airborne(end, alongFt, null, null);
        aircraft.Altitude = Runway(end).ElevationFt;
        aircraft.IndicatedAirspeed = 90.0;
        aircraft.VerticalSpeed = 0.0;
        aircraft.IsOnGround = true;
        return aircraft;
    }

    private static AircraftState Shadow(AircraftState aircraft, bool landed)
    {
        aircraft.LiveTraffic = new AircraftLiveTraffic { LandedOnRunway = landed };
        return aircraft;
    }

    private static AircraftState Landing(AircraftState aircraft)
    {
        aircraft.Altitude = Runway("28L").ElevationFt + 40.0;
        aircraft.VerticalSpeed = -700.0;
        return aircraft;
    }

    private static AircraftState Turned(AircraftState aircraft, double degrees)
    {
        aircraft.TrueTrack = new TrueHeading(aircraft.TrueTrack.Degrees + degrees);
        return aircraft;
    }

    /// <summary>The trail of a jet that has been past Z within the trail's fifty seconds.</summary>
    private static AircraftState WithTrailPastZ(AircraftState aircraft, string end)
    {
        foreach (double alongFt in new[] { 15000.0, 15500.0, 15000.0, 13500.0, 11500.0, 9500.0, 8000.0, 7200.0, 7000.0, 7400.0 })
        {
            LatLon at = GateTraffic.PointAlong(Runway(end), alongFt);
            aircraft.PositionHistory.Add((at.Lat, at.Lon));
        }

        return aircraft;
    }

    /// <summary>A helicopter straight up off the runway: it stands still, so its track says nothing.</summary>
    private static AircraftState LiftingHelicopter(string end, AirportGroundLayout layout)
    {
        RunwayInfo runway = Runway(end);
        var aircraft = new AircraftState
        {
            Callsign = DepartureCallsign,
            AircraftType = "H60",
            Position = GateTraffic.PointAlong(runway, 3000.0),
            TrueHeading = runway.TrueHeading,
            TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + 180.0),
            Altitude = runway.ElevationFt,
            IsOnGround = true,
            AirportId = "SFO",
            Phases = new PhaseList { AssignedRunway = runway, DepartureRunway = runway },
        };
        aircraft.Phases.Add(new HelicopterTakeoffPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        Assert.NotNull(aircraft.LastRunwayUse);
        aircraft.LastRunwayUse = aircraft.LastRunwayUse with { RollStartedAtSeconds = Now - 5.0, AirborneAtSeconds = Now - 5.0 };
        return aircraft;
    }

    /// <summary>Whether AI Local lets a jet through that stands at the hold and asked long ago, with only the other aircraft about.</summary>
    private void AssertJudged(SfoGround ground, AircraftState other, double now, bool blocks)
    {
        const string asking = "UAL1";
        const int node = 1;
        GroundNode stand = ground.Layout.FindParkingByName("F21")!;
        var hold = new HoldShortPoint
        {
            NodeId = node,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = "Z2",
        };
        var standing = new HoldingShortPhase(hold, HoldShortArrival.HeldShort);
        AircraftState asker =
            ground.Engine.FindAircraft(asking) ?? SfoGroundHarness.SpawnAt(ground, asking, "B738", (stand, new TrueHeading(0.0)), standing);
        var bus = new AiCoordinationBus();
        bus.Stretches.Request(
            new StretchRequest
            {
                AircraftId = asking,
                HoldNode = node,
                FieldId = "SFO",
                Stretch = "West end",
                RequestedBy = "SFO_GND",
                RequestedAtSeconds = now - 100.0,
                LastAskedAtSeconds = now - 100.0,
            }
        );
        AiPositionConfig tower = SfoTower();
        AiPositionConfig[] staffed = [TestAiPositions.SfoGround(TestArtccConfig.LoadZoa()!), tower];

        new LocalBrain(tower).Tick(AiTestFixture.Context(ground.Engine, [asker, other], staffed, now, [], new RecordingAiCommandSink(), bus));

        _output.WriteLine($"{other.Phases?.CurrentPhase?.Name ?? "no phase"}, {GateTraffic.AlongFt(other.Position, Runway("28L")):F0} ft along 28L");
        Assert.Equal(!blocks, bus.Stretches.ApprovalFor(asking, node) is not null);
    }

    private static void Send(SfoGround ground, string command)
    {
        CommandResult told = ground.Engine.SendCommand(DepartureCallsign, command);
        Assert.True(told.Success, told.Message);
    }

    private static double PastFt(AirportGroundLayout layout, RunwayInfo runway) =>
        StretchRows
            .OnMap(layout, Assert.Single(StretchRows.KnownAt(layout)))!
            .Nodes.Max(node => GateTraffic.AlongFt(layout.Nodes[node].Position, runway));

    private SfoGround Sfo() => SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off)!.Value;
}
