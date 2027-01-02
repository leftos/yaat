using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Tests;

/// <summary>
/// The bars ahead, the route's end and the stored departure clearance reach the model from the hub's JSON, and an update without
/// them clears them.
/// </summary>
public class AircraftModelRouteMarksTests
{
    private const string Members =
        "\"taxiHoldShorts\":["
        + "{\"nodeId\":1095,\"target\":\"E\",\"reason\":\"ExplicitHoldShort\",\"cleared\":false,\"holdsAt\":{\"lat\":37.5,\"lon\":-122.25}},"
        + "{\"nodeId\":188,\"target\":\"28R/10L\",\"reason\":\"RunwayCrossing\",\"cleared\":true,\"holdsAt\":null}],"
        + "\"taxiRouteEndNodeId\":184,\"departureClearanceStored\":\"LineUpAndWait\"";

    private static readonly TaxiHoldShortDto[] Rows =
    [
        new(1095, "E", "ExplicitHoldShort", false, new LatLon(37.5, -122.25)),
        new(188, "28R/10L", "RunwayCrossing", true, null),
    ];

    private static AircraftDto Dto(string members)
    {
        JsonSerializerOptions options = new JsonHubProtocolOptions().PayloadSerializerOptions;
        ServerConnection.UseHubJsonContexts(options);
        return JsonSerializer.Deserialize<AircraftDto>($"{{\"callsign\":\"N738SP\"{(members.Length == 0 ? "" : ",")}{members}}}", options)!;
    }

    [Fact]
    public void TheFields_LandOnCreateAndUpdate_AndAnUpdateWithoutThemClearsThem()
    {
        var model = AircraftModel.FromDto(Dto(Members));
        Assert.Equal(Rows, model.TaxiHoldShorts!);
        Assert.Equal("LineUpAndWait", model.DepartureClearanceStored);
        Assert.Equal(184, model.TaxiRouteEndNodeId);

        model.UpdateFromDto(Dto(""));
        Assert.Null(model.TaxiHoldShorts);
        Assert.Null(model.DepartureClearanceStored);
        Assert.Null(model.TaxiRouteEndNodeId);

        model.UpdateFromDto(Dto(Members));
        Assert.Equal(Rows, model.TaxiHoldShorts!);
        Assert.Equal("LineUpAndWait", model.DepartureClearanceStored);
        Assert.Equal(184, model.TaxiRouteEndNodeId);
    }
}
