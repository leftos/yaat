using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// The pilot lens's turn preview inputs (YAAT-2431): <see cref="AircraftModel.AssignedTurnSide"/> and
/// <see cref="AircraftModel.TurnRateDegPerSec"/> follow <c>AircraftDto</c> on the create path (<see cref="AircraftModel.FromDto"/>)
/// and the update path (<see cref="AircraftModel.UpdateFromDto"/>), the side back to null once the turn is done.
/// </summary>
public class AircraftModelTurnPreviewTests
{
    [Fact]
    public void FromDto_CopiesTheTurnSideAndRate()
    {
        var model = AircraftModel.FromDto(Dto(side: -1, rate: 2.5));

        Assert.Equal(-1, model.AssignedTurnSide);
        Assert.Equal(2.5, model.TurnRateDegPerSec);
    }

    [Fact]
    public void UpdateFromDto_FollowsTheTurnSideAndRate()
    {
        var model = AircraftModel.FromDto(Dto(side: null, rate: 0));

        model.UpdateFromDto(Dto(side: 1, rate: 3.0));
        Assert.Equal(1, model.AssignedTurnSide);
        Assert.Equal(3.0, model.TurnRateDegPerSec);

        model.UpdateFromDto(Dto(side: null, rate: 3.0));
        Assert.Null(model.AssignedTurnSide);
    }

    private static AircraftDto Dto(int? side, double rate) =>
        new()
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Latitude = 37.62,
            Longitude = -122.38,
            Heading = 90,
            Altitude = 5000,
            GroundSpeed = 250,
            BeaconCode = 1200,
            TransponderMode = "C",
            AssignedHeading = 180,
            Departure = "KSFO",
            Destination = "KLAX",
            FlightRules = "IFR",
            AssignedTurnSide = side,
            TurnRateDegPerSec = rate,
        };
}
