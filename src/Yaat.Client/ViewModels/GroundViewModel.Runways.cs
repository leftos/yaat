using Yaat.Client.Services;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels;

/// <summary>The domain layout's runways and hold-short bars, rebuilt from what the server sent.</summary>
public partial class GroundViewModel
{
    /// <summary>
    /// <paramref name="dto"/>'s runways for the domain layout, in its order. A runways-only layout names each by its identifier
    /// (<c>10L/28R</c>), given here as a full layout names it (<c>10L - 28R</c>), the form its ends are split from
    /// (<see cref="GroundRunway.EndDesignators"/>). An older server sends no hold-short distance, and the runway's width gives it.
    /// </summary>
    private static List<GroundRunway> DomainRunwaysOf(GroundLayoutDto dto) =>
        [
            .. (dto.Runways ?? []).Select(runway => new GroundRunway
            {
                Name = dto.IsRunwaysOnly ? DashedRunwayName(runway.Name) : runway.Name,
                Coordinates = [.. runway.Coordinates.Select(point => (point[0], point[1]))],
                WidthFt = runway.WidthFt,
                HoldShortStandoffFt = runway.HoldShortStandoffFt,
            }),
        ];

    /// <summary>
    /// Whether the node is a short bar, as the server's layout has it. An older server does not say: its bars then all count as
    /// hold lines, since a distance measured here would drop real exits whose bar sits on paint inside it.
    /// </summary>
    private static bool? ShortBarFlagOf(GroundNodeDto node, GroundNodeType type) =>
        type == GroundNodeType.RunwayHoldShort ? node.IsShortBar ?? false : null;

    private static string DashedRunwayName(string name)
    {
        var id = RunwayIdentifier.Parse(name);
        return $"{id.End1} - {id.End2}";
    }
}
