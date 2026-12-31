using Xunit;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An aircraft leaving a runway on its exit has no taxi route, but its exit path says where it goes: released from a mutual stop,
/// it is judged by that path as a taxier is by its route.
/// </summary>
[Collection("GroundConflictDebugSink")]
public class GroundConflictExitingGoerTests(ITestOutputHelper output)
{
    /// <summary>How far ahead of the exiting aircraft the taxier stands, nose to nose with it, feet.</summary>
    private const double AheadFt = 90.0;

    /// <summary>
    /// A C25A landed on OAK 28R and exiting on P, past its turn-off, meets a C172 taxiing at it on its exit path: the pair takes a
    /// mutual stop that holds the C172, and the C25A, whose exit path runs into it, is stopped short of it too.
    /// </summary>
    [Fact]
    public void ExitingAircraftReleasedFromAMutualStop_ExitPathRunsIntoTheHeldTaxier_StopsShort()
    {
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", "C25A", "TST1", 1.0) is not { } spawned)
        {
            return;
        }

        (SimulationEngine engine, AircraftState arrival, _) = spawned;
        for (int t = 1; (t <= 300) && !IsPastItsTurnOff(arrival); t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(IsPastItsTurnOff(arrival), "staging: the arrival never got past its turn-off");
        LatLon ahead = GeoMath.ProjectPoint(arrival.Position, arrival.TrueHeading, AheadFt / GeoMath.FeetPerNm);
        TrueHeading back = arrival.TrueHeading.ToReciprocal();
        var taxier = new AircraftState
        {
            Callsign = "ZZZ9",
            AircraftType = "C172",
            Position = ahead,
            TrueHeading = back,
            TrueTrack = back,
            IndicatedAirspeed = 10.0,
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        var log = new List<string>();
        GroundConflictDetector.ApplySpeedLimits([arrival, taxier], arrival.Ground.Layout, 0, log.Add);
        log.ForEach(output.WriteLine);

        Assert.Contains(log, line => line.Contains("mutual stop: ZZZ9 holds, TST1 proceeds", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("[GoerFoul] TST1 fouls ZZZ9: both held", StringComparison.Ordinal));
        Assert.True(taxier.Ground.SpeedLimit is 0.0, $"the taxier is not held: {taxier.Ground.SpeedLimit}");
        Assert.True(arrival.Ground.SpeedLimit is not null, "the exiting aircraft was given no stop");
    }

    private static bool IsPastItsTurnOff(AircraftState arrival) =>
        arrival.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false, IsOnTurnOff: false };
}
