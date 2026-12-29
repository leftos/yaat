using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// An airport's flat frame for the controller core: feet east and north of the airport reference point, on the sphere
/// <see cref="GeoMath"/> measures, with east scaled by the reference point's latitude. One frame per airport layout.
/// </summary>
internal sealed class FieldFrame
{
    private const double DegToRad = Math.PI / 180.0;
    private const double EarthRadiusFt = GeoMath.EarthRadiusNm * GeoMath.FeetPerNm;

    private static readonly ILogger Log = SimLog.CreateLogger("FieldFrame");
    private static readonly ConditionalWeakTable<AirportGroundLayout, FieldFrame> Frames = [];

    private readonly LatLon _origin;
    private readonly double _eastScale;

    private FieldFrame(LatLon origin)
    {
        _origin = origin;
        _eastScale = Math.Cos(origin.Lat * DegToRad);
    }

    /// <summary>The frame of the airport <paramref name="layout"/> draws, made once.</summary>
    /// <param name="layout">The ground layout.</param>
    /// <returns>Its frame.</returns>
    public static FieldFrame Of(AirportGroundLayout layout) => Frames.GetValue(layout, Around);

    /// <summary>Where <paramref name="point"/> lies in the frame.</summary>
    /// <param name="point">A position near the airport.</param>
    /// <returns>Feet east and north of the reference point.</returns>
    public FieldPoint Project(LatLon point) =>
        new(EarthRadiusFt * (point.Lon - _origin.Lon) * DegToRad * _eastScale, EarthRadiusFt * (point.Lat - _origin.Lat) * DegToRad);

    /// <summary>A layout the navdata has no airport for is framed on its lowest-numbered node.</summary>
    private static FieldFrame Around(AirportGroundLayout layout)
    {
        if (NavigationDatabase.Instance.GetAirportPosition(layout.AirportId) is (double lat, double lon))
        {
            return new FieldFrame(new LatLon(lat, lon));
        }

        Log.NoReferencePoint(layout.AirportId);
        GroundNode first =
            layout.Nodes.Values.MinBy(node => node.Id)
            ?? throw new InvalidOperationException($"the layout of {layout.AirportId} has no nodes, and the airport no reference point");
        return new FieldFrame(first.Position);
    }
}

internal static partial class FieldFrameLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No reference point for airport {AirportId}; framing its layout on a node of its own")]
    internal static partial void NoReferencePoint(this ILogger logger, string airportId);
}
