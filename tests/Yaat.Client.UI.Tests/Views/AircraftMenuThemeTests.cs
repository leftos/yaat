using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.Views;

// The aircraft menu's look (mockup "A"): a shaded, full-contrast header block, the uppercase accent section titles
// "Quick commands" and "Commands", and the app's theme even when it opens from the dark-pinned scope or ground view.
public class AircraftMenuThemeTests
{
    private const string QuickCommandsTitle = "QUICK COMMANDS";
    private const string CommandsTitle = "COMMANDS";

    [AvaloniaFact]
    public void Header_IsFullContrast_NotDisabled()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var main = new MainViewModel(new FakeFilePickerService());
        AircraftModel ac = Fixture("ifr-enroute");
        main.Aircraft.Add(ac);
        ContextMenu menu = MenuHostHarness.BuildScopeMenu(main, ac, null);
        Window window = OpenOnWindow(menu);
        try
        {
            MenuItem header = Assert.IsType<MenuItem>(menu.Items[0]);
            TextBlock title = Assert.IsType<TextBlock>(header.Header);
            Assert.Contains("menu-header-title", title.Classes);
            Assert.Equal("AAL202 · B738", title.Text);
            Assert.Equal(FontWeight.Bold, title.FontWeight);
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.Text)), ColorOf(title.Foreground));
            Assert.All(title.GetSelfAndVisualAncestors().TakeWhile(v => v != menu), v => Assert.Equal(1, v.Opacity));
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.SurfaceRaised)), ColorOf(LayoutRoot(header).Background));
            // Flush with the menu's top edge: no band of the menu's surface above the shaded block.
            Point top = header.TranslatePoint(default, menu) ?? throw new InvalidOperationException("The header is not under the menu.");
            Assert.InRange(top.Y, menu.BorderThickness.Top - 0.5, menu.BorderThickness.Top + 0.5);

            // The state line under the title is part of the block: shaded, in the subtle color, and the block ends with a
            // divider rule.
            MenuItem state = Assert.IsType<MenuItem>(menu.Items[1], exactMatch: false);
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.SurfaceRaised)), ColorOf(LayoutRoot(state).Background));
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.TextSubtle)), ColorOf(HeaderPresenter(state).Foreground));
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.Divider)), ColorOf(LayoutRoot(state).BorderBrush));
            Assert.Equal(1, LayoutRoot(state).BorderThickness.Bottom);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Titles_MarkQuickCommandsAndCommands()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());

        ContextMenu menu = Build(Fixture("ifr-enroute"));

        List<string> root = RootTexts(menu);
        int quick = root.IndexOf(QuickCommandsTitle);
        int commands = root.IndexOf(CommandsTitle);
        int all = root.IndexOf(AircraftMenuBuilder.AllCommandsHeader);
        Assert.True((quick > 0) && (quick < commands) && (commands < all), string.Join(" | ", root));
        Assert.True(QuickCommandStrip.IsStrip(Assert.IsType<MenuItem>(menu.Items[quick + 1])), "the strip follows Quick commands");
        Assert.Equal(MenuCatalog.Get(MenuIds.AircraftCommand).Label, root[commands + 1]);
        MenuItem label = Assert.IsType<MenuItem>(menu.Items[quick]);
        Assert.Contains("menu-section", Assert.IsType<TextBlock>(label.Header).Classes);
    }

    [AvaloniaFact]
    public void IconsOff_CategoryLabelsUnderQuickCommands_AreSubsections()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        AircraftModel ac = Fixture("ifr-enroute");
        var host = new RecordingMenuHost("") { Session = new RecordingMenuHost("").Session with { ShowQuickCommandIcons = false } };

        ContextMenu menu = AircraftMenuBuilder.Build(ac, new MenuClick(ac.Callsign, null, null, []), host, _ => []);

        int quick = RootTexts(menu).IndexOf(QuickCommandsTitle);
        TextBlock category = Assert.IsType<TextBlock>(Assert.IsType<MenuItem>(menu.Items[quick + 1]).Header);
        Assert.Equal(MenuCategories.Label(MenuCategory.Vectors).ToUpperInvariant(), category.Text);
        Assert.Contains(SharedMenuGroups.SubsectionClass, category.Classes);
        Assert.DoesNotContain(SharedMenuGroups.SectionClass, category.Classes);
        TextBlock quickTitle = Assert.IsType<TextBlock>(Assert.IsType<MenuItem>(menu.Items[quick]).Header);
        Assert.Contains(SharedMenuGroups.SectionClass, quickTitle.Classes);
    }

    [AvaloniaFact]
    public void ForClickedLabel_IsASubsection_ForSelectedIsASection()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        MenuFixture fixture = MenuGoldenFixtures.For(MenuView.Scope).Single(f => f.Name == "relative-selection");

        ContextMenu menu = AircraftMenuBuilder.Build(
            fixture.Aircraft,
            new MenuClick(fixture.Aircraft.Callsign, fixture.Selected, null, []),
            new RecordingMenuHost(""),
            _ => []
        );

        List<string> root = RootTexts(menu);
        TextBlock selected = TitleText(menu, root.IndexOf($"FOR {fixture.Selected!.Callsign} (SELECTED)"));
        TextBlock clicked = TitleText(menu, root.IndexOf($"FOR {fixture.Aircraft.Callsign}"));
        Assert.Contains(SharedMenuGroups.SectionClass, selected.Classes);
        Assert.Contains(SharedMenuGroups.SubsectionClass, clicked.Classes);
    }

    [AvaloniaFact]
    public void StateLine_ShowingAStripLabel_IsFullContrast_AtRestSubtle()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        ContextMenu menu = Build(Fixture("ifr-enroute"));
        Window window = OpenOnWindow(menu);
        try
        {
            QuickCommandLabelLine line = QuickCommandLabelLine.In(menu) ?? throw new InvalidOperationException("No state line.");
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.TextSubtle)), ColorOf(HeaderPresenter(line).Foreground));

            line.ShowLabel("Fly heading", "FH");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(QuickCommandLabelLine.ActiveClass, line.Classes);
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.Text)), ColorOf(HeaderPresenter(line).Foreground));

            line.ShowRest();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(QuickCommandLabelLine.ActiveClass, line.Classes);
            Assert.Equal(ColorOf(Resource(menu, ThemeKeys.TextSubtle)), ColorOf(HeaderPresenter(line).Foreground));
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void QuickCommandsTitle_AbsentWithoutQuickCommands()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        AircraftModel ac = Fixture("taxiing");
        ac.Situation = AircraftSituation.Unknown;

        List<string> root = RootTexts(Build(ac));

        Assert.DoesNotContain(QuickCommandsTitle, root);
        Assert.Contains(CommandsTitle, root);
    }

    [AvaloniaFact]
    public void SectionLabels_AreUppercase()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        MenuFixture fixture = MenuGoldenFixtures.For(MenuView.Scope).Single(f => f.Name == "relative-selection");

        ContextMenu menu = AircraftMenuBuilder.Build(
            fixture.Aircraft,
            new MenuClick(fixture.Aircraft.Callsign, fixture.Selected, null, []),
            new RecordingMenuHost(""),
            _ => []
        );

        Assert.Contains($"FOR {fixture.Selected!.Callsign} (SELECTED)", RootTexts(menu));
        Assert.Contains($"FOR {fixture.Aircraft.Callsign}", RootTexts(menu));
    }

    [AvaloniaTheory]
    [InlineData("delayed-spawn")]
    [InlineData("delayed-spawn-held")]
    [InlineData("live-traffic-surface")]
    public void DelayedSpawnMenu_HasNoNewTitles(string name)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());

        List<string> root = RootTexts(Build(Fixture(name)));

        Assert.DoesNotContain(QuickCommandsTitle, root);
        Assert.DoesNotContain(CommandsTitle, root);
    }

    [AvaloniaFact]
    public void ScopeMenu_FollowsLightApp()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var main = new MainViewModel(new FakeFilePickerService());
        AircraftModel ac = Fixture("ifr-enroute");
        main.Aircraft.Add(ac);
        ScopeViewModel scope = main.PrimaryScope;
        var view = new ScopeView { DataContext = scope };
        var window = new Window { DataContext = main, Content = view };
        ContextMenu? menu = null;
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            scope.SelectedAircraft = ac;
            menu = view.BuildAircraftMenu(scope, ac, null, ac.Callsign);
            menu.Open(view);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, view.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, menu.ActualThemeVariant);
            Assert.Equal(Color.Parse("#FFFFFF"), ColorOf(menu.Background));

            App.ApplyTheme(AppThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, menu.ActualThemeVariant);
            Assert.Equal(Color.Parse("#252629"), ColorOf(menu.Background));
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            menu?.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void GroundMenu_FollowsLightApp()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        AircraftModel ac = MenuGoldenFixtures.For(MenuView.Ground).Single(f => f.Name == "taxiing").Aircraft;
        main.Aircraft.Add(ac);
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window { DataContext = main, Content = view };
        ContextMenu? menu = null;
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            main.Ground.SelectedAircraft = ac;
            menu = view.BuildAircraftContextMenu(main.Ground, ac, null, ac.Callsign);
            menu.Open(view);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, view.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, menu.ActualThemeVariant);
            Assert.Equal(Color.Parse("#FFFFFF"), ColorOf(menu.Background));
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            menu?.Close();
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(8)]
    [InlineData(24)]
    public void TypeRamp_AtExtremes_KeepsOrderAndFloor(int size)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        Window? window = null;
        ContextMenu? menu = null;
        try
        {
            App.ApplyInterfaceFontSize(size);
            menu = Build(Fixture("ifr-enroute"));
            window = OpenOnWindow(menu);

            List<TextBlock> blocks = [.. menu.GetVisualDescendants().OfType<TextBlock>()];
            Assert.NotEmpty(blocks);
            Assert.All(blocks, block => Assert.True(block.FontSize >= 8, $"'{block.Text}' draws at {block.FontSize}"));

            double header = TitleFontSize(menu, "menu-header-title");
            double section = TitleFontSize(menu, "menu-section");
            double body = Assert.IsType<MenuItem>(menu.Items[^1], exactMatch: false).FontSize;
            Assert.True((header >= body) && (body >= section), $"header {header}, body {body}, section {section}");
            Assert.Equal(Math.Max(8, size - 1), section);
            Assert.Equal(size + 2, header);
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
            menu?.Close();
            window?.Close();
        }
    }

    [AvaloniaFact]
    public void RingLabels_StayAtTheFloor_AtSize8()
    {
        Window? window = null;
        try
        {
            App.ApplyInterfaceFontSize(8);
            var panel = new StackPanel { Children = { new AdvisoryClockDial(), new AdvisoryOctantDial() } };
            window = new Window { Content = panel };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            List<Button> buttons = [.. panel.GetVisualDescendants().OfType<Button>()];
            Assert.NotEmpty(buttons);
            Assert.All(buttons, b => Assert.True(b.FontSize >= 8, $"ring button '{b.Content}' is {b.FontSize}"));
            List<TextBlock> labels = [.. buttons.SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>())];
            Assert.NotEmpty(labels);
            Assert.All(labels, t => Assert.True(t.FontSize >= 8, $"ring label '{t.Text}' draws at {t.FontSize}"));
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
            window?.Close();
        }
    }

    [AvaloniaFact]
    public void CategoryLabels_DoNotClip_AtSize24()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        Window? window = null;
        ContextMenu? menu = null;
        try
        {
            App.ApplyInterfaceFontSize(24);
            AircraftModel ac = Fixture("ifr-enroute");
            menu = Build(ac);
            window = OpenOnWindow(menu);

            List<DockPanel> lines = [.. menu.GetVisualDescendants().OfType<DockPanel>().Where(d => d.Children.OfType<TextBlock>().Any())];
            Assert.NotEmpty(lines);
            foreach (DockPanel line in lines)
            {
                TextBlock text = line.Children.OfType<TextBlock>().First();
                // The label is centred, so its own bounds are clamped to the line; measure its natural height instead.
                var natural = new TextBlock
                {
                    Text = text.Text,
                    FontSize = text.FontSize,
                    FontWeight = text.FontWeight,
                    LetterSpacing = text.LetterSpacing,
                };
                natural.Measure(Size.Infinity);
                Assert.True(
                    line.Bounds.Height >= natural.DesiredSize.Height - 0.5,
                    $"'{text.Text}' needs {natural.DesiredSize.Height} but its line is {line.Bounds.Height}"
                );
                Assert.True(text.FontSize >= 8);
            }
        }
        finally
        {
            App.ApplyInterfaceFontSize(12);
            menu?.Close();
            window?.Close();
        }
    }

    private static double TitleFontSize(ContextMenu menu, string cssClass) =>
        menu.GetVisualDescendants().OfType<TextBlock>().First(block => block.Classes.Contains(cssClass)).FontSize;

    /// <summary>The Scope golden fixture of that name.</summary>
    private static AircraftModel Fixture(string name) => MenuGoldenFixtures.For(MenuView.Scope).Single(f => f.Name == name).Aircraft;

    private static ContextMenu Build(AircraftModel ac)
    {
        var host = new RecordingMenuHost("");
        return AircraftMenuBuilder.Build(ac, new MenuClick(ac.Callsign, null, null, []), host, _ => []);
    }

    /// <summary>Each root item's text: a string header, or the text of a <see cref="TextBlock"/> header; separators as <c>---</c>.</summary>
    private static List<string> RootTexts(ContextMenu menu) =>
        [
            .. menu.Items.Select(item =>
                item switch
                {
                    Separator => "---",
                    MenuItem { Header: string text } => text,
                    MenuItem { Header: TextBlock block } => block.Text ?? "",
                    _ => "",
                }
            ),
        ];

    private static TextBlock TitleText(ContextMenu menu, int index) => Assert.IsType<TextBlock>(Assert.IsType<MenuItem>(menu.Items[index]).Header);

    private static Window OpenOnWindow(ContextMenu menu)
    {
        var anchor = new Border();
        var window = new Window
        {
            Width = 600,
            Height = 800,
            Content = anchor,
        };
        window.Show();
        menu.Open(anchor);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static IBrush Resource(StyledElement scope, string key) =>
        Assert.IsType<IBrush>(scope.TryFindResource(key, scope.ActualThemeVariant, out object? value) ? value : null, exactMatch: false);

    private static Color? ColorOf(IBrush? brush) => (brush as ISolidColorBrush)?.Color;

    private static Border LayoutRoot(MenuItem item) => item.GetVisualDescendants().OfType<Border>().First(border => border.Name == "PART_LayoutRoot");

    private static Avalonia.Controls.Presenters.ContentPresenter HeaderPresenter(MenuItem item) =>
        item.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(p => p.Name == "PART_HeaderPresenter");
}
