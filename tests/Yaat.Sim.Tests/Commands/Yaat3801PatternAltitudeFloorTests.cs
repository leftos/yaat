using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3801: a pattern entry (ELD/ERD/ELC/ERC/ELB/ERB/EF) or a CVA/CVAF takes an "at or above" altitude token after the runway
/// (`ERD 29R A025`, 7110.65 4-2-5.b NOTE 1, 4-5-7 NOTE): the circuit's legs fly no lower than it, climbing to it when below,
/// on the same lateral path. A later CM or DM, CNCLALT, a landing clearance (CLAND, COPT, TG, SG), a go-around and the next circuit
/// cancel it; a low approach, a rebuild and a new entry without a token keep it. KFAT 29R, C172, real navdata.
/// </summary>
public sealed class Yaat3801PatternAltitudeFloorTests(ITestOutputHelper output)
{
    private const string Callsign = "N3801";
    private const int GuardSeconds = 3600;
    private const double FloorFt = 2500.0;
    private const double HoldToleranceFt = 50.0;

    [Theory]
    [InlineData("ERD 29R A025", "ERD 29R")]
    [InlineData("ELD 29R 3 A025", "ELD 29R 3")]
    [InlineData("ERB 29R 3 A025", "ERB 29R 3")]
    [InlineData("ELB 29R A025", "ELB 29R")]
    [InlineData("ERC 29R A025", "ERC 29R")]
    [InlineData("EF 29R A025", "EF 29R")]
    [InlineData("CVA 29R A025", "CVA 29R")]
    [InlineData("CVA 29R KFAT RIGHT A025", "CVA 29R KFAT RIGHT")]
    [InlineData("CVA 29R FOLLOW N123AB A025", "CVA 29R FOLLOW N123AB")]
    public void Parse_FloorToken_GivesTheFloor_AndTheSameOtherFields(string withToken, string without)
    {
        ParsedCommand floored = Parse(withToken);
        ParsedCommand plain = Parse(without);

        Assert.Equal<double?>(FloorFt, FloorOf(floored));
        Assert.Null(FloorOf(plain));
        Assert.Equal(plain, WithoutFloor(floored));
    }

    [Fact]
    public void Parse_TwoFloorTokens_IsAnError() => Assert.False(CommandParser.Parse("ERD 29R A025 A030").IsSuccess);

    [Fact]
    public void Parse_Elb4_IsStillRunway4()
    {
        EnterLeftBaseCommand elb = Assert.IsType<EnterLeftBaseCommand>(Parse("ELB 4"));
        Assert.Equal("4", elb.RunwayId);
        Assert.Null(elb.FinalDistanceNm);
        Assert.Null(elb.AtOrAboveFt);
    }

    [Fact]
    public void Readback_AppendsTheFloorAfterTheRunway() =>
        Assert.Equal(
            "enter right downwind runway two nine right, at or above two thousand five hundred",
            PhraseologyVerbalizer.Verbalize(new EnterRightDownwindCommand("29R", null, FloorFt))
        );

    [Fact]
    public void Erd29RA025_From3500_DescendsToTheFloor_AndHoldsItOnTheSamePath()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine plainEngine, AircraftState plainAc) = VfrArrival(rwy, 3500.0);
        Send(plainEngine, "ERD 29R");
        (SimulationEngine engine, AircraftState ac) = VfrArrival(rwy, 3500.0);
        Send(engine, "ERD 29R A025");

        Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);
        AssertSameLateralPath(plainAc, ac);

        HashSet<string> legsHeld = [];
        bool reachedFinal = false;
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            Phase? current = ac.Phases?.CurrentPhase;
            if (current is DownwindPhase or BasePhase or FinalApproachPhase)
            {
                reachedFinal |= current is FinalApproachPhase;
                legsHeld.Add(current.Name);
                Assert.True(
                    Math.Abs(ac.Altitude - FloorFt) <= HoldToleranceFt,
                    $"{current.Name} at {ac.Altitude:F0} ft at t+{t}s, expected {FloorFt:F0} +/- {HoldToleranceFt:F0}"
                );
            }
            else if (reachedFinal)
            {
                output.WriteLine($"left the final for {current?.Name} at t+{t}s");
                break;
            }
        }

        Assert.True(reachedFinal, $"never reached the final; held on {string.Join(", ", legsHeld)}");
        Assert.Contains(legsHeld, n => n.Contains("Final", StringComparison.Ordinal));
        Assert.Contains("Downwind", legsHeld);
        Assert.Contains("Base", legsHeld);
    }

    [Fact]
    public void Erd29RA025_From2000_ClimbsToTheFloor()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = VfrArrival(rwy, 2000.0);
        Send(engine, "ERD 29R A025");

        TickUntil(engine, ac, phase => phase is BasePhase);

        Assert.True(Math.Abs(ac.Altitude - FloorFt) <= HoldToleranceFt, $"turned base at {ac.Altitude:F0} ft, expected {FloorFt:F0}");
    }

    [Theory]
    [InlineData("DM 015")]
    [InlineData("CM 030")]
    public void LaterAltitudeAssignment_CancelsTheFloor(string command)
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        Send(engine, command);

        Assert.IsType<DownwindPhase>(ac.Phases?.CurrentPhase);
        Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
    }

    [Fact]
    public void GoAround_CancelsTheFloor()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is FinalApproachPhase);
        Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);

        Send(engine, "GA");

        Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
    }

    /// <summary>A low approach keeps the floor through the pass; the next circuit drops it.</summary>
    [Fact]
    public void NextCircuitAfterLowApproach_CancelsTheFloor()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);
        Send(engine, "LA");
        DownwindPhase flown = ac.Phases!.Phases.OfType<DownwindPhase>().First();

        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            Assert.False(ac.Phases?.CurrentPhase is GoAroundPhase, $"went around at t+{t}s");
            if (ac.Phases?.Phases.OfType<DownwindPhase>().Any(d => !ReferenceEquals(d, flown)) == true)
            {
                Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
                return;
            }
        }

        Assert.Fail($"no next circuit within {GuardSeconds} s");
    }

    [Theory]
    [InlineData("CLAND")]
    [InlineData("COPT")]
    [InlineData("TG")]
    [InlineData("SG")]
    public void LandingClearance_CancelsTheFloor_AndTheAircraftDescendsBelowIt(string command)
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        Send(engine, command);

        Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
        Assert.False(ac.Phases!.PatternAltitudeFloorAskedLower);
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            if (ac.Altitude < FloorFt - 200.0)
            {
                output.WriteLine($"below the cancelled floor at t+{t}s on {ac.Phases?.CurrentPhase?.Name}, {ac.Altitude:F0} ft");
                return;
            }
        }

        Assert.Fail($"never descended below {FloorFt - 200.0:F0} ft after {command}, last {ac.Altitude:F0} ft");
    }

    [Fact]
    public void LowApproach_KeepsTheFloor()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        Send(engine, "LA");

        Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);
    }

    [Theory]
    [InlineData("MLT", FloorFt)]
    [InlineData("EXT", FloorFt)]
    [InlineData("ELD 29L", FloorFt)]
    [InlineData("ERD 29R", FloorFt)]
    [InlineData("ERD 29R A030", 3000.0)]
    public void KeepingInstructions_KeepTheFloor_AndANewTokenReplacesIt(string command, double expectedFt)
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        Send(engine, command);

        Assert.Equal<double?>(expectedFt, ac.Phases!.PatternAltitudeFloorFt);
    }

    [Fact]
    public void Cva29RA025_StraightIn_HoldsTheFloorOnFinal()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = IfrOnFinal(rwy, 8.0, FloorFt);
        Send(engine, "CVA 29R A025");
        Assert.IsType<FinalApproachPhase>(ac.Phases!.CurrentPhase);
        Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);

        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        double distNm = GeoMath.DistanceNm(ac.Position, threshold);
        for (int t = 0; (t < GuardSeconds) && (distNm > 2.0) && (ac.Phases?.CurrentPhase is FinalApproachPhase); t++)
        {
            engine.TickOneSecond();
            distNm = GeoMath.DistanceNm(ac.Position, threshold);
            Assert.True(
                Math.Abs(ac.Altitude - FloorFt) <= HoldToleranceFt,
                $"final at {ac.Altitude:F0} ft, {distNm:F2} nm out at t+{t}s, expected {FloorFt:F0} +/- {HoldToleranceFt:F0}"
            );
        }

        Assert.True(distNm <= 2.0, $"stopped {distNm:F2} nm out on {ac.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void CnclAlt_AfterErd29RA025_CancelsTheFloor_ReadsBack_AndTheAircraftDescendsBelowIt()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        CommandResult result = engine.SendCommand(Callsign, "CNCLALT");

        Assert.True(result.Success, result.Message);
        Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
        Assert.Equal("altitude restriction canceled", PhraseologyVerbalizer.Verbalize(new CancelAltitudeRestrictionCommand()));
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            if (ac.Altitude < FloorFt - 200.0)
            {
                output.WriteLine($"below the cancelled floor at t+{t}s on {ac.Phases?.CurrentPhase?.Name}, {ac.Altitude:F0} ft");
                return;
            }
        }

        Assert.Fail($"never descended below {FloorFt - 200.0:F0} ft after CNCLALT, last {ac.Altitude:F0} ft");
    }

    [Fact]
    public void CnclAlt_WithNoFloor_IsRefused()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R");

        CommandResult result = engine.SendCommand(Callsign, "CNCLALT");

        Assert.False(result.Success);
        Assert.Contains("No altitude restriction to cancel", result.Message, StringComparison.Ordinal);
        Assert.Null(ac.Phases!.PatternAltitudeFloorFt);
    }

    /// <summary>
    /// F1/F2: an uncleared aircraft (no landing clearance issued) under a floor above the MAP altitude asks lower once, then goes
    /// around at the MAP point and says why on the air: "going around, unable to descend".
    /// </summary>
    [Fact]
    public void Erd29RA025_NeverCancelled_AsksLowerOnce_ThenGoesAroundUnableToDescend()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        List<PilotSpeechText> heard = Listen(engine);
        Send(engine, "ERD 29R A025");

        GoAroundRun run = RunPastGoAround(engine, ac, heard);

        Assert.NotNull(run.At);
        Assert.False(run.TouchedDown, "landed under the floor");
        Assert.True(run.DistanceNm <= 0.6, $"went around {run.DistanceNm:F2} nm out, not at the MAP point");
        Assert.Single(heard, s => s.Tts.Contains(RequestLowerSpoken, StringComparison.Ordinal));
        AssertWentAroundUnableToDescend(heard);
        Assert.DoesNotContain(heard, s => s.Terminal.Contains("unstable", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(heard, s => s.Terminal.Contains("too high at missed approach point", StringComparison.Ordinal));
    }

    /// <summary>
    /// F1: a floor inside the old too-high band (A006 at KFAT: above the 536 ft check altitude, within 200 ft of it) on a
    /// circuit already cleared to land goes around "unable to descend" at the MAP point instead of landing.
    /// </summary>
    [Fact]
    public void ClandThenErb29RA006_FloorInsideTheOldBand_GoesAroundUnableToDescend()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 1500.0);
        List<PilotSpeechText> heard = Listen(engine);
        Send(engine, "ERD 29R");
        TickUntil(engine, ac, phase => phase is DownwindPhase);
        Send(engine, "CLAND");
        Send(engine, "ERB 29R 2 A006");
        Assert.Equal<double?>(600.0, ac.Phases!.PatternAltitudeFloorFt);
        Assert.NotNull(ac.Phases!.LandingClearance);

        GoAroundRun run = RunPastGoAround(engine, ac, heard);

        Assert.NotNull(run.At);
        Assert.False(run.TouchedDown, "landed under the floor");
        AssertWentAroundUnableToDescend(heard);
    }

    /// <summary>
    /// F3: a low approach under a floor above the MAP altitude overflies at the floor through the MAP, with no go-around, no
    /// request lower once it is cleared, and the floor still set.
    /// </summary>
    [Fact]
    public void Erd29RA025_ThenLowApproach_OverfliesAtTheFloor_WithoutAGoAround()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        List<PilotSpeechText> heard = Listen(engine);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);
        Send(engine, "LA");
        int heardAtClearance = heard.Count;

        bool flewLowApproach = false;
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            Phase? current = ac.Phases?.CurrentPhase;
            Assert.False(current is GoAroundPhase, $"went around at t+{t}s");
            if (current is FinalApproachPhase or LowApproachPhase)
            {
                Assert.True(ac.Altitude >= FloorFt - HoldToleranceFt, $"{current.Name} at {ac.Altitude:F0} ft at t+{t}s, under the floor");
                Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);
            }

            flewLowApproach |= current is LowApproachPhase;
            if (flewLowApproach && current is not LowApproachPhase)
            {
                break;
            }
        }

        Assert.True(flewLowApproach, $"never flew the low approach, last {ac.Phases?.CurrentPhase?.Name}");
        Assert.DoesNotContain(heard.Skip(heardAtClearance), s => s.Tts.Contains("request lower", StringComparison.Ordinal));
        Assert.DoesNotContain(heard, s => s.Terminal.StartsWith("going around", StringComparison.Ordinal));
    }

    [Fact]
    public void Erd29R_WithoutAFloor_NeverAsksLower_NorGoesAroundUnableToDescend()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        List<PilotSpeechText> heard = Listen(engine);
        Send(engine, "ERD 29R");

        RunPastGoAround(engine, ac, heard);

        Assert.DoesNotContain(heard, s => s.Tts.Contains("request lower", StringComparison.Ordinal));
        Assert.DoesNotContain(heard, s => s.Terminal.Contains("unable to descend", StringComparison.Ordinal));
    }

    /// <summary>
    /// A floor at or below the MAP altitude the too-high check uses (A005 at KFAT: field 336 ft, check altitude 536 ft) never holds
    /// the aircraft high: no request lower, and it ends silently at the MAP point (here on a low approach, which keeps a floor).
    /// </summary>
    [Fact]
    public void Erd29RA005_FloorBelowTheMapAltitude_NeverAsksLower_AndEndsAtTheMap()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 1500.0);
        List<PilotSpeechText> heard = Listen(engine);
        Send(engine, "ERD 29R A005");
        TickUntil(engine, ac, phase => phase is DownwindPhase);
        Send(engine, "LA");

        double? floorLeavingFinal = FloorFt;
        bool lowApproach = false;
        for (int t = 0; (t < GuardSeconds) && !lowApproach; t++)
        {
            engine.TickOneSecond();
            Phase? current = ac.Phases?.CurrentPhase;
            lowApproach = current is LowApproachPhase;
            floorLeavingFinal = current is FinalApproachPhase ? ac.Phases!.PatternAltitudeFloorFt : floorLeavingFinal;
        }

        Assert.True(lowApproach, $"never flew the low approach, last {ac.Phases?.CurrentPhase?.Name} at {ac.Altitude:F0} ft");
        Assert.Null(floorLeavingFinal);
        Assert.DoesNotContain(heard, s => s.Tts.Contains("request lower", StringComparison.Ordinal));
        Assert.DoesNotContain(heard, s => s.Terminal.StartsWith("going around", StringComparison.Ordinal));
    }

    [Fact]
    public void AskedLowerLatch_RoundTripsThroughASnapshot_AndIsOmittedWhileFalse()
    {
        var phases = new PhaseList
        {
            AssignedRunway = TestRunwayFactory.Make(designator: "29R", heading: 292),
            PatternAltitudeFloorFt = FloorFt,
            PatternAltitudeFloorAskedLower = true,
        };

        string json = JsonSerializer.Serialize(phases.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = PhaseList.FromSnapshot(JsonSerializer.Deserialize<PhaseListDto>(json, RecordingJsonOptions.Default)!, null);
        string none = JsonSerializer.Serialize(new PhaseList { PatternAltitudeFloorFt = FloorFt }.ToSnapshot(), RecordingJsonOptions.Default);

        Assert.True(restored.PatternAltitudeFloorAskedLower);
        Assert.DoesNotContain(nameof(PhaseListDto.PatternAltitudeFloorAskedLower), none, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ANewFloor_ReArmsTheRequest()
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        for (int t = 0; (t < GuardSeconds) && !ac.Phases!.PatternAltitudeFloorAskedLower; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(ac.Phases!.PatternAltitudeFloorAskedLower, "never asked lower");

        Send(engine, "ERD 29R A030");

        Assert.Equal<double?>(3000.0, ac.Phases!.PatternAltitudeFloorFt);
        Assert.False(ac.Phases!.PatternAltitudeFloorAskedLower);
    }

    [Theory]
    [InlineData("CM A030")]
    [InlineData("PA")]
    [InlineData("EXP 030")]
    [InlineData("CMN 030")]
    public void OtherAltitudeInstructions_CancelTheFloor(string command)
    {
        (SimulationEngine engine, AircraftState ac) = VfrArrival(Fat("29R"), 3500.0);
        Send(engine, "ERD 29R A025");
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        Send(engine, command);

        // A forced altitude (CMN) also ends the circuit, leaving no phase list to carry a floor.
        Assert.Null(ac.Phases?.PatternAltitudeFloorFt);
        Assert.False(ac.Phases?.PatternAltitudeFloorAskedLower ?? false);
    }

    /// <summary>
    /// A CVA without a token keeps the standing floor, the same visual again (no change otherwise) keeps it, and the same visual
    /// with a token replaces it in place.
    /// </summary>
    [Fact]
    public void Cva_WithoutAToken_KeepsTheFloor_AndTheSameVisualWithATokenReplacesIt()
    {
        (SimulationEngine engine, AircraftState ac) = IfrOnFinal(Fat("29R"), 8.0, FloorFt);
        Send(engine, "CVA 29R A025");

        Send(engine, "CVA 29R");
        Assert.Equal<double?>(FloorFt, ac.Phases!.PatternAltitudeFloorFt);

        Send(engine, "CVA 29R A030");
        Assert.Equal<double?>(3000.0, ac.Phases!.PatternAltitudeFloorFt);

        Send(engine, "CVA 29R RIGHT");
        Assert.Equal<double?>(3000.0, ac.Phases!.PatternAltitudeFloorFt);
    }

    /// <summary>
    /// F5: FOLLOW issued on base with the lead on final breaks the base off into a pursuit and back to the circuit; the floor rides
    /// every phase list that replaces the circuit, so the aircraft never goes under it.
    /// </summary>
    [Fact]
    public void FollowBreakOffOnBase_KeepsTheFloor()
    {
        RunwayInfo rwy = Fat("29R");
        SimulationEngine engine = Engine();
        engine.World.AddAircraft(Vfr("LEAD1", OffFinal(rwy, 5.0, 0.0), rwy.TrueHeading, rwy.ElevationFt + (318.0 * 5.0)));
        AircraftState ac = Vfr(Callsign, OffFinal(rwy, 3.0, 2.0), rwy.TrueHeading - 90.0, 3000.0);
        engine.World.AddAircraft(ac);
        Assert.True(engine.SendCommand("LEAD1", "EF 29R").Success);
        Send(engine, "ERB 29R A025");
        ac.Approach.HasReportedTrafficInSight = true;
        Send(engine, "FOLLOW LEAD1");

        bool pursued = false;
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            Phase? current = ac.Phases?.CurrentPhase;
            pursued |= current is VfrFollowPhase;
            if (current is GoAroundPhase || (pursued && current is FinalApproachPhase))
            {
                output.WriteLine($"stopped on {current.Name} at t+{t}s, {ac.Altitude:F0} ft");
                break;
            }

            Assert.True(ac.Altitude >= FloorFt - HoldToleranceFt, $"{current?.Name} at {ac.Altitude:F0} ft at t+{t}s, under the floor");
            Assert.Equal<double?>(FloorFt, ac.Phases?.PatternAltitudeFloorFt);
        }

        Assert.True(pursued, "the base never broke off into a pursuit");
    }

    /// <summary>F10: a CVA token that is a known airport (A39) is the airport, not a floor, first or second.</summary>
    [Theory]
    [InlineData("CVA A39")]
    [InlineData("CVA 29R A39")]
    public void Cva_AnAirportShapedLikeAFloor_IsTheAirport(string input)
    {
        ClearedVisualApproachCommand cva = Assert.IsType<ClearedVisualApproachCommand>(Parse(input));

        Assert.NotNull(NavigationDatabase.Instance.GetAirportPosition("A39"));
        Assert.Equal("A39", cva.AirportCode);
        Assert.Null(cva.AtOrAboveFt);
    }

    /// <summary>F10: the floor token is never the first argument (the runway position).</summary>
    [Fact]
    public void Parse_FloorShapedFirstToken_IsTheRunway()
    {
        EnterRightDownwindCommand erd = Assert.IsType<EnterRightDownwindCommand>(Parse("ERD A025"));

        Assert.Equal("A025", erd.RunwayId);
        Assert.Null(erd.AtOrAboveFt);
    }

    [Theory]
    [InlineData("ERD 29R A025")]
    [InlineData("ELD 29R 3 A025")]
    [InlineData("ERB 29R 3 A025")]
    [InlineData("ELB 29R A025")]
    [InlineData("ERC 29R A025")]
    [InlineData("EF 29R A025")]
    [InlineData("CVA 29R A025")]
    [InlineData("CVA 29R KFAT RIGHT A025")]
    [InlineData("CVA 29R FOLLOW N123AB A025")]
    public void Describe_ThenParse_KeepsTheFloor(string input)
    {
        ParsedCommand parsed = Parse(input);

        string described = CommandDescriber.DescribeCommand(parsed);

        output.WriteLine($"{input} -> {described}");
        Assert.Equal(parsed, Parse(described));
    }

    private const string RequestLowerSpoken = "still at or above two thousand five hundred, request lower";

    /// <summary>Every pilot line the engine voices, with the room set to show pilot speech so each carries both forms.</summary>
    private static List<PilotSpeechText> Listen(SimulationEngine engine)
    {
        engine.Scenario!.RpoShowPilotSpeech = true;
        List<PilotSpeechText> heard = [];
        engine.PilotSpeechEmitted += (_, speech) => heard.Add(speech);
        return heard;
    }

    /// <summary>The go-around a run saw: its second (null for none), its distance from the threshold then, and any touchdown.</summary>
    private sealed record GoAroundRun(int? At, double DistanceNm, bool TouchedDown);

    /// <summary>Ticks until two minutes after a go-around (the pilot's "going around" call), or the guard.</summary>
    private GoAroundRun RunPastGoAround(SimulationEngine engine, AircraftState ac, List<PilotSpeechText> heard)
    {
        RunwayInfo rwy = ac.Phases!.AssignedRunway!;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        int? goAroundAt = null;
        double distanceNm = double.NaN;
        bool touchedDown = false;
        string? lastPhase = null;
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            touchedDown |= ac.Phases?.CurrentPhase is TouchAndGoPhase or LandingPhase;
            if (ac.Phases?.CurrentPhase?.Name != lastPhase)
            {
                lastPhase = ac.Phases?.CurrentPhase?.Name;
                output.WriteLine($"t+{t}s {lastPhase} at {ac.Altitude:F0} ft, floor {ac.Phases?.PatternAltitudeFloorFt}");
            }

            // A go-around from well above the climb-out altitude finishes its GoAroundPhase within the tick; the call marks it.
            if ((goAroundAt is null) && (heard.Any(s => s.Terminal.StartsWith("going around", StringComparison.Ordinal))))
            {
                goAroundAt = t;
                distanceNm = GeoMath.DistanceNm(ac.Position, threshold);
                output.WriteLine($"went around at t+{t}s, {ac.Altitude:F0} ft, {distanceNm:F2} nm out");
            }

            if (t > goAroundAt + 120)
            {
                break;
            }
        }

        return new GoAroundRun(goAroundAt, distanceNm, touchedDown);
    }

    /// <summary>The pilot's go-around call says why, on the terminal and on the air.</summary>
    private static void AssertWentAroundUnableToDescend(List<PilotSpeechText> heard)
    {
        PilotSpeechText call = Assert.Single(heard, s => s.Terminal.StartsWith("going around", StringComparison.Ordinal));
        Assert.Equal("going around, unable to descend", call.Terminal);
        Assert.EndsWith(", going around, unable to descend", call.Tts, StringComparison.Ordinal);
    }

    private static double? FloorOf(ParsedCommand cmd) =>
        cmd switch
        {
            EnterLeftDownwindCommand c => c.AtOrAboveFt,
            EnterRightDownwindCommand c => c.AtOrAboveFt,
            EnterLeftCrosswindCommand c => c.AtOrAboveFt,
            EnterRightCrosswindCommand c => c.AtOrAboveFt,
            EnterLeftBaseCommand c => c.AtOrAboveFt,
            EnterRightBaseCommand c => c.AtOrAboveFt,
            EnterFinalCommand c => c.AtOrAboveFt,
            ClearedVisualApproachCommand c => c.AtOrAboveFt,
            _ => throw new InvalidOperationException(cmd.GetType().Name),
        };

    private static ParsedCommand WithoutFloor(ParsedCommand cmd) =>
        cmd switch
        {
            EnterLeftDownwindCommand c => c with { AtOrAboveFt = null },
            EnterRightDownwindCommand c => c with { AtOrAboveFt = null },
            EnterLeftCrosswindCommand c => c with { AtOrAboveFt = null },
            EnterRightCrosswindCommand c => c with { AtOrAboveFt = null },
            EnterLeftBaseCommand c => c with { AtOrAboveFt = null },
            EnterRightBaseCommand c => c with { AtOrAboveFt = null },
            EnterFinalCommand c => c with { AtOrAboveFt = null },
            ClearedVisualApproachCommand c => c with { AtOrAboveFt = null },
            _ => throw new InvalidOperationException(cmd.GetType().Name),
        };

    /// <summary>The downwind abeam and base turn points of the entry's circuit are the same with and without the floor.</summary>
    private static void AssertSameLateralPath(AircraftState plain, AircraftState floored)
    {
        PatternWaypoints expected = plain.Phases!.Phases.OfType<DownwindPhase>().First().Waypoints!;
        PatternWaypoints actual = floored.Phases!.Phases.OfType<DownwindPhase>().First().Waypoints!;
        Assert.Equal(expected.DownwindAbeamLat, actual.DownwindAbeamLat);
        Assert.Equal(expected.DownwindAbeamLon, actual.DownwindAbeamLon);
        Assert.Equal(expected.BaseTurnLat, actual.BaseTurnLat);
        Assert.Equal(expected.BaseTurnLon, actual.BaseTurnLon);
    }

    private void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        output.WriteLine($"{command} -> {result.Success} {result.Message}");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private void TickUntil(SimulationEngine engine, AircraftState ac, Func<Phase?, bool> reached)
    {
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            if (reached(ac.Phases?.CurrentPhase))
            {
                output.WriteLine($"reached {ac.Phases?.CurrentPhase?.Name} at t+{t}s, {ac.Altitude:F0} ft");
                return;
            }
        }

        Assert.Fail($"never reached the awaited phase, last {ac.Phases?.CurrentPhase?.Name}");
    }

    private static RunwayInfo Fat(string designator) =>
        NavigationDatabase.Instance.GetRunway("FAT", designator) ?? throw new InvalidOperationException($"KFAT {designator} missing");

    private static SimulationEngine Engine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3801",
                ScenarioName = "yaat-3801",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
                ToweredAirports = ToweredAirports.FromIds(["FAT"]),
            },
        };

    /// <summary>A VFR C172 6 nm out on a 45-degree entry to the right downwind of <paramref name="rwy"/>, at an MSL altitude.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) VfrArrival(RunwayInfo rwy, double altitudeMslFt)
    {
        TestVnasData.EnsureInitialized();
        (double midLat, double midLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading, 0.7);
        (double entryLat, double entryLon) = GeoMath.ProjectPoint(midLat, midLon, rwy.TrueHeading + 90.0, 1.0);
        TrueHeading outboundOnEntry = rwy.TrueHeading + 45.0;
        (double lat, double lon) = GeoMath.ProjectPoint(entryLat, entryLon, outboundOnEntry, 6.0);
        AircraftState ac = Vfr(Callsign, new LatLon(lat, lon), outboundOnEntry.ToReciprocal(), altitudeMslFt);
        ac.Phases = new PhaseList { AssignedRunway = rwy };
        SimulationEngine engine = Engine();
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>A VFR C172 at 100 kt, KFAT to KFAT, with no phases.</summary>
    private static AircraftState Vfr(string callsign, LatLon position, TrueHeading heading, double altitudeMslFt)
    {
        TestVnasData.EnsureInitialized();
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitudeMslFt,
            IndicatedAirspeed = 100,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KFAT",
                Destination = "KFAT",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(4500),
                CruiseSpeed = 100,
            },
        };
    }

    /// <summary><paramref name="alongNm"/> out on <paramref name="rwy"/>'s final, <paramref name="rightNm"/> right of the centreline.</summary>
    private static LatLon OffFinal(RunwayInfo rwy, double alongNm, double rightNm)
    {
        LatLon onFinal = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), alongNm);
        return GeoMath.ProjectPoint(onFinal, rwy.TrueHeading + 90.0, rightNm);
    }

    /// <summary>An IFR C172 on <paramref name="rwy"/>'s extended centreline, <paramref name="outNm"/> out, field in sight.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) IfrOnFinal(RunwayInfo rwy, double outNm, double altitudeMslFt)
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = Engine();
        LatLon position = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), outNm);
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = altitudeMslFt,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "FAT",
                Destination = "FAT",
                FlightRules = "IFR",
            },
        };
        ac.Declination = MagneticDeclination.GetDeclination(ac.Position, engine.Scenario!.MagneticModelDateUtc);
        ac.Approach.HasReportedFieldInSight = true;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    private static ParsedCommand Parse(string input)
    {
        TestVnasData.EnsureInitialized();
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.True(result.IsSuccess, result.Reason);
        return result.Value!;
    }
}
