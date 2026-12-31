using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Imagery;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Airport Editor's Fillet corner edits on the committed OAK map: the inspector's Force toggle, Radius box and Reset
/// pins button, and dragging a selected corner's tangent handle along its arm, released as one pin edit.
/// </summary>
public class AirportEditorFilletEditTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    [AvaloniaFact]
    public async Task ForceToggle_OnANonForceableSkippedCorner_IsDisabledWithTheReason()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport skipped = Select(
                window,
                c =>
                    (c.Outcome == FilletCornerOutcome.Skipped)
                    && (AirportEditorCornerKey.Of(c) is not null)
                    && (c.SkipReason is { } r)
                    && (!AirportEditorCornerText.IsForceable(r))
            );

            CheckBox force = window.FindControl<CheckBox>("CornerForceToggle")!;

            Assert.True(force.IsVisible);
            Assert.False(force.IsEnabled);
            Assert.Equal("Force can't build this corner: " + AirportEditorCornerText.SkipReason(skipped.SkipReason!.Value), ToolTip.GetTip(force));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ForceToggle_OnAHairpinAForceCannotBuild_IsDisabledWithTheRefusal()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, RampHairpinNearB1(window));
            await window.ViewModel.ForceProbeLoad;
            MainWindowHost.Pump();

            CheckBox force = window.FindControl<CheckBox>("CornerForceToggle")!;

            Assert.True(force.IsVisible);
            Assert.False(force.IsEnabled);
            Assert.Equal(
                "Force can't build this corner: " + AirportEditorCornerText.SkipReason(FilletSkipReason.CoincidentCuts),
                ToolTip.GetTip(force)
            );
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_LeavesOutARejectedForce_AndSaysSo()
    {
        string checkout = Path.Combine(Path.GetTempPath(), "yaat-fillet-checkout-" + Guid.NewGuid().ToString("N"));
        string sidecar = Path.Combine(checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports", "oak.json");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(checkout).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        AirportEditorWindow window = NewWindow();
        window.ViewModel.SidecarCheckoutFolder = () => checkout;
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, RampHairpinNearB1(window));
            window.ViewModel.SetCornerForce(true);
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());

            Assert.False(File.Exists(sidecar) && File.ReadAllText(sidecar).Contains("\"RAMP\"", StringComparison.Ordinal));
            Assert.EndsWith(" 1 rejected fillet override: RAMP/RAMP.", window.ViewModel.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Theory]
    [InlineData(1, "override", "A/B")]
    [InlineData(2, "overrides", "A/B, A/B")]
    public void LeftOutText_CountsTheRejectedOverrides(int count, string noun, string pairs)
    {
        var rejected = new CornerFilletOverride(
            37.72,
            -122.22,
            "A",
            "B",
            0.0,
            90.0,
            Suppress: true,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );

        string text = AirportEditorViewModel.LeftOutText([.. Enumerable.Repeat(rejected, count)]);

        Assert.EndsWith($" {count} rejected fillet {noun}: {pairs}.", text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task WriteSidecar_DuringTheDebounce_LeavesOutARejectedForce()
    {
        (string checkout, string sidecar) = NewCheckout();
        AirportEditorWindow window = NewWindow();
        window.ViewModel.SidecarCheckoutFolder = () => checkout;
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, RampHairpinNearB1(window));
            window.ViewModel.SetCornerForce(true);

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());

            Assert.False(File.Exists(sidecar) && File.ReadAllText(sidecar).Contains("\"RAMP\"", StringComparison.Ordinal));
            Assert.EndsWith(" 1 rejected fillet override: RAMP/RAMP.", window.ViewModel.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(checkout, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WriteSidecar_AfterAFailedCheck_WritesNoFilletOverride_AndSaysSo()
    {
        bool fail = false;
        (string checkout, string sidecar) = NewCheckout();
        AirportEditorWindow window = NewWindow(
            (target, _) =>
            {
                if (fail)
                {
                    throw new InvalidOperationException("the check broke");
                }

                var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: []);
                AirportMapValidationResult result = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
                return Task.FromResult(new AirportEditorValidationOutcome(result, null));
            }
        );
        window.ViewModel.SidecarCheckoutFolder = () => checkout;
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            window.ViewModel.SetCornerRadius(60);
            await window.ViewModel.ValidationLoad;
            fail = true;
            window.ViewModel.SetCornerRadius(70);
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            Assert.True(await window.ViewModel.WriteSidecarNowAsync());

            Assert.False(File.Exists(sidecar) && File.ReadAllText(sidecar).Contains("cornerFillets", StringComparison.Ordinal));
            Assert.EndsWith(AirportEditorViewModel.FilletsNotWrittenText, window.ViewModel.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
            Directory.Delete(checkout, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task Closing_WriteAfterAFailedCheck_StaysOpen_AndSaysTheFilletOverridesWereNotWritten()
    {
        bool fail = false;
        (string checkout, _) = NewCheckout();
        var prompts = new OakPrompts { SidecarChoice = UnsavedSidecarChoice.Write };
        AirportEditorWindow window = NewWindow(RealOrFailingWork(() => fail), prompts);
        window.ViewModel.SidecarCheckoutFolder = () => checkout;
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            window.ViewModel.SetCornerRadius(60);
            await window.ViewModel.ValidationLoad;
            fail = true;
            int line = window.ViewModel.Document!.Features.FindIndex(f => f.Coordinates.Length > 1);
            MapPosition first = window.ViewModel.Document.Features[line].Coordinates[0];
            window.ViewModel.MoveVertex(line, 0, first with { Lat = first.Lat + 0.00001 });
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            window.Close();
            MainWindowHost.Pump();

            Assert.False(closed);
            Assert.EndsWith(AirportEditorViewModel.FilletsNotWrittenText, window.ViewModel.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            prompts.SidecarChoice = UnsavedSidecarChoice.Discard;
            window.Close();
            Directory.Delete(checkout, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ForceToggle_WhileTheProbeRuns_SaysItIsChecking_ThenTheProbeDecides()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorViewModel vm = window.ViewModel;
            Select(window, RampHairpinNearB1(window));

            Assert.False(vm.CanForceCorner);
            Assert.Equal(AirportEditorCornerText.ForceCheckingTip, vm.CornerForceTip);
            Assert.Empty(vm.ForceProbes);

            await vm.ForceProbeLoad;
            MainWindowHost.Pump();

            Assert.False(vm.CanForceCorner);
            Assert.Equal("Force can't build this corner: " + AirportEditorCornerText.SkipReason(FilletSkipReason.CoincidentCuts), vm.CornerForceTip);

            bool enabled = false;
            foreach (FilletCornerReport row in vm.FilletReport.Corners.Where(AirportEditorCornerText.CanForce).ToList())
            {
                vm.SelectCorner(AirportEditorCornerKey.Of(row));
                await vm.ForceProbeLoad;
                MainWindowHost.Pump();
                if (vm.CanForceCorner)
                {
                    enabled = true;
                    Assert.Equal(AirportEditorCornerText.ForceTip, vm.CornerForceTip);
                    break;
                }
            }

            Assert.True(enabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARefusedProbe_TurnsTheSelectedCornersAmberDotPlain()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            AirportEditorViewModel vm = window.ViewModel;
            Select(window, RampHairpinNearB1(window));

            Assert.True(SelectedDrawn(vm).Forceable);

            await vm.ForceProbeLoad;
            MainWindowHost.Pump();

            Assert.False(SelectedDrawn(vm).Forceable);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RadiusBox_Enter_CommitsOneUndoStep()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;
            box.Focus();
            box.Text = "60";

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal("Undo Set fillet radius", window.ViewModel.UndoDescription);
            Assert.Equal("60", box.Text);
            window.ViewModel.UndoCommand.Execute(null);
            Assert.Null(window.ViewModel.UndoDescription);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RadiusBox_BadValue_RevertsAndShowsTheMessage()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;
            TextBlock error = window.FindControl<TextBlock>("CornerRadiusError")!;
            Assert.False(error.IsVisible);
            box.Focus();
            box.Text = "-5";

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            MainWindowHost.Pump();

            Assert.Equal("", box.Text ?? "");
            Assert.True(error.IsVisible);
            Assert.Equal("Enter a radius in feet.", error.Text);
            Assert.Null(window.ViewModel.UndoDescription);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ResetPins_IsEnabledOnlyWhenPinned()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);
            Button reset = window.FindControl<Button>("CornerResetPinsButton")!;
            Assert.False(reset.IsEffectivelyEnabled);

            double pin = Math.Round((corner.PinRangeA!.MinFt + corner.PinRangeA.MaxFt) / 2);
            double other = Math.Round((corner.PinRangeB!.MinFt + corner.PinRangeB.MaxFt) / 2);
            window.ViewModel.SetCornerTangents(pin, other);
            MainWindowHost.Pump();

            Assert.True(reset.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentDrag_WithNothingPinned_PinsBothArms_TheOtherMirrored()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);
            double target = TargetOn(corner.PinRangeA!, corner.TangentA!.DistanceFt);

            Drag(window, corner, target);

            Assert.Equal("Undo Pin tangent points", window.ViewModel.UndoDescription);
            Assert.Equal(target, window.ViewModel.CornerPinA!.Value, 1.0);
            double mirrored = Math.Clamp(target, corner.PinRangeB!.MinFt, corner.PinRangeB.MaxFt);
            Assert.Equal(mirrored, window.ViewModel.CornerPinB!.Value, 1.0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentDrag_PastABend_PinsWhereItWasReleased()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            (FilletCornerReport bent, double target) = BentArmTarget(window.ViewModel.FilletReport);
            TestContext.Current.TestOutputHelper?.WriteLine($"bent arm: OAK node {bent.JunctionNodeId} {bent.TaxiwayA}/{bent.TaxiwayB}, {target} ft");
            FilletCornerReport corner = Select(window, c => c == bent);

            Drag(window, corner, target);

            Assert.InRange(window.ViewModel.CornerPinA!.Value, target - 1.0, target + 1.0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentDrag_PastTheRangeEnd_StopsAtTheEnd()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);

            Drag(window, corner, corner.PinRangeA!.MaxFt + 200);

            Assert.Equal(Math.Floor(corner.PinRangeA.MaxFt), window.ViewModel.CornerPinA!.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentDrag_Esc_CancelsWithNoEdit()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);
            AirportEditorCornerKey key = window.ViewModel.SelectedCorner!;
            (Point from, Point to) = DragPoints(window, corner, TargetOn(corner.PinRangeA!, corner.TangentA!.DistanceFt));
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to);
            MainWindowHost.Pump();

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.MouseUp(to, MouseButton.Left);
            MainWindowHost.Pump();

            Assert.Null(window.ViewModel.UndoDescription);
            Assert.Null(window.ViewModel.CornerPinA);
            Assert.Equal(key, window.ViewModel.SelectedCorner);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentDrag_WithBothPinned_KeepsTheOtherArmsPin()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);
            double pinA = Math.Round(corner.TangentA!.DistanceFt);
            double pinB = Math.Round(corner.TangentB!.DistanceFt);
            window.ViewModel.SetCornerTangents(pinA, pinB);
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();
            FilletCornerReport pinned = window.ViewModel.SelectedCornerReport!;

            Drag(window, pinned, TargetOn(pinned.PinRangeA!, pinned.TangentA!.DistanceFt));

            Assert.Equal("Undo Pin tangent points", window.ViewModel.UndoDescription);
            Assert.NotEqual(pinA, window.ViewModel.CornerPinA);
            Assert.Equal(pinB, window.ViewModel.CornerPinB);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TangentHandles_AreAbsentOutsideFilletMode()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            AirportEditorCanvas canvas = MapCanvasOf(window);
            Assert.NotNull(canvas.SnapshotForTesting()!.FilletOverlay?.Selected);

            window.ViewModel.PickMode(AirportEditorMode.Select);
            MainWindowHost.Pump();

            Assert.Null(canvas.SnapshotForTesting()!.FilletOverlay);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RadiusTypedForOneCorner_AppliesToIt_WhenTheSelectionMovesOn()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport x = Select(window, IsDraggable);
            FilletCornerReport y = window.ViewModel.FilletReport.Corners.Where(IsDraggable).Skip(1).First();
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;
            box.Focus();
            MainWindowHost.Pump();
            box.Text = "60";

            window.ViewModel.SelectCorner(AirportEditorCornerKey.Of(y));
            MainWindowHost.Pump();
            MapCanvasOf(window).Focus();
            MainWindowHost.Pump();

            Assert.Equal(60, EntryOf(window, x)?.RadiusFt);
            Assert.Null(EntryOf(window, y));
            Assert.Equal("", box.Text ?? "");

            box.Focus();
            MainWindowHost.Pump();
            box.Text = "-5";
            window.ViewModel.SelectCorner(AirportEditorCornerKey.Of(x));
            MainWindowHost.Pump();

            Assert.Null(window.ViewModel.CornerRadiusError);
            Assert.False(window.FindControl<TextBlock>("CornerRadiusError")!.IsVisible);
            Assert.Null(EntryOf(window, y));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RadiusTyped_ThenAModeRoundTrip_LeavesTheNextCornerAlone()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            Select(window, IsDraggable);
            FilletCornerReport y = window.ViewModel.FilletReport.Corners.Where(IsDraggable).Skip(1).First();
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;
            box.Focus();
            MainWindowHost.Pump();
            box.Text = "60";

            window.ViewModel.PickMode(AirportEditorMode.Select);
            MainWindowHost.Pump();
            window.ViewModel.PickMode(AirportEditorMode.Fillet);
            window.ViewModel.SelectCorner(AirportEditorCornerKey.Of(y));
            MainWindowHost.Pump();

            Assert.Null(EntryOf(window, y));
            Assert.Equal("", box.Text ?? "");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RadiusBox_FocusInAndOut_RecordsNothing()
    {
        AirportEditorWindow window = NewWindow();
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport corner = Select(window, IsDraggable);
            window.ViewModel.SetCornerRadius(42.125);
            MainWindowHost.Pump();
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;

            box.Focus();
            MainWindowHost.Pump();
            MapCanvasOf(window).Focus();
            MainWindowHost.Pump();

            Assert.Equal(42.125, EntryOf(window, corner)?.RadiusFt);
            window.ViewModel.UndoCommand.Execute(null);
            Assert.Null(window.ViewModel.UndoDescription);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARerunListingTheArmsReversed_KeepsTheSelection_AndTheTypedText()
    {
        bool reverse = false;
        AirportEditorWindow window = NewWindow(
            (target, _) =>
            {
                var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: []);
                AirportMapValidationResult result = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
                if (reverse)
                {
                    result = result with { Fillets = result.Fillets with { Corners = [.. result.Fillets.Corners.Select(Reversed)] } };
                }

                return Task.FromResult(new AirportEditorValidationOutcome(result, null));
            }
        );
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport x = Select(window, IsDraggable);
            AirportEditorViewModel vm = window.ViewModel;
            TextBox box = window.FindControl<TextBox>("CornerRadiusBox")!;
            box.Focus();
            MainWindowHost.Pump();
            box.Text = "60";

            reverse = true;
            await RerunAsync(window);

            Assert.Equal(x.TaxiwayB, vm.SelectedCornerReport?.TaxiwayA);
            Assert.Null(EntryOf(window, x));
            Assert.Equal("60", box.Text);

            box.Text = "-5";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            MainWindowHost.Pump();
            Assert.Equal(AirportEditorViewModel.RadiusErrorText, vm.CornerRadiusError);
            reverse = false;
            await RerunAsync(window);

            Assert.Equal(AirportEditorViewModel.RadiusErrorText, vm.CornerRadiusError);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARerunListingTheArmsReversed_KeepsTheHandles_AndADragPinsTheRightArms()
    {
        bool reverse = false;
        AirportEditorWindow window = NewWindow(
            (target, _) =>
            {
                var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: []);
                AirportMapValidationResult result = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
                if (reverse)
                {
                    result = result with { Fillets = result.Fillets with { Corners = [.. result.Fillets.Corners.Select(Reversed)] } };
                }

                return Task.FromResult(new AirportEditorValidationOutcome(result, null));
            }
        );
        try
        {
            await ShowAndOpenOakAsync(window);
            FilletCornerReport x = Select(window, IsDraggable);
            reverse = true;
            await RerunAsync(window);
            FilletCornerReport drawn = window.ViewModel.SelectedCornerReport!;
            Assert.Equal(x.TaxiwayB, drawn.TaxiwayA);

            AirportEditorFilletOverlay overlay = MapCanvasOf(window).SnapshotForTesting()!.FilletOverlay!;
            AirportEditorFilletCorner selected = Assert.Single(overlay.Corners, c => c.Key == overlay.Selected);
            Assert.NotNull(selected.TangentA);
            Assert.NotNull(selected.TangentB);
            Assert.NotNull(selected.PinRangeA);
            Assert.NotNull(selected.PinRangeB);

            double target = TargetOn(drawn.PinRangeA!, drawn.TangentA!.DistanceFt);
            Drag(window, drawn, target);

            CornerFilletOverride entry = Assert.IsType<CornerFilletOverride>(EntryOf(window, x));
            Assert.Equal(target, entry.TangentBFt!.Value, 1.0);
            Assert.Equal(Math.Clamp(target, drawn.PinRangeB!.MinFt, drawn.PinRangeB.MaxFt), entry.TangentAFt!.Value, 1.0);
        }
        finally
        {
            window.Close();
        }
    }

    // Validates the map again with the same draft, and waits for the run.
    private static async Task RerunAsync(AirportEditorWindow window)
    {
        window.ViewModel.ReplaceFilletDraft(new CornerFilletOverrides([.. window.ViewModel.FilletDraft.Entries]));
        await window.ViewModel.ValidationLoad;
        MainWindowHost.Pump();
    }

    // A report row naming the corner's arms the other way round.
    private static FilletCornerReport Reversed(FilletCornerReport c) =>
        c with
        {
            TaxiwayA = c.TaxiwayB,
            TaxiwayB = c.TaxiwayA,
            BearingA = c.BearingB,
            BearingB = c.BearingA,
            TangentA = c.TangentB,
            TangentB = c.TangentA,
            PinRangeA = c.PinRangeB,
            PinRangeB = c.PinRangeA,
            ArmPathA = c.ArmPathB,
            ArmPathB = c.ArmPathA,
        };

    // The draft's entry keyed exactly on a report row's corner, or null.
    private static CornerFilletOverride? EntryOf(AirportEditorWindow window, FilletCornerReport row)
    {
        var keyed = new CornerFilletOverride(
            row.ApexLat,
            row.ApexLon,
            row.TaxiwayA!.Trim().ToUpperInvariant(),
            row.TaxiwayB!.Trim().ToUpperInvariant(),
            row.BearingA!.Value,
            row.BearingB!.Value,
            Suppress: false,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );
        return window.ViewModel.FilletDraft.Entries.FirstOrDefault(e => e.HasSameKey(keyed));
    }

    // A validation run on the real generator, or one that throws once the test says the check fails.
    private static Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>> RealOrFailingWork(Func<bool> fail) =>
        (target, _) =>
        {
            if (fail())
            {
                throw new InvalidOperationException("the check broke");
            }

            var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: []);
            AirportMapValidationResult result = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
            return Task.FromResult(new AirportEditorValidationOutcome(result, null));
        };

    // A checkout folder for Write sidecar, and where it writes OAK's sidecar.
    private static (string Checkout, string Sidecar) NewCheckout()
    {
        string checkout = Path.Combine(Path.GetTempPath(), "yaat-fillet-checkout-" + Guid.NewGuid().ToString("N"));
        string sidecar = Path.Combine(checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports", "oak.json");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(checkout).FullName, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        return (checkout, sidecar);
    }

    // The selected corner as the Fillet layer draws it, with the probes made so far.
    private static AirportEditorFilletCorner SelectedDrawn(AirportEditorViewModel vm) =>
        Assert.Single(AirportEditorFilletOverlay.Of(vm.FilletReport, vm.SelectedCorner, vm.ForceProbes)!.Corners, c => c.Key == vm.SelectedCorner);

    // OAK's RAMP/RAMP hairpin nearest taxiway B1, which a force cannot build: forced, its two tangent cuts fall on one point.
    private static Func<FilletCornerReport, bool> RampHairpinNearB1(AirportEditorWindow window)
    {
        MapPosition[] b1 =
        [
            .. window
                .ViewModel.Document!.Features.Where(f => (f.FeatureType == "taxiway") && (AirportEditorScene.NameOf(f) == "B1"))
                .SelectMany(f => f.Coordinates),
        ];
        FilletCornerReport nearest = window
            .ViewModel.FilletReport.Corners.Where(c =>
                (c.TaxiwayA == "RAMP") && (c.TaxiwayB == "RAMP") && (c.SkipReason == FilletSkipReason.NearHairpin)
            )
            .MinBy(c => b1.Min(p => Math.Pow(p.Lat - c.ApexLat, 2) + Math.Pow((p.Lon - c.ApexLon) * Math.Cos(c.ApexLat * Math.PI / 180), 2)))!;
        return c => c == nearest;
    }

    // A built corner with both tangent points and a pin range on both arms wide enough to drag in.
    private static bool IsDraggable(FilletCornerReport c) =>
        (c.Outcome == FilletCornerOutcome.Built)
        && (c.TangentA is not null)
        && (c.TangentB is not null)
        && (c.PinRangeA is { } a)
        && (a.MaxFt - a.MinFt > 60)
        && (c.PinRangeB is { } b)
        && (b.MaxFt - b.MinFt > 60)
        && (AirportEditorCornerKey.Of(c) is not null);

    // The draggable corner whose arm A bends where a drag along the arm's first bearing falls farthest short of its path, and
    // a whole-foot distance halfway along the leg past the bend, inside arm A's pin range.
    private static (FilletCornerReport Corner, double TargetFt) BentArmTarget(FilletReport report)
    {
        (FilletCornerReport Corner, double TargetFt, double ShortFt) best = report
            .Corners.Where(IsDraggable)
            .Select(c => (Corner: c, TargetFt: PastBendFt(c)))
            .Where(x => x.TargetFt is not null)
            .Select(x => (x.Corner, TargetFt: x.TargetFt!.Value, ShortFt: StraightShortfallFt(x.Corner, x.TargetFt!.Value)))
            .MaxBy(x => x.ShortFt);
        Assert.True(best.ShortFt > 3.0, $"no bent arm A where a straight drag falls 3 ft short (best {best.ShortFt} ft)");
        return (best.Corner, best.TargetFt);
    }

    // Halfway along the leg past arm A's first bend, whole feet, when that is 3 ft or more past the bend and inside the range.
    private static double? PastBendFt(FilletCornerReport c)
    {
        if ((c.ArmPathA is not { Count: >= 3 } path) || (c.PinRangeA is not { } range))
        {
            return null;
        }

        double target = Math.Round((path[1].DistanceFt + Math.Min(path[2].DistanceFt, range.MaxFt)) / 2.0);
        return ((target >= (path[1].DistanceFt + 3.0)) && (target >= range.MinFt) && (target <= range.MaxFt)) ? target : null;
    }

    // How far short of a distance along arm A's path the point there lies along arm A's first bearing, feet.
    private static double StraightShortfallFt(FilletCornerReport c, double feet)
    {
        var apex = new LatLon(c.ApexLat, c.ApexLon);
        LatLon at = FilletArmPath.PointAt(c.ArmPathA!, feet);
        double offRad = (GeoMath.BearingTo(apex, at) - c.BearingA!.Value) * Math.PI / 180.0;
        return feet - (GeoMath.DistanceNm(apex, at) * GeoMath.FeetPerNm * Math.Cos(offRad));
    }

    // A whole-foot distance inside the range, a quarter or three quarters along it, whichever is farther from the handle.
    private static double TargetOn(FilletPinRange range, double fromFt)
    {
        double near = Math.Round(range.MinFt + ((range.MaxFt - range.MinFt) * 0.25));
        double far = Math.Round(range.MinFt + ((range.MaxFt - range.MinFt) * 0.75));
        return Math.Abs(near - fromFt) > Math.Abs(far - fromFt) ? near : far;
    }

    // Enters Fillet mode and selects the first corner of the report the predicate takes, centred on the canvas.
    private static FilletCornerReport Select(AirportEditorWindow window, Func<FilletCornerReport, bool> pick)
    {
        FilletCornerReport corner = window.ViewModel.FilletReport.Corners.First(pick);
        window.ViewModel.PickMode(AirportEditorMode.Fillet);
        window.ViewModel.SelectCorner(AirportEditorCornerKey.Of(corner));
        MainWindowHost.Pump();
        MapCanvasOf(window).CenterOn(new LatLon(corner.ApexLat, corner.ApexLon));
        MainWindowHost.Pump();
        Assert.NotNull(window.ViewModel.SelectedCorner);
        return corner;
    }

    // Where arm A's handle is, and where the given distance along arm A's path is, in window coordinates.
    private static (Point From, Point To) DragPoints(AirportEditorWindow window, FilletCornerReport corner, double toFt)
    {
        AirportEditorCanvas canvas = MapCanvasOf(window);
        SKPoint from = AirportEditorCornerPick.Screen(canvas.Viewport, new LatLon(corner.TangentA!.Lat, corner.TangentA.Lon));
        LatLon target = FilletArmPath.PointAt(corner.ArmPathA!, toFt);
        SKPoint to = AirportEditorCornerPick.Screen(canvas.Viewport, target);
        return (canvas.TranslatePoint(new Point(from.X, from.Y), window)!.Value, canvas.TranslatePoint(new Point(to.X, to.Y), window)!.Value);
    }

    // Presses on arm A's handle, moves to the given distance along arm A, and releases there.
    private static void Drag(AirportEditorWindow window, FilletCornerReport corner, double toFt)
    {
        (Point from, Point to) = DragPoints(window, corner, toFt);
        window.MouseMove(from);
        MainWindowHost.Pump();
        window.MouseDown(from, MouseButton.Left);
        MainWindowHost.Pump();
        window.MouseMove(to);
        MainWindowHost.Pump();
        window.MouseUp(to, MouseButton.Left);
        MainWindowHost.Pump();
    }

    private static AirportEditorCanvas MapCanvasOf(AirportEditorWindow window) => window.FindControl<AirportEditorCanvas>("MapCanvas")!;

    private static AirportEditorWindow NewWindow() => NewWindow(null);

    private static AirportEditorWindow NewWindow(
        Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>>? work
    ) => NewWindow(work, new OakPrompts());

    private static AirportEditorWindow NewWindow(
        Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>>? work,
        OakPrompts prompts
    )
    {
        var downloader = new AirportLayoutDownloader();
        var window = new AirportEditorWindow(
            new UserPreferences(),
            _ => new AirportEditorViewModel(new AirportMapSourceLoader(downloader), prompts, NoAirportImagery.Instance, null)
            {
                ValidationWork = work,
            },
            onTileArrived => new UsgsImageryTileCache(
                new NoTiles(),
                Path.Combine(Path.GetTempPath(), "yaat-tiles-" + Guid.NewGuid().ToString("N")),
                TimeProvider.System,
                action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
                onTileArrived
            )
        );
        window.Closed += (_, _) => downloader.Dispose();
        window.Width = 1100;
        window.Height = 700;
        return window;
    }

    private static async Task ShowAndOpenOakAsync(AirportEditorWindow window)
    {
        window.Show();
        window.ViewModel.ShowImagery = false;
        MainWindowHost.Pump();
        await window.ViewModel.OpenFilePathAsync(OakPath);
        MainWindowHost.Pump();
        await window.ViewModel.ValidationLoad;
        MainWindowHost.Pump();
        Assert.NotEmpty(window.ViewModel.FilletReport.Corners);
    }

    // USGS answers nothing: imagery is off for these windows.
    private sealed class NoTiles : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    // Every prompt is cancelled but the unwritten-sidecar question, answered with SidecarChoice: the tests open the map by path.
    private sealed class OakPrompts : IAirportEditorPrompts
    {
        public UnsavedSidecarChoice SidecarChoice { get; set; } = UnsavedSidecarChoice.Discard;

        public Task<string?> PickExportFileAsync(string suggestedPath) => Task.FromResult<string?>(null);

        public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments) =>
            Task.FromResult(MapOverwriteChoice.Cancel);

        public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName) => Task.FromResult(UnsavedMapChoice.Discard);

        public Task<string?> AskAirportIdAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickMapFolderAsync() => Task.FromResult<string?>(null);

        public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing) => Task.FromResult(SidecarChoice);
    }
}
