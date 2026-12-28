using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Tests;

/// <summary>Pictures with valid defaults, so a test states only what matters to it.</summary>
internal static class Pictures
{
    /// <summary>An IFR civil aeroplane that is no departure.</summary>
    public static AircraftPicture Aircraft(string id) =>
        new()
        {
            Id = id,
            Kind = new AircraftKind(IsIfr: true, IsHelicopter: false, IsMilitaryTurbine: false),
            Departing = null,
            FieldId = null,
            ResponsiblePositionId = null,
            Place = new Place(PlaceKind.Airborne, null),
            Route = null,
        };

    /// <summary>
    /// A departure of OAK_GND's taxiing at OAK, on the second leg of a route of three (2,000 ft each) that ends at the bar of its
    /// departure runway, that far from the bar.
    /// </summary>
    public static AircraftPicture Taxiing(string id, double toBarFt) =>
        Aircraft(id) with
        {
            FieldId = "OAK",
            ResponsiblePositionId = "OAK_GND",
            Place = new Place(PlaceKind.Taxiing, null),
            Route = new FieldRoute(
                [new RouteLeg(10, 2000), new RouteLeg(20, 4000), new RouteLeg(30, 6000)],
                [new RouteBar(2, new HoldBar(30, BarKind.DepartureRunway, IsCleared: false))],
                LegsDriven: 1,
                DrivenFt: 6000 - toBarFt
            ),
        };

    /// <summary>The aircraft with its route changed.</summary>
    public static AircraftPicture WithRoute(this AircraftPicture aircraft, Func<FieldRoute, FieldRoute> change) =>
        aircraft with
        {
            Route = change(aircraft.Route ?? throw new ArgumentException($"{aircraft.Id} has no route", nameof(aircraft))),
        };

    /// <summary>The aircraft with one more bar, at the end of that leg of its route.</summary>
    public static AircraftPicture WithBar(this AircraftPicture aircraft, int leg, BarKind kind, bool isCleared) =>
        aircraft.WithRoute(route =>
            route with
            {
                Bars = [.. route.Bars.Append(new RouteBar(leg, new HoldBar(route.Legs[leg].To, kind, isCleared))).OrderBy(bar => bar.Leg)],
            }
        );

    /// <summary>An IFR departure off OAK 30 at its transfer point, going to NCT_APP next.</summary>
    public static AircraftPicture Departure(string id) =>
        Aircraft(id) with
        {
            Departing = new DepartureOut(
                "OAK",
                "30",
                ClearOfRunwayNm: 0.55,
                AtTransferPoint: true,
                HeightAboveRunwayFt: 1400,
                NextPosition: "NCT_APP",
                NextPositionWhy: "catalog",
                AlreadyWithNext: false
            ),
        };

    /// <summary>The aircraft with its departure changed.</summary>
    public static AircraftPicture WithDeparting(this AircraftPicture aircraft, Func<DepartureOut, DepartureOut> change) =>
        aircraft with
        {
            Departing = change(aircraft.Departing ?? throw new ArgumentException($"{aircraft.Id} is no departure", nameof(aircraft))),
        };

    /// <summary>An AI Local position.</summary>
    public static PositionPicture Tower(string id, params string[] fieldIds) => new(id, CabRoles.Local, StaffedBy.Ai, fieldIds);

    /// <summary>An AI Ground position.</summary>
    public static PositionPicture Ground(string id, params string[] fieldIds) => new(id, CabRoles.Ground, StaffedBy.Ai, fieldIds);

    /// <summary>The picture with its lists exactly as given (a test that wants them sorted gives them sorted), and no field.</summary>
    public static TrafficPicture Traffic(double nowSeconds, IReadOnlyList<PositionPicture> positions, IReadOnlyList<AircraftPicture> aircraft) =>
        new()
        {
            NowSeconds = nowSeconds,
            Aircraft = aircraft,
            Positions = positions,
            Fields = [],
        };
}
