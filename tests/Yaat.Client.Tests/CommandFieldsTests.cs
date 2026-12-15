using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// Coverage for <see cref="CommandFields"/>: the favorite fields a loaded favorite declares, the spans they stand at, and
/// what leaving the current field does to the text.
/// </summary>
public class CommandFieldsTests
{
    private const string TwoFields = "CTO 315, CM &alt; AT 1500 TL 114; DCT TTE &fix";

    private static CommandFields FieldsFor(string favoriteText) => CommandFields.Empty.WithNames(CommandFields.NamesIn(favoriteText));

    private static CommandFieldSpan Span(string text, string token)
    {
        int start = text.IndexOf(token, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{token}' not in '{text}'");
        return new CommandFieldSpan(start, token.Length, token[1..]);
    }

    [Fact]
    public void Unfilled_ReportsAltThenFix_WithExactSpans()
    {
        CommandFields fields = FieldsFor(TwoFields);

        IReadOnlyList<CommandFieldSpan> spans = fields.Unfilled(TwoFields);

        Assert.Equal([new CommandFieldSpan(12, 4, "alt"), new CommandFieldSpan(42, 4, "fix")], spans);
    }

    [Fact]
    public void LeaveCurrent_AfterTyping050AtAlt_KeepsTheRest_AndNextIsFix()
    {
        CommandFields fields = FieldsFor(TwoFields);
        CommandFieldSpan alt = fields.FirstUnfilled(TwoFields)!.Value;
        CommandFields selected = fields.Select(TwoFields, alt);
        string typed = string.Concat(TwoFields.AsSpan(0, alt.Start), "050", TwoFields.AsSpan(alt.End));

        CommandFieldLeave left = selected.LeaveCurrent(typed, alt.End);

        const string expected = "CTO 315, CM 050; AT 1500 TL 114; DCT TTE &fix";
        Assert.Equal(expected, left.Text);
        Assert.Equal(alt.Start + 3, left.FieldEnd);
        CommandFieldSpan next = left.Fields.NextUnfilled(left.Text, left.FieldEnd)!.Value;
        Assert.Equal(Span(expected, "&fix"), next);
    }

    [Fact]
    public void LeaveCurrent_WithBlankAlt_PutsAltBack_AndNextIsFix()
    {
        CommandFields fields = FieldsFor(TwoFields);
        CommandFieldSpan alt = fields.FirstUnfilled(TwoFields)!.Value;
        CommandFields selected = fields.Select(TwoFields, alt);
        string blanked = string.Concat(TwoFields.AsSpan(0, alt.Start), TwoFields.AsSpan(alt.End));

        CommandFieldLeave left = selected.LeaveCurrent(blanked, alt.Start);

        Assert.Equal(TwoFields, left.Text);
        CommandFieldSpan next = left.Fields.NextUnfilled(left.Text, left.FieldEnd)!.Value;
        Assert.Equal(Span(TwoFields, "&fix"), next);
    }

    [Fact]
    public void LeaveCurrent_FillingOneOfTwoSameNames_ReplacesBoth()
    {
        const string favorite = "CM &a; CFIX SUNOL &A";
        CommandFields fields = FieldsFor(favorite);
        CommandFieldSpan first = fields.FirstUnfilled(favorite)!.Value;
        Assert.Equal(new CommandFieldSpan(3, 2, "a"), first);
        CommandFields selected = fields.Select(favorite, first);
        string typed = string.Concat(favorite.AsSpan(0, first.Start), "080", favorite.AsSpan(first.End));

        CommandFieldLeave left = selected.LeaveCurrent(typed, first.End);

        Assert.Equal("CM 080; CFIX SUNOL 080", left.Text);
        Assert.Null(left.Fields.FirstUnfilled(left.Text));
    }

    [Fact]
    public void LeaveCurrent_WhenTextAroundWasEdited_RewritesNothing()
    {
        CommandFields fields = FieldsFor(TwoFields);
        CommandFieldSpan alt = fields.FirstUnfilled(TwoFields)!.Value;
        CommandFields selected = fields.Select(TwoFields, alt);
        string edited = "UAL123 " + TwoFields;

        CommandFieldLeave left = selected.LeaveCurrent(edited, alt.Start + 7);

        Assert.Equal(edited, left.Text);
        Assert.Null(left.Fields.Current);
    }

    [Fact]
    public void NextUnfilled_AfterTheLastField_WrapsToTheFirst()
    {
        CommandFields fields = FieldsFor("A &a B &b");

        Assert.Equal(new CommandFieldSpan(2, 2, "a"), fields.NextUnfilled("A &a B &b", 0));
        Assert.Equal(new CommandFieldSpan(7, 2, "b"), fields.NextUnfilled("A &a B &b", 4));
        Assert.Equal(new CommandFieldSpan(2, 2, "a"), fields.NextUnfilled("A &a B &b", 9));
    }

    [Fact]
    public void NamesAndUnfilled_IgnoreDollarSlots_BareAmpersands_AndSpacedNames()
    {
        Assert.Empty(CommandFields.NamesIn("CM $1"));
        Assert.Empty(CommandFields.NamesIn("CM &"));
        Assert.Empty(CommandFields.NamesIn("CM & alt"));
        CommandFields one = CommandFields.Empty.WithNames(["1"]);
        Assert.Empty(one.Unfilled("CM $1"));
        Assert.Empty(one.Unfilled("CM & alt"));
        Assert.Empty(one.Unfilled("CM &"));
    }

    [Fact]
    public void Unfilled_IgnoresNamesThatWereNotKept()
    {
        CommandFields fields = CommandFields.Empty.WithNames(["alt"]);

        Assert.False(fields.HasUnfilled("CM &x"));
        Assert.Empty(fields.Unfilled("CM &x"));
    }

    [Fact]
    public void PositionalAndNamedSlots_AreBothFields()
    {
        const string text = "FH &1, CM &hdg";

        Assert.Equal(["1", "hdg"], CommandFields.NamesIn(text));
        CommandFields fields = FieldsFor(text);
        Assert.Equal([new CommandFieldSpan(3, 2, "1"), new CommandFieldSpan(10, 4, "hdg")], fields.Unfilled(text));
    }

    [Fact]
    public void NextUnfilled_TouchingFields_ReturnsTheFieldStartingAtTheIndex()
    {
        const string text = "T&deg&dir";
        CommandFields fields = FieldsFor(text);
        CommandFieldSpan deg = fields.FirstUnfilled(text)!.Value;
        Assert.Equal(new CommandFieldSpan(1, 4, "deg"), deg);

        CommandFieldLeave left = fields.Select(text, deg).LeaveCurrent(text, 3);

        Assert.Equal(new CommandFieldSpan(5, 4, "dir"), left.Fields.NextUnfilled(left.Text, left.CaretIndex));
        Assert.Equal(new CommandFieldSpan(0, 2, "a"), CommandFields.Empty.WithNames(["a"]).FirstUnfilled("&a"));
    }

    [Fact]
    public void LeaveCurrent_MapsTheCaretBeforeInsideAndAfterTheField()
    {
        const string text = "A &a; B &b; C &c";
        CommandFields fields = FieldsFor(text);
        CommandFieldSpan a = fields.FirstUnfilled(text)!.Value;
        CommandFields selected = fields.Select(text, a);

        Assert.Equal(1, selected.LeaveCurrent(text, 1).CaretIndex);
        Assert.Equal(4, selected.LeaveCurrent(text, 2).CaretIndex);
        Assert.Equal(4, selected.LeaveCurrent(text, 3).CaretIndex);
        Assert.Equal(4, selected.LeaveCurrent(text, 4).CaretIndex);
        Assert.Equal(6, selected.LeaveCurrent(text, 6).CaretIndex);

        CommandFieldLeave insideB = selected.LeaveCurrent(text, 9);
        Assert.Equal("c", insideB.Fields.NextUnfilled(insideB.Text, insideB.CaretIndex)!.Value.Name);
    }

    [Fact]
    public void LeaveCurrent_CaretMovesWithASameNameReplacementAheadOfIt()
    {
        const string favorite = "CM &a; CFIX &A; B &b";
        CommandFields fields = FieldsFor(favorite);
        CommandFields selected = fields.Select(favorite, fields.FirstUnfilled(favorite)!.Value);
        const string typed = "CM 080; CFIX &A; B &b";

        CommandFieldLeave after = selected.LeaveCurrent(typed, 16);

        Assert.Equal("CM 080; CFIX 080; B &b", after.Text);
        Assert.Equal(17, after.CaretIndex);
        Assert.Equal(6, after.FieldEnd);

        const string two = "CM &a; CFIX &A";
        CommandFields twoFields = FieldsFor(two);
        CommandFieldSpan second = new(12, 2, "A");
        const string typedSecond = "CM &a; CFIX 080";

        CommandFieldLeave before = twoFields.Select(two, second).LeaveCurrent(typedSecond, 8);

        Assert.Equal("CM 080; CFIX 080", before.Text);
        Assert.Equal(9, before.CaretIndex);
    }

    [Fact]
    public void LeaveCurrent_WhenTextAfterWasEdited_RewritesNothing()
    {
        string edited = TwoFields + " EXTRA";
        CommandFields fields = FieldsFor(TwoFields);
        CommandFieldSpan alt = fields.FirstUnfilled(TwoFields)!.Value;
        CommandFields selected = fields.Select(TwoFields, alt);

        CommandFieldLeave left = selected.LeaveCurrent(edited, 20);

        Assert.Equal(edited, left.Text);
        Assert.Equal(20, left.CaretIndex);
        Assert.Null(left.Fields.Current);
    }
}
