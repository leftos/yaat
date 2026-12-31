using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>Dialogs say why a button is grayed, warn what a taken name does, and count one of a thing in the singular.</summary>
public class DialogTextTests
{
    private static void AssertSaysWhy(Button button)
    {
        Assert.False(button.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(button));
        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string));
    }

    [AvaloniaFact]
    public void LiveSessionStart_WithNothingPicked_SaysWhatItNeeds()
    {
        var window = new LiveSessionWindow(new UserPreferences(), LiveSessionSources.For(null, []));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            AssertSaysWhy(window.FindControl<Button>("StartButton")!);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void BugReport_SaysWhatItNeeds_OnlyWhileGrayed()
    {
        var window = new FileBugReportDialog(false);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Button ok = window.FindControl<Button>("OkButton")!;
            AssertSaysWhy(ok);

            window.FindControl<TextBox>("TitleTextBox")!.Text = "title";
            window.FindControl<TextBox>("WhatHappenedTextBox")!.Text = "happened";
            Dispatcher.UIThread.RunJobs();

            Assert.True(ok.IsEnabled);
            Assert.Null(ToolTip.GetTip(ok));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TakenLayoutName_ReadsDifferentlyForARenameThanForASave()
    {
        string save = StatusFor(renames: false);
        string rename = StatusFor(renames: true);

        Assert.Contains("Taken", save);
        Assert.Contains("Taken", rename);
        Assert.NotEqual(save, rename);
    }

    [Theory]
    [InlineData("SmallPlus", "Small+")]
    [InlineData("Small", "Small")]
    public void GeneratorWeight_IsShownByName(string stored, string shown) =>
        Assert.Equal(shown, ArrivalGeneratorsEditorWindow.WeightNameConverter.Convert(stored, typeof(string), null, CultureInfo.InvariantCulture));

    private static string StatusFor(bool renames)
    {
        var dialog = new SaveLayoutDialog(["Taken"], null, renames);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            dialog.FindControl<TextBox>("NameTextBox")!.Text = "Taken";
            Dispatcher.UIThread.RunJobs();
            return dialog.FindControl<TextBlock>("StatusText")!.Text ?? "";
        }
        finally
        {
            dialog.Close();
        }
    }
}
