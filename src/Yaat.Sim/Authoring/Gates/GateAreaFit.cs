using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Authoring.Gates;

/// <summary>One stand's estimated wingspan cap from the layout's stand spacing, and the design group it reads as.</summary>
/// <param name="Stand">The parking stand.</param>
/// <param name="Name">The stand's name, trimmed.</param>
/// <param name="CapFt">The estimated wingspan cap, feet, with no sidecar <c>maxAdg</c> applied.</param>
/// <param name="About">The largest group whose span ceiling is at most the cap (<see cref="GateAreaFit.AboutGroup"/>).</param>
public sealed record StandEstimate(GroundNode Stand, string Name, double CapFt, AirplaneDesignGroup About);

/// <summary>The estimates of the stands one parking area covers in a layout.</summary>
/// <param name="Stands">Each covered stand's estimate, in layout order.</param>
public sealed record GateAreaFitResult(IReadOnlyList<StandEstimate> Stands)
{
    /// <summary>Gets the stand with the smallest estimated cap, or null when the area covers none.</summary>
    public StandEstimate? Tightest => Stands.Count == 0 ? null : Stands.MinBy(s => s.CapFt);

    /// <summary>How many stands' estimated caps are below the group's span ceiling: the stands a declared group overstates.</summary>
    /// <param name="group">The declared group.</param>
    /// <returns>The count.</returns>
    public int CountBelow(AirplaneDesignGroup group) => Stands.Count(s => s.CapFt < AirplaneDesignGroups.MaxWingspanFt(group));
}

/// <summary>
/// The Airport Editor's read of stand size for a gate area, over the sim's own estimate: <see cref="StandFit"/> for one stand's
/// wingspan cap from its spacing, <see cref="AirplaneDesignGroups"/> for the airport's ceiling from its widest runway, and
/// <see cref="ArrivalExitSide.AllAreaStands"/> for the stands an area covers. Nothing here estimates on its own.
/// </summary>
public static class GateAreaFit
{
    private static readonly ILogger Log = SimLog.CreateLogger("GateAreaFit");

    /// <summary>The airport's own design group, from its widest runway with a recorded width (VI when none has one).</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <returns>The airport's design group.</returns>
    public static AirplaneDesignGroup AirportCeiling(AirportGroundLayout layout) => AirplaneDesignGroups.AirportCeiling(layout);

    /// <summary>
    /// The group a wingspan cap reads as: the largest whose span ceiling is at most the cap, so it never overstates (a 100 ft
    /// cap is about ADG II, not III); ADG I below I's ceiling.
    /// </summary>
    /// <param name="capFt">The wingspan cap, feet.</param>
    /// <returns>The group.</returns>
    public static AirplaneDesignGroup AboutGroup(double capFt)
    {
        AirplaneDesignGroup about = AirplaneDesignGroup.I;
        foreach (AirplaneDesignGroup group in Enum.GetValues<AirplaneDesignGroup>())
        {
            if (AirplaneDesignGroups.MaxWingspanFt(group) <= capFt)
            {
                about = group;
            }
        }

        return about;
    }

    /// <summary>One stand's estimate from the layout's stand spacing, under the airport's ceiling and with no sidecar override.</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="stand">The parking stand.</param>
    /// <returns>The estimate.</returns>
    public static StandEstimate Estimate(AirportGroundLayout layout, GroundNode stand) => Estimate(layout, stand, AirportCeiling(layout));

    /// <summary>The estimates of every stand the area covers in the layout, its own <c>maxAdg</c> ignored.</summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="area">The parking area.</param>
    /// <returns>The stands' estimates.</returns>
    public static GateAreaFitResult ForArea(AirportGroundLayout layout, ParkingAreaAlias area)
    {
        ArgumentNullException.ThrowIfNull(area);
        AirplaneDesignGroup ceiling = AirportCeiling(layout);
        List<(GroundNode Node, string Name, string Area)> stands = ArrivalExitSide.AllAreaStands(layout, [area])[0].Stands;
        var result = new GateAreaFitResult([.. stands.Select(s => Estimate(layout, s.Node, ceiling))]);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.AreaStandsTightest(layout.AirportId, area.Area, stands.Count, result.Tightest);
        }

        return result;
    }

    private static StandEstimate Estimate(AirportGroundLayout layout, GroundNode stand, AirplaneDesignGroup ceiling)
    {
        double capFt = StandFit.MaxWingspanFt(layout, stand, ceiling, null);
        return new StandEstimate(stand, stand.Name?.Trim() ?? "", capFt, AboutGroup(capFt));
    }
}

internal static partial class GateAreaFitLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} area {Area}: {Count} stands, tightest {Tightest}")]
    internal static partial void AreaStandsTightest(this ILogger logger, string airport, string area, int count, StandEstimate? tightest);
}
