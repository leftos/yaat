using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The room's NEXRAD picture on the Scope: a NexradChanged push decodes off the UI thread into <c>MainViewModel.Nexrad</c>, a
/// null image clears it, leaving the room clears it, and the Scope canvas follows it; the ERAM NEXRAD levels
/// (<c>ScopeViewModel.NexradLevels</c>) open at CRC's 3, reach the canvas and ride the pref set.
/// </summary>
public class ScopeNexradTests
{
    private static readonly NexradChangedDto Feed = new(Png(), North: 37.02, South: 36.98, West: -122.04, East: -121.96);

    [AvaloniaFact]
    public async Task NexradChanged_DecodesThePicture_AndANullImageClearsIt()
    {
        var main = new MainViewModel(new FakeFilePickerService());

        await Decoded(main.OnNexradChanged(Feed));

        Assert.NotNull(main.Nexrad);
        Assert.Equal(new NexradBounds(37.02, 36.98, -122.04, -121.96), main.Nexrad.Bounds);
        Assert.Equal(NexradLevel.Extreme, main.Nexrad.LevelAt(0, 0));

        await Decoded(main.OnNexradChanged(Feed with { Image = null }));

        Assert.Null(main.Nexrad);
    }

    // A decode still running when the room is left lands after the exit's clear, and is dropped.
    [AvaloniaFact]
    public async Task LeavingTheRoomDuringADecode_DropsTheDecodedPicture()
    {
        var main = new MainViewModel(new FakeFilePickerService());

        Task decode = main.OnNexradChanged(Feed);
        main.ClearRoomState();
        await Decoded(decode);

        Assert.Null(main.Nexrad);
    }

    [AvaloniaFact]
    public void LeaveRoom_ClearsThePicture()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.ApplyNexrad(NexradPicture.FromDto(Feed));
        Assert.NotNull(main.Nexrad);

        main.ClearRoomState();

        Assert.Null(main.Nexrad);
    }

    [AvaloniaFact]
    public void TheCanvas_FollowsThePicture_AndTheLevels()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = ShowScope();
        try
        {
            Assert.Equal(3, view.Canvas.NexradLevels);
            var picture = NexradPicture.FromDto(Feed);

            main.ApplyNexrad(picture);
            scope.NexradLevels = 1;
            Settle(window);

            Assert.Same(picture, view.Canvas.Nexrad);
            Assert.Equal(1, view.Canvas.NexradLevels);

            main.ClearRoomState();
            Settle(window);

            Assert.Null(view.Canvas.Nexrad);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void NexradLevels_OpenAtThree_AndRideThePrefSet()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        Assert.Equal(3, scope.NexradLevels);

        scope.NexradLevels = 1;
        ScopePrefSet saved = scope.CapturePrefSet("WX");
        scope.NexradLevels = 3;
        scope.ApplyPrefSet(saved);

        Assert.Equal(1, saved.NexradLevels);
        Assert.Equal(1, scope.NexradLevels);
    }

    [AvaloniaFact]
    public void ThreeIsSavedAsNull_AndASetWithoutLevelsAppliesThree()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        ScopePrefSet saved = scope.CapturePrefSet("WX");
        scope.NexradLevels = 0;

        scope.ApplyPrefSet(saved);

        Assert.Null(saved.NexradLevels);
        Assert.Equal(3, scope.NexradLevels);
    }

    [AvaloniaFact]
    public void APrefSetsOutOfRangeLevels_KeepTheCurrentOnes()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.NexradLevels = 2;

        scope.ApplyPrefSet(scope.CapturePrefSet("WX") with { NexradLevels = 7 });

        Assert.Equal(2, scope.NexradLevels);
    }

    // A 1-pixel NEXRAD PNG of CRC's first extreme colour.
    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.SetPixel(0, 0, new SKColor(0xFF, 0x88, 0x00, 0xFF));
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // The decode ends once it has posted its result to the UI thread; running the UI jobs then publishes it.
    private static async Task Decoded(Task decode)
    {
        await HangGuard.AwaitOrHangAsync(decode, "the NEXRAD decode");
        Dispatcher.UIThread.RunJobs();
    }

    private static (MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window) ShowScope()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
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

    private static void Close(Window window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
