using Xunit;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A kept direct that leaves the published path holds the altitude assigned to the aircraft, not only the present one: level
/// at it when it is the present altitude, a climb to it when it is above and a descent to it when below, to the direct's fix
/// (AIM 5-4-7.f, as a held maintain is held). With no altitude assigned the present altitude is held as before.
/// </summary>
public class Yaat3418AssignedAltitudeHoldTests
{
    [Fact]
    public void Dct_OffPath_WithAnUnheldAssignedAltitude_HoldsItToTheFix()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);

        Send(engine, aircraft, $"DCT {holdFix}");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the off-path direct did not hold the assigned altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);

        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            AssertHolding(aircraft, 4000, t);
            Assert.True(aircraft.Altitude >= 3980, $"t={t}: at {aircraft.Altitude:F0}, below the held 4,000");
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the hold outlived the direct's fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_OffPath_AssignedBelowPresent_DescendsToAndHoldsIt()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);
        aircraft.Altitude = 4500;
        aircraft.Targets.TargetAltitude = 4500;

        Send(engine, aircraft, $"DCT {holdFix}");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the off-path direct did not hold the assigned altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);

        double lowest = aircraft.Altitude;
        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            AssertHolding(aircraft, 4000, t);
            Assert.True(aircraft.Altitude >= 3980, $"t={t}: at {aircraft.Altitude:F0}, below the held 4,000");
            lowest = Math.Min(lowest, aircraft.Altitude);
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(lowest <= 4050, $"never descended to the assigned 4,000: lowest {lowest:F0}");
    }

    [Fact]
    public void Dct_OffPath_AssignedAbovePresent_ClimbsToAndHoldsIt()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);
        aircraft.Altitude = 3500;
        aircraft.Targets.TargetAltitude = 4000;

        Send(engine, aircraft, $"DCT {holdFix}");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the off-path direct did not hold the assigned altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);

        double highest = aircraft.Altitude;
        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            AssertHolding(aircraft, 4000, t);
            Assert.True(aircraft.Altitude >= 3480, $"t={t}: at {aircraft.Altitude:F0}, below the present 3,500");
            highest = Math.Max(highest, aircraft.Altitude);
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(highest >= 3950, $"never climbed to the assigned 4,000: highest {highest:F0}");
    }

    /// <summary>
    /// The aircraft was established and descended by the published altitudes below an assigned altitude that no longer
    /// governs: the direct holds the present altitude, not the stale one (AIM 5-4-7.f: once established, published altitudes
    /// apply), and does not climb back to the assignment.
    /// </summary>
    [Fact]
    public void Dct_OffPath_StaleAssignedAboveAfterDescendingByThePublishedAltitudes_HoldsThePresentAltitude()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);
        aircraft.Altitude = 3500;
        aircraft.Targets.TargetAltitude = 3500;

        Send(engine, aircraft, $"DCT {holdFix}");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the off-path direct did not hold the present altitude");
        Assert.Equal(3500, aircraft.Targets.AssignedAltitude);
        Assert.Equal(3500, aircraft.Targets.TargetAltitude);

        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            AssertHolding(aircraft, 3500, t);
            Assert.InRange(aircraft.Altitude, 3480, 3520);
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the hold outlived the direct's fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_OnPath_WithAnUnheldAssignedAltitude_HoldsNothing()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, $"DCT {holdFix}");

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "a direct that stays on the published path held an altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void DctfThroughAnOffProcedureLeadIn_WithAnUnheldAssignedAltitude_HoldsItThroughTheLeadIn()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCTF GONNA ZEBED");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the lead-in direct did not hold the assigned altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "ZEBED"), 1800);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the lead-in through GONNA released the held altitude");
        AssertHolding(aircraft, 4000, 0);
        Assert.InRange(aircraft.Altitude, 3950, 4050);
    }

    [Fact]
    public void Dct_ToAnotherTransition_WithAnUnheldAssignedAltitude_HoldsIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["WIGGL", "CHRLE"], 0, "JAPP L28L");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT SNS");

        Assert.Equal("SNS", aircraft.Phases?.ActiveApproach?.TransitionName);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the rebuilt chain did not hold the assigned altitude");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void LeadInHoldStart_WithAnUnheldAssignedAltitude_HoldsItFromTheSequencedFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCT SNS MINCK");

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: the direct from the current fix holds at once");
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "MINCK"), 1800);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the lead-in did not hold the assigned altitude from SNS");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        AssertHolding(aircraft, 4000, 0);
        Assert.InRange(aircraft.Altitude, 3950, 4050);
    }

    [Fact]
    public void Dct_OffPath_WithAnUnheldAssignedAltitude_AndACfixAtTheDctFix_TheCrossingGoverns()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);

        Send(engine, aircraft, $"DCT {holdFix}, CFIX {holdFix} A050");

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "a crossing at the direct's fix did not release the hold");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        engine.TickOneSecond();
        Assert.True(aircraft.Targets.TargetAltitude > 4200, $"the crossing did not govern the leg: target {aircraft.Targets.TargetAltitude}");
    }

    [Fact]
    public void Dct_OffPath_WithAnUnheldAssignedAltitude_AndACfixFloorAtALaterFix_HoldsItToTheFixFirst()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string laterFix = FirstFixPastHold(procedure);
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);
        aircraft.Altitude = 4000;
        aircraft.Targets.AssignedAltitude = 3500;

        Send(engine, aircraft, $"DCT {holdFix}, CFIX {laterFix} A050");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the later crossing cleared the held altitude");
        Assert.Equal(3500, aircraft.Targets.AssignedAltitude);
        engine.TickOneSecond();
        Assert.Equal(3500, aircraft.Targets.TargetAltitude);

        // The crossing floor at the later fix does not clear the hold: the held altitude stands to the direct's fix and the
        // crossing applies at its own fix (a YAAT convention, not AIM 4-4-10.e).
        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            AssertHolding(aircraft, 3500, t);
            Assert.True(aircraft.Altitude <= 4020, $"t={t}: at {aircraft.Altitude:F0}, above the held 3,500");
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the hold outlived the direct's fix");
        TickUntil(engine, aircraft, () => aircraft.Altitude > 4200, 1800);
    }

    [Fact]
    public void Dct_OffPath_HeldAssignedAltitude_SnapshotRoundTrip_KeepsFlagAndAltitude()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CAPP", AbeamOffThePathNm);
        AssertSnsOffThePath(aircraft, holdFix);
        Send(engine, aircraft, $"DCT {holdFix}");

        AircraftState restored = RoundTrip(aircraft);

        Assert.True(ApproachAltitudeHold.IsHeld(restored), "the held assigned altitude did not survive the snapshot");
        Assert.Equal(4000, restored.Targets.AssignedAltitude);
        Assert.Equal(4000, restored.Targets.TargetAltitude);
    }
}
