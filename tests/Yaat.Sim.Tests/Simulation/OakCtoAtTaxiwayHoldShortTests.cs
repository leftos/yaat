using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A takeoff clearance or line-up and wait given while the aircraft holds short of a taxiway is an implicit taxi
/// onto that taxiway for an intersection departure (N45912, C172, OAK: <c>TAXI D C HS E RWY 28R</c>). This group
/// covers the traffic that can make it unable, the line-up and the read-back.
///
/// Recording: S1-OAK-P (A) | S1 Rating Practical Exam (shared with <see cref="OakHsDirectionalHintTests"/>).
/// </summary>
public class OakCtoAtTaxiwayHoldShortTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    /// <summary><c>TAXI D C HS E RWY 28R</c>: the route ends at the hold short of E; a CTO there departs 28R at E.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_Cto_DepartsFrom28RAtE() =>
        AssertCtoAtHoldShortOfEDepartsFrom28RAtE("TAXI D C HS E RWY 28R", "CTO", "cleared for takeoff runway 28R at E", "two eight right at echo");

    /// <summary>
    /// <c>RWY 28R TAXI D C B HS E</c>: the route holds short of E on C and goes on along B to 28R's full length; a CTO given
    /// at the hold short of E departs 28R at E, not from B.
    /// </summary>
    [Fact]
    public void RunwayFirst_DCBHsE_HeldShortOfE_Cto_DepartsFrom28RAtE() =>
        AssertCtoAtHoldShortOfEDepartsFrom28RAtE("RWY 28R TAXI D C B HS E", "CTO", "cleared for takeoff runway 28R at E", "two eight right at echo");

    /// <summary><c>CTO IMM</c> at the hold short of E: "cleared for immediate takeoff runway 28R at E".</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_CtoImmediate_ReadsBackImmediateAtE() =>
        AssertCtoAtHoldShortOfEDepartsFrom28RAtE(
            "TAXI D C HS E RWY 28R",
            "CTO IMM",
            "cleared for immediate takeoff runway 28R at E",
            "cleared for immediate takeoff runway two eight right at echo"
        );

    /// <summary>
    /// A Heavy makes no rolling takeoff (7110.65 3-9-5): the intersection departure from E lines up and comes to a stop on 28R before
    /// its takeoff roll starts.
    /// </summary>
    [Fact]
    public void Heavy_DCHsE_HeldShortOfE_Cto_StopsAfterLineUpBeforeTakeoff()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        AircraftState? heavy = engine.FindAircraft(Callsign);
        Assert.NotNull(heavy);
        heavy.AircraftType = "B744";
        Assert.False(LineUpPhase.IsAircraftEligibleForRollingTakeoff(heavy.AircraftType), "B744 must be a Heavy");

        CommandResult cto = SendCto(engine, "CTO");
        Assert.StartsWith("cleared for takeoff runway 28R at E", cto.PilotReadback?.Speech.Terminal ?? "");
        AssertRouteEndsAt28RBarOnE(engine);

        bool linedUp = false;
        bool stoppedLinedUp = false;
        for (int t = 0; t <= CtoToTakeoffLimitSeconds; t++)
        {
            AircraftState? aircraft = engine.FindAircraft(Callsign);
            Assert.NotNull(aircraft);
            Phase? phase = aircraft.Phases?.CurrentPhase;
            if (phase is TakeoffPhase takeoff)
            {
                // Samples are a second apart, so the stop and the start of the roll can fall inside one: a roll first seen at most a
                // second into its clock began from a standstill, while a rolling takeoff starts its clock at its line-up speed.
                stoppedLinedUp |= linedUp && (takeoff.RollElapsedSeconds <= StandingStartRollClockSeconds);
                Output.WriteLine($"{Callsign} in TakeoffPhase after {t}s (lined up: {linedUp}, stopped lined up: {stoppedLinedUp})");
                Assert.True(stoppedLinedUp, $"{Callsign} (B744) began its takeoff roll without stopping after lining up");
                return;
            }

            linedUp |= phase is LineUpPhase or LinedUpAndWaitingPhase;
            stoppedLinedUp |= linedUp && (aircraft.IndicatedAirspeed < StoppedIasKts);
            engine.TickOneSecond();
        }

        Assert.Fail($"hung: {Callsign} never in TakeoffPhase within {CtoToTakeoffLimitSeconds}s");
    }

    /// <summary>
    /// The implicit taxi onto E enters 28R within seconds, so a CTO there checks 28R for occupancy as one at 28R's own hold short
    /// does (7110.65 3-9-6): an aircraft holding in position on 28R draws the advisory.
    /// </summary>
    [Fact]
    public void DCHsE_HeldShortOfE_Cto_AircraftLinedUpOn28R_Warns()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        RunwayInfo? runway = TestVnasData.NavigationDb!.GetRunway("KOAK", "28R");
        Assert.NotNull(runway);
        var occupant = new AircraftState
        {
            Callsign = "N100LU",
            AircraftType = "B738",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        occupant.Phases.Add(new LinedUpAndWaitingPhase());
        occupant.Phases.Start(CommandDispatcher.BuildMinimalContext(occupant, ActiveRunways.Empty));
        engine.World.AddAircraft(occupant);

        SendCto(engine, "CTO");
        AircraftState? departure = engine.FindAircraft(Callsign);
        Assert.NotNull(departure);
        Output.WriteLine($"[CTO] warnings=[{string.Join(" | ", departure.PendingWarnings)}]");
        Assert.Contains(departure.PendingWarnings, w => w.Contains("N100LU", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// With N314WN still standing on E at 28R's bar, a CTO at the hold short of E is refused at once: the pilot says unable, stays
    /// held short of E, and no takeoff clearance or taxi onto E is installed. The controller re-issues the CTO once E is clear.
    /// </summary>
    [Fact]
    public void DCHsE_HeldShortOfE_N314WNOnE_Cto_SaysUnableAndKeepsTheHold() => AssertUnableWithTrafficOnE("CTO");

    /// <summary>With N314WN still standing on E at 28R's bar, a LUAW at the hold short of E is refused as a CTO there is.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_N314WNOnE_Luaw_SaysUnableAndKeepsTheHold() => AssertUnableWithTrafficOnE("LUAW");

    /// <summary>
    /// A LUAW at the hold short of E is an implicit taxi onto E and a line-up at the intersection (7110.65 3-9-4.m): the pilot reads
    /// back "line up and wait runway 28R at E", taxis E to 28R's bar, lines up on 28R there and holds in position.
    /// </summary>
    [Fact]
    public void DCHsE_HeldShortOfE_Luaw_LinesUpOn28RAtE()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        LineUpAtE(engine);
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>
    /// Lined up at E after a LUAW there, a CTO needs no taxi step and its readback still names the intersection: "cleared for takeoff
    /// runway 28R at E". The intersection is forgotten once the takeoff roll starts.
    /// </summary>
    [Fact]
    public void DCHsE_LuawAtE_LinedUp_ThenCto_ReadsBackAtE()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        LineUpAtE(engine);
        CommandResult cto = SendCto(engine, "CTO");
        Assert.StartsWith("cleared for takeoff runway 28R at E", AppliedCtoReadback(engine, cto).Terminal);
        Assert.Contains("cleared for takeoff runway two eight right at echo", AppliedCtoReadback(engine, cto).Tts);

        AircraftState aircraft = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, CtoToTakeoffLimitSeconds, "in TakeoffPhase");
        Assert.Null(aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>
    /// A CTO given after a LUAW at E while the aircraft still taxis E toward 28R's bar replaces the stored line-up, reads back "at E"
    /// and departs 28R from E.
    /// </summary>
    [Fact]
    public void DCHsE_LuawAtE_WhileTaxiingOnE_ThenCto_ReadsBackAtE()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        SendCto(engine, "LUAW");
        LatLon barPosition = AssertRouteEndsAt28RBarOnE(engine);
        TickUntil(engine, IsTaxiingOnE, CtoToTakeoffLimitSeconds, "taxiing on E");

        CommandResult cto = SendCto(engine, "CTO");
        Assert.StartsWith("cleared for takeoff runway 28R at E", AppliedCtoReadback(engine, cto).Terminal);
        Assert.Contains("cleared for takeoff runway two eight right at echo", AppliedCtoReadback(engine, cto).Tts);

        AircraftState aircraft = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, CtoToTakeoffLimitSeconds, "in TakeoffPhase");
        double fromBarFt = GeoMath.DistanceNm(aircraft.Position, barPosition) * GeoMath.FeetPerNm;
        Assert.True(fromBarFt < TakeoffStartNearBarFt, $"{Callsign} began its takeoff roll {fromBarFt:F0} ft from 28R's bar on E");
        Assert.Equal("28R", aircraft.Procedure.DepartureRunway);
    }

    /// <summary>
    /// Lined up at E after a LUAW there, a CTOC leaves the aircraft lined up at E, so a CTO afterwards still departs from E and reads
    /// it back (7110.65 3-9-10.b).
    /// </summary>
    [Fact]
    public void DCHsE_LuawAtE_LinedUp_ThenCtocThenCto_StillReadsBackAtE()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        LineUpAtE(engine);
        SendCto(engine, "CTO");
        CommandResult cancel = engine.SendCommand(Callsign, "CTOC");
        Assert.True(cancel.Success, $"CTOC refused: {cancel.Message}");
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);

        CommandResult cto = SendCto(engine, "CTO");
        Assert.StartsWith("cleared for takeoff runway 28R at E", AppliedCtoReadback(engine, cto).Terminal);
    }

    /// <summary>
    /// A LUAW at E followed, while the aircraft still taxis on E, by a new TAXI to 28R's full length forgets the intersection: a CTO
    /// afterwards reads back no "at E".
    /// </summary>
    [Fact]
    public void DCHsE_LuawAtE_WhileTaxiingOnE_ThenTaxiToFullLength_ThenCto_ReadsBackNoIntersection()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        SendCto(engine, "LUAW");
        TickUntil(engine, IsTaxiingOnE, CtoToTakeoffLimitSeconds, "taxiing on E");
        CommandResult retaxi = engine.SendCommand(Callsign, "TAXI E C B RWY 28R");
        Output.WriteLine($"[re-taxi] success={retaxi.Success} message={retaxi.Message}");
        Assert.True(retaxi.Success, $"TAXI E C B RWY 28R refused: {retaxi.Message}");
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        LogRoute("after re-taxi", aircraft.Ground.AssignedTaxiRoute);
        Assert.Null(aircraft.Phases?.LineUpIntersectionTaxiway);

        CommandResult cto = SendCto(engine, "CTO");
        PilotSpeechText readback = AppliedCtoReadback(engine, cto);
        Assert.StartsWith("cleared for takeoff runway 28R", readback.Terminal);
        Assert.DoesNotContain(" at E", readback.Terminal);
    }

    /// <summary>A helicopter lined up at E after a LUAW there forgets the intersection once its takeoff starts.</summary>
    [Fact]
    public void Helicopter_DCHsE_LuawAtE_ThenCto_ForgetsTheIntersectionAtTakeoff()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        AircraftState? helicopter = engine.FindAircraft(Callsign);
        Assert.NotNull(helicopter);
        helicopter.AircraftType = "S76";
        Assert.Equal(AircraftCategory.Helicopter, AircraftCategorization.Categorize(helicopter.AircraftType));

        LineUpAtE(engine);
        SendCto(engine, "CTO");
        AircraftState aircraft = TickUntil(
            engine,
            a => a.Phases?.CurrentPhase is HelicopterTakeoffPhase,
            CtoToTakeoffLimitSeconds,
            "in HelicopterTakeoffPhase"
        );
        Assert.Null(aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>"LUAW WD" at the hold short of E: "line up and wait runway 28R at E, without delay".</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_LuawWithoutDelay_ReadsBackAtEWithoutDelay()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        CommandResult luaw = SendCto(engine, "LUAW WD");
        Assert.Equal("line up and wait runway 28R at E, without delay", luaw.PilotReadback?.Speech.Terminal);
        Assert.Equal("line up and wait runway two eight right at echo, without delay", luaw.PilotReadback?.Speech.Tts);
    }

    /// <summary>The RPO's terminal line of the LUAW at E readback keeps the runway and intersection clause.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_Luaw_RpoTerminalKeepsTheRunwayClause()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        CommandResult luaw = SendCto(engine, "LUAW");
        Assert.StartsWith("line up and wait runway 28R at E", luaw.PilotReadback?.Speech.TerminalForRpo ?? "");
    }

    /// <summary>Traffic at rest on E just past the turn off C stands on the way to 28R: the CTO is refused.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_TrafficStandingOnEPastTheTurn_Cto_SaysUnable()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        (LatLon turn, LatLon along) = FirstESegment(engine);
        double bearing = GeoMath.BearingTo(turn, along);
        Assert.True(
            GeoMath.DistanceNm(turn, along) * GeoMath.FeetPerNm > PastTheTurnFt,
            "the first segment on E is too short to stand traffic on it short of 28R's bar"
        );
        AddTraffic(engine, GeoMath.ProjectPoint(turn, new TrueHeading(bearing), PastTheTurnFt / GeoMath.FeetPerNm), bearing, TrafficState.AtRest);

        CommandResult result = engine.SendCommand(Callsign, "CTO");
        Output.WriteLine($"[CTO] success={result.Success} message={result.Message}");
        Assert.False(result.Success, $"CTO with traffic standing on E was accepted: {result.Message}");
        Assert.Equal("unable, traffic on E", result.PilotUnable?.Terminal);
    }

    /// <summary>Traffic taxiing across E is moving through, not standing on it: the CTO is accepted.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_TrafficTaxiingAcrossE_Cto_Accepted() =>
        AssertCtoAcceptedWithTraffic(engine => MidpointOfLastESegment(engine), acrossE: true, TrafficState.Taxiing);

    /// <summary>Airborne traffic over E is not on the ground: the CTO is accepted.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_AirborneTrafficOverE_Cto_Accepted() =>
        AssertCtoAcceptedWithTraffic(engine => MidpointOfLastESegment(engine), acrossE: false, TrafficState.Airborne);

    /// <summary>Traffic at rest on C behind the held aircraft is not on its way to 28R: the CTO is accepted.</summary>
    [Fact]
    public void DCHsE_HeldShortOfE_TrafficStandingOnCBehind_Cto_Accepted() =>
        AssertCtoAcceptedWithTraffic(
            engine =>
            {
                AircraftState? held = engine.FindAircraft(Callsign);
                Assert.NotNull(held);
                var behind = new TrueHeading(held.TrueHeading.Degrees + 180.0);
                return (GeoMath.ProjectPoint(held.Position, behind, BehindOnCFt / GeoMath.FeetPerNm), held.TrueHeading.Degrees);
            },
            acrossE: false,
            TrafficState.AtRest
        );

    /// <summary>An aircraft lined up at E after a LUAW there keeps the intersection through a snapshot round trip.</summary>
    [Fact]
    public void DCHsE_LuawAtE_LinedUp_SnapshotRoundTrip_KeepsTheIntersection()
    {
        SimulationEngine? engine = EngineHoldingShortOfE("TAXI D C HS E RWY 28R");
        if (engine is null)
        {
            return;
        }

        LineUpAtE(engine);
        SimulationEngine? restored = BuildEngine();
        Assert.NotNull(restored);
        restored.RestoreFromSnapshot(RoundTrip(engine.CaptureSnapshot()));

        AircraftState? aircraft = restored.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        Assert.IsType<LinedUpAndWaitingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);
    }
}
