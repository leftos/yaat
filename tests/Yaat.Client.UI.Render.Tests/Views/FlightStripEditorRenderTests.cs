using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Render.Tests.Views;

/// <summary>
/// The Flight Strip Editor drawn with real pixels over the committed Oakland scenario and ZOA configuration, as the owner's
/// chosen mock lanes draw it: the timeline with locked rows from other presets, and the Full strip tab of an aircraft with
/// no flight plan and no DA preset, and at the window's minimum width every action button kept on screen. Each test
/// asserts what the laid-out window shows; with YAAT_SAVE_RENDERS=1 it also saves
/// its PNG under the checkout's .tmp/render-3167 for a look.
/// </summary>
public sealed class FlightStripEditorRenderTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private const string Target = "SWA1822";

    private const string SaveRendersVariable = "YAAT_SAVE_RENDERS";

    // The editor window's default Width.
    private const double DefaultWidth = 980;

    // The editor window's MinWidth.
    private const double NarrowWidth = 640;

    // A locked row's meaning and source stay readable at the minimum width.
    private const double MinArgumentsWidth = 160;

    public FlightStripEditorRenderTests()
    {
        TestVnasData.EnsureInitialized();
        TestVnasData.EnsureAircraftDataInitialized();
    }

    [AvaloniaFact]
    public void LockedRows_ReadTheirKindConditionAndSource_AndKeepShowAndTheLinkOnScreen()
    {
        (string Id, string Command, int Time)[] presets =
        [
            ("P-OWNED-AN", "AN 10 RV", 0),
            ("P-WAIT", "WAIT 5 AN 10 X", 42),
            ("P-SUNOL", "AT SUNOL AN 11 Y", 42),
            ("P-OTHER", "HSD OTHER1", 60),
            ("P-OWNED-MOVE", "STRIP OAK/Local 1/1", 90),
        ];

        Render(
            Edit(Scenario(), presets, keepPlan: true),
            "0:46",
            "locked-rows.png",
            window =>
            {
                List<string?> texts = Texts(window);
                Assert.Contains(texts, t => (t is not null) && t.StartsWith("Locked \u00b7 ", StringComparison.Ordinal));
                Assert.Contains("after WAIT 5", texts);
                Assert.Contains("not this strip (OTHER1)", texts);
                Assert.Contains("\u2190 WAIT 5 AN 10 X", texts);
                Control list = window.FindControl<ItemsControl>("StepList")!;
                List<Button> shows = [.. list.GetVisualDescendants().OfType<Button>().Where(b => (b.Content as string) == "Show")];
                List<Button> links =
                [
                    .. list.GetVisualDescendants().OfType<Button>().Where(b => (b.Name == "EditPresetLink") && b.IsEffectivelyVisible),
                ];
                Assert.Equal(5, shows.Count);
                Assert.Equal(3, links.Count);
                Assert.All(shows.Concat(links), b => AssertOnScreen(window, b));
            },
            DefaultWidth
        );
    }

    [AvaloniaFact]
    public void NoFlightPlanAndNoDaPreset_DrawsTheDashedBoxAndNoStrip()
    {
        Render(
            Edit(Scenario(), [], keepPlan: false),
            "0:00",
            "no-strip.png",
            window =>
            {
                Assert.True(window.FindControl<Grid>("NoStripBox")!.IsEffectivelyVisible);
                TextBlock text = window.FindControl<TextBlock>("NoStripText")!;
                Assert.True(text.IsEffectivelyVisible);
                Assert.Equal("No flight plan and no DA, FP or VP preset: YAAT prints no strip for this aircraft", text.Text);
                Assert.False(window.FindControl<Border>("StripHost")!.IsEffectivelyVisible);
            },
            DefaultWidth
        );
    }

    [AvaloniaFact]
    public void AtTheMinimumWidth_TheTimelineMoveRowAndChecks_KeepEveryButtonOnScreen_AndTheArgumentsTrimLeftOfShow()
    {
        (string Id, string Command, int Time)[] presets =
        [
            ("P-OWNED-AN", "AN 10 RV", 0),
            ("P-WAIT", "WAIT 5 AN 10 X", 42),
            ("P-SUNOL", "AT SUNOL AN 11 Y", 42),
            ("P-OTHER", "HSD OTHER1", 60),
            ("P-OWNED-MOVE", "STRIP OAK/Local 1/1", 90),
            ("P-DEL", "STRIPD STRIP_OTHER1", 120),
        ];

        Render(
            Edit(Scenario(), presets, keepPlan: true),
            "0:46",
            "narrow-full-strip.png",
            window =>
            {
                Assert.True(window.FindControl<Button>("AddDeleteButton")!.IsEffectivelyVisible);
                AssertEveryButtonInsideTheWidth(window);
                Control checks = window.FindControl<ItemsControl>("CheckList")!;
                AssertChecksFitTheWidth(window);
                List<Border> rows =
                [
                    .. window.FindControl<ItemsControl>("StepList")!.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("step")),
                ];
                Assert.Equal(6, rows.Count);
                Assert.All(rows, row => AssertArgumentsLeftOfShow(window, row));
                Assert.All(rows, row => AssertKindAndTimeFit(row));
                List<Border> locked = [.. rows.Where(row => row.Classes.Contains("locked"))];
                Assert.Equal(4, locked.Count);
                List<string> widths = [.. locked.Select(row => ArgumentsOf(row).Bounds.Width.ToString(CultureInfo.InvariantCulture))];
                Assert.True(
                    locked.All(row => ArgumentsOf(row).Bounds.Width >= MinArgumentsWidth),
                    $"Locked rows' arguments measure {string.Join(", ", widths)} wide, under the {MinArgumentsWidth} a locked row needs to read."
                );
            },
            NarrowWidth
        );
    }

    [AvaloniaFact]
    public void AtTheMinimumWidth_TheHalfStripTab_KeepsEveryButtonOnScreen()
    {
        Render(
            Edit(Scenario(), [("P-HALF", "HSC OAK/Local 1/1 RWY 30", 0), ("P-HALF-2", "HSC OAK/Local 1/1 IFR", 60)], keepPlan: true),
            "0:10",
            "narrow-half-strip.png",
            window =>
            {
                ((FlightStripEditorViewModel)window.DataContext!).SelectedTabIndex = 1;
                Settle();
                Assert.True(window.FindControl<Button>("DeleteHalfButton")!.IsEffectivelyVisible);
                AssertEveryButtonInsideTheWidth(window);

                // The second HSC's finding is long enough to wrap at this width.
                Assert.Contains(StripChecks.SecondHalfStripText, Texts(window));
                AssertChecksFitTheWidth(window);
            },
            NarrowWidth
        );
    }

    // Every visible text in the window: each TextBlock's text and each run of one that holds runs.
    private static List<string?> Texts(Window window) =>
        [
            .. window
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible)
                .SelectMany(t => (t.Inlines is { Count: > 0 } inlines) ? inlines.OfType<Run>().Select(r => r.Text) : [t.Text]),
        ];

    private static void AssertEveryButtonInsideTheWidth(Window window)
    {
        List<Button> buttons = [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];
        Assert.NotEmpty(buttons);
        Assert.All(buttons, b => AssertInsideTheWidth(window, b));
    }

    // A row's arguments end left of its Show button, so a long one trims instead of drawing over it.
    private static void AssertArgumentsLeftOfShow(Window window, Border row)
    {
        TextBlock arguments = ArgumentsOf(row);
        Button show = row.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as string) == "Show");
        AssertTextFits(arguments);
        double right = WindowBounds(window, arguments).Right;
        double showLeft = WindowBounds(window, show).Left;
        Assert.True(right <= showLeft, $"The arguments end at {right}, past Show at {showLeft}");
    }

    private static TextBlock ArgumentsOf(Border row) => row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "StepArgumentsText");

    // A row's kind and a locked row's time fit their columns: a longer one trims rather than drawing over the next column.
    private static void AssertKindAndTimeFit(Border row)
    {
        List<TextBlock> texts =
        [
            .. row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && (t.Name is "StepKindText" or "LockedTimeText")),
        ];
        string widths = string.Join(", ", texts.Select(t => $"{t.Text} {t.TextLayout.WidthIncludingTrailingWhitespace} wide in {t.Bounds.Width}"));
        Assert.True(
            texts.TrueForAll(t => t.TextLayout.WidthIncludingTrailingWhitespace <= t.Bounds.Width),
            $"A row's kind and time must fit: {widths}"
        );
    }

    // A control that lies across the window's client width; the window scrolls only up and down.
    private static void AssertInsideTheWidth(Window window, Control control)
    {
        Rect bounds = WindowBounds(window, control);
        Assert.True(
            (bounds.Left >= 0) && (bounds.Right <= window.ClientSize.Width),
            $"{control.Name ?? (control as Button)?.Content ?? (control as TextBlock)?.Text} at {bounds} is outside {window.ClientSize.Width} wide"
        );
    }

    // Each Checks text lies across the window's width and its laid-out text within its own box, so a long one wraps.
    private static void AssertChecksFitTheWidth(Window window)
    {
        Control checks = window.FindControl<ItemsControl>("CheckList")!;
        List<TextBlock> texts = [.. checks.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)];
        Assert.NotEmpty(texts);
        Assert.All(
            texts,
            t =>
            {
                AssertInsideTheWidth(window, t);
                AssertTextFits(t);
            }
        );
    }

    // A text block's laid-out text is no wider than its box: it trims or wraps rather than drawing past it.
    private static void AssertTextFits(TextBlock text)
    {
        double width = text.TextLayout.WidthIncludingTrailingWhitespace;
        Assert.True(width <= text.Bounds.Width, $"{text.Name ?? text.Text} lays out {width} wide in a {text.Bounds.Width} box");
    }

    private static Rect WindowBounds(Window window, Control control)
    {
        Point origin = control.TranslatePoint(default, window) ?? throw new InvalidOperationException("The control is not in the window.");
        return new Rect(origin, control.Bounds.Size);
    }

    private static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    // A control whose bounds lie inside the window's client area.
    private static void AssertOnScreen(Window window, Control control)
    {
        Rect bounds = WindowBounds(window, control);
        Assert.True(
            new Rect(window.ClientSize).Contains(bounds),
            $"{control.Name ?? (control as Button)?.Content} at {bounds} is outside {window.ClientSize}"
        );
    }

    private static string Scenario() => File.ReadAllText(Path.Combine(TestData(), "issue153-s2-oak-5-2-scenario.json"));

    private static string TestData() => Path.Combine(ModuleInit.FindRepoRoot(), "tests", "Yaat.Sim.Tests", "TestData");

    private static ArtccConfigRoot? Config() =>
        JsonSerializer.Deserialize<ArtccConfigRoot>(File.ReadAllText(Path.Combine(TestData(), "artcc-zoa-snapshot.json")), WebJson);

    // Shows the editor over the scenario at the view time, lays it out, asserts on it and, when asked, saves its PNG.
    private static void Render(string json, string viewTime, string png, Action<FlightStripEditorWindow> check, double width)
    {
        var session = ScenarioEditSession.OverText("", "render", json);
        List<ScenarioAircraft> aircraft = session.Document.Scenario.Aircraft;
        int index = aircraft.FindIndex(a => a.AircraftId == Target);
        ArtccConfigRoot? config = Config();
        using var viewModel = new FlightStripEditorViewModel(
            new FlightStripEditorContext
            {
                Session = session,
                Apply = (_, _) => false,
                Selected = () => (index, aircraft[index]),
                Config = () => config,
                NewId = () => "render",
                EditPreset = _ => { },
            }
        );
        Assert.True(viewModel.CommitViewTime(viewTime));
        var window = FlightStripEditorWindow.Create(viewModel, new UserPreferences());
        window.Width = width;
        window.Height = 760;
        window.Show();
        try
        {
            Settle();

            // Sized again once shown: the geometry helper's post-open pass can put back the size it restored.
            (window.Width, window.Height) = (width, 760);
            Settle();
            Assert.Equal(width, window.ClientSize.Width);
            check(window);
            Save(window, png);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Save(Window window, string png)
    {
        if (Environment.GetEnvironmentVariable(SaveRendersVariable) != "1")
        {
            return;
        }

        string dir = Path.Combine(ModuleInit.FindRepoRoot(), ".tmp", "render-3167");
        Directory.CreateDirectory(dir);
        var size = new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        string path = Path.Combine(dir, png);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
        Assert.True(File.Exists(path));
    }

    // The scenario with the target aircraft's presets replaced, and its flight plan removed unless kept.
    private static string Edit(string json, (string Id, string Command, int Time)[] presets, bool keepPlan)
    {
        JsonNode root = JsonNode.Parse(json)!;
        JsonObject target = root["aircraft"]!.AsArray().Single(a => (string?)a?["aircraftId"] == Target)!.AsObject();
        target["presetCommands"] = new JsonArray([
            .. presets.Select(p =>
                (JsonNode)
                    new JsonObject
                    {
                        ["id"] = p.Id,
                        ["command"] = p.Command,
                        ["timeOffset"] = p.Time,
                    }
            ),
        ]);
        if (!keepPlan)
        {
            target.Remove("flightplan");
        }

        return root.ToJsonString();
    }
}
