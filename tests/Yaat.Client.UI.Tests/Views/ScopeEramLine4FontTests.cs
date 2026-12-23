using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// ERAM's FONT LINE 4 on the Scope's view model: stepped within CRC's -2 to 0, leaving the FDB, LDB and RDB sizes, and riding
/// the pref set, left out of it at the defaults.
/// </summary>
public class ScopeEramLine4FontTests
{
    [AvaloniaFact]
    public void StepEramLine4FontSize_StaysWithinMinusTwoToZero_AndLeavesTheOtherSizes()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.EramFontSizes = new EramFontSizes(2, 3, 2);

        scope.StepEramLine4FontSize(1);
        Assert.Equal(0, scope.EramFontSizes.Line4);

        scope.StepEramLine4FontSize(-1);
        Assert.Equal(-1, scope.EramFontSizes.Line4);

        scope.StepEramLine4FontSize(-5);
        Assert.Equal(-2, scope.EramFontSizes.Line4);
        Assert.Equal(new EramFontSizes(2, 3, 2) { Line4 = -2 }, scope.EramFontSizes);

        scope.StepEramLine4FontSize(2);
        Assert.Equal(new EramFontSizes(2, 3, 2), scope.EramFontSizes);
    }

    [AvaloniaFact]
    public void Line4_RidesThePrefSet()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);

        scope.StepEramLine4FontSize(-1);
        ScopePrefSet saved = scope.CapturePrefSet("LINE4");
        scope.EramFontSizes = EramFontSizes.Default;
        scope.ApplyPrefSet(saved);

        Assert.Equal(EramFontSizes.Default with { Line4 = -1 }, saved.EramFontSizes);
        Assert.Equal(-1, scope.EramFontSizes.Line4);
    }
}
