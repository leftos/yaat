using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>What a report does to the memory of one aircraft, and the ledger of refusals.</summary>
public class AircraftMemoryTests
{
    private const string Rule = "probe";

    [Fact]
    public void Refusals_BackOffLongerEachTime_AndTheThirdGivesUp()
    {
        var memory = new AircraftMemory();
        Assert.True(memory.CanAct(0));

        Refuse(memory, 1, 12);
        Assert.False(memory.CanAct(21.9));
        Assert.True(memory.CanAct(22));

        Refuse(memory, 2, 23);
        Assert.False(memory.CanAct(42.9));
        Assert.True(memory.CanAct(43));
        Assert.False(memory.GaveUp);

        Refuse(memory, 3, 44);
        Assert.True(memory.GaveUp);
        Assert.False(memory.CanAct(10_000));
    }

    [Fact]
    public void CarriedInstruction_ClearsTheRefusals()
    {
        var memory = new AircraftMemory();
        Refuse(memory, 1, 1);
        memory.MarkIssued(2, 11, 15, false);

        Assert.True(memory.Settle(Report(2, ReportKind.Carried), 12));

        Assert.Equal(0, memory.Refusals);
        Assert.True(memory.CanAct(12));
    }

    [Fact]
    public void StandbyBetweenRefusals_DoesNotResetTheCount()
    {
        var memory = new AircraftMemory();
        Refuse(memory, 1, 1);
        CarryStandby(memory, 2, 11);
        Refuse(memory, 3, 12);
        CarryStandby(memory, 4, 32);

        Refuse(memory, 5, 33);

        Assert.Equal(3, memory.Refusals);
        Assert.True(memory.GaveUp);
    }

    [Fact]
    public void AnotherInstructionAfterAStandby_StillClearsTheRefusals()
    {
        var memory = new AircraftMemory();
        Refuse(memory, 1, 1);
        CarryStandby(memory, 2, 11);
        memory.MarkIssued(3, 12, 15, false);

        Assert.True(memory.Settle(Report(3, ReportKind.Carried), 13));

        Assert.Equal(0, memory.Refusals);
    }

    [Theory]
    [InlineData(ReportKind.Accepted, 1, true)]
    [InlineData(ReportKind.Carried, 0, true)]
    [InlineData(ReportKind.Refused, 2, false)]
    [InlineData(ReportKind.Dropped, 1, false)]
    public void ReportOnTheInstructionInFlight_SettlesIt(ReportKind kind, int refusals, bool stands)
    {
        AircraftMemory memory = RefusedOnceThenIssued(2);

        Assert.True(memory.Settle(Report(2, kind), 20));

        Assert.Null(memory.InFlight);
        Assert.Equal(refusals, memory.Refusals);
        Assert.Equal(stands, memory.IsStanding(Rule));
    }

    [Theory]
    [InlineData(ReportKind.Accepted)]
    [InlineData(ReportKind.Carried)]
    [InlineData(ReportKind.Refused)]
    [InlineData(ReportKind.Dropped)]
    public void ReportOnANumberNotWaitedFor_ChangesNothing(ReportKind kind)
    {
        AircraftMemory memory = RefusedOnceThenIssued(2);

        // Number 1 is settled, and 99 was never given.
        Assert.False(memory.Settle(Report(1, kind), 20));
        Assert.False(memory.Settle(Report(99, kind), 20));

        Assert.Equal(2, memory.InFlight);
        Assert.Equal(1, memory.Refusals);
        Assert.Equal(11, memory.NextAttemptAtSeconds);
        Assert.True(memory.IsStanding(Rule));
    }

    [Theory]
    [InlineData(ReportKind.Accepted, 1)]
    [InlineData(ReportKind.Carried, 0)]
    [InlineData(ReportKind.Refused, 2)]
    [InlineData(ReportKind.Dropped, 1)]
    public void SecondReportOnAnAcceptedInstruction_Counts_AndLeavesANewerOneInFlight(ReportKind second, int refusals)
    {
        AircraftMemory memory = RefusedOnceThenIssued(2);
        memory.Settle(Report(2, ReportKind.Accepted), 12);
        memory.MarkIssued(3, 13, 15, false);

        Assert.True(memory.Settle(Report(2, second), 20));

        Assert.Equal(3, memory.InFlight);
        Assert.Equal(refusals, memory.Refusals);
        Assert.Equal(second == ReportKind.Accepted, memory.Settle(Report(2, ReportKind.Carried), 21));
    }

    [Fact]
    public void SupersededInstruction_IsNotWaitedFor()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 0, 15, false);
        memory.MarkIssued(2, 5, 15, false);

        Assert.False(memory.Settle(Report(1, ReportKind.Refused), 6));

        Assert.Equal(2, memory.InFlight);
        Assert.Equal(0, memory.Refusals);
    }

    [Fact]
    public void RefusalOfAnOlderInstruction_LeavesTheMarkOfTheOneThatStands()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 0, 15, false);
        memory.Settle(Report(1, ReportKind.Accepted), 1);
        memory.MarkIssued(2, 5, 15, false);
        memory.MarkStanding(Rule, 2);

        memory.Settle(Report(1, ReportKind.Refused), 6);

        Assert.True(memory.IsStanding(Rule));
    }

    [Fact]
    public void LastIntent_IsTheTransferToTheTowerWhileThatStands_AndANewOneLetsItBeMadeAgain()
    {
        var memory = new AircraftMemory();
        memory.SetIntent(AircraftIntent.CrossingIssued);
        memory.MarkStanding(HandToLocal.RuleName, 1);
        Assert.Equal(AircraftIntent.HandedToLocal, memory.Intent);

        memory.SetIntent(AircraftIntent.TaxiIssued);

        Assert.Equal(AircraftIntent.TaxiIssued, memory.Intent);
        Assert.False(memory.IsStanding(HandToLocal.RuleName));
        Assert.Throws<ArgumentOutOfRangeException>(() => memory.SetIntent(AircraftIntent.HandedToLocal));
    }

    [Fact]
    public void Refusal_OfAnInstructionAfterATransferToTheTower_LetsTheTransferBeMadeAgain()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 0, 15, false);
        memory.MarkStanding(HandToLocal.RuleName, 1);
        memory.Settle(Report(1, ReportKind.Carried), 1);
        memory.MarkIssued(2, 5, 15, false);
        Assert.Equal(AircraftIntent.HandedToLocal, memory.Intent);

        memory.Settle(Report(2, ReportKind.Refused), 6);

        Assert.Equal(AircraftIntent.None, memory.Intent);
        Assert.False(memory.IsStanding(HandToLocal.RuleName));
    }

    [Fact]
    public void Refusal_ForgetsWhatTheInstructionInFlightWasFor_AndNoNewerOne()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 0, 15, false);
        memory.Settle(Report(1, ReportKind.Accepted), 1);
        memory.MarkIssued(2, 5, 15, false);
        memory.SetIntent(AircraftIntent.CrossingIssued);

        memory.Settle(Report(1, ReportKind.Refused), 6);
        Assert.Equal(AircraftIntent.CrossingIssued, memory.Intent);

        memory.Settle(Report(2, ReportKind.Refused), 7);
        Assert.Equal(AircraftIntent.None, memory.Intent);
    }

    [Fact]
    public void RefusalOfTheLastInstructionAfterAccepted_ForgetsTheIntent()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 0, 15, false);
        memory.SetIntent(AircraftIntent.PushIssued);
        memory.Settle(Report(1, ReportKind.Accepted), 1);
        Assert.Equal(AircraftIntent.PushIssued, memory.Intent);

        memory.Settle(Report(1, ReportKind.Refused), 9);

        Assert.Equal(AircraftIntent.None, memory.Intent);
    }

    [Fact]
    public void OnlyTheRuleThatIsThinking_KeepsAndEndsItsThinkTime()
    {
        var memory = new AircraftMemory();
        memory.StartThinking(Rule, 10);
        memory.StartThinking(Rule, 12);
        memory.StopThinking("another");
        Assert.Equal((Rule, 10), (memory.ThinkingRule, memory.ThinkingSinceSeconds));

        memory.StartThinking("another", 13);
        Assert.Equal(("another", 13), (memory.ThinkingRule, memory.ThinkingSinceSeconds));

        memory.StopThinking("another");
        Assert.Null(memory.ThinkingRule);
    }

    [Theory]
    [InlineData(4, 0, false)]
    [InlineData(4, 4, false)]
    [InlineData(4, 5, true)]
    [InlineData(4, 3, true)]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    public void IssuedTaxi_IsInstalled_OnceTheAircraftHasAnotherRoute(int before, int now, bool isInstalled) =>
        Assert.Equal(isInstalled, new RememberedTaxi(NoLegs, before, 5, null).IsInstalled(now));

    /// <summary>The instruction in flight is the issued taxi's only when both were given at one time, and only until it is reported on.</summary>
    [Theory]
    [InlineData(5, false, true)]
    [InlineData(6, false, false)]
    [InlineData(5, true, false)]
    public void IssuedRoute_IsInFlight_WhileItsOwnInstructionIs(double instructedAt, bool isReported, bool isInFlight)
    {
        var memory = new AircraftMemory { IssuedTaxi = new RememberedTaxi(NoLegs, 0, 5, null) };
        memory.MarkIssued(1, instructedAt, 15, false);
        if (isReported)
        {
            memory.Settle(Report(1, ReportKind.Carried), 7);
        }

        Assert.Equal(new IssuedRoute(NoLegs, 5, isInFlight, null), memory.IssuedRoute);
    }

    [Fact]
    public void IssuedRoute_WithNoTaxiIssued_IsNone()
    {
        var memory = new AircraftMemory();
        memory.MarkIssued(1, 5, 15, false);

        Assert.Null(memory.IssuedRoute);
    }

    private static readonly FieldRoute NoLegs = new([], [], 0, 0);

    private static AircraftMemory RefusedOnceThenIssued(long number)
    {
        var memory = new AircraftMemory();
        Refuse(memory, 1, 1);
        memory.MarkIssued(number, 11, 15, false);
        memory.MarkStanding(Rule, number);
        return memory;
    }

    private static void Refuse(AircraftMemory memory, long number, double nowSeconds)
    {
        memory.MarkIssued(number, nowSeconds, 15, false);
        Assert.True(memory.Settle(Report(number, ReportKind.Refused), nowSeconds));
    }

    private static void CarryStandby(AircraftMemory memory, long number, double nowSeconds)
    {
        memory.MarkIssued(number, nowSeconds, 15, true);
        Assert.True(memory.Settle(Report(number, ReportKind.Carried), nowSeconds));
    }

    private static InstructionReport Report(long number, ReportKind kind) => new(number, kind, null);
}
