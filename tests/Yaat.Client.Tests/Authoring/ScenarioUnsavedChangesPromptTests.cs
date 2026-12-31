using MsBox.Avalonia.Dto;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;

namespace Yaat.Client.Tests.Authoring;

/// <summary>The unsaved-changes box: which button saves, which discards and which stops, for every occasion it is asked on.</summary>
public class ScenarioUnsavedChangesPromptTests
{
    [Theory]
    [InlineData(UnsavedChangesContext.Close)]
    [InlineData(UnsavedChangesContext.Export)]
    [InlineData(UnsavedChangesContext.TestInRoom)]
    [InlineData(UnsavedChangesContext.Merge)]
    [InlineData(UnsavedChangesContext.OverwriteImport)]
    public void UnsavedChangesBox_ButtonsSaveDiscardAndStopInOrder(UnsavedChangesContext context)
    {
        MessageBoxCustomParams box = ScenarioBrowserPrompts.UnsavedChangesParams("Lima", context);

        Assert.Equal(
            [UnsavedChangesChoice.Save, UnsavedChangesChoice.Discard, UnsavedChangesChoice.Cancel],
            box.ButtonDefinitions.Select(b => ScenarioBrowserPrompts.UnsavedChoiceOf(b.Name))
        );
        Assert.True(box.ButtonDefinitions.Last().IsCancel);
        Assert.Contains("Lima", box.ContentMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsavedChoiceOf_NoAnswer_Stops() => Assert.Equal(UnsavedChangesChoice.Cancel, ScenarioBrowserPrompts.UnsavedChoiceOf(""));

    [Fact]
    public void UnsavedQuestion_EachOccasionAsksItsOwn_NamingTheScenarioAndWhatDiscardDoes()
    {
        (UnsavedChangesContext Context, string Question)[] own =
        [
            (UnsavedChangesContext.Close, ScenarioBrowserPrompts.CloseQuestion("Lima")),
            (UnsavedChangesContext.OverwriteImport, ScenarioBrowserPrompts.OverwriteImportQuestion("Lima")),
            (UnsavedChangesContext.Export, ScenarioBrowserPrompts.ExportQuestion("Lima")),
            (UnsavedChangesContext.Merge, ScenarioBrowserPrompts.MergeQuestion("Lima")),
            (UnsavedChangesContext.TestInRoom, ScenarioBrowserPrompts.TestInRoomQuestion("Lima")),
        ];

        Assert.Equal(Enum.GetValues<UnsavedChangesContext>().Order(), own.Select(o => o.Context).Order());
        Assert.Equal(own.Length, own.Select(o => o.Question).Distinct(StringComparer.Ordinal).Count());
        Assert.All(own, o => Assert.Equal(o.Question, ScenarioBrowserPrompts.UnsavedQuestion("Lima", o.Context)));
        Assert.All(own, o => Assert.Contains("\"Lima\"", o.Question, StringComparison.Ordinal));
        Assert.All(own, o => Assert.Contains(ScenarioBrowserPrompts.DiscardButton, o.Question, StringComparison.Ordinal));
    }
}
