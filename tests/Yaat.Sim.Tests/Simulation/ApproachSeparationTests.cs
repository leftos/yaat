using Xunit;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-203: an approach's in-trail separation is the straight-line distance from the trailer, at its establishment instant,
/// to each same-runway leader still airborne on final at that instant; a leader that has landed, gone around or left the
/// snapshot is skipped, and the smallest distance counts.
/// </summary>
public class ApproachSeparationTests
{
    private const string Runway = "28R";
    private static readonly LatLon TrailerAt = new(37.7000, -122.1500);

    [Fact]
    public void LeaderOnTheGround_GivesNoSeparation()
    {
        AircraftState leader = Leader("UAL1", aheadNm: 3.0, new LandingPhase());
        leader.IsOnGround = true;

        Assert.Null(TrailerSeparation([leader], [leader]));
    }

    [Fact]
    public void LeaderAirborneOnFinal_GivesTheDistanceToItsLivePosition()
    {
        AircraftState leader = Leader("UAL1", aheadNm: 3.0, new FinalApproachPhase());

        double separation = Assert.NotNull(TrailerSeparation([leader], [leader]));

        Assert.Equal(3.0, separation, 0.01);
    }

    [Fact]
    public void LeaderInTheFlare_Counts()
    {
        AircraftState leader = Leader("UAL1", aheadNm: 2.5, new LandingPhase());

        double separation = Assert.NotNull(TrailerSeparation([leader], [leader]));

        Assert.Equal(2.5, separation, 0.01);
    }

    [Fact]
    public void LeaderGoingAround_GivesNoSeparation()
    {
        AircraftState leader = Leader("UAL1", aheadNm: 3.0, new GoAroundPhase());

        Assert.Null(TrailerSeparation([leader], [leader]));
    }

    [Fact]
    public void LeaderMissingFromTheSnapshot_GivesNoSeparation()
    {
        AircraftState leader = Leader("UAL1", aheadNm: 3.0, new FinalApproachPhase());

        Assert.Null(TrailerSeparation([leader], []));
    }

    [Fact]
    public void TwoAirborneLeaders_GiveTheSmallerDistance()
    {
        AircraftState far = Leader("UAL1", aheadNm: 6.0, new FinalApproachPhase());
        AircraftState near = Leader("UAL2", aheadNm: 3.5, new FinalApproachPhase());

        double separation = Assert.NotNull(TrailerSeparation([far, near], [far, near]));

        Assert.Equal(3.5, separation, 0.01);
    }

    /// <summary>Records each leader's establishment, then the trailer's against the snapshot, and returns the trailer's separation.</summary>
    private static double? TrailerSeparation(List<AircraftState> leaders, List<AircraftState> snapshot)
    {
        var evaluator = new ApproachEvaluator();
        double establishedAt = 100;
        foreach (AircraftState leader in leaders)
        {
            evaluator.RecordEstablishment(Score(leader.Callsign, establishedAt, TrailerAt), []);
            establishedAt += 10;
        }

        evaluator.RecordEstablishment(Score("TRL1", 500, TrailerAt), snapshot);
        return evaluator.BuildReport(600).Approaches.Single(a => a.Score.Callsign == "TRL1").SeparationNm;
    }

    private static AircraftState Leader(string callsign, double aheadNm, Phase phase)
    {
        var phases = new PhaseList();
        phases.Add(phase);
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(TrailerAt, new TrueHeading(280), aheadNm),
            IsOnGround = false,
            Phases = phases,
        };
    }

    private static ApproachScore Score(string callsign, double establishedAtSeconds, LatLon at) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            ApproachId = "I28R",
            RunwayId = Runway,
            AirportCode = "OAK",
            EstablishedAtSeconds = establishedAtSeconds,
            EstablishedLat = at.Lat,
            EstablishedLon = at.Lon,
        };
}
