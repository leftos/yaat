using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// Tests for exit-aware braking during landing rollout and exit angle/speed calculations.
/// Uses the real OAK ground layout:
/// - RWY 30 / twy W5 = high-speed exit (~30° shallow turn)
/// - RWY 28R / twy H = standard exit (~90° steep turn)
/// </summary>
public class LandingExitDecelTests
{
    public LandingExitDecelTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private const string TestDataDir = "TestData";

    private static AirportGroundLayout? LoadOakLayout()
    {
        string path = Path.Combine(TestDataDir, "oak.geojson");
        if (!File.Exists(path))
        {
            return null;
        }

        return GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(path),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );
    }

    private static RunwayInfo MakeRunway(string designator, double heading, double thresholdLat, double thresholdLon) =>
        TestRunwayFactory.Make(designator: designator, heading: heading, elevationFt: 9.0, thresholdLat: thresholdLat, thresholdLon: thresholdLon);

    private static AircraftState MakeLandedAircraft(double lat, double lon, double heading, double ias) =>
        MakeLandedAircraftOfType("B738", lat, lon, heading, ias);

    private static AircraftState MakeLandedAircraftOfType(string aircraftType, double lat, double lon, double heading, double ias)
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = aircraftType,
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(heading),
            Altitude = 9.0,
            IndicatedAirspeed = ias,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "TEST" },
            Phases = new PhaseList(),
        };
        return ac;
    }

    private static PhaseContext Ctx(AircraftState ac, RunwayInfo rwy, AirportGroundLayout? layout) =>
        CtxFor(ac, rwy, layout, AircraftCategory.Jet, 1.0);

    /// <summary>
    /// A phase context for <paramref name="ac"/> stepped every <paramref name="deltaSeconds"/>, at the field elevation navdata
    /// gives <paramref name="rwy"/>'s airport, or the runway's own elevation for a synthetic runway navdata does not know.
    /// </summary>
    private static PhaseContext CtxFor(
        AircraftState ac,
        RunwayInfo rwy,
        AirportGroundLayout? layout,
        AircraftCategory category,
        double deltaSeconds
    ) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = category,
            DeltaSeconds = deltaSeconds,
            Runway = rwy,
            FieldElevation = NavigationDatabase.Instance.GetAirportElevation(rwy.AirportId) ?? rwy.ElevationFt,
            GroundLayout = layout,
            Logger = NullLogger.Instance,
        };

    private static (int ticks, double finalSpeed) SimulateRollout(LandingPhase phase, PhaseContext ctx, int maxTicks = 500)
    {
        int ticks = 0;
        while (ticks < maxTicks)
        {
            // LandingPhase writes ControlTargets and delegates integration
            // to FlightPhysics. Call Update to match the real sim loop.
            FlightPhysics.Update(ctx.Aircraft, ctx.DeltaSeconds);
            bool done = phase.OnTick(ctx);
            ticks++;
            if (done)
            {
                break;
            }
        }

        return (ticks, ctx.Aircraft.IndicatedAirspeed);
    }

    // -- OAK 28R: touchdown at east end (37.724806, -122.204721), heading 280° --

    [Fact]
    public void OAK28R_NoPreference_CompletesAtReasonableSpeed()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        RunwayInfo rwy = MakeRunway("28R", 280.0, 37.724806, -122.204721);
        AircraftState ac = MakeLandedAircraft(37.724806, -122.204721, 280.0, ias: 130);
        ac.Phases!.AssignedRunway = rwy;
        PhaseContext ctx = Ctx(ac, rwy, layout);

        var phase = new LandingPhase();
        phase.OnStart(ctx);
        ac.IsOnGround = true;

        (int _, double finalSpeed) = SimulateRollout(phase, ctx);

        // With a ground layout, the pilot plans for the first reachable exit
        // even without an explicit preference. Final speed depends on the exit's
        // turn-off speed (15-30kts for jets).
        Assert.InRange(finalSpeed, 0, 41);
    }

    [Fact]
    public void NoGroundLayout_FallsBackToDefault()
    {
        RunwayInfo rwy = MakeRunway("28R", 280.0, 37.724806, -122.204721);
        AircraftState ac = MakeLandedAircraft(37.724806, -122.204721, 280.0, ias: 130);
        ac.Phases!.RequestedExit = new ExitPreference { Side = ExitSide.Left };

        PhaseContext ctx = Ctx(ac, rwy, layout: null);
        var phase = new LandingPhase();
        phase.OnStart(ctx);

        (int _, double finalSpeed) = SimulateRollout(phase, ctx);

        // No layout → no exit → completes at coast speed (40 kts for jets)
        Assert.InRange(finalSpeed, 38, 41);
    }

    [Fact]
    public void OAK28R_ExitFarAhead_MaintainsCoastSpeed()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        RunwayInfo rwy = MakeRunway("28R", 280.0, 37.724806, -122.204721);
        AircraftState ac = MakeLandedAircraft(37.724806, -122.204721, 280.0, ias: 60);
        ac.Phases!.RequestedExit = new ExitPreference { Taxiway = "H" };
        ac.Phases.AssignedRunway = rwy;

        PhaseContext ctx = Ctx(ac, rwy, layout);
        var phase = new LandingPhase();
        phase.OnStart(ctx);

        for (int i = 0; i < 5; i++)
        {
            phase.OnTick(ctx);
        }

        Assert.True(ctx.Aircraft.IndicatedAirspeed >= 39.0, $"Speed dropped to {ctx.Aircraft.IndicatedAirspeed:F1}, expected >= 39");
    }

    [Fact]
    public void OAK28R_ExitPreferenceChanged_ReResolvesExit()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        RunwayInfo rwy = MakeRunway("28R", 280.0, 37.724806, -122.204721);
        AircraftState ac = MakeLandedAircraft(37.724806, -122.204721, 280.0, ias: 80);
        ac.Phases!.AssignedRunway = rwy;

        PhaseContext ctx = Ctx(ac, rwy, layout);
        var phase = new LandingPhase();
        phase.OnStart(ctx);

        for (int i = 0; i < 3; i++)
        {
            FlightPhysics.Update(ac, ctx.DeltaSeconds);
            phase.OnTick(ctx);
        }

        double speedBefore = ac.IndicatedAirspeed;
        ac.Phases!.RequestedExit = new ExitPreference { Taxiway = "H" };
        FlightPhysics.Update(ac, ctx.DeltaSeconds);
        phase.OnTick(ctx);

        Assert.True(ac.IndicatedAirspeed < speedBefore);
    }

    /// <summary>
    /// <c>EXIT B</c> with B already behind resolves no B exit. With no exit taken the rollout runs the no-exit stop: there is no hold
    /// at the 40 kt coast speed, so the aircraft slows to the standard-exit speed (or stops at the no-exit stop point) without braking
    /// past firm or rolling past that stop point.
    /// </summary>
    [Fact]
    public void OAK28R_ExitBehind_SlowsToTheNoExitPlan()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        // Start past P — B is behind
        RunwayInfo rwy = MakeRunway("28R", 280.0, 37.724806, -122.204721);
        AircraftState ac = MakeLandedAircraft(37.729433, -122.219017, 280.0, ias: 80);
        ac.Phases!.RequestedExit = new ExitPreference { Taxiway = "B" };
        ac.Phases.AssignedRunway = rwy;

        PhaseContext ctx = Ctx(ac, rwy, layout);
        var phase = new LandingPhase();
        phase.OnStart(ctx);

        LatLon threshold = LandingThreshold.Resolve(rwy, layout);
        double stopPointFt = ForcedLandingProfile.LandingDistanceFt(rwy, layout) - NoExitRunwayEndMarginFt;
        double maxAlongFt = double.MinValue;
        double maxBrakingRate = 0;
        for (int tick = 0; tick < 500; tick++)
        {
            FlightPhysics.Update(ac, ctx.DeltaSeconds);
            bool done = phase.OnTick(ctx);
            Assert.True(phase.CandidateExit is null, $"tick {tick}: resolved {phase.CandidateExit?.TaxiwayName} with B behind");
            maxAlongFt = Math.Max(maxAlongFt, GeoMath.AlongTrackDistanceNm(ac.Position, threshold, rwy.TrueHeading) * GeoMath.FeetPerNm);
            maxBrakingRate = Math.Max(maxBrakingRate, ac.Targets.DesiredDecelRate ?? 0);
            if (done)
            {
                break;
            }
        }

        Assert.InRange(ac.IndicatedAirspeed, 0.0, CategoryPerformance.StandardExitSpeed(AircraftCategory.Jet) + 0.5);
        Assert.True(maxBrakingRate <= CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet) + 1e-9, $"braked at {maxBrakingRate:F2} kt/s");
        Assert.True(maxAlongFt <= stopPointFt + StopPointToleranceFt, $"rolled to {maxAlongFt:F0} ft, past the stop point {stopPointFt:F0} ft");
    }

    // -- ComputeExitAngle --

    [Fact]
    public void ComputeExitAngle_OAK30_W5_IsHighSpeed()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        List<GroundNode> hsNodes = layout.GetRunwayHoldShortNodes("30");
        GroundNode? w5Node = hsNodes.FirstOrDefault(n => n.Edges.Any(e => e.TaxiwayName == "W5"));
        if (w5Node is null)
        {
            return;
        }

        double? angle = layout.ComputeExitAngle(w5Node, "W5", new TrueHeading(310.0));
        Assert.NotNull(angle);
        Assert.InRange(angle.Value, 0, 45);
    }

    [Fact]
    public void ComputeExitAngle_NoMatchingTaxiway_ReturnsNull()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        if (layout is null)
        {
            return;
        }

        List<GroundNode> hsNodes = layout.GetRunwayHoldShortNodes("28R");
        if (hsNodes.Count == 0)
        {
            return;
        }

        Assert.Null(layout.ComputeExitAngle(hsNodes[0], "NONEXISTENT", new TrueHeading(280.0)));
    }

    // -- The committed-exit braking ceiling --

    /// <summary>The W5 high-speed exit on OAK 30: branch node, hold-short node, and turn-off speed. Null without W5.</summary>
    private static (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed)? Oak30W5(AirportGroundLayout layout, RunwayInfo runway) =>
        Oak30W5For(layout, runway, AircraftCategory.Jet);

    private static (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed)? Oak30W5For(
        AirportGroundLayout layout,
        RunwayInfo runway,
        AircraftCategory category
    )
    {
        GroundNode? holdShort = layout.GetRunwayHoldShortNodes("30").FirstOrDefault(n => n.Edges.Any(e => e.TaxiwayName == "W5"));
        if (holdShort is null)
        {
            return null;
        }

        IGroundEdge? w5 = holdShort.Edges.FirstOrDefault(e => e.TaxiwayName == "W5");
        if (w5 is null)
        {
            return null;
        }

        GroundNode? branch = w5.Nodes.FirstOrDefault(n => n.Id != holdShort.Id);
        if (branch is null)
        {
            return null;
        }

        double? angle = layout.ComputeExitAngle(holdShort, "W5", runway.TrueHeading);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(category, angle);
        return (branch, holdShort, turnOff);
    }

    /// <summary>
    /// One aircraft for <see cref="RestoredOak30Rollout"/>: its type designator, category and distance short of the branch,
    /// the rate its committed exit was selected at (null for none), and the deceleration its starting speed requires to
    /// make the exit's turn-off speed by the branch.
    /// </summary>
    private readonly record struct RestoredRolloutAircraft(
        string AircraftType,
        AircraftCategory Category,
        double DistToBranchNm,
        double? SelectionRate,
        double RequiredDecel
    );

    private static RestoredRolloutAircraft Jet738(double? selectionRate, double requiredDecel) =>
        new("B738", AircraftCategory.Jet, 0.12, selectionRate, requiredDecel);

    /// <summary>
    /// A <see cref="LandingPhase"/> restored mid-rollout on OAK 30 with W5 as its committed exit, at a fixed distance
    /// short of the branch and at the ground speed whose required deceleration is exactly
    /// <see cref="RestoredRolloutAircraft.RequiredDecel"/>. Restoring a hand-built snapshot is the only way to pin a
    /// candidate at an exact selection rate and start the aircraft faster than that rate assumed.
    /// </summary>
    private static (LandingPhase Phase, PhaseContext Ctx, AircraftState Aircraft) RestoredOak30Rollout(
        AirportGroundLayout layout,
        RunwayInfo runway,
        (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed) exit,
        RestoredRolloutAircraft type
    )
    {
        // required = (v² − turnOff²) / (7200 · distanceNm), so v is the speed that needs exactly RequiredDecel here.
        AircraftCategory category = type.Category;
        double groundSpeedKts = Math.Sqrt((exit.TurnOffSpeed * exit.TurnOffSpeed) + (type.RequiredDecel * 7200.0 * type.DistToBranchNm));
        LatLon position = GeoMath.ProjectPoint(exit.Branch.Position, runway.TrueHeading.ToReciprocal(), type.DistToBranchNm);

        var dto = new LandingPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 5.0,
            FieldElevation = runway.ElevationFt,
            RunwayHeadingDeg = runway.TrueHeading.Degrees,
            ThresholdLat = runway.ThresholdLatitude,
            ThresholdLon = runway.ThresholdLongitude,
            TouchedDown = true,
            CanGoAround = false,
            LahsoHoldShortDistNm = 0,
            HasLahso = false,
            StoppedForLahso = false,
            CurrentStateValue = (int)LandingPhase.State.Rollout,
            RunwayId = runway.Designator,
            FlareEntryAgl = CategoryPerformance.FlareAltitude(category),
            FlareFpm = CategoryPerformance.FlareDescentRate(category),
            Vref = CategoryPerformance.ApproachSpeed(category),
            Vtd = AircraftPerformance.TouchdownSpeed(type.AircraftType, category),
            CoastSpeed = CategoryPerformance.RolloutCoastSpeed(category),
            DefaultDecel = CategoryPerformance.RolloutDecelRate(category),
            TouchdownAgl = 2,
            CandidateExitHoldShortId = exit.HoldShort.Id,
            CandidateExitBranchPointId = exit.Branch.Id,
            CandidateExitTaxiway = "W5",
            CandidateExitTurnOffSpeed = exit.TurnOffSpeed,
            CandidateExitPathNodeIds = [exit.Branch.Id, exit.HoldShort.Id],
            CandidateExitSelectionDecelRate = type.SelectionRate,
        };

        var phase = LandingPhase.FromSnapshot(dto, layout);
        AircraftState aircraft = MakeLandedAircraftOfType(type.AircraftType, position.Lat, position.Lon, runway.TrueHeading.Degrees, groundSpeedKts);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Ground.Layout = layout;
        return (phase, CtxFor(aircraft, runway, layout, category, 1.0), aircraft);
    }

    /// <summary>
    /// A piston's committed-exit ceiling is its own firm rate (4.0 kt/s), not the jet's 5.0. An exit committed without a
    /// selection rate takes the firm cap — the cap the firm-braking fallback and an instructed exit also brake under — so a
    /// C172 whose exit needs 4.5 kt/s gives it up rather than brake past its firm rate.
    /// </summary>
    [Fact]
    public void PistonCommittedExitCeiling_IsThePistonFirmRate()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return;
        }

        (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed)? exit = Oak30W5For(layout, runway, AircraftCategory.Piston);
        if (exit is null)
        {
            return;
        }

        double firm = CategoryPerformance.FirmBrakingRate(AircraftCategory.Piston);
        (LandingPhase phase, PhaseContext ctx, AircraftState aircraft) = RestoredOak30Rollout(
            layout,
            runway,
            exit.Value,
            new RestoredRolloutAircraft("C172", AircraftCategory.Piston, 0.08, SelectionRate: null, RequiredDecel: firm + 0.5)
        );
        Assert.NotNull(phase.CandidateExit);

        bool complete = phase.OnTick(ctx);
        Assert.True(
            (ctx.Targets.TargetSpeed is not { } plannedSpeed) || (Math.Abs(plannedSpeed - exit.Value.TurnOffSpeed) >= 1.0),
            $"the first tick still plans W5's {exit.Value.TurnOffSpeed:F0} kt turn-off speed, which needs more than the firm rate"
        );

        for (int t = 1; (t < 600) && !complete; t++)
        {
            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
            complete = phase.OnTick(ctx);
        }

        Assert.True(complete, "the rollout should have ended");
        Assert.NotEqual("W5", phase.CandidateExit?.TaxiwayName);
    }

    /// <summary>
    /// The committed exit's braking ceiling is the rate that selected it plus
    /// <see cref="LandingPhase.CommittedExitDecelToleranceKtsPerSec"/> (capped by the firm rate). An aircraft braking less
    /// than the selection assumed — its required rate just above the selection rate, inside the tolerance — is still flown
    /// onto the committed exit rather than giving it up.
    /// </summary>
    [Fact]
    public void CommittedExitCeiling_AdmitsASmallBrakingLag_AndKeepsTheExit()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return;
        }

        (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed)? exit = Oak30W5(layout, runway);
        if (exit is null)
        {
            return;
        }

        double selectionRate = CategoryPerformance.ComfortableExitDecelRate(AircraftCategory.Jet);
        (LandingPhase phase, PhaseContext ctx, AircraftState aircraft) = RestoredOak30Rollout(
            layout,
            runway,
            exit.Value,
            Jet738(selectionRate, requiredDecel: selectionRate + 0.2)
        );
        Assert.NotNull(phase.CandidateExit);

        bool complete = phase.OnTick(ctx);

        double plannedRate = ctx.Targets.DesiredDecelRate ?? 0;
        Assert.True(
            plannedRate > selectionRate,
            $"the ceiling should admit a required rate {selectionRate + 0.2:F2} above the selection rate {selectionRate:F2}, planned {plannedRate:F2}"
        );
        Assert.True(
            plannedRate <= (selectionRate + LandingPhase.CommittedExitDecelToleranceKtsPerSec) + 0.01,
            $"the planned rate {plannedRate:F2} should not exceed the ceiling {selectionRate + LandingPhase.CommittedExitDecelToleranceKtsPerSec:F2}"
        );
        Assert.True(
            (ctx.Targets.TargetSpeed is { } speed) && (Math.Abs(speed - exit.Value.TurnOffSpeed) < 1.0),
            $"the plan should target W5's turn-off speed {exit.Value.TurnOffSpeed:F0} kt, was {ctx.Targets.TargetSpeed}"
        );

        for (int t = 1; (t < 600) && !complete; t++)
        {
            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
            complete = phase.OnTick(ctx);
        }

        Assert.True(complete, "the rollout should have handed off");
        Assert.Equal("W5", phase.CandidateExit?.TaxiwayName);
    }

    /// <summary>
    /// The control for <see cref="CommittedExitCeiling_AdmitsASmallBrakingLag_AndKeepsTheExit"/>: a lag past the tolerance
    /// is refused. The rollout holds the default rate at coast speed and gives the exit up rather than brake harder than
    /// the rate that selected it, so W5 is no longer the candidate once the aircraft reaches it.
    /// </summary>
    [Fact]
    public void CommittedExitCeiling_RefusesABrakingLagPastTheTolerance_AndGivesUpTheExit()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return;
        }

        (GroundNode Branch, GroundNode HoldShort, double TurnOffSpeed)? exit = Oak30W5(layout, runway);
        if (exit is null)
        {
            return;
        }

        double selectionRate = CategoryPerformance.ComfortableExitDecelRate(AircraftCategory.Jet);
        (LandingPhase phase, PhaseContext ctx, AircraftState aircraft) = RestoredOak30Rollout(
            layout,
            runway,
            exit.Value,
            Jet738(selectionRate, requiredDecel: selectionRate + 0.4)
        );
        Assert.NotNull(phase.CandidateExit);

        bool complete = phase.OnTick(ctx);

        double plannedRate = ctx.Targets.DesiredDecelRate ?? 0;
        Assert.True(
            plannedRate <= selectionRate + 1e-6,
            $"a required rate past the ceiling should not raise the plan above the selection rate {selectionRate:F2}, planned {plannedRate:F2}"
        );

        for (int t = 1; (t < 600) && !complete; t++)
        {
            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
            complete = phase.OnTick(ctx);
        }

        Assert.True(complete, "the rollout should still have ended");
        Assert.NotEqual("W5", phase.CandidateExit?.TaxiwayName);
    }

    // -- The exit turn brakes at the rate the rollout chose --

    /// <summary>
    /// An uninstructed DH8D on OAK 30 (QXE6184's W4 turn-off) brakes through the turn onto its exit at no more than the rate
    /// the rollout chose the exit with, not the 5.0 kt/s turboprop taxi rate: from the hand-off to <see cref="RunwayExitPhase"/>
    /// until the aircraft leaves the turn-off (<see cref="RunwayExitPhase.IsOnTurnOff"/>), neither the published braking rate
    /// nor the measured deceleration exceeds the selection rate.
    /// </summary>
    [Fact]
    public void UninstructedExitTurn_BrakesAtTheRolloutSelectionRate_NotTheTaxiRate()
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("OAK", "30", "DH8D", "QXE6184", 1.0);
        if (spawned is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState aircraft, RunwayInfo _) = spawned;
        double taxiRate = CategoryPerformance.TaxiDecelRate(AircraftCategory.Turboprop);

        double? selectionRate = null;
        string? exitTaxiway = null;
        double maxPublishedRate = 0;
        double maxMeasuredDecel = 0;
        int turnOffTicks = 0;
        double previousGs = aircraft.GroundSpeed;
        for (int t = 1; t <= 300; t++)
        {
            engine.TickOneSecond();
            double measured = previousGs - aircraft.GroundSpeed;
            previousGs = aircraft.GroundSpeed;

            if (aircraft.Phases?.CurrentPhase is LandingPhase { CandidateExit: { } candidate })
            {
                selectionRate = candidate.SelectionDecelRate;
                exitTaxiway = candidate.TaxiwayName;
                continue;
            }

            if (aircraft.Phases?.CurrentPhase is not RunwayExitPhase { IsOnTurnOff: true })
            {
                if (turnOffTicks > 0)
                {
                    break;
                }

                continue;
            }

            turnOffTicks++;
            maxPublishedRate = Math.Max(maxPublishedRate, aircraft.Targets.DesiredDecelRate ?? taxiRate);
            maxMeasuredDecel = Math.Max(maxMeasuredDecel, measured);
        }

        Assert.NotNull(selectionRate);
        Assert.Equal("W4", exitTaxiway);
        Assert.True(turnOffTicks > 0, "the arrival never flew a turn-off");
        Assert.True(
            maxPublishedRate <= selectionRate.Value + 1e-6,
            $"the turn onto {exitTaxiway} braked at up to {maxPublishedRate:F2} kt/s, above its {selectionRate:F2} kt/s selection rate"
        );
        Assert.True(
            maxMeasuredDecel <= selectionRate.Value + 0.05,
            $"the turn onto {exitTaxiway} decelerated at up to {maxMeasuredDecel:F2} kt/s, above its {selectionRate:F2} kt/s selection rate"
        );
    }

    /// <summary>
    /// A C172 told to exit at OAK 28R H: past the approach leg it never brakes above its 2.0 kt/s taxi rate, and it stops past
    /// the bar no more than 10 ft beyond half its length — the route-end stop is planned at the taxi rate whatever rate the
    /// turn-off flew.
    /// </summary>
    [Fact]
    public void C172InstructedExit_BrakesAtTheTaxiRatePastTheApproachLeg_AndStopsJustPastTheBar()
    {
        const string ExitTaxiway = "H";
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("OAK", "28R", "C172", "N172SE", 1.0);
        if (spawned is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState aircraft, RunwayInfo _) = spawned;
        CommandResult exitResult = engine.SendCommand(aircraft.Callsign, $"EXIT {ExitTaxiway}");
        Assert.True(exitResult.Success, $"EXIT {ExitTaxiway} failed: {exitResult.Message}");

        double taxiRate = CategoryPerformance.TaxiDecelRate(AircraftCategory.Piston);

        ResolvedExitInfo? committed = null;
        double maxRateAfterApproachLeg = 0;
        double maxMeasuredAfterApproachLeg = 0;
        int ticksAfterApproachLeg = 0;
        int measuredSeconds = 0;
        double previousGs = aircraft.GroundSpeed;
        bool pastApproachLeg = false;
        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            double gs = aircraft.GroundSpeed;
            double delta = gs - previousGs;
            previousGs = gs;
            bool startedPastApproachLeg = pastApproachLeg;
            pastApproachLeg = false;

            if (aircraft.Phases?.CurrentPhase is LandingPhase { CandidateExit: { } candidate })
            {
                committed = candidate;
                continue;
            }

            if (aircraft.Phases?.CurrentPhase is not RunwayExitPhase { IsOnCenterline: false } exit)
            {
                if (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase)
                {
                    break;
                }

                continue;
            }

            if (!exit.IsOnApproachLeg)
            {
                ticksAfterApproachLeg++;
                maxRateAfterApproachLeg = Math.Max(maxRateAfterApproachLeg, aircraft.Targets.DesiredDecelRate ?? taxiRate);

                // A second that spans the approach-leg-to-turn switch mixes the two rates: it is bounded by the approach leg's
                // rate, and only a whole second past the switch is held to the taxi rate.
                if (startedPastApproachLeg)
                {
                    maxMeasuredAfterApproachLeg = Math.Max(maxMeasuredAfterApproachLeg, -delta);
                    measuredSeconds++;
                }
                else
                {
                    double approachLegRate = exit.TurnOffDecelRate ?? taxiRate;
                    Assert.True(
                        -delta <= approachLegRate + 0.05,
                        $"the second spanning the switch decelerated at {-delta:F2} kt/s, above the approach leg's {approachLegRate:F2} kt/s"
                    );
                }

                pastApproachLeg = true;
            }
        }

        Assert.NotNull(committed);
        Assert.Equal(ExitTaxiway, committed.TaxiwayName);
        Assert.True(ticksAfterApproachLeg > 0, "the C172 never left the approach leg of its exit route");
        Assert.True(measuredSeconds > 0, "no whole second past the approach leg was measured");

        double pastBarFt = GeoMath.DistanceNm(aircraft.Position, committed.HoldShortNode.Position) * GeoMath.FeetPerNm;

        Assert.True(aircraft.GroundSpeed < 1.0, $"the C172 should have stopped at the bar, gs={aircraft.GroundSpeed:F1}");
        AssertStopsAtTheTailClearPoint("C172", pastBarFt);
        Assert.True(maxRateAfterApproachLeg <= taxiRate + 1e-6, $"braked at up to {maxRateAfterApproachLeg:F2} kt/s past the approach leg");
        Assert.True(
            maxMeasuredAfterApproachLeg <= taxiRate + 0.05,
            $"decelerated at up to {maxMeasuredAfterApproachLeg:F2} kt/s past the approach leg"
        );
    }

    /// <summary>
    /// A standard exit's turn-entry lead is the first corner's tangent length R·tan(Δ/2) at the category's main-gear turn radius:
    /// a piston at 74° 11.3 ft, a jet at 90° 25 ft, and an angle past 120° (an exit doubling back) measured as 120°.
    /// </summary>
    [Theory]
    [InlineData(AircraftCategory.Piston, 74.0, 11.3)]
    [InlineData(AircraftCategory.Jet, 90.0, 25.0)]
    [InlineData(AircraftCategory.Piston, 120.0, 25.98)]
    [InlineData(AircraftCategory.Piston, 170.0, 25.98)]
    public void TurnEntryLead_IsTheFirstCornerTangent_CappedAt120Degrees(AircraftCategory category, double exitAngleDeg, double expectedFt)
    {
        double turnOffSpeed = CategoryPerformance.ExitTurnOffSpeed(category, exitAngleDeg);
        double leadFt = RolloutBraking.TurnEntryLeadNm(category, turnOffSpeed, exitAngleDeg) * GeoMath.FeetPerNm;
        Assert.InRange(leadFt, expectedFt - 0.1, expectedFt + 0.1);
    }

    /// <summary>A high-speed exit's turn-off is judged at its branch point: no turn-entry lead.</summary>
    [Fact]
    public void TurnEntryLead_HighSpeedExit_IsZero()
    {
        double turnOffSpeed = CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, 30.0);
        Assert.Equal(0.0, RolloutBraking.TurnEntryLeadNm(AircraftCategory.Jet, turnOffSpeed, 30.0));
    }

    /// <summary>
    /// The rate a standard exit's hand-off is judged at is the rate the runway exit will brake at: the max-effort rate under
    /// <c>EXP</c> whatever the selection rate, else the selection rate capped at max effort, else the taxi rate.
    /// </summary>
    [Fact]
    public void HandOffDecelRate_UnderExpedite_IsTheMaxEffortRate()
    {
        const AircraftCategory Piston = AircraftCategory.Piston;
        double maxEffort = CategoryPerformance.ExpediteExitDecelRate(Piston);
        Assert.Equal(maxEffort, LandingPhase.HandOffDecelRate(Piston, true, 2.5));
        Assert.Equal(maxEffort, LandingPhase.HandOffDecelRate(Piston, true, null));
        Assert.Equal(2.5, LandingPhase.HandOffDecelRate(Piston, false, 2.5));
        Assert.Equal(maxEffort, LandingPhase.HandOffDecelRate(Piston, false, maxEffort + 1.0));
        Assert.Equal(CategoryPerformance.TaxiDecelRate(Piston), LandingPhase.HandOffDecelRate(Piston, false, null));
    }

    // -- The stop past the bar on a two-node exit --

    /// <summary>
    /// One run of <see cref="RunB738OnMke25LA5Exit"/>: the layout and runway it ran on, the exit's bar, the rate the turn-off
    /// flew at, the exit as flown, the sub-ticked taxi-rate stopping curve to the tail-clear point from where it started, and —
    /// when the run expedited — the aircraft and exit-phase snapshots taken just after the <c>EXP</c>.
    /// </summary>
    private sealed record TwoNodeExitRun(
        AirportGroundLayout Layout,
        RunwayInfo Runway,
        GroundNode HoldShort,
        double TurnOffRate,
        ExitSubTickFlight Flight,
        double StartStopCurveKts,
        (AircraftSnapshotDto Aircraft, RunwayExitPhaseDto Exit)? SnapshotAfterExpedite
    );

    /// <summary>
    /// One exit flown by <see cref="FlyExitOnSubTicks"/>: the target speed its first sub-tick planned, where the aircraft
    /// stopped, the most the phase published and the most the aircraft measurably decelerated (kt/s) while the exit ran, and
    /// its ground speed going into the sub-tick that completed the exit.
    /// </summary>
    private sealed record ExitSubTickFlight(double FirstTargetKts, LatLon StopPosition, double MaxPublished, double MaxMeasured, double ArrivalKts);

    /// <summary>A real exit to restore a <see cref="RunwayExitPhase"/> on: its layout, runway, taxiway and path (branch first, bar last).</summary>
    private sealed record ExitStaging(AirportGroundLayout Layout, RunwayInfo Runway, string Taxiway, List<GroundNode> Path);

    /// <summary>
    /// MKE's 25L exit on taxiway A5 that is a two-node path: the branch on the runway centreline joined by an A5 edge straight to
    /// the 25L bar <see cref="AirportGroundLayout.FindAdjacentHoldShort"/> finds from it. Fails when the layout no longer has one.
    /// </summary>
    private static (GroundNode Branch, GroundNode HoldShort) Mke25LA5(AirportGroundLayout layout, RunwayInfo runway)
    {
        (GroundNode Branch, GroundNode HoldShort)? exit = layout
            .GetRunwayHoldShortNodes("25L")
            .SelectMany(bar =>
                bar.Edges.Where(edge => edge.MatchesTaxiway("A5"))
                    .Select(edge => edge.Nodes.FirstOrDefault(n => n.Id != bar.Id))
                    .OfType<GroundNode>()
                    .Where(branch => branch.Edges.Any(edge => edge.IsRunwayCenterline))
                    .Select(branch => (Branch: branch, HoldShort: bar))
            )
            .Where(candidate =>
                (layout.FindAdjacentHoldShort(candidate.Branch, "25L", runway.TrueHeading, null) is { } found)
                && (found.Node.Id == candidate.HoldShort.Id)
                && (found.Path.Count == 2)
            )
            .Select(candidate => ((GroundNode Branch, GroundNode HoldShort)?)candidate)
            .FirstOrDefault();
        Assert.NotNull(exit);
        return exit.Value;
    }

    /// <summary>
    /// The first exit onto <paramref name="taxiway"/> that <see cref="AirportGroundLayout.FindAdjacentHoldShort"/> finds from a
    /// centreline node of <paramref name="runway"/> and whose path <paramref name="accept"/> takes. Fails when there is none.
    /// </summary>
    private static ExitStaging StageExit(AirportGroundLayout layout, RunwayInfo runway, string taxiway, Func<ExitStaging, bool> accept)
    {
        ExitStaging? exit = layout
            .Nodes.Values.Where(node => node.Edges.Any(edge => edge.MatchesRunway(runway.Designator)))
            .Select(node => layout.FindAdjacentHoldShort(node, runway.Designator, runway.TrueHeading, null))
            .Select(found => ((found is { } f) && (f.Taxiway == taxiway)) ? new ExitStaging(layout, runway, taxiway, f.Path) : null)
            .OfType<ExitStaging>()
            .FirstOrDefault(accept);
        Assert.NotNull(exit);
        return exit;
    }

    /// <summary>
    /// The OAK 28R H exit the C172 of
    /// <see cref="C172InstructedExit_BrakesAtTheTaxiRatePastTheApproachLeg_AndStopsJustPastTheBar"/> flies, taken from the same
    /// spawn, <c>EXIT H</c> and rollout that test flies: the committed exit's own hold-short node and path.
    /// </summary>
    private static ExitStaging FlyC172Exit(AirportGroundLayout layout, RunwayInfo runway)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("OAK", "28R", "C172", "N172SE", 1.0);
        if (spawned is not { } instance)
        {
            throw new InvalidOperationException("the C172 exit's OAK 28R short-final spawn is unavailable");
        }

        (SimulationEngine engine, AircraftState aircraft, RunwayInfo _) = instance;
        CommandResult exitResult = engine.SendCommand(aircraft.Callsign, "EXIT H");
        Assert.True(exitResult.Success, $"EXIT H failed: {exitResult.Message}");

        ResolvedExitInfo? committed = null;
        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            if (aircraft.Phases?.CurrentPhase is LandingPhase { CandidateExit: { } candidate })
            {
                committed = candidate;
                continue;
            }

            if (aircraft.Phases?.CurrentPhase is RunwayExitPhase)
            {
                break;
            }
        }

        ResolvedExitInfo flown = Assert.IsType<ResolvedExitInfo>(committed);
        return new ExitStaging(layout, runway, flown.TaxiwayName, flown.Path);
    }

    /// <summary>The edge of <paramref name="exit"/>'s path from its branch to the node after it.</summary>
    private static IGroundEdge FirstExitEdge(ExitStaging exit)
    {
        IGroundEdge? edge = exit.Path[0].Edges.FirstOrDefault(e => e.Nodes.Any(n => n.Id == exit.Path[1].Id));
        Assert.NotNull(edge);
        return edge;
    }

    /// <summary>
    /// A <see cref="RunwayExitPhase"/> restored on <paramref name="exit"/>, committed at <paramref name="turnOffRate"/> and
    /// resuming on the first exit edge, past the branch.
    /// </summary>
    private static RunwayExitPhase RestoreExitPhase(ExitStaging exit, AircraftCategory category, double turnOffRate) =>
        RunwayExitPhase.FromSnapshot(
            new RunwayExitPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 4.0,
                ReachedExitNode = true,
                ExitNodeId = exit.Path[^1].Id,
                ExitTaxiway = exit.Taxiway,
                RunwayId = exit.Runway.Designator,
                ExitSpeed = CategoryPerformance.RolloutCoastSpeed(category),
                TimeSinceLastLog = 0.0,
                RunwayHeadingDeg = exit.Runway.TrueHeading.Degrees,
                ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
                TurnStarted = true,
                TurnOffDecelRate = turnOffRate,
                ExitWaypointIndex = 1,
                ExitWaypointNodeIds = [.. exit.Path.Select(n => n.Id)],
            },
            exit.Layout
        );

    /// <summary>
    /// The speed (kts) from which braking at <paramref name="rateKtsPerSec"/> on the engine's physics sub-ticks comes to rest
    /// <paramref name="distNm"/> ahead: v = (−a·dt + √(a²dt² + 8ad)) / 2, the curve <see cref="GroundNavigator.PlansStopsOnSubTicks"/>
    /// plans a stop on.
    /// </summary>
    private static double SubTickStopCurveKts(double rateKtsPerSec, double distNm)
    {
        const double SubTickSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;
        double distKtSec = distNm * 3600.0;
        double aDt = rateKtsPerSec * SubTickSeconds;
        return (-aDt + Math.Sqrt((aDt * aDt) + (8.0 * rateKtsPerSec * distKtSec))) / 2.0;
    }

    /// <summary>
    /// A B738 restored into <see cref="RunwayExitPhase"/> on the first exit edge of MKE 25L A5, a quarter of the way from the
    /// branch to the bar on the two-node path (branch, bar), committed at its comfortable exit rate (a turn-off rate), and flown
    /// on physics sub-ticks until the exit completes. It starts at the speed from which the taxi rate on sub-ticks stops it at
    /// the tail-clear point past the bar (capped at the taxi speed), so only a stop planned from the first exit edge on makes
    /// that point. With <paramref name="expedite"/>, a bare <c>EXP</c> (<see cref="AircraftGroundOps.IsExpeditingExit"/>) goes in
    /// after the first sub-tick — mid-way through the edge, whose speed plan was built for the non-expedited turn-off.
    /// </summary>
    private static TwoNodeExitRun RunB738OnMke25LA5Exit(bool expedite)
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("MKE");
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("MKE", "25L");
        Assert.NotNull(layout);
        Assert.NotNull(runway);
        (GroundNode branch, GroundNode bar) = Mke25LA5(layout, runway);

        double turnOffRate = CategoryPerformance.ComfortableExitDecelRate(AircraftCategory.Jet);
        RunwayExitPhase phase = RestoreExitPhase(new ExitStaging(layout, runway, "A5", [branch, bar]), AircraftCategory.Jet, turnOffRate);

        double edgeNm = GeoMath.DistanceNm(branch.Position, bar.Position);
        double bearing = GeoMath.BearingTo(branch.Position, bar.Position);
        LatLon start = GeoMath.ProjectPoint(branch.Position, new TrueHeading(bearing), 0.25 * edgeNm);
        double tailClearFt = RunwayTailClearance.PastBarFt(AircraftLength.ResolveFt("B738"));
        double toTailClearNm = (0.75 * edgeNm) + (tailClearFt / GeoMath.FeetPerNm);
        double stopCurveKts = SubTickStopCurveKts(CategoryPerformance.TaxiDecelRate(AircraftCategory.Jet), toTailClearNm);
        double startKts = Math.Min(stopCurveKts, CategoryPerformance.TaxiSpeed(AircraftCategory.Jet));
        AircraftState aircraft = MakeLandedAircraftOfType("B738", start.Lat, start.Lon, bearing, startKts);
        aircraft.Ground.Layout = layout;
        PhaseContext ctx = CtxFor(aircraft, runway, layout, AircraftCategory.Jet, 1.0 / SimulationEngine.PhysicsSubTickRate);

        (AircraftSnapshotDto, RunwayExitPhaseDto)? snapshot = null;
        ExitSubTickFlight flight = FlyExitOnSubTicks(
            phase,
            ctx,
            exitPhase =>
            {
                if (expedite && (snapshot is null))
                {
                    aircraft.Ground.IsExpeditingExit = true;
                    snapshot = (aircraft.ToSnapshot(), Assert.IsType<RunwayExitPhaseDto>(exitPhase.ToSnapshot()));
                }
            }
        );

        return new TwoNodeExitRun(layout, runway, bar, turnOffRate, flight, stopCurveKts, snapshot);
    }

    /// <summary>
    /// <paramref name="aircraftType"/> restored into <see cref="RunwayExitPhase"/> at the start of <paramref name="exit"/>'s first
    /// exit edge, committed at its comfortable exit rate, and flown on physics sub-ticks until the exit completes. On an arc
    /// it starts at the arc's start node on the runway heading at the arc's entry cornering speed (capped at the taxi speed);
    /// on a straight, a quarter of the way along it on its bearing at the taxi speed.
    /// </summary>
    private static ExitSubTickFlight FlyFromExitStart(ExitStaging exit, string aircraftType, AircraftCategory category)
    {
        GroundNode branch = exit.Path[0];
        GroundNode next = exit.Path[1];
        double taxiKts = CategoryPerformance.TaxiSpeed(category);
        LatLon start;
        double heading;
        double startKts;
        if (FirstExitEdge(exit) is GroundArc arc)
        {
            IReadOnlyList<GroundArc.SpeedSample> profile = arc.SpeedProfile(category);
            GroundArc.SpeedSample entry = (arc.Nodes[0].Id == branch.Id) ? profile[0] : profile[^1];
            start = branch.Position;
            heading = exit.Runway.TrueHeading.Degrees;
            startKts = Math.Min(taxiKts, entry.SpeedKts);
        }
        else
        {
            heading = GeoMath.BearingTo(branch.Position, next.Position);
            start = GeoMath.ProjectPoint(branch.Position, new TrueHeading(heading), 0.25 * GeoMath.DistanceNm(branch.Position, next.Position));
            startKts = taxiKts;
        }

        RunwayExitPhase phase = RestoreExitPhase(exit, category, CategoryPerformance.ComfortableExitDecelRate(category));
        AircraftState aircraft = MakeLandedAircraftOfType(aircraftType, start.Lat, start.Lon, heading, startKts);
        aircraft.Ground.Layout = exit.Layout;
        PhaseContext ctx = CtxFor(aircraft, exit.Runway, exit.Layout, category, 1.0 / SimulationEngine.PhysicsSubTickRate);
        return FlyExitOnSubTicks(phase, ctx, _ => { });
    }

    /// <summary>
    /// Steps <paramref name="phase"/> on <paramref name="ctx"/>'s sub-ticks (the phase, then physics) for up to 1,200 sub-ticks
    /// until the exit completes, calling <paramref name="afterSubTick"/> after every sub-tick that leaves it running. The
    /// completing sub-tick is left out of the braking figures: <c>RunwayExitPhase.CompleteExit</c> zeroes whatever speed is
    /// left, which <see cref="ExitSubTickFlight.ArrivalKts"/> reports.
    /// </summary>
    private static ExitSubTickFlight FlyExitOnSubTicks(RunwayExitPhase phase, PhaseContext ctx, Action<RunwayExitPhase> afterSubTick)
    {
        double taxiRate = CategoryPerformance.TaxiDecelRate(ctx.Category);
        double maxPublished = 0;
        double maxMeasured = 0;
        double firstTargetKts = double.NaN;
        for (int subTick = 1; subTick <= 1200; subTick++)
        {
            double previousGs = ctx.Aircraft.GroundSpeed;
            bool complete = phase.OnTick(ctx);
            if (subTick == 1)
            {
                firstTargetKts = ctx.Targets.TargetSpeed ?? double.PositiveInfinity;
            }

            if (complete)
            {
                return new ExitSubTickFlight(firstTargetKts, ctx.Aircraft.Position, maxPublished, maxMeasured, previousGs);
            }

            maxPublished = Math.Max(maxPublished, ctx.Targets.DesiredDecelRate ?? taxiRate);
            FlightPhysics.Update(ctx.Aircraft, ctx.DeltaSeconds);
            maxMeasured = Math.Max(maxMeasured, (previousGs - ctx.Aircraft.GroundSpeed) / ctx.DeltaSeconds);
            afterSubTick(phase);
        }

        throw new InvalidOperationException("the exit never completed in 1,200 sub-ticks");
    }

    private static double PastBarFt(LatLon stop, GroundNode bar) => GeoMath.DistanceNm(stop, bar.Position) * GeoMath.FeetPerNm;

    /// <summary>
    /// Asserts a stop <paramref name="pastBarFt"/> past the bar is at the tail-clear point of <paramref name="aircraftType"/>:
    /// the tail on or past the marking (at least half the length past the bar, no tolerance short of it), and no more than
    /// <see cref="RunwayTailClearance.MarginFt"/> plus 0.5 ft beyond that.
    /// </summary>
    private static void AssertStopsAtTheTailClearPoint(string aircraftType, double pastBarFt)
    {
        double halfLengthFt = AircraftLength.ResolveFt(aircraftType) / 2.0;
        double maxFt = halfLengthFt + RunwayTailClearance.MarginFt + 0.5;
        Assert.True(pastBarFt <= maxFt, $"stopped {pastBarFt:F1} ft past the bar, more than {maxFt:F1} ft");
        Assert.True(pastBarFt >= halfLengthFt, $"stopped {pastBarFt:F1} ft past the bar, the tail short of the marking ({halfLengthFt:F1} ft)");
    }

    /// <summary>
    /// Asserts <paramref name="arrivalKts"/>, the speed going into the sub-tick that completes the exit, is no more than two
    /// sub-ticks of braking at <paramref name="rateKtsPerSec"/>: on the sub-ticked stop curve the aircraft rides to the end, and
    /// where the last sub-tick falls leaves at most that.
    /// </summary>
    private static void AssertArrivesAtRest(double arrivalKts, double rateKtsPerSec)
    {
        double arrivalLimit = 2.0 * rateKtsPerSec / SimulationEngine.PhysicsSubTickRate;
        Assert.True(arrivalKts <= arrivalLimit, $"reached the stop at {arrivalKts:F2} kt, more than two sub-ticks of braking ({arrivalLimit:F2} kt)");
    }

    /// <summary>
    /// On a two-node exit (branch, bar) the route-end stop past the bar is planned from the turn-off on, whatever rate the
    /// turn-off flies at: a B738 committed to MKE 25L A5 at its comfortable exit rate plans its first sub-tick on the first exit
    /// edge no faster than the sub-ticked taxi-rate stopping curve to the tail-clear point, stops there with its tail past the
    /// marking, never brakes harder than the larger of its turn-off rate and its taxi (stop) rate on the way, and reaches the
    /// stop at no more than two sub-ticks of braking.
    /// </summary>
    [Fact]
    public void TwoNodeExit_WithATurnOffRate_StopsAtTheTailClearPoint_NoHarderThanTheTurnOffOrStopRate()
    {
        TwoNodeExitRun run = RunB738OnMke25LA5Exit(expedite: false);

        double limit = Math.Max(run.TurnOffRate, CategoryPerformance.TaxiDecelRate(AircraftCategory.Jet));
        Assert.True(
            run.Flight.FirstTargetKts <= run.StartStopCurveKts + 0.5,
            $"first exit-edge target {run.Flight.FirstTargetKts:F1} kt, above the {run.StartStopCurveKts:F1} kt sub-ticked stop curve"
        );
        AssertStopsAtTheTailClearPoint("B738", PastBarFt(run.Flight.StopPosition, run.HoldShort));
        Assert.True(
            run.Flight.MaxPublished <= limit + 1e-6,
            $"braked at up to {run.Flight.MaxPublished:F2} kt/s on the exit route, limit {limit:F2}"
        );
        Assert.True(
            run.Flight.MaxMeasured <= limit + 0.05,
            $"decelerated at up to {run.Flight.MaxMeasured:F2} kt/s on the exit route, limit {limit:F2}"
        );
        AssertArrivesAtRest(run.Flight.ArrivalKts, CategoryPerformance.TaxiDecelRate(AircraftCategory.Jet));
    }

    /// <summary>
    /// A bare <c>EXP</c> issued mid-way through the first exit edge of MKE 25L A5, a two-node exit whose speed plan was built for
    /// the non-expedited turn-off, still stops at the tail-clear point past the bar, braking no harder than the expedite rate and
    /// reaching the stop at no more than two sub-ticks of it; and the aircraft restored from snapshots taken just after the
    /// <c>EXP</c> stops where the live run did.
    /// </summary>
    [Fact]
    public void TwoNodeExit_ExpeditedMidTurnOff_StillStopsAtTheTailClearPoint_AndARestoreStopsThereToo()
    {
        TwoNodeExitRun run = RunB738OnMke25LA5Exit(expedite: true);

        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        AssertStopsAtTheTailClearPoint("B738", PastBarFt(run.Flight.StopPosition, run.HoldShort));
        Assert.True(
            run.Flight.MaxMeasured <= expediteRate + 0.05,
            $"decelerated at up to {run.Flight.MaxMeasured:F2} kt/s on the exit route, limit {expediteRate:F2}"
        );
        AssertArrivesAtRest(run.Flight.ArrivalKts, expediteRate);

        Assert.NotNull(run.SnapshotAfterExpedite);
        (AircraftSnapshotDto aircraftDto, RunwayExitPhaseDto exitDto) = run.SnapshotAfterExpedite.Value;
        var restored = AircraftState.FromSnapshot(aircraftDto, run.Layout);
        restored.Ground.Layout = run.Layout;
        ExitSubTickFlight restoredFlight = FlyExitOnSubTicks(
            RunwayExitPhase.FromSnapshot(exitDto, run.Layout),
            CtxFor(restored, run.Runway, run.Layout, AircraftCategory.Jet, 1.0 / SimulationEngine.PhysicsSubTickRate),
            _ => { }
        );

        double driftFt = GeoMath.DistanceNm(restoredFlight.StopPosition, run.Flight.StopPosition) * GeoMath.FeetPerNm;
        Assert.True(driftFt <= 1.0, $"the restored run stopped {driftFt:F2} ft from the live run's stop");
    }

    /// <summary>
    /// A multi-segment exit that turns off on an arc: a B738 restored at the start of ATL 9R N10's turn-off arc and flown on
    /// physics sub-ticks through the arc and the straights after it reaches the tail-clear point past the bar at no more than
    /// two sub-ticks of taxi-rate braking, and stops there with its tail past the marking.
    /// </summary>
    [Fact]
    public void ArcExit_OnSubTicks_ArrivesAtRestAtTheTailClearPoint()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("ATL");
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("ATL", "9R");
        Assert.NotNull(layout);
        Assert.NotNull(runway);
        ExitStaging exit = StageExit(layout, runway, "N10", staging => (staging.Path.Count > 2) && (FirstExitEdge(staging) is GroundArc));

        ExitSubTickFlight flight = FlyFromExitStart(exit, "B738", AircraftCategory.Jet);

        AssertArrivesAtRest(flight.ArrivalKts, CategoryPerformance.TaxiDecelRate(AircraftCategory.Jet));
        AssertStopsAtTheTailClearPoint("B738", PastBarFt(flight.StopPosition, exit.Path[^1]));
    }

    /// <summary>
    /// A piston exit on sub-ticks: a C172 restored on the first exit edge of the OAK 28R H exit
    /// <see cref="C172InstructedExit_BrakesAtTheTaxiRatePastTheApproachLeg_AndStopsJustPastTheBar"/> flies — staged on that
    /// landing's own hold-short node — reaches the tail-clear point past the bar at no more than two sub-ticks of its 2.0 kt/s
    /// taxi brake rate, and stops there with its tail past the marking.
    /// </summary>
    [Fact]
    public void PistonExit_OnSubTicks_ArrivesAtRestAtTheTailClearPoint()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("OAK", "28R");
        Assert.NotNull(layout);
        Assert.NotNull(runway);
        ExitStaging exit = FlyC172Exit(layout, runway);
        Assert.Equal("H", exit.Taxiway);

        ExitSubTickFlight flight = FlyFromExitStart(exit, "C172", AircraftCategory.Piston);

        AssertArrivesAtRest(flight.ArrivalKts, CategoryPerformance.TaxiDecelRate(AircraftCategory.Piston));
        AssertStopsAtTheTailClearPoint("C172", PastBarFt(flight.StopPosition, exit.Path[^1]));
    }

    // -- Unable to make the exit the controller named --

    /// <summary>A C172 landing on OAK 30 in solo training, and every terminal line it has transmitted since it was watched.</summary>
    private sealed record SoloArrival(SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway, List<TerminalEntry> Calls)
    {
        /// <summary>The pilot's lines naming <paramref name="taxiway"/> as a whole word.</summary>
        public List<string> CallsNaming(string taxiway) =>
            [.. Calls.Where(e => Regex.IsMatch(e.Message, $@"\b{Regex.Escape(taxiway)}\b")).Select(e => e.Message)];

        /// <summary>The pilot's "unable" calls, in order.</summary>
        public List<string> UnableCalls() =>
            [.. Calls.Where(e => e.Message.StartsWith("unable", StringComparison.OrdinalIgnoreCase)).Select(e => e.Message)];
    }

    private static SoloArrival? SpawnSoloOnOak30(string aircraftType) => SpawnSoloAtOak("30", aircraftType);

    private static SoloArrival? SpawnSoloAtOak(string runwayDesignator, string aircraftType) => SpawnSolo("OAK", runwayDesignator, aircraftType);

    /// <summary>
    /// Spawns <paramref name="aircraftType"/> on short final for <paramref name="runwayDesignator"/>, cleared to land, in solo training.
    /// </summary>
    private static SoloArrival? SpawnSolo(string airport, string runwayDesignator, string aircraftType)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand(airport, runwayDesignator, aircraftType, "N172SE", 1.0);
        if (spawned is null)
        {
            return null;
        }

        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = spawned;
        return WatchSolo(engine, aircraft, runway);
    }

    /// <summary>Puts <paramref name="engine"/> in solo training at tower, so the pilot transmits, and records its lines.</summary>
    private static SoloArrival WatchSolo(SimulationEngine engine, AircraftState aircraft, RunwayInfo runway)
    {
        engine.Scenario!.SoloTrainingMode = true;
        engine.Scenario.StudentPositionType = "TWR";
        Assert.True(engine.Scenario.PilotContacts.AnyAnswering);

        // The engine drains the solo pilot's queued transmissions to the terminal every tick.
        List<TerminalEntry> calls = [];
        engine.TerminalEntryEmitted += entry =>
        {
            if ((entry.Callsign == aircraft.Callsign) && (entry.Kind == "SayPilot"))
            {
                calls.Add(entry);
            }
        };
        return new SoloArrival(engine, aircraft, runway, calls);
    }

    /// <summary>Restores <paramref name="snapshot"/> into a fresh solo-training engine at OAK.</summary>
    private static SoloArrival RestoreSoloArrival(AircraftSnapshotDto snapshot, RunwayInfo runway)
    {
        var groundData = new TestAirportGroundData();
        return StartSoloEngineAtOak(groundData, AircraftState.FromSnapshot(snapshot, groundData.GetLayout("OAK")!), runway);
    }

    /// <summary>Puts <paramref name="aircraft"/>, on OAK's ground layout, into a fresh solo-training engine at OAK and watches it.</summary>
    private static SoloArrival StartSoloEngineAtOak(TestAirportGroundData groundData, AircraftState aircraft, RunwayInfo runway)
    {
        aircraft.Ground.Layout = groundData.GetLayout("OAK")!;
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-unable-exit-restore",
            ScenarioName = "Unable exit restore",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
        };
        return WatchSolo(engine, aircraft, runway);
    }

    /// <summary>
    /// True when <paramref name="exit"/> is still ahead of the C172 and making its turn-off speed by the branch would need more
    /// than the piston firm braking rate.
    /// </summary>
    private static bool NeedsMoreThanFirm(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout.CenterlineExitResult exit)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(category, exit.ExitAngle);
        double toBranchNm = GeoMath.AlongTrackDistanceNm(exit.Path[0].Position, aircraft.Position, runway.TrueHeading);
        return (toBranchNm > 0)
            && (aircraft.GroundSpeed > turnOff)
            && (
                RolloutBraking.RequiredDecelKtsPerSec(aircraft.GroundSpeed, turnOff, toBranchNm, category)
                > CategoryPerformance.FirmBrakingRate(category)
            );
    }

    /// <summary>The nearest exit ahead, other than <paramref name="exceptTaxiway"/>, that the C172 cannot make at its firm rate.</summary>
    private static AirportGroundLayout.CenterlineExitResult? ExitAheadBeyondFirm(SoloArrival arrival, string? exceptTaxiway) =>
        arrival.Aircraft.IsOnGround
            ? arrival.Aircraft.Ground.Layout!.FindOnSidePreferredExit(
                arrival.Aircraft.Position.Lat,
                arrival.Aircraft.Position.Lon,
                arrival.Runway.TrueHeading,
                arrival.Runway.Designator,
                preference: null,
                sidePref: null,
                excludeBranchPoints: null,
                excludeHoldShortNodes: null,
                filter: exit =>
                    (exit.Taxiway != exceptTaxiway) && NeedsMoreThanFirm(arrival.Aircraft, arrival.Runway, exit)
                        ? AirportGroundLayout.CandidateVerdict.Accept
                        : AirportGroundLayout.CandidateVerdict.Skip,
                maxIterations: AirportGroundLayout.DefaultMaxIterations
            )
            : null;

    /// <summary>Rolls the arrival out uninstructed until an exit still ahead needs more than the firm rate to make.</summary>
    private static AirportGroundLayout.CenterlineExitResult RollUntilAnExitIsBeyondFirm(SoloArrival arrival)
    {
        AirportGroundLayout.CenterlineExitResult? found = null;
        for (int t = 1; (t <= 180) && (found is null) && (arrival.Aircraft.Phases?.CurrentPhase is not RunwayExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
            found = ExitAheadBeyondFirm(arrival, exceptTaxiway: null);
        }

        Assert.True(found is not null, "no exit ahead of the C172 on its rollout needed more than its firm rate");
        Assert.IsType<LandingPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        return found.Value;
    }

    /// <summary>Ticks until the pilot has said <paramref name="call"/>, at most 30 s.</summary>
    private static void TickUntilCall(SoloArrival arrival, string call)
    {
        for (int t = 1; (t <= 30) && !arrival.UnableCalls().Contains(call); t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.Contains(call, arrival.UnableCalls());
    }

    /// <summary>Flies the arrival until it holds after its exit; returns the hold-short node id of the exit it took.</summary>
    private static int FlyToHoldingAfterExit(SoloArrival arrival) => FlyToHoldingAfterExitWatched(arrival).HoldShortId;

    /// <summary>
    /// What an arrival did between now and holding after its exit: the hold-short it stopped at and the taxiway of that exit, where
    /// it was when the landing handed off to the runway exit, the taxiways given up as of that hand-off (the set the runway exit
    /// reads; it is cleared when the exit completes), the hardest braking the landing roll planned, and every exit it was a
    /// candidate for.
    /// </summary>
    private sealed record ExitFlight(
        int HoldShortId,
        string? TakenTaxiway,
        LatLon HandOffPosition,
        HashSet<string> GivenUpAtHandOff,
        double MaxRolloutDecelRate,
        HashSet<string> RolloutCandidates
    );

    /// <summary>Asserts the exit <paramref name="flight"/> took is not on <paramref name="taxiway"/>, by the taxiway's name.</summary>
    private static void AssertExitNotOn(ExitFlight flight, string taxiway)
    {
        Assert.NotNull(flight.TakenTaxiway);
        Assert.False(
            string.Equals(flight.TakenTaxiway, taxiway, StringComparison.OrdinalIgnoreCase),
            $"the aircraft exited at {taxiway} (bar {flight.HoldShortId}), the exit it said it was unable to make"
        );
    }

    private static ExitFlight FlyToHoldingAfterExitWatched(SoloArrival arrival)
    {
        int? holdShortId = null;
        string? takenTaxiway = null;
        LatLon? handOff = null;
        HashSet<string>? givenUpAtHandOff = null;
        double maxRolloutDecel = 0;
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int t = 1; (t <= 400) && (arrival.Aircraft.Phases?.CurrentPhase is not HoldingAfterExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
            switch (arrival.Aircraft.Phases?.CurrentPhase)
            {
                case LandingPhase landing:
                    maxRolloutDecel = Math.Max(maxRolloutDecel, arrival.Aircraft.Targets.DesiredDecelRate ?? 0);
                    if (landing.CandidateExit is { } candidate)
                    {
                        candidates.Add(candidate.TaxiwayName);
                    }

                    break;
                case RunwayExitPhase exit:
                    handOff ??= arrival.Aircraft.Position;
                    givenUpAtHandOff ??= new HashSet<string>(arrival.Aircraft.Phases.GivenUpExitTaxiways, StringComparer.OrdinalIgnoreCase);
                    if (exit.TargetHoldShortNodeId is { } id)
                    {
                        holdShortId = id;
                        takenTaxiway = exit.ExitTaxiway;
                    }

                    break;
            }
        }

        Assert.IsType<HoldingAfterExitPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        Assert.NotNull(holdShortId);
        Assert.NotNull(handOff);
        Assert.NotNull(givenUpAtHandOff);
        return new ExitFlight(holdShortId.Value, takenTaxiway, handOff.Value, givenUpAtHandOff, maxRolloutDecel, candidates);
    }

    /// <summary>
    /// Rolls the arrival to touchdown, instructs <c>EXIT <paramref name="taxiway"/></c> there and ticks once, so the rollout has the
    /// exit cached as its candidate; returns that candidate.
    /// </summary>
    private static ResolvedExitInfo InstructAndCacheExit(SoloArrival arrival, string taxiway)
    {
        RollUntil(arrival, () => arrival.Aircraft.IsOnGround ? true : (bool?)null, "touchdown");
        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {taxiway}");
        Assert.True(exitResult.Success, $"EXIT {taxiway} at touchdown was refused: {exitResult.Message}");
        arrival.Engine.TickOneSecond();

        LandingPhase landing = Assert.IsType<LandingPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        ResolvedExitInfo candidate = Assert.IsType<ResolvedExitInfo>(landing.CandidateExit);
        Assert.Equal(taxiway, candidate.TaxiwayName);
        return candidate;
    }

    /// <summary>
    /// Puts the aircraft on the runway centerline <paramref name="shortFt"/> before <paramref name="branch"/>, on the runway heading
    /// at <paramref name="iasKts"/> of wheel speed: the state a rollout is in when it reaches that point at that speed.
    /// </summary>
    private static void PlaceOnCenterlineBefore(SoloArrival arrival, GroundNode branch, double shortFt, double iasKts)
    {
        arrival.Aircraft.Position = GeoMath.ProjectPoint(branch.Position, arrival.Runway.TrueHeading.ToReciprocal(), shortFt / GeoMath.FeetPerNm);
        arrival.Aircraft.TrueHeading = arrival.Runway.TrueHeading;
        GroundFrame.EnterGround(arrival.Aircraft, iasKts);
    }

    /// <summary>The nearest connection of <paramref name="taxiway"/> the centerline walk from <paramref name="position"/> reaches, if any.</summary>
    private static AirportGroundLayout.CenterlineExitResult? NamedConnectionAheadOf(SoloArrival arrival, LatLon position, string taxiway) =>
        arrival.Aircraft.Ground.Layout!.FindOnSidePreferredExit(
            position.Lat,
            position.Lon,
            arrival.Runway.TrueHeading,
            arrival.Runway.Designator,
            new ExitPreference { Taxiway = taxiway },
            sidePref: null,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );

    /// <summary>
    /// A C172 rolling out on OAK 30 told to exit at a taxiway it could make only by braking harder than its firm rate refuses
    /// the instruction up front — "unable <c>taxiway</c>", no readback — keeps no preference for it, and leaves the runway at an
    /// exit farther down than the refused exit's branch.
    /// </summary>
    [Fact]
    public void InstructedExitAlreadyPastTheFirmRate_IsRefusedUpFront_AndTheAircraftTakesALaterExit()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult tooClose = RollUntilAnExitIsBeyondFirm(arrival);
        string named = tooClose.Taxiway;
        arrival.Calls.Clear();

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named}");
        Assert.False(exitResult.Success, $"EXIT {named} was accepted: {exitResult.Message}");
        Assert.Null(arrival.Aircraft.Phases!.RequestedExit);

        int takenHoldShortId = FlyToHoldingAfterExit(arrival);

        Assert.Equal([$"unable {named}."], arrival.CallsNaming(named));
        Assert.Equal($"unable {named}.", exitResult.Message);
        GroundNode taken = arrival.Aircraft.Ground.Layout!.Nodes[takenHoldShortId];
        double beyondBranchNm = GeoMath.AlongTrackDistanceNm(taken.Position, tooClose.Path[0].Position, arrival.Runway.TrueHeading);
        Assert.True(beyondBranchNm > 0, $"the exit taken (bar {takenHoldShortId}) is not farther down the runway than {named}'s branch");
    }

    /// <summary>
    /// An exit read back cleanly on final that is beyond the B738's firm rate once it is rolling out gets the "unable" call on
    /// the tick the rollout decides it cannot make it — before the aircraft reaches the exit's branch — and only once.
    /// </summary>
    [Fact]
    public void InstructedExitReadBackOnFinal_ThatBecomesUnmakeable_GetsTheUnableCallBeforeTheBranch()
    {
        SoloArrival? scout = SpawnSoloOnOak30("B738");
        if (scout is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult tooClose = RollUntilAnExitIsBeyondFirm(scout);
        string named = tooClose.Taxiway;

        SoloArrival arrival = SpawnSoloOnOak30("B738")!;
        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named}");
        Assert.True(exitResult.Success, $"EXIT {named} on final failed: {exitResult.Message}");

        LatLon? positionAtCall = null;
        for (int t = 1; (t <= 400) && (arrival.Aircraft.Phases?.CurrentPhase is not HoldingAfterExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
            if ((positionAtCall is null) && arrival.UnableCalls().Contains($"unable {named}."))
            {
                positionAtCall = arrival.Aircraft.Position;
            }
        }

        Assert.True(
            positionAtCall is not null,
            $"the B738 never said it was unable to make {named}; it said: {string.Join(" | ", arrival.Calls.Select(c => c.Message))}"
        );
        double toBranchNm = GeoMath.AlongTrackDistanceNm(tooClose.Path[0].Position, positionAtCall.Value, arrival.Runway.TrueHeading);
        Assert.True(toBranchNm > 0, $"the unable call came {-toBranchNm * GeoMath.FeetPerNm:F0} ft past {named}'s branch");
        Assert.Equal([$"unable {named}."], arrival.UnableCalls());
    }

    /// <summary>
    /// Two exit instructions in a row, each beyond a B738's firm rate once accepted, get one "unable" call each; and the
    /// aircraft restored from a snapshot taken after the first call, with the first exit still the one requested, rolls past
    /// it without calling again: the restored call flag, not a new instruction, is what keeps it from repeating.
    /// </summary>
    [Fact]
    public void TwoUnmakeableInstructedExits_GetOneCallEach_AndARestoreKeepsTheFirstCallMade()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        string first = RollUntilAnExitIsBeyondFirm(arrival).Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = first };
        TickUntilCall(arrival, $"unable {first}.");

        AircraftSnapshotDto snapshot = arrival.Aircraft.ToSnapshot();
        AirportGroundLayout.CenterlineExitResult? next = ExitAheadBeyondFirm(arrival, exceptTaxiway: first);
        Assert.True(next is not null, $"no second exit past {first} was still beyond the firm rate");
        string second = next.Value.Taxiway;

        arrival.Aircraft.Phases.RequestedExit = new ExitPreference { Taxiway = second };
        FlyToHoldingAfterExit(arrival);
        Assert.Equal([$"unable {first}.", $"unable {second}."], arrival.UnableCalls());

        SoloArrival restored = RestoreSoloArrival(snapshot, arrival.Runway);
        Assert.Equal(first, restored.Aircraft.Phases!.RequestedExit?.Taxiway);
        FlyToHoldingAfterExit(restored);
        Assert.Empty(restored.UnableCalls());
    }

    /// <summary>
    /// A given-up instructed exit still ahead when the rollout reaches its hand-off is not the exit the runway exit takes: a C172
    /// restored just after its "unable" call, slowed to coast speed with the exit's branch still ahead, hands off with the branch
    /// ahead, runs the runway exit to its hold, and stops at a bar that is not the given-up taxiway's, with no second call.
    /// </summary>
    [Fact]
    public void GivenUpInstructedExit_StillAheadAtTheHandOff_IsNotTheExitTaken()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult tooClose = RollUntilAnExitIsBeyondFirm(arrival);
        string named = tooClose.Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = named };
        TickUntilCall(arrival, $"unable {named}.");

        // Staged: the rollout naturally passes the given-up exit's branch before it is down to coast speed, so the restored
        // aircraft is slowed to coast speed with the branch still ahead — the state in which the hand-off would commit it.
        SoloArrival staged = RestoreSoloArrival(arrival.Aircraft.ToSnapshot(), arrival.Runway);
        LandingPhase landing = Assert.IsType<LandingPhase>(staged.Aircraft.Phases!.CurrentPhase);
        staged.Aircraft.IndicatedAirspeed = Math.Min(staged.Aircraft.IndicatedAirspeed, landing.Plan!.CoastSpeed);

        ExitFlight flight = FlyToHoldingAfterExitWatched(staged);

        double toBranchNm = GeoMath.AlongTrackDistanceNm(tooClose.Path[0].Position, flight.HandOffPosition, arrival.Runway.TrueHeading);
        Assert.True(toBranchNm > 0, $"the hand-off came {-toBranchNm * GeoMath.FeetPerNm:F0} ft past {named}'s branch, so the case is not staged");
        AssertExitNotOn(flight, named);
        Assert.Empty(staged.UnableCalls());
    }

    /// <summary>
    /// A bare <c>EXP</c> after the crew has said it is unable to make the named exit does not revive it, even when the exit is
    /// within the B738's max-effort rate at that moment: the rollout never makes it a candidate again, brakes no harder than the
    /// exit would have needed, and leaves the runway elsewhere.
    /// </summary>
    [Fact]
    public void BareExpediteAfterTheUnableCall_DoesNotReviveTheGivenUpExit()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult tooClose = RollUntilAnExitIsBeyondFirm(arrival);
        string named = tooClose.Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = named };
        TickUntilCall(arrival, $"unable {named}.");

        ExitReachFacts reach = ReachOf(arrival.Aircraft, arrival.Runway, tooClose);
        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        Assert.True(
            reach.MakeableWithin(expediteRate),
            $"{named} already needs {reach.RequiredDecel:F2} kt/s, past the expedite rate {expediteRate:F1}, so the case is not staged"
        );

        CommandResult expedite = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "EXP");
        Assert.True(expedite.Success, $"EXP was refused: {expedite.Message}");

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.DoesNotContain(named, flight.RolloutCandidates);
        AssertExitNotOn(flight, named);
        Assert.True(
            flight.MaxRolloutDecelRate < reach.RequiredDecel,
            $"after EXP the rollout braked at {flight.MaxRolloutDecelRate:F2} kt/s, at least what {named} needed ({reach.RequiredDecel:F2})"
        );
        Assert.Equal([$"unable {named}."], arrival.UnableCalls());
    }

    /// <summary>
    /// A new <c>EXIT … EXP</c> naming the exit the crew has given up is judged afresh: within the B738's max-effort rate it is
    /// accepted, read back and taken.
    /// </summary>
    [Fact]
    public void NewExpeditedInstructionForTheGivenUpExit_IsJudgedAfresh_AndTaken()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult tooClose = RollUntilAnExitIsBeyondFirm(arrival);
        string named = tooClose.Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = named };
        TickUntilCall(arrival, $"unable {named}.");

        ExitReachFacts reach = ReachOf(arrival.Aircraft, arrival.Runway, tooClose);
        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        Assert.True(
            reach.MakeableWithin(expediteRate - 0.2),
            $"{named} already needs {reach.RequiredDecel:F2} kt/s, too close to the expedite rate {expediteRate:F1} to stage the case"
        );

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named} EXP");
        Assert.True(exitResult.Success, $"EXIT {named} EXP after the unable call was refused: {exitResult.Message}");
        Assert.Equal(named, arrival.Aircraft.Phases.RequestedExit?.Taxiway);

        int takenHoldShortId = FlyToHoldingAfterExit(arrival);
        Assert.Equal(tooClose.HoldShort.Id, takenHoldShortId);
    }

    /// <summary>
    /// The controller repeats <c>EXIT</c> for the exit the aircraft is already braking for after it has become unmakeable: the
    /// repeat is refused up front with the crew's "unable", which is the only "unable" the crew says — the exit is given up at
    /// that moment, not again at its branch — and the aircraft takes a later exit. Staged by raising the B738's speed after the
    /// instruction is accepted and cached as its candidate.
    /// </summary>
    [Fact]
    public void RepeatedInstructionForAnExitThatBecameUnmakeable_GetsOneUnableCall_AndTheAircraftTakesALaterExit()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        AirportGroundLayout.CenterlineExitResult exit = RollUntil(
            arrival,
            () =>
                ExitWhere(
                    arrival,
                    candidate =>
                    {
                        ExitReachFacts reach = ReachOf(arrival.Aircraft, arrival.Runway, candidate);
                        return reach.NeedsMoreThan(2.5) && reach.MakeableWithin(firmRate);
                    }
                ),
            "an exit makeable at its firm rate"
        );
        string named = exit.Taxiway;

        CommandResult first = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named}");
        Assert.True(first.Success, $"EXIT {named} was refused while makeable: {first.Message}");
        arrival.Engine.TickOneSecond();
        LandingPhase landing = Assert.IsType<LandingPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        Assert.Equal(named, landing.CandidateExit?.TaxiwayName);

        // required = (v² − turnOff²) / (7200 · distanceNm): the speed from which the exit needs half a knot per second more
        // than the firm rate from here.
        ExitReachFacts before = ReachOf(arrival.Aircraft, arrival.Runway, exit);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, exit.ExitAngle);
        arrival.Aircraft.IndicatedAirspeed = Math.Sqrt((turnOff * turnOff) + ((firmRate + 0.5) * 7200.0 * before.ToBranchNm));
        Assert.True(ReachOf(arrival.Aircraft, arrival.Runway, exit).NeedsMoreThan(firmRate), $"{named} is still makeable at the firm rate");

        CommandResult repeat = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named}");
        Assert.False(repeat.Success, $"the repeated EXIT {named} was accepted: {repeat.Message}");
        Assert.Equal($"unable {named}.", repeat.Message);

        int takenHoldShortId = FlyToHoldingAfterExit(arrival);

        Assert.Equal([$"unable {named}."], arrival.UnableCalls());
        Assert.NotEqual(exit.HoldShort.Id, takenHoldShortId);
    }

    /// <summary>
    /// On a runway with hold-short data, <c>EXIT</c> naming a taxiway the aircraft has already rolled well past, or one that never
    /// touches the runway, is refused as no such exit ahead and the pilot says so.
    /// </summary>
    [Fact]
    public void NamedExitWithNoConnectionAhead_IsRefusedAsNoExitAhead()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult first = RollUntil(arrival, () => ExitWhere(arrival, _ => true), "its first exit ahead");
        const double WellBehindFt = 500.0;
        RollUntil(
            arrival,
            () => (ReachOf(arrival.Aircraft, arrival.Runway, first).ToBranchNm * GeoMath.FeetPerNm) < -WellBehindFt ? true : (bool?)null,
            $"{WellBehindFt:F0} ft past {first.Taxiway}"
        );

        // C1 is an OAK 28R exit (the `--exits 30` listing has only W1-W7); it never touches runway 30.
        CommandResult behind = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {first.Taxiway}");
        arrival.Engine.TickOneSecond();
        CommandResult elsewhere = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "EXIT C1");
        for (int t = 1; (t <= 10) && (arrival.UnableCalls().Count < 2); t++)
        {
            // The solo pilot transmits one line a tick, after its reaction time.
            arrival.Engine.TickOneSecond();
        }

        Assert.False(behind.Success, $"EXIT {first.Taxiway} was accepted {WellBehindFt:F0} ft past it: {behind.Message}");
        Assert.Contains($"no {first.Taxiway} ahead", behind.Message);
        Assert.False(elsewhere.Success, $"EXIT C1 was accepted on runway {arrival.Runway.Designator}: {elsewhere.Message}");
        Assert.Contains("no C1 ahead", elsewhere.Message);
        Assert.Null(arrival.Aircraft.Phases!.RequestedExit);
        Assert.Equal([$"unable, no {first.Taxiway} ahead.", "unable, no C1 ahead."], arrival.UnableCalls());
    }

    /// <summary>
    /// An identical exit instruction issued again after the first was given up is a new instruction — the crew calls "unable"
    /// for it again — and a snapshot taken after the re-issue, before the next tick, restores it as a new instruction too.
    /// </summary>
    [Fact]
    public void ReissuedIdenticalExit_SnapshottedBeforeTheNextTick_RestoresAsANewInstruction()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        string named = RollUntilAnExitIsBeyondFirm(arrival).Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = named };
        TickUntilCall(arrival, $"unable {named}.");

        arrival.Aircraft.Phases.RequestedExit = new ExitPreference { Taxiway = named };
        AircraftSnapshotDto snapshot = arrival.Aircraft.ToSnapshot();
        arrival.Calls.Clear();
        TickUntilCall(arrival, $"unable {named}.");

        SoloArrival restored = RestoreSoloArrival(snapshot, arrival.Runway);
        TickUntilCall(restored, $"unable {named}.");
    }

    /// <summary>
    /// The aircraft restored from a snapshot taken after it gave up an instructed exit keeps it given up: it takes the same
    /// later exit the live run took and makes no further call.
    /// </summary>
    [Fact]
    public void GivenUpInstructedExit_StaysGivenUpAfterARestore()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        string named = RollUntilAnExitIsBeyondFirm(arrival).Taxiway;
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = named };
        TickUntilCall(arrival, $"unable {named}.");

        AircraftSnapshotDto snapshot = arrival.Aircraft.ToSnapshot();
        int liveHoldShortId = FlyToHoldingAfterExit(arrival);

        SoloArrival restored = RestoreSoloArrival(snapshot, arrival.Runway);
        int restoredHoldShortId = FlyToHoldingAfterExit(restored);

        Assert.Equal(liveHoldShortId, restoredHoldShortId);
        Assert.Empty(restored.UnableCalls());
    }

    // -- The "unable" call gives the taxiway up, whichever path makes it, and the runway exit honours that --

    /// <summary>
    /// The "unable" call made at the branch — the missed-exit path, not the up-front refusal — gives the taxiway up for the whole
    /// landing: a C172 told to exit OAK 30 at W4 that reaches W4's branch node just above coast speed, too fast for the turn-off,
    /// says "unable W4" once there, W4 is in the phase list's given-up set the runway exit reads too, and the aircraft leaves the
    /// runway at another exit.
    /// </summary>
    [Fact]
    public void InstructedExitMissedAtItsBranch_IsGivenUpWithTheUnableCall_AndNotTaken()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        ResolvedExitInfo w4 = InstructAndCacheExit(arrival, "W4");
        double coast = CategoryPerformance.RolloutCoastSpeed(AircraftCategory.Piston);
        PlaceOnCenterlineBefore(arrival, w4.BranchPointNode, shortFt: 10.0, iasKts: coast + 1.0);

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.Equal(["unable W4."], arrival.UnableCalls());
        Assert.Contains("W4", flight.GivenUpAtHandOff);
        AssertExitNotOn(flight, "W4");
    }

    /// <summary>
    /// The same on a forced (<c>CLANDF</c>) rollout, whose preference the give-up has to relax itself: a C172 told to exit OAK 30 at
    /// W4 is placed where W4's turn-off speed 300 ft before its branch node needs more than the forced rollout's ceiling, says
    /// "unable W4" once, has W4 in the phase list's given-up set, and leaves the runway at another exit.
    /// </summary>
    [Fact]
    public void ForcedRollout_InstructedExitMissed_IsGivenUpWithTheUnableCall_AndNotTaken()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        // CLANDF is an RPO command; a solo session allows it only with the RPO commands switched on, as a soak recording does.
        arrival.Engine.Scenario!.SoloRpoCommandsAllowed = true;
        CommandResult forced = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "CLANDF");
        Assert.True(forced.Success, $"CLANDF was refused: {forced.Message}");
        ResolvedExitInfo w4 = InstructAndCacheExit(arrival, "W4");

        const double ShortFt = 600.0;
        double marginNm = ForcedLandingProfile.ExitBrakingMarginFt / GeoMath.FeetPerNm;
        double brakingNm = (ShortFt / GeoMath.FeetPerNm) - marginNm;
        double ceiling = ForcedLandingProfile.RolloutMaxDecelKtsPerSec;
        double ias = Math.Sqrt((w4.TurnOffSpeed * w4.TurnOffSpeed) + ((ceiling + 0.5) * 7200.0 * brakingNm));
        PlaceOnCenterlineBefore(arrival, w4.BranchPointNode, ShortFt, ias);

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.Equal(["unable W4."], arrival.UnableCalls());
        Assert.Contains("W4", flight.GivenUpAtHandOff);
        AssertExitNotOn(flight, "W4");
    }

    /// <summary>
    /// The given-up set reaches the runway exit: a B738 told to exit OAK 30 at W4 while W4 is beyond its firm rate gives it up at
    /// touchdown, is slowed to coast speed so it hands off with W4's branch nodes still ahead, and finds the exit it did commit to
    /// occupied at the hand-off — so <c>RunwayExitPhase</c> searches for itself, and takes neither the occupied exit nor W4.
    /// </summary>
    [Fact]
    public void GivenUpExit_WithTheCommittedExitOccupiedAtTheHandOff_IsNotTheExitTheRunwayExitTakes()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult w4 = RollUntil(
            arrival,
            () => ExitWhere(arrival, exit => string.Equals(exit.Taxiway, "W4", StringComparison.OrdinalIgnoreCase)),
            "W4 ahead on the ground"
        );
        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, w4.ExitAngle);
        double toBranchNm = ReachOf(arrival.Aircraft, arrival.Runway, w4).ToBranchNm;
        GroundFrame.EnterGround(arrival.Aircraft, Math.Sqrt((turnOff * turnOff) + ((firmRate + 0.5) * 7200.0 * toBranchNm)));
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = "W4" };
        TickUntilCall(arrival, "unable W4.");

        LandingPhase landing = Assert.IsType<LandingPhase>(arrival.Aircraft.Phases.CurrentPhase);
        ResolvedExitInfo committed = Assert.IsType<ResolvedExitInfo>(landing.CandidateExit);
        Assert.False(string.Equals(committed.TaxiwayName, "W4", StringComparison.OrdinalIgnoreCase), "the rollout still plans for W4");
        arrival.Engine.World.AddAircraft(MakeHoldingAfterExitBlocker(arrival.Runway, arrival.Aircraft.Ground.Layout!, committed.HoldShortNode));
        arrival.Aircraft.IndicatedAirspeed = Math.Min(arrival.Aircraft.IndicatedAirspeed, landing.Plan!.CoastSpeed);

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.True(
            NamedConnectionAheadOf(arrival, flight.HandOffPosition, "W4") is not null,
            "no W4 connection was ahead at the hand-off, so the case is not staged"
        );
        Assert.NotEqual(committed.HoldShortNode.Id, flight.HoldShortId);
        AssertExitNotOn(flight, "W4");
        Assert.Equal(["unable W4."], arrival.UnableCalls());
    }

    /// <summary>
    /// The given-up taxiways ride the phase list through a snapshot taken while the runway exit is running, their case-insensitivity
    /// included.
    /// </summary>
    [Fact]
    public void GivenUpTaxiways_SurviveASnapshotRoundTrip_MidRunwayExit()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        for (int t = 1; (t <= 180) && (arrival.Aircraft.Phases?.CurrentPhase is not RunwayExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayExitPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        arrival.Aircraft.Phases.GivenUpExitTaxiways.Add("W3");

        AircraftSnapshotDto snapshot = arrival.Aircraft.ToSnapshot();
        var restored = AircraftState.FromSnapshot(snapshot, arrival.Aircraft.Ground.Layout!);

        Assert.IsType<RunwayExitPhase>(restored.Phases!.CurrentPhase);
        Assert.True(restored.Phases.GivenUpExitTaxiways.Contains("w3"), "the given-up taxiway did not survive the round trip");
    }

    // -- Only a fresh EXIT revives a given-up taxiway while rolling; stopped on the runway, the crew may taxi forward to it --

    /// <summary>
    /// The state both the LAHSO stop and the CLANDF end stop leave behind — the landing ended without its hand-off, the phase list's
    /// requested exit still naming the taxiway the crew gave up: a C172 stopped on OAK 30's centerline 1,000 ft short of W4,
    /// instructed W4, W4 given up, starts its runway exit and commits to W4. The "unable" was about rollout speed; a stopped
    /// aircraft, which may not reverse on the runway without ATC approval (AIM 4-3-21.a), taxis forward to it like any other exit.
    /// The stop does not clear the set.
    /// </summary>
    [Fact]
    public void StoppedOnTheRunwayWithTheInstructedExitGivenUp_TheRunwayExitCommitsToIt()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        AirportGroundLayout.CenterlineExitResult? w4 = layout.FindOnSidePreferredExit(
            threshold.Lat,
            threshold.Lon,
            runway.TrueHeading,
            runway.Designator,
            new ExitPreference { Taxiway = "W4" },
            sidePref: null,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
        Assert.NotNull(w4);
        LatLon stop = GeoMath.ProjectPoint(w4.Value.Path[0].Position, runway.TrueHeading.ToReciprocal(), 1000.0 / GeoMath.FeetPerNm);
        AircraftState aircraft = MakeLandedAircraftOfType("C172", stop.Lat, stop.Lon, runway.TrueHeading.Degrees, ias: 0);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Phases.RequestedExit = new ExitPreference { Taxiway = "W4" };
        aircraft.Phases.GivenUpExitTaxiways.Add("W4");
        aircraft.Ground.Layout = layout;
        PhaseContext ctx = CtxFor(aircraft, runway, layout, AircraftCategory.Piston, 1.0);

        var phase = new RunwayExitPhase();
        phase.OnStart(ctx);

        Assert.True(
            string.Equals(phase.ExitTaxiway, "W4", StringComparison.OrdinalIgnoreCase),
            $"the stopped runway exit committed to {phase.ExitTaxiway ?? "nothing"}, not the given-up W4 ahead of it"
        );
        Assert.Contains("W4", aircraft.Phases.GivenUpExitTaxiways);
    }

    /// <summary>
    /// The CLANDF end stop with the given-up exit still ahead: a C172 told to exit OAK 30 at W7, the end turnoff, reaches a point
    /// 600 ft short of it too fast for the forced rollout's ceiling, says "unable W7", gives it up, and stops on the runway short of
    /// its end with W7's connections still ahead. The runway exit that follows takes W7 ahead at taxi speed rather than turning back
    /// to an exit behind.
    /// </summary>
    [Fact]
    public void ForcedRollout_EndStopWithTheGivenUpExitStillAhead_TheRunwayExitTakesItAhead()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        arrival.Engine.Scenario!.SoloRpoCommandsAllowed = true;
        CommandResult forced = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "CLANDF");
        Assert.True(forced.Success, $"CLANDF was refused: {forced.Message}");
        ResolvedExitInfo w7 = InstructAndCacheExit(arrival, "W7");

        const double ShortFt = 600.0;
        double marginNm = ForcedLandingProfile.ExitBrakingMarginFt / GeoMath.FeetPerNm;
        double brakingNm = (ShortFt / GeoMath.FeetPerNm) - marginNm;
        double ceiling = ForcedLandingProfile.RolloutMaxDecelKtsPerSec;
        double ias = Math.Sqrt((w7.TurnOffSpeed * w7.TurnOffSpeed) + ((ceiling + 0.5) * 7200.0 * brakingNm));
        PlaceOnCenterlineBefore(arrival, w7.BranchPointNode, ShortFt, ias);

        for (int t = 1; (t <= 120) && (arrival.Aircraft.Phases?.CurrentPhase is LandingPhase); t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayExitPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        Assert.Contains("unable W7.", arrival.UnableCalls());
        Assert.Contains("W7", arrival.Aircraft.Phases.GivenUpExitTaxiways);
        Assert.True(arrival.Aircraft.GroundSpeed < 1.0, $"the landing ended at {arrival.Aircraft.GroundSpeed:F1} kt, not stopped on the runway");
        Assert.True(
            NamedConnectionAheadOf(arrival, arrival.Aircraft.Position, "W7") is not null,
            "no W7 connection was ahead of the stop, so the case is not staged"
        );
        LatLon stop = arrival.Aircraft.Position;

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.True(string.Equals("W7", flight.TakenTaxiway, StringComparison.OrdinalIgnoreCase), $"exited at {flight.TakenTaxiway}, not W7");
        GroundNode bar = arrival.Aircraft.Ground.Layout!.Nodes[flight.HoldShortId];
        double barAheadNm = GeoMath.AlongTrackDistanceNm(bar.Position, stop, arrival.Runway.TrueHeading);
        Assert.True(barAheadNm > 0, $"the W7 bar taken lies {-barAheadNm * GeoMath.FeetPerNm:F0} ft behind the stop: the aircraft turned back");
    }

    /// <summary>
    /// A stopped aircraft whose only exit ahead is one it gave up does not report that it cannot exit: a C172 stopped on OAK 30's
    /// centerline between W6's branch and W7's, the end turnoff, instructed W7 and W7 given up, commits to W7 on starting its runway
    /// exit, with no "no exit ahead" warning.
    /// </summary>
    [Fact]
    public void StoppedWithOnlyAGivenUpExitAhead_TaxiesToIt_WithoutTheUnableToExitReport()
    {
        AirportGroundLayout? layout = LoadOakLayout();
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        AirportGroundLayout.CenterlineExitResult? w6 = ExitOf(layout, runway, threshold, "W6");
        AirportGroundLayout.CenterlineExitResult? w7 = ExitOf(layout, runway, threshold, "W7");
        Assert.NotNull(w6);
        Assert.NotNull(w7);
        double w6ToW7Nm = GeoMath.AlongTrackDistanceNm(w7.Value.Path[0].Position, w6.Value.Path[0].Position, runway.TrueHeading);
        Assert.True(w6ToW7Nm > 0, "W7's branch is not beyond W6's on runway 30, so the case is not staged");
        LatLon stop = GeoMath.ProjectPoint(w6.Value.Path[0].Position, runway.TrueHeading, w6ToW7Nm / 2);
        AirportGroundLayout.CenterlineExitResult? otherAhead = layout.FindOnSidePreferredExit(
            stop.Lat,
            stop.Lon,
            runway.TrueHeading,
            runway.Designator,
            preference: null,
            sidePref: null,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: exit =>
                string.Equals(exit.Taxiway, "W7", StringComparison.OrdinalIgnoreCase)
                    ? AirportGroundLayout.CandidateVerdict.Skip
                    : AirportGroundLayout.CandidateVerdict.Accept,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
        Assert.True(
            otherAhead is null,
            $"{otherAhead?.Taxiway} also lies ahead of the stop, so W7 is not the only exit ahead and the case is not staged"
        );

        AircraftState aircraft = MakeLandedAircraftOfType("C172", stop.Lat, stop.Lon, runway.TrueHeading.Degrees, ias: 0);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Phases.RequestedExit = new ExitPreference { Taxiway = "W7" };
        aircraft.Phases.GivenUpExitTaxiways.Add("W7");
        aircraft.Ground.Layout = layout;
        PhaseContext ctx = CtxFor(aircraft, runway, layout, AircraftCategory.Piston, 1.0);

        var phase = new RunwayExitPhase();
        phase.OnStart(ctx);
        phase.OnTick(ctx);

        Assert.True(
            string.Equals(phase.ExitTaxiway, "W7", StringComparison.OrdinalIgnoreCase),
            $"the stopped runway exit committed to {phase.ExitTaxiway ?? "nothing"}, not the given-up W7 ahead of it"
        );
        Assert.DoesNotContain(aircraft.PendingWarnings, warning => warning.Contains("no exit ahead", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A B738 landing on SFO 28R told to exit at C, which it is too fast to make: the rollout gives C up and is left with no
    /// candidate of its own, while the runway exit's search still finds an exit ahead. With an exit available the no-exit stop
    /// does not engage: the rollout hands off to the runway exit, which takes an exit further down the runway, and the crew never
    /// makes the "unable to exit" call.
    /// </summary>
    [Fact]
    public void NoLandingCandidate_WithAnExitTheRunwayExitFindsAhead_HandsOffAndTakesIt_WithoutTheBackTaxiCall()
    {
        SoloArrival? arrival = SpawnSolo("SFO", "28R", "B738");
        Assert.NotNull(arrival);
        CommandResult exit = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "EXIT C");
        Assert.True(exit.Success, $"EXIT C was refused: {exit.Message}");

        bool rolledWithoutCandidate = false;
        string? takenTaxiway = null;
        for (int t = 1; (t <= 400) && (arrival.Aircraft.Phases?.CurrentPhase is not HoldingAfterExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
            switch (arrival.Aircraft.Phases?.CurrentPhase)
            {
                case LandingPhase { CurrentState: LandingPhase.State.Rollout, CandidateExit: null } when arrival.Aircraft.IsOnGround:
                    rolledWithoutCandidate = true;
                    break;
                case RunwayExitPhase { ExitTaxiway: { } taxiway }:
                    takenTaxiway = taxiway;
                    break;
            }
        }

        Assert.True(rolledWithoutCandidate, "the rollout always had a candidate exit of its own");
        Assert.IsType<HoldingAfterExitPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        Assert.NotNull(takenTaxiway);
        Assert.False(string.Equals(takenTaxiway, "C", StringComparison.OrdinalIgnoreCase), "the aircraft exited at C, the exit it gave up");
        Assert.DoesNotContain(arrival.Calls, call => call.Message.Contains("unable to exit", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The nearest connection of <paramref name="taxiway"/> ahead of <paramref name="from"/> on <paramref name="runway"/>, if any.</summary>
    private static AirportGroundLayout.CenterlineExitResult? ExitOf(AirportGroundLayout layout, RunwayInfo runway, LatLon from, string taxiway) =>
        layout.FindOnSidePreferredExit(
            from.Lat,
            from.Lon,
            runway.TrueHeading,
            runway.Designator,
            new ExitPreference { Taxiway = taxiway },
            sidePref: null,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );

    /// <summary>
    /// A fresh <c>EXIT</c> naming a given-up taxiway revives it, and a side-only instruction after it does not hide it again: a B738
    /// that gave up OAK 30's W4 at touchdown hands off with W4 still ahead, is told <c>EXIT W4</c> during its runway exit (accepted,
    /// W4 out of the given-up set), then <c>ER</c> — W4's side — and exits at W4.
    /// </summary>
    [Fact]
    public void FreshExitInstructionMidRunwayExit_RevivesTheGivenUpTaxiway_AndASideOnlyInstructionKeepsIt()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout.CenterlineExitResult w4 = RollUntil(
            arrival,
            () => ExitWhere(arrival, exit => string.Equals(exit.Taxiway, "W4", StringComparison.OrdinalIgnoreCase)),
            "W4 ahead on the ground"
        );
        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, w4.ExitAngle);
        double toBranchNm = ReachOf(arrival.Aircraft, arrival.Runway, w4).ToBranchNm;
        GroundFrame.EnterGround(arrival.Aircraft, Math.Sqrt((turnOff * turnOff) + ((firmRate + 0.5) * 7200.0 * toBranchNm)));
        arrival.Aircraft.Phases!.RequestedExit = new ExitPreference { Taxiway = "W4" };
        TickUntilCall(arrival, "unable W4.");
        Assert.Contains("W4", arrival.Aircraft.Phases.GivenUpExitTaxiways);

        LandingPhase landing = Assert.IsType<LandingPhase>(arrival.Aircraft.Phases.CurrentPhase);
        arrival.Aircraft.IndicatedAirspeed = Math.Min(arrival.Aircraft.IndicatedAirspeed, landing.Plan!.CoastSpeed);
        for (int t = 1; (t <= 30) && (arrival.Aircraft.Phases.CurrentPhase is not RunwayExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayExitPhase>(arrival.Aircraft.Phases.CurrentPhase);
        Assert.True(
            NamedConnectionAheadOf(arrival, arrival.Aircraft.Position, "W4") is not null,
            "no W4 connection was ahead at the hand-off, so the case is not staged"
        );

        CommandResult revive = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "EXIT W4");
        Assert.True(revive.Success, $"EXIT W4 during the runway exit was refused: {revive.Message}");
        Assert.DoesNotContain("W4", arrival.Aircraft.Phases.GivenUpExitTaxiways);
        arrival.Engine.TickOneSecond();

        CommandResult side = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "ER");
        Assert.True(side.Success, $"ER during the runway exit was refused: {side.Message}");
        Assert.DoesNotContain("W4", arrival.Aircraft.Phases.GivenUpExitTaxiways);

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.True(string.Equals("W4", flight.TakenTaxiway, StringComparison.OrdinalIgnoreCase), $"exited at {flight.TakenTaxiway}, not W4");
    }

    /// <summary>
    /// The given-up taxiways snapshot in one order whatever order the crew gave them up in, so two runs that reach the same set by
    /// different histories write the same JSON.
    /// </summary>
    [Fact]
    public void GivenUpTaxiways_SnapshotInOneOrder_WhateverOrderTheyWereGivenUpIn()
    {
        var first = new PhaseList();
        first.GivenUpExitTaxiways.Add("W3");
        first.GivenUpExitTaxiways.Add("W4");

        var second = new PhaseList();
        second.GivenUpExitTaxiways.Add("W4");
        second.GivenUpExitTaxiways.Add("W5");
        second.GivenUpExitTaxiways.Add("W3");
        second.GivenUpExitTaxiways.Remove("W5");
        Assert.True(first.GivenUpExitTaxiways.SetEquals(second.GivenUpExitTaxiways));

        string firstJson = JsonSerializer.Serialize(first.ToSnapshot(), RecordingJsonOptions.Default);
        string secondJson = JsonSerializer.Serialize(second.ToSnapshot(), RecordingJsonOptions.Default);

        Assert.Equal(firstJson, secondJson);
    }

    /// <summary>The given-up taxiways end with the runway exit: once it completes, the set is empty.</summary>
    [Fact]
    public void GivenUpTaxiways_AreClearedWhenTheRunwayExitCompletes()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        for (int t = 1; (t <= 180) && (arrival.Aircraft.Phases?.CurrentPhase is not RunwayExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayExitPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        arrival.Aircraft.Phases.GivenUpExitTaxiways.Add("W3");

        FlyToHoldingAfterExitWatched(arrival);

        Assert.Empty(arrival.Aircraft.Phases.GivenUpExitTaxiways);
    }

    /// <summary>
    /// <c>EXIT</c> repeated for the exit the aircraft is already instructed to take, while <c>EXIT … EXP</c> stands, is judged at the
    /// max-effort limit the crew was already given and keeps it: accepted, no "unable", the exit taken, still braking without delay.
    /// </summary>
    [Fact]
    public void RepeatedInstructionUnderAStandingExpedite_IsJudgedAtTheExpediteLimit_AndKeepsIt()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        AirportGroundLayout.CenterlineExitResult exit = RollUntil(
            arrival,
            () =>
                ExitWhere(
                    arrival,
                    candidate =>
                    {
                        ExitReachFacts reach = ReachOf(arrival.Aircraft, arrival.Runway, candidate);
                        return reach.NeedsMoreThan(firmRate + 1.0) && reach.MakeableWithin(expediteRate - 0.2);
                    }
                ),
            "an exit well between its firm and expedite rates"
        );
        string named = exit.Taxiway;

        CommandResult first = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named} EXP");
        Assert.True(first.Success, $"EXIT {named} EXP was refused: {first.Message}");
        arrival.Engine.TickOneSecond();
        ExitReachFacts afterATick = ReachOf(arrival.Aircraft, arrival.Runway, exit);
        Assert.True(
            afterATick.NeedsMoreThan(firmRate) && afterATick.MakeableWithin(expediteRate),
            $"{named} needs {afterATick.RequiredDecel:F2} kt/s a tick later, outside the firm-to-expedite band, so the case is not staged"
        );

        CommandResult repeat = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {named}");
        Assert.True(repeat.Success, $"EXIT {named} under a standing expedite was refused: {repeat.Message}");
        Assert.True(arrival.Aircraft.Ground.IsExpeditingExit, "the repeated EXIT cancelled the standing expedite");

        ExitFlight flight = FlyToHoldingAfterExitWatched(arrival);

        Assert.Empty(arrival.UnableCalls());
        Assert.True(string.Equals(named, flight.TakenTaxiway, StringComparison.OrdinalIgnoreCase), $"exited at {flight.TakenTaxiway}, not {named}");
    }

    // -- A late EXIT in the runway exit is judged with the expedite it will run under, and refused in the right words --

    /// <summary>
    /// A B738 in its runway exit on OAK 30, W6's route handed to its navigator and W5 — the exit before W6 — still ahead: the arrival,
    /// its exit phase and W5's connection.
    /// </summary>
    private sealed record LateExitStage(SoloArrival Arrival, RunwayExitPhase Phase, AirportGroundLayout.CenterlineExitResult Named);

    /// <summary>
    /// Stages a B738 committed to OAK 30's W6 in its runway exit, <paramref name="shortOfW5Ft"/> before W5's branch at a wheel speed
    /// from which W5 needs <paramref name="requiredDecel"/> kt/s, with the exit route rebuilt and the standing <c>EXIT W6</c> captured as
    /// the instruction it was committed under, so the next <c>EXIT</c> is a late change. Null when the OAK layout or runway is missing.
    /// </summary>
    private static LateExitStage? StageLateExitChange(double shortOfW5Ft, double requiredDecel)
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout("OAK");
        RunwayInfo? runway = NavigationDatabase.InstanceOrNull?.GetRunway("OAK", "30");
        if ((layout is null) || (runway is null))
        {
            return null;
        }

        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        AirportGroundLayout.CenterlineExitResult? w5 = ExitOf(layout, runway, threshold, "W5");
        AirportGroundLayout.CenterlineExitResult? w6 = ExitOf(layout, runway, threshold, "W6");
        Assert.NotNull(w5);
        Assert.NotNull(w6);
        double w5ToW6Nm = GeoMath.AlongTrackDistanceNm(w6.Value.Path[0].Position, w5.Value.Path[0].Position, runway.TrueHeading);
        Assert.True(w5ToW6Nm > 0, "W6's branch is not beyond W5's on runway 30, so the case is not staged");

        LatLon start = GeoMath.ProjectPoint(w5.Value.Path[0].Position, runway.TrueHeading.ToReciprocal(), shortOfW5Ft / GeoMath.FeetPerNm);
        double coast = CategoryPerformance.RolloutCoastSpeed(AircraftCategory.Jet);
        AircraftState aircraft = MakeLandedAircraftOfType("B738", start.Lat, start.Lon, runway.TrueHeading.Degrees, ias: coast);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Phases.RequestedExit = new ExitPreference { Taxiway = "W6" };
        aircraft.Ground.LayoutAirportId = "OAK";
        var dto = new RunwayExitPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 4.0,
            ReachedExitNode = true,
            ExitNodeId = w6.Value.HoldShort.Id,
            ExitTaxiway = w6.Value.Taxiway,
            RunwayId = runway.Designator,
            ExitSpeed = coast,
            TimeSinceLastLog = 0.0,
            RunwayHeadingDeg = runway.TrueHeading.Degrees,
            ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
            TurnStarted = false,
            ExitWaypointNodeIds = [.. w6.Value.Path.Select(node => node.Id)],
        };
        aircraft.Phases.Add(RunwayExitPhase.FromSnapshot(dto, layout));
        aircraft.Phases.Add(new HoldingAfterExitPhase());
        SoloArrival arrival = StartSoloEngineAtOak(groundData, aircraft, runway);

        // The first tick rebuilds W6's route and captures EXIT W6 as the instruction the exit was committed under.
        arrival.Engine.TickOneSecond();
        RunwayExitPhase phase = Assert.IsType<RunwayExitPhase>(arrival.Aircraft.Phases!.CurrentPhase);
        Assert.False(phase.IsOnCenterline, "the runway exit dropped W6's route on its first tick");
        Assert.Equal("W6", phase.ExitTaxiway);

        double turnOff = CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, w5.Value.ExitAngle);
        double toBranchNm = ReachOf(arrival.Aircraft, runway, w5.Value).ToBranchNm;
        Assert.True(toBranchNm > 0, "W5's branch is already behind the aircraft after the first tick, so the case is not staged");
        arrival.Aircraft.IndicatedAirspeed = Math.Sqrt((turnOff * turnOff) + (requiredDecel * 7200.0 * toBranchNm));
        return new LateExitStage(arrival, phase, w5.Value);
    }

    /// <summary>Asserts W5 needs more than the jet's firm rate and no more than its expedite rate from where the staged B738 is.</summary>
    private static void AssertW5IsBetweenFirmAndExpedite(LateExitStage stage)
    {
        ExitReachFacts reach = ReachOf(stage.Arrival.Aircraft, stage.Arrival.Runway, stage.Named);
        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        Assert.True(
            reach.NeedsMoreThan(firmRate) && reach.MakeableWithin(expediteRate - 0.2),
            $"W5 needs {reach.RequiredDecel:F2} kt/s, outside the firm-to-expedite band ({firmRate:F1}–{expediteRate:F1}), so the case is not staged"
        );
    }

    /// <summary>
    /// A late <c>EXIT W5 EXP</c> in the runway exit, with nothing standing, is judged at the max-effort limit it will run under: W5,
    /// makeable only past the firm rate, is accepted and taken.
    /// </summary>
    [Fact]
    public void LateExpeditedExitChange_MakeableOnlyAtTheExpediteLimit_IsAcceptedAndTaken()
    {
        LateExitStage? stage = StageLateExitChange(
            shortOfW5Ft: 2000.0,
            requiredDecel: CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet) + 0.8
        );
        if (stage is null)
        {
            return;
        }

        AssertW5IsBetweenFirmAndExpedite(stage);
        Assert.False(stage.Arrival.Aircraft.Ground.IsExpeditingExit);

        CommandResult result = stage.Arrival.Engine.SendCommand(stage.Arrival.Aircraft.Callsign, "EXIT W5 EXP");
        Assert.True(result.Success, $"EXIT W5 EXP was refused: {result.Message}");
        Assert.True(stage.Arrival.Aircraft.Ground.IsExpeditingExit, "EXIT W5 EXP left the expedite off");
        stage.Arrival.Engine.TickOneSecond();
        Assert.Equal("W5", stage.Phase.ExitTaxiway);

        ExitFlight flight = FlyToHoldingAfterExitWatched(stage.Arrival);

        Assert.True(string.Equals("W5", flight.TakenTaxiway, StringComparison.OrdinalIgnoreCase), $"exited at {flight.TakenTaxiway}, not W5");
    }

    /// <summary>
    /// A late <c>EXIT W5</c> — a new taxiway, no EXP — under a standing <c>EXP</c> is judged at the firm rate it will run under: W5,
    /// makeable only past that rate, is refused up front with the crew's "unable W5", the committed exit kept and the expedite still
    /// standing — never accepted, read back and dropped a tick later.
    /// </summary>
    [Fact]
    public void LateExitChangeWithoutExpedite_UnderAStandingExpedite_IsJudgedAtTheFirmRate_AndRefusedUpFront()
    {
        LateExitStage? stage = StageLateExitChange(
            shortOfW5Ft: 2000.0,
            requiredDecel: CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet) + 0.8
        );
        if (stage is null)
        {
            return;
        }

        AssertW5IsBetweenFirmAndExpedite(stage);
        CommandResult expedite = stage.Arrival.Engine.SendCommand(stage.Arrival.Aircraft.Callsign, "EXP");
        Assert.True(expedite.Success, $"EXP was refused: {expedite.Message}");
        Assert.True(stage.Arrival.Aircraft.Ground.IsExpeditingExit, "EXP did not set the standing expedite");

        CommandResult result = stage.Arrival.Engine.SendCommand(stage.Arrival.Aircraft.Callsign, "EXIT W5");

        Assert.False(result.Success, $"EXIT W5 under a standing expedite was accepted: {result.Message}");
        Assert.Equal("unable W5.", result.Message);
        Assert.Equal("unable W5.", result.PilotUnable?.Terminal);
        Assert.Equal("W6", stage.Phase.ExitTaxiway);
        Assert.Equal("W6", stage.Arrival.Aircraft.Phases!.RequestedExit?.Taxiway);
        Assert.True(stage.Arrival.Aircraft.Ground.IsExpeditingExit, "the refused EXIT cancelled the standing expedite");
        stage.Arrival.Engine.TickOneSecond();
        Assert.Equal("W6", stage.Phase.ExitTaxiway);
    }

    /// <summary>
    /// The runway exit's refusal of a late <c>EXIT</c> says which it is: "unable W5" for a connection that is ahead but past the limit
    /// the crew will brake at, "unable, no C1 ahead" for a taxiway with no connection ahead on this runway (C1 is an OAK 28R exit).
    /// </summary>
    [Fact]
    public void LateExitChangeRefusals_SayUnableForAnExitAhead_AndNoExitAheadForOneThatIsNot()
    {
        LateExitStage? stage = StageLateExitChange(
            shortOfW5Ft: 2000.0,
            requiredDecel: CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet) + 0.8
        );
        if (stage is null)
        {
            return;
        }

        AssertW5IsBetweenFirmAndExpedite(stage);

        CommandResult pastTheLimit = stage.Arrival.Engine.SendCommand(stage.Arrival.Aircraft.Callsign, "EXIT W5");
        CommandResult notAhead = stage.Arrival.Engine.SendCommand(stage.Arrival.Aircraft.Callsign, "EXIT C1");

        Assert.False(pastTheLimit.Success, $"EXIT W5 past the firm rate was accepted: {pastTheLimit.Message}");
        Assert.Equal("unable W5.", pastTheLimit.Message);
        Assert.Equal("unable W5.", pastTheLimit.PilotUnable?.Terminal);
        Assert.False(notAhead.Success, $"EXIT C1 was accepted on runway 30: {notAhead.Message}");
        Assert.Equal("Unable, no C1 ahead", notAhead.Message);
        Assert.Equal("unable, no C1 ahead.", notAhead.PilotUnable?.Terminal);
        Assert.Equal("W6", stage.Phase.ExitTaxiway);
    }

    /// <summary>
    /// Under LAHSO a named exit that is ahead but beyond the hold-short point is refused with the crew's plain "unable {twy}": "no
    /// {twy} ahead" is for a taxiway with no connection ahead on the runway at all.
    /// </summary>
    [Fact]
    public void LahsoNamedExitBeyondTheHoldShortPoint_IsRefusedAsUnable_NotAsNoExitAhead()
    {
        SoloArrival? arrival = SpawnSolo("SFO", "28R", "C172");
        if (arrival is null)
        {
            return;
        }

        CommandResult lahso = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, "LAHSO 1L");
        Assert.True(lahso.Success, $"LAHSO 1L was refused: {lahso.Message}");
        RollUntil(arrival, () => arrival.Aircraft.IsOnGround ? true : (bool?)null, "touchdown");

        LahsoTarget? target = arrival.Aircraft.Phases!.LahsoHoldShort;
        Assert.NotNull(target);
        LatLon threshold = LandingThreshold.Resolve(arrival.Runway, arrival.Aircraft.Ground.Layout!);
        double beyondNm = target.DistFromThresholdNm + (100.0 / GeoMath.FeetPerNm);
        AirportGroundLayout.CenterlineExitResult? beyond = ExitWhere(
            arrival,
            exit => GeoMath.AlongTrackDistanceNm(exit.Path[0].Position, threshold, arrival.Runway.TrueHeading) > beyondNm
        );
        Assert.True(beyond is not null, "no exit of 28R lies beyond the 1L hold-short point");

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {beyond.Value.Taxiway}");

        Assert.False(exitResult.Success, $"EXIT {beyond.Value.Taxiway} beyond the hold-short point was accepted: {exitResult.Message}");
        Assert.Equal($"unable {beyond.Value.Taxiway}.", exitResult.Message);
    }

    // -- One reachability test for a named exit: command time and rollout --

    /// <summary>
    /// Where an exit stands against the aircraft's speed: the along-track distance to its branch, whether the indicated airspeed
    /// is already within <see cref="RolloutBraking.TurnOffSpeedToleranceKts"/> of its turn-off speed, and the braking the ground
    /// speed needs to make that turn-off speed by the branch (infinite at or past the branch).
    /// </summary>
    private readonly record struct ExitReachFacts(double ToBranchNm, bool SlowEnoughByIas, double RequiredDecel)
    {
        public bool NeedsMoreThan(double limit) => (ToBranchNm > 0) && !SlowEnoughByIas && (RequiredDecel > limit);

        public bool MakeableWithin(double limit) => (ToBranchNm > 0) && (SlowEnoughByIas || (RequiredDecel <= limit));
    }

    private static ExitReachFacts ReachOf(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout.CenterlineExitResult exit)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double turnOff = CategoryPerformance.ExitTurnOffSpeed(category, exit.ExitAngle);
        double toBranchNm = GeoMath.AlongTrackDistanceNm(exit.Path[0].Position, aircraft.Position, runway.TrueHeading);
        double required =
            toBranchNm > 0 ? RolloutBraking.RequiredDecelKtsPerSec(aircraft.GroundSpeed, turnOff, toBranchNm, category) : double.PositiveInfinity;
        return new ExitReachFacts(toBranchNm, aircraft.IndicatedAirspeed <= turnOff + RolloutBraking.TurnOffSpeedToleranceKts, required);
    }

    /// <summary>The nearest exit connection, on either side and of any taxiway, for which <paramref name="pick"/> holds.</summary>
    private static AirportGroundLayout.CenterlineExitResult? ExitWhere(
        SoloArrival arrival,
        Func<AirportGroundLayout.CenterlineExitResult, bool> pick
    ) =>
        arrival.Aircraft.IsOnGround
            ? arrival.Aircraft.Ground.Layout!.FindOnSidePreferredExit(
                arrival.Aircraft.Position.Lat,
                arrival.Aircraft.Position.Lon,
                arrival.Runway.TrueHeading,
                arrival.Runway.Designator,
                preference: null,
                sidePref: null,
                excludeBranchPoints: null,
                excludeHoldShortNodes: null,
                filter: exit => pick(exit) ? AirportGroundLayout.CandidateVerdict.Accept : AirportGroundLayout.CandidateVerdict.Skip,
                maxIterations: AirportGroundLayout.DefaultMaxIterations
            )
            : null;

    /// <summary>Rolls the arrival out uninstructed until <paramref name="find"/> returns something, while it is still in its landing roll.</summary>
    private static T RollUntil<T>(SoloArrival arrival, Func<T?> find, string what)
        where T : struct
    {
        T? found = null;
        for (int t = 1; (t <= 180) && (found is null) && (arrival.Aircraft.Phases?.CurrentPhase is not RunwayExitPhase); t++)
        {
            arrival.Engine.TickOneSecond();
            found = arrival.Aircraft.IsOnGround ? find() : null;
        }

        Assert.True(found is not null, $"the {arrival.Aircraft.AircraftType}'s rollout never reached {what}");
        Assert.IsType<LandingPhase>(arrival.Aircraft.Phases?.CurrentPhase);
        return found.Value;
    }

    /// <summary>
    /// <c>EXIT … EXP</c> for an exit the C172 could make only by braking past its max-effort (expedite) rate is refused up front,
    /// with no "without delay" readback and no preference kept for it.
    /// </summary>
    [Fact]
    public void ExpeditedInstructedExitPastTheExpediteRate_IsRefusedUpFront()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("C172");
        if (arrival is null)
        {
            return;
        }

        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Piston);
        AirportGroundLayout.CenterlineExitResult tooClose = RollUntil(
            arrival,
            () => ExitWhere(arrival, exit => ReachOf(arrival.Aircraft, arrival.Runway, exit).NeedsMoreThan(expediteRate)),
            "an exit beyond its expedite rate"
        );
        arrival.Calls.Clear();

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {tooClose.Taxiway} EXP");
        arrival.Engine.TickOneSecond();

        Assert.False(exitResult.Success, $"EXIT {tooClose.Taxiway} EXP was accepted: {exitResult.Message}");
        Assert.Null(arrival.Aircraft.Phases!.RequestedExit);
        Assert.DoesNotContain(arrival.Calls, c => c.Message.Contains("without delay", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><c>EXIT … EXP</c> for an exit a B738 can make braking past its firm rate but within its expedite rate is accepted.</summary>
    [Fact]
    public void ExpeditedInstructedExitBeyondFirmWithinExpedite_IsAccepted()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        double firmRate = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double expediteRate = CategoryPerformance.ExpediteExitDecelRate(AircraftCategory.Jet);
        AirportGroundLayout.CenterlineExitResult exit = RollUntil(
            arrival,
            () =>
                ExitWhere(
                    arrival,
                    candidate =>
                    {
                        ExitReachFacts reach = ReachOf(arrival.Aircraft, arrival.Runway, candidate);
                        return reach.NeedsMoreThan(firmRate) && reach.MakeableWithin(expediteRate - 0.2);
                    }
                ),
            "an exit between its firm and expedite rates"
        );

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {exit.Taxiway} EXP");

        Assert.True(exitResult.Success, $"EXIT {exit.Taxiway} EXP was refused: {exitResult.Message}");
        Assert.Equal(exit.Taxiway, arrival.Aircraft.Phases!.RequestedExit?.Taxiway);
    }

    /// <summary>
    /// <c>EXIT</c> naming a taxiway whose nearest connection is at or just behind the aircraft (inside the centerline search's
    /// look-behind) and which has no other connection ahead is refused as no such exit ahead, not read back.
    /// </summary>
    [Fact]
    public void NamedExitWhoseOnlyConnectionIsJustBehind_IsRefusedAsNoExitAhead()
    {
        SoloArrival? arrival = SpawnSoloOnOak30("B738");
        if (arrival is null)
        {
            return;
        }

        AirportGroundLayout layout = arrival.Aircraft.Ground.Layout!;
        bool OnlyConnection(AirportGroundLayout.CenterlineExitResult exit) =>
            layout.FindOnSidePreferredExit(
                arrival.Aircraft.Position.Lat,
                arrival.Aircraft.Position.Lon,
                arrival.Runway.TrueHeading,
                arrival.Runway.Designator,
                new ExitPreference { Taxiway = exit.Taxiway },
                sidePref: null,
                excludeBranchPoints: null,
                excludeHoldShortNodes: [exit.HoldShort.Id],
                filter: null,
                maxIterations: AirportGroundLayout.DefaultMaxIterations
            )
                is null;

        AirportGroundLayout.CenterlineExitResult behind = RollUntil(
            arrival,
            () => ExitWhere(arrival, exit => (ReachOf(arrival.Aircraft, arrival.Runway, exit).ToBranchNm <= 0) && OnlyConnection(exit)),
            "an exit connection just behind it"
        );

        CommandResult exitResult = arrival.Engine.SendCommand(arrival.Aircraft.Callsign, $"EXIT {behind.Taxiway}");

        Assert.False(exitResult.Success, $"EXIT {behind.Taxiway} was accepted with its branch behind the aircraft: {exitResult.Message}");
        Assert.Contains($"no {behind.Taxiway} ahead", exitResult.Message);
    }

    // -- A taxiway with two bars on the same side: a passed connection does not hide the one ahead --

    /// <summary>
    /// SMF 17L: taxiway D meets the runway at the threshold (bar 76, from centerline nodes 63, 428 and 429) and again 8,440 ft
    /// down (bar 77, from 68, 438 and 439), with D5, D7 and D9 (bar 80) between them. A B738 ten feet past node 63 still has the
    /// first connection inside the centerline walk's look-behind, where it is judged at or behind: the state the
    /// passed-connection re-search exists for. <paramref name="occupied"/> is the tick's occupied hold-short set.
    /// </summary>
    private static (LandingPhase Phase, PhaseContext Ctx)? StageB738JustPastSmf17LThresholdD(ExitPreference? requested, HashSet<int>? occupied)
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SMF");
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SMF", "17L");
        if ((layout is null) || (runway is null))
        {
            return null;
        }

        Assert.Equal(GroundNodeType.RunwayHoldShort, layout.Nodes[76].Type);
        Assert.Equal(GroundNodeType.RunwayHoldShort, layout.Nodes[77].Type);
        LatLon position = GeoMath.ProjectPoint(layout.Nodes[63].Position, runway.TrueHeading, 10.0 / GeoMath.FeetPerNm);
        AircraftState aircraft = MakeLandedAircraftOfType("B738", position.Lat, position.Lon, runway.TrueHeading.Degrees, ias: 130);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Phases.RequestedExit = requested;
        aircraft.Ground.Layout = layout;
        PhaseContext ctx = new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            GroundLayout = layout,
            Logger = NullLogger.Instance,
            OccupiedHoldShortNodes = occupied,
        };

        var phase = new LandingPhase();
        phase.OnStart(ctx);
        return (phase, ctx);
    }

    /// <summary>
    /// Uninstructed, with D9's bar occupied: the only forward exit left is D's second bar, which the search reaches only by
    /// setting the passed first bar aside and searching again. Without that it would take the 110° back-exit D7 at the firm rate.
    /// </summary>
    [Fact]
    public void UninstructedRollout_JustPastATaxiwaysFirstBar_StillFindsItsSecondBarAhead()
    {
        if (StageB738JustPastSmf17LThresholdD(requested: null, occupied: [80]) is not { } staged)
        {
            return;
        }

        staged.Phase.OnTick(staged.Ctx);

        ResolvedExitInfo candidate = Assert.IsType<ResolvedExitInfo>(staged.Phase.CandidateExit);
        Assert.Equal("D", candidate.TaxiwayName);
        Assert.Equal(77, candidate.HoldShortNode.Id);
    }

    /// <summary>
    /// <c>EXIT D</c> ten feet past D's first bar is judged on its second bar: the rollout resolves that connection, with a real
    /// path to it, and the up-front check agrees that D is ahead.
    /// </summary>
    [Fact]
    public void InstructedExit_JustPastItsFirstBar_IsResolvedAtItsSecondBarAhead()
    {
        var requested = new ExitPreference { Taxiway = "D" };
        if (StageB738JustPastSmf17LThresholdD(requested, occupied: null) is not { } staged)
        {
            return;
        }

        staged.Phase.OnTick(staged.Ctx);

        ResolvedExitInfo candidate = Assert.IsType<ResolvedExitInfo>(staged.Phase.CandidateExit);
        Assert.Equal("D", candidate.TaxiwayName);
        Assert.Equal(77, candidate.HoldShortNode.Id);
        Assert.True(candidate.Path.Count >= 2, "the candidate carries a one-node path the runway exit cannot drive");
        Assert.True(staged.Phase.EvaluateAndApplyNamedExitInstruction(staged.Ctx.Aircraft, requested, expedite: false).Allowed);
    }

    // -- No usable exit: stop on the remaining runway --

    /// <summary>
    /// The no-exit stop's centroid margin before the end of the landing distance (ft), stated here rather than read from the
    /// production constant so the test pins the number.
    /// </summary>
    private const double NoExitRunwayEndMarginFt = 300.0;

    /// <summary>How far short of the stop point (ft) the pin test still counts as stopping at it.</summary>
    private const double StopPlanToleranceFt = 150.0;

    /// <summary>How close to the stop point (ft) the case-table rows put the stop.</summary>
    private const double StopPointToleranceFt = 10.0;

    /// <summary>How long (s) a run is watched after the stop for a second call or a late move.</summary>
    private const int AfterStopWatchSeconds = 30;

    private sealed record NoExitStaging(
        SimulationEngine Engine,
        AircraftState Aircraft,
        RunwayInfo Runway,
        AirportGroundLayout Layout,
        LatLon Threshold,
        double StopPointFt,
        List<GroundNode> HoldShorts
    )
    {
        public double AlongFt(LatLon position) => GeoMath.AlongTrackDistanceNm(position, Threshold, Runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    /// <summary>What a no-exit run did: where it went, how hard it braked, when it called and when it stopped.</summary>
    private sealed class NoExitRun
    {
        public double MaxAlongFt { get; set; } = double.MinValue;
        public double? StopAlongFt { get; set; }
        public int? StopT { get; set; }
        public double MaxBrakingRate { get; set; }
        public List<int> CallTimes { get; } = [];
        public List<string> Warnings { get; } = [];
        public int? LeftAt { get; set; }
        public int? CommittedHoldShortId { get; set; }

        public string Summary(double stopPointFt) =>
            $"stop {StopAlongFt?.ToString("F0", CultureInfo.InvariantCulture) ?? "none"} ft at "
            + $"t={StopT?.ToString(CultureInfo.InvariantCulture) ?? "-"}, max along {MaxAlongFt:F0} ft, stop point "
            + $"{stopPointFt:F0} ft, max braking {MaxBrakingRate:F2} kt/s, calls at [{string.Join(",", CallTimes)}], "
            + $"left at {LeftAt?.ToString(CultureInfo.InvariantCulture) ?? "-"}";
    }

    /// <summary>
    /// An arrival on a one-mile final cleared to land on <paramref name="airport"/> <paramref name="runwayDesignator"/>, with an
    /// aircraft holding after exit at every hold-short of the runway, so it has no exit it can take.
    /// </summary>
    private static NoExitStaging? StageEveryExitOccupied(string airport, string runwayDesignator, string aircraftType, string callsign)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand(airport, runwayDesignator, aircraftType, callsign, 1.0);
        if (spawned is null)
        {
            return null;
        }

        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = spawned;
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout(airport);
        if (layout is null)
        {
            return null;
        }

        List<GroundNode> holdShorts = layout.GetRunwayHoldShortNodes(runwayDesignator);
        if (holdShorts.Count == 0)
        {
            return null;
        }

        foreach (GroundNode holdShort in holdShorts)
        {
            engine.World.AddAircraft(MakeHoldingAfterExitBlocker(runway, layout, holdShort));
        }

        double stopPointFt = ForcedLandingProfile.LandingDistanceFt(runway, layout) - NoExitRunwayEndMarginFt;
        return new NoExitStaging(engine, aircraft, runway, layout, LandingThreshold.Resolve(runway, layout), stopPointFt, holdShorts);
    }

    /// <summary>
    /// Ticks <paramref name="staging"/> until the arrival has been stopped for <see cref="AfterStopWatchSeconds"/> or has left the
    /// runway, recording the run. <paramref name="onTick"/> runs each second the arrival is on the runway.
    /// </summary>
    private static NoExitRun RunNoExitLanding(NoExitStaging staging, Action<int, NoExitRun>? onTick = null)
    {
        var run = new NoExitRun();
        int t = 0;
        staging.Engine.PilotSpeechEmitted += (cs, text) =>
        {
            if ((cs == staging.Aircraft.Callsign) && text.TerminalForRpo.Contains("unable to exit", StringComparison.OrdinalIgnoreCase))
            {
                run.CallTimes.Add(t);
            }
        };
        staging.Engine.WarningEmitted += (cs, text) =>
        {
            if (cs != staging.Aircraft.Callsign)
            {
                return;
            }

            // Without the RPO pilot-speech display the pilot's line reaches the instructor as a warning.
            run.Warnings.Add(text);
            if (text.Contains("unable to exit", StringComparison.OrdinalIgnoreCase))
            {
                run.CallTimes.Add(t);
            }
        };

        for (t = 1; t <= 420; t++)
        {
            staging.Engine.TickOneSecond();
            AircraftState aircraft = staging.Aircraft;
            if (aircraft.Phases?.CurrentPhase is RunwayExitPhase { TargetHoldShortNodeId: { } committed })
            {
                run.CommittedHoldShortId ??= committed;
            }

            if (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or TaxiingPhase)
            {
                run.LeftAt = t;
                break;
            }

            if ((run.StopT is { } stopT) && (t > stopT + AfterStopWatchSeconds))
            {
                break;
            }

            if (!aircraft.IsOnGround || (aircraft.Phases?.CurrentPhase is not (LandingPhase or RunwayExitPhase)))
            {
                continue;
            }

            double alongFt = staging.AlongFt(aircraft.Position);
            run.MaxAlongFt = Math.Max(run.MaxAlongFt, alongFt);
            if ((run.StopT is null) && (aircraft.GroundSpeed >= 1.0) && (aircraft.Targets.DesiredDecelRate is { } rate))
            {
                run.MaxBrakingRate = Math.Max(run.MaxBrakingRate, rate);
            }

            if ((run.StopT is null) && (aircraft.GroundSpeed < 1.0))
            {
                run.StopT = t;
                run.StopAlongFt = alongFt;
            }

            onTick?.Invoke(t, run);
        }

        return run;
    }

    /// <summary>
    /// Outside LAHSO, a rollout whose every exit hold-short is already claimed has no exit to take. The arrival (a CRJ9 touching down
    /// at 140 kt about 1,250 ft along OAK 28R) plans its stop on the remaining runway: it never passes the stop point 300 ft before
    /// the end of the landing distance and stops close to it, not mid-runway. The crew's one "unable to exit" call goes out while the
    /// aircraft is still braking to that stop (AIM 4-3-21.a: approval before stopping on the runway), and no exit is taken.
    /// </summary>
    [Fact]
    public void Rollout_WithEveryExitHoldShortOccupied_StopsOnTheRemainingRunway()
    {
        if (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST001") is not { } staging)
        {
            return;
        }

        NoExitRun run = RunNoExitLanding(staging);
        string summary = run.Summary(staging.StopPointFt);

        Assert.True(run.LeftAt is null, $"the arrival took an exit whose hold-short was occupied: {summary}");
        Assert.True(run.StopAlongFt is not null, $"never stopped on the runway: {summary}");
        Assert.True(run.MaxAlongFt <= staging.StopPointFt + StopPointToleranceFt, $"rolled past the no-exit stop point: {summary}");
        Assert.True(run.StopAlongFt >= staging.StopPointFt - StopPlanToleranceFt, $"stopped well short of its planned stop point: {summary}");
        int callT = Assert.Single(run.CallTimes);
        Assert.True(callT < run.StopT, $"the unable-to-exit call came only once stopped: {summary}");

        // The instructor is told as the final stop begins, while the aircraft is still rolling.
        Assert.Contains(run.Warnings, w => w.Contains("TST001 stopping on RWY 28R", StringComparison.Ordinal));
    }

    /// <summary>
    /// The case table's no-exit rows for each category, on OAK 28R with every hold-short occupied: the runway-end stop point binds
    /// (the last exit's turn-in lies past it), and the distance allows a stop there without braking harder than the category's firm
    /// rate, so the arrival stops at that point and never brakes past firm.
    /// </summary>
    [Theory]
    [InlineData("CRJ9", AircraftCategory.Jet)]
    [InlineData("DH8D", AircraftCategory.Turboprop)]
    [InlineData("C172", AircraftCategory.Piston)]
    public void NoExitRollout_EveryExitOccupied_StopsAtTheRunwayEndStopPointWithinFirmBraking(string aircraftType, AircraftCategory category)
    {
        if (StageEveryExitOccupied("OAK", "28R", aircraftType, "TST002") is not { } staging)
        {
            return;
        }

        Assert.Equal(category, AircraftCategorization.Categorize(aircraftType));
        NoExitRun run = RunNoExitLanding(staging);
        string summary = run.Summary(staging.StopPointFt);

        Assert.True(run.LeftAt is null, $"took an occupied exit: {summary}");
        Assert.True(run.StopAlongFt is not null, $"never stopped on the runway: {summary}");
        Assert.True(Math.Abs(run.StopAlongFt!.Value - staging.StopPointFt) <= StopPointToleranceFt, $"did not stop at the stop point: {summary}");
        Assert.True(run.MaxAlongFt <= staging.StopPointFt + StopPointToleranceFt, $"rolled past the stop point: {summary}");
        Assert.True(run.MaxBrakingRate <= CategoryPerformance.FirmBrakingRate(category) + 1e-9, $"braked past firm: {summary}");
        Assert.Single(run.CallTimes);
    }

    /// <summary>
    /// An exit that frees while the arrival rolls toward its no-exit stop at the standard-exit speed is taken (the per-tick search,
    /// reachable at no more than firm): a C172 on OAK 28R with every hold-short occupied, one bar well ahead freed once it is rolling
    /// at 12 kt, turns off there, and the crew makes no "unable to exit" call.
    /// </summary>
    [Fact]
    public void NoExitRollout_ExitFreesAheadWhileRollingAtStandardExitSpeed_IsTaken()
    {
        if (StageEveryExitOccupied("OAK", "28R", "C172", "TST004") is not { } staging)
        {
            return;
        }

        double plateauKts = CategoryPerformance.StandardExitSpeed(AircraftCategory.Piston);
        int? freedId = null;
        NoExitRun run = RunNoExitLanding(
            staging,
            (t, _) =>
            {
                if ((freedId is not null) || (staging.Aircraft.IndicatedAirspeed > plateauKts + 0.5))
                {
                    return;
                }

                double alongFt = staging.AlongFt(staging.Aircraft.Position);
                GroundNode? ahead = staging
                    .HoldShorts.Where(n => staging.AlongFt(n.Position) > alongFt + 800.0)
                    .OrderBy(n => staging.AlongFt(n.Position))
                    .FirstOrDefault();
                if (ahead is not null)
                {
                    freedId = ahead.Id;
                    staging.Engine.World.RemoveAircraft($"BLK{ahead.Id}");
                }
            }
        );
        string summary = run.Summary(staging.StopPointFt);

        Assert.True(freedId is not null, $"never rolled at {plateauKts} kt with a bar 800 ft ahead to free: {summary}");
        Assert.True(run.LeftAt is not null, $"never took the freed exit: {summary}");
        Assert.Equal(freedId, run.CommittedHoldShortId);
        Assert.Empty(run.CallTimes);
    }

    /// <summary>
    /// The once-only "unable to exit" call survives a snapshot restore made between the call and the stop: the restored arrival
    /// finishes its stop and the runway exit after it without calling again.
    /// </summary>
    [Fact]
    public void NoExitRollout_RestoredBetweenTheCallAndTheStop_DoesNotCallAgain()
    {
        if (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST005") is not { } staging)
        {
            return;
        }

        string callsign = staging.Aircraft.Callsign;
        List<int> calls = [];
        int t = 0;
        staging.Engine.PilotSpeechEmitted += (cs, text) =>
        {
            if ((cs == callsign) && text.TerminalForRpo.Contains("unable to exit", StringComparison.OrdinalIgnoreCase))
            {
                calls.Add(t);
            }
        };
        staging.Engine.WarningEmitted += (cs, text) =>
        {
            if ((cs == callsign) && text.Contains("unable to exit", StringComparison.OrdinalIgnoreCase))
            {
                calls.Add(t);
            }
        };

        bool restored = false;
        int? stoppedAt = null;
        for (t = 1; (t <= 420) && ((stoppedAt is null) || (t <= stoppedAt + AfterStopWatchSeconds)); t++)
        {
            staging.Engine.TickOneSecond();
            AircraftState aircraft = staging.Engine.FindAircraft(callsign)!;
            if (!restored && (calls.Count == 1) && (aircraft.GroundSpeed >= 1.0))
            {
                staging.Engine.RestoreFromSnapshot(staging.Engine.CaptureSnapshot());
                restored = true;
                continue;
            }

            if (restored && (stoppedAt is null) && (aircraft.GroundSpeed < 1.0))
            {
                stoppedAt = t;
            }
        }

        Assert.True(restored, $"never called while still rolling (calls at [{string.Join(",", calls)}])");
        Assert.True(stoppedAt is not null, "never stopped after the restore");
        Assert.Single(calls);
    }

    /// <summary>The slowest the arrival rolls (kt) when an out-of-reach row frees the bar ahead of it.</summary>
    private const double OutOfReachMinSpeedKts = 90.0;

    /// <summary>How far ahead (ft) the bar an out-of-reach row frees lies: too close to slow for at firm from 90 kt.</summary>
    private const double OutOfReachMinAheadFt = 200.0;

    private const double OutOfReachMaxAheadFt = 700.0;

    /// <summary>
    /// The occupied bar an out-of-reach row frees, or null while there is none to free: the arrival is under the no-exit stop in its
    /// rollout (no candidate, its speed target at or below the standard-exit speed) still at <see cref="OutOfReachMinSpeedKts"/> or
    /// more, and the bar lies <see cref="OutOfReachMinAheadFt"/> to <see cref="OutOfReachMaxAheadFt"/> ahead of it.
    /// </summary>
    private static GroundNode? OutOfReachBarToFree(NoExitStaging staging, AircraftState aircraft)
    {
        bool underTheStop =
            aircraft.IsOnGround
            && (aircraft.Phases?.CurrentPhase is LandingPhase { CurrentState: LandingPhase.State.Rollout, CandidateExit: null })
            && (aircraft.GroundSpeed >= OutOfReachMinSpeedKts)
            && (aircraft.Targets.TargetSpeed is { } target)
            && (target <= CategoryPerformance.StandardExitSpeed(AircraftCategorization.Categorize(aircraft.AircraftType)));
        if (!underTheStop)
        {
            return null;
        }

        double alongFt = staging.AlongFt(aircraft.Position);
        return staging
            .HoldShorts.Where(n => staging.AlongFt(n.Position) - alongFt is >= OutOfReachMinAheadFt and <= OutOfReachMaxAheadFt)
            .OrderBy(n => staging.AlongFt(n.Position))
            .FirstOrDefault();
    }

    /// <summary>The hold-short <paramref name="aircraft"/> plans for (its rollout's candidate) or has committed to (its runway exit).</summary>
    private static int? PlannedHoldShortId(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            LandingPhase { CandidateExit: { } candidate } => candidate.HoldShortNode.Id,
            RunwayExitPhase { TargetHoldShortNodeId: { } committed } => committed,
            _ => null,
        };

    /// <summary>
    /// An exit that frees while the arrival is under the no-exit stop, too close to slow for at the firm rate, is ignored (O5): a
    /// CRJ9 on OAK 28R with every hold-short occupied, one bar 200-700 ft ahead freed while it still rolls at 90 kt or more, never
    /// plans for that exit or commits to it, still stops on the runway, and makes its one "unable to exit" call.
    /// </summary>
    [Fact]
    public void NoExitRollout_ExitFreesOutOfReachMidStop_IsIgnored()
    {
        if (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST006") is not { } staging)
        {
            return;
        }

        int? freedId = null;
        List<string> plannedFreed = [];
        NoExitRun run = RunNoExitLanding(
            staging,
            (t, _) =>
            {
                if ((freedId is not null) && (PlannedHoldShortId(staging.Aircraft) == freedId))
                {
                    plannedFreed.Add($"t={t} {staging.Aircraft.Phases?.CurrentPhase?.Name}");
                }

                if ((freedId is null) && (OutOfReachBarToFree(staging, staging.Aircraft) is { } bar))
                {
                    freedId = bar.Id;
                    staging.Engine.World.RemoveAircraft($"BLK{bar.Id}");
                }
            }
        );
        string summary = run.Summary(staging.StopPointFt);

        Assert.True(freedId is not null, $"never rolled under the no-exit stop at {OutOfReachMinSpeedKts} kt with a bar to free: {summary}");
        Assert.True(plannedFreed.Count == 0, $"planned for the exit freed out of reach: {string.Join("; ", plannedFreed)}; {summary}");
        Assert.True(run.LeftAt is null, $"left the runway: {summary}");
        Assert.True(run.StopAlongFt is not null, $"never stopped on the runway: {summary}");
        Assert.Single(run.CallTimes);
    }

    /// <summary>
    /// The row above with the world snapshotted once the no-exit stop has engaged and before the exit frees, and restored into a fresh
    /// world: the restored arrival ignores the exit freeing out of reach as the live one does, and the two runs roll, stop and change
    /// phase tick for tick alike.
    /// </summary>
    [Fact]
    public void NoExitRollout_RestoredMidStop_IgnoresAnExitFreeingOutOfReachAsLive()
    {
        if (
            (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST007") is not { } live)
            || (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST007") is not { } restored)
        )
        {
            return;
        }

        GroundNode? bar = null;
        for (int t = 1; (t <= 420) && (bar is null); t++)
        {
            live.Engine.TickOneSecond();
            bar = OutOfReachBarToFree(live, live.Aircraft);
        }

        Assert.True(bar is not null, $"never rolled under the no-exit stop at {OutOfReachMinSpeedKts} kt with a bar to free");
        restored.Engine.RestoreFromSnapshot(ThroughJson(live.Engine.CaptureSnapshot()));
        live.Engine.World.RemoveAircraft($"BLK{bar.Id}");
        restored.Engine.World.RemoveAircraft($"BLK{bar.Id}");

        int? stoppedAt = null;
        for (int t = 1; (t <= 420) && ((stoppedAt is null) || (t <= stoppedAt + AfterStopWatchSeconds)); t++)
        {
            live.Engine.TickOneSecond();
            restored.Engine.TickOneSecond();
            AircraftState liveAircraft = live.Engine.FindAircraft("TST007")!;
            AircraftState restoredAircraft = restored.Engine.FindAircraft("TST007")!;
            Assert.True(PlannedHoldShortId(liveAircraft) != bar.Id, $"t={t}: the live run planned for the exit freed out of reach");
            Assert.True(PlannedHoldShortId(restoredAircraft) != bar.Id, $"t={t}: the restored run planned for the exit freed out of reach");

            string liveState = RolloutState(liveAircraft, t);
            string restoredState = RolloutState(restoredAircraft, t);
            Assert.True(
                liveState == restoredState,
                $"diverged:{Environment.NewLine}live     {liveState}{Environment.NewLine}restored {restoredState}"
            );
            if (liveAircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or TaxiingPhase)
            {
                break;
            }

            stoppedAt ??= liveAircraft.GroundSpeed < 1.0 ? t : null;
        }

        Assert.True(stoppedAt is not null, "the live run never stopped on the runway");
    }

    /// <summary><paramref name="aircraft"/>'s position, heading, ground speed and phase at full precision, for a tick-for-tick compare.</summary>
    private static string RolloutState(AircraftState aircraft, int t) =>
        $"t={t} {aircraft.Position.Lat:R},{aircraft.Position.Lon:R} hdg={aircraft.TrueHeading.Degrees:R} gs={aircraft.GroundSpeed:R} "
        + $"{aircraft.Phases?.CurrentPhase?.Name} hs={PlannedHoldShortId(aircraft)}";

    /// <summary>
    /// The no-exit stop the last exit's stop point governs holds there (the stop point stays 50 ft short of that exit's turn-entry
    /// point while the aircraft is at or below the standard-exit speed and firm braking still stops it before that turn-entry
    /// point), all the way to a stop: a
    /// jet slowing from 30 kt toward a last exit whose stop point lies well before the runway-end one, fed back its own speed target
    /// and rate at 4 Hz, never has its stop point jump to the runway end, even once it rolls a little past the stop point. No
    /// staging in this class puts the last exit's stop point before the runway-end one (OAK 28R's last turn-in lies past it), so
    /// the plan is fed the along-track and speed sequence directly.
    /// </summary>
    [Fact]
    public void NoExitStopPlan_LastExitStopPoint_HoldsThroughTheStop()
    {
        const double LandingDistanceFt = 10_000.0;
        const double LastTurnEntryAlongFt = 7_000.0;
        const double NoseOffsetFt = 60.0;
        const double DeltaSeconds = 0.25;
        const double FtPerSecPerKt = GeoMath.FeetPerNm / 3600.0;
        double exitStopFt = LastTurnEntryAlongFt - NoExitStopPlan.LastExitSetbackFt;
        Assert.True(exitStopFt < LandingDistanceFt - NoExitRunwayEndMarginFt);

        double speedKts = 30.0;
        double alongFt = 4_000.0;
        int step = 0;
        for (; (step < 4 * 600) && (speedKts > 0); step++)
        {
            NoExitStopPlan.StopStep plan = NoExitStopPlan.Compute(
                AircraftCategory.Jet,
                speedKts,
                alongFt,
                new NoExitStopPlan.StopDatums(LandingDistanceFt, LandingDistanceFt - NoseOffsetFt, LastTurnEntryAlongFt, null, null)
            );
            Assert.True(
                plan.AtLastExit && (plan.StopAlongFt == exitStopFt),
                $"step {step}: at {alongFt:F2} ft and {speedKts:F2} kt the stop point moved to {plan.StopAlongFt:F0} ft"
            );

            // Explicit Euler as FlightPhysics integrates: the position moves at this step's speed, then the speed slows toward the target.
            alongFt += speedKts * FtPerSecPerKt * DeltaSeconds;
            if (speedKts > plan.TargetSpeedKts)
            {
                speedKts = Math.Max(plan.TargetSpeedKts, speedKts - (plan.DecelRateKtsPerSec * DeltaSeconds));
            }
        }

        Assert.True(speedKts <= 0, $"never stopped: {speedKts:F2} kt at {alongFt:F0} ft after {step} steps");
        Assert.True(alongFt < LastTurnEntryAlongFt, $"stopped at {alongFt:F0} ft, past the last exit's turn-entry point");
    }

    /// <summary><paramref name="snapshot"/> written and read back through the recording's JSON, as a saved recording restores.</summary>
    private static StateSnapshotDto ThroughJson(StateSnapshotDto snapshot) =>
        JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default), RecordingJsonOptions.Default)!;

    /// <summary>
    /// The arrival side the landing's no-exit availability check asks the runway exit's search with is resolved once, from the
    /// parking remark the arrival had then, and survives a restore: a CRJ9 on OAK 28R with every hold-short occupied and a remark
    /// naming a stand left of the runway, whose remark is amended to a stand on the right once the stop has engaged, is snapshotted
    /// and restored into a fresh world; the restored landing keeps the left side, and the two runs roll and stop tick for tick alike.
    /// </summary>
    [Fact]
    public void NoExitRollout_RemarksAmendedMidStop_RestoredLandingKeepsItsArrivalSide()
    {
        if (
            (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST009") is not { } live)
            || (StageEveryExitOccupied("OAK", "28R", "CRJ9", "TST009") is not { } restored)
        )
        {
            return;
        }

        (string leftRemark, string rightRemark) = ParkingRemarksEachSide(live);
        live.Aircraft.FlightPlan.ReplaceRemarks(leftRemark);
        LandingPhase? landing = null;
        for (int t = 1; (t <= 420) && (landing?.RunwayExitSide is null); t++)
        {
            live.Engine.TickOneSecond();
            landing = live.Aircraft.Phases?.CurrentPhase as LandingPhase;
        }

        Assert.True(landing?.RunwayExitSide == ExitSide.Left, $"the landing resolved {landing?.RunwayExitSide} under {leftRemark}");
        live.Aircraft.FlightPlan.ReplaceRemarks(rightRemark);
        restored.Engine.RestoreFromSnapshot(ThroughJson(live.Engine.CaptureSnapshot()));

        int? stoppedAt = null;
        for (int t = 1; (t <= 420) && ((stoppedAt is null) || (t <= stoppedAt + AfterStopWatchSeconds)); t++)
        {
            live.Engine.TickOneSecond();
            restored.Engine.TickOneSecond();
            AircraftState liveAircraft = live.Engine.FindAircraft("TST009")!;
            AircraftState restoredAircraft = restored.Engine.FindAircraft("TST009")!;
            if (restoredAircraft.Phases?.CurrentPhase is LandingPhase restoredLanding)
            {
                Assert.True(
                    restoredLanding.RunwayExitSide == ExitSide.Left,
                    $"t={t}: the restored landing re-resolved {restoredLanding.RunwayExitSide}"
                );
            }

            string liveState = RolloutState(liveAircraft, t);
            string restoredState = RolloutState(restoredAircraft, t);
            Assert.True(
                liveState == restoredState,
                $"diverged:{Environment.NewLine}live     {liveState}{Environment.NewLine}restored {restoredState}"
            );
            if (liveAircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or TaxiingPhase)
            {
                break;
            }

            stoppedAt ??= liveAircraft.GroundSpeed < 1.0 ? t : null;
        }
    }

    /// <summary>
    /// Two parking remarks for <paramref name="staging"/>'s arrival: the first naming a stand whose side of the runway resolves Left,
    /// the second one that resolves Right (<see cref="ArrivalExitSide.Resolve(AircraftState, RunwayInfo, AirportGroundLayout, TrueHeading)"/>).
    /// </summary>
    private static (string Left, string Right) ParkingRemarksEachSide(NoExitStaging staging)
    {
        string original = staging.Aircraft.FlightPlan.Remarks;
        string? left = null;
        string? right = null;
        IEnumerable<string> stands = staging
            .Layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is { Length: > 0 }))
            .Select(n => n.Name!)
            .Order(StringComparer.Ordinal);
        foreach (string stand in stands)
        {
            string remark = $"PARKING {stand}";
            staging.Aircraft.FlightPlan.ReplaceRemarks(remark);
            ExitSide? side = ArrivalExitSide.Resolve(staging.Aircraft, staging.Runway, staging.Layout, staging.Runway.TrueHeading);
            left ??= side == ExitSide.Left ? remark : null;
            right ??= side == ExitSide.Right ? remark : null;
        }

        staging.Aircraft.FlightPlan.ReplaceRemarks(original);
        Assert.True((left is not null) && (right is not null), $"no OAK stand resolves each side of 28R (left {left}, right {right})");
        return (left, right);
    }

    /// <summary>
    /// The case table's runway-end row next to the last exit: a jet planned for the runway-end stop (too fast to stop short of the
    /// last exit at the firm rate) that slows, fed back its own target and rate at 4 Hz, to the standard-exit speed just short of the
    /// last exit's turn-entry point, where firm braking can no longer stop before it, never switches its stop point to the last exit
    /// and never raises its speed target back above where it was.
    /// </summary>
    [Fact]
    public void NoExitStopPlan_RunwayEndStop_SlowingTooLateForTheLastExit_NeverSwitchesToIt()
    {
        var datums = new NoExitStopPlan.StopDatums(
            PlanLandingDistanceFt,
            PlanLandingDistanceFt - PlanNoseOffsetFt,
            PlanLastTurnEntryAlongFt,
            null,
            null
        );
        double speedKts = 30.0;
        double alongFt = 6_810.0;
        double lowestTargetKts = double.MaxValue;
        for (int step = 0; (step < 4 * 120) && (alongFt < PlanLastTurnEntryAlongFt + 200.0); step++)
        {
            NoExitStopPlan.StopStep plan = NoExitStopPlan.Compute(AircraftCategory.Jet, speedKts, alongFt, datums);
            Assert.False(plan.AtLastExit, $"step {step}: at {alongFt:F2} ft and {speedKts:F2} kt the stop switched to the last exit");
            Assert.True(
                plan.TargetSpeedKts <= lowestTargetKts,
                $"step {step}: at {alongFt:F2} ft the target rose to {plan.TargetSpeedKts:F2} kt from {lowestTargetKts:F2} kt"
            );
            lowestTargetKts = plan.TargetSpeedKts;
            (alongFt, speedKts) = PlanStep(alongFt, speedKts, plan.TargetSpeedKts, plan.DecelRateKtsPerSec);
        }
    }

    /// <summary>
    /// The case table's switching row: a jet planned for the runway-end stop (too fast for the last exit at the firm rate) whose speed
    /// falls at the firm rate, fed at 4 Hz, so that it reaches the standard-exit speed where firm braking still stops it before the
    /// last exit's turn-entry point. It may switch to the last exit's stop point there, and once switched it holds it to a stop.
    /// </summary>
    [Fact]
    public void NoExitStopPlan_RunwayEndStop_SlowingEarlyEnough_SwitchesToTheLastExitAndHolds()
    {
        var datums = new NoExitStopPlan.StopDatums(
            PlanLandingDistanceFt,
            PlanLandingDistanceFt - PlanNoseOffsetFt,
            PlanLastTurnEntryAlongFt,
            null,
            null
        );
        double firm = CategoryPerformance.FirmBrakingRate(AircraftCategory.Jet);
        double speedKts = 40.0;
        double alongFt = 6_700.0;
        Assert.False(NoExitStopPlan.Compute(AircraftCategory.Jet, speedKts, alongFt, datums).AtLastExit, "planned at the last exit from the start");

        int? switchedAt = null;
        for (int step = 0; (step < 4 * 120) && (speedKts > 0); step++)
        {
            NoExitStopPlan.StopStep plan = NoExitStopPlan.Compute(AircraftCategory.Jet, speedKts, alongFt, datums);
            switchedAt ??= plan.AtLastExit ? step : null;
            Assert.True(
                (switchedAt is null) || plan.AtLastExit,
                $"step {step}: at {alongFt:F2} ft and {speedKts:F2} kt the stop switched back to the runway end after step {switchedAt}"
            );
            (alongFt, speedKts) = PlanStep(alongFt, speedKts, 0.0, firm);
        }

        Assert.True(speedKts <= 0, $"never stopped: {speedKts:F2} kt at {alongFt:F0} ft");
    }

    /// <summary>
    /// The case table's past-the-stop-point row: past either stop point (the last exit's, its turn-entry point still ahead; the runway
    /// end's) the speed target is zero.
    /// </summary>
    [Fact]
    public void NoExitStopPlan_PastTheStopPoint_TargetsZero()
    {
        var datums = new NoExitStopPlan.StopDatums(
            PlanLandingDistanceFt,
            PlanLandingDistanceFt - PlanNoseOffsetFt,
            PlanLastTurnEntryAlongFt,
            null,
            null
        );
        double exitStopFt = PlanLastTurnEntryAlongFt - NoExitStopPlan.LastExitSetbackFt;
        NoExitStopPlan.StopStep atExit = NoExitStopPlan.Compute(AircraftCategory.Jet, 3.0, exitStopFt + 5.0, datums);
        Assert.True(atExit.AtLastExit && (atExit.TargetSpeedKts == 0), $"past the last exit's stop point: {atExit}");

        var noLastExit = new NoExitStopPlan.StopDatums(PlanLandingDistanceFt, PlanLandingDistanceFt - PlanNoseOffsetFt, null, null, null);
        double runwayEndStopFt = PlanLandingDistanceFt - NoExitRunwayEndMarginFt;
        NoExitStopPlan.StopStep atEnd = NoExitStopPlan.Compute(AircraftCategory.Jet, 3.0, runwayEndStopFt + 5.0, noLastExit);
        Assert.True(!atEnd.AtLastExit && (atEnd.TargetSpeedKts == 0), $"past the runway-end stop point: {atEnd}");
    }

    private const double PlanLandingDistanceFt = 10_000.0;
    private const double PlanLastTurnEntryAlongFt = 7_000.0;
    private const double PlanNoseOffsetFt = 60.0;
    private const double PlanStepSeconds = 0.25;

    /// <summary>
    /// One 4 Hz step as FlightPhysics integrates (explicit Euler): the position moves at this step's speed, then the speed slows
    /// toward <paramref name="targetKts"/> at <paramref name="rateKtsPerSec"/>, never below it nor below zero.
    /// </summary>
    private static (double AlongFt, double SpeedKts) PlanStep(double alongFt, double speedKts, double targetKts, double rateKtsPerSec)
    {
        double nextAlongFt = alongFt + (speedKts * GeoMath.FeetPerNm / 3600.0 * PlanStepSeconds);
        double nextSpeedKts = speedKts > targetKts ? Math.Max(Math.Max(targetKts, 0.0), speedKts - (rateKtsPerSec * PlanStepSeconds)) : speedKts;
        return (nextAlongFt, nextSpeedKts);
    }

    /// <summary>
    /// An aircraft that has already cleared the runway and is holding at <paramref name="holdShort"/> — the state the
    /// engine's occupied-hold-short set reads, so the exit planner treats that bar as claimed.
    /// </summary>
    private static AircraftState MakeHoldingAfterExitBlocker(RunwayInfo runway, AirportGroundLayout layout, GroundNode holdShort)
    {
        var blocker = new AircraftState
        {
            Callsign = $"BLK{holdShort.Id}",
            AircraftType = "C172",
            Position = holdShort.Position,
            TrueHeading = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        blocker.Ground.Layout = layout;
        blocker.Phases.Add(new HoldingAfterExitPhase(runway.Designator, "N", holdShort.Id, heldShortOfRunway: null));
        blocker.Phases.Start(CommandDispatcher.BuildMinimalContext(blocker, ActiveRunways.Empty, layout));
        return blocker;
    }

    // -- ExitTurnOffSpeed (pure math, no layout) --

    [Fact]
    public void ExitTurnOffSpeed_NullAngle_ReturnsFallback() =>
        Assert.Equal(CategoryPerformance.RunwayExitSpeed(AircraftCategory.Jet), CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, null));

    [Fact]
    public void ExitTurnOffSpeed_SmallAngle_ReturnsHighSpeed() =>
        Assert.Equal(CategoryPerformance.HighSpeedExitSpeed(AircraftCategory.Jet), CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, 30));

    [Fact]
    public void ExitTurnOffSpeed_LargeAngle_ReturnsStandard() =>
        Assert.Equal(CategoryPerformance.StandardExitSpeed(AircraftCategory.Jet), CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, 80));

    [Fact]
    public void ExitTurnOffSpeed_ExactThreshold_ReturnsHighSpeed() =>
        Assert.Equal(CategoryPerformance.HighSpeedExitSpeed(AircraftCategory.Jet), CategoryPerformance.ExitTurnOffSpeed(AircraftCategory.Jet, 45));
}
