using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;
using static Yaat.Sim.Tests.Sfo19LPublishedMissedTests;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3489: a snapshot restore re-resolves <see cref="ApproachClearance.Procedure"/> from nav data, so a go-around after a
/// rewind or a recording restore builds the published missed approach instead of nothing. Real KSFO CIFP.
/// </summary>
public class MissedApproachRestoreTests
{
    /// <summary>A clearance restored from a snapshot carries its procedure again, re-resolved by airport and approach id.</summary>
    [Fact]
    public void FromSnapshot_ReResolvesTheProcedure()
    {
        TestVnasData.EnsureInitialized();
        var live = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I19L",
            AirportCode = "KSFO",
            RunwayId = "19L",
            FinalApproachCourse = new TrueHeading(193.8),
            Procedure = null,
        };

        var restored = ApproachClearance.FromSnapshot(live.ToSnapshot());

        Assert.Equal("I19L", Assert.IsType<CifpApproachProcedure>(restored.Procedure).ApproachId);
    }

    /// <summary>
    /// A go-around 0.8 NM from the threshold after a snapshot round trip queues the published missed approach the uninterrupted
    /// go-around does: the same phases, opening at PRTLA, and it clears the altitude assigned before it.
    /// </summary>
    [Fact]
    public void GoAround_AfterARoundTripMidApproach_FliesThePublishedMissed()
    {
        (SimulationEngine _, AircraftState aircraft) = OnShortFinal(0.8);
        aircraft.Targets.AssignedAltitude = 5000;
        AircraftState restored = RoundTrip(aircraft);

        ApproachClearance clearance = Assert.IsType<ApproachClearance>(restored.Phases?.ActiveApproach);
        Assert.Equal("I19L", Assert.IsType<CifpApproachProcedure>(clearance.Procedure).ApproachId);
        Assert.Equal(5000.0, restored.Targets.AssignedAltitude);

        SimulationEngine resumed = NewEngine("SFO");
        resumed.World.AddAircraft(restored);
        Send(resumed, restored, "GA");
        Assert.Null(restored.Targets.AssignedAltitude);

        PhaseList phases = Assert.IsType<PhaseList>(restored.Phases);
        Assert.IsType<GoAroundPhase>(phases.CurrentPhase);
        ApproachNavigationPhase missed = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(missed.IsMissedApproach);
        Assert.Equal("PRTLA", missed.Fixes[0].Name);
    }
}
