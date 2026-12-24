using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The crossing gate's release behind a landing arrival that has completed its landing roll and passed the crossing point
/// (7110.65 §3-7-2.a.7(2) item 4), over a real engine at KOAK.
/// </summary>
public class RunwayCrossingGateLanderTests
{
    private const string TwoAircraftOnFinalTemplate = """
        {
          "id": "ai-crossing",
          "name": "AI crossing at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            },
            {
              "id": "a2",
              "aircraftId": "N2FL",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": DISTANCE },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RunwayCrossingGateLanderTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void LanderCompletedRollPastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderPastThePointAboveCoastSpeed_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander) + 20.0;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderCompletedRollShortOfTheMargin_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) - 10.0);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>
    /// Regression: a RunwayExitPhase already following its exit path is read as a crossing, not a runway surface occupant,
    /// so it does not close the gate.
    /// </summary>
    [Fact]
    public void LanderInRunwayExitPastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState exiting = AiTestFixture.TickUntil(stage.Engine, "N2FL", ac => ac.Phases?.CurrentPhase is RunwayExitPhase, 240);
        LanderStage moved = stage with { Lander = exiting };
        PutOnGroundPast(moved, LanderMarginFt(exiting, stage.Crosser) + 10.0);
        exiting.IndicatedAirspeed = CoastSpeed(exiting) + 20.0;
        Assert.False(((RunwayExitPhase)exiting.Phases!.CurrentPhase!).IsOnCenterline);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, exiting], moved.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderCompletedRollShortOfTheNearBar_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        LatLon near = stage.Site.Near!.Value;
        PutOnGroundAt(stage, GeoMath.ProjectPoint(near, stage.Heading.ToReciprocal(), 200.0 / GeoMath.FeetPerNm));

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderRollingBackTowardThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = 10;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.TrueTrack = stage.Heading.ToReciprocal();

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderStoppedFacingBack_StillReleases()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = 0;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.TrueTrack = stage.Heading.ToReciprocal();

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderWithUnknownFarBar_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        CrossingSite nearOnly = stage.Site with { Far = null };

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], nearOnly, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderInRunwayExitRollingOnCenterlinePastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = 15;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        var exitPhase = new RunwayExitPhase();
        StartPhase(stage, lander, exitPhase);
        Assert.True(exitPhase.IsOnCenterline);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderInRunwayExitAboveCoastSpeedPastThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander) + 20.0;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        StartPhase(stage, lander, new RunwayExitPhase());

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderReportedNoExitAheadPastThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.Phases!.ReportedNoExitAhead = true;

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>
    /// Pin (red only if the wingspan term is missing): a C172 crosser's half wingspan puts the lander margin past the
    /// lander's own length, so a lander at its length + 2 ft is still short of the margin.
    /// </summary>
    [Fact]
    public void LanderBetweenLengthAndCrosserHalfSpanMargin_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        double lengthFt = AircraftLength.ResolveFt(lander.AircraftType);
        double marginFt = LanderMarginFt(lander, stage.Crosser);
        Assert.True(lengthFt < marginFt);
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, lengthFt + 2.0);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    [Fact]
    public void LanderStoppedInRunwayHoldingPastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        var holding = new RunwayHoldingPhase("28L");
        StartPhase(stage, lander, holding);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderStoppedAfterExitInsideHoldingDistancePastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        var holdingAfterExit = new HoldingAfterExitPhase("28R", "J", holdShortNodeId: null, heldShortOfRunway: "28L");
        StartPhase(stage, lander, holdingAfterExit);
        Assert.True(holdingAfterExit.StoppedInsideHoldingDistance);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    [Fact]
    public void LanderAirbornePastThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.IsOnGround = false;
        lander.Altitude = stage.Pavement.AirportElevationFt + 100.0;

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>Replaces the lander's phase list with a single <paramref name="phase"/> and starts it on the real layout.</summary>
    private static void StartPhase(LanderStage stage, AircraftState lander, Phase phase)
    {
        RunwayInfo runway = lander.Phases!.AssignedRunway!;
        lander.Phases = new PhaseList { AssignedRunway = runway };
        lander.Phases.Add(phase);
        AirportGroundLayout layout = stage.Site.Layout ?? throw new InvalidOperationException("KOAK layout missing");
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, layout));
    }

    /// <summary>
    /// Loads OAK with N2FL landing 28R and the crosser parked, ticks N2FL to <see cref="LandingPhase"/>, and returns the
    /// J crossing site (entry bar as near, far-side bar across the runway as far) with its farther-downrange bar.
    /// </summary>
    private static LanderStage StageLander(ArtccConfigRoot zoa)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CLAND").Success);
        AircraftState crosser = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo pavement = RunwayCrossingGate.PavementFor("28R/10L", RunwayOccupancy.AirportRunways("OAK"))!;
        AirportGroundLayout layout = engine.ResolveGroundLayout(crosser) ?? throw new InvalidOperationException("KOAK layout missing");
        CrossingSite site = new(layout, OakJCrossing.EntryBarOnJ(layout).Position, OakJCrossing.FarBarOnJ(layout).Position);
        AircraftState lander = AiTestFixture.TickUntil(engine, "N2FL", ac => ac.Phases?.CurrentPhase is LandingPhase, 240);
        TrueHeading heading = lander.Phases!.AssignedRunway!.TrueHeading;
        LatLon farther = FartherBar(site, heading);
        return new LanderStage(engine, crosser, lander, pavement, site, farther, heading);
    }

    /// <summary>The crossing bar projecting further downrange along <paramref name="heading"/>, as the gate chooses it.</summary>
    private static LatLon FartherBar(CrossingSite site, TrueHeading heading) =>
        (GeoMath.AlongTrackDistanceNm(site.Far!.Value, site.Near!.Value, heading) >= 0.0) ? site.Far.Value : site.Near.Value;

    /// <summary>The lander margin: max of its own length and its half-length plus the crosser's half-wingspan.</summary>
    private static double LanderMarginFt(AircraftState lander, AircraftState crosser)
    {
        double lengthFt = AircraftLength.ResolveFt(lander.AircraftType);
        double crosserHalfSpanFt = AircraftFootprint.ResolveWingspanFt(crosser.AircraftType) / 2.0;
        return Math.Max(lengthFt, (lengthFt / 2.0) + crosserHalfSpanFt);
    }

    private static double CoastSpeed(AircraftState lander) =>
        CategoryPerformance.RolloutCoastSpeed(AircraftCategorization.Categorize(lander.AircraftType));

    /// <summary>Puts the lander on the ground at <paramref name="alongFt"/> past the farther bar along the landing heading.</summary>
    private static void PutOnGroundPast(LanderStage stage, double alongFt) =>
        PutOnGroundAt(stage, GeoMath.ProjectPoint(stage.FartherBar, stage.Heading, alongFt / GeoMath.FeetPerNm));

    private static void PutOnGroundAt(LanderStage stage, LatLon position)
    {
        AircraftState lander = stage.Lander;
        lander.Position = position;
        lander.Altitude = stage.Pavement.AirportElevationFt;
        lander.IsOnGround = true;
        lander.TrueHeading = stage.Heading;
        lander.TrueTrack = stage.Heading;
    }

    private sealed record LanderStage(
        SimulationEngine Engine,
        AircraftState Crosser,
        AircraftState Lander,
        RunwayInfo Pavement,
        CrossingSite Site,
        LatLon FartherBar,
        TrueHeading Heading
    );
}
