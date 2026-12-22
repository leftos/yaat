using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Toolbar;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// ERAM's Check List view (<c>.view check pos|emerg</c>): one view showing the position relief or the emergency check list the
/// facility data carries, its items in order padded to the longest, under the title POS CHECK or EMERG CHECK. A left or middle
/// press on an item toggles its highlight, which survives closing and reopening the same list but not a switch of list or a
/// reload of the lists. It opens floating at CRC's (20,110) top-left; a pref set keeps its place but never reopens it.
/// </summary>
public class ScopeCheckListViewTests
{
    private const string Usage =
        "Usage: .view <ssa|ca|rpoq|crr> <on|off|dock> | .view <ssa|ca|rpoq|crr> tear <tl|tr|bl|br> <dx> <dy>"
        + " | .view check <pos|emerg|on|off|dock>";

    [AvaloniaFact]
    public async Task CheckPos_ShowsThePositionReliefList_PaddedToTheLongest_FloatingAtCrcsPlace()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);

            main.RunViewCommand(".view check pos");

            CheckListViewModel check = CheckView(scope);
            Assert.Equal(".view check pos", main.StatusText);
            Assert.Equal("POS CHECK", check.Title);
            Assert.Equal(["SIA DATA    ", "EQUIP STATUS", "WX          "], check.Rows.Select(r => r.Text));
            Assert.All(check.Rows, r => Assert.False(r.IsSelected));
            Assert.True(check.HasRows);
            Assert.Equal(new ScopePlacement(ScopeCorner.TopLeft, 20, 110), check.Place);
            Assert.Contains(check, scope.FloatingViews);

            main.RunViewCommand(".VIEW CHECK EMERG");

            Assert.Equal(".view check emerg", main.StatusText);
            Assert.Equal("EMERG CHECK", check.Title);
            Assert.Equal(["A/C ID/TYPE", "POSITION   "], check.Rows.Select(r => r.Text));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task OnAndOff_ReopenTheLastList_AndClose()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);

            main.RunViewCommand(".view check on");
            Assert.Equal(EramCheckList.Pos, scope.CheckList);
            Assert.Equal("POS CHECK", CheckView(scope).Title);

            main.RunViewCommand(".view check emerg");
            main.RunViewCommand(".view check off");
            Assert.False(scope.IsViewOpen(ScopeToolbarButtons.ViewCheckName));
            Assert.Equal(".view check off", main.StatusText);

            main.RunViewCommand(".view check on");
            Assert.Equal("EMERG CHECK", CheckView(scope).Title);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task ARowPress_LeftHighlights_AndMiddleUnhighlights()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        var window = new Window { Width = 400, Height = 300 };
        try
        {
            LoadLists(main);
            main.RunViewCommand(".view check pos");
            CheckListViewModel check = CheckView(scope);
            window.Content = new ScopeViewCard { DataContext = check };
            window.ShowAndRunLayout();

            PressRow(window, check.Rows[1], MouseButton.Left);
            Assert.Equal([false, true, false], check.Rows.Select(r => r.IsSelected));

            PressRow(window, check.Rows[1], MouseButton.Middle);
            Assert.All(check.Rows, r => Assert.False(r.IsSelected));
        }
        finally
        {
            window.Close();
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task TheHighlight_IsKeptOverCloseAndReopen_AndClearedOnASwitchOfList()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);
            main.RunViewCommand(".view check pos");
            CheckListViewModel check = CheckView(scope);
            check.Rows[0].Toggle();

            main.RunViewCommand(".view check off");
            main.RunViewCommand(".view check pos");
            Assert.Equal([true, false, false], CheckView(scope).Rows.Select(r => r.IsSelected));

            main.RunViewCommand(".view check emerg");
            main.RunViewCommand(".view check pos");
            Assert.All(CheckView(scope).Rows, r => Assert.False(r.IsSelected));
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task TheHighlight_IsClearedWhenTheListsReload_AndAClearEmptiesTheView()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);
            main.RunViewCommand(".view check pos");
            CheckListViewModel check = CheckView(scope);
            check.Rows[2].Toggle();

            LoadLists(main);

            Assert.Equal(["SIA DATA    ", "EQUIP STATUS", "WX          "], check.Rows.Select(r => r.Text));
            Assert.All(check.Rows, r => Assert.False(r.IsSelected));

            main.ScopeMaps.Clear();

            Assert.Empty(check.Rows);
            Assert.False(check.HasRows);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task WithNoFacilityData_TheViewOpens_WithOnlyItsHeader()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            main.RunViewCommand(".view check emerg");

            CheckListViewModel check = CheckView(scope);
            Assert.Equal("EMERG CHECK", check.Title);
            Assert.Empty(check.Rows);
            Assert.False(check.HasRows);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task TheCardsCloseButton_ClosesTheView()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);
            main.RunViewCommand(".view check pos");

            CheckView(scope).CloseCommand.Execute(null);

            Assert.False(scope.IsViewOpen(ScopeToolbarButtons.ViewCheckName));
            Assert.Equal(".view check off", main.StatusText);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task APrefSet_KeepsTheViewsPlace_ButNeverReopensIt()
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            LoadLists(main);
            main.RunViewCommand(".view check tear tr 5 6");
            ScopePrefSet set = scope.CapturePrefSet("A");

            Assert.DoesNotContain(ScopeToolbarButtons.ViewCheckName, set.OpenViews);

            main.RunViewCommand(".view check tear bl 1 2");
            main.RunViewCommand(".view check off");
            scope.ApplyPrefSet(set with { OpenViews = [.. set.OpenViews, ScopeToolbarButtons.ViewCheckName] });

            Assert.False(scope.IsViewOpen(ScopeToolbarButtons.ViewCheckName));

            main.RunViewCommand(".view check on");
            Assert.Equal(new ScopePlacement(ScopeCorner.TopRight, 5, 6), CheckView(scope).Place);
        }
        finally
        {
            scope.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(".view ca pos")]
    [InlineData(".view check maybe")]
    [InlineData(".view check pos now")]
    public async Task AListWordOffTheCheckView_OrAnUnknownWord_GivesTheUsage_AndChangesNothing(string command)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        try
        {
            IReadOnlyList<string> before = [.. scope.OpenViews];

            main.RunViewCommand(command);

            Assert.Equal(Usage, main.StatusText);
            Assert.Equal(before, scope.OpenViews);
            Assert.Equal(EramCheckList.Pos, scope.CheckList);
        }
        finally
        {
            scope.Dispose();
        }
    }

    /// <summary>The open Check List view, docked or floating.</summary>
    private static CheckListViewModel CheckView(ScopeViewModel scope) =>
        scope.DockViews.Concat(scope.FloatingViews).OfType<CheckListViewModel>().Single();

    /// <summary>Loads ZOA-like facility data carrying a three-item position relief list and a two-item emergency list.</summary>
    private static void LoadLists(MainViewModel main) =>
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto("ZOA", "NCT", [new StarsAreaDto("A", "Area A", 37.62, -122.38, 60, [])], [], []) with
            {
                EramPositionReliefChecklist = ["SIA DATA", "EQUIP STATUS", "WX"],
                EramEmergencyChecklist = ["A/C ID/TYPE", "POSITION"],
            },
            null,
            null
        );

    /// <summary>Presses and releases the centre of <paramref name="row"/>'s text in the card with <paramref name="button"/>.</summary>
    private static void PressRow(Window window, CheckListRow row, MouseButton button)
    {
        window.UpdateLayout();
        TextBlock text = window.GetVisualDescendants().OfType<TextBlock>().Single(t => ReferenceEquals(t.DataContext, row));
        Point? centre = text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), window);
        Assert.NotNull(centre);
        window.MouseDown(centre.Value, button);
        window.MouseUp(centre.Value, button);
        Dispatcher.UIThread.RunJobs();
    }
}
