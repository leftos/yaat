using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Speech;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's Gate area section on the committed KOAK and KSFO maps with real sidecars: the selected stand's
/// area with its name, airlines, Max ADG and stands; New area, rename, airline chips, the size picker and its estimate;
/// stand edits and their refusals; other files' areas read-only; Write sidecar writing marks and areas in one save; the
/// close guard for unwritten area edits; and the app's loaded sidecars never seeing a pending edit.
/// </summary>
public sealed class AirportEditorGateAreaTests : IDisposable
{
    private const string OakFile = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/oak.json";

    private const string OakAreas = """
        {
          "airportId": "KOAK",
          "parkingAreas": [
            { "area": "Terminal 1", "stands": ["20", "21", "22"], "maxAdg": "III", "airlines": ["SWA"] },
            { "area": "Terminal 2", "stands": ["4", "6", "8"] },
            { "area": "Solo", "stands": ["25"] },
            { "area": "Remote", "stands": ["30", "99X"] }
          ]
        }

        """;

    internal static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    private static readonly string SfoPath = Path.Combine(AppContext.BaseDirectory, "TestData", "sfo.geojson");

    private readonly string _checkout = Path.Combine(Path.GetTempPath(), "yaat-gate-checkout-" + Guid.NewGuid().ToString("N"));

    // The preferences file is shared by the test process: the checkout these tests set is put back.
    private readonly string? _savedCheckout = new UserPreferences().SidecarCheckoutFolder;

    private readonly string _otherCheckout = Path.Combine(Path.GetTempPath(), "yaat-gate-checkout-" + Guid.NewGuid().ToString("N"));

    private string Airports => Path.Combine(_checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports");

    private string OakSidecar => Path.Combine(Airports, "oak.json");

    public void Dispose()
    {
        new UserPreferences().SetSidecarCheckoutFolder(_savedCheckout);
        foreach (string checkout in new[] { _checkout, _otherCheckout })
        {
            if (Directory.Exists(checkout))
            {
                Directory.Delete(checkout, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task SelectingAStandInAnArea_ShowsItsSection()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            Assert.Same(panel, window.FindControl<ContentControl>("GateAreaHost")!.Content);
            Assert.Null(panel.NoAreaText);
            Assert.Equal("Terminal 1", panel.AreaName);
            Assert.True(panel.IsAreaEditable);
            Assert.Equal(["SWA"], panel.Airlines);
            Assert.Null(panel.AnyAirlineText);
            Assert.Equal("III", panel.AdgOptions[panel.AdgIndex]);
            Assert.Equal(["20", "21", "22"], panel.StandChips.Select(c => c.Name).Order(StringComparer.Ordinal));
            Assert.True(panel.ContainsStand);
            Assert.Equal("Remove 21 from area", panel.RemoveStandText);
            Assert.Contains("Terminal 2", panel.Choices);

            window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "taxiway", "TE");
            Assert.Null(window.ViewModel.GateAreaPanel);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStandInNoArea_ShowsTheNoAreaLine_AndNewAreaCreatesArea1HoldingIt()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "1");
            Assert.Equal("1 is in no gate area", panel.NoAreaText);
            Assert.False(panel.HasShownArea);

            panel.NewAreaCommand.Execute(null);

            Assert.Equal("Area 1", panel.AreaName);
            Assert.True(panel.ContainsStand);
            Assert.Null(panel.NoAreaText);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Null(edit.Area);
            Assert.Equal("Area 1", edit.State.Name);
            Assert.Equal(["1"], edit.State.Stands);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChoosingAnAreaForAStandInNone_AddsItToThatArea()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "1");

            panel.ShownIndex = panel.Choices.ToList().IndexOf("Terminal 2");
            Assert.False(panel.ContainsStand);
            Assert.Equal("Add 1 to area", panel.AddStandText);
            panel.AddStandCommand.Execute(null);

            Assert.True(panel.ContainsStand);
            Assert.Equal(["4", "6", "8", "1"], Assert.Single(window.ViewModel.PendingAreaEdits).State.Stands);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Rename_RenamesTheShownAreaInPlace()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            panel.AreaName = "Gates 20s";
            panel.RenameCommand.Execute(null);

            Assert.Null(panel.NameError);
            Assert.Equal("Gates 20s", panel.AreaName);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal("Gates 20s", edit.State.Name);
            Assert.Equal("Gates 20s", Select(window, "21").AreaName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RenameToAnExistingName_IsRefused_AndTheNameReverts()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            panel.AreaName = "terminal 2";
            panel.RenameCommand.Execute(null);

            Assert.Equal($"An area named 'Terminal 2' already exists in {OakFile}.", panel.NameError);
            Assert.Equal("Terminal 1", panel.AreaName);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AddingAirlines_AcceptsValid_RefusesIata_WarnsUnknown_AndIgnoresADuplicate()
    {
        Assert.False(AirlineDirectory.Contains("QXZ"));
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "4");
            Assert.Equal(GateAreaRules.AnyAirline, panel.AnyAirlineText);
            Assert.Equal(GateAreaRules.RegionalHint, AirportEditorGateAreaPanel.RegionalHint);

            panel.AirlineText = "ASA";
            panel.AddAirlineCommand.Execute(null);
            Assert.Equal(["ASA"], panel.Airlines);
            Assert.Null(panel.AirlineError);
            Assert.Contains(GateAreaRules.ExclusiveInfo, panel.AirlineNotes, StringComparison.Ordinal);
            Assert.Equal("", panel.AirlineText);

            panel.AirlineText = "UA";
            panel.AddAirlineCommand.Execute(null);
            Assert.Equal(GateAreaRules.IataRefusal("UA"), panel.AirlineError);
            Assert.Equal(["ASA"], panel.Airlines);

            panel.AirlineText = "qxz";
            panel.AddAirlineCommand.Execute(null);
            Assert.Null(panel.AirlineError);
            Assert.Equal(GateAreaRules.UnknownCodeWarning("QXZ"), panel.AirlineNotes);
            Assert.Equal(["ASA", "QXZ"], panel.Airlines);

            panel.AirlineText = "asa";
            panel.AddAirlineCommand.Execute(null);
            Assert.Null(panel.AirlineError);
            Assert.Equal(["ASA", "QXZ"], Assert.Single(window.ViewModel.PendingAreaEdits).State.Airlines);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheAirlineSuggestions_FilterByTheTypedPrefix_AndPickingOneAddsIt()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "4");

            panel.AirlineText = "AS";
            string pick = Assert.Single(panel.AirlineSuggestions, s => s.StartsWith("ASA", StringComparison.Ordinal));
            Assert.All(
                panel.AirlineSuggestions,
                s =>
                    Assert.True(
                        s.StartsWith("AS", StringComparison.OrdinalIgnoreCase)
                            || s.Split("  ")[^1].StartsWith("AS", StringComparison.OrdinalIgnoreCase),
                        s
                    )
            );
            panel.PickSuggestionCommand.Execute(pick);

            Assert.Equal(["ASA"], panel.Airlines);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RemovingAnAirlineChip_LeavesTheAreaUntagged()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            panel.RemoveAirlineCommand.Execute("SWA");

            Assert.Empty(panel.Airlines);
            Assert.Equal(GateAreaRules.AnyAirline, panel.AnyAirlineText);
            Assert.Empty(Assert.Single(window.ViewModel.PendingAreaEdits).State.Airlines);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MaxAdg_SetThenBackToEstimate_LeavesNoEdit()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "4");
            Assert.Equal(GateAreaRules.EstimateOption, panel.AdgOptions[panel.AdgIndex]);
            Assert.Equal(GateAreaRules.SizeLabel, AirportEditorGateAreaPanel.SizeLabel);

            panel.AdgIndex = panel.AdgOptions.ToList().IndexOf("VI");
            Assert.Equal(AirplaneDesignGroup.VI, Assert.Single(window.ViewModel.PendingAreaEdits).State.MaxAdg);
            Assert.Contains(GateAreaRules.ViInfo, panel.SizeNotesText, StringComparison.Ordinal);

            panel.AdgIndex = 0;
            Assert.Empty(window.ViewModel.PendingAreaEdits);
            Assert.Null(panel.SizeNotesText);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheEstimateLine_NamesTheTightestStandsGroup()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            AirportGroundLayout layout = Layout(window.ViewModel);
            StandEstimate tightest = GateAreaFit
                .ForArea(layout, new ParkingAreaState("Terminal 1", ["20", "21", "22"], [], null).ToAlias())
                .Tightest!;
            Assert.Equal($"Estimate from stand spacing: about ADG {tightest.About} (tightest: {tightest.Name})", panel.EstimateText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RemoveFromArea_TakesTheStandOut()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");

            panel.RemoveStandCommand.Execute(null);

            Assert.Null(panel.StandError);
            Assert.False(panel.ContainsStand);
            Assert.Equal("Terminal 1", panel.AreaName);
            Assert.Equal(["20", "22"], Assert.Single(window.ViewModel.PendingAreaEdits).State.Stands);
            Assert.Equal("21 is in no gate area", Select(window, "21").NoAreaText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RemovingTheLastStand_DeletesTheArea()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "25");

            panel.RemoveStandCommand.Execute(null);

            Assert.Equal("Area 'Solo' removed: it had no stands left.", window.ViewModel.StatusText);
            Assert.Equal("25 is in no gate area", panel.NoAreaText);
            Assert.DoesNotContain("Solo", panel.Choices);
            Assert.Empty(Assert.Single(window.ViewModel.PendingAreaEdits).State.Stands);

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());
            AirportSidecar written = Assert.Single(AirportSidecarLoader.LoadFiles([OakSidecar]).Airports);
            Assert.DoesNotContain(written.ParkingAreas, a => a.Area == "SOLO");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APatternCoveredStand_IsReadOnly_AndANumberAreasStandsToo()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorGateAreaPanel signature = Select(window, "SIG1");
            Assert.Equal("Signature", signature.AreaName);
            Assert.True(Assert.Single(signature.StandChips, c => c.Name == "SIG1").IsReadOnly);

            signature.RemoveStandCommand.Execute(null);

            Assert.Equal(GateAreaRules.PatternRefusal("SIG1", "SIG*"), signature.StandError);
            Assert.True(signature.ContainsStand);
            Assert.Empty(window.ViewModel.PendingAreaEdits);

            AirportEditorGateAreaPanel plot = Select(window, "9-3");
            Assert.Equal("Plot {n}", plot.AreaName);
            Assert.True(plot.StandsReadOnly);
            plot.RemoveStandCommand.Execute(null);
            Assert.Equal(GateAreaRules.NumberAreaRefusal("Plot {n}"), plot.StandError);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnOtherFilesArea_IsListedReadOnly()
    {
        const string Earlier = """
            {
              "airportId": "KOAK",
              "parkingAreas": [ { "area": "Cargo", "stands": ["S9", "S8"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("a.json", Earlier), ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "S9");

            string label = GateAreaRules.OtherFileLabel("Cargo", "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json");
            Assert.Equal(label, panel.ShownLabel);
            Assert.Equal(label, panel.Choices[0]);
            Assert.False(panel.IsAreaEditable);
            Assert.False(panel.CanAddStand);
            Assert.False(panel.CanRemoveStand);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OtherFileArea_ShowsNoEditControls()
    {
        const string Earlier = """
            {
              "airportId": "KOAK",
              "parkingAreas": [ { "area": "Cargo", "stands": ["S9", "S8"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("a.json", Earlier), ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "S9");

            Assert.False(panel.IsAreaEditable);
            Assert.NotEmpty(panel.StandChips);
            Assert.All(panel.StandChips, c => Assert.False(c.CanRemove, c.Name));
            Assert.Equal(GateAreaRules.EstimateOption, panel.MaxAdgText);
            Assert.False(panel.CanNewArea);
            Assert.False(panel.CanAddStand);
            Assert.False(panel.CanRemoveStand);

            panel.NewAreaCommand.Execute(null);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RenameOntoAnUnwrittenOldName_IsRefused()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel first = Select(window, "21");
            first.AreaName = "Gates 20s";
            first.RenameCommand.Execute(null);

            AirportEditorGateAreaPanel second = Select(window, "4");
            second.AreaName = "Terminal 1";
            second.RenameCommand.Execute(null);

            Assert.Equal($"An area named 'Terminal 1' already exists in {OakFile}.", second.NameError);
            Assert.Equal("Terminal 2", second.AreaName);
            Assert.Equal("Terminal 1", Assert.Single(window.ViewModel.PendingAreaEdits).Area);

            AirportEditorGateAreaPanel back = Select(window, "21");
            back.AreaName = "Terminal 1";
            back.RenameCommand.Execute(null);
            Assert.Null(back.NameError);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewArea_SkipsAnUnwrittenOldName()
    {
        const string Areas = """
            {
              "airportId": "KOAK",
              "parkingAreas": [ { "area": "Area 1", "stands": ["25"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", Areas));
        try
        {
            AirportEditorGateAreaPanel renamed = Select(window, "25");
            renamed.AreaName = "Solo";
            renamed.RenameCommand.Execute(null);
            Assert.Null(renamed.NameError);

            AirportEditorGateAreaPanel panel = Select(window, "1");
            panel.NewAreaCommand.Execute(null);

            Assert.Equal("Area 2", panel.AreaName);
            Assert.Equal(["1"], Assert.Single(window.ViewModel.PendingAreaEdits, e => e.State.Name == "Area 2").State.Stands);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CarriedNewArea_NamedLikeAnAreaOfTheNewFile_IsRenamedNotWrittenOver()
    {
        const string Other = """
            {
              "airportId": "KOAK",
              "parkingAreas": [ { "area": "Area 1", "stands": ["4"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            Select(window, "1").NewAreaCommand.Execute(null);
            string other = Checkout(_otherCheckout, ("oak.json", Other));
            window.ViewModel.SidecarCheckoutFolder = () => other;

            AirportEditorGateAreaPanel panel = Select(window, "1");

            Assert.Equal($"Area 'Area 1' was renamed to 'Area 2': {OakFile} already has an area with that name.", window.ViewModel.StatusText);
            Assert.Equal("Area 2", panel.AreaName);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Null(edit.Area);
            Assert.Equal("Area 2", edit.State.Name);
            Assert.Equal(["1"], edit.State.Stands);
            Assert.Equal("Area 1", Select(window, "4").AreaName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CarriedRename_NamedLikeAnAreaOfTheNewFile_IsRenamedNotWrittenOver()
    {
        const string Other = """
            {
              "airportId": "KOAK",
              "parkingAreas": [
                { "area": "Terminal 1", "stands": ["20"] },
                { "area": "North", "stands": ["4"] }
              ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel renamed = Select(window, "21");
            renamed.AreaName = "North";
            renamed.RenameCommand.Execute(null);
            Assert.Null(renamed.NameError);

            string other = Checkout(_otherCheckout, ("oak.json", Other));
            window.ViewModel.SidecarCheckoutFolder = () => other;

            AirportEditorGateAreaPanel panel = Select(window, "21");

            Assert.Equal($"Area 'North' was renamed to 'Area 1': {OakFile} already has an area with that name.", window.ViewModel.StatusText);
            Assert.Equal("Area 1", panel.AreaName);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal("Area 1", edit.State.Name);
            Assert.Equal("North", Select(window, "4").AreaName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CarriedRename_ToAFreeName_KeepsIt()
    {
        const string Other = """
            {
              "airportId": "KOAK",
              "parkingAreas": [ { "area": "Terminal 1", "stands": ["20"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel renamed = Select(window, "21");
            renamed.AreaName = "North";
            renamed.RenameCommand.Execute(null);
            Assert.Null(renamed.NameError);

            string other = Checkout(_otherCheckout, ("oak.json", Other));
            window.ViewModel.SidecarCheckoutFolder = () => other;

            AirportEditorGateAreaPanel panel = Select(window, "21");

            Assert.Equal("North", panel.AreaName);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal("North", edit.State.Name);
            Assert.DoesNotContain("was renamed to", window.ViewModel.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CarriedStandEdit_KeepingTheName_IsNotRenamed()
    {
        const string Other = """
            {
              "airportId": "KOAK",
              "parkingAreas": [
                { "area": "Terminal 1", "stands": ["20"] },
                { "area": "North", "stands": ["4"] }
              ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "21");
            CtrlClick(window, canvas, StandPoint(window, canvas, "21"));

            string other = Checkout(_otherCheckout, ("oak.json", Other));
            window.ViewModel.SidecarCheckoutFolder = () => other;

            AirportEditorGateAreaPanel panel = Select(window, "20");

            Assert.Equal("Terminal 1", panel.AreaName);
            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal("Terminal 1", edit.State.Name);
            Assert.Equal(["20", "22"], edit.State.Stands);
            Assert.Equal("North", Select(window, "4").AreaName);
            Assert.DoesNotContain("was renamed to", window.ViewModel.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CarriedDelete_IsNotRenamed_AndSetsNoRenameStatus()
    {
        const string Other = """
            {
              "airportId": "KOAK",
              "parkingAreas": [
                { "area": "Terminal 1", "stands": ["20"] },
                { "area": "North", "stands": ["4"] }
              ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            AirportEditorGateAreaPanel panel = Select(window, "22");
            panel.AreaName = "North";
            panel.RenameCommand.Execute(null);
            Assert.Null(panel.NameError);

            CtrlClick(window, canvas, StandPoint(window, canvas, "20"));
            CtrlClick(window, canvas, StandPoint(window, canvas, "21"));
            CtrlClick(window, canvas, StandPoint(window, canvas, "22"));

            string other = Checkout(_otherCheckout, ("oak.json", Other));
            window.ViewModel.SidecarCheckoutFolder = () => other;

            Select(window, "20");

            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal("North", edit.State.Name);
            Assert.Empty(edit.State.Stands);
            Assert.DoesNotContain("was renamed to", window.ViewModel.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewArea_ForAStandInAnArea_MovesTheStand()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");
            Assert.True(panel.CanNewArea);

            panel.NewAreaCommand.Execute(null);

            Assert.Equal("Area 1", panel.AreaName);
            Assert.True(panel.ContainsStand);
            IReadOnlyList<ParkingAreaEdit> edits = window.ViewModel.PendingAreaEdits;
            Assert.Equal(["20", "22"], Assert.Single(edits, e => e.Area == "Terminal 1").State.Stands);
            Assert.Equal(["21"], Assert.Single(edits, e => (e.Area is null) && (e.State.Name == "Area 1")).State.Stands);
            Assert.Equal("Area 1", Select(window, "21").AreaName);

            AirportEditorGateAreaPanel solo = Select(window, "25");
            solo.NewAreaCommand.Execute(null);

            Assert.Equal("Area 'Solo' removed: it had no stands left.", window.ViewModel.StatusText);
            Assert.Equal("Area 2", solo.AreaName);
            Assert.DoesNotContain("Solo", solo.Choices);
            Assert.Empty(Assert.Single(window.ViewModel.PendingAreaEdits, e => e.Area == "Solo").State.Stands);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NewArea_ForAPatternCoveredStand_IsNotOffered()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorGateAreaPanel signature = Select(window, "SIG1");
            Assert.False(signature.CanNewArea);
            signature.NewAreaCommand.Execute(null);
            Assert.Empty(window.ViewModel.PendingAreaEdits);

            Assert.False(Select(window, "9-3").CanNewArea);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheNameBox_RenamesOnLeaving_AndEscRestoresTheName()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            Select(window, "21");
            TextBox box = GateBox(window, "GateAreaNameBox");
            box.Focus();
            MainWindowHost.Pump();

            box.Text = "Gates 20s";
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            MainWindowHost.Pump();
            Assert.Equal("Terminal 1", box.Text);
            Assert.Empty(window.ViewModel.PendingAreaEdits);

            box.Text = "Gates 20s";
            GateBox(window, "GateAirlineBox").Focus();
            MainWindowHost.Pump();

            Assert.Equal("Gates 20s", Assert.Single(window.ViewModel.PendingAreaEdits).State.Name);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStandUnderNonGateParking_IsRefused_WithNoEditControls()
    {
        const string NonGate = "{\n  \"airportId\": \"KOAK\",\n  \"nonGateParking\": [\"1\"]\n}\n";
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", NonGate));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "1");

            Assert.Equal(GateAreaRules.NonGateRefusal("1"), panel.Refusal);
            Assert.False(panel.CanEdit);
            Assert.Null(panel.NoAreaText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStandTheLayoutLacks_ShowsAsNotInThisLayout()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateStandChip chip = Assert.Single(Select(window, "30").StandChips, c => c.Name == "99X");

            Assert.Equal(GateAreaRules.NotInLayout, chip.Note);
            Assert.False(chip.IsReadOnly);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_WritesMarksAndAreasInOneSave_AndTheLoaderReadsTheAreasBack()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            Assert.Null(window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea));
            Select(window, "1").NewAreaCommand.Execute(null);

            window.ViewModel.WriteSidecarCommand.Execute(null);

            Assert.StartsWith($"Wrote {OakFile}.", window.ViewModel.StatusText, StringComparison.Ordinal);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
            AirportSidecar written = Assert.Single(AirportSidecarLoader.LoadFiles([OakSidecar]).Airports);
            Assert.Equal(["TE"], written.MovementAreaTaxiways);
            ParkingAreaAlias area = Assert.Single(written.ParkingAreas, a => a.Area == "AREA1");
            Assert.Equal(["1"], area.Stands);
            Assert.Equal(5, written.ParkingAreas.Count);
            Assert.Equal("Area 1", Select(window, "1").AreaName);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_IsEnabledByAnAreaOnlyEdit_AndNotAfterTheWrite()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorViewModel vm = window.ViewModel;
            AirportEditorGateAreaPanel panel = Select(window, "21");
            Assert.False(vm.WriteSidecarCommand.CanExecute(null));
            int raised = 0;
            vm.WriteSidecarCommand.CanExecuteChanged += (_, _) => raised++;

            panel.RemoveAirlineCommand.Execute("SWA");

            Assert.True(raised > 0);
            Assert.Empty(vm.PendingMarks);
            Assert.True(vm.WriteSidecarCommand.CanExecute(null));

            vm.WriteSidecarCommand.Execute(null);

            Assert.False(vm.WriteSidecarCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_WritesARename()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "21");
            panel.AreaName = "Gates 20s";
            panel.RenameCommand.Execute(null);

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());

            AirportSidecar written = Assert.Single(AirportSidecarLoader.LoadFiles([OakSidecar]).Airports);
            Assert.Equal(["20", "21", "22"], Assert.Single(written.ParkingAreas, a => a.Area == "GATES20S").Stands);
            Assert.DoesNotContain(written.ParkingAreas, a => a.Area == "TERMINAL1");
            Assert.Equal(4, written.ParkingAreas.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_WithDiscard_DropsTheAreaEdits()
    {
        (AirportEditorWindow window, GatePrompts prompts) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            Select(window, "21").RemoveAirlineCommand.Execute("SWA");
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;

            window.Close();
            MainWindowHost.Pump();

            Assert.True(closed);
            Assert.Single(prompts.SidecarQuestions);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
            Assert.Equal(["SWA"], window.ViewModel.GateAreaPanel!.Airlines);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_AfterAnAreaEdit_Asks_AndAfterAWriteDoesNot()
    {
        (AirportEditorWindow window, GatePrompts prompts) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            Select(window, "21").RemoveAirlineCommand.Execute("SWA");
            prompts.SidecarChoice = UnsavedSidecarChoice.Cancel;

            window.Close();
            MainWindowHost.Pump();
            Assert.False(closed);
            Assert.Single(prompts.SidecarQuestions);

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());
            window.Close();
            MainWindowHost.Pump();

            Assert.True(closed);
            Assert.Single(prompts.SidecarQuestions);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PendingAreaEdits_NeverChangeTheLoadedSidecarCatalog()
    {
        AirportSidecarCatalog catalog = NavigationDatabase.Instance.AirportSidecars;
        List<string> before = [.. catalog.GetParkingAreas("OAK").Select(a => a.Area)];
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "1");
            panel.NewAreaCommand.Execute(null);
            panel.AirlineText = "ASA";
            panel.AddAirlineCommand.Execute(null);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            Assert.Same(catalog, NavigationDatabase.Instance.AirportSidecars);
            Assert.Equal(before, catalog.GetParkingAreas("OAK").Select(a => a.Area));
            Assert.DoesNotContain(catalog.GetParkingAreas("OAK"), a => a.Area == "AREA1");
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void TheUnwrittenSidecarQuestion_NoKind_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AirportEditorPromptText.UnsavedSidecar("KOAK", UnwrittenSidecarKinds.None));

    [Theory]
    [InlineData(UnwrittenSidecarKinds.MovementMarks | UnwrittenSidecarKinds.GateAreas, "movement-area marks and gate areas")]
    [InlineData(UnwrittenSidecarKinds.GateAreas, "gate areas")]
    [InlineData(UnwrittenSidecarKinds.GateAreas | UnwrittenSidecarKinds.Helipads, "gate areas and helipad flags")]
    [InlineData(UnwrittenSidecarKinds.MovementMarks | UnwrittenSidecarKinds.CornerFillets, "movement-area marks and corner fillet overrides")]
    public void TheUnwrittenSidecarQuestion_NamesTheUnwrittenKinds(UnwrittenSidecarKinds kinds, string listed) =>
        Assert.Equal(
            $"Sidecar changes not written: the {listed} for KOAK are kept only in this editor.",
            AirportEditorPromptText.UnsavedSidecar("KOAK", kinds)
        );

    [AvaloniaFact]
    public async Task TheHelipadBox_ShowsForAParkingOnly_AndCheckingItIsUnwritten()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            CheckBox box = window.FindControl<CheckBox>("HelipadSidecarBox")!;
            window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "taxiway", "TE");
            MainWindowHost.Pump();
            Assert.False(box.IsVisible);

            Select(window, "1");
            Assert.True(box.IsVisible);
            Assert.False(box.IsChecked);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);

            AirportEditorHelipadBoxTests.Click(window, box);

            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAStandOfNoArea_AddsItToTheAreaShown()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            AirportEditorGateAreaPanel panel = Select(window, "21");
            Assert.Equal("Terminal 1", panel.ShownLabel);

            CtrlClick(window, canvas, StandPoint(window, canvas, "1"));

            ParkingAreaEdit edit = Assert.Single(window.ViewModel.PendingAreaEdits);
            Assert.Equal("Terminal 1", edit.Area);
            Assert.Equal(["20", "21", "22", "1"], edit.State.Stands);
            Assert.Equal(FeatureIndex(window, "parking", "21"), window.ViewModel.SelectedFeatureIndex);
            Assert.Contains(panel.StandChips, c => c.Name == "1");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAStandOfTheAreaShown_TakesItOut()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            AirportEditorGateAreaPanel panel = Select(window, "21");

            CtrlClick(window, canvas, StandPoint(window, canvas, "21"));

            Assert.Equal(["20", "22"], Assert.Single(window.ViewModel.PendingAreaEdits).State.Stands);
            Assert.False(panel.ContainsStand);
            Assert.Null(panel.StandError);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAPatternCoveredStand_IsRefusedOnTheStatusLine()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "SIG1");
            string covered = ParkingNames(window).First(n => (n.StartsWith("SIG", StringComparison.Ordinal)) && (n != "SIG1"));

            CtrlClick(window, canvas, StandPoint(window, canvas, covered));

            Assert.Equal(GateAreaRules.PatternRefusal(covered, "SIG*"), window.ViewModel.StatusText);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_WithNoAreaShown_SelectsAsAPlainClick()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            AirportEditorGateAreaPanel panel = Select(window, "1");
            Assert.False(panel.HasShownArea);

            CtrlClick(window, canvas, StandPoint(window, canvas, "4"));

            Assert.Equal(FeatureIndex(window, "parking", "4"), window.ViewModel.SelectedFeatureIndex);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnATaxiway_SelectsAsAPlainClick()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "21");
            (Point at, int taxiway) = ATaxiwayVertex(window, canvas);

            CtrlClick(window, canvas, at);

            Assert.Equal(taxiway, window.ViewModel.SelectedFeatureIndex);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAStandOfAnotherFilesArea_SetsTheStatusLine()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("a.json", OtherFileAreas), ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "S9");

            CtrlClick(window, canvas, StandPoint(window, canvas, "S8"));

            Assert.Equal(AirportEditorGateAreaText.OtherFileArea("Cargo", OtherFile), window.ViewModel.StatusText);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStandInAnArea_DrawsInTheAreasColour_AsALargerDot_AndAStandInNoAreaKeepsTodaysColour()
    {
        (AirportEditorWindow withAreas, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        (AirportEditorWindow withoutAreas, _) = await OpenAsync(OakPath, ("oak.json", NoAreas));
        try
        {
            AirportEditorCanvas tintedCanvas = Fitted(withAreas);
            AirportEditorCanvas plainCanvas = Fitted(withoutAreas);
            Assert.Equal(tintedCanvas.Viewport.Zoom, plainCanvas.Viewport.Zoom);
            Point inArea = StandPoint(withAreas, tintedCanvas, "20");
            Point inNoArea = StandPoint(withAreas, tintedCanvas, "1");

            using SKBitmap tinted = tintedCanvas.RenderForTesting();
            using SKBitmap plain = plainCanvas.RenderForTesting();

            int sized = CountNear(tinted, AirportEditorRenderer.AreaColours[0], Box(inArea));
            int today = CountNear(plain, AirportEditorRenderer.ParkingDotColour, Box(inArea));
            Assert.True(sized > today, $"a stand in an area covers {sized} px, a stand in no area {today}");
            Assert.True(CountNear(tinted, AirportEditorRenderer.ParkingDotColour, Box(inNoArea)) > 0);
            Assert.Equal(0, CountNear(tinted, AirportEditorRenderer.AreaColours[0], Box(inNoArea)));
        }
        finally
        {
            withAreas.Close();
            withoutAreas.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheSeventhAreasColour_CyclesBackToTheFirst()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", SevenAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            using SKBitmap frame = canvas.RenderForTesting();
            int left = (int)(frame.Width - AirportEditorRenderer.HudInset - AirportEditorRenderer.LegendWidth);

            Assert.True(CountNear(frame, AirportEditorRenderer.AreaColours[0], Swatch(left, 0)) > 3);
            Assert.True(CountNear(frame, AirportEditorRenderer.AreaColours[5], Swatch(left, 5)) > 3);
            Assert.True(CountNear(frame, AirportEditorRenderer.AreaColours[0], Swatch(left, 6)) > 3);
            Assert.Equal(0, CountNear(frame, AirportEditorRenderer.AreaColours[1], Swatch(left, 6)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheAreaLegend_ListsTheWrittenFilesAreasFirst_ThenTheOtherFiles()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("a.json", OtherFileAreas), ("oak.json", OakAreas));
        try
        {
            IReadOnlyList<AirportEditorAreaLegendRow> legend = window.ViewModel.AreaLegend;

            Assert.Equal(
                ["Terminal 1", "Terminal 2", "Solo", "Remote", GateAreaRules.OtherFileLabel("Cargo", OtherFile)],
                legend.Select(r => r.Label)
            );
            Assert.Equal([0, 1, 2, 3, 4], legend.Select(r => r.ColourIndex!.Value));
            Assert.Equal(0, window.ViewModel.AreaStands["20"]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheAreaLegend_ShowsTenRows_AndThenTheCountOfTheRest()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", TwelveAreas));
        try
        {
            IReadOnlyList<AirportEditorAreaLegendRow> legend = window.ViewModel.AreaLegend;

            Assert.Equal(11, legend.Count);
            Assert.Equal("Area 10", legend[9].Label);
            Assert.Equal("and 2 more", legend[10].Label);
            Assert.Null(legend[10].ColourIndex);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheAreaLegend_IsEmptyWithNoArea()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", NoAreas));
        try
        {
            Assert.Empty(window.ViewModel.AreaLegend);
            Assert.Empty(window.ViewModel.AreaStands);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheTint_FollowsAStandRenamedIntoAPatternAreasStands()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorViewModel vm = window.ViewModel;
            Assert.True(vm.AreaStands.ContainsKey("SIG1"));

            RenameFeature(window, FeatureIndex(window, "parking", "A5"), "SIG20");
            await vm.ValidationLoad;

            Assert.Equal(vm.AreaStands["SIG1"], vm.AreaStands["SIG20"]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheTint_DropsADeletedStand_AndTheUndoBringsItBack()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorViewModel vm = window.ViewModel;
            Assert.True(vm.AreaStands.ContainsKey("SIG3"));

            vm.SelectedFeatureIndex = FeatureIndex(window, "parking", "SIG3");
            MainWindowHost.Pump();
            vm.DeleteSelectedCommand.Execute(null);
            MainWindowHost.Pump();
            await vm.ValidationLoad;

            Assert.False(vm.AreaStands.ContainsKey("SIG3"));

            vm.UndoCommand.Execute(null);
            MainWindowHost.Pump();
            await vm.ValidationLoad;

            Assert.True(vm.AreaStands.ContainsKey("SIG3"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AStandInTwoAreas_TakesTheOtherFilesAreasColour()
    {
        const string ApronAreas = """
            {
              "airportId": "KOAK",
              "parkingAreas": [
                { "area": "Terminal 1", "stands": ["20", "21", "22"] },
                { "area": "Apron", "stands": ["S8"] }
              ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("a.json", OtherFileAreas), ("oak.json", ApronAreas));
        try
        {
            AirportEditorViewModel vm = window.ViewModel;
            string cargo = GateAreaRules.OtherFileLabel("Cargo", OtherFile);

            Assert.Equal(["Terminal 1", "Apron", cargo], vm.AreaLegend.Select(r => r.Label));
            Assert.Equal(2, vm.AreaLegend[2].ColourIndex);
            Assert.Equal(2, vm.AreaStands["S8"]);
            Assert.Equal(0, vm.AreaStands["21"]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_InANumberArea_IsRefusedOnTheStatusLine()
    {
        (AirportEditorWindow window, _) = await OpenAsync(SfoPath, ("sfo.json", ShippedSfo()));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "9-3");
            Assert.Equal("Plot {n}", window.ViewModel.ShownArea);

            CtrlClick(window, canvas, StandPoint(window, canvas, "9-4"));

            Assert.Equal(GateAreaRules.NumberAreaRefusal("Plot {n}"), window.ViewModel.StatusText);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAStandUnderNonGateParking_IsRefusedOnTheStatusLine()
    {
        const string NonGate = """
            {
              "airportId": "KOAK",
              "nonGateParking": ["1"],
              "parkingAreas": [ { "area": "Terminal 1", "stands": ["20", "21", "22"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", NonGate));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "21");

            CtrlClick(window, canvas, StandPoint(window, canvas, "1"));

            Assert.Equal(GateAreaRules.NonGateRefusal("1"), window.ViewModel.StatusText);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnTheShownAreasLastStand_RemovesTheArea_AndTheNextClickSelects()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "25");

            CtrlClick(window, canvas, StandPoint(window, canvas, "25"));

            Assert.Equal("Area 'Solo' removed: it had no stands left.", window.ViewModel.StatusText);
            Assert.Null(window.ViewModel.ShownArea);
            Assert.Empty(Assert.Single(window.ViewModel.PendingAreaEdits, e => e.Area == "Solo").State.Stands);

            CtrlClick(window, canvas, StandPoint(window, canvas, "4"));

            Assert.Equal(FeatureIndex(window, "parking", "4"), window.ViewModel.SelectedFeatureIndex);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_AfterARefusal_ClearsTheEarlierRefusalWhenItSucceeds()
    {
        const string NonGate = """
            {
              "airportId": "KOAK",
              "nonGateParking": ["1"],
              "parkingAreas": [ { "area": "Terminal 1", "stands": ["20", "21", "22"] } ]
            }

            """;
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", NonGate));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            Select(window, "21");

            CtrlClick(window, canvas, StandPoint(window, canvas, "1"));
            Assert.Equal(GateAreaRules.NonGateRefusal("1"), window.ViewModel.StatusText);

            CtrlClick(window, canvas, StandPoint(window, canvas, "5"));

            Assert.Equal("", window.ViewModel.StatusText);
            Assert.Equal(["20", "21", "22", "5"], Assert.Single(window.ViewModel.PendingAreaEdits).State.Stands);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CtrlClick_OnAParkingPointWithNoName_SelectsAsAPlainClick()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorCanvas canvas = Fitted(window);
            int unnamed = FeatureIndex(window, "parking", "4");
            AirportMapDocument document = window.ViewModel.Document!;
            window.ViewModel.Document = MapEdits.SetProperty(document, unnamed, "name", null);
            MainWindowHost.Pump();
            Select(window, "21");

            MapPosition at = window.ViewModel.Document!.Features[unnamed].Coordinates[0];
            (float x, float y) = canvas.Viewport.LatLonToScreen(at.Lat, at.Lon);
            CtrlClick(window, canvas, new Point(Math.Round(x), Math.Round(y)));

            Assert.Equal(unnamed, window.ViewModel.SelectedFeatureIndex);
            Assert.Empty(window.ViewModel.PendingAreaEdits);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheAreaDropDown_ListsTheEntries_AndAPickShowsThatArea()
    {
        (AirportEditorWindow window, _) = await OpenAsync(OakPath, ("oak.json", OakAreas));
        try
        {
            AirportEditorGateAreaPanel panel = Select(window, "1");
            panel.NewAreaCommand.Execute(null);
            MainWindowHost.Pump();
            ComboBox combo = GateCombo(window);

            Assert.Equal(panel.ShownIndex, combo.SelectedIndex);
            Assert.Equal("Area 1", combo.SelectedItem?.ToString());

            combo.SelectedIndex = panel.Choices.ToList().IndexOf("Terminal 2");
            MainWindowHost.Pump();

            Assert.Equal("Terminal 2", panel.ShownLabel);
            Assert.Equal(panel.ShownIndex, combo.SelectedIndex);
            Assert.Equal("Terminal 2", combo.SelectedItem?.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ALegendRowTooWideForItsBox_ShortensThePathFirst_ThenTheText()
    {
        using SKFont font = PlatformHelper.MonospaceFontBold(10);
        var row = new AirportEditorAreaLegendRow(GateAreaRules.OtherFileLabel("Cargo", OtherFile), 4) { File = OtherFile };

        string shortened = AirportEditorRenderer.LegendLabel(row, font, AirportEditorRenderer.LegendLabelWidth);

        Assert.DoesNotContain(OtherFile, shortened, StringComparison.Ordinal);
        Assert.StartsWith("Cargo (in …/", shortened, StringComparison.Ordinal);
        Assert.True(font.MeasureText(shortened) <= AirportEditorRenderer.LegendLabelWidth, shortened);

        var longName = new AirportEditorAreaLegendRow(new string('W', 60), 0);
        string cut = AirportEditorRenderer.LegendLabel(longName, font, AirportEditorRenderer.LegendLabelWidth);

        Assert.EndsWith("…", cut, StringComparison.Ordinal);
        Assert.True(font.MeasureText(cut) <= AirportEditorRenderer.LegendLabelWidth, cut);
    }

    private const string OtherFile = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json";

    private const string NoAreas = """
        {
          "airportId": "KOAK"
        }

        """;

    private const string OtherFileAreas = """
        {
          "airportId": "KOAK",
          "parkingAreas": [ { "area": "Cargo", "stands": ["S9", "S8"] } ]
        }

        """;

    private const string SevenAreas = """
        {
          "airportId": "KOAK",
          "parkingAreas": [
            { "area": "Area 1", "stands": ["X1"] },
            { "area": "Area 2", "stands": ["X2"] },
            { "area": "Area 3", "stands": ["X3"] },
            { "area": "Area 4", "stands": ["X4"] },
            { "area": "Area 5", "stands": ["X5"] },
            { "area": "Area 6", "stands": ["X6"] },
            { "area": "Area 7", "stands": ["X7"] }
          ]
        }

        """;

    private const string TwelveAreas = """
        {
          "airportId": "KOAK",
          "parkingAreas": [
            { "area": "Area 1", "stands": ["X1"] },
            { "area": "Area 2", "stands": ["X2"] },
            { "area": "Area 3", "stands": ["X3"] },
            { "area": "Area 4", "stands": ["X4"] },
            { "area": "Area 5", "stands": ["X5"] },
            { "area": "Area 6", "stands": ["X6"] },
            { "area": "Area 7", "stands": ["X7"] },
            { "area": "Area 8", "stands": ["X8"] },
            { "area": "Area 9", "stands": ["X9"] },
            { "area": "Area 10", "stands": ["X10"] },
            { "area": "Area 11", "stands": ["X11"] },
            { "area": "Area 12", "stands": ["X12"] }
          ]
        }

        """;

    // The canvas, fitted to the map so every feature is on screen at a pixel a click can land on.
    private static AirportEditorCanvas Fitted(AirportEditorWindow window)
    {
        AirportEditorCanvas canvas = window.FindControl<AirportEditorCanvas>("MapCanvas")!;
        canvas.FitToFeatures();
        MainWindowHost.Pump();
        return canvas;
    }

    private static Point StandPoint(AirportEditorWindow window, AirportEditorCanvas canvas, string stand)
    {
        MapPosition at = window.ViewModel.Document!.Features[FeatureIndex(window, "parking", stand)].Coordinates[0];
        (float x, float y) = canvas.Viewport.LatLonToScreen(at.Lat, at.Lon);
        return new Point(Math.Round(x), Math.Round(y));
    }

    // A press and release of the left button with Ctrl held, unmoved, as a Ctrl+click on the map.
    private static void CtrlClick(AirportEditorWindow window, AirportEditorCanvas canvas, Point at)
    {
        Point inWindow = canvas.TranslatePoint(at, window)!.Value;
        window.MouseMove(inWindow);
        MainWindowHost.Pump();
        window.MouseDown(inWindow, MouseButton.Left, RawInputModifiers.Control);
        MainWindowHost.Pump();
        window.MouseUp(inWindow, MouseButton.Left, RawInputModifiers.Control);
        MainWindowHost.Pump();
    }

    // A taxiway vertex whose own pixel hits that taxiway, in canvas coordinates.
    private static (Point At, int Taxiway) ATaxiwayVertex(AirportEditorWindow window, AirportEditorCanvas canvas)
    {
        var scene = AirportEditorScene.Build(window.ViewModel.Document);
        foreach (AirportEditorShape shape in scene.Shapes.Where(s => s.Kind == AirportEditorFeatureKind.Taxiway))
        {
            foreach (MapPosition vertex in shape.Positions)
            {
                (float x, float y) = canvas.Viewport.LatLonToScreen(vertex.Lat, vertex.Lon);
                Point at = new(Math.Round(x), Math.Round(y));
                if (
                    (AirportEditorHitTest.Find(scene, canvas.Viewport, (float)at.X, (float)at.Y, null) is { } hit)
                    && (hit.FeatureIndex == shape.FeatureIndex)
                )
                {
                    return (at, shape.FeatureIndex);
                }
            }
        }

        throw new InvalidOperationException("No taxiway vertex under its own pixel");
    }

    private static IEnumerable<string> ParkingNames(AirportEditorWindow window) =>
        window.ViewModel.Document!.Features.Where(f => f.FeatureType == "parking").Select(AirportEditorScene.NameOf).OfType<string>();

    private static SKRectI Box(Point at) => new((int)at.X - 5, (int)at.Y - 5, (int)at.X + 6, (int)at.Y + 6);

    private static SKRectI Swatch(int left, int row)
    {
        SKPoint centre = AirportEditorRenderer.AreaLegendSwatch(left, row, belowMarks: false);
        return new SKRectI((int)centre.X - 5, (int)centre.Y - 5, (int)centre.X + 6, (int)centre.Y + 6);
    }

    private static int CountNear(SKBitmap bitmap, SKColor colour, SKRectI area)
    {
        int count = 0;
        for (int y = Math.Max(0, area.Top); y < Math.Min(bitmap.Height, area.Bottom); y++)
        {
            for (int x = Math.Max(0, area.Left); x < Math.Min(bitmap.Width, area.Right); x++)
            {
                SKColor pixel = bitmap.GetPixel(x, y);
                if (
                    (Math.Abs(pixel.Red - colour.Red) <= 40)
                    && (Math.Abs(pixel.Green - colour.Green) <= 40)
                    && (Math.Abs(pixel.Blue - colour.Blue) <= 40)
                )
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static string ShippedSfo()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs", "ZOA", "Airports", "sfo.json");
        Assert.True(File.Exists(path), path);
        return File.ReadAllText(path);
    }

    private static AirportGroundLayout Layout(AirportEditorViewModel vm)
    {
        string id = vm.AirportId!;
        AirportSidecarCatalog sidecars = NavigationDatabase.Instance.AirportSidecars;
        var inputs = new LayoutInputs(sidecars.GetStandLeadIns(id), null, sidecars.GetSpotEdges(id), sidecars.GetCornerFillets(id), Helipads: []);
        return GeoJsonParser.Parse(id.ToLowerInvariant(), vm.Document!.Write(), id, inputs);
    }

    private static string Checkout(string root, params (string Name, string Text)[] sidecars)
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(root).FullName, "yaat.slnx"), "<Solution />");
        string airports = Directory.CreateDirectory(Path.Combine(root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports")).FullName;
        foreach ((string name, string text) in sidecars)
        {
            File.WriteAllText(Path.Combine(airports, name), text);
        }

        return root;
    }

    private static TextBox GateBox(AirportEditorWindow window, string name) =>
        window.FindControl<ContentControl>("GateAreaHost")!.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == name);

    private static ComboBox GateCombo(AirportEditorWindow window) =>
        window.FindControl<ContentControl>("GateAreaHost")!.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "GateAreaChoice");

    // Renames a map feature as the property panel does: its name box, Enter to commit.
    private static void RenameFeature(AirportEditorWindow window, int featureIndex, string name)
    {
        window.ViewModel.SelectedFeatureIndex = featureIndex;
        MainWindowHost.Pump();
        TextBox box = window
            .FindControl<ItemsControl>("PropertyRows")!
            .GetVisualDescendants()
            .OfType<TextBox>()
            .Single(b => (!b.IsReadOnly) && (b.DataContext is AirportEditorPropertyRow row) && (row.Name == "name"));
        box.Focus();
        MainWindowHost.Pump();

        box.Text = name;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        MainWindowHost.Pump();
    }

    internal async Task<(AirportEditorWindow Window, GatePrompts Prompts)> OpenAsync(string map, params (string Name, string Text)[] sidecars)
    {
        Checkout(_checkout, sidecars);

        var preferences = new UserPreferences();
        preferences.SetAirportEditorShowImagery(false);
        preferences.SetSidecarCheckoutFolder(_checkout);
        var prompts = new GatePrompts(map);
        var downloader = new AirportLayoutDownloader();
        var window = new AirportEditorWindow(
            preferences,
            p => new AirportEditorViewModel(new AirportMapSourceLoader(downloader), prompts, NoAirportImagery.Instance, null),
            UsgsImageryTileCache.CreateForApp
        );
        window.Closed += (_, _) => downloader.Dispose();
        window.Show();
        MainWindowHost.Pump();
        await window.ViewModel.OpenFileCommand.ExecuteAsync(null);
        MainWindowHost.Pump();
        return (window, prompts);
    }

    internal static AirportEditorGateAreaPanel Select(AirportEditorWindow window, string stand)
    {
        window.ViewModel.SelectedFeatureIndex = null;
        window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "parking", stand);
        MainWindowHost.Pump();
        return window.ViewModel.GateAreaPanel!;
    }

    private static int FeatureIndex(AirportEditorWindow window, string type, string name)
    {
        System.Collections.Immutable.ImmutableList<MapFeature> features = window.ViewModel.Document!.Features;
        for (int i = 0; i < features.Count; i++)
        {
            if ((features[i].FeatureType == type) && (AirportEditorScene.NameOf(features[i]) == name))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"No {type} {name} in the map");
    }

    // Answers the file picker with the map, the map question with Discard, and the sidecar question with SidecarChoice,
    // recording each sidecar question.
    internal sealed class GatePrompts(string map) : IAirportEditorPrompts
    {
        public UnsavedSidecarChoice SidecarChoice { get; set; } = UnsavedSidecarChoice.Discard;

        public List<(string Airport, bool Closing)> SidecarQuestions { get; } = [];

        public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing)
        {
            SidecarQuestions.Add((airportName, closing));
            return Task.FromResult(SidecarChoice);
        }

        public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName) => Task.FromResult(UnsavedMapChoice.Discard);

        public Task<string?> PickExportFileAsync(string suggestedPath) => Task.FromResult<string?>(null);

        public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments) =>
            Task.FromResult(MapOverwriteChoice.Cancel);

        public Task<string?> AskAirportIdAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFileAsync() => Task.FromResult<string?>(map);

        public Task<string?> PickMapFolderAsync() => Task.FromResult<string?>(null);
    }
}
