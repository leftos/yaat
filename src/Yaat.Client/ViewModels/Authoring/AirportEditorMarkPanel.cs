using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What the Properties panel's movement-area section shows for the selected taxiway.</summary>
/// <param name="Name">The taxiway's name.</param>
/// <param name="Rule">The rule that decides its inferred verdict, or null when the layout did not build or lacks the name.</param>
/// <param name="Refusal">Why the name cannot be marked, or null when it can.</param>
/// <param name="Mark">The editor's mark for it: the unwritten one, else the sidecar's.</param>
/// <param name="SidecarMark">The mark the airport's sidecar gives it today.</param>
/// <param name="Notes">The author's notes for it, kept in the editor only.</param>
public sealed record AirportEditorMarkState(
    string Name,
    MovementAreaRule? Rule,
    string? Refusal,
    MovementAreaMark Mark,
    MovementAreaMark SidecarMark,
    string Notes
)
{
    /// <summary>
    /// Gets one line per other sidecar of the airport that still lists the name (see
    /// <see cref="AirportSidecarWriter.AlsoListedLine"/>).
    /// </summary>
    public IReadOnlyList<string> AlsoListed { get; init; } = [];
}

/// <summary>
/// The Properties panel's "Movement area" section for the selected taxiway: Inferred / Movement area / Non-movement, the
/// inferred verdict and its rule under Inferred, a notes box, a warning when the mark equals the inferred verdict, and a
/// notice when the mark changes the verdict the sim uses. A name that cannot be marked shows why and has its choices off.
/// </summary>
public sealed partial class AirportEditorMarkPanel : ObservableObject
{
    /// <summary>The section's help (its tooltip).</summary>
    public const string HelpText =
        "A mark names a whole taxiway, so it cannot show a movement-area boundary partway along it: "
        + "pick the verdict for the part where aircraft call ground. Mark only an exception checked against the real airport.";

    private readonly AirportEditorMarkState _state;
    private readonly Action<MovementAreaMark> _onMark;
    private readonly Action<string> _onNotes;
    private MovementAreaMark _mark;

    [ObservableProperty]
    private string _notes;

    /// <summary>Initializes a new instance of the <see cref="AirportEditorMarkPanel"/> class.</summary>
    /// <param name="state">What the section shows.</param>
    /// <param name="onMark">Takes a new mark the author picked.</param>
    /// <param name="onNotes">Takes the notes as the author types them.</param>
    public AirportEditorMarkPanel(AirportEditorMarkState state, Action<MovementAreaMark> onMark, Action<string> onNotes)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
        _onMark = onMark;
        _onNotes = onNotes;
        _mark = state.Mark;
        _notes = state.Notes;
    }

    /// <summary>Gets the taxiway's name.</summary>
    public string TaxiwayName => _state.Name;

    /// <summary>Gets the mark shown.</summary>
    public MovementAreaMark Mark => _mark;

    /// <summary>Gets the inferred verdict and its rule, e.g. "Non-movement · a gate hangs off TE (rule 3)".</summary>
    public string InferredText => AirportEditorMarkText.Inferred(_state.Name, _state.Rule);

    /// <summary>Gets the lines naming other sidecars of the airport that still list the name, or null when none does.</summary>
    public string? AlsoListedText => _state.AlsoListed.Count > 0 ? string.Join("\n", _state.AlsoListed) : null;

    /// <summary>Gets why the name cannot be marked, or null when it can.</summary>
    public string? Refusal => _state.Refusal;

    /// <summary>Gets a value indicating whether the name can be marked.</summary>
    public bool CanMark => _state.Refusal is null;

    /// <summary>Gets or sets whether Inferred is picked; setting it false does nothing.</summary>
    public bool IsInferred
    {
        get => _mark == MovementAreaMark.Inferred;
        set => Pick(value, MovementAreaMark.Inferred);
    }

    /// <summary>Gets or sets whether Movement area is picked; setting it false does nothing.</summary>
    public bool IsMovementArea
    {
        get => _mark == MovementAreaMark.MovementArea;
        set => Pick(value, MovementAreaMark.MovementArea);
    }

    /// <summary>Gets or sets whether Non-movement is picked; setting it false does nothing.</summary>
    public bool IsNonMovement
    {
        get => _mark == MovementAreaMark.NonMovement;
        set => Pick(value, MovementAreaMark.NonMovement);
    }

    /// <summary>Gets the warning that the mark equals the inferred verdict, or null when it does not.</summary>
    public string? Warning => AirportEditorMarkText.SameAsInferred(_state.Name, _mark, _state.Rule, Notice is not null);

    /// <summary>Gets the notice that the mark changes the verdict the sim uses, or null when it does not.</summary>
    public string? Notice => AirportEditorMarkText.VerdictChange(_state.Name, _state.SidecarMark, _mark, _state.Rule);

    /// <summary>Gets where the mark goes on Write sidecar.</summary>
    public string Hint =>
        _mark switch
        {
            MovementAreaMark.MovementArea => "Marked: written to the sidecar's movementAreaTaxiways on Write sidecar.",
            MovementAreaMark.NonMovement => "Marked: written to the sidecar's nonMovementTaxilanes on Write sidecar.",
            _ => "Not marked: the inferred verdict applies.",
        };

    /// <summary>Picks a mark, as a click on its choice does; a name that cannot be marked keeps its mark.</summary>
    /// <param name="mark">The mark.</param>
    public void Choose(MovementAreaMark mark)
    {
        if ((!CanMark) || (mark == _mark))
        {
            return;
        }

        _mark = mark;
        _onMark(mark);
        OnPropertyChanged(nameof(Mark));
        OnPropertyChanged(nameof(IsInferred));
        OnPropertyChanged(nameof(IsMovementArea));
        OnPropertyChanged(nameof(IsNonMovement));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(Hint));
    }

    partial void OnNotesChanged(string value) => _onNotes(value);

    private void Pick(bool chosen, MovementAreaMark mark)
    {
        if (chosen)
        {
            Choose(mark);
        }
    }
}

/// <summary>The movement-area section's texts and the A4 rule for which names can be marked.</summary>
public static class AirportEditorMarkText
{
    private const string Stale = "tug moves and push targets that use it change, and the airport's push-target precompute goes stale.";

    /// <summary>Whether a name's inferred verdict is movement area, as <see cref="MovementAreaClassification.IsMovementArea"/> decides it.</summary>
    /// <param name="name">The name.</param>
    /// <param name="rule">The rule that decided it.</param>
    /// <returns>True for movement area; false for apron (<c>RAMP</c>) or a ramp taxilane.</returns>
    public static bool IsMovementArea(string name, MovementAreaRule rule) =>
        (!name.Equals("RAMP", StringComparison.OrdinalIgnoreCase)) && (rule is not (MovementAreaRule.GateOffLane or MovementAreaRule.Taxilane));

    /// <summary>The inferred verdict and its rule.</summary>
    /// <param name="name">The taxiway.</param>
    /// <param name="rule">Its rule, or null when unknown.</param>
    /// <returns>The text shown under Inferred.</returns>
    public static string Inferred(string name, MovementAreaRule? rule) =>
        rule switch
        {
            MovementAreaRule.NotALane when name.Equals("RAMP", StringComparison.OrdinalIgnoreCase) => "Non-movement · apron (rule 1)",
            MovementAreaRule.NotALane when name.Length == 1 => "Movement area · a lettered taxiway (rule 1)",
            MovementAreaRule.NotALane => "Movement area · not a taxilane name (rule 1)",
            MovementAreaRule.RunwayHoldShort => $"Movement area · a runway hold short on {name} (rule 2)",
            MovementAreaRule.GateOffLane => $"Non-movement · a gate hangs off {name} (rule 3)",
            MovementAreaRule.JoinsTwoTaxiways => $"Movement area · {name} joins two lettered taxiways (rule 4)",
            MovementAreaRule.Taxilane => "Non-movement · a taxilane joining at most one lettered taxiway (rule 5)",
            _ => "Verdict unknown (the layout did not build): this mark may or may not change it.",
        };

    /// <summary>
    /// The A4 warning when a mark gives the verdict the inference already gives, else null. Beside an A5 notice (the mark
    /// still changes what the sidecar says today) it says how to drop the entry instead.
    /// </summary>
    /// <param name="name">The taxiway.</param>
    /// <param name="mark">The mark.</param>
    /// <param name="rule">The inferred rule, or null when unknown.</param>
    /// <param name="withNotice">Whether the A5 notice shows too.</param>
    /// <returns>The warning, or null.</returns>
    public static string? SameAsInferred(string name, MovementAreaMark mark, MovementAreaRule? rule, bool withNotice)
    {
        if (
            (rule is not { } decided)
            || (mark == MovementAreaMark.Inferred)
            || ((mark == MovementAreaMark.MovementArea) != IsMovementArea(name, decided))
        )
        {
            return null;
        }

        return withNotice
            ? $"Same as the inferred verdict (rule {(int)decided}): choose Inferred to drop the entry instead."
            : $"Matches the inferred verdict (rule {(int)decided}); this entry has no effect.";
    }

    /// <summary>The A5 notice when the mark changes the verdict the sim uses today, else null (also with no layout).</summary>
    /// <param name="name">The taxiway.</param>
    /// <param name="before">The sidecar's mark today.</param>
    /// <param name="after">The editor's mark.</param>
    /// <param name="rule">The inferred rule, or null when unknown.</param>
    /// <returns>The notice, or null.</returns>
    public static string? VerdictChange(string name, MovementAreaMark before, MovementAreaMark after, MovementAreaRule? rule)
    {
        if (rule is not { } decided)
        {
            return null;
        }

        bool now = Verdict(name, after, decided);
        if (now == Verdict(name, before, decided))
        {
            return null;
        }

        return now
            ? $"Changes {name} to movement area: pilots need ground clearance to enter; " + Stale
            : $"Changes {name} to non-movement: pilots taxi it at their own discretion, with no ground clearance; " + Stale;
    }

    /// <summary>Why a name cannot be marked (A4), or null when it can.</summary>
    /// <param name="name">The name.</param>
    /// <param name="features">The map's features: kind and name.</param>
    /// <param name="layoutHasName">Whether the built layout carries the name, or null when the layout did not build.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Refusal(string name, IEnumerable<(string Kind, string? Name)> features, bool? layoutHasName)
    {
        List<string> kinds = [.. features.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).Select(f => f.Kind)];
        if (name.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
        {
            return "RAMP is apron, never movement area: it cannot be marked.";
        }

        if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) || kinds.Contains("runway"))
        {
            return $"{name} is a runway, movement area by definition: it cannot be marked.";
        }

        if (StandOrSpotRefusal(name, kinds) is { } notATaxiway)
        {
            return notATaxiway;
        }

        return layoutHasName == false ? $"{name} is not a taxiway in the layout: a mark would never apply." : null;
    }

    // A stand, helipad or spot name no taxiway shares (OAK's spot W beside taxiway W leaves W markable). A bare number is
    // never taken for a runway, since stands are often numbered (OAK 25).
    private static string? StandOrSpotRefusal(string name, List<string> kinds)
    {
        if (kinds.Contains("taxiway"))
        {
            return null;
        }

        if (kinds.Contains("parking"))
        {
            return $"{name} is a stand, not a taxiway: it cannot be marked.";
        }

        if (kinds.Contains("helipad"))
        {
            return $"{name} is a helipad, not a taxiway: it cannot be marked.";
        }

        return kinds.Contains("spot") ? $"{name} is a spot, not a taxiway: it cannot be marked." : null;
    }

    private static bool Verdict(string name, MovementAreaMark mark, MovementAreaRule rule) =>
        mark switch
        {
            MovementAreaMark.MovementArea => true,
            MovementAreaMark.NonMovement => false,
            _ => IsMovementArea(name, rule),
        };
}
