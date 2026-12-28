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
        };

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

    /// <summary>The picture with its lists exactly as given: a test that wants them sorted gives them sorted.</summary>
    public static TrafficPicture Traffic(double nowSeconds, IReadOnlyList<PositionPicture> positions, IReadOnlyList<AircraftPicture> aircraft) =>
        new()
        {
            NowSeconds = nowSeconds,
            Aircraft = aircraft,
            Positions = positions,
        };
}
