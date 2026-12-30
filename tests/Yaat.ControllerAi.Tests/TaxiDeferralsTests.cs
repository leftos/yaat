using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>Which passed-over taxi requests are owed a plain standby, and for how long that is remembered.</summary>
public class TaxiDeferralsTests
{
    private const string Rule = "answer-taxi-in";
    private const string Asker = "SWA200";
    private const string Other = "UAL300";
    private const string Why = "no other spot fits";

    private const double FirstAsk = 100;
    private const double Heard = 104;

    private static readonly double ThoughtAt = Heard + Pacing.ThinkSeconds(Asker, Rule);

    private readonly TaxiDeferrals _deferrals = new();

    [Fact]
    public void PassedOver_GetsOnePlainStandbyPerAsking()
    {
        PassOver(Asking(FirstAsk));

        StandbyAnswer standby = Assert.IsType<StandbyAnswer>(Owed(Asking(FirstAsk)));
        Assert.Equal((StandbyCause.NotSaid, null), (standby.Instruction.Cause, standby.Instruction.Stand));
        Assert.Empty(standby.Instruction.Traffic);
        Assert.Equal(Rule, standby.Why.Rule);
        Assert.Contains(Why, standby.Why.Detail, StringComparison.Ordinal);

        _deferrals.NoteSaid(Asking(FirstAsk));
        Assert.Null(Owed(Asking(FirstAsk)));
    }

    [Fact]
    public void StandbyThatDidNotGoOut_IsStillOwed()
    {
        PassOver(Asking(FirstAsk));

        Assert.NotNull(Owed(Asking(FirstAsk)));
        Assert.NotNull(Owed(Asking(FirstAsk)));
    }

    [Fact]
    public void NewAsking_GetsAnother_OnceItIsPassedOverToo()
    {
        PassOver(Asking(FirstAsk));
        _deferrals.NoteSaid(Asking(FirstAsk));

        AircraftPicture again = Asking(FirstAsk + 1);
        Assert.Null(Owed(again));

        PassOver(again);
        Assert.NotNull(Owed(again));
    }

    [Fact]
    public void AnsweredAlready_IsOwedNone()
    {
        AircraftPicture asker = Asking(FirstAsk);
        PassOver(asker);

        Assert.Null(Owed(asker with { Ask = asker.Ask! with { Answered = true } }));
    }

    [Theory]
    [InlineData(-0.001, false, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, false)]
    public void IsPassedOver_OnceThoughtThrough_WhileThePositionCannotTransmit(double afterThoughtSeconds, bool canTransmit, bool owed)
    {
        _deferrals.NoteUnanswered(Asking(FirstAsk), Rule, ThoughtAt + afterThoughtSeconds, canTransmit);

        Assert.Equal(owed, Owed(Asking(FirstAsk)) is not null);
        Assert.Equal(owed, _deferrals.Remembers(Asker));
    }

    [Fact]
    public void KeepOnly_ForgetsTheOthers_AndWhatTheyWereTold()
    {
        AircraftPicture other = Asking(FirstAsk) with { Id = Other };
        PassOver(Asking(FirstAsk));
        PassOver(other);
        _deferrals.NoteSaid(other);

        _deferrals.KeepOnly(new HashSet<string>(StringComparer.Ordinal) { Asker });

        Assert.True(_deferrals.Remembers(Asker));
        Assert.False(_deferrals.Remembers(Other));
        PassOver(other);
        Assert.NotNull(Owed(other));
    }

    [Fact]
    public void Clear_ForgetsEveryone()
    {
        PassOver(Asking(FirstAsk));
        _deferrals.NoteSaid(Asking(FirstAsk));

        _deferrals.Clear();

        Assert.False(_deferrals.Remembers(Asker));
        Assert.Null(Owed(Asking(FirstAsk)));
    }

    private static AircraftPicture Asking(double firstAskSeconds) =>
        Pictures.Aircraft(Asker) with
        {
            Ask = new PilotAsk(AskKind.TaxiIn) { FirstAskedAtSeconds = firstAskSeconds, HeardAtSeconds = Heard },
        };

    private void PassOver(AircraftPicture asker) =>
        _deferrals.NoteUnanswered(asker, Rule, Heard + Pacing.ThinkSeconds(asker.Id, Rule), canTransmit: false);

    private StandbyAnswer? Owed(AircraftPicture asker) => _deferrals.StandbyIfDeferred(asker, Rule, Why);
}
