using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Bookmarks;

/// <summary>
/// The timeline-bookmark bodies on the bare engine: the four mutating <c>BM</c> verbs (<c>ADD</c>, <c>REN</c>,
/// <c>DEL</c>, <c>DEL ALL</c>) write <see cref="SimScenarioState.Bookmarks"/> from engine state alone — the scenario's
/// clock and the issuing initials — so a run with no server behind it keeps the same list a live room does, and the
/// host is only told the set changed.
///
/// <para>
/// Bookmarks are <see cref="RecordingPolicy.Never"/>: they are timeline-global metadata the rewind paths carry over
/// verbatim, so a <c>BM</c> read back from a recording must stay inert or a rewind would duplicate every bookmark.
/// </para>
/// </summary>
public class BookmarkStepTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public BookmarkStepTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? Engine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        engine.Scenario!.ElapsedSeconds = 42;
        return engine;
    }

    private static CommandResult Issue(SimulationEngine engine, IActionHost host, string command) =>
        engine.Actions.Issue(new ActionInput("", command, "conn-1", "XX", Baked: null), host).Result;

    private static List<TimelineBookmark> Bookmarks(SimulationEngine engine) => engine.Scenario!.Bookmarks;

    [Fact]
    public void BmAdd_AddsOneBookmarkAtTheCurrentSecond_TaggedWithTheIssuersInitials()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        CommandResult result = Issue(engine, new AttendanceActionHost(), "BM ADD Go-around 28R");

        Assert.True(result.Success, result.Message);
        TimelineBookmark bookmark = Assert.Single(Bookmarks(engine));
        Assert.Equal("bm-0", bookmark.Id);
        Assert.Equal("Go-around 28R", bookmark.Name);
        Assert.Equal(42, bookmark.TimeSeconds);
        Assert.Equal("XX", bookmark.CreatorInitials);
        Assert.Equal("Bookmark bm-0 added at 00:42", result.Message);
    }

    [Fact]
    public void BmRename_ChangesTheLabelOfTheNamedBookmark()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.True(Issue(engine, host, "BM ADD first").Success);

        CommandResult result = Issue(engine, host, "BM REN bm-0 Conflict");

        Assert.True(result.Success, result.Message);
        Assert.Equal("Conflict", Assert.Single(Bookmarks(engine)).Name);
    }

    [Fact]
    public void BmDelete_RemovesThatBookmarkOnly()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.True(Issue(engine, host, "BM ADD first").Success);
        Assert.True(Issue(engine, host, "BM ADD second").Success);

        CommandResult result = Issue(engine, host, "BM DEL bm-0");

        Assert.True(result.Success, result.Message);
        Assert.Equal("second", Assert.Single(Bookmarks(engine)).Name);
    }

    [Fact]
    public void BmDeleteAll_ClearsTheList_AndCountsWhatItRemoved()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        Assert.True(Issue(engine, host, "BM ADD first").Success);
        Assert.True(Issue(engine, host, "BM ADD second").Success);

        CommandResult result = Issue(engine, host, "BM DEL ALL");

        Assert.True(result.Success, result.Message);
        Assert.Equal("Deleted 2 bookmark(s)", result.Message);
        Assert.Empty(Bookmarks(engine));
    }

    /// <summary>
    /// The broadcast seam: every verb that changed the set hands the host exactly one notification through the
    /// router's drain, and one the bodies refused hands it none — an unknown id and a <c>DEL ALL</c> over an empty
    /// list both leave the room with nothing to re-send.
    /// </summary>
    [Fact]
    public void EachMutatingVerb_RaisesOneBookmarkChange_AndARefusedOneRaisesNone()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        Assert.True(Issue(engine, host, "BM ADD first").Success);
        Assert.Equal(1, host.BookmarkChanges);

        Assert.True(Issue(engine, host, "BM REN bm-0 Conflict").Success);
        Assert.Equal(2, host.BookmarkChanges);

        Assert.False(Issue(engine, host, "BM DEL bm-999").Success);
        Assert.Equal(2, host.BookmarkChanges);

        Assert.True(Issue(engine, host, "BM DEL bm-0").Success);
        Assert.Equal(3, host.BookmarkChanges);

        Assert.True(Issue(engine, host, "BM ADD second").Success);
        Assert.True(Issue(engine, host, "BM DEL ALL").Success);
        Assert.Equal(5, host.BookmarkChanges);

        Assert.False(Issue(engine, host, "BM DEL ALL").Success);
        Assert.Equal(5, host.BookmarkChanges);
    }

    /// <summary>
    /// The Never policy, from the router: a <c>BM</c> in an older recording is refused before any body runs, so a
    /// rewind through it cannot re-add the bookmark the live run already carries over.
    /// </summary>
    [Fact]
    public void ABookmarkReadBackFromARecord_IsInert()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        ActionOutcome outcome = engine.Actions.Apply(new RecordedCommand(0, "", "BM ADD test", "XX", "conn-1"), new AttendanceActionHost());

        Assert.False(outcome.Result.Success);
        Assert.Empty(Bookmarks(engine));
    }

    private static CommandResult IssueTo(SimulationEngine engine, IActionHost host, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null), host).Result;

    [Fact]
    public void Flag_WithACallsign_AddsABookmarkNamingTheAircraft()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string callsign = engine.World.GetSnapshot()[0].Callsign;
        var host = new AttendanceActionHost();

        CommandResult result = IssueTo(engine, host, callsign.ToLowerInvariant(), "FLAG took the long way");

        Assert.True(result.Success, result.Message);
        TimelineBookmark flag = Assert.Single(Bookmarks(engine));
        Assert.Equal(new TimelineBookmark("bm-0", 42, "took the long way", "XX") { Callsign = callsign }, flag);
        Assert.Equal($"Flagged {callsign} at 00:42: took the long way", result.Message);
        Assert.Equal(1, host.BookmarkChanges);
    }

    [Fact]
    public void Flag_WithoutOne_AddsABookmarkWithNoAircraft()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        CommandResult result = Issue(engine, new AttendanceActionHost(), "FLAG ramp is gridlocked");

        Assert.True(result.Success, result.Message);
        TimelineBookmark flag = Assert.Single(Bookmarks(engine));
        Assert.Null(flag.Callsign);
        Assert.Equal("ramp is gridlocked", flag.Name);
        Assert.Equal("Flagged at 00:42: ramp is gridlocked", result.Message);
    }

    [Fact]
    public void Flag_WithACallsignNobodyHas_IsRefusedAndAddsNothing()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        CommandResult result = IssueTo(engine, host, "NOPE1", "FLAG took the long way");

        Assert.False(result.Success);
        Assert.Equal(ActionRefusals.AircraftNotFound("NOPE1"), result);
        Assert.Empty(Bookmarks(engine));
        Assert.Equal(0, host.BookmarkChanges);
    }

    [Fact]
    public void Flag_WithoutANote_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        CommandResult result = Issue(engine, new AttendanceActionHost(), "FLAG");

        Assert.False(result.Success);
        Assert.Contains("FLAG requires a note", result.Message);
        Assert.Empty(Bookmarks(engine));
    }

    [Fact]
    public void AddFlag_AtAnEarlierSecond_StandsThere()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        CommandResult result = engine.AddFlag(17, " turned late ", "SWA12", "XX");

        Assert.True(result.Success, result.Message);
        Assert.Equal(new TimelineBookmark("bm-0", 17, "turned late", "XX") { Callsign = "SWA12" }, Assert.Single(Bookmarks(engine)));
        Assert.Equal("bm-0", result.Message);
    }

    [Theory]
    [InlineData(9, null)]
    [InlineData(10, "first")]
    [InlineData(29.5, "first")]
    [InlineData(30, "second")]
    [InlineData(42, "second")]
    public void AddFlag_CarriesTheAircraftsLastReasonByThen(double second, string? expected)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        engine.Scenario!.TerminalLog.AddRange([
            Line(10, "Command", "SWA12", "STBY"),
            Line(10, RecordedTerminalEntry.WhyKind, "SWA12", "first"),
            Line(20, RecordedTerminalEntry.WhyKind, "UAL5", "another's"),
            Line(30, RecordedTerminalEntry.WhyKind, "SWA12", "second"),
            Line(35, "Response", "SWA12", "Hold position"),
        ]);

        engine.AddFlag(second, "note", "swa12", "XX");
        engine.AddFlag(second, "about none", null, "XX");

        Assert.Equal([expected, null], Bookmarks(engine).Select(b => b.Reason));

        static RecordedTerminalEntry Line(double at, string kind, string callsign, string message) =>
            new(at, DateTime.UnixEpoch.AddSeconds(at), "AI", kind, callsign, message);
    }

    /// <summary>A rewind and take-over leaves the dropped run's lines in the log, ahead of the lines appended after it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("new")]
    public void AddFlag_NeverTakesAReasonFromAnAbandonedRun(string? newReason)
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        engine.Scenario!.ElapsedSeconds = 800;
        engine.Scenario.TerminalLog.AddRange([Line(700, RecordedTerminalEntry.WhyKind, "abandoned"), Line(610, "Command", "STBY")]);
        if (newReason is not null)
        {
            engine.Scenario.TerminalLog.Add(Line(650, RecordedTerminalEntry.WhyKind, newReason));
        }

        engine.AddFlag(760, "note", "SWA12", "XX");

        Assert.Equal(newReason, Assert.Single(Bookmarks(engine)).Reason);

        static RecordedTerminalEntry Line(double at, string kind, string message) =>
            new(at, DateTime.UnixEpoch.AddSeconds(at), "AI", kind, "SWA12", message);
    }

    [Fact]
    public void AddFlag_ForAnAircraftThatLeft_KeepsTheCallsign()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string callsign = engine.World.GetSnapshot()[0].Callsign;
        engine.World.RemoveAircraft(callsign);
        Assert.Null(engine.FindAircraft(callsign));

        CommandResult result = engine.AddFlag(17, "left the ramp early", callsign, "XX");

        Assert.True(result.Success, result.Message);
        Assert.Equal(callsign, Assert.Single(Bookmarks(engine)).Callsign);
    }

    /// <summary>The current second itself and second 0 stand; anything outside them, or not a number, does not.</summary>
    [Fact]
    public void AddFlag_LaterThanNow_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        foreach (double outside in (double[])[42.5, 43, -1, double.NaN])
        {
            Assert.False(engine.AddFlag(outside, "turned late", null, "XX").Success);
        }

        Assert.Empty(Bookmarks(engine));
        Assert.True(engine.AddFlag(42, "now", null, "XX").Success);
        Assert.True(engine.AddFlag(0, "at the start", null, "XX").Success);
    }

    [Fact]
    public void AddFlag_WithoutANote_IsRefused()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        Assert.False(engine.AddFlag(17, "", "SWA12", "XX").Success);
        Assert.False(engine.AddFlag(17, "   ", "SWA12", "XX").Success);
        Assert.Empty(Bookmarks(engine));
    }

    /// <summary>A flag is not an action: nothing is logged for it, and one read back from a record stays inert.</summary>
    [Fact]
    public void Flag_IsNeverRecorded()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        int loggedBefore = engine.Scenario!.ActionLog.Count;

        ActionOutcome issued = engine.Actions.Issue(new ActionInput("", "FLAG x", "conn-1", "XX", Baked: null), host);

        Assert.True(issued.Result.Success, issued.Result.Message);
        Assert.Equal(new ActionTrace(RecordedCommandKind.Flag, ActionScope.Global), issued.Trace);
        Assert.Equal(loggedBefore, engine.Scenario.ActionLog.Count);
        Assert.False(ActionRouter.WouldRecord("FLAG x"));

        ActionOutcome replayed = engine.Actions.Apply(new RecordedCommand(0, "", "FLAG y", "XX", "conn-1"), host);

        Assert.False(replayed.Result.Success);
        Assert.Equal("x", Assert.Single(Bookmarks(engine)).Name);
    }

    [Fact]
    public void Flag_CountsAgainstTheBookmarkCap()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        for (int i = 0; i < 500; i++)
        {
            Assert.True(engine.AddBookmark(i, null, "XX").Success);
        }

        CommandResult result = Issue(engine, new AttendanceActionHost(), "FLAG one too many");

        Assert.False(result.Success);
        Assert.Equal(500, Bookmarks(engine).Count);
    }

    [Fact]
    public void BookmarksJson_WithoutTheCallsignField_StillLoads()
    {
        const string json = """{"Version":1,"Bookmarks":[{"Id":"bm-0","TimeSeconds":12,"Name":"Go-around","CreatorInitials":"JD"}]}""";

        RecordingBookmarks? read = JsonSerializer.Deserialize<RecordingBookmarks>(json, RecordingJsonOptions.Default);

        Assert.Equal(new TimelineBookmark("bm-0", 12, "Go-around", "JD"), Assert.Single(read!.Bookmarks));
    }

    /// <summary>Every separator after the verb is note text, even when what follows would parse as a command of its own.</summary>
    [Fact]
    public void Flag_WithACallsign_KeepsWhatFollowsASemicolon()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        string callsign = engine.World.GetSnapshot()[0].Callsign;

        CommandResult result = IssueTo(engine, new AttendanceActionHost(), callsign, "FLAG slow; FH 270, PAUSE");

        Assert.True(result.Success, result.Message);
        Assert.Equal("slow; FH 270, PAUSE", Assert.Single(Bookmarks(engine)).Name);
    }
}
