using System.Globalization;
using Xunit;
using Yaat.Client.Views;

namespace Yaat.Client.Tests;

public sealed class RoomMemberLabelsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MemberCount_NamesTheCount_AndOnlyOneIsSingular(int count)
    {
        string label = Convert(RoomMemberLabels.MemberCount, count);

        Assert.StartsWith($"{count} ", label, StringComparison.Ordinal);
        Assert.Equal(count != 1, label.EndsWith('s'));
    }

    [Fact]
    public void ActiveState_NeverShowsTheRawValue()
    {
        string active = Convert(RoomMemberLabels.ActiveState, true);
        string inactive = Convert(RoomMemberLabels.ActiveState, false);

        Assert.NotEqual(active, inactive);
        Assert.DoesNotContain("True", active, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("False", inactive, StringComparison.OrdinalIgnoreCase);
    }

    private static string Convert(Avalonia.Data.Converters.IValueConverter converter, object value) =>
        Assert.IsType<string>(converter.Convert(value, typeof(string), null, CultureInfo.InvariantCulture));
}
