using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3745: the missed approach altitude is the final holding altitude, the highest "at" or at-or-above altitude over the
/// missed legs with the hold's included, not the first missed fix's altitude. An earlier at-or-below or "at" altitude caps the
/// climb until its fix is passed: KOAK RNAV 12 Y climbs no higher than 1,600 until HISIS, then on to 5,400. Real FAACIFP18.
/// </summary>
public class MissedApproachAltitudeTests(ITestOutputHelper output)
{
    private const int HisisCapFt = 1600;

    public static TheoryData<string, string, string, int> FinalHoldingAltitudeCases() =>
        new()
        {
            { "KOAK", "R12-Y", "12", 5400 },
            { "KOAK", "I12", "12", 5100 },
            { "KSFO", "I28R", "28R", 3000 },
            { "KLAS", "I26LZ", "26L", 6000 },
        };

    /// <summary>The missed approach altitude is the final holding altitude, the same on the go-around and navigation sides.</summary>
    [Theory]
    [MemberData(nameof(FinalHoldingAltitudeCases))]
    public void MissedApproachAltitude_IsTheFinalHoldingAltitude(string airport, string approachId, string runwayId, int expectedFt)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        PrintMissedLegs(airport, approachId, procedure);
        List<ApproachFix> missed = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway);

        Assert.Equal(expectedFt, ApproachCommandHandler.GetMissedApproachAltitude(missed));
        Assert.Equal(expectedFt, ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(missed));
    }

    /// <summary>
    /// A bare go-around on short final flies the published missed approach no higher than the 1,600 at-or-below altitude at
    /// HISIS until HISIS is passed, then climbs on to the final holding altitude (R12-Y: CA, DF HISIS, TF DECOT, HM DECOT; I12:
    /// VI, CF HISIS, VI, CF DECOT, HM DECOT).
    /// </summary>
    [Theory]
    [InlineData("R12-Y", 5400)]
    [InlineData("I12", 5100)]
    public void BareGoAround_HeldAtOrBelowTheHisisCap_ThenClimbsToTheFinalHoldingAltitude(string approachId, int finalFt)
    {
        (SimulationEngine engine, AircraftState aircraft) = KoakOnShortFinal(approachId, 0.8);
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        double highestBeforeHisis = aircraft.Altitude;
        int t = 0;
        for (; !PastHisis(aircraft); t++)
        {
            Assert.True(t < 900, $"never passed HISIS; at {aircraft.Altitude:F0} ft in {aircraft.Phases?.CurrentPhase?.Name}");
            engine.TickOneSecond();
            highestBeforeHisis = Math.Max(highestBeforeHisis, aircraft.Altitude);
            AssertMissedTargetOnTheHundred(aircraft, t);
        }

        output.WriteLine($"{approachId}: passed HISIS {t} s after the go-around, highest {highestBeforeHisis:F0} ft before it");
        Assert.True(highestBeforeHisis <= HisisCapFt + 50, $"climbed to {highestBeforeHisis:F0} before HISIS, above its {HisisCapFt} cap");
        TickUntil(engine, aircraft, () => aircraft.Altitude >= finalFt - 50, 900);
    }

    /// <summary>
    /// A bare go-around on the R12-Y short final climbs beyond its CA trigger to HISIS's 1,600 cap, not to the final holding
    /// altitude, while it waits for the missed approach point.
    /// </summary>
    [Fact]
    public void BareGoAround_R12Y_ClimbsBeyondTheTriggerToTheHisisCap()
    {
        (SimulationEngine engine, AircraftState aircraft) = KoakOnShortFinal("R12-Y", 0.8);
        Send(engine, aircraft, "GA");

        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(HisisCapFt, goAround.ClimbBeyondTriggerFt);
    }

    /// <summary>
    /// "GA 270" on the R12-Y short final ends the approach clearance and climbs to the final holding altitude, 5,400: the
    /// instructed go-around's floor is the missed approach altitude, with no cap from a missed fix it no longer flies.
    /// </summary>
    [Fact]
    public void InstructedGoAround_R12Y_ClimbsToTheFinalHoldingAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = KoakOnShortFinal("R12-Y", 0.8);
        Send(engine, aircraft, "GA 270");

        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(5400, goAround.TargetAltitude);
    }

    /// <summary>
    /// On the R12-Y missed approach, "DCTF MITOE HISIS" flies MITOE (an ILS 30 fix off the missed route) as a lead-in of the
    /// missed approach, then HISIS and the rest: HISIS's 1,600 cap, on the missed navigation after the lead-in, holds on the
    /// lead-in too until HISIS is passed.
    /// </summary>
    [Fact]
    public void LeadInBeforeHisis_R12Y_HeldAtOrBelowTheHisisCapUntilHisis()
    {
        (SimulationEngine engine, AircraftState aircraft) = KoakOnShortFinal("R12-Y", 0.8);
        Send(engine, aircraft, "GA");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 300);

        Send(engine, aircraft, "DCTF MITOE HISIS");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.IsMissedApproach);
        Assert.Equal(["MITOE"], leadIn.Fixes.Select(f => f.Name));
        double highestBeforeHisis = aircraft.Altitude;
        int t = 0;
        for (; !PastHisis(aircraft); t++)
        {
            Assert.True(t < 1200, $"never passed HISIS; at {aircraft.Altitude:F0} ft in {aircraft.Phases?.CurrentPhase?.Name}");
            engine.TickOneSecond();
            highestBeforeHisis = Math.Max(highestBeforeHisis, aircraft.Altitude);
            AssertMissedTargetOnTheHundred(aircraft, t);
        }

        output.WriteLine($"lead-in: passed HISIS {t} s after the direct, highest {highestBeforeHisis:F0} ft before it");
        Assert.True(highestBeforeHisis <= HisisCapFt + 50, $"climbed to {highestBeforeHisis:F0} before HISIS, above its {HisisCapFt} cap");
    }

    /// <summary>
    /// A missed approach whose fixes publish no altitude is a data gap: building its phases for the go-around logs a warning
    /// naming the approach (the default climb then applies).
    /// </summary>
    [Fact]
    public void MissedFixesWithNoAltitude_BuildingTheMissedPhases_LogsADataGapWarning()
    {
        using var tap = new CapturingSimLogProvider(LogLevel.Warning, 100);
        SimLogBuilder.CreateForTest(output).CaptureInto(tap).InitializeSimLog();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KOAK", "R12-Y"));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KOAK", "12"));
        List<ApproachFix> unrestricted =
        [
            .. ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway).Select(f => f with { Altitude = null }),
        ];
        var aircraft = new AircraftState
        {
            Callsign = "N3745",
            AircraftType = "B738",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            FlightPlan = new AircraftFlightPlan { Destination = "KOAK" },
            Phases = new PhaseList
            {
                AssignedRunway = runway,
                ActiveApproach = new ApproachClearance
                {
                    TransitionName = null,
                    ApproachId = "R12-Y",
                    AirportCode = "KOAK",
                    RunwayId = "12",
                    FinalApproachCourse = new TrueHeading(runway.TrueHeading.Degrees),
                    Procedure = procedure,
                    MissedApproachFixes = unrestricted,
                },
            },
        };

        Assert.NotEmpty(ApproachCommandHandler.BuildMissedApproachPhases(aircraft));

        CapturedLogRecord warning = Assert.Single(tap.Drain(), record => record.Category == "ApproachCommandHandler");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("KOAK", warning.Message, StringComparison.Ordinal);
        Assert.Contains("R12-Y", warning.Message, StringComparison.Ordinal);
        Assert.Contains("data gap", warning.Message, StringComparison.Ordinal);
    }

    /// <summary>On the missed navigation, the altitude target is a whole hundred feet: a hold under a cap never levels at an overshoot.</summary>
    private static void AssertMissedTargetOnTheHundred(AircraftState aircraft, int t)
    {
        if ((aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }) && (aircraft.Targets.TargetAltitude is { } target))
        {
            Assert.True(Math.Abs(target - (Math.Round(target / 100.0) * 100.0)) < 0.001, $"t={t}: missed target {target:F1} is not a whole hundred");
        }
    }

    /// <summary>Past HISIS: the go-around is over and HISIS is behind on the missed navigation flown, or the hold is reached.</summary>
    private static bool PastHisis(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            GoAroundPhase => false,
            ApproachNavigationPhase { IsMissedApproach: true } nav => nav
                .Fixes.Take(nav.CurrentFixIndex)
                .Any(f => f.Name.Equals("HISIS", StringComparison.OrdinalIgnoreCase)),
            _ => true,
        };

    /// <summary>
    /// A B738 cleared for the KOAK approach from 3,000 ft five miles before ALCAT, flown down the final to
    /// <paramref name="distanceNm"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) KoakOnShortFinal(string approachId, double distanceNm)
    {
        AircraftState aircraft = InboundAircraft("KOAK", approachId, ["ALCAT", "PLAZA"], 0, 3000);
        aircraft.AircraftType = "B738";
        aircraft.IndicatedAirspeed = 180;
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine("OAK");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KOAK", "12"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TickUntil(
            engine,
            aircraft,
            () => (aircraft.Phases?.CurrentPhase is FinalApproachPhase) && (GeoMath.DistanceNm(aircraft.Position, threshold) <= distanceNm),
            2400
        );
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    private void PrintMissedLegs(string airport, string approachId, CifpApproachProcedure procedure)
    {
        foreach (CifpLeg leg in procedure.MissedApproachLegs)
        {
            output.WriteLine(
                $"{airport} {approachId} missed: {leg.PathTerminator} '{leg.FixIdentifier}' {leg.Altitude?.Type} {leg.Altitude?.Altitude1Ft}"
            );
        }
    }
}
