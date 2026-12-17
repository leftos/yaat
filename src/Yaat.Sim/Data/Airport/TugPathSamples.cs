namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Re-splits a tug move's flown samples into a path fine enough to sweep: each chord between two samples is cut into
/// equal pieces no longer than a spacing and turning the nose no more than an angle, each new pose on the chord with its
/// nose turned in proportion. The conflict detector (<see cref="Phases.Ground.PushbackPhase"/>) and the planner's
/// neighbour sweep (<see cref="TugNeighbourSweep"/>) both build their paths here at <see cref="SpacingFt"/> and
/// <see cref="TurnDeg"/>, so the two judge the same samples and a push the planner accepts is one the detector lets finish.
/// </summary>
internal static class TugPathSamples
{
    /// <summary>The longest a swept piece is, feet: the spacing the planner and the conflict detector both split at.</summary>
    internal const double SpacingFt = 5.0;

    /// <summary>The most the nose turns over one swept piece, degrees: the turn the planner and the conflict detector both split at.</summary>
    internal const double TurnDeg = 5.0;

    /// <summary>
    /// The samples subdivided, each pose with how far along the chain of chords it sits, feet: the first sample at 0, then
    /// every chord's pieces in order, its last piece on the chord's end sample. Empty when there are no samples.
    /// </summary>
    /// <param name="samples">The flown poses, in order.</param>
    /// <param name="spacingFt">The longest a piece may be, feet.</param>
    /// <param name="turnDeg">The most the nose may turn over one piece, degrees.</param>
    /// <returns>The subdivided poses with their along-distances.</returns>
    internal static List<(PushbackPose Pose, double AlongFt)> Subdivide(IReadOnlyList<PushbackPose> samples, double spacingFt, double turnDeg)
    {
        var path = new List<(PushbackPose Pose, double AlongFt)>(samples.Count * 2);
        if (samples.Count == 0)
        {
            return path;
        }

        path.Add((samples[0], 0.0));
        double alongFt = 0.0;
        for (int i = 1; i < samples.Count; i++)
        {
            PushbackPose from = samples[i - 1];
            PushbackPose to = samples[i];
            double stepFt = GeoMath.DistanceNm(from.Position, to.Position) * GeoMath.FeetPerNm;
            double chordTurnDeg = new TrueHeading(from.NoseTrueDeg).SignedAngleTo(new TrueHeading(to.NoseTrueDeg));
            int pieces = Math.Max(1, (int)Math.Ceiling(Math.Max(stepFt / spacingFt, Math.Abs(chordTurnDeg) / turnDeg)));
            for (int piece = 1; piece <= pieces; piece++)
            {
                double fraction = (double)piece / pieces;
                var position = new LatLon(
                    from.Position.Lat + (fraction * (to.Position.Lat - from.Position.Lat)),
                    from.Position.Lon + (fraction * (to.Position.Lon - from.Position.Lon))
                );
                path.Add((new PushbackPose(position, from.NoseTrueDeg + (fraction * chordTurnDeg)), alongFt + (fraction * stepFt)));
            }

            alongFt += stepFt;
        }

        return path;
    }
}
