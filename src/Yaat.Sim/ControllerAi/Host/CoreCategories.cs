using Yaat.ControllerAi.Picture;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Yaat.Sim's separation categories as the controller core names them.</summary>
internal static class CoreCategories
{
    /// <summary>The core's wake turbulence category for <paramref name="category"/>.</summary>
    public static WakeCategory Of(CwtCategory category) =>
        category switch
        {
            CwtCategory.A => WakeCategory.A,
            CwtCategory.B => WakeCategory.B,
            CwtCategory.C => WakeCategory.C,
            CwtCategory.D => WakeCategory.D,
            CwtCategory.E => WakeCategory.E,
            CwtCategory.F => WakeCategory.F,
            CwtCategory.G => WakeCategory.G,
            CwtCategory.H => WakeCategory.H,
            CwtCategory.I => WakeCategory.I,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Not a defined CwtCategory value"),
        };

    /// <summary>The core's same-runway separation category for <paramref name="category"/>.</summary>
    public static RunwayCategory Of(SrsCategory category) =>
        category switch
        {
            SrsCategory.I => RunwayCategory.I,
            SrsCategory.II => RunwayCategory.II,
            SrsCategory.III => RunwayCategory.III,
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Not a defined SrsCategory value"),
        };
}
