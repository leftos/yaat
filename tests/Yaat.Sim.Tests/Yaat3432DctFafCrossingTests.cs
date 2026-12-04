using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct kept on a cleared approach with a crossing at the final approach fix or inside it. Outside the FAF on the final
/// the crossing is flown and carried as the held altitude until the FAF (AIM 4-4-10.a and g; AIM 5-4-7.f); one below a
/// published minimum, at the fix or at a fix ahead before the FAF, is unable (AIM 5-4-5.b.1). Inside the FAF, established,
/// a crossing the 3-degree path meets within 100 ft is honoured and any other is unable with the approach unchanged: on an
/// approach with vertical guidance the guidance, not the minimum, protects the descent (AIM 5-4-5.b.5); on one without, the
/// unable is a sim convention (continuous stabilised descent). A crossing speed at a fix within five miles of the threshold
/// is unable (7110.65 5-7-1.b.4). Outside the FAF on the navigation legs the crossing is written on the chain as before. Inside or outside is
/// where the aircraft is along the final, never what it flew before.
/// </summary>
public class Yaat3432DctFafCrossingTests
{
    [Fact]
    public void Dct_ToTheFafNotEstablished_WithACrossingAboveThePresentAltitude_ClimbsToIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedOnTheNavigationLegs();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        double start = aircraft.Altitude;

        Send(engine, aircraft, "DCT MINCK, CFIX MINCK 050");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), NavigationFixAhead(aircraft, "MINCK").Altitude);
        TickFor(engine, 90);
        Assert.True(aircraft.Altitude > start + 200, $"at {aircraft.Altitude:F0}: no climb from {start:F0} toward 5,000");
    }

    [Fact]
    public void Dct_ToTheFafNotEstablished_WithAHeldPresentAltitude_TheCrossingGovernsFromTheDctFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedOnTheNavigationLegs();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "CM 040");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "fixture: the maintain is not held until established");

        Send(engine, aircraft, "DCT MINCK, CFIX MINCK 030");

        AssertKept(aircraft, cleared);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude still stands against the crossing at the DCT fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 3000), NavigationFixAhead(aircraft, "MINCK").Altitude);
    }

    [Theory]
    [InlineData("DCT MINCK, CFIX MINCK {0}")]
    [InlineData("DCTF MINCK/{0}")]
    [InlineData("CFIX MINCK {0}, DCT MINCK")]
    [InlineData("DCT MINCK, CFIX MINCK A{0}")]
    public void Dct_OnFinalOutsideTheFaf_ToTheFaf_WithACrossingAboveTheAircraft_KeepsTheApproachAndClimbsToIt(string form)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double start = aircraft.Altitude;
        int crossing = RoundUp(start + 500);

        CommandResult result = SendOk(engine, aircraft, string.Format(CultureInfo.InvariantCulture, form, Hundreds(crossing)));

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.DoesNotContain("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossing is not held until the FAF");
        Assert.Equal(crossing, aircraft.Targets.AssignedAltitude);
        TickFor(engine, 60);
        Assert.False(IsInside(aircraft), "fixture: reached the FAF before the climb");
        Assert.True(aircraft.Altitude >= start + 200, $"at {aircraft.Altitude:F0}: no climb from {start:F0} toward {crossing}");
    }

    [Theory]
    [InlineData("DCT MINCK, CFIX MINCK 017")]
    [InlineData("DCTF MINCK/017")]
    [InlineData("DCT MINCK, CFIX MINCK B017")]
    public void Dct_OnFinalOutsideTheFaf_ToTheFaf_WithACrossingBelowTheAircraft_DescendsToItAndHoldsUntilTheFaf(string text)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        AssertHighEnoughFor1700(aircraft);

        SendOk(engine, aircraft, text);

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossing is not held until the FAF");
        Assert.Equal(1700, aircraft.Targets.AssignedAltitude);
        Assert.Equal(1700, aircraft.Targets.TargetAltitude);
        for (int t = 0; !IsInside(aircraft); t++)
        {
            Assert.True(t < 900, "the published FAF was never reached");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: 1,700 was released before the FAF");
            Assert.True(aircraft.Altitude >= 1650, $"t={t}: at {aircraft.Altitude:F0}, below the crossing before the FAF");
            engine.TickOneSecond();
        }

        Assert.True(aircraft.Altitude <= 1750, $"at {aircraft.Altitude:F0} at the FAF, not down to 1,700");
    }

    [Theory]
    [InlineData('A')]
    [InlineData('B')]
    public void Dct_OnFinalOutsideTheFaf_ToTheFaf_WithAnAlreadyMetCrossing_WritesNoHold(char kind)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        AssertHighEnoughFor1700(aircraft);
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        int crossing = (kind == 'A') ? Math.Max(1700, RoundDown(aircraft.Altitude - 500)) : RoundUp(aircraft.Altitude + 500);

        CommandResult result = SendOk(engine, aircraft, $"DCT MINCK, CFIX MINCK {kind}{Hundreds(crossing)}");

        AssertKept(aircraft, cleared);
        Assert.DoesNotContain("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an already-met crossing was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// An "at or above" under MINCK's published floor, from below the floor: the judged restriction (the floor) is held, not
    /// the typed altitude.
    /// </summary>
    [Fact]
    public void Dct_OnFinalOutsideTheFaf_AnAtOrAboveUnderThePublishedFloor_HoldsTheFloor()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf(1500);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        int floor = PublishedFloor("KMRY", "I10R", "MINCK");
        Assert.True((aircraft.Altitude < floor) && (floor > 1500), $"fixture: at {aircraft.Altitude:F0} with MINCK's floor {floor}");

        SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK A015");

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the floor is not held until the FAF");
        Assert.Equal(floor, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>An "at or below" over MINCK's floor is the window down to the floor: from above it, its ceiling is held.</summary>
    [Fact]
    public void Dct_OnFinalOutsideTheFaf_AnAtOrBelowOverThePublishedFloor_HoldsItsCeiling()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf(3500);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.True(aircraft.Altitude > 2600, $"fixture: at {aircraft.Altitude:F0}, not above 2,500");

        SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK B025");

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the ceiling is not held until the FAF");
        Assert.Equal(2500, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_OnFinalOutsideTheFaf_WithACrossingSpeed_FliesTheSpeed()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSFO", "L28L", 3000, 10.0, 1.5);
        TickUntil(engine, aircraft, () => (aircraft.Phases?.CurrentPhase is FinalApproachPhase) || (aircraft.Phases?.CurrentPhase is null), 1200);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.True(IsAheadOnFinal(aircraft, "DUYET"), "fixture: DUYET is not ahead on the final");

        CommandResult result = SendOk(engine, aircraft, "DCT DUYET, CFIX DUYET A018 90");

        AssertKept(aircraft, cleared);
        Assert.DoesNotContain("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(90, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void FafCrossingHold_ReleasedAtThePublishedFaf_ThenTheGlideslopeCaptures()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        AssertHighEnoughFor1700(aircraft);
        SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK 017");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossing is not held until the FAF");

        TickUntil(engine, aircraft, () => IsInside(aircraft), 900);
        engine.TickOneSecond();

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the crossing was not released at the published FAF");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => GsCaptured(aircraft), 600);
        TickUntil(engine, aircraft, () => aircraft.Altitude < 1550, 600);
    }

    [Fact]
    public void FafCrossingBelowThePublishedMinimum_IsUnableAndTheApproachStays()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        int floor = PublishedFloor("KMRY", "I10R", "MINCK");
        Assert.True(floor > 1500, $"fixture: MINCK's published floor {floor} is not above 1,500");

        CommandResult result = SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK 015");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains($"unable, the minimum altitude at {Display("MINCK")} is {floor:N0}", result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "a refused crossing was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    [Theory]
    [InlineData('A')]
    [InlineData('B')]
    public void Dct_OnFinalInsideTheFaf_WithACrossingTheProfileMeets_KeepsAndHonoursIt(char kind)
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = InsideTheFafOnTheSjcLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        double path = PathAt(aircraft, stepdown);
        int crossing = (kind == 'A') ? RoundDown(path) : RoundUp(path + 300);

        CommandResult result = SendOk(engine, aircraft, $"DCT {stepdown}, CFIX {stepdown} {kind}{Hundreds(crossing)}");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.DoesNotContain("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "a crossing the path meets was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_OnFinalInsideTheFaf_WithACrossingAboveThePath_IsUnableWithTheApproachUnchanged()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFafOnTheSfoLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        int crossing = RoundUp(PathAt(aircraft, "NEPIC") + 500);
        string unable = $"unable crossing {Display("NEPIC")}, established on the final approach course";

        (CommandResult result, PilotTransmission readback) = ReadbackOf(engine, aircraft, $"DCT NEPIC, CFIX NEPIC {Hundreds(crossing)}");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains(unable, result.Message);
        Assert.Contains(unable, readback.Text, StringComparison.OrdinalIgnoreCase);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>The unable inside the FAF names the guidance the approach type flies: glideslope, glidepath, or the course.</summary>
    [Theory]
    [InlineData("KMRY", "I10R", null, "glideslope")]
    [InlineData("KSFO", "R19L", null, "glidepath")]
    [InlineData("KMRY", "I10R", 'J', "glidepath")]
    [InlineData("KSFO", "L28L", null, "final approach course")]
    public void EstablishedUnable_NamesTheGuidanceOfTheApproachType(string airport, string approachId, char? typeCode, string guidance)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        procedure = (typeCode is { } code) ? procedure with { TypeCode = code } : procedure;

        Assert.Equal(
            $"unable crossing {Display("MINCK")}, established on the {guidance}",
            ApproachFinalCrossings.EstablishedUnable("MINCK", procedure).Echo
        );
    }

    [Fact]
    public void Dct_OnFinalInsideTheFaf_WithACrossingBelowThePathAboveTheMinimum_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFafOnTheSfoLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double path = PathAt(aircraft, "NEPIC");
        int floor = PublishedFloor("KSFO", "L28L", "NEPIC");
        Assert.True((path - 900 > 100) && (900 >= floor), $"fixture: 900 is not under the path {path:F0} and over the floor {floor} at NEPIC");

        CommandResult result = SendOk(engine, aircraft, "DCT NEPIC, CFIX NEPIC 009");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains($"unable crossing {Display("NEPIC")}, established on the final approach course", result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
    }

    [Fact]
    public void Dct_OnFinalInsideTheFaf_WithACrossingBelowTheFloor_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFafOnTheSfoLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        int floor = PublishedFloor("KSFO", "L28L", "NEPIC");
        Assert.True(floor > 700, $"fixture: NEPIC's floor {floor} is not above 700");

        CommandResult result = SendOk(engine, aircraft, "DCT NEPIC, CFIX NEPIC 007");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains($"unable, the minimum altitude at {Display("NEPIC")} is {floor:N0}", result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
    }

    /// <summary>Row 27: inside the FAF, a crossing at the FAF, now behind, is unable as passed; the direct ahead keeps.</summary>
    [Fact]
    public void Dct_OnFinalInsideTheFaf_WithACrossingAtTheFafBehind_IsUnableAlreadyPast()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = InsideTheFafOnTheSjcLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        CommandResult result = SendOk(engine, aircraft, $"DCT {stepdown}, CFIX HIVAK 030");

        AssertKept(aircraft, cleared);
        Assert.Contains($"unable, we're already past {Display("HIVAK")}", result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
    }

    /// <summary>Row 19: inside five miles on the final, a crossing speed is unable (7110.65 5-7-1.b.4); the direct keeps.</summary>
    [Fact]
    public void Dct_OnFinalInsideFiveMiles_WithACrossingSpeed_IsUnableInsideFiveMiles()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = InsideTheFafOnTheSjcLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => FinalApproachFix.IsInside(aircraft, aircraft.Phases!.AssignedRunway!, aircraft.Ground.Layout), 900);
        Assert.True(IsAheadOnFinal(aircraft, stepdown), $"fixture: {stepdown} is not ahead inside five miles");
        double? speedBefore = aircraft.Targets.TargetSpeed;

        CommandResult result = SendOk(engine, aircraft, $"DCT {stepdown}, CFIX {stepdown} 010 120");

        AssertKept(aircraft, cleared);
        Assert.Contains($"unable crossing {Display(stepdown)}, we're inside five miles on final", result.Message);
        Assert.Equal(speedBefore, aircraft.Targets.TargetSpeed);
    }

    /// <summary>
    /// Outside five miles on KSFO LOC 28L, a crossing speed at NEPIC, within five miles of the threshold, is unable: speed
    /// control ends five miles out (7110.65 5-7-1.b.4); the speed is not flown and the altitude is judged as before.
    /// </summary>
    [Fact]
    public void Dct_OnFinalOutsideFiveMiles_ACrossingSpeedAtAFixInsideFiveMiles_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSFO", "L28L", 3000, 10.0, 1.5);
        TickUntil(engine, aircraft, () => (aircraft.Phases?.CurrentPhase is FinalApproachPhase) || (aircraft.Phases?.CurrentPhase is null), 1200);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        const string stepdown = "NEPIC";
        Assert.True(IsAheadOnFinal(aircraft, stepdown), "fixture: NEPIC is not ahead on the final");
        Assert.Null(FlightCommandHandler.RefuseInsideFinalGate(aircraft));
        double? speedBefore = aircraft.Targets.TargetSpeed;
        int crossing = RoundDown(PathAt(aircraft, stepdown));

        (CommandResult result, PilotTransmission readback) = ReadbackOf(
            engine,
            aircraft,
            $"DCT {stepdown}, CFIX {stepdown} A{Hundreds(crossing)} 90"
        );

        AssertKept(aircraft, cleared);
        string unable = $"unable crossing {Display(stepdown)}, speed control ends five miles out";
        Assert.Contains(unable, result.Message);
        Assert.Contains(unable, readback.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(speedBefore, aircraft.Targets.TargetSpeed);
    }

    /// <summary>Row 28: on the intercept inside the FAF, not established, a direct with a crossing cancels the approach.</summary>
    [Fact]
    public void Dct_InsideTheFafOnTheIntercept_WithACrossing_CancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSJC", "L30L", 2500, -2.0, 1.5);

        Send(engine, aircraft, "DCT FORUL, CFIX FORUL 015");

        AssertCancelled(aircraft);
    }

    [Theory]
    [InlineData("DCT MINCK, CFIX MINCK 017", 1700)]
    [InlineData("DCT MINCK, CFIX MINCK A017", null)]
    public void Dct_OnFinal_WithAHeldAssignedAltitude_AndACrossingAtTheFaf_TheCrossingGoverns(string text, int? held)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        AssertHighEnoughFor1700(aircraft);
        int maintained = RoundUp(aircraft.Altitude + 200);
        SendOk(engine, aircraft, $"CM {Hundreds(maintained)}");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "fixture: the maintain on the final is not held");
        Assert.Equal(maintained, aircraft.Targets.AssignedAltitude);

        SendOk(engine, aircraft, text);

        AssertKept(aircraft, cleared);
        Assert.Equal(held, aircraft.Targets.AssignedAltitude);
        Assert.Equal(held is not null, ApproachAltitudeHold.IsHeld(aircraft));
    }

    /// <summary>A descent and a direct with a crossing at the FAF in one block: the crossing, the later instruction, governs.</summary>
    [Fact]
    public void DmThenDctWithACrossingAtTheFaf_OnFinal_TheCrossingGoverns()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        AssertHighEnoughFor1700(aircraft);

        SendOk(engine, aircraft, "DM 017, DCT MINCK, CFIX MINCK 020");

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossing is not held until the FAF");
        Assert.Equal(2000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void FafCrossingCarry_SnapshotRoundTrip_KeepsTheHeldAltitudeAndTheFlag()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        AssertHighEnoughFor1700(aircraft);
        SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK 017");

        AircraftState restored = RoundTrip(aircraft);

        Assert.Equal(1700, restored.Targets.AssignedAltitude);
        Assert.True(ApproachAltitudeHold.IsHeld(restored), "the held flag did not survive the snapshot");
    }

    /// <summary>
    /// Queued on the final inside the FAF of KSJC LOC 30L, to fire on a descent through an altitude: the block is judged when
    /// it fires, so its crossing above the path at the stepdown is unable and the approach is kept.
    /// </summary>
    [Fact]
    public void QueuedDct_WithACrossing_FiresInsideTheFafAndKeeps()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = InsideTheFafOnTheSjcLocalizer();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        double path = PathAt(aircraft, stepdown);
        int trigger = RoundDown(aircraft.Altitude) - 100;
        Assert.True(trigger > path + 100, $"fixture: the trigger {trigger} is not above the path {path:F0} at {stepdown}");
        int crossing = RoundUp(path + 500);

        SendOk(engine, aircraft, $"AT {trigger} DCT {stepdown}, CFIX {stepdown} {Hundreds(crossing)}");
        CommandBlock queued = Assert.Single(aircraft.Queue.Blocks, b => b.Trigger is not null);
        TickUntil(engine, aircraft, () => queued.IsApplied || (aircraft.Phases?.ActiveApproach is null), 600);

        AssertKept(aircraft, cleared);
        Assert.Contains($"unable crossing {Display(stepdown)}, established on the final approach course", queued.NaturalDescription);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
    }

    [Fact]
    public void Dct_OnFinal_WithACrossingAtAFixNotOnTheFinal_KeepsTheDctAndSaysNotOnOurRoute()
    {
        const string offApproach = "OSI";
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double? assignedBefore = aircraft.Targets.AssignedAltitude;

        CommandResult result = SendOk(engine, aircraft, $"DCT MINCK, CFIX {offApproach} 030");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains(NavigationCommandHandler.FixNotAheadUnable(offApproach, NavigationCommandHandler.FixNotAhead.NotOnRoute), result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_InsideTheFafInTheNavPhase_WithACrossingAboveThePath_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFafOnTheSfoNavigationLegs();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        int crossing = RoundUp(PathAt(aircraft, "NEPIC") + 500);

        CommandResult result = SendOk(engine, aircraft, $"DCT NEPIC, CFIX NEPIC {Hundreds(crossing)}");

        AssertKept(aircraft, cleared);
        Assert.Contains($"unable crossing {Display("NEPIC")}, established on the final approach course", result.Message);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, NavigationFixAhead(aircraft, "NEPIC").Altitude?.Source);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
    }

    /// <summary>
    /// KSJC LOC 30L, the approach flown past its FAF HIVAK, broken out on a heading back outside it and cleared again: a
    /// crossing at HIVAK is written on the chain, not judged on the path, since the aircraft is now outside the FAF.
    /// </summary>
    [Fact]
    public void Dct_AfterABreakoutAndReclearance_PastTheFaf_ACrossingAtTheFafIsHeldNotUnable()
    {
        (SimulationEngine engine, AircraftState aircraft, _) = OnSjcLocalizerWithAStepdownAhead();
        RunwayInfo runway = aircraft.Phases!.AssignedRunway!;
        Send(engine, aircraft, $"FH {Outbound(aircraft)}");
        TickFor(engine, 150);
        Assert.False(
            FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, aircraft.Ground.Layout),
            "fixture: still inside the FAF after the breakout"
        );
        Send(engine, aircraft, "DCT JENES");
        Send(engine, aircraft, "CAPP L30L");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        CommandResult result = SendOk(engine, aircraft, "DCT HIVAK, CFIX HIVAK 030");

        AssertKept(aircraft, cleared);
        Assert.DoesNotContain("established", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 3000), NavigationFixAhead(aircraft, "HIVAK").Altitude);
    }

    /// <summary>
    /// On the approach's legs outside the FAF, a direct to the stepdown past it skips the FAF: a crossing at the skipped FAF is
    /// the chain's "no longer on our route", not judged on the path.
    /// </summary>
    [Fact]
    public void Dct_OnTheLegsOutsideTheFaf_ToAFixPastTheFaf_WithACrossingAtTheSkippedFaf_IsNotJudgedOnThePath()
    {
        LatLon zulup = FixPosition("ZULUP");
        LatLon position = GeoMath.ProjectPoint(zulup, new TrueHeading(GeoMath.BearingTo(FixPosition("JENES"), zulup)), 8.0);
        AircraftState aircraft = Arrival("KSJC", "L30L", position, zulup, "ZULUP", 4000);
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L30L");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        CommandResult result = SendOk(engine, aircraft, "DCT FORUL, CFIX HIVAK 030");

        AssertKept(aircraft, cleared);
        Assert.Contains(NavigationCommandHandler.FixNotAheadUnable("HIVAK", NavigationCommandHandler.FixNotAhead.Dropped), result.Message);
        Assert.DoesNotContain("established", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decision 4 on KMRY ILS 10R: on the final before ZEBED, whose glideslope intercept altitude is 2,600, a descent to 1,700
    /// for MINCK is unable naming ZEBED, and nothing changes.
    /// </summary>
    [Fact]
    public void Dct_OnFinalOutsideTheFaf_CrossingBelowAnIntermediateMinimum_IsUnableNamingThatFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnFinalOutsideTheFaf(beforeZebed: true);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Phase final = aircraft.Phases.CurrentPhase!;
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        int floor = PublishedFloor("KMRY", "I10R", "ZEBED");
        Assert.True(IsAheadOnFinal(aircraft, "ZEBED"), "fixture: ZEBED is not ahead on the final");
        Assert.True((floor > 1700) && (aircraft.Altitude > 1800), $"fixture: at {aircraft.Altitude:F0} with ZEBED at {floor}");

        CommandResult result = SendOk(engine, aircraft, "DCT MINCK, CFIX MINCK 017");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
        Assert.Contains($"unable, the minimum altitude at {Display("ZEBED")} is {floor:N0}", result.Message);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an unable crossing was held");
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// KSJC LOC 30L publishes 3,200 at JENES, before the FAF HIVAK (2,700): a descent to 3,000 for HIVAK meets JENES first, and
    /// so does one for a fix before HIVAK, the scan running through the FAF; a minimum behind the aircraft does not count.
    /// </summary>
    [Fact]
    public void HigherMinimumAhead_FindsTheFirstFloorAboveTheDescentThroughTheFaf()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSJC", "L30L"));
        int hivak = procedure.CommonLegs.ToList().FindIndex(l => l.FixIdentifier == "HIVAK");
        int zulup = procedure.CommonLegs.ToList().FindIndex(l => l.FixIdentifier == "ZULUP");
        static bool PastZulup(CifpLeg leg) => leg.FixIdentifier != "ZULUP";

        Assert.Equal(("JENES", 3200), ApproachFinalCrossings.HigherMinimumAhead(procedure, hivak, 3000, PastZulup));
        Assert.Equal(("JENES", 3200), ApproachFinalCrossings.HigherMinimumAhead(procedure, zulup, 3000, PastZulup));
        Assert.Equal(("ZULUP", 3600), ApproachFinalCrossings.HigherMinimumAhead(procedure, hivak, 3000, _ => true));
        Assert.Null(ApproachFinalCrossings.HigherMinimumAhead(procedure, hivak, 3300, PastZulup));
        Assert.Null(ApproachFinalCrossings.HigherMinimumAhead(procedure, hivak, 3000, _ => false));
    }

    /// <summary>
    /// The path meets an "at" crossing within 100 ft of it, an "at or above" no lower than 100 ft under it and an "at or
    /// below" no higher than 100 ft over it, inclusive: 101 ft is outside the band.
    /// </summary>
    [Theory]
    [InlineData(CifpAltitudeRestrictionType.At, 100, true)]
    [InlineData(CifpAltitudeRestrictionType.At, -100, true)]
    [InlineData(CifpAltitudeRestrictionType.At, 101, false)]
    [InlineData(CifpAltitudeRestrictionType.At, -101, false)]
    [InlineData(CifpAltitudeRestrictionType.AtOrAbove, -100, true)]
    [InlineData(CifpAltitudeRestrictionType.AtOrAbove, -101, false)]
    [InlineData(CifpAltitudeRestrictionType.AtOrBelow, 100, true)]
    [InlineData(CifpAltitudeRestrictionType.AtOrBelow, 101, false)]
    [InlineData(CifpAltitudeRestrictionType.Between, 100, true)]
    [InlineData(CifpAltitudeRestrictionType.Between, -1100, true)]
    [InlineData(CifpAltitudeRestrictionType.Between, 101, false)]
    [InlineData(CifpAltitudeRestrictionType.Between, -1101, false)]
    public void Dct_OnFinal_PathWithinAHundredFeetOfAnAtCrossing_IsHonoured(CifpAltitudeRestrictionType kind, int pathOffsetFt, bool honoured) =>
        Assert.Equal(
            honoured,
            ApproachFinalCrossings.PathMeets(
                Atc(kind, 3000) with
                {
                    Altitude2Ft = (kind == CifpAltitudeRestrictionType.Between) ? 2000 : null,
                },
                3000 + pathOffsetFt
            )
        );

    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedOnTheNavigationLegs()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// KMRY ILS 10R from a vector: established on the final outside the FAF, MINCK, at <paramref name="altitude"/>, past the
    /// intermediate fix ZEBED and its 2,600 glideslope intercept altitude unless <paramref name="beforeZebed"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnFinalOutsideTheFaf(double altitude = 2500, bool beforeZebed = false)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R", altitude, 12.0, 1.5);
        for (int t = 0; aircraft.Phases?.CurrentPhase is not FinalApproachPhase; t++)
        {
            Assert.True(
                (t < 1200) && (aircraft.Phases?.CurrentPhase is not null),
                $"fixture: the approach ended at t={t}, at {aircraft.Altitude:F0}, before the final"
            );
            engine.TickOneSecond();
        }

        if (!beforeZebed)
        {
            TickUntil(engine, aircraft, () => !IsAheadOnFinal(aircraft, "ZEBED"), 900);
        }

        Assert.False(IsInside(aircraft), "fixture: already inside the published FAF");
        Assert.True(IsAheadOnFinal(aircraft, "MINCK"), "fixture: MINCK is not ahead on the final");
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 on a vector to intercept <paramref name="approachId"/>'s final approach course: <paramref name="outsideFafNm"/>
    /// outside its FAF (negative inside) and <paramref name="leftNm"/> left of the course, on a heading 30 degrees right of
    /// it, with no route, at <paramref name="altitude"/>, given the heading and then a CAPP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Vectored(
        string airport,
        string approachId,
        double altitude,
        double outsideFafNm,
        double leftNm
    )
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        LatLon faf = FixPosition(FafFix(procedure));
        double course = GeoMath.BearingTo(FixPosition(procedure.CommonLegs[0].FixIdentifier), faf);
        LatLon abeam = GeoMath.ProjectPoint(faf, new TrueHeading(course + 180), outsideFafNm);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(course + 30),
            Altitude = altitude,
            IndicatedAirspeed = 100,
            Position = GeoMath.ProjectPoint(abeam, new TrueHeading(course - 90), leftNm),
            FlightPlan = new AircraftFlightPlan { Departure = "KPAO", Destination = airport },
        };
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.TargetAltitude = altitude;
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        Send(engine, aircraft, $"FH {Math.Round(aircraft.MagneticHeading.Degrees):000}");
        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.CurrentPhase);
        return (engine, aircraft);
    }

    /// <summary>KSJC LOC 30L: established on the final inside the published FAF with its stepdown still ahead.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, string Stepdown) InsideTheFafOnTheSjcLocalizer()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = OnSjcLocalizerWithAStepdownAhead();
        TickUntil(engine, aircraft, () => IsInside(aircraft), 900);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(IsAheadOnFinal(aircraft, stepdown), $"fixture: {stepdown} is not ahead inside the FAF");
        return (engine, aircraft, stepdown);
    }

    /// <summary>
    /// KSFO LOC 28L, whose stepdown NEPIC lies past the FAF DUYET: a C172 eight miles outside HEMAN on the inbound course,
    /// cleared CAPP and flown until established on the final inside the published FAF, NEPIC still ahead.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) InsideTheFafOnTheSfoLocalizer()
    {
        LatLon heman = FixPosition("HEMAN");
        LatLon position = GeoMath.ProjectPoint(heman, new TrueHeading(GeoMath.BearingTo(FixPosition("DUYET"), heman)), 8.0);
        AircraftState aircraft = SfoArrival(position, heman, "HEMAN", 4000);
        SimulationEngine engine = NewEngine("SFO");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L28L");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        TickUntil(engine, aircraft, () => IsInside(aircraft), 900);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(IsAheadOnFinal(aircraft, "NEPIC"), "fixture: NEPIC is not ahead inside the FAF");
        return (engine, aircraft);
    }

    /// <summary>
    /// KSFO LOC 28L: a C172 one mile inside the FAF DUYET on the course to NEPIC, with NEPIC as its route, cleared CAPP: the
    /// approach's navigation legs fly NEPIC, inside the published FAF.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) InsideTheFafOnTheSfoNavigationLegs()
    {
        LatLon duyet = FixPosition("DUYET");
        LatLon nepic = FixPosition("NEPIC");
        LatLon position = GeoMath.ProjectPoint(duyet, new TrueHeading(GeoMath.BearingTo(duyet, nepic)), 1.0);
        AircraftState aircraft = SfoArrival(position, nepic, "NEPIC", 1700);
        SimulationEngine engine = NewEngine("SFO");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L28L");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(IsInside(aircraft), "fixture: not inside the published FAF");
        return (engine, aircraft);
    }

    private static AircraftState SfoArrival(LatLon position, LatLon toward, string routeFix, int altitude) =>
        Arrival("KSFO", "L28L", position, toward, routeFix, altitude);

    /// <summary>A C172 at <paramref name="position"/> heading for <paramref name="routeFix"/> as its route, the approach expected.</summary>
    private static AircraftState Arrival(string airport, string approachId, LatLon position, LatLon toward, string routeFix, int altitude)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, toward)),
            Altitude = altitude,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = airport,
                Route = routeFix,
            },
        };
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.TargetAltitude = altitude;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = routeFix, Position = toward });
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    private static bool IsInside(AircraftState aircraft) =>
        FinalApproachFix.IsInsidePublishedFaf(aircraft, aircraft.Phases!.AssignedRunway!, aircraft.Ground.Layout);

    private static bool IsAheadOnFinal(AircraftState aircraft, string fixName) =>
        new TrueHeading(GeoMath.BearingTo(aircraft.Position, FixPosition(fixName))).AbsAngleTo(aircraft.Phases!.ActiveApproach!.FinalApproachCourse)
        <= 30;

    private static double PathAt(AircraftState aircraft, string fixName) =>
        Assert.NotNull(ApproachFinalCrossings.PathAltitudeAtFixFt(aircraft, fixName, aircraft.Ground.Layout));

    private static int PublishedFloor(string airport, string approachId, string fixName)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        CifpAltitudeRestriction published = Assert.IsType<CifpAltitudeRestriction>(
            procedure.CommonLegs.First(l => l.FixIdentifier == fixName).Altitude
        );
        return (published is { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower }) ? lower : published.Altitude1Ft;
    }

    private static void AssertHighEnoughFor1700(AircraftState aircraft) =>
        Assert.True(aircraft.Altitude >= 1780, $"fixture: at {aircraft.Altitude:F0}, too low for a crossing at 1,700 below it");

    /// <summary>The first fix named <paramref name="fixName"/> on the approach navigation legs ahead.</summary>
    private static ApproachFix NavigationFixAhead(AircraftState aircraft, string fixName)
    {
        PhaseList phases = Assert.IsType<PhaseList>(aircraft.Phases);
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            if (phases.Phases[i] is ApproachNavigationPhase nav)
            {
                int from = (i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0;
                if (nav.Fixes.Skip(from).FirstOrDefault(f => f.Name == fixName) is { } fix)
                {
                    return fix;
                }
            }
        }

        Assert.Fail($"{fixName} is not on the navigation legs ahead");
        return null!;
    }

    private static CommandResult SendOk(SimulationEngine engine, AircraftState aircraft, string text)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, text);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
        return result;
    }

    /// <summary>Sends <paramref name="text"/> in solo training; returns its result and the pilot's queued readback.</summary>
    private static (CommandResult Result, PilotTransmission Readback) ReadbackOf(SimulationEngine engine, AircraftState aircraft, string text)
    {
        engine.Scenario!.SoloTrainingMode = true;
        aircraft.PendingPilotTransmissions.Clear();
        CommandResult result = SendOk(engine, aircraft, text);
        return (result, Assert.Single(aircraft.PendingPilotTransmissions, p => p.Kind == PilotTransmissionKind.Readback));
    }

    private static bool GsCaptured(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is FinalApproachPhase final) && ((FinalApproachPhaseDto)final.ToSnapshot()).GsCaptured;

    private static string Outbound(AircraftState aircraft)
    {
        int heading = (int)Math.Round(aircraft.MagneticHeading.Degrees + 180) % 360;
        return ((heading == 0) ? 360 : heading).ToString("000", CultureInfo.InvariantCulture);
    }

    private static void TickFor(SimulationEngine engine, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            engine.TickOneSecond();
        }
    }

    private static string Display(string fixName) => PhraseologyVerbalizer.FixDisplayTextUpper(fixName);

    private static string Hundreds(int feet) => (feet / 100).ToString("D3", CultureInfo.InvariantCulture);

    private static int RoundUp(double feet) => (int)(Math.Ceiling(feet / 100) * 100);

    private static int RoundDown(double feet) => (int)(Math.Floor(feet / 100) * 100);
}
