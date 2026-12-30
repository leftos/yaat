using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>A real way onto a runway: SWA200 taxis there with a stored takeoff clearance.</summary>
internal sealed record RunwayEntry(string Airport, string Designator, string Taxiway, string Taxi)
{
    private const string Taxier = "SWA200";

    public static RunwayEntry Of(string name) =>
        name switch
        {
            "19L via V" => new RunwayEntry("SFO", "19L", "V", "TAXI A E V 19L"),
            "19L via C" => new RunwayEntry("SFO", "19L", "C", "TAXI C 19L"),
            "19L via F1" => new RunwayEntry("SFO", "19L", "F1", "TAXI A F1 19L"),
            "28R via E" => new RunwayEntry("SFO", "28R", "E", "TAXI A E 28R"),
            "LGA 13 via P" => new RunwayEntry("LGA", "13", "P", "TAXIAUTO 13"),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such entry"),
        };

    public SfoDepartureRoom? Load() =>
        SfoDepartureRoom.LoadAt(Airport, Airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["B11", "B12", "B14", "B15"], null);

    /// <summary>The aircraft on its way, <paramref name="seconds"/> of taxi before the bar.</summary>
    public AircraftState TaxiIn(SfoDepartureRoom room, string type, double seconds)
    {
        room.Aircraft(Taxier).AircraftType = type;
        AircraftState taxier = room.TaxiVia(Taxier, Taxi, "CTO", seconds);
        GroundNode bar = room.DepartureBarOf(taxier);
        return bar.Edges.Exists(edge => edge.TaxiwayName.Split(" - ").Contains(Taxiway))
            ? taxier
            : throw new InvalidOperationException($"the route to {Designator} does not enter by {Taxiway}");
    }

    /// <summary>The way onto the centreline from the bar <paramref name="taxier"/> is bound for.</summary>
    public IReadOnlyList<LatLon> PathFromTheBar(SfoDepartureRoom room, AircraftState taxier)
    {
        GroundNode bar = room.DepartureBarOf(taxier);
        double headingDeg = taxier.Ground.AssignedTaxiRoute!.Segments.Last(segment => segment.ToNodeId == bar.Id).Edge.ArrivalBearing;
        return LineUpPath.Points(InputsFrom(room, taxier, bar.Position, new TrueHeading(headingDeg)));
    }

    public LineUpPathInputs InputsFrom(SfoDepartureRoom room, AircraftState aircraft, LatLon position, TrueHeading heading) =>
        new(
            room.Layout,
            position,
            heading,
            room.RunwayHere(Designator),
            AircraftCategorization.Categorize(aircraft.AircraftType),
            aircraft.AircraftType
        );

    /// <summary>
    /// Feet down the runway of the place farthest on where <paramref name="waiting"/>, lined up, does not stop <paramref name="taxier"/> anywhere
    /// on its way in, to a tenth of a foot. The waiting one is left there.
    /// </summary>
    public double LastPlaceWithRoomFt(SfoDepartureRoom room, AircraftState taxier, AircraftState waiting)
    {
        RunwayInfo runway = room.RunwayHere(Designator);
        IReadOnlyList<LatLon> path = PathFromTheBar(room, taxier);
        double roomFt = path.Min(point => GateTraffic.AlongFt(point, runway)) - 600;
        double noRoomFt = path.Max(point => GateTraffic.AlongFt(point, runway));
        while (noRoomFt - roomFt > 0.1)
        {
            double middleFt = (roomFt + noRoomFt) / 2;
            waiting.Position = GateTraffic.PointAlong(runway, middleFt);
            if (LineUpPath.Poses(path).Any(pose => GroundConflictDetector.WouldStopLiningUp(taxier, pose, runway, waiting)))
            {
                noRoomFt = middleFt;
            }
            else
            {
                roomFt = middleFt;
            }
        }

        return roomFt;
    }
}
