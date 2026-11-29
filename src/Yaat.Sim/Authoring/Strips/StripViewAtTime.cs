using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>Where an aircraft's full strip is at a view time.</summary>
public enum StripViewLocation
{
    /// <summary>The session gives the aircraft no strip.</summary>
    None,

    /// <summary>In the departure or arrival printer.</summary>
    Printer,

    /// <summary>In a bay's rack.</summary>
    Bay,

    /// <summary>Not printed yet: the approach student's strip appears at the takeoff roll.</summary>
    Pending,

    /// <summary>Removed by a STRIPD step.</summary>
    Deleted,
}

/// <summary>An aircraft's full strip as its owned steps leave it at a view time.</summary>
/// <param name="Location">Where the strip is.</param>
/// <param name="FacilityId">The bay's facility, for a strip in a bay.</param>
/// <param name="BayName">The bay's name, for a strip in or pending into a bay.</param>
/// <param name="Rack">The 1-based rack, for a strip in a bay.</param>
/// <param name="Slot">The 1-based slot a move named, or null.</param>
/// <param name="IsOffset">True when the strip is offset.</param>
/// <param name="Boxes">The annotation boxes' text by canonical box (<see cref="StripBox.Canonical"/>), a '?' shown as a check mark.</param>
/// <param name="Description">Where the strip is, as the editor says it: "In OAK / Ground 1, rack 1", "Strip deleted", ….</param>
public sealed record StripView(
    StripViewLocation Location,
    string? FacilityId,
    string? BayName,
    int? Rack,
    int? Slot,
    bool IsOffset,
    IReadOnlyDictionary<string, string> Boxes,
    string Description
)
{
    /// <summary>The box's text; empty when the box is blank.</summary>
    /// <param name="box">The box.</param>
    /// <returns>The text.</returns>
    public string BoxText(StripBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        return Boxes.TryGetValue(box.Canonical, out string? text) ? text : "";
    }
}

/// <summary>Where an aircraft's full strip starts: its spawn target, and when a DA preset prints it.</summary>
/// <param name="Spawn">Where the strip starts (<see cref="StripSpawnDefault"/>).</param>
/// <param name="DaPrintSeconds">
/// When the aircraft's DA preset fires (<see cref="StripPrintSource.FindDaPreset"/>), or null: a planless aircraft has no
/// strip until then, and from then its strip is in the departure printer, where the engine prints it after the amendment.
/// </param>
public sealed record StripStart(StripSpawnTarget Spawn, int? DaPrintSeconds);

/// <summary>
/// The strip editor's view at a time, a pure fold: an aircraft's owned strip steps, and its external steps that target its
/// strip at a certain time (<see cref="Applied"/>), at or before the time, in time order
/// (ties as the engine fires them: a second's presets by its preset rank, then the WAIT payloads), over where the strip
/// starts (<see cref="StripSpawnDefault"/>).
/// A step applies as its handler would: a move or a delete needs a strip in a printer or a bay, and a move a destination
/// the student position can target with a rack the bay has (<see cref="StripPreconditions.ResolveMoveDestination"/>, the
/// precondition <see cref="StripChecks"/> judges the same move by), so a refused move leaves the strip where it was; an
/// annotation or an offset needs a strip in a bay; a delete ends the strip, so nothing after it applies; each offset
/// toggles. Half-strip steps do not touch the full strip.
/// </summary>
public static class StripViewAtTime
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripViewAtTime");

    /// <summary>The strip at a view time.</summary>
    /// <param name="owned">The aircraft's owned steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="external">The aircraft's external steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="spawn">Where the strip starts.</param>
    /// <param name="inputs">The session's strip inputs, which judge a move's destination.</param>
    /// <param name="timeSeconds">The view time, in seconds after spawn.</param>
    /// <returns>The strip as the steps leave it.</returns>
    public static StripView Fold(
        IReadOnlyList<StripStep> owned,
        IReadOnlyList<StripStep> external,
        StripSpawnTarget spawn,
        StripCheckInputs inputs,
        int timeSeconds
    ) => Fold(owned, external, new StripStart(spawn, null), inputs, timeSeconds);

    /// <summary>The strip at a view time, from where it starts and when a DA preset prints it.</summary>
    /// <param name="owned">The aircraft's owned steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="external">The aircraft's external steps (<see cref="StripPresets.Read"/>).</param>
    /// <param name="start">Where the strip starts, and the DA's print time.</param>
    /// <param name="inputs">The session's strip inputs, which judge a move's destination.</param>
    /// <param name="timeSeconds">The view time, in seconds after spawn.</param>
    /// <returns>The strip as the steps leave it.</returns>
    public static StripView Fold(
        IReadOnlyList<StripStep> owned,
        IReadOnlyList<StripStep> external,
        StripStart start,
        StripCheckInputs inputs,
        int timeSeconds
    )
    {
        ArgumentNullException.ThrowIfNull(owned);
        ArgumentNullException.ThrowIfNull(external);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(inputs);
        var state = new State(start, inputs);
        foreach (StripStep step in Applied(owned, external).Where(s => FiringTime(s) <= timeSeconds))
        {
            state.Advance(FiringTime(step));
            state.Apply(step);
        }

        state.Advance(timeSeconds);

        StripView view = state.ToView();
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Strip view at {Time}s over {Steps} steps: {Description}", timeSeconds, owned.Count + external.Count, view.Description);
        }

        return view;
    }

    /// <summary>
    /// The steps a fold or the checks' replay applies, in firing order: the owned steps, and the external steps that
    /// target this aircraft's strip at a certain time (<see cref="StripStep.AppliesHere"/> and not
    /// <see cref="StripStep.AtOrAfter"/>) at their derived time, as owned-shaped steps (no source text) so the handlers'
    /// judges can write them. Steps due in one second go as the engine fires them: the presets by the engine's preset rank
    /// (<see cref="SimulationEngine.SameSecondPresetRank"/>, by <see cref="StripStep.PresetIndex"/>), a step not yet written
    /// (no preset index) after them in its place, as <see cref="StripPresets.Write"/> writes it, then the WAIT payloads
    /// (<see cref="StripStep.FiresDeferred"/>) in the order their presets fired.
    /// </summary>
    /// <param name="owned">The owned steps.</param>
    /// <param name="external">The external steps.</param>
    /// <returns>The steps in firing order.</returns>
    internal static IEnumerable<StripStep> Applied(IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) =>
        InFiringOrder(owned.Concat(external.Where(s => s.AppliesHere && (!s.AtOrAfter)).Select(s => s with { SourceText = null })))
            .Select(e => e.Step);

    /// <summary>
    /// The place in <paramref name="steps"/> of the matching step the engine fires last, by the order
    /// <see cref="Applied"/> folds in: the step a fold shows, so the one the editor rewrites.
    /// </summary>
    /// <param name="steps">The steps, as <see cref="StripPresets.Read"/> gives them.</param>
    /// <param name="match">Which steps count.</param>
    /// <returns>The place, or -1 when no step matches.</returns>
    public static int FiresLast(IReadOnlyList<StripStep> steps, Predicate<StripStep> match)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(match);
        return InFiringOrder(steps).Where(e => match(e.Step)).Select(e => e.Place).DefaultIfEmpty(-1).Last();
    }

    /// <summary>The steps in the order the engine fires them, the order <see cref="Applied"/> folds in.</summary>
    /// <param name="steps">The steps, as <see cref="StripPresets.Read"/> gives them.</param>
    /// <returns>The steps in firing order.</returns>
    public static IEnumerable<StripStep> FiringOrder(IReadOnlyList<StripStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return InFiringOrder(steps).Select(e => e.Step);
    }

    // The steps in the engine's firing order, each with its place in the given sequence: by firing time, a second's
    // presets before its WAIT payloads, those by their presets' offsets, then the steps read from a preset by the engine's
    // preset rank (by the preset's list place) and after them the steps not yet written in their place, as Write's
    // BuildBlock writes them.
    private static IEnumerable<(StripStep Step, int Place)> InFiringOrder(IEnumerable<StripStep> steps) =>
        steps
            .Select((step, place) => (Step: step, Place: place))
            .OrderBy(e => FiringTime(e.Step))
            .ThenBy(e => e.Step.FiresDeferred)
            .ThenBy(e => e.Step.TimeOffsetSeconds)
            .ThenBy(e => e.Step.PresetIndex is null)
            .ThenBy(e => (e.Step.PresetIndex is { } preset) ? SimulationEngine.SameSecondPresetRank(e.Step.TimeOffsetSeconds, preset) : e.Place);

    /// <summary>When a step fires: an external step's derived time, an owned step's time offset.</summary>
    /// <param name="step">The step.</param>
    /// <returns>Seconds after spawn.</returns>
    internal static int FiringTime(StripStep step) => step.DerivedTimeSeconds ?? step.TimeOffsetSeconds;

    // The strip as the fold moves it.
    private sealed class State
    {
        private readonly Dictionary<string, string> _boxes = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _printer;
        private readonly StripCheckInputs _inputs;
        private StripViewLocation _location;
        private string? _facilityId;
        private string? _bayName;
        private int? _rack;
        private int? _slot;
        private bool _isOffset;

        // When the DA preset prints the strip, until it has.
        private int? _daPrintSeconds;

        public State(StripStart start, StripCheckInputs inputs)
        {
            StripSpawnTarget spawn = start.Spawn;
            _daPrintSeconds = start.DaPrintSeconds;
            _inputs = inputs;
            _printer = (spawn.Kind == StripSpawnTargetKind.ArrivalPrinter) ? "the arrival printer" : "the departure printer";
            _location = spawn.Kind switch
            {
                StripSpawnTargetKind.Bay => StripViewLocation.Bay,
                StripSpawnTargetKind.DeparturePrinter or StripSpawnTargetKind.ArrivalPrinter => StripViewLocation.Printer,
                StripSpawnTargetKind.TakeoffRollBay => StripViewLocation.Pending,
                _ => StripViewLocation.None,
            };
            _facilityId = (_location == StripViewLocation.Bay) ? spawn.FacilityId : null;
            _bayName = spawn.Bay?.Bay.Name;
            _rack = (_location == StripViewLocation.Bay) ? spawn.Rack + 1 : null;
        }

        private bool Exists => _location is StripViewLocation.Printer or StripViewLocation.Bay;

        // The DA's print once its time comes: the engine prints a planless aircraft's strip to the departure printer
        // when the DA files its plan (ReprintDepartureStripAfterAmendment, which never takes a spawn placement), ahead of
        // the strip commands of that second.
        public void Advance(int timeSeconds)
        {
            if ((_daPrintSeconds is not { } at) || (timeSeconds < at))
            {
                return;
            }

            _daPrintSeconds = null;
            if (_location == StripViewLocation.None)
            {
                _location = StripViewLocation.Printer;
            }
        }

        public void Apply(StripStep step)
        {
            switch (step.Kind)
            {
                case StripStepKind.Move when Exists:
                    Move(step);
                    break;
                case StripStepKind.Annotate when _location == StripViewLocation.Bay:
                    Annotate(step);
                    break;
                case StripStepKind.Offset when _location == StripViewLocation.Bay:
                    _isOffset = !_isOffset;
                    break;
                case StripStepKind.Delete when Exists:
                    _location = StripViewLocation.Deleted;
                    break;
            }
        }

        public StripView ToView() =>
            new(_location, _facilityId, _bayName, _rack, _slot, _isOffset, new Dictionary<string, string>(_boxes), Describe());

        // A move the handler accepts lands in the bay it resolves to, named as the configuration names it; a refused one
        // leaves the strip where it was.
        private void Move(StripStep step)
        {
            if (Destination(step) is not { } destination)
            {
                return;
            }

            (_location, _facilityId, _bayName, _rack, _slot) = (
                StripViewLocation.Bay,
                destination.FacilityId,
                destination.Bay.Name,
                destination.Rack + 1,
                step.Slot
            );
        }

        // The move's destination as the STRIP handler resolves it from the command the step writes; null when refused.
        private (StripBayConfig Bay, string? FacilityId, int Rack)? Destination(StripStep step)
        {
            if (!StripCommandText.TryFormat(step, null, out string? command, out _))
            {
                return null;
            }

            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, null, ctx: FixResolutionContext.None);
            if (parsed.Value?.Blocks.FirstOrDefault()?.Commands.FirstOrDefault() is not StripMoveCommand move)
            {
                return null;
            }

            (StripBayConfig? bay, string? facilityId, int rack, _, string? error) = StripPreconditions.ResolveMoveDestination(
                _inputs.Config,
                _inputs.StudentCallsign,
                move.Tokens
            );
            return ((error is null) && (bay is not null)) ? (bay, facilityId, rack) : null;
        }

        private void Annotate(StripStep step)
        {
            if (step.Box is not { } box)
            {
                return;
            }

            if (string.IsNullOrEmpty(step.Text))
            {
                _boxes.Remove(box.Canonical);
            }
            else
            {
                _boxes[box.Canonical] = step.Text.Replace('?', '\u2713');
            }
        }

        private string Describe() =>
            _location switch
            {
                StripViewLocation.Bay => string.Create(CultureInfo.InvariantCulture, $"In {_facilityId} / {_bayName}, rack {_rack}")
                    + ((_slot is { } slot) ? string.Create(CultureInfo.InvariantCulture, $", slot {slot}") : ""),
                StripViewLocation.Printer => $"In {_printer}",
                StripViewLocation.Pending => $"Not printed yet: it appears in the {_bayName} bay at the takeoff roll",
                StripViewLocation.Deleted => "Strip deleted",
                _ => "No strip",
            };
    }
}
