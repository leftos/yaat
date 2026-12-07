using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Pins the Assign speed flyout's speeds. Every aircraft leads with <c>Resume normal speed</c> (<c>RNS</c>) and
/// <c>Final approach speed</c> (<c>RFAS</c>, noted with the filed type's approach speed rounded to the knot). An aircraft
/// with a filed type then gets every tenth knot from its approach speed rounded up through its knots ceiling — the highest
/// of its cruise, climb and descent speeds at the aircraft's altitude and the profile's FL150/FL240 climb and FL100 descent
/// knots, plus 20 kt (10 for a piston), floored to ten and capped at 250 below 10,000 ft unless the type waives the limit —
/// then, at or above FL240, the Mach rows its profile spans, each listed <c>M.78</c> and sent as <c>MACH .78</c>. An aircraft
/// with no flight plan filters by the type it flies; without any known type the knots stay 150-350.
/// </summary>
public class MenuCatalogSpeedTests
{
    private const string Callsign = "N1AA";

    /// <summary>How many rows every list leads with, before the knots rows.</summary>
    private const int LeadingRows = 2;

    /// <summary>Real aircraft data, so each type's profile, FAA record and category resolve as they do in the app.</summary>
    public MenuCatalogSpeedTests() => TestVnasData.EnsureInitialized();

    private static MenuContext Context() => TestMenuContext.Create(Callsign, "AB", null, false, VfrCommandsForIfr.None);

    private static AircraftModel Aircraft(string type, double altitude) =>
        new()
        {
            Callsign = Callsign,
            FiledAircraftType = type,
            AircraftType = type,
            Altitude = altitude,
        };

    /// <summary>The Assign speed flyout <paramref name="aircraft"/>'s entry opens, its panel built.</summary>
    private static SpeedFlyoutPanel OpenFlyout(AircraftModel aircraft, RecordingMenuHost host)
    {
        MenuItem? item = MenuCatalog.Get(MenuIds.SpeedAssign).Build(aircraft, Context(), host);
        Assert.NotNull(item);
        item.IsSubMenuOpen = true;
        return Assert.IsType<SpeedFlyoutPanel>(Assert.IsType<SpeedFlyoutHost>(Assert.Single(item.Items.OfType<MenuItem>()).Header).Child);
    }

    /// <summary>
    /// The speeds the flyout offers <paramref name="aircraft"/>, in the order it shows them: its two rows, Final approach speed with
    /// <see cref="MenuCatalog.FinalApproachKnots"/> in brackets, then <see cref="MenuCatalog.SpeedValues"/>' knots and Mach values.
    /// </summary>
    private static IReadOnlyList<string> SpeedItems(AircraftModel aircraft)
    {
        MenuCatalog.SpeedChoices choices = MenuCatalog.SpeedValues(aircraft);
        string finalApproach = (MenuCatalog.FinalApproachKnots(aircraft) is { } knots) ? $"Final approach speed ({knots})" : "Final approach speed";
        return
        [
            "Resume normal speed",
            finalApproach,
            .. choices.Knots.Select(knots => $"{knots}"),
            .. choices.MachHundredths.Select(SpeedFlyout.MachLabel),
        ];
    }

    /// <summary>The flyout's chips show <see cref="MenuCatalog.SpeedValues"/>' values, the knots then the Mach labels, in order.</summary>
    [AvaloniaFact]
    public void FlyoutChips_ShowTheSpeedValues()
    {
        AircraftModel aircraft = Aircraft("B738", 35_000);
        SpeedFlyoutPanel panel = OpenFlyout(aircraft, new RecordingMenuHost(""));

        Assert.Equal(
            [.. SpeedItems(aircraft).Skip(LeadingRows)],
            [.. panel.KnotChips.Concat(panel.MachChips).Select(chip => chip.Content as string ?? "")]
        );
        Assert.Equal("144 kt", panel.FinalApproachNote.Text);
    }

    private static IReadOnlyList<string> SpeedItems(string type, double altitude) => SpeedItems(Aircraft(type, altitude));

    /// <summary>The two rows every Assign speed list leads with.</summary>
    private static string[] Leading(string finalApproachSpeedLabel) => ["Resume normal speed", finalApproachSpeedLabel];

    /// <summary>Every tenth knot from <paramref name="first"/> through <paramref name="last"/>, as the popup lists them.</summary>
    private static string[] Tens(int first, int last) => [.. Enumerable.Range(first / 10, ((last - first) / 10) + 1).Select(tens => $"{tens * 10}")];

    /// <summary>B738: ACD Vref 144 floors the knots at 150; 290 (its FL150/FL240 climb and FL100 descent knots) + 20 is 310,
    /// which the top Mach row M.81 (IAS 275.7) floors down to 270; the spanned Mach values are 0.78 (final climb and initial
    /// descent) and the cruise TAS 460 at FL348 as M.797, so the rows run M.74 (0.78 - 0.04) through M.81 (0.797 + 0.01, on
    /// the hundredth). The two leading rows come first, then the knots, then the Mach rows.</summary>
    [AvaloniaFact]
    public void B738_AtFl350_ListsMachRowsFromM74ToM81() =>
        Assert.Equal(
            [.. Leading("Final approach speed (144)"), .. Tens(150, 270), "M.74", "M.75", "M.76", "M.77", "M.78", "M.79", "M.80", "M.81"],
            SpeedItems("B738", 35_000)
        );

    /// <summary>B738 at 5,000 ft: below 10,000 ft the 250 kt limit caps the ceiling, and no Mach rows are listed below FL240.</summary>
    [AvaloniaFact]
    public void B738_At5000Ft_KnotsFromRoundedUpApproachTo250_NoMach() =>
        Assert.Equal([.. Leading("Final approach speed (144)"), .. Tens(150, 250)], SpeedItems("B738", 5_000));

    /// <summary>The knots stop at 270, the top Mach row's own IAS floored to ten, four rows short of the 310 the schedule alone gives.</summary>
    [AvaloniaFact]
    public void B738_AtFl350_KnotsCappedAtTheTopMachRowsIas()
    {
        IReadOnlyList<string> items = SpeedItems("B738", 35_000);
        string[] knots = [.. items.Skip(LeadingRows).TakeWhile(text => !text.StartsWith('M'))];

        Assert.Equal(Tens(150, 270), knots);
        Assert.Equal(275.7, WindInterpolator.MachToIas(0.81, 35_000), 1);
    }

    /// <summary>C172: ACD Vref 62 floors the knots at 70; the highest value in play is its own FL100 descent knot 120, and
    /// the piston margin makes that 130, which the light-piston class's Vmo 126 floors to 120. No Mach rows.</summary>
    [AvaloniaFact]
    public void C172_At3000Ft_FloorAndPistonMargin() =>
        Assert.Equal([.. Leading("Final approach speed (62)"), .. Tens(70, 120)], SpeedItems("C172", 3_000));

    /// <summary>A pop-up C172 with no flight plan filters by the type it flies, as an aircraft with a filed C172 does, and
    /// never from the 150-350 list.</summary>
    [AvaloniaFact]
    public void NoFlightPlanC172_ListsItsOwnRange_NotThe150To350()
    {
        var popup = new AircraftModel
        {
            Callsign = Callsign,
            AircraftType = "C172",
            FiledAircraftType = "",
            Altitude = 3_000,
        };

        Assert.Equal(SpeedItems(Aircraft("C172", 3_000)), SpeedItems(popup));
        Assert.True(MenuCatalog.SpeedValues(popup).Knots.Max() < 350, "a C172 pop-up is offered knots past 349");
    }

    /// <summary>The type a no-plan aircraft flies is judged by its bare designator: <c>H/B763/L</c> is a B763, not an unknown
    /// type, so its rows are the filed B763's own.</summary>
    [AvaloniaFact]
    public void NoFlightPlanPrefixedType_IsJudgedByItsBareDesignator()
    {
        var popup = new AircraftModel
        {
            Callsign = Callsign,
            AircraftType = "H/B763/L",
            FiledAircraftType = "",
            Altitude = 3_000,
        };

        Assert.Equal(SpeedItems(Aircraft("B763", 3_000)), SpeedItems(popup));
    }

    /// <summary>DH8D flies its DH8C sibling's profile with its own descent speeds merged on, which carries no Mach value, so
    /// FL250 gives knots only: ACD Vref 125 floors them at 130, and the highest value in play is the DH8D override's FL100
    /// descent knot 250 (DH8D keeps it; DH8C's own is 233) + 20, which its Mmo 0.60 (248.4 KIAS at FL250) floors to 240.</summary>
    [AvaloniaFact]
    public void Turboprop_AtFl250_ListsKnotsOnly() =>
        Assert.Equal([.. Leading("Final approach speed (125)"), .. Tens(130, 240)], SpeedItems("DH8D", 25_000));

    /// <summary>A388 has no profile and no sibling, so a jet's Mach rows come from the jet category baseline: 0.74 for the
    /// final climb and initial descent speeds and the baseline cruise TAS 440 at FL350 as M.763, spanning M.70 through M.77.
    /// The knots fall to the jet category default speed + 20, and end at 290 because the top Mach row M.77 itself is 291.4
    /// KIAS at FL300, which floors to ten below the 300 the schedule gives.</summary>
    [AvaloniaFact]
    public void UnprofiledJet_AtFl300_ListsTheJetBaselineMachRows() =>
        Assert.Equal(
            [.. Leading("Final approach speed (138)"), .. Tens(140, 290), "M.70", "M.71", "M.72", "M.73", "M.74", "M.75", "M.76", "M.77"],
            SpeedItems("A388", 30_000)
        );

    [AvaloniaFact]
    public void MachRow_SendsMachCommand_KnotsRowSendsSpd()
    {
        var machHost = new RecordingMenuHost("");
        Click(OpenFlyout(Aircraft("B738", 35_000), machHost).MachChip("M.78"));

        Assert.Equal([(Callsign, "MACH .78", "AB")], machHost.Sent);

        var knotsHost = new RecordingMenuHost("");
        Click(OpenFlyout(Aircraft("B738", 35_000), knotsHost).KnotChip(250));

        Assert.Equal([(Callsign, "SPD 250", "AB")], knotsHost.Sent);
    }

    [AvaloniaFact]
    public void PickingResumeNormalSpeed_SendsRns()
    {
        var host = new RecordingMenuHost("");
        Click(OpenFlyout(Aircraft("B738", 35_000), host).ResumeRow);

        Assert.Equal([(Callsign, "RNS", "AB")], host.Sent);
    }

    [AvaloniaFact]
    public void PickingFinalApproachSpeed_SendsRfas()
    {
        var host = new RecordingMenuHost("");
        Click(OpenFlyout(Aircraft("B738", 35_000), host).FinalApproachRow);

        Assert.Equal([(Callsign, "RFAS", "AB")], host.Sent);
    }

    /// <summary>F16 waives 14 CFR 91.117, so 5,000 ft does not cap its list at 250: ACD Vref 160 floors the knots, and its
    /// FL100 descent knot 350 (its own cruise TAS 495 resolving to ~249 KIAS at FL425, and 300 kt climb knots, are lower)
    /// plus the 20 kt margin leaves the ceiling at 370.</summary>
    [AvaloniaFact]
    public void WaivedType_Below10000Ft_KeepsItsCeilingAbove250() =>
        Assert.Equal([.. Leading("Final approach speed (160)"), .. Tens(160, 370)], SpeedItems("F16", 5_000));

    /// <summary>
    /// DH8C's Vmo is 243 (its override), under the 250 its schedule ceiling gives at 15,000 ft (its FL100 descent knot 233 +
    /// 20, floored to ten): the pilot refuses a speed past its maximum, so no knots chip above it is offered.
    /// </summary>
    [AvaloniaFact]
    public void TypeWhoseVmoIsBelowTheScheduleCeiling_OffersNoKnotsPastIt()
    {
        double max = AircraftPerformance.MaxOperatingIasKts("DH8C", 15_000)!.Value;

        IReadOnlyList<int> knots = MenuCatalog.SpeedValues(Aircraft("DH8C", 15_000)).Knots;

        Assert.NotEmpty(knots);
        Assert.True(knots[^1] <= max, $"DH8C at 15,000 ft is offered {knots[^1]} kt, past its {max:F1} kt maximum");
    }

    /// <summary>
    /// A Mach past the type's Mmo is refused, so no Mach chip above it is offered, though the rows otherwise reach 0.92: C560 and
    /// C56X (the business-jet class's Mmo 0.755) span to M.76, and GLF5 (Mmo 0.885 from its override) to M.86. E145
    /// (Mmo 0.78) is a type whose rows already stop short of it.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("C560")]
    [InlineData("C56X")]
    [InlineData("GLF5")]
    [InlineData("E145")]
    public void TypeWhoseMmoIsBelowTheRowMaximum_OffersNoMachPastIt(string type)
    {
        double mmo = AircraftPerformance.MaxOperatingMach(type)!.Value;
        Assert.True(mmo < 0.92, $"{type}'s Mmo {mmo} is not below the 0.92 row maximum");

        IReadOnlyList<int> machs = MenuCatalog.SpeedValues(Aircraft(type, 35_000)).MachHundredths;

        Assert.NotEmpty(machs);
        Assert.True(machs[^1] / 100.0 <= mmo, $"{type} at FL350 is offered M.{machs[^1]}, past its Mmo {mmo}");
    }

    /// <summary>
    /// DH8D (Vmo 286, Mmo 0.60) at FL250 cleared down to 15,000 ft: a speed past Mmo's IAS at FL250 but within its limit at
    /// 15,000 ft is one the pilot accepts (and the cap holds until it is flyable), so it is offered, as it is not without the
    /// clearance.
    /// </summary>
    [AvaloniaFact]
    public void SpeedFlyableOnlyAtTheAssignedAltitude_IsOffered()
    {
        double maxHere = AircraftPerformance.MaxOperatingIasKts("DH8D", 25_000)!.Value;
        double maxThere = AircraftPerformance.MaxOperatingIasKts("DH8D", 15_000)!.Value;
        AircraftModel cleared = Aircraft("DH8D", 25_000);
        cleared.AssignedAltitude = 15_000;

        IReadOnlyList<int> knots = MenuCatalog.SpeedValues(cleared).Knots;
        IReadOnlyList<int> uncleared = MenuCatalog.SpeedValues(Aircraft("DH8D", 25_000)).Knots;

        Assert.True(knots[^1] > maxHere, $"cleared to 15,000 ft the top chip is {knots[^1]} kt, not past the {maxHere:F1} kt FL250 maximum");
        Assert.True(knots[^1] <= maxThere, $"the top chip {knots[^1]} kt is past the {maxThere:F1} kt maximum at 15,000 ft");
        Assert.True(uncleared[^1] <= maxHere, $"with no clearance the top chip {uncleared[^1]} kt is past the {maxHere:F1} kt FL250 maximum");
    }

    /// <summary>
    /// A Mach row past the type's maximum here but flyable at its assigned altitude is one the pilot accepts, so it is offered
    /// cleared there and not otherwise. BE40 at FL250 cleared to FL370: its top rows' IAS at FL250 is past its maximum there
    /// but within its schedule's knots ceiling, which is what lets such a row reach the Mach check at all.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("BE40")]
    public void MachRowFlyableOnlyAtTheAssignedAltitude_IsOffered(string type)
    {
        AircraftModel cleared = Aircraft(type, 25_000);
        cleared.AssignedAltitude = 37_000;

        IReadOnlyList<int> withClearance = MenuCatalog.SpeedValues(cleared).MachHundredths;
        IReadOnlyList<int> without = MenuCatalog.SpeedValues(Aircraft(type, 25_000)).MachHundredths;

        int[] onlyThere = [.. withClearance.Where(h => !AircraftPerformance.IsMachFlyableAt(type, h / 100.0, 25_000))];
        Assert.NotEmpty(onlyThere);
        Assert.All(onlyThere, h => Assert.True(AircraftPerformance.IsMachFlyableAt(type, h / 100.0, 37_000), $"M.{h} unflyable at FL370"));
        Assert.All(onlyThere, h => Assert.DoesNotContain(h, without));
    }

    private static void Click(Button target) => target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void NoFiledType_ListsTheLeadingRowsThen150To350() =>
        Assert.Equal([.. Leading("Final approach speed"), .. Tens(150, 350)], SpeedItems(new AircraftModel { Callsign = Callsign }));
}
