using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>Everything a tower gate reads besides the aircraft it judges, so the same inputs always give the same result.</summary>
internal sealed record GateInputs
{
    /// <summary>The runway in use, oriented to the end being landed on and departed from.</summary>
    public required RunwayInfo Runway { get; init; }

    /// <summary>The airport's ground layout; null when it has none, and then no aircraft is judged past a holding position marking.</summary>
    public required AirportGroundLayout? Layout { get; init; }

    /// <summary>Every aircraft in the world, the judged one included.</summary>
    public required IReadOnlyList<AircraftState> Aircraft { get; init; }

    /// <summary>The airport's runways.</summary>
    public required IReadOnlyList<RunwayInfo> AirportRunways { get; init; }

    /// <summary>Scenario seconds now.</summary>
    public required double NowSeconds { get; init; }

    /// <summary>Seconds from a clearance to the pilot acting on it: readback and reaction.</summary>
    public required double LagSeconds { get; init; }

    /// <summary>
    /// The surface wind, sampled by the caller as <see cref="RunwayInUseResolver.SampleWind"/> does; null for still air. Only its
    /// steady speed is read, never the gust.
    /// </summary>
    public required SurfaceWind? Wind { get; init; }

    /// <summary>
    /// The departure clearance the caller is about to give the judged departure; null to read what the aircraft holds. It says
    /// nothing of any other aircraft.
    /// </summary>
    public IntendedDeparture? Intended { get; init; }

    /// <summary>
    /// The aircraft whose crossing claims the runway in use, sorted ordinal, each once: approved to cross it, or cleared across and not
    /// there yet. The caller asks <see cref="Rules.RunwayClaims.Of"/>, after every approval of this tick is given; the gate reads no
    /// approvals itself.
    /// </summary>
    public IReadOnlyList<string> CrossingClaimants { get; init; } = [];
}
