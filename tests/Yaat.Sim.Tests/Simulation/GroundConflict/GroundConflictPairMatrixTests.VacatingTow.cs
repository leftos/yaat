using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>Who holds between a tow and a taxier that is vacating a runway, has just stopped vacating it, or never was.</summary>
public partial class GroundConflictPairMatrixTests
{
    /// <summary>What the tow is doing when the taxier meets it.</summary>
    public enum TowState
    {
        NotStarted,
        Moving,
        Stopped,
    }

    /// <summary>A vacating taxier is not limited for the tow, whatever the tow is doing.</summary>
    [Theory]
    [InlineData(TowState.NotStarted)]
    [InlineData(TowState.Moving)]
    [InlineData(TowState.Stopped)]
    public void PushTaxier_TaxierVacating_IsNeverHeldForTheTow(TowState state)
    {
        if (StageCarveOut() is not { } run)
        {
            return;
        }

        SetTow(run.Tow, run.Movers[0], state);
        string[] log = RunPass(run.Layout, run.Movers, null);

        _output.WriteLine(string.Join("\n", log));
        Assert.Null(run.Vacating.Ground.SpeedLimit);
        Assert.DoesNotContain(log, l => l.Contains("ARR→PSH: path fouls", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains(", PSH holds (", StringComparison.Ordinal));
    }

    /// <summary>A taxier that never vacated a runway holds for a tow whose path its own fouls, whatever the tow is doing.</summary>
    [Theory]
    [InlineData(TowState.NotStarted)]
    [InlineData(TowState.Moving)]
    [InlineData(TowState.Stopped)]
    public void PushTaxier_TaxierNeverVacating_HoldsForTheTow(TowState state)
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        LatLon at = Project(stand.Position, push, PushedOffFt);
        AircraftState tow = TowAcross(at, push);
        LatLon across = Project(Project(at, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
        AircraftState taxier = RoutedTaxierTo(across, push + 90.0, RouteNodeToward(layout, across, push + 90.0), CrossingType);
        var mover = new RunMover(tow, PushKts, push);
        SetTow(tow, mover, state);
        string[] log = RunPass(layout, [mover, new RunMover(taxier, MoverKts, push + 90.0)], null);

        _output.WriteLine(string.Join("\n", log));
        Assert.Contains(log, l => l.Contains("ARR→PSH: path fouls", StringComparison.Ordinal));
        Assert.NotNull(taxier.Ground.SpeedLimit);
        Assert.Null(tow.Ground.SpeedLimit);
    }

    /// <summary>
    /// The vacating taxier flown on past the tow: on the pass its vacating rank lapses, still beside the tow, the tow holds as it did
    /// the pass before and the taxier is not held as well; from there to the end the two never touch.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierStopsVacatingBesideTheTow_TheTowGoesOnHoldingAndNothingTouches()
    {
        if (StageCarveOut() is not { } run)
        {
            return;
        }

        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        int? lapsedAt = null;
        bool towHeldBefore = false;
        double leastFt = double.MaxValue;
        for (int pass = 0; pass < ManyPasses; pass++)
        {
            bool vacating = RunwayOccupancy.IsVacating(run.Vacating, AircraftBody.Of("E75L"), runway, run.Layout);
            string[] log = RunFlownPass(run);
            leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(run.Tow, false, run.Vacating));
            bool towHeld = log.Any(l => l.Contains(", PSH holds (", StringComparison.Ordinal));
            if (!vacating && (lapsedAt is null))
            {
                lapsedAt = pass;
                _output.WriteLine($"rank lapses on pass {pass}\n{string.Join("\n", log)}");
                Assert.True(towHeldBefore, "staging: the tow was not held on the last vacating pass");
                Assert.True(towHeld, "the tow is let go on the pass the taxier stops vacating");
                Assert.Null(run.Vacating.Ground.SpeedLimit);
            }

            towHeldBefore = towHeld;
        }

        Assert.True(lapsedAt is not null, "staging: the taxier never stopped vacating");
        Assert.True(leastFt > 0.0, FormattableString.Invariant($"the tow and the taxier touched: {leastFt:F2} ft"));
    }

    private static void SetTow(AircraftState tow, RunMover mover, TowState state)
    {
        if (state == TowState.NotStarted)
        {
            tow.IndicatedAirspeed = 0.0;
            return;
        }

        for (int pass = 0; (pass < 20) && (tow.Phases?.CurrentPhase is PushbackPhase { HasMoved: false }); pass++)
        {
            Advance(mover);
        }

        Assert.True(tow.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }, "staging: the tow never moved");
        if (state == TowState.Stopped)
        {
            tow.IndicatedAirspeed = 0.0;
        }
    }

    /// <summary>
    /// An E75L creeping off SFO's 28L onto T at 1.5 kt, its nose 30 deg off its route, and a B738 towed at 3 kt from 190 ft to the
    /// side of it, pushed obliquely across T ahead of it: a vacating aircraft is never held for a tow, so the tow holds, braking
    /// to its last clear sample and stopping there at 0 kt with the taxier as what it yields to. It stays held while the
    /// taxier's own pose is in the zone, through the end of the taxier's vacating rank, and is never handed back to the pushback
    /// rules. It does not wait for traffic out of range: once the two are over
    /// <see cref="GroundConflictDetector.PushbackBufferFt"/> apart it goes on, though the paths still meet, and when that brings
    /// them back in range, the taxier then standing in the way, it stops again before the floor between the two is reached.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierVacatingARunway_TheTowGoesOnOnceItIsOutOfRangeAndStopsAgainWhenItIsBack()
    {
        if (StageCarveOut() is not { } run)
        {
            return;
        }

        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        int stoppedAt = -1;
        int clearAt = -1;
        int inZonePastVacating = 0;
        double heldWithinFt = 0.0;
        for (int pass = 0; (pass < ManyPasses) && (clearAt < 0); pass++)
        {
            bool vacating = RunwayOccupancy.IsVacating(run.Vacating, AircraftBody.Of("E75L"), runway, run.Layout);
            double apartFt = ApartFt(run);
            string[] log = RunFlownPass(run);
            Assert.DoesNotContain(log, l => l.Contains("left to the pushback rules", StringComparison.Ordinal));
            string[] zones = [.. log.Where(l => l.Contains("PSH/ARR: zone entry", StringComparison.Ordinal))];
            Assert.All(zones, l => Assert.Contains(", PSH holds (", l, StringComparison.Ordinal));
            if (!vacating && zones.Any(l => l.EndsWith("PSH holds (the other is in the zone)", StringComparison.Ordinal)))
            {
                inZonePastVacating++;
            }

            if ((stoppedAt < 0) && log.Any(IsZoneStop))
            {
                stoppedAt = pass;
            }
            else if ((stoppedAt >= 0) && (zones.Length == 0))
            {
                clearAt = pass;
                Assert.True(apartFt > GroundConflictDetector.PushbackBufferFt, $"let go in range, {apartFt} ft apart");
            }

            heldWithinFt = (clearAt < 0) ? Math.Max(heldWithinFt, apartFt) : heldWithinFt;
        }

        Assert.True(inZonePastVacating > 0, "the tow must stay held (the other is in the zone) after the taxier's vacating rank lapses");
        Assert.True(heldWithinFt <= GroundConflictDetector.PushbackBufferFt, $"held out of range, {heldWithinFt} ft apart");
        (int backAt, double leastFt) = StopsAgain(run, clearAt);
        string passes = $"stopped {stoppedAt}, out of range {clearAt}, back in the zone {backAt}";
        _output.WriteLine(FormattableString.Invariant($"{passes}, least clearance after {leastFt:F1} ft: {GroundTrace.OutcomeOf(run.Tow)}"));
        Assert.Equal("stopped 64, out of range 310, back in the zone 314", passes);
        double floorFt = GroundOutlineSweep.PairWingtipBufferFt(
            GroundOutlineSize.Of(AircraftFootprint.FromType(run.Tow.AircraftType), towedNoseFirst: false).DesignGroup,
            GroundOutlineSize.Of(AircraftFootprint.FromType(run.Vacating.AircraftType), towedNoseFirst: false).DesignGroup
        );
        Assert.True(leastFt >= floorFt - GroundOutlineSweep.OutlineClearanceSlackFt, $"{leastFt} ft apart, floor {floorFt}");
    }

    private static double ApartFt(CarveOutRun run) => GeoMath.DistanceNm(run.Tow.Position, run.Vacating.Position) * GeoMath.FeetPerNm;

    /// <summary>
    /// Flies on from pass <paramref name="from"/>, on which the tow was let go, until the two share a zone again, then leaves the
    /// taxier standing where it is and the tow running until it is at rest for it.
    /// </summary>
    /// <returns>The pass the two shared a zone again on, and the least clearance between their outlines, feet.</returns>
    private static (int BackAt, double LeastFt) StopsAgain(CarveOutRun run, int from)
    {
        int backAt = from + 1;
        while ((backAt < from + ManyPasses) && !RunFlownPass(run).Any(l => l.Contains("PSH/ARR: zone entry", StringComparison.Ordinal)))
        {
            backAt++;
        }

        Assert.True(run.Tow.GroundSpeed > 0.0, "the tow never went on");
        RunMover[] taxierStanding = [run.Movers[0], new RunMover(run.Vacating, FreeKts: 0.0, run.Movers[1].TravelDeg)];
        run.Vacating.IndicatedAirspeed = 0.0;
        double leastFt = double.MaxValue;
        bool stopped = false;
        for (int pass = 0; (pass < ManyPasses) && !stopped; pass++)
        {
            string[] log = RunPass(run.Layout, taxierStanding, null);
            leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(run.Tow, false, run.Vacating));
            stopped = (run.Tow.GroundSpeed <= 0.0) && log.Any(IsZoneStop);
        }

        Assert.True(stopped, $"the tow never stopped again: gs={run.Tow.GroundSpeed:F2}");
        return (backAt, leastFt);
    }
}
