using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Soak;

/// <summary>
/// Measures ground throughput from world snapshots taken every sim second: departures reaching their departure bar, arrivals
/// touching down and reaching a stand, each aircraft's stops with their causes, and the gate delay of departures. An aircraft is
/// stopped while it is on the ground, off its stand, not landing, taking off or lining up, not on a push nothing holds up, and
/// slower than a held aircraft. An aircraft missing from a sample ends its stop and its unfinished gate wait. The output
/// depends only on the samples: snapshots are read in ordinal callsign order.
/// </summary>
/// <param name="presetDrivenCallsigns">The callsigns whose stand departure a preset drives.</param>
public sealed class GroundThroughputSampler(IReadOnlyCollection<string> presetDrivenCallsigns)
{
    private const int LongestStopsListed = 10;

    private readonly HashSet<string> _presetDriven = new(presetDrivenCallsigns, StringComparer.Ordinal);
    private readonly SortedDictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private readonly int[] _stoppedByCause = new int[Enum.GetValues<GroundStopCause>().Length];
    private readonly List<string> _newlyAtTheBar = [];
    private readonly List<BarHoldRun> _barHolds = [];
    private int _sampledSeconds;

    /// <summary>Gets the callsigns that reached their departure bar in the last sample.</summary>
    public IReadOnlyList<string> NewlyAtTheBar => _newlyAtTheBar;

    /// <summary>Gets the callsigns the controller AI has an aircraft wait for, by callsign; none unless a host gives them.</summary>
    public Func<string, IEnumerable<string>> AiWaits { get; init; } = _ => [];

    /// <summary>Takes one sample of the world.</summary>
    /// <param name="aircraft">The world snapshot.</param>
    /// <param name="elapsedSeconds">The scenario's elapsed seconds at the snapshot.</param>
    public void Sample(IReadOnlyList<AircraftState> aircraft, double elapsedSeconds)
    {
        _sampledSeconds++;
        _newlyAtTheBar.Clear();
        Dictionary<string, AircraftState> byCallsign = SoakSnapshot.IndexByCallsign(aircraft);
        foreach (AircraftState a in SoakSnapshot.Ordered(aircraft))
        {
            if (!_tracks.TryGetValue(a.Callsign, out Track? track))
            {
                track = new Track();
                _tracks[a.Callsign] = track;
            }

            bool onStand = StandPresence.IsStillOnStand(a) || StandPresence.PushWaitsOnStand(a);
            track.LastSeen = a;
            ObserveMovements(a, track);
            ObserveGate(track, onStand, elapsedSeconds);
            ObserveStop(a, track, byCallsign, onStand, elapsedSeconds);
            ObserveBarHold(a, track, elapsedSeconds);
            track.StandWaitSeconds = StandPresence.PushWaitsOnStandForAircraft(a) ? track.StandWaitSeconds + 1 : 0;
        }

        CloseMissing(byCallsign);
    }

    /// <summary>The report of everything sampled so far.</summary>
    /// <returns>The report.</returns>
    public GroundThroughputReport Build()
    {
        List<(string Callsign, StopRun Stop)> longest = [.. _tracks.Where(t => t.Value.Longest is not null).Select(t => (t.Key, t.Value.Longest!))];
        List<StandingAircraft> standing = [.. _tracks.Select(t => t.Value.Standing(t.Key)).OfType<StandingAircraft>()];
        List<WaitCircle> circles = GroundStandstill.Circles([.. _tracks.Values.Select(t => t.Waiting()).OfType<WaitingAircraft>()], AiWaits);
        return new GroundThroughputReport
        {
            SampledSeconds = _sampledSeconds,
            Departures = Count(t => t.Departed),
            Touchdowns = Count(t => t.TouchedDown),
            GateIns = Count(t => t.GatedIn),
            MedianLongestStopSeconds = Median([.. longest.Select(s => (double)s.Stop.Seconds)]),
            LongestStopSeconds = longest.Select(s => s.Stop.Seconds).DefaultIfEmpty(0).Max(),
            StoppedSecondsByCause = ByCause(_stoppedByCause),
            LongestStops =
            [
                .. longest
                    .OrderByDescending(s => s.Stop.Seconds)
                    .ThenBy(s => s.Callsign, StringComparer.Ordinal)
                    .Take(LongestStopsListed)
                    .Select(s => s.Stop.ToRecord(s.Callsign)),
            ],
            StuckAtEnd = GroundStandstill.StuckAtEnd(standing, circles, AiWaits),
            Circles = circles,
            BarHolds = [.. _barHolds.Select(h => h.ToRecord()).OrderBy(h => h.Callsign, StringComparer.Ordinal).ThenBy(h => h.StartSeconds)],
            AiDrivenGateDelay = GateDelays(presetDriven: false),
            PresetGateDelay = GateDelays(presetDriven: true),
            StillAtGate = _tracks.Values.Count(t => (t.OnStandSince is not null) && (t.GateDelaySeconds is null)),
        };
    }

    /// <summary>
    /// Ends the open stop and drops the unfinished gate wait of every aircraft the sample does not hold. Auto-delete removes an
    /// arrival in the second it parks, before that second's sample, so the state it left with says whether it reached a stand.
    /// </summary>
    private void CloseMissing(Dictionary<string, AircraftState> byCallsign)
    {
        foreach ((string callsign, Track track) in _tracks)
        {
            if (byCallsign.ContainsKey(callsign))
            {
                continue;
            }

            track.Current = null;
            track.BarHold = null;
            track.StandWaitSeconds = 0;
            track.GatedIn |= track.TouchedDown && (track.LastSeen?.Phases?.CurrentPhase is AtParkingPhase);
            track.LastSeen = null;
            if (track.GateDelaySeconds is null)
            {
                track.OnStandSince = null;
            }
        }
    }

    private void ObserveMovements(AircraftState aircraft, Track track)
    {
        if (!track.Departed && GroundWaitChain.IsAtOwnDepartureBar(aircraft))
        {
            track.Departed = true;
            _newlyAtTheBar.Add(aircraft.Callsign);
        }

        Phase? phase = aircraft.Phases?.CurrentPhase;
        track.TouchedDown |= phase is LandingPhase { TouchdownPosition: not null };
        track.GatedIn |= track.TouchedDown && (phase is AtParkingPhase);
    }

    private static void ObserveGate(Track track, bool onStand, double elapsedSeconds)
    {
        if (onStand && !track.TouchedDown && (track.GateDelaySeconds is null))
        {
            track.OnStandSince ??= elapsedSeconds;
        }
        else if (!onStand && (track.OnStandSince is { } since))
        {
            track.GateDelaySeconds ??= elapsedSeconds - since;
        }
    }

    private void ObserveStop(
        AircraftState aircraft,
        Track track,
        IReadOnlyDictionary<string, AircraftState> byCallsign,
        bool onStand,
        double elapsedSeconds
    )
    {
        if (!IsStopped(aircraft, onStand))
        {
            track.Current = null;
            return;
        }

        GroundStopCause cause = GroundStopClassifier.Classify(aircraft, byCallsign);
        _stoppedByCause[(int)cause]++;
        track.Current ??= new StopRun(elapsedSeconds, aircraft.Ground.CurrentTaxiway);
        track.Current.Add(cause);
        if ((track.Longest is null) || (track.Current.Seconds > track.Longest.Seconds))
        {
            track.Longest = track.Current;
        }
    }

    private void ObserveBarHold(AircraftState aircraft, Track track, double elapsedSeconds)
    {
        if (GroundStandstill.ExplicitBar(aircraft) is not { } bar)
        {
            track.BarHold = null;
            return;
        }

        if (track.BarHold?.NodeId != bar.NodeId)
        {
            track.BarHold = new BarHoldRun(aircraft.Callsign, bar, elapsedSeconds);
            _barHolds.Add(track.BarHold);
        }

        track.BarHold.Seconds++;
    }

    private static bool IsStopped(AircraftState aircraft, bool onStand) =>
        aircraft.IsOnGround
        && !onStand
        && !IsRunwayPhase(aircraft.Phases?.CurrentPhase)
        && !IsTowUnderWay(aircraft)
        && (aircraft.GroundSpeed < GroundConflictDetector.HeldStationarySpeedKts);

    /// <summary>A landing, takeoff or line-up, whose pauses are part of the movement.</summary>
    private static bool IsRunwayPhase(Phase? phase) =>
        phase
            is LandingPhase
                or TakeoffPhase
                or StopAndGoPhase
                or TouchAndGoPhase
                or LineUpPhase
                or RejectedTakeoffPhase
                or HelicopterLandingPhase
                or HelicopterTakeoffPhase;

    /// <summary>A push or its tug release that nothing holds up: it waits on no other aircraft and has no hold.</summary>
    private static bool IsTowUnderWay(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase)
        && (aircraft.Ground.Hold is null)
        && !GroundStopClassifier.WaitsOnAnother(aircraft);

    private ThroughputCount Count(Func<Track, bool> counted)
    {
        int count = _tracks.Values.Count(counted);
        return new ThroughputCount(count, _sampledSeconds == 0 ? 0 : count * 3600.0 / _sampledSeconds);
    }

    private GateDelayStats GateDelays(bool presetDriven)
    {
        List<double> delays =
        [
            .. _tracks.Where(t => _presetDriven.Contains(t.Key) == presetDriven).Select(t => t.Value.GateDelaySeconds).OfType<double>(),
        ];
        return new GateDelayStats(delays.Count, Median(delays), delays.DefaultIfEmpty(0).Max());
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        values.Sort();
        int middle = values.Count / 2;
        return (values.Count % 2) == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static SortedDictionary<GroundStopCause, int> ByCause(int[] seconds)
    {
        var byCause = new SortedDictionary<GroundStopCause, int>();
        foreach (GroundStopCause cause in Enum.GetValues<GroundStopCause>())
        {
            byCause[cause] = seconds[(int)cause];
        }

        return byCause;
    }

    /// <summary>What one aircraft has been seen to do.</summary>
    private sealed class Track
    {
        /// <summary>Gets or sets the aircraft at its last sample, live until it leaves the world; null once it has.</summary>
        public AircraftState? LastSeen { get; set; }

        public bool Departed { get; set; }

        public bool TouchedDown { get; set; }

        public bool GatedIn { get; set; }

        public double? OnStandSince { get; set; }

        public double? GateDelaySeconds { get; set; }

        public StopRun? Current { get; set; }

        public StopRun? Longest { get; set; }

        public BarHoldRun? BarHold { get; set; }

        /// <summary>Gets or sets the seconds its push has waited on its stand for an aircraft, unbroken; 0 when it does not.</summary>
        public int StandWaitSeconds { get; set; }

        /// <summary>The aircraft and its open stop; null when it is moving or has left the world.</summary>
        public StandingAircraft? Standing(string callsign) =>
            (LastSeen is { } aircraft) && (Current is { } stop) ? new StandingAircraft(aircraft, stop.ToRecord(callsign)) : null;

        /// <summary>The aircraft and how long it has stood or its push has waited on its stand; null when it does neither.</summary>
        public WaitingAircraft? Waiting()
        {
            int seconds = Current?.Seconds ?? StandWaitSeconds;
            return (LastSeen is { } aircraft) && (seconds > 0) ? new WaitingAircraft(aircraft, seconds) : null;
        }
    }

    /// <summary>One unbroken wait at an explicit hold short, counted a second per sample.</summary>
    private sealed class BarHoldRun(string callsign, HoldShortPoint bar, double startSeconds)
    {
        public int NodeId => bar.NodeId;

        public int Seconds { get; set; }

        public BarHoldRecord ToRecord() => new(callsign, bar.TargetName, startSeconds, Seconds);
    }

    /// <summary>One unbroken stop, counted a second per sample.</summary>
    private sealed class StopRun(double startSeconds, string? taxiway)
    {
        private readonly int[] _byCause = new int[Enum.GetValues<GroundStopCause>().Length];

        public int Seconds { get; private set; }

        public void Add(GroundStopCause cause)
        {
            Seconds++;
            _byCause[(int)cause]++;
        }

        /// <summary>The record; its cause is the one with the most seconds, the first in enum order on a tie.</summary>
        public GroundStopRecord ToRecord(string callsign) =>
            new()
            {
                Callsign = callsign,
                StartSeconds = startSeconds,
                LengthSeconds = Seconds,
                Cause = (GroundStopCause)Array.IndexOf(_byCause, _byCause.Max()),
                Taxiway = taxiway,
                SecondsByCause = ByCause(_byCause),
            };
    }
}
