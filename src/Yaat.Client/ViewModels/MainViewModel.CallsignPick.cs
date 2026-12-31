using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// An <see cref="ICommandTextSink"/> whose entry can ask which of several matching aircraft a line means. One that does not
/// implement it shows the message alone.
/// </summary>
internal interface ICallsignPickSink
{
    /// <summary>Offers the aircraft <paramref name="ambiguity"/> matches in <paramref name="line"/>, which was refused for it.</summary>
    /// <param name="line">The refused line.</param>
    /// <param name="ambiguity">The match in <paramref name="line"/>.</param>
    /// <param name="ownAircraft">The aircraft the line itself begins with; null when it begins with none that is settled.</param>
    /// <param name="isForSelection">Whether the line names no aircraft of its own, so is for the selected one.</param>
    void OfferCallsigns(string line, AmbiguousCallsign ambiguity, AircraftModel? ownAircraft, bool isForSelection);
}

public partial class MainViewModel
{
    // Set while the command box sends. A favorite's button and the automation send the same line through the same sink, but
    // without the keyboard focus in the box, so a list that waits for a key would be of no use there.
    private bool _isCommandBoxSending;

    // Whether the open list's line is for the aircraft that was selected when it was refused, and which that was.
    private bool _isPickForSelection;
    private AircraftModel? _pickSelection;

    // The aircraft the open list's line begins with, which has to be there still when a pick sends the line.
    private AircraftModel? _pickOwnAircraft;

    // Above zero while the aircraft list is rebuilt, which clears the selection and puts it back.
    private int _selectionHolds;

    /// <summary>
    /// Sends the command box's line as Enter does. When a callsign in it matches several aircraft, the suggestion list then
    /// offers them.
    /// </summary>
    public void SendFromCommandBox()
    {
        if (!SendCommandCommand.CanExecute(null))
        {
            return;
        }

        // The callsigns are resolved before the send first waits for anything, so the refusal comes while the flag is set.
        _isCommandBoxSending = true;
        try
        {
            SendCommandCommand.Execute(null);
        }
        finally
        {
            _isCommandBoxSending = false;
        }
    }

    /// <summary>
    /// Whether a listed aircraft can still be picked: true only while its callsign, and that of the aircraft the line begins
    /// with, still name them exactly. Otherwise the status says which matched nothing.
    /// </summary>
    /// <param name="callsign">The picked callsign.</param>
    public bool TryKeepPick(string callsign) => IsStillThere(callsign) && ((_pickOwnAircraft is not { } own) || IsStillThere(own.Callsign));

    private bool IsStillThere(string callsign)
    {
        if (CallsignMatcher.Match(callsign, Aircraft).Outcome == CallsignMatcher.Outcome.Exact)
        {
            return true;
        }

        StatusText = $"No aircraft matched \"{callsign}\"";
        return false;
    }

    /// <summary>
    /// Refuses a line whose callsign matches several aircraft, and offers them where the line's entry can. The typed text is
    /// what a pick completes, unless the callsign stands behind or in a macro: then it is the text the macros gave.
    /// </summary>
    /// <param name="line">The refused line.</param>
    /// <param name="expanded">The line's command with its macros expanded, which the span is in.</param>
    /// <param name="ambiguity">The match in <paramref name="expanded"/>.</param>
    /// <param name="isForSelection">Whether the line names no aircraft of its own.</param>
    private static void RefuseAmbiguousCallsign(TypedLine line, string expanded, AmbiguousCallsign ambiguity, bool isForSelection)
    {
        line.Sink.ReportError(ambiguity.Message);
        if (line.Sink is not ICallsignPickSink picker)
        {
            return;
        }

        bool isAsTyped = line.OriginalInput.StartsWith(expanded[..ambiguity.End], StringComparison.Ordinal);
        string command = isAsTyped ? line.OriginalInput : expanded;
        AircraftModel? ownAircraft = (line.ResolvedCallsign is null) ? null : line.Target;
        picker.OfferCallsigns(line.OverridePrefix + command, ambiguity.ShiftedBy(line.OverridePrefix.Length), ownAircraft, isForSelection);
    }

    private void OfferCallsigns(string line, AmbiguousCallsign ambiguity, AircraftModel? ownAircraft, bool isForSelection)
    {
        if (_isCommandBoxSending)
        {
            _isPickForSelection = isForSelection;
            _pickSelection = SelectedAircraft;
            _pickOwnAircraft = ownAircraft;
            _commandInput.OpenCallsignPick(line, ambiguity);
        }
    }

    // Runs a rebuild of the aircraft list, and only then asks whether the selection changed.
    private void HoldingSelection(Action rebuild)
    {
        _selectionHolds++;
        try
        {
            rebuild();
        }
        finally
        {
            _selectionHolds--;
        }

        CloseCallsignPickForSelection();
    }

    // A pick would send such a line to whichever aircraft is selected by then, which is not the one it was typed for.
    private void CloseCallsignPickForSelection()
    {
        bool isChanged = (_selectionHolds == 0) && !ReferenceEquals(SelectedAircraft, _pickSelection);
        if (_isPickForSelection && isChanged && _commandInput.IsPickingCallsign)
        {
            _commandInput.DismissSuggestions();
        }
    }
}
