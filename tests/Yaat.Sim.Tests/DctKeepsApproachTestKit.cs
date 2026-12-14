using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// The helpers the tests of a direct-to on a cleared approach share: the engine and its commands, the kept and cancelled
/// clearance, snapshots, and the altitude held to a procedure turn's fix.
/// </summary>
internal static class DctKeepsApproachTestKit
{
    /// <summary>A procedure flown straight in: its airport, runway and approach, and its final approach fix with that fix's altitude.</summary>
    internal sealed record Stage(string Airport, string RunwayId, string ApproachId, string Faf, int FafAltitudeFt);

    /// <summary>
    /// A <paramref name="type"/> 4 NM before <paramref name="stage"/>'s final approach fix on the runway's course at the fix's
    /// altitude, IFR, inbound to the fix and expecting the approach; not yet in an engine.
    /// </summary>
    internal static (AircraftState Aircraft, RunwayInfo Runway) StraightInAircraft(Stage stage, string type)
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(stage.Airport, stage.RunwayId));
        LatLon faf = FixPosition(stage.Faf);
        LatLon position = GeoMath.ProjectPoint(faf, new TrueHeading((runway.TrueHeading.Degrees + 180.0) % 360.0), 4.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = type,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, faf)),
            Altitude = stage.FafAltitudeFt,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = stage.Airport,
                Route = stage.Faf,
            },
        };
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.AssignedAltitude = stage.FafAltitudeFt;
        aircraft.Targets.TargetAltitude = stage.FafAltitudeFt;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = stage.Faf, Position = faf });
        aircraft.Approach.Expected = stage.ApproachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return (aircraft, runway);
    }

    /// <summary>The aircraft of <see cref="StraightInAircraft"/> in a new engine, cleared straight in.</summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) ClearedStraightIn(Stage stage, string type)
    {
        (AircraftState aircraft, RunwayInfo runway) = StraightInAircraft(stage, type);
        SimulationEngine engine = NewEngine(stage.Airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPPSI {stage.ApproachId}");
        return (engine, aircraft, runway);
    }

    /// <summary>
    /// The aircraft of <see cref="ClearedStraightIn"/>, landing cleared, <paramref name="toThresholdNm"/> before the threshold
    /// along the runway (negative: past it).
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) ShortFinal(Stage stage, double toThresholdNm, string type)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ClearedStraightIn(stage, type);
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 900);
        Send(engine, aircraft, "CLAND");
        TickUntil(engine, aircraft, () => -GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) <= toThresholdNm, 900);
        return (engine, aircraft, runway);
    }

    /// <summary>The aircraft of <see cref="ShortFinal"/>, gone around there.</summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) GoAroundAt(Stage stage, double toThresholdNm, string type)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = ShortFinal(stage, toThresholdNm, type);
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        return (engine, aircraft, runway);
    }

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

    internal static void TickUntil(SimulationEngine engine, AircraftState aircraft, Func<bool> done, int maxSeconds) =>
        TickUntil(engine.TickOneSecond, aircraft, done, maxSeconds);

    /// <summary>The same, for a test that ticks under a <see cref="SpineCapturingHost"/> to read what the spine drained.</summary>
    internal static void TickUntil(SimulationEngine engine, SpineCapturingHost host, AircraftState aircraft, Func<bool> done, int maxSeconds) =>
        TickUntil(() => engine.RunSecond(host), aircraft, done, maxSeconds);

    private static void TickUntil(Action tick, AircraftState aircraft, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && (!done()); t++)
        {
            tick();
        }

        string phases = (aircraft.Phases is { } list) ? string.Join(" ", list.Phases.Select(p => $"{p.Name}:{p.Status}")) : "none";
        string blocks = string.Join(" | ", aircraft.Queue.Blocks.Select(b => $"{b.Trigger?.Type}:{b.IsApplied}"));
        string route = string.Join(" ", aircraft.Targets.NavigationRoute.Select(r => r.Name));
        Assert.True(
            done(),
            $"the condition did not hold within {maxSeconds} s; phases {phases}; blocks {blocks}; route {route}; "
                + $"warnings {string.Join(" / ", aircraft.PendingWarnings)}"
        );
    }

    /// <summary>The C172 of <see cref="N739tw"/>, five miles short of SNS on its route SNS ZEBED MINCK, cleared CAPP.</summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns() => ClearedBeforeSns("CAPP", 0);

    /// <summary>
    /// How far abeam of <see cref="ClearedBeforeSns()"/>'s position a direct past SNS starts off the published path: SNS then
    /// lies more than the on-path limit off the direct track (<see cref="ApproachOnPath.OnPublishedPath"/>).
    /// </summary>
    internal const double AbeamOffThePathNm = 3.0;

    /// <summary>
    /// As <see cref="ClearedBeforeSns()"/>, cleared with <paramref name="clearance"/>, and <paramref name="abeamNm"/> abeam of
    /// that position to the right of the course into SNS, on the same heading.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns(string clearance, double abeamNm)
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        NavigationDatabase navDb = NavigationDatabase.Instance;
        LatLon zebed = FixPosition("ZEBED");
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        var sns = new LatLon(snsPos.Lat, snsPos.Lon);
        aircraft.Position = GeoMath.ProjectPoint(sns, new TrueHeading(GeoMath.BearingTo(zebed, sns)), 5.0);
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, sns));
        aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(aircraft.TrueHeading.Degrees + 90), abeamNm);
        aircraft.Targets.NavigationRoute.Insert(0, new NavigationTarget { Name = "SNS", Position = sns });
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        AssertFlyingTo(aircraft, "SNS");
        return (engine, aircraft);
    }

    /// <summary>The premise of a staging off the path: SNS lies more than a mile off the direct track to the fix.</summary>
    internal static void AssertSnsOffThePath(AircraftState aircraft, string fix)
    {
        LatLon sns = FixPosition("SNS");
        LatLon to = FixPosition(fix);
        double crossNm = ApproachOnPath.CrossTrackNm(aircraft.Position, to, sns);
        Assert.True(crossNm > 1.0, $"fixture: SNS is only {crossNm:F2} nm off the direct track to {fix}");
        Assert.False(ApproachOnPath.OnPublishedPath(aircraft.Position, [sns], to), $"fixture: the direct to {fix} stays on the published path");
    }

    internal static bool FlyingTo(AircraftState aircraft, string fixName) =>
        (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase nav)
        && (nav.CurrentFixIndex < nav.Fixes.Count)
        && (nav.Fixes[nav.CurrentFixIndex].Name == fixName);

    internal static void AssertFlyingTo(AircraftState aircraft, string fixName)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(fixName, nav.Fixes[nav.CurrentFixIndex].Name);
        Assert.Equal(fixName, aircraft.Targets.NavigationRoute[0].Name);
    }

    internal static string HoldFix(CifpApproachProcedure procedure) => Assert.IsType<CifpLeg>(procedure.HoldInLieuLeg).FixIdentifier;

    internal static string FirstFixPastHold(CifpApproachProcedure procedure)
    {
        string holdFix = HoldFix(procedure);
        List<string> common = [.. procedure.CommonLegs.Select(l => l.FixIdentifier)];
        int holdIndex = common.IndexOf(holdFix);
        Assert.True(holdIndex >= 0, "fixture: the hold fix is not on the common legs");
        return common[holdIndex + 1];
    }

    internal static CifpApproachProcedure KmryI10r()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure? procedure = NavigationDatabase.Instance.GetApproach("KMRY", "I10R");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.ContainsKey("SNS"), "fixture: I10R has the SNS transition");
        Assert.True(procedure.HasHoldInLieu, "fixture: I10R has a hold-in-lieu");
        return procedure;
    }

    internal static string FafFix(CifpApproachProcedure procedure) => procedure.CommonLegs.First(l => l.FixRole == CifpFixRole.FAF).FixIdentifier;

    /// <summary>
    /// The C172 of <see cref="N739tw"/> south-east of ZEBED, cleared CAPP and flown through the hold-in-lieu until it is
    /// established on the final at the FAF.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) EstablishedOnFinal()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// <see cref="EstablishedOnSjcLocalizer"/> on KSJC LOC 30L, which has a named stepdown fix past its FAF (KMRY I10R has none
    /// between its FAF and its runway MAP); returns that fix.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft, string Stepdown) OnSjcLocalizerWithAStepdownAhead()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSJC", "L30L"));
        List<CifpLeg> common = [.. procedure.CommonLegs];
        int fafIndex = common.FindIndex(l => l.FixRole == CifpFixRole.FAF);
        Assert.True(fafIndex >= 0, "fixture: L30L has a FAF");
        CifpLeg stepdown = common[fafIndex + 1];
        Assert.NotEqual(CifpFixRole.MAP, stepdown.FixRole);
        (SimulationEngine engine, AircraftState aircraft) = EstablishedOnSjcLocalizer(common[0].FixIdentifier, common[1].FixIdentifier);
        return (engine, aircraft, stepdown.FixIdentifier);
    }

    /// <summary>
    /// A C172 eight miles outside the first fix of KSJC LOC 30L's common legs on their inbound course, heading for it with it
    /// as its route, cleared CAPP and flown until established on the final at the FAF.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) EstablishedOnSjcLocalizer(string firstFix, string secondFix)
    {
        LatLon first = FixPosition(firstFix);
        LatLon position = GeoMath.ProjectPoint(first, new TrueHeading(GeoMath.BearingTo(FixPosition(secondFix), first)), 8.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, first)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KSJC",
                Route = firstFix,
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = firstFix, Position = first });
        aircraft.Approach.Expected = "L30L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L30L");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 inbound to KMRY on SNS ZEBED MINCK: eight miles south-east of ZEBED on the SNS-ZEBED leg with SNS behind it,
    /// or ten miles north of ZEBED on the course from KPAO, heading for ZEBED either way.
    /// </summary>
    internal static AircraftState N739tw(bool fromSouthEastOfZebed)
    {
        KmryI10r();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        LatLon zebed = FixPosition("ZEBED");
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        LatLon from = fromSouthEastOfZebed ? new LatLon(snsPos.Lat, snsPos.Lon) : new LatLon(37.4611, -122.1150);
        LatLon position = GeoMath.ProjectPoint(zebed, new TrueHeading(GeoMath.BearingTo(zebed, from)), fromSouthEastOfZebed ? 8.0 : 10.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, zebed)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KMRY",
                Route = "SNS ZEBED MINCK",
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZEBED", Position = zebed });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MINCK", Position = FixPosition("MINCK") });
        aircraft.Approach.Expected = "I10R";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    /// <summary>
    /// A C172 five miles short of <paramref name="route"/>'s fix at <paramref name="toIndex"/> on the course into it, heading
    /// for it with the fixes from it on as its route and <paramref name="approachId"/> expected at
    /// <paramref name="airport"/>, cleared with <paramref name="clearance"/>.
    /// </summary>
    internal static (SimulationEngine Engine, AircraftState Aircraft) Inbound(
        string airport,
        string approachId,
        List<string> route,
        int toIndex,
        string clearance,
        double altitude = 5000
    )
    {
        AircraftState aircraft = InboundAircraft(airport, approachId, route, toIndex, altitude);
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// The C172 of <see cref="Inbound"/>, before its clearance: five miles short of <paramref name="route"/>'s fix at
    /// <paramref name="toIndex"/> on the course into it, heading for it with the fixes from it on as its route and
    /// <paramref name="approachId"/> expected at <paramref name="airport"/>.
    /// </summary>
    internal static AircraftState InboundAircraft(string airport, string approachId, List<string> route, int toIndex, double altitude = 5000)
    {
        TestVnasData.EnsureInitialized();
        LatLon to = FixPosition(route[toIndex]);
        LatLon from =
            (toIndex > 0)
                ? FixPosition(route[toIndex - 1])
                : GeoMath.ProjectPoint(to, new TrueHeading(GeoMath.BearingTo(FixPosition(route[1]), to)), 1.0);
        LatLon position = GeoMath.ProjectPoint(to, new TrueHeading(GeoMath.BearingTo(to, from)), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, to)),
            Altitude = altitude,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = airport,
                Route = string.Join(' ', route),
            },
        };
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.TargetAltitude = altitude;
        foreach (string fix in route.Skip(toIndex))
        {
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix, Position = FixPosition(fix) });
        }

        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }
}
