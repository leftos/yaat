using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3178: an unconditional instruction cancels, command by command, the queued and deferred work on the axes it takes
/// now. Work that occupies no axis (a squawk, an ident, a frequency or destination change) conflicts with nothing; a
/// conditional block later in the incoming transmission takes no axis until it fires; only a reset (WARP, WARPG, DEL)
/// cancels everything. Whether the queued block is conditional stays irrelevant (#181). A destination change is a
/// flight-plan edit: it occupies no axis while it waits and, when it fires, leaves the controller's direct and heading
/// alone, cancelling only a STAR to the old airport that does not serve the new one. Real navdata (SJC VOR, KMRY, KRHV,
/// OAKES3, PIRAT3), the real parser and the real dispatcher.
/// </summary>
public class QueueClearingByAxisTests
{
    private readonly ITestOutputHelper _output;

    public QueueClearingByAxisTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>A VFR C172 airborne 10 nm south-east of SJC at 3,500, below nothing and above the 2,000 trigger.</summary>
    private static AircraftState N739TW() =>
        new()
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            Position = new LatLon(37.25, -121.80),
            TrueHeading = new TrueHeading(330),
            TrueTrack = new TrueHeading(330),
            Altitude = 3500,
            IndicatedAirspeed = 100,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "VFR",
                Departure = "KWVI",
                Destination = "KRHV",
            },
        };

    private static CommandResult Send(AircraftState ac, string text) => Dispatch(ac, text, preserveConditionals: false);

    /// <summary>Dispatches <paramref name="text"/> the way a firing WAIT does: pending conditionals are preserved.</summary>
    private static CommandResult SendAsFiringDeferral(AircraftState ac, string text) => Dispatch(ac, text, preserveConditionals: true);

    private static CompoundCommand Parse(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    private static CommandResult Dispatch(AircraftState ac, string text, bool preserveConditionals)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        if (!parsed.IsSuccess)
        {
            return new CommandResult(false, $"PARSE: {parsed.Reason}");
        }

        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false, preserveConditionals: preserveConditionals);
        return CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
    }

    private static string QueueDump(AircraftState ac) =>
        string.Join(
            " | ",
            ac.Queue.Blocks.Select(b =>
            {
                string applied = b.IsApplied ? " APPLIED" : "";
                string trigger = b.Trigger is null ? "" : " trig=" + b.Trigger.Type;
                return $"[{b.Description}{applied}{trigger} tx={b.TransmissionId} dims={b.Dimensions}]";
            })
        );

    private static string Route(AircraftState ac) => string.Join(",", ac.Targets.NavigationRoute.Select(n => n.Name));

    private static bool QueueClearedWarning(AircraftState ac) =>
        ac.PendingWarnings.Any(w => w.Contains("queue cleared", StringComparison.OrdinalIgnoreCase));

    private static string QueuedBlockDescription(AircraftState ac) =>
        ac.Queue.Blocks.Single(b => (b.Trigger is not null) && !b.IsApplied).Description;

    private static bool StillQueued(AircraftState ac, string description) => ac.Queue.Blocks.Any(b => !b.IsApplied && (b.Description == description));

    /// <summary>
    /// The owner's case: a destination change waiting on 2,000 ft is a flight-plan amendment, not a lateral
    /// instruction, so a fresh DCT neither cancels it nor warns that it did.
    /// </summary>
    [Fact]
    public void Dct_KeepsAQueuedAltitudeTriggeredDestinationChange()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "AT 2000 APT MRY").Success);
        ac.PendingWarnings.Clear();

        CommandResult dct = Send(ac, "DCT SJC");

        Assert.True(dct.Success, dct.Message);
        Assert.True(StillQueued(ac, "at 2000ft: APT MRY"), "DCT SJC cancelled the queued APT MRY: " + QueueDump(ac));
        Assert.False(QueueClearedWarning(ac), string.Join(" / ", ac.PendingWarnings));
    }

    /// <summary>The same for a fix trigger and for every lateral verb, not only DCT.</summary>
    [Theory]
    [InlineData("AT SJC APT MRY", "DCT SUNOL")]
    [InlineData("AT SJC APT MRY", "FH 270")]
    [InlineData("AT 2000 APT MRY", "TL 180")]
    [InlineData("AT 2000 APT MRY", "HPPL")]
    public void LateralInstruction_KeepsAQueuedDestinationChange(string queued, string incoming)
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, queued).Success);
        string description = QueuedBlockDescription(ac);

        Assert.True(Send(ac, incoming).Success);

        Assert.True(StillQueued(ac, description), $"{incoming} cancelled the queued {description}: " + QueueDump(ac));
    }

    /// <summary>
    /// The other half of the fix: when the kept APT fires it amends the destination and leaves the route the
    /// controller cleared the aircraft on (AIM 4-4-10.a: no deviation without an amended clearance). Today the
    /// destination change empties NavigationRoute, so the direct to SJC is gone.
    /// </summary>
    [Fact]
    public void QueuedDestinationChange_FiresWithoutCancellingTheDirect()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "DCT SJC").Success);
        Assert.True(Send(ac, "AT 2000 APT MRY").Success);

        ac.Altitude = 1999;
        FlightPhysics.Update(ac, 1.0);

        Assert.Equal("KMRY", ac.FlightPlan.Destination);
        Assert.Equal("SJC", Route(ac));
    }

    /// <summary>
    /// A queued block that occupies no axis (a squawk, an ident, a frequency change) conflicts with nothing, so an
    /// instruction on every airborne axis, a pattern entry or a 360 leaves it queued. Today ClearConflictingBlocks's
    /// all-airborne fast path wipes the whole queue before the per-command test can keep it.
    /// </summary>
    [Theory]
    [InlineData("AT 2000 SQ 1234", "FH 270, CM 5000, SPD 120")]
    [InlineData("AT 2000 IDENT", "FH 270, CM 5000, SPD 120")]
    [InlineData("AT 2000 CT", "FH 270, CM 5000, SPD 120")]
    [InlineData("AT 2000 SQ 1234", "ERD 31R")]
    [InlineData("AT SJC SQ 1234", "L360")]
    public void AxisFreeQueuedBlock_SurvivesAnInstructionOnEveryAxis(string queued, string incoming)
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, queued).Success);
        string description = QueuedBlockDescription(ac);
        ac.PendingWarnings.Clear();

        Assert.True(Send(ac, incoming).Success);

        Assert.True(StillQueued(ac, description), $"{incoming} cancelled the queued {description}: " + QueueDump(ac));
        Assert.False(QueueClearedWarning(ac), string.Join(" / ", ac.PendingWarnings));
    }

    /// <summary>
    /// A pending WAIT is superseded by axis like a queued block: a fresh DCT or altitude leaves a deferred
    /// squawk, altitude or destination change on another axis alone. Today SupersedeForTransmission clears every
    /// deferral for any incoming that claims an axis.
    /// </summary>
    [Theory]
    [InlineData("WAIT 60 SQ 1234", "DCT SJC")]
    [InlineData("WAIT 60 SQ 1234", "CM 5000")]
    [InlineData("WAIT 60 CM 5000", "DCT SJC")]
    [InlineData("WAIT 60 CM 5000", "SPD 120")]
    [InlineData("WAIT 60 APT MRY", "DCT SJC")]
    [InlineData("WAIT 60 ERD 31R", "CM 5000")]
    public void FreshInstruction_KeepsAPendingWaitOnAnotherAxis(string wait, string incoming)
    {
        AircraftState ac = N739TW();
        CommandResult deferred = Send(ac, wait);
        Assert.True(deferred.Success, deferred.Message);
        Assert.Single(ac.DeferredDispatches);

        CommandResult fresh = Send(ac, incoming);
        Assert.True(fresh.Success, fresh.Message);

        Assert.Single(ac.DeferredDispatches);
    }

    /// <summary>
    /// A pending WAIT a fresh instruction does supersede is named in the queue-cleared warning, as a cancelled
    /// deferral is on the phase path. Today SupersedeForTransmission passes no cancelled deferrals to the
    /// warning, so the WAIT vanishes in silence.
    /// </summary>
    [Fact]
    public void FreshInstruction_NamesThePendingWaitItCancels()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "WAIT 60 FH 270").Success);
        ac.PendingWarnings.Clear();

        Assert.True(Send(ac, "DCT SJC").Success);

        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by DCT SJC", StringComparison.Ordinal) && w.Contains("FH 270", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// A pending WAIT is judged on the axes the same payload holds while it waits in the queue, not on the axes it takes
    /// when it fires: a pending approach clearance survives a speed, as "AT 2000 CAPP I28R" does, and gives way to a direct.
    /// </summary>
    [Fact]
    public void PendingApproachClearanceWait_SurvivesASpeedAndGivesWayToADirect()
    {
        AircraftState ac = OnOakes3();
        CommandResult wait = Send(ac, "WAIT 120 CAPP I28R");
        Assert.True(wait.Success, wait.Message);

        CommandResult speed = Send(ac, "SPD 180");
        Assert.True(speed.Success, speed.Message);
        Assert.Single(ac.DeferredDispatches);
        ac.PendingWarnings.Clear();

        Assert.True(Send(ac, "DCT SJC").Success);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by DCT SJC", StringComparison.Ordinal) && w.Contains("CAPP I28R", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// With a pilot-reaction delay configured, a fresh instruction is judged and supersedes at issue, then is deferred through
    /// DeferForReaction instead of dispatched; the pending WAIT on its axis it cancels is named in the same warning (owner ruling W3).
    /// </summary>
    [Fact]
    public void ReactionDelayedInstruction_NamesThePendingWaitItCancels()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "WAIT 60 FH 270").Success);
        ac.PendingWarnings.Clear();

        CompoundCommand direct = Parse("DCT SJC");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);
        IssueJudgement judgement = CommandDispatcher.JudgeAtIssue(direct, ac, ctx, earlierPrerequisitePends: false);
        Assert.Null(judgement.Refusal);
        CommandDispatcher.SupersedeAtIssue(ac, direct, judgement.Superseded, ctx);
        SimulationEngine.DeferForReaction(ac, direct, 3, DispatchOrigin.Human, null);

        Assert.True(Assert.Single(ac.DeferredDispatches).IsReactionDelay);
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by DCT SJC", StringComparison.Ordinal) && w.Contains("FH 270", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// The phase path cancels pending WAITs by axis too, naming each (W3): a pattern aircraft keeps a pending destination
    /// change (APT occupies no axis) through a two-block tower transmission and loses a pending heading, with the warning.
    /// </summary>
    [Theory]
    [InlineData("WAIT 30 APT KMRY", true)]
    [InlineData("WAIT 30 FH 270", false)]
    public void PhaseHandledTransmission_CancelsPendingWaitsByAxis(string wait, bool survives)
    {
        AircraftState ac = N739TW();
        CommandResult entry = Send(ac, "ERD 31R");
        Assert.True(entry.Success, entry.Message);
        Assert.NotNull(ac.Phases?.CurrentPhase);
        Assert.True(Send(ac, wait).Success);
        ac.PendingWarnings.Clear();

        CommandResult tower = Send(ac, "ERD 31R; CTL 31R");

        Assert.True(tower.Success, tower.Message);
        Assert.Equal(survives ? 1 : 0, ac.DeferredDispatches.Count);
        Assert.Equal(!survives, ac.PendingWarnings.Any(w => w.Contains("FH 270", StringComparison.Ordinal)));
    }

    /// <summary>
    /// A conditional block later in the incoming transmission is additive, as a conditional transmission is (issue
    /// #181): it supersedes nothing until it fires. Today GetCompoundDimensions unions its axis into the supersede, so
    /// "CM 6000; AT 3000 FH 270" cancels a queued "at 2000ft: FH 180" that a bare "CM 6000" keeps.
    /// </summary>
    [Theory]
    [InlineData("AT 2000 FH 180", "CM 6000; AT 3000 FH 270")]
    [InlineData("AT 2000 CM 5000", "FH 090; AT 3000 CM 6000")]
    [InlineData("AT 2000 SPD 120", "FH 090; AT 3000 SPD 150")]
    public void LaterConditionalBlock_SupersedesNothingUntilItFires(string queued, string incoming)
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, queued).Success);
        string description = QueuedBlockDescription(ac);

        Assert.True(Send(ac, incoming).Success);

        Assert.True(StillQueued(ac, description), $"{incoming} cancelled the queued {description}: " + QueueDump(ac));
    }

    /// <summary>
    /// A queued forced instruction (FHN, CMN, SPDN) occupies the axis its unforced counterpart (FH, CM, SPD) does while it
    /// waits, so a fresh instruction on that axis cancels it rather than letting it fire over the new one later.
    /// </summary>
    [Theory]
    [InlineData("AT 2000 FHN 090", "FH 270")]
    [InlineData("AT 2000 CMN 50", "CM 6000")]
    [InlineData("AT 2000 SPDN 150", "SPD 120")]
    [InlineData("AT 2000 PS 0.5", "FH 270")]
    public void QueuedSimControlInstruction_GivesWayToAFreshInstructionOnItsAxis(string queued, string incoming)
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, queued).Success);
        string description = QueuedBlockDescription(ac);

        Assert.True(Send(ac, incoming).Success);

        Assert.False(StillQueued(ac, description), $"{incoming} kept the queued {description}: " + QueueDump(ac));
    }

    /// <summary>
    /// A reset still starts the aircraft over: WARP or DEL cancels a queued squawk, a pending WAIT that occupies no axis and
    /// a pilot-reaction deferral, so a delayed instruction sent just before it never fires.
    /// </summary>
    [Theory]
    [InlineData("WARP SJC")]
    [InlineData("DEL")]
    public void Reset_StillCancelsEveryQueuedBlockPendingWaitAndReactionDelay(string reset)
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "AT 2000 SQ 1234").Success);
        Assert.True(Send(ac, "WAIT 60 SQ 4321").Success);
        SimulationEngine.DeferForReaction(ac, Parse("FH 270"), 5, DispatchOrigin.Human, null);
        Assert.Equal(2, ac.DeferredDispatches.Count);

        CommandResult result = Send(ac, reset);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Trigger is not null));
        Assert.Empty(ac.DeferredDispatches);
    }

    /// <summary>
    /// WARPG is a reset on the surface: a jet parked at OAK NEW7, warped to another stand, loses its queued squawk, its
    /// pending WAIT and its pilot-reaction deferral.
    /// </summary>
    [Fact]
    public void WarpGround_CancelsEveryQueuedBlockPendingWaitAndReactionDelay()
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("OAK"));
        GroundNode[] stands = [.. layout.Nodes.Values.Where(n => n.Type == GroundNodeType.Parking)];
        GroundNode new7 = stands.First(n => string.Equals(n.Name, "NEW7", StringComparison.OrdinalIgnoreCase));
        GroundNode other = stands.First(n => n != new7);
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new7.Position,
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false, groundLayout: layout);
        Assert.True(CommandDispatcher.DispatchCompound(Parse("AT SJC SQ 1234"), ac, ctx).Success);
        Assert.True(CommandDispatcher.DispatchCompound(Parse("WAIT 60 SQ 4321"), ac, ctx).Success);
        SimulationEngine.DeferForReaction(ac, Parse("SQ 7777"), 5, DispatchOrigin.Human, null);

        CommandResult warp = CommandDispatcher.DispatchCompound(Parse($"WARPG @{other.Name}"), ac, ctx);

        Assert.True(warp.Success, warp.Message);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied && (b.Trigger is not null));
        Assert.Empty(ac.DeferredDispatches);
    }

    /// <summary>A WARP fired from a WAIT runs as a firing deferral: the pending conditionals it was queued beside are kept.</summary>
    [Fact]
    public void ResetFiredFromAWait_KeepsThePendingConditionals()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "AT 2000 SQ 1234").Success);
        string description = QueuedBlockDescription(ac);

        CommandResult warp = SendAsFiringDeferral(ac, "WARP SJC");

        Assert.True(warp.Success, warp.Message);
        Assert.True(StillQueued(ac, description), "the fired WARP wiped the queue: " + QueueDump(ac));
    }

    /// <summary>A fired destination change leaves a heading vector the controller assigned in place.</summary>
    [Fact]
    public void FiredDestinationChange_OnANonArrival_KeepsTheVector()
    {
        AircraftState ac = N739TW();
        Assert.True(Send(ac, "FH 270").Success);
        Assert.True(Send(ac, "AT 2000 APT MRY").Success);

        ac.Altitude = 1999;
        FlightPhysics.Update(ac, 1.0);

        Assert.Equal("KMRY", ac.FlightPlan.Destination);
        Assert.Equal(270, ac.Targets.AssignedMagneticHeading?.Degrees ?? -1, 0.5);
    }

    private static LatLon FixPosition(string fixName)
    {
        (double lat, double lon) = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition(fixName));
        return new LatLon(lat, lon);
    }

    /// <summary>
    /// An IFR B738 to KOAK, level at 16,000, joined to <paramref name="star"/> from <paramref name="distanceNm"/> before
    /// <paramref name="entryFix"/>.
    /// </summary>
    private AircraftState OnStar(string star, string entryFix, TrueHeading inbound, double distanceNm)
    {
        LatLon entry = FixPosition(entryFix);
        var ac = new AircraftState
        {
            Callsign = "SWA123",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(entry, inbound.ToReciprocal(), distanceNm),
            TrueHeading = inbound,
            TrueTrack = inbound,
            Altitude = 16_000,
            IndicatedAirspeed = 280,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "KLAX",
                Destination = "KOAK",
            },
        };
        ac.Targets.TargetTrueHeading = inbound;
        ac.Targets.TargetAltitude = 16_000;
        CommandResult jarr = Send(ac, $"JARR {star}");
        Assert.True(jarr.Success, jarr.Message);
        Assert.Equal(star, ac.Procedure.ActiveStarId);
        _output.WriteLine($"{star} route: {Route(ac)}");
        return ac;
    }

    /// <summary>
    /// A destination change cancels a STAR to the airport being left (AIM 5-4-1.a.2 by analogy): OAKES3 is published for
    /// KOAK only, so APT KSFO drops it and its legs, assigns present heading, holds the altitude and tells the RPO.
    /// </summary>
    [Fact]
    public void DestinationChange_CancelsAStarThatDoesNotServeTheNewAirport()
    {
        AircraftState ac = OnOakes3();
        Assert.Null(NavigationDatabase.Instance.GetStar("KSFO", "OAKES3"));
        double presentHeading = ac.MagneticHeading.Degrees;

        Assert.True(Send(ac, "APT KSFO").Success);

        Assert.Equal("KSFO", ac.FlightPlan.Destination);
        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
        Assert.Equal("", Route(ac));
        Assert.Equal(presentHeading, ac.Targets.AssignedMagneticHeading?.Degrees ?? -1, 0.5);
        Assert.Equal(16_000, ac.Targets.AssignedAltitude);
        Assert.Contains(ac.PendingWarnings, w => w.Contains("STAR OAKES3 cancelled by APT", StringComparison.Ordinal));
    }

    private AircraftState OnOakes3()
    {
        LatLon oakes = FixPosition("OAKES");
        return OnStar("OAKES3", "OAKES", new TrueHeading(GeoMath.BearingTo(oakes, FixPosition("GRUDG"))), 15);
    }

    /// <summary>
    /// A STAR cancelled for a new destination takes its published speeds with it (AIM 5-4-1.a.2, 7110.65 §5-7-1.e), as a
    /// vector off it does: the last crossed published speed, the last procedure speed and the published floor all end.
    /// </summary>
    [Fact]
    public void DestinationChange_StarCancel_EndsThePublishedSpeeds()
    {
        AircraftState ac = OnOakes3();
        ac.Procedure.LastCrossedPublishedSpeedKts = 250;
        ac.Procedure.LastProcedureSpeedKts = 250;
        ac.Targets.SpeedFloor = 210;

        Assert.True(Send(ac, "APT KSFO").Success);

        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.Null(ac.Procedure.LastCrossedPublishedSpeedKts);
        Assert.Null(ac.Procedure.LastProcedureSpeedKts);
        Assert.Null(ac.Targets.SpeedFloor);
    }

    /// <summary>
    /// On the clearance-limit direct with the STAR still set, a destination change turns the aircraft direct to the new
    /// airport (FollowTheNewClearanceLimit) and leaves no assigned heading beside that direct.
    /// </summary>
    [Fact]
    public void DestinationChange_OnTheClearanceLimitDirect_FliesTheNewDirectWithNoHeading()
    {
        AircraftState ac = OnOakes3();
        ac.Targets.NavigationRoute.Clear();
        ac.Targets.NavigationRoute.Add(Assert.IsType<NavigationTarget>(FlightPhysics.ClearanceLimitDirectTo("KOAK", ac.Position)));

        Assert.True(Send(ac, "APT KSFO").Success);

        NavigationTarget direct = Assert.Single(ac.Targets.NavigationRoute);
        Assert.True(direct.IsClearanceLimitDirect);
        Assert.Contains("SFO", direct.Name, StringComparison.Ordinal);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
    }

    /// <summary>
    /// A fix the controller appended after the STAR is kept and the STAR's legs before it go, with their published
    /// restrictions; with a route left there is no heading to assign.
    /// </summary>
    [Fact]
    public void DestinationChange_DropsTheStarLegsBeforeAnAppendedFix()
    {
        AircraftState ac = OnOakes3();
        ac.Targets.StripClearanceLimitDirect();
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SJC", Position = FixPosition("SJC") });

        Assert.True(Send(ac, "APT KSFO").Success);

        Assert.Equal("SJC", Route(ac));
        Assert.Null(ac.Targets.AssignedMagneticHeading);
    }

    /// <summary>
    /// The altitude held after the STAR is cancelled: the last assigned altitude stands when the aircraft was not descending
    /// via; when it was, the current altitude is held so the FMS does not level at the STAR's bottom (7110.65 §5-6-2.d NOTE).
    /// </summary>
    [Theory]
    [InlineData("DM 120", 12_000)]
    [InlineData("DVIA", 16_000)]
    public void DestinationChange_StarCancel_HoldsTheRightAltitude(string altitudeInstruction, double expected)
    {
        AircraftState ac = OnOakes3();
        CommandResult altitude = Send(ac, altitudeInstruction);
        Assert.True(altitude.Success, altitude.Message);

        Assert.True(Send(ac, "APT KSFO").Success);

        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.Equal(expected, ac.Targets.AssignedAltitude);
    }

    /// <summary>
    /// An expected approach is advisory: a later approach clearance has precedence (AIM 4-4-10.g), so a queued EAPP is
    /// cancelled, and named, when one is issued, and never fires over it.
    /// </summary>
    [Fact]
    public void ApproachClearance_CancelsAQueuedExpectedApproach()
    {
        AircraftState ac = OnOakes3();
        Assert.True(Send(ac, "AT 10000 EAPP I30").Success);
        string description = QueuedBlockDescription(ac);
        ac.PendingWarnings.Clear();

        CommandResult capp = Send(ac, "CAPP I28R");

        Assert.True(capp.Success, capp.Message);
        Assert.False(StillQueued(ac, description), "CAPP kept the queued EAPP: " + QueueDump(ac));
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by CAPP I28R", StringComparison.Ordinal) && w.Contains("EAPP I30", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// A pending WAIT holding an expected approach is overtaken by the approach clearance exactly as the same EAPP queued
    /// behind a trigger is: cancelled and named in the queue-clear warning, so it never fires over the clearance.
    /// </summary>
    [Fact]
    public void ApproachClearance_CancelsAPendingExpectedApproachWait()
    {
        AircraftState ac = OnOakes3();
        CommandResult wait = Send(ac, "WAIT 60 EAPP I30");
        Assert.True(wait.Success, wait.Message);
        Assert.Single(ac.DeferredDispatches);
        ac.PendingWarnings.Clear();

        CommandResult capp = Send(ac, "CAPP I28R");

        Assert.True(capp.Success, capp.Message);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by CAPP I28R", StringComparison.Ordinal) && w.Contains("EAPP I30", StringComparison.Ordinal)
        );
    }

    private static SimulationEngine EngineWith(AircraftState ac, int reactionDelaySeconds)
    {
        var engine = new SimulationEngine(new NullGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                CommandRunDelayMinSeconds = reactionDelaySeconds,
                CommandRunDelayMaxSeconds = reactionDelaySeconds,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        engine.World.AddAircraft(ac);
        return engine;
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static bool HoldsExpectedApproach(AircraftState ac) =>
        ac.DeferredDispatches.Any(d => d.Payload.Blocks.SelectMany(b => b.Commands).Any(c => c is ExpectApproachCommand));

    /// <summary>
    /// A WAIT-fired approach clearance cancels a pending expected-approach WAIT, through the engine's own deferral firing
    /// (which sets the other deferrals aside while one fires): the EAPP never fires over the clearance.
    /// </summary>
    [Fact]
    public void WaitFiredApproachClearance_CancelsAPendingExpectedApproachWait()
    {
        AircraftState ac = OnOakes3();
        SimulationEngine engine = EngineWith(ac, reactionDelaySeconds: 0);
        Assert.True(engine.SendCommand(ac.Callsign, "WAIT 60 EAPP I30").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "WAIT 20 CAPP I28R").Success);
        Assert.True(HoldsExpectedApproach(ac));

        Tick(engine, 25);

        Assert.False(HoldsExpectedApproach(ac), "the fired CAPP left the EAPP WAIT pending");
        Assert.Empty(ac.DeferredDispatches);
    }

    /// <summary>
    /// With a pilot-reaction delay the approach clearance is deferred, and when it fires it cancels both the queued
    /// expected approach and the pending expected-approach WAIT; neither fires over the clearance.
    /// </summary>
    [Fact]
    public void ReactionDelayedApproachClearance_CancelsTheQueuedAndPendingExpectedApproaches()
    {
        AircraftState ac = OnOakes3();
        Assert.True(Send(ac, "AT 10000 EAPP I30").Success);
        string description = QueuedBlockDescription(ac);
        Assert.True(Send(ac, "WAIT 60 EAPP I31").Success);
        SimulationEngine engine = EngineWith(ac, reactionDelaySeconds: 3);

        CommandResult capp = engine.SendCommand(ac.Callsign, "CAPP I28R");
        Assert.True(capp.Success, capp.Message);
        Assert.True(HoldsExpectedApproach(ac));
        Assert.True(StillQueued(ac, description), "the deferral dropped the EAPP before the pilot complied: " + QueueDump(ac));

        Tick(engine, 10);

        Assert.False(StillQueued(ac, description), "the fired CAPP kept the queued EAPP: " + QueueDump(ac));
        Assert.False(HoldsExpectedApproach(ac), "the fired CAPP left the EAPP WAIT pending");
    }

    /// <summary>
    /// A mixed queued block loses only its expected approach: the squawk beside it stays armed on the same trigger, and
    /// the warning names only the EAPP.
    /// </summary>
    [Fact]
    public void ApproachClearance_SplitsTheExpectedApproachOutOfAMixedBlock()
    {
        AircraftState ac = OnOakes3();
        Assert.True(Send(ac, "AT 10000 EAPP I30, SQ 1234").Success);
        ac.PendingWarnings.Clear();

        Assert.True(Send(ac, "CAPP I28R").Success);

        CommandBlock kept = Assert.Single(ac.Queue.Blocks, b => !b.IsApplied && (b.Trigger is not null));
        Assert.Contains("SQ 1234", kept.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("EAPP", kept.Description, StringComparison.Ordinal);
        string warning = Assert.Single(ac.PendingWarnings, w => w.Contains("queue cleared by CAPP I28R", StringComparison.Ordinal));
        Assert.Contains("EAPP I30", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("SQ 1234", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// A queued expected approach whose parsed commands are missing (a restored block that was not rehydrated) cannot be
    /// split, so the approach clearance drops it whole rather than letting it fire over the clearance.
    /// </summary>
    [Fact]
    public void ApproachClearance_DropsAnUnsplittableExpectedApproachBlockWhole()
    {
        AircraftState ac = OnOakes3();
        Assert.True(Send(ac, "AT 10000 EAPP I30").Success);
        string description = QueuedBlockDescription(ac);
        ac.Queue.Blocks.Single(b => b.Description == description).ParsedCommands = null;

        Assert.True(Send(ac, "CAPP I28R").Success);

        Assert.False(StillQueued(ac, description), "CAPP kept the unsplittable EAPP block: " + QueueDump(ac));
    }

    /// <summary>A lone pattern entry the active phase takes also drops a queued expected approach (AIM 4-4-10.g).</summary>
    [Fact]
    public void PhaseHandledPatternEntry_DropsAQueuedExpectedApproach()
    {
        AircraftState ac = N739TW();
        CommandResult entry = Send(ac, "ERD 31R");
        Assert.True(entry.Success, entry.Message);
        Assert.NotNull(ac.Phases?.CurrentPhase);
        CommandResult queued = Send(ac, "AT SJC EAPP I30 KOAK");
        Assert.True(queued.Success, queued.Message);
        string description = QueuedBlockDescription(ac);

        CommandResult again = Send(ac, "ERD 31R");

        Assert.True(again.Success, again.Message);
        Assert.False(StillQueued(ac, description), "the pattern entry kept the queued EAPP: " + QueueDump(ac));
        Assert.Contains(
            ac.PendingWarnings,
            w => w.Contains("queue cleared by ERD 31R", StringComparison.Ordinal) && w.Contains("EAPP I30", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// Holding at the clearance limit with the STAR still set, a destination change sends the aircraft direct to the new
    /// airport with no assigned heading beside the direct (the STAR cancel's present heading gives way to it).
    /// </summary>
    [Fact]
    public void DestinationChange_InTheClearanceLimitHold_FliesTheNewDirectWithNoHeading()
    {
        AircraftState ac = OnOakes3();
        ac.Targets.NavigationRoute.Clear();
        LatLon koak = new(37.7213, -122.2208);
        NavigationCommandHandler.InstallHoldingPhase(
            ac,
            new HoldingPatternPhase
            {
                FixName = "KOAK",
                FixLat = koak.Lat,
                FixLon = koak.Lon,
                InboundCourse = 270,
                LegLength = 1.0,
                IsMinuteBased = true,
                Direction = TurnDirection.Right,
                IsClearanceLimitHold = true,
            }
        );
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        CommandResult apt = Send(ac, "APT KSFO");

        Assert.True(apt.Success, apt.Message);
        NavigationTarget direct = Assert.Single(ac.Targets.NavigationRoute);
        Assert.True(direct.IsClearanceLimitDirect);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
    }

    /// <summary>
    /// A STAR that also serves the new airport is kept: PIRAT3 is published for both KOAK and KSFO, so APT KSFO leaves the
    /// aircraft on it, route and all.
    /// </summary>
    [Fact]
    public void DestinationChange_KeepsAStarThatAlsoServesTheNewAirport()
    {
        AircraftState ac = OnStar("PIRAT3", "PIRAT", new TrueHeading(90), 20);
        Assert.NotNull(NavigationDatabase.Instance.GetStar("KSFO", "PIRAT3"));
        string route = Route(ac);

        Assert.True(Send(ac, "APT KSFO").Success);

        Assert.Equal("KSFO", ac.FlightPlan.Destination);
        Assert.Equal("PIRAT3", ac.Procedure.ActiveStarId);
        Assert.Equal(route, Route(ac));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("cancelled by APT", StringComparison.Ordinal));
    }

    /// <summary>
    /// YAAT-90(b): the exit verbs are tower commands (7110.65 §3-10-9.b), not ground commands, so an exit instruction
    /// dispatched to a phase-less aircraft fails its dry run — and the dry run validates a clone. The real queue,
    /// the queued surface block included, must come out of the refused dispatch exactly as it went in.
    /// </summary>
    [Fact]
    public void RefusedExitInstruction_LeavesTheQueuedSurfaceBlockInPlace()
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("OAK"));
        GroundNode stand = layout.Nodes.Values.First(n => n.Type == GroundNodeType.Parking);
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = stand.Position,
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
        };
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false, groundLayout: layout);
        CommandResult queued = CommandDispatcher.DispatchCompound(Parse("AT 5000 HS 28L"), ac, ctx);
        Assert.True(queued.Success, queued.Message);
        string before = QueueDump(ac);

        CommandResult exit = CommandDispatcher.DispatchCompound(Parse("EL A"), ac, ctx);

        Assert.False(exit.Success, $"a phase-less aircraft must refuse the exit instruction, but got: {exit.Message}");
        Assert.Contains("requires an active runway assignment", exit.Message);
        Assert.Equal(before, QueueDump(ac));
    }
}
