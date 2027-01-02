using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests;

/// <summary>
/// Covers the live visual acquisition path in the RTIS (report traffic in
/// sight) and RFIS (report field in sight) command handlers. Each failure
/// reason from <see cref="VisualAcquisitionFailure"/> is exercised via a
/// shaped scenario around KOAK so the RPO-facing message can be asserted.
/// </summary>
[Collection("NavDbMutator")]
public class ReportInSightTests
{
    // KOAK: ~37.721, -122.221, elevation 9ft, runway 28R heading ~284°
    private const double AptLat = 37.721;
    private const double AptLon = -122.221;

    public ReportInSightTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // -------------------------------------------------------------------------
    // RFIS — report field in sight
    // -------------------------------------------------------------------------

    [Fact]
    public void Rfis_SucceedsInClearWeatherInsideRange()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.True(ac.Approach.HasReportedFieldInSight);
        // Pilot readback uses the compact "field in sight" form on the SAY channel via
        // PendingPilotReadbacks (callsign rides the SAY column, not the message).
        Assert.Equal("field in sight.", ac.PendingPilotReadbacks[0]);
    }

    [Fact]
    public void Rfis_Fails_WhenNoDestinationAssigned()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("no arrival airport", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ac.PendingObservations);
    }

    [Fact]
    public void Rfis_Fails_WhenDestinationNotInNavDatabase()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "ZZZZ");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("ZZZZ", result.Message);
        Assert.Contains("nav database", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ac.PendingObservations);
    }

    [Fact]
    public void Rfis_SoftFails_InClassA()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 19000, destination: "KOAK");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        Assert.Contains("Class Alpha", result.Message, StringComparison.OrdinalIgnoreCase);
        // Pilot readback stays diagnostic-free — controller already knows why at FL180+.
        Assert.DoesNotContain("Class", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("on top", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    [Fact]
    public void Rfis_SoftFails_AboveCeiling()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 4000, destination: "KOAK");
        var weather = new WeatherProfile { Metars = ["KOAK 121853Z 27012KT 10SM OVC020 20/12 A2992"] };
        DispatchContext ctx = TestDispatch.Context(Random.Shared, weather: weather);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        // RPO diagnostic names the binding layer (OVC020).
        Assert.Contains("OVC020", result.Message);
        // Pilot readback stays diagnostic-free — no METAR codes.
        Assert.DoesNotContain("OVC", ac.PendingPilotReadbacks[0]);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    [Fact]
    public void Rfis_SoftFails_AboveHighOvc_WithLowerScattered_NamesHighLayer()
    {
        // Multi-layer regression: SCT020 (not a ceiling) over OVC150. Aircraft at
        // 16,000 MSL is below FL180 but above the OVC at 15,000 AGL → fail with
        // binding = OVC150. The scattered layer is present in Layers but does not
        // mislead the check.
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 16000, destination: "KOAK");
        var weather = new WeatherProfile { Metars = ["KOAK 121853Z 27012KT 10SM SCT020 OVC150 20/12 A2992"] };
        DispatchContext ctx = TestDispatch.Context(Random.Shared, weather: weather);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.Contains("OVC150", result.Message);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    [Fact]
    public void Rfis_SoftFails_WhenAirportBehind()
    {
        // Aircraft north of KOAK heading north → airport behind
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        Assert.Contains("behind ownship", result.Message, StringComparison.OrdinalIgnoreCase);
        // Pilot readback says the field is behind and the pilot will look after the turn
        // (no sim-internal view-limit diagnostic).
        Assert.Equal("Negative contact, KOAK, the field is behind us, we'll look for it after the turn", ac.PendingPilotReadbacks[0]);
        Assert.DoesNotContain("hemisphere", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    [Fact]
    public void Rfis_SoftFails_OutOfRange()
    {
        // 1 SM visibility → ~0.87 nm max range; aircraft 3+ nm north of KOAK
        AircraftState ac = MakeAircraft(37.76, -122.221, heading: 180, altitude: 3000, destination: "KOAK");
        var weather = new WeatherProfile { Metars = ["KOAK 121853Z 27012KT 1SM BR SCT005 20/12 A2992"] };
        DispatchContext ctx = TestDispatch.Context(Random.Shared, weather: weather);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        // RPO diagnostic includes distance + max range + visibility qualifier.
        Assert.Contains("nm", result.Message, StringComparison.OrdinalIgnoreCase);
        // Pilot readback is plain.
        Assert.Contains("Negative contact", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("looking", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    [Fact]
    public void Rfis_SoftFails_OccludedByBank()
    {
        // Aircraft south of KOAK, heading east, airport to the northwest (left side).
        // Right bank 25° → high wing left → airport occluded.
        AircraftState ac = MakeAircraft(37.71, -122.30, heading: 90, altitude: 3000, destination: "KOAK");
        ac.BankAngle = 25.0;
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        // RPO diagnostic mentions the bank/occlusion.
        Assert.Contains("bank", result.Message, StringComparison.OrdinalIgnoreCase);
        // Pilot readback uses the "in the turn" idiom, no high-wing diagnostics.
        Assert.Contains("in the turn", ac.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.IsType<FieldAcquisitionObservation>(Assert.Single(ac.PendingObservations));
    }

    // -------------------------------------------------------------------------
    // RTIS — report traffic in sight
    // -------------------------------------------------------------------------

    [Fact]
    public void Rtis_Fails_WhenNoCallsignSpecified()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK");
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand(null), ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("no traffic", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rtis_Fails_WhenTargetNotFound()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: _ => null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("LEAD", result.Message);
        Assert.Contains("not on this frequency", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rtis_Succeeds_WhenTargetInFront()
    {
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.73, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.True(ownship.Approach.HasReportedTrafficInSight);
        // Pilot readback uses the compact "traffic (<target>) in sight" form on the SAY channel
        // via PendingPilotReadbacks. The terminal entry's own callsign column shows the speaker,
        // so the message drops the leading ownship; the acquired traffic's callsign is a
        // parenthetical RPO diagnostic (not a trailing own-callsign suffix).
        Assert.Equal("traffic (LEAD) in sight.", ownship.PendingPilotReadbacks[0]);
    }

    // When the pilot can't acquire traffic on the first check, RTIS now soft-fails:
    // command returns success, pilot notification names the reason, and a
    // TrafficAcquisitionObservation is queued for per-tick re-check. See
    // RtisSoftFailLookingTests for the full soft-fail contract; these cases pin the
    // per-reason pilot phraseology.

    [Fact]
    public void Rtis_TargetBehind_PilotReportsNegativeContactAndLooking()
    {
        // Reviewed with aviation-sim-expert: pilot readback for "traffic behind us"
        // is the plain "negative contact, {cs}, looking" — real crews don't
        // verbally report hemisphere geometry.
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.70, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        string notification = ownship.PendingPilotReadbacks[0];
        Assert.Contains("Negative contact", notification, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LEAD", notification);
        Assert.Contains("looking", notification, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rtis_TargetOutOfRange_PilotReportsNegativeContactAndLooking()
    {
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.60, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "LEAD", aircraftType: "C172");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        string notification = ownship.PendingPilotReadbacks[0];
        Assert.Contains("Negative contact", notification, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("looking", notification, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rtis_OnMixedCeiling_PilotReportsCloudsBetweenAndLooking()
    {
        // Reviewed with aviation-sim-expert: pilot paraphrases the METAR code as
        // "clouds between us" rather than reading the raw OVC030 tag.
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 180, altitude: 2000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.73, -122.221, heading: 180, altitude: 5000, destination: "KOAK", callsign: "LEAD");
        var weather = new WeatherProfile { Metars = ["KOAK 121853Z 27012KT 10SM OVC030 20/12 A2992"] };
        DispatchContext ctx = TestDispatch.Context(Random.Shared, weather: weather, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        string notification = ownship.PendingPilotReadbacks[0];
        Assert.Contains("clouds between us", notification, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("looking", notification, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // Flag fast path — preserves existing TickProcessor behavior
    // -------------------------------------------------------------------------

    [Fact]
    public void Rfis_FastPath_WhenFlagAlreadySet()
    {
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK");
        // Heading north so live detection would fail (field behind), but flag is already set
        ac.Approach.HasReportedFieldInSight = true;
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), ac, ctx);

        Assert.True(result.Success);
        Assert.Equal("field in sight.", ac.PendingPilotReadbacks[0]);
    }

    [Fact]
    public void Rtis_FastPath_BareRtis_EchoesInSight()
    {
        // Bare RTIS while the flag is already set re-confirms the current in-sight traffic
        // without re-running acquisition (heading north would otherwise fail the geometry check).
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK");
        ac.Approach.HasReportedTrafficInSight = true;
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand(null), ac, ctx);

        Assert.True(result.Success);
        Assert.Equal("traffic in sight.", ac.PendingPilotReadbacks[0]);
    }

    [Fact]
    public void Rtis_FastPath_SameTraffic_EchoesInSight()
    {
        // Re-issuing RTIS for the traffic already in sight echoes without re-acquisition. The
        // context has no findAircraft, proving the acquisition path is not re-entered.
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK");
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Approach.LastReportedTrafficCallsign = "LEAD";
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ac, ctx);

        Assert.True(result.Success);
        Assert.Equal("traffic (LEAD) in sight.", ac.PendingPilotReadbacks[0]);
    }

    [Fact]
    public void Rtis_FastPath_UnknownCallsign_HardFails()
    {
        // Regression for #290: once an aircraft has reported traffic in sight, a DIFFERENT
        // callsign that resolves to no aircraft must be rejected — not echoed as
        // "traffic (X) in sight". The bogus callsign must not overwrite the real in-sight
        // traffic or emit a pilot readback.
        AircraftState ac = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK");
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Approach.LastReportedTrafficCallsign = "N263FY";
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: _ => null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("TB"), ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("TB", result.Message);
        Assert.Contains("not on this frequency", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("N263FY", ac.Approach.LastReportedTrafficCallsign);
        Assert.Empty(ac.PendingPilotReadbacks);
    }

    [Fact]
    public void Rtis_FastPath_DifferentValidTraffic_InFront_ReAcquires()
    {
        // A different, valid aircraft in front is a new sighting: the fast path falls through and
        // actually acquires it, updating the stored callsign.
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        ownship.Approach.HasReportedTrafficInSight = true;
        ownship.Approach.LastReportedTrafficCallsign = "OLD1";
        AircraftState lead = MakeAircraft(37.73, -122.221, heading: 180, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.Equal("LEAD", ownship.Approach.LastReportedTrafficCallsign);
        Assert.Equal("traffic (LEAD) in sight.", ownship.PendingPilotReadbacks[0]);
    }

    [Fact]
    public void Rtis_FastPath_DifferentValidTraffic_Behind_SoftFails()
    {
        // A different, valid aircraft behind ownship soft-fails ("looking") and queues an
        // observation — it does not falsely echo "in sight", and the prior sighting is preserved.
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        ownship.Approach.HasReportedTrafficInSight = true;
        ownship.Approach.LastReportedTrafficCallsign = "OLD1";
        AircraftState lead = MakeAircraft(37.70, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);

        Assert.True(result.Success);
        Assert.Contains("Looking for traffic", result.Message);
        Assert.Contains("looking", ownship.PendingPilotReadbacks[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("OLD1", ownship.Approach.LastReportedTrafficCallsign);
        Assert.IsType<TrafficAcquisitionObservation>(Assert.Single(ownship.PendingObservations));
    }

    /// <summary>
    /// Traffic reported before another one is still in sight: asked about again, the pilot says so at once, though he could not
    /// pick it up now (it is behind him), and it is the traffic a bare command then means.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rtis_EarlierReportedTraffic_AnswersInSight_AndIsTheLastReported(bool advisory)
    {
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.70, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        ownship.Approach.ReportTrafficInSight("LEAD");
        ownship.Approach.ReportTrafficInSight("OTHER");
        DispatchContext ctx = TestDispatch.Context(
            Random.Shared,
            findAircraft: cs => cs == "LEAD" ? lead : null,
            listAircraft: () => [ownship, lead],
            soloTrainingMode: advisory
        );
        ParsedCommand command = advisory
            ? new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(6, 3, "N", "B738", 3000))
            : new ReportTrafficInSightCommand("LEAD");

        CommandResult result = CommandDispatcher.Dispatch(command, ownship, ctx);

        Assert.True(result.Success, result.Message);
        Assert.Equal("LEAD", ownship.Approach.LastReportedTrafficCallsign);
        Assert.True(ownship.Approach.HasReportedInSight("OTHER"));
        Assert.Empty(ownship.PendingObservations);
        string said = advisory ? Assert.Single(ownship.PendingPilotTransmissions).Text : Assert.Single(ownship.PendingPilotReadbacks);
        Assert.Equal(advisory ? "traffic in sight." : "traffic (LEAD) in sight.", said);
    }

    /// <summary>A report does not outlast the sight: asked again with the traffic hidden, the pilot looks for it.</summary>
    [Theory]
    [InlineData("OTHER", "LEAD")]
    [InlineData("LEAD", "LEAD")]
    [InlineData("LEAD", null)]
    public void Rtis_ReportedTrafficNoLongerSeen_LooksForItAgain(string lastReported, string? asked)
    {
        AircraftState ownship = MakeAircraft(37.75, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "OWN1");
        AircraftState lead = MakeAircraft(37.70, -122.221, heading: 0, altitude: 3000, destination: "KOAK", callsign: "LEAD");
        ownship.Approach.ReportTrafficInSight("LEAD");
        ownship.Approach.ReportTrafficInSight(lastReported);
        DispatchContext ctx = TestDispatch.Context(
            Random.Shared,
            weather: new WeatherProfile { Metars = ["KOAK 121853Z 00000KT 1SM BR 20/12 A2992"] },
            findAircraft: cs => cs == "LEAD" ? lead : null
        );

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand(asked), ownship, ctx);

        Assert.StartsWith("Looking for traffic", result.Message, StringComparison.Ordinal);
        Assert.IsType<TrafficAcquisitionObservation>(Assert.Single(ownship.PendingObservations));
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraft(
        double lat,
        double lon,
        double heading,
        double altitude,
        string destination,
        string callsign = "TST100",
        string aircraftType = "B738"
    )
    {
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = aircraftType,
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = 250,
            FlightPlan = new AircraftFlightPlan { Destination = destination },
        };
    }
}
