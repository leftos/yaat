using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests;

public sealed class CommandInputSuggestionTests : IDisposable
{
    private static readonly CommandScheme Scheme = CommandScheme.Default();

    private readonly IDisposable _navData = NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting());

    public void Dispose() => _navData.Dispose();

    private static AircraftModel Ac(string callsign) => new() { Callsign = callsign };

    private static CommandInputController Controller() => new() { NavDbReady = false };

    [Fact]
    public void NoCallsignPrefix_UnknownFirstToken_OffersNoVerbsAtTheSecondToken()
    {
        CommandInputController console = Controller();
        CommandInputController preset = new() { AllowsCallsignPrefix = false };

        console.UpdateSuggestions("XYZ F", "XYZ F".Length, [], Scheme);
        preset.UpdateSuggestions("XYZ F", "XYZ F".Length, [], Scheme);

        // The console reads XYZ as a callsign and offers verbs after it; a preset box has no callsign to read.
        Assert.Contains(console.Suggestions, s => s.Kind == SuggestionKind.Command);
        Assert.DoesNotContain(preset.Suggestions, s => s.Kind == SuggestionKind.Command);
    }

    [Fact]
    public void NoCallsignPrefix_TargetIsTheSelectedAircraft()
    {
        CommandInputController controller = new() { AllowsCallsignPrefix = false };
        var listed = new AircraftModel { Callsign = "UAL1", NavigationRoute = ["BRIXX"] };
        var selected = new AircraftModel { Callsign = "N123", NavigationRoute = ["BDEGA"] };

        controller.UpdateSuggestions("UAL1 DCT B", "UAL1 DCT B".Length, [listed], Scheme, selected);

        var routeFixes = controller.Suggestions.Where(s => s.Kind == SuggestionKind.RouteFix).Select(s => s.Text).ToList();
        Assert.Contains("BDEGA", routeFixes);
        Assert.DoesNotContain("BRIXX", routeFixes);
    }

    [Fact]
    public void Follow_TrailingSpace_ShowsAllCallsigns()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456"), Ac("UAL900")];

        controller.UpdateSuggestions("FOLLOW ", "FOLLOW ".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Equal(3, controller.Suggestions.Count);
        Assert.All(controller.Suggestions, s => Assert.Equal(SuggestionKind.Callsign, s.Kind));
        Assert.Contains(controller.Suggestions, s => s.Text == "AAL1234");
        Assert.Contains(controller.Suggestions, s => s.Text == "SWA456");
        Assert.Contains(controller.Suggestions, s => s.Text == "UAL900");
    }

    /// <summary>The side first, each once, then the callsigns.</summary>
    [Theory]
    [InlineData("KEEP ", "L,R")]
    [InlineData("KEEP L ", "AAL1234,SWA456")]
    [InlineData("KEEP r ", "AAL1234,SWA456")]
    public void Keep_OffersTheSideThenTheCallsigns(string text, string expected)
    {
        CommandInputController controller = Controller();

        controller.UpdateSuggestions(text, text.Length, [Ac("AAL1234"), Ac("SWA456")], Scheme);

        Assert.Equal(expected.Split(','), controller.Suggestions.Select(s => s.Text));
    }

    [Fact]
    public void Follow_PartialArg_FiltersBySubstring()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456"), Ac("UAL900")];

        controller.UpdateSuggestions("FOLLOW AA", "FOLLOW AA".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("AAL1234", controller.Suggestions[0].Text);
        Assert.Equal(SuggestionKind.Callsign, controller.Suggestions[0].Kind);
    }

    [Fact]
    public void Followg_PartialArg_FiltersBySubstring()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("FOLLOWG SW", "FOLLOWG SW".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("SWA456", controller.Suggestions[0].Text);
    }

    [Fact]
    public void Rtis_TrailingSpace_ShowsAllCallsigns()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("RTIS ", "RTIS ".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        // RPO callsign form offers every callsign; the VFR landmark form also offers the OVER keyword.
        var callsigns = controller.Suggestions.Where(s => s.Kind == SuggestionKind.Callsign).Select(s => s.Text).ToList();
        Assert.Equal(2, callsigns.Count);
        Assert.Contains("AAL1234", callsigns);
        Assert.Contains("SWA456", callsigns);
        Assert.Contains(controller.Suggestions, s => s.Text == "OVER");
    }

    [Fact]
    public void Rtisf_PartialArg_FiltersBySubstring()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("RTISF AA", "RTISF AA".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("AAL1234", controller.Suggestions[0].Text);
    }

    [Fact]
    public void CvaFollow_TrailingSpace_ShowsCallsigns()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("CVA 28R LEFT FOLLOW ", "CVA 28R LEFT FOLLOW ".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Equal(2, controller.Suggestions.Count);
        Assert.All(controller.Suggestions, s => Assert.Equal(SuggestionKind.Callsign, s.Kind));
    }

    [Fact]
    public void CvaFollow_PartialCallsign_FiltersBySubstring()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("CVA 28R FOLLOW AA", "CVA 28R FOLLOW AA".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("AAL1234", controller.Suggestions[0].Text);
    }

    [Fact]
    public void CvaRunwayPosition_NoCallsignFlyout()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("CVA ", "CVA ".Length, aircraft, Scheme);

        // Runway autocomplete needs NavigationDatabase; without it we just expect no callsign suggestions.
        Assert.DoesNotContain(controller.Suggestions, s => s.Kind == SuggestionKind.Callsign);
    }

    [Fact]
    public void FlyHeading_NoCallsignFlyout()
    {
        // Sanity: non-callsign commands must not spontaneously produce callsign suggestions.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        controller.UpdateSuggestions("FH ", "FH ".Length, aircraft, Scheme);

        Assert.DoesNotContain(controller.Suggestions, s => s.Kind == SuggestionKind.Callsign);
    }

    // --- AT condition fix suggestions (nav route inclusion + airport ordering) ---

    [Fact]
    public void At_TrailingSpace_IncludesNavigationRouteFixBeforeAirports()
    {
        // The selected aircraft is navigating direct to a visual fix. The AT condition
        // suggestions must list that fix first, then destination, then departure.
        CommandInputController controller = Controller();
        var selected = new AircraftModel
        {
            Callsign = "N428KK",
            Departure = "KCCR",
            Destination = "KSJC",
            NavigationRoute = ["VPCOL"],
        };
        IReadOnlyCollection<AircraftModel> aircraft = [selected];

        controller.UpdateSuggestions("AT ", "AT ".Length, aircraft, Scheme, selected);

        var texts = controller.Suggestions.Select(s => s.Text).ToList();
        Assert.Equal(["VPCOL", "KSJC", "KCCR"], texts);
    }

    [Fact]
    public void At_LeadingCallsign_UsesTypedAircraftNotRadarSelection()
    {
        // The user types the callsign of N428KK (which is navigating direct to VPCOL) but
        // has a different aircraft selected on the radar. The AT suggestions must come from
        // the typed aircraft, not the radar selection.
        CommandInputController controller = Controller();
        var commanded = new AircraftModel
        {
            Callsign = "N428KK",
            Departure = "KCCR",
            Destination = "KSJC",
            NavigationRoute = ["VPCOL"],
        };
        var radarSelected = new AircraftModel
        {
            Callsign = "N172SP",
            Departure = "KOAK",
            Destination = "KSQL",
        };
        IReadOnlyCollection<AircraftModel> aircraft = [commanded, radarSelected];

        controller.UpdateSuggestions("N428KK AT ", "N428KK AT ".Length, aircraft, Scheme, radarSelected);

        var texts = controller.Suggestions.Select(s => s.Text).ToList();
        Assert.Equal(["VPCOL", "KSJC", "KCCR"], texts);
    }

    [Fact]
    public void At_EmptyNavRoute_ShowsDestinationThenDeparture()
    {
        // After the aircraft sequences past its fix the nav route empties; only the
        // airports remain — destination first.
        CommandInputController controller = Controller();
        var selected = new AircraftModel
        {
            Callsign = "N428KK",
            Departure = "KCCR",
            Destination = "KSJC",
        };
        IReadOnlyCollection<AircraftModel> aircraft = [selected];

        controller.UpdateSuggestions("AT ", "AT ".Length, aircraft, Scheme, selected);

        var texts = controller.Suggestions.Select(s => s.Text).ToList();
        Assert.Equal(["KSJC", "KCCR"], texts);
    }

    // --- Cursor-aware tests ---

    [Fact]
    public void Caret_OnFirstArg_FiltersCallsignsByTheWholeWord()
    {
        // "FOLLOW AAL" with caret at 9 (between the second A and the L). AA55 holds "AA" but not the whole word "AAL".
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("AA55")];

        string text = "FOLLOW AAL";
        controller.UpdateSuggestions(text, 9, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("AAL1234", controller.Suggestions[0].Text);
    }

    [Fact]
    public void Caret_OnFirstArg_AcceptingSuggestion_PreservesSuffix()
    {
        // "FOLLOW AA D5L" with caret at 9 (in middle of "AA"). Accept "AAL1234"; suffix "D5L" preserved.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        string text = "FOLLOW AA D5L";
        controller.UpdateSuggestions(text, 9, aircraft, Scheme);
        Assert.True(controller.IsSuggestionsVisible);
        controller.SelectedSuggestionIndex = 0;
        (string Text, int Caret)? accepted = controller.AcceptSuggestion();

        Assert.NotNull(accepted);
        Assert.Equal("FOLLOW AAL1234 D5L", accepted.Value.Text);
        Assert.Equal("FOLLOW AAL1234".Length + 1, accepted.Value.Caret);
    }

    private static List<string> ListedCallsigns(CommandInputController controller) =>
        [.. controller.Suggestions.Where(s => s.Kind == SuggestionKind.Callsign).Select(s => s.Text)];

    [Fact]
    public void Caret_TypedInFrontOfACallsign_ListsOnlyTheWholeWordsMatch()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("ASA999"), Ac("ASA1225"), Ac("UAL1225")];

        controller.UpdateSuggestions("asa1225 cross 19r", 3, aircraft, Scheme);

        Assert.Equal(["ASA1225"], ListedCallsigns(controller));
        Assert.Equal(0, controller.SelectedSuggestionIndex);
        Assert.Equal("ASA1225 cross 19r", controller.AcceptSuggestion()?.Text);
    }

    [Theory]
    [InlineData("GIVEWAY asa1225", "GIVEWAY ASA1225 ")]
    [InlineData("FOLLOW asa1225", "FOLLOW ASA1225 ")]
    [InlineData("CVA 28R FOLLOW asa1225", "CVA 28R FOLLOW ASA1225 ")]
    [InlineData("RTIS asa1225", "RTIS ASA1225 ")]
    public void Caret_TypedInFrontOfACallsignArgument_ListsOnlyTheWholeWordsMatch(string text, string expected)
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("ASA999"), Ac("ASA1225"), Ac("UAL1225")];

        controller.UpdateSuggestions(text, text.IndexOf("asa", StringComparison.Ordinal) + 3, aircraft, Scheme);

        Assert.Equal(["ASA1225"], ListedCallsigns(controller));
        Assert.Equal(0, controller.SelectedSuggestionIndex);
        Assert.Equal(expected, controller.AcceptSuggestion()?.Text);
    }

    [Fact]
    public void Caret_InsideAPartialCallsign_ListsEveryMatchOfTheWholeWord()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("ASA999"), Ac("ASA1225"), Ac("ASA1230")];

        controller.UpdateSuggestions("asa12 cross 19r", 3, aircraft, Scheme);

        Assert.Equal(["ASA1225", "ASA1230"], ListedCallsigns(controller));
    }

    [Fact]
    public void Caret_AtTheStartOfACallsign_OpensNoList()
    {
        CommandInputController controller = Controller();

        controller.UpdateSuggestions("asa1225 cross 19r", 0, [Ac("ASA1225")], Scheme);

        Assert.False(controller.IsSuggestionsVisible);
    }

    [Fact]
    public void Caret_InAWordThatMatchesNoCallsign_ListsNoCallsign()
    {
        CommandInputController controller = Controller();

        controller.UpdateSuggestions("xyz1225 cross 19r", 3, [Ac("ASA999"), Ac("ASA1225"), Ac("UAL1225")], Scheme);

        Assert.Empty(ListedCallsigns(controller));
    }

    [Theory]
    [InlineData("ual1225", 3)]
    [InlineData("ual1225 fh270", 3)]
    [InlineData("fh270", 2)]
    public void Caret_InAFirstWordThatMatchesNothing_ListsAndHighlightsNothing(string text, int caret)
    {
        CommandInputController controller = Controller();

        controller.UpdateSuggestions(text, caret, [Ac("UAL999"), Ac("ASA1225")], Scheme);

        Assert.Empty(controller.Suggestions.Select(s => s.Text));
        Assert.Equal(-1, controller.SelectedSuggestionIndex);
        Assert.False(controller.IsSuggestionsVisible);
    }

    [Fact]
    public void Caret_InsideACompleteVerb_StillLeadsWithThatVerb()
    {
        CommandInputController controller = Controller();

        controller.UpdateSuggestions("TB", 1, [Ac("UAL999")], Scheme);

        Assert.Equal(0, controller.SelectedSuggestionIndex);
        Assert.Equal("TB ", controller.AcceptSuggestion()?.Text);
    }

    [Theory]
    [InlineData("asa122 cross 19r", "ASA122 cross 19r")]
    [InlineData("FOLLOW asa122", "FOLLOW ASA122 ")]
    public void AnExactCallsign_IsListedBeforeThoseThatOnlyContainIt(string text, string expected)
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("ASA1225"), Ac("ASA122"), Ac("ASA1226")];

        controller.UpdateSuggestions(text, text.IndexOf("asa", StringComparison.Ordinal) + 3, aircraft, Scheme);

        Assert.Equal(["ASA122", "ASA1225", "ASA1226"], ListedCallsigns(controller));
        Assert.Equal(expected, controller.AcceptSuggestion()?.Text);
    }

    [Fact]
    public void Caret_TypedInFrontOfACallsignAfterTheOverridePrefix_ListsOnlyTheWholeWordsMatch()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("ASA999"), Ac("ASA1225"), Ac("UAL1225")];

        controller.UpdateSuggestions("** asa1225 cross 19r", "** asa".Length, aircraft, Scheme);

        Assert.Equal(["ASA1225"], ListedCallsigns(controller));
        Assert.Equal("** ASA1225 cross 19r", controller.AcceptSuggestion()?.Text);
    }

    [Fact]
    public void AcceptSuggestion_AtEnd_AppendsTrailingSpace()
    {
        // "FOLLOW AA" with caret at end. Accept "AAL1234" → "FOLLOW AAL1234 ", caret at 15.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        string text = "FOLLOW AA";
        controller.UpdateSuggestions(text, text.Length, aircraft, Scheme);
        Assert.True(controller.IsSuggestionsVisible);
        controller.SelectedSuggestionIndex = 0;
        (string Text, int Caret)? accepted = controller.AcceptSuggestion();

        Assert.NotNull(accepted);
        Assert.Equal("FOLLOW AAL1234 ", accepted.Value.Text);
        Assert.Equal("FOLLOW AAL1234 ".Length, accepted.Value.Caret);
    }

    // --- Auto-highlight of the top suggestion ---
    // Once the user has typed a non-empty partial for the active token, the top match is
    // pre-selected (IDE-style) so Enter (with auto-expand enabled) and Tab both take the
    // visibly highlighted suggestion. An empty insertion slot stays unselected — Enter on
    // "EXT " must send bare EXT, not auto-expand to the first pattern leg.

    [Fact]
    public void TypedPartial_AutoHighlightsTopSuggestion()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("N569SX")];

        controller.UpdateSuggestions("EXT DOWN", "EXT DOWN".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("DOWNWIND", controller.Suggestions[0].Text);
        Assert.Equal(0, controller.SelectedSuggestionIndex);
    }

    [Fact]
    public void InsertionPoint_DoesNotAutoHighlight()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("N569SX")];

        controller.UpdateSuggestions("EXT ", "EXT ".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Equal(3, controller.Suggestions.Count);
        Assert.Equal(-1, controller.SelectedSuggestionIndex);
    }

    [Fact]
    public void ConditionArgPartial_AutoHighlightsTopSuggestion()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("GIVEWAY AA", "GIVEWAY AA".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Single(controller.Suggestions);
        Assert.Equal("AAL1234", controller.Suggestions[0].Text);
        Assert.Equal(0, controller.SelectedSuggestionIndex);
    }

    [Fact]
    public void ConditionArgInsertionPoint_DoesNotAutoHighlight()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("SWA456")];

        controller.UpdateSuggestions("GIVEWAY ", "GIVEWAY ".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Equal(2, controller.Suggestions.Count);
        Assert.Equal(-1, controller.SelectedSuggestionIndex);
    }

    [Fact]
    public void AutoHighlightedSuggestion_AcceptsWithoutExplicitSelection()
    {
        // The Enter accept path calls AcceptSuggestion without touching SelectedSuggestionIndex;
        // the auto-highlight alone must make it succeed.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("N569SX")];

        string text = "EXT DOWN";
        controller.UpdateSuggestions(text, text.Length, aircraft, Scheme);
        (string Text, int Caret)? accepted = controller.AcceptSuggestion();

        Assert.NotNull(accepted);
        Assert.Equal("EXT DOWNWIND ", accepted.Value.Text);
    }

    // --- Chat-prefix suppression ---
    // Chat messages can contain ',' / ';' (the command fragment separators), so a chat line like
    // "/tell him, FH 270" would otherwise have its trailing fragment parsed as a FlyHeading command.
    // The leading chat prefix must suppress autocomplete and signature help for the whole line.

    [Theory]
    [InlineData("'tell him, FH")]
    [InlineData("/tell him, FH")]
    [InlineData(">tell him, FH")]
    [InlineData("  'tell him, FH")]
    public void ChatPrefix_SuppressesSuggestions(string text)
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        controller.UpdateSuggestions(text, text.Length, aircraft, Scheme);

        Assert.False(controller.IsSuggestionsVisible);
        Assert.Empty(controller.Suggestions);
    }

    [Fact]
    public void NoChatPrefix_TrailingCommandFragment_StillSuggests()
    {
        // Sanity: the same trailing "FH" fragment DOES produce a verb suggestion without the chat
        // prefix, proving the suppression above is doing real work.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        controller.UpdateSuggestions("AAL1234, FH", "AAL1234, FH".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Contains(controller.Suggestions, s => s.Kind == SuggestionKind.Command);
    }

    [Fact]
    public void ChatPrefix_SuppressesSignatureHelp()
    {
        // "/tell him, FH 270" ends in a FlyHeading-shaped fragment, but the leading chat prefix
        // must keep signature help hidden.
        CommandInputController controller = Controller();

        controller.UpdateSignatureHelp("/tell him, FH 270", "/tell him, FH 270".Length, Scheme);

        Assert.False(controller.SignatureHelp.IsVisible);
    }

    [Fact]
    public void ChatPrefix_AppearingMidEdit_HidesAlreadyVisibleSuggestions()
    {
        // Suggestions are visible for a normal command, then the user prepends a chat prefix:
        // the next update must clear and hide them.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        controller.UpdateSuggestions("FOLLOW AA", "FOLLOW AA".Length, aircraft, Scheme);
        Assert.True(controller.IsSuggestionsVisible);

        controller.UpdateSuggestions("'FOLLOW AA", "'FOLLOW AA".Length, aircraft, Scheme);

        Assert.False(controller.IsSuggestionsVisible);
        Assert.Empty(controller.Suggestions);
    }

    [Theory]
    [InlineData("'AAL", true)]
    [InlineData("/foo", true)]
    [InlineData(">hi", true)]
    [InlineData("   >hi", true)]
    [InlineData("FH 270", false)]
    [InlineData("AAL1234", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void StartsWithChatPrefix_DetectsLeadingPrefix(string text, bool expected) =>
        Assert.Equal(expected, CommandInputController.StartsWithChatPrefix(text));

    [Fact]
    public void Caret_InMiddleOfFirstToken_SuggestsCallsignsAndVerbs()
    {
        // "AAL 270" with caret at 1 (inside "AAL"). User editing the callsign position.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234"), Ac("UAL900")];

        string text = "AAL 270";
        controller.UpdateSuggestions(text, 1, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        // Should include callsign suggestions matching "A" prefix
        Assert.Contains(controller.Suggestions, s => s.Kind == SuggestionKind.Callsign && s.Text == "AAL1234");
    }

    // --- "** " force-override prefix ---
    // The prefix is not command syntax: suggestions after it behave as if it were absent, and every
    // inserted line keeps it so the override still reaches the send path.

    [Fact]
    public void OverridePrefix_CallsignPartial_OffersPrefixPreservingSuggestions()
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("UAL900"), Ac("AAL1234")];

        string text = "** UAL";
        controller.UpdateSuggestions(text, text.Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Contains(controller.Suggestions, s => (s.Kind == SuggestionKind.Callsign) && (s.Text == "UAL900"));
        Assert.All(controller.Suggestions, s => Assert.StartsWith("** ", s.InsertText));
    }

    [Theory]
    [InlineData("** 'tell him, FH")]
    [InlineData("** .ff F")]
    public void OverridePrefix_ChatAndDotCommands_SuppressSuggestions(string text)
    {
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("AAL1234")];

        controller.UpdateSuggestions(text, text.Length, aircraft, Scheme);

        Assert.False(controller.IsSuggestionsVisible);
        Assert.Empty(controller.Suggestions);
    }

    [Fact]
    public void OverridePrefix_ChatPrefix_SuppressesSignatureHelp()
    {
        // "/tell him, FH 270" ends in a FlyHeading-shaped fragment; after the override prefix the leading
        // chat prefix must still keep signature help hidden.
        CommandInputController controller = Controller();

        controller.UpdateSignatureHelp("** 'tell him, FH 270", "** 'tell him, FH 270".Length, Scheme);

        Assert.False(controller.SignatureHelp.IsVisible);
    }

    [Fact]
    public void SingleToken_CompleteCommandAlias_RanksCommandAbovePartialCallsign()
    {
        // Typing the complete command "TB" (turn base) while an aircraft whose callsign contains
        // "TB" is on frequency must rank the command first, not the partial-callsign match. The
        // callsign stays available lower in the list for users who meant to select the aircraft.
        CommandInputController controller = Controller();
        IReadOnlyCollection<AircraftModel> aircraft = [Ac("N172TB")];

        controller.UpdateSuggestions("TB", "TB".Length, aircraft, Scheme);

        Assert.True(controller.IsSuggestionsVisible);
        Assert.Equal(SuggestionKind.Command, controller.Suggestions[0].Kind);
        Assert.Contains("TB", controller.Suggestions[0].Text);
        Assert.Contains(controller.Suggestions, s => s.Kind == SuggestionKind.Callsign && s.Text == "N172TB");
    }
}
