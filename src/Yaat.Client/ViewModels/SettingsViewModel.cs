using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Collections;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Client.Services.Speech.Bench;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Client.ViewModels;

public partial class VerbMappingRow : ObservableObject
{
    public required CanonicalCommandType CommandType { get; init; }
    public required string CommandName { get; init; }
    public required string Category { get; init; }
    public required ArgMode ArgMode { get; init; }
    public required string SampleArg { get; init; }

    [ObservableProperty]
    private string _aliases = "";

    [ObservableProperty]
    private string _example = "";

    public List<string> AliasesList => [.. Aliases.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    partial void OnAliasesChanged(string value)
    {
        Example = BuildExample();
    }

    private string BuildExample()
    {
        string primary = AliasesList.Count > 0 ? AliasesList[0] : "";
        return ArgMode switch
        {
            ArgMode.Required => $"{primary} {SampleArg}",
            ArgMode.Optional => $"{primary} [{SampleArg}]",
            _ => primary,
        };
    }
}

public partial class MacroRow : ObservableObject
{
    public Action<MacroRow>? RemoveAction { get; set; }

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string _expansion = "";

    [ObservableProperty]
    private string _preview = "";

    [RelayCommand]
    private void Remove() => RemoveAction?.Invoke(this);

    partial void OnNameChanged(string value)
    {
        UpdatePreview();
    }

    partial void OnExpansionChanged(string value)
    {
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Expansion))
        {
            Preview = "";
            return;
        }

        var def = new MacroDefinition { Name = Name, Expansion = Expansion };
        string baseName = def.BaseName;
        string? validationError = def.Validate();
        IReadOnlyList<string> paramNames = def.ParameterNames;
        string paramHint = paramNames.Count > 0 ? " " + string.Join(" ", paramNames.Select(n => $"&{n}")) : "";
        string warning = validationError is not null ? $" ⚠ {validationError}" : "";
        Preview = $"!{baseName}{paramHint} → {Expansion}{warning}";
    }
}

/// <summary>What a configurable key is for, which decides the combos it accepts and the Settings section that resets it.</summary>
public enum KeybindKind
{
    /// <summary>Fires from any YAAT working window, so a bare key would swallow typing: it needs Ctrl or Alt, or is F1–F24.</summary>
    WindowHotkey,

    /// <summary>Read by the command input only; a bare key is fine.</summary>
    CommandInputKey,

    /// <summary>The global hold-to-talk key; a bare key or a lone modifier is fine.</summary>
    PushToTalk,

    /// <summary>
    /// Read by the Radar only while it has the keyboard focus, where typing goes into the entry: a bare key that types no text,
    /// or the backtick, is fine; a key that types text bare or with Shift alone needs Ctrl or Alt, or an F-key.
    /// </summary>
    RadarKey,
}

/// <summary>
/// One configurable key: its id, the action name Settings shows (and names in a clash), what it does, the other words a
/// Settings search finds it by, what it is for, and how it is read from and written to <see cref="UserPreferences"/>. Its
/// default is what <see cref="Read"/> returns on <see cref="UserPreferences.CreateDefaults"/>.
/// </summary>
public sealed record KeybindDescriptor(
    string Id,
    string Name,
    string Help,
    IReadOnlyList<string> SearchWords,
    KeybindKind Kind,
    Func<UserPreferences, string> Read,
    Action<UserPreferences, string> Write
)
{
    /// <summary>The label its row shows in Settings.</summary>
    public string Label => $"{Name} key:";

    /// <summary>True for every key the Keys section lists; push-to-talk shows in the Speech section instead.</summary>
    public bool InKeysSection => Kind != KeybindKind.PushToTalk;
}

/// <summary>A configurable key's row in Settings: the combo being edited, what its capture button shows, and its clash.</summary>
public sealed partial class KeybindRow : ObservableObject
{
    public const string CapturePrompt = "Press a key combo...";

    private string _combo;

    public KeybindRow(KeybindDescriptor descriptor, string combo, string defaultCombo, Action<KeybindRow> startCapture)
    {
        Descriptor = descriptor;
        _combo = combo;
        _display = SettingsViewModel.KeyComboToDisplay(combo);
        Description = $"{descriptor.Help} Default: {SettingsViewModel.KeyComboToDisplay(defaultCombo)}";
        StartCaptureCommand = new RelayCommand(() => startCapture(this));
    }

    public KeybindDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string Name => Descriptor.Name;
    public KeybindKind Kind => Descriptor.Kind;
    public string Label => Descriptor.Label;
    public string Description { get; }
    public IRelayCommand StartCaptureCommand { get; }

    /// <summary>The combo in <see cref="UserPreferences"/> form (<c>"Ctrl+Shift+L"</c>), written on Apply.</summary>
    public string Combo => _combo;

    /// <summary>What the capture button shows: the combo for display, or the prompt while capturing.</summary>
    [ObservableProperty]
    private string _display;

    /// <summary>"Also used by …" while another row or a fixed chord has the same combo; null otherwise.</summary>
    [ObservableProperty]
    private string? _clashMessage;

    /// <summary>Why the last key pressed during a capture was refused; null otherwise.</summary>
    [ObservableProperty]
    private string? _captureHint;

    public void SetCombo(string combo)
    {
        SetProperty(ref _combo, combo, nameof(Combo));
        Display = SettingsViewModel.KeyComboToDisplay(combo);
        CaptureHint = null;
    }

    public void ShowCapturePrompt() => Display = CapturePrompt;

    public void EndCapture()
    {
        Display = SettingsViewModel.KeyComboToDisplay(_combo);
        CaptureHint = null;
    }
}

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<SettingsViewModel>();

    private readonly UserPreferences _preferences;
    private readonly SpeechSampleStore? _speechSampleStore;

    /// <summary>
    /// The telemetry opt-in as of the last commit (or the window opening), so Apply only touches the store
    /// (clearing anything queued) when the user actually changed it since.
    /// </summary>
    private bool _appliedSpeechTelemetryEnabled;

    /// <summary>The parking call-up interval as of the last commit (or the window opening), so Apply writes it only when edited.</summary>
    private int _appliedSoloParkingInitialCallupIntervalSeconds;

    /// <summary>Each window's always-on-top setting as of the last commit (or the window opening), keyed by window name.</summary>
    private readonly Dictionary<string, bool> _appliedTopmost;

    /// <summary>Fired after each commit (Apply or OK), once every edit is in the preferences.</summary>
    public event Action? Applied;

    /// <summary>
    /// Fired when any visual/display property changes (colors, brightness, tints, font size).
    /// Subscribers can apply the changes live for preview.
    /// </summary>
    public event Action? VisualSettingsChanged;

    private static readonly IReadOnlyList<CommandDefinition> DisplayCommands =
    [
        .. CommandRegistry.All.Values.Where(c => c.Type != CanonicalCommandType.DirectTo),
    ];

    [ObservableProperty]
    private string _userInitials = "";

    [ObservableProperty]
    private string _testCommandInput = "";

    [ObservableProperty]
    private string _testCommandResult = "";

    [ObservableProperty]
    private bool _testCommandIsError;

    [ObservableProperty]
    private bool _isAdminMode;

    [ObservableProperty]
    private string _adminPassword = "";

    [ObservableProperty]
    private bool _autoAcceptEnabled;

    [ObservableProperty]
    private int _autoAcceptDelaySeconds;

    /// <summary>How many backups of a working copy the scenario store keeps per scenario (Scenario Editor section).</summary>
    [ObservableProperty]
    private int _scenarioBackupsKept;

    // What the interval preference held when these values were loaded, so Apply writes it only when edited here.
    private readonly int _openedScenarioMetricsIntervalMinutes;

    /// <summary>The Scenario Metrics window's rate-per-interval bucket width in minutes (Scenario Editor section).</summary>
    [ObservableProperty]
    private int _scenarioMetricsIntervalMinutes;

    // What the N-number finder preferences held when these values were loaded, so Apply writes each only when edited here.
    private readonly int _openedNNumberFinderRadiusNm;
    private readonly int _openedNNumberFinderMaxRows;
    private readonly bool _openedNNumberFinderExcludeHelicopters;

    /// <summary>The N-number finder's radius around the primary airport, NM (Scenario Editor section).</summary>
    [ObservableProperty]
    private int _nNumberFinderRadiusNm;

    /// <summary>The most rows the N-number finder lists (Scenario Editor section).</summary>
    [ObservableProperty]
    private int _nNumberFinderMaxRows;

    /// <summary>Whether the N-number finder hides helicopters (Scenario Editor section).</summary>
    [ObservableProperty]
    private bool _nNumberFinderExcludeHelicopters;

    /// <summary>Whether Apply clears the stored hidden metric cards (Scenario Editor section); Cancel discards it.</summary>
    [ObservableProperty]
    private bool _hiddenMetricCardsReset;

    [ObservableProperty]
    private int _commandRunDelayMinSeconds;

    [ObservableProperty]
    private int _commandRunDelayMaxSeconds;

    [ObservableProperty]
    private int _selectedAutoDeleteIndex;

    /// <summary>Default departure auto-delete distance in nm (1–500, bound to a NumericUpDown); null (blank) keeps departures.</summary>
    [ObservableProperty]
    private decimal? _departureAutoDeleteDistanceNm;

    [ObservableProperty]
    private bool _validateDctFixes;

    /// <summary>The "ERAM field menus" choice, a <see cref="ScopeFieldMenuStyle"/> by index.</summary>
    [ObservableProperty]
    private int _selectedScopeFieldMenuStyleIndex;

    /// <summary>The "STARS field menus" checkbox (<see cref="UserPreferences.ScopeStarsFieldMenus"/>).</summary>
    [ObservableProperty]
    private bool _scopeStarsFieldMenus;

    [ObservableProperty]
    private bool _flashNoLandingClearance;

    [ObservableProperty]
    private bool _showConflictAlerts;

    [ObservableProperty]
    private bool _showTypeMismatchHints;

    [ObservableProperty]
    private bool _showQuickCommandIcons;

    [ObservableProperty]
    private bool _showAtpa;

    [ObservableProperty]
    private bool _showSpeechBubbles;

    [ObservableProperty]
    private bool _mvaHintDefaultApp;

    [ObservableProperty]
    private bool _mvaHintDefaultCtr;

    [ObservableProperty]
    private bool _mvaHintDefaultGnd;

    [ObservableProperty]
    private bool _mvaHintDefaultTwr;

    [ObservableProperty]
    private double _speechBubbleDurationMultiplier;

    [ObservableProperty]
    private bool _showWarningSpeechBubbles;

    [ObservableProperty]
    private bool _speechBubblesStayUntilClicked;

    [ObservableProperty]
    private bool _alwaysShowGroundBubblesOnRadar;

    [ObservableProperty]
    private bool _syncStudentDatablockColors;

    [ObservableProperty]
    private bool _markStudentLimitedDatablocks;

    [ObservableProperty]
    private bool _syncStudentLeaderDirection;

    [ObservableProperty]
    private bool _autoClearedToLandGnd;

    [ObservableProperty]
    private bool _autoClearedToLandTwr;

    [ObservableProperty]
    private bool _autoClearedToLandApp;

    [ObservableProperty]
    private bool _autoClearedToLandCtr;

    [ObservableProperty]
    private int _selectedAutoCrossRunwayModeIndex;

    [ObservableProperty]
    private bool _autoPullUpToParallel;

    [ObservableProperty]
    private bool _autoGoAroundRunwayOccupied;

    [ObservableProperty]
    private bool _autoGoAroundTrafficSpacing;

    [ObservableProperty]
    private bool _autoGoAroundApproachQuality;

    /// <summary>The "Automatic go-arounds" checkboxes as the reasons they set.</summary>
    public AutoGoAroundReasons AutoGoArounds
    {
        get =>
            (AutoGoAroundRunwayOccupied ? AutoGoAroundReasons.RunwayOccupied : AutoGoAroundReasons.None)
            | (AutoGoAroundTrafficSpacing ? AutoGoAroundReasons.TrafficSpacing : AutoGoAroundReasons.None)
            | (AutoGoAroundApproachQuality ? AutoGoAroundReasons.ApproachQuality : AutoGoAroundReasons.None);
        set
        {
            AutoGoAroundRunwayOccupied = (value & AutoGoAroundReasons.RunwayOccupied) != 0;
            AutoGoAroundTrafficSpacing = (value & AutoGoAroundReasons.TrafficSpacing) != 0;
            AutoGoAroundApproachQuality = (value & AutoGoAroundReasons.ApproachQuality) != 0;
        }
    }

    [ObservableProperty]
    private bool _runScenarioStripMoves;

    [ObservableProperty]
    private bool _autoRejectTakeoffOnOccupiedRunway;

    [ObservableProperty]
    private bool _autoArrivalSpacingOnOccupiedRunwayGnd;

    [ObservableProperty]
    private bool _autoArrivalSpacingOnOccupiedRunwayTwr;

    [ObservableProperty]
    private int _selectedVfrCommandsForIfrIndex;

    [ObservableProperty]
    private bool _soloTrainingMode;

    [ObservableProperty]
    private int _soloGoAroundProbabilityPercent;

    /// <summary>Default "Pre-fill traffic advisories" for new solo sessions, a <see cref="SoloAdvisoryPrefill"/> by index.</summary>
    [ObservableProperty]
    private int _selectedSoloAdvisoryPrefillIndex;

    /// <summary>Default "Live advisory check" for new solo sessions.</summary>
    [ObservableProperty]
    private bool _soloAdvisoryLiveCheck;

    /// <summary>Default parking call-up interval for new rooms: 0 (paused) or 10-120 s; stored as a rate percent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoloParkingInitialCallupIntervalLabel))]
    private int _soloParkingInitialCallupIntervalSeconds;

    /// <summary>"Paused" or "Once per N sec", as the session flyout shows the interval.</summary>
    public string SoloParkingInitialCallupIntervalLabel => SoloPacing.FormatParkingInitialCallupInterval(SoloParkingInitialCallupIntervalSeconds);

    /// <summary>Default arrival generator rate for new rooms, 0-100%.</summary>
    [ObservableProperty]
    private int _soloArrivalGeneratorRatePercent;

    [ObservableProperty]
    private bool _rpoShowPilotSpeech;

    [ObservableProperty]
    private bool _pilotVoiceEnabled;

    [ObservableProperty]
    private int _pilotVoiceVolume = 80;

    [ObservableProperty]
    private bool _pilotVoiceRadioFxEnabled = true;

    [ObservableProperty]
    private double _pilotVoiceSpeechRate = UserPreferences.PilotVoiceSpeechRateDefault;

    [ObservableProperty]
    private bool _raiseWindowsTogether;

    [ObservableProperty]
    private bool _discordRichPresenceEnabled;

    [ObservableProperty]
    private bool _clearTerminalOnScenarioLoad;

    [ObservableProperty]
    private bool _mainWindowTopmost;

    [ObservableProperty]
    private bool _groundViewTopmost;

    [ObservableProperty]
    private bool _scopeTopmost;

    [ObservableProperty]
    private bool _dataGridTopmost;

    [ObservableProperty]
    private bool _terminalTopmost;

    [ObservableProperty]
    private bool _vStripsTopmost;

    [ObservableProperty]
    private bool _favoritesPanelTopmost;

    [ObservableProperty]
    private bool _assignmentTintEnabled;

    [ObservableProperty]
    private string _assignmentTintColor = "#00FF00";

    [ObservableProperty]
    private bool _unassignedTintEnabled;

    [ObservableProperty]
    private string _unassignedTintColor = "#888888";

    [ObservableProperty]
    private bool _otherRpoTintEnabled;

    [ObservableProperty]
    private string _otherRpoTintColor = "#FFA500";

    [ObservableProperty]
    private string _selectedColor = "#FFFFFF";

    // Ground view colors
    [ObservableProperty]
    private string _groundBackgroundColor = GroundColorScheme.DefaultBackground;

    [ObservableProperty]
    private string _groundTaxiwayColor = GroundColorScheme.DefaultTaxiway;

    [ObservableProperty]
    private string _groundTaxiLabelColor = GroundColorScheme.DefaultTaxiLabel;

    [ObservableProperty]
    private string _groundRampEdgeColor = GroundColorScheme.DefaultRampEdge;

    [ObservableProperty]
    private string _groundHoldShortColor = GroundColorScheme.DefaultHoldShort;

    [ObservableProperty]
    private string _groundRunwayFillColor = GroundColorScheme.DefaultRunwayFill;

    [ObservableProperty]
    private string _groundRunwayOutlineColor = GroundColorScheme.DefaultRunwayOutline;

    [ObservableProperty]
    private string _groundAircraftColor = GroundColorScheme.DefaultAircraft;

    [ObservableProperty]
    private string _groundDatablockTextColor = GroundColorScheme.DefaultDatablockText;

    [ObservableProperty]
    private int _groundBrightness = GroundColorScheme.DefaultBrightness;

    // Terminal channel colors
    [ObservableProperty]
    private string _terminalCommandColor = TerminalColorScheme.DefaultCommand;

    [ObservableProperty]
    private string _terminalResponseColor = TerminalColorScheme.DefaultResponse;

    [ObservableProperty]
    private string _terminalSystemColor = TerminalColorScheme.DefaultSystem;

    [ObservableProperty]
    private string _terminalSayColor = TerminalColorScheme.DefaultSay;

    [ObservableProperty]
    private string _terminalPilotSpeechColor = TerminalColorScheme.DefaultPilotSpeech;

    [ObservableProperty]
    private string _terminalWarningColor = TerminalColorScheme.DefaultWarning;

    [ObservableProperty]
    private string _terminalErrorColor = TerminalColorScheme.DefaultError;

    [ObservableProperty]
    private string _terminalChatColor = TerminalColorScheme.DefaultChat;

    [ObservableProperty]
    private string _terminalTdlsColor = TerminalColorScheme.DefaultTdls;

    [ObservableProperty]
    private string _terminalStripColor = TerminalColorScheme.DefaultStrip;

    [ObservableProperty]
    private string _terminalControllerSayColor = TerminalColorScheme.DefaultControllerSay;

    [ObservableProperty]
    private string _terminalWhyColor = TerminalColorScheme.DefaultWhy;

    [ObservableProperty]
    private int _groundSatelliteImageBrightness = 50;

    [ObservableProperty]
    private bool _airportEditorShowImagery = true;

    [ObservableProperty]
    private int _airportEditorImageryBrightness = 50;

    [ObservableProperty]
    private int _airportEditorSnapThresholdFt = UserPreferences.DefaultAirportEditorSnapThresholdFt;

    [ObservableProperty]
    private bool _airportEditorSnapTaxiwayVertices = true;

    [ObservableProperty]
    private bool _airportEditorSnapRunwayVertices = true;

    [ObservableProperty]
    private bool _airportEditorSnapParking = true;

    [ObservableProperty]
    private bool _airportEditorSnapSpot = true;

    [ObservableProperty]
    private bool _airportEditorSnapHelipad = true;

    [ObservableProperty]
    private int _groundVideoMapOverlayBrightness = 70;

    [ObservableProperty]
    private int _groundYaatLayoutBrightness = 100;

    [ObservableProperty]
    private int _selectedSignatureHelpPlacementIndex;

    [ObservableProperty]
    private int _selectedRendererModeIndex;

    [ObservableProperty]
    private int _selectedAppThemeIndex;

    [ObservableProperty]
    private int _selectedTdlsThemeIndex;

    /// <summary>
    /// True once this dialog has set the TDLS theme row (the user, restore defaults or an imported bundle, also to the value it
    /// already held), so the row loaded at opening neither commits nor previews over a Facility Menu toggle made while the
    /// dialog is open. Apply commits the row and clears it again.
    /// </summary>
    public bool TdlsThemeChangedInDialog { get; private set; }

    /// <summary>Sets the TDLS theme row on the dialog's behalf, flagging it as a change even when the value does not move.</summary>
    private void SetTdlsThemeRow(int index)
    {
        SelectedTdlsThemeIndex = index;
        TdlsThemeChangedInDialog = true;
    }

    [ObservableProperty]
    private bool _autoExpandSuggestionOnEnter;

    [ObservableProperty]
    private int _dataGridFontSize;

    [ObservableProperty]
    private int _radarDatablockFontSize;

    /// <summary>The "STARS text" choice, a <see cref="ScopeTextStyle"/> by index.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarsScopeTextSizeEnabled))]
    private int _selectedStarsScopeTextStyleIndex;

    /// <summary>The "STARS size" box: the CRC STARS text size (0-6) realistic STARS text draws at.</summary>
    [ObservableProperty]
    private int _starsScopeTextSize;

    /// <summary>The "ERAM text" choice, a <see cref="ScopeTextStyle"/> by index.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEramScopeTextSizeEnabled))]
    private int _selectedEramScopeTextStyleIndex;

    /// <summary>The "ERAM size" box: the CRC ERAM text size (0-4) realistic ERAM text draws at.</summary>
    [ObservableProperty]
    private int _eramScopeTextSize;

    /// <summary>Whether the "STARS size" box is editable: only while STARS text is realistic.</summary>
    public bool IsStarsScopeTextSizeEnabled => SelectedStarsScopeTextStyleIndex == (int)ScopeTextStyle.Realistic;

    /// <summary>Whether the "ERAM size" box is editable: only while ERAM text is realistic.</summary>
    public bool IsEramScopeTextSizeEnabled => SelectedEramScopeTextStyleIndex == (int)ScopeTextStyle.Realistic;

    /// <summary>Instructor TPA Cone half-angle in degrees (2° = CRC-exact needle; larger = wider wedge).</summary>
    [ObservableProperty]
    private double _tpaConeHalfAngleDegrees;

    /// <summary>Scroll-wheel/zoom sensitivity as a percentage (100 = current speed; lower slows trackpad scroll).</summary>
    [ObservableProperty]
    private double _scrollSensitivityPercent;

    [ObservableProperty]
    private int _radarFlyoutFontSize;

    [ObservableProperty]
    private int _groundDatablockFontSize;

    [ObservableProperty]
    private int _groundLabelFontSize;

    [ObservableProperty]
    private int _terminalFontSize;

    [ObservableProperty]
    private int _interfaceFontSize;

    [ObservableProperty]
    private int _stripsZoomPercent;

    /// <summary>The STARS DCB's scale, percent (Settings › Radar › Toolbar Scale).</summary>
    [ObservableProperty]
    private int _starsDcbScalePercent;

    /// <summary>The ERAM Master Toolbar's scale, percent (Settings › Radar › Toolbar Scale).</summary>
    [ObservableProperty]
    private int _eramToolbarScalePercent;

    /// <summary>The classic YAAT Scope bar's scale, percent (Settings › Radar › Toolbar Scale).</summary>
    [ObservableProperty]
    private int _scopeBarScalePercent;

    /// <summary>The three Scope bar scales as the window shows them, for Apply and the live preview.</summary>
    public ScopeBarScales BarScales => new(StarsDcbScalePercent, EramToolbarScalePercent, ScopeBarScalePercent);

    [ObservableProperty]
    private int _tdlsZoomPercent;

    [ObservableProperty]
    private bool _groundHideDataBlocksByDefault;

    [ObservableProperty]
    private bool _groundShowTaxiRouteOnHover;

    [ObservableProperty]
    private bool _groundShowAllTaxiRoutes;

    /// <summary>Blank auto-detects the installed CRC's <c>Aliases</c> folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CrcAliasDirectoryHint))]
    private string _crcAliasDirectory = "";

    /// <summary>Resolved alias folder for the current override, shown under the Settings field.</summary>
    public string CrcAliasDirectoryHint =>
        CrcAliasStore.ResolveDirectory(string.IsNullOrWhiteSpace(CrcAliasDirectory) ? null : CrcAliasDirectory)
        ?? "No CRC installation detected — aliases are unavailable";

    /// <summary>The YAAT source checkout the Airport Editor's Write sidecar writes into; blank for none.</summary>
    [ObservableProperty]
    private string _sidecarCheckoutFolder = "";

    /// <summary>What the chosen checkout folder is, shown under the Settings field: blank, a checkout, or why it is not one.</summary>
    [ObservableProperty]
    private string _sidecarCheckoutFolderHint = SidecarCheckoutNoneHint;

    /// <summary>The hint when no checkout folder is chosen.</summary>
    public const string SidecarCheckoutNoneHint =
        "No folder chosen. The Airport Editor's Write sidecar writes airport sidecars into a YAAT source checkout (a clone of the yaat repository).";

    /// <summary>The hint when the chosen folder is a YAAT source checkout.</summary>
    public const string SidecarCheckoutValidHint = "A YAAT source checkout: Write sidecar writes under src/Yaat.Sim/Data/ARTCCs.";

    [ObservableProperty]
    private bool _isCapturingKey;

    // The folder is checked once per change, not on every read of the hint.
    partial void OnSidecarCheckoutFolderChanged(string value) => SidecarCheckoutFolderHint = SidecarCheckoutHintFor(value);

    private static string SidecarCheckoutHintFor(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return SidecarCheckoutNoneHint;
        }

        return YaatCheckout.Validate(folder).Problem ?? SidecarCheckoutValidHint;
    }

    // Speech recognition settings
    [ObservableProperty]
    private bool _speechEnabled;

    // Overwritten from UserPreferences at load; the initializer only covers the window between
    // construction and load, so point it at the same recommendation the preferences default to.
    [ObservableProperty]
    private string _whisperModelSize = LmKitModelCatalog.RecommendedWhisperId;

    [ObservableProperty]
    private string _llmModelPath = "";

    /// <summary>
    /// Selected LM-Kit Whisper model. Bound to the ItemsSource <see cref="WhisperLmKitModels"/>.
    /// On change, the entry's <see cref="LmKitModelEntry.ModelId"/> is written to
    /// <see cref="WhisperModelSize"/> (which is what <see cref="WhisperSttEngine"/> actually
    /// reads at PTT time). Initialized from the current preference via <see cref="LmKitModelCatalog.FindById"/>;
    /// stays null when the user has configured a custom path / URI not in the catalog.
    /// </summary>
    [ObservableProperty]
    private LmKitModelEntry? _selectedWhisperLmKitModel;

    /// <summary>
    /// Selected LM-Kit LLM model. Bound to the ItemsSource <see cref="LlmLmKitModels"/>. On
    /// change, the entry's <see cref="LmKitModelEntry.ModelId"/> is written to
    /// <see cref="LlmModelPath"/>. Stays null when the user has configured a custom GGUF path
    /// (file or URI) not in the catalog — that's a valid state, not an error.
    /// </summary>
    [ObservableProperty]
    private LmKitModelEntry? _selectedLlmLmKitModel;

    [ObservableProperty]
    private int _llmGpuLayers = -1;

    [ObservableProperty]
    private bool _autoFocusInputAfterSpeech = true;

    [ObservableProperty]
    private bool _speechSampleCaptureEnabled;

    [ObservableProperty]
    private bool _speechTelemetryEnabled;

    [ObservableProperty]
    private int _speechSampleCacheMaxMb = 50;

    /// <summary>The push-to-talk row's button text, for the Speech section's capture button.</summary>
    public string PttKeyDisplay => PttRow.Display;

    /// <summary>The push-to-talk row's clash, shown under the Speech section's capture button.</summary>
    public string? PttKeyClashMessage => PttRow.ClashMessage;

    [ObservableProperty]
    private string _audioInputDevice = "";

    [ObservableProperty]
    private string _audioOutputDevice = "";

    /// <summary>
    /// ComboBox-bound property: <see cref="DefaultAudioDeviceLabel"/> when <see cref="AudioInputDevice"/>
    /// is empty (system default), otherwise the device name. Two-way wrapper so we don't need
    /// Avalonia converters in the axaml.
    /// </summary>
    public string SelectedAudioInputDeviceDisplay
    {
        get => string.IsNullOrEmpty(AudioInputDevice) ? DefaultAudioDeviceLabel : AudioInputDevice;
        set => AudioInputDevice = string.Equals(value, DefaultAudioDeviceLabel, StringComparison.Ordinal) ? string.Empty : value;
    }

    /// <summary>
    /// ComboBox-bound counterpart to <see cref="SelectedAudioInputDeviceDisplay"/> for the
    /// audio output device used by pilot TTS playback and the SAY/warning chime.
    /// </summary>
    public string SelectedAudioOutputDeviceDisplay
    {
        get => string.IsNullOrEmpty(AudioOutputDevice) ? DefaultAudioDeviceLabel : AudioOutputDevice;
        set => AudioOutputDevice = string.Equals(value, DefaultAudioDeviceLabel, StringComparison.Ordinal) ? string.Empty : value;
    }

    partial void OnAudioInputDeviceChanged(string value)
    {
        // Keep the ComboBox in sync when AudioInputDevice changes from other code paths (e.g.
        // the ctor loading the saved value from prefs).
        OnPropertyChanged(nameof(SelectedAudioInputDeviceDisplay));
    }

    partial void OnAudioOutputDeviceChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedAudioOutputDeviceDisplay));
    }

    private KeybindRow? _captureRow;

    /// <summary>
    /// LM-Kit STT model catalog, built at runtime from <see cref="LMKit.Model.ModelCard.GetPredefinedModelCards"/>.
    /// Each entry is an <see cref="LmKitModelEntry"/> with observable download state so the
    /// per-row Download button + status text stays in sync without extra change-notification plumbing.
    /// </summary>
    /// <remarks>
    /// Starts empty and is filled by <see cref="LoadModelCatalogsAsync"/> — never at construction.
    /// Building the catalog resolves the recommended entry's size from its remote URI, which LM-Kit
    /// does sync-over-async; doing that on the UI thread deadlocks the app permanently.
    /// </remarks>
    public ObservableCollection<LmKitModelEntry> WhisperLmKitModels { get; } = [];

    /// <summary>LM-Kit LLM model catalog. Same shape as <see cref="WhisperLmKitModels"/> but filtered for instruction-following models.</summary>
    public ObservableCollection<LmKitModelEntry> LlmLmKitModels { get; } = [];

    /// <summary>
    /// Snapshot of GPUs LM-Kit can see at the time the Settings window opened. Used by the
    /// Acceleration panel to tell the user whether the heavy <see cref="LmKitModelTier.Best"/>
    /// models will actually accelerate. Resolved by <see cref="LoadModelCatalogsAsync"/> rather than
    /// at construction: <see cref="LmKitGpuDetector.Detect"/> initializes the CUDA / Vulkan loader on
    /// first call, which is unbounded work that must stay off the UI thread.
    /// </summary>
    [ObservableProperty]
    private LmKitGpuSnapshot _lmKitGpuSnapshot = LmKitGpuSnapshot.Pending;

    /// <summary>
    /// Runtime-installer for the LM-Kit CUDA 13 backend. The backend is no longer bundled into
    /// the Windows installer (it weighed ~700 MB) so users who want NVIDIA GPU acceleration opt
    /// in from the Acceleration panel here. Observable state drives the button label, progress
    /// bar, and status text. Null on non-Windows platforms — the Acceleration panel binds a
    /// separate <c>IsVisible</c> flag so the section hides entirely elsewhere.
    /// </summary>
    public CudaBackendInstaller? CudaBackend { get; } = CudaBackendInstaller.IsPlatformSupported ? new CudaBackendInstaller() : null;

    /// <summary>True when the CUDA download path is available on this host (Windows x64 only).
    /// Bound by the Acceleration panel to hide the whole section on Linux/macOS where LM-Kit
    /// uses Vulkan/Metal automatically.</summary>
    public bool IsCudaBackendSupported => CudaBackend is not null;

    /// <summary>
    /// Runtime installer for the Piper voice pack used by solo-training pilot TTS. Unlike the
    /// CUDA backend, this is cross-platform and always visible because sherpa-onnx consumes the
    /// same archive layout on every desktop OS.
    /// </summary>
    public PiperVoiceInstaller PiperVoice { get; } = new();

    /// <summary>
    /// Available audio input device names. First entry is always the <see cref="DefaultAudioDeviceLabel"/>
    /// sentinel which maps to an empty <see cref="UserPreferences.AudioInputDevice"/> (meaning "use
    /// system default"). Enumerated once at Settings open via <see cref="AudioCaptureService.ListInputDevices"/>;
    /// when the service is null (designer / standalone open with no MainViewModel) the list contains
    /// only the default entry.
    /// </summary>
    public IReadOnlyList<string> AudioInputDevices { get; }

    /// <summary>
    /// Available audio output device names. Same structure as <see cref="AudioInputDevices"/>, but
    /// drives the new Audio tab's "Output device" ComboBox; the selected value applies to pilot
    /// TTS playback and the SAY/warning chime.
    /// </summary>
    public IReadOnlyList<string> AudioOutputDevices { get; }

    public const string DefaultAudioDeviceLabel = "(System default)";

    public static IReadOnlyList<string> AutoDeleteOptions { get; } = ["Use Scenario Setting", "Never", "On Landing", "On Parking"];
    public static IReadOnlyList<string> SignatureHelpPlacementOptions { get; } = ["Above", "Below"];

    // Order must match the AppThemeMode enum (Dark, Light, System) — SelectedAppThemeIndex maps directly to the enum value.
    public static IReadOnlyList<string> AppThemeOptions { get; } = ["Dark", "Light", "Match system"];

    // Order must match the TdlsThemeMode enum (FollowApp, Light, Dark) — SelectedTdlsThemeIndex maps directly to the enum value.
    public static IReadOnlyList<string> TdlsThemeOptions { get; } = ["Follow app theme", "Light", "Dark"];

    // Order must match the RendererMode enum (Auto, Metal, OpenGl, Software) — SelectedRendererModeIndex
    // maps directly to the enum value. Only shown on macOS (IsMacOs), where the choice has an effect.
    public static IReadOnlyList<string> RendererModeOptions { get; } = ["Automatic (recommended)", "Metal", "OpenGL", "Software"];

    // Order must match the AutoCrossRunwayMode enum (Off, All, InactiveOnly) — SelectedAutoCrossRunwayModeIndex and the session
    // flyout's SessionAutoCrossRunwayModeIndex map directly to the enum value.
    public static IReadOnlyList<string> AutoCrossRunwayModeOptions { get; } = ["Off", "All runways", "Inactive runways only"];

    // Order must match the VfrCommandsForIfr enum (None, EnterFinalOnly, All) —
    // SelectedVfrCommandsForIfrIndex maps directly to the enum value.
    public static IReadOnlyList<string> VfrCommandsForIfrOptions { get; } =
    ["Never — require CIFR first", "Enter final (EF) only", "All VFR commands"];

    // Indexed by the SoloAdvisoryPrefill value, so SelectedSoloAdvisoryPrefillIndex maps directly to the enum.
    public static IReadOnlyList<string> SoloAdvisoryPrefillOptions => SoloAdvisoryPrefillLabels.Options;

    // Indexed by the ScopeFieldMenuStyle value, so SelectedScopeFieldMenuStyleIndex maps directly to the enum.
    public static IReadOnlyList<string> ScopeFieldMenuStyleOptions => ScopeFieldMenuStyleLabels.Options;

    // Indexed by the ScopeTextStyle value, so the STARS and ERAM text style indices map directly to the enum.
    public static IReadOnlyList<string> ScopeTextStyleOptions => ScopeTextStyleLabels.Options;

    public bool IsMacOs { get; } = OperatingSystem.IsMacOS();

    public ObservableCollection<VerbMappingRow> VerbMappings { get; } = [];
    public DataGridCollectionView GroupedVerbMappings { get; }
    public ObservableCollection<MacroRow> MacroRows { get; } = [];

    public SettingsViewModel()
        : this(new UserPreferences(), audioCapture: null, speechSampleStore: null, NewOwnedSttDownloads(), ownsSttDownloads: true, sttBench: null) { }

    public SettingsViewModel(UserPreferences preferences)
        : this(preferences, audioCapture: null, speechSampleStore: null, NewOwnedSttDownloads(), ownsSttDownloads: true, sttBench: null) { }

    public SettingsViewModel(UserPreferences preferences, AudioCaptureService? audioCapture)
        : this(preferences, audioCapture, speechSampleStore: null, NewOwnedSttDownloads(), ownsSttDownloads: true, sttBench: null) { }

    /// <summary>Builds the view model over the preferences it edits.</summary>
    /// <param name="preferences">The preferences OK and Apply write.</param>
    /// <param name="audioCapture">The microphone capture the audio sections list devices from; null when there is none.</param>
    /// <param name="speechSampleStore">The store of saved speech samples; null when there is none.</param>
    /// <param name="sttDownloads">The app-lifetime speech-recognition downloads; the caller keeps and disposes them.</param>
    /// <param name="sttBench">The app-lifetime speech benchmark the Speech section summarises; null hides the benchmark row.</param>
    public SettingsViewModel(
        UserPreferences preferences,
        AudioCaptureService? audioCapture,
        SpeechSampleStore? speechSampleStore,
        SttDownloads sttDownloads,
        SttBenchService? sttBench
    )
        : this(preferences, audioCapture, speechSampleStore, sttDownloads, ownsSttDownloads: false, sttBench) { }

    private SettingsViewModel(
        UserPreferences preferences,
        AudioCaptureService? audioCapture,
        SpeechSampleStore? speechSampleStore,
        SttDownloads sttDownloads,
        bool ownsSttDownloads,
        SttBenchService? sttBench
    )
    {
        _preferences = preferences;
        _speechSampleStore = speechSampleStore;
        _sttDownloads = sttDownloads;
        _ownsSttDownloads = ownsSttDownloads;
        _sttBench = sttBench;

        // Enumerate available audio input/output devices if we have an AudioCaptureService instance
        // (passed in by MainWindow when opening Settings). Always include the system-default
        // sentinel as the first entry so the user can go back to "use whatever the OS decides".
        var inputDevices = new List<string> { DefaultAudioDeviceLabel };
        var outputDevices = new List<string> { DefaultAudioDeviceLabel };
        if (audioCapture is not null)
        {
            foreach ((int _, string? name) in audioCapture.ListInputDevices())
            {
                if (!inputDevices.Contains(name, StringComparer.Ordinal))
                {
                    inputDevices.Add(name);
                }
            }

            foreach ((int _, string? name) in audioCapture.ListOutputDevices())
            {
                if (!outputDevices.Contains(name, StringComparer.Ordinal))
                {
                    outputDevices.Add(name);
                }
            }
        }

        AudioInputDevices = inputDevices;
        AudioOutputDevices = outputDevices;
        GroupedVerbMappings = new DataGridCollectionView(VerbMappings);
        GroupedVerbMappings.GroupDescriptions.Add(new DataGridPathGroupDescription("Category"));
        AvailableQuickCommandCatalogEntries = new(_availableQuickCommandCatalogEntries);
        LoadFromScheme(_preferences.CommandScheme);
        _userInitials = _preferences.UserInitials;
        _isAdminMode = _preferences.IsAdminMode;
        _adminPassword = _preferences.AdminPassword;
        _autoAcceptEnabled = _preferences.AutoAcceptEnabled;
        _autoAcceptDelaySeconds = _preferences.AutoAcceptDelaySeconds;
        _scenarioBackupsKept = _preferences.ScenarioBackupsKept;
        _scenarioMetricsIntervalMinutes = _preferences.ScenarioMetricsIntervalMinutes;
        _openedScenarioMetricsIntervalMinutes = _scenarioMetricsIntervalMinutes;
        _nNumberFinderRadiusNm = _preferences.NNumberFinderRadiusNm;
        _openedNNumberFinderRadiusNm = _nNumberFinderRadiusNm;
        _nNumberFinderMaxRows = _preferences.NNumberFinderMaxRows;
        _openedNNumberFinderMaxRows = _nNumberFinderMaxRows;
        _nNumberFinderExcludeHelicopters = _preferences.NNumberFinderExcludeHelicopters;
        _openedNNumberFinderExcludeHelicopters = _nNumberFinderExcludeHelicopters;
        _commandRunDelayMinSeconds = _preferences.CommandRunDelayMinSeconds;
        _commandRunDelayMaxSeconds = _preferences.CommandRunDelayMaxSeconds;
        _selectedAutoDeleteIndex = AutoDeleteOverrideToIndex(_preferences.AutoDeleteOverride);
        _departureAutoDeleteDistanceNm = _preferences.DepartureAutoDeleteDistanceNm is { } distanceNm ? (decimal)distanceNm : null;
        _validateDctFixes = _preferences.ValidateDctFixes;
        _selectedScopeFieldMenuStyleIndex = (int)_preferences.ScopeFieldMenuStyle;
        _scopeStarsFieldMenus = _preferences.ScopeStarsFieldMenus;
        _flashNoLandingClearance = _preferences.FlashNoLandingClearance;
        _showConflictAlerts = _preferences.ShowConflictAlerts;
        _showTypeMismatchHints = _preferences.ShowTypeMismatchHints;
        _showQuickCommandIcons = _preferences.ShowQuickCommandIcons;
        _showAtpa = _preferences.ShowAtpa;
        _showSpeechBubbles = _preferences.ShowSpeechBubbles;
        _mvaHintDefaultApp = _preferences.MvaHintDefaultApp;
        _mvaHintDefaultCtr = _preferences.MvaHintDefaultCtr;
        _mvaHintDefaultGnd = _preferences.MvaHintDefaultGnd;
        _mvaHintDefaultTwr = _preferences.MvaHintDefaultTwr;
        _speechBubbleDurationMultiplier = _preferences.SpeechBubbleDurationMultiplier;
        _showWarningSpeechBubbles = _preferences.ShowWarningSpeechBubbles;
        _speechBubblesStayUntilClicked = _preferences.SpeechBubblesStayUntilClicked;
        _alwaysShowGroundBubblesOnRadar = _preferences.AlwaysShowGroundBubblesOnRadar;
        _syncStudentDatablockColors = _preferences.SyncStudentDatablockColors;
        _markStudentLimitedDatablocks = _preferences.MarkStudentLimitedDatablocks;
        _syncStudentLeaderDirection = _preferences.SyncStudentLeaderDirection;
        _autoClearedToLandGnd = _preferences.AutoClearedToLandGnd;
        _autoClearedToLandTwr = _preferences.AutoClearedToLandTwr;
        _autoClearedToLandApp = _preferences.AutoClearedToLandApp;
        _autoClearedToLandCtr = _preferences.AutoClearedToLandCtr;
        _selectedAutoCrossRunwayModeIndex = (int)_preferences.AutoCrossRunwayMode;
        _autoPullUpToParallel = _preferences.AutoPullUpToParallel;
        _autoGoAroundRunwayOccupied = (_preferences.AutoGoArounds & AutoGoAroundReasons.RunwayOccupied) != 0;
        _autoGoAroundTrafficSpacing = (_preferences.AutoGoArounds & AutoGoAroundReasons.TrafficSpacing) != 0;
        _autoGoAroundApproachQuality = (_preferences.AutoGoArounds & AutoGoAroundReasons.ApproachQuality) != 0;
        _runScenarioStripMoves = _preferences.RunScenarioStripMoves;
        _autoRejectTakeoffOnOccupiedRunway = _preferences.AutoRejectTakeoffOnOccupiedRunway;
        _autoArrivalSpacingOnOccupiedRunwayGnd = _preferences.AutoArrivalSpacingOnOccupiedRunwayGnd;
        _autoArrivalSpacingOnOccupiedRunwayTwr = _preferences.AutoArrivalSpacingOnOccupiedRunwayTwr;
        _selectedVfrCommandsForIfrIndex = (int)_preferences.VfrCommandsForIfr;
        _soloTrainingMode = _preferences.SoloTrainingMode;
        _soloGoAroundProbabilityPercent = _preferences.SoloGoAroundProbabilityPercent;
        _soloParkingInitialCallupIntervalSeconds = SoloPacing.ParkingInitialCallupRateToIntervalSeconds(
            _preferences.SoloParkingInitialCallupRatePercent
        );
        _appliedSoloParkingInitialCallupIntervalSeconds = _soloParkingInitialCallupIntervalSeconds;
        _soloArrivalGeneratorRatePercent = _preferences.SoloArrivalGeneratorRatePercent;
        _selectedSoloAdvisoryPrefillIndex = (int)_preferences.SoloAdvisoryPrefill;
        _soloAdvisoryLiveCheck = _preferences.SoloAdvisoryLiveCheck;
        _rpoShowPilotSpeech = _preferences.RpoShowPilotSpeech;
        _pilotVoiceEnabled = _preferences.PilotVoiceEnabled;
        _pilotVoiceVolume = _preferences.PilotVoiceVolume;
        _pilotVoiceRadioFxEnabled = _preferences.PilotVoiceRadioFxEnabled;
        _pilotVoiceSpeechRate = _preferences.PilotVoiceSpeechRate;
        var keyDefaults = UserPreferences.CreateDefaults();
        KeybindRows = [.. KeybindDescriptors.Select(d => new KeybindRow(d, d.Read(_preferences), d.Read(keyDefaults), StartKeyCaptureFor))];
        KeysSectionKeybindRows = [.. KeybindRows.Where(r => r.Descriptor.InKeysSection)];
        PttRow = KeybindRows.Single(r => r.Kind == KeybindKind.PushToTalk);
        DialectRow = KeybindRows.Single(r => r.Id == DialectRowId);
        _dialectKeyIsDefault = _preferences.DialectKeySetting.Length == 0;
        PttRow.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(KeybindRow.Display))
            {
                OnPropertyChanged(nameof(PttKeyDisplay));
            }
            else if (e.PropertyName == nameof(KeybindRow.ClashMessage))
            {
                OnPropertyChanged(nameof(PttKeyClashMessage));
            }
        };
        RecomputeKeybindClashes();
        _speechEnabled = _preferences.SpeechEnabled;
        _whisperModelSize = _preferences.WhisperModelSize;
        _llmModelPath = _preferences.LlmModelPath;
        _llmGpuLayers = _preferences.LlmGpuLayers;
        _autoFocusInputAfterSpeech = _preferences.AutoFocusInputAfterSpeech;
        _speechSampleCaptureEnabled = _preferences.SpeechSampleCaptureEnabled;
        _speechSampleCacheMaxMb = _preferences.SpeechSampleCacheMaxMb;
        _speechTelemetryEnabled = _preferences.SpeechTelemetryEnabled;
        _appliedSpeechTelemetryEnabled = _preferences.SpeechTelemetryEnabled;
        SttModelCards = BuildSttModelCards(sttDownloads, keyDefaults.SttEngine);
        _selectedSttModelCard = SttModelCards.FirstOrDefault(c => c.Engine == _preferences.SttEngine);
        _selectedSttMode = _preferences.SttMode;
        _selectedSttDevice = _preferences.SttDevice;
        GpuRuntime = (sttDownloads.Gpu is { } gpu) ? UiThreadMirror.Of(gpu, a => Dispatcher.UIThread.Post(a)) : null;
        _isGpuRuntimeRemovalScheduled = sttDownloads.Gpu?.IsRemovalScheduled ?? false;
        _gpuRuntimeRemovalText = _isGpuRuntimeRemovalScheduled ? GpuRuntimeRemovalScheduledText : "";
        WatchSttDownloads();
        SherpaNativeLoader.CpuFallbackReasonChanged += OnCpuFallbackReasonChanged;
        _sttBench?.Changed += OnSttBenchChanged;
        RefreshBenchmark();

        _audioInputDevice = _preferences.AudioInputDevice;
        _audioOutputDevice = _preferences.AudioOutputDevice;
        _raiseWindowsTogether = _preferences.RaiseWindowsTogether;
        _discordRichPresenceEnabled = _preferences.DiscordRichPresenceEnabled;
        _clearTerminalOnScenarioLoad = _preferences.ClearTerminalOnScenarioLoad;
        LoadSoundCues();
        _mainWindowTopmost = _preferences.MainWindowGeometry?.IsTopmost ?? false;
        _groundViewTopmost = _preferences.GroundViewWindowGeometry?.IsTopmost ?? false;
        _scopeTopmost = _preferences.GetWindowGeometry(MainViewModel.ScopeViewKey)?.IsTopmost ?? false;
        _dataGridTopmost = _preferences.DataGridWindowGeometry?.IsTopmost ?? false;
        _terminalTopmost = _preferences.TerminalWindowGeometry?.IsTopmost ?? false;
        _vStripsTopmost = _preferences.GetWindowGeometry("VStripsView")?.IsTopmost ?? false;
        _favoritesPanelTopmost = _preferences.GetWindowGeometry("FavoritesPanel")?.IsTopmost ?? false;
        _appliedTopmost = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["Main"] = _mainWindowTopmost,
            ["GroundView"] = _groundViewTopmost,
            [MainViewModel.ScopeViewKey] = _scopeTopmost,
            ["DataGrid"] = _dataGridTopmost,
            ["Terminal"] = _terminalTopmost,
            ["VStripsView"] = _vStripsTopmost,
            ["FavoritesPanel"] = _favoritesPanelTopmost,
        };
        _assignmentTintEnabled = _preferences.AssignmentTintEnabled;
        _assignmentTintColor = _preferences.AssignmentTintColor;
        _unassignedTintEnabled = _preferences.UnassignedTintEnabled;
        _unassignedTintColor = _preferences.UnassignedTintColor;
        _otherRpoTintEnabled = _preferences.OtherRpoTintEnabled;
        _otherRpoTintColor = _preferences.OtherRpoTintColor;
        _selectedColor = _preferences.SelectedColor;
        GroundColorScheme groundColors = _preferences.GroundColors;
        _groundBackgroundColor = groundColors.Background;
        _groundTaxiwayColor = groundColors.Taxiway;
        _groundTaxiLabelColor = groundColors.TaxiLabel;
        _groundRampEdgeColor = groundColors.RampEdge;
        _groundHoldShortColor = groundColors.HoldShort;
        _groundRunwayFillColor = groundColors.RunwayFill;
        _groundRunwayOutlineColor = groundColors.RunwayOutline;
        _groundAircraftColor = groundColors.Aircraft;
        _groundDatablockTextColor = groundColors.DatablockText;
        _groundBrightness = groundColors.Brightness;
        TerminalColorScheme terminalColors = _preferences.TerminalColors;
        _terminalCommandColor = terminalColors.Command;
        _terminalResponseColor = terminalColors.Response;
        _terminalSystemColor = terminalColors.System;
        _terminalSayColor = terminalColors.Say;
        _terminalPilotSpeechColor = terminalColors.PilotSpeech;
        _terminalWarningColor = terminalColors.Warning;
        _terminalErrorColor = terminalColors.Error;
        _terminalChatColor = terminalColors.Chat;
        _terminalTdlsColor = terminalColors.Tdls;
        _terminalStripColor = terminalColors.Strip;
        _terminalControllerSayColor = terminalColors.ControllerSay;
        _terminalWhyColor = terminalColors.Why;
        _groundSatelliteImageBrightness = _preferences.GroundSatelliteImageBrightness;
        _airportEditorShowImagery = _preferences.AirportEditorShowImagery;
        _airportEditorImageryBrightness = _preferences.AirportEditorImageryBrightness;
        _airportEditorSnapThresholdFt = _preferences.AirportEditorSnapThresholdFt;
        _airportEditorSnapTaxiwayVertices = _preferences.AirportEditorSnapTaxiwayVertices;
        _airportEditorSnapRunwayVertices = _preferences.AirportEditorSnapRunwayVertices;
        _airportEditorSnapParking = _preferences.AirportEditorSnapParking;
        _airportEditorSnapSpot = _preferences.AirportEditorSnapSpot;
        _airportEditorSnapHelipad = _preferences.AirportEditorSnapHelipad;
        _groundVideoMapOverlayBrightness = _preferences.GroundVideoMapOverlayBrightness;
        _groundYaatLayoutBrightness = _preferences.GroundYaatLayoutBrightness;
        _selectedSignatureHelpPlacementIndex = _preferences.SignatureHelpPlacement == "Below" ? 1 : 0;
        _selectedRendererModeIndex = (int)_preferences.RendererMode;
        _selectedAppThemeIndex = (int)_preferences.AppTheme;
        _selectedTdlsThemeIndex = (int)_preferences.TdlsTheme;
        _autoExpandSuggestionOnEnter = _preferences.AutoExpandSuggestionOnEnter;
        _dataGridFontSize = _preferences.DataGridFontSize;
        _radarDatablockFontSize = _preferences.RadarDatablockFontSize;
        _selectedStarsScopeTextStyleIndex = (int)_preferences.StarsScopeTextStyle;
        _starsScopeTextSize = _preferences.StarsScopeTextSize;
        _selectedEramScopeTextStyleIndex = (int)_preferences.EramScopeTextStyle;
        _eramScopeTextSize = _preferences.EramScopeTextSize;
        _radarFlyoutFontSize = _preferences.RadarFlyoutFontSize;
        _tpaConeHalfAngleDegrees = _preferences.TpaConeHalfAngleDegrees;
        _scrollSensitivityPercent = _preferences.ScrollSensitivity * 100.0;
        _groundDatablockFontSize = _preferences.GroundDatablockFontSize;
        _groundLabelFontSize = _preferences.GroundLabelFontSize;
        _terminalFontSize = _preferences.TerminalFontSize;
        _interfaceFontSize = _preferences.InterfaceFontSize;
        _stripsZoomPercent = _preferences.StripsZoomPercent;
        _tdlsZoomPercent = _preferences.TdlsZoomPercent;
        _starsDcbScalePercent = _preferences.StarsDcbScalePercent;
        _eramToolbarScalePercent = _preferences.EramToolbarScalePercent;
        _scopeBarScalePercent = _preferences.ScopeBarScalePercent;
        _groundHideDataBlocksByDefault = _preferences.GroundHideDataBlocksByDefault;
        _groundShowTaxiRouteOnHover = _preferences.GroundShowTaxiRouteOnHover;
        _groundShowAllTaxiRoutes = _preferences.GroundShowAllTaxiRoutes;
        _crcAliasDirectory = _preferences.CrcAliasDirectory ?? "";
        _sidecarCheckoutFolder = _preferences.SidecarCheckoutFolder ?? "";
        _sidecarCheckoutFolderHint = SidecarCheckoutHintFor(_sidecarCheckoutFolder);
        LoadMacros();
        LoadQuickCommandLists();
    }

    /// <summary>
    /// Populates the LM-Kit model pickers and the GPU acceleration panel. Started by the Settings
    /// window right after construction and awaited directly by tests.
    ///
    /// Every LM-Kit call here runs inside <see cref="Task.Run(Action)"/>, and that placement is the
    /// whole point rather than an optimization: building the Whisper catalog resolves the recommended
    /// entry's file size from its HuggingFace URI, and LM-Kit performs that resolve sync-over-async.
    /// Called on the UI thread it captures the <c>AvaloniaSynchronizationContext</c>, then blocks that
    /// same thread waiting for a continuation only that thread can run — a permanent freeze of the
    /// whole app the moment Settings opens. On a thread pool thread there is no captured context, so
    /// the continuation runs freely.
    ///
    /// Never throws: a catalog that fails to build leaves the pickers empty rather than taking the
    /// window down, which matters because the window fires this without awaiting it.
    /// </summary>
    public async Task LoadModelCatalogsAsync()
    {
        try
        {
            ObservableCollection<LmKitModelEntry> whisper = await Task.Run(LmKitModelCatalog.BuildWhisperCatalog).ConfigureAwait(true);
            ObservableCollection<LmKitModelEntry> llm = await Task.Run(LmKitModelCatalog.BuildLlmCatalog).ConfigureAwait(true);
            LmKitGpuSnapshot gpus = await Task.Run(LmKitGpuDetector.Detect).ConfigureAwait(true);

            foreach (LmKitModelEntry? entry in whisper)
            {
                WhisperLmKitModels.Add(entry);
            }
            foreach (LmKitModelEntry? entry in llm)
            {
                LlmLmKitModels.Add(entry);
            }
            LmKitGpuSnapshot = gpus;

            // Resolve catalog selections from the saved preferences. FindById returns null when the
            // user has typed a custom file path or URI not in the catalog — the selection handlers
            // ignore null, so the dropdown stays unselected rather than silently overriding their
            // choice. Selecting by id means the handlers write back the id we just matched on, which
            // at most normalizes its casing to the catalog's.
            SelectedWhisperLmKitModel = LmKitModelCatalog.FindById(WhisperLmKitModels, WhisperModelSize);
            SelectedLlmLmKitModel = LmKitModelCatalog.FindById(LlmLmKitModels, LlmModelPath);
        }
        catch (Exception ex)
        {
            Log.FailedToLoadTheLMKit(ex);
        }
    }

    partial void OnUserInitialsChanged(string value)
    {
        var upper = value.ToUpperInvariant();
        if (upper != value)
        {
            UserInitials = upper;
        }
    }

    partial void OnSpeechTelemetryEnabledChanged(bool value)
    {
        // Telemetry has nothing to upload without local capture, so ticking its box ticks the other one.
        if (value)
        {
            SpeechSampleCaptureEnabled = true;
        }
    }

    /// <summary>
    /// Commits every edit to the preferences without closing the window; callable as often as the user presses
    /// Apply. Raises <see cref="Applied"/> afterwards so the host refreshes the live views.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        // The window's OK and Apply handlers call Execute, which does not consult CanExecute.
        if (!CanApply)
        {
            return;
        }

        // Every setter below saves; the deferral writes the preferences file once.
        using (_preferences.DeferSave())
        {
            ApplyCommandsAndScenarioDefaults();
            ApplySpeechAndWindows();
            ApplyColorsAndDisplay();
            SaveMacros();
            ApplyQuickCommandLists();
            ApplyStagedFavoritesWrites();
            ApplyStagedLayouts();
        }

        // The row and the saved preference agree now, so a later Facility Menu toggle stands through the next Apply and preview.
        TdlsThemeChangedInDialog = false;

        Applied?.Invoke();
    }

    private void ApplyCommandsAndScenarioDefaults()
    {
        CommandScheme scheme = BuildSchemeFromRows();
        _preferences.SetCommandScheme(scheme);
        _preferences.SetUserInitials(UserInitials);
        _preferences.SetAdminSettings(IsAdminMode, AdminPassword);
        _preferences.SetAutoAcceptSettings(AutoAcceptEnabled, AutoAcceptDelaySeconds);
        _preferences.SetScenarioBackupsKept(ScenarioBackupsKept);
        if (ScenarioMetricsIntervalMinutes != _openedScenarioMetricsIntervalMinutes)
        {
            _preferences.SetScenarioMetricsIntervalMinutes(ScenarioMetricsIntervalMinutes);
        }

        ApplyNNumberFinder();
        if (HiddenMetricCardsReset)
        {
            _preferences.SetScenarioMetricsHiddenCards([]);
            HiddenMetricCardsReset = false;
        }
        _preferences.SetCommandRunDelay(CommandRunDelayMinSeconds, CommandRunDelayMaxSeconds);
        _preferences.SetAutoDeleteOverride(IndexToAutoDeleteOverride(SelectedAutoDeleteIndex));
        _preferences.SetDepartureAutoDeleteDistanceNm(DepartureAutoDeleteDistanceNm is { } distanceNm ? (double)distanceNm : null);
        _preferences.SetValidateDctFixes(ValidateDctFixes);
        _preferences.SetRpoShowPilotSpeech(RpoShowPilotSpeech);
        _preferences.SetSoloTrainingMode(SoloTrainingMode);
        _preferences.SetSoloGoAroundProbabilityGlobal(SoloGoAroundProbabilityPercent);
        ApplySoloPacingIfChanged();
        _preferences.SetSoloAdvisorySettings((SoloAdvisoryPrefill)SelectedSoloAdvisoryPrefillIndex, SoloAdvisoryLiveCheck);
        _preferences.SetPilotVoiceSettings(PilotVoiceEnabled, PilotVoiceVolume, PilotVoiceRadioFxEnabled, PilotVoiceSpeechRate);
        _preferences.SetScopeFieldMenuStyle((ScopeFieldMenuStyle)SelectedScopeFieldMenuStyleIndex);
        _preferences.SetScopeStarsFieldMenus(ScopeStarsFieldMenus);
        _preferences.SetFlashNoLandingClearance(FlashNoLandingClearance);
        _preferences.SetShowConflictAlerts(ShowConflictAlerts);
        _preferences.SetShowTypeMismatchHints(ShowTypeMismatchHints);
        _preferences.SetShowQuickCommandIcons(ShowQuickCommandIcons);
        _preferences.SetShowAtpa(ShowAtpa);
        _preferences.SetShowSpeechBubbles(ShowSpeechBubbles);
        _preferences.SetMvaHintDefaults(MvaHintDefaultApp, MvaHintDefaultCtr, MvaHintDefaultGnd, MvaHintDefaultTwr);
        _preferences.SetSpeechBubbleDurationMultiplier(SpeechBubbleDurationMultiplier);
        _preferences.SetShowWarningSpeechBubbles(ShowWarningSpeechBubbles);
        _preferences.SetSpeechBubblesStayUntilClicked(SpeechBubblesStayUntilClicked);
        _preferences.SetAlwaysShowGroundBubblesOnRadar(AlwaysShowGroundBubblesOnRadar);
        _preferences.SetSyncStudentDatablockColors(SyncStudentDatablockColors);
        _preferences.SetMarkStudentLimitedDatablocks(MarkStudentLimitedDatablocks);
        _preferences.SetSyncStudentLeaderDirection(SyncStudentLeaderDirection);
        _preferences.SetTpaConeHalfAngleDegrees(TpaConeHalfAngleDegrees);
        _preferences.SetScrollSensitivity(ScrollSensitivityPercent / 100.0);
        _preferences.SetSimulationShortcuts(
            AutoClearedToLandGnd,
            AutoClearedToLandTwr,
            AutoClearedToLandApp,
            AutoClearedToLandCtr,
            (AutoCrossRunwayMode)SelectedAutoCrossRunwayModeIndex,
            AutoPullUpToParallel,
            AutoGoArounds,
            AutoRejectTakeoffOnOccupiedRunway,
            AutoArrivalSpacingOnOccupiedRunwayGnd,
            AutoArrivalSpacingOnOccupiedRunwayTwr
        );
        _preferences.SetRunScenarioStripMoves(RunScenarioStripMoves);
        _preferences.SetVfrCommandsForIfr((VfrCommandsForIfr)SelectedVfrCommandsForIfrIndex);
        foreach (KeybindRow row in KeybindRows)
        {
            row.Descriptor.Write(_preferences, StoredCombo(row));
        }
    }

    // The slider shows the stored call-up rate as the nearest interval it offers, so writing the interval back on every
    // Apply would snap an off-grid stored rate (e.g. 150%) to the slider's value. Write the pacing pair only when an edit
    // since the last commit (or the window opening) changed it; an imported rate is written exactly unless the slider moved after it.
    private void ApplySoloPacingIfChanged()
    {
        int parkingRate = StagedSoloParkingInitialCallupRatePercent();
        if (
            (parkingRate == _preferences.SoloParkingInitialCallupRatePercent)
            && (SoloArrivalGeneratorRatePercent == _preferences.SoloArrivalGeneratorRatePercent)
        )
        {
            return;
        }

        _preferences.SetSoloPacingRates(parkingRate, SoloArrivalGeneratorRatePercent);
        _appliedSoloParkingInitialCallupIntervalSeconds = SoloParkingInitialCallupIntervalSeconds;
        _importedSoloParkingInitialCallupRatePercent = null;
    }

    // The parking call-up rate Apply writes: the slider's interval as a rate once edited, else the imported or stored rate.
    private int StagedSoloParkingInitialCallupRatePercent() =>
        SoloParkingInitialCallupIntervalSeconds != _appliedSoloParkingInitialCallupIntervalSeconds
            ? SoloPacing.ParkingInitialCallupIntervalSecondsToRate(SoloParkingInitialCallupIntervalSeconds)
            : _importedSoloParkingInitialCallupRatePercent ?? _preferences.SoloParkingInitialCallupRatePercent;

    private void ApplySpeechAndWindows()
    {
        // A manifest that could not be read leaves no rasr card to select; the saved engine then stays as it is.
        SttEngine sttEngine = SelectedSttModelCard?.Engine ?? _preferences.SttEngine;
        LastApplyChangedSttEngineOrMode = (sttEngine != _preferences.SttEngine) || (SelectedSttMode != _preferences.SttMode);
        LastApplyChangedSpeechModels =
            (LlmModelPath != _preferences.LlmModelPath)
            || (LlmGpuLayers != _preferences.LlmGpuLayers)
            || ((sttEngine == SttEngine.Whisper) && (WhisperModelSize != _preferences.WhisperModelSize));
        _preferences.SetSpeechSettings(
            SpeechEnabled,
            WhisperModelSize,
            LlmModelPath,
            LlmGpuLayers,
            AutoFocusInputAfterSpeech,
            sttEngine,
            SelectedSttMode,
            SelectedSttDevice
        );
        // The benchmark line's own figures follow the saved setting.
        RefreshBenchmark();
        // Before the sample settings: enabling telemetry there forces capture on, and writing capture
        // first would briefly store it off.
        if (SpeechTelemetryEnabled != _appliedSpeechTelemetryEnabled)
        {
            _preferences.SetSpeechTelemetryEnabled(SpeechTelemetryEnabled);
            _preferences.SetSpeechTelemetryPromptShown(true);
            if (!SpeechTelemetryEnabled)
            {
                // Anything still queued would go out on the next connect, which the user just declined.
                _speechSampleStore?.ClearPendingUploads();
            }

            _appliedSpeechTelemetryEnabled = SpeechTelemetryEnabled;
        }
        _preferences.SetSpeechSampleSettings(SpeechSampleCaptureEnabled, SpeechSampleCacheMaxMb);
        _preferences.SetAudioSettings(AudioInputDevice, AudioOutputDevice);
        _preferences.SetRaiseWindowsTogether(RaiseWindowsTogether);
        _preferences.SetDiscordRichPresenceEnabled(DiscordRichPresenceEnabled);
        _preferences.SetClearTerminalOnScenarioLoad(ClearTerminalOnScenarioLoad);
        ApplySoundCues();
        // Extra Ground and Scope windows (GroundView#2, ScopeView#2, …) follow their view's single
        // always-on-top setting, the same way the per-facility Strips windows do.
        ApplyTopmostIfChanged("Main", MainWindowTopmost, followerPrefix: null);
        ApplyTopmostIfChanged("GroundView", GroundViewTopmost, ViewInstanceOrdinals.GroundPrefix);
        ApplyTopmostIfChanged(MainViewModel.ScopeViewKey, ScopeTopmost, ViewInstanceOrdinals.ScopePrefix);
        ApplyTopmostIfChanged("DataGrid", DataGridTopmost, followerPrefix: null);
        ApplyTopmostIfChanged("Terminal", TerminalTopmost, followerPrefix: null);
        ApplyTopmostIfChanged("VStripsView", VStripsTopmost, "VStripsView:");
        ApplyTopmostIfChanged("FavoritesPanel", FavoritesPanelTopmost, followerPrefix: null);
    }

    // Writes a window's always-on-top setting only when it differs from the last commit: every write re-raises
    // WindowTopmostChanged, which re-pins each open window of that name.
    private void ApplyTopmostIfChanged(string windowName, bool isTopmost, string? followerPrefix)
    {
        if (_appliedTopmost.TryGetValue(windowName, out bool applied) && (applied == isTopmost))
        {
            return;
        }

        _preferences.SetWindowTopmost(windowName, isTopmost);
        if (followerPrefix is not null)
        {
            var followerKeys = new List<string>(_preferences.GetWindowGeometryKeysStartingWith(followerPrefix));
            foreach (string key in followerKeys)
            {
                _preferences.SetWindowTopmost(key, isTopmost);
            }
        }

        _appliedTopmost[windowName] = isTopmost;
    }

    private void ApplyColorsAndDisplay()
    {
        _preferences.SetAssignmentTint(AssignmentTintEnabled, AssignmentTintColor);
        _preferences.SetUnassignedTint(UnassignedTintEnabled, UnassignedTintColor);
        _preferences.SetOtherRpoTint(OtherRpoTintEnabled, OtherRpoTintColor);
        _preferences.SetSelectedColor(SelectedColor);
        _preferences.SetGroundColors(GetCurrentGroundColors());
        _preferences.SetTerminalColors(
            new TerminalColorScheme(
                TerminalCommandColor,
                TerminalResponseColor,
                TerminalSystemColor,
                TerminalSayColor,
                TerminalPilotSpeechColor,
                TerminalWarningColor,
                TerminalErrorColor,
                TerminalChatColor,
                TerminalTdlsColor,
                TerminalStripColor,
                TerminalControllerSayColor,
                TerminalWhyColor
            )
        );
        _preferences.SetGroundLayerSettings(
            _preferences.GroundShowSatelliteImage,
            GroundSatelliteImageBrightness,
            _preferences.GroundShowVideoMapOverlay,
            GroundVideoMapOverlayBrightness,
            _preferences.GroundShowYaatLayout,
            GroundYaatLayoutBrightness
        );
        _preferences.SetSignatureHelpPlacement(SelectedSignatureHelpPlacementIndex == 1 ? "Below" : "Above");
        _preferences.SetRendererMode((RendererMode)SelectedRendererModeIndex);
        _preferences.SetAppTheme((AppThemeMode)SelectedAppThemeIndex);
        if (TdlsThemeChangedInDialog)
        {
            _preferences.SetTdlsTheme((TdlsThemeMode)SelectedTdlsThemeIndex);
        }
        _preferences.SetAutoExpandSuggestionOnEnter(AutoExpandSuggestionOnEnter);
        _preferences.SetFontSizes(
            new FontSizePrefs(
                RadarDatablock: RadarDatablockFontSize,
                RadarFlyout: RadarFlyoutFontSize,
                GroundDatablock: GroundDatablockFontSize,
                GroundLabel: GroundLabelFontSize,
                DataGrid: DataGridFontSize,
                Terminal: TerminalFontSize,
                Interface: InterfaceFontSize
            )
        );
        _preferences.SetScopeText(
            (ScopeTextStyle)SelectedStarsScopeTextStyleIndex,
            StarsScopeTextSize,
            (ScopeTextStyle)SelectedEramScopeTextStyleIndex,
            EramScopeTextSize
        );
        _preferences.SetStripsZoomPercent(StripsZoomPercent);
        _preferences.SetTdlsZoomPercent(TdlsZoomPercent);
        _preferences.SetScopeBarScales(BarScales);
        _preferences.SetGroundHideDataBlocksByDefault(GroundHideDataBlocksByDefault);
        _preferences.SetAirportEditorShowImagery(AirportEditorShowImagery);
        _preferences.SetAirportEditorImageryBrightness(AirportEditorImageryBrightness);
        _preferences.SetAirportEditorSnap(
            new SnapOptions(
                AirportEditorSnapThresholdFt,
                AirportEditorSnapTaxiwayVertices,
                AirportEditorSnapRunwayVertices,
                AirportEditorSnapParking,
                AirportEditorSnapSpot,
                AirportEditorSnapHelipad
            )
        );
        _preferences.SetGroundTaxiRouteDisplay(GroundShowTaxiRouteOnHover, GroundShowAllTaxiRoutes);
        _preferences.SetCrcAliasDirectory(CrcAliasDirectory);
        _preferences.SetSidecarCheckoutFolder(SidecarCheckoutFolder);
    }

    /// <summary>Builds the full command scheme currently shown in the verb grid, for export to a shareable file.</summary>
    /// <returns>A scheme carrying every command, with the grid's edits applied over the built-in defaults.</returns>
    public CommandScheme ExportVerbs() => BuildSchemeFromRows();

    private void LoadFromScheme(CommandScheme scheme)
    {
        VerbMappings.Clear();

        foreach (CommandDefinition def in DisplayCommands)
        {
            if (!scheme.Patterns.TryGetValue(def.Type, out CommandPattern? pattern))
            {
                continue;
            }

            var row = new VerbMappingRow
            {
                CommandType = def.Type,
                CommandName = def.Label,
                Category = def.Category,
                ArgMode = def.ArgMode,
                SampleArg = def.SampleArg,
                Aliases = string.Join(", ", pattern.Aliases),
                Example = BuildExample(def, pattern),
            };

            row.PropertyChanged += OnVerbMappingRowChanged;
            VerbMappings.Add(row);
        }
    }

    private CommandScheme BuildSchemeFromRows()
    {
        var baseScheme = CommandScheme.Default();

        var patterns = new Dictionary<CanonicalCommandType, CommandPattern>();

        foreach ((CanonicalCommandType type, CommandPattern? pattern) in baseScheme.Patterns)
        {
            patterns[type] = new CommandPattern { Aliases = [.. pattern.Aliases] };
        }

        // Override aliases from edited rows
        foreach (VerbMappingRow row in VerbMappings)
        {
            List<string> aliases = row.AliasesList;
            if (aliases.Count > 0 && patterns.TryGetValue(row.CommandType, out CommandPattern? existing))
            {
                existing.Aliases = aliases;
            }
        }

        return new CommandScheme { Patterns = patterns };
    }

    private static string BuildExample(CommandDefinition def, CommandPattern pattern)
    {
        string primary = pattern.PrimaryVerb;
        return def.ArgMode switch
        {
            ArgMode.Required => $"{primary} {def.SampleArg}",
            ArgMode.Optional => $"{primary} [{def.SampleArg}]",
            _ => primary,
        };
    }

    [RelayCommand]
    private void AddMacro() => MacroRows.Add(new MacroRow { RemoveAction = r => MacroRows.Remove(r) });

    /// <summary>The macros the grid shows, trimmed, without the rows lacking a name or an expansion.</summary>
    public List<SavedMacro> ExportMacros()
    {
        return
        [
            .. MacroRows
                .Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Expansion))
                .Select(r => new SavedMacro { Name = r.Name.Trim(), Expansion = r.Expansion.Trim() }),
        ];
    }

    private void LoadMacros()
    {
        MacroRows.Clear();
        foreach (MacroDefinition m in _preferences.Macros)
        {
            MacroRows.Add(
                new MacroRow
                {
                    Name = m.Name,
                    Expansion = m.Expansion,
                    RemoveAction = r => MacroRows.Remove(r),
                }
            );
        }
    }

    private void SaveMacros()
    {
        var macros = MacroRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Expansion))
            .Select(r => new MacroDefinition { Name = r.Name.Trim(), Expansion = r.Expansion.Trim() })
            .ToList();
        _preferences.SetMacros(macros);
    }

    partial void OnTestCommandInputChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            TestCommandResult = "";
            TestCommandIsError = false;
            return;
        }

        var scheme = BuildSchemeFromRows();

        // Expand macros before parsing
        var testInput = value;
        var macros = MacroRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Expansion))
            .Select(r => new MacroDefinition { Name = r.Name.Trim(), Expansion = r.Expansion.Trim() })
            .ToList();
        var expanded = MacroExpander.TryExpand(testInput, macros, out var macroError);
        if (macroError is not null)
        {
            TestCommandResult = macroError;
            TestCommandIsError = true;
            return;
        }
        if (expanded is not null)
        {
            testInput = expanded;
        }

        // A route-fix alias is checked as a fix: there is no aircraft here to read one from.
        string checkedInput = RouteFixAliases.WithPlaceholders(testInput);
        var compoundResult = CommandSchemeParser.ParseCompound(checkedInput, scheme);

        if (compoundResult is null)
        {
            TestCommandResult = "Unrecognized command";
            TestCommandIsError = true;
            return;
        }

        var labels = CollectCommandLabels(checkedInput, scheme);
        var labelSuffix = labels.Count > 0 ? $"  ({string.Join(", ", labels)})" : "";

        TestCommandResult = $"→ {RouteFixAliases.RestoreAliases(compoundResult.CanonicalString, testInput)}{labelSuffix}";
        TestCommandIsError = false;
    }

    private static List<string> CollectCommandLabels(string input, CommandScheme scheme)
    {
        var labels = new List<string>();
        string[] blocks = input.Split(';');

        foreach (string blockStr in blocks)
        {
            string block = blockStr.Trim();
            if (string.IsNullOrEmpty(block))
            {
                continue;
            }

            // Strip condition prefixes (LV/AT/GIVEWAY/BEHIND + argument)
            string upper = block.ToUpperInvariant();
            string remaining = block;
            if (
                upper.StartsWith("LV ", StringComparison.Ordinal)
                || upper.StartsWith("AT ", StringComparison.Ordinal)
                || upper.StartsWith("GIVEWAY ", StringComparison.Ordinal)
                || upper.StartsWith("BEHIND ", StringComparison.Ordinal)
            )
            {
                string[] tokens = block.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                remaining = tokens.Length >= 3 ? tokens[2] : "";
            }

            string[] commands = remaining.Split(',');
            foreach (string cmdStr in commands)
            {
                string cmd = cmdStr.Trim();
                if (string.IsNullOrEmpty(cmd))
                {
                    continue;
                }

                ParsedInput? parsed = CommandSchemeParser.Parse(cmd, scheme);
                if (parsed is not null)
                {
                    string? label = LabelForType(parsed.Type);
                    if (label is not null)
                    {
                        labels.Add(label);
                    }
                }
            }
        }

        return labels;
    }

    private static string? LabelForType(CanonicalCommandType type) => CommandRegistry.Get(type)?.Label;

    private static int AutoDeleteOverrideToIndex(string value) =>
        value switch
        {
            "Never" => 1,
            "OnLanding" => 2,
            "Parked" => 3,
            _ => 0,
        };

    public static string IndexToAutoDeleteOverride(int index) =>
        index switch
        {
            1 => "Never",
            2 => "OnLanding",
            3 => "Parked",
            _ => "",
        };

    private static string[] PopOutSearchWords => ["popout", "pop-out", "window", "dock"];

    /// <summary>
    /// Every configurable key, in the order the Keys section lists them. A new key is one entry here plus its
    /// <see cref="UserPreferences"/> field; capture, cancel, reset, Apply, load, the clash check and the Settings search
    /// catalog all read this list.
    /// </summary>
    public static IReadOnlyList<KeybindDescriptor> KeybindDescriptors { get; } =
    [
        new(
            "AircraftSelect",
            "Aircraft select",
            "Pressing this key in the command input selects the aircraft matching the typed callsign without sending a command.",
            [],
            KeybindKind.CommandInputKey,
            p => p.AircraftSelectKey,
            (p, k) => p.SetAircraftSelectKey(k)
        ),
        new(
            "FocusInput",
            "Focus command input",
            "Pressing this key from anywhere in the app puts focus on the command input.",
            [],
            KeybindKind.CommandInputKey,
            p => p.FocusInputKey,
            (p, k) => p.SetFocusInputKey(k)
        ),
        new(
            "TakeControl",
            "Take control",
            "Pressing this key combo assigns the selected aircraft to yourself (RPO take control).",
            [],
            KeybindKind.WindowHotkey,
            p => p.TakeControlKey,
            (p, k) => p.SetTakeControlKey(k)
        ),
        new(
            "QuickBookmark",
            "Quick bookmark",
            "Pressing this key combo drops an unnamed bookmark on the timeline at the current position.",
            [],
            KeybindKind.WindowHotkey,
            p => p.QuickBookmarkKey,
            (p, k) => p.SetQuickBookmarkKey(k)
        ),
        new(
            "PopOutAircraftList",
            "Pop out aircraft list",
            "Pops the aircraft list out into its own window, or docks it back, from any YAAT window.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutAircraftListKey,
            (p, k) => p.SetPopOutAircraftListKey(k)
        ),
        new(
            "PopOutGroundView",
            "Pop out ground view",
            "Pops the ground view out into its own window, or docks it back, from any YAAT window.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutGroundViewKey,
            (p, k) => p.SetPopOutGroundViewKey(k)
        ),
        new(
            "PopOutRadarView",
            "Pop out Radar",
            "Pops the Radar out into its own window, or docks it back into the main window's Radar tab.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutRadarViewKey,
            (p, k) => p.SetPopOutRadarViewKey(k)
        ),
        new(
            "PopOutTerminal",
            "Pop out terminal",
            "Pops the terminal out into its own window, or docks it back, from any YAAT window.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutTerminalKey,
            (p, k) => p.SetPopOutTerminalKey(k)
        ),
        new(
            "PopOutControllers",
            "Pop out controllers",
            "Pops the controllers list out into its own window, or docks it back, from any YAAT window.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutControllersKey,
            (p, k) => p.SetPopOutControllersKey(k)
        ),
        new(
            "PopOutMetar",
            "Pop out METAR",
            "Pops the METAR list out into its own window, or docks it back, from any YAAT window.",
            PopOutSearchWords,
            KeybindKind.WindowHotkey,
            p => p.PopOutMetarKey,
            (p, k) => p.SetPopOutMetarKey(k)
        ),
        new(
            "FavoritesBar",
            "Favorites bar",
            "Shows or hides the favorites bar, from any YAAT window.",
            ["favorites", "favourites"],
            KeybindKind.WindowHotkey,
            p => p.FavoritesBarKey,
            (p, k) => p.SetFavoritesBarKey(k)
        ),
        new(
            "OpenSettings",
            "Open Settings",
            "Opens this Settings window, from any YAAT working window.",
            ["preferences", "options"],
            KeybindKind.WindowHotkey,
            p => p.OpenSettingsKey,
            (p, k) => p.SetOpenSettingsKey(k)
        ),
        new(
            DialectRowId,
            "Radar dialect (STARS Δ / ERAM clear weather)",
            "With the Radar focused, pressing this key types the STARS delta on a STARS Radar and the clear-weather marker on an ERAM one. "
                + "Left unset, it is the backtick, or Ctrl+backtick while another key here is the backtick.",
            ["delta", "clear weather", "backtick", "dialect"],
            KeybindKind.RadarKey,
            p => p.DialectKey,
            (p, k) => p.SetDialectKey(k)
        ),
        new("Ptt", "Push-to-talk", "Hold this key to talk.", ["PTT"], KeybindKind.PushToTalk, p => p.PttKey, (p, k) => p.SetPttKey(k)),
    ];

    /// <summary>Every configurable key's row, push-to-talk included.</summary>
    public IReadOnlyList<KeybindRow> KeybindRows { get; }

    /// <summary>The rows the Keys section lists: every key but push-to-talk, which the Speech section shows.</summary>
    public IReadOnlyList<KeybindRow> KeysSectionKeybindRows { get; }

    private KeybindRow PttRow { get; }

    private const string DialectRowId = "RadarDialect";

    /// <summary>The Radar dialect key's row, whose default follows the other rows' pending combos.</summary>
    private KeybindRow DialectRow { get; }

    // True while the user has not set the dialect key: its row then shows the default the other rows' pending combos make, and
    // Apply stores it unset so it keeps following them.
    private bool _dialectKeyIsDefault;

    // What Apply stores for a row: its combo, or empty for an untouched dialect row.
    private string StoredCombo(KeybindRow row) => (ReferenceEquals(row, DialectRow) && _dialectKeyIsDefault) ? "" : row.Combo;

    // A staged import's combo for a row: an empty dialect key leaves its row following its default, as Reset does.
    private void StageCombo(KeybindRow row, string combo)
    {
        if (ReferenceEquals(row, DialectRow))
        {
            _dialectKeyIsDefault = combo.Length == 0;
            if (_dialectKeyIsDefault)
            {
                return;
            }
        }

        row.SetCombo(combo);
    }

    // While the dialect key is unset, its row shows the key the other rows' pending combos make its default.
    private void FollowDialectDefault()
    {
        if (!_dialectKeyIsDefault)
        {
            return;
        }

        string combo = UserPreferences.EffectiveDialectKey("", KeybindRows.Where(r => !ReferenceEquals(r, DialectRow)).Select(r => r.Combo));
        if (!string.Equals(combo, DialectRow.Combo, StringComparison.Ordinal))
        {
            DialectRow.SetCombo(combo);
        }
    }

    /// <summary>True while two rows, or a row and a fixed chord, share a combo; OK and Apply stay disabled until it clears.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _hasKeybindClash;

    [RelayCommand]
    private void StartPttKeyCapture() => StartKeyCaptureFor(PttRow);

    private void StartKeyCaptureFor(KeybindRow row)
    {
        CancelKeyCapture();
        _captureRow = row;
        IsCapturingKey = true;
        row.ShowCapturePrompt();
    }

    /// <summary>
    /// Shown under a window-hotkey row when a key without Ctrl or Alt is pressed during its capture, and under the Radar dialect
    /// row when a key that types text is pressed bare or with Shift alone.
    /// </summary>
    public const string NeedsModifierHint = "Add Ctrl or Alt, or use F12 or above";

    public void CaptureKey(Key key, KeyModifiers modifiers)
    {
        if (!IsCapturingKey || (_captureRow is null))
        {
            return;
        }

        KeybindRow row = _captureRow;
        switch (ClassifyCapture(row.Kind, key, modifiers))
        {
            case CaptureOutcome.Ignore:
                return;
            case CaptureOutcome.Cancel:
                CancelKeyCapture();
                return;
            case CaptureOutcome.NeedsModifier:
                row.CaptureHint = NeedsModifierHint;
                return;
            case CaptureOutcome.Accept:
                break;
        }

        // A modifier-only PTT key is stored as the raw key name with no modifier prefix so
        // the combo round-trips cleanly through Enum.TryParse<Key> in KeyNameToDisplay.
        row.SetCombo(KeybindHelper.IsModifierOnlyKey(key) ? key.ToString() : BuildKeyCombo(key, modifiers));
        _dialectKeyIsDefault &= !ReferenceEquals(row, DialectRow);
        IsCapturingKey = false;
        _captureRow = null;
        RecomputeKeybindClashes();
    }

    public void CancelKeyCapture()
    {
        if (!IsCapturingKey)
        {
            return;
        }

        _captureRow?.EndCapture();
        IsCapturingKey = false;
        _captureRow = null;
    }

    private enum CaptureOutcome
    {
        Accept,
        Ignore,
        Cancel,
        NeedsModifier,
    }

    /// <summary>What a key pressed during a capture does to a row of this kind.</summary>
    private static CaptureOutcome ClassifyCapture(KeybindKind kind, Key key, KeyModifiers modifiers)
    {
        // A lone modifier (RightCtrl, LeftShift, etc.) waits for the real key, except for PTT, which is commonly bound to one.
        if (KeybindHelper.IsModifierOnlyKey(key))
        {
            return (kind == KeybindKind.PushToTalk) ? CaptureOutcome.Accept : CaptureOutcome.Ignore;
        }

        if (kind == KeybindKind.RadarKey)
        {
            return ClassifyRadarCapture(key, modifiers);
        }

        if (kind != KeybindKind.WindowHotkey)
        {
            return CaptureOutcome.Accept;
        }

        // A window hotkey fires from every YAAT window, so a bare key would eat that key wherever the user types.
        // A bare Escape cannot be a binding there, so it backs out of the capture, as clicking away does.
        if ((key == Key.Escape) && (modifiers == KeyModifiers.None))
        {
            return CaptureOutcome.Cancel;
        }

        bool hasCtrlOrAlt = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Alt);
        return (hasCtrlOrAlt || IsFunctionKey(key)) ? CaptureOutcome.Accept : CaptureOutcome.NeedsModifier;
    }

    private static bool IsFunctionKey(Key key) => (key >= Key.F1) && (key <= Key.F24);

    // A Radar key fires while the Radar has the focus, where typing goes into the entry: a key that types text bare or with Shift
    // alone would take that text, so it is refused, save the bare backtick, the dialect key's own (Shift+backtick types ERAM's
    // overcast marker, which stays). A bare Escape backs out of the
    // capture, as for a window hotkey.
    private static CaptureOutcome ClassifyRadarCapture(Key key, KeyModifiers modifiers)
    {
        if ((key == Key.Escape) && (modifiers == KeyModifiers.None))
        {
            return CaptureOutcome.Cancel;
        }

        bool typesText =
            (modifiers is KeyModifiers.None or KeyModifiers.Shift) && TypesText(key) && ((key != Key.OemTilde) || (modifiers != KeyModifiers.None));
        return typesText ? CaptureOutcome.NeedsModifier : CaptureOutcome.Accept;
    }

    // Letters, digits (top row and keypad), the keypad operators, Space, Enter, Backspace, Tab and the punctuation keys.
    private static bool TypesText(Key key) =>
        (key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.NumPad0 and <= Key.Divide))
        || (key is Key.Space or Key.Enter or Key.Back or Key.Tab)
        || (key is >= Key.OemSemicolon and <= Key.OemBackslash);

    // The chords bound in code that a keybind clashes with: the window hot keys' fixed chords, then every Radar key-table chord
    // (ScopeKeyTable.Chords), named "Radar ...".
    private static readonly IReadOnlyList<(string Name, string Chord)> ClashFixedChords = [.. WindowHotkeys.FixedChords, .. ScopeKeyTable.Chords];

    // Each row names every other row and fixed chord that shares its combo, so both sides of a clash show it.
    private void RecomputeKeybindClashes()
    {
        FollowDialectDefault();
        foreach (KeybindRow row in KeybindRows)
        {
            List<string> others =
            [
                .. KeybindRows.Where(o => !ReferenceEquals(o, row) && SameChord(o.Combo, row.Combo)).Select(o => o.Name),
                .. ClashFixedChords.Where(f => SameChord(f.Chord, row.Combo)).Select(f => f.Name),
            ];
            row.ClashMessage = (others.Count == 0) ? null : $"Also used by {string.Join(", ", others)}";
        }

        HasKeybindClash = KeybindRows.Any(r => r.ClashMessage is not null);
        KeybindClashSummary = BuildClashSummary();
    }

    /// <summary>
    /// Why OK and Apply are disabled, for their tooltip: the clashing rows grouped by the Settings section that shows
    /// them, then any fixed chord they take, e.g. "Key clash: Take control and Pop out controllers (Keys)". Null with no clash.
    /// </summary>
    [ObservableProperty]
    private string? _keybindClashSummary;

    private string? BuildClashSummary()
    {
        List<string> groups =
        [
            .. KeybindRows
                .Where(r => r.ClashMessage is not null)
                .GroupBy(SectionName)
                .Select(section => $"{JoinNames([.. section.Select(r => r.Name)])} ({section.Key})"),
        ];
        List<string> fixedNames = [.. ClashFixedChords.Where(f => KeybindRows.Any(r => SameChord(f.Chord, r.Combo))).Select(f => f.Name)];
        if (fixedNames.Count > 0)
        {
            groups.Add($"{JoinNames(fixedNames)} (fixed)");
        }

        return (groups.Count == 0) ? null : $"Key clash: {JoinNames(groups)}";
    }

    private static string SectionName(KeybindRow row) => (row.Kind == KeybindKind.PushToTalk) ? "Speech" : "Keys";

    private static string JoinNames(List<string> names) =>
        (names.Count == 1) ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    private static bool SameChord(string a, string b) =>
        (
            KeybindHelper.ParseKeybind(a, out Key keyA, out KeyModifiers modifiersA)
            && KeybindHelper.ParseKeybind(b, out Key keyB, out KeyModifiers modifiersB)
        )
            ? (keyA == keyB) && (modifiersA == modifiersB)
            : string.Equals(a, b, StringComparison.Ordinal);

    internal static string KeyNameToDisplay(string keyName)
    {
        if (!Enum.TryParse<Key>(keyName, out Key key))
        {
            return keyName;
        }

        return key switch
        {
            Key.Add => "Numpad +",
            Key.Subtract => "Numpad -",
            Key.Multiply => "Numpad *",
            Key.Divide => "Numpad /",
            Key.Decimal => "Numpad .",
            Key.NumPad0 => "Numpad 0",
            Key.NumPad1 => "Numpad 1",
            Key.NumPad2 => "Numpad 2",
            Key.NumPad3 => "Numpad 3",
            Key.NumPad4 => "Numpad 4",
            Key.NumPad5 => "Numpad 5",
            Key.NumPad6 => "Numpad 6",
            Key.NumPad7 => "Numpad 7",
            Key.NumPad8 => "Numpad 8",
            Key.NumPad9 => "Numpad 9",
            Key.OemTilde => "~",
            Key.OemMinus => "-",
            Key.OemPlus => "+",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemPipe => "\\",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.RightCtrl => "Right Ctrl",
            Key.LeftCtrl => "Left Ctrl",
            Key.RightShift => "Right Shift",
            Key.LeftShift => "Left Shift",
            Key.RightAlt => "Right Alt",
            Key.LeftAlt => "Left Alt",
            _ => key.ToString(),
        };
    }

    internal static string BuildKeyCombo(Key key, KeyModifiers modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }
        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public static string KeyComboToDisplay(string combo)
    {
        string[] parts = combo.Split('+');
        var display = new List<string>();
        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (trimmed is "Ctrl" or "Alt" or "Shift")
            {
                display.Add(trimmed);
            }
            else
            {
                display.Add(KeyNameToDisplay(trimmed));
            }
        }
        return string.Join(" + ", display);
    }

    public static bool ParseKeybind(string combo, out Key key, out KeyModifiers modifiers) =>
        KeybindHelper.ParseKeybind(combo, out key, out modifiers);

    // ---------- LM-Kit catalog selection ----------

    partial void OnSelectedWhisperLmKitModelChanged(LmKitModelEntry? value)
    {
        // Push the entry's ModelId into WhisperModelSize so WhisperSttEngine.EnsureLoaded picks
        // it up via the existing UserPreferences read path on next load.
        if (value is not null)
        {
            WhisperModelSize = value.ModelId;
        }
    }

    partial void OnSelectedLlmLmKitModelChanged(LmKitModelEntry? value)
    {
        // Same pattern — write the LM-Kit ModelId into LlmModelPath. LocalLlmService's
        // EnsureLoaded dispatches the value: rooted path → file constructor; URI → URI
        // constructor; bare model ID → LoadFromModelID.
        if (value is not null)
        {
            LlmModelPath = value.ModelId;
        }
    }

    /// <summary>
    /// Pre-downloads the currently selected Whisper model into LM-Kit's cache so the first real
    /// PTT press doesn't stall while the file streams off the network. Idempotent — if the model
    /// is already cached, <see cref="LmKitModelEntry.DownloadAsync"/> returns immediately.
    /// </summary>
    [RelayCommand]
    private async Task DownloadSelectedWhisperModel()
    {
        if (SelectedWhisperLmKitModel is null)
        {
            return;
        }
        await SelectedWhisperLmKitModel.DownloadAsync(CancellationToken.None);
    }

    /// <summary>
    /// Deletes the currently selected Whisper model from LM-Kit's cache to free disk space.
    /// If the model is currently loaded by the live <see cref="WhisperSttEngine"/> in another
    /// process (or the main app), the delete may fail with a sharing violation — the entry's
    /// <see cref="LmKitModelEntry.StatusMessage"/> surfaces that to the user.
    /// </summary>
    [RelayCommand]
    private void DeleteSelectedWhisperModel() => SelectedWhisperLmKitModel?.Delete();

    /// <summary>
    /// Pre-downloads the currently selected LLM into LM-Kit's cache. Same shape as the Whisper
    /// download but routes through the LLM picker selection.
    /// </summary>
    [RelayCommand]
    private async Task DownloadSelectedLlmModel()
    {
        if (SelectedLlmLmKitModel is null)
        {
            return;
        }
        await SelectedLlmLmKitModel.DownloadAsync(CancellationToken.None);
    }

    /// <summary>Deletes the currently selected LLM from LM-Kit's cache.</summary>
    [RelayCommand]
    private void DeleteSelectedLlmModel() => SelectedLlmLmKitModel?.Delete();

    /// <summary>
    /// Stages clearing the cards the Scenario Metrics window hides, so Apply shows every card again; Cancel discards it
    /// (Scenario Editor section).
    /// </summary>
    [RelayCommand]
    private void ResetHiddenMetricCards() => HiddenMetricCardsReset = true;

    // Each finder preference is written only when edited here, so the finder window's own change since is kept.
    private void ApplyNNumberFinder()
    {
        if (NNumberFinderRadiusNm != _openedNNumberFinderRadiusNm)
        {
            _preferences.SetNNumberFinderRadiusNm(NNumberFinderRadiusNm);
        }

        if (NNumberFinderMaxRows != _openedNNumberFinderMaxRows)
        {
            _preferences.SetNNumberFinderMaxRows(NNumberFinderMaxRows);
        }

        if (NNumberFinderExcludeHelicopters != _openedNNumberFinderExcludeHelicopters)
        {
            _preferences.SetNNumberFinderExcludeHelicopters(NNumberFinderExcludeHelicopters);
        }
    }

    // ---------- Reset section ----------

    private const string ResetPendingNote = " Apply or OK keeps the change; Cancel discards it.";

    /// <summary>What Reset section does for each section that has settings of its own; link-only sections are absent.</summary>
    private static readonly Dictionary<SettingsSectionId, Action<SettingsViewModel, UserPreferences>> SectionResets = new()
    {
        [SettingsSectionId.General] = static (vm, defaults) => vm.ResetGeneral(defaults),
        [SettingsSectionId.Appearance] = static (vm, defaults) => vm.ResetAppearance(defaults),
        [SettingsSectionId.ScenarioDefaults] = static (vm, defaults) => vm.ResetScenarioDefaults(defaults),
        [SettingsSectionId.ScenarioEditor] = static (vm, defaults) =>
        {
            vm.ScenarioBackupsKept = defaults.ScenarioBackupsKept;
            vm.ScenarioMetricsIntervalMinutes = defaults.ScenarioMetricsIntervalMinutes;
            vm.HiddenMetricCardsReset = false;
            vm.NNumberFinderRadiusNm = defaults.NNumberFinderRadiusNm;
            vm.NNumberFinderMaxRows = defaults.NNumberFinderMaxRows;
            vm.NNumberFinderExcludeHelicopters = defaults.NNumberFinderExcludeHelicopters;
        },
        [SettingsSectionId.Radar] = static (vm, defaults) => vm.ResetRadar(defaults),
        [SettingsSectionId.Ground] = static (vm, defaults) => vm.ResetGround(defaults),
        [SettingsSectionId.Terminal] = static (vm, defaults) => vm.ResetTerminal(defaults),
        [SettingsSectionId.CommandInput] = static (vm, defaults) => vm.ResetCommandInput(defaults),
        [SettingsSectionId.CommandVerbs] = static (vm, defaults) => vm.ResetCommandVerbs(defaults),
        [SettingsSectionId.Macros] = static (vm, defaults) => vm.ResetMacros(defaults),
        [SettingsSectionId.QuickCommands] = static (vm, defaults) =>
        {
            vm.ShowQuickCommandIcons = defaults.ShowQuickCommandIcons;
            vm.ResetAllQuickCommandSituations();
        },
        [SettingsSectionId.Keys] = static (vm, defaults) => vm.ResetKeys(defaults),
        [SettingsSectionId.Speech] = static (vm, defaults) => vm.ResetSpeech(defaults),
        [SettingsSectionId.AudioDevices] = static (vm, defaults) => vm.ResetAudioDevices(defaults),
        [SettingsSectionId.ServerAdmin] = static (vm, defaults) => vm.ResetServerAdmin(defaults),
    };

    /// <summary>Reset section's tooltip where the section resets less, or other than, every setting it shows.</summary>
    private static readonly Dictionary<SettingsSectionId, string> ResetToolTips = new()
    {
        [SettingsSectionId.General] = "Puts Discord and the window settings back to their defaults. Initials are kept." + ResetPendingNote,
        [SettingsSectionId.CommandVerbs] = "Puts every command verb back to its default." + ResetPendingNote,
        [SettingsSectionId.Macros] = "Clears all macros and sets the CRC aliases folder back to auto-detect." + ResetPendingNote,
        [SettingsSectionId.QuickCommands] =
            "Turns the quick command icons back on and puts every situation's quick commands back to their defaults." + ResetPendingNote,
        [SettingsSectionId.Speech] =
            "Puts the speech settings back to their defaults. Downloaded models, the CUDA backend, the Piper voice pack and saved samples are kept."
            + ResetPendingNote,
    };

    /// <summary>The section the window shows; Reset section acts on it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResetSectionToolTip))]
    [NotifyCanExecuteChangedFor(nameof(ResetSectionCommand))]
    private SettingsSectionId _selectedSection;

    /// <summary>What Reset section will do to <see cref="SelectedSection"/>, shown as the button's tooltip.</summary>
    public string ResetSectionToolTip =>
        ResetToolTips.TryGetValue(SelectedSection, out string? toolTip) ? toolTip
        : CanResetSection() ? "Puts every setting in this section back to its default." + ResetPendingNote
        : "This section has no settings of its own to reset.";

    private bool CanResetSection() => SectionResets.ContainsKey(SelectedSection);

    /// <summary>
    /// Puts every setting <see cref="SelectedSection"/> shows back to the default a fresh preferences file holds. The
    /// reset is a pending edit like any other: Apply or OK commits it, Cancel discards it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanResetSection))]
    private void ResetSection() => SectionResets[SelectedSection](this, UserPreferences.CreateDefaults());

    // The user's initials are their identity, not a preference, so General keeps them.
    private void ResetGeneral(UserPreferences defaults)
    {
        DiscordRichPresenceEnabled = defaults.DiscordRichPresenceEnabled;
        RaiseWindowsTogether = defaults.RaiseWindowsTogether;
        MainWindowTopmost = defaults.MainWindowGeometry?.IsTopmost ?? false;
        GroundViewTopmost = defaults.GroundViewWindowGeometry?.IsTopmost ?? false;
        ScopeTopmost = defaults.GetWindowGeometry(MainViewModel.ScopeViewKey)?.IsTopmost ?? false;
        DataGridTopmost = defaults.DataGridWindowGeometry?.IsTopmost ?? false;
        TerminalTopmost = defaults.TerminalWindowGeometry?.IsTopmost ?? false;
        VStripsTopmost = defaults.GetWindowGeometry("VStripsView")?.IsTopmost ?? false;
        FavoritesPanelTopmost = defaults.GetWindowGeometry("FavoritesPanel")?.IsTopmost ?? false;
    }

    private void ResetAppearance(UserPreferences defaults)
    {
        DataGridFontSize = defaults.DataGridFontSize;
        RadarDatablockFontSize = defaults.RadarDatablockFontSize;
        SelectedStarsScopeTextStyleIndex = (int)defaults.StarsScopeTextStyle;
        StarsScopeTextSize = defaults.StarsScopeTextSize;
        SelectedEramScopeTextStyleIndex = (int)defaults.EramScopeTextStyle;
        EramScopeTextSize = defaults.EramScopeTextSize;
        RadarFlyoutFontSize = defaults.RadarFlyoutFontSize;
        GroundDatablockFontSize = defaults.GroundDatablockFontSize;
        GroundLabelFontSize = defaults.GroundLabelFontSize;
        TerminalFontSize = defaults.TerminalFontSize;
        InterfaceFontSize = defaults.InterfaceFontSize;
        StripsZoomPercent = defaults.StripsZoomPercent;
        TdlsZoomPercent = defaults.TdlsZoomPercent;
        SelectedRendererModeIndex = (int)defaults.RendererMode;
        SelectedAppThemeIndex = (int)defaults.AppTheme;
        SetTdlsThemeRow((int)defaults.TdlsTheme);
    }

    private void ResetScenarioDefaults(UserPreferences defaults)
    {
        AutoAcceptEnabled = defaults.AutoAcceptEnabled;
        AutoAcceptDelaySeconds = defaults.AutoAcceptDelaySeconds;
        CommandRunDelayMinSeconds = defaults.CommandRunDelayMinSeconds;
        CommandRunDelayMaxSeconds = defaults.CommandRunDelayMaxSeconds;
        SelectedAutoDeleteIndex = AutoDeleteOverrideToIndex(defaults.AutoDeleteOverride);
        DepartureAutoDeleteDistanceNm = defaults.DepartureAutoDeleteDistanceNm is { } distanceNm ? (decimal)distanceNm : null;
        ValidateDctFixes = defaults.ValidateDctFixes;
        AutoClearedToLandGnd = defaults.AutoClearedToLandGnd;
        AutoClearedToLandTwr = defaults.AutoClearedToLandTwr;
        AutoClearedToLandApp = defaults.AutoClearedToLandApp;
        AutoClearedToLandCtr = defaults.AutoClearedToLandCtr;
        SelectedAutoCrossRunwayModeIndex = (int)defaults.AutoCrossRunwayMode;
        AutoPullUpToParallel = defaults.AutoPullUpToParallel;
        AutoGoArounds = defaults.AutoGoArounds;
        RunScenarioStripMoves = defaults.RunScenarioStripMoves;
        AutoRejectTakeoffOnOccupiedRunway = defaults.AutoRejectTakeoffOnOccupiedRunway;
        AutoArrivalSpacingOnOccupiedRunwayGnd = defaults.AutoArrivalSpacingOnOccupiedRunwayGnd;
        AutoArrivalSpacingOnOccupiedRunwayTwr = defaults.AutoArrivalSpacingOnOccupiedRunwayTwr;
        SelectedVfrCommandsForIfrIndex = (int)defaults.VfrCommandsForIfr;
        SoloTrainingMode = defaults.SoloTrainingMode;
        SoloGoAroundProbabilityPercent = defaults.SoloGoAroundProbabilityPercent;
        SoloParkingInitialCallupIntervalSeconds = SoloPacing.ParkingInitialCallupRateToIntervalSeconds(defaults.SoloParkingInitialCallupRatePercent);
        SoloArrivalGeneratorRatePercent = defaults.SoloArrivalGeneratorRatePercent;
        SelectedSoloAdvisoryPrefillIndex = (int)defaults.SoloAdvisoryPrefill;
        SoloAdvisoryLiveCheck = defaults.SoloAdvisoryLiveCheck;
        RpoShowPilotSpeech = defaults.RpoShowPilotSpeech;
    }

    private void ResetRadar(UserPreferences defaults)
    {
        SelectedScopeFieldMenuStyleIndex = (int)defaults.ScopeFieldMenuStyle;
        ScopeStarsFieldMenus = defaults.ScopeStarsFieldMenus;
        FlashNoLandingClearance = defaults.FlashNoLandingClearance;
        ShowConflictAlerts = defaults.ShowConflictAlerts;
        ShowTypeMismatchHints = defaults.ShowTypeMismatchHints;
        ShowAtpa = defaults.ShowAtpa;
        ShowSpeechBubbles = defaults.ShowSpeechBubbles;
        MvaHintDefaultApp = defaults.MvaHintDefaultApp;
        MvaHintDefaultCtr = defaults.MvaHintDefaultCtr;
        MvaHintDefaultGnd = defaults.MvaHintDefaultGnd;
        MvaHintDefaultTwr = defaults.MvaHintDefaultTwr;
        SpeechBubbleDurationMultiplier = defaults.SpeechBubbleDurationMultiplier;
        ShowWarningSpeechBubbles = defaults.ShowWarningSpeechBubbles;
        StarsDcbScalePercent = defaults.StarsDcbScalePercent;
        EramToolbarScalePercent = defaults.EramToolbarScalePercent;
        ScopeBarScalePercent = defaults.ScopeBarScalePercent;
        SpeechBubblesStayUntilClicked = defaults.SpeechBubblesStayUntilClicked;
        AlwaysShowGroundBubblesOnRadar = defaults.AlwaysShowGroundBubblesOnRadar;
        SyncStudentDatablockColors = defaults.SyncStudentDatablockColors;
        MarkStudentLimitedDatablocks = defaults.MarkStudentLimitedDatablocks;
        SyncStudentLeaderDirection = defaults.SyncStudentLeaderDirection;
        TpaConeHalfAngleDegrees = defaults.TpaConeHalfAngleDegrees;
        ScrollSensitivityPercent = defaults.ScrollSensitivity * 100.0;
        AssignmentTintEnabled = defaults.AssignmentTintEnabled;
        AssignmentTintColor = defaults.AssignmentTintColor;
        UnassignedTintEnabled = defaults.UnassignedTintEnabled;
        UnassignedTintColor = defaults.UnassignedTintColor;
        OtherRpoTintEnabled = defaults.OtherRpoTintEnabled;
        OtherRpoTintColor = defaults.OtherRpoTintColor;
        SelectedColor = defaults.SelectedColor;
    }

    private void ResetGround(UserPreferences defaults)
    {
        GroundColorScheme colors = defaults.GroundColors;
        GroundBackgroundColor = colors.Background;
        GroundTaxiwayColor = colors.Taxiway;
        GroundTaxiLabelColor = colors.TaxiLabel;
        GroundRampEdgeColor = colors.RampEdge;
        GroundHoldShortColor = colors.HoldShort;
        GroundRunwayFillColor = colors.RunwayFill;
        GroundRunwayOutlineColor = colors.RunwayOutline;
        GroundAircraftColor = colors.Aircraft;
        GroundDatablockTextColor = colors.DatablockText;
        GroundBrightness = colors.Brightness;
        GroundSatelliteImageBrightness = defaults.GroundSatelliteImageBrightness;
        AirportEditorShowImagery = defaults.AirportEditorShowImagery;
        SidecarCheckoutFolder = defaults.SidecarCheckoutFolder ?? "";
        AirportEditorImageryBrightness = defaults.AirportEditorImageryBrightness;
        AirportEditorSnapThresholdFt = defaults.AirportEditorSnapThresholdFt;
        AirportEditorSnapTaxiwayVertices = defaults.AirportEditorSnapTaxiwayVertices;
        AirportEditorSnapRunwayVertices = defaults.AirportEditorSnapRunwayVertices;
        AirportEditorSnapParking = defaults.AirportEditorSnapParking;
        AirportEditorSnapSpot = defaults.AirportEditorSnapSpot;
        AirportEditorSnapHelipad = defaults.AirportEditorSnapHelipad;
        GroundVideoMapOverlayBrightness = defaults.GroundVideoMapOverlayBrightness;
        GroundYaatLayoutBrightness = defaults.GroundYaatLayoutBrightness;
        GroundHideDataBlocksByDefault = defaults.GroundHideDataBlocksByDefault;
        GroundShowTaxiRouteOnHover = defaults.GroundShowTaxiRouteOnHover;
        GroundShowAllTaxiRoutes = defaults.GroundShowAllTaxiRoutes;
    }

    private void ResetTerminal(UserPreferences defaults)
    {
        TerminalColorScheme colors = defaults.TerminalColors;
        TerminalCommandColor = colors.Command;
        TerminalResponseColor = colors.Response;
        TerminalSystemColor = colors.System;
        TerminalSayColor = colors.Say;
        TerminalPilotSpeechColor = colors.PilotSpeech;
        TerminalWarningColor = colors.Warning;
        TerminalErrorColor = colors.Error;
        TerminalChatColor = colors.Chat;
        TerminalTdlsColor = colors.Tdls;
        TerminalStripColor = colors.Strip;
        TerminalControllerSayColor = colors.ControllerSay;
        TerminalWhyColor = colors.Why;
        ClearTerminalOnScenarioLoad = defaults.ClearTerminalOnScenarioLoad;
        ResetSoundCues(defaults);
    }

    private void ResetCommandInput(UserPreferences defaults)
    {
        AutoExpandSuggestionOnEnter = defaults.AutoExpandSuggestionOnEnter;
        SelectedSignatureHelpPlacementIndex = defaults.SignatureHelpPlacement == "Below" ? 1 : 0;
    }

    private void ResetCommandVerbs(UserPreferences defaults)
    {
        LoadFromScheme(defaults.CommandScheme);

        // Re-run the test input and the quick-command validation against the reset scheme
        OnTestCommandInputChanged(TestCommandInput);
        RevalidateQuickCommandRows();
    }

    private void ResetMacros(UserPreferences defaults)
    {
        MacroRows.Clear();
        CrcAliasDirectory = defaults.CrcAliasDirectory ?? "";
    }

    private void ResetKeys(UserPreferences defaults)
    {
        CancelKeyCapture();
        foreach (KeybindRow row in KeysSectionKeybindRows)
        {
            row.SetCombo(row.Descriptor.Read(defaults));
        }

        _dialectKeyIsDefault = true;
        RecomputeKeybindClashes();
    }

    // Settings only: downloaded models, the CUDA backend, the Piper voice pack and saved samples stay as they are.
    private void ResetSpeech(UserPreferences defaults)
    {
        CancelKeyCapture();
        SpeechEnabled = defaults.SpeechEnabled;
        AutoFocusInputAfterSpeech = defaults.AutoFocusInputAfterSpeech;
        WhisperModelSize = defaults.WhisperModelSize;
        SelectedWhisperLmKitModel = LmKitModelCatalog.FindById(WhisperLmKitModels, WhisperModelSize);
        LlmModelPath = defaults.LlmModelPath;
        SelectedLlmLmKitModel = LmKitModelCatalog.FindById(LlmLmKitModels, LlmModelPath);
        LlmGpuLayers = defaults.LlmGpuLayers;
        SelectedSttModelCard = SttModelCards.FirstOrDefault(c => c.Engine == defaults.SttEngine);
        SelectedSttMode = defaults.SttMode;
        SelectedSttDevice = defaults.SttDevice;
        PttRow.SetCombo(defaults.PttKey);
        RecomputeKeybindClashes();
        // Before capture: turning telemetry on would tick capture with it.
        SpeechTelemetryEnabled = defaults.SpeechTelemetryEnabled;
        SpeechSampleCaptureEnabled = defaults.SpeechSampleCaptureEnabled;
        SpeechSampleCacheMaxMb = defaults.SpeechSampleCacheMaxMb;
        PilotVoiceEnabled = defaults.PilotVoiceEnabled;
        PilotVoiceVolume = defaults.PilotVoiceVolume;
        PilotVoiceRadioFxEnabled = defaults.PilotVoiceRadioFxEnabled;
    }

    private void ResetAudioDevices(UserPreferences defaults)
    {
        AudioInputDevice = defaults.AudioInputDevice;
        AudioOutputDevice = defaults.AudioOutputDevice;
    }

    private void ResetServerAdmin(UserPreferences defaults)
    {
        IsAdminMode = defaults.IsAdminMode;
        AdminPassword = defaults.AdminPassword;
    }

    /// <summary>
    /// Returns the current ground color scheme from the editor fields (not yet saved).
    /// </summary>
    public GroundColorScheme GetCurrentGroundColors() =>
        new(
            GroundBackgroundColor,
            GroundTaxiwayColor,
            GroundTaxiLabelColor,
            GroundRampEdgeColor,
            GroundHoldShortColor,
            GroundRunwayFillColor,
            GroundRunwayOutlineColor,
            GroundAircraftColor,
            GroundDatablockTextColor,
            GroundBrightness
        );

    // Visual property change handlers — fire VisualSettingsChanged for live preview
    partial void OnGroundBackgroundColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundTaxiwayColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundTaxiLabelColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundRampEdgeColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundHoldShortColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundRunwayFillColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundRunwayOutlineColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundAircraftColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundDatablockTextColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundBrightnessChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundSatelliteImageBrightnessChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundVideoMapOverlayBrightnessChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundYaatLayoutBrightnessChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnAssignmentTintEnabledChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnAssignmentTintColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnUnassignedTintEnabledChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnUnassignedTintColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnOtherRpoTintEnabledChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnOtherRpoTintColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnSelectedColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalCommandColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalResponseColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalSystemColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalSayColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalPilotSpeechColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalWarningColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalErrorColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalChatColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalTdlsColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalStripColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalControllerSayColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalWhyColorChanged(string value) => VisualSettingsChanged?.Invoke();

    partial void OnDataGridFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnRadarDatablockFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnTpaConeHalfAngleDegreesChanged(double value) => VisualSettingsChanged?.Invoke();

    partial void OnRadarFlyoutFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundDatablockFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnGroundLabelFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnTerminalFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnInterfaceFontSizeChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnSelectedAppThemeIndexChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnSelectedTdlsThemeIndexChanged(int value)
    {
        TdlsThemeChangedInDialog = true;
        VisualSettingsChanged?.Invoke();
    }

    partial void OnStripsZoomPercentChanged(int value) => VisualSettingsChanged?.Invoke();

    partial void OnTdlsZoomPercentChanged(int value) => VisualSettingsChanged?.Invoke();

    // A scale typed off its 10 % step snaps to the nearest one in a second change, which raises the preview, so this window's
    // own export never carries a value the importer rejects.
    partial void OnStarsDcbScalePercentChanged(int value)
    {
        int snapped = UserPreferences.SnapBarScalePercent(value);
        if (snapped != value)
        {
            StarsDcbScalePercent = snapped;
            return;
        }

        VisualSettingsChanged?.Invoke();
    }

    partial void OnEramToolbarScalePercentChanged(int value)
    {
        int snapped = UserPreferences.SnapBarScalePercent(value);
        if (snapped != value)
        {
            EramToolbarScalePercent = snapped;
            return;
        }

        VisualSettingsChanged?.Invoke();
    }

    partial void OnScopeBarScalePercentChanged(int value)
    {
        int snapped = UserPreferences.SnapBarScalePercent(value);
        if (snapped != value)
        {
            ScopeBarScalePercent = snapped;
            return;
        }

        VisualSettingsChanged?.Invoke();
    }

    partial void OnGroundHideDataBlocksByDefaultChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnFlashNoLandingClearanceChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnShowConflictAlertsChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnShowTypeMismatchHintsChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnShowAtpaChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnShowSpeechBubblesChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnSpeechBubbleDurationMultiplierChanged(double value) => VisualSettingsChanged?.Invoke();

    partial void OnShowWarningSpeechBubblesChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnAlwaysShowGroundBubblesOnRadarChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnSyncStudentDatablockColorsChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnMarkStudentLimitedDatablocksChanged(bool value) => VisualSettingsChanged?.Invoke();

    partial void OnSyncStudentLeaderDirectionChanged(bool value) => VisualSettingsChanged?.Invoke();

    // ---------- CUDA backend install ----------

    // Cancellation for an in-flight install. Recreated each click so a cancelled task doesn't
    // leak its token into the next run. Null when nothing is downloading.
    private CancellationTokenSource? _cudaInstallCts;

    [RelayCommand]
    private async Task InstallCudaBackendAsync()
    {
        if (CudaBackend is null || CudaBackend.IsBusy)
        {
            return;
        }
        _cudaInstallCts?.Dispose();
        _cudaInstallCts = new CancellationTokenSource();
        try
        {
            await CudaBackend.InstallAsync(_cudaInstallCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // StatusMessage was already set by InstallAsync; no re-surface needed.
        }
        catch (Exception)
        {
            // InstallAsync logs + sets StatusMessage. Swallow here so the command doesn't crash
            // the VM when the user clicks Download while offline.
        }
    }

    [RelayCommand]
    private void CancelCudaBackendInstall() => _cudaInstallCts?.Cancel();

    [RelayCommand]
    private void UninstallCudaBackend() => CudaBackend?.Uninstall();

    // ---------- Piper voice install ----------

    private CancellationTokenSource? _piperVoiceInstallCts;

    [RelayCommand]
    private async Task InstallPiperVoicePackAsync()
    {
        if (PiperVoice.IsBusy)
        {
            return;
        }

        _piperVoiceInstallCts?.Dispose();
        _piperVoiceInstallCts = new CancellationTokenSource();
        try
        {
            await PiperVoice.InstallAsync(_piperVoiceInstallCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // StatusMessage was already set by InstallAsync.
        }
        catch (Exception)
        {
            // InstallAsync logs + sets StatusMessage. Keep Settings open when offline or when
            // GitHub is unavailable.
        }
    }

    [RelayCommand]
    private void CancelPiperVoicePackInstall() => _piperVoiceInstallCts?.Cancel();

    [RelayCommand]
    private void UninstallPiperVoicePack() => PiperVoice.Uninstall();

    /// <summary>
    /// Releases the STT downloads and disposes the install cancellation sources without cancelling them: an install the
    /// window started keeps running after it closes. Harmless when called again.
    /// </summary>
    public void Dispose()
    {
        ReleaseSttDownloads();
        _cudaInstallCts?.Dispose();
        _piperVoiceInstallCts?.Dispose();
    }

    /// <summary>
    /// Opens the on-disk speech-samples directory in the OS file explorer. The folder may not
    /// exist yet if the user has never enabled capture — create it on demand so the explorer
    /// window isn't empty.
    /// </summary>
    [RelayCommand]
    private void OpenSpeechSamplesFolder()
    {
        string path = _speechSampleStore?.RootDirectory ?? YaatPaths.Combine("speech-samples");
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.FailedToOpenSpeechSamplesFolder(ex, path);
        }
    }

    /// <summary>
    /// Deletes every persisted speech sample. No prompt — the action is destructive but the
    /// only data lost is local diagnostic samples the user already opted in to capture; we
    /// don't gate it behind a "are you sure" dialog because the user already had to find the
    /// button in an Expander they explicitly opened.
    /// </summary>
    [RelayCommand]
    private void DeleteAllSpeechSamples() => _speechSampleStore?.DeleteAll();

    // ---------- Speech recognition model, mode, device and GPU runtime ----------

    /// <summary>The Device row's reason when the card can run GPU speech but the GPU runtime is not installed.</summary>
    public const string GpuRuntimeMissingReason = "The GPU runtime is not installed.";

    /// <summary>The note Remove shows when this session runs on the GPU runtime, so it is removed at the next start instead.</summary>
    public const string GpuRuntimeRemovalScheduledText = "The GPU runtime will be removed when YAAT next starts.";

    private const string RunningOnCpuSuffix = " Running on CPU";

    private readonly SttDownloads _sttDownloads;
    private readonly bool _ownsSttDownloads;
    private readonly SttBenchService? _sttBench;
    private (bool Available, string? Reason)? _sttNbest;
    private GpuSupport? _gpuSupport;
    private bool _sttDownloadsReleased;

    /// <summary>The app-lifetime downloads this view model shows.</summary>
    public SttDownloads SttDownloads => _sttDownloads;

    /// <summary>The model picker's cards: one per manifest model in manifest order, then the legacy Whisper card.</summary>
    public IReadOnlyList<SttModelCardViewModel> SttModelCards { get; }

    /// <summary>The selected model card; null only when the saved engine's model is missing from an unreadable manifest.</summary>
    [ObservableProperty]
    private SttModelCardViewModel? _selectedSttModelCard;

    /// <summary>The selected decoding mode; kept as saved while Accurate is unavailable.</summary>
    [ObservableProperty]
    private SttMode _selectedSttMode;

    /// <summary>The selected device; kept as saved while the GPU is unavailable.</summary>
    [ObservableProperty]
    private SttDevice _selectedSttDevice;

    /// <summary>The note under Remove GPU runtime once a removal was scheduled for the next start; empty otherwise.</summary>
    [ObservableProperty]
    private string _gpuRuntimeRemovalText = "";

    /// <summary>Whether the GPU runtime's removal is scheduled for the next start; re-read after each Remove.</summary>
    [ObservableProperty]
    private bool _isGpuRuntimeRemovalScheduled;

    /// <summary>The GPU runtime installer's state on the UI thread; null on a platform without a GPU runtime.</summary>
    public UiThreadMirror? GpuRuntime { get; }

    /// <summary>Whether the last Apply changed the saved speech-recognition engine or mode, so the host swaps the engine.</summary>
    public bool LastApplyChangedSttEngineOrMode { get; private set; }

    /// <summary>
    /// Whether the last Apply changed a model the speech pipeline has to load: the LLM's path or GPU layers, or the Whisper size
    /// while Whisper is the engine. The window warms them with no engine swap.
    /// </summary>
    public bool LastApplyChangedSpeechModels { get; private set; }

    /// <summary>Whether the Whisper size picker shows: only while the Whisper card is selected.</summary>
    public bool IsWhisperSizePickerVisible => SelectedSttModelCard?.IsWhisper == true;

    /// <summary>
    /// Whether the Accurate radio is enabled: exactly when nothing rules it out, so the radio and the reason beside it
    /// can never disagree.
    /// </summary>
    public bool IsAccurateAvailable => AccurateUnavailableReason is null;

    /// <summary>
    /// Why Accurate is disabled, shown beside it; null while it is available. The rule itself lives in
    /// <see cref="SttModelCardViewModel.AccurateUnavailableReason"/> so Speech Debug names the same mode. With no card (an
    /// unreadable manifest) no engine is Whisper, so the n-best check alone decides it.
    /// </summary>
    public string? AccurateUnavailableReason =>
        SttModelCardViewModel.AccurateUnavailableReason(
            SelectedSttModelCard?.Engine ?? SttEngine.RasrV2Fp32,
            _sttNbest ?? (Available: true, Reason: null)
        );

    /// <summary>Whether the GPU check is still running; the GPU radio is disabled meanwhile.</summary>
    public bool IsGpuChecking => _gpuSupport is null;

    /// <summary>Whether GPU speech can run now: the card and driver are supported and the GPU runtime is installed.</summary>
    public bool IsGpuAvailable => (_gpuSupport is { IsSupported: true }) && (GpuRuntime?.IsInstalled == true);

    /// <summary>
    /// The Device row's text: the GPU check, why a saved GPU pick runs on the CPU, or why the GPU fell back to the CPU, at
    /// startup or when the model loaded (read live, so a later load's fallback shows while the window is open).
    /// </summary>
    public string DeviceStatusText
    {
        get
        {
            if (_gpuSupport is not { } support)
            {
                return CudaDriverProbe.CheckingText;
            }
            if ((SelectedSttDevice == SttDevice.Gpu) && !IsGpuAvailable)
            {
                return (support.IsSupported ? GpuRuntimeMissingReason : support.Reason) + RunningOnCpuSuffix;
            }
            if (!support.IsSupported)
            {
                return support.Reason;
            }
            return SherpaNativeLoader.CpuFallbackReason ?? "";
        }
    }

    /// <summary>Whether the Device row's text is a warning: a saved GPU pick that runs on the CPU, once the GPU check has returned.</summary>
    public bool IsDeviceStatusWarning => (SelectedSttDevice == SttDevice.Gpu) && !IsGpuAvailable && !IsGpuChecking;

    /// <summary>Whether the selected device differs from the native set this process loaded, which only a restart changes.</summary>
    public bool IsSttRestartNeeded => SelectedSttDevice != ((SherpaNativeLoader.LoadedSet == SherpaNativeSet.Cuda) ? SttDevice.Gpu : SttDevice.Cpu);

    /// <summary>
    /// Stops mirroring the app-lifetime downloads, which keep running; disposes them too when this view model built its own.
    /// The Settings window calls it when it closes. Harmless when called again.
    /// </summary>
    public void ReleaseSttDownloads()
    {
        if (_sttDownloadsReleased)
        {
            return;
        }
        _sttDownloadsReleased = true;
        SherpaNativeLoader.CpuFallbackReasonChanged -= OnCpuFallbackReasonChanged;
        _sttDownloads.EngineLoadingChanged -= OnSttEngineLoadingChanged;
        _sttBench?.Changed -= OnSttBenchChanged;
        if (GpuRuntime is not null)
        {
            GpuRuntime.PropertyChanged -= OnGpuRuntimeChanged;
            GpuRuntime.Dispose();
        }
        foreach (SttModelCardViewModel card in SttModelCards)
        {
            card.Dispose();
        }
        if (_ownsSttDownloads)
        {
            _sttDownloads.Dispose();
        }
    }

    /// <summary>Whether Settings > Speech shows the benchmark row: only with a benchmark service to open.</summary>
    public bool IsBenchmarkAvailable => _sttBench is not null;

    /// <summary>The benchmark line's text before the failed count; the whole line when nothing failed.</summary>
    [ObservableProperty]
    private string _benchmarkSummaryText = "";

    /// <summary>The benchmark line's failed count, drawn as a warning; empty when no row failed.</summary>
    [ObservableProperty]
    private string _benchmarkFailedText = "";

    /// <summary>The benchmark line's figures for the saved setting; empty when its row did not succeed in the last run.</summary>
    [ObservableProperty]
    private string _benchmarkSummaryTail = "";

    /// <summary>
    /// Shows a model, mode and device saved elsewhere (the benchmark window's Apply) as selected, without saving, so a later
    /// OK or Apply here writes the same values back.
    /// </summary>
    /// <param name="engine">The saved model; a model with no card selects none, so Apply keeps the saved model.</param>
    /// <param name="mode">The saved mode.</param>
    /// <param name="device">The saved device.</param>
    public void ShowSavedSttChoice(SttEngine engine, SttMode mode, SttDevice device)
    {
        SelectedSttModelCard = SttModelCards.FirstOrDefault(c => c.Engine == engine);
        SelectedSttMode = mode;
        SelectedSttDevice = device;
        RefreshBenchmark();
    }

    // Raised on whichever thread the run is on.
    private void OnSttBenchChanged() => Dispatcher.UIThread.Post(RefreshBenchmark);

    private void RefreshBenchmark()
    {
        // A post queued before the release can still arrive after it.
        if (_sttDownloadsReleased)
        {
            return;
        }
        if (_sttBench is { } bench)
        {
            SttBenchSummaryLine line = SttBenchText.SettingsSummary(
                new SttBenchSnapshot(bench.State, bench.Progress, bench.StatusMessage, bench.LastRun),
                (_preferences.SttEngine, _preferences.SttMode, _preferences.SttDevice),
                TimeZoneInfo.Local
            );
            BenchmarkSummaryText = line.Lead;
            BenchmarkFailedText = line.Failed;
            BenchmarkSummaryTail = line.Tail;
        }
        UpdateCardMeasured();
    }

    private void UpdateCardMeasured()
    {
        SttBenchLastRun? lastRun = _sttBench?.LastRun;
        foreach (SttModelCardViewModel card in SttModelCards)
        {
            card.MeasuredText = SttBenchText.CardMeasured(lastRun, card.Engine, SelectedSttMode, SelectedSttDevice);
        }
    }

    private static SttDownloads NewOwnedSttDownloads() =>
        new(SttDownloads.DefaultManifestPath, SttModelInstaller.InstallRootDefault, TimeProvider.System);

    private static List<SttModelCardViewModel> BuildSttModelCards(SttDownloads downloads, SttEngine defaultEngine)
    {
        List<SttModelCardViewModel> cards = [];
        foreach (SttModelDownload model in downloads.Models)
        {
            SttEngine? engine = Enum.GetValues<SttEngine>().Where(e => e.ManifestModelId() == model.Id).Select(e => (SttEngine?)e).FirstOrDefault();
            SttModelInstaller? installer = downloads.ModelInstaller(model.Id);
            if ((engine is not { } modelEngine) || (installer is null))
            {
                Log.TheSTTDownloadManifestListsModel(model.Id);
                continue;
            }
            cards.Add(
                SttModelCardViewModel.ForModel(
                    modelEngine,
                    model,
                    installer,
                    downloads.ModelRoot,
                    modelEngine == defaultEngine,
                    a => Dispatcher.UIThread.Post(a)
                )
            );
        }
        cards.Add(SttModelCardViewModel.ForWhisper());
        return cards;
    }

    private void WatchSttDownloads()
    {
        _sttDownloads.EngineLoadingChanged += OnSttEngineLoadingChanged;
        GpuRuntime?.PropertyChanged += OnGpuRuntimeChanged;
        _ = ApplyNbestAvailabilityWhenReadyAsync();
        _ = ApplyGpuSupportWhenReadyAsync();
        UpdateSttCardLoading();
    }

    private async Task ApplyNbestAvailabilityWhenReadyAsync()
    {
        try
        {
            (bool Available, string? Reason) nbest = await _sttDownloads.NbestAvailability.ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                _sttNbest = nbest;
                OnPropertyChanged(nameof(IsAccurateAvailable));
                OnPropertyChanged(nameof(AccurateUnavailableReason));
            });
        }
        catch (Exception ex)
        {
            Log.TheNBestCheckOfThe(ex);
        }
    }

    private async Task ApplyGpuSupportWhenReadyAsync()
    {
        try
        {
            GpuSupport support = await _sttDownloads.GpuSupport.ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                _gpuSupport = support;
                OnPropertyChanged(nameof(IsGpuChecking));
                NotifyGpuState();
            });
        }
        catch (Exception ex)
        {
            Log.TheGPUCheckFailedSettingsKeeps(ex);
        }
    }

    private void NotifyGpuState()
    {
        OnPropertyChanged(nameof(IsGpuAvailable));
        OnPropertyChanged(nameof(DeviceStatusText));
        OnPropertyChanged(nameof(IsDeviceStatusWarning));
    }

    private void OnGpuRuntimeChanged(object? sender, PropertyChangedEventArgs e)
    {
        NotifyGpuState();
        DownloadGpuRuntimeCommand.NotifyCanExecuteChanged();
        CancelGpuRuntimeCommand.NotifyCanExecuteChanged();
        RemoveGpuRuntimeCommand.NotifyCanExecuteChanged();
    }

    private bool CanDownloadGpuRuntime() => GpuRuntime is { IsBusy: false, IsInstalled: false };

    private bool CanCancelGpuRuntime() => GpuRuntime is { IsBusy: true };

    private bool CanRemoveGpuRuntime() => GpuRuntime is { IsBusy: false, IsInstalled: true };

    // Raised on the thread that swaps the engine; the cards are touched on the UI thread only.
    private void OnSttEngineLoadingChanged() => Dispatcher.UIThread.Post(UpdateSttCardLoading);

    private void OnCpuFallbackReasonChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            // A post queued before the window released still runs; a released view model raises nothing.
            if (!_sttDownloadsReleased)
            {
                OnPropertyChanged(nameof(DeviceStatusText));
            }
        });

    private void UpdateSttCardLoading()
    {
        if (_sttDownloadsReleased)
        {
            return;
        }
        bool loading = _sttDownloads.IsEngineLoading;
        foreach (SttModelCardViewModel card in SttModelCards)
        {
            card.IsLoading = loading && ReferenceEquals(card, SelectedSttModelCard);
        }
    }

    partial void OnSelectedSttModelCardChanged(SttModelCardViewModel? value)
    {
        OnPropertyChanged(nameof(IsWhisperSizePickerVisible));
        OnPropertyChanged(nameof(IsAccurateAvailable));
        OnPropertyChanged(nameof(AccurateUnavailableReason));
        UpdateSttCardLoading();
    }

    partial void OnSelectedSttDeviceChanged(SttDevice value)
    {
        OnPropertyChanged(nameof(DeviceStatusText));
        OnPropertyChanged(nameof(IsDeviceStatusWarning));
        OnPropertyChanged(nameof(IsSttRestartNeeded));
        UpdateCardMeasured();
    }

    partial void OnSelectedSttModeChanged(SttMode value) => UpdateCardMeasured();

    [RelayCommand(CanExecute = nameof(CanDownloadGpuRuntime))]
    private async Task DownloadGpuRuntimeAsync()
    {
        if (_sttDownloads.Gpu is not { } gpu)
        {
            return;
        }
        // No token of this window's: the installer's own Cancel stops the download from any later Settings window too.
        try
        {
            await gpu.InstallAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.TheGPURuntimeDownloadWasCancelled();
        }
        catch (Exception ex)
        {
            // The installer logged the failure (or the refusal) and set its StatusMessage, which the group shows.
            Log.TheGPURuntimeDownloadDidNot(ex);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelGpuRuntime))]
    private void CancelGpuRuntime() => _sttDownloads.Gpu?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRemoveGpuRuntime))]
    private async Task RemoveGpuRuntimeAsync()
    {
        if (_sttDownloads.Gpu is not { } gpu)
        {
            return;
        }
        try
        {
            if (SherpaNativeLoader.LoadedSet == SherpaNativeSet.Cuda)
            {
                gpu.ScheduleRemovalOnNextStart();
                GpuRuntimeRemovalText = GpuRuntimeRemovalScheduledText;
            }
            else
            {
                // Uninstall deletes about a gigabyte synchronously, so it runs off the UI thread.
                await Task.Run(gpu.Uninstall).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // The installer set its StatusMessage (a refusal or the failure), which the group shows.
            Log.RemovingTheGPURuntimeFailed(ex);
        }
        IsGpuRuntimeRemovalScheduled = gpu.IsRemovalScheduled;
    }
}

internal static partial class SettingsViewModelLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to load the LM-Kit model catalogs for the Settings window")]
    internal static partial void FailedToLoadTheLMKit(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to open speech-samples folder {Path}")]
    internal static partial void FailedToOpenSpeechSamplesFolder(this ILogger logger, Exception ex, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The STT download manifest lists model {Id}, which no speech-recognition engine runs; it gets no card"
    )]
    internal static partial void TheSTTDownloadManifestListsModel(this ILogger logger, string id);

    [LoggerMessage(Level = LogLevel.Error, Message = "The n-best check of the sherpa-onnx native failed; Accurate stays available in Settings")]
    internal static partial void TheNBestCheckOfThe(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "The GPU check failed; Settings keeps showing it as running")]
    internal static partial void TheGPUCheckFailedSettingsKeeps(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "The GPU runtime download was cancelled")]
    internal static partial void TheGPURuntimeDownloadWasCancelled(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GPU runtime download did not complete")]
    internal static partial void TheGPURuntimeDownloadDidNot(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the GPU runtime failed")]
    internal static partial void RemovingTheGPURuntimeFailed(this ILogger logger, Exception ex);
}
