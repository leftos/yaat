using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>Which tick of an arc a held pass falls on.</summary>
public enum ArcTick
{
    First,
    Middle,
    Last,
}

/// <summary>
/// Flies one taxier by its own phase and physics, holds it from a chosen tick of an arc for some passes, and compares where it then
/// stands with the same aircraft never held, at the same distance rolled.
/// </summary>
internal static class HeldArcFlight
{
    private const double PassSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;
    private const int PassBudget = 1600;
    private const int PassesAfter = 40;

    /// <summary>One pass after the release: how far it has rolled since, where it stands, and how far that pass rolled it.</summary>
    internal readonly record struct Pass(double TravelFt, LatLon Position, double StepFt);

    /// <summary>
    /// Flies the aircraft until <paramref name="tick"/> of its next arc (a fillet or a slow turn) comes next, holds it for
    /// <paramref name="heldPasses"/> passes, then flies it on while it plays that arc, or past its end when held on the last tick.
    /// </summary>
    internal static List<Pass> FlyOver(AircraftState ac, bool fillet, ArcTick tick, int heldPasses)
    {
        int before = 0;
        while (!IsNextTick(ac, fillet, tick))
        {
            FlyPass(ac, held: false);
            Assert.True(++before < PassBudget, "staging: the arc's tick never came");
        }

        double arcFt = PlaybackOf(ac)!.Primitive.LengthFt;
        for (int i = 0; i < heldPasses; i++)
        {
            FlyPass(ac, held: true);
        }

        var track = new List<Pass>();
        double travelFt = 0.0;
        for (int i = 0; (i < PassesAfter) && ((tick == ArcTick.Last) || PlaysArc(ac, fillet, arcFt)); i++)
        {
            FlyPass(ac, held: false);
            double stepFt = StepFt(ac);
            travelFt += stepFt;
            track.Add(new Pass(travelFt, ac.Position, stepFt));
        }

        return track;
    }

    /// <summary>
    /// The farthest <paramref name="held"/> stands from where <paramref name="free"/> stood at the same travel, feet, and how many
    /// passes compare.
    /// </summary>
    internal static (double WorstFt, int Compared) FarthestApart(List<Pass> free, List<Pass> held)
    {
        double worstFt = 0.0;
        int compared = 0;
        foreach (Pass pass in held)
        {
            int after = free.FindIndex(p => p.TravelFt >= pass.TravelFt);
            if (after < 1)
            {
                continue;
            }

            (Pass from, Pass to) = (free[after - 1], free[after]);
            double fraction = (pass.TravelFt - from.TravelFt) / (to.TravelFt - from.TravelFt);
            var there = new LatLon(
                from.Position.Lat + ((to.Position.Lat - from.Position.Lat) * fraction),
                from.Position.Lon + ((to.Position.Lon - from.Position.Lon) * fraction)
            );
            worstFt = Math.Max(worstFt, GeoMath.DistanceNm(there, pass.Position) * GeoMath.FeetPerNm);
            compared++;
        }

        return (worstFt, compared);
    }

    private static double StepFt(AircraftState ac) => ac.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0 * PassSeconds;

    private static GroundNavigatorPlaybackDto? PlaybackOf(AircraftState ac) =>
        (ac.Phases?.CurrentPhase as TaxiingPhase)?.Navigator.ToSnapshot().Playback;

    private static bool PlaysArc(AircraftState ac, bool fillet, double arcFt) =>
        (PlaybackOf(ac) is { } playback) && IsArc(playback, fillet) && (playback.Primitive.LengthFt == arcFt);

    private static bool IsArc(GroundNavigatorPlaybackDto playback, bool fillet) =>
        (playback.TurnAboutBrake is null) && (fillet ? (playback.Primitive is BezierPrimitiveDto) : (playback.Primitive is SlowTurnPrimitiveDto));

    private static bool IsNextTick(AircraftState ac, bool fillet, ArcTick tick)
    {
        if ((PlaybackOf(ac) is not { } playback) || !IsArc(playback, fillet))
        {
            return false;
        }

        double leftFt = playback.Primitive is SlowTurnPrimitiveDto turn
            ? playback.ArcRemainingSweepDeg * Math.PI / 180.0 * turn.RadiusFt
            : playback.Primitive.LengthFt - playback.BezierTraveledFt;
        return tick switch
        {
            ArcTick.First => playback.ArcEntryPending,
            ArcTick.Middle => !playback.ArcEntryPending && (leftFt <= playback.Primitive.LengthFt / 2.0),
            _ => !playback.ArcEntryPending && (leftFt <= StepFt(ac)),
        };
    }

    private static void FlyPass(AircraftState ac, bool held)
    {
        ac.Ground.SpeedLimit = held ? 0.0 : null;
        AirportGroundLayout layout = ac.Ground.Layout ?? throw new InvalidOperationException($"{ac.Callsign} has no layout");
        var ctx = new PhaseContext
        {
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = PassSeconds,
            GroundLayout = layout,
            ActiveRunways = ActiveRunways.Empty,
            Logger = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout).Logger,
        };
        PhaseRunner.Tick(ac, ctx);
        FlightPhysics.Update(ac, PassSeconds);
    }
}
