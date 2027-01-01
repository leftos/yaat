using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>The random stream of a pool drawing beacon codes travels with the snapshot.</summary>
public sealed class BeaconCodePoolDrawSnapshotTests
{
    private const int Seed = 4747;
    private static readonly BeaconFlight Flight = new(false, "");

    public BeaconCodePoolDrawSnapshotTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static BeaconBankSet Banks() =>
        BeaconBankSet.FromStars([
            new BeaconCodeBankConfig
            {
                Type = "Ifr",
                Start = 4601,
                End = 4677,
            },
        ]);

    private static SimulationEngine Engine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };

    private static uint[] Draw(SimulationEngine engine, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => engine.BeaconCodePool.AssignCode(Flight))];

    /// <summary>Puts one aircraft on each code, since a snapshot knows the codes in use from the aircraft.</summary>
    private static void Fly(SimulationEngine engine, uint[] codes)
    {
        foreach (uint code in codes)
        {
            engine.World.AddAircraft(
                new AircraftState
                {
                    Callsign = $"N{code}",
                    AircraftType = "B738",
                    Position = new LatLon(37.80, -122.00),
                    TrueHeading = new TrueHeading(0),
                    TrueTrack = new TrueHeading(0),
                    Transponder = new AircraftTransponder
                    {
                        Code = code,
                        AssignedCode = code,
                        Mode = "C",
                    },
                    FlightPlan = new AircraftFlightPlan { HasFlightPlan = true, FlightRules = "IFR" },
                    Track = new AircraftTrack(),
                }
            );
        }
    }

    private static StateSnapshotDto ThroughJson(SimulationEngine engine) =>
        JsonSerializer.Deserialize<StateSnapshotDto>(
            JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default),
            RecordingJsonOptions.Default
        )!;

    [Fact]
    public void RestoredPool_DrawsTheSameNextCodes()
    {
        SimulationEngine live = Engine();
        live.BeaconCodePool.DrawFromBanks(Banks(), Seed);
        Fly(live, Draw(live, 5));
        StateSnapshotDto snapshot = ThroughJson(live);
        SimulationEngine restored = Engine();
        restored.BeaconCodePool.DrawFromBanks(Banks(), Seed);

        restored.RestoreFromSnapshot(snapshot);

        Assert.Equal(Draw(live, 5), Draw(restored, 5));
    }

    [Fact]
    public void PoolDrawingInOrder_LeavesTheStreamOutOfTheSnapshot()
    {
        BeaconCodePoolDto dto = Engine().CaptureSnapshot().Server!.BeaconCodePool!;

        Assert.DoesNotContain("\"Rng\"", JsonSerializer.Serialize(dto, RecordingJsonOptions.Default), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SnapshotWithNoStream_LeavesThePoolsStreamAtItsSeed()
    {
        StateSnapshotDto snapshot = ThroughJson(Engine());
        SimulationEngine restored = Engine();
        restored.BeaconCodePool.DrawFromBanks(Banks(), Seed);
        SimulationEngine fresh = Engine();
        fresh.BeaconCodePool.DrawFromBanks(Banks(), Seed);

        restored.RestoreFromSnapshot(snapshot);

        Assert.Equal(Draw(fresh, 5), Draw(restored, 5));
    }
}
