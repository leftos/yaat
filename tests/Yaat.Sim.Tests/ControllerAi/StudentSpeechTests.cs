using Xunit;
using Yaat.ControllerAi;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// What an AI position may say (<see cref="StudentSpeech"/>): the radio instructions and scope entries of a student, never an RPO
/// shortcut, and the engine sink that dispatches nothing else.
/// </summary>
public class StudentSpeechTests
{
    /// <summary>Whether an AI position may issue a command type.</summary>
    public enum Verdict
    {
        CanSay,
        Refused,

        /// <summary>No parsed command maps to the type, so there is nothing to judge.</summary>
        NoCommand,
    }

    private static readonly Dictionary<CanonicalCommandType, Verdict> Verdicts = new()
    {
        { CanonicalCommandType.FlyHeading, Verdict.CanSay },
        { CanonicalCommandType.TurnLeft, Verdict.CanSay },
        { CanonicalCommandType.TurnRight, Verdict.CanSay },
        { CanonicalCommandType.RelativeLeft, Verdict.CanSay },
        { CanonicalCommandType.RelativeRight, Verdict.CanSay },
        { CanonicalCommandType.FlyPresentHeading, Verdict.CanSay },
        { CanonicalCommandType.ClimbMaintain, Verdict.CanSay },
        { CanonicalCommandType.DescendMaintain, Verdict.CanSay },
        { CanonicalCommandType.Speed, Verdict.CanSay },
        { CanonicalCommandType.ForceSpeedFinal, Verdict.Refused },
        { CanonicalCommandType.Squawk, Verdict.CanSay },
        { CanonicalCommandType.SquawkVfr, Verdict.CanSay },
        { CanonicalCommandType.SquawkNormal, Verdict.CanSay },
        { CanonicalCommandType.SquawkStandby, Verdict.CanSay },
        { CanonicalCommandType.Ident, Verdict.CanSay },
        { CanonicalCommandType.RandomSquawk, Verdict.CanSay },
        { CanonicalCommandType.SquawkAll, Verdict.Refused },
        { CanonicalCommandType.SquawkNormalAll, Verdict.Refused },
        { CanonicalCommandType.SquawkStandbyAll, Verdict.Refused },
        { CanonicalCommandType.DirectTo, Verdict.CanSay },
        { CanonicalCommandType.AppendDirectTo, Verdict.CanSay },
        { CanonicalCommandType.Delete, Verdict.Refused },
        { CanonicalCommandType.Assume, Verdict.Refused },
        { CanonicalCommandType.Unassume, Verdict.Refused },
        { CanonicalCommandType.Pause, Verdict.Refused },
        { CanonicalCommandType.Unpause, Verdict.Refused },
        { CanonicalCommandType.SimRate, Verdict.Refused },
        { CanonicalCommandType.Wait, Verdict.Refused },
        { CanonicalCommandType.WaitDistance, Verdict.Refused },
        { CanonicalCommandType.Timer, Verdict.Refused },
        { CanonicalCommandType.Bookmark, Verdict.Refused },
        { CanonicalCommandType.Flag, Verdict.Refused },
        { CanonicalCommandType.LineUpAndWait, Verdict.CanSay },
        { CanonicalCommandType.ClearedForTakeoff, Verdict.CanSay },
        { CanonicalCommandType.CancelTakeoffClearance, Verdict.CanSay },
        { CanonicalCommandType.GoAround, Verdict.CanSay },
        { CanonicalCommandType.ClearedToLand, Verdict.CanSay },
        { CanonicalCommandType.LandAndHoldShort, Verdict.CanSay },
        { CanonicalCommandType.CancelLandingClearance, Verdict.CanSay },
        { CanonicalCommandType.ForceLanding, Verdict.Refused },
        { CanonicalCommandType.TouchAndGo, Verdict.CanSay },
        { CanonicalCommandType.StopAndGo, Verdict.CanSay },
        { CanonicalCommandType.LowApproach, Verdict.CanSay },
        { CanonicalCommandType.ClearedForOption, Verdict.CanSay },
        { CanonicalCommandType.EnterLeftDownwind, Verdict.CanSay },
        { CanonicalCommandType.EnterRightDownwind, Verdict.CanSay },
        { CanonicalCommandType.EnterLeftCrosswind, Verdict.CanSay },
        { CanonicalCommandType.EnterRightCrosswind, Verdict.CanSay },
        { CanonicalCommandType.EnterLeftBase, Verdict.CanSay },
        { CanonicalCommandType.EnterRightBase, Verdict.CanSay },
        { CanonicalCommandType.EnterFinal, Verdict.CanSay },
        { CanonicalCommandType.MakeLeftTraffic, Verdict.CanSay },
        { CanonicalCommandType.MakeRightTraffic, Verdict.CanSay },
        { CanonicalCommandType.TurnCrosswind, Verdict.CanSay },
        { CanonicalCommandType.TurnDownwind, Verdict.CanSay },
        { CanonicalCommandType.TurnBase, Verdict.CanSay },
        { CanonicalCommandType.ExtendPattern, Verdict.CanSay },
        { CanonicalCommandType.MakeShortApproach, Verdict.CanSay },
        { CanonicalCommandType.MakeLeft360, Verdict.CanSay },
        { CanonicalCommandType.MakeRight360, Verdict.CanSay },
        { CanonicalCommandType.MakeLeft270, Verdict.CanSay },
        { CanonicalCommandType.MakeRight270, Verdict.CanSay },
        { CanonicalCommandType.CircleAirport, Verdict.CanSay },
        { CanonicalCommandType.PatternSize, Verdict.CanSay },
        { CanonicalCommandType.MakeNormalApproach, Verdict.CanSay },
        { CanonicalCommandType.Cancel270, Verdict.CanSay },
        { CanonicalCommandType.MakeLeftSTurns, Verdict.CanSay },
        { CanonicalCommandType.MakeRightSTurns, Verdict.CanSay },
        { CanonicalCommandType.OffsetLeftPattern, Verdict.CanSay },
        { CanonicalCommandType.OffsetRightPattern, Verdict.CanSay },
        { CanonicalCommandType.Plan270, Verdict.CanSay },
        { CanonicalCommandType.HoldPresentPosition360Left, Verdict.CanSay },
        { CanonicalCommandType.HoldPresentPosition360Right, Verdict.CanSay },
        { CanonicalCommandType.HoldPresentPositionHover, Verdict.CanSay },
        { CanonicalCommandType.HoldAtFixLeft, Verdict.CanSay },
        { CanonicalCommandType.HoldAtFixRight, Verdict.CanSay },
        { CanonicalCommandType.HoldAtFixHover, Verdict.CanSay },
        { CanonicalCommandType.Pushback, Verdict.CanSay },
        { CanonicalCommandType.PushbackMulti, Verdict.CanSay },
        { CanonicalCommandType.ForcedPushback, Verdict.Refused },
        { CanonicalCommandType.ForcedPushbackMulti, Verdict.Refused },
        { CanonicalCommandType.PushbackPast, Verdict.CanSay },
        { CanonicalCommandType.Taxi, Verdict.CanSay },
        { CanonicalCommandType.TaxiAuto, Verdict.Refused },
        { CanonicalCommandType.HoldPosition, Verdict.CanSay },
        { CanonicalCommandType.Resume, Verdict.CanSay },
        { CanonicalCommandType.CrossRunway, Verdict.CanSay },
        { CanonicalCommandType.HoldShort, Verdict.CanSay },
        { CanonicalCommandType.AssignRunway, Verdict.CanSay },
        { CanonicalCommandType.FollowGround, Verdict.CanSay },
        { CanonicalCommandType.GiveWay, Verdict.CanSay },
        { CanonicalCommandType.ExitLeft, Verdict.CanSay },
        { CanonicalCommandType.ExitRight, Verdict.CanSay },
        { CanonicalCommandType.ExitTaxiway, Verdict.CanSay },
        { CanonicalCommandType.TaxiAll, Verdict.Refused },
        { CanonicalCommandType.BreakConflict, Verdict.Refused },
        { CanonicalCommandType.ClearRunway, Verdict.CanSay },
        { CanonicalCommandType.Go, Verdict.CanSay },
        { CanonicalCommandType.AirTaxi, Verdict.CanSay },
        { CanonicalCommandType.Land, Verdict.CanSay },
        { CanonicalCommandType.ClearedTakeoffPresent, Verdict.CanSay },
        { CanonicalCommandType.Add, Verdict.Refused },
        { CanonicalCommandType.SpawnNow, Verdict.Refused },
        { CanonicalCommandType.SpawnDelay, Verdict.Refused },
        { CanonicalCommandType.HoldForRelease, Verdict.Refused },
        { CanonicalCommandType.DisarmHoldForRelease, Verdict.Refused },
        { CanonicalCommandType.ReleaseDeparture, Verdict.Refused },
        { CanonicalCommandType.ActiveRunways, Verdict.Refused },
        { CanonicalCommandType.Cfr, Verdict.Refused },
        { CanonicalCommandType.SetActivePosition, Verdict.Refused },
        { CanonicalCommandType.TrackAircraft, Verdict.CanSay },
        { CanonicalCommandType.DropTrack, Verdict.CanSay },
        { CanonicalCommandType.InitiateHandoff, Verdict.CanSay },
        { CanonicalCommandType.ForceHandoff, Verdict.Refused },
        { CanonicalCommandType.AcceptHandoff, Verdict.CanSay },
        { CanonicalCommandType.CancelHandoff, Verdict.CanSay },
        { CanonicalCommandType.AcceptAllHandoffs, Verdict.Refused },
        { CanonicalCommandType.InitiateHandoffAll, Verdict.Refused },
        { CanonicalCommandType.PointOut, Verdict.CanSay },
        { CanonicalCommandType.Acknowledge, Verdict.CanSay },
        { CanonicalCommandType.RejectPointout, Verdict.CanSay },
        { CanonicalCommandType.RetractPointout, Verdict.CanSay },
        { CanonicalCommandType.ConvertPointout, Verdict.CanSay },
        { CanonicalCommandType.ForceQuicklook, Verdict.Refused },
        { CanonicalCommandType.ForceQuicklookClear, Verdict.Refused },
        { CanonicalCommandType.AcknowledgeConflictAlert, Verdict.CanSay },
        { CanonicalCommandType.InhibitConflictAlert, Verdict.CanSay },
        { CanonicalCommandType.SuppressConflictAlert, Verdict.CanSay },
        { CanonicalCommandType.InhibitDuplicateBeacon, Verdict.CanSay },
        { CanonicalCommandType.PilotReportedAltitude, Verdict.CanSay },
        { CanonicalCommandType.LeaderDirection, Verdict.CanSay },
        { CanonicalCommandType.JRing, Verdict.CanSay },
        { CanonicalCommandType.Cone, Verdict.CanSay },
        { CanonicalCommandType.GhostTrack, Verdict.Refused },
        { CanonicalCommandType.RepositionToLocation, Verdict.Refused },
        { CanonicalCommandType.RepositionMove, Verdict.Refused },
        { CanonicalCommandType.Annotate, Verdict.Refused },
        { CanonicalCommandType.Scratchpad1, Verdict.CanSay },
        { CanonicalCommandType.Scratchpad2, Verdict.CanSay },
        { CanonicalCommandType.TemporaryAltitude, Verdict.CanSay },
        { CanonicalCommandType.Cruise, Verdict.CanSay },
        { CanonicalCommandType.OnHandoff, Verdict.CanSay },
        { CanonicalCommandType.OnHoldShort, Verdict.NoCommand },
        { CanonicalCommandType.OnTheGo, Verdict.NoCommand },
        { CanonicalCommandType.CancelAutoDelete, Verdict.Refused },
        { CanonicalCommandType.Contact, Verdict.CanSay },
        { CanonicalCommandType.FrequencyChangeApproved, Verdict.CanSay },
        { CanonicalCommandType.ClearedBravoAirspace, Verdict.CanSay },
        { CanonicalCommandType.AcknowledgePilotContact, Verdict.CanSay },
        { CanonicalCommandType.SayAgain, Verdict.Refused },
        { CanonicalCommandType.SayAgainUnaddressed, Verdict.Refused },
        { CanonicalCommandType.SayStandByUnaddressed, Verdict.Refused },
        { CanonicalCommandType.CoordinationRelease, Verdict.Refused },
        { CanonicalCommandType.CoordinationHold, Verdict.Refused },
        { CanonicalCommandType.CoordinationRecall, Verdict.Refused },
        { CanonicalCommandType.CoordinationAcknowledge, Verdict.Refused },
        { CanonicalCommandType.CoordinationAutoAck, Verdict.Refused },
        { CanonicalCommandType.CoordinationDelete, Verdict.Refused },
        { CanonicalCommandType.CoordinationReorder, Verdict.Refused },
        { CanonicalCommandType.CoordinationModify, Verdict.Refused },
        { CanonicalCommandType.Say, Verdict.Refused },
        { CanonicalCommandType.SaySpeed, Verdict.CanSay },
        { CanonicalCommandType.SayMach, Verdict.CanSay },
        { CanonicalCommandType.SayExpectedApproach, Verdict.CanSay },
        { CanonicalCommandType.SayAltitude, Verdict.CanSay },
        { CanonicalCommandType.SayHeading, Verdict.CanSay },
        { CanonicalCommandType.SayPosition, Verdict.CanSay },
        { CanonicalCommandType.ForceDirectTo, Verdict.Refused },
        { CanonicalCommandType.AppendForceDirectTo, Verdict.Refused },
        { CanonicalCommandType.TurnLeftDirectTo, Verdict.CanSay },
        { CanonicalCommandType.TurnRightDirectTo, Verdict.CanSay },
        { CanonicalCommandType.ExpectApproach, Verdict.CanSay },
        { CanonicalCommandType.ClearedApproach, Verdict.CanSay },
        { CanonicalCommandType.JoinApproach, Verdict.CanSay },
        { CanonicalCommandType.ClearedApproachStraightIn, Verdict.CanSay },
        { CanonicalCommandType.JoinApproachStraightIn, Verdict.CanSay },
        { CanonicalCommandType.ClearedApproachForce, Verdict.Refused },
        { CanonicalCommandType.JoinApproachForce, Verdict.Refused },
        { CanonicalCommandType.JoinFinalApproachCourse, Verdict.CanSay },
        { CanonicalCommandType.JoinStar, Verdict.CanSay },
        { CanonicalCommandType.JoinAirway, Verdict.CanSay },
        { CanonicalCommandType.ClearedIntoMilitaryRoute, Verdict.CanSay },
        { CanonicalCommandType.MaintainMilitaryRouteAltitudes, Verdict.CanSay },
        { CanonicalCommandType.ClearedOutOfMilitaryRoute, Verdict.CanSay },
        { CanonicalCommandType.SayExitFixEstimate, Verdict.CanSay },
        { CanonicalCommandType.ClearedToConductRefueling, Verdict.CanSay },
        { CanonicalCommandType.JoinRadialOutbound, Verdict.CanSay },
        { CanonicalCommandType.JoinRadialInbound, Verdict.CanSay },
        { CanonicalCommandType.HoldingPattern, Verdict.CanSay },
        { CanonicalCommandType.PositionTurnAltitudeClearance, Verdict.CanSay },
        { CanonicalCommandType.PositionTurnAltitudeClearanceForce, Verdict.Refused },
        { CanonicalCommandType.ClimbVia, Verdict.CanSay },
        { CanonicalCommandType.DescendVia, Verdict.CanSay },
        { CanonicalCommandType.CrossFix, Verdict.CanSay },
        { CanonicalCommandType.DepartFix, Verdict.CanSay },
        { CanonicalCommandType.ListApproaches, Verdict.Refused },
        { CanonicalCommandType.ClearedVisualApproach, Verdict.CanSay },
        { CanonicalCommandType.ClearedVisualApproachForce, Verdict.Refused },
        { CanonicalCommandType.Follow, Verdict.CanSay },
        { CanonicalCommandType.FollowForce, Verdict.Refused },
        { CanonicalCommandType.ReportFieldInSight, Verdict.CanSay },
        { CanonicalCommandType.ReportFieldInSightForced, Verdict.Refused },
        { CanonicalCommandType.ReportTrafficInSight, Verdict.CanSay },
        { CanonicalCommandType.ReportTrafficInSightForced, Verdict.Refused },
        { CanonicalCommandType.Report, Verdict.CanSay },
        { CanonicalCommandType.SafetyAlert, Verdict.CanSay },
        { CanonicalCommandType.WakeAdvisory, Verdict.CanSay },
        { CanonicalCommandType.ResumeNormalSpeed, Verdict.CanSay },
        { CanonicalCommandType.ResumePublishedSpeed, Verdict.CanSay },
        { CanonicalCommandType.ReduceToFinalApproachSpeed, Verdict.CanSay },
        { CanonicalCommandType.DeleteSpeedRestrictions, Verdict.CanSay },
        { CanonicalCommandType.Expedite, Verdict.CanSay },
        { CanonicalCommandType.NormalRate, Verdict.CanSay },
        { CanonicalCommandType.Mach, Verdict.CanSay },
        { CanonicalCommandType.SpeedMax, Verdict.CanSay },
        { CanonicalCommandType.ForceHeading, Verdict.Refused },
        { CanonicalCommandType.ForceAltitude, Verdict.Refused },
        { CanonicalCommandType.ForceSpeed, Verdict.Refused },
        { CanonicalCommandType.Warp, Verdict.Refused },
        { CanonicalCommandType.WarpGround, Verdict.Refused },
        { CanonicalCommandType.DeleteQueuedCommands, Verdict.Refused },
        { CanonicalCommandType.ShowQueuedCommands, Verdict.Refused },
        { CanonicalCommandType.Consolidate, Verdict.Refused },
        { CanonicalCommandType.ConsolidateFull, Verdict.Refused },
        { CanonicalCommandType.Deconsolidate, Verdict.Refused },
        { CanonicalCommandType.ChangeDestination, Verdict.Refused },
        { CanonicalCommandType.CreateFlightPlan, Verdict.Refused },
        { CanonicalCommandType.CreateVfrFlightPlan, Verdict.Refused },
        { CanonicalCommandType.CreateAbbreviatedFlightPlan, Verdict.Refused },
        { CanonicalCommandType.SetRemarks, Verdict.Refused },
        { CanonicalCommandType.Note, Verdict.Refused },
        { CanonicalCommandType.CancelIfr, Verdict.CanSay },
        { CanonicalCommandType.StripMove, Verdict.Refused },
        { CanonicalCommandType.StripScan, Verdict.Refused },
        { CanonicalCommandType.StripDelete, Verdict.Refused },
        { CanonicalCommandType.StripOffset, Verdict.Refused },
        { CanonicalCommandType.HalfStripCreate, Verdict.Refused },
        { CanonicalCommandType.HalfStripAmend, Verdict.Refused },
        { CanonicalCommandType.HalfStripDelete, Verdict.Refused },
        { CanonicalCommandType.HalfStripMove, Verdict.Refused },
        { CanonicalCommandType.HalfStripOffset, Verdict.Refused },
        { CanonicalCommandType.HalfStripSlide, Verdict.Refused },
        { CanonicalCommandType.SeparatorCreate, Verdict.Refused },
        { CanonicalCommandType.SeparatorDelete, Verdict.Refused },
        { CanonicalCommandType.SeparatorEdit, Verdict.Refused },
        { CanonicalCommandType.SeparatorMove, Verdict.Refused },
        { CanonicalCommandType.RackSort, Verdict.Refused },
        { CanonicalCommandType.BlankCreate, Verdict.Refused },
        { CanonicalCommandType.BlankDelete, Verdict.Refused },
        { CanonicalCommandType.TdlsQueue, Verdict.Refused },
        { CanonicalCommandType.TdlsSend, Verdict.Refused },
        { CanonicalCommandType.TdlsWilco, Verdict.Refused },
        { CanonicalCommandType.TdlsDump, Verdict.Refused },
        { CanonicalCommandType.TdlsOpsConfig, Verdict.Refused },
        { CanonicalCommandType.SetTurnRate, Verdict.Refused },
        { CanonicalCommandType.AsdexScratchpad1, Verdict.CanSay },
        { CanonicalCommandType.AsdexScratchpad2, Verdict.CanSay },
        { CanonicalCommandType.AsdexCallsign, Verdict.CanSay },
        { CanonicalCommandType.AsdexBeaconCode, Verdict.CanSay },
        { CanonicalCommandType.AsdexCategory, Verdict.CanSay },
        { CanonicalCommandType.AsdexAircraftType, Verdict.CanSay },
        { CanonicalCommandType.AsdexFix, Verdict.CanSay },
        { CanonicalCommandType.AsdexTagTarget, Verdict.CanSay },
        { CanonicalCommandType.AsdexTerminate, Verdict.CanSay },
        { CanonicalCommandType.AsdexSuspend, Verdict.CanSay },
        { CanonicalCommandType.AsdexUnsuspend, Verdict.CanSay },
        { CanonicalCommandType.AsdexInhibitAlerts, Verdict.CanSay },
        { CanonicalCommandType.AsdexEnableAllAlerts, Verdict.Refused },
        { CanonicalCommandType.ReRouteTaxi, Verdict.CanSay },
        { CanonicalCommandType.TaxiToParking, Verdict.NoCommand },
        { CanonicalCommandType.OnCourse, Verdict.CanSay },
        { CanonicalCommandType.RemainOutsideBravo, Verdict.CanSay },
        { CanonicalCommandType.DescendViaExceptSpeed, Verdict.CanSay },
        { CanonicalCommandType.PresentAltitude, Verdict.CanSay },
        { CanonicalCommandType.CancelAltitudeRestriction, Verdict.CanSay },
        { CanonicalCommandType.BlankMove, Verdict.Refused },
        { CanonicalCommandType.Monitor, Verdict.CanSay },
    };

    /// <summary>
    /// Commands of every type. A bare <c>SQ</c> is left out: it shares its type with <c>SQ {code}</c> but is no radio instruction.
    /// </summary>
    private static readonly ILookup<CanonicalCommandType, ParsedCommand> Samples = AllCommands()
        .Where(command => command is not (UnsupportedCommand or SquawkResetCommand))
        .ToLookup(CommandDescriber.ToCanonicalType);

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StudentSpeechTests()
    {
        TestVnasData.EnsureInitialized();
    }

    public static TheoryData<CanonicalCommandType, Verdict> VerdictRows()
    {
        var rows = new TheoryData<CanonicalCommandType, Verdict>();
        foreach ((CanonicalCommandType type, Verdict verdict) in Verdicts)
        {
            rows.Add(type, verdict);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(VerdictRows))]
    public void EveryCommandType_HasItsVerdict(CanonicalCommandType type, Verdict verdict)
    {
        List<ParsedCommand> commands = [.. Samples[type]];

        Assert.Equal(verdict == Verdict.NoCommand, commands.Count == 0);
        Assert.All(commands, command => Assert.Equal(verdict == Verdict.CanSay, StudentSpeech.CanSay(command)));
    }

    [Fact]
    public void VerdictTable_CoversEveryCommandType() =>
        Assert.DoesNotContain(Enum.GetValues<CanonicalCommandType>(), type => !Verdicts.ContainsKey(type));

    [Theory]
    [InlineData("TAXI T U W W1 30")]
    [InlineData("TAXI B @29")]
    [InlineData("PUSH")]
    [InlineData("PUSH T")]
    [InlineData("PUSH $1")]
    [InlineData("CROSS 28R")]
    [InlineData("CT OAK_TWR")]
    [InlineData("STBY working on your route")]
    [InlineData("STBY")]
    [InlineData("HP")]
    public void WhatTheRulesIssue_CanBeSaid(string canonical)
    {
        Assert.True(CommandParser.ParseCompound(canonical).IsSuccess, canonical);
        Assert.True(StudentSpeech.CanSay(canonical), canonical);
    }

    [Theory]
    [InlineData("TAXIAUTO 30")]
    [InlineData("TAXIAUTO @29")]
    [InlineData("PUSHF")]
    [InlineData("FH 270; TAXIAUTO 30")]
    public void AnRpoShortcut_CannotBeSaid(string canonical)
    {
        Assert.True(CommandParser.ParseCompound(canonical).IsSuccess, canonical);
        Assert.False(StudentSpeech.CanSay(canonical), canonical);
    }

    [Theory]
    [InlineData("BOGUS 12")]
    [InlineData("TAXI")]
    [InlineData("** TAXI B 30")]
    [InlineData("**TAXI B 30")]
    [InlineData(" ** TAXI B 30")]
    [InlineData("FH 270; BOGUS 12")]
    public void TextThatIsNoPlainCommand_CannotBeSaid(string canonical) => Assert.False(StudentSpeech.CanSay(canonical), canonical);

    [Fact]
    public void ACommandTheParserCouldNotResolve_CannotBeSaid() =>
        Assert.False(StudentSpeech.CanSay(Assert.IsType<UnsupportedCommand>(ParsedCommandDummyFactory.CreateDummy(typeof(UnsupportedCommand)))));

    /// <summary>
    /// The arguments only an RPO has, a graph node, a marked point and <c>NODEL</c>: per command text, the record that carries it.
    /// </summary>
    public static TheoryData<string, Type> RpoArguments =>
        new()
        {
            { "TAXI #42 #43", typeof(TaxiCommand) },
            { "TAXI A #42", typeof(TaxiCommand) },
            { "TAXI A >#42 B", typeof(TaxiCommand) },
            { "TAXI A ~37.61523/-122.38604/090", typeof(TaxiCommand) },
            { "TAXI A RWY #42", typeof(TaxiCommand) },
            { "TAXI A 30 HS #42", typeof(TaxiCommand) },
            { "TAXI A 30 HS B@#42", typeof(TaxiCommand) },
            { "TAXI A 30 CROSS #42", typeof(TaxiCommand) },
            { "TAXI A 30 NODEL", typeof(TaxiCommand) },
            { "RTAXI A #42", typeof(ReRouteTaxiCommand) },
            { "RTAXI A HS #42", typeof(ReRouteTaxiCommand) },
            { "RTAXI A NODEL", typeof(ReRouteTaxiCommand) },
            { "PUSH #1926", typeof(PushbackCommand) },
            { "PUSH ~37.61523/-122.38604/090", typeof(PushbackCommand) },
            { "PUSHM $6A #1926", typeof(PushbackMultiCommand) },
            { "PUSHM $6A ~37.61523/-122.38604/090", typeof(PushbackMultiCommand) },
            { "PUSHP Y #1926 FACE N", typeof(PushbackPastCommand) },
            { "HS #42", typeof(HoldShortCommand) },
            { "CROSS #42", typeof(CrossRunwayCommand) },
            { "CROSS 28R HS #42", typeof(CrossRunwayCommand) },
            { "RES CROSS #42", typeof(ResumeCommand) },
            { "RES HS #42", typeof(ResumeCommand) },
            { "GIVEWAY SWA1 #42", typeof(GiveWayCommand) },
            { "EL NODEL", typeof(ExitLeftCommand) },
            { "ER NODEL", typeof(ExitRightCommand) },
            { "EXIT B NODEL", typeof(ExitTaxiwayCommand) },
            { "CLAND NODEL", typeof(ClearedToLandCommand) },
            { "LAND @H1 NODEL", typeof(LandCommand) },
            { "EL #42", typeof(ExitLeftCommand) },
            { "ER #42", typeof(ExitRightCommand) },
            { "EXIT #42", typeof(ExitTaxiwayCommand) },
            { "LAND #42", typeof(LandCommand) },
            { "ATXI #42", typeof(AirTaxiCommand) },
        };

    [Theory]
    [MemberData(nameof(RpoArguments))]
    public void AnRpoArgument_CannotBeSaid(string canonical, Type record)
    {
        ParsedCommand command = Assert.Single(Assert.Single(CommandParser.ParseCompound(canonical).Value!.Blocks).Commands);

        Assert.IsType(record, command);
        Assert.False(StudentSpeech.CanSay(canonical), canonical);
    }

    /// <summary>Every record with a property that can hold such an argument has a row.</summary>
    [Fact]
    public void RpoArguments_CoverEveryRecordThatCanCarryOne()
    {
        HashSet<Type> covered = [.. RpoArguments.Select(row => row.Data.Item2)];
        Type[] carriers =
        [
            typeof(PushDestination),
            typeof(IReadOnlyList<PushDestination>),
            typeof(HoldShortTarget),
            typeof(List<HoldShortTarget>),
            typeof(IReadOnlyList<HoldShortTarget>),
            typeof(TaxiCommand),
        ];

        Assert.DoesNotContain(
            ParsedCommandDummyFactory.AllParsedCommandTypes.Where(type =>
                type.GetProperties().Any(property => (property.Name == "NoDelete") || carriers.Contains(property.PropertyType))
            ),
            type => !covered.Contains(type)
        );
    }

    [Theory]
    [InlineData("PUSH @B12")]
    [InlineData("PUSH T FACE N")]
    [InlineData("PUSHM $6A $6B")]
    [InlineData("PUSHP A $24 FACE S")]
    [InlineData("TAXI A $5A")]
    [InlineData("TAXI A $7B @E2")]
    [InlineData("TAXI A 30 HS B CROSS 28R")]
    [InlineData("RTAXI A B HS C")]
    [InlineData("HS B@J")]
    [InlineData("HS $17")]
    [InlineData("RES HS B")]
    [InlineData("EL B")]
    [InlineData("CLAND 28R")]
    [InlineData("LAND @H1")]
    public void ANamedPlace_CanBeSaid(string canonical) => Assert.True(StudentSpeech.CanSay(canonical), canonical);

    [Fact]
    public void EngineSink_RefusesAnRpoShortcut_WithoutDispatchingIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        var sink = new EngineAiCommandSink(engine);
        var request = new AiCommandRequest(1, ground, AiTestFixture.Callsign, "TAXIAUTO 30", new AiIntent("test", "because"), null);

        sink.Issue(request);

        Assert.Equal(new AiCommandOutcome(request, ReportKind.Refused, "not something a student could say"), Assert.Single(sink.DrainOutcomes()));
        Assert.Empty(engine.Scenario!.ActionLog);
        Assert.Null(engine.FindAircraft(AiTestFixture.Callsign)!.Ground.AssignedTaxiRoute);
    }

    private static bool HasAForcedFlag(Type type) => (type.GetProperty("Force") is not null) || (type.GetProperty("Forced") is not null);

    /// <summary>
    /// Each parsed command with its flags off, each one with a forced flag with it on, plus the values that pick another type of the same record.
    /// </summary>
    private static IEnumerable<ParsedCommand> AllCommands() =>
        [
            .. ParsedCommandDummyFactory.AllParsedCommandTypes.Select(ParsedCommandDummyFactory.CreateDummy).OfType<ParsedCommand>(),
            .. ParsedCommandDummies.ConcreteTypes().Where(HasAForcedFlag).Select(ParsedCommandDummies.Create).OfType<ParsedCommand>(),
            new ConsolidateCommand("1A", "1B", Full: true),
            .. Enum.GetValues<AsdexEditField>().Select(field => new AsdexEditCommand(field, "TEST")),
            .. Enum.GetValues<AsdexVerb>().Select(verb => new AsdexVerbCommand(verb)),
            new HoldPresentPosition360Command(TurnDirection.Left),
            new HoldPresentPosition360Command(TurnDirection.Right),
            new HoldAtFixOrbitCommand("TEST", 0, 0, TurnDirection.Left),
            new HoldAtFixOrbitCommand("TEST", 0, 0, TurnDirection.Right),
            new CreateFlightPlanCommand("VFR", "C172", PlannedAltitude.Ifr(4500), "KOAK KSFO"),
        ];
}
