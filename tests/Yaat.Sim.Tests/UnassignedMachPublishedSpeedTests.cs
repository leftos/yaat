using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;
using OakesHarness = Yaat.Sim.Tests.Simulation.DescendViaSupersedesEarlierAltitudeTests.Harness;

namespace Yaat.Sim.Tests;

/// <summary>
/// A Mach nobody assigned (live traffic seeds the aircraft's own cruise Mach) does not override a procedure's published
/// speeds: the pilot keeps cruise Mach to the transition and then flies the published speeds (AIM 5-4-1.a.1), so the
/// planner plans a published fix's slowdown under it and the fix speed applies once. An ATC-assigned Mach and an
/// explicit IAS do override a published speed (AIM 5-4-1.a.1 "mandatory unless modified by ATC"; 7110.65 5-7-1.f,
/// 5-7-4.c), DSR deletes the published speeds, and a controller-set fix speed always applies. A published maximum above
/// the speed the Mach flies is never flown toward (7110.65 5-7-2). Real navdata and a generated heavy jet on the real
/// OAKES3 and KKILR4 STARs, level above the Mach handover altitude so the Mach stays held.
/// </summary>
public class UnassignedMachPublishedSpeedTests
{
    private const string Grudg = "GRUDG";
    private const string Oakes = "OAKES";
    private const int GrudgPublishedKts = 260;
    private const int MachSeedAltitudeFt = 26000;
    private const double UnassignedMach = 0.78;

    /// <summary>The live traffic cruise Mach (M.62), whose knot speed at FL260 sits under KMSP's published 280.</summary>
    private const double CruiseMach = 0.62;
    private const double SnapKts = 2.0;
    private const double CrossingToleranceKts = 10.0;

    private readonly ITestOutputHelper _output;

    public UnassignedMachPublishedSpeedTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// Case 1: an unassigned cruise Mach with a published fix speed ahead plans the slowdown, and the aircraft crosses
    /// the fix at its published speed.
    /// </summary>
    [Fact]
    public void UnassignedMach_PublishedFixAhead_PlansTheSlowdown()
    {
        if (PastOakes() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = SeedUnassignedMach(harness);
        AssertMachFliesAbove(aircraft, GrudgPublishedKts);

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.InRange(crossingIas, GrudgPublishedKts - CrossingToleranceKts, GrudgPublishedKts + SnapKts);
    }

    /// <summary>
    /// Case 2: a Mach restored past a fix as no one's assignment (a crossing speed replaced the live cruise Mach and the
    /// revert carries no explicit flag) plans the published fix ahead as case 1 does.
    /// </summary>
    [Fact]
    public void RestoredUnassignedMach_PublishedFixAhead_PlansTheSlowdown()
    {
        if (Build() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = SeedUnassignedMach(harness);
        AssertMachFliesAbove(aircraft, GrudgPublishedKts);
        SendOk(harness, $"CFIX {Oakes} 260 280");

        TickUntilPassed(harness, Oakes);
        Assert.Equal((double?)UnassignedMach, aircraft.Targets.TargetMach);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.InRange(crossingIas, GrudgPublishedKts - CrossingToleranceKts, GrudgPublishedKts + SnapKts);
    }

    /// <summary>Case 3: an ATC-assigned Mach overrides a published fix speed, as an assigned IAS does.</summary>
    [Fact]
    public void AssignedMach_PublishedFixAhead_IsNotPlanned()
    {
        if (PastOakes() is not { } harness)
        {
            return;
        }

        SendOk(harness, "MACH .78");
        AircraftState aircraft = harness.Aircraft;
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.Equal((double?)UnassignedMach, aircraft.Targets.TargetMach);
        Assert.True(
            crossingIas > GrudgPublishedKts + CrossingToleranceKts,
            $"The assigned Mach crossed GRUDG at {crossingIas:F0} kt, not above its published {GrudgPublishedKts} kt"
        );
    }

    /// <summary>
    /// Case 4: a published fix sequenced under an unassigned Mach applies its speed once: the target is the published
    /// speed, never a second reduction below it.
    /// </summary>
    [Fact]
    public void UnassignedMach_SequencedFixConstraint_AppliesTheSpeedOnce()
    {
        if (Build() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = SeedUnassignedMach(harness);
        TickUntilPassed(harness, Oakes);
        Assert.Equal((double?)UnassignedMach, aircraft.Targets.TargetMach);

        double planned = double.NaN;
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            if (double.IsNaN(planned) && (aircraft.Targets.TargetMach is null) && (aircraft.Targets.TargetSpeed is { } target))
            {
                planned = target;
            }

            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals(Grudg, StringComparison.OrdinalIgnoreCase)))
            {
                _output.WriteLine($"GRUDG left the route after {t} s, target {aircraft.Targets.TargetSpeed}");
                break;
            }
        }

        Assert.False(double.IsNaN(planned), "The planner never planned GRUDG's published speed under the unassigned Mach");
        _output.WriteLine($"Planned {planned:F0} kt for GRUDG's published {GrudgPublishedKts} kt");
        Assert.InRange(planned, GrudgPublishedKts - SnapKts, GrudgPublishedKts + SnapKts);
    }

    /// <summary>Case 5: an ATC-assigned IAS overrides a published fix speed.</summary>
    [Fact]
    public void AssignedIas_PublishedFixAhead_IsNotPlanned()
    {
        if (PastOakes() is not { } harness)
        {
            return;
        }

        SendOk(harness, "SPD 300");

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.InRange(crossingIas, 300 - CrossingToleranceKts, 300 + SnapKts);
    }

    /// <summary>Case 6: DSR deletes the published speeds, so none applies under an unassigned Mach either.</summary>
    [Fact]
    public void Dsr_UnassignedMach_PublishedFixDoesNotApply()
    {
        if (PastOakes() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = SeedUnassignedMach(harness);
        SendOk(harness, "DSR");
        Assert.True(aircraft.Procedure.SpeedRestrictionsDeleted);

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.True(
            crossingIas > GrudgPublishedKts + CrossingToleranceKts,
            $"Under DSR the aircraft crossed GRUDG at {crossingIas:F0} kt, its published {GrudgPublishedKts} kt applied"
        );
    }

    /// <summary>Case 7: a controller-set fix speed always applies, a Mach held or not.</summary>
    [Fact]
    public void ControllerSetFixSpeed_UnassignedMach_Applies()
    {
        if (PastOakes() is not { } harness)
        {
            return;
        }

        SeedUnassignedMach(harness);
        SendOk(harness, $"CFIX {Grudg} 260 240");

        double crossingIas = TickUntilPassed(harness, Grudg);
        Assert.InRange(crossingIas, 240 - CrossingToleranceKts, 240 + SnapKts);
    }

    /// <summary>
    /// Case 8: a published "at or below" above the speed the unassigned Mach flies is a maximum only (7110.65 5-7-2),
    /// so the planner never ends the hold to climb to it. KMSP's KKILR4 publishes HUGGI at or below 280; OAKES3 and
    /// SERFR4 publish no at-or-below speed.
    /// </summary>
    [Fact]
    public void UnassignedMach_PublishedMaximumAboveItsSpeed_KeepsTheMach()
    {
        if (BuildKmsHarness() is not { } harness)
        {
            return;
        }

        TickUntilPassed(harness, "KKILR");
        Assert.Equal("HUGGI", harness.Aircraft.Targets.NavigationRoute[0].Name);
        AircraftState aircraft = SeedUnassignedMach(harness, CruiseMach);
        double machIas = WindInterpolator.MachToIas(CruiseMach, aircraft.Altitude);
        Assert.True(
            machIas < 280 - SnapKts,
            $"premise: M.{CruiseMach * 100:F0} flies {machIas:F0} kt at {aircraft.Altitude:F0} ft, under HUGGI's 280"
        );

        TickUntilPassed(harness, "HUGGI");
        Assert.Equal((double?)CruiseMach, aircraft.Targets.TargetMach);
    }

    /// <summary>
    /// A generated heavy jet level at FL260 on KMSP's KKILR4 STAR, before KKILR: past it the first published speed is
    /// HUGGI's at or below 280, above the cruise Mach's knot speed.
    /// </summary>
    private OakesHarness? BuildKmsHarness()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout("MSP");
        if (layout is null)
        {
            _output.WriteLine("KMSP ground layout is unavailable, skipping");
            return null;
        }

        CifpStarProcedure star = Assert.IsType<CifpStarProcedure>(NavigationDatabase.Instance.GetStar("KMSP", "KKILR4"));
        string entryFix = DepartureClearanceHandler.ResolveLegsToTargets([.. star.CommonLegs])[0].Name;
        string runwayKey = star.RunwayTransitions.Keys.First();
        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Heavy,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.OnStar,
            StarEntryFix = entryFix,
            StarId = "KKILR4",
            StarRunway = runwayKey.StartsWith("RW", StringComparison.Ordinal) ? runwayKey[2..] : runwayKey,
            DescendVia = false,
            StarAltitude = MachSeedAltitudeFt,
            DestinationAirportId = "KMSP",
        };
        (AircraftState? aircraft, string? error) = AircraftGenerator.Generate(
            request,
            "KMSP",
            [],
            groundLayout: null,
            new Random(1),
            new BeaconCodePool()
        );
        Assert.Null(error);
        Assert.NotNull(aircraft);
        aircraft.Ground.Layout = layout;

        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "unassigned-mach-published-speed",
                ScenarioName = "An unassigned Mach keeps flying under a published maximum",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "MSP",
            },
        };
        engine.World.AddAircraft(aircraft);
        var harness = new OakesHarness(engine, aircraft);
        string route = string.Join(" ", aircraft.Targets.NavigationRoute.Select(t => $"{t.Name}[{t.SpeedRestriction}]"));
        _output.WriteLine($"Spawned {aircraft.Callsign} {aircraft.AircraftType} at {aircraft.Altitude:F0} on KKILR4 from {entryFix}: {route}");
        return harness;
    }

    /// <summary>A generated heavy jet level at FL260 on OAKES3, before the STAR's entry fix.</summary>
    private OakesHarness? Build() => DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, MachSeedAltitudeFt) ?? SkipNoLayout();

    private OakesHarness? SkipNoLayout()
    {
        _output.WriteLine("KOAK ground layout is unavailable, skipping");
        return null;
    }

    /// <summary>The same jet past OAKES, GRUDG next.</summary>
    private OakesHarness? PastOakes()
    {
        if (Build() is not { } harness)
        {
            return null;
        }

        TickUntilPassed(harness, Oakes);
        Assert.Equal(Grudg, harness.Aircraft.Targets.NavigationRoute[0].Name);
        return harness;
    }

    /// <summary>The live traffic seed: the aircraft's own cruise Mach, no ATC assignment.</summary>
    private static AircraftState SeedUnassignedMach(OakesHarness harness, double mach = UnassignedMach)
    {
        AircraftState aircraft = harness.Aircraft;
        aircraft.Targets.TargetMach = mach;
        aircraft.Targets.HasExplicitSpeedCommand = false;
        return aircraft;
    }

    private static void AssertMachFliesAbove(AircraftState aircraft, int kts)
    {
        double machIas = WindInterpolator.MachToIas(UnassignedMach, aircraft.Altitude);
        Assert.True(
            machIas > kts + CrossingToleranceKts,
            $"premise: the unassigned Mach flies {machIas:F0} kt at {aircraft.Altitude:F0} ft, above {kts} kt"
        );
    }

    private void SendOk(OakesHarness harness, string command)
    {
        CommandResult result = harness.Engine.SendCommand(harness.Aircraft.Callsign, command);
        _output.WriteLine($"{command} -> {result.Message}");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    /// <summary>Ticks until <paramref name="fixName"/> leaves the route; returns the speed on that tick.</summary>
    private double TickUntilPassed(OakesHarness harness, string fixName)
    {
        AircraftState aircraft = harness.Aircraft;
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
            {
                _output.WriteLine(
                    $"Passed {fixName} after {t} s at {aircraft.IndicatedAirspeed:F0} kt, {aircraft.Altitude:F0} ft, "
                        + $"Mach {aircraft.Targets.TargetMach}, target {aircraft.Targets.TargetSpeed}"
                );
                return aircraft.IndicatedAirspeed;
            }
        }

        Assert.Fail($"The aircraft did not pass {fixName} within 1800 s");
        return 0;
    }
}
