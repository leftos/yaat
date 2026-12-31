using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Tests;

/// <summary>The one terminal line a bulk live-traffic assume writes.</summary>
public partial class AssumeLiveTrafficSummaryTests
{
    [Theory]
    [InlineData(0, 0, 0, 0, 0, new[] { 0, 0 })]
    [InlineData(4, 4, 0, 0, 0, new[] { 4, 4 })]
    [InlineData(3, 2, 1, 0, 0, new[] { 2, 3, 1 })]
    [InlineData(4, 2, 0, 2, 0, new[] { 2, 4, 2 })]
    [InlineData(2, 1, 0, 0, 1, new[] { 1, 2, 1 })]
    [InlineData(9, 3, 2, 1, 3, new[] { 3, 9, 2, 1, 3 })]
    public void Counts_StandInOrder_AndZerosAreLeftOut(int considered, int assumed, int onGround, int stale, int refused, int[] shown)
    {
        string line = Format(considered, assumed, onGround, stale, refused);

        Assert.Equal(shown, Number().Matches(line).Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture)));
        Assert.Equal(shown.Length > 2, line.EndsWith(')'));
    }

    [Fact]
    public void Error_IsTheWholeLine()
    {
        AssumeLiveTrafficResultDto result = Result(0, 0, 0, 0, 0) with { Error = "Unknown fix or airport: QQXZY" };

        Assert.Equal("Unknown fix or airport: QQXZY", MainViewModel.FormatAssumeLiveTrafficSummary(result));
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    private static string Format(int considered, int assumed, int onGround, int stale, int refused) =>
        MainViewModel.FormatAssumeLiveTrafficSummary(Result(considered, assumed, onGround, stale, refused));

    private static AssumeLiveTrafficResultDto Result(int considered, int assumed, int onGround, int stale, int refused) =>
        new()
        {
            Considered = considered,
            Assumed = assumed,
            SkippedOnGround = onGround,
            SkippedStale = stale,
            Refused = [.. Enumerable.Range(1, refused).Select(i => $"UAL{i}: refused")],
            Error = null,
        };
}
