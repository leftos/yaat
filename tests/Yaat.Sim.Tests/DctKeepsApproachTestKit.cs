using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// The helpers the tests of a direct-to on a cleared approach share: the engine and its commands, the kept and cancelled
/// clearance, snapshots, and the altitude held to a procedure turn's fix.
/// </summary>
internal static class DctKeepsApproachTestKit
{
    /// <summary>A controller's crossing restriction as the chain stores it: its kind and altitude, stamped ATC.</summary>
    internal static CifpAltitudeRestriction Atc(CifpAltitudeRestrictionType kind, int feet) =>
        new(kind, feet) { Source = CifpAltitudeRestrictionSource.Atc };

    internal static void AssertKept(AircraftState aircraft, ApproachClearance cleared)
    {
        Assert.Same(cleared, aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("cancelled by", StringComparison.Ordinal));
    }

    /// <summary>The direct cancelled the approach (<see cref="AssertGone"/>) with the warning.</summary>
    internal static void AssertCancelled(AircraftState aircraft)
    {
        AssertGone(aircraft);
        Assert.Contains(
            aircraft.PendingWarnings,
            w => w.StartsWith(aircraft.Callsign, StringComparison.Ordinal) && w.Contains("cancelled by", StringComparison.Ordinal)
        );
    }

    /// <summary>The clearance is gone, and no intercept is left running or ahead.</summary>
    internal static void AssertGone(AircraftState aircraft)
    {
        Assert.Null(aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.Phases?.Phases ?? [], p => p is InterceptCoursePhase { Status: PhaseStatus.Active or PhaseStatus.Pending });
    }

    internal static AircraftState RoundTrip(AircraftState aircraft)
    {
        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        AircraftSnapshotDto dto = Assert.IsType<AircraftSnapshotDto>(
            JsonSerializer.Deserialize<AircraftSnapshotDto>(json, RecordingJsonOptions.Default)
        );
        return AircraftState.FromSnapshot(dto, null);
    }

    internal static LatLon FixPosition(string fixName)
    {
        TestVnasData.EnsureInitialized();
        (double Lat, double Lon) position = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition(fixName));
        return new LatLon(position.Lat, position.Lon);
    }

    internal static SimulationEngine NewEngine(string airportId) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "dct-keeps-approach",
                ScenarioName = "dct keeps approach",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airportId,
                CommandRunDelayMinSeconds = 0,
                CommandRunDelayMaxSeconds = 0,
            },
        };

    internal static void Send(SimulationEngine engine, AircraftState aircraft, string text)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, text);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }

    internal static ProcedureTurnPhase.PtState StateOf(ProcedureTurnPhase turn) =>
        (ProcedureTurnPhase.PtState)((ProcedureTurnPhaseDto)turn.ToSnapshot()).State;

    /// <summary>While held the target is the held altitude, or none once physics has levelled the aircraft there.</summary>
    internal static void AssertHolding(AircraftState aircraft, int held, int t) =>
        Assert.True(
            (aircraft.Targets.TargetAltitude is null) || (aircraft.Targets.TargetAltitude == held),
            $"t={t} at {aircraft.Altitude:F0}: target {aircraft.Targets.TargetAltitude}, not the held {held}"
        );

    /// <summary>
    /// On every tick of the leg to the turn's fix the altitude is held: the target is the held altitude (or none once level
    /// there) and the aircraft stays within 50 ft of it.
    /// </summary>
    internal static void AssertHeldToTheTurnFix(SimulationEngine engine, AircraftState aircraft, ProcedureTurnPhase turn, int held)
    {
        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, $"the turn never reached {turn.FixName}");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the held {held} was released before {turn.FixName}");
            AssertHolding(aircraft, held, t);
            Assert.True(Math.Abs(aircraft.Altitude - held) <= 50, $"t={t}: at {aircraft.Altitude:F0}, not the held {held}");
            engine.TickOneSecond();
        }
    }

    /// <summary>The turn's fix releases the held altitude; from outbound the target is the turn's minimum.</summary>
    internal static void AssertReleasedAtTheTurnFix(AircraftState aircraft, int minimum)
    {
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at the turn fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(minimum, aircraft.Targets.TargetAltitude);
    }

    internal static void TickUntil(SimulationEngine engine, AircraftState aircraft, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && (!done()); t++)
        {
            engine.TickOneSecond();
        }

        string phases = (aircraft.Phases is { } list) ? string.Join(" ", list.Phases.Select(p => $"{p.Name}:{p.Status}")) : "none";
        Assert.True(
            done(),
            $"the condition did not hold within {maxSeconds} s; phases {phases}; warnings {string.Join(" / ", aircraft.PendingWarnings)}"
        );
    }
}
