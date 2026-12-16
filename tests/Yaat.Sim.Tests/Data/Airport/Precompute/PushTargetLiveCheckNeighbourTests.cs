using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using static Yaat.Sim.Tests.Data.Airport.Precompute.PushTargetLiveCheckFixtures;

namespace Yaat.Sim.Tests.Data.Airport.Precompute;

/// <summary>
/// The live check of OAK gate 26's group-III targets with B738s on gates 25 and 27 gives the live planner's verdict.
/// </summary>
public class PushTargetLiveCheckNeighbourTests(ITestOutputHelper output)
{
    /// <summary>
    /// With B738s on gates 25 and 27, gate 26's group-III targets (the B738's group: a group-IV envelope at a 737 gate
    /// already overlaps its neighbours) get the live planner's verdict, planned like for like with the envelope: a target
    /// the planner refuses naming a neighbour is blocked by that neighbour, and one it accepts is clear, for both neighbours
    /// are at their stands and the planner finds a way past such an aircraft or refuses.
    ///
    /// <para>At least one accepted target's stored path passes a neighbour inside the usual floor, as the forced plan notes
    /// (<see cref="TugForcedPassesNeighbour"/>), so the check's own way past a parked aircraft is exercised.</para>
    /// </summary>
    [Fact]
    public void GateNeighbours_LiveCheckAgreesWithTheLivePlanner()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = PushTargetPlannerTests.Oak();
        PushbackPose start = StartOf(Stand(layout, "26"));
        string group = GroupOf(Narrowbody);
        AircraftFootprint envelope = EnvelopeFootprint(group);
        NeighbourCandidate subject = Parked(Subject, Narrowbody, start, "26");
        List<NeighbourCandidate> others =
        [
            Parked("SWA25", Narrowbody, StartOf(Stand(layout, "25")), "25"),
            Parked("SWA27", Narrowbody, StartOf(Stand(layout, "27")), "27"),
        ];
        IReadOnlyList<TugParkedNeighbour> neighbours = TugParkedNeighbours.Build(subject, others);
        Assert.Equal(2, neighbours.Count);
        PushTargetLiveCheckRequest request = Request(layout, subject, envelope, others);
        var classification = MovementAreaClassification.Build(layout, PushTargetPlannerTests.Sidecars.Value);
        int crossChecked = 0;
        int acceptedPastTheFloor = 0;
        foreach (PrecomputedPushTarget target in Target(PushTargetPlannerFixtures.OakEntries.Value, "26", group))
        {
            PushTargetLiveVerdict verdict = PushTargetLiveCheck.Check(target, request);
            TugRequest live = PushTargetPlanner.RequestFor(start, envelope, classification, GoalOf(layout, start, target), startsAtStand: true) with
            {
                ParkedNeighbours = neighbours,
            };
            TugPlan? plain = TugMovePlanner.Plan(layout, live, out string refusal);
            TugPlan? forced = TugMovePlanner.Plan(layout, live with { Forced = true }, out _);
            output.WriteLine(
                $"{target.Command}: {verdict}; planner {(plain is null ? $"refused ({refusal})" : "accepted")}"
                    + $"{(((plain is not null) && SameMoves(plain, target)) ? " as stored" : "")}; forced "
                    + $"{((forced is null) ? "refused" : (SameMoves(forced, target) ? "as stored" : "replanned"))}"
            );
            if ((plain is null) && (neighbours.FirstOrDefault(n => refusal.Contains(n.Callsign, StringComparison.Ordinal)) is { } named))
            {
                Assert.Equal(PushTargetLiveVerdict.Blocked(named.Callsign), verdict);
                crossChecked++;
            }
            else if (plain is not null)
            {
                Assert.Empty(plain.Warnings.OfType<TugPassesNeighbourWarning>());
                Assert.Equal(PushTargetLiveVerdict.Clear, verdict);
                crossChecked++;
                if ((forced is not null) && SameMoves(forced, target) && forced.ForcedOverrides.OfType<TugForcedPassesNeighbour>().Any())
                {
                    acceptedPastTheFloor++;
                }
            }
        }

        Assert.True(crossChecked > 0, "no group-III target of gate 26 could be cross-checked against the live planner");
        Assert.True(acceptedPastTheFloor > 0, "no accepted target's stored path passes a neighbour inside the usual floor");
    }
}
