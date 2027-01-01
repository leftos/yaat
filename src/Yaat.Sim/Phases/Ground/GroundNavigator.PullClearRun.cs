using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>How a dry run of a <see cref="PullClearLeg"/> ended.</summary>
internal enum PullClearOutcome
{
    /// <summary>The aircraft turned about and came to rest at the bar, no part back inside the line.</summary>
    HoldsClear,

    /// <summary>It did not turn about on the taxiway at the far end.</summary>
    NeverTurnsAbout,

    /// <summary>It was still too fast at the far end, and turned farther on.</summary>
    TurnsPastTheSpot,

    /// <summary>A part of it came back inside the line, or none of it ever got wholly out.</summary>
    PartInsideTheLine,

    /// <summary>It did not hold at the bar in the time it has.</summary>
    NeverHolds,
}

/// <summary>A dry run of a <see cref="PullClearLeg"/>, as <see cref="GroundNavigator.FlyPullClear"/> flew it.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="TurnsRight">Which way it turned about; null when it did not.</param>
/// <param name="Track">Where it was after each physics sub-tick.</param>
internal sealed record PullClearRun(PullClearOutcome Outcome, bool? TurnsRight, IReadOnlyList<(LatLon Position, double HeadingDeg)> Track);

/// <summary>A dry run of the whole way out past a runway's exit bar and back, for the judge of where to turn about.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>The longest (s) an aircraft may take from where it starts to its hold at the bar.</summary>
    private const double PullClearRunSeconds = 240.0;

    private const double PullClearSubTickSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;

    /// <summary>Whether the reversal of a turn about on a taxiway is the arc playing.</summary>
    internal bool PlaysTurnAboutReversal => _turnAboutReversalPlaying;

    /// <summary>
    /// <paramref name="log"/>, silent on a thread inside a dry run (<see cref="InDryRun"/>): what a phase flown on a throwaway aircraft
    /// says is not for the log.
    /// </summary>
    internal static ILogger SilentInDryRuns(ILogger log) => new DryRunSilentLogger(log);

    private sealed class DryRunSilentLogger(ILogger log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => log.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => !InDryRun && log.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!InDryRun)
            {
                log.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }

    /// <summary>
    /// Which way the turn about on a taxiway being played goes; null while none is, its brake leg included.
    /// </summary>
    private bool? TurnAboutPlaysRight =>
        (_turnAboutBrake is null) && ((_pendingTurnAboutArc is not null) || _turnAboutReversalPlaying)
            ? (_pendingTurnAboutArc ?? CurrentSlowTurn)?.RightTurn
            : null;

    /// <summary>
    /// Flies <paramref name="leg"/> as the taxi would, on a throwaway aircraft and a route of its own: out from where
    /// <paramref name="input"/> starts, about, and back to the hold at the bar. Nothing live is touched and nothing is logged
    /// (<see cref="InDryRun"/>). With the bar's hold cleared the aircraft would cross, so the run ends where it turns about.
    /// </summary>
    /// <returns>How it ended, and the path flown.</returns>
    internal static PullClearRun FlyPullClear(PullClearInput input, PullClearLeg leg, bool isCleared)
    {
        _dryRunDepth++;
        try
        {
            return new PullClearFlyer(input, leg, isCleared).Fly();
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>One dry run in progress (<see cref="FlyPullClear"/>).</summary>
    private sealed class PullClearFlyer
    {
        private readonly PullClearLeg _leg;
        private readonly bool _isCleared;
        private readonly AirportGroundLayout _layout;
        private readonly GroundNode _bar;
        private readonly RunwayInfo _runway;
        private readonly AircraftBody _body;
        private readonly AircraftState _aircraft;
        private readonly AircraftCategory _category;
        private readonly TaxiingPhase _taxi = new();
        private readonly List<(LatLon Position, double HeadingDeg)> _track = [];
        private bool? _turnsRight;
        private bool _wasClear;

        public PullClearFlyer(PullClearInput input, PullClearLeg leg, bool isCleared)
        {
            _leg = leg;
            _isCleared = isCleared;
            _layout = input.Layout;
            _bar = input.ArrivedOn.ToNode;
            _runway =
                PullClearLeg.RunwayLeft(input)
                ?? throw new InvalidOperationException($"no runway {input.Runway} at {_layout.AirportId} to judge the line at #{_bar.Id} by");
            _body = AircraftBody.Of(input.AircraftType);
            _category = AircraftCategorization.Categorize(input.AircraftType);
            PullClearStart start = input.Start;
            _aircraft = new AircraftState
            {
                Callsign = "PULL-CLEAR-CHECK",
                AircraftType = input.AircraftType,
                Position = start.Position,
                TrueHeading = new TrueHeading(start.HeadingTrueDeg),
                TrueTrack = new TrueHeading(start.HeadingTrueDeg),
                IndicatedAirspeed = start.SpeedKts,
                IsOnGround = true,
            };
            _aircraft.Ground.Layout = _layout;
            _aircraft.Ground.CommandedTaxiSpeedKts = start.CommandedTaxiSpeedKts;
            _aircraft.Ground.IsExpeditingTaxi = start.IsExpediting;
            TaxiRoute route = leg.ScratchRoute(input, isCleared);
            _aircraft.Ground.AssignedTaxiRoute = route;
            GroundCommandHandler.RecomputeHoldShortPositions(_aircraft, _layout, route, ActiveRunways.Empty);
            _aircraft.Phases = new PhaseList();
            _aircraft.Phases.Add(_taxi);
        }

        public PullClearRun Fly()
        {
            _aircraft.Phases!.Start(ContextOf(0.0));
            PhaseContext ctx = ContextOf(PullClearSubTickSeconds);
            for (double seconds = 0.0; seconds < PullClearRunSeconds; seconds += PullClearSubTickSeconds)
            {
                if (EndsAfterSubTick(ctx) is { } outcome)
                {
                    return new PullClearRun(outcome, _turnsRight, _track);
                }
            }

            return new PullClearRun(PullClearOutcome.NeverHolds, _turnsRight, _track);
        }

        private PhaseContext ContextOf(double deltaSeconds) =>
            new()
            {
                Aircraft = _aircraft,
                Targets = _aircraft.Targets,
                Category = _category,
                DeltaSeconds = deltaSeconds,
                GroundLayout = _layout,
                ActiveRunways = ActiveRunways.Empty,
                Logger = NullLogger.Instance,
            };

        /// <summary>
        /// Flies one sub-tick in the engine's order, the phase and then the physics; how the run ended with it, null while it goes on.
        /// </summary>
        private PullClearOutcome? EndsAfterSubTick(PhaseContext ctx)
        {
            LatLon before = _aircraft.Position;
            _taxi.ElapsedSeconds += ctx.DeltaSeconds;
            bool isDone = _taxi.OnTick(ctx);
            if (EndsAsItTurns(before) is { } turned)
            {
                return turned;
            }

            if (!isDone)
            {
                FlightPhysics.Update(_aircraft, ctx.DeltaSeconds);
            }

            _track.Add((_aircraft.Position, _aircraft.TrueHeading.Degrees));
            if (IsBackInside())
            {
                return PullClearOutcome.PartInsideTheLine;
            }

            return isDone ? OutcomeAtTheEnd() : null;
        }

        /// <summary>
        /// How the run ended as the turn about started from <paramref name="from"/>, or was refused; null while the aircraft flies on.
        /// </summary>
        private PullClearOutcome? EndsAsItTurns(LatLon from)
        {
            if (_taxi.Navigator.HoldsUnableToTurnAbout)
            {
                return PullClearOutcome.NeverTurnsAbout;
            }

            if ((_turnsRight is not null) || (_taxi.Navigator.TurnAboutPlaysRight is not { } right))
            {
                return null;
            }

            _turnsRight = right;
            if (PastTheSpotFt(from) > PullClearLeg.RollPastFt)
            {
                return PullClearOutcome.TurnsPastTheSpot;
            }

            return _isCleared ? PullClearOutcome.HoldsClear : null;
        }

        private double PastTheSpotFt(LatLon position)
        {
            var outward = new TrueHeading(_leg.Out[^1].Edge.ArrivalBearing);
            return GeoMath.AlongTrackDistanceNm(position, _leg.ClearPoint.Position, outward) * GeoMath.FeetPerNm;
        }

        /// <summary>Whether a part of the aircraft is inside the line now, after all of it was out.</summary>
        private bool IsBackInside()
        {
            bool isClear = true;
            foreach (AircraftBodyPart part in AircraftBody.AllParts)
            {
                LatLon point = _body.PointOf(part, _aircraft.Position, _aircraft.TrueHeading.Degrees);
                isClear &= RunwayHoldBars.DepthPastMarkingFt(_layout, _runway, _bar, point, _aircraft.Position) <= 0.0;
            }

            bool isBack = _wasClear && !isClear;
            _wasClear |= isClear;
            return isBack;
        }

        /// <summary>How the run ended when the taxi did: at rest at the bar only when its hold is what comes next.</summary>
        private PullClearOutcome OutcomeAtTheEnd()
        {
            if (_turnsRight is null)
            {
                return PullClearOutcome.NeverTurnsAbout;
            }

            PhaseList phases = _aircraft.Phases!;
            Phase? next = phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1);
            return ((next is HoldingShortPhase hold) && (hold.HoldShort.NodeId == _bar.Id) && _wasClear && HasComeAbout())
                ? PullClearOutcome.HoldsClear
                : PullClearOutcome.NeverHolds;
        }

        /// <summary>
        /// Whether the turn about was flown to its end and the aircraft faces the runway: the bar's hold can take one that is near its stop
        /// while the turn has only begun.
        /// </summary>
        private bool HasComeAbout()
        {
            double offDeg = GeoMath.AbsBearingDifference(_aircraft.TrueHeading.Degrees, _leg.Back[^1].Edge.ArrivalBearing);
            return (_taxi.Navigator.TurnAboutPlaysRight is null) && (offDeg < 90.0);
        }
    }
}
