using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4160 (YAAT-3043): an exit onto another runway (EXIT {runway}, EL/ER {runway}) the crew cannot take says why, terminal and
/// spoken: it cannot slow in time, the runway is behind, the runway does not cross the landing runway, or there is no room on it
/// short of the next runway for the whole aircraft; an explicit side the runway does not go answers unable as a taxiway exit does.
/// After any of them the rollout takes an ordinary exit. The does-not-cross and no-room refusals are made at issue, on final too.
/// </summary>
public class ExitOntoRunwayUnableTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1467-sfo-exit-onto-runway-recording.yaat-bug-report-bundle.zip";
    private const string GateF14 = "/V/ GATE F14, 28R";

    /// <summary>A B738 rolling on SFO 28R, told EXIT 1L once it can no longer slow for the turn: "unable runway one left".</summary>
    [Fact]
    public void Rolling_Exit1LTooLate_CannotSlowInTime()
    {
        if (Spawn("SFO", "28R", "B738", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        TickUntilTooLateFor(spawned.Engine, spawned.Aircraft, "1L");
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        AssertUnable(result, "Unable runway 1L", "unable runway one left");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>CMD257, rolling on 28R past 1R, told EXIT 1R: "unable, runway one right is behind us".</summary>
    [Fact]
    public void Rolling_Exit1RAfterPassingIt_IsBehind()
    {
        if (ReplayCmd257() is not { } replay)
        {
            return;
        }

        (SimulationEngine engine, AircraftState aircraft) = replay;
        TickUntilPast(engine, aircraft, "1R");
        CommandResult result = engine.SendCommand("CMD257", "EXIT 1R");
        Assert.True(aircraft.Phases?.CurrentPhase is LandingPhase or RunwayExitPhase, $"phase {aircraft.Phases?.CurrentPhase?.Name}");
        AssertUnable(result, "Unable, runway 1R behind", "unable, runway one right is behind us");
        AssertTakesAnOrdinaryExit(engine, aircraft);
    }

    /// <summary>CMD257, rolling on 28R, told EXIT 10R, a parallel: "unable, runway one zero right doesn't cross two eight right".</summary>
    [Fact]
    public void Rolling_Exit10R_DoesNotCross28R()
    {
        if (ReplayCmd257() is not { } replay)
        {
            return;
        }

        (SimulationEngine engine, AircraftState aircraft) = replay;
        CommandResult result = engine.SendCommand("CMD257", "EXIT 10R");
        AssertUnable(result, "Unable, runway 10R does not cross runway 28R", "unable, runway one zero right doesn't cross two eight right");
        AssertTakesAnOrdinaryExit(engine, aircraft);
    }

    /// <summary>An SFO 28R arrival on a two-mile final told EXIT 10R is refused at issue, as on the rollout.</summary>
    [Fact]
    public void OnFinal_Exit10R_DoesNotCross28R()
    {
        if (Spawn("SFO", "28R", "B738", GateF14) is not { } spawned)
        {
            return;
        }

        Assert.IsType<FinalApproachPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 10R");
        AssertUnable(result, "Unable, runway 10R does not cross runway 28R", "unable, runway one zero right doesn't cross two eight right");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>
    /// An A388 rolling on SFO 28R, parking south, told EXIT 1L: on 1L between 28R and 28L it cannot stop with its tail past 28R's
    /// marking and its nose short of 28L's, so "unable runway one left, not enough room short of two eight left".
    /// </summary>
    [Fact]
    public void Rolling_Exit1L_TooLongBetween28RAnd28L_NoRoom()
    {
        if (Spawn("SFO", "28R", "A388", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        AssertUnable(result, "Unable runway 1L: no room short of 28L", "unable runway one left, not enough room short of two eight left");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>The A388 told EXIT 1L on a two-mile final is refused at issue for room, as on the rollout.</summary>
    [Fact]
    public void OnFinal_Exit1L_TooLongBetween28RAnd28L_NoRoom()
    {
        if (Spawn("SFO", "28R", "A388", GateF14) is not { } spawned)
        {
            return;
        }

        Assert.IsType<FinalApproachPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        AssertUnable(result, "Unable runway 1L: no room short of 28L", "unable runway one left, not enough room short of two eight left");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>
    /// MSP 17: runway 4 meets 17/35 on its left (east) side only. ER 04 on final names a side the runway does not go: "unable right on
    /// runway four", and the rollout takes an ordinary exit.
    /// </summary>
    [Fact]
    public void OnFinal_ExitRight04AtMsp17_IsTheWrongSide()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        CommandResult result = spawned.Engine.SendCommand("UAL1", "ER 04");
        AssertUnable(result, "Unable right on runway 4", "unable right on runway four");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>MSP 17: EL 04, the side runway 4 goes, is read back and taken: the arrival turns off onto runway 4.</summary>
    [Fact]
    public void OnFinal_ExitLeft04AtMsp17_ExitsOnto4()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        CommandResult result = spawned.Engine.SendCommand("UAL1", "EL 04");
        output.WriteLine($"EL 04: {result.Success} {result.Message} '{result.PilotReadback?.Speech.Terminal}'");
        Assert.True(result.Success, result.Message);
        Assert.Equal("Left on runway 4", result.PilotReadback?.Speech.Terminal);
        Assert.Equal(ExitSide.Left, spawned.Aircraft.Phases?.RequestedExit?.Side);
        string taxiway = TickUntilStoppedOffTheRunway(spawned.Engine, spawned.Aircraft);
        Assert.StartsWith("RWY", taxiway, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("04", taxiway, StringComparison.Ordinal);
    }

    /// <summary>
    /// A standing ER applies to a bare EXIT 1L as to a taxiway: the SFO 28R arrival parking south reads back "Right on runway 1L",
    /// keeps the side as the controller's, and turns right (north) onto 1L.
    /// </summary>
    [Fact]
    public void StandingExitRight_ThenBareExit1L_KeepsTheSide()
    {
        if (Spawn("SFO", "28R", "B738", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult right = spawned.Engine.SendCommand("UAL1", "ER");
        Assert.True(right.Success, right.Message);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        output.WriteLine($"EXIT 1L: {result.Success} {result.Message} '{result.PilotReadback?.Speech.Terminal}'");
        Assert.True(result.Success, result.Message);
        Assert.Equal("Right on runway 1L", result.PilotReadback?.Speech.Terminal);
        Assert.Equal(ExitSide.Right, spawned.Aircraft.Phases?.RequestedExit?.Side);
        string taxiway = TickUntilStoppedOffTheRunway(spawned.Engine, spawned.Aircraft);
        Assert.StartsWith("RWY", taxiway, StringComparison.OrdinalIgnoreCase);
        RunwayInfo runway28R = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        double fromCentrelineFt =
            GeoMath.SignedCrossTrackDistanceNm(
                spawned.Aircraft.Position,
                new LatLon(runway28R.ThresholdLatitude, runway28R.ThresholdLongitude),
                runway28R.TrueHeading
            ) * GeoMath.FeetPerNm;
        Assert.True(fromCentrelineFt > 0.0, $"stopped {fromCentrelineFt:F0} ft from 28R's centreline, not north of it");
    }

    /// <summary>
    /// An A388 rolling on SFO 28R past 1R, told EXIT 1R: the crossing is behind it, so "behind" wins over the room it would lack
    /// between 28R and 28L.
    /// </summary>
    [Fact]
    public void Rolling_A388PastRunway1R_IsBehindBeforeNoRoom()
    {
        if (Spawn("SFO", "28R", "A388", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        TickUntilPast(spawned.Engine, spawned.Aircraft, "1R");
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1R");
        AssertUnable(result, "Unable, runway 1R behind", "unable, runway one right is behind us");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>
    /// A DTW 9L arrival on a two-mile final told EXIT 4R, which crosses 9L between the landing threshold and the forecast touchdown:
    /// it crosses, but cannot be made, so "unable runway four right", not "doesn't cross".
    /// </summary>
    [Fact]
    public void OnFinal_Exit4RAtDtw9L_CrossingBeforeTouchdown_CannotMakeIt()
    {
        if (Spawn("DTW", "9L", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("DTW"));
        LatLon threshold = LandingThreshold.Resolve(spawned.Runway, layout);
        double crossingFt =
            GeoMath.AlongTrackDistanceNm(CrossingNode(layout, "9L", "4R").Position, threshold, spawned.Runway.TrueHeading) * GeoMath.FeetPerNm;
        TouchdownForecast? touchdown = FinalApproachExitForecast.ProjectTouchdown(spawned.Aircraft, layout, weather: null, simTimeSeconds: 0);
        Assert.NotNull(touchdown);
        output.WriteLine($"4R crosses {crossingFt:F0} ft past the threshold; touchdown {touchdown.AlongFt:F0} ft");
        Assert.True((crossingFt > 0.0) && (crossingFt < touchdown.AlongFt), "4R does not cross between the threshold and touchdown");

        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 4R");
        AssertUnable(result, "Unable runway 4R", "unable runway four right");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>MSP 17, rolling: ER 04 names a side runway 4 does not go, so "unable right on runway four", then an ordinary exit.</summary>
    [Fact]
    public void Rolling_ExitRight04AtMsp17_IsTheWrongSide()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "ER 04");
        AssertUnable(result, "Unable right on runway 4", "unable right on runway four");
        AssertTakesAnOrdinaryExit(spawned.Engine, spawned.Aircraft);
    }

    /// <summary>
    /// MSP 17: a standing ER is not strict for a bare EXIT 04, a runway that goes left only: the exit takes the side runway 4 goes,
    /// reads back "Left on runway 4" and turns off onto it.
    /// </summary>
    [Fact]
    public void OnFinal_StandingExitRight_ThenBareExit04AtMsp17_TakesTheLeft()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        CommandResult right = spawned.Engine.SendCommand("UAL1", "ER");
        Assert.True(right.Success, right.Message);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 04");
        output.WriteLine($"EXIT 04: {result.Success} {result.Message} '{result.PilotReadback?.Speech.Terminal}'");
        Assert.True(result.Success, result.Message);
        Assert.Equal("Left on runway 4", result.PilotReadback?.Speech.Terminal);
        string taxiway = TickUntilStoppedOffTheRunway(spawned.Engine, spawned.Aircraft);
        Assert.StartsWith("RWY", taxiway, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("04", taxiway, StringComparison.Ordinal);
    }

    /// <summary>
    /// A B738 on SFO 28R already following its exit route to T, which branches past 1L (<see cref="RunwayExitPhase"/>, built as
    /// <c>LateExitChangeTests</c> builds one), 80 ft short of the 1L crossing at 25 kt, told EXIT 1L: the runway exit's re-target
    /// refusal speaks the runway form, "unable runway one left".
    /// </summary>
    [Fact]
    public void Retarget_Exit1LTooLate_CannotSlowInTime()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = SfoLayout();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        GroundNode crossing = CrossingNode(layout, "28R", "1L");
        AirportGroundLayout.CenterlineExitResult? committed = layout.FindOnSidePreferredExit(
            threshold.Lat,
            threshold.Lon,
            runway.TrueHeading,
            "28R",
            new ExitPreference { Taxiway = "T", Side = ExitSide.Left },
            ExitSide.Left,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
        Assert.NotNull(committed);
        AirportGroundLayout.CenterlineExitResult exit = committed.Value;
        var dto = new RunwayExitPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 4.0,
            ReachedExitNode = true,
            ExitNodeId = exit.HoldShort.Id,
            ExitTaxiway = exit.Taxiway,
            RunwayId = "28R",
            ExitSpeed = 25.0,
            TimeSinceLastLog = 0.0,
            RunwayHeadingDeg = runway.TrueHeading.Degrees,
            ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
            TurnStarted = false,
            ExitWaypointNodeIds = [.. exit.Path.Select(n => n.Id)],
        };
        var aircraft = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(crossing.Position, runway.TrueHeading.ToReciprocal(), 80.0 / GeoMath.FeetPerNm),
            TrueHeading = runway.TrueHeading,
            Altitude = 13.0,
            IndicatedAirspeed = 25.0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Destination = "SFO" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Phases.Add(RunwayExitPhase.FromSnapshot(dto, layout));
        aircraft.Ground.Layout = layout;
        aircraft.Ground.LayoutAirportId = "SFO";
        double branchFt = AheadFt(aircraft, exit.Path[0]);
        output.WriteLine($"T branches {branchFt:F0} ft ahead");
        Assert.True(branchFt > 300.0, "T's turn-off is not past 1L");

        CommandResult result = GroundCommandHandler.TryExitCommand(
            aircraft,
            new ExitPreference { Taxiway = "1L" },
            noDelete: false,
            expedite: false,
            dispatchLayout: null
        );
        Assert.IsType<RunwayExitPhase>(aircraft.Phases.CurrentPhase);
        AssertUnable(result, "Unable runway 1L", "unable runway one left");
    }

    /// <summary>
    /// An E75L held on SFO 28R after a LAHSO stop short of 1L (<see cref="RunwayHoldingPhase"/>), past 1R, told EXIT 1R: refused at
    /// issue as behind, "unable, runway one right is behind us", and nothing is stored.
    /// </summary>
    [Fact]
    public void HeldAfterLahso_Exit1RBehind_IsBehind()
    {
        if (StageHeldShortOf1L() is not { } held)
        {
            return;
        }

        (SimulationEngine engine, AircraftState aircraft) = held;
        Assert.True(AheadFt(aircraft, CrossingNode(SfoLayout(), "28R", "1R")) < 0.0, "1R is not behind the held aircraft");
        CommandResult result = engine.SendCommand("TST001", "EXIT 1R");
        AssertUnable(result, "Unable, runway 1R behind", "unable, runway one right is behind us");
        Assert.IsType<RunwayHoldingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases?.RequestedExit);
    }

    /// <summary>
    /// An E75L on a one-mile final for SFO 28R cleared to land and hold short of 1L, ticked until stopped in the runway hold after the
    /// LAHSO stop, as <c>LahsoHoldReleaseTests</c> stages it. Null when nav data or the layout is absent.
    /// </summary>
    private (SimulationEngine Engine, AircraftState Aircraft)? StageHeldShortOf1L()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var groundData = RecordingGroundData.Evergreen("the LAHSO hold is staged on today's SFO layout, as the bundle's tests are");
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("SFO") is not { } layout))
        {
            return null;
        }

        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        LatLon position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            runway.TrueHeading.ToReciprocal(),
            1.0
        );
        var aircraft = new AircraftState
        {
            Callsign = "TST001",
            AircraftType = "E75L",
            Position = position,
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = GlideSlopeGeometry.AltitudeAtDistance(
                GeoMath.DistanceNm(position, threshold),
                runway.ElevationFt,
                AircraftCategorization.Categorize("E75L")
            ),
            IndicatedAirspeed = 135,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "SFO",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Ground.Layout = layout;
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-sfo-lahso-hold-exit",
            ScenarioName = "SFO 28R LAHSO hold, exit behind",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "SFO",
        };
        CommandResult lahso = engine.SendCommand("TST001", "LAHSO 1L");
        Assert.True(lahso.Success, lahso.Message);
        for (int t = 1; t <= 420; t++)
        {
            engine.TickOneSecond();
            if ((aircraft.Phases.CurrentPhase is RunwayHoldingPhase) && (aircraft.GroundSpeed < 0.5))
            {
                return (engine, aircraft);
            }
        }

        Assert.Fail($"never stopped in the runway hold; phase {aircraft.Phases.CurrentPhase?.Name}");
        return null;
    }

    private void AssertUnable(CommandResult result, string terminal, string spoken)
    {
        output.WriteLine($"refusal: {result.Success} '{result.Message}' / '{result.PilotUnable?.Terminal}' / '{result.PilotUnable?.Tts}'");
        Assert.False(result.Success, $"accepted: {result.Message}");
        Assert.Equal(terminal, result.Message);
        Assert.NotNull(result.PilotUnable);
        Assert.Equal(terminal, result.PilotUnable.Terminal);
        Assert.EndsWith($", {spoken}.", result.PilotUnable.Tts, StringComparison.Ordinal);
    }

    /// <summary>After the refusal nothing of it is stored, and the rollout stops clear at a taxiway exit, not on a runway.</summary>
    private void AssertTakesAnOrdinaryExit(SimulationEngine engine, AircraftState aircraft)
    {
        Assert.Null(aircraft.Phases?.RequestedExit?.Taxiway);
        string taxiway = TickUntilStoppedOffTheRunway(engine, aircraft);
        Assert.False(taxiway.StartsWith("RWY", StringComparison.OrdinalIgnoreCase), $"{aircraft.Callsign} exited onto {taxiway}");
    }

    /// <summary>Ticks until the arrival has left the landing runway and stopped; returns the taxiway (or runway centreline) it stopped on.</summary>
    private string TickUntilStoppedOffTheRunway(SimulationEngine engine, AircraftState aircraft)
    {
        for (int t = 1; t <= 600; t++)
        {
            engine.TickOneSecond();
            if ((aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingShortPhase) && (aircraft.GroundSpeed < 0.5))
            {
                break;
            }
        }

        string taxiway = aircraft.Ground.CurrentTaxiway ?? "(none)";
        output.WriteLine($"stopped: phase={aircraft.Phases?.CurrentPhase?.Name} twy={taxiway} gs={aircraft.GroundSpeed:F1}");
        Assert.True(aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingShortPhase, $"phase {aircraft.Phases?.CurrentPhase?.Name}");
        return taxiway;
    }

    /// <summary>
    /// Ticks the arrival until the crossing of <paramref name="runway"/> is ahead but closer than half the distance it needs to slow from
    /// its speed to the standard exit speed at the firm named-exit rate: plainly too late at any rate the crew would use.
    /// </summary>
    private void TickUntilTooLateFor(SimulationEngine engine, AircraftState aircraft, string runway)
    {
        GroundNode crossing = CrossingNode(SfoLayout(), "28R", runway);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double rate = RolloutBraking.NamedExitBrakingLimit(category, expedite: false);
        double exitSpeed = CategoryPerformance.StandardExitSpeed(category);
        for (int t = 0; t <= 120; t++)
        {
            double aheadFt = AheadFt(aircraft, crossing);
            double gs = aircraft.GroundSpeed;
            double neededFt = Math.Max(0.0, (gs * gs) - (exitSpeed * exitSpeed)) / (2.0 * rate) * GeoMath.FeetPerNm / 3600.0;
            if ((aheadFt > 150.0) && (aheadFt < 0.5 * neededFt))
            {
                output.WriteLine($"too late: {aheadFt:F0} ft before {runway}, needs {neededFt:F0} ft from {gs:F0} kt");
                return;
            }

            engine.TickOneSecond();
        }

        Assert.Fail($"{aircraft.Callsign} never got too close to {runway} to slow for it");
    }

    /// <summary>Ticks the arrival until the crossing of <paramref name="runway"/> is more than 300 ft behind it, still on the rollout.</summary>
    private void TickUntilPast(SimulationEngine engine, AircraftState aircraft, string runway)
    {
        GroundNode crossing = CrossingNode(SfoLayout(), "28R", runway);
        for (int t = 0; t <= 120; t++)
        {
            if (AheadFt(aircraft, crossing) < -300.0)
            {
                output.WriteLine(
                    $"past {runway}: {-AheadFt(aircraft, crossing):F0} ft, gs={aircraft.GroundSpeed:F0}, phase={aircraft.Phases?.CurrentPhase?.Name}"
                );
                Assert.True(aircraft.Phases?.CurrentPhase is LandingPhase or RunwayExitPhase, $"phase {aircraft.Phases?.CurrentPhase?.Name}");
                return;
            }

            engine.TickOneSecond();
        }

        Assert.Fail($"{aircraft.Callsign} never passed {runway}");
    }

    private static double AheadFt(AircraftState aircraft, GroundNode node) =>
        AheadFt(aircraft, node, Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R")));

    private static double AheadFt(AircraftState aircraft, GroundNode node, RunwayInfo runway) =>
        GeoMath.AlongTrackDistanceNm(node.Position, aircraft.Position, runway.TrueHeading) * GeoMath.FeetPerNm;

    private (SimulationEngine Engine, AircraftState Aircraft)? ReplayCmd257()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("an exit onto a crossing runway needs the runway split at the crossing node"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(archive.ToBaseSessionRecording(), 1378);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft("CMD257"));
        output.WriteLine($"t=1378: type={aircraft.AircraftType} gs={aircraft.GroundSpeed:F0} phase={aircraft.Phases?.CurrentPhase?.Name}");
        Assert.IsType<LandingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        return (engine, aircraft);
    }

    private ShortFinalArrival.Spawned? Spawn(string airport, string runway, string type, string? remarks)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand(airport, runway, type, "UAL1", 2.0) is not { } spawned)
        {
            return null;
        }

        if (remarks is not null)
        {
            spawned.Aircraft.FlightPlan.ReplaceRemarks(remarks);
        }

        Assert.NotNull(spawned.Engine.Scenario);
        spawned.Engine.Scenario.AutoPullUpToParallel = false;
        return spawned;
    }

    private static AirportGroundLayout SfoLayout() => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));

    private static GroundNode CrossingNode(AirportGroundLayout layout, string a, string b)
    {
        Assert.True(layout.TryGetRunwayCenterlineName(a, out string? nameA));
        Assert.True(layout.TryGetRunwayCenterlineName(b, out string? nameB));
        return layout.Nodes.Values.First(n =>
            n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesTaxiway(nameA)) && n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesTaxiway(nameB))
        );
    }
}
