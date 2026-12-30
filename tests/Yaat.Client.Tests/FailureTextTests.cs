using Microsoft.AspNetCore.SignalR;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>The parts <see cref="FailureText"/> puts in its sentence: the action, the cause it picked, and one closing mark.</summary>
public sealed class FailureTextTests
{
    private const string Action = "do it";

    [Theory]
    [InlineData("disk full", "disk full.")]
    [InlineData("Not a mentor.", "Not a mentor.")]
    [InlineData("Which room?", "Which room?")]
    [InlineData("An unexpected error occurred invoking 'Kick' on the server. HubException: Not a mentor.", "Not a mentor.")]
    public void AnExceptionsCauseClosesTheSentence_WithOneMark(string message, string expectedEnd)
    {
        string text = FailureText.CouldNot(Action, new HubException(message));

        Assert.EndsWith($"{Action}: {expectedEnd}", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AServerFaultWithNoReason_NeverShowsTheHubMethod()
    {
        string text = FailureText.CouldNot(Action, new HubException("An unexpected error occurred invoking 'KickMember' on the server."));

        Assert.DoesNotContain("KickMember", text, StringComparison.Ordinal);
        Assert.Contains(FailureText.ServerFault, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void ARefusalWithNoReason_SaysThatNoneCame(string? reason) =>
        Assert.Contains(FailureText.NoReason, FailureText.CouldNot(Action, reason), StringComparison.Ordinal);
}
