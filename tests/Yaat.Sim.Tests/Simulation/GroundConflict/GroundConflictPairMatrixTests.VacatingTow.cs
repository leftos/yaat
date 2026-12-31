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
}
