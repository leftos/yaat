using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Snaps an off-graph ground-spawn aircraft onto the nearest taxi edge and
/// rotates its heading to match the edge's bearing (in the direction closer
/// to the original heading). Runs at scenario-load time — before the first
/// tick fires, so a paused-at-load scenario shows the snapped pose from the
/// start (no visible teleport on first play).
///
/// <para>
/// Scope: scenarios spawn ground aircraft via "Coordinates" (or "FixOrFrd")
/// starting conditions when they want the aircraft somewhere other than a
/// named parking spot — typically "ready to taxi from this point". Those
/// coordinates are often a few feet off the nearest taxiway edge, so the
/// pathfinder's start-node approach would cut diagonally across terrain to
/// acquire the first segment. Snap eliminates this by placing the aircraft
/// exactly on a taxi edge at a correctly-aligned heading before any taxi
/// command fires.
/// </para>
///
/// <para>
/// Not applicable to: "Parking" spawns (aircraft explicitly placed at a
/// parking node); "OnRunway" / "OnFinal" (not ground-coord spawns);
/// airborne aircraft.
/// </para>
/// </summary>
public static class GroundSpawnSnap
{
    private static readonly ILogger Log = SimLog.CreateLogger("GroundSpawnSnap");

    /// <summary>
    /// Maximum distance the snap will pull an aircraft. Beyond this, the
    /// aircraft is almost certainly not intended to be on a taxi edge
    /// (scenario-author typo, mid-apron coord spawn, etc.); leave the pose
    /// unchanged and log a warning so the issue surfaces.
    /// </summary>
    private const double MaxSnapDistanceFt = 200.0;

    /// <summary>
    /// Apply the snap to <paramref name="aircraft"/> if eligible:
    /// aircraft is on-ground, a ground layout is available, and the nearest
    /// taxi edge is within <see cref="MaxSnapDistanceFt"/>. Mutates
    /// <see cref="AircraftState.Latitude"/>, <see cref="AircraftState.Longitude"/>,
    /// and <see cref="AircraftState.TrueHeading"/> when applied.
    /// </summary>
    /// <returns>
    /// The nearest taxi edge found, with its distance measured from the pose before any snap moves the aircraft — also
    /// when it lies beyond <see cref="MaxSnapDistanceFt"/> and the pose is left unchanged. Null when the aircraft is
    /// airborne or no taxi edge was found.
    /// </returns>
    public static AirportGroundLayout.NearestTaxiEdge? Apply(AircraftState aircraft, AirportGroundLayout layout)
    {
        if (!aircraft.IsOnGround)
        {
            return null;
        }

        AirportGroundLayout.NearestTaxiEdge? nearest = layout.FindNearestTaxiEdge(aircraft.Position);
        if (nearest is null)
        {
            Log.NoTaxiEdgeFoundNearSpawn(aircraft.Callsign, aircraft.Position.Lat, aircraft.Position.Lon);
            return null;
        }

        AirportGroundLayout.NearestTaxiEdge result = nearest.Value;
        double distFt = result.DistNm * GeoMath.FeetPerNm;
        if (distFt > MaxSnapDistanceFt)
        {
            Log.SpawnAtIsFtFromNearest(
                aircraft.Callsign,
                aircraft.Position.Lat,
                aircraft.Position.Lon,
                distFt,
                result.Edge.TaxiwayName,
                MaxSnapDistanceFt
            );
            return result;
        }

        // Pick the edge direction whose bearing is closer to the aircraft's
        // original heading. Nodes[0] and Nodes[1] are not directionally
        // meaningful, so we compute both bearings and rotate the aircraft
        // to whichever is a smaller turn from its current heading.
        double bearing01 = GeoMath.BearingTo(result.Edge.Nodes[0].Position, result.Edge.Nodes[1].Position);
        double bearing10 = (bearing01 + 180.0) % 360.0;
        double origHdg = aircraft.TrueHeading.Degrees;
        double diff01 = GeoMath.AbsBearingDifference(origHdg, bearing01);
        double diff10 = GeoMath.AbsBearingDifference(origHdg, bearing10);
        double chosenBearing = diff01 <= diff10 ? bearing01 : bearing10;

        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.SnappingSpawnHdgEdgeAtHdg(
                aircraft.Callsign,
                aircraft.Position.Lat,
                aircraft.Position.Lon,
                origHdg,
                result.Edge.TaxiwayName,
                result.FootLat,
                result.FootLon,
                chosenBearing,
                distFt,
                Math.Min(diff01, diff10)
            );
        }

        aircraft.Position = new LatLon(result.FootLat, result.FootLon);
        aircraft.TrueHeading = new TrueHeading(chosenBearing);
        aircraft.TrueTrack = aircraft.TrueHeading;
        return result;
    }

    /// <summary>
    /// The movement-area taxiway a ground spawn sits on, or null. It sits on one when <paramref name="nearest"/> (the
    /// taxi edge <see cref="Apply"/> found, measured from <paramref name="preSnapPosition"/>) is within
    /// <see cref="RampLaneReposition.CurrentLaneMaxFt"/> and names a movement-area taxiway, and no parking node and no
    /// ramp edge is nearer than it: a stand within the lane width of a taxiway is at the stand, not on the taxiway. A
    /// ramp taxilane is never nearer, since it would have been <paramref name="nearest"/> itself.
    /// </summary>
    public static string? SpawnTaxiwayAt(AirportGroundLayout layout, LatLon preSnapPosition, AirportGroundLayout.NearestTaxiEdge nearest)
    {
        string name = nearest.Edge.TaxiwayName;
        double taxiwayFt = nearest.DistNm * GeoMath.FeetPerNm;
        if ((taxiwayFt > RampLaneReposition.CurrentLaneMaxFt) || (name.Length == 0) || !MovementAreaClassification.For(layout).IsMovementArea(name))
        {
            return null;
        }

        double standFt = NearestStandFt(layout, preSnapPosition);
        double rampFt = NearestRampEdgeFt(layout, preSnapPosition);
        if ((standFt < taxiwayFt) || (rampFt < taxiwayFt))
        {
            Log.GroundSnapSpawnAtIsNotOn(preSnapPosition.Lat, preSnapPosition.Lon, name, taxiwayFt, standFt, rampFt);
            return null;
        }

        return name;
    }

    private static double NearestStandFt(AirportGroundLayout layout, LatLon position)
    {
        double best = double.MaxValue;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type is GroundNodeType.Parking or GroundNodeType.Helipad)
            {
                best = Math.Min(best, GeoMath.DistanceNm(position, node.Position) * GeoMath.FeetPerNm);
            }
        }

        return best;
    }

    /// <summary>
    /// The nearest straight <c>RAMP</c> edge (the apron connectors <see cref="AirportGroundLayout.FindNearestTaxiEdge(LatLon)"/>
    /// skips).
    /// </summary>
    internal static double NearestRampEdgeFt(AirportGroundLayout layout, LatLon position)
    {
        double best = double.MaxValue;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (edge.IsRamp)
            {
                best = Math.Min(best, GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[1].Position));
            }
        }

        return best;
    }
}

internal static partial class GroundSpawnSnapLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Callsign}: no taxi edge found near spawn ({Lat:F6}, {Lon:F6}) — leaving pose unchanged")]
    internal static partial void NoTaxiEdgeFoundNearSpawn(this ILogger logger, string callsign, double lat, double lon);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: spawn at ({Lat:F6}, {Lon:F6}) is {DistFt:F0} ft from nearest taxi edge ({Taxiway}) — beyond {Max:F0} ft threshold; "
            + "leaving pose unchanged"
    )]
    internal static partial void SpawnAtIsFtFromNearest(
        this ILogger logger,
        string callsign,
        double lat,
        double lon,
        double distFt,
        string taxiway,
        double max
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "{Callsign}: snapping spawn ({OrigLat:F6}, {OrigLon:F6}) hdg {OrigHdg:F0}° → edge {Taxiway} "
            + "at ({FootLat:F6}, {FootLon:F6}) hdg {NewHdg:F0}° (snap {DistFt:F0} ft, rotate {RotDeg:F0}°)"
    )]
    internal static partial void SnappingSpawnHdgEdgeAtHdg(
        this ILogger logger,
        string callsign,
        double origLat,
        double origLon,
        double origHdg,
        string taxiway,
        double footLat,
        double footLon,
        double newHdg,
        double distFt,
        double rotDeg
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[GroundSnap] spawn at ({Lat:F6},{Lon:F6}) is not on {Taxiway} ({TaxiwayFt:F0} ft): stand {StandFt:F0} ft, ramp {RampFt:F0} ft"
    )]
    internal static partial void GroundSnapSpawnAtIsNotOn(
        this ILogger logger,
        double lat,
        double lon,
        string taxiway,
        double taxiwayFt,
        double standFt,
        double rampFt
    );
}
