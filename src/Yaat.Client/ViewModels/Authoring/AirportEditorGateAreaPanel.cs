using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>One stand chip of a gate area.</summary>
/// <param name="Name">The stand's name, or the exact name the area lists.</param>
/// <param name="IsReadOnly">Whether the chip cannot be taken out here: a pattern covers it, or the area has <c>{n}</c>.</param>
/// <param name="Note">A note beside the name (<see cref="GateAreaRules.NotInLayout"/>), or null.</param>
public sealed record AirportEditorGateStandChip(string Name, bool IsReadOnly, string? Note)
{
    /// <summary>Gets whether the chip shows its remove button.</summary>
    public bool CanRemove => !IsReadOnly;
}

/// <summary>
/// One entry of the Area drop-down. Each rebuild of the list makes new entries, so the drop-down never keeps a pick from
/// the list before (by an equal label) and writes it back over the area the section shows.
/// </summary>
/// <param name="label">The entry's label.</param>
public sealed class AirportEditorGateAreaChoice(string label)
{
    /// <summary>Gets the entry's label.</summary>
    public string Label { get; } = label;

    /// <inheritdoc/>
    public override string ToString() => Label;
}

/// <summary>The gate area the section shows.</summary>
/// <param name="Label">How the Area drop-down lists it.</param>
/// <param name="Name">Its name as written.</param>
/// <param name="Editable">Whether it is in the file Write sidecar writes (another file's area is read-only).</param>
/// <param name="StandsReadOnly">Whether its stands follow its <c>{n}</c> pattern.</param>
/// <param name="ContainsStand">Whether it covers the selected stand.</param>
/// <param name="Airlines">Its airline codes.</param>
/// <param name="MaxAdg">Its largest design group, or null for the estimate.</param>
/// <param name="Chips">Its stand chips.</param>
/// <param name="Estimate">The estimate line, or null when the layout holds none of its stands.</param>
/// <param name="SizeNotes">The size warnings and information lines.</param>
/// <param name="Warnings">The overlap and no-match warnings.</param>
public sealed record AirportEditorGateAreaShown(
    string Label,
    string Name,
    bool Editable,
    bool StandsReadOnly,
    bool ContainsStand,
    IReadOnlyList<string> Airlines,
    AirplaneDesignGroup? MaxAdg,
    IReadOnlyList<AirportEditorGateStandChip> Chips,
    string? Estimate,
    IReadOnlyList<string> SizeNotes,
    IReadOnlyList<string> Warnings
);

/// <summary>What the Gate area section shows for the selected stand.</summary>
/// <param name="Stand">The stand.</param>
/// <param name="Refusal">Why the stand cannot be tagged (it is under <c>nonGateParking</c>, or flagged as a helipad), or null.</param>
/// <param name="InNoArea">Whether no area covers the stand.</param>
/// <param name="NewAreaOffered">
/// Whether New area is offered: no area covers the stand, or an editable area lists it by name (New area moves it).
/// </param>
/// <param name="Choices">The Area drop-down: other files' areas, then the written file's.</param>
/// <param name="ShownIndex">The shown area's place in <paramref name="Choices"/>, or -1.</param>
/// <param name="Shown">The shown area, or null.</param>
public sealed record AirportEditorGateAreaView(
    string Stand,
    string? Refusal,
    bool InNoArea,
    bool NewAreaOffered,
    IReadOnlyList<string> Choices,
    int ShownIndex,
    AirportEditorGateAreaShown? Shown
);

/// <summary>The editor behind the Gate area section: it holds the pending area edits and answers each change.</summary>
public interface IAirportEditorGateAreaHost
{
    /// <summary>Gets the airline suggestions' labels (<see cref="AirlineSuggestion.Label"/>), this airport's first.</summary>
    IReadOnlyList<string> AirlineLabels { get; }

    /// <summary>What the section shows for the stand.</summary>
    /// <param name="stand">The selected stand.</param>
    /// <param name="shownLabel">The area to show, by its drop-down label, or null for the stand's own area.</param>
    /// <returns>The view.</returns>
    AirportEditorGateAreaView View(string stand, string? shownLabel);

    /// <summary>Renames an area of the written file.</summary>
    /// <param name="area">The area's name.</param>
    /// <param name="name">The new name.</param>
    /// <returns>The refusal, or null once renamed.</returns>
    string? RenameArea(string area, string name);

    /// <summary>Adds an airline code to an area.</summary>
    /// <param name="area">The area's name.</param>
    /// <param name="text">The text typed.</param>
    /// <returns>The check; the code is added when accepted.</returns>
    AirlineCodeCheck AddAirline(string area, string text);

    /// <summary>Removes an airline code from an area.</summary>
    /// <param name="area">The area's name.</param>
    /// <param name="code">The code.</param>
    void RemoveAirline(string area, string code);

    /// <summary>Sets an area's largest design group.</summary>
    /// <param name="area">The area's name.</param>
    /// <param name="group">The group, or null for the estimate.</param>
    void SetMaxAdg(string area, AirplaneDesignGroup? group);

    /// <summary>Adds a stand to an area, or takes it out.</summary>
    /// <param name="area">The area's name.</param>
    /// <param name="stand">The stand.</param>
    /// <param name="add">True to add, false to take out.</param>
    /// <returns>The refusal, or null.</returns>
    string? EditStand(string area, string stand, bool add);

    /// <summary>Appends a new area holding the stand, taking it out of the editable area that lists it, if any.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>The new area's name, or the refusal.</returns>
    (string? Name, string? Refusal) NewArea(string stand);
}

/// <summary>
/// The Properties panel's "Gate area" section for the selected stand: the Area drop-down and New area, the shown area's
/// name box, airline chips with an ICAO box and its suggestions, the Max ADG picker with the estimate and size notes, the
/// stand chips with "Add {stand} to area" or "Remove {stand} from area", and the overlap and no-match warnings. Another
/// file's area shows with no edit controls; a stand under <c>nonGateParking</c> shows only why it cannot be tagged.
/// </summary>
public sealed partial class AirportEditorGateAreaPanel : ObservableObject
{
    /// <summary>The Max ADG picker's label.</summary>
    public const string SizeLabel = GateAreaRules.SizeLabel;

    /// <summary>The fixed hint under the airline chips.</summary>
    public const string RegionalHint = GateAreaRules.RegionalHint;

    private const int SuggestionCount = 8;

    // ChoiceItems comes before ShownIndex: the drop-down must list the new entries before the index picks one, or the
    // setter reads the index against the list before it.
    private static readonly string[] Refreshed =
    [
        nameof(Refusal),
        nameof(CanEdit),
        nameof(NoAreaText),
        nameof(Choices),
        nameof(ChoiceItems),
        nameof(ShownIndex),
        nameof(HasShownArea),
        nameof(ShownLabel),
        nameof(IsAreaEditable),
        nameof(Airlines),
        nameof(AnyAirlineText),
        nameof(AdgIndex),
        nameof(MaxAdgText),
        nameof(CanNewArea),
        nameof(EstimateText),
        nameof(SizeNotesText),
        nameof(StandChips),
        nameof(StandsReadOnly),
        nameof(ContainsStand),
        nameof(CanAddStand),
        nameof(CanRemoveStand),
        nameof(WarningsText),
    ];

    private readonly IAirportEditorGateAreaHost _host;
    private AirportEditorGateAreaView _view;
    private string? _shownLabel;
    private IReadOnlyList<AirportEditorGateAreaChoice> _choiceItems = [];

    [ObservableProperty]
    private string _areaName = "";

    [ObservableProperty]
    private string? _nameError;

    [ObservableProperty]
    private string _airlineText = "";

    [ObservableProperty]
    private string? _airlineError;

    [ObservableProperty]
    private string? _airlineNotes;

    [ObservableProperty]
    private string? _standError;

    /// <summary>Initializes a new instance of the <see cref="AirportEditorGateAreaPanel"/> class.</summary>
    /// <param name="host">The editor holding the area edits.</param>
    /// <param name="stand">The selected stand.</param>
    public AirportEditorGateAreaPanel(IAirportEditorGateAreaHost host, string stand)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        StandName = stand;
        _view = host.View(stand, null);
        Load();
    }

    /// <summary>Gets the selected stand.</summary>
    public string StandName { get; }

    /// <summary>Gets why the stand cannot be tagged, or null.</summary>
    public string? Refusal => _view.Refusal;

    /// <summary>Gets whether the stand can be tagged.</summary>
    public bool CanEdit => _view.Refusal is null;

    /// <summary>Gets "{stand} is in no gate area" when no area covers the stand, else null.</summary>
    public string? NoAreaText => (CanEdit && _view.InNoArea) ? AirportEditorGateAreaText.NoArea(StandName) : null;

    /// <summary>Gets the Area drop-down's entries.</summary>
    public IReadOnlyList<string> Choices => _view.Choices;

    /// <summary>Gets the Area drop-down's items, one per entry of <see cref="Choices"/>.</summary>
    public IReadOnlyList<AirportEditorGateAreaChoice> ChoiceItems => _choiceItems;

    /// <summary>Gets or sets the shown area's place in <see cref="Choices"/>; -1 when none is shown.</summary>
    public int ShownIndex
    {
        get => _view.ShownIndex;
        set
        {
            if ((value < 0) || (value >= Choices.Count) || (value == _view.ShownIndex))
            {
                return;
            }

            _shownLabel = Choices[value];
            NameError = null;
            AirlineError = null;
            AirlineNotes = null;
            StandError = null;
            Load();
        }
    }

    /// <summary>Gets whether "New area" shows: the stand is in no area, or in an editable area that lists it by name.</summary>
    public bool CanNewArea => (CanEdit) && (_view.NewAreaOffered);

    /// <summary>Gets whether an area is shown.</summary>
    public bool HasShownArea => _view.Shown is not null;

    /// <summary>Gets the shown area's drop-down label, or null.</summary>
    public string? ShownLabel => _view.Shown?.Label;

    /// <summary>Gets whether the shown area can be edited here.</summary>
    public bool IsAreaEditable => _view.Shown?.Editable == true;

    /// <summary>Gets the shown area's airline codes.</summary>
    public IReadOnlyList<string> Airlines => _view.Shown?.Airlines ?? [];

    /// <summary>Gets <see cref="GateAreaRules.AnyAirline"/> when the shown area lists no airline, else null.</summary>
    public string? AnyAirlineText => (HasShownArea && (Airlines.Count == 0)) ? GateAreaRules.AnyAirline : null;

    /// <summary>Gets the airline suggestions whose code or name starts with the typed text.</summary>
    public IReadOnlyList<string> AirlineSuggestions => AirportEditorGateAreaText.Suggestions(_host.AirlineLabels, AirlineText, SuggestionCount);

    /// <summary>Gets the Max ADG picker's choices: the estimate, then I to VI.</summary>
    public IReadOnlyList<string> AdgOptions { get; } = [GateAreaRules.EstimateOption, .. Enum.GetNames<AirplaneDesignGroup>()];

    /// <summary>Gets or sets the picked Max ADG choice; 0 is the estimate.</summary>
    public int AdgIndex
    {
        get => _view.Shown?.MaxAdg is { } group ? (int)group : 0;
        set
        {
            if ((_view.Shown is not { Editable: true } shown) || (value < 0) || (value >= AdgOptions.Count) || (value == AdgIndex))
            {
                return;
            }

            _host.SetMaxAdg(shown.Name, value == 0 ? null : (AirplaneDesignGroup)value);
            Load();
        }
    }

    /// <summary>Gets the picked Max ADG choice's text, which a read-only area shows in place of the picker.</summary>
    public string MaxAdgText => AdgOptions[AdgIndex];

    /// <summary>Gets the estimate line, or null.</summary>
    public string? EstimateText => _view.Shown?.Estimate;

    /// <summary>Gets the size warnings and information lines, one per line, or null when none applies.</summary>
    public string? SizeNotesText => Lines(_view.Shown?.SizeNotes);

    /// <summary>Gets the shown area's stand chips.</summary>
    public IReadOnlyList<AirportEditorGateStandChip> StandChips => _view.Shown?.Chips ?? [];

    /// <summary>Gets whether the shown area's stands follow its <c>{n}</c> pattern.</summary>
    public bool StandsReadOnly => _view.Shown?.StandsReadOnly == true;

    /// <summary>Gets whether the shown area covers the selected stand.</summary>
    public bool ContainsStand => _view.Shown?.ContainsStand == true;

    /// <summary>Gets whether "Add {stand} to area" shows.</summary>
    public bool CanAddStand => (IsAreaEditable) && (!ContainsStand);

    /// <summary>Gets whether "Remove {stand} from area" shows.</summary>
    public bool CanRemoveStand => (IsAreaEditable) && (ContainsStand);

    /// <summary>Gets the add button's text.</summary>
    public string AddStandText => AirportEditorGateAreaText.AddStand(StandName);

    /// <summary>Gets the remove button's text.</summary>
    public string RemoveStandText => AirportEditorGateAreaText.RemoveStand(StandName);

    /// <summary>Gets the overlap and no-match warnings, one per line, or null when none applies.</summary>
    public string? WarningsText => Lines(_view.Shown?.Warnings);

    /// <summary>Reloads what the section shows for the selected stand, keeping the area it shows.</summary>
    public void Refresh() => Load();

    partial void OnAirlineTextChanged(string value) => OnPropertyChanged(nameof(AirlineSuggestions));

    [RelayCommand]
    private void Rename()
    {
        if (_view.Shown is not { Editable: true } shown)
        {
            return;
        }

        string typed = AreaName ?? "";
        if (string.Equals(typed, shown.Name, StringComparison.Ordinal))
        {
            return;
        }

        NameError = _host.RenameArea(shown.Name, typed);
        if (NameError is null)
        {
            _shownLabel = typed.Trim();
        }

        Load();
    }

    // Esc in the Name box: the shown area's name goes back into the box, renaming nothing.
    [RelayCommand]
    private void RestoreName()
    {
        AreaName = _view.Shown?.Name ?? "";
        NameError = null;
    }

    [RelayCommand]
    private void AddAirline() => ApplyAirline(AirlineText);

    [RelayCommand]
    private void PickSuggestion(string? label) => ApplyAirline(AirportEditorGateAreaText.CodeOf(label));

    [RelayCommand]
    private void RemoveAirline(string? code)
    {
        if ((_view.Shown is { Editable: true } shown) && (code is not null))
        {
            _host.RemoveAirline(shown.Name, code);
            AirlineNotes = null;
            Load();
        }
    }

    [RelayCommand]
    private void NewArea()
    {
        if (!CanNewArea)
        {
            return;
        }

        (string? name, string? refusal) = _host.NewArea(StandName);
        StandError = refusal;
        if (name is not null)
        {
            _shownLabel = name;
        }

        Load();
    }

    [RelayCommand]
    private void AddStand() => EditStand(StandName, add: true);

    [RelayCommand]
    private void RemoveStand() => EditStand(StandName, add: false);

    [RelayCommand]
    private void RemoveChip(string? stand)
    {
        if (stand is not null)
        {
            EditStand(stand, add: false);
        }
    }

    private void ApplyAirline(string text)
    {
        if (_view.Shown is not { Editable: true } shown)
        {
            return;
        }

        AirlineCodeCheck check = _host.AddAirline(shown.Name, text);
        AirlineError = check.Refusal;
        if (check.Refusal is null)
        {
            AirlineNotes = Lines(check.Notes);
            AirlineText = "";
        }

        Load();
    }

    private void EditStand(string stand, bool add)
    {
        if (_view.Shown is { Editable: true } shown)
        {
            StandError = _host.EditStand(shown.Name, stand, add);
            Load();
        }
    }

    private void Load()
    {
        _view = _host.View(StandName, _shownLabel);
        _shownLabel = _view.Shown?.Label;
        if (!SameChoices(_view.Choices))
        {
            _choiceItems = [.. _view.Choices.Select(c => new AirportEditorGateAreaChoice(c))];
        }

        AreaName = _view.Shown?.Name ?? "";
        foreach (string name in Refreshed)
        {
            OnPropertyChanged(name);
        }
    }

    // Whether the drop-down already lists exactly these entries: keeping the list keeps its pick, which the ShownIndex
    // notification would otherwise have to restore from inside the drop-down's own write, where Avalonia drops it.
    private bool SameChoices(IReadOnlyList<string> choices) => _choiceItems.Select(c => c.Label).SequenceEqual(choices, StringComparer.Ordinal);

    private static string? Lines(IReadOnlyList<string>? lines) => (lines is { Count: > 0 }) ? string.Join("\n", lines) : null;
}

/// <summary>The Gate area section's own texts; the rules' texts come from <see cref="GateAreaRules"/>.</summary>
public static class AirportEditorGateAreaText
{
    /// <summary>The line for a stand no area covers.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>"{stand} is in no gate area".</returns>
    public static string NoArea(string stand) => $"{stand} is in no gate area";

    /// <summary>The add button's text.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>"Add {stand} to area".</returns>
    public static string AddStand(string stand) => $"Add {stand} to area";

    /// <summary>The remove button's text.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>"Remove {stand} from area".</returns>
    public static string RemoveStand(string stand) => $"Remove {stand} from area";

    /// <summary>The status line when taking out an area's last stand deletes the area.</summary>
    /// <param name="area">The area.</param>
    /// <returns>"Area '{name}' removed: it had no stands left.".</returns>
    public static string AreaRemoved(string area) => $"Area '{area}' removed: it had no stands left.";

    /// <summary>Why New area cannot take a stand out of another file's area (the section hides New area then).</summary>
    /// <param name="stand">The stand.</param>
    /// <param name="label">The area's drop-down label.</param>
    /// <returns>"{stand} is in {label}, which Write sidecar does not write.".</returns>
    public static string InReadOnlyArea(string stand, string label) => $"{stand} is in {label}, which Write sidecar does not write.";

    /// <summary>The status line when the shown area is in another of the airport's files, which Write sidecar does not write.</summary>
    /// <param name="area">The area.</param>
    /// <param name="file">The file holding it.</param>
    /// <returns>"{area} is in {file}, which Write sidecar does not write; edit it there.".</returns>
    public static string OtherFileArea(string area, string file) => $"{area} is in {file}, which Write sidecar does not write; edit it there.";

    /// <summary>The area legend's last row when the airport has more areas than the legend lists.</summary>
    /// <param name="count">How many areas the legend does not list.</param>
    /// <returns>"and {count} more".</returns>
    public static string MoreAreas(int count) => $"and {count} more";

    /// <summary>The status line when a carried new area is renamed because the new baseline already has its name.</summary>
    /// <param name="old">The area's name.</param>
    /// <param name="name">The name it now has.</param>
    /// <param name="file">The file holding the area with that name.</param>
    /// <returns>"Area '{old}' was renamed to '{name}': {file} already has an area with that name.".</returns>
    public static string AreaRenamed(string old, string name, string file) =>
        $"Area '{old}' was renamed to '{name}': {file} already has an area with that name.";

    /// <summary>The read-only estimate line from the area's tightest stand.</summary>
    /// <param name="tightest">The stand with the smallest estimated cap.</param>
    /// <returns>"Estimate from stand spacing: about ADG {n} (tightest: {stand})".</returns>
    public static string Estimate(StandEstimate tightest)
    {
        ArgumentNullException.ThrowIfNull(tightest);
        return $"Estimate from stand spacing: about ADG {tightest.About} (tightest: {tightest.Name})";
    }

    /// <summary>The suggestions whose code or name starts with the typed text, none for an empty box.</summary>
    /// <param name="labels">Every suggestion's label ("ASA  Alaska Airlines").</param>
    /// <param name="typed">The text typed.</param>
    /// <param name="count">How many to list at most.</param>
    /// <returns>The suggestions, in their order.</returns>
    public static IReadOnlyList<string> Suggestions(IReadOnlyList<string> labels, string? typed, int count)
    {
        ArgumentNullException.ThrowIfNull(labels);
        string prefix = (typed ?? "").Trim();
        if (prefix.Length == 0)
        {
            return [];
        }

        return
        [
            .. labels
                .Where(l =>
                    l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || NameOf(l).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                )
                .Take(count),
        ];
    }

    /// <summary>The code of a suggestion's label: its first word.</summary>
    /// <param name="label">The label.</param>
    /// <returns>The code, or empty.</returns>
    public static string CodeOf(string? label) => (label ?? "").Trim().Split(' ', 2)[0];

    private static string NameOf(string label) => label.Split("  ", 2) is [_, var name] ? name : "";
}
