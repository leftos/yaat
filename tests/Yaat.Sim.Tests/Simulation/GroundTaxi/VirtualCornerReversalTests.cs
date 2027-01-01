using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A straight-over crossing whose corner points turn the aircraft almost back on itself rounds them: a point off the graph that the
/// route only passes is no place to turn about on the taxiway.
/// </summary>
public sealed class VirtualCornerReversalTests(ITestOutputHelper output)
{
    private const int MaxSeconds = 600;

    private const double SamePathFt = 0.1;

    /// <summary>Where the aircraft is after these sub-ticks when it rounds the corner at its comfortable radius.</summary>
    private static readonly (int SubTick, LatLon Position)[] RoundedPath =
    [
        (119, new LatLon(29.63941388, -95.27179901)),
        (139, new LatLon(29.63952947, -95.27174331)),
        (159, new LatLon(29.63939435, -95.27145960)),
        (179, new LatLon(29.63926424, -95.27102840)),
        (199, new LatLon(29.63920883, -95.27054538)),
        (223, new LatLon(29.63920855, -95.27026971)),
    ];

    /// <summary>KHOU's Q and M3 across 13R/31L, declared a crossing by the test: a C172 rounds the 152° corner onto M3's line.</summary>
    [Fact]
    public void HouQM3Across13R_RoundsTheCornerOffTheGraph()
    {
        TestVnasData.EnsureInitialized();
        if ((TestVnasData.NavigationDb is not { } navDb) || (new TestAirportGroundData().GetLayout("HOU") is not { } layout))
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        using IDisposable _ = NavigationDatabase.ScopedOverride(
            navDb.WithAirportSidecars(
                new AirportSidecarCatalog([
                    new AirportSidecar("KHOU") { CrossingPairs = [new CrossingPair("Q", "M3", "13R/31L", "declared by the test")] },
                ])
            )
        );
        string runway = Issue1334OakDToFAcross33Tests.RunwayCenterline(layout, "13R");
        (GroundNode start, GroundNode join) = Issue1334OakDToFAcross33Tests.StartAwayFromRunwayJoin(output, layout, "HOU", "Q", runway);
        AircraftState aircraft = Issue1334OakDToFAcross33Tests.MakeAircraftAt(layout, "HOU", start, GeoMath.BearingTo(start.Position, join.Position));
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-hou-q-m3",
                ScenarioName = "KHOU Q M3",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "HOU",
            },
        };
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "TAXI Q M3");
        Send(engine, aircraft, "CROSS 13R");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        List<(double Corner, int Into)> corners =
        [
            .. Enumerable
                .Range(1, route.Segments.Count - 1)
                .Where(i => route.Segments[i].FromNodeId < 0)
                .Select(i => (GeoMath.AbsBearingDifference(route.Segments[i - 1].Edge.ArrivalBearing, route.Segments[i].Edge.DepartureBearing), i)),
        ];
        output.WriteLine(string.Join(" ", corners.Select(c => $"{c.Corner:F1}@{c.Into}")));
        (double cornerDeg, int into) = corners.MaxBy(c => c.Corner);
        Assert.InRange(cornerDeg, 151.0, 153.0);

        List<LatLon> track = [];
        bool turnedAbout = false;
        for (int second = 0; (second < MaxSeconds) && (route.CurrentSegmentIndex <= into); second++)
        {
            TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
                engine,
                _ =>
                {
                    track.Add(aircraft.Position);
                    turnedAbout |= PlaysTurnAbout(aircraft);
                }
            );
        }

        output.WriteLine($"{track.Count} sub-ticks, phase {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.True(route.CurrentSegmentIndex > into, "never past the corner");
        Assert.False(turnedAbout, "turned about on the taxiway at the corner");
        Assert.All(RoundedPath, at => Assert.InRange(GeoMath.DistanceNm(at.Position, track[at.SubTick]) * GeoMath.FeetPerNm, 0.0, SamePathFt));
    }

    private void Send(SimulationEngine engine, AircraftState aircraft, string command)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, command);
        output.WriteLine($"{command}: {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
    }

    /// <summary>Whether a turn about on the taxiway is playing, in a taxi or in the crossing it hands over to.</summary>
    private static bool PlaysTurnAbout(AircraftState aircraft)
    {
        GroundNavigatorPlaybackDto? playback = aircraft.Phases?.CurrentPhase?.ToSnapshot() switch
        {
            TaxiingPhaseDto taxi => taxi.Navigator?.Playback,
            CrossingRunwayPhaseDto crossing => crossing.Navigator?.Playback,
            _ => null,
        };
        return (playback?.PendingTurnAboutArc is not null) || (playback?.TurnAboutReversalPlaying == true) || (playback?.TurnAboutBrake is not null);
    }
}
