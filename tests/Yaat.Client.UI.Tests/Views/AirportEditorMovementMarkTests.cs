using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's movement-area marks on the committed KOAK map: the Properties panel's section for a selected
/// taxiway with its inferred verdict, the A4 refusals and the equal-to-inferred warning, the A5 notice, the map's rose and
/// violet tint with its legend, Write sidecar into a YAAT source checkout, and the close guard for unwritten marks.
/// </summary>
public sealed class AirportEditorMovementMarkTests : IDisposable
{
    private const string WrittenPath = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/oak.json";

    private const string TeMarkedMovement = "{\n  \"airportId\": \"KOAK\",\n  \"movementAreaTaxiways\": [ { \"name\": \"TE\" } ]\n}\n";

    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    private readonly string _checkout = Path.Combine(Path.GetTempPath(), "yaat-editor-checkout-" + Guid.NewGuid().ToString("N"));

    // The preferences file is shared by the test process: the checkout these tests set is put back.
    private readonly string? _savedCheckout = new UserPreferences().SidecarCheckoutFolder;

    private string OakSidecar => Path.Combine(_checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports", "oak.json");

    public void Dispose()
    {
        new UserPreferences().SetSidecarCheckoutFolder(_savedCheckout);
        if (Directory.Exists(_checkout))
        {
            Directory.Delete(_checkout, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SelectingATaxiway_ShowsTheMarkSection_WithTheInferredVerdict()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "taxiway", "TE");
            MainWindowHost.Pump();

            AirportEditorMarkPanel panel = window.ViewModel.MarkPanel!;
            Assert.Equal("TE", panel.TaxiwayName);
            AssertNamesTeAsNonMovement(panel.InferredText);
            Assert.True(panel.IsInferred);
            Assert.True(panel.CanMark);
            Assert.Same(panel, window.FindControl<ContentControl>("MovementMarkHost")!.Content);

            window.ViewModel.SelectedFeatureIndex = FirstIndex(window, "parking");
            Assert.Null(window.ViewModel.MarkPanel);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("runway", "is a runway")]
    [InlineData("ramp", "RAMP is apron")]
    [InlineData("stand", "is a stand")]
    [InlineData("spot", "is a spot")]
    [InlineData("unknown", "is not a taxiway in the layout")]
    public async Task MarkingANameThatIsNoTaxiway_IsRefused(string kind, string reason)
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            AirportEditorViewModel vm = window.ViewModel;
            string name = kind switch
            {
                "runway" => NameAt(window, FirstIndex(window, "runway")),
                "ramp" => "RAMP",
                "stand" => NameAt(window, FirstIndex(window, "parking")),
                "spot" => AddSpot(vm),
                _ => "ZZ9",
            };

            string? refusal = vm.SetMovementMark(name, MovementAreaMark.MovementArea);

            Assert.Contains(reason, refusal, StringComparison.Ordinal);
            Assert.Empty(vm.PendingMarks);
            Assert.False(vm.WriteSidecarCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMarkEqualToTheInferredVerdict_Warns_WithoutBlockingTheWrite()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            AirportEditorMarkPanel panel = SelectTe(window);

            panel.IsNonMovement = true;

            AssertSameAsInferredWarning(panel, withNotice: false);
            Assert.Null(panel.Notice);
            Assert.Equal(MovementAreaMark.NonMovement, window.ViewModel.PendingMarks["TE"]);
            Assert.True(window.ViewModel.WriteSidecarCommand.CanExecute(null));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMarkThatChangesTheVerdict_ShowsTheNotice_AndInferredUndoesIt()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            AirportEditorMarkPanel panel = SelectTe(window);

            panel.IsMovementArea = true;
            panel.Notes = "Ground control, per the OAK ramp chart";

            Assert.StartsWith("Changes TE to movement area:", panel.Notice, StringComparison.Ordinal);
            Assert.Null(panel.Warning);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
            Assert.Equal("Ground control, per the OAK ramp chart", SelectTe(window).Notes);

            window.ViewModel.MarkPanel!.IsInferred = true;

            Assert.Null(window.ViewModel.MarkPanel.Notice);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMark_IsOneUndoStep_UndoRestoresInferred_AndRedoReappliesIt()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            SelectP(window).IsNonMovement = true;

            Assert.Equal("Undo Mark P Non-movement", window.ViewModel.UndoDescription);

            window.ViewModel.UndoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(window.ViewModel.MarkPanel!.IsInferred);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
            Assert.Equal("Redo Mark P Non-movement", window.ViewModel.RedoDescription);

            window.ViewModel.RedoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(window.ViewModel.MarkPanel!.IsNonMovement);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task UndoPastWriteSidecar_KeepsTheMarkTheMarkStepUndid()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: true, seededSidecar: null);
        try
        {
            int p = FeatureIndex(window, "taxiway", "P");
            MapPosition first = window.ViewModel.Document!.Features[p].Coordinates[0];
            window.ViewModel.MoveVertex(p, 0, first with { Lat = first.Lat + 0.00001 });
            SelectP(window).IsNonMovement = true;
            Assert.True(await window.ViewModel.WriteSidecarNowAsync());

            window.ViewModel.UndoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(SelectP(window).IsInferred);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            window.ViewModel.UndoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.True(SelectP(window).IsInferred);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMarkNote_TypedAsOneEdit_IsOneUndoStep_UndoAndRedoRestoreIt()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            AirportEditorMarkPanel panel = SelectP(window);
            panel.Notes = "Ramp";
            panel.Notes = "Ramp chart";

            Assert.Equal("Undo Mark note on P", window.ViewModel.UndoDescription);

            window.ViewModel.UndoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal("", window.ViewModel.MarkPanel!.Notes);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
            Assert.False(window.ViewModel.UndoCommand.CanExecute(null));

            window.ViewModel.RedoCommand.Execute(null);
            MainWindowHost.Pump();

            Assert.Equal("Ramp chart", window.ViewModel.MarkPanel!.Notes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MarkedTaxiways_AreTintedRoseAndViolet_WithALegend()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            window.Width = 1100;
            window.Height = 700;
            MainWindowHost.Pump();
            AirportEditorCanvas canvas = window.FindControl<AirportEditorCanvas>("MapCanvas")!;
            using (SKBitmap before = canvas.RenderForTesting())
            {
                Assert.Equal(0, CountNear(before, AirportEditorRenderer.MovementMarkColour));
            }

            Assert.Null(window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea));
            Assert.Null(window.ViewModel.SetMovementMark("TC", MovementAreaMark.NonMovement));

            Assert.Equal(MovementAreaMark.MovementArea, canvas.SnapshotForTesting()!.TaxiwayMarks["TE"]);
            using SKBitmap after = canvas.RenderForTesting();
            Assert.True(CountNear(after, AirportEditorRenderer.MovementMarkColour) > 10);
            Assert.True(CountNear(after, AirportEditorRenderer.NonMovementMarkColour) > 10);
            int legendLeft = after.Width - 8 - 204;
            Assert.True(
                CountNear(after, AirportEditorRenderer.MovementMarkColour, new SKRectI(legendLeft + 10, 8 + 13, legendLeft + 35, 8 + 20)) > 3
            );
            Assert.True(
                CountNear(after, AirportEditorRenderer.NonMovementMarkColour, new SKRectI(legendLeft + 10, 8 + 29, legendLeft + 35, 8 + 36)) > 3
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_WithNoCheckout_SaysWhereToChooseOne_AndKeepsTheMarks()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);

            window.ViewModel.WriteSidecarCommand.Execute(null);

            Assert.Equal(AirportSidecarWriter.NotACheckoutMessage, window.ViewModel.StatusText);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_IntoACheckout_WritesTheAirportsSidecar_AndNamesThePrecomputeCheck()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: true, seededSidecar: null);
        try
        {
            MenuFlyout menu = AirportEditorProbeTests.OpenFileMenu(window);
            Assert.False(WriteSidecarItem(menu).IsEffectivelyEnabled);
            menu.Hide();
            MainWindowHost.Pump();
            SelectTe(window).IsMovementArea = true;
            Assert.NotNull(window.ViewModel.MarkPanel!.Notice);
            MainWindowHost.Pump();
            MenuItem item = WriteSidecarItem(AirportEditorProbeTests.OpenFileMenu(window));
            Assert.True(item.IsEffectivelyEnabled);

            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MainWindowHost.Pump();

            Assert.True(window.ViewModel.MarkPanel!.IsMovementArea);
            Assert.Null(window.ViewModel.MarkPanel.Notice);

            AssertWroteTheSidecar(window);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
            AirportSidecar written = Assert.Single(AirportSidecarLoader.LoadFiles([OakSidecar]).Airports);
            Assert.Equal(["TE"], written.MovementAreaTaxiways);
            Assert.Equal(MovementAreaMark.MovementArea, window.ViewModel.TaxiwayMarks["TE"]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_WithUnwrittenMarks_Asks_CancelKeepsItOpen_AndDiscardCloses()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);
            prompts.SidecarChoice = UnsavedSidecarChoice.Cancel;

            window.Close();
            MainWindowHost.Pump();
            Assert.False(closed);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
            MainWindowHost.Pump();

            Assert.True(closed);
            Assert.Equal(
                [(window.ViewModel.AirportId ?? "oak.geojson", true), (window.ViewModel.AirportId ?? "oak.geojson", true)],
                prompts.SidecarQuestions
            );
            Assert.Empty(prompts.MapQuestions);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_WriteAndClose_WritesTheSidecarThenCloses()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: true, seededSidecar: null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);
            prompts.SidecarChoice = UnsavedSidecarChoice.Write;

            window.Close();
            MainWindowHost.Pump();

            Assert.True(closed);
            Assert.Contains("movementAreaTaxiways", File.ReadAllText(OakSidecar), StringComparison.Ordinal);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_WriteAndClose_WithARefusedWrite_StaysOpen()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);
            prompts.SidecarChoice = UnsavedSidecarChoice.Write;

            window.Close();
            MainWindowHost.Pump();

            Assert.False(closed);
            Assert.StartsWith("Write sidecar needs a YAAT source checkout.", window.ViewModel.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_WithNoMarks_ClosesAtOnce_WithoutAsking()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        SelectTe(window);

        window.Close();
        MainWindowHost.Pump();

        Assert.True(closed);
        Assert.Empty(prompts.SidecarQuestions);
    }

    [AvaloniaFact]
    public async Task AppShutdown_WithUnwrittenMarks_ClosesWithoutAsking()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);
        prompts.SidecarChoice = UnsavedSidecarChoice.Cancel;

        typeof(Window)
            .GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [WindowCloseReason.ApplicationShutdown, true, false]);
        MainWindowHost.Pump();

        Assert.True(closed);
        Assert.Empty(prompts.SidecarQuestions);
    }

    [AvaloniaFact]
    public async Task OpeningAnotherMap_WithUnwrittenMarks_AsksFirst_AndCancelKeepsThem()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            window.ViewModel.SetMovementMark("TE", MovementAreaMark.MovementArea);
            prompts.SidecarChoice = UnsavedSidecarChoice.Cancel;

            await window.ViewModel.OpenFileCommand.ExecuteAsync(null);

            Assert.False(Assert.Single(prompts.SidecarQuestions).Closing);
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheCheckoutsSidecar_IsTheBaseline_AndInferredThenWriteRemovesTheEntry()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: true, seededSidecar: TeMarkedMovement);
        try
        {
            AirportEditorMarkPanel panel = SelectTe(window);
            Assert.True(panel.IsMovementArea);
            Assert.Equal(MovementAreaMark.MovementArea, window.ViewModel.TaxiwayMarks["TE"]);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);

            panel.IsInferred = true;
            window.ViewModel.WriteSidecarCommand.Execute(null);

            AssertWroteTheSidecar(window);
            Assert.Empty(Assert.Single(AirportSidecarLoader.LoadFiles([OakSidecar]).Airports).MovementAreaTaxiways);
            Assert.True(window.ViewModel.MarkPanel!.IsInferred);
            Assert.False(window.ViewModel.TaxiwayMarks.ContainsKey("TE"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AMarkEqualToTheInferredVerdictThatStillChangesTheSidecar_SaysToChooseInferred()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: true, seededSidecar: TeMarkedMovement);
        try
        {
            AirportEditorMarkPanel panel = SelectTe(window);

            panel.IsNonMovement = true;

            Assert.StartsWith("Changes TE to non-movement:", panel.Notice, StringComparison.Ordinal);
            AssertSameAsInferredWarning(panel, withNotice: true);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Ramp_IsInferredNonMovementApron()
    {
        string verdict = AirportEditorMarkText.Inferred("RAMP", MovementAreaRule.NotALane);

        Assert.StartsWith("Non-movement", verdict, StringComparison.Ordinal);
        Assert.Contains("apron", verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoLayout_TheVerdictIsUnknown_AndNoNoticeShows()
    {
        string unknown = AirportEditorMarkText.Inferred("TE", null);
        Assert.NotEmpty(unknown);
        Assert.False(unknown.StartsWith("Non-movement", StringComparison.Ordinal), unknown);
        Assert.All(Enum.GetValues<MovementAreaRule>(), rule => Assert.NotEqual(AirportEditorMarkText.Inferred("TE", rule), unknown));
        Assert.Null(AirportEditorMarkText.VerdictChange("TE", MovementAreaMark.Inferred, MovementAreaMark.MovementArea, null));
        Assert.Null(AirportEditorMarkText.SameAsInferred("TE", MovementAreaMark.MovementArea, null, withNotice: false));
    }

    [Fact]
    public void AHelipadName_IsRefusedAsAHelipad() =>
        Assert.Equal(
            "H1 is a helipad, not a taxiway: it cannot be marked.",
            AirportEditorMarkText.Refusal("H1", [("helipad", "H1")], layoutHasName: true)
        );

    [AvaloniaFact]
    public async Task ChoosingTheCheckoutWhileAMapIsOpen_TheMarkAndThePendingSetFollowItsSidecar()
    {
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: false, seededSidecar: null);
        try
        {
            SelectTe(window).IsMovementArea = true;
            Assert.True(window.ViewModel.HasUnwrittenSidecarChanges);

            MakeCheckout(TeMarkedMovement);
            window.ViewModel.SidecarCheckoutFolder = () => _checkout;
            AirportEditorMarkPanel panel = SelectTe(window);

            Assert.True(panel.IsMovementArea);
            Assert.Null(panel.Notice);
            Assert.Empty(window.ViewModel.PendingMarks);
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnEarlierSidecarListingTheTaxiway_IsNamedInThePanel()
    {
        MakeCheckout(TeMarkedMovement);
        string earlier = Path.Combine(Path.GetDirectoryName(OakSidecar)!, "a.json");
        File.WriteAllText(earlier, "{\n  \"airportId\": \"KOAK\",\n  \"nonMovementTaxilanes\": [ { \"name\": \"TE\" } ]\n}\n");
        (AirportEditorWindow window, _) = await OpenOakAsync(withCheckout: true, seededSidecar: TeMarkedMovement);
        try
        {
            AirportEditorMarkPanel panel = SelectTe(window);

            Assert.Equal(
                "TE is also listed in src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json, which still applies; edit it there.",
                panel.AlsoListedText
            );
            panel.IsInferred = true;
            panel.IsMovementArea = true;
            Assert.False(window.ViewModel.HasUnwrittenSidecarChanges);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DiscardBeforeAnOpenThatFails_ShowsTheBaselineMarkAgain()
    {
        (AirportEditorWindow window, MarkPrompts prompts) = await OpenOakAsync(withCheckout: true, seededSidecar: TeMarkedMovement);
        try
        {
            SelectTe(window).IsNonMovement = true;
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            prompts.MapPick = Path.Combine(_checkout, "missing.geojson");

            await window.ViewModel.OpenFileCommand.ExecuteAsync(null);
            MainWindowHost.Pump();

            Assert.NotNull(window.ViewModel.Document);
            Assert.Empty(window.ViewModel.PendingMarks);
            Assert.True(window.ViewModel.MarkPanel!.IsMovementArea);
        }
        finally
        {
            window.Close();
        }
    }

    private void MakeCheckout(string? seededSidecar)
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_checkout).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.GetDirectoryName(OakSidecar)!);
        if (seededSidecar is not null)
        {
            File.WriteAllText(OakSidecar, seededSidecar);
        }
    }

    private async Task<(AirportEditorWindow Window, MarkPrompts Prompts)> OpenOakAsync(bool withCheckout, string? seededSidecar)
    {
        var preferences = new UserPreferences();
        preferences.SetAirportEditorShowImagery(false);
        if (withCheckout)
        {
            MakeCheckout(seededSidecar);
            preferences.SetSidecarCheckoutFolder(_checkout);
        }

        var prompts = new MarkPrompts();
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

    private static void AssertWroteTheSidecar(AirportEditorWindow window)
    {
        Assert.Contains(WrittenPath, window.ViewModel.StatusText, StringComparison.Ordinal);
        Assert.EndsWith("--check", window.ViewModel.StatusText, StringComparison.Ordinal);
    }

    // TE has a gate off it, so the map alone makes it non-movement.
    private static void AssertNamesTeAsNonMovement(string verdict)
    {
        Assert.StartsWith("Non-movement", verdict, StringComparison.Ordinal);
        Assert.Contains("TE", verdict, StringComparison.Ordinal);
    }

    // The warning for TE marked as YAAT already judges it: there, and the form that matches whether a notice shows too.
    private static void AssertSameAsInferredWarning(AirportEditorMarkPanel panel, bool withNotice)
    {
        static string? Form(bool notice) =>
            AirportEditorMarkText.SameAsInferred("TE", MovementAreaMark.NonMovement, MovementAreaRule.GateOffLane, notice);

        Assert.NotNull(panel.Warning);
        Assert.NotEqual(Form(true), Form(false));
        Assert.Equal(Form(withNotice), panel.Warning);
        AssertNamesTeAsNonMovement(panel.InferredText);
    }

    private static AirportEditorMarkPanel SelectTe(AirportEditorWindow window)
    {
        window.ViewModel.SelectedFeatureIndex = null;
        window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "taxiway", "TE");
        MainWindowHost.Pump();
        return window.ViewModel.MarkPanel!;
    }

    private static AirportEditorMarkPanel SelectP(AirportEditorWindow window)
    {
        window.ViewModel.SelectedFeatureIndex = FeatureIndex(window, "taxiway", "P");
        MainWindowHost.Pump();
        return window.ViewModel.MarkPanel!;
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

        throw new InvalidOperationException($"No {type} {name} in the KOAK map");
    }

    private static int FirstIndex(AirportEditorWindow window, string type)
    {
        System.Collections.Immutable.ImmutableList<MapFeature> features = window.ViewModel.Document!.Features;
        for (int i = 0; i < features.Count; i++)
        {
            if ((features[i].FeatureType == type) && (AirportEditorScene.NameOf(features[i]) is { } name) && (!IsTaxiwayName(window, name)))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"No named {type} in the KOAK map");
    }

    private static bool IsTaxiwayName(AirportEditorWindow window, string name) =>
        window.ViewModel.Document!.Features.Any(f =>
            (f.FeatureType == "taxiway") && string.Equals(AirportEditorScene.NameOf(f), name, StringComparison.OrdinalIgnoreCase)
        );

    private static string NameAt(AirportEditorWindow window, int index) => AirportEditorScene.NameOf(window.ViewModel.Document!.Features[index])!;

    private static string AddSpot(AirportEditorViewModel vm)
    {
        MapPosition at = vm.Document!.Features.First(f => f.FeatureType == "taxiway").Coordinates[0];
        vm.AddFeature("spot", [at]);
        return AirportEditorScene.NameOf(vm.Document!.Features[^1])!;
    }

    private static int CountNear(SKBitmap bitmap, SKColor colour) => CountNear(bitmap, colour, new SKRectI(0, 0, bitmap.Width, bitmap.Height));

    private static int CountNear(SKBitmap bitmap, SKColor colour, SKRectI area)
    {
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                if (IsNear(bitmap.GetPixel(x, y), colour))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool IsNear(SKColor pixel, SKColor colour) =>
        (Math.Abs(pixel.Red - colour.Red) <= 40) && (Math.Abs(pixel.Green - colour.Green) <= 40) && (Math.Abs(pixel.Blue - colour.Blue) <= 40);

    // Answers the file picker with the committed KOAK map, the map question with Discard, and the sidecar question with
    // SidecarChoice, recording each question.
    private sealed class MarkPrompts : IAirportEditorPrompts
    {
        public UnsavedSidecarChoice SidecarChoice { get; set; } = UnsavedSidecarChoice.Discard;

        public List<(string Airport, bool Closing)> SidecarQuestions { get; } = [];

        public List<string> MapQuestions { get; } = [];

        public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing)
        {
            SidecarQuestions.Add((airportName, closing));
            return Task.FromResult(SidecarChoice);
        }

        public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName)
        {
            MapQuestions.Add(mapName);
            return Task.FromResult(UnsavedMapChoice.Discard);
        }

        public Task<string?> PickExportFileAsync(string suggestedPath) => Task.FromResult<string?>(null);

        public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments) =>
            Task.FromResult(MapOverwriteChoice.Cancel);

        public Task<string?> AskAirportIdAsync() => Task.FromResult<string?>(null);

        public string MapPick { get; set; } = OakPath;

        public Task<string?> PickMapFileAsync() => Task.FromResult<string?>(MapPick);

        public Task<string?> PickMapFolderAsync() => Task.FromResult<string?>(null);
    }

    private static MenuItem WriteSidecarItem(MenuFlyout menu) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "WriteSidecarButton");
}
