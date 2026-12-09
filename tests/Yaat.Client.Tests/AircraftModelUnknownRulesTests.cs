using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim;

namespace Yaat.Client.Tests;

/// <summary>
/// Pins how the client model reads Unknown (SWIM) flight rules (YAAT-3615): an unowned live-traffic shadow with Unknown rules is
/// an unlinked shadow, the list and info labels say "UNK", the filed altitude is the plain (non-VFR) kind, and Unknown rules
/// are neither VFR nor IFR to the command menus.
/// </summary>
public class AircraftModelUnknownRulesTests
{
    private static AircraftModel Shadow(string rules, string? owner)
    {
        return new AircraftModel
        {
            Callsign = "SKW5501",
            FiledAircraftType = "CRJ9",
            FlightRules = rules,
            Owner = owner,
            IsLiveTraffic = true,
        };
    }

    [Theory]
    [InlineData("UNKNOWN", null, true, true)]
    [InlineData("unknown", "", true, true)]
    [InlineData("UNKNOWN", "OAK_12_CTR", true, false)]
    [InlineData("VFR", null, true, false)]
    [InlineData("IFR", null, true, false)]
    [InlineData("UNKNOWN", null, false, false)]
    public void IsUnlinkedShadow_OnlyForAnUnownedUnknownRulesShadow(string rules, string? owner, bool liveTraffic, bool expected)
    {
        AircraftModel ac = Shadow(rules, owner);
        ac.IsLiveTraffic = liveTraffic;

        Assert.Equal(expected, ac.IsUnlinkedShadow);
    }

    [Theory]
    [InlineData(nameof(AircraftModel.Owner))]
    [InlineData(nameof(AircraftModel.FlightRules))]
    [InlineData(nameof(AircraftModel.IsLiveTraffic))]
    public void IsUnlinkedShadow_IsRaised_WhenAnInputChanges(string input)
    {
        AircraftModel ac = Shadow("UNKNOWN", null);
        var raised = new List<string?>();
        ac.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        switch (input)
        {
            case nameof(AircraftModel.Owner):
                ac.Owner = "OAK_12_CTR";
                break;
            case nameof(AircraftModel.FlightRules):
                ac.FlightRules = "VFR";
                break;
            default:
                ac.IsLiveTraffic = false;
                break;
        }

        Assert.Contains(nameof(AircraftModel.IsUnlinkedShadow), raised);
        Assert.False(ac.IsUnlinkedShadow);
    }

    [Fact]
    public void FlightPlanDisplay_LabelsUnknownRulesUnk()
    {
        AircraftModel ac = Shadow("UNKNOWN", null);

        Assert.StartsWith("UNK CRJ9", ac.FlightPlanDisplay, StringComparison.Ordinal);
        Assert.Equal("UNKNOWN", ac.FlightRules);
    }

    [Fact]
    public void FlightPlanDisplay_OtpStillWinsOverUnknown()
    {
        AircraftModel ac = Shadow("UNKNOWN", null);
        ac.IsVfrOnTop = true;

        Assert.StartsWith("OTP CRJ9", ac.FlightPlanDisplay, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UNKNOWN", "UNK")]
    [InlineData("unknown", "UNK")]
    [InlineData("IFR", "IFR")]
    [InlineData("VFR", "VFR")]
    [InlineData("SVFR", "SVFR")]
    public void FlightRulesDisplay_ShowsUnkForUnknown_AndEveryOtherValueAsIs(string rules, string expected) =>
        Assert.Equal(expected, Shadow(rules, null).FlightRulesDisplay);

    [Fact]
    public void FlightRulesDisplay_IsRaised_WhenFlightRulesChange()
    {
        AircraftModel ac = Shadow("IFR", null);
        var raised = new List<string?>();
        ac.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        ac.FlightRules = "UNKNOWN";

        Assert.Contains(nameof(AircraftModel.FlightRulesDisplay), raised);
    }

    [Fact]
    public void UnknownRules_WithAFiledAltitude_IsThePlainKind()
    {
        AircraftModel ac = Shadow("UNKNOWN", null);
        ac.CruiseAltitude = 11000;

        Assert.Equal(FlightPlanAltitude.Format(PlannedAltitude.Ifr(11000)), ac.CruiseAltitudeDisplay);
        Assert.Null(ac.FiledVfrCruiseFeet);
    }

    [Fact]
    public void UnknownRules_WithNoFiledAltitude_IsNone()
    {
        AircraftModel ac = Shadow("UNKNOWN", null);

        Assert.Equal(FlightPlanAltitude.Format(PlannedAltitude.None), ac.CruiseAltitudeDisplay);
    }

    [Fact]
    public void UnknownRules_AreNeitherVfrNorIfr_ToTheCommandMenus()
    {
        AircraftModel ac = Shadow("UNKNOWN", null);

        Assert.False(AircraftCommandApplicability.IsVfr(ac));
        Assert.False(AircraftCommandApplicability.IsIfr(ac));
    }
}
