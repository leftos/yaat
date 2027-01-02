using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.TestHelpers;

/// <summary>
/// A C172 from stand GA7 on the real KOAK layout, taxied by the simulation and read as the server sends it. <see cref="Taxi"/> has it
/// hold short of E on C, cross 28R on B and end at 28L's bar.
/// </summary>
internal sealed class OakMarkedTaxi
{
    public const string Callsign = "N798MK";
    public const string Taxi = "TAXI D C B HS E RWY 28L";

    private static readonly Lazy<AirportGroundLayout> Oak = new(() =>
        GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(Path.Combine("TestData", "oak.geojson")),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        )
    );

    private readonly SimulationEngine _engine;
    private readonly AircraftState _aircraft;

    public OakMarkedTaxi(params string[] commands)
    {
        TestVnasData.EnsureInitialized();
        GroundNode stand = Assert.IsType<GroundNode>(Layout.FindParkingByName("GA7"));
        _aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            Position = stand.Position,
            TrueHeading = stand.TrueHeading ?? new TrueHeading(135),
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "SAC" },
            Phases = new PhaseList(),
        };
        _aircraft.Phases.Add(new HoldingInPositionPhase());
        _aircraft.Phases.Start(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = _aircraft,
                Targets = _aircraft.Targets,
                Category = AircraftCategorization.Categorize(_aircraft.AircraftType),
                DeltaSeconds = 0,
                GroundLayout = Layout,
                Logger = NullLogger.Instance,
            }
        );
        _aircraft.Ground.Layout = Layout;
        _engine = new SimulationEngine(new SingleLayoutGroundData(Layout), PushPlanStore.CreateShipped());
        _engine.World.AddAircraft(_aircraft);
        _engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-route-marks",
            ScenarioName = "Route marks",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = Layout.AirportId,
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };
        foreach (string command in commands)
        {
            Send(command);
        }
    }

    public static AirportGroundLayout Layout => Oak.Value;

    public void Send(string command)
    {
        CommandResult result = _engine.SendCommand(Callsign, command);
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    public void TickUntilHoldingShortOf(string target)
    {
        for (int t = 0; t < 900; t++)
        {
            _engine.TickOneSecond();
            if (_aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.TargetName: { } held } && held.Contains(target))
            {
                return;
            }
        }

        Assert.Fail($"never held short of {target}");
    }

    /// <summary>The model the server's fields make of the aircraft now.</summary>
    public AircraftModel Sent()
    {
        TaxiRoute flown = Assert.IsType<TaxiRoute>(_aircraft.ActiveOrStoredTaxiRoute);
        return new AircraftModel
        {
            Callsign = Callsign,
            AircraftType = _aircraft.AircraftType,
            Position = _aircraft.Position,
            Heading = _aircraft.TrueHeading,
            CurrentTaxiway = _aircraft.Ground.CurrentTaxiway ?? "",
            CurrentPhase = _aircraft.Phases?.CurrentPhase?.Name ?? "",
            AssignedRunway = _aircraft.Phases?.AssignedRunway?.Designator ?? "",
            TaxiRoute = flown.FormatTaxiwaySequence(),
            TaxiHoldShorts = flown.HoldShortsAhead(_aircraft),
            TaxiRouteEndNodeId = flown.EndNodeId,
            DepartureClearanceStored = _aircraft.Phases?.DepartureClearance?.Type.ToString(),
            HasActiveTaxiRoute = true,
            IsOnGround = true,
        };
    }

    /// <summary>A ground view showing the layout, which looks its aircraft up through <paramref name="aircraft"/>.</summary>
    public static GroundViewModel ViewModel(Func<AircraftModel?> aircraft) =>
        ViewModel(() => aircraft() is { } ac ? [ac] : [], () => AutoCrossRunwayMode.Off, []);

    /// <summary>
    /// A ground view showing the layout and <paramref name="aircraft"/>, in a room with the auto-cross <paramref name="mode"/> and
    /// KOAK's <paramref name="activeEnds"/>.
    /// </summary>
    public static GroundViewModel ViewModel(
        Func<IReadOnlyList<AircraftModel>> aircraft,
        Func<AutoCrossRunwayMode> mode,
        IReadOnlyList<string> activeEnds
    )
    {
        var vm = new GroundViewModel(
            new ServerConnection(),
            sendCommand: (_, _, _) => Task.CompletedTask,
            onSelectionChanged: null,
            preferences: null
        )
        {
            RoomActiveRunways = () => new Dictionary<string, IReadOnlyList<string>> { ["OAK"] = activeEnds },
            SessionAutoCrossRunwayMode = mode,
        };
        vm.SetDomainLayoutForTesting(Layout);
        vm.SetAircraftLookup(callsign => aircraft().FirstOrDefault(ac => ac.Callsign == callsign));
        vm.SetAircraftProvider(aircraft);
        return vm;
    }
}
