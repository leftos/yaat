using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The runway counts as vacated the moment the tail passes the hold bar (AIM 4-3-21.b), whatever the speed: the exit's vacate
/// side effects (the taxi-in call armed, the held bar marked occupied) happen on the first tick the aircraft is no longer
/// vacating by <see cref="RunwayOccupancy.IsVacating"/>, not when it reaches its stop tail + 10 ft past the bar. A crossover exit
/// whose tail stays inside the line never vacates.
///
/// <para>The arrival is landed by the engine at SFO 28R; from the turn-off on, the test drives the aircraft itself, one physics
/// sub-tick at a time (<see cref="PhaseRunner.Tick"/>, then <see cref="FlightPhysics.Update(AircraftState, double)"/>), so it can
/// judge the pose the phase judges and see what the phase marked occupied in that tick.</para>
/// </summary>
public class RunwayVacatedAtTailTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL1";
    private const double SubTickSeconds = 0.25;
    private const int MaxSubTicks = 2000;

    /// <summary>
    /// The speed (kts) at or below which a pull-up exit is held on its last segment (the bar to the tail-clear route end, about 75 ft
    /// on SFO 28R's exits toward 28L): about 15 kt, still well above a crawl.
    /// </summary>
    private const double HeldOnTheLastSegmentKts = 16.0;

    /// <summary>How far (ft) off its exit path a held exit still steering comes to rest (0.02 ft measured on the tree).</summary>
    private const double HeldOffThePathFt = 0.5;

    /// <summary>One sub-tick of the exit: the state before the phase ticked and what the tick did.</summary>
    private sealed record Sample(int Index, bool VacatingBefore, double GroundSpeedBefore, bool AwaitingAfter, bool VacatedAfter, List<int> Marked);

    [Fact]
    public void ExitAtSfo28R_TaxiInCallArms_WhenTheTailPassesTheBar_NotAtTheStop()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        Assert.False(arrival.Ground.AwaitingTaxiInCall, "no taxi-in call is owed before the turn-off");

        List<Sample> samples = StepExit(arrival, layout, stopAfterFirstClear: false);

        Sample firstClear = FirstClear(samples);
        Sample? firstArmed = samples.FirstOrDefault(s => s.AwaitingAfter);
        Assert.NotNull(firstArmed);
        Assert.Equal(firstClear.Index, firstArmed.Index);
        Assert.True(
            firstClear.GroundSpeedBefore > RunwayOccupancy.StoppedGroundSpeedKts,
            $"the tail passed the bar at {firstClear.GroundSpeedBefore:F1} kt; the call must arm then, while still moving"
        );
    }

    [Fact]
    public void ExitAtSfo28R_HeldBarMarkedOccupied_WhenTheTailPassesTheBar()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        int? bar = exit.TargetHoldShortNodeId;
        Assert.NotNull(bar);

        List<Sample> samples = StepExit(arrival, layout, stopAfterFirstClear: false);

        Sample firstClear = FirstClear(samples);
        Assert.Contains(bar.Value, firstClear.Marked);
        Assert.DoesNotContain(samples.Where(s => s.Index < firstClear.Index), s => s.Marked.Contains(bar.Value));
    }

    [Fact]
    public void CrossoverExit_TailInsideTheLine_NeverLatchesVacated()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B772", explicitExit: "EL K", autoPullUp: false);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        Assert.True(exit.StopsTailInsideRunwayLine, "the B772 on K stops with its tail inside 28R's line");

        List<Sample> samples = StepExit(arrival, layout, stopAfterFirstClear: false);

        Assert.DoesNotContain(samples, s => s.VacatedAfter);
        Assert.DoesNotContain(samples, s => s.AwaitingAfter);
        Assert.False(arrival.Ground.AwaitingTaxiInCall, "the B772 is not clear of 28R, so it owes no taxi-in call");
        Assert.IsType<HoldingAfterExitPhase>(arrival.Phases?.CurrentPhase);
    }

    [Fact]
    public void Vacated_RoundTripsThroughASnapshot()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        List<Sample> samples = StepExit(arrival, layout, stopAfterFirstClear: true);
        FirstClear(samples);
        Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);

        AircraftSnapshotDto dto = arrival.ToSnapshot();
        var restored = AircraftState.FromSnapshot(dto, layout);
        restored.Ground.Layout = layout;
        RunwayExitPhase restoredExit = Assert.IsType<RunwayExitPhase>(restored.Phases?.CurrentPhase);
        Assert.True(restoredExit.Vacated, "the restored exit has already vacated 28R");

        // The call already armed (and, say, made since): the restored exit must not arm it, or mark the bar, a second time.
        restored.Ground.AwaitingTaxiInCall = false;
        List<Sample> after = StepExit(restored, layout, stopAfterFirstClear: false);

        Assert.DoesNotContain(after, s => s.AwaitingAfter);
        Assert.DoesNotContain(after, s => s.Marked.Count > 0);
        Assert.IsType<HoldingAfterExitPhase>(restored.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A HOLD given once the aircraft can no longer stop before its tail clears the marking: it rolls past the bar while held, and
    /// the runway is vacated then, not at a stop the held exit never reaches.
    /// </summary>
    [Fact]
    public void Vacated_LatchesWhileHeld()
    {
        double latchFt = TravelToLatchFt();
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway);
        var body = AircraftBody.Of(arrival.AircraftType);
        double holdRateKtsPerSec = CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(arrival.AircraftType));

        bool held = false;
        double travelledFt = 0;
        for (int i = 0; (i < MaxSubTicks) && !(held && (arrival.GroundSpeed < 0.01)); i++)
        {
            Assert.Same(exit, arrival.Phases?.CurrentPhase);
            double toClearFt = latchFt - travelledFt;
            double stopFt = SubTickStopFt(arrival.GroundSpeed, holdRateKtsPerSec);
            if (!held && (toClearFt > 0) && (toClearFt < stopFt))
            {
                output.WriteLine($"sub-tick {i}: HOLD at gs={arrival.GroundSpeed:F1}, tail {toClearFt:F1} ft to clear, stops in {stopFt:F1} ft");
                Assert.False(exit.Vacated, "the exit latched before the HOLD");
                Assert.True(RunwayOccupancy.IsVacating(arrival, body, runway, layout), "the tail is already clear at the HOLD");
                arrival.Ground.Hold = HoldDirective.HoldPosition;
                held = true;
            }

            LatLon before = arrival.Position;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: false));
            FlightPhysics.Update(arrival, SubTickSeconds);
            travelledFt += GeoMath.DistanceNm(before, arrival.Position) * GeoMath.FeetPerNm;
        }

        Assert.True(held, "the HOLD was never given");
        Assert.True(arrival.GroundSpeed < 0.01, $"the held aircraft is still moving at {arrival.GroundSpeed:F2} kt");
        Assert.True(arrival.Ground.IsImmobile, "the aircraft is still held");
        Assert.False(RunwayOccupancy.IsVacating(arrival, body, runway, layout), "the held aircraft did not roll past the bar");
        Assert.True(exit.Vacated, "the held aircraft past the bar has vacated 28R");
        Assert.True(arrival.Ground.AwaitingTaxiInCall, "the held aircraft past the bar owes the taxi-in call");
    }

    /// <summary>
    /// A HOLD given at speed as the exit turns off 28R: the held exit keeps steering along its path while it rolls to a stop, so
    /// the heading follows the exit's curve instead of freezing where the HOLD found it.
    /// </summary>
    [Fact]
    public void HeldAtSpeedOnTheExitCurve_KeepsSteeringAlongTheExit()
    {
        double latchFt = TravelToLatchFt();
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        double holdRateKtsPerSec = CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(arrival.AircraftType));
        double? holdGs = null;
        double holdHeadingDeg = 0;
        double travelledFt = 0;
        for (int i = 0; (i < MaxSubTicks) && !((holdGs is not null) && (arrival.GroundSpeed < 0.01)); i++)
        {
            Assert.Same(exit, arrival.Phases?.CurrentPhase);
            if ((holdGs is null) && ((latchFt - travelledFt) < SubTickStopFt(arrival.GroundSpeed, holdRateKtsPerSec)))
            {
                holdGs = arrival.GroundSpeed;
                holdHeadingDeg = arrival.TrueHeading.Degrees;
                arrival.Ground.Hold = HoldDirective.HoldPosition;
            }

            LatLon before = arrival.Position;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: false));
            FlightPhysics.Update(arrival, SubTickSeconds);
            travelledFt += GeoMath.DistanceNm(before, arrival.Position) * GeoMath.FeetPerNm;
        }

        double turnedDeg = GeoMath.AbsBearingDifference(holdHeadingDeg, arrival.TrueHeading.Degrees);
        output.WriteLine(
            $"HOLD at gs={holdGs:F1} kt, heading {holdHeadingDeg:F2}; stopped at {arrival.TrueHeading.Degrees:F2}, turned {turnedDeg:F2} deg"
        );
        Assert.True(holdGs > 5.0, $"the HOLD came at {holdGs:F1} kt, not at speed");
        Assert.True(arrival.GroundSpeed < 0.01, $"the held aircraft is still moving at {arrival.GroundSpeed:F2} kt");
        Assert.True(turnedDeg > 1.0, $"the held exit turned {turnedDeg:F2} deg along its curve; its steering froze at the HOLD");
        double offPathFt = DistanceToPathFt(ExitPath(layout, exit, arrival.AircraftType), arrival.Position);
        output.WriteLine($"at rest {offPathFt:F2} ft off the exit path");
        Assert.True(offPathFt <= HeldOffThePathFt, $"the held exit came to rest {offPathFt:F2} ft off its path, over {HeldOffThePathFt} ft");
    }

    /// <summary>
    /// A pull-up exit (SFO 28R E toward 28L) held at about 15 kt on its last segment, short of the route end: the held exit never
    /// stops dead where the navigator reports that end reached, nor completes; it keeps steering along the last bearing and brakes to
    /// rest at the taxi rate over the sub-tick braking distance, and its vacated state is the one its pose at rest gives.
    /// </summary>
    [Fact]
    public void PullUpExitHeldOnItsLastSegment_BrakesToRestAtTheTaxiRate_NoDeadStop()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", "EXIT E", autoPullUp: true);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        Assert.NotNull(exit.PlannedHandOffKts(arrival));
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway);
        var body = AircraftBody.Of(arrival.AircraftType);
        GroundNode end = ExitPath(layout, exit, arrival.AircraftType)[^1];
        double holdRateKtsPerSec = CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(arrival.AircraftType));
        double? holdGs = null;
        double stopFt = 0;
        double travelledFt = 0;
        string? deadStop = null;
        for (int i = 0; (i < MaxSubTicks) && !((holdGs is not null) && (arrival.GroundSpeed < 0.01)); i++)
        {
            Assert.Same(exit, arrival.Phases?.CurrentPhase);
            double toEndFt = GeoMath.DistanceNm(arrival.Position, end.Position) * GeoMath.FeetPerNm;
            if ((holdGs is null) && (arrival.Ground.LastNavDiag?.TargetNodeId < 0) && (arrival.GroundSpeed <= HeldOnTheLastSegmentKts))
            {
                holdGs = arrival.GroundSpeed;
                stopFt = SubTickStopFt(arrival.GroundSpeed, holdRateKtsPerSec);
                output.WriteLine(
                    $"sub-tick {i}: HOLD at gs={arrival.GroundSpeed:F1}, {toEndFt:F1} ft from route end {end.Id}, stops in {stopFt:F1} ft"
                );
                arrival.Ground.Hold = HoldDirective.HoldPosition;
            }

            double gsBefore = arrival.GroundSpeed;
            LatLon before = arrival.Position;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: true));
            FlightPhysics.Update(arrival, SubTickSeconds);
            if (holdGs is not null)
            {
                travelledFt += GeoMath.DistanceNm(before, arrival.Position) * GeoMath.FeetPerNm;
                deadStop ??= (gsBefore > 2.0) && (arrival.GroundSpeed < 0.01) ? $"sub-tick {i}: {gsBefore:F1} kt to rest in one sub-tick" : null;
            }
        }

        // One more sub-tick at rest: the latch judges the pose the tick starts from.
        PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: true));
        FlightPhysics.Update(arrival, SubTickSeconds);
        bool vacating = RunwayOccupancy.IsVacating(arrival, body, runway, layout);
        output.WriteLine($"at rest {travelledFt:F2} ft after the HOLD (sub-tick sum {stopFt:F2} ft); vacating={vacating}, vacated={exit.Vacated}");
        Assert.True(holdGs > 10.0, $"the HOLD came at {holdGs:F1} kt, not at speed");
        Assert.True(deadStop is null, deadStop);
        Assert.True(arrival.GroundSpeed < 0.01, $"the held aircraft is still moving at {arrival.GroundSpeed:F2} kt");
        Assert.Same(exit, arrival.Phases?.CurrentPhase);
        Assert.True(Math.Abs(travelledFt - stopFt) <= 2.0, $"stopped in {travelledFt:F2} ft; the taxi-rate sub-tick sum is {stopFt:F2} ft");
        Assert.Equal(!vacating, exit.Vacated);
    }

    /// <summary>
    /// Every SFO 28R exit leading to 28L, pulled up and held on its last segment at each sub-tick from the first one there to
    /// the route end, at the speed it reaches there: every held exit brakes to rest at the taxi rate over the sub-tick braking
    /// distance, its nose at or short of 28L's hold bar, even when the HOLD comes at the moment leaving the least room. One heavy
    /// row (B772 on E) beside the B738 rows.
    /// </summary>
    // C lies in 28R's displaced threshold area and N and P come inside a B738's rollout, so the crew calls unable (7110.65
    // 3-10-9.a) and takes T; L, D, K and R cover their right-angle geometry.
    [Theory]
    [InlineData("EXIT E", "B738")]
    [InlineData("EXIT K", "B738")]
    [InlineData("EXIT R", "B738")]
    [InlineData("EXIT D", "B738")]
    [InlineData("EXIT L", "B738")]
    [InlineData("EXIT T", "B738")]
    [InlineData("EXIT Q", "B738")]
    [InlineData("EXIT E", "B772")]
    public void PullUpExitToward28L_HeldAnywhereOnItsLastSegment_RestsShortOf28LBarAtTheTaxiRate(string exitCommand, string type)
    {
        var clock = Stopwatch.StartNew();
        int count = LastSegmentSubTicks(type, exitCommand);
        Assert.True(count > 0, $"{type} {exitCommand} never reached its last segment");
        List<HeldStop> stops = [.. Enumerable.Range(0, count).Select(k => HeldAtLastSegmentSubTick(type, exitCommand, k))];
        foreach (HeldStop s in stops)
        {
            output.WriteLine(
                $"  k={s.K}: HOLD at gs={s.HoldGs:F2} kt; nose {s.PastBarFt:F1} ft past 28L's bar; stopped in {s.TravelledFt:F2} ft "
                    + $"(sub-tick sum {s.StopFt:F2} ft)"
            );
        }

        HeldStop? worst = stops.MaxBy(s => s.PastBarFt);
        Assert.NotNull(worst);
        output.WriteLine(
            $"{type} {exitCommand}: {count} hold moments in {clock.Elapsed.TotalSeconds:F1} s; worst k={worst.K} at gs={worst.HoldGs:F2} kt, "
                + $"nose {worst.PastBarFt:F1} ft past 28L's bar, stopped in {worst.TravelledFt:F2} ft (sub-tick sum {worst.StopFt:F2} ft)"
        );
        Assert.True(worst.PastBarFt <= 0.0, $"held at k={worst.K}, the {type}'s nose rests {worst.PastBarFt:F1} ft past 28L's hold bar");
        Assert.All(stops, s => Assert.True(s.HoldGs >= FlightPhysics.StationaryGroundSpeedKts, $"k={s.K}: the HOLD came at rest ({s.HoldGs:F2} kt)"));
        Assert.All(
            stops,
            s =>
                Assert.True(
                    Math.Abs(s.TravelledFt - s.StopFt) <= 2.0,
                    $"k={s.K}: stopped in {s.TravelledFt:F2} ft; the taxi-rate sub-tick sum is {s.StopFt:F2} ft"
                )
        );
    }

    /// <summary>
    /// A held exit's stop: the last-segment sub-tick <paramref name="K"/> the HOLD came on, the speed (kts) it came at, the
    /// taxi-rate stop it gives (ft), the distance flown (ft) and how far (ft) the nose rests past 28L's bar (negative short of it).
    /// </summary>
    private sealed record HeldStop(int K, double HoldGs, double StopFt, double TravelledFt, double PastBarFt);

    private static bool OnLastSegment(AircraftState aircraft) => aircraft.Ground.LastNavDiag?.TargetNodeId < 0;

    /// <summary>
    /// How many sub-ticks an unheld pull-up <paramref name="type"/> sent <paramref name="exitCommand"/> spends on its exit's last
    /// segment, from the first one its navigator targets the route end until the route end (the exit hands off or leaves it).
    /// </summary>
    private int LastSegmentSubTicks(string type, string exitCommand)
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff(type, exitCommand, autoPullUp: true);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        int count = 0;
        for (int i = 0; (i < MaxSubTicks) && ReferenceEquals(exit, arrival.Phases?.CurrentPhase) && ((count == 0) || OnLastSegment(arrival)); i++)
        {
            count += OnLastSegment(arrival) ? 1 : 0;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: true));
            FlightPhysics.Update(arrival, SubTickSeconds);
        }

        return count;
    }

    /// <summary>
    /// Lands a pull-up <paramref name="type"/> on 28R sent <paramref name="exitCommand"/>, holds it on the
    /// <paramref name="k"/>-th sub-tick of its exit's last segment and runs it to rest; the stop, with the nose judged against
    /// 28L's bar on that exit.
    /// </summary>
    private HeldStop HeldAtLastSegmentSubTick(string type, string exitCommand, int k)
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff(type, exitCommand, autoPullUp: true);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        Assert.Equal(exitCommand["EXIT ".Length..], exit.ExitTaxiway);
        List<GroundNode> path = ExitPath(layout, exit, type);
        Assert.NotNull(exit.HoldTaxiway);
        (GroundNode bar28L, _, string parallelRunwayId, _, _) = Assert.NotNull(
            AirportGroundLayout.FindParallelRunwayCrossing(path[^2], path[^3], exit.HoldTaxiway, "28R")
        );
        Assert.True(parallelRunwayId.Contains("28L"), $"{exitCommand} leads to {parallelRunwayId}, not 28L");
        RunwayInfo? runway28L = NavigationDatabase.Instance.GetRunway("SFO", "28L");
        Assert.NotNull(runway28L);

        HeldStop stop = HoldAtLastSegmentSubTick(arrival, layout, exit, k);

        Assert.True(arrival.GroundSpeed < 0.01, $"k={k}: the held aircraft is still moving at {arrival.GroundSpeed:F2} kt");
        LatLon nose = AircraftBody.Of(type).PointOf(AircraftBodyPart.Nose, arrival.Position, arrival.TrueHeading.Degrees);
        return stop with { PastBarFt = RunwayHoldBars.DepthPastMarkingFt(layout, runway28L, bar28L, nose, arrival.Position) };
    }

    /// <summary>
    /// Drives a pull-up <paramref name="exit"/> a sub-tick at a time, holds it on the <paramref name="k"/>-th sub-tick its
    /// navigator targets the route end (its last segment), whatever its speed then, and runs it on to rest.
    /// </summary>
    private static HeldStop HoldAtLastSegmentSubTick(AircraftState arrival, AirportGroundLayout layout, RunwayExitPhase exit, int k)
    {
        double holdRateKtsPerSec = CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(arrival.AircraftType));
        int seen = 0;
        double? holdGs = null;
        double stopFt = 0;
        double travelledFt = 0;
        for (int i = 0; (i < MaxSubTicks) && !((holdGs is not null) && (arrival.GroundSpeed < 0.01)); i++)
        {
            Assert.True(
                ReferenceEquals(exit, arrival.Phases?.CurrentPhase),
                $"sub-tick {i}: the exit ended (now {arrival.Phases?.CurrentPhase?.Name})"
            );
            if ((holdGs is null) && OnLastSegment(arrival) && (seen++ == k))
            {
                holdGs = arrival.GroundSpeed;
                stopFt = SubTickStopFt(arrival.GroundSpeed, holdRateKtsPerSec);
                arrival.Ground.Hold = HoldDirective.HoldPosition;
            }

            LatLon before = arrival.Position;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: true));
            FlightPhysics.Update(arrival, SubTickSeconds);
            travelledFt += (holdGs is null) ? 0.0 : GeoMath.DistanceNm(before, arrival.Position) * GeoMath.FeetPerNm;
        }

        Assert.NotNull(holdGs);
        return new HeldStop(k, holdGs.Value, stopFt, travelledFt, 0.0);
    }

    /// <summary>
    /// The distance (ft) braking from <paramref name="groundSpeedKts"/> at <paramref name="rateKtsPerSec"/> covers, summed a physics
    /// sub-tick at a time as physics flies it (each sub-tick's speed after that sub-tick's braking), not v²/2a.
    /// </summary>
    private static double SubTickStopFt(double groundSpeedKts, double rateKtsPerSec)
    {
        double stopFt = 0;
        for (double v = groundSpeedKts - (rateKtsPerSec * SubTickSeconds); v > 0; v -= rateKtsPerSec * SubTickSeconds)
        {
            stopFt += v * SubTickSeconds * GeoMath.FeetPerNm / 3600.0;
        }

        return stopFt;
    }

    /// <summary>
    /// ATL A4 ends at a bar short of 26R's holding distance (<see cref="ShortBranchExitTests"/>): the exit stops on the runway, so
    /// it never latches vacated and never arms the taxi-in call, even with pull-up on.
    /// </summary>
    [Fact]
    public void InsideHoldingDistanceExit_NeverLatchesVacated()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("ATL", "26R", "C25A", "TST1", 1.0);
        Assert.NotNull(spawned);
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo _) = spawned;
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = true;
        Assert.True(engine.SendCommand("TST1", "EXIT A4").Success);

        HoldingAfterExitPhase? holding = null;
        for (int t = 1; (t <= 400) && (holding is null); t++)
        {
            engine.TickOneSecond();
            Assert.False(aircraft.Phases?.CurrentPhase is RunwayExitPhase { Vacated: true }, $"t={t}: the A4 exit latched vacated");
            Assert.False(aircraft.Ground.AwaitingTaxiInCall, $"t={t}: the A4 exit armed the taxi-in call");
            holding = aircraft.Phases?.CurrentPhase as HoldingAfterExitPhase;
        }

        Assert.NotNull(holding);
        Assert.True(holding.StoppedInsideHoldingDistance);
    }

    /// <summary>
    /// A snapshot a pre-V50 build wrote past the bar carries no <c>Vacated</c> and no armed call (that build armed it at the stop):
    /// the restored exit latches on its first tick, runs the vacate side effects once, and stops as live.
    /// </summary>
    [Fact]
    public void PreV50Snapshot_PastTheBar_RunsVacateSideEffectsOnce()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        int? bar = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase).TargetHoldShortNodeId;
        Assert.NotNull(bar);
        FirstClear(StepExit(arrival, layout, stopAfterFirstClear: true));
        Assert.True(Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase).Vacated);

        JsonNode json = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(arrival.ToSnapshot(), RecordingJsonOptions.Default));
        Assert.Equal(1, RemoveProperty(json, "Vacated"));
        AircraftSnapshotDto dto = Assert.IsType<AircraftSnapshotDto>(json.Deserialize<AircraftSnapshotDto>(RecordingJsonOptions.Default));
        var restored = AircraftState.FromSnapshot(dto, layout);
        restored.Ground.Layout = layout;
        restored.Ground.AwaitingTaxiInCall = false;
        Assert.False(Assert.IsType<RunwayExitPhase>(restored.Phases?.CurrentPhase).Vacated);

        List<Sample> after = StepExit(restored, layout, stopAfterFirstClear: false);

        Assert.True(after[0].AwaitingAfter, "the restored exit past the bar arms the taxi-in call on its first tick");
        Assert.True(after[0].VacatedAfter);
        Assert.Single(after, s => s.Marked.Contains(bar.Value));
        Assert.IsType<HoldingAfterExitPhase>(restored.Phases?.CurrentPhase);
    }

    /// <summary>
    /// How far (ft) an unheld B738 travels from the turn-off to the pose its exit latches vacated on: the distance its tail still has
    /// to go to clear 28R's marking, by the latch's own test, measured on an identical run.
    /// </summary>
    private double TravelToLatchFt()
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("B738", explicitExit: null, autoPullUp: false);
        RunwayExitPhase exit = Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase);
        double travelledFt = 0;
        for (int i = 0; i < MaxSubTicks; i++)
        {
            LatLon before = arrival.Position;
            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: false));
            FlightPhysics.Update(arrival, SubTickSeconds);
            if (exit.Vacated)
            {
                return travelledFt;
            }

            travelledFt += GeoMath.DistanceNm(before, arrival.Position) * GeoMath.FeetPerNm;
        }

        Assert.Fail("the unheld exit never latched vacated");
        return 0;
    }

    /// <summary>Removes every <paramref name="name"/> property in <paramref name="node"/>'s tree; returns how many it removed.</summary>
    private static int RemoveProperty(JsonNode? node, string name)
    {
        switch (node)
        {
            case JsonObject obj:
                int removed = obj.Remove(name) ? 1 : 0;
                return removed + obj.Select(p => p.Value).ToList().Sum(child => RemoveProperty(child, name));
            case JsonArray array:
                return array.ToList().Sum(child => RemoveProperty(child, name));
            default:
                return 0;
        }
    }

    /// <summary>
    /// A shallow high-speed exit whose bar lies far along the runway from where the tail leaves the pavement is still vacating 28R
    /// until its tail reaches that bar's marking (AIM 4-3-21.b, 2-3-5.a.1): T's only 28R bar is 241, Q's is 829.
    /// </summary>
    [Theory]
    [InlineData("EXIT T", 241)]
    [InlineData("EXIT Q", 829)]
    public void HighSpeedExit_StillVacatingUntilTheTailReachesItsBar(string exitCommand, int barNodeId)
    {
        (AirportGroundLayout layout, AircraftState arrival) = LandToTurnOff("E75L", exitCommand, autoPullUp: false);
        Assert.Equal(barNodeId, Assert.IsType<RunwayExitPhase>(arrival.Phases?.CurrentPhase).TargetHoldShortNodeId);
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway);
        GroundNode bar = layout.Nodes[barNodeId];
        var body = AircraftBody.Of(arrival.AircraftType);
        for (int i = 0; (i < MaxSubTicks) && (arrival.Phases?.CurrentPhase is RunwayExitPhase); i++)
        {
            if (!RunwayOccupancy.IsVacating(arrival, body, runway, layout))
            {
                LatLon tail = body.PointOf(AircraftBodyPart.Tail, arrival.Position, arrival.TrueHeading.Degrees);
                double depthFt = RunwayHoldBars.DepthPastMarkingFt(layout, runway, bar, tail, arrival.Position);
                Assert.True(
                    depthFt <= RunwayOccupancy.HoldLineFoulToleranceFt,
                    $"IsVacating released 28R with the tail {depthFt:F0} ft inside bar {barNodeId}'s marking on {exitCommand} "
                        + $"({RunwayHoldBars.CentrelineFt(runway, tail):F0} ft from the centreline) (AIM 4-3-21.b, 2-3-5.a.1)."
                );
                return;
            }

            PhaseRunner.Tick(arrival, Context(arrival, layout, [], autoPullUp: false));
            FlightPhysics.Update(arrival, SubTickSeconds);
        }

        Assert.Fail("the exit ended without IsVacating releasing 28R");
    }

    /// <summary>
    /// The exit's route, node by node: its path as its snapshot carries it, then the route end the exit builds past the bar, where a
    /// <paramref name="type"/>'s tail clears it (<see cref="RunwayTailClearance.StopPastBar"/>).
    /// </summary>
    private static List<GroundNode> ExitPath(AirportGroundLayout layout, RunwayExitPhase exit, string type)
    {
        List<int>? ids = Assert.IsType<RunwayExitPhaseDto>(exit.ToSnapshot()).ExitWaypointNodeIds;
        Assert.NotNull(ids);
        List<GroundNode> path = [.. ids.Select(id => layout.Nodes[id])];
        RunwayTailClearance.Stop stop = RunwayTailClearance.StopPastBar(layout, path[^1], path[^2], AircraftLength.ResolveFt(type));
        return [.. path, stop.Target];
    }

    /// <summary>
    /// The distance (ft) from <paramref name="p"/> to the nearest edge of <paramref name="path"/>: off the arc where two nodes are
    /// joined by one (the fillet the exit route flies), else off the straight's polyline through its shape points.
    /// </summary>
    private static double DistanceToPathFt(List<GroundNode> path, LatLon p) =>
        path.Zip(path.Skip(1), (a, b) => DistanceToEdgeFt(a, b, p)).DefaultIfEmpty(double.PositiveInfinity).Min();

    private static double DistanceToEdgeFt(GroundNode from, GroundNode to, LatLon p)
    {
        IGroundEdge? edge =
            from.Edges.FirstOrDefault(e => (e is GroundArc) && (e.OtherNode(from).Id == to.Id))
            ?? from.Edges.FirstOrDefault(e => e.OtherNode(from).Id == to.Id);
        if (edge is GroundArc arc)
        {
            return arc.Locate(from, p).OffFt;
        }

        if (edge is null)
        {
            return DistanceToChordFt(p, from.Position, to.Position);
        }

        List<LatLon> points =
        [
            edge.Nodes[0].Position,
            .. ((GroundEdge)edge).IntermediatePoints.Select(q => new LatLon(q.Lat, q.Lon)),
            edge.Nodes[1].Position,
        ];
        return points.Zip(points.Skip(1), (a, b) => DistanceToChordFt(p, a, b)).Min();
    }

    private static double DistanceToChordFt(LatLon p, LatLon a, LatLon b)
    {
        double cosLat = Math.Cos(a.Lat * Math.PI / 180.0);
        double ftPerDeg = 60.0 * GeoMath.FeetPerNm;
        double bx = (b.Lon - a.Lon) * cosLat * ftPerDeg;
        double by = (b.Lat - a.Lat) * ftPerDeg;
        double px = (p.Lon - a.Lon) * cosLat * ftPerDeg;
        double py = (p.Lat - a.Lat) * ftPerDeg;
        double lengthSq = (bx * bx) + (by * by);
        double f = lengthSq > 0.0 ? Math.Clamp(((px * bx) + (py * by)) / lengthSq, 0.0, 1.0) : 0.0;
        return Math.Sqrt(Math.Pow(px - (f * bx), 2) + Math.Pow(py - (f * by), 2));
    }

    private static Sample FirstClear(List<Sample> samples)
    {
        Sample? first = samples.FirstOrDefault(s => !s.VacatingBefore);
        Assert.NotNull(first);
        return first;
    }

    /// <summary>
    /// Lands a <paramref name="type"/> on SFO 28R with automatic pull-up as <paramref name="autoPullUp"/> says, sends
    /// <paramref name="explicitExit"/> when given, and ticks the engine until its exit has turned off the centreline.
    /// </summary>
    private (AirportGroundLayout Layout, AircraftState Arrival) LandToTurnOff(string type, string? explicitExit, bool autoPullUp)
    {
        SimulationEngine engine = SfoExitCapacityTests.CreateEngine(output);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = autoPullUp;

        TestVnasData.EnsureInitialized();
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        Assert.NotNull(layout);

        AircraftState arrival = SfoExitCapacityTests.AddArrival(engine, layout, Callsign, type, "28R");
        if (explicitExit is not null)
        {
            CommandResult result = engine.SendCommand(Callsign, explicitExit);
            Assert.True(result.Success, $"{explicitExit} failed: {result.Message}");
        }

        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            if (arrival.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false } exit)
            {
                output.WriteLine($"t={t}: {type} turning off 28R on {exit.ExitTaxiway} toward bar {exit.TargetHoldShortNodeId}");
                return (layout, arrival);
            }
        }

        Assert.Fail($"{type} never turned off 28R in 400 s; phase {arrival.Phases?.CurrentPhase?.Name}");
        return default;
    }

    /// <summary>
    /// Drives <paramref name="aircraft"/> one sub-tick at a time while its exit phase runs (or until the first sub-tick it is no
    /// longer vacating 28R, when <paramref name="stopAfterFirstClear"/>), recording each sub-tick.
    /// </summary>
    private List<Sample> StepExit(AircraftState aircraft, AirportGroundLayout layout, bool stopAfterFirstClear)
    {
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway);
        var body = AircraftBody.Of(aircraft.AircraftType);
        var samples = new List<Sample>();

        for (int i = 0; i < MaxSubTicks; i++)
        {
            if (aircraft.Phases?.CurrentPhase is not RunwayExitPhase exit)
            {
                return samples;
            }

            bool vacating = RunwayOccupancy.IsVacating(aircraft, body, runway, layout);
            double groundSpeed = aircraft.GroundSpeed;
            var marked = new List<int>();
            PhaseRunner.Tick(aircraft, Context(aircraft, layout, marked, autoPullUp: false));
            FlightPhysics.Update(aircraft, SubTickSeconds);

            var sample = new Sample(i, vacating, groundSpeed, aircraft.Ground.AwaitingTaxiInCall, exit.Vacated, marked);
            samples.Add(sample);
            if (!vacating || sample.AwaitingAfter || (marked.Count > 0))
            {
                output.WriteLine(
                    $"sub-tick {i}: vacating={vacating} gs={groundSpeed:F1} awaiting={sample.AwaitingAfter} vacated={sample.VacatedAfter} "
                        + $"marked=[{string.Join(",", marked)}]"
                );
            }

            if (stopAfterFirstClear && !vacating)
            {
                return samples;
            }
        }

        Assert.Fail($"{aircraft.Callsign} was still exiting after {MaxSubTicks} sub-ticks");
        return samples;
    }

    private static PhaseContext Context(AircraftState aircraft, AirportGroundLayout layout, List<int> marked, bool autoPullUp)
    {
        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        return new PhaseContext
        {
            Aircraft = aircraft,
            ActiveRunways = ActiveRunways.Empty,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = SubTickSeconds,
            Runway = runway,
            FieldElevation = runway?.ElevationFt ?? 0,
            GroundLayout = layout,
            Logger = SimLog.CreateLogger("RunwayVacatedAtTailTests"),
            AutoPullUpToParallel = autoPullUp,
            MarkHoldShortNodeOccupied = marked.Add,
        };
    }
}
