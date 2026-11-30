using Xunit;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>The setup the Scope test classes share: a main view model with its nav data loaded, and a Scope opened over it.</summary>
internal static class ScopeTestFixture
{
    /// <summary>A main view model with a fake file picker, once its nav data has loaded.</summary>
    public static async Task<MainViewModel> MainAsync()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        await main.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        return main;
    }

    /// <summary>An open Scope with no viewer and no store (the STARS profile at 40 NM), and the main view model it was opened on.</summary>
    public static async Task<(MainViewModel Main, ScopeViewModel Scope)> OpenScopeAsync()
    {
        MainViewModel main = await MainAsync();
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        return (main, scope);
    }

    /// <summary>
    /// Gives the room of <paramref name="main"/> the profile whose look is <paramref name="templateId"/>: none for STARS while
    /// the room has no profile (it draws the STARS look already), else the Stars, Eram or Mixed profile picked by hand; the
    /// EuroScope look is the Stars profile picked by hand with the EuroScope datablock, set as a pref-set load sets it, so no
    /// test leaves a saved datablock pick behind.
    /// </summary>
    public static void PickLook(MainViewModel main, string templateId)
    {
        main.SetScopeDatablockFromPrefSet(templateId == ScopeTemplates.EuroScopeId ? ScopeDatablockKind.EuroScope : ScopeDatablockKind.Default);
        if ((templateId == ScopeTemplates.StarsId) && (main.ScopeProfile is null))
        {
            return;
        }

        main.PickScopeProfileByHand(
            templateId switch
            {
                ScopeTemplates.StarsId or ScopeTemplates.EuroScopeId => ScopeProfileKind.Stars,
                ScopeTemplates.EramId => ScopeProfileKind.Eram,
                ScopeTemplates.MixedId => ScopeProfileKind.Mixed,
                _ => throw new ArgumentException($"No profile draws template '{templateId}'.", nameof(templateId)),
            }
        );
    }

    /// <summary>An airborne B738 at <paramref name="altitudeFt"/> over the Bay Area, added to the traffic the scope draws.</summary>
    public static AircraftModel AddAircraft(MainViewModel main, string callsign, double altitudeFt)
    {
        var ac = new AircraftModel
        {
            Callsign = callsign,
            AircraftType = "B738",
            FiledAircraftType = "B738",
            FlightRules = "IFR",
            TransponderMode = "C",
            Altitude = altitudeFt,
            GroundSpeed = 250,
            Position = new LatLon(37.7, -122.2),
        };
        main.Aircraft.Add(ac);
        return ac;
    }
}
