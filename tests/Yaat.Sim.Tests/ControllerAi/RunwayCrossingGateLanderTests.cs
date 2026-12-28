using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.LanderStaging;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The crossing gate's release behind a landing arrival that has completed its landing roll and passed the crossing point
/// (7110.65 §3-7-2.a.7(2) item 4), over a real engine at KOAK.
/// </summary>
public class RunwayCrossingGateLanderTests
{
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
        BlockHoldShortsBeyond(stage, pastFartherBarFt: 50.0);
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

    /// <summary>
    /// A forced-rollout lander stopped past the J crossing, with J and every exit beyond it occupied, backtracks past J to an exit
    /// behind it: turning off there, past the point by the lander margin along the reciprocal heading, it releases the crossing.
    /// </summary>
    [Fact]
    public void ForcedLanderTurningOffPastThePointAfterItsBacktrack_ReleasesTheCrossing()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        RunwayInfo runway = lander.Phases!.AssignedRunway!;
        double stopFt = LanderMarginFt(lander, stage.Crosser) + 300.0;
        BlockHoldShortsBeyond(stage, pastFartherBarFt: -400.0);
        PutOnGroundAt(stage, OnTheCentreline(stage, GeoMath.ProjectPoint(stage.FartherBar, stage.Heading, stopFt / GeoMath.FeetPerNm)));
        lander.IndicatedAirspeed = 0;
        lander.Phases = new PhaseList { AssignedRunway = runway, ForcedRollout = true };
        var exit = new RunwayExitPhase();
        lander.Phases.Add(exit);
        lander.Phases.Add(new HoldingAfterExitPhase());

        bool Turning() => exit.BacktrackCommitted && !exit.IsOnApproachLeg && !exit.Vacated;
        for (int t = 0; (t < 400) && !(Turning() && PastThePointHeadingAway(stage, lander)); t++)
        {
            if (Turning())
            {
                Assert.False(
                    RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? early),
                    $"t+{t}s: the gate opened before N2FL was past J"
                );
                Assert.Equal("N2FL turning off runway 28R", early);
            }

            stage.Engine.TickOneSecond();
        }

        Assert.True(Turning(), $"N2FL never turned off onto {exit.ExitTaxiway} after a backtrack");
        Assert.True(PastThePointHeadingAway(stage, lander), "N2FL is not past J on the reciprocal heading");

        Assert.True(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string? reason), reason);
    }

    /// <summary>
    /// A forced lander that backtracks from past the J crossing and is told to HOLD in its exit turn, which ends its licence to backtrack
    /// on its own, still travels the reciprocal heading: stopped in that turn on the far side of J, it has not crossed back past it and
    /// closes the crossing.
    /// </summary>
    [Fact]
    public void ForcedLanderHeldInItsBacktrackTurnPastThePoint_KeepsTheCrossingClosed()
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        RunwayInfo runway = lander.Phases!.AssignedRunway!;
        BlockHoldShortsBeyond(stage, pastFartherBarFt: 50.0);
        double stopFt = LanderMarginFt(lander, stage.Crosser) + 300.0;
        PutOnGroundAt(stage, OnTheCentreline(stage, GeoMath.ProjectPoint(stage.FartherBar, stage.Heading, stopFt / GeoMath.FeetPerNm)));
        lander.IndicatedAirspeed = 0;
        lander.Phases = new PhaseList { AssignedRunway = runway, ForcedRollout = true };
        var exit = new RunwayExitPhase();
        lander.Phases.Add(exit);
        lander.Phases.Add(new HoldingAfterExitPhase());

        bool Turning() => exit.BacktrackCommitted && !exit.IsOnApproachLeg && !exit.IsOnCenterline && !exit.Vacated;
        for (int t = 0; (t < 400) && !Turning(); t++)
        {
            stage.Engine.TickOneSecond();
        }

        Assert.True(Turning(), $"N2FL never turned off onto {exit.ExitTaxiway} after a backtrack");
        Assert.True(stage.Engine.SendCommand("N2FL", "HOLD").Success);
        for (int t = 0; (t < 60) && (lander.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts); t++)
        {
            stage.Engine.TickOneSecond();
        }

        Assert.True(lander.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts, $"N2FL still moving at {lander.GroundSpeed:F1} kt");
        Assert.False(lander.Phases!.ForcedRollout);
        Assert.Same(exit, lander.Phases.CurrentPhase);
        Assert.True(Turning(), $"N2FL is not stopped in its turn onto {exit.ExitTaxiway}");
        PutOnGroundPast(stage, LanderMarginFt(lander, stage.Crosser) + 10.0);
        Assert.True(Turning(), $"N2FL left its turn onto {exit.ExitTaxiway}");

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string reason));
        Assert.Equal("N2FL turning off runway 28R", reason);
    }

    /// <summary>With the far bar unknown nothing says a lander is past the crossing, whatever part of its exit it flies.</summary>
    [Theory]
    [InlineData(true, "N2FL rolling out on runway 28R")]
    [InlineData(false, "N2FL turning off runway 28R")]
    public void LanderInItsExitWithUnknownFarBar_Holds(bool onTheApproachLeg, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, BeyondJExit);
        TickIntoExit(stage, (phase, ac) => onTheApproachLeg ? phase.IsOnApproachLeg : InTheTurn(stage, phase, ac));
        CrossingSite nearOnly = stage.Site with { Far = null };

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, stage.Lander], nearOnly, out string reason));
        Assert.Equal(expected, reason);
    }

    /// <summary>A lander rolling out, and one holding on the runway after its landing, short of the point: each closes the crossing.</summary>
    [Theory]
    [InlineData(false, "N2FL OnSurface runway 28R")]
    [InlineData(true, "N2FL taxiing along runway 28R")]
    public void LanderOnTheRunwayShortOfThePoint_HoldsAndSaysWhatItDoes(bool holding, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        LanderStage stage = StageLander(_zoa, exitTaxiway: null);
        AircraftState lander = stage.Lander;
        lander.IndicatedAirspeed = CoastSpeed(lander);
        PutOnGroundAt(stage, OnTheCentreline(stage, GeoMath.ProjectPoint(stage.Site.Near!.Value, stage.Heading.ToReciprocal(), 0.1)));
        if (holding)
        {
            StartPhase(stage, lander, new RunwayHoldingPhase("28L"));
        }

        Assert.False(RunwayCrossingGate.IsClear(stage.Crosser, stage.Pavement, [stage.Crosser, lander], stage.Site, out string reason));
        Assert.Equal(expected, reason);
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
    /// Occupies every runway hold-short more than <paramref name="pastFartherBarFt"/> downrange of the farther J bar along 28R (whichever
    /// runway's bar it is) with an aircraft held after its exit there: from 50 ft, a lander stopped past J has no free exit ahead.
    /// </summary>
    private static void BlockHoldShortsBeyond(LanderStage stage, double pastFartherBarFt)
    {
        AirportGroundLayout layout = stage.Site.Layout!;
        List<GroundNode> beyond =
        [
            .. layout.Nodes.Values.Where(node =>
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId is not null)
                && (PastTheFartherBarFt(stage, node.Position) > pastFartherBarFt)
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
}
