using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The KOAK arrival the taxi tests off a runway share: a C172 landing on 28R and leaving it at G, and where it is relative to 28R's
/// hold lines on G.
/// </summary>
public abstract class ExitAtGArrivalTests(ITestOutputHelper output)
{
    protected ITestOutputHelper Output { get; } = output;

    protected const string Callsign = "ARR1";
    protected const string Type = "C172";
    protected const int MaxSeconds = 900;

    protected sealed record Run(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout);

    /// <summary>The arrival, cleared to land on 28R and told to exit at G, ticked until <paramref name="until"/> holds.</summary>
    protected Run? Arrive(Func<Run, bool> until) => ArriveAs(Type, until);

    protected Run? ArriveAs(string type, Func<Run, bool> until)
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", type, Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        Send(run, "EXIT G");
        TickUntil(run, () => until(run));
        return run;
    }

    protected static bool Exiting(Run run) => run.Aircraft.Phases?.CurrentPhase is RunwayExitPhase;

    protected static bool Exited(Run run) => run.Aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase;

    protected static void TickUntil(Run run, Func<bool> done)
    {
        for (int second = 0; (second < MaxSeconds) && !done(); second++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.True(done(), $"not reached in {MaxSeconds} s; phase {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    protected CommandResult Send(Run run, string command)
    {
        CommandResult result = run.Engine.SendCommand(run.Aircraft.Callsign, command);
        Output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
        return result;
    }

    protected static List<int> Bars(Run run, string runway, string taxiway) =>
        [.. TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, runway, taxiway).Select(n => n.Id)];

    protected HoldingShortPhase TickToHoldShort(Run run)
    {
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase);
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase);
        Output.WriteLine($"holding short of {hold.HoldShort.TargetName} at #{hold.HoldShort.NodeId}");
        return hold;
    }

    protected static double CentrelineFt(Run run, string runway, LatLon point)
    {
        GroundRunway strip = run.Layout.FindRunway(runway) ?? throw new InvalidOperationException($"no runway {runway}");
        (double lat1, double lon1) = strip.Coordinates[0];
        (double lat2, double lon2) = strip.Coordinates[^1];
        return GeoMath.DistanceToSegmentFt(point, new LatLon(lat1, lon1), new LatLon(lat2, lon2));
    }

    protected static void Tick(Run run, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            run.Engine.TickOneSecond();
        }
    }

    protected static string Readback(CommandResult result) => result.PilotReadback?.Speech.Terminal ?? "";

    protected static void AssertNoCrossingSaid(CommandResult result)
    {
        Assert.DoesNotContain("cross ", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cross ", Readback(result), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// How far (ft) the part of the aircraft nearest 28R's centreline is outside 28R's hold line on G on that part's side of the
    /// runway; negative while any part of it is inside the lines.
    /// </summary>
    protected static double OutsideLinesOnGFt(Run run)
    {
        double halfLengthNm = AircraftLength.ResolveFt(Type) / 2.0 / GeoMath.FeetPerNm;
        AircraftState aircraft = run.Aircraft;
        List<GroundNode> lines = TestLayoutNodes.RunwayHoldShortsOnTaxiway(run.Layout, "28R", "G");
        return new[] { aircraft.TrueHeading, aircraft.TrueHeading.ToReciprocal() }
            .Select(toEnd => GeoMath.ProjectPoint(aircraft.Position, toEnd, halfLengthNm))
            .Min(end =>
                CentrelineFt(run, "28R", end) - CentrelineFt(run, "28R", lines.MinBy(line => GeoMath.DistanceNm(line.Position, end))!.Position)
            );
    }

    /// <summary>Ticks the aircraft out over 28R's line on G, all of it, failing when it stops with a part inside the lines.</summary>
    protected static void TickOutOverTheLine(Run run) =>
        TickUntil(
            run,
            () =>
            {
                bool outside = OutsideLinesOnGFt(run) >= 0.0;
                Assert.True(outside || (run.Aircraft.GroundSpeed > 0.5), $"stopped {-OutsideLinesOnGFt(run):F0} ft inside 28R's line on the way out");
                return outside;
            }
        );

    /// <summary>The next hold is short of 28R at its line on G, with all of the aircraft outside the line.</summary>
    protected HoldingShortPhase AssertHoldsShortOnTheWayBack(Run run)
    {
        HoldingShortPhase hold = TickToHoldShort(run);
        double outsideFt = OutsideLinesOnGFt(run);
        Output.WriteLine($"held {outsideFt:F1} ft outside the line");
        Assert.Contains(hold.HoldShort.NodeId, Bars(run, "28R", "G"));
        Assert.True(outsideFt > -1.0, $"held with {-outsideFt:F1} ft of it inside 28R's line");
        return hold;
    }
}
