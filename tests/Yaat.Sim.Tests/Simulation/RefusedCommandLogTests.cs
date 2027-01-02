using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A command refused or dropped with no result to carry the refusal is logged as one warning, with the callsign and the exact text
/// the terminal shows; a dry run of it logs nothing. The aircraft flies KOAK to KSAC on V6, 2 nm short of OAK.
/// </summary>
public class RefusedCommandLogTests
{
    private const string Callsign = "SWA100";

    public RefusedCommandLogTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("HO 2B")]
    [InlineData("WAIT 2 HO 2B")]
    public void RefusedTrackPreset_IsOneWarning(string preset)
    {
        var flight = new Flight();

        flight.Preset(preset);
        flight.Tick(4);

        flight.AssertOneWarning("TrackPresetRefused");
    }

    [Fact]
    public void RefusedTriggeredTrackBlock_IsOneWarning_WithWhatItDiscarded()
    {
        var flight = Flight.OnRoute();
        flight.Preset("AT FESIK HO 2B; FH 270");

        flight.TickUntilWarned();

        flight.AssertOneWarning("TriggeredTrackBlockRefused");
        Assert.Contains("rest of transmission discarded", flight.Terminal[0].Message);
        Assert.Equal(["SWA100 is not tracked"], flight.Log.Reasons);
    }

    [Fact]
    public void RefusedStripCommand_IsOneWarning()
    {
        var flight = new Flight();

        flight.Preset("ANNOTATE 10 X");
        flight.Tick(2);

        flight.AssertOneWarning("StripCommandRefused");
    }

    [Fact]
    public void DroppedQueuedBlock_IsOneWarning()
    {
        var flight = Flight.OnRoute();
        flight.Send("AT FESIK DCT &nav9; FH 270");

        flight.TickUntilWarned();

        flight.AssertOneWarning("CommandPartDropped");
        flight.AssertReasonClosesTheWarning();
    }

    [Fact]
    public void PartDroppedOnDispatch_IsOneWarning()
    {
        var flight = Flight.OnRoute();
        flight.Send("FH 270");

        flight.Send("SQ 1234; DCT &nav2");
        flight.Tick(1);

        flight.AssertOneWarning("CommandPartDropped");
        flight.AssertReasonClosesTheWarning();
        Assert.Equal(1234u, flight.Aircraft.Transponder.Code);
    }

    [Fact]
    public void PartDroppedFromADeferral_IsOneWarning()
    {
        var flight = Flight.OnRoute();
        flight.Send("FH 270");
        flight.Send("WAIT 5 DCT &nav2; CM 100");

        flight.Tick(6);

        flight.AssertOneWarning("CommandPartDropped");
        Assert.Equal(10000, flight.Aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// A command given while another waits out its reaction delay is judged on a clone that runs the waiting one first. By then OAK
    /// is behind the aircraft, so the eighth fix is gone and the clone drops the part; only the real dispatch says so.
    /// </summary>
    [Fact]
    public void DryRunOfADroppedPart_LogsNothing()
    {
        var flight = Flight.OnRoute();
        flight.Engine.Scenario!.CommandRunDelayMinSeconds = 90;
        flight.Engine.Scenario.CommandRunDelayMaxSeconds = 90;
        flight.Send("SQ 1234; DCT &nav8");
        flight.Tick(60);
        Assert.Equal(7, FlownRouteFixes.NamesOf(flight.Aircraft.Targets).Count);

        flight.Send("CM 100");

        Assert.Empty(flight.Log.Warnings);

        flight.Tick(31);
        flight.AssertOneWarning("CommandPartDropped");
    }

    /// <summary>One aircraft in its own engine, with what the terminal and the log say of it.</summary>
    private sealed class Flight
    {
        public Flight()
        {
            SimLog.InitializeForTest(LoggerFactory.Create(builder => builder.AddProvider(Log)));
            Engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
            {
                Scenario = new SimScenarioState
                {
                    ScenarioId = "t",
                    ScenarioName = "t",
                    RngSeed = 42,
                    OriginalScenarioJson = "{}",
                    PrimaryAirportId = "OAK",
                },
            };
            Engine.World.ReactionDelayRng = new SerializableRandom(42);
            (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("OAK")!.Value;
            Aircraft = new AircraftState
            {
                Callsign = Callsign,
                AircraftType = "B738",
                Position = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(225), 2),
                TrueHeading = new TrueHeading(45),
                TrueTrack = new TrueHeading(45),
                Altitude = 8500,
                IndicatedAirspeed = 250,
                FlightPlan = new AircraftFlightPlan
                {
                    HasFlightPlan = true,
                    FlightRules = "IFR",
                    Departure = "KOAK",
                    Destination = "KSAC",
                    Route = "OAK V6 SAC",
                },
            };
            Engine.World.AddAircraft(Aircraft);
            Engine.WarningEmitted += (callsign, warning) => Terminal.Add((callsign, warning));
            Engine.TerminalEntryEmitted += entry =>
            {
                if (entry.Kind == "Warning")
                {
                    Terminal.Add((entry.Callsign, entry.Message));
                }
            };
        }

        public SimulationEngine Engine { get; }
        public AircraftState Aircraft { get; }
        public WarningValues Log { get; } = new();
        public List<(string Callsign, string Message)> Terminal { get; } = [];

        /// <summary>A flight on its filed route, all eight fixes of it ahead.</summary>
        public static Flight OnRoute()
        {
            var flight = new Flight();
            flight.Send("DCT OAK");
            Assert.Equal(8, FlownRouteFixes.NamesOf(flight.Aircraft.Targets).Count);
            return flight;
        }

        public void Send(string command)
        {
            CommandResult result = Engine.SendCommand(Callsign, command);
            Assert.True(result.Success, $"{command}: {result.Message}");
        }

        public void Preset(string command) =>
            Engine.DispatchPresetCommands(
                new LoadedAircraft { State = Aircraft, PresetCommands = [new PresetCommand { Command = command, TimeOffset = 0 }] }
            );

        public void Tick(int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                Engine.TickOneSecond();
            }
        }

        public void TickUntilWarned()
        {
            for (int i = 0; (i < 900) && (Terminal.Count == 0); i++)
            {
                Engine.TickOneSecond();
            }
        }

        /// <summary>The logged reason is the refusal alone, which the terminal line ends with in brackets.</summary>
        public void AssertReasonClosesTheWarning()
        {
            string? reason = Assert.Single(Log.Reasons);
            Assert.False(string.IsNullOrEmpty(reason), "no reason logged");
            Assert.EndsWith($" ({reason})", Terminal[0].Message);
        }

        public void AssertOneWarning(string eventName)
        {
            (string callsign, string message) = Assert.Single(Terminal);
            Assert.Equal(Callsign, callsign);
            Assert.Equal([(eventName, callsign, message)], Log.Warnings);
        }
    }

    /// <summary>Keeps the event name, callsign and message of each line about an aircraft logged at warning or above.</summary>
    private sealed class WarningValues : ILoggerProvider, ILogger
    {
        public List<(string? Event, string Callsign, string Message)> Warnings { get; } = [];

        /// <summary>The Reason value of each of the lines; null for a line with none.</summary>
        public List<string?> Reasons { get; } = [];

        ILogger ILoggerProvider.CreateLogger(string categoryName) => this;

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var values = (state as IEnumerable<KeyValuePair<string, object?>> ?? []).ToDictionary(pair => pair.Key, pair => pair.Value?.ToString());
            if (values.GetValueOrDefault("Callsign") is not { } callsign)
            {
                // The load of a ground map warns of the map, in whichever test comes first.
                return;
            }

            lock (Warnings)
            {
                Warnings.Add((eventId.Name, callsign, values.GetValueOrDefault("Message") ?? formatter(state, exception)));
                Reasons.Add(values.GetValueOrDefault("Reason"));
            }
        }

        public void Dispose() { }
    }
}
