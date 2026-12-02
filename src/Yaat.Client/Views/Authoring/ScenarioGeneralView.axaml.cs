using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Scenario Editor's General tab over a <see cref="ViewModels.Authoring.ScenarioGeneralViewModel"/>: one scrolling
/// page whose sections (Settings, ATC positions, Initialization triggers, Generators, Strip bays) collapse to a one-line
/// summary, each list a grid of rows edited in place. A text field commits when it loses focus or
/// on Enter: it names its commit command in its Tag. A picker commits through the view model's pick property, which takes
/// only the user's selection.
/// </summary>
public partial class ScenarioGeneralView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="ScenarioGeneralView"/> class.</summary>
    public ScenarioGeneralView()
    {
        InitializeComponent();
        AddHandler(LostFocusEvent, OnFieldLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnFieldKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// Commits the text field of this view that has the keyboard focus, as losing the focus would, so Save and closing take
    /// the text still being typed in; does nothing when no field of this view has it.
    /// </summary>
    public void CommitFocusedField()
    {
        if ((TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused) && this.IsVisualAncestorOf(focused))
        {
            Commit(focused);
        }
    }

    /// <summary>
    /// Goes to the box a live-validation finding is about: expands its section, then (once the section has laid out)
    /// brings the box into view and focuses it: the name, rating, primary airport or student position box, an ATC or
    /// generator row's first input, or the trigger list's first row (its Add button when it has none). A key with no box
    /// here does nothing.
    /// </summary>
    /// <param name="field">The finding's field key, one of <see cref="ScenarioEditFields"/>.</param>
    public void FocusField(string field)
    {
        if (TargetOf(field) is not { } target)
        {
            return;
        }

        target.Section.IsExpanded = true;
        Dispatcher.UIThread.Post(() => FocusNow(target.Find), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Goes to a YAAT-only setting of this tab, as a link of the status bar's YAAT-only list asks: expands its section, then
    /// focuses a VFR arrival or overflight generator row's first input, an arrival generator row's Enabled box, the live
    /// session box, the student lowest position picker or an airport's active-runways box. A target of another list does
    /// nothing.
    /// </summary>
    /// <param name="target">The setting's target.</param>
    public void FocusYaatOnlyPart(YaatOnlyTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.List == YaatOnlyTarget.AircraftGeneratorList)
        {
            int index = target.Index;
            GeneratorsSection.IsExpanded = true;
            Dispatcher.UIThread.Post(() => FocusNow(() => EnabledBoxOf(index)), DispatcherPriority.Loaded);
        }
        else if (target.List is ScenarioYaatOnlyRow.SettingsList or ScenarioYaatOnlyRow.ActiveRunwaysList)
        {
            FocusSidecarField(target);
        }
        else if (target.List is ScenarioEditFields.VfrArrivalGeneratorList or ScenarioEditFields.OverflightGeneratorList)
        {
            FocusField(
                (target.List == ScenarioEditFields.VfrArrivalGeneratorList)
                    ? ScenarioEditFields.VfrArrivalGenerator(target.Index)
                    : ScenarioEditFields.OverflightGenerator(target.Index)
            );
        }
    }

    // A Settings field of a YAAT-only target: the live session box, the lowest position picker, or an airport's runways box.
    private void FocusSidecarField(YaatOnlyTarget target)
    {
        string? field = target.Field;
        Func<Control?> find =
            (target.List == ScenarioYaatOnlyRow.ActiveRunwaysList) ? () => ActiveRunwaysBoxOf(field)
            : (field == ScenarioYaatOnlyRow.LowestPositionField) ? () => LowestPositionPicker
            : () => LiveSessionBox;
        SettingsSection.IsExpanded = true;
        Dispatcher.UIThread.Post(() => FocusNow(find), DispatcherPriority.Loaded);
    }

    // An airport's active-runways box, opening "Other airports" when the box sits there; null when it has none.
    private TextBox? ActiveRunwaysBoxOf(string? airport)
    {
        if (DataContext is not ScenarioGeneralViewModel general)
        {
            return null;
        }

        int index = general.MainActiveRunwayRows.ToList().FindIndex(r => r.Airport == airport);
        if (index >= 0)
        {
            return BoxIn(ActiveRunwaysList, index);
        }

        index = general.OtherActiveRunwayRows.ToList().FindIndex(r => r.Airport == airport);
        if (index < 0)
        {
            return null;
        }

        OtherAirportsSection.IsExpanded = true;
        OtherActiveRunwaysList.UpdateLayout();
        return BoxIn(OtherActiveRunwaysList, index);
    }

    private static TextBox? BoxIn(ItemsControl list, int index) =>
        list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();

    // An arrival generator row's Enabled box; null when the row is not there.
    private CheckBox? EnabledBoxOf(int index) =>
        ArrivalGeneratorList
            .ContainerFromIndex(index)
            ?.GetVisualDescendants()
            .OfType<CheckBox>()
            .FirstOrDefault(c => c.Name == "GeneratorEnabledBox");

    private (Expander Section, Func<Control?> Find)? TargetOf(string field)
    {
        if (ScenarioEditFields.ListItemOf(field) is { } item)
        {
            return ListTargetOf(item.List, item.Index);
        }

        return field switch
        {
            ScenarioEditFields.Name => (SettingsSection, () => NameBox),
            ScenarioEditFields.MinimumRating => (SettingsSection, () => RatingPicker),
            ScenarioEditFields.PrimaryAirport => (SettingsSection, () => AirportPicker.IsVisible ? AirportPicker : AirportBox),
            ScenarioEditFields.StudentPosition => (
                SettingsSection,
                () => StudentPositionPicker.IsVisible ? StudentPositionPicker : StudentPositionBox
            ),
            ScenarioEditFields.StudentLowestPosition => (SettingsSection, () => LowestPositionPicker),
            ScenarioEditFields.Triggers => (TriggersSection, () => FirstInput(TriggerList, 0) ?? AddTriggerButton),
            _ => null,
        };
    }

    private (Expander Section, Func<Control?> Find) ListTargetOf(string list, int index) =>
        list switch
        {
            ScenarioEditFields.AtcList => (AtcSection, () => FirstInput(AtcList, index)),
            ScenarioEditFields.VfrArrivalGeneratorList => (GeneratorsSection, () => FirstInput(VfrArrivalGeneratorList, index)),
            _ => (GeneratorsSection, () => FirstInput(OverflightGeneratorList, index)),
        };

    // The first visible input of a list's row; null when the row is not there.
    private static Control? FirstInput(ItemsControl list, int index) =>
        list.ContainerFromIndex(index)
            ?.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(c => (c is TextBox or ComboBox or CheckBox) && c.IsEffectivelyVisible && c.Focusable);

    private static void FocusNow(Func<Control?> find)
    {
        if (find() is { } box)
        {
            box.BringIntoView();
            box.Focus();
        }
    }

    private static void OnFieldLostFocus(object? sender, FocusChangedEventArgs e) => Commit(e.Source);

    private static void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit(e.Source);
        }
    }

    // Runs the commit command a text field names in its Tag.
    private static void Commit(object? source)
    {
        if ((source is TextBox { Tag: ICommand command }) && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
