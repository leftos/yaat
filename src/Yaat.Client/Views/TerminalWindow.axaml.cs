using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

public partial class TerminalWindow : Window
{
    private readonly WindowGeometryHelper _geometryHelper;

    public TerminalWindow()
        : this(new UserPreferences()) { }

    public TerminalWindow(UserPreferences preferences)
    {
        InitializeComponent();
        _geometryHelper = new WindowGeometryHelper(this, preferences, "Terminal", 700, 400);
        _geometryHelper.Restore();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        if (DataContext is MainViewModel vm)
        {
            CommandInputView? cmdView = this.FindControl<CommandInputView>("CommandInputView");
            if (cmdView is not null && SettingsViewModel.ParseKeybind(vm.Preferences.AircraftSelectKey, out Key key, out KeyModifiers mods))
            {
                cmdView.SetAircraftSelectKeybind(key, mods);
            }
        }
    }

    /// <summary>
    /// Brings this popped-out terminal window forward and focuses its command input. Called by
    /// MainWindow's focus router when the terminal is popped out (the embedded input in MainWindow
    /// is hidden in that state). Automation mode skips the activation and only moves focus.
    /// </summary>
    public void FocusCommandInput()
    {
        if (!AutomationGate.SuppressActivation)
        {
            Activate();
        }
        this.FindControl<CommandInputView>("CommandInputView")?.FocusCommandInput();
    }

    /// <summary>
    /// Brings this popped-out terminal window forward and selects a favorite field in its command input, as
    /// <see cref="FocusCommandInput"/> does for the cursor.
    /// </summary>
    public void SelectCommandInput(int start, int length)
    {
        FocusCommandInput();
        this.FindControl<CommandInputView>("CommandInputView")?.SelectCommandInput(start, length);
    }
}
