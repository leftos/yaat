using Xunit;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Tests;

/// <summary>When a controller speaks, what it numbers, and how reports and deadlines settle it.</summary>
public class DeskTests
{
    private const string Rule = "probe";
    private const double Window = 20;

    /// <summary>Longer than any think time or gap.</summary>
    private const double Ample = 10;

    private readonly InstructionNumbers _numbers = new();
    private readonly AircraftMemories _memories = new();
    private readonly Desk _desk;

    public DeskTests()
    {
        _desk = new Desk("OAK_TWR", new Pacing(1, "OAK_TWR"), _numbers, _memories);
    }

    [Fact]
    public void Instruction_IsGivenOnceTheThinkTimeIsOver_AndThenStands()
    {
        double think = Pacing.ThinkSeconds("AAL1", Rule);
        Assert.False(TryIssueAt(100, "AAL1"));
        Assert.False(TryIssueAt(100 + think - 0.001, "AAL1"));
        Assert.True(TryIssueAt(100 + think, "AAL1"));

        IssuedInstruction said = Assert.Single(_desk.IssuedThisTick);
        Assert.Equal((1, "OAK_TWR", "AAL1"), (said.Number, said.PositionId, said.AircraftId));
        Assert.False(_desk.CanAct(Rule, "AAL1"));

        _desk.BeginTick(120, Window);
        Assert.Empty(_desk.IssuedThisTick);
        _desk.Settle([new InstructionReport(said.Number, ReportKind.Carried, null)]);
        Assert.False(_desk.CanAct(Rule, "AAL1"));
        Assert.True(_desk.CanAct("another", "AAL1"));
    }

    [Fact]
    public void InstructionGivenWithoutStanding_IsNumberedAndListed_AndLetsTheRuleActAgainOnceSettled()
    {
        var instruction = new Instruction.Cross("28R");
        var why = new Reason(Rule, "test");
        _desk.BeginTick(0, Window);
        Assert.Null(_desk.TryGive("AAL1", instruction, why));

        _desk.BeginTick(Ample, Window);
        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(_desk.TryGive("AAL1", instruction, why));

        Assert.Equal(new IssuedInstruction(1, "OAK_TWR", "AAL1", instruction, why), issued);
        Assert.Equal([issued], _desk.IssuedThisTick);
        Assert.False(_desk.IsStanding(Rule, "AAL1"));
        Assert.False(_desk.CanAct(Rule, "AAL1"));
        _desk.Settle([new InstructionReport(issued.Number, ReportKind.Carried, null)]);
        Assert.True(_desk.CanAct(Rule, "AAL1"));
    }

    [Fact]
    public void SecondAircraft_WaitsForTheNextTickAndTheGap()
    {
        _desk.BeginTick(0, Window);
        _desk.Notice(Rule, "AAL1");
        _desk.Notice(Rule, "UAL2");

        Assert.True(TryIssueAt(Ample, "AAL1"));
        Assert.False(TryIssue("UAL2"));
        Assert.False(TryIssueAt(Ample + 1, "UAL2"));
        Assert.True(TryIssueAt(2 * Ample, "UAL2"));
    }

    [Fact]
    public void Forget_StartsTheThinkTimeAgain()
    {
        _desk.BeginTick(0, Window);
        _desk.Notice(Rule, "AAL1");
        _desk.Forget(Rule, "AAL1");

        Assert.False(TryIssueAt(Ample, "AAL1"));
        Assert.True(TryIssueAt(2 * Ample, "AAL1"));
    }

    [Fact]
    public void Answer_ThinksFromTheFirstAsk_ButNeverOnTheTickThatNoticesIt()
    {
        AircraftMemory memory = _memories.For("AAL1");
        _desk.BeginTick(100, Window);
        Assert.Null(_desk.TryAnswer(memory, "AAL1", Rule, 100 - Ample, false));

        _desk.BeginTick(101, Window);
        Assert.Equal(1, _desk.TryAnswer(memory, "AAL1", Rule, 100 - Ample, false));
        Assert.Equal(1, memory.InFlight);
    }

    [Fact]
    public void AnswerWithAnInstruction_IsNotGivenOnTheTickThatNoticesIt_NorBeforeTheThinkTimeFromTheFirstAsk()
    {
        var instruction = new Instruction.Cross("28R");
        var why = new Reason(Rule, "test");
        double think = Pacing.ThinkSeconds("AAL1", Rule);
        _desk.BeginTick(100, Window);
        Assert.Null(_desk.TryAnswer("AAL1", instruction, why, 100 - Ample));

        _desk.BeginTick(101, Window);
        Assert.Null(_desk.TryAnswer("AAL1", instruction, why, 101.001 - think));
        Assert.Empty(_desk.IssuedThisTick);

        _desk.BeginTick(102, Window);
        Assert.NotNull(_desk.TryAnswer("AAL1", instruction, why, 102 - think));
    }

    [Fact]
    public void AnswerWithAnInstruction_IsNumberedAndListed_AndDoesNotStand()
    {
        var instruction = new Instruction.Cross("28R");
        var why = new Reason(Rule, "test");
        _desk.BeginTick(0, Window);
        _desk.Notice(Rule, "AAL1");

        _desk.BeginTick(Ample, Window);
        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(_desk.TryAnswer("AAL1", instruction, why, 0));

        Assert.Equal(new IssuedInstruction(1, "OAK_TWR", "AAL1", instruction, why), issued);
        Assert.Equal([issued], _desk.IssuedThisTick);
        Assert.False(_desk.IsStanding(Rule, "AAL1"));
        Assert.Equal(issued.Number, _memories.For("AAL1").InFlight);
    }

    [Fact]
    public void AnswerWithAStandbyInstruction_LeavesTheCountOfRefusals()
    {
        long refused = Issue("AAL1", Ample);
        _desk.BeginTick(11, Window);
        _desk.Settle([new InstructionReport(refused, ReportKind.Refused, "unable")]);
        var standby = new Instruction.Standby(StandbyCause.NotSaid, []);

        _desk.BeginTick(3 * Ample, Window);
        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(_desk.TryAnswer("AAL1", standby, new Reason(Rule, "test"), 0));
        _desk.Settle([new InstructionReport(issued.Number, ReportKind.Carried, null)]);

        Assert.Equal(1, _memories.For("AAL1").Refusals);
    }

    [Fact]
    public void CallToAnotherPosition_TakesTheFrequency_AndPutsNothingInFlight()
    {
        AircraftMemory memory = _memories.For("AAL1");
        _desk.BeginTick(0, Window);
        Assert.False(_desk.TryTransmit(memory, "AAL1", Rule));

        _desk.BeginTick(Ample, Window);
        Assert.True(_desk.TryTransmit(memory, "AAL1", Rule));

        Assert.Null(memory.InFlight);
        Assert.Empty(_desk.IssuedThisTick);
        Assert.Null(_desk.TryInstruct(memory, "AAL1", Rule));
        Assert.Equal(1, _numbers.Next());
    }

    [Fact]
    public void RefusedReport_NamesTheAircraft_AndLetsTheRuleActAgainAfterTheBackoff()
    {
        long number = Issue("AAL1", Ample);

        _desk.BeginTick(11, Window);
        Settlement settled = _desk.Settle([new InstructionReport(number, ReportKind.Refused, "unable")]);

        Assert.Equal([new SettledInstruction(number, "AAL1")], settled.Refused);
        Assert.Empty(settled.Expired);
        Assert.False(_desk.CanAct(Rule, "AAL1"));
        _desk.BeginTick(11 + AircraftMemory.RetryBackoffSeconds, Window);
        Assert.True(_desk.CanAct(Rule, "AAL1"));
    }

    [Fact]
    public void ReportOnAnUnknownNumber_SettlesNothing()
    {
        long number = Issue("AAL1", Ample);

        _desk.BeginTick(11, Window);
        Settlement settled = _desk.Settle([new InstructionReport(number + 1, ReportKind.Refused, null)]);

        Assert.Empty(settled.Refused);
        Assert.Equal(number, _memories.For("AAL1").InFlight);
    }

    [Fact]
    public void InstructionWithNoReport_ExpiresPastItsDeadline_NotAtIt_AndOnce()
    {
        long number = Issue("AAL1", Ample);

        _desk.BeginTick(Ample + Window, Window);
        Assert.Empty(_desk.Settle([]).Expired);

        _desk.BeginTick(Ample + Window + 0.001, Window);
        Assert.Equal([new SettledInstruction(number, "AAL1")], _desk.Settle([]).Expired);
        Assert.Equal(1, _memories.For("AAL1").Refusals);

        Assert.Empty(_desk.Settle([new InstructionReport(number, ReportKind.Refused, "late")]).Refused);
        Assert.Empty(_desk.Settle([]).Expired);
        Assert.Equal(1, _memories.For("AAL1").Refusals);
    }

    [Fact]
    public void AcceptedInstruction_HasNoDeadline()
    {
        long number = Issue("AAL1", Ample);
        _desk.BeginTick(11, Window);
        _desk.Settle([new InstructionReport(number, ReportKind.Accepted, null)]);

        _desk.BeginTick(1000, Window);

        Assert.Empty(_desk.Settle([]).Expired);
    }

    [Fact]
    public void Expired_AreListedByAircraftId()
    {
        Issue("UAL2", Ample);
        Issue("AAL1", 3 * Ample);

        _desk.BeginTick(1000, Window);

        Assert.Equal(["AAL1", "UAL2"], _desk.Settle([]).Expired.Select(settled => settled.AircraftId));
    }

    [Fact]
    public void Reset_ForgetsTheAircraft_AndKeepsTheNumbering()
    {
        long before = Issue("AAL1", Ample);

        _desk.Reset();
        Assert.Empty(_memories.All);
        long after = Issue("AAL1", 2 * Ample);

        Assert.Equal(before + 1, after);
        _desk.BeginTick((2 * Ample) + 1, Window);
        Assert.Empty(_desk.Settle([new InstructionReport(before, ReportKind.Refused, "late")]).Refused);
        Assert.Equal(after, _memories.For("AAL1").InFlight);
    }

    [Fact]
    public void TwoPositions_ShareTheNumbering()
    {
        var ground = new Desk("OAK_GND", new Pacing(1, "OAK_GND"), _numbers, new AircraftMemories());
        long first = Issue("AAL1", Ample);

        ground.BeginTick(0, Window);
        ground.Notice(Rule, "UAL2");
        ground.BeginTick(Ample, Window);
        Assert.True(ground.TryIssue("UAL2", new Instruction.Contact("OAK_TWR"), new Reason(Rule, "test")));

        Assert.Equal(first + 1, Assert.Single(ground.IssuedThisTick).Number);
    }

    /// <summary>Notices the aircraft an ample time before, and instructs it at that time.</summary>
    private long Issue(string aircraftId, double atSeconds)
    {
        _desk.BeginTick(atSeconds - Ample, Window);
        _desk.Notice(Rule, aircraftId);
        Assert.True(TryIssueAt(atSeconds, aircraftId));
        return Assert.Single(_desk.IssuedThisTick).Number;
    }

    private bool TryIssueAt(double nowSeconds, string aircraftId)
    {
        _desk.BeginTick(nowSeconds, Window);
        return TryIssue(aircraftId);
    }

    private bool TryIssue(string aircraftId) => _desk.TryIssue(aircraftId, new Instruction.Contact("NCT_APP"), new Reason(Rule, "test"));
}
