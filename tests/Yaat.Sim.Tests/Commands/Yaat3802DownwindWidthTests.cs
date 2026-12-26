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

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3802: ELD/ERD take an optional downwind width in NM (`ERD 29R 3`, `ELD 3`), mirroring ELB/ERB's final distance. The
/// width is the downwind's lateral offset from the runway centreline for the entry circuit only.
/// </summary>
public sealed class Yaat3802DownwindWidthTests(ITestOutputHelper output)
{
    private const string Callsign = "N3802W";
    private const int GuardSeconds = 3600;
    private const double WidthToleranceNm = 0.1;

    /// <summary>How far the flown track may sit off the downwind line when it passes abeam: the entry turn's overshoot.</summary>
    private const double FlownOvershootNm = 0.35;

    /// <summary>One downwind: the built line's offset from the centreline and the aircraft's as it passed abeam the threshold.</summary>
    private sealed record Downwind(double LineNm, double FlownNm);

    [Fact]
    public void Erd_RunwayAndWidth_ParsesBoth()
    {
        EnterRightDownwindCommand erd = Assert.IsType<EnterRightDownwindCommand>(Parse("ERD 29R 3"));
        Assert.Equal("29R", erd.RunwayId);
        Assert.Equal(3.0, erd.DownwindWidthNm);
    }

    [Theory]
    [InlineData("ELD 3", "3")]
    [InlineData("ERD 4", "4")]
    [InlineData("ELD 12.5", "12.5")]
    [InlineData("ERD 288", "288")]
    public void DownwindEntry_LoneArgument_IsAlwaysTheRunway(string input, string runway)
    {
        ParsedCommand cmd = Parse(input);
        (string? runwayId, double? width) = cmd switch
        {
            EnterLeftDownwindCommand eld => (eld.RunwayId, eld.DownwindWidthNm),
            EnterRightDownwindCommand erd => (erd.RunwayId, erd.DownwindWidthNm),
            _ => throw new InvalidOperationException(cmd.GetType().Name),
        };
        Assert.Equal(runway, runwayId);
        Assert.Null(width);
    }

    [Theory]
    [InlineData("ELB", null, null)]
    [InlineData("ELB 28R", "28R", null)]
    [InlineData("ELB 4", "4", null)]
    [InlineData("ELB 04", "04", null)]
    [InlineData("ELB 3.5", "3.5", null)]
    [InlineData("ELB 28R 3", "28R", 3.0)]
    [InlineData("ELB 28R 2.5", "28R", 2.5)]
    [InlineData("ERB 4", "4", null)]
    public void BaseEntry_DistanceOnlyAfterARunway(string input, string? runway, double? distance)
    {
        ParsedCommand cmd = Parse(input);
        (string? runwayId, double? dist) = cmd switch
        {
            EnterLeftBaseCommand elb => (elb.RunwayId, elb.FinalDistanceNm),
            EnterRightBaseCommand erb => (erb.RunwayId, erb.FinalDistanceNm),
            _ => throw new InvalidOperationException(cmd.GetType().Name),
        };
        Assert.Equal(runway, runwayId);
        Assert.Equal(distance, dist);
    }

    [Theory]
    [InlineData("ELB 28R 0")]
    [InlineData("ELB 28R 3 X")]
    [InlineData("ERD 29R 3 X")]
    public void PatternEntry_BadDistanceOrExtraArgument_FailsToParse(string input) => Assert.False(CommandParser.Parse(input).IsSuccess);

    [Fact]
    public void Erd_RunwayOnly_ParsesRunwayWithNoWidth()
    {
        EnterRightDownwindCommand erd = Assert.IsType<EnterRightDownwindCommand>(Parse("ERD 28R"));
        Assert.Equal("28R", erd.RunwayId);
        Assert.Null(erd.DownwindWidthNm);
    }

    [Theory]
    [InlineData("ERD 29R 0.1", "0.1")]
    [InlineData("ERD 29R 12", "12")]
    public void Erd_WidthOutsideRange_FailsToParse(string input, string arg)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.False(result.IsSuccess);
        Assert.Contains($"invalid downwind width '{arg}' (0.25 to 10 NM)", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Erd29R3_C172_FliesAThreeMileDownwind_ThenTheCategorySizeAfterTheTouchAndGo()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);

        CommandResult result = engine.SendCommand(Callsign, "ERD 29R 3");
        output.WriteLine($"ERD 29R 3 -> {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.EndsWith(", 3 mile downwind", result.Message, StringComparison.Ordinal);
        Assert.Null(ac.Pattern.SizeOverrideNm);

        List<Downwind> downwinds = FlyDownwinds(engine, ac, rwy, 2);
        Assert.InRange(downwinds[0].LineNm, 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
        Assert.InRange(downwinds[0].FlownNm, 3.0 - FlownOvershootNm, 3.0 + FlownOvershootNm);
        Assert.InRange(downwinds[1].LineNm, 0.75 - WidthToleranceNm, 0.75 + WidthToleranceNm);
    }

    [Fact]
    public void Eld29L3_JetWithPs15_FliesThreeMilesThisCircuit_ThenThePsAfter()
    {
        RunwayInfo rwy = Fat("29L");
        (SimulationEngine engine, AircraftState ac) = Airborne("C56X", rwy, PatternDirection.Left, 180, 3.0);
        ac.Pattern.SizeOverrideNm = 1.5;

        CommandResult result = engine.SendCommand(Callsign, "ELD 29L 3");
        output.WriteLine($"ELD 29L 3 -> {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal(1.5, ac.Pattern.SizeOverrideNm);

        List<Downwind> downwinds = FlyDownwinds(engine, ac, rwy, 2);
        Assert.InRange(downwinds[0].LineNm, 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
        Assert.InRange(downwinds[0].FlownNm, 3.0 - FlownOvershootNm, 3.0 + FlownOvershootNm);
        Assert.InRange(downwinds[1].LineNm, 1.5 - WidthToleranceNm, 1.5 + WidthToleranceNm);
        Assert.Equal(1.5, ac.Pattern.SizeOverrideNm);
    }

    [Fact]
    public void Eld_JetWidthUnderTheCompressedFloor_IsRefused_AndLeavesTheAircraftAsItWas()
    {
        RunwayInfo rwy = Fat("29L");
        (SimulationEngine engine, AircraftState ac) = Airborne("C56X", rwy, PatternDirection.Left, 180, 3.0);
        int phasesBefore = ac.Phases!.Phases.Count;

        CommandResult result = engine.SendCommand(Callsign, "ELD 29L 0.25");
        output.WriteLine($"ELD 29L 0.25 -> {result.Success} {result.Message}");

        Assert.False(result.Success);
        Assert.StartsWith("Unable, can't turn it that tight", result.Message, StringComparison.Ordinal);
        Assert.Equal(phasesBefore, ac.Phases!.Phases.Count);
        Assert.Null(ac.Pattern.SizeOverrideNm);

        double floorNm = PatternCompression.CommandedFloorNm("C56X", AircraftCategorization.Categorize("C56X"), ac.WindSpeedKts, null);
        string tightest = PhraseologyVerbalizer.MilesWords(Math.Ceiling((floorNm * 10.0) - 1e-9) / 10.0);
        Assert.NotNull(result.PilotUnable);
        output.WriteLine($"spoken: {result.PilotUnable.Tts}");
        Assert.EndsWith($", unable, can't turn it that tight, {tightest} mile downwind is the tightest we can do.", result.PilotUnable.Tts);
    }

    [Theory]
    [InlineData(true, "29R", 3.0, "enter right downwind runway two nine right, three mile downwind")]
    [InlineData(false, "29L", 2.5, "enter left downwind runway two nine left, two point five mile downwind")]
    public void Readback_AppendsTheDownwindWidth(bool right, string runway, double widthNm, string expected)
    {
        ParsedCommand cmd = right ? new EnterRightDownwindCommand(runway, widthNm) : new EnterLeftDownwindCommand(runway, widthNm);
        Assert.Equal(expected, PhraseologyVerbalizer.Verbalize(cmd));
    }

    [Theory]
    [InlineData(2.999, "enter right downwind runway two nine right, three mile downwind")]
    [InlineData(10.0, "enter right downwind runway two nine right, one zero mile downwind")]
    public void Readback_RoundsTheWidth_AndSpeaksWholeMilesAsDigits(double widthNm, string expected) =>
        Assert.Equal(expected, PhraseologyVerbalizer.Verbalize(new EnterRightDownwindCommand("29R", widthNm)));

    [Theory]
    [InlineData("ERD 29R 3", "ERD 29R 3")]
    [InlineData("ELD 28L 2.5", "ELD 28L 2.5")]
    [InlineData("ELB 28R 2.5", "ELB 28R 2.5")]
    [InlineData("ERB 4", "ERB 4")]
    public void Describe_RoundTripsTheWidth(string input, string canonical)
    {
        ParsedCommand cmd = Parse(input);
        string described = CommandDescriber.DescribeCommand(cmd);
        Assert.Equal(canonical, described);
        Assert.Equal(cmd, Parse(described));
    }

    [Theory]
    [InlineData("ELD 28R FH 270", "ELD 28R, FH 270")]
    [InlineData("ELB 28R FH 270", "ELB 28R, FH 270")]
    public void ExpandMultiCommand_EntryRunwayThenHeading_StillSplits(string input, string expected) =>
        Assert.Equal(expected, CommandSchemeParser.ExpandMultiCommand(input));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Describe_WidthWithNoRunway_IsDropped_SinceALoneArgumentIsARunway(bool right)
    {
        ParsedCommand cmd = right ? new EnterRightBaseCommand(null, 3.0) : new EnterLeftDownwindCommand(null, 3.0);
        Assert.Equal(right ? "ERB" : "ELD", CommandDescriber.DescribeCommand(cmd));
    }

    [Fact]
    public void QueuedBehindDct_KeepsTheWidth()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);

        CommandResult result = engine.SendCommand(Callsign, "DCT KFAT; ERD 29R 3");
        output.WriteLine($"DCT KFAT; ERD 29R 3 -> {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);

        PatternWaypoints line = NextDownwind(engine, ac, _ => false);
        Assert.InRange(LineNm(line, rwy), 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
    }

    [Fact]
    public void GoAround_RevertsToTheCategorySize()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);
        Assert.True(engine.SendCommand(Callsign, "ERD 29R 3").Success);
        TickUntil(engine, ac, phase => phase is FinalApproachPhase);

        CommandResult ga = engine.SendCommand(Callsign, "GA");
        output.WriteLine($"GA -> {ga.Success} {ga.Message}");
        Assert.True(ga.Success, ga.Message);
        Assert.Null(ac.Phases!.CircuitDownwindWidthNm);
        PatternWaypoints climbOut = PatternCommandHandler.ComputePatternWaypoints(ac, rwy, PatternDirection.Right, null, ActiveRunways.Empty);
        Assert.InRange(LineNm(climbOut, rwy), 0.75 - WidthToleranceNm, 0.75 + WidthToleranceNm);

        PatternWaypoints line = NextDownwind(engine, ac, _ => false);
        Assert.InRange(LineNm(line, rwy), 0.75 - WidthToleranceNm, 0.75 + WidthToleranceNm);
    }

    [Fact]
    public void SameSideMrtOnTheDownwind_KeepsTheWidth()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);
        Assert.True(engine.SendCommand(Callsign, "ERD 29R 3").Success);
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        CommandResult mrt = engine.SendCommand(Callsign, "MRT");
        output.WriteLine($"MRT -> {mrt.Success} {mrt.Message}");
        Assert.True(mrt.Success, mrt.Message);

        PatternWaypoints line = UpcomingDownwind(ac, PatternDirection.Right);
        Assert.InRange(LineNm(line, rwy), 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
        Assert.Equal(3.0, ac.Phases!.CircuitDownwindWidthNm);
    }

    [Fact]
    public void SideChangeMltOnTheDownwind_RevertsToTheCategorySize()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);
        Assert.True(engine.SendCommand(Callsign, "ERD 29R 3").Success);
        TickUntil(engine, ac, phase => phase is DownwindPhase);

        CommandResult mlt = engine.SendCommand(Callsign, "MLT");
        output.WriteLine($"MLT -> {mlt.Success} {mlt.Message}");
        Assert.True(mlt.Success, mlt.Message);

        PatternWaypoints line = UpcomingDownwind(ac, PatternDirection.Left);
        Assert.InRange(LineNm(line, rwy), 0.75 - WidthToleranceNm, 0.75 + WidthToleranceNm);
        Assert.Null(ac.Phases!.CircuitDownwindWidthNm);
    }

    [Fact]
    public void Snapshot_RoundTripsTheCircuitWidth()
    {
        var phases = new PhaseList { CircuitDownwindWidthNm = 3.0 };
        string json = System.Text.Json.JsonSerializer.Serialize(phases.ToSnapshot());
        Yaat.Sim.Simulation.Snapshots.PhaseListDto dto = System.Text.Json.JsonSerializer.Deserialize<Yaat.Sim.Simulation.Snapshots.PhaseListDto>(
            json
        )!;
        Assert.Equal(3.0, PhaseList.FromSnapshot(dto, null).CircuitDownwindWidthNm);
        Assert.DoesNotContain("CircuitDownwindWidthNm", System.Text.Json.JsonSerializer.Serialize(new PhaseList().ToSnapshot()));
    }

    [Fact]
    public void ClandThenSameSideMrtOnTheEntryLeg_KeepsTheWidth()
    {
        RunwayInfo rwy = Fat("29R");
        (SimulationEngine engine, AircraftState ac) = Airborne("C172", rwy, PatternDirection.Right, 100, 3.0);
        Assert.True(engine.SendCommand(Callsign, "ERD 29R 3").Success);
        Assert.IsType<PatternEntryPhase>(ac.Phases!.CurrentPhase);

        CommandResult cland = engine.SendCommand(Callsign, "CLAND");
        output.WriteLine($"CLAND -> {cland.Success} {cland.Message}, direction {ac.Phases!.TrafficDirection}");
        Assert.True(cland.Success, cland.Message);
        Assert.Null(ac.Phases!.TrafficDirection);

        CommandResult mrt = engine.SendCommand(Callsign, "MRT");
        output.WriteLine($"MRT -> {mrt.Success} {mrt.Message}");
        Assert.True(mrt.Success, mrt.Message);
        Assert.Equal(3.0, ac.Phases!.CircuitDownwindWidthNm);
        Assert.InRange(LineNm(UpcomingDownwind(ac, PatternDirection.Right), rwy), 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
    }

    [Fact]
    public void OppositeSideCrossoverToTheParallel_FliesTheCurrentLegAtTheWidth_ThenTheNewCircuitAtTheCategorySize()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy28R = NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("KOAK 28R missing");
        RunwayInfo rwy28L = NavigationDatabase.Instance.GetRunway("OAK", "28L") ?? throw new InvalidOperationException("KOAK 28L missing");
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = rwy28R,
                Category = AircraftCategorization.Categorize("C172"),
                AircraftType = "C172",
                WindSpeedKt = 0,
                Direction = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                TouchAndGo = true,
                FinalDistanceNm = null,
                PatternSizeNm = 3.0,
                AltitudeOverrideFt = null,
                AirportRunways = NavigationDatabase.Instance.GetRunways(rwy28R.AirportId),
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None with { SizeIsExplicit = true },
            }
        );
        PatternWaypoints downwind = ((DownwindPhase)circuit[0]).Waypoints!;
        Assert.InRange(LineNm(downwind, rwy28R), 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
        (double lat, double lon) = GeoMath.ProjectPoint(downwind.DownwindStartLat, downwind.DownwindStartLon, downwind.DownwindHeading, 0.3);
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            Position = new LatLon(lat, lon),
            TrueHeading = downwind.DownwindHeading,
            TrueTrack = downwind.DownwindHeading,
            Altitude = downwind.PatternAltitude,
            IndicatedAirspeed = 90,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KOAK",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(1500),
                CruiseSpeed = 100,
            },
            Phases = new PhaseList
            {
                AssignedRunway = rwy28R,
                TrafficDirection = PatternDirection.Right,
                CircuitDownwindWidthNm = 3.0,
            },
        };
        foreach (Phase phase in circuit)
        {
            ac.Phases.Add(phase);
        }

        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = PatternCommandHandler.TryChangePatternDirection(ac, PatternDirection.Left, "28L", null, ActiveRunways.Empty, null);
        output.WriteLine($"MLT 28L -> {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);

        List<Phase> chain = ac.Phases!.Phases;
        output.WriteLine($"chain=[{string.Join(",", chain.Select(p => p.GetType().Name))}]");
        DownwindPhase exitLeg = Assert.IsType<DownwindPhase>(chain[0]);
        Assert.True(exitLeg.ExitAtMidfield);
        Assert.InRange(LineNm(exitLeg.Waypoints!, rwy28R), 3.0 - WidthToleranceNm, 3.0 + WidthToleranceNm);
        Assert.Null(ac.Phases.CircuitDownwindWidthNm);
        DownwindPhase rejoin = chain.OfType<DownwindPhase>().First(d => !d.ExitAtMidfield);
        PatternWaypoints normal28L = PatternCommandHandler.ComputePatternWaypoints(ac, rwy28L, PatternDirection.Left, null, ActiveRunways.Empty);
        output.WriteLine($"28L rejoin line {LineNm(rejoin.Waypoints!, rwy28L):F2} nm, normal {LineNm(normal28L, rwy28L):F2} nm");
        Assert.Equal(LineNm(normal28L, rwy28L), LineNm(rejoin.Waypoints!, rwy28L), 2);
        Assert.True(LineNm(rejoin.Waypoints!, rwy28L) < 1.0);
    }

    private static double LineNm(PatternWaypoints line, RunwayInfo rwy) =>
        Math.Abs(
            GeoMath.SignedCrossTrackDistanceNm(
                new LatLon(line.DownwindAbeamLat, line.DownwindAbeamLon),
                new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
                rwy.TrueHeading
            )
        );

    /// <summary>The first downwind ahead of the current phase on <paramref name="side"/>.</summary>
    private static PatternWaypoints UpcomingDownwind(AircraftState ac, PatternDirection side) =>
        ac.Phases!.Phases.Skip(ac.Phases.CurrentIndex)
            .OfType<DownwindPhase>()
            .Select(d => d.Waypoints)
            .First(w => (w is not null) && (w.Direction == side))!;

    /// <summary>Ticks until the aircraft is flying a downwind, returning its line; go-arounds allowed.</summary>
    private PatternWaypoints NextDownwind(SimulationEngine engine, AircraftState ac, Func<Phase?, bool> _)
    {
        TickUntil(engine, ac, phase => phase is DownwindPhase);
        return ((DownwindPhase)ac.Phases!.CurrentPhase!).Waypoints!;
    }

    private void TickUntil(SimulationEngine engine, AircraftState ac, Func<Phase?, bool> reached)
    {
        for (int t = 0; t < GuardSeconds; t++)
        {
            ac.Phases!.LandingClearance = ClearanceType.ClearedTouchAndGo;
            engine.TickOneSecond();
            if (reached(ac.Phases?.CurrentPhase))
            {
                output.WriteLine($"reached {ac.Phases?.CurrentPhase?.Name} at t+{t}s");
                return;
            }
        }

        Assert.Fail($"never reached the awaited phase, last {ac.Phases?.CurrentPhase?.Name}");
    }

    private static RunwayInfo Fat(string designator)
    {
        TestVnasData.EnsureInitialized();
        return NavigationDatabase.Instance.GetRunway("FAT", designator) ?? throw new InvalidOperationException($"KFAT {designator} missing");
    }

    /// <summary>
    /// An aircraft 4 nm out on a 45-degree entry to a downwind <paramref name="entryOffsetNm"/> off the
    /// <paramref name="side"/> of <paramref name="rwy"/> at midfield (AIM 4-3-3), 1,500 ft above the field, cleared for the
    /// touch-and-go so its circuit cycles.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Airborne(
        string type,
        RunwayInfo rwy,
        PatternDirection side,
        double iasKt,
        double entryOffsetNm
    )
    {
        double sign = side == PatternDirection.Right ? 1.0 : -1.0;
        (double midLat, double midLon) = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, rwy.TrueHeading, 0.7);
        (double entryLat, double entryLon) = GeoMath.ProjectPoint(midLat, midLon, rwy.TrueHeading + (sign * 90.0), entryOffsetNm);
        TrueHeading outboundOnEntry = rwy.TrueHeading + (sign * 45.0);
        (double lat, double lon) = GeoMath.ProjectPoint(entryLat, entryLon, outboundOnEntry, 4.0);
        TrueHeading heading = outboundOnEntry.ToReciprocal();
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = type,
            Position = new LatLon(lat, lon),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = rwy.ElevationFt + 1500,
            IndicatedAirspeed = iasKt,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KFAT",
                Destination = "KFAT",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(2500),
                CruiseSpeed = (int)iasKt,
            },
            Phases = new PhaseList { AssignedRunway = rwy, LandingClearance = ClearanceType.ClearedTouchAndGo },
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3802",
                ScenarioName = "yaat-3802",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
                ToweredAirports = ToweredAirports.FromIds(["FAT"]),
            },
        };
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>
    /// Ticks until <paramref name="count"/> downwinds have been flown, returning each one's downwind line and the flown offset from the
    /// runway centreline as it passes abeam the threshold, every circuit cleared for the touch-and-go.
    /// </summary>
    private List<Downwind> FlyDownwinds(SimulationEngine engine, AircraftState ac, RunwayInfo rwy, int count)
    {
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        var downwinds = new List<Downwind>();
        double? previousAlongNm = null;
        for (int t = 0; (t < GuardSeconds) && (downwinds.Count < count); t++)
        {
            ac.Phases!.LandingClearance = ClearanceType.ClearedTouchAndGo;
            engine.TickOneSecond();
            Phase? current = ac.Phases?.CurrentPhase;
            Assert.False(current is GoAroundPhase, $"went around at t+{t}s");
            if (current is not DownwindPhase downwind)
            {
                previousAlongNm = null;
                continue;
            }

            // Abeam the threshold: the along-track position on the runway heading passes zero flying the downwind.
            double alongNm = GeoMath.AlongTrackDistanceNm(ac.Position, threshold, rwy.TrueHeading);
            if ((previousAlongNm is > 0) && (alongNm <= 0))
            {
                double offsetNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, rwy.TrueHeading));
                PatternWaypoints line = downwind.Waypoints!;
                double builtNm = Math.Abs(
                    GeoMath.SignedCrossTrackDistanceNm(new LatLon(line.DownwindAbeamLat, line.DownwindAbeamLon), threshold, rwy.TrueHeading)
                );
                output.WriteLine(
                    $"downwind {downwinds.Count + 1} abeam the threshold at t+{t}s: {offsetNm:F2} nm off the centreline "
                        + $"(downwind line {builtNm:F2} nm)"
                );
                downwinds.Add(new Downwind(builtNm, offsetNm));
            }

            previousAlongNm = alongNm;
        }

        Assert.True(downwinds.Count == count, $"flew {downwinds.Count} of {count} downwinds, last phase {ac.Phases?.CurrentPhase?.Name}");
        return downwinds;
    }

    private static ParsedCommand Parse(string input)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(input);
        Assert.True(result.IsSuccess, result.Reason);
        return result.Value!;
    }
}
