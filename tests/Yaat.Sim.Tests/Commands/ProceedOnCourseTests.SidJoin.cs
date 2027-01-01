using Xunit;

namespace Yaat.Sim.Tests.Commands;

public sealed partial class ProceedOnCourseTests
{
    /// <summary>
    /// The filed route meets the SID partway: the fix it is joined at is on the SID, so proceeding to that fix keeps it.
    /// </summary>
    [Fact]
    public void FixTheSidIsJoinedAt_NoHeading_SidKept()
    {
        var plan = new AircraftFlightPlan
        {
            HasFlightPlan = true,
            Departure = "KOAK",
            Destination = "KLAX",
            Route = "OAK CYPRS COAST9 FLW AVE",
        };
        AircraftState ac = OnLeg(Fix("OAK"), Fix("CYPRS"), 0.5, plan);
        ac.Procedure.ActiveSidId = "COAST9";

        Assert.True(Send(ac, "OC").Success);

        Assert.Equal("CYPRS", RouteNames(ac)[0]);
        Assert.Equal("COAST9", ac.Procedure.ActiveSidId);
    }
}
