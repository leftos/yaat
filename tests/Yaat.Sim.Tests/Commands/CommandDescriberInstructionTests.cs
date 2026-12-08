using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <see cref="CommandDescriber.DescribeInstruction"/>: the command in the imperative form refusal and error text states, where
/// the queue and history views keep <see cref="CommandDescriber.DescribeNatural"/>'s readback words.
/// </summary>
public class CommandDescriberInstructionTests
{
    public static TheoryData<ParsedCommand, string> InstructionArms =>
        new()
        {
            {
                new FlyHeadingCommand(new MagneticHeading(90)) { Cardinal = "E" },
                "Proceed eastbound (heading 090)"
            },
            { new DeleteSpeedRestrictionsCommand(), "Delete speed restrictions" },
            { new NormalRateCommand(), "Resume normal rate" },
            { new SpeedMaxCommand(), "Maintain maximum forward speed" },
            { new GiveWayCommand("N123"), "Give way to N123" },
            { new AssignRunwayCommand("28R"), "Assign runway 28R" },
        };

    [Theory]
    [MemberData(nameof(InstructionArms))]
    public void DescribeInstruction_ReadsAsAnInstruction(ParsedCommand command, string expected) =>
        Assert.Equal(expected, CommandDescriber.DescribeInstruction(command));

    /// <summary>A command with no instruction form of its own reads as its natural text.</summary>
    [Fact]
    public void DescribeInstruction_OtherCommands_AreTheNaturalText()
    {
        var direct = new DirectToCommand([new ResolvedFix("SUNOL", 37.0, -122.0)], [], 1);

        Assert.Equal("Proceed direct to SUNOL", CommandDescriber.DescribeInstruction(direct));
    }
}
