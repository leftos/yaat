using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3897: <see cref="OdpAvailability"/> judges <c>CTO ODPnn</c> and <c>CTO VCOAnn</c> as the sim does, without building a
/// route, on the airports and runways <see cref="CtoOdpTests"/> stages: each case's outcome, refusal text included, is the one
/// CtoOdpTests asserts for the matching command. No ZOA clause codes heading-range alternatives, so
/// <see cref="OdpRouteResolver.HeadingAccepted"/>'s alternatives are proven only through the sim's own refusal path (CtoOdpTests).
/// </summary>
public class OdpAvailabilityTests
{
    public OdpAvailabilityTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure;

    /// <summary>As CtoOdpTests.SantaRosa14: <c>CTO ODP14 200</c> flies, <c>CTO ODP14 090</c> is refused as outside 110-315.</summary>
    [Fact]
    public void SantaRosa14_HeadingRange_IsAccepted_WithItsRange()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "14");

        Assert.True(check.Accepted, check.Refusal);
        Assert.Equal(OdpOfferKind.HeadingRange, check.Offer!.Kind);
        Assert.Equal(new OdpHeadingSpan(110, 315, true), check.Offer.HeadingRange!.Main);
        Assert.Empty(check.Offer.HeadingRange.Alternatives);
        Assert.True(OdpAvailability.HeadingAccepted(check.Offer, 200));
        Assert.False(OdpAvailability.HeadingAccepted(check.Offer, 90));
    }

    /// <summary>
    /// As CtoOdpTests.Fresno29L_DirectRoute: a direct route leaves FRA by no airway, and the hold's MEA/MCA falls back to the
    /// rounded MVA, so the ODP is offered.
    /// </summary>
    [Fact]
    public void Fresno29L_DirectRoute_IsAccepted()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.SNS");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "29L");

        Assert.True(check.Accepted, check.Refusal);
        Assert.Null(check.Refusal);
    }

    /// <summary>As CtoOdpTests.Lmo29_C172ViaV220_IsRefusedUnableToCrossGll: the offer is refused with the clearance's text.</summary>
    [Fact]
    public void Lmo29_C172ViaV220_OfferRefusalMatchesTheClearance()
    {
        AircraftState ac = Spawn("KLMO", "I S P 29 GLL.V220.NIWOT C172");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "29");

        Assert.False(check.Accepted);
        Assert.Equal($"Unable to cross GLL at or above 17,000 on the runway 29 obstacle departure at {AirportOf(ac)}", check.Refusal);
    }

    /// <summary>As CtoOdpTests' KAUN 7 cases: <c>CTO ODP7</c> flies the YUBBA1 departure.</summary>
    [Fact]
    public void Auburn7_Referral_IsAccepted_NamingYubba1()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "7");

        Assert.True(check.Accepted, check.Refusal);
        Assert.Equal(new OdpOffer(OdpOfferKind.Referral, "YUBBA1", null), check.Offer);
    }

    /// <summary>As CtoOdpTests.Stockton_NoOdpFile_IsRefused.</summary>
    [Fact]
    public void Stockton29R_NoClause_IsNotAccepted()
    {
        AircraftState ac = Spawn("KSCK", "I S P 29R ECA");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "29R");

        Assert.False(check.Accepted);
        Assert.Null(check.Offer);
        Assert.Equal($"No obstacle departure procedure is coded for {AirportOf(ac)}", check.Refusal);
    }

    /// <summary>As CtoOdpTests.Merced31_VfrAircraft_IsRefused and Merced31_SvfrAircraft_IsRefusedAsVfr.</summary>
    [Theory]
    [InlineData("VFR")]
    [InlineData("SVFR")]
    public void Merced31_VfrOrSvfr_IsNotAccepted(string rules)
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(OdpAvailability.Odp(OdpRequest.From(ac), "31").Accepted);
        ac.FlightPlan.FlightRules = rules;

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "31");

        Assert.False(check.Accepted);
        Assert.Equal(OdpRouteResolver.OdpVfrRefusal, check.Refusal);
    }

    /// <summary>As CtoOdpTests.ReidHillview31L_FiledTheOtherRunwaysChartedOdp_IsRefusedNamingIt.</summary>
    [Fact]
    public void ReidHillview31L_FiledTheOtherRunwaysChartedOdp_IsNotAccepted()
    {
        AircraftState ac = Spawn("KRHV", "I S P 31L HENCE1.SJC");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "31L");

        Assert.False(check.Accepted);
        Assert.Equal($"HENCE1 is filed; the runway 31L obstacle departure at {AirportOf(ac)} is the DECOT1 departure", check.Refusal);
    }

    /// <summary>As CtoOdpTests.Merced_Vcoa13_Published_Flies: the climb over Castle to 2200 is offered.</summary>
    [Fact]
    public void Merced13_Vcoa_IsAccepted()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        VcoaCheck check = OdpAvailability.Vcoa(OdpRequest.From(ac), "13");

        Assert.Equal(new VcoaCheck(null, "Castle", 2_200), check);
    }

    /// <summary>As CtoOdpTests.Merced_Vcoa31_NonePublished_IsRefused.</summary>
    [Fact]
    public void Merced31_Vcoa_NonePublished_IsNotAccepted()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        VcoaCheck check = OdpAvailability.Vcoa(OdpRequest.From(ac), "31");

        Assert.Equal(new VcoaCheck($"No VCOA is published for runway 31 at {AirportOf(ac)}", null, null), check);
    }

    /// <summary>As CtoOdpTests.Iza8_B738_IsRefusedBelowItsMinimumDepartureSpeed: the menu gives the clearance's refusal.</summary>
    [Fact]
    public void Iza8_OfferRefusalMatchesTheClearance_ForB738()
    {
        AircraftState ac = Spawn("KIZA", "I L J 8 GVO B738");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "8");
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse("CTO ODP8").Value);
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));

        Assert.False(check.Accepted);
        Assert.False(result.Success);
        Assert.Equal(result.Message, check.Refusal);
    }

    [Fact]
    public void Iza8_E75L_IsOffered()
    {
        AircraftState ac = Spawn("KIZA", "I L J 8 GVO E75L");

        OdpCheck check = OdpAvailability.Odp(OdpRequest.From(ac), "8");

        Assert.True(check.Accepted, check.Refusal);
        Assert.Equal(OdpOfferKind.Legs, check.Offer!.Kind);
    }

    /// <summary>
    /// As CtoVcoaTests.TwelveN21_B738_IsRefused_CannotRemainWithinOneAndAHalfMiles: the flyout's still-air refusal is the
    /// clearance's refusal; the E75L, whose minimum departure speed fits, is offered.
    /// </summary>
    [Fact]
    public void Vcoa_TwelveN21_B738_IsNotOffered_WithTheCtoRefusal_E75L_IsOffered()
    {
        AircraftState b738 = Spawn("12N", "I L J 21 SAX B738");
        VcoaCheck check = OdpAvailability.Vcoa(OdpRequest.From(b738), "21");
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse("CTO VCOA21").Value);
        CommandResult result = CommandDispatcher.Dispatch(cto, b738, TestDispatch.Context(Random.Shared));

        Assert.False(check.Accepted);
        Assert.False(result.Success);
        Assert.Equal(result.Message, check.Refusal);

        AircraftState e75l = Spawn("12N", "I L J 21 SAX E75L");
        VcoaCheck offered = OdpAvailability.Vcoa(OdpRequest.From(e75l), "21");

        Assert.True(offered.Accepted, offered.Refusal);
    }
}
