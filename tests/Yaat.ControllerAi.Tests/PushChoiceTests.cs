using Xunit;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Tests;

/// <summary>The choice among an aircraft's ways out of its stand, made from hand-written options.</summary>
public class PushChoiceTests
{
    private const string Asker = "SWA1";
    private const string Other = "UAL2";
    private const string Third = "DAL3";

    private readonly PushWait _wait = new();
    private readonly Dictionary<string, PushWait> _others = new(StringComparer.Ordinal);
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _parkedForGood = new(StringComparer.Ordinal);

    [Fact]
    public void NoPlan_IsHopeless_AndLeavesTheLastPassAlone()
    {
        _wait.Blockers = [Other];
        _wait.AnyClear = true;

        PushChoice choice = Choose(null);

        Assert.Equal(new PushChoice(null, "the stand has no push plan", Hopeless: true), choice);
        Assert.Equal([Other], _wait.Blockers);
        Assert.True(_wait.AnyClear);
    }

    [Fact]
    public void EmptyPlan_IsHopeless_AndReplacesTheLastPass()
    {
        _wait.Blockers = [Other];
        _wait.AnyClear = true;

        PushChoice choice = Choose([]);

        Assert.Equal(new PushChoice(null, "", Hopeless: true), choice);
        Assert.Empty(_wait.Blockers);
        Assert.False(_wait.AnyClear);
    }

    [Fact]
    public void ClearWayOnAFreeLane_TheFirstIsChosen()
    {
        PushChoice choice = Choose([Clear("PUSH A", "A"), Clear("PUSH B", "B")]);

        Assert.Equal(new PushChoice("PUSH A", "PUSH A clear, PUSH B clear", Hopeless: false), choice);
        Assert.True(_wait.AnyClear);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("a")]
    public void FirstClearWaysLaneBusy_TheNextClearOneIsChosen(string busyLane)
    {
        _busy.Add(busyLane);

        Assert.Equal("PUSH B", Choose([Clear("PUSH A", "A"), Clear("PUSH B", "B")]).Key);
    }

    [Fact]
    public void FirstClearWaysLaneBusy_AWayThatNamesNoLaneCountsAsFree()
    {
        _busy.Add("A");

        Assert.Equal("PUSH B", Choose([Clear("PUSH A", "A"), Clear("PUSH B", null)]).Key);
    }

    [Fact]
    public void EveryClearWaysLaneBusy_TheFirstClearOneIsChosen()
    {
        _busy.Add("A");
        _busy.Add("B");

        Assert.Equal("PUSH A", Choose([Blocked("PUSH C", Other), Clear("PUSH A", "A"), Clear("PUSH B", "B")]).Key);
        Assert.Equal([Other], _wait.Blockers);
    }

    [Theory]
    [InlineData(false, false, Asker, true)]
    [InlineData(true, false, Asker, false)]
    [InlineData(false, false, Third, false)]
    [InlineData(false, true, Asker, false)]
    public void Blocker_WaitingOnTheAskerWithNoClearWay_IsHopeless(bool blockerHasAClearWay, bool noWait, string blockedBy, bool hopeless)
    {
        if (!noWait)
        {
            _others[Other] = new PushWait { AnyClear = blockerHasAClearWay, Blockers = [blockedBy] };
        }

        PushChoice choice = Choose([Blocked("PUSH A", Other)]);

        Assert.Equal(new PushChoice(null, $"PUSH A blocked by {Other}", hopeless), choice);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void Blockers_HopelessOnlyWhenNoneOfThemWillEverMove(bool firstStays, bool secondStays, bool hopeless)
    {
        if (firstStays)
        {
            _parkedForGood.Add(Other);
        }

        if (secondStays)
        {
            _parkedForGood.Add(Third);
        }

        PushChoice choice = Choose([Blocked("PUSH A", Other), Blocked("PUSH B", Third)]);

        Assert.Equal(hopeless, choice.Hopeless);
        Assert.Equal([Third, Other], _wait.Blockers.Order(StringComparer.Ordinal));
        Assert.False(_wait.AnyClear);
    }

    [Fact]
    public void UnflyableWays_AreListedInPlace_AndKeptForTheWait()
    {
        PushChoice choice = Choose([Unflyable("PUSH A"), Blocked("PUSH B", Other), Unflyable("PUSH C")]);

        Assert.Equal($"PUSH A unflyable, PUSH B blocked by {Other}, PUSH C unflyable", choice.Outcomes);
        Assert.Equal(["PUSH A", "PUSH C"], _wait.Unflyable.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryWayUnflyable_IsHopeless()
    {
        PushChoice choice = Choose([Unflyable("PUSH A")]);

        Assert.Equal(new PushChoice(null, "PUSH A unflyable", Hopeless: true), choice);
    }

    private static PushOption Clear(string key, string? lane) => new(key, lane, PushVerdict.Clear, []);

    private static PushOption Blocked(string key, string blocker) => new(key, "Z", PushVerdict.Blocked, [blocker]);

    private static PushOption Unflyable(string key) => new(key, "Z", PushVerdict.Unflyable, []);

    private PushChoice Choose(IReadOnlyList<PushOption>? options) =>
        PushChoice.Of(
            new PushQuestion
            {
                AircraftId = Asker,
                Options = options,
                Wait = _wait,
                BusyLanes = _busy,
                NeverMoves = _parkedForGood.Contains,
                WaitOf = id => _others.GetValueOrDefault(id),
            }
        );
}
