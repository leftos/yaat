using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A rejected command must leave the aircraft's pending work untouched. <c>docs/command-pipeline.md</c> §5.2 states
/// the contract directly: "the user gets the error and state is unchanged".
///
/// The real dispatch path clears conflicting queue blocks and every deferred dispatch <em>before</em> applying the
/// first block, so any handler-level rejection that escapes <c>DryRunValidate</c> destroys unrelated controller work
/// on its way out. <c>DCT</c> escapes because the dry run runs with DCT-fix validation disabled.
/// </summary>
[Collection("NavDbMutator")]
public sealed class RejectedDctPreservesStateTests
{
    public RejectedDctPreservesStateTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState MakeAircraft()
    {
        return new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = new LatLon(37.62, -122.38),
            TrueHeading = new TrueHeading(280),
            Altitude = 10000,
            FlightPlan = new AircraftFlightPlan { Route = "SUNOL MODESTO OXNARD", Destination = "OAK" },
        };
    }

    [Fact]
    public void RejectedDct_LeavesQueuedConditionalAndDeferredDispatchIntact()
    {
        AircraftState aircraft = MakeAircraft();
        NavigationDatabase navDb = TestNavDbFactory.WithFixes(("RANDOM", 37.0, -121.0));
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        ParseResult<CompoundCommand> conditional = CommandParser.ParseCompound("AT 6000 CM 120");
        Assert.True(conditional.IsSuccess, conditional.Reason);
        CommandDispatcher.DispatchCompound(conditional.Value!, aircraft, ctx);

        ParseResult<CompoundCommand> deferredPayload = CommandParser.ParseCompound("FH 090");
        Assert.True(deferredPayload.IsSuccess, deferredPayload.Reason);
        aircraft.DeferredDispatches.Add(new DeferredDispatch(120, deferredPayload.Value!));

        // Preconditions: assert the state under test actually exists, so a setup change can never turn this
        // into a vacuous pass.
        Assert.NotEmpty(aircraft.Queue.Blocks);
        Assert.NotEmpty(aircraft.DeferredDispatches);
        int queuedBefore = aircraft.Queue.Blocks.Count;

        ParseResult<CompoundCommand> dct = CommandParser.ParseCompound("DCT RANDOM");
        Assert.True(dct.IsSuccess, dct.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(dct.Value!, aircraft, ctx);

        Assert.False(result.Success);
        Assert.Contains("not programmed", result.Message);

        Assert.Equal(queuedBefore, aircraft.Queue.Blocks.Count);
        Assert.NotEmpty(aircraft.DeferredDispatches);
    }

    /// <summary>
    /// A direct to a fix of the approach already active is accepted. <c>DryRunValidate</c> validates against a snapshot
    /// clone, and a restored clearance re-resolves its procedure from the navigation database, so the clone's
    /// <c>GetProgrammedFixes</c> sees the same set the real aircraft does; the direct cannot be rejected for naming a fix
    /// of the approach the aircraft is already flying.
    /// </summary>
    [Fact]
    public void DctToFixOnAlreadyActiveApproach_IsAccepted()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "I28R",
                AirportCode = "OAK",
                RunwayId = "28R",
                FinalApproachCourse = new TrueHeading(280),
                Procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("OAK", "I28R")),
            },
        };

        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        // Precondition: GROVE is reachable only via the active approach procedure, never via the filed route.
        Assert.DoesNotContain("GROVE", aircraft.FlightPlan.Route);
        Assert.Contains("GROVE", aircraft.GetProgrammedFixes());

        ParseResult<CompoundCommand> dct = CommandParser.ParseCompound("DCT GROVE");
        Assert.True(dct.IsSuccess, dct.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(dct.Value!, aircraft, ctx);

        Assert.True(result.Success, result.Message);
    }
}
