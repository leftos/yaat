using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using static Yaat.Sim.Tests.Simulation.OnTheGoGoAroundTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Two climb-out instructions, each given on the go or with a go-around, in every order, waiting or not, before the go-around or
/// during it, with and without a snapshot after every command: for the heading and for the altitude, the one given last is flown.
/// Real KOAK ILS 30, whose published missed approach climbs to 4,000.
/// </summary>
public class OnTheGoOrderMatrixTests
{
    private const int DefaultFt = 4000;
    private const int HangGuardSeconds = 600;

    public OnTheGoOrderMatrixTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>What a command names: a heading (0 for the runway heading, null for none) and an altitude.</summary>
    private sealed record Given(bool WithGoAround, int? Heading, int? AltitudeFt)
    {
        public bool ReplacesTheEarlier => WithGoAround && (Heading is not null);

        public string Text =>
            (WithGoAround, Heading, AltitudeFt) switch
            {
                (true, null, { } ft) => $"GA, CM {ft / 100}",
                (true, 0, _) => "GA RH",
                (true, { } heading, null) => $"GA {heading}",
                (true, { } heading, { } ft) => $"GA {heading} {ft / 100}",
                (false, { } heading, null) => $"OTG FH {heading}",
                (false, null, { } ft) => $"OTG CM {ft / 100}",
                (false, { } heading, { } ft) => $"OTG FH {heading}, CM {ft / 100}",
                _ => throw new InvalidOperationException("a command that names nothing"),
            };
    }

    private static readonly string[] Kinds = ["OTG H", "OTG A", "OTG H+A", "GA A", "GA H", "GA RH", "GA H+A"];
    private static readonly string[] Waiting = ["neither", "first by WAIT", "first by reaction delay", "both"];

    public static TheoryData<string, string, string, bool> Rows()
    {
        var rows = new TheoryData<string, string, string, bool>();
        foreach (string first in Kinds)
        {
            foreach (string second in Kinds)
            {
                foreach (string waits in Waiting)
                {
                    rows.Add(first, second, waits, false);
                    rows.Add(first, second, waits, true);
                }
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void LastGivenOfEachDimension_IsFlown(string first, string second, string waits, bool during)
    {
        Given a = Command(first, 180, 5000);
        Given b = Command(second, 270, 3000);
        int? heading = b.Heading ?? a.Heading;
        int altitudeFt = b.AltitudeFt ?? (LosesItsAltitude(a, b, waits, during) ? null : a.AltitudeFt) ?? DefaultFt;

        List<string> live = Fly(a, b, waits, during, roundTrips: false, heading, altitudeFt);
        List<string> restored = Fly(a, b, waits, during, roundTrips: true, heading, altitudeFt);

        Assert.Equal(live, restored);
    }

    /// <summary>
    /// A go-around with a heading replaces the whole of what was given on the go before it; one that names no altitude keeps the
    /// altitude the go-around already flies.
    /// </summary>
    private static bool LosesItsAltitude(Given a, Given b, string waits, bool during) =>
        b.ReplacesTheEarlier && !a.WithGoAround && !(during && (waits == "neither"));

    private static Given Command(string kind, int heading, int altitudeFt)
    {
        string names = kind.Split(' ')[1];
        int? named = names.StartsWith('H') ? heading : null;
        return new Given(kind.StartsWith("GA", StringComparison.Ordinal), (names == "RH") ? 0 : named, names.EndsWith('A') ? altitudeFt : null);
    }

    /// <summary>
    /// Gives the two commands, and a go-around when neither is one, and flies until the aircraft holds the expected heading and
    /// altitude. Returns what waited after each command and at the end.
    /// </summary>
    private static List<string> Fly(Given a, Given b, string waits, bool during, bool roundTrips, int? heading, int altitudeFt)
    {
        Arrival arrival = OnTheIls30(null, 5.0);
        var waiting = new List<string>();
        void Send(string command, int delay)
        {
            arrival.Engine.Scenario!.CommandRunDelayMinSeconds = delay;
            arrival.Engine.Scenario.CommandRunDelayMaxSeconds = delay;
            arrival.Send(command);
            waiting.Add($"{command}: {WhatWaits(arrival.Aircraft)}");
            if (roundTrips)
            {
                RoundTrip(arrival.Engine);
            }

            arrival.Tick(1);
        }

        if (during)
        {
            Send("GA", 0);
        }

        bool byWait = waits is "first by WAIT" or "both";
        Send((byWait ? "WAIT 8 " : "") + a.Text, (waits == "first by reaction delay") ? 8 : 0);
        Send(((waits == "both") ? "WAIT 4 " : "") + b.Text, 0);
        if (!during && !a.WithGoAround && !b.WithGoAround)
        {
            Send("GA", 0);
        }

        arrival.TickUntil(ac => (ac.DeferredDispatches.Count == 0) && (ac.Phases?.CurrentPhase is GoAroundPhase));
        AssertFlown(arrival, heading, altitudeFt);
        waiting.Add($"end: {WhatWaits(arrival.Aircraft)}");
        Assert.EndsWith("end: ", waiting[^1], StringComparison.Ordinal);
        return waiting;
    }

    /// <summary>The aircraft comes to the heading (the published missed approach when null) and the altitude, and stays there.</summary>
    private static void AssertFlown(Arrival arrival, int? heading, int altitudeFt)
    {
        double? magnetic = (heading == 0) ? Oak30().TrueHeading.ToMagnetic(arrival.Aircraft.Declination).Degrees : heading;
        bool Flies() =>
            (Math.Abs(arrival.Aircraft.Altitude - altitudeFt) < 50)
            && (
                (magnetic is { } on)
                    ? (arrival.Aircraft.TrueHeading.AbsAngleTo(arrival.TrueOf(on)) < 2)
                    : (arrival.Aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true })
            );
        for (int t = 0; !Flies(); t++)
        {
            Assert.True(t < HangGuardSeconds, $"for {heading} at {altitudeFt}: {Flown(arrival)}");
            arrival.Tick(1);
        }

        arrival.Tick(30);
        Assert.True(Flies(), $"left {heading} at {altitudeFt}: {Flown(arrival)}");
    }

    private static string Flown(Arrival arrival) =>
        $"{arrival.Aircraft.Phases?.CurrentPhase?.Name} on {arrival.Aircraft.MagneticHeading} at {arrival.Aircraft.Altitude:F0} ft";

    private static string WhatWaits(AircraftState aircraft) =>
        string.Join(
            " | ",
            aircraft
                .DeferredDispatches.SelectMany(pending => pending.Payload.Blocks)
                .Select(block => $"pending {block.Condition}: {string.Join(", ", block.Commands.Select(CommandDescriber.DescribeCommand))}")
                .Concat(aircraft.Queue.Blocks.Where(block => !block.IsApplied).Select(block => block.Description))
        );
}
