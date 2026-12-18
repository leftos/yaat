using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Where a dry run of the navigator's first turn starts: the aircraft's pose, its type and the airport.</summary>
/// <param name="Position">Where the aircraft stands.</param>
/// <param name="HeadingTrueDeg">Its nose heading, degrees true.</param>
/// <param name="AircraftType">Its ICAO type.</param>
/// <param name="Category">Its performance category.</param>
/// <param name="Layout">The airport's ground layout.</param>
internal readonly record struct FirstTurnStart(
    LatLon Position,
    double HeadingTrueDeg,
    string AircraftType,
    AircraftCategory Category,
    AirportGroundLayout Layout
);

/// <summary>The first turn the navigator lays for a route from rest, as <see cref="GroundNavigator.FirstTurnFrom"/> reads it.</summary>
/// <param name="Brake">The brake leg before a turn about, or null.</param>
/// <param name="Turn">The slow turn it plays first, or null when it lays none.</param>
/// <param name="PendingReversal">The reversal arc held while a taxiway turn about's jog plays, or null.</param>
/// <param name="HeldUnable">Whether it holds for want of room to turn about.</param>
internal sealed record FlownFirstTurn(
    GroundNavigator.TurnAboutBrakeLeg? Brake,
    PathPrimitiveSlowTurn? Turn,
    PathPrimitiveSlowTurn? PendingReversal,
    bool HeldUnable
);

/// <summary>A dry run of the navigator's own segment set-up, for judges that must see the turn it will fly.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>Whether the navigator holds the aircraft for want of room to turn about (<see cref="_turnAboutHold"/>).</summary>
    internal bool HoldsUnableToTurnAbout => _turnAboutHold is not null;

    /// <summary>How many dry runs (<see cref="FirstTurnFrom"/>) this thread is inside.</summary>
    [ThreadStatic]
    private static int _dryRunDepth;

    /// <summary>
    /// Whether this thread is inside a dry run: the navigator then logs nothing, and the turn-about fit spends no
    /// once-per-type warning (<see cref="TurnAboutFit"/>).
    /// </summary>
    internal static bool InDryRun => _dryRunDepth > 0;

    /// <summary>
    /// The first turn a navigator lays for <paramref name="route"/> from an aircraft at rest at <paramref name="start"/>: a throwaway
    /// aircraft, context and navigator run <see cref="SetupSegment"/> on the route's current segment, so no shared state is
    /// touched and the route's segment index does not move. The thread is in a dry run meanwhile (<see cref="InDryRun"/>), so
    /// nothing is logged under the throwaway callsign and no once-per-type warning is spent; it leaves the dry run however
    /// the set-up ends.
    /// </summary>
    /// <param name="route">The route the aircraft would taxi.</param>
    /// <param name="start">Where it starts.</param>
    /// <returns>The pieces the set-up laid.</returns>
    internal static FlownFirstTurn FirstTurnFrom(TaxiRoute route, FirstTurnStart start)
    {
        _dryRunDepth++;
        try
        {
            return DryRunSetup(route, start);
        }
        finally
        {
            _dryRunDepth--;
        }
    }

    /// <summary>The set-up <see cref="FirstTurnFrom"/> runs inside its dry run.</summary>
    private static FlownFirstTurn DryRunSetup(TaxiRoute route, FirstTurnStart start)
    {
        var aircraft = new AircraftState
        {
            Callsign = "TAXIOUT-CHECK",
            AircraftType = start.AircraftType,
            Position = start.Position,
            TrueHeading = new TrueHeading(start.HeadingTrueDeg),
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };
        var ctx = new PhaseContext
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = start.Category,
            DeltaSeconds = 0,
            GroundLayout = start.Layout,
            ActiveRunways = ActiveRunways.Empty,
            Logger = NullLogger.Instance,
        };
        var navigator = new GroundNavigator();
        navigator.SetupSegment(route, ctx, _ => false);
        return new FlownFirstTurn(
            navigator.TurnAboutBrake,
            navigator.CurrentSlowTurn,
            navigator.PendingTurnAboutArc,
            navigator.HoldsUnableToTurnAbout
        );
    }
}
