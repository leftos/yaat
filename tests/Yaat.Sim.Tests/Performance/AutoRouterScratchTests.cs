using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Performance;

/// <summary>
/// Routes found on one thread that has already searched, again and interleaved between two airports, equal the same routes
/// found on a thread that has never searched: whatever the router keeps on a thread between searches changes no route.
/// </summary>
public sealed class AutoRouterScratchTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    private const int PairsPerAirport = 20;

    private static readonly string[] Airports = ["KSFO", "KOAK"];

    [Fact]
    public void RoutesOnAReusedThread_EqualTheSameRoutesOnAFreshThread()
    {
        var groundData = new TestAirportGroundData();
        var cases = new List<RouteCase>();
        foreach (string airport in Airports)
        {
            if (groundData.GetLayout(airport) is not { } layout)
            {
                Assert.Skip($"{airport} layout not available");
                return;
            }

            cases.AddRange(PairsOf(layout));
        }

        List<RouteCase> interleaved = Interleave(cases);
        List<string?> expected = [.. interleaved.Select(OnFreshThread)];

        List<string?> firstPass = [.. interleaved.Select(c => Encode(Route(c)))];
        var secondRoutes = new TaxiRoute?[interleaved.Count];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < interleaved.Count; i++)
        {
            secondRoutes[i] = Route(interleaved[i]);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        _output.WriteLine($"warm second pass: {bytes} bytes over {interleaved.Count} routes");

        List<string?> secondPass = [.. secondRoutes.Select(Encode)];
        Assert.Equal(expected, firstPass);
        Assert.Equal(expected, secondPass);
        int routed = expected.Count(route => route is not null);
        _output.WriteLine($"{routed} of {expected.Count} pairs routed");
        Assert.True(routed * 2 >= expected.Count, $"only {routed} of {expected.Count} pairs routed");
    }

    /// <summary>A fixed set of parking-to-hold-short pairs on <paramref name="layout"/>, picked by node id order.</summary>
    private static IEnumerable<RouteCase> PairsOf(AirportGroundLayout layout)
    {
        List<GroundNode> parking = [.. layout.Nodes.Values.Where(n => n.Type == GroundNodeType.Parking).OrderBy(n => n.Id)];
        List<GroundNode> holdShorts = [.. layout.Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort).OrderBy(n => n.Id)];
        Assert.NotEmpty(parking);
        Assert.NotEmpty(holdShorts);

        int stride = Math.Max(1, parking.Count / PairsPerAirport);
        for (int i = 0; i < PairsPerAirport; i++)
        {
            GroundNode from = parking[(i * stride) % parking.Count];
            GroundNode to = holdShorts[(i * 7) % holdShorts.Count];
            yield return new RouteCase(layout, from.Id, to.Id);
        }
    }

    /// <summary>The cases alternating between the airports: first of each, then second of each, and so on.</summary>
    private static List<RouteCase> Interleave(List<RouteCase> cases)
    {
        var result = new List<RouteCase>(cases.Count);
        for (int i = 0; i < PairsPerAirport; i++)
        {
            for (int airport = 0; airport < Airports.Length; airport++)
            {
                result.Add(cases[(airport * PairsPerAirport) + i]);
            }
        }

        return result;
    }

    private static TaxiRoute? Route(RouteCase c) =>
        TaxiPathfinder.FindRoute(c.Layout, c.From, c.To, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);

    private static string? OnFreshThread(RouteCase c)
    {
        string? result = null;
        var thread = new Thread(() => result = Encode(Route(c)), 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        return result;
    }

    private static string? Encode(TaxiRoute? route) =>
        route is null ? null : string.Join(",", route.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}:{s.TaxiwayName}"));

    private sealed record RouteCase(AirportGroundLayout Layout, int From, int To);
}
