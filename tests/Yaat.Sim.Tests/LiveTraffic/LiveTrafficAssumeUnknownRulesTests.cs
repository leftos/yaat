using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.LiveTraffic;

namespace Yaat.Sim.Tests.LiveTraffic;

/// <summary>
/// <c>ASSUME</c> of a shadow whose flight rules are Unknown (the feed never said VFR or IFR) seeds it as VFR, with an
/// amber note saying so; a shadow already VFR or IFR gets no note, and the rollback of a refused auto-assume puts the
/// Unknown rules and the plain filed altitude back.
/// </summary>
public class LiveTrafficAssumeUnknownRulesTests
{
    private const string Callsign = "N123AB";
    private const string UnknownRulesNote = "Flight rules were unknown from the feed; seeded VFR";
    private static readonly LatLon EnRoute = new(37.9, -121.3);

    public LiveTrafficAssumeUnknownRulesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private const string ClassANote = "Flight rules were unknown from the feed; seeded IFR (Class A)";

    /// <summary>Level at <paramref name="altFt"/> en route (4 500 ft by default), squawking the discrete code 4521.</summary>
    private static LiveTrafficSample Level(double altFt = 4_500, double gs = 110) =>
        new(0, EnRoute.Lat, EnRoute.Lon, altFt, gs, 90, 0, LiveTrafficSource.Stars, 4521);

    private static AircraftState Shadow(AircraftFlightPlan plan, double altFt = 4_500, double gs = 110)
    {
        AircraftState ac = LiveTrafficKinematics.CreateShadow(Callsign, "C172", Level(altFt, gs), plan);
        ac.ClearToFiledAltitude();
        return ac;
    }

    private static AircraftFlightPlan FiledPlan(string rules, PlannedAltitude altitude) =>
        new()
        {
            HasFlightPlan = true,
            Departure = "KSFO",
            Destination = "KSMF",
            FlightRules = rules,
            Altitude = altitude,
        };

    private static DispatchContext Ctx(AircraftState ac) =>
        TestDispatch.Context(new Random(1), findAircraft: cs => cs == Callsign ? ac : null, listAircraft: () => [ac]);

    private static CommandResult Assume(AircraftState ac) => CommandDispatcher.Dispatch(new AssumeCommand(), ac, Ctx(ac));

    [Fact]
    public void UnknownShadow_IsSeededVfr_WithTheFiledAltitudeRekinded_AndANote()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500)));

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Contains("VFR, maintain VFR", result.Message, StringComparison.Ordinal);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Vfr(4_500), ac.FlightPlan.Altitude);
        Assert.Contains(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void VfrShadow_GetsNoUnknownRulesNote()
    {
        AircraftState ac = Shadow(FiledPlan("VFR", PlannedAltitude.Vfr(4_500)));

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void PlanlessShadowOnADiscreteCode_TakesTheVfrSeed_AndTheNote()
    {
        var plan = new AircraftFlightPlan { HasFlightPlan = false, FlightRules = AircraftFlightPlan.UnknownRules };
        AircraftState ac = Shadow(plan);
        Assert.Equal(4521u, ac.Transponder.Code);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Contains("VFR, maintain VFR", result.Message, StringComparison.Ordinal);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.Contains(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void UnknownShadowInClassA_TakesTheIfrPath_WithTheClassANote()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(35_000)), 35_000, 450);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("VFR, maintain VFR", result.Message, StringComparison.Ordinal);
        Assert.Equal("IFR", ac.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(35_000), ac.FlightPlan.Altitude);
        Assert.Contains(ClassANote, ac.PendingWarnings);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void UnknownShadowJustBelowClassA_IsSeededVfr()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(17_500)), 17_500, 160);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Contains("VFR, maintain VFR", result.Message, StringComparison.Ordinal);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.Contains(UnknownRulesNote, ac.PendingWarnings);
        Assert.DoesNotContain(ClassANote, ac.PendingWarnings);
    }

    [Fact]
    public void UnknownShadowAtExactlyTheClassAFloor_IsSeededIfr()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(18_000)), 18_000, 300);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("IFR", ac.FlightPlan.FlightRules);
        Assert.Contains(ClassANote, ac.PendingWarnings);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void UnknownShadowAt17900_IsSeededVfr()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(17_900)), 17_900, 300);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.Contains(UnknownRulesNote, ac.PendingWarnings);
        Assert.DoesNotContain(ClassANote, ac.PendingWarnings);
    }

    [Fact]
    public void ExplicitVfrShadowInClassA_StaysVfr_WithNoNote()
    {
        AircraftState ac = Shadow(FiledPlan("VFR", PlannedAltitude.Vfr(19_000)), 19_000, 300);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.DoesNotContain(ClassANote, ac.PendingWarnings);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void ExplicitIfrShadowLow_GetsNoNote()
    {
        AircraftState ac = Shadow(FiledPlan("IFR", PlannedAltitude.Ifr(4_500)));

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("IFR", ac.FlightPlan.FlightRules);
        Assert.DoesNotContain(ClassANote, ac.PendingWarnings);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    public static TheoryData<string> NonPlainAltitudes => ["above", "untilFix"];

    private static PlannedAltitude NonPlain(string form) =>
        form == "above" ? PlannedAltitude.Above(5_000) : PlannedAltitude.UntilFix(17_000, "SJC", 11_000);

    [Theory]
    [MemberData(nameof(NonPlainAltitudes))]
    public void UnknownAssume_KeepsANonPlainAltitudeForm_AndTheEramAssignedAltitude(string form)
    {
        AircraftFlightPlan plan = FiledPlan(AircraftFlightPlan.UnknownRules, NonPlain(form));
        plan.AltitudeFixPassed = form == "untilFix";
        plan.AssignEramAltitude(9_000);
        AircraftState ac = Shadow(plan);

        CommandResult result = Assume(ac);

        Assert.True(result.Success, result.Message);
        Assert.Equal("VFR", ac.FlightPlan.FlightRules);
        Assert.Equal(NonPlain(form), ac.FlightPlan.Altitude);
        Assert.Equal(form == "untilFix", ac.FlightPlan.AltitudeFixPassed);
        Assert.Equal(9_000, ac.FlightPlan.EramAssignedAltitudeFeet);
    }

    [Fact]
    public void UnknownAssume_OfAPlainAltitude_KeepsTheEramAssignedAltitude()
    {
        AircraftFlightPlan plan = FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500));
        plan.AssignEramAltitude(9_000);
        AircraftState ac = Shadow(plan);

        Assume(ac);

        Assert.Equal(PlannedAltitude.Vfr(4_500), ac.FlightPlan.Altitude);
        Assert.Equal(9_000, ac.FlightPlan.EramAssignedAltitudeFeet);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("untilFix")]
    public void Rollback_AfterAnUnknownAssume_RestoresTheFixFlags_AndTheEramAssignedAltitude(string form)
    {
        PlannedAltitude filed = form == "plain" ? PlannedAltitude.Ifr(4_500) : NonPlain(form);
        AircraftFlightPlan plan = FiledPlan(AircraftFlightPlan.UnknownRules, filed);
        plan.AltitudeFixApproached = true;
        plan.AltitudeFixPassed = true;
        plan.AssignEramAltitude(9_000);
        AircraftState ac = Shadow(plan);

        CommandResult assumed = LiveTrafficAssumer.Assume(ac, Ctx(ac), out AssumeUndo? undo);
        Assert.True(assumed.Success, assumed.Message);
        LiveTrafficAssumer.Rollback(ac, undo!.Value);

        Assert.Equal(AircraftFlightPlan.UnknownRules, ac.FlightPlan.FlightRules);
        Assert.Equal(filed, ac.FlightPlan.Altitude);
        Assert.True(ac.FlightPlan.AltitudeFixApproached);
        Assert.True(ac.FlightPlan.AltitudeFixPassed);
        Assert.Equal(9_000, ac.FlightPlan.EramAssignedAltitudeFeet);
    }

    [Fact]
    public void Rollback_AfterAnUnknownAssume_RestoresTheUnknownRules_AndThePlainAltitude()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(4_500)));

        CommandResult assumed = LiveTrafficAssumer.Assume(ac, Ctx(ac), out AssumeUndo? undo);
        Assert.True(assumed.Success, assumed.Message);
        Assert.NotNull(undo);

        LiveTrafficAssumer.Rollback(ac, undo.Value);

        Assert.True(ac.IsShadow);
        Assert.Equal(AircraftFlightPlan.UnknownRules, ac.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(4_500), ac.FlightPlan.Altitude);
        Assert.DoesNotContain(UnknownRulesNote, ac.PendingWarnings);
    }

    [Fact]
    public void Rollback_AfterAClassAUnknownAssume_RestoresTheUnknownRules()
    {
        AircraftState ac = Shadow(FiledPlan(AircraftFlightPlan.UnknownRules, PlannedAltitude.Ifr(35_000)), 35_000, 450);

        CommandResult assumed = LiveTrafficAssumer.Assume(ac, Ctx(ac), out AssumeUndo? undo);
        Assert.True(assumed.Success, assumed.Message);

        LiveTrafficAssumer.Rollback(ac, undo!.Value);

        Assert.Equal(AircraftFlightPlan.UnknownRules, ac.FlightPlan.FlightRules);
        Assert.Equal(PlannedAltitude.Ifr(35_000), ac.FlightPlan.Altitude);
    }
}
