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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) - 10.0);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>
    /// A lander in its runway exit still on the approach leg down the centreline (its phase already off the centreline state),
    /// past the point above coast speed, is a rolling lander that has not completed its roll: it closes the crossing.
    /// </summary>
    [Fact]
    public void LanderInRunwayExitOnTheApproachLegPastThePointAboveCoastSpeed_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        RunwayExitPhase exit = TickIntoExit(stage, (phase, _) => phase.IsOnApproachLeg);
        AircraftState lander = stage.Lander;
        double alongNm = (LanderMarginFt(lander, stage.Crosser) + 10.0) / GeoMath.FeetPerNm;
        PutOnGroundAt(stage, OnTheCentreline(stage, GeoMath.ProjectPoint(stage.FartherBar, stage.Heading, alongNm)));
        lander.IndicatedAirspeed = CoastSpeed(lander) + 20.0;
        Assert.False(exit.IsOnCenterline);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>A lander in the turn onto C1, past the J crossing by the lander margin, above coast speed: it releases the crossing.</summary>
    [Fact]
    public void LanderTurningOffPastThePointAboveCoastSpeed_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, BeyondJExit);
        RunwayExitPhase exit = TickIntoExit(stage, (phase, ac) => InTheTurn(stage, phase, ac));
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander) + 20.0;
        double pastFt = PastTheFartherBarFt(stage, lander.Position);
        Assert.True(pastFt >= LanderMarginFt(lander, stage.Crosser), $"in the turn onto {exit.ExitTaxiway} only {pastFt:F0} ft past J");

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    /// <summary>
    /// A lander on the approach leg to C1, beyond the J crossing, put 200 ft short of J's near bar at coast speed: rolling
    /// toward an exit past the point, it closes the crossing.
    /// </summary>
    [Fact]
    public void LanderOnTheApproachLegShortOfTheNearBar_ExitBeyondThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, BeyondJExit);
        RunwayExitPhase exit = TickIntoExit(stage, (phase, _) => phase.IsOnApproachLeg);
        AircraftState lander = stage.Lander;
        GroundNode holdShort = Assert.IsType<GroundNode>(exit.TargetHoldShortNode);
        Assert.True(PastTheFartherBarFt(stage, holdShort.Position) > 0.0, $"{exit.ExitTaxiway}'s bar is not beyond J");
        lander.IndicatedAirspeed = CoastSpeed(lander);
        LatLon near = stage.Site.Near!.Value;
        PutOnGroundAt(stage, OnTheCentreline(stage, GeoMath.ProjectPoint(near, stage.Heading.ToReciprocal(), 200.0 / GeoMath.FeetPerNm)));

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>A lander in the turn onto H, wholly before the J crossing, not yet clear of the runway: it releases the crossing.</summary>
    [Fact]
    public void LanderTurningOffOntoAnExitWhollyBeforeThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, BeforeJExit);
        RunwayExitPhase exit = TickIntoExit(stage, (phase, ac) => InTheTurn(stage, phase, ac));
        AircraftState lander = stage.Lander;
        Assert.Equal(BeforeJExit, exit.ExitTaxiway);

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    /// <summary>
    /// A lander turning off onto J, the crossing taxiway itself: it closes the crossing on every tick until it has vacated the
    /// runway (its tail past the holding position marking, AIM 4-3-21.b), not merely once its centre leaves the pavement.
    /// </summary>
    [Fact]
    public void LanderTurningOffAtThePoint_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, "J");
        RunwayExitPhase exit = TickIntoExit(stage, (phase, ac) => InTheTurn(stage, phase, ac));
        AircraftState lander = stage.Lander;
        Assert.Equal("J", exit.ExitTaxiway);

        bool vacated = false;
        for (int t = 0; (t < 120) && !vacated; t++)
        {
            vacated = (lander.Phases?.CurrentPhase is not RunwayExitPhase turning) || turning.Vacated;
            if (!vacated)
            {
                bool clear = RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason);
                Assert.False(clear, $"t+{t}s: the gate opened before N2FL vacated 28R ({reason})");
                stage.Engine.TickOneSecond();
            }
        }

        Assert.True(exit.Vacated, $"N2FL never vacated 28R; phase {lander.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void LanderCompletedRollShortOfTheNearBar_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander) + 20.0;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        StartPhase(stage, lander, new RunwayExitPhase());

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>A non-forced lander that reported no exit ahead waits for instructions: past the point, it releases the crossing.</summary>
    [Fact]
    public void LanderReportedNoExitAheadPastThePoint_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.Phases!.ReportedNoExitAhead = true;

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    /// <summary>
    /// A forced lander (forced rollout, or a forced landing reporting from its landing phase) that reported no exit ahead may
    /// backtrack on its own: past the point, it still closes the crossing.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ForcedLanderReportedNoExitAheadPastThePoint_Holds(bool forcedRollout, bool forceLanding)
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.Phases!.ReportedNoExitAhead = true;
        lander.Phases.ForcedRollout = forcedRollout;
        lander.Phases.ForceLanding = forceLanding;

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>
    /// A forced-rollout lander stopped on 28R past the J crossing, every hold-short beyond J occupied, commits to an exit behind it and
    /// backtracks: the gate holds on every tick from the stop through the turn about until it is past the point heading away,
    /// off the pavement, or out of its runway exit.
    /// </summary>
    [Fact]
    public void ForcedLanderBacktrackingFromAStopPastThePoint_HoldsThroughTheTurnAbout()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        RunwayInfo runway = lander.Phases!.AssignedRunway!;
        double stopFt = LanderMarginFt(lander, stage.Crosser) + 300.0;
        LatLon stop = OnTheCentreline(stage, GeoMath.ProjectPoint(stage.FartherBar, stage.Heading, stopFt / GeoMath.FeetPerNm));
        BlockHoldShortsBeyondThePoint(stage);
        PutOnGroundAt(stage, stop);
        lander.IndicatedAirspeed = 0;
        lander.Phases = new PhaseList { AssignedRunway = runway, ForcedRollout = true };
        var exit = new RunwayExitPhase();
        lander.Phases.Add(exit);
        lander.Phases.Add(new HoldingAfterExitPhase());

        bool backtracked = false;
        bool done = false;
        for (int t = 0; (t < 300) && !done; t++)
        {
            backtracked = backtracked || exit.BacktrackCommitted;
            done =
                (lander.Phases?.CurrentPhase is not RunwayExitPhase)
                || !RunwayOccupancy.IsOnPavement(lander, stage.Pavement)
                || PastThePointHeadingAway(stage, lander);
            if (!done)
            {
                bool clear = RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason);
                Assert.False(
                    clear,
                    $"t+{t}s: the gate opened, N2FL gs {lander.GroundSpeed:F1} track {lander.TrueTrack.Degrees:F0} ({reason}) "
                        + $"committed to {exit.ExitTaxiway}, backtrack {exit.BacktrackCommitted}"
                );
                stage.Engine.TickOneSecond();
            }
        }

        Assert.True(
            backtracked,
            $"N2FL never committed to an exit behind it; phase {lander.Phases?.CurrentPhase?.Name}, "
                + $"on pavement {RunwayOccupancy.IsOnPavement(lander, stage.Pavement)}"
        );
        Assert.True(done, $"N2FL still backtracking after 300 s in {lander.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>
    /// A forced-rollout lander stopped past the point that has not reported (it commits to an exit behind and backtracks before
    /// any report) closes the crossing.
    /// </summary>
    [Fact]
    public void ForcedLanderStoppedPastThePointUnreported_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = 0;
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        lander.Phases!.ForcedRollout = true;
        Assert.False(lander.Phases.ReportedNoExitAhead);

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason));
        Assert.Contains("N2FL", reason);
    }

    /// <summary>A non-forced lander that reported no exit ahead short of the lander margin past the point closes the crossing.</summary>
    [Fact]
    public void LanderReportedNoExitAheadShortOfTheMargin_Holds()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) - 10.0);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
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

    /// <summary>A 28R exit wholly before the J crossing.</summary>
    private const string BeforeJExit = "H";

    /// <summary>A 28R exit beyond the J crossing.</summary>
    private const string BeyondJExit = "C1";

    /// <summary>
    /// Ticks N2FL into its runway exit until <paramref name="until"/> holds, at most 400 s, and returns the exit phase.
    /// </summary>
    private static RunwayExitPhase TickIntoExit(LanderStage stage, Func<RunwayExitPhase, AircraftState, bool> until)
    {
        AircraftState lander = AiTestFixture.TickUntil(
            stage.Engine,
            "N2FL",
            ac => (ac.Phases?.CurrentPhase is RunwayExitPhase exit) && until(exit, ac),
            400
        );
        return (RunwayExitPhase)lander.Phases!.CurrentPhase!;
    }

    /// <summary>In the turn: off the centreline state and the approach leg, not yet clear of the runway, still on its pavement.</summary>
    private static bool InTheTurn(LanderStage stage, RunwayExitPhase exit, AircraftState lander) =>
        !exit.IsOnCenterline && !exit.IsOnApproachLeg && !exit.Vacated && RunwayOccupancy.IsOnPavement(lander, stage.Pavement);

    /// <summary>
    /// Occupies every runway hold-short more than 50 ft downrange of the farther J bar along 28R (the exits beyond J, whichever
    /// runway's bar they stop at) with an aircraft held after its exit there, so a lander stopped past J has no free exit ahead.
    /// </summary>
    private static void BlockHoldShortsBeyondThePoint(LanderStage stage)
    {
        AirportGroundLayout layout = stage.Site.Layout!;
        List<GroundNode> beyond =
        [
            .. layout.Nodes.Values.Where(node =>
                (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is not null) && (PastTheFartherBarFt(stage, node.Position) > 50.0)
            ),
        ];
        Assert.NotEmpty(beyond);
        foreach (GroundNode bar in beyond)
        {
            var blocker = new AircraftState
            {
                Callsign = $"BLK{bar.Id}",
                AircraftType = "C172",
                Position = bar.Position,
                TrueHeading = stage.Heading,
                IsOnGround = true,
                AirportId = "OAK",
                Phases = new PhaseList(),
            };
            blocker.Ground.Layout = layout;
            blocker.Phases.Add(new HoldingAfterExitPhase(bar.RunwayId!.Value.ToString(), exitTaxiway: null, bar.Id, heldShortOfRunway: null));
            blocker.Phases.Start(CommandDispatcher.BuildMinimalContext(blocker, ActiveRunways.Empty, layout));
            stage.Engine.World.AddAircraft(blocker);
        }
    }

    /// <summary>
    /// Past the J crossing on the reciprocal of the landing heading by the lander margin, tracking within 90° of that
    /// reciprocal.
    /// </summary>
    private static bool PastThePointHeadingAway(LanderStage stage, AircraftState lander)
    {
        TrueHeading back = stage.Heading.ToReciprocal();
        double pastFt = GeoMath.AlongTrackDistanceNm(lander.Position, FartherBar(stage.Site, back), back) * GeoMath.FeetPerNm;
        return (pastFt >= LanderMarginFt(lander, stage.Crosser)) && (GeoMath.AbsBearingDifference(lander.TrueTrack.Degrees, back.Degrees) < 90.0);
    }

    /// <summary>The point on the 28R centreline abeam <paramref name="position"/>.</summary>
    private static LatLon OnTheCentreline(LanderStage stage, LatLon position)
    {
        LatLon threshold = LandingThreshold.Resolve(stage.Lander.Phases!.AssignedRunway!, stage.Site.Layout);
        return GeoMath.ProjectPoint(threshold, stage.Heading, GeoMath.AlongTrackDistanceNm(position, threshold, stage.Heading));
    }

    /// <summary>How far (ft) <paramref name="position"/> is past the farther J bar along the landing heading; negative short of it.</summary>
    private static double PastTheFartherBarFt(LanderStage stage, LatLon position) =>
        GeoMath.AlongTrackDistanceNm(position, stage.FartherBar, stage.Heading) * GeoMath.FeetPerNm;

    /// <summary>
    /// Loads OAK with N2FL landing 28R and the crosser parked, tells N2FL to exit at <paramref name="exitTaxiway"/> when one is
    /// given, ticks N2FL to <see cref="LandingPhase"/>, and returns the J crossing site (entry bar as near, far-side bar across the
    /// runway as far) with its farther-downrange bar.
    /// </summary>
    private static LanderStage StageLander(ArtccConfigRoot zoa, string? exitTaxiway)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(TwoAircraftOnFinalTemplate.Replace("DISTANCE", "1.5"), zoa, 7, [ground]);
        Assert.True(engine.SendCommand("N2FL", "CLAND").Success);
        if (exitTaxiway is not null)
        {
            CommandResult exit = engine.SendCommand("N2FL", $"EXIT {exitTaxiway}");
            Assert.True(exit.Success, $"EXIT {exitTaxiway} refused: {exit.Message}");
        }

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
