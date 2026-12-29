using System.Globalization;
using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>The words do not change with the machine's culture, one whose minus sign differs included.</summary>
public class CultureTests
{
    [Fact]
    public void SpellersAndCompact_UnderSwedishCulture_ReadAsInTheInvariantCulture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        var swedish = CultureInfo.GetCultureInfo("sv-SE");
        Assert.NotEqual("-", swedish.NumberFormat.NegativeSign);
        CultureInfo.CurrentCulture = swedish;
        try
        {
            AssertNumbers();
            AssertNamesAndCompact();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static void AssertNumbers()
    {
        Assert.Equal("-5", NumberWords.Digits(-5, 0));
        Assert.Equal("-5", NumberWords.Degrees(-5));
        Assert.Equal("-5", NumberWords.Speed(-5));
        Assert.Equal("-5", NumberWords.SpeedGroup(-5));
        Assert.Equal("two seven zero", NumberWords.HeadingDigits(-90));
        Assert.Equal("-1 point five", NumberWords.Miles(-0.5));
        Assert.Equal("point five zero", NumberWords.Mach(-0.5));
        Assert.Equal("- one point five", NumberWords.Frequency(-0.5));
        Assert.Equal("", NumberWords.Altitude(-100));
        Assert.Equal("", NumberWords.AltitudeGroup(-100));
        Assert.Equal("", NumberWords.FlightNumberDigits(-1));
        Assert.Equal("", NumberWords.FlightNumberPaired(-1));
        Assert.Equal("twenty one", NumberWords.Cardinal(21));
        Assert.Equal("one two five point three five", NumberWords.Frequency(125.35));
        Assert.Equal("point seven eight", NumberWords.Mach(0.78));
    }

    private static void AssertNamesAndCompact()
    {
        Assert.Equal("two eight right", NameWords.Runway("28R"));
        Assert.Equal("bravo six", NameWords.Taxiway("B6"));
        Assert.Equal("bravo one two", NameWords.DestinationName("B12", "gate"));
        Assert.Equal("i-r five thirty one", NameWords.MilitaryRoute("IR531"));
        Assert.Equal("8R", Compact.Runway("08r"));
        Assert.Equal("270", Compact.Heading(-90));
        Assert.Equal("", Compact.Altitude(-100));
        Assert.Equal("FL180", Compact.Altitude(18000));
    }
}
