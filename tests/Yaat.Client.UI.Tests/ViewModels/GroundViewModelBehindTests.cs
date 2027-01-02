using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Ground view model's armed behind: arming names the aircraft instructed and the traffic, writes the banner and rings
/// the traffic; Esc in a Ground view showing it, the selection moving to another aircraft, either aircraft leaving the
/// world, and arming again each end or replace it.
/// </summary>
public class GroundViewModelBehindTests
{
    private const string Selected = "SWA1234";
    private const string Traffic = "UAL881";
    private const string Banner = "SWA1234 behind UAL881: right-click a destination · Esc cancels";

    [AvaloniaFact]
    public void Arming_SetsTheArmedStateTheBannerAndTheRing()
    {
        GroundViewModel ground = Armed(out _);

        Assert.Equal(new BehindArming(Selected, Traffic), ground.ArmedBehind);
        Assert.True(ground.IsBehindArmed);
        Assert.Equal(Banner, ground.BehindBanner);
        Assert.Equal(Traffic, ground.ShownScopePreview?.RingCallsign);
    }

    [AvaloniaFact]
    public void Unarmed_HasNoBannerAndNoRing()
    {
        var main = new MainViewModel(new FakeFilePickerService());

        Assert.Null(main.Ground.ArmedBehind);
        Assert.False(main.Ground.IsBehindArmed);
        Assert.Null(main.Ground.BehindBanner);
        Assert.Null(main.Ground.ShownScopePreview);
    }

    // A menu row's own preview shows while it is pointed at; the traffic's ring comes back once the row lets it go.
    [AvaloniaFact]
    public void AMenuRowsPreview_ShowsOverTheRing_UntilItIsCleared()
    {
        GroundViewModel ground = Armed(out _);
        var row = new ScopePreview("SWA9", null, null, null, null, null);

        ground.ScopePreview = row;
        Assert.Same(row, ground.ShownScopePreview);

        ground.ScopePreview = null;
        Assert.Equal(Traffic, ground.ShownScopePreview?.RingCallsign);
    }

    [AvaloniaFact]
    public void ArmingAgain_TheLastWins()
    {
        GroundViewModel ground = Armed(out _);

        ground.ArmBehind(Selected, "DAL5");

        Assert.Equal(new BehindArming(Selected, "DAL5"), ground.ArmedBehind);
        Assert.Equal("SWA1234 behind DAL5: right-click a destination · Esc cancels", ground.BehindBanner);
    }

    [AvaloniaFact]
    public void Escape_InAGroundViewShowingIt_Cancels()
    {
        GroundViewModel ground = Armed(out _);
        var view = new GroundView { DataContext = ground };
        new Window { Content = view }.ShowAndRunLayout();

        view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });

        Assert.Null(ground.ArmedBehind);
        Assert.Null(ground.BehindBanner);
        Assert.Null(ground.ShownScopePreview);
    }

    [AvaloniaFact]
    public void SelectingAnotherAircraft_Cancels()
    {
        GroundViewModel ground = Armed(out MainViewModel main);

        ground.SelectedAircraft = main.Aircraft.Single(a => a.Callsign == Traffic);

        Assert.Null(ground.ArmedBehind);
    }

    [AvaloniaFact]
    public void ClearingTheSelection_Cancels()
    {
        GroundViewModel ground = Armed(out _);

        ground.SelectedAircraft = null;

        Assert.Null(ground.ArmedBehind);
    }

    [AvaloniaFact]
    public void TheTrafficLeavingTheWorld_Cancels()
    {
        GroundViewModel ground = Armed(out MainViewModel main);

        main.OnAircraftDeleted(Traffic);
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.Null(ground.ArmedBehind);
    }

    [AvaloniaFact]
    public void TheSelectedAircraftLeavingTheWorld_Cancels()
    {
        GroundViewModel ground = Armed(out MainViewModel main);

        main.OnAircraftDeleted(Selected);
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.Null(ground.ArmedBehind);
    }

    [AvaloniaFact]
    public void AnotherAircraftLeavingTheWorld_KeepsIt()
    {
        GroundViewModel ground = Armed(out MainViewModel main);

        main.OnAircraftDeleted("DAL5");
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.Equal(new BehindArming(Selected, Traffic), ground.ArmedBehind);
    }

    /// <summary>The main view model's Ground with SWA1234 selected and armed behind UAL881, DAL5 also in the list.</summary>
    private static GroundViewModel Armed(out MainViewModel main)
    {
        main = new MainViewModel(new FakeFilePickerService());
        main.Aircraft.Clear();
        AircraftModel selected = OnGround(Selected);
        main.Aircraft.Add(selected);
        main.Aircraft.Add(OnGround(Traffic));
        main.Aircraft.Add(OnGround("DAL5"));
        main.Ground.SelectedAircraft = selected;
        main.Ground.ArmBehind(Selected, Traffic);
        return main.Ground;
    }

    private static AircraftModel OnGround(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            IsOnGround = true,
            CurrentPhase = "Taxiing",
        };
}
