using System.Collections.ObjectModel;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests;

/// <summary>
/// The EAPP argument dropdown on real navigation data: every runway end at the destination is offered as a visual
/// approach (<c>VIS28R</c>) after the published CIFP approaches, and no other approach command gains them.
/// </summary>
public class ArgumentSuggesterExpectApproachTests
{
    private const string Airport = "KOAK";
    private const int MaxSuggestions = 20;
    private const string VisualDescription = "Visual approach";

    private static ObservableCollection<SuggestionItem> Suggest(string text)
    {
        var scheme = CommandScheme.Default();
        CommandInputParseResult? parsed = CommandInputController.ParseCommandInput(text, text.Length, scheme);
        Assert.NotNull(parsed);

        var aircraft = new AircraftModel { Destination = Airport };
        var suggestions = new ObservableCollection<SuggestionItem>();
        ArgumentSuggester.TryAddArgumentSuggestions(
            parsed,
            text,
            targetAircraft: aircraft,
            aircraft: [aircraft],
            suggestions,
            primaryAirportId: Airport,
            taxiwayNames: [],
            spotNames: [],
            standNames: [],
            maxSuggestions: MaxSuggestions
        );
        return suggestions;
    }

    private static bool IsVisual(SuggestionItem item) => item.Text.StartsWith("VIS", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every runway end at KOAK in the committed navdata, each as its visual approach id.</summary>
    private static readonly string[] ExpectedVisualIds = ["VIS10L", "VIS28R", "VIS10R", "VIS28L", "VIS12", "VIS30", "VIS15", "VIS33"];

    [Fact]
    public void VisualPrefix_OffersEveryRunwayEndsVisualApproach_AndNoCifp()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("EAPP VIS");

        Assert.Contains(suggestions, s => s.Text == "VIS28R");
        Assert.Contains(suggestions, s => s.Text == "VIS30");
        Assert.Equal(ExpectedVisualIds.Order(StringComparer.Ordinal), suggestions.Select(s => s.Text).Order(StringComparer.Ordinal));
        Assert.All(suggestions, s => Assert.Equal(SuggestionKind.Command, s.Kind));
        Assert.All(suggestions, s => Assert.Equal(VisualDescription, s.Description));
        Assert.All(suggestions, s => Assert.StartsWith("EAPP " + s.Text, s.InsertText));
        Assert.All(suggestions, s => Assert.Equal(s.InsertText.Length, s.CaretAfterInsert));
    }

    [Fact]
    public void VisualPrefixWithRunwayNumber_NarrowsToThatRunwaysEnds()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("EAPP VIS28");

        Assert.Equal(["VIS28L", "VIS28R"], suggestions.Select(s => s.Text).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CifpPrefix_OffersTheApproachAndNoVisual()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("EAPP I28");

        Assert.Contains(suggestions, s => s.Text == "I28R");
        Assert.DoesNotContain(suggestions, IsVisual);
    }

    [Fact]
    public void EmptyPartial_OffersCifpApproachesFirst_ThenVisuals_Capped()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("EAPP ");

        Assert.True(suggestions.Count <= MaxSuggestions);
        Assert.Contains(suggestions, IsVisual);
        Assert.Contains(suggestions, s => !IsVisual(s));

        int lastCifpIndex = suggestions.Select((s, index) => (s, index)).Where(x => !IsVisual(x.s)).Max(x => x.index);
        int firstVisualIndex = suggestions.Select((s, index) => (s, index)).Where(x => IsVisual(x.s)).Min(x => x.index);
        Assert.True(firstVisualIndex > lastCifpIndex);
    }

    [Fact]
    public void OverridePrefix_VisualPrefix_KeepsThePrefixInEveryInsert()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("** UAL1 EAPP VIS");

        Assert.Contains(suggestions, s => s.Text == "VIS28R");
        Assert.All(suggestions, s => Assert.StartsWith("** UAL1 EAPP VIS", s.InsertText));
        Assert.All(suggestions, s => Assert.Equal(s.InsertText.Length, s.CaretAfterInsert));
    }

    [Fact]
    public void ClearedApproach_OffersNoVisual()
    {
        TestVnasData.EnsureInitialized();

        ObservableCollection<SuggestionItem> suggestions = Suggest("CAPP VIS");

        Assert.DoesNotContain(suggestions, IsVisual);
    }
}
