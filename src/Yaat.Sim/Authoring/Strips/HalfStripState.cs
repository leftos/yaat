using System.Globalization;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// An aircraft's half-strip as its owned half-strip steps and its applying external ones move it
/// (<see cref="StripViewAtTime.Applied"/>), judged as the half-strip handlers judge each step: the one judge
/// <see cref="StripChecks"/> and <see cref="HalfStripViewAtTime"/> share. HSC creates one in a bay the student position can
/// target (<see cref="StripPreconditions.ResolveBay"/>) with a rack the bay has; HSA, HSM, HSO, HSS and HSD find it by the
/// callsign line, so with none they fail "No half-strip matching" and after a second HSC they fail for naming several; an
/// HSM checks its destination first (<see cref="StripPreconditions.ResolveMoveDestination"/>). A refused step changes
/// nothing; a second HSC makes a second half-strip, and the first stays the one shown. Full-strip steps do not touch it.
/// </summary>
/// <param name="inputs">The session's strip inputs.</param>
/// <param name="callsign">The aircraft's callsign, the half-strip's lookup key in the handlers' messages.</param>
public sealed class HalfStripState(StripCheckInputs inputs, string callsign)
{
    /// <summary>The words that mark the finding of a callsign with more than one half-strip.</summary>
    public const string SeveralMatchText = " has several half-strips; name the bay: ";

    // Where each half-strip the HSCs made sits: the bay's name and the 0-based rack.
    private readonly List<(string BayName, int Rack)> _made = [];

    /// <summary>Gets a value indicating whether a half-strip exists.</summary>
    public bool Exists => _made.Count > 0;

    /// <summary>Gets a value indicating whether a half-strip was deleted and none made since.</summary>
    public bool WasDeleted { get; private set; }

    /// <summary>Gets the shown half-strip's user lines (the callsign line not included).</summary>
    public IReadOnlyList<string> Lines { get; private set; } = [];

    /// <summary>Gets the shown half-strip's facility.</summary>
    public string? FacilityId { get; private set; }

    /// <summary>Gets the shown half-strip's bay name, as the configuration names it.</summary>
    public string? BayName { get; private set; }

    /// <summary>Gets the shown half-strip's 1-based rack.</summary>
    public int? Rack { get; private set; }

    /// <summary>Gets the 1-based slot the last move named, or null.</summary>
    public int? Slot { get; private set; }

    /// <summary>Gets a value indicating whether the shown half-strip is slid right.</summary>
    public bool IsRight { get; private set; }

    /// <summary>Gets a value indicating whether the shown half-strip is offset.</summary>
    public bool IsOffset { get; private set; }

    /// <summary>True for the six half-strip step kinds.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Whether it is a half-strip kind.</returns>
    public static bool IsHalfStripKind(StripStepKind kind) =>
        kind
            is StripStepKind.HalfCreate
                or StripStepKind.HalfAmend
                or StripStepKind.HalfMove
                or StripStepKind.HalfOffset
                or StripStepKind.HalfSlide
                or StripStepKind.HalfDelete;

    /// <summary>Applies one step as its handler would.</summary>
    /// <param name="step">The step.</param>
    /// <returns>The handler's refusal, or <see cref="StripChecks.SecondHalfStripText"/> for a second HSC; null otherwise.</returns>
    public string? Apply(StripStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (!IsHalfStripKind(step.Kind) || (Parse(step) is not { } command))
        {
            return null;
        }

        return command switch
        {
            HalfStripCreateCommand create => Create(create),
            HalfStripMoveCommand move => Move(move, step.Slot),
            _ => MatchError() ?? Change(command),
        };
    }

    /// <summary>The shown half-strip as a view.</summary>
    /// <returns>The view.</returns>
    public HalfStripView ToView() => new(Exists, [.. Lines], FacilityId, BayName, Rack, Slot, IsRight, IsOffset, Describe());

    // The step's command as its preset spells it, parsed as the preset queue parses it.
    private static ParsedCommand? Parse(StripStep step)
    {
        if (!StripCommandText.TryFormat(step, null, out string? text, out _))
        {
            return null;
        }

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text, null, ctx: FixResolutionContext.None);
        return parsed.Value?.Blocks.FirstOrDefault()?.Commands.FirstOrDefault();
    }

    private string? Create(HalfStripCreateCommand create)
    {
        (AccessibleBay? bay, string? error) = StripPreconditions.ResolveBay(inputs.Config, inputs.StudentCallsign, create.FacilityId, create.BayName);
        if ((error is not null) || (bay is null))
        {
            return error;
        }

        int rack = create.Rack ?? 0;
        IReadOnlyList<string> lines = create.Lines ?? [];
        string? refusal =
            StripPreconditions.RackOutOfRange(bay.Bay, rack)
            ?? StripPreconditions.LineCapError("HSC", StripPreconditions.HalfStripLineCount(callsign, lines.Count));
        if (refusal is not null)
        {
            return refusal;
        }

        _made.Add((bay.Bay.Name, rack));
        if (_made.Count > 1)
        {
            return StripChecks.SecondHalfStripText;
        }

        Lines = [.. lines];
        (FacilityId, BayName, Rack, Slot, IsRight, IsOffset, WasDeleted) = (bay.Owner.Id, bay.Bay.Name, rack + 1, null, false, false, false);
        return null;
    }

    // The handler checks the destination before it looks the half-strip up.
    private string? Move(HalfStripMoveCommand move, int? slot)
    {
        (StripBayConfig? bay, string? facilityId, int rack, _, string? error) = StripPreconditions.ResolveMoveDestination(
            inputs.Config,
            inputs.StudentCallsign,
            move.Tokens
        );
        if ((error is not null) || (bay is null))
        {
            return error;
        }

        if (MatchError() is { } matchError)
        {
            return matchError;
        }

        (FacilityId, BayName, Rack, Slot) = (facilityId, bay.Name, rack + 1, slot);
        return null;
    }

    private string? Change(ParsedCommand command)
    {
        switch (command)
        {
            case HalfStripAmendCommand amend:
                Lines = [.. amend.Tokens];
                break;
            case HalfStripOffsetCommand:
                IsOffset = !IsOffset;
                break;
            case HalfStripSlideCommand:
                IsRight = !IsRight;
                break;
            case HalfStripDeleteCommand:
                _made.Clear();
                Lines = [];
                (FacilityId, BayName, Rack, Slot, IsRight, IsOffset, WasDeleted) = (null, null, null, null, false, false, true);
                break;
        }

        return null;
    }

    // The handlers' lookup by the callsign line: none, or more than one.
    private string? MatchError()
    {
        if (_made.Count == 0)
        {
            return $"No half-strip matching '{callsign}'";
        }

        if (_made.Count > 1)
        {
            string locations = string.Join(", ", _made.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.BayName}/{m.Rack + 1}")));
            return $"{callsign}{SeveralMatchText}{locations}";
        }

        return null;
    }

    private string Describe()
    {
        if (!Exists)
        {
            return WasDeleted ? "Half-strip deleted" : "No half-strip";
        }

        string where = string.Create(CultureInfo.InvariantCulture, $"In {FacilityId} / {BayName}, rack {Rack}");
        string slot = (Slot is { } s) ? string.Create(CultureInfo.InvariantCulture, $", slot {s}") : "";
        return where + slot + (IsRight ? " \u00b7 slid right" : "") + (IsOffset ? " \u00b7 offset" : "");
    }
}
