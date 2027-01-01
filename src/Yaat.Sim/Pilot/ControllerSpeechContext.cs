using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Pilot;

/// <summary>
/// What <see cref="ControllerSpeech"/> needs to know beyond the command: whom it is said to, who says it, and the parts of the
/// situation the command's text leaves out.
/// </summary>
public sealed record ControllerSpeechContext
{
    /// <summary>The aircraft the command is for.</summary>
    public required AircraftState Aircraft { get; init; }

    /// <summary>The radio name of the position that says it ("Oakland Ground").</summary>
    public required string RadioName { get; init; }

    /// <summary>
    /// Whether this is the position's first transmission to the aircraft: it then names itself (7110.65 2-4-8).
    /// </summary>
    public required bool FirstTransmission { get; init; }

    /// <summary>
    /// Whether a U.S. registration is said as its last three characters (7110.65 2-4-9): not on the first transmission, and not
    /// beside an aircraft with a similar callsign, which the caller judges. An airline callsign has no shorter form.
    /// </summary>
    public required bool ShortenRegistration { get; init; }

    /// <summary>The route a <c>TAXI</c> resolved to; null for any other command.</summary>
    public required ControllerTaxiRoute? TaxiRoute { get; init; }

    /// <summary>The traffic a <c>TAXI</c> waits for; null for a taxi that waits for none, and for any other command.</summary>
    public required TaxiCondition? TaxiCondition { get; init; }

    /// <summary>The taxiway a <c>CROSS</c> crosses the runway at; null when it is not known, and then it is not said.</summary>
    public required string? CrossingTaxiway { get; init; }

    /// <summary>
    /// The ends of the runways a <c>CROSS</c> also says to cross, in the route's order and each once: those after the one crossed
    /// that the aircraft is already cleared over, before the next it holds short of. Empty when there is none.
    /// </summary>
    public required IReadOnlyList<string> CrossingClearedRunways { get; init; }

    /// <summary>
    /// The end of the next runway on its route the aircraft has no clearance to cross, which a <c>CROSS</c> tells it to hold short of
    /// ("28L"); null when there is none.
    /// </summary>
    public required string? CrossingHoldShortRunway { get; init; }

    /// <summary>
    /// What a <c>RES</c> leads to: the runways the aircraft is already cleared over after the hold it releases, and the next hold short.
    /// Empty when nothing is ahead, and for any other command.
    /// </summary>
    public required RunwaysOnTheWay AfterTheRelease { get; init; }

    /// <summary>The position a <c>CT</c> sends the aircraft to; null for any other command.</summary>
    public required ControllerContactTarget? ContactTarget { get; init; }

    /// <summary>Whether the stand a <c>PUSH</c> leaves is flagged for a pushback at the crew's discretion.</summary>
    public required bool PushAtYourDiscretion { get; init; }

    /// <summary>
    /// A <c>STBY</c> reason in written and spoken words, made with the command's own text; null when there is none, and then the
    /// command's text is said as it is.
    /// </summary>
    public required PilotSpeechText? StandbyReason { get; init; }
}

/// <summary>The route a <c>TAXI</c> resolved to, as the aircraft will drive it.</summary>
/// <param name="Route">
/// The route with its runway crossings settled (<see cref="GroundCommandHandler.SettleRunwayCrossings"/>): each bar the dispatch clears
/// at install is cleared on it.
/// </param>
/// <param name="UnsaidBars">The bars the words leave out (<see cref="GroundCommandHandler.TaxiCrossings.UnsaidBars"/>).</param>
/// <param name="UnnamedEnd">What picks the end of a runway on the route that the clearance does not name.</param>
public sealed record ControllerTaxiRoute(
    TaxiRoute Route,
    IReadOnlyCollection<HoldShortPoint> UnsaidBars,
    PhraseologyVerbalizer.RunwayEndChooser UnnamedEnd
);

/// <summary>The position a <c>CT</c> sends an aircraft to.</summary>
/// <param name="Callsign">The position's callsign ("OAK_TWR").</param>
/// <param name="RadioName">Its radio name ("Oakland Tower").</param>
/// <param name="FrequencyMhz">Its frequency.</param>
/// <param name="SameFacility">Whether it belongs to the facility of the position that speaks: its location is then not said.</param>
public sealed record ControllerContactTarget(string Callsign, string RadioName, double FrequencyMhz, bool SameFacility);
