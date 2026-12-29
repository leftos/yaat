using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// When an aircraft on or over a runway closes a crossing of it (7110.65 §3-7-2.a.7): a 10,000 ft runway 09/27, crossed between
/// bars 5,000 ft and 5,100 ft from the start of 09, by an aircraft with a half wingspan of 60 ft.
/// </summary>
public class CrossingGateTests
{
    private const string Crosser = "CROSSER";
    private const string Other = "OTHER";
    private const double CrosserHalfSpanFt = 60;
    private const double NearFt = 5000;
    private const double FarFt = 5100;

    /// <summary>The user's length: long enough that its own length is the lander margin.</summary>
    private const double LengthFt = 130;
    private const double HalfSpanFt = 58;

    [Fact]
    public void EmptyRunway_IsClear()
    {
        CrossingAnswer answer = CrossingGate.Judge(Question(NearFt, FarFt), Runway());

        Assert.True(answer.IsClear);
        Assert.Null(answer.Cause);
    }

    [Theory]
    [InlineData(RunwayUserKind.LinedUp, CrossingBlock.OnTheRunway)]
    [InlineData(RunwayUserKind.TakeoffRoll, CrossingBlock.Departing)]
    [InlineData(RunwayUserKind.ClimbingOut, CrossingBlock.Departing)]
    [InlineData(RunwayUserKind.LowPass, CrossingBlock.OverTheRunway)]
    [InlineData(RunwayUserKind.Landing, CrossingBlock.Landing)]
    [InlineData(RunwayUserKind.RollingOut, CrossingBlock.RollingOut)]
    [InlineData(RunwayUserKind.TurningOff, CrossingBlock.TurningOff)]
    [InlineData(RunwayUserKind.AlongRunway, CrossingBlock.AlongTheRunway)]
    [InlineData(RunwayUserKind.ShortFinal, CrossingBlock.InsideTheFinalGate)]
    [InlineData(RunwayUserKind.Crossing, null)]
    [InlineData(RunwayUserKind.Fouling, null)]
    public void EachKindShortOfTheCrossing_ClosesItOrNot(RunwayUserKind kind, CrossingBlock? cause) => AssertCause(cause, User(kind, alongFt: 1000));

    [Theory]
    [InlineData(RunwayUserKind.LinedUp, CrossingBlock.OnTheRunway)]
    [InlineData(RunwayUserKind.Landing, CrossingBlock.Landing)]
    public void KindThatNeverReleases_PastTheCrossing_StillClosesIt(RunwayUserKind kind, CrossingBlock cause) =>
        AssertCause(cause, User(kind, alongFt: 9000) with { RollComplete = true, LeavesAhead = true, TurnedAway = true });

    [Theory]
    [InlineData(RunwayUserKind.TakeoffRoll)]
    [InlineData(RunwayUserKind.ClimbingOut)]
    [InlineData(RunwayUserKind.LowPass)]
    public void Departure_ReleasesAtItsOwnLengthPastTheFartherBar(RunwayUserKind kind)
    {
        AssertCloses(User(kind, FarFt + LengthFt - 1));
        AssertReleases(User(kind, FarFt + LengthFt));
    }

    [Fact]
    public void Departure_WithOneBarKnown_IsMeasuredFromThatBar()
    {
        RunwayUser past = User(RunwayUserKind.TakeoffRoll, NearFt + LengthFt);
        RunwayUser notPast = User(RunwayUserKind.TakeoffRoll, NearFt + LengthFt - 1);

        Assert.True(Judge(Question(NearFt, null), past).IsClear);
        Assert.False(Judge(Question(NearFt, null), notPast).IsClear);
        Assert.True(Judge(Question(null, NearFt), past).IsClear);
        Assert.False(Judge(Question(null, NearFt), notPast).IsClear);
    }

    [Fact]
    public void Departure_WithNoBarKnown_ReleasesOnlyTurnedAway()
    {
        RunwayUser climbing = User(RunwayUserKind.ClimbingOut, alongFt: 9000);

        Assert.False(Judge(Question(null, null), climbing).IsClear);
        Assert.True(Judge(Question(null, null), climbing with { TurnedAway = true }).IsClear);
    }

    [Fact]
    public void DepartureTurnedAwayShortOfTheCrossing_ReleasesIt()
    {
        AssertCloses(User(RunwayUserKind.ClimbingOut, alongFt: 3000));
        AssertReleases(User(RunwayUserKind.ClimbingOut, alongFt: 3000) with { TurnedAway = true });
    }

    [Theory]
    [InlineData(RunwayUserKind.TakeoffRoll)]
    [InlineData(RunwayUserKind.LowPass)]
    [InlineData(RunwayUserKind.RollingOut)]
    [InlineData(RunwayUserKind.TurningOff)]
    [InlineData(RunwayUserKind.AlongRunway)]
    public void AircraftThatMayTurnBack_NeverReleases(RunwayUserKind kind) =>
        AssertCloses(
            User(kind, alongFt: 9000) with
            {
                MayTurnBack = true,
                TurnedAway = true,
                RollComplete = true,
                LeavesAhead = true,
                ExitAlongFt = 1000,
            }
        );

    [Theory]
    [InlineData(RunwayUserKind.TakeoffRoll)]
    [InlineData(RunwayUserKind.RollingOut)]
    [InlineData(RunwayUserKind.TurningOff)]
    [InlineData(RunwayUserKind.AlongRunway)]
    public void BarsGivenFarFirst_ChangeNothing(RunwayUserKind kind)
    {
        CrossingQuestion swapped = Question(FarFt, NearFt);
        (RunwayUser releasing, RunwayUser closing) = AtTheLimit(kind, NearFt, FarFt);

        Assert.True(Judge(swapped, releasing).IsClear);
        Assert.False(Judge(swapped, closing).IsClear);
    }

    /// <summary>From 27 the same bars are 4,900 ft and 5,000 ft along, so the near one is the farther.</summary>
    [Theory]
    [InlineData(RunwayUserKind.TakeoffRoll)]
    [InlineData(RunwayUserKind.RollingOut)]
    [InlineData(RunwayUserKind.TurningOff)]
    [InlineData(RunwayUserKind.AlongRunway)]
    public void UserFromTheOtherEnd_IsMeasuredFromThatEnd(RunwayUserKind kind)
    {
        (RunwayUser releasing, RunwayUser closing) = AtTheLimit(kind, 4900, 5000);

        AssertReleases(releasing with { End = "27" });
        AssertCloses(closing with { End = "27" });
    }

    [Fact]
    public void Lander_ReleasesRollCompleteAndPastByTheMargin()
    {
        RunwayUser past = User(RunwayUserKind.RollingOut, FarFt + LengthFt) with { RollComplete = true };

        AssertReleases(past);
        AssertCloses(past with { AlongFt = FarFt + LengthFt - 1 });
        AssertCloses(past with { RollComplete = false });
        AssertCloses(past with { MayTurnBack = true });
    }

    /// <summary>A short lander's tail must clear the bar by the crosser's half wingspan: half of 40 ft and 60 ft make 80 ft.</summary>
    [Fact]
    public void ShortLander_KeepsTheCrossersHalfWingspanBehindItsTail()
    {
        RunwayUser lander = User(RunwayUserKind.RollingOut, FarFt + 80) with { LengthFt = 40, RollComplete = true };

        AssertReleases(lander);
        AssertCloses(lander with { AlongFt = FarFt + 79 });
    }

    [Fact]
    public void LanderTurningOffPastTheCrossing_ReleasesWhateverItsSpeed()
    {
        AssertReleases(User(RunwayUserKind.TurningOff, FarFt + LengthFt));
        AssertCloses(User(RunwayUserKind.TurningOff, FarFt + LengthFt - 1));
    }

    [Fact]
    public void LanderTurningOffBeforeTheCrossing_ReleasesWhenItsExitLiesWhollyBefore()
    {
        const double limitFt = NearFt - CrosserHalfSpanFt - HalfSpanFt;
        RunwayUser turning = User(RunwayUserKind.TurningOff, alongFt: 4000);

        AssertReleases(turning with { ExitAlongFt = limitFt });
        AssertCloses(turning with { ExitAlongFt = limitFt + 1 });
        AssertCloses(turning with { ExitAlongFt = null });
    }

    /// <summary>An exit wholly before the crossing says nothing while the lander still rolls down the centreline to it.</summary>
    [Fact]
    public void LanderRollingTowardAnExitBeforeTheCrossing_ClosesIt() =>
        AssertCloses(User(RunwayUserKind.RollingOut, alongFt: 3000) with { RollComplete = true, ExitAlongFt = 4000 });

    [Fact]
    public void AircraftAlongTheRunway_ReleasesPastTheMarginWhenItLeavesAhead()
    {
        RunwayUser away = User(RunwayUserKind.AlongRunway, FarFt + LengthFt) with { LeavesAhead = true };

        AssertReleases(away);
        AssertCloses(away with { AlongFt = FarFt + LengthFt - 1 });
        AssertCloses(away with { LeavesAhead = false });
    }

    [Theory]
    [InlineData(RunwayUserKind.RollingOut)]
    [InlineData(RunwayUserKind.TurningOff)]
    [InlineData(RunwayUserKind.AlongRunway)]
    public void AircraftOnTheGroundAfterLanding_WithABarUnknown_ClosesTheCrossing(RunwayUserKind kind)
    {
        RunwayUser past = User(kind, alongFt: 9000) with { RollComplete = true, LeavesAhead = true, ExitAlongFt = 1000 };

        AssertReleases(past);
        Assert.False(Judge(Question(NearFt, null), past).IsClear);
        Assert.False(Judge(Question(null, FarFt), past).IsClear);
    }

    [Theory]
    [InlineData(3.0, null, true)]
    [InlineData(3.01, null, false)]
    [InlineData(3.01, 90.0, true)]
    [InlineData(3.01, 90.1, false)]
    [InlineData(2.0, 200.0, true)]
    public void ArrivalOnFinal_ClosesInsideThreeMilesOrNinetySeconds(double distanceNm, double? seconds, bool closes) =>
        AssertCause(
            closes ? CrossingBlock.InsideTheFinalGate : null,
            User(RunwayUserKind.ShortFinal, alongFt: -20000) with
            {
                ToThresholdNm = distanceNm,
                ToThresholdSeconds = seconds,
            }
        );

    /// <summary>A departure that turned back to the runway from beyond its end is judged as an arrival, unless it has released.</summary>
    [Fact]
    public void DepartureBackOnFinal_ClosesInsideTheGateUnlessReleased()
    {
        RunwayUser back = User(RunwayUserKind.ClimbingOut, alongFt: 1000) with { ToThresholdNm = 2.5 };

        AssertCause(CrossingBlock.InsideTheFinalGate, back);
        AssertReleases(back with { ToThresholdNm = 4 });
        AssertReleases(back with { AlongFt = 20000 });
    }

    [Fact]
    public void CrosserItself_NeverClosesItsCrossing() => AssertReleases(User(RunwayUserKind.LinedUp, alongFt: 5000) with { AircraftId = Crosser });

    [Fact]
    public void SeveralBlockers_TheFirstByIdIsNamed()
    {
        RunwayUser released = User(RunwayUserKind.TakeoffRoll, alongFt: 9000) with { AircraftId = "A" };
        RunwayUser lander = User(RunwayUserKind.Landing, alongFt: 100) with { AircraftId = "B" };
        RunwayUser waiting = User(RunwayUserKind.LinedUp, alongFt: 100) with { AircraftId = "C" };

        CrossingAnswer answer = Judge(Question(NearFt, FarFt), released, lander, waiting);

        Assert.Equal(new CrossingAnswer("B", CrossingBlock.Landing), answer);
    }

    [Fact]
    public void UnsortedOrRepeatedUsers_Throw()
    {
        RunwayUser a = User(RunwayUserKind.Crossing, alongFt: 0) with { AircraftId = "A" };
        RunwayUser b = a with { AircraftId = "B" };

        Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), b, a));
        Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), a, a));
    }

    [Fact]
    public void UserFromAnEndWithoutBars_Throws() =>
        Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), User(RunwayUserKind.TakeoffRoll, alongFt: 0) with { End = "18" }));

    [Fact]
    public void UnsortedOrRepeatedUsers_NameTheRunway()
    {
        RunwayUser a = User(RunwayUserKind.Crossing, alongFt: 0) with { AircraftId = "A" };
        RunwayUser b = a with { AircraftId = "B" };

        ArgumentException unsorted = Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), b, a));
        ArgumentException repeated = Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), a, a));

        Assert.Contains("09/27", unsorted.Message);
        Assert.Contains("09/27", repeated.Message);
    }

    [Fact]
    public void UserFromAnEndWithoutBars_NamesTheRunway()
    {
        RunwayUser stray = User(RunwayUserKind.TakeoffRoll, alongFt: 0) with { End = "18" };

        ArgumentException missing = Assert.Throws<ArgumentException>(() => Judge(Question(NearFt, FarFt), stray));

        Assert.Contains("09/27", missing.Message);
    }

    /// <summary>
    /// The last place at which an aircraft of <paramref name="kind"/> releases the crossing and the first at which it closes it, measured
    /// from an end whose bars are at <paramref name="nearerFt"/> and <paramref name="fartherFt"/>: past the farther bar by its length, or,
    /// turning off, by an exit wholly before the nearer one.
    /// </summary>
    private static (RunwayUser Releasing, RunwayUser Closing) AtTheLimit(RunwayUserKind kind, double nearerFt, double fartherFt)
    {
        if (kind == RunwayUserKind.TurningOff)
        {
            double exitFt = nearerFt - CrosserHalfSpanFt - HalfSpanFt;
            RunwayUser turning = User(kind, alongFt: 4000);
            return (turning with { ExitAlongFt = exitFt }, turning with { ExitAlongFt = exitFt + 1 });
        }

        RunwayUser past = User(kind, fartherFt + LengthFt) with { RollComplete = true, LeavesAhead = true };
        return (past, past with { AlongFt = past.AlongFt - 1 });
    }

    private static void AssertReleases(RunwayUser user) => AssertCause(null, user);

    private static void AssertCloses(RunwayUser user)
    {
        CrossingAnswer answer = Judge(Question(NearFt, FarFt), user);
        Assert.False(answer.IsClear, $"{user} released the crossing");
        Assert.Equal(user.AircraftId, answer.BlockedBy);
    }

    private static void AssertCause(CrossingBlock? cause, RunwayUser user)
    {
        CrossingAnswer answer = Judge(Question(NearFt, FarFt), user);
        Assert.Equal(cause, answer.Cause);
        Assert.Equal((cause is null) ? null : user.AircraftId, answer.BlockedBy);
    }

    private static CrossingAnswer Judge(CrossingQuestion question, params RunwayUser[] users) => CrossingGate.Judge(question, Runway(users));

    private static RunwayPicture Runway(params RunwayUser[] users) => new() { Id = "09/27", Users = users };

    /// <summary>The crossing with bars that far from the start of 09; from 27 they are what is left of the runway.</summary>
    private static CrossingQuestion Question(double? nearFt, double? farFt) =>
        new(Crosser, CrosserHalfSpanFt, [new CrossingBars("09", nearFt, farFt), new CrossingBars("27", 10000 - nearFt, 10000 - farFt)]);

    private static RunwayUser User(RunwayUserKind kind, double alongFt) =>
        new(
            Other,
            kind,
            "09",
            alongFt,
            LengthFt,
            HalfSpanFt,
            TurnedAway: false,
            RollComplete: false,
            MayTurnBack: false,
            LeavesAhead: false,
            ExitAlongFt: null,
            ToThresholdNm: null,
            ToThresholdSeconds: null
        );
}
