namespace Yaat.Sim.Data.Airport;

public static partial class HoldShortAnnotator
{
    /// <summary>
    /// Where the nose stops for <paramref name="hold"/>: half <paramref name="aircraftLengthFt"/> along <paramref name="route"/> ahead
    /// of the stored stop, which is the aircraft's centre (<see cref="HoldShortPoint.Latitude"/>). Null when the stop is not computed
    /// or no segment of the route ends at the hold short's node (it is the node the route starts at).
    /// </summary>
    internal static LatLon? NoseStop(TaxiRoute route, HoldShortPoint hold, double aircraftLengthFt)
    {
        if ((hold.Latitude is not { } lat) || (hold.Longitude is not { } lon))
        {
            return null;
        }

        var path = RoutePolyline.Build(route);
        int bar = path.IndexOfFirstArrival(hold.NodeId);
        return bar < 0 ? null : path.PositionAt(CentreAlongFt(path, bar, new LatLon(lat, lon)) + (aircraftLengthFt / 2.0));
    }

    /// <summary>
    /// How far along the route (ft) <paramref name="centre"/> lies: its foot on the nearest leg up to the vertex <paramref name="bar"/>,
    /// the leg nearest the bar when two are as near.
    /// </summary>
    private static double CentreAlongFt(RoutePolyline path, int bar, LatLon centre)
    {
        double bestAlongFt = path.AlongFt(bar);
        double bestOffNm = double.MaxValue;
        for (int segment = bar - 1; segment >= 0; segment--)
        {
            double alongFt = path.AircraftAlongFt(segment, centre);
            double offNm = GeoMath.DistanceNm(path.PositionAt(alongFt), centre);
            if (offNm < bestOffNm)
            {
                (bestAlongFt, bestOffNm) = (alongFt, offNm);
            }
        }

        return bestAlongFt;
    }
}
