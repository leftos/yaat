using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>What the Ground rule tests share about a push that AI Ground holds while other aircraft taxi.</summary>
internal static class HeldPushProof
{
    /// <summary>The longest the run goes on until the held push has its answer, seconds.</summary>
    private const int AnswerBudgetSeconds = 60;

    /// <summary>
    /// Runs on until <paramref name="holder"/>'s push request is answered: the answer is a standby, and the aircraft has not moved.
    /// </summary>
    internal static void AssertStillHeld(GroundBrainRun run, AircraftState holder)
    {
        double at = run.Timeline[^1].At;
        double end = at + AnswerBudgetSeconds;
        while ((at < end) && !run.Sink.Issued.Exists(issued => issued.Callsign == holder.Callsign))
        {
            run.Tick(++at);
        }

        AssertStandsBy(run.Sink.Issued, holder);
        Assert.DoesNotContain(holder.Callsign, run.Moved);
    }

    /// <summary>Everything <paramref name="holder"/> was told is to stand by, at least once.</summary>
    internal static void AssertStandsBy(IEnumerable<AiCommandRequest> issued, AircraftState holder)
    {
        List<AiCommandRequest> told = [.. issued.Where(command => command.Callsign == holder.Callsign)];
        Assert.NotEmpty(told);
        Assert.All(told, command => Assert.StartsWith("STBY", command.Canonical, StringComparison.Ordinal));
    }

    /// <summary>The point <paramref name="feet"/> straight behind <paramref name="stand"/>.</summary>
    internal static LatLon BehindStand(AirportGroundLayout layout, string stand, double feet)
    {
        GroundNode parking = layout.FindParkingByName(stand)!;
        return GeoMath.ProjectPoint(parking.Position, new TrueHeading(parking.TrueHeading!.Value.Degrees + 180.0), feet / GeoMath.FeetPerNm);
    }
}
