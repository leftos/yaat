using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Sim;
using Yaat.Sim.Commands;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Typing on the Scope: with the canvas focused, the entry shows in the Scope's own area under its kind label, Enter runs it
/// through the send path and shows the response there, Esc clears it before it disarms the Rings tool, and the main command
/// line's text and status stay as they were. STARS draws one area under the SSA; ERAM and Mixed draw the MCA and the Response
/// Area at the bottom left. F3, F4, F5, F6, F7, F9, F11, F13, Shift+F3 and End start their STARS entries (on Mixed, per the
/// selected track's dialect).
/// </summary>
public class ScopeEntryTests
{
    private const string Untouched = "UNTOUCHED LINE";

    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window)> ShowScopeAsync(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = profile;
        // No server here: an ERAM entry is answered ACCEPT, so the tests that only walk the history stay hermetic.
        scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        main.CommandText = Untouched;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return (main, scope, view, window);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void FocusCanvas(Window window, ScopeView view)
    {
        Point? inWindow = view.Canvas.TranslatePoint(new Point(view.Canvas.Bounds.Width / 2, view.Canvas.Bounds.Height / 2), window);
        Assert.NotNull(inWindow);
        window.MouseDown(inWindow.Value, MouseButton.Left);
        window.MouseUp(inWindow.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string text)
    {
        window.KeyTextInput(text);
        Settle(window);
    }

    private static async Task EnterAsync(Window window, ScopeViewModel scope)
    {
        window.DispatchKey(Key.Enter);
        await scope.LastEntryRun;
        Settle(window);
    }

    private static List<string> Lines(Control area) => [.. area.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];

    private static RawInputModifiers ActionModifier => PlatformHelper.IsMacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    // A colour of the entry areas as the overlay draws it: scaled by the Scope's FDB brightness.
    private static Color Drawn(ScopeViewModel scope, string hex)
    {
        SKColor scaled = ScopeBrightness.Apply(SKColor.Parse(hex), scope.Brightness.Fdb);
        return Color.FromArgb(scaled.Alpha, scaled.Red, scaled.Green, scaled.Blue);
    }

    private static List<Color> Colours(Control area) =>
        [.. area.GetVisualDescendants().OfType<TextBlock>().Select(t => Assert.IsType<SolidColorBrush>(t.Foreground).Color)];

    private static async Task RunEntryAsync(ScopeViewModel scope, string entry)
    {
        Assert.True(ScopeKeyedEntry.Type(scope, entry));
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;
    }

    // The point of the control's top-left (or bottom-left, at its height) in the view.
    private static Point Corner(Control control, ScopeView view, bool bottom)
    {
        Point? point = control.TranslatePoint(new Point(0, bottom ? control.Bounds.Height : 0), view);
        Assert.NotNull(point);
        return point.Value;
    }

    /// <summary>A STARS Scope's preview takes printable ASCII only, upper-cased as typed, as CRC's does; ERAM keeps the text as typed.</summary>
    [AvaloniaFact]
    public async Task TypingOnAStarsScope_UpperCasesThePreview_AndDropsNonAsciiText()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;

            Assert.True(ScopeKeyedEntry.Type(scope, "*t1é\t"));
            Assert.False(ScopeKeyedEntry.Type(scope, "é"));
            Assert.Equal("*T1", scope.EntryText);

            // A $ entry is a YAAT command: it keeps its text as typed.
            scope.ClearEntry();
            Assert.True(ScopeKeyedEntry.Type(scope, "$"));
            Assert.True(ScopeKeyedEntry.Type(scope, " ual1 fh 270é"));
            Assert.Equal("$ ual1 fh 270é", scope.EntryText);

            scope.ClearEntry();
            scope.ProfileKind = ScopeProfileKind.Eram;
            Assert.True(ScopeKeyedEntry.Type(scope, "qf ual1"));
            Assert.Equal("qf ual1", scope.EntryText);
        }
    }

    [AvaloniaFact]
    public async Task TypingWithTheCanvasFocused_ShowsThePreview_AndLeavesTheCommandLineAlone()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "$UAL238 FH 270");

            Assert.Equal("$UAL238 FH 270", scope.EntryText);
            Assert.True(view.EntryLayer.StarsArea.IsVisible);
            List<string> lines = Lines(view.EntryLayer.StarsArea);
            Assert.Equal(2, lines.Count);
            Assert.StartsWith("$ FH", lines[0], StringComparison.Ordinal);
            Assert.Equal("$UAL238 FH 270_", lines[1]);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A staged entry on STARS takes the place of the response in its one area, as a typed one does.</summary>
    [AvaloniaFact]
    public async Task StageEntry_OnStars_ClearsTheShownResponse()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Stars;
        AddAircraft(main, "UAL238", 5000);
        await RunEntryAsync(scope, "$UAL238 FH 270");
        Assert.NotNull(scope.EntryResponse);

        scope.StageEntry("UAL238", "SPD 250");

        Assert.Equal("$ UAL238 SPD 250", scope.EntryText);
        Assert.Null(scope.EntryResponse);
    }

    /// <summary>A stage leaves the history walk, so Down has no recalled line to step from.</summary>
    [AvaloniaFact]
    public async Task StageEntry_AfterARecall_ResetsTheHistoryIndex()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        AddAircraft(main, "UAL238", 5000);
        await RunEntryAsync(scope, "$UAL238 FH 270");
        Assert.True(scope.WalkEntryHistory(older: true));

        scope.StageEntry("UAL238", "SPD 250");

        Assert.False(scope.WalkEntryHistory(older: false));
    }

    // A bare ERAM entry staged from a field click (a Shift+click on a scope-data row, the HSF indicator or the VCI cell).

    /// <summary>The bare entry replaces the preview, never appends, even to a <c>$</c> entry for the same aircraft.</summary>
    [AvaloniaFact]
    public async Task StageEramText_ReplacesAPilotEntryForTheSameAircraft_WithExactlyTheEntry()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        AddAircraft(main, "UAL238", 5000);
        Assert.True(ScopeKeyedEntry.Type(scope, "$ UAL238 CM 80"));

        scope.StageEramText("UAL238", "QQ 110 UAL238");

        Assert.Equal("QQ 110 UAL238", scope.EntryText);
    }

    [AvaloniaFact]
    public async Task StageEramText_ReplacesATypedEntry_WithExactlyTheEntry()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        AddAircraft(main, "UAL238", 5000);
        Assert.True(ScopeKeyedEntry.Type(scope, "QU KSFO"));

        scope.StageEramText("UAL238", "QS UAL238");

        Assert.Equal("QS UAL238", scope.EntryText);
    }

    [AvaloniaFact]
    public async Task StageEramText_AfterARecall_ResetsTheHistoryIndex()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        AddAircraft(main, "UAL238", 5000);
        await RunEntryAsync(scope, "QQ 250 UAL238");
        Assert.True(scope.WalkEntryHistory(older: true));

        scope.StageEramText("UAL238", "QQ 110 UAL238");

        Assert.False(scope.WalkEntryHistory(older: false));
    }

    [AvaloniaFact]
    public async Task StageEramText_ClearsTheShownResponse()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        AddAircraft(main, "UAL238", 5000);
        await RunEntryAsync(scope, "QQ 250 UAL238");
        Assert.NotNull(scope.EntryResponse);

        scope.StageEramText("UAL238", "QQ 110 UAL238");

        Assert.Null(scope.EntryResponse);
    }

    [AvaloniaFact]
    public async Task StageEramText_ThenEnter_SendsTheEntryWithTheTrackAsThePick()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        var sent = new List<ScopeEramEntryDto>();
        scope.EramEntrySender = dto =>
        {
            sent.Add(dto);
            return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        };
        AddAircraft(main, "UAL238", 5000);

        scope.StageEramText("UAL238", "QQ 110 UAL238");
        Assert.True(scope.ExecuteEntry());
        await scope.LastEntryRun;

        ScopeEramEntryDto dto = Assert.Single(sent);
        Assert.Equal(["QQ", "110", "UAL238"], dto.Tokens);
        Assert.Equal([new ScopeEramPickDto(2, "UAL238")], dto.Picks);
    }

    [AvaloniaFact]
    public async Task Enter_RunsTheEntry_AndShowsTheResponse()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AddAircraft(main, "UAL238", 5000);
            string statusBefore = main.StatusText;
            FocusCanvas(window, view);
            Type(window, "$UAL238 FH 270");

            await EnterAsync(window, scope);

            Assert.Equal("", scope.EntryText);
            Assert.Equal("UAL238 FH 270", scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "Command error: Not connected.", "$UAL238 FH 270", []), scope.EntryResponse);
            Assert.Equal(["Command error: Not connected.", "$UAL238 FH 270"], Lines(view.EntryLayer.StarsArea));
            Assert.Contains(main.CommandHistory, h => h.Command == "$UAL238 FH 270");
            Assert.Equal(statusBefore, main.StatusText);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A pilot command typed without <c>$</c> is no Scope entry: nothing is sent, and the answer names the prefix.</summary>
    [AvaloniaFact]
    public async Task APilotCommandWithoutDollar_WithATrackSelected_SendsNothing_AndAnswersFormat()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AircraftModel ac = AddAircraft(main, "UAL238", 5000);
            FocusCanvas(window, view);
            main.SelectedAircraft = ac;
            Type(window, "FH 270");

            await EnterAsync(window, scope);

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "FORMAT - $ FOR A YAAT COMMAND", "FH 270", []), scope.EntryResponse);
            Assert.Equal("FORMAT - $ FOR A YAAT COMMAND", Lines(view.EntryLayer.StarsArea)[0]);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// On the ERAM path an entry that reads as nothing answers CRC's "&lt;word&gt; FORMAT"; the STARS path keeps YAAT's
    /// FormatMessage.
    /// </summary>
    [AvaloniaFact]
    public async Task APilotCommandWithoutDollar_OnEram_AnswersTheWordWithFormat()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, "FH 270");

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "FH FORMAT", "FH 270", []), scope.EntryResponse);
        }
    }

    /// <summary>On Mixed without a STARS-owned track the ERAM side reads the entry, so it answers CRC's "&lt;word&gt; FORMAT".</summary>
    [AvaloniaFact]
    public async Task APilotCommandWithoutDollar_OnMixedWithoutAStarsOwnedTrack_AnswersTheWordWithFormat()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;

            await RunEntryAsync(scope, "FH 270");

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "FH FORMAT", "FH 270", []), scope.EntryResponse);
        }
    }

    /// <summary>A slow entry's answer, landing after a later entry was answered, leaves the later answer shown.</summary>
    [AvaloniaFact]
    public async Task ASlowEntrysLateAnswer_DoesNotOverwriteALaterEntrysAnswer()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL238", 5000);
            var slow = new TaskCompletionSource<ScopeEramEntryResultDto>();
            scope.EramEntrySender = _ => slow.Task;
            Assert.True(ScopeKeyedEntry.Type(scope, "QQ 250 UAL238"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;

            await RunEntryAsync(scope, ".scope range 60");
            ScopeEntryResponse? later = scope.EntryResponse;
            Assert.NotNull(later);
            Assert.Equal(".scope range 60", later.Echo);

            slow.SetResult(new ScopeEramEntryResultDto(true, ["LATE"], null));
            await slowRun;

            Assert.Same(later, scope.EntryResponse);
        }
    }

    private static readonly ScopeStarsEntryDto VfrPlanFunction = new("VfrPlan", "N123AB OAK C172 045", null, null, null, null);

    private static readonly ScopeStarsEntryDto FlightDataFunction = new("FlightData", "N123AB C172 OAK", null, null, null, null);

    /// <summary>A STARS function the server accepts is sent as given, joins the history and shows nothing, as CRC clears its preview.</summary>
    [AvaloniaFact]
    public async Task AStarsServerFunction_Accepted_IsSent_AndShowsNothing()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(false, "FORMAT", null));
            await scope.RunStarsServerText("VP N123AB", VfrPlanFunction);
            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            await scope.RunStarsServerText("VP N123AB OAK C172 045", VfrPlanFunction);

            Assert.Equal(VfrPlanFunction, sent);
            Assert.Null(scope.EntryResponse);
            Assert.Equal("", scope.EntryText);
            Assert.Contains(main.CommandHistory, item => item.Command == "VP N123AB OAK C172 045");
        }
    }

    private static readonly List<string> PlanReadout = ["N123AB C172/A 0323", "KOAK 045"];

    /// <summary>F9, V and a click on a track sends the VFR plan function with the voice letter and the clicked track as its slew.</summary>
    [AvaloniaFact]
    public async Task F9VoiceLetter_ThenAClickOnATrack_SendsVfrPlanWithTheSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F9, KeyModifiers.None));
            Assert.True(ScopeKeyedEntry.Type(scope, "V"));
            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("VfrPlan", "V", "AAL1", null, null, null), sent);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A free-text VP followed by a click on a track sends the click as the slew, never as plan text.</summary>
    [AvaloniaFact]
    public async Task FreeTextVp_ThenAClickOnATrack_SendsTheClickAsTheSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(ScopeKeyedEntry.Type(scope, "VP N123AB OAK C172 045"));
            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("VfrPlan", "N123AB OAK C172 045", "AAL1", null, null, null), sent);
        }
    }

    /// <summary>On Mixed with a STARS-owned track selected, F9, V and Enter send the voice letter with the selected track as the slew.</summary>
    [AvaloniaFact]
    public async Task F9VoiceLetter_OnMixed_WithAStarsOwnedTrackSelected_EnterSendsItAsTheSlew()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            window.DispatchKey(Key.F9);
            Assert.True(ScopeKeyedEntry.Type(scope, "V"));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("VfrPlan", "V", "AAL1", null, null, null), sent);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>F9, V and Enter with no track clicked or selected answers FORMAT and sends nothing.</summary>
    [AvaloniaFact]
    public async Task F9VoiceLetter_WithNothingSelected_AnswersFormat_AndSendsNothing()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            bool sent = false;
            scope.StarsEntrySender = _ =>
            {
                sent = true;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F9, KeyModifiers.None));
            Assert.True(ScopeKeyedEntry.Type(scope, "V"));
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.False(sent);
            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal(StarsErrorText.Format, scope.EntryResponse?.Message);
        }
    }

    /// <summary>An accepted VP whose server answers a readout shows its two lines, as CRC's readout area does, and no echo.</summary>
    [AvaloniaFact]
    public async Task AnAcceptedVfrPlan_ShowsTheServersTwoReadoutLines()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, PlanReadout));
            };

            await RunEntryAsync(scope, "VP N123AB OAK C172 045");

            Assert.Equal(VfrPlanFunction, sent);
            Assert.Equal(ScopeResponseKind.Readout, scope.EntryResponse?.Kind);
            Assert.Equal(PlanReadout, scope.EntryResponseLines.Select(line => line.Text));
            Assert.All(scope.EntryResponseLines, line => Assert.True(line.IsMessage));
        }
    }

    /// <summary>An accepted VP with no readout (a voice type) shows nothing.</summary>
    [AvaloniaFact]
    public async Task AnAcceptedVfrPlanWithNoReadout_ShowsNothing()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(true, null, []));

            await RunEntryAsync(scope, "VP N123AB OAK C172 045");

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A refused VP shows the refusal, never a readout, as CRC shows the error in place of the readout.</summary>
    [AvaloniaFact]
    public async Task ARefusedVfrPlan_ShowsTheRefusal()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(false, "Dup new id.", PlanReadout));

            await RunEntryAsync(scope, "VP N123AB OAK C172 045");

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("DUP NEW ID", scope.EntryResponse?.Message);
        }
    }

    /// <summary>The next key typed clears the readout, as CRC's ClearOutput does.</summary>
    [AvaloniaFact]
    public async Task TheNextTypedKey_ClearsTheReadout()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(true, null, PlanReadout));
            await RunEntryAsync(scope, "VP N123AB OAK C172 045");
            Assert.Equal(ScopeResponseKind.Readout, scope.EntryResponse?.Kind);

            Assert.True(ScopeKeyedEntry.Type(scope, "A"));

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A free-text DA followed by a click on a track sends the click as the slew, never as the parameter text.</summary>
    [AvaloniaFact]
    public async Task FreeTextDa_ThenAClickOnATrack_SendsFlightDataWithTheClickAsTheSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(ScopeKeyedEntry.Type(scope, "DA N123AB C172 OAK"));
            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("FlightData", "N123AB C172 OAK", "AAL1", null, null, null), sent);
        }
    }

    /// <summary>A DA with a track selected and no click sends no slew: only a clicked track is DA's slew.</summary>
    [AvaloniaFact]
    public async Task FreeTextDa_WithATrackSelectedAndNoClick_SendsNoSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            await RunEntryAsync(scope, "DA N123AB C172 OAK");

            Assert.Equal(FlightDataFunction, sent);
        }
    }

    /// <summary>An accepted DA whose server answers a readout shows its two lines, as CRC's readout area does, and no echo.</summary>
    [AvaloniaFact]
    public async Task AnAcceptedFlightData_ShowsTheServersTwoReadoutLines()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, PlanReadout));
            };

            await RunEntryAsync(scope, "DA N123AB C172 OAK");

            Assert.Equal(FlightDataFunction, sent);
            Assert.Equal(ScopeResponseKind.Readout, scope.EntryResponse?.Kind);
            Assert.Equal(PlanReadout, scope.EntryResponseLines.Select(line => line.Text));
        }
    }

    /// <summary>A refused DA shows the refusal in place of any readout, as CRC shows the error.</summary>
    [AvaloniaFact]
    public async Task ARefusedFlightData_ShowsTheRefusal()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(false, "Dup new id.", PlanReadout));

            await RunEntryAsync(scope, "DA N123AB C172 OAK");

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("DUP NEW ID", scope.EntryResponse?.Message);
        }
    }

    /// <summary>
    /// A DA started by F6 with no text typed sends a clicked track's callsign as the parameter and no slew: CRC's DA reads a
    /// leading callsign field, and the server's DA ignores a slew.
    /// </summary>
    [AvaloniaFact]
    public async Task Da_ThenAClickOnATrackWithNoText_SendsTheCallsignAsTheParameterAndNoSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F6, KeyModifiers.None));
            scope.LeftClickTrack("AAL1");
            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("FlightData", "AAL1", null, null, null, null), sent);
        }
    }

    /// <summary>F13 on STARS starts a CO entry, and Enter on it bare sends the Coordination function with no text and no slew.</summary>
    [AvaloniaFact]
    public async Task F13_OnStars_StartsCo_AndEnterSendsCoordination()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            main.SelectedAircraft = AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };
            FocusCanvas(window, view);

            window.DispatchKey(Key.F13);
            Assert.Equal("CO", scope.EntryKey?.Command);
            await EnterAsync(window, scope);

            Assert.Equal(new ScopeStarsEntryDto("Coordination", "", null, null, null, null), sent);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A CO entry followed by a click on a track sends the callsign as text, never as the slew: CRC's CO names its flight by
    /// FLID in its text.
    /// </summary>
    [AvaloniaFact]
    public async Task CoText_ThenAClickOnATrack_SendsTheCallsignAsText_NoSlew()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(ScopeKeyedEntry.Type(scope, "CO P1"));
            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("Coordination", "P1 AAL1", null, null, null, null), sent);
        }
    }

    /// <summary>A refused CO shows the refusal as CRC's preview does.</summary>
    [AvaloniaFact]
    public async Task ARefusedCoordination_ShowsTheRefusal()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(false, "No trk.", null));

            await RunEntryAsync(scope, "CO P1 AAL1");

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("NO TRK", scope.EntryResponse?.Message);
        }
    }

    /// <summary>An accepted CO is sent as typed and shows nothing, as CRC clears its preview.</summary>
    [AvaloniaFact]
    public async Task AnAcceptedCoordination_ShowsNothing()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            await RunEntryAsync(scope, "CO P1 AAL1");

            Assert.Equal(new ScopeStarsEntryDto("Coordination", "P1 AAL1", null, null, null, null), sent);
            Assert.Null(scope.EntryResponse);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>RP's form 1: a typed FLID then a click on a track sends the FLID as the parameter and the track as the first slew.</summary>
    [AvaloniaFact]
    public async Task Rp_WithATypedFlid_ThenAClickOnATrack_SendsTheFlidAndTheTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            Assert.True(ScopeKeyedEntry.Type(scope, "1234"));
            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("TrackReposition", "1234", "AAL1", null, null, null), sent);
        }
    }

    /// <summary>RP's form 2: a click on a track waits; a click on the empty map then sends the track and the point as the location.</summary>
    [AvaloniaFact]
    public async Task Rp_ThenAClickOnATrack_ThenOnTheMap_SendsTheTrackAndTheLocation()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            scope.LeftClickTrack("AAL1");
            Assert.Null(sent);
            Assert.Equal(("RP", "AAL1"), (scope.EntryKey?.Command, scope.EntryText));

            scope.FillPoint(new LatLon(37.5, -122.25), "OAK090010");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("TrackReposition", null, "AAL1", null, null, new ScopeLatLonDto(37.5, -122.25)), sent);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>RP's form 3: a click on a track waits; a click on a second track sends both as the two slews.</summary>
    [AvaloniaFact]
    public async Task Rp_ThenClicksOnTwoTracks_SendsBothTracks()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            AddAircraft(main, "UAL2", 6000);
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            scope.LeftClickTrack("AAL1");
            Assert.Null(sent);

            scope.LeftClickTrack("UAL2");
            await scope.LastEntryRun;

            Assert.Equal(new ScopeStarsEntryDto("TrackReposition", null, "AAL1", "UAL2", null, null), sent);
        }
    }

    /// <summary>An empty-map click before RP has a track leaves the entry open and sends nothing.</summary>
    [AvaloniaFact]
    public async Task Rp_ThenAClickOnTheEmptyMap_KeepsTheEntryOpenAndSendsNothing()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));

            scope.FillPoint(new LatLon(37.5, -122.25), "OAK090010");
            await scope.LastEntryRun;

            Assert.Null(sent);
            Assert.Equal("RP", scope.EntryKey?.Command);
        }
    }

    /// <summary>Esc cancels an open RP: its clicked track is dropped, so a new RP's map click sends nothing.</summary>
    [AvaloniaFact]
    public async Task Rp_EscAfterItsFirstTrack_DropsTheTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            scope.LeftClickTrack("AAL1");

            Assert.True(scope.ClearEntry());
            Assert.Equal("", scope.EntryText);
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            scope.FillPoint(new LatLon(37.5, -122.25), "OAK090010");
            await scope.LastEntryRun;

            Assert.Null(sent);
            Assert.Equal("RP", scope.EntryKey?.Command);
        }
    }

    // RP on Mixed: the STARS-owned AAL1 selected, and N999 unowned at 200 NM, where the Mixed template draws it as ERAM.
    private static async Task<(
        MainViewModel Main,
        ScopeViewModel Scope,
        Window Window,
        List<ScopeStarsEntryDto> Stars,
        List<ScopeEramEntryDto> Eram
    )> MixedRpScopeAsync()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        FocusCanvas(window, view);
        main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
        scope.RangeNm = 200;
        Assert.Equal(ScopeTemplates.EramId, scope.EffectiveBand.Unowned);
        AddAircraft(main, "N999", 5000);
        SelectStarsOwnedTrack(main);
        var stars = new List<ScopeStarsEntryDto>();
        scope.StarsEntrySender = dto =>
        {
            stars.Add(dto);
            return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
        };
        var eram = new List<ScopeEramEntryDto>();
        scope.EramEntrySender = dto =>
        {
            eram.Add(dto);
            return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        };
        return (main, scope, window, stars, eram);
    }

    // A left click on a track with text in the preview, as the canvas routes it (ScopeView's OnAircraftFillRequested).
    private static async Task LeftClickTrackAsync(ScopeViewModel scope, string callsign)
    {
        scope.LeftClickTrack(callsign);
        scope.SelectAircraft(callsign);
        await scope.LastEntryRun;
    }

    /// <summary>
    /// On Mixed, RP's form 1 onto an unowned track that reads as ERAM still reads as STARS, the dialect of the track selected when
    /// RP went in: the click sends the FLID and the track to the STARS dispatch, and nothing goes to ERAM's.
    /// </summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_WithATypedFlid_OntoAnEramReadTrack_SendsTheStarsReposition()
    {
        (_, ScopeViewModel scope, Window window, List<ScopeStarsEntryDto> stars, List<ScopeEramEntryDto> eram) = await MixedRpScopeAsync();
        try
        {
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            Assert.True(ScopeKeyedEntry.Type(scope, "1234"));
            await LeftClickTrackAsync(scope, "N999");
            scope.ExecuteEntry();
            await scope.LastEntryRun;

            Assert.Equal([new ScopeStarsEntryDto("TrackReposition", "1234", "N999", null, null, null)], stars);
            Assert.Empty(eram);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>On Mixed, RP's form 3 whose second track reads as ERAM still reads as STARS, its first track's dialect: both tracks go.</summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_ThenAStarsTrack_ThenAnEramReadTrack_SendsBothTracks()
    {
        (_, ScopeViewModel scope, Window window, List<ScopeStarsEntryDto> stars, List<ScopeEramEntryDto> eram) = await MixedRpScopeAsync();
        try
        {
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            await LeftClickTrackAsync(scope, "AAL1");
            Assert.Empty(stars);
            await LeftClickTrackAsync(scope, "N999");

            Assert.Equal([new ScopeStarsEntryDto("TrackReposition", null, "AAL1", "N999", null, null)], stars);
            Assert.Empty(eram);
            Assert.Equal("", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>After RP's form 3 is sent on Mixed, a click on the map sends nothing more.</summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_AfterFormThreeIsSent_AMapClickSendsNothingMore()
    {
        (_, ScopeViewModel scope, Window window, List<ScopeStarsEntryDto> stars, List<ScopeEramEntryDto> eram) = await MixedRpScopeAsync();
        try
        {
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            await LeftClickTrackAsync(scope, "AAL1");
            await LeftClickTrackAsync(scope, "N999");
            Assert.Single(stars);

            scope.FillPoint(new LatLon(37.5, -122.25), "OAK090010");
            await scope.LastEntryRun;

            Assert.Single(stars);
            Assert.Empty(eram);
        }
        finally
        {
            window.Close();
        }
    }

    // A track drawn at the canvas point screen.
    private static AircraftModel AddOnScreen(MainViewModel main, ScopeCanvas canvas, string callsign, Point screen)
    {
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)screen.X, (float)screen.Y);
        AircraftModel ac = AddAircraft(main, callsign, 5000);
        ac.Position = new LatLon(lat, lon);
        Dispatcher.UIThread.RunJobs();
        return ac;
    }

    // A click on the canvas at canvasPoint, through the window's pointer input.
    private static void ClickCanvas(Window window, ScopeView view, Point canvasPoint, MouseButton button)
    {
        Point? inWindow = view.Canvas.TranslatePoint(canvasPoint, window);
        Assert.NotNull(inWindow);
        window.MouseDown(inWindow.Value, button);
        window.MouseUp(inWindow.Value, button);
        Settle(window);
    }

    // The empty map, away from the canvas centre FocusCanvas presses, from RpTrackAt and from the entry areas.
    private static readonly Point RpMapPoint = new(650, 150);

    private static readonly Point RpTrackAt = new(250, 250);

    // An open RP on the shown Scope, the STARS-owned AAL1 drawn at RpTrackAt and selected; its STARS sends collect in the list.
    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window, List<ScopeStarsEntryDto> Stars)> ShownRpAsync(
        ScopeProfileKind profile
    )
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        FocusCanvas(window, view);
        AircraftModel aal1 = AddOnScreen(main, view.Canvas, "AAL1", RpTrackAt);
        aal1.OwnerSectorCode = "1A";
        main.SelectedAircraft = aal1;
        Settle(window);
        var stars = new List<ScopeStarsEntryDto>();
        scope.StarsEntrySender = dto =>
        {
            stars.Add(dto);
            return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
        };
        Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
        Assert.Equal("RP", scope.EntryKey?.Command);
        return (main, scope, view, window, stars);
    }

    /// <summary>On Mixed a middle click on the map before RP has a track sends nothing and leaves the entry open.</summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_AMiddleClickOnTheMapBeforeATrack_SendsNothing()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window, List<ScopeStarsEntryDto> stars) = await ShownRpAsync(ScopeProfileKind.Mixed);
        try
        {
            ClickCanvas(window, view, RpMapPoint, MouseButton.Middle);
            await scope.LastEntryRun;

            Assert.Empty(stars);
            Assert.Equal("RP", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>On Mixed a middle click on the map after RP's first track sends form 2 exactly once, with the point.</summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_ThenATrack_ThenAMiddleClickOnTheMap_SendsTheRepositionOnce()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window, List<ScopeStarsEntryDto> stars) = await ShownRpAsync(ScopeProfileKind.Mixed);
        try
        {
            await LeftClickTrackAsync(scope, "AAL1");
            Assert.Equal(("RP", "AAL1"), (scope.EntryKey?.Command, scope.EntryText));

            ClickCanvas(window, view, RpMapPoint, MouseButton.Middle);
            await scope.LastEntryRun;

            ScopeStarsEntryDto sent = Assert.Single(stars);
            Assert.Equal(("TrackReposition", "AAL1", (string?)null), (sent.Type, sent.Track1, sent.Track2));
            Assert.NotNull(sent.Location2);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The canvas gate takes an open RP's clicks: a press on a track fills it as the first track, and a press on the map then
    /// sends the track and the point.
    /// </summary>
    [AvaloniaFact]
    public async Task Rp_OnTheCanvas_APressOnATrack_ThenOnTheMap_SendsTheTrackAndTheLocation()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window, List<ScopeStarsEntryDto> stars) = await ShownRpAsync(ScopeProfileKind.Stars);
        try
        {
            Assert.True(scope.FillsOnLeftClick("AAL1"));
            ClickCanvas(window, view, RpTrackAt, MouseButton.Left);
            Assert.Equal(("RP", "AAL1"), (scope.EntryKey?.Command, scope.EntryText));
            Assert.Empty(stars);

            Assert.True(scope.FillsOnLeftClick(null));
            ClickCanvas(window, view, RpMapPoint, MouseButton.Left);
            await scope.LastEntryRun;

            ScopeStarsEntryDto sent = Assert.Single(stars);
            Assert.Equal(("TrackReposition", "AAL1", (string?)null), (sent.Type, sent.Track1, sent.Track2));
            Assert.NotNull(sent.Location2);
            Assert.Equal("", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The canvas gate takes a map press with a bare RP open: nothing is sent and the entry stays open.</summary>
    [AvaloniaFact]
    public async Task Rp_OnTheCanvas_APressOnTheMapBeforeATrack_SendsNothing()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window, List<ScopeStarsEntryDto> stars) = await ShownRpAsync(ScopeProfileKind.Stars);
        try
        {
            Assert.True(scope.FillsOnLeftClick(null));
            ClickCanvas(window, view, RpMapPoint, MouseButton.Left);
            await scope.LastEntryRun;

            Assert.Empty(stars);
            Assert.Equal("RP", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// On Mixed an RP keeps reading as the STARS RP when the selection moves off its STARS-owned track without a click on the
    /// canvas (to an ERAM-owned track, or to none): its label stays.
    /// </summary>
    [AvaloniaFact]
    public async Task Rp_OnMixed_WhenTheSelectionChangesWithoutAClick_StillReadsAsTheStarsRp()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Assert.True(scope.StartKeyEntry(Key.F2, KeyModifiers.None));
            Settle(window);
            Assert.StartsWith("STARS RP", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            SelectEramOwnedTrack(main);
            Settle(window);
            Assert.Equal(ScopeEntryKind.Stars, scope.EntryReading.Kind);
            Assert.StartsWith("STARS RP", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            main.SelectedAircraft = null;
            Settle(window);
            Assert.Equal(ScopeEntryKind.Stars, scope.EntryReading.Kind);
            Assert.StartsWith("STARS RP", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A map click with any other entry open fills the point as it always has, and sends nothing.</summary>
    [AvaloniaFact]
    public async Task AMapClick_WithNoRpEntryOpen_FillsThePointAsBefore()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "AAL1", 5000);
            ScopeStarsEntryDto? sent = null;
            scope.StarsEntrySender = dto =>
            {
                sent = dto;
                return Task.FromResult(new ScopeStarsEntryResultDto(true, null, null));
            };

            Assert.True(ScopeKeyedEntry.Type(scope, "DA N123"));
            LatLon point = new(37.5, -122.25);

            scope.FillPoint(point, "OAK090010");

            Assert.Null(sent);
            Assert.Equal(ScopeEntryFill.Point("N123", point, "OAK090010"), scope.EntryText);
        }
    }

    /// <summary>A STARS function the server refuses shows the refusal as CRC's preview does: upper-cased, no trailing period.</summary>
    [AvaloniaFact]
    public async Task AStarsServerRefusal_ShowsAsCrcsPreviewDoes()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => Task.FromResult(new ScopeStarsEntryResultDto(false, "Dup new id.", null));

            await scope.RunStarsServerText("VP N123AB OAK C172 045", VfrPlanFunction);

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("DUP NEW ID", scope.EntryResponse?.Message);
            Assert.Equal("VP N123AB OAK C172 045", scope.EntryResponse?.Echo);
        }
    }

    /// <summary>
    /// A YAAT refusal of a STARS function (no room, no position, an ERAM position, an older server, a declined playback prompt)
    /// shows verbatim, its case and punctuation kept.
    /// </summary>
    [AvaloniaFact]
    public async Task AYaatStarsRefusal_ShowsVerbatim()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ =>
                Task.FromResult(new ScopeStarsEntryResultDto(false, "Cancelled — the room is still playing back the tape", null));

            await scope.RunStarsServerText("VP N123AB OAK C172 045", VfrPlanFunction);

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("Cancelled — the room is still playing back the tape", scope.EntryResponse?.Message);
        }
    }

    /// <summary>A STARS function whose send throws shows the exception as an error and keeps the history.</summary>
    [AvaloniaFact]
    public async Task AStarsServerSendFailure_ShowsTheException_AndKeepsTheHistory()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            scope.StarsEntrySender = _ => throw new InvalidOperationException("Not connected.");

            await scope.RunStarsServerText("VP N123AB OAK C172 045", VfrPlanFunction);

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal("Not connected.", scope.EntryResponse?.Message);
            Assert.Equal("VP N123AB OAK C172 045", main.CommandHistory[^1].Command);
        }
    }

    /// <summary>A slow STARS function's late refusal, landing after a later entry was answered, leaves the later answer as it is.</summary>
    [AvaloniaFact]
    public async Task ASlowStarsServerFunctionsLateAnswer_DoesNotOverwriteALaterEntrysAnswer()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource<ScopeStarsEntryResultDto>();
            scope.StarsEntrySender = _ => slow.Task;
            Task slowRun = scope.RunStarsServerText("VP N123AB OAK C172 045", VfrPlanFunction);

            await RunEntryAsync(scope, ".scope range 60");
            ScopeEntryResponse? later = scope.EntryResponse;

            slow.SetResult(new ScopeStarsEntryResultDto(false, "LATE", null));
            await slowRun;

            Assert.Same(later, scope.EntryResponse);
        }
    }

    /// <summary>
    /// A track clicked into an entry that was then erased names no later <c>$</c> entry: that one is sent as it reads, for the
    /// selected track.
    /// </summary>
    [AvaloniaFact]
    public async Task ADollarEntry_AfterAClickedTrackWasErased_SendsAsItReads_ForTheSelectedTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL1", 5000);
            AircraftModel aal2 = AddAircraft(main, "AAL2", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "$FH 270"));
            scope.FillTrack("UAL1");
            Assert.Equal("$UAL1 FH 270", scope.EntryText);
            while (scope.BackspaceEntry()) { }

            main.SelectedAircraft = aal2;
            await RunEntryAsync(scope, "$DM 110");

            Assert.Equal("DM 110", scope.LastSentEntryText);
            // With no hub, SendTextAsync answers "Command error: Not connected." only once it has resolved a target aircraft (with
            // none it answers NoAircraftMatchedMessage), and it writes the resolved target back to SelectedAircraft.
            Assert.Equal("Command error: Not connected.", Assert.IsType<ScopeEntryResponse>(scope.EntryResponse).Message);
            Assert.Same(aal2, main.SelectedAircraft);
        }
    }

    /// <summary>
    /// A <c>$</c> entry with no callsign typed, no track clicked and nothing selected is sent as it reads, and SendTextAsync
    /// refuses it for naming no aircraft.
    /// </summary>
    [AvaloniaFact]
    public async Task ADollarEntry_WithNoCallsignNoClickAndNothingSelected_IsSentAsIs_AndRefusedBySendTextAsync()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL1", 5000);
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, "$FH 270");

            Assert.Equal("FH 270", scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.NoTrack, "$FH 270", []), scope.EntryResponse);
        }
    }

    /// <summary>On the ERAM path a $ command naming no aircraft answers CRC's FLID NOT STORED; the STARS path keeps NO TRACK.</summary>
    [AvaloniaFact]
    public async Task DollarEntry_WithNoTarget_OnEram_AnswersFlidNotStored()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL1", 5000);
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, "$FH 270");

            Assert.Equal("FH 270", scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "FLID NOT STORED", "$FH 270", []), scope.EntryResponse);
        }
    }

    /// <summary>Where the pilot path says an RPO verb needs a selected aircraft, the STARS layout answers CRC's FORMAT.</summary>
    [AvaloniaFact]
    public async Task DollarRpoVerb_WithNoAircraftSelected_AnswersFormat()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL238", 5000);
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, "$TAKE");

            Assert.Equal("TAKE", scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.Format, "$TAKE", []), scope.EntryResponse);
        }
    }

    /// <summary>
    /// On the ERAM path a $ RPO verb with no selected aircraft answers CRC's "&lt;command&gt; FORMAT"; the STARS path keeps
    /// FORMAT.
    /// </summary>
    [AvaloniaFact]
    public async Task DollarRpoVerb_WithNoAircraftSelected_OnEram_AnswersTakeFormat()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL238", 5000);
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, "$TAKE");

            Assert.Equal("TAKE", scope.LastSentEntryText);
            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "TAKE FORMAT", "$TAKE", []), scope.EntryResponse);
        }
    }

    [AvaloniaFact]
    public async Task DollarUn_SendsUn_WithNoCallsignAdded()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "$"));
            scope.FillTrack("UAL1");
            while (scope.BackspaceEntry()) { }

            await RunEntryAsync(scope, "$UN");

            Assert.Equal("UN", scope.LastSentEntryText);
        }
    }

    /// <summary>A slow entry's answer, landing after the measure tool's prompt was shown, leaves the prompt shown.</summary>
    [AvaloniaFact]
    public async Task ASlowEntrysLateAnswer_DoesNotOverwriteAMeasurePrompt()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL238", 5000);
            var slow = new TaskCompletionSource<ScopeEramEntryResultDto>();
            scope.EramEntrySender = _ => slow.Task;
            Assert.True(ScopeKeyedEntry.Type(scope, "QQ 250 UAL238"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;

            scope.ArmMeasure();
            ScopeEntryResponse? prompt = scope.EntryResponse;
            Assert.NotNull(prompt);

            slow.SetResult(new ScopeEramEntryResultDto(true, ["LATE"], null));
            await slowRun;

            Assert.Same(prompt, scope.EntryResponse);
        }
    }

    /// <summary>A slow <c>$</c> command's answer, landing after a later entry was answered, leaves the later answer shown.</summary>
    [AvaloniaFact]
    public async Task ASlowDollarCommandsLateAnswer_DoesNotOverwriteALaterEntrysAnswer()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (text, sink, scheme) => text.StartsWith('.') ? main.SendTextAsync(text, sink, scheme) : slow.Task;
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;

            await RunEntryAsync(scope, ".scope range 60");
            ScopeEntryResponse? later = scope.EntryResponse;
            Assert.NotNull(later);

            slow.SetResult();
            await slowRun;

            Assert.Same(later, scope.EntryResponse);
        }
    }

    /// <summary>Esc clears the shown answer only: a slow entry's answer landing after it, with no later entry, still shows.</summary>
    [AvaloniaFact]
    public async Task ASlowEntrysAnswer_AfterEsc_StillShows()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            AddAircraft(main, "UAL238", 5000);
            var slow = new TaskCompletionSource<ScopeEramEntryResultDto>();
            scope.EramEntrySender = _ => slow.Task;
            Assert.True(ScopeKeyedEntry.Type(scope, "QQ 250 UAL238"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(ScopeKeyedEntry.Type(scope, "QQ"));
            Assert.True(scope.ClearEntry());

            slow.SetResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
            await slowRun;

            Assert.Equal("QQ 250 UAL238", Assert.IsType<ScopeEntryResponse>(scope.EntryResponse).Echo);
        }
    }

    /// <summary>
    /// On STARS, a slow entry's answer that lands after the next entry's first key is dropped: not shown while that entry is
    /// typed, nor once it is erased again.
    /// </summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_IsDroppedOnceTheNextEntryStarts_AndNeverShownWhileItIsTyped()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(ScopeKeyedEntry.Type(scope, "F"));

            slow.SetResult();
            await slowRun;

            Assert.Null(scope.EntryResponse);
            while (scope.BackspaceEntry()) { }
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>On STARS, a slow entry's refusal that lands before any key of a next entry still shows.</summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_WithNoNewKey_StillShows()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;

            slow.SetResult();
            await slowRun;

            Assert.Equal("$UAL238 FH 270", Assert.IsType<ScopeEntryResponse>(scope.EntryResponse).Echo);
        }
    }

    /// <summary>On STARS, the next entry's first key drops a slow answer even when that entry is then cleared with Esc.</summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_AfterEscWithTheEntryTyped_IsDropped()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(ScopeKeyedEntry.Type(scope, "F"));
            Assert.True(scope.ClearEntry());

            slow.SetResult();
            await slowRun;

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>On STARS, a staged entry starts the next entry as a typed key does: a slow answer landing after it is dropped.</summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_IsDropped_WhenTheNextEntryIsStaged()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            scope.StageEntry("UAL238", "SPD 250");
            Assert.Equal("$ UAL238 SPD 250", scope.EntryText);

            slow.SetResult();
            await slowRun;

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>On STARS, an Up that recalls the last entry starts the next entry: a slow answer landing after it is dropped.</summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_IsDropped_WhenTheNextEntryIsRecalledFromTheHistory()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(scope.WalkEntryHistory(older: true));
            Assert.Equal("$UAL238 FH 270", scope.EntryText);

            slow.SetResult();
            await slowRun;

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>On STARS, a function key starts the next entry: a slow answer landing after it is dropped.</summary>
    [AvaloniaFact]
    public async Task AStarsLateAnswer_IsDropped_WhenAFunctionKeyStartsTheNextEntry()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(scope.StartKeyEntry(Key.F3, KeyModifiers.None));
            Assert.Equal("INIT", scope.EntryKey?.Command);

            slow.SetResult();
            await slowRun;

            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>On ERAM and Mixed, a slow entry's answer still shows when it lands while the next entry is typed.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Eram)]
    [InlineData(ScopeProfileKind.Mixed)]
    public async Task OnEramAndMixed_ALateAnswer_StillShowsWhileTheNextEntryIsTyped(ScopeProfileKind profile)
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = profile;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, sink, _) =>
            {
                sink.ReportError("Command error: Not connected.");
                return slow.Task;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(ScopeKeyedEntry.Type(scope, "Q"));

            slow.SetResult();
            await slowRun;

            Assert.Equal("$UAL238 FH 270", Assert.IsType<ScopeEntryResponse>(scope.EntryResponse).Echo);
        }
    }

    /// <summary>On ERAM and Mixed a late acceptance still shows while the next entry is typed: their response area keeps it.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Eram)]
    [InlineData(ScopeProfileKind.Mixed)]
    public async Task OnEramAndMixed_ALateAcceptance_StillShowsWhileTheNextEntryIsTyped(ScopeProfileKind profile)
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = profile;
            var slow = new TaskCompletionSource();
            scope.YaatEntrySender = (_, _, _) => slow.Task;
            Assert.True(ScopeKeyedEntry.Type(scope, "$UAL238 FH 270"));
            Assert.True(scope.ExecuteEntry());
            Task slowRun = scope.LastEntryRun;
            Assert.True(ScopeKeyedEntry.Type(scope, "Q"));

            slow.SetResult();
            await slowRun;

            ScopeEntryResponse response = Assert.IsType<ScopeEntryResponse>(scope.EntryResponse);
            Assert.Equal(ScopeResponseKind.Accept, response.Kind);
            Assert.Equal("$UAL238 FH 270", response.Echo);
        }
    }

    [AvaloniaFact]
    public async Task OnTheMixedTemplate_AnUnownedTrack_ReadsStarsAt40Nm_AndEramAt200Nm()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            TypeOnAnUnownedTrackOnTheMixedTemplateAt40Nm(main, scope, view, window);

            scope.RangeNm = 200;
            Settle(window);
            Assert.Equal(ScopeEntryKind.Eram, scope.EntryReading.Kind);
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnUnownedTracksPreview_FollowsASwitchFromEramToMixedWithTheEuroScopeDatablock()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            scope.RangeNm = 40;
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            FocusCanvas(window, view);
            main.SelectedAircraft = unowned;
            Type(window, "QQ 250");
            Assert.Equal(ScopeEntryKind.Eram, scope.EntryReading.Kind);
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            // Mixed reads entries by owner whatever the datablock: inside 120 NM an unowned track reads in the STARS dialect.
            main.SetScopeDatablockFromPrefSet(ScopeDatablockKind.EuroScope);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Settle(window);
            Assert.Equal(ScopeEntryKind.None, scope.EntryReading.Kind);
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixedWithTheEuroScopeDatablock_AnUnownedTrack_ReadsStarsAt40Nm_AndEramAt200Nm()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            // The band's unowned template picks an unowned track's dialect, as on Mixed: STARS inside 120 NM, where QQ is no
            // entry and reads as nothing, and ERAM beyond it.
            scope.RangeNm = 40;
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            main.SetScopeDatablockFromPrefSet(ScopeDatablockKind.EuroScope);
            Assert.Equal(ScopeTemplates.EuroScopeId, scope.TemplateId);
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            FocusCanvas(window, view);
            main.SelectedAircraft = unowned;
            Type(window, "QQ 250");
            Assert.Equal(ScopeEntryKind.None, scope.EntryReading.Kind);
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));

            scope.RangeNm = 200;
            Settle(window);
            Assert.Equal(ScopeEntryKind.Eram, scope.EntryReading.Kind);
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    // At 40 NM the Mixed template draws an unowned track as STARS, and QQ is no STARS entry: it reads as nothing, with no label.
    private static void TypeOnAnUnownedTrackOnTheMixedTemplateAt40Nm(MainViewModel main, ScopeViewModel scope, ScopeView view, Window window)
    {
        scope.RangeNm = 40;
        main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
        Assert.Equal(ScopeTemplates.MixedId, scope.TemplateId);
        AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
        FocusCanvas(window, view);
        main.SelectedAircraft = unowned;
        Type(window, "QQ 250");
        Assert.Equal(ScopeEntryKind.None, scope.EntryReading.Kind);
        Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));
    }

    [AvaloniaFact]
    public async Task OnMixed_TheSelectedTracksOwner_DecidesTheDialect_AndTheLabelFollowsTheSelection()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            var eramSends = new List<ScopeEramEntryDto>();
            scope.EramEntrySender = dto =>
            {
                eramSends.Add(dto);
                return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
            };
            AircraftModel stars = AddAircraft(main, "UAL238", 5000);
            stars.OwnerSectorCode = "1A";
            AircraftModel eram = AddAircraft(main, "AAL1", 5000);
            eram.Owner = "OAK_36_CTR";
            eram.OwnerSectorCode = "C36";
            main.SelectedAircraft = stars;
            FocusCanvas(window, view);
            Assert.Null(main.SelectedAircraft);
            main.SelectedAircraft = stars;
            // QQ is no STARS entry: for a STARS-owned track it reads as nothing and has no label.
            Type(window, "QQ 250");
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));

            main.SelectedAircraft = eram;
            Settle(window);
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            main.SelectedAircraft = stars;
            Settle(window);
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));
            await EnterAsync(window, scope);

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(ScopeViewModel.FormatMessage, scope.EntryResponse?.Message);
            Assert.Empty(eramSends);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// On Mixed with a STARS-owned track selected, the STARS path keeps the base wording for entries it reads as nothing and for
    /// the Scope's dot commands.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("FH 270", "FORMAT - $ FOR A YAAT COMMAND")]
    [InlineData(".FP ZZZ999", "FLID NOT STORED")]
    [InlineData(".CONTACTME", "NOT SUPPORTED")]
    public async Task OnMixed_WithAStarsOwnedTrack_TheStarsPathKeepsTheBaseRefusal(string entry, string answer)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            SelectStarsOwnedTrack(main);

            await RunEntryAsync(scope, entry);

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, answer, entry, []), scope.EntryResponse);
        }
    }

    /// <summary>On Mixed with a STARS-owned track selected, a STARS DCB key still answers NOT SUPPORTED: the Scope has no STARS DCB.</summary>
    [AvaloniaTheory]
    [InlineData(Key.F3, KeyModifiers.Control, "BRITE")]
    [InlineData(Key.Insert, KeyModifiers.None, "PREF SET")]
    public async Task OnMixed_WithAStarsOwnedTrack_AStarsDcbKey_KeepsNotSupported(Key key, KeyModifiers modifiers, string label)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            SelectStarsOwnedTrack(main);

            Assert.True(scope.RunKeyAction(key, modifiers));

            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
            Assert.Equal(StarsErrorText.NotSupported, scope.EntryResponse?.Message);
            Assert.Equal(label, scope.EntryResponse?.Echo);
        }
    }

    // The selected track comes under an ERAM owner with no keystroke after it: the entry's label follows the track's new owner.
    [AvaloniaFact]
    public async Task SelectedTracksOwnerKindChange_RedrawsTheEntryLabel()
    {
        (MainViewModel main, _, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            AircraftModel stars = AddAircraft(main, "UAL238", 5000);
            stars.OwnerSectorCode = "1A";
            FocusCanvas(window, view);
            main.SelectedAircraft = stars;
            Type(window, "QQ 250");
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));

            stars.Owner = "OAK_36_CTR";
            stars.OwnerSectorCode = "C36";
            Settle(window);

            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    // A track already selected when the Scope opens: the entry's label still follows its owner's new kind, with no keystroke.
    [AvaloniaFact]
    public async Task ScopeOpenedWithATrackSelected_RedrawsTheEntryLabelOnItsOwnerChange()
    {
        MainViewModel main = await MainAsync();
        AircraftModel stars = AddAircraft(main, "UAL238", 5000);
        stars.OwnerSectorCode = "1A";
        main.SelectedAircraft = stars;
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        scope.ProfileKind = ScopeProfileKind.Mixed;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        Settle(window);
        try
        {
            Assert.Same(stars, scope.SelectedAircraft);
            ScopeKeyedEntry.Type(scope, "QQ 250");
            Settle(window);
            Assert.Equal(["QQ 250", "      _"], Lines(view.EntryLayer.EramPreview));

            stars.Owner = "OAK_36_CTR";
            stars.OwnerSectorCode = "C36";
            Settle(window);

            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStarsEntry_SendsItsYaatCommand_AndLeavesTheCommandLineAlone()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);
            FocusCanvas(window, view);
            Type(window, "+100");
            Assert.StartsWith("STARS +100 temporary altitude", Lines(view.EntryLayer.StarsArea)[0], StringComparison.Ordinal);

            await EnterAsync(window, scope);

            Assert.Equal("TEMPALT 100", scope.LastSentEntryText);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStarsKeyWordEntry_SendsItsYaatCommand_ForTheTypedCallsign()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, "INIT UAL238");

            Assert.Equal("UAL238 TRACK", scope.LastSentEntryText);
        }
    }

    // A user scheme with TRACK renamed to TRK, set as the user's own.
    private static CommandScheme UseTrkScheme(MainViewModel main)
    {
        var scheme = CommandScheme.Default();
        scheme.Patterns[CanonicalCommandType.TrackAircraft].Aliases = ["TRK"];
        main.Preferences.SetCommandScheme(scheme);
        return scheme;
    }

    // Runs entry on a STARS Scope with UAL238 known; returns the text and scheme it reached the sender with.
    private static async Task<(string Text, CommandScheme Scheme)> SentWithAsync(MainViewModel main, ScopeViewModel scope, string entry)
    {
        scope.ProfileKind = ScopeProfileKind.Stars;
        AddAircraft(main, "UAL238", 5000);
        var sent = new List<(string, CommandScheme)>();
        scope.YaatEntrySender = (text, _, scheme) =>
        {
            sent.Add((text, scheme));
            return Task.CompletedTask;
        };

        await RunEntryAsync(scope, entry);
        return Assert.Single(sent);
    }

    /// <summary>A STARS entry's translation is written in the default verbs, so it is read in them whatever the user renamed.</summary>
    [AvaloniaFact]
    public async Task AStarsEntry_UnderARenamedVerb_ReachesTheSenderWithASchemeThatReadsItsTranslation()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            UseTrkScheme(main);

            (string text, CommandScheme scheme) = await SentWithAsync(main, scope, "INIT UAL238");

            Assert.Equal("UAL238 TRACK", text);
            ParsedInput? parsed = CommandSchemeParser.Parse(text["UAL238 ".Length..], scheme);
            Assert.NotNull(parsed);
            Assert.Equal(CanonicalCommandType.TrackAircraft, parsed.Type);
        }
    }

    /// <summary>A <c>$</c> entry is typed in the user's own verbs and reaches the sender with the user's scheme.</summary>
    [AvaloniaFact]
    public async Task ADollarEntry_InTheUsersOwnVerb_ReachesTheSenderWithTheUsersScheme()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            CommandScheme user = UseTrkScheme(main);

            (string text, CommandScheme scheme) = await SentWithAsync(main, scope, "$ TRK UAL238");

            Assert.Equal("TRK UAL238", text);
            Assert.Same(user, scheme);
        }
    }

    [AvaloniaTheory]
    [InlineData("MF N")]
    [InlineData("/3 UAL238")]
    public async Task AStarsEntryWithNoYaatCommand_IsRefused_NotSupported_AndSendsNothing(string entry)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, entry);

            Assert.Equal(
                new ScopeEntryResponse(ScopeResponseKind.Error, ScopeViewModel.NotSupportedMessage, ScopeKeyedEntry.Echo(entry), []),
                scope.EntryResponse
            );
            Assert.Null(scope.LastSentEntryText);
        }
    }

    [AvaloniaFact]
    public async Task AStarsJRingEntry_PlacesTheScopesJRing_OnTheSelectedTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, "*J5");

            Assert.Equal(".scope rings jring 5 UAL238", scope.LastSentEntryText);
            Assert.Equal(5.0, scope.RingsOf("UAL238").JRingNm);

            await RunEntryAsync(scope, "*J");

            Assert.Equal(".scope rings jring 5 UAL238", scope.LastSentEntryText);
            Assert.Null(scope.RingsOf("UAL238").JRingNm);
        }
    }

    /// <summary>
    /// The issue's example: <c>*J3</c> with a slew applies the 3 NM J-ring, shows no acceptance at all and clears the preview
    /// area, as CRC's ResetInput does.
    /// </summary>
    [AvaloniaFact]
    public async Task StarsJRing_WithASlew_ShowsNothingAndClearsThePreview()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);
            Type(window, "*J3");

            await EnterAsync(window, scope);

            Assert.Equal(3.0, scope.RingsOf("UAL238").JRingNm);
            Assert.Null(scope.EntryResponse);
            Assert.Equal("", scope.EntryText);
            Assert.False(view.EntryLayer.StarsArea.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BareHnd_OnATrackWithNoHandoff_AnswersThePilotPathsRefusal()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, "HND");

            Assert.Equal("ACCEPT", scope.LastSentEntryText);
            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
        }
    }

    private static readonly ActivePositionDto Oakland = new("OAK_APP", "Oakland Approach", null, "135.100", "NCT", "NorCal", "Tracon", "2B", "NCT");

    // A STARS Scope acting as OAK_APP (2B), with UAL238 selected, its handoff running from owner to peer.
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> HandoffScopeAsync(string owner, string peer)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "2B", Oakland, 3));
        scope.ProfileKind = ScopeProfileKind.Stars;
        AircraftModel ac = AddAircraft(main, "UAL238", 5000);
        ac.Owner = owner;
        ac.OwnerFacilityId = "NCT";
        ac.HandoffPeer = peer;
        ac.HandoffPeerFacilityId = "NCT";
        main.SelectedAircraft = ac;
        return (main, scope);
    }

    /// <summary>CRC's bare HND never cancels an outbound handoff: on the slewed track it is the accept, as on any other.</summary>
    [AvaloniaTheory]
    [InlineData("HND", "ACCEPT")]
    [InlineData("HND UAL2", "UAL238 ACCEPT")]
    [InlineData("HND UAL238", "UAL238 ACCEPT")]
    public async Task BareHnd_OnAHandoffFromTheActingPosition_SendsTheAccept_NeverACancel(string entry, string sent)
    {
        (_, ScopeViewModel scope) = await HandoffScopeAsync("OAK_APP", "SFO_APP");
        using (scope)
        {
            await RunEntryAsync(scope, entry);

            Assert.Equal(sent, scope.LastSentEntryText);
        }
    }

    [AvaloniaTheory]
    [InlineData("HND", "ACCEPT")]
    [InlineData("HND UAL2", "UAL238 ACCEPT")]
    public async Task BareHnd_OnAHandoffToTheActingPosition_Accepts(string entry, string sent)
    {
        (_, ScopeViewModel scope) = await HandoffScopeAsync("SFO_APP", "OAK_APP");
        using (scope)
        {
            await RunEntryAsync(scope, entry);

            Assert.Equal(sent, scope.LastSentEntryText);
        }
    }

    /// <summary>A ring removal with no slewed track needs a track, so CRC answers FORMAT.</summary>
    [AvaloniaFact]
    public async Task BareTpaRemoval_WithNoAircraftSelected_AnswersFormat()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, "*P");

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.Format, "*P", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>
    /// The entries CRC answers by a category on the Scope, sending nothing: a TPA size with no slewed track, a size outside
    /// CRC's grammar, MF R with no slew or with a typed callsign, a RANGE out of its limits or not a number, bare <c>**</c>
    /// with no slew, MF L5 (default) for the owned tracks.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("*J5", StarsErrorText.Format)]
    [InlineData("*P2.5", StarsErrorText.Format)]
    [InlineData("*J31", StarsErrorText.Format)]
    [InlineData("MF R", StarsErrorText.Format)]
    [InlineData("**", StarsErrorText.Format)]
    [InlineData("MF L5", StarsErrorText.Format)]
    [InlineData("RANGE 0.1", StarsErrorText.RangeLimit)]
    [InlineData("RANGE 257", StarsErrorText.RangeLimit)]
    [InlineData("RANGE X", StarsErrorText.Format)]
    [InlineData("4", StarsErrorText.NotSupported)]
    [InlineData("MF L3", StarsErrorText.NotSupported)]
    [InlineData("1D+", StarsErrorText.NotSupported)]
    public async Task AStarsEntryCrcRefuses_WithNoAircraftSelected_AnswersItsCategory_AndSendsNothing(string entry, string answer)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            AddAircraft(main, "UAL238", 5000);
            main.SelectedAircraft = null;

            await RunEntryAsync(scope, entry);

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, answer, ScopeKeyedEntry.Echo(entry), []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>A bare digit and MF L with a digit set the slewed (selected) track's leader direction, naming it.</summary>
    [AvaloniaTheory]
    [InlineData("4", "UAL238 LDR 4")]
    [InlineData("MF L3", "UAL238 LDR 3")]
    [InlineData("MF L 3", "UAL238 LDR 3")]
    public async Task ABareDigitOrMfLDigit_WithATrackSelected_SetsItsLeaderDirection(string entry, string sent)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);
            scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;

            await RunEntryAsync(scope, entry);

            Assert.Equal(sent, scope.LastSentEntryText);
        }
    }

    /// <summary>RANGE takes a decimal range from 0.125 to 256 NM, as CRC's does.</summary>
    [AvaloniaTheory]
    [InlineData("RANGE 12.5", 12.5)]
    [InlineData("RANGE 0.125", 0.125)]
    public async Task Range_TakesADecimalRange(string entry, double rangeNm)
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;

            await RunEntryAsync(scope, entry);

            Assert.Equal(rangeNm, scope.RangeNm);
        }
    }

    // A STARS Scope acting as OAK_APP (2B), nothing selected, its home centre at 37.95N 122.3W and its range ring moved off it
    // to 37.7N, with UAL1 (37.8N, nearer the ring) and DAL2 (37.9N, nearer home) handed off to it, and SWA3, nearer home still,
    // handed off from it.
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> IncomingHandoffsScopeAsync(bool withIncoming)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "2B", Oakland, 3));
        scope.ProfileKind = ScopeProfileKind.Stars;
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 37.95, -122.3, 60, [])], [], []),
            null,
            null
        );
        scope.RangeRingCenter = new LatLon(37.7, -122.3);
        if (withIncoming)
        {
            AddHandoff(main, "DAL2", new LatLon(37.9, -122.3), "SFO_APP", "OAK_APP");
            AddHandoff(main, "UAL1", new LatLon(37.8, -122.3), "SFO_APP", "OAK_APP");
        }

        AddHandoff(main, "SWA3", new LatLon(37.94, -122.3), "OAK_APP", "SFO_APP");
        main.SelectedAircraft = null;
        return (main, scope);
    }

    private static void AddHandoff(MainViewModel main, string callsign, LatLon position, string owner, string peer)
    {
        AircraftModel ac = AddAircraft(main, callsign, 5000);
        ac.Position = position;
        ac.Owner = owner;
        ac.OwnerFacilityId = "NCT";
        ac.HandoffPeer = peer;
        ac.HandoffPeerFacilityId = "NCT";
    }

    [AvaloniaFact]
    public async Task BareHnd_WithNothingSelected_AcceptsTheIncomingHandoffNearestTheHomeCentre_NotTheRangeRing()
    {
        (_, ScopeViewModel scope) = await IncomingHandoffsScopeAsync(withIncoming: true);
        using (scope)
        {
            await RunEntryAsync(scope, "HND");

            Assert.Equal("DAL2 ACCEPT", scope.LastSentEntryText);
        }
    }

    [AvaloniaFact]
    public async Task BareHnd_WithNothingSelected_AndNoIncomingHandoff_AnswersNoFlight()
    {
        (_, ScopeViewModel scope) = await IncomingHandoffsScopeAsync(withIncoming: false);
        using (scope)
        {
            await RunEntryAsync(scope, "HND");

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.NoFlight, "HD", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>Bare <c>**</c> on the slewed track: the point-out pending to us converts, else the track is force-quicklooked to us.</summary>
    [AvaloniaTheory]
    [InlineData("2B", "UAL238 POHO")]
    [InlineData("3C", "UAL238 FQL 2B")]
    [InlineData(null, "UAL238 FQL 2B")]
    public async Task BareStarStar_ConvertsAPointOutToUs_ElseForceQuicklooksToOurOwnPosition(string? pointoutTo, string sent)
    {
        (MainViewModel main, ScopeViewModel scope) = await HandoffScopeAsync("SFO_APP", "");
        using (scope)
        {
            if (pointoutTo is not null)
            {
                main.SelectedAircraft!.PointoutStatus = "Pending";
                main.SelectedAircraft.PointoutRecipientCode = pointoutTo;
            }

            scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;

            await RunEntryAsync(scope, "**");

            Assert.Equal(sent, scope.LastSentEntryText);
        }
    }

    [AvaloniaFact]
    public async Task BareStarStar_WithNoActingPosition_AnswersIllPos()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, "**");

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.IllegalPosition, "**", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    // A STARS Scope acting as OAK_APP (2B) with UAL238 and DAL2, DAL2 selected, every send stubbed.
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> ClickScopeAsync()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        main.SetActivePositionFromServer(new PositionDisplayConfigDto([], [], [], "2B", Oakland, 3));
        scope.ProfileKind = ScopeProfileKind.Stars;
        AddAircraft(main, "UAL238", 5000);
        main.SelectedAircraft = AddAircraft(main, "DAL2", 6000);
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        return (main, scope);
    }

    /// <summary>
    /// A click on a track is CRC's slew: an entry whose CRC form ends in one runs on the clicked track, not the selected one,
    /// by a left click then Enter or by a middle click, whose callsign the fill put last.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("4", false, "UAL238 LDR 4")]
    [InlineData("4", true, "UAL238 LDR 4")]
    [InlineData("MF L3", false, "UAL238 LDR 3")]
    [InlineData("MF R", false, ".scope ptl UAL238")]
    [InlineData("*J5", false, ".scope rings jring 5 UAL238")]
    [InlineData("*P5", true, ".scope rings cone 5 UAL238")]
    [InlineData("**", false, "UAL238 FQL 2B")]
    [InlineData("HND", true, "UAL238 ACCEPT")]
    public async Task AStarsEntryEndingInASlew_RunsOnTheClickedTrack(string typed, bool middleClick, string sent)
    {
        (_, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            Assert.True(ScopeKeyedEntry.Type(scope, typed));
            if (middleClick)
            {
                scope.FillTrackAndRun("UAL238");
            }
            else
            {
                scope.FillTrack("UAL238");
                Assert.True(scope.ExecuteEntry());
            }

            await scope.LastEntryRun;

            Assert.Equal(sent, scope.LastSentEntryText);
        }
    }

    /// <summary>A click counts only while the entry is the text that click made: a space typed after it makes the entry read as typed.</summary>
    [AvaloniaFact]
    public async Task TextTypedAfterAClick_MakesTheEntryReadAsTyped()
    {
        (_, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));
            scope.FillTrack("UAL238");
            Assert.True(ScopeKeyedEntry.Type(scope, " "));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.NotSupported, "4 UAL238", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>
    /// In CRC a click is never text: once an edit changes the clicked entry, the click is gone, even when the edit types the
    /// same text back. The entry then reads as typed.
    /// </summary>
    [AvaloniaFact]
    public async Task EditingBackToTheClickedText_DoesNotReviveTheClick()
    {
        (_, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));
            scope.FillTrack("UAL238");
            Assert.True(scope.BackspaceEntry());
            Assert.True(ScopeKeyedEntry.Type(scope, "8"));
            Assert.Equal("4 UAL238", scope.EntryText);

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.NotSupported, "4 UAL238", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>Text set on the entry by any other path after a click drops the click, even when it ends in the clicked callsign.</summary>
    [AvaloniaFact]
    public async Task TextSetElsewhereAfterAClick_DropsTheClick()
    {
        (_, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));
            scope.FillTrack("UAL238");
            scope.EntryText = "*J5 UAL238";

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.Format, "*J5 UAL238", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>A callsign typed after an entry that ends in a slew is no slew: the entry reads as typed.</summary>
    [AvaloniaTheory]
    [InlineData("4 UAL238", StarsErrorText.NotSupported)]
    [InlineData("MF R UAL238", StarsErrorText.Format)]
    [InlineData("*J5 UAL238", StarsErrorText.Format)]
    public async Task ATypedTrailingCallsign_IsNoSlew(string entry, string answer)
    {
        (_, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            await RunEntryAsync(scope, entry);

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, answer, ScopeKeyedEntry.Echo(entry), []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary><c>MF L&lt;d&gt; &lt;id&gt;</c> finds the id's track: a callsign whole, or a beacon code; none NO TRK, two DUP TRK.</summary>
    [AvaloniaTheory]
    [InlineData("MF L3 ual238", "UAL238 LDR 3", null)]
    [InlineData("MF L3 4521", "UAL238 LDR 3", null)]
    [InlineData("MF L3 UAL", null, StarsErrorText.NoTrack)]
    [InlineData("MF L3 1200", null, StarsErrorText.DuplicateTrack)]
    [InlineData("MF L3 0000", null, StarsErrorText.NoTrack)]
    [InlineData("MF L3 12", null, StarsErrorText.NotSupported)]
    public async Task MfLeaderForAnId_FindsItsTrack(string entry, string? sent, string? answer)
    {
        (MainViewModel main, ScopeViewModel scope) = await ClickScopeAsync();
        using (scope)
        {
            AircraftModel ual = main.Aircraft.Single(a => a.Callsign == "UAL238");
            ual.AssignedBeaconCode = 4521;
            ual.BeaconCode = 1200;
            main.Aircraft.Single(a => a.Callsign == "DAL2").BeaconCode = 1200;

            await RunEntryAsync(scope, entry);

            Assert.Equal(sent, scope.LastSentEntryText);
            if (answer is not null)
            {
                Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, answer, ScopeKeyedEntry.Echo(entry), []), scope.EntryResponse);
            }
        }
    }

    /// <summary>CRC answers a bare <c>*J</c> or <c>*P</c> on a track with no such ring with ILL FNCT ("not displaying a J-Ring").</summary>
    [AvaloniaTheory]
    [InlineData("*J")]
    [InlineData("*P")]
    public async Task BareTpaRemoval_OnATrackWithNoRing_AnswersIllFnct(string entry)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);

            await RunEntryAsync(scope, entry);

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.IllegalFunction, entry, []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>On Mixed the ring refusals keep YAAT's own wording: the CRC codes are the STARS layout's.</summary>
    [AvaloniaFact]
    public async Task BareJ_OnMixed_OnATrackWithNoJRing_KeepsYaatsText()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Mixed;
            AircraftModel ac = AddAircraft(main, "UAL238", 5000);
            ac.OwnerSectorCode = "1A";
            main.SelectedAircraft = ac;

            await RunEntryAsync(scope, "*J");

            Assert.Equal(new ScopeEntryResponse(ScopeResponseKind.Error, "No J-ring on UAL238", "*J", []), scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    [AvaloniaFact]
    public async Task BareP_RemovesTheSelectedTracksCone()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Stars;
            main.SelectedAircraft = AddAircraft(main, "UAL238", 5000);
            await RunEntryAsync(scope, "*P5");
            Assert.Equal(5.0, scope.RingsOf("UAL238").ConeNm);

            await RunEntryAsync(scope, "*P");

            Assert.Equal(".scope rings cone 5 UAL238", scope.LastSentEntryText);
            Assert.Null(scope.RingsOf("UAL238").ConeNm);
        }
    }

    /// <summary>
    /// On STARS an accepted dot command shows nothing, as CRC's ResetInput leaves the response area: it applies and the
    /// preview clears.
    /// </summary>
    [AvaloniaFact]
    public async Task ADotCommand_OnStars_AppliesSilently_LeavingTheResponseAreaEmpty()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            string statusBefore = main.StatusText;
            FocusCanvas(window, view);
            Type(window, ".scope range 60");

            await EnterAsync(window, scope);

            Assert.Equal(60, scope.RangeNm);
            Assert.Null(scope.EntryResponse);
            Assert.False(view.EntryLayer.StarsArea.IsVisible);
            Assert.Empty(Lines(view.EntryLayer.StarsArea));
            Assert.Equal(statusBefore, main.StatusText);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>ERAM's own feedback is untouched: an accepted ERAM entry still shows ACCEPT and its lines.</summary>
    [AvaloniaFact]
    public async Task EramEntry_Accepted_StillShowsItsFeedback()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT", "INTERIM ALT", "UAL238"], null));

            await RunEntryAsync(scope, "QQ 250 UAL238");

            ScopeEntryResponse response = Assert.IsType<ScopeEntryResponse>(scope.EntryResponse);
            Assert.Equal(ScopeResponseKind.Accept, response.Kind);
            Assert.Equal("ACCEPT", response.Message);
            Assert.Equal("QQ 250 UAL238", response.Echo);
            Assert.Equal(["INTERIM ALT", "UAL238"], response.Detail);
        }
    }

    [AvaloniaFact]
    public async Task AnEramEntry_IsSentToTheServer_AndTheFeedbackShowsItsLines()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            var sent = new List<ScopeEramEntryDto>();
            scope.EramEntrySender = dto =>
            {
                sent.Add(dto);
                return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT", "INTERIM ALT", "UAL238"], null));
            };
            string statusBefore = main.StatusText;
            FocusCanvas(window, view);
            Type(window, "QQ 250 UAL238");
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            await EnterAsync(window, scope);

            Assert.Equal(["QQ", "250", "UAL238"], Assert.Single(sent).Tokens);
            Assert.Equal(["✓", " ACCEPT", "INTERIM ALT", "UAL238", "QQ 250 UAL238"], Lines(view.EntryLayer.EramFeedback));
            Assert.Equal(["", "_"], Lines(view.EntryLayer.EramPreview));
            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(statusBefore, main.StatusText);
            Assert.Equal("QQ 250 UAL238", main.CommandHistory[^1].Command);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// CRC's ERAM keyboard maps backtick to its clear-weather character as the ERAM entry is sent, which is where the server
    /// reads a message's text from; the entry itself stays ASCII and the preview draws the key's mark.
    /// </summary>
    [AvaloniaFact]
    public async Task TheClearWeatherKey_OnEram_TypesItsCharacter_WhenSent()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            var sent = new List<ScopeEramEntryDto>();
            scope.EramEntrySender = dto =>
            {
                sent.Add(dto);
                return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
            };
            FocusCanvas(window, view);
            Type(window, "SM 26 ");
            Type(window, "`");
            Type(window, "HELLO");

            Assert.Equal("SM 26 `HELLO", scope.EntryText);
            Assert.Equal("SM 26 ○HELLO", Lines(view.EntryLayer.EramPreview)[^2]);
            Assert.Equal(new string(' ', 12) + "_", Lines(view.EntryLayer.EramPreview)[^1]);

            await EnterAsync(window, scope);

            Assert.Contains("\u0087HELLO", Assert.Single(sent).Tokens);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A <c>$</c> command typed on an ERAM Scope sends as typed: only an ERAM entry takes ERAM's characters, so the push free
    /// point's tilde reaches the command parser as a tilde.
    /// </summary>
    [AvaloniaFact]
    public async Task APilotPushFreePoint_OnEram_SendsAsTyped()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "$UAL238 PUSH ~37.61523/-122.38604/090");

            Assert.Contains("~", string.Concat(scope.EntryPreviewLines));

            await EnterAsync(window, scope);

            Assert.Contains("~37.61523", Assert.IsType<string>(scope.LastSentEntryText));
            Assert.DoesNotContain('\u0088', scope.LastSentEntryText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A response's echo shows ERAM's characters as the marks CRC draws, where a server echo carries them.</summary>
    [AvaloniaFact]
    public async Task TheResponseEcho_ShowsEramsCharactersAsTheirMarks()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            scope.EntryResponse = new ScopeEntryResponse(ScopeResponseKind.Text, "ACCEPT", "SM 26 \u0087HELLO", []);

            Assert.Equal("SM 26 ○HELLO", scope.EntryResponseLines[^1].Text);
        }
    }

    /// <summary>STARS has no such mapping: the key types as itself.</summary>
    [AvaloniaFact]
    public async Task TheWeatherSymbolKeys_OnStars_TypeThemselves()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "`");

            Assert.Equal("`", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A control character still types nothing, on either layout.</summary>
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars)]
    [InlineData(ScopeProfileKind.Eram)]
    public async Task ABell_StillTypesNothing(ScopeProfileKind profile)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        try
        {
            FocusCanvas(window, view);
            Type(window, "\u0007");

            Assert.Equal("", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEramRefusal_ShowsTheErrorLine()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(false, ["NOT YOUR CONTROL"], null));
            FocusCanvas(window, view);
            Type(window, "QQ 250 UAL238");

            await EnterAsync(window, scope);

            Assert.Equal(["NOT YOUR CONTROL", "QQ 250 UAL238"], Lines(view.EntryLayer.EramFeedback));
            Assert.Equal(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>An ERAM entry sent while disconnected answers CRC's NOT CONNECTED, and the history keeps the entry.</summary>
    [AvaloniaFact]
    public async Task AnEramSendFailure_WhileDisconnected_AnswersNotConnected_AndKeepsTheHistory()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            scope.EramEntrySender = _ => throw new InvalidOperationException("Not connected.");
            FocusCanvas(window, view);
            Type(window, "QT UAL238");

            await EnterAsync(window, scope);

            Assert.Equal(["NOT CONNECTED", "QT UAL238"], Lines(view.EntryLayer.EramFeedback));
            Assert.Equal("QT UAL238", main.CommandHistory[^1].Command);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Any other ERAM send exception, while connected, answers CRC's MESSAGE FAILED and keeps the history.</summary>
    [AvaloniaFact]
    public async Task AnEramSendFailure_WhileConnected_AnswersMessageFailed_AndKeepsTheHistory()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        main.IsConnected = true;
        try
        {
            scope.EramEntrySender = _ => throw new InvalidOperationException("Hub failed.");
            FocusCanvas(window, view);
            Type(window, "QT UAL238");

            await EnterAsync(window, scope);

            Assert.Equal(["MESSAGE FAILED", "QT UAL238"], Lines(view.EntryLayer.EramFeedback));
            Assert.Equal("QT UAL238", main.CommandHistory[^1].Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Esc_ClearsThePreview_ThenDisarmsRings()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH 270");
            scope.Press(ScopeToolbarButtons.Find(ScopeButtonId.Tools)!);
            Assert.True(scope.IsRingToolArmed);

            window.DispatchKey(Key.Escape);

            Assert.Equal("", scope.EntryText);
            Assert.False(view.EntryLayer.StarsArea.IsVisible);
            Assert.True(scope.IsRingToolArmed);

            window.DispatchKey(Key.Escape);

            Assert.False(scope.IsRingToolArmed);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Esc_OnEram_ClearsTheFeedbackToo()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 250 UAL238");
            await EnterAsync(window, scope);
            Type(window, "FH");
            Assert.Equal(["✓", " ACCEPT", "QQ 250 UAL238"], Lines(view.EntryLayer.EramFeedback));

            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.Equal("", scope.EntryText);
            Assert.Null(scope.EntryResponse);
            Assert.Empty(Lines(view.EntryLayer.EramFeedback));
            Assert.Equal(["", "_"], Lines(view.EntryLayer.EramPreview));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypingWithoutCanvasFocus_DoesNothing()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            Type(window, "FH 270");

            Assert.Equal("", scope.EntryText);
            Assert.False(view.EntryLayer.StarsArea.IsVisible);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlShiftT_StillTogglesTdm()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            RawInputModifiers action = (PlatformHelper.IsMacOS ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift;

            window.DispatchKey(Key.T, action);

            Assert.True(scope.IsTdm);
            Assert.Equal("FH", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EnterOnABareDollar_DoesNothing()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "$");

            await EnterAsync(window, scope);

            Assert.Equal("$", scope.EntryText);
            Assert.Null(scope.EntryResponse);
            Assert.Null(scope.LastSentEntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Backspace_RemovesTheLastCharacter()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH 27");

            window.DispatchKey(Key.Back);
            Settle(window);

            Assert.Equal("FH 2", scope.EntryText);
            Assert.Equal("FH 2_", Lines(view.EntryLayer.StarsArea)[^1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UpAndDown_WalkTheScopesOwnHistory_NotTheCommandLines()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            main.AddHistory("", "SQALL");
            FocusCanvas(window, view);
            Type(window, "QQ 1");
            await EnterAsync(window, scope);
            Type(window, "QQ 2");
            await EnterAsync(window, scope);

            var seen = new List<string>();
            foreach (Key key in new[] { Key.Up, Key.Up, Key.Up, Key.Down, Key.Down })
            {
                window.DispatchKey(key);
                seen.Add(scope.EntryText);
            }

            Assert.Equal(["QQ 2", "QQ 1", "QQ 1", "QQ 2", ""], seen);
            Assert.Equal(Untouched, main.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Up_SavesAHalfTypedEntry_AndDownPastTheNewestRestoresIt()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 1");
            await EnterAsync(window, scope);
            Type(window, "FH");

            window.DispatchKey(Key.Up);
            Assert.Equal("QQ 1", scope.EntryText);
            window.DispatchKey(Key.Down);

            Assert.Equal("FH", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheEntryHistory_KeepsTheLast50()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            for (int i = 0; i <= 50; i++)
            {
                await RunEntryAsync(scope, $"QQ {i}");
            }

            for (int i = 0; i < 60; i++)
            {
                scope.WalkEntryHistory(older: true);
            }

            Assert.Equal("QQ 1", scope.EntryText);
        }
    }

    [AvaloniaFact]
    public async Task CtrlR_RecallsTheLastEntry_OnEram()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 1");
            await EnterAsync(window, scope);

            window.DispatchKey(Key.R, ActionModifier);

            Assert.Equal("QQ 1", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlR_DoesNothing_OnStars()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, ".scope range 60");
            await EnterAsync(window, scope);

            window.DispatchKey(Key.R, ActionModifier);

            Assert.Equal("", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TabAndFunctionKeysAndCtrlChords_PassThrough()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            var handled = new List<bool>();
            view.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);

            // Tab last: it may move the focus off the canvas. F8 is a function key the Scope leaves alone on STARS.
            window.DispatchKey(Key.F8);
            window.DispatchKey(Key.K, ActionModifier);
            window.DispatchKey(Key.Tab);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false, false, false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3, "INIT ")]
    [InlineData(Key.F4, "TERM ")]
    [InlineData(Key.F5, "HND ")]
    [InlineData(Key.F7, "MF ")]
    [InlineData(Key.F11, "CA ")]
    public async Task AStarsFunctionKey_StartsItsFunctionEntry(Key key, string word)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);

            window.DispatchKey(key);

            Assert.Equal(word.Trim(), scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F3_ReplacesTheEntryItFinds()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "+1");

            window.DispatchKey(Key.F3);

            Assert.Equal("INIT", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F3ThenTheCallsignAndEnter_SendsTheTrackCommand()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            window.DispatchKey(Key.F3);
            Type(window, "UAL238");

            await EnterAsync(window, scope);

            Assert.Equal("UAL238 TRACK", scope.LastSentEntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F3_OnEram_StartsTheQtEntry()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            var handled = new List<bool>();
            view.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);

            window.DispatchKey(Key.F3);

            Assert.Equal("QT ", scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Shift+F3 on STARS starts a CO entry, as F13 does, in place of what the preview held.</summary>
    [AvaloniaFact]
    public async Task ShiftF3_OnStars_StartsCo()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F3, RawInputModifiers.Shift);

            Assert.Equal("CO", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    // A selected track's owner picks the Mixed profile's dialect; with no track or an unowned one a key only one dialect
    // binds acts in that dialect.

    private static void SelectStarsOwnedTrack(MainViewModel main)
    {
        AircraftModel stars = AddAircraft(main, "AAL1", 5000);
        stars.OwnerSectorCode = "1A";
        main.SelectedAircraft = stars;
    }

    private static void SelectEramOwnedTrack(MainViewModel main)
    {
        AircraftModel eram = AddAircraft(main, "UAL2", 25000);
        eram.Owner = "OAK_36_CTR";
        eram.OwnerSectorCode = "C36";
        main.SelectedAircraft = eram;
    }

    private static List<bool> WatchHandled(ScopeView view)
    {
        var handled = new List<bool>();
        view.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);
        return handled;
    }

    [AvaloniaFact]
    public async Task End_OnStars_StartsTheMinEntry()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.End);

            Assert.Equal("MIN", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_ReplacesTheEntryItFinds()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "+1");

            window.DispatchKey(Key.End);

            Assert.Equal("MIN", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_OnEram_IsNotHandled()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.End);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_OnMixed_WithNoTrackSelected_StartsTheMinEntry()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);

            window.DispatchKey(Key.End);

            Assert.Equal("MIN", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_OnMixed_WithAnUnownedTrackSelected_StartsTheMinEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Assert.Equal(ScopeTemplates.MixedId, scope.TemplateId);
            // Past 120 NM the Mixed profile draws an unowned track as ERAM; a key only one dialect binds still acts in STARS.
            scope.RangeNm = 200;
            Assert.Equal(ScopeTemplates.EramId, scope.EffectiveBand.Unowned);
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            main.SelectedAircraft = unowned;

            window.DispatchKey(Key.End);

            Assert.Equal("MIN", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F11_OnMixed_WithAnUnownedTrackSelectedAt200Nm_StartsTheCaEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Assert.Equal(ScopeTemplates.MixedId, scope.TemplateId);
            // Past 120 NM the Mixed profile draws an unowned track as ERAM, so only the key's single binding dialect can act.
            scope.RangeNm = 200;
            Assert.Equal(ScopeTemplates.EramId, scope.EffectiveBand.Unowned);
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            main.SelectedAircraft = unowned;

            window.DispatchKey(Key.F11);

            Assert.Equal("CA", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3)]
    [InlineData(Key.F4)]
    [InlineData(Key.F5)]
    [InlineData(Key.F7)]
    public async Task AFunctionKey_OnMixed_WithAnUnownedTrackSelectedAt200Nm_ThatBothDialectsBind_PassesOn(Key key)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Assert.Equal(ScopeTemplates.MixedId, scope.TemplateId);
            scope.RangeNm = 200;
            Assert.Equal(ScopeTemplates.EramId, scope.EffectiveBand.Unowned);
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            main.SelectedAircraft = unowned;
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F1, RawInputModifiers.None, "QF ")]
    [InlineData(Key.F2, RawInputModifiers.None, "QP ")]
    [InlineData(Key.F6, RawInputModifiers.None, "QU ")]
    [InlineData(Key.F8, RawInputModifiers.None, "QQ ")]
    [InlineData(Key.F9, RawInputModifiers.None, "QB ")]
    [InlineData(Key.F1, RawInputModifiers.Shift, "DM ")]
    [InlineData(Key.F8, RawInputModifiers.Shift, "QR ")]
    public async Task AnEramOnlyKey_OnMixed_WithAnUnownedTrackSelectedAt200Nm_StartsItsEntry(Key key, RawInputModifiers modifiers, string word)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Assert.Equal(ScopeTemplates.MixedId, scope.TemplateId);
            // Past 120 NM the Mixed profile draws an unowned track as ERAM, so only the key's single binding dialect can act.
            scope.RangeNm = 200;
            Assert.Equal(ScopeTemplates.EramId, scope.EffectiveBand.Unowned);
            AircraftModel unowned = AddAircraft(main, "SKW5410", 5000);
            main.SelectedAircraft = unowned;
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal(word, scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_OnMixed_WithAStarsOwnedTrackSelected_StartsTheMinEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);

            window.DispatchKey(Key.End);

            Assert.Equal("MIN", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_OnMixed_WithAnEramOwnedTrackSelected_PassesOn()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectEramOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.End);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F11_OnEram_IsNotHandled()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F11);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F1, RawInputModifiers.None, "QF ")]
    [InlineData(Key.F2, RawInputModifiers.None, "QP ")]
    [InlineData(Key.F3, RawInputModifiers.None, "QT ")]
    [InlineData(Key.F4, RawInputModifiers.None, "QX ")]
    [InlineData(Key.F5, RawInputModifiers.None, "QZ ")]
    [InlineData(Key.F6, RawInputModifiers.None, "QU ")]
    [InlineData(Key.F7, RawInputModifiers.None, "QL ")]
    [InlineData(Key.F8, RawInputModifiers.None, "QQ ")]
    [InlineData(Key.F9, RawInputModifiers.None, "QB ")]
    [InlineData(Key.F1, RawInputModifiers.Shift, "DM ")]
    [InlineData(Key.F8, RawInputModifiers.Shift, "QR ")]
    public async Task AFunctionKey_OnEram_StartsItsEntry(Key key, RawInputModifiers modifiers, string word)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal(word, scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F11_OnMixed_WithNoTrackSelected_StartsTheCaEntry()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);

            window.DispatchKey(Key.F11);

            Assert.Equal("CA", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3)]
    [InlineData(Key.F4)]
    [InlineData(Key.F5)]
    [InlineData(Key.F7)]
    public async Task AFunctionKey_OnMixed_WithNoTrackSelected_ThatBothDialectsBind_PassesOn(Key key)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F1, RawInputModifiers.None, "QF ")]
    [InlineData(Key.F2, RawInputModifiers.None, "QP ")]
    [InlineData(Key.F6, RawInputModifiers.None, "QU ")]
    [InlineData(Key.F8, RawInputModifiers.None, "QQ ")]
    [InlineData(Key.F9, RawInputModifiers.None, "QB ")]
    [InlineData(Key.F1, RawInputModifiers.Shift, "DM ")]
    [InlineData(Key.F8, RawInputModifiers.Shift, "QR ")]
    public async Task AnEramOnlyKey_OnMixed_WithNoTrackSelected_StartsItsEntry(Key key, RawInputModifiers modifiers, string word)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal(word, scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3, "INIT ")]
    [InlineData(Key.F4, "TERM ")]
    [InlineData(Key.F5, "HND ")]
    [InlineData(Key.F7, "MF ")]
    [InlineData(Key.F11, "CA ")]
    public async Task AFunctionKey_OnMixed_WithAStarsOwnedTrackSelected_StartsItsEntry(Key key, string word)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);

            window.DispatchKey(key);

            Assert.Equal(word.Trim(), scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F9_OnMixed_WithAStarsOwnedTrackSelected_StartsTheVpEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F9);

            Assert.Equal("VP", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F6_OnMixed_WithAStarsOwnedTrackSelected_StartsTheDaEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F6);

            Assert.Equal("DA", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("nothing")]
    [InlineData("unowned")]
    [InlineData("eram")]
    public async Task F6_OnMixed_WithoutAStarsOwnedTrack_StartsQu(string selection)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            if (selection == "unowned")
            {
                main.SelectedAircraft = AddAircraft(main, "SKW5410", 5000);
            }
            else if (selection == "eram")
            {
                SelectEramOwnedTrack(main);
            }

            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F6);

            Assert.Equal("QU ", scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F13_OnMixed_WithAStarsOwnedTrack_StartsCo()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F13);

            Assert.Equal("CO", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// On Mixed F13 starts CO only for a STARS-owned track: with none, an unowned or an ERAM-owned one selected it starts
    /// nothing and passes on, so it never seeds an entry that would run as ERAM's CO.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("nothing")]
    [InlineData("unowned")]
    [InlineData("eram")]
    public async Task F13_OnMixed_WithoutAStarsOwnedTrack_StartsNothing(string selection)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            if (selection == "unowned")
            {
                main.SelectedAircraft = AddAircraft(main, "SKW5410", 5000);
            }
            else if (selection == "eram")
            {
                SelectEramOwnedTrack(main);
            }

            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F13);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F2_OnMixed_WithAStarsOwnedTrackSelected_StartsTheRpEntry()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F2);

            Assert.Equal("RP", scope.EntryKey?.Command);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F8, RawInputModifiers.None)]
    [InlineData(Key.F1, RawInputModifiers.Shift)]
    [InlineData(Key.F8, RawInputModifiers.Shift)]
    public async Task AnEramOnlyKey_OnMixed_WithAStarsOwnedTrackSelected_PassesOn(Key key, RawInputModifiers modifiers)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task F11_OnMixed_WithAnEramOwnedTrackSelected_PassesOn()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectEramOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.F11);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F1, RawInputModifiers.None, "QF ")]
    [InlineData(Key.F2, RawInputModifiers.None, "QP ")]
    [InlineData(Key.F3, RawInputModifiers.None, "QT ")]
    [InlineData(Key.F4, RawInputModifiers.None, "QX ")]
    [InlineData(Key.F5, RawInputModifiers.None, "QZ ")]
    [InlineData(Key.F6, RawInputModifiers.None, "QU ")]
    [InlineData(Key.F7, RawInputModifiers.None, "QL ")]
    [InlineData(Key.F8, RawInputModifiers.None, "QQ ")]
    [InlineData(Key.F9, RawInputModifiers.None, "QB ")]
    [InlineData(Key.F1, RawInputModifiers.Shift, "DM ")]
    [InlineData(Key.F8, RawInputModifiers.Shift, "QR ")]
    public async Task AFunctionKey_OnMixed_WithAnEramOwnedTrackSelected_StartsTheEramEntry(Key key, RawInputModifiers modifiers, string word)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectEramOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal(word, scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F4, RawInputModifiers.Shift)]
    [InlineData(Key.F5, RawInputModifiers.Shift)]
    [InlineData(Key.F1, RawInputModifiers.Control)]
    [InlineData(Key.F1, RawInputModifiers.Alt)]
    public async Task AModifiedKey_OnMixed_WithAnEramOwnedTrackSelected_PassesOn(Key key, RawInputModifiers modifiers)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectEramOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3, RawInputModifiers.Control | RawInputModifiers.Shift)]
    [InlineData(Key.F3, RawInputModifiers.Alt)]
    [InlineData(Key.F2, RawInputModifiers.Shift)]
    [InlineData(Key.F7, RawInputModifiers.Shift)]
    [InlineData(Key.End, RawInputModifiers.Shift)]
    [InlineData(Key.End, RawInputModifiers.Control)]
    [InlineData(Key.End, RawInputModifiers.Alt)]
    public async Task AModifiedKey_OnStars_LeavesTheEntryAlone(Key key, RawInputModifiers modifiers)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F3, RawInputModifiers.Shift)]
    [InlineData(Key.F3, RawInputModifiers.Alt)]
    [InlineData(Key.F4, RawInputModifiers.Shift)]
    [InlineData(Key.F5, RawInputModifiers.Shift)]
    [InlineData(Key.End, RawInputModifiers.Shift)]
    [InlineData(Key.End, RawInputModifiers.Control)]
    public async Task AModifiedKey_OnMixed_WithNoTrackSelected_PassesOn(Key key, RawInputModifiers modifiers)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AModifiedEnd_OnMixed_WithAStarsOwnedTrackSelected_PassesOn()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectStarsOwnedTrack(main);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.End, RawInputModifiers.Control);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.F1, RawInputModifiers.Control)]
    [InlineData(Key.F1, RawInputModifiers.Alt)]
    [InlineData(Key.F3, RawInputModifiers.Control)]
    [InlineData(Key.F3, RawInputModifiers.Alt)]
    [InlineData(Key.F4, RawInputModifiers.Shift)]
    [InlineData(Key.F5, RawInputModifiers.Shift)]
    public async Task AModifiedEramKey_OnEram_LeavesTheEntryAlone(Key key, RawInputModifiers modifiers)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(key, modifiers);

            Assert.Equal("FH", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EndThenTwoTrackClicks_RunsMin()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AircraftModel west = AddAircraft(main, "UAL1", 5000);
            west.Position = new LatLon(37.7, -122.3);
            west.TrueTrack = 90;
            AircraftModel east = AddAircraft(main, "DAL2", 6000);
            east.Position = new LatLon(37.7, -122.3 + (10.0 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0))));
            east.TrueTrack = 270;
            FocusCanvas(window, view);

            window.DispatchKey(Key.End);
            scope.FillTrack("UAL1");
            scope.FillTrackFromClick("DAL2");
            await scope.LastEntryRun;

            Assert.Equal(("UAL1", "DAL2"), (scope.MinSep?.CallsignA, scope.MinSep?.CallsignB));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EndThenEnter_Alone_ClearsThePair()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AircraftModel west = AddAircraft(main, "UAL1", 5000);
            west.Position = new LatLon(37.7, -122.3);
            west.TrueTrack = 90;
            AircraftModel east = AddAircraft(main, "DAL2", 6000);
            east.Position = new LatLon(37.7, -122.3 + (10.0 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0))));
            east.TrueTrack = 270;
            FocusCanvas(window, view);
            scope.StartKeyEntry(Key.End, KeyModifiers.None);
            scope.FillTrack("UAL1");
            scope.FillTrackFromClick("DAL2");
            await scope.LastEntryRun;
            Assert.NotNull(scope.MinSep);

            window.DispatchKey(Key.End);
            await EnterAsync(window, scope);

            Assert.Null(scope.MinSep);
            Assert.NotEqual(ScopeResponseKind.Error, scope.EntryResponse?.Kind);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task End_WhileAStarTAnchorIsPending_ResetsTheAnchor()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "*TOAK");
            await EnterAsync(window, scope);
            Assert.NotNull(main.Measure.Anchor);

            window.DispatchKey(Key.End);

            Assert.Null(main.Measure.Anchor);
            Assert.Equal("MIN", scope.EntryKey?.Command);
        }
        finally
        {
            window.Close();
        }
    }

    // Docked in the main window with the command box focused, the Scope's keys are the command box's: no entry starts.
    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Stars)]
    [InlineData(ScopeProfileKind.Eram)]
    public async Task Docked_CommandBoxFocus_FunctionKeysAndEndLeaveTheEntryAlone(ScopeProfileKind profile)
    {
        (MainWindow main, MainViewModel vm) = await MainWindowHost.BootDockedScopeAsync();
        try
        {
            ScopeViewModel scope = vm.PrimaryScope;
            scope.ProfileKind = profile;
            ScopeKeyedEntry.Type(scope, "XYZ");
            TextBox box = main.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "CommandInput");
            Assert.True(box.Focus());
            Dispatcher.UIThread.RunJobs();

            if (profile == ScopeProfileKind.Stars)
            {
                main.DispatchKey(Key.F3);
                main.DispatchKey(Key.End);
            }
            else
            {
                main.DispatchKey(Key.F1);
                main.DispatchKey(Key.F3);
                main.DispatchKey(Key.F1, RawInputModifiers.Shift);
            }

            Assert.Equal("XYZ", scope.EntryText);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact]
    public async Task TheStarsResponse_ClearsOnTheNextEntrysFirstKey()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH 270");
            await EnterAsync(window, scope);
            Assert.NotNull(scope.EntryResponse);

            Type(window, "F");

            Assert.Null(scope.EntryResponse);
            Assert.Equal("F_", Lines(view.EntryLayer.StarsArea)[^1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UpThenBackspaceThenDown_KeepsTheEdit()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 1");
            await EnterAsync(window, scope);

            window.DispatchKey(Key.Up);
            window.DispatchKey(Key.Back);
            window.DispatchKey(Key.Down);

            Assert.Equal("QQ ", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    // The second Up saves what the Backspace left, so Down past the newest line returns that edit, not the text the first Up kept.
    [AvaloniaFact]
    public async Task UpBackspaceUpDown_ReturnsTheEdit()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 1");
            await EnterAsync(window, scope);
            Type(window, "AB");

            window.DispatchKey(Key.Up);
            window.DispatchKey(Key.Back);
            window.DispatchKey(Key.Up);
            window.DispatchKey(Key.Down);

            Assert.Equal("QQ ", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Esc_GivesWayToAViewMove()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            ScopeViewCard ssa = Assert.Single(view.TearoffLayer.GetVisualDescendants().OfType<ScopeViewCard>());
            Border title = ssa.FindControl<Border>("PickArea")!;
            Point grab = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
            window.MouseMove(grab);
            window.MouseDown(grab, MouseButton.Left);
            window.MouseUp(grab, MouseButton.Left);
            Settle(window);
            Assert.True(view.TearoffLayer.IsMoving);

            window.DispatchKey(Key.Escape);
            Settle(window);

            Assert.False(view.TearoffLayer.IsMoving);
            Assert.Equal("FH", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LongEntries_WrapAt30_AndCapAt3PreviewLines()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            ScopeKeyedEntry.Type(scope, new string('A', 100));

            Assert.Equal([new string('A', 30), new string('A', 30), new string('A', 10) + "_"], scope.EntryPreviewLines);
        }
    }

    [AvaloniaFact]
    public async Task Feedback_CapsAt5Lines()
    {
        (_, ScopeViewModel scope) = await OpenScopeAsync();
        using (scope)
        {
            scope.ProfileKind = ScopeProfileKind.Eram;
            scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(false, ["FORMAT"], null));
            await RunEntryAsync(scope, "QQ " + new string('1', 200));

            IReadOnlyList<ScopeResponseLine> lines = scope.EntryResponseLines;
            Assert.Equal(5, lines.Count);
            Assert.Equal(new ScopeResponseLine("FORMAT", true), lines[0]);
            Assert.All(lines.Skip(1), line => Assert.False(line.IsMessage));
        }
    }

    [AvaloniaFact]
    public async Task TheStarsResponse_IsGreenOnAccept_AndRedOnError()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            scope.EntryResponse = new ScopeEntryResponse(ScopeResponseKind.Accept, ScopeViewModel.AcceptMessage, "FH 270", []);
            Settle(window);
            List<Color> accept = Colours(view.EntryLayer.StarsArea);

            scope.EntryResponse = new ScopeEntryResponse(ScopeResponseKind.Error, "Bad entry", "FH 270", []);
            Settle(window);
            List<Color> error = Colours(view.EntryLayer.StarsArea);

            Assert.Equal([Drawn(scope, "#3fd06a"), Drawn(scope, "#3fd06a")], accept);
            Assert.Equal([Drawn(scope, "#ff4040"), Drawn(scope, "#2fe02f")], error);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheMixedProfile_UsesTheEramBoxes()
    {
        (_, _, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QQ 250");

            Assert.True(view.EntryLayer.EramBoxes.IsVisible);
            Assert.False(view.EntryLayer.StarsArea.IsVisible);
            Assert.StartsWith("ERAM QQ", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheStarsArea_SitsBelowTheDefaultSsaCard()
    {
        (_, _, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH 270");
            ScopeViewCard ssa = Assert.Single(view.TearoffLayer.GetVisualDescendants().OfType<ScopeViewCard>());

            Point areaTop = Corner(view.EntryLayer.StarsArea, view, bottom: false);
            Point ssaBottom = Corner(ssa, view, bottom: true);

            Assert.Equal(new Point(16, 86), areaTop);
            Assert.True(areaTop.Y >= ssaBottom.Y, $"The SSA card's bottom is at {ssaBottom.Y}, below the area's top at {areaTop.Y}.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheEramBoxes_SitAtTheBottomLeft()
    {
        (_, _, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            Control mca = view.EntryLayer.Mca;
            Control ra = view.EntryLayer.ResponseArea;

            Point mcaBottom = Corner(mca, view, bottom: true);
            Point mcaTop = Corner(mca, view, bottom: false);
            Point raBottom = Corner(ra, view, bottom: true);

            Assert.True(view.EntryLayer.EramBoxes.IsVisible);
            Assert.Equal(16, mcaBottom.X);
            Assert.Equal(view.Bounds.Height - 16, mcaBottom.Y);
            Assert.Equal(374, mca.Bounds.Width);
            Assert.True(mca.Bounds.Height >= 105);
            Assert.Equal(new Size(372, 70), ra.Bounds.Size);
            Assert.Equal(mcaTop.Y - 8, raBottom.Y);
        }
        finally
        {
            window.Close();
        }
    }

    // ERAM's Ctrl+Del, PgUp/PgDn, Ctrl+Shift+B and Ctrl+Shift+O.

    private static RawInputModifiers ActionShift => ActionModifier | RawInputModifiers.Shift;

    // What SelectForMixed selects on the shown Mixed Scope.
    public enum MixedSelection
    {
        // No track.
        None,

        // An unowned track, read as ERAM at 200 NM.
        Unowned,

        // An ERAM-owned track.
        EramOwned,

        // A STARS-owned track.
        StarsOwned,
    }

    // Selects selection on the shown Mixed Scope.
    private static void SelectForMixed(MainViewModel main, ScopeViewModel scope, MixedSelection selection)
    {
        main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
        switch (selection)
        {
            case MixedSelection.Unowned:
                scope.RangeNm = 200;
                main.SelectedAircraft = AddAircraft(main, "SKW5410", 5000);
                break;
            case MixedSelection.EramOwned:
                SelectEramOwnedTrack(main);
                break;
            case MixedSelection.StarsOwned:
                SelectStarsOwnedTrack(main);
                break;
        }
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Eram)]
    [InlineData(ScopeProfileKind.Mixed)]
    public async Task CtrlDel_OnEramAndMixed_ClearsTheShownResponse_AndKeepsTheEntry(ScopeProfileKind profile)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        try
        {
            FocusCanvas(window, view);
            await RunEntryAsync(scope, "QQ 1");
            Assert.NotNull(scope.EntryResponse);
            Type(window, "QF");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.Delete, ActionModifier);

            Assert.Null(scope.EntryResponse);
            Assert.Equal("QF", scope.EntryText);
            Assert.Equal([true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlDel_OnEram_WithNothingShown_IsNotTaken()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QF");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.Delete, ActionModifier);

            Assert.Equal("QF", scope.EntryText);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlDel_OnStars_IsNotTaken_AndLeavesTheResponse()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            window.DispatchKey(Key.F4, ActionModifier);
            window.DispatchKey(Key.Enter);
            await scope.LastEntryRun;
            ScopeEntryResponse? shown = scope.EntryResponse;
            Assert.NotNull(shown);
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.Delete, ActionModifier);

            Assert.Equal(shown, scope.EntryResponse);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PageUpAndPageDown_OnEram_StepTheVector_AndAreTakenAtEachEnd()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QF");
            Assert.Equal(1, scope.EffectiveBand.VectorMin);
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.PageUp);
            Assert.Equal(1.5, scope.EffectiveBand.VectorMin);
            window.DispatchKey(Key.PageDown);
            window.DispatchKey(Key.PageDown);
            window.DispatchKey(Key.PageDown);
            Assert.Equal(0, scope.EffectiveBand.VectorMin);
            window.DispatchKey(Key.PageDown);
            Assert.Equal(0, scope.EffectiveBand.VectorMin);

            scope.RunCommand(".scope vector 8");
            window.DispatchKey(Key.PageUp);
            Assert.Equal(8, scope.EffectiveBand.VectorMin);

            Assert.Equal([true, true, true, true, true, true], handled);
            Assert.Equal("QF", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PageUp_OnStars_IsNotTaken()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.PageUp);

            Assert.Equal(1, scope.EffectiveBand.VectorMin);
            Assert.Equal([false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(MixedSelection.None, true)]
    [InlineData(MixedSelection.Unowned, true)]
    [InlineData(MixedSelection.EramOwned, true)]
    [InlineData(MixedSelection.StarsOwned, false)]
    public async Task PageUp_OnMixed_StepsTheVector_UnlessAStarsOwnedTrackIsSelected(MixedSelection selection, bool steps)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectForMixed(main, scope, selection);
            double before = scope.EffectiveBand.VectorMin;
            double longer = ScopeViewModel.SteppedVectorMinutes(before, 1);
            Assert.NotEqual(before, longer);
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.PageUp);

            Assert.Equal(steps ? longer : before, scope.EffectiveBand.VectorMin);
            Assert.Equal([steps], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Eram, MixedSelection.None, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.None, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.Unowned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.EramOwned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.StarsOwned, false)]
    [InlineData(ScopeProfileKind.Stars, MixedSelection.None, false)]
    public async Task CtrlShiftB_ResetsTheBrightness_OnEram_AndOnMixedUnlessAStarsOwnedTrackIsSelected(
        ScopeProfileKind profile,
        MixedSelection selection,
        bool resets
    )
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        try
        {
            FocusCanvas(window, view);
            if (profile == ScopeProfileKind.Mixed)
            {
                SelectForMixed(main, scope, selection);
            }

            scope.SetBrightness("fdb", 40);
            scope.SetBrightness("mapa", 20);
            ScopeBrightness dimmed = scope.Brightness;
            Type(window, "QF");
            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.B, ActionShift);

            Assert.Equal(resets ? ScopeBrightness.Default : dimmed, scope.Brightness);
            Assert.Equal("QF", scope.EntryText);
            Assert.Equal([resets], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlShiftO_OnEram_CyclesTheRdbOffsetForward_AndWrapsAfterD315()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QF");
            Assert.Equal(ScopeRdbOffset.D180, scope.RdbOffset);
            List<bool> handled = WatchHandled(view);
            var seen = new List<ScopeRdbOffset>();

            for (int i = 0; i < 7; i++)
            {
                window.DispatchKey(Key.O, ActionShift);
                seen.Add(scope.RdbOffset);
            }

            Assert.Equal(
                [
                    ScopeRdbOffset.D225,
                    ScopeRdbOffset.D270,
                    ScopeRdbOffset.D315,
                    ScopeRdbOffset.D45,
                    ScopeRdbOffset.D90,
                    ScopeRdbOffset.D135,
                    ScopeRdbOffset.D180,
                ],
                seen
            );
            Assert.Equal(".scope rdb 180", main.StatusText);
            Assert.Equal("QF", scope.EntryText);
            Assert.All(handled, Assert.True);
            Assert.Equal(7, handled.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.None, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.Unowned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.EramOwned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.StarsOwned, false)]
    [InlineData(ScopeProfileKind.Stars, MixedSelection.None, false)]
    public async Task CtrlShiftO_OnMixedUnlessAStarsOwnedTrackIsSelected_StepsTheRdbOffset_AndNeverOnStars(
        ScopeProfileKind profile,
        MixedSelection selection,
        bool steps
    )
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        try
        {
            FocusCanvas(window, view);
            if (profile == ScopeProfileKind.Mixed)
            {
                SelectForMixed(main, scope, selection);
            }

            List<bool> handled = WatchHandled(view);

            window.DispatchKey(Key.O, ActionShift);

            Assert.Equal(steps ? ScopeRdbOffset.D225 : ScopeRdbOffset.D180, scope.RdbOffset);
            Assert.Equal([steps], handled);
        }
        finally
        {
            window.Close();
        }
    }

    // ERAM's Ctrl+Shift+D: the declutter level steps when D is let go of with Ctrl and Shift still held.

    private static void DeclutterDown(Window window)
    {
        window.KeyPressQwerty(PhysicalKey.D, ActionShift);
        Dispatcher.UIThread.RunJobs();
    }

    private static void DeclutterUp(Window window, RawInputModifiers modifiers)
    {
        window.KeyReleaseQwerty(PhysicalKey.D, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressDeclutter(Window window)
    {
        DeclutterDown(window);
        DeclutterUp(window, ActionShift);
    }

    [AvaloniaFact]
    public async Task CtrlShiftD_OnEram_StepsTheLevelOnRelease_AndWrapsAfter3_WithNoEcho()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            Type(window, "QF");
            string status = main.StatusText;
            var seen = new List<int>();

            for (int i = 0; i < 4; i++)
            {
                PressDeclutter(window);
                seen.Add(scope.DeclutterLevel);
            }

            Assert.Equal([1, 2, 3, 0], seen);
            Assert.Equal("QF", scope.EntryText);
            Assert.Equal(status, main.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlShiftD_ItsPressAndRepeats_StepNothing_TypeNothing_AndAreTaken()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            List<bool> handled = WatchHandled(view);

            DeclutterDown(window);
            DeclutterDown(window);
            DeclutterDown(window);

            Assert.Equal(0, scope.DeclutterLevel);
            Assert.Equal("", scope.EntryText);
            Assert.Equal([true, true, true], handled);

            DeclutterUp(window, ActionShift);
            Assert.Equal(1, scope.DeclutterLevel);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Shift)]
    [InlineData(RawInputModifiers.None)]
    public async Task CtrlShiftD_LetGoOfAfterCtrl_StepsNothing(RawInputModifiers heldAtRelease)
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);

            DeclutterDown(window);
            DeclutterUp(window, heldAtRelease);

            Assert.Equal(0, scope.DeclutterLevel);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlShiftD_LetGoOfWithoutShift_StepsNothing()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);

            DeclutterDown(window);
            DeclutterUp(window, ActionModifier);

            Assert.Equal(0, scope.DeclutterLevel);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AtLevel3_OnEram_TheEntryTakesNoKeys_ButCtrlShiftDStillSteps()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(window, view);
            scope.DeclutterLevel = 3;

            Type(window, "QQ");
            window.DispatchKey(Key.F1);
            window.DispatchKey(Key.PageUp);

            Assert.Equal("", scope.EntryText);
            Assert.Equal(1, scope.EffectiveBand.VectorMin);

            PressDeclutter(window);
            Assert.Equal(0, scope.DeclutterLevel);

            Type(window, "QQ");
            Assert.Equal("QQ", scope.EntryText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.None, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.Unowned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.EramOwned, true)]
    [InlineData(ScopeProfileKind.Mixed, MixedSelection.StarsOwned, false)]
    [InlineData(ScopeProfileKind.Stars, MixedSelection.None, false)]
    public async Task CtrlShiftD_OnMixedUnlessAStarsOwnedTrackIsSelected_StepsTheLevel_AndNeverOnStars(
        ScopeProfileKind profile,
        MixedSelection selection,
        bool steps
    )
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(profile);
        try
        {
            FocusCanvas(window, view);
            if (profile == ScopeProfileKind.Mixed)
            {
                SelectForMixed(main, scope, selection);
            }

            List<bool> handled = WatchHandled(view);

            PressDeclutter(window);

            Assert.Equal(steps ? 1 : 0, scope.DeclutterLevel);
            Assert.Equal([steps], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(3, 0)]
    [InlineData(1, 1)]
    public async Task CtrlShiftD_OnMixedWithAStarsOwnedTrackSelected_StepsAtLevel3Only(int level, int after)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectForMixed(main, scope, MixedSelection.StarsOwned);
            scope.ApplyDeclutterLevel(level);
            List<bool> handled = WatchHandled(view);

            PressDeclutter(window);

            Assert.Equal(after, scope.DeclutterLevel);
            Assert.Equal([level == 3], handled);
        }
        finally
        {
            window.Close();
        }
    }

    // ERAM's caret: Left and Right, Ins, Ctrl+PgUp and Ctrl+PgDn, overstrike by default.

    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window)> TypedEramAsync(string text)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Eram);
        FocusCanvas(window, view);
        Type(window, text);
        return (main, scope, view, window);
    }

    private static void Press(Window window, Key key, int times)
    {
        for (int i = 0; i < times; i++)
        {
            window.DispatchKey(key);
        }

        Settle(window);
    }

    [AvaloniaFact]
    public async Task Caret_OnEram_OverstrikesByDefault_ReplacingThenAppending()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 3);

            Type(window, "ABCD");

            Assert.Equal("QQ ABCD", scope.EntryText);
            Assert.Equal(7, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Ins_OnEram_TogglesInsert_WhichInsertsAtTheCaret()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 3);

            Press(window, Key.Insert, 1);
            Assert.True(scope.IsEntryInsert);
            Type(window, "1");
            Assert.Equal("QQ 1250", scope.EntryText);
            Assert.Equal(4, scope.EntryCaret);

            Press(window, Key.Insert, 1);
            Assert.False(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Paste_OnEramInInsert_InsertsEachCharacterAtTheCaret()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 3);
            Press(window, Key.Insert, 1);

            Type(window, "ABC");

            Assert.Equal("QQ ABC250", scope.EntryText);
            Assert.Equal(6, scope.EntryCaret);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Backspace_OnEram_DeletesLeftOfTheCaret_InBothModes_AndIsNotTakenAtTheStart()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 3);
            List<bool> handled = WatchHandled(view);

            Press(window, Key.Back, 1);
            Assert.Equal("QQ250", scope.EntryText);
            Assert.Equal(2, scope.EntryCaret);
            Press(window, Key.Insert, 1);
            Press(window, Key.Back, 2);
            Assert.Equal("250", scope.EntryText);
            Assert.Equal(0, scope.EntryCaret);
            Press(window, Key.Back, 1);

            Assert.Equal("250", scope.EntryText);
            Assert.Equal([true, true, true, true, false], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LeftAndRight_OnEram_StepOne_AndAreNotTakenAtAnEnd()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await TypedEramAsync("QF");
        try
        {
            List<bool> handled = WatchHandled(view);

            Press(window, Key.Right, 1);
            Press(window, Key.Left, 1);
            Assert.Equal(1, scope.EntryCaret);
            Press(window, Key.Left, 2);
            Press(window, Key.Right, 1);

            Assert.Equal(1, scope.EntryCaret);
            Assert.Equal([false, true, true, false, true], handled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlPageUpAndPageDown_OnEram_JumpToTheStartAndEnd_AndToTheOtherEndFromThere()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 2);
            window.DispatchKey(Key.PageUp, ActionModifier);
            Assert.Equal(0, scope.EntryCaret);
            window.DispatchKey(Key.PageUp, ActionModifier);
            Assert.Equal(6, scope.EntryCaret);
            window.DispatchKey(Key.PageDown, ActionModifier);
            Assert.Equal(0, scope.EntryCaret);
            window.DispatchKey(Key.PageDown, ActionModifier);
            Assert.Equal(6, scope.EntryCaret);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EnterAndEsc_OnEram_PutTheCaretAt0_InOverstrike()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 2);
            Press(window, Key.Insert, 1);
            await EnterAsync(window, scope);
            Assert.Equal(0, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);

            Type(window, "QF");
            Press(window, Key.Left, 1);
            Press(window, Key.Insert, 1);
            Press(window, Key.Escape, 1);
            Assert.Equal(0, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);

            // With nothing typed, Esc and Enter still turn insert off.
            Press(window, Key.Insert, 1);
            Assert.True(scope.IsEntryInsert);
            Press(window, Key.Escape, 1);
            Assert.False(scope.IsEntryInsert);
            Press(window, Key.Insert, 1);
            await EnterAsync(window, scope);
            Assert.False(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnFKeySeed_OnEram_PutsTheCaretAtTheEnd_InOverstrike()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 2);
            Press(window, Key.Insert, 1);

            Press(window, Key.F1, 1);

            Assert.Equal("QF ", scope.EntryText);
            Assert.Equal(3, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HistoryAndCtrlR_OnEram_PutTheCaretAtTheEnd_InOverstrike()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 1");
        try
        {
            await EnterAsync(window, scope);
            Type(window, "QF");
            Press(window, Key.Left, 1);
            Press(window, Key.Insert, 1);

            Press(window, Key.Up, 1);
            Assert.Equal("QQ 1", scope.EntryText);
            Assert.Equal(4, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);

            Press(window, Key.Left, 2);
            Press(window, Key.Insert, 1);
            window.DispatchKey(Key.R, ActionModifier);
            Assert.Equal(4, scope.EntryCaret);
            Assert.False(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AClickFill_OnEram_PutsTheCaretAtTheEnd_AndKeepsTheMode()
    {
        (MainViewModel main, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250 ");
        try
        {
            AddAircraft(main, "UAL238", 25000);
            Press(window, Key.Left, 2);
            Press(window, Key.Insert, 1);

            scope.FillTrack("UAL238");

            Assert.Equal(scope.EntryText.Length, scope.EntryCaret);
            Assert.True(scope.IsEntryInsert);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_TheCaretKeysAreNotTaken_AndTheCaretStaysAppended()
    {
        (_, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            FocusCanvas(window, view);
            Type(window, "FH");
            List<bool> handled = WatchHandled(view);

            Press(window, Key.Left, 1);
            Press(window, Key.Right, 1);
            window.DispatchKey(Key.PageUp, ActionModifier);
            window.DispatchKey(Key.PageDown, ActionModifier);

            Assert.Equal([false, false, false, false], handled.Take(4));
            Assert.False(scope.IsEntryInsert);
            Assert.Equal(2, scope.EntryCaret);
            Assert.Equal(["FH_"], scope.EntryPreviewLines);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(MixedSelection.None, true)]
    [InlineData(MixedSelection.Unowned, true)]
    [InlineData(MixedSelection.EramOwned, true)]
    [InlineData(MixedSelection.StarsOwned, false)]
    public async Task Ins_OnMixed_TogglesInsert_UnlessAStarsOwnedTrackIsSelected_WhereItAnswersAsBefore(MixedSelection selection, bool toggles)
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectForMixed(main, scope, selection);

            Press(window, Key.Insert, 1);

            Assert.Equal(toggles, scope.IsEntryInsert);
            Assert.Equal(toggles ? null : ScopeViewModel.NotSupportedMessage, scope.EntryResponse?.Message);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheCaret_IsDrawnUnderItsCharacter_AsUnderscoreOrOpenBox()
    {
        (_, _, ScopeView view, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 2);
            Assert.Equal(["ERAM QQ", "QQ 250", "    _"], Lines(view.EntryLayer.EramPreview));

            Press(window, Key.Insert, 1);
            Assert.Equal(["ERAM QQ", "QQ 250", "    " + ScopeViewModel.InsertCaret], Lines(view.EntryLayer.EramPreview));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePreviewWindow_FollowsTheCaretsLine()
    {
        (_, ScopeViewModel scope, _, Window window) = await TypedEramAsync(new string('A', 95));
        try
        {
            Assert.Equal([new string('A', 30), new string('A', 30), new string('A', 5)], scope.EntryPreviewLines);
            Assert.Equal((2, 5), (scope.EntryCaretRow, scope.EntryCaretColumn));

            window.DispatchKey(Key.PageUp, ActionModifier);

            Assert.Equal([new string('A', 30), new string('A', 30), new string('A', 30)], scope.EntryPreviewLines);
            Assert.Equal((0, 0), (scope.EntryCaretRow, scope.EntryCaretColumn));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TheMonoFont_HasTheInsertCaretGlyph()
    {
        using Stream font = AssetLoader.Open(new Uri("avares://Yaat.Client.Strips/Resources/Fonts/JetBrainsMono-Regular.ttf"));
        using var typeface = SKTypeface.FromStream(font);

        Assert.True(typeface.ContainsGlyph(ScopeViewModel.InsertCaret[0]));
    }

    [AvaloniaFact]
    public void TheMonoFont_ResolvesToTheEmbeddedJetBrainsMono_WhichHasTheClearWeatherMark()
    {
        Assert.True(Application.Current!.TryFindResource("MonoFont", out object? value));
        FontFamily mono = Assert.IsType<FontFamily>(value);

        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(mono), out GlyphTypeface? glyphs));
        Assert.Equal("JetBrains Mono", glyphs!.FamilyName);
        Assert.NotEqual(0, glyphs.CharacterToGlyphMap['○']);
    }

    [AvaloniaFact]
    public async Task AMidStringEdit_OnMixedWithAStarsOwnedTrack_SpellingRp_IsText()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(window, view);
            SelectForMixed(main, scope, MixedSelection.StarsOwned);
            Type(window, "RX 1");
            Press(window, Key.Left, 3);

            Type(window, "P");
            Assert.Equal("RP 1", scope.EntryText);
            // YAAT-3813: a typed RP is text, never F2's track reposition.
            Assert.DoesNotContain("STARS RP", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);

            Press(window, Key.Back, 1);
            Assert.Equal("R 1", scope.EntryText);
            SelectEramOwnedTrack(main);
            Press(window, Key.Insert, 1);
            Type(window, "P");

            Assert.Equal("RP 1", scope.EntryText);
            Assert.DoesNotContain("STARS RP", Lines(view.EntryLayer.EramPreview)[0], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StagingAndAProfileChange_OnEram_PutTheCaretAtTheEnd()
    {
        (MainViewModel main, ScopeViewModel scope, _, Window window) = await TypedEramAsync("QQ 250");
        try
        {
            Press(window, Key.Left, 3);
            scope.StageEntry("UAL238", "FH 270");
            Assert.Equal(scope.EntryText.Length, scope.EntryCaret);

            Press(window, Key.Left, 3);
            scope.StageEramText("UAL238", "QQ 250");
            Assert.Equal(6, scope.EntryCaret);

            Press(window, Key.Left, 3);
            main.PickScopeProfileByHand(ScopeProfileKind.Mixed);
            Assert.Equal(6, scope.EntryCaret);
        }
        finally
        {
            window.Close();
        }
    }

    // YAAT-4056: WR, AR and a QB of beacon codes only are answered on the Scope, as CRC's InputManager does, and feed the WX
    // REPORT, ALTIM SET and CODE views.

    private const string OakMetar = "KOAK 221853Z 29010KT 10SM FEW020 18/12 A3002";

    private static async Task<(MainViewModel Main, ScopeViewModel Scope, List<ScopeEramEntryDto> Sent)> OpenEramListScopeAsync()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = ScopeProfileKind.Eram;
        List<ScopeEramEntryDto> sent = [];
        scope.EramEntrySender = dto =>
        {
            sent.Add(dto);
            return Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        };
        return (main, scope, sent);
    }

    private static async Task<ScopeEntryResponse> RunListEntryAsync(ScopeViewModel scope, string entry)
    {
        await RunEntryAsync(scope, entry);
        return Assert.IsType<ScopeEntryResponse>(scope.EntryResponse);
    }

    private static void AssertAnswer(ScopeEntryResponse response, ScopeResponseKind kind, string message, string echo, params string[] detail)
    {
        Assert.Equal(kind, response.Kind);
        Assert.Equal(message, response.Message);
        Assert.Equal(echo, response.Echo);
        Assert.Equal(detail, response.Detail);
    }

    private static IReadOnlyList<string> RowsOf(ScopeViewModel scope, string viewName)
    {
        scope.SetViewOpen(viewName, true);
        return Assert.IsType<ScopeTextListViewModel>(scope.DockViews.Single(v => v.Name == viewName), exactMatch: false).Rows;
    }

    [AvaloniaFact]
    public async Task Wr_TogglesTheStationInTheWeatherReportList_AndASecondWrRemovesIt()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "WR OAK"), ScopeResponseKind.Accept, "ACCEPT", "WR OAK", "WEATHER STAT REQ");
            Assert.Equal(["KOAK"], scope.EramWeatherReports);

            await RunListEntryAsync(scope, "WR KOAK");

            Assert.Empty(scope.EramWeatherReports);
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task WrR_WithARoomMetar_PrintsIt_AndLeavesTheList()
    {
        (MainViewModel main, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            main.PopulateMetars([OakMetar]);

            AssertAnswer(await RunListEntryAsync(scope, "WR R OAK"), ScopeResponseKind.Text, OakMetar, "WR R OAK");
            Assert.Empty(scope.EramWeatherReports);
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task WrR_WithNoRoomMetar_AnswersNotAdapted()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "WR R SFO"), ScopeResponseKind.Error, "NOT ADAPTED", "WR R SFO");
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task Ar_TogglesTheStationInTheAltimeterList()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "AR OAK"), ScopeResponseKind.Accept, "ACCEPT", "AR OAK", "ALTIMETER REQ");
            Assert.Equal(["KOAK"], scope.EramAltimeters);

            await RunListEntryAsync(scope, "AR OAK");

            Assert.Empty(scope.EramAltimeters);
        }
    }

    // YAAT-4058: QD, CRC's altitude limit entry (InputManager.ProcessQD), answered on the Scope with nothing sent: three digits,
    // B, three digits with the low below the high sets both blocks; any other station-shaped argument is an AR.

    [AvaloniaFact]
    public async Task Qd_WithLimits_SetsBothBlocks_AndAnswersModifiedAltLimits()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "QD 100B230"), ScopeResponseKind.Accept, "ACCEPT", "QD 100B230", "MODIFIED ALT LIMITS");
            Assert.Equal(new EramAltitudeLimits(100, 230), scope.EramTargetAltitudeLimits);
            Assert.Equal(new EramAltitudeLimits(100, 230), scope.EramLdbAltitudeLimits);
            Assert.Empty(sent);
        }
    }

    [AvaloniaTheory]
    [InlineData("QD", "MESSAGE TOO SHORT")]
    [InlineData("QD 100B230 200B300", "MESSAGE TOO LONG")]
    [InlineData("QD 230B230", "INVALID ALTITUDE LIMITS")]
    [InlineData("QD 230B100", "INVALID ALTITUDE LIMITS")]
    [InlineData("QD 10B230", "10B230 FORMAT")]
    public async Task Qd_Refusals_LeaveTheLimits_AndSendNothing(string entry, string answer)
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, entry), ScopeResponseKind.Error, answer, entry);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramTargetAltitudeLimits);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramLdbAltitudeLimits);
            Assert.Empty(scope.EramAltimeters);
            Assert.Empty(sent);
        }
    }

    [AvaloniaTheory]
    [InlineData("QD OAK", "KOAK")]
    [InlineData("QD 1B99", "1B99")]
    public async Task Qd_WithAStation_TogglesTheAltimeterList(string entry, string station)
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, entry), ScopeResponseKind.Accept, "ACCEPT", entry, "ALTIMETER REQ");
            Assert.Equal([station], scope.EramAltimeters);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramTargetAltitudeLimits);
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task QbCodes_UpdateTheBeaconCodeList_AndAnswerBcListUpdate()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "QB 1234 5671"), ScopeResponseKind.Accept, "ACCEPT", "QB 1234 5671", "BC LIST UPDATE");
            Assert.Equal(["1234", "5671"], scope.EramBeaconCodes);

            await RunListEntryAsync(scope, "QB 1234");

            Assert.Equal(["5671"], scope.EramBeaconCodes);
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task Qb_ATenthCode_IsRefusedMessageTooLong_AndTheListKeepsItsNine()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            const string Ten = "QB 0001 0002 0003 0004 0005 0006 0007 0010 0011 0012";
            AssertAnswer(await RunListEntryAsync(scope, Ten), ScopeResponseKind.Error, "MESSAGE TOO LONG", Ten);
            Assert.Empty(scope.EramBeaconCodes);

            await RunListEntryAsync(scope, "QB 0001 0002 0003 0004 0005 0006 0007 0010 0011");
            Assert.Equal(9, scope.EramBeaconCodes.Count);

            Assert.Equal(ScopeResponseKind.Error, (await RunListEntryAsync(scope, "QB 0012")).Kind);
            Assert.Equal("MESSAGE TOO LONG", scope.EntryResponse!.Message);
            Assert.Equal(9, scope.EramBeaconCodes.Count);
        }
    }

    // A code repeated in one QB is toggled once: added when the list lacks it, removed when it holds it.
    [AvaloniaFact]
    public async Task Qb_ARepeatedCode_IsToggledOnce()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(
                await RunListEntryAsync(scope, "QB 1234 1234 5671"),
                ScopeResponseKind.Accept,
                "ACCEPT",
                "QB 1234 1234 5671",
                "BC LIST UPDATE"
            );
            Assert.Equal(["1234", "5671"], scope.EramBeaconCodes);

            await RunListEntryAsync(scope, "QB 1234 1234");

            Assert.Equal(["5671"], scope.EramBeaconCodes);
        }
    }

    [AvaloniaFact]
    public async Task TheEramLists_AreSavedWithThePrefSet_AndEmptyOnesAreLeftOut()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            ScopePrefSet empty = scope.CapturePrefSet(null);
            Assert.Null(empty.EramWeatherReports);
            Assert.Null(empty.EramAltimeters);
            Assert.Null(empty.EramBeaconCodes);

            await RunListEntryAsync(scope, "WR OAK");
            await RunListEntryAsync(scope, "AR SFO");
            await RunListEntryAsync(scope, "QB 1234");
            ScopePrefSet saved = scope.CapturePrefSet(null);

            Assert.Equal(["KOAK"], saved.EramWeatherReports);
            Assert.Equal(["KSFO"], saved.EramAltimeters);
            Assert.Equal(["1234"], saved.EramBeaconCodes);
        }
    }

    // YAAT-4058: the ALT LIM blocks are saved with the pref set as CRC saves them with its display settings, left out at 000B999.
    [AvaloniaFact]
    public async Task TheAltitudeLimits_AreSavedWithThePrefSet_LeftOutAtDefault_AndRestoredOnLoad()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            ScopePrefSet empty = scope.CapturePrefSet(null);
            Assert.Null(empty.EramTargetAltitudeLimits);
            Assert.Null(empty.EramLdbAltitudeLimits);

            scope.EramTargetAltitudeLimits = new EramAltitudeLimits(100, 230);
            scope.EramLdbAltitudeLimits = new EramAltitudeLimits(50, 180);
            ScopePrefSet saved = scope.CapturePrefSet(null);
            Assert.Equal("100B230", saved.EramTargetAltitudeLimits);
            Assert.Equal("050B180", saved.EramLdbAltitudeLimits);

            scope.ApplyPrefSet(empty);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramTargetAltitudeLimits);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramLdbAltitudeLimits);

            // A block the file holds that the menu would refuse keeps the current one.
            scope.ApplyPrefSet(saved with { EramLdbAltitudeLimits = "230B100" });
            Assert.Equal(new EramAltitudeLimits(100, 230), scope.EramTargetAltitudeLimits);
            Assert.Equal(EramAltitudeLimits.Default, scope.EramLdbAltitudeLimits);
        }
    }

    // A pref set's lists are checked on load: stations as WR and AR take them (OAK as KOAK), codes four octal digits, nine at most.
    [AvaloniaFact]
    public async Task APrefSetsEramLists_AreNormalizedAndFilteredOnLoad()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            ScopePrefSet set = scope.CapturePrefSet(null) with
            {
                EramWeatherReports = ["oak", "TOOLONG"],
                EramAltimeters = ["KSFO", "K!X"],
                EramBeaconCodes = ["1234", "1238", "12", "0001", "0002", "0003", "0004", "0005", "0006", "0007", "0010", "0011"],
            };

            scope.ApplyPrefSet(set);

            Assert.Equal(["KOAK"], scope.EramWeatherReports);
            Assert.Equal(["KSFO"], scope.EramAltimeters);
            Assert.Equal(["1234", "0001", "0002", "0003", "0004", "0005", "0006", "0007", "0010"], scope.EramBeaconCodes);
        }
    }

    [AvaloniaFact]
    public async Task Qb_ANonOctalCode_IsRefusedBcnCodeFormat()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            AssertAnswer(await RunListEntryAsync(scope, "QB 1238"), ScopeResponseKind.Error, "BCN CODE FORMAT", "QB 1238");
            Assert.Empty(scope.EramBeaconCodes);
            Assert.Empty(sent);
        }
    }

    [AvaloniaFact]
    public async Task QbWithAFlid_StillGoesToTheServer()
    {
        (_, ScopeViewModel scope, List<ScopeEramEntryDto> sent) = await OpenEramListScopeAsync();
        using (scope)
        {
            await RunListEntryAsync(scope, "QB 1234 UAL238");

            Assert.Single(sent);
            Assert.Empty(scope.EramBeaconCodes);
        }
    }

    [AvaloniaFact]
    public async Task TheWxReportView_ListsEachStationsMetar_NewestFirst_AndMForOneWithout()
    {
        (MainViewModel main, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            main.PopulateMetars([OakMetar]);
            await RunListEntryAsync(scope, "WR OAK");
            await RunListEntryAsync(scope, "WR SFO");

            Assert.Equal(["SFO    -M-", "OAK   1853 29010KT 10SM FEW020 18/12 A3002"], RowsOf(scope, ScopeToolbarButtons.ViewWxReportName));

            main.PopulateMetars([]);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["SFO    -M-", "OAK    -M-"], RowsOf(scope, ScopeToolbarButtons.ViewWxReportName));
        }
    }

    [AvaloniaFact]
    public async Task TheAltimSetView_ListsEachStationsAltimeter_AndMForOneWithout()
    {
        (MainViewModel main, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            await RunListEntryAsync(scope, "AR OAK");
            await RunListEntryAsync(scope, "AR SFO");
            Assert.Equal(["SFO    -M-", "OAK    -M-"], RowsOf(scope, ScopeToolbarButtons.ViewAltimSetName));

            main.PopulateMetars([OakMetar]);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["SFO    -M-", "OAK   1853 002"], RowsOf(scope, ScopeToolbarButtons.ViewAltimSetName));
        }
    }

    [AvaloniaFact]
    public async Task TheCodeView_ListsTheSelectedCodes_EachWithItsPeriod()
    {
        (_, ScopeViewModel scope, _) = await OpenEramListScopeAsync();
        using (scope)
        {
            Assert.Empty(RowsOf(scope, ScopeToolbarButtons.ViewCodeName));

            await RunListEntryAsync(scope, "QB 1234 0123");

            Assert.Equal(["1234.", "0123."], RowsOf(scope, ScopeToolbarButtons.ViewCodeName));
        }
    }
}
