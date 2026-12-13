using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// The 7110.65 §5-7-1.b.4 window a controller may not adjust an arrival's speed in: "inside the final approach fix on final or a
/// point 5 miles from the runway, whichever is closer to the runway". A runway whose published FAF is nearer than five miles opens
/// the window at the FAF, so a speed between the FAF and five miles is still the controller's to give; a runway whose FAF is
/// farther out opens it at five miles. Real navdata and the committed CIFP's FAF table, scoped into each test; no ground layout,
/// so the landing threshold is the pavement threshold.
/// </summary>
public class SpeedAdjustWindowTests(ITestOutputHelper output)
{
    /// <summary>Runways searched, in order, for one whose published FAF is nearer than five miles and one whose FAF is farther.</summary>
    private static readonly (string Airport, string Runway)[] Candidates =
    [
        ("KOAK", "28R"),
        ("KOAK", "28L"),
        ("KOAK", "30"),
        ("KOAK", "12"),
        ("KOAK", "10R"),
        ("KOAK", "10L"),
        ("KOAK", "33"),
        ("KOAK", "15"),
        ("KSFO", "28L"),
        ("KSFO", "28R"),
        ("KSFO", "19L"),
        ("KSFO", "19R"),
        ("KSFO", "01L"),
        ("KSFO", "01R"),
        ("KSFO", "10L"),
        ("KSFO", "10R"),
        ("KFAT", "29R"),
    ];

    /// <summary>A published FAF nearer the threshold than this (nm) leaves room for an arrival between it and five miles.</summary>
    private const double CloseFafBelowNm = 4.5;

    /// <summary>A published FAF farther than this (nm) leaves five miles the closer point, with room to stand either side of it.</summary>
    private const double FarFafAboveNm = 5.5;

    /// <summary>The speed (kt) asked of the arrival: inside a B738's envelope at the final's altitudes.</summary>
    private const int AskedSpeedKts = 170;

    private (RunwayInfo Runway, double FafNm) FirstRunway(Func<double, bool> fafMatches)
    {
        TestVnasData.EnsureInitialized();
        foreach ((string airport, string designator) in Candidates)
        {
            if (
                (NavigationDatabase.Instance.GetRunway(airport, designator) is { } runway)
                && (ApproachGateDatabase.GetFafDistanceNm(runway.AirportId, runway.Designator, 0.0) is { } fafNm)
                && fafMatches(fafNm)
            )
            {
                output.WriteLine($"{airport} {designator}: published FAF {fafNm:F2} nm");
                return (runway, fafNm);
            }
        }

        Assert.Fail("no candidate runway has a published FAF in the wanted range");
        return default;
    }

    private (RunwayInfo Runway, double FafNm) CloseFafRunway() => FirstRunway(fafNm => fafNm < CloseFafBelowNm);

    private (RunwayInfo Runway, double FafNm) FarFafRunway() => FirstRunway(fafNm => fafNm > FarFafAboveNm);

    /// <summary>A B738 cleared to land, on the runway's extended centerline <paramref name="fromThresholdNm"/> out, on the glidepath.</summary>
    private static AircraftState ArrivalOnFinal(RunwayInfo runway, double fromThresholdNm)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return new AircraftState
        {
            Callsign = "WIN1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), fromThresholdNm),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = GlideSlopeGeometry.AltitudeAtDistance(fromThresholdNm, runway.ElevationFt, AircraftCategory.Jet),
            IndicatedAirspeed = 190,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway, LandingClearance = ClearanceType.ClearedToLand },
        };
    }

    private static CommandResult AskSpeed(AircraftState aircraft) =>
        CommandDispatcher.Dispatch(new SpeedCommand(AskedSpeedKts), aircraft, TestDispatch.Context(new Random(0)));

    /// <summary>A final approach phase for <paramref name="aircraft"/>, started and ticked once, so it holds its per-tick distances.</summary>
    private static FinalApproachPhase TickedFinal(AircraftState aircraft, RunwayInfo runway)
    {
        var phase = new FinalApproachPhase { SkipInterceptCheck = true };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
        };
        phase.OnStart(ctx);
        phase.OnTick(ctx);
        return phase;
    }

    /// <summary>Between a FAF nearer than five miles and five miles out the arrival is outside the window: SPD is flown.</summary>
    [Fact]
    public void CloseFaf_BetweenTheFafAndFiveMiles_SpdIsAccepted()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();
        AircraftState aircraft = ArrivalOnFinal(runway, (fafNm + 5.0) / 2.0);

        CommandResult result = AskSpeed(aircraft);

        output.WriteLine(result.Message ?? "(no message)");
        Assert.True(result.Success, result.Message);
        Assert.Equal(AskedSpeedKts, aircraft.Targets.TargetSpeed);
    }

    /// <summary>Inside a FAF nearer than five miles the window has opened: SPD is refused, naming the final approach fix.</summary>
    [Fact]
    public void CloseFaf_InsideTheFaf_SpdIsRefusedAtTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();
        AircraftState aircraft = ArrivalOnFinal(runway, fafNm - 0.5);

        CommandResult result = AskSpeed(aircraft);

        Assert.False(result.Success);
        Assert.Equal("Cannot assign speed inside the final approach fix [7110.65 §5-7-1.b.4]", result.Message);
    }

    /// <summary>With the FAF beyond five miles, five miles is the closer point: refused inside it, accepted outside it.</summary>
    [Fact]
    public void FarFaf_FiveMilesStaysTheWindow()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, _) = FarFafRunway();

        CommandResult inside = AskSpeed(ArrivalOnFinal(runway, 4.5));
        Assert.False(inside.Success);
        Assert.Equal("Cannot assign speed inside 5nm final [7110.65 §5-7-1.b.4]", inside.Message);

        AircraftState outsideAircraft = ArrivalOnFinal(runway, 5.5);
        CommandResult outside = AskSpeed(outsideAircraft);
        Assert.True(outside.Success, outside.Message);
        Assert.Equal(AskedSpeedKts, outsideAircraft.Targets.TargetSpeed);
    }

    /// <summary>The final approach phase's own gate reads the same window: speed is allowed between a close FAF and five miles.</summary>
    [Fact]
    public void FinalApproachPhase_CloseFaf_AllowsSpeedBetweenTheFafAndFiveMiles()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();
        AircraftState between = ArrivalOnFinal(runway, (fafNm + 5.0) / 2.0);
        AircraftState inside = ArrivalOnFinal(runway, fafNm - 0.5);

        Assert.Equal(CommandAcceptance.Allowed, TickedFinal(between, runway).CanAcceptCommand(CanonicalCommandType.Speed));

        CommandAcceptance refused = TickedFinal(inside, runway).CanAcceptCommand(CanonicalCommandType.Speed);
        Assert.True(refused.IsRejected);
        Assert.Equal("unable, inside the final approach fix [7110.65 §5-7-1.b.4]", refused.Reason);
    }

    /// <summary>
    /// The window survives a snapshot round trip: a final restored between a close FAF and five miles still takes a speed. Five
    /// miles is the default and is not written, so a far-FAF final's snapshot carries no window at all.
    /// </summary>
    [Fact]
    public void FinalApproachPhase_SnapshotRoundTrip_KeepsTheSpeedGate()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();
        FinalApproachPhase phase = TickedFinal(ArrivalOnFinal(runway, (fafNm + 5.0) / 2.0), runway);
        Assert.Equal(fafNm, phase.SpeedGateNm, precision: 6);

        FinalApproachPhase restored = RoundTrip(phase, out string json);

        Assert.Contains("SpeedGateNm", json, StringComparison.Ordinal);
        Assert.Equal(phase.SpeedGateNm, restored.SpeedGateNm);
        Assert.Equal(CommandAcceptance.Allowed, restored.CanAcceptCommand(CanonicalCommandType.Speed));

        (RunwayInfo farRunway, _) = FarFafRunway();
        FinalApproachPhase far = TickedFinal(ArrivalOnFinal(farRunway, 4.5), farRunway);
        FinalApproachPhase farRestored = RoundTrip(far, out string farJson);

        Assert.DoesNotContain("SpeedGateNm", farJson, StringComparison.Ordinal);
        Assert.Equal(ApproachGateDatabase.InsideFafCeilingNm, farRestored.SpeedGateNm);
        Assert.True(farRestored.CanAcceptCommand(CanonicalCommandType.Speed).IsRejected);
    }

    /// <summary>
    /// The physics auto-cancel reads the same window: an SPD standing between a close FAF and five miles is still flown, and one
    /// standing inside the FAF is released.
    /// </summary>
    [Fact]
    public void CloseFaf_AnAssignedSpeed_SurvivesBetweenTheFafAndFiveMiles_AndIsReleasedInsideTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();

        AircraftState between = WithAssignedSpeed(ArrivalOnFinal(runway, (fafNm + 5.0) / 2.0));
        FlightPhysics.Update(between, 0.1);
        Assert.True(between.Targets.HasExplicitSpeedCommand, "the assignment was released outside the FAF");
        Assert.Equal(AskedSpeedKts, Assert.IsType<double>(between.Targets.TargetSpeed));

        AircraftState inside = WithAssignedSpeed(ArrivalOnFinal(runway, fafNm - 0.5));
        FlightPhysics.Update(inside, 0.1);
        Assert.False(inside.Targets.HasExplicitSpeedCommand);
        Assert.Null(inside.Targets.TargetSpeed);
    }

    /// <summary>A speed revert is allowed between a close FAF and five miles, and forbidden inside the FAF.</summary>
    [Fact]
    public void CloseFaf_SpeedRevertForbidden_OnlyInsideTheFaf()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();

        Assert.False(FlightCommandHandler.SpeedRevertForbidden(ArrivalOnFinal(runway, (fafNm + 5.0) / 2.0)));
        Assert.True(FlightCommandHandler.SpeedRevertForbidden(ArrivalOnFinal(runway, fafNm - 0.5)));
    }

    /// <summary>
    /// On KFAT ILS 29R, whose published FAF (STORI) is closer than five miles, the speed window opens at the FAF: a crossing
    /// speed at STORI given on the final outside it is unable, "speed control ends at the final approach fix" (7110.65
    /// 5-7-1.b.4), and the speed is not flown.
    /// </summary>
    [Fact]
    public void CloseFaf_ACrossingSpeedAtTheFaf_IsUnableAtTheFinalApproachFix()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        var h = FatFinalHarness.Build(alongNm: 14, offsetNm: 2, magneticHeading: 270, altitudeFt: 3000);
        Assert.True(h.Engine.SendCommand(FatFinalHarness.Callsign, "PTAC 270 030 I29RY").Success);
        h.TickUntil(a => a.Phases?.CurrentPhase is FinalApproachPhase, 600);
        AircraftState aircraft = h.Aircraft;
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.False(h.InsideFaf(aircraft), $"fixture: already inside the FAF at {h.DistanceToThresholdNm():F2} nm");
        Assert.Null(FlightCommandHandler.RefuseInsideFinalGate(aircraft));
        double? speedBefore = aircraft.Targets.TargetSpeed;
        double pathFt = Assert.IsType<double>(ApproachFinalCrossings.PathAltitudeAtFixFt(aircraft, "STORI", h.Layout));
        string crossing = ((int)Math.Floor(pathFt / 100)).ToString("D3", System.Globalization.CultureInfo.InvariantCulture);

        CommandResult result = h.Engine.SendCommand(FatFinalHarness.Callsign, $"DCT STORI, CFIX STORI A{crossing} 160");

        output.WriteLine(result.Message ?? "(no message)");
        Assert.True(result.Success, result.Message);
        Assert.Contains("speed control ends at the final approach fix", result.Message);
        Assert.Equal(speedBefore, aircraft.Targets.TargetSpeed);
    }

    /// <summary>
    /// A direct's crossing speed judged inside a close FAF is unable in the pilot's own reason, naming the final approach fix
    /// rather than five miles (7110.65 §5-7-1.b.4).
    /// </summary>
    [Fact]
    public void CloseFaf_ACrossingSpeedJudgedInsideTheFaf_IsUnableInsideTheFinalApproachFix()
    {
        using IDisposable gate = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        (RunwayInfo runway, double fafNm) = CloseFafRunway();
        AircraftState aircraft = ArrivalOnFinal(runway, fafNm - 0.5);
        CrossFixCommand cfix = Assert.IsType<CrossFixCommand>(CommandParser.Parse("CFIX STORI 030 160").Value);
        var crossing = new ApproachDirectCrossings.Crossing("STORI", DctKeepsApproachTestKit.Atc(CifpAltitudeRestrictionType.At, 3000), 160, cfix);

        ApproachDirectCrossings.Judged judged = ApproachDirectCrossings.Judge(aircraft, crossing, null, TestDispatch.Context(new Random(0)));

        ApproachDirectCrossings.Refusal refusal = Assert.IsType<ApproachDirectCrossings.Refusal>(judged.Unable);
        Assert.Contains("we're inside the final approach fix", refusal.Echo);
        Assert.Null(judged.Altitude);
    }

    /// <summary>The arrival flying an explicit ATC speed of <see cref="AskedSpeedKts"/>, still above it and slowing.</summary>
    private static AircraftState WithAssignedSpeed(AircraftState aircraft)
    {
        aircraft.IndicatedAirspeed = AskedSpeedKts + 30;
        aircraft.Targets.TargetSpeed = AskedSpeedKts;
        aircraft.Targets.HasExplicitSpeedCommand = true;
        return aircraft;
    }

    private static FinalApproachPhase RoundTrip(FinalApproachPhase phase, out string json)
    {
        json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
        FinalApproachPhaseDto dto = JsonSerializer.Deserialize<FinalApproachPhaseDto>(json, RecordingJsonOptions.Default)!;
        return FinalApproachPhase.FromSnapshot(dto);
    }
}
