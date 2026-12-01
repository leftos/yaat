using Avalonia;
using Yaat.Client.Views.Map;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>Finds the layout node a click on the Airport Editor's map lands on, for the taxi probe.</summary>
internal static class AirportEditorNodePick
{
    /// <summary>
    /// The layout node drawn nearest the point, within <see cref="AirportEditorHitTest.PointRange"/> or the tap size's larger
    /// side, whichever is more, in pixels: nodes are hidden while the Graph toggle is off, so the reach is a point's.
    /// </summary>
    /// <param name="layout">The published layout, or null for none (then nothing is picked).</param>
    /// <param name="viewport">The view the point is in.</param>
    /// <param name="at">The click, in canvas pixels.</param>
    /// <param name="tap">The platform's tap size for the pointer; its larger side is the pick radius when past the point range.</param>
    /// <returns>The nearest node's id, or null when no node is drawn within the radius.</returns>
    internal static int? Nearest(AirportGroundLayout? layout, MapViewport viewport, Point at, Size tap)
    {
        if (layout is null)
        {
            return null;
        }

        double radius = Math.Max(AirportEditorHitTest.PointRange, Math.Max(tap.Width, tap.Height));
        double best = radius * radius;
        int? nearest = null;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            (float x, float y) = viewport.LatLonToScreen(node.Position.Lat, node.Position.Lon);
            double dx = x - at.X;
            double dy = y - at.Y;
            double distance = (dx * dx) + (dy * dy);
            if ((distance < best) || ((nearest is null) && (distance <= best)))
            {
                best = distance;
                nearest = node.Id;
            }
        }

        return nearest;
    }
}
