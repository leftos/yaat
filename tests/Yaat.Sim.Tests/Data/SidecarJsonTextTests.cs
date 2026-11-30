using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <see cref="SidecarJsonText.WithValues"/>: a value replaced in place, a key appended after the last value, and a key
/// removed with its separator, every other byte kept.
/// </summary>
public sealed class SidecarJsonTextTests
{
    private const string ThreeKeys = "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}\n";

    [Fact]
    public void RemoveFirstKey_KeepsTheRest() => Assert.Equal("{\n  \"b\": 2,\n  \"c\": 3\n}\n", With(ThreeKeys, ("a", null)));

    [Fact]
    public void RemoveMiddleKey_KeepsTheRest() => Assert.Equal("{\n  \"a\": 1,\n  \"c\": 3\n}\n", With(ThreeKeys, ("b", null)));

    [Fact]
    public void RemoveLastKey_KeepsTheRest() => Assert.Equal("{\n  \"a\": 1,\n  \"b\": 2\n}\n", With(ThreeKeys, ("c", null)));

    [Fact]
    public void RemoveFirstAndLastKeys_KeepsTheMiddle() => Assert.Equal("{\n  \"b\": 2\n}\n", With(ThreeKeys, ("a", null), ("c", null)));

    [Fact]
    public void RemoveFirstTwoKeys_KeepsTheLast() => Assert.Equal("{\n  \"c\": 3\n}\n", With(ThreeKeys, ("a", null), ("b", null)));

    [Fact]
    public void RemoveLastTwoKeys_KeepsTheFirst() => Assert.Equal("{\n  \"a\": 1\n}\n", With(ThreeKeys, ("b", null), ("c", null)));

    [Fact]
    public void RemoveEveryKey_LeavesAnEmptyObject() => Assert.Equal("{\n}\n", With(ThreeKeys, ("a", null), ("b", null), ("c", null)));

    [Fact]
    public void RemoveOnlyKeyAndAppend_LeavesOnlyTheAppended() =>
        Assert.Equal("{\n  \"d\": 4\n}\n", With("{\n  \"a\": 1\n}\n", ("a", null), ("d", "4")));

    [Fact]
    public void RemoveOnlyKey_LeavesAnEmptyObject() => Assert.Equal("{\n}\n", With("{\n  \"a\": 1\n}\n", ("a", null)));

    [Fact]
    public void RemoveFirstKey_Crlf_KeepsCrlf()
    {
        string text = ThreeKeys.Replace("\n", "\r\n", StringComparison.Ordinal);

        Assert.Equal("{\r\n  \"b\": 2,\r\n  \"c\": 3\r\n}\r\n", With(text, ("a", null)));
    }

    [Fact]
    public void ReplaceValue_ChangesOnlyItsBytes() => Assert.Equal("{\n  \"a\": 1,\n  \"b\": [1],\n  \"c\": 3\n}\n", With(ThreeKeys, ("b", "[1]")));

    [Fact]
    public void AppendKey_AfterTheLastValue() => Assert.Equal("{\n  \"a\": 1,\n  \"d\": 4\n}\n", With("{\n  \"a\": 1\n}\n", ("d", "4")));

    [Fact]
    public void RemoveAbsentKey_LeavesTheTextUnchanged() => Assert.Equal(ThreeKeys, With(ThreeKeys, ("z", null)));

    private static string With(string text, params (string Key, string? Value)[] values) => SidecarJsonText.Parse(text, null).WithValues(values);
}
