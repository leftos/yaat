using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>Holds the planner to one answer whether it uses a path flown before again or flies every path each time.</summary>
internal static class KeptPathsAssert
{
    /// <summary>The push planned with the kept paths is the one planned without them, sample by sample, or is refused in the same words.</summary>
    internal static void ChangeNothing(AirportGroundLayout layout, TugRequest request)
    {
        TugPlan? kept = TugMovePlanner.PlanKeeping(layout, request, new TugFlownPaths(), out string keptRefusal);
        TugPlan? flown = TugMovePlanner.PlanKeeping(layout, request, new TugFlownPaths { Keeps = false }, out string flownRefusal);
        Assert.Equal(flownRefusal, keptRefusal);
        Assert.Equal(flown is null, kept is null);
        if ((flown is null) || (kept is null))
        {
            return;
        }

        Assert.Equal(flown.Moves.Select(m => m.Move), kept.Moves.Select(m => m.Move));
        Assert.Equal(flown.Moves.SelectMany(m => m.Samples), kept.Moves.SelectMany(m => m.Samples));
        Assert.Equal(flown.End, kept.End);
        Assert.Equal(flown.Warnings, kept.Warnings);
        Assert.Equal(flown.TightPasses, kept.TightPasses);
        Assert.Equal(flown.TaxiwayApproach, kept.TaxiwayApproach);
        Assert.Equal(flown.FacingJunctionFt, kept.FacingJunctionFt);
        Assert.Equal(flown.FacingTaxiwayName, kept.FacingTaxiwayName);
        Assert.Equal(flown.ForcedOverrides, kept.ForcedOverrides);
    }
}
