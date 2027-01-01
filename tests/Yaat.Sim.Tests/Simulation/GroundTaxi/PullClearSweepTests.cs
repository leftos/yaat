using System.Collections.Concurrent;
using Xunit;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Every way off a runway of six airports, from rest, rolling, and at rest just past the bar: wherever the way out past the bar and back fits
/// (<see cref="PullClearLeg"/>), the aircraft flown by the engine does what the leg promises.
/// </summary>
public sealed class PullClearSweepTests(ITestOutputHelper output)
{
    private static readonly string[] Types = ["C172", "PC12", "BE20"];

    /// <summary>How an aircraft starts out: on its way to the bar from rest and rolling, and at rest a little past the stop of its hold.</summary>
    private static readonly Func<string, PullClearFlight.Start>[] Starts =
    [
        type => new(type, 0.0, PullClearFlight.UsualStartFt),
        type => new(type, 15.0, PullClearFlight.UsualStartFt),
        PullClearFlight.AtRestPastTheStop,
    ];

    [Theory]
    [Trait("Category", "Nightly")]
    [InlineData("SFO")]
    [InlineData("OAK")]
    [InlineData("DAL")]
    [InlineData("BUF")]
    [InlineData("SNA")]
    [InlineData("BOS")]
    public void EveryExitThatFits_IsFlownAsPromised(string airport)
    {
        ConcurrentBag<(string Type, bool Fits)> judged = [];
        ConcurrentBag<string> failures = [];
        Parallel.ForEach(
            PullClearFlight.ExitsOf(airport),
            exit =>
            {
                foreach ((string type, PullClearFlight.Start start) in Types.SelectMany(type => Starts.Select(startOf => (type, startOf(type)))))
                {
                    PullClearInput input = PullClearFlight.InputFor(exit, start);
                    var leg = PullClearLeg.Of(input);
                    judged.Add((type, leg.Fits));
                    if (leg.Fits && (PullClearFlight.Failure(PullClearFlight.Fly(exit, start, input, leg)) is { } failure))
                    {
                        failures.Add($"{start} at {exit}: {failure}");
                    }
                }
            }
        );

        foreach (string type in Types)
        {
            output.WriteLine($"{airport} {type}: fits {judged.Count(j => j == (type, true))}, does not fit {judged.Count(j => j == (type, false))}");
        }

        output.WriteLine($"{airport}: {failures.Count} failures");
        Assert.True(failures.IsEmpty, string.Join("\n", failures.Order()));
    }
}
