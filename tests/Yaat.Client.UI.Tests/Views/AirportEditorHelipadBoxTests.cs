using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.Views.Authoring;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's helipad checkbox under real clicks: it shows the merged state of every sidecar of the airport,
/// while a click changes only the target sidecar's listing.
/// </summary>
public sealed class AirportEditorHelipadBoxTests : IDisposable
{
    private const string Unlisted = """
        {
          "airportId": "KOAK"
        }

        """;

    private const string ListsOne = """
        {
          "airportId": "KOAK",
          "helipads": ["1"]
        }

        """;

    // Owns the checkout and the preference that the editor's helpers write, and puts them back.
    private readonly AirportEditorGateAreaTests _editor = new();

    public void Dispose() => _editor.Dispose();

    [AvaloniaFact]
    public async Task ClickingAStandOnlyAnotherSidecarLists_LeavesItChecked_AndWritesNothing()
    {
        (AirportEditorWindow window, _) = await _editor.OpenAsync(AirportEditorGateAreaTests.OakPath, ("oak.json", Unlisted), ("a.json", ListsOne));
        try
        {
            AirportEditorGateAreaTests.Select(window, "1");
            CheckBox box = Box(window);
            Assert.True(box.IsChecked);

            Click(window, box);

            Assert.True(box.IsChecked);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClickingAStandBothSidecarsListTwice_TakesTheUnlistBack()
    {
        (AirportEditorWindow window, _) = await _editor.OpenAsync(AirportEditorGateAreaTests.OakPath, ("oak.json", ListsOne), ("a.json", ListsOne));
        try
        {
            AirportEditorGateAreaTests.Select(window, "1");
            CheckBox box = Box(window);

            Click(window, box);

            Assert.True(box.IsChecked);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            Click(window, box);

            Assert.True(box.IsChecked);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClickingAStandNobodyListsTwice_FlagsItAndTakesItBack()
    {
        (AirportEditorWindow window, _) = await _editor.OpenAsync(AirportEditorGateAreaTests.OakPath, ("oak.json", Unlisted));
        try
        {
            AirportEditorGateAreaTests.Select(window, "1");
            CheckBox box = Box(window);

            Click(window, box);

            Assert.True(box.IsChecked);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            Click(window, box);

            Assert.False(box.IsChecked);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SelectingAnotherParking_AfterAClick_ShowsItsOwnState()
    {
        (AirportEditorWindow window, _) = await _editor.OpenAsync(AirportEditorGateAreaTests.OakPath, ("oak.json", Unlisted));
        try
        {
            AirportEditorGateAreaTests.Select(window, "1");
            CheckBox box = Box(window);
            Click(window, box);

            AirportEditorGateAreaTests.Select(window, "4");
            Assert.False(box.IsChecked);

            AirportEditorGateAreaTests.Select(window, "1");
            Assert.True(box.IsChecked);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Presses and releases the left button on the middle of a control, as a user's click does.</summary>
    /// <param name="window">The window the control is in.</param>
    /// <param name="control">The control to click.</param>
    internal static void Click(AirportEditorWindow window, Control control)
    {
        control.BringIntoView();
        MainWindowHost.Pump();
        Point at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        MainWindowHost.Pump();
        window.MouseDown(at, MouseButton.Left);
        MainWindowHost.Pump();
        window.MouseUp(at, MouseButton.Left);
        MainWindowHost.Pump();
    }

    private static CheckBox Box(AirportEditorWindow window) => window.FindControl<CheckBox>("HelipadSidecarBox")!;
}
