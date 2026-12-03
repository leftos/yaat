using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Where the destination runway came from decides whether ending a STAR drops it: a heading or a direct to ends the
/// STAR but keeps the runway an approach named (the LXJ345 case, EAPP VIS29R then FH), while the runway the STAR's own
/// transition set ends with the STAR.
/// </summary>
public class DestinationRunwaySourceTests
{
    public DestinationRunwaySourceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState MakeArrival(string destination) =>
        new()
        {
            Callsign = "N123",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(280),
            Altitude = 5000,
            Position = new LatLon(37.75, -122.35),
            FlightPlan = new AircraftFlightPlan { Destination = destination },
        };

    private static CommandResult Dispatch(ParsedCommand command, AircraftState aircraft) =>
        CommandDispatcher.Dispatch(command, aircraft, TestDispatch.Context(new Random(1)));

    [Fact]
    public void EappVisual_ThenHeading_KeepsTheApproachRunway()
    {
        AircraftState aircraft = MakeArrival("FAT");
        Assert.True(Dispatch(new ExpectApproachCommand("VIS29R", null), aircraft).Success);

        CommandResult heading = Dispatch(new FlyHeadingCommand(new MagneticHeading(260)), aircraft);

        Assert.True(heading.Success);
        Assert.Equal("29R", aircraft.Procedure.DestinationRunway);
    }

    [Fact]
    public void StarRunwayAtSpawn_ThenHeading_ClearsTheRunway()
    {
        AircraftState aircraft = SpawnOnAltta9Runway29R();
        Assert.Equal("29R", aircraft.Procedure.DestinationRunway);

        Dispatch(new FlyHeadingCommand(new MagneticHeading(260)), aircraft);

        Assert.Null(aircraft.Procedure.ActiveStarId);
        Assert.Null(aircraft.Procedure.DestinationRunway);
    }

    [Fact]
    public void JarrRunway_ThenHeading_ClearsTheRunway()
    {
        AircraftState aircraft = MakeArrival("KFAT");
        Assert.True(Dispatch(new JoinStarCommand("ALTTA9", null, "29R"), aircraft).Success);
        Assert.Equal("29R", aircraft.Procedure.DestinationRunway);

        CommandResult heading = Dispatch(new FlyHeadingCommand(new MagneticHeading(260)), aircraft);

        Assert.True(heading.Success);
        Assert.Null(aircraft.Procedure.DestinationRunway);
    }

    [Fact]
    public void StarRunwayOverwrittenByEapp_ThenHeading_KeepsTheApproachRunway()
    {
        AircraftState aircraft = SpawnOnAltta9Runway29R();
        Assert.True(Dispatch(new ExpectApproachCommand("VIS11L", null), aircraft).Success);
        Assert.Equal("11L", aircraft.Procedure.DestinationRunway);

        CommandResult heading = Dispatch(new FlyHeadingCommand(new MagneticHeading(260)), aircraft);

        Assert.True(heading.Success);
        Assert.Null(aircraft.Procedure.ActiveStarId);
        Assert.Equal("11L", aircraft.Procedure.DestinationRunway);
    }

    [Fact]
    public void EappVisual_ThenDirectTo_KeepsTheApproachRunway()
    {
        AircraftState aircraft = MakeArrival("FAT");
        Assert.True(Dispatch(new ExpectApproachCommand("VIS29R", null), aircraft).Success);

        var direct = new DirectToCommand([new ResolvedFix("SUNOL", 37.5, -121.8)], [], 1);
        CommandResult result = Dispatch(direct, aircraft);

        Assert.True(result.Success);
        Assert.Equal("29R", aircraft.Procedure.DestinationRunway);
    }

    /// <summary>
    /// A refused JARR must not leave its runway-transition argument behind as the aircraft's landing runway. The
    /// dispatcher's dry run refuses a lone JARR on a clone before the handler touches this aircraft, so the handler is
    /// called directly: its own write has to come back off when the STAR cannot be resolved.
    /// </summary>
    [Fact]
    public void RejectedJarr_ThenHeading_KeepsTheApproachRunway()
    {
        AircraftState aircraft = MakeArrival("FAT");
        Assert.True(Dispatch(new ExpectApproachCommand("VIS29R", null), aircraft).Success);

        CommandResult jarr = NavigationCommandHandler.DispatchJarr(new JoinStarCommand("BOGUS", null, "29R"), aircraft);
        Assert.False(jarr.Success);

        CommandResult heading = Dispatch(new FlyHeadingCommand(new MagneticHeading(260)), aircraft);

        Assert.True(heading.Success);
        Assert.Equal("29R", aircraft.Procedure.DestinationRunway);
    }

    /// <summary>Spawns an IFR arrival established on ALTTA9 with its 29R runway transition, as a scenario's OnStar spawn does.</summary>
    private static AircraftState SpawnOnAltta9Runway29R()
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        CifpStarProcedure? star = navDb.GetStar("KFAT", "ALTTA9");
        Assert.NotNull(star);
        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets([.. star!.CommonLegs]);
        Assert.NotEmpty(targets);
        Assert.NotNull(navDb.GetFixPosition(targets[0].Name));

        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Heavy,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.OnStar,
            StarEntryFix = targets[0].Name,
            StarId = "ALTTA9",
            StarRunway = "29R",
            DescendVia = false,
            StarAltitude = null,
            DestinationAirportId = "KFAT",
        };

        (AircraftState? state, string? error) = AircraftGenerator.Generate(
            request,
            "KFAT",
            [],
            groundLayout: null,
            new Random(1),
            new BeaconCodePool()
        );

        Assert.Null(error);
        Assert.NotNull(state);
        return state!;
    }
}
