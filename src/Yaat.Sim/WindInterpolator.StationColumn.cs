using Yaat.Sim.Weather;

namespace Yaat.Sim;

/// <summary>The wind column over a position: its ground, and the levels above it.</summary>
public static partial class WindInterpolator
{
    /// <summary>The bottom of a column: the surface wind (null without one), the ground's elevation and its pressure altitude.</summary>
    private readonly record struct ColumnGround(ColumnLevel? Surface, double ElevationFt, double PressureAltitudeFt);

    /// <summary>
    /// Where an altitude falls in a column: the level below (or the level it clamps to, with no <paramref name="High"/>), the
    /// level above, the fraction of the way between, the elevation of the column's ground, and the speed of the variable wind
    /// there, which the levels never carry.
    /// </summary>
    private readonly record struct ColumnBracket(ColumnLevel Low, ColumnLevel? High, double T, double SurfaceFt, double WanderKts)
    {
        /// <summary><see cref="WindPerturbationInputs.EddySpeedKts"/> of the winds in this column.</summary>
        public double? EddySpeedKts { get; init; }
    }

    /// <summary>The speed the gust noise of a station column takes its period from in a profile without layers: a judgement.</summary>
    private const double DefaultEddySpeedKts = 10.0;

    /// <summary>
    /// The height over the clearance floor at which a level counts in full in weather that flies its stations' winds: a
    /// judgement. Below it the level's share falls to none at the floor, so that ground rising under an aircraft takes the level
    /// out of its wind by degrees.
    /// </summary>
    private const double LevelFadeInFt = 500.0;

    /// <summary>
    /// The wind components at an aircraft on the ground. In weather that flies its stations' winds they are the position's, and
    /// beyond every station's reach the averaged surface layer's, never the wind aloft at the field's elevation. In any other
    /// weather, and with no usable station, they are those of the layers without a position, grid or not, which is not what the
    /// position gives there.
    /// </summary>
    public static (double NorthKts, double EastKts) GetGroundWindComponents(
        WeatherProfile? profile,
        WindSamplePoint at,
        double altitudeFt,
        double simTimeSeconds,
        double phaseSeconds
    )
    {
        if (profile?.SurfaceWindAt(at.Position) is not { } wind)
        {
            return GetWindComponents(profile, altitudeFt, simTimeSeconds, phaseSeconds);
        }

        double sampledFt = wind.InReach ? altitudeFt : wind.ElevationFt;
        return GetWindComponents(SteadyWindIn(StationBracket(profile, wind, at, sampledFt), sampledFt), simTimeSeconds, phaseSeconds);
    }

    /// <summary>The column of the position's own surface wind where the weather has one, else the grid's; null without either.</summary>
    private static ColumnBracket? PositionBracket(WeatherProfile profile, WindSamplePoint at, double altitudeFt, ColumnFrame frame) =>
        profile.SurfaceWindAt(at.Position) is { } wind ? StationBracket(profile, wind, at, altitudeFt) : GridBracket(profile, at, altitudeFt, frame);

    /// <summary>
    /// The column over a position in weather that flies its stations' winds: the surface wind there
    /// (<see cref="WeatherProfile.SurfaceWindAt"/>) at the elevation there, then the grid levels that clear that ground, or,
    /// without a grid or outside it, the wind layers that do, each by its share (<see cref="LevelShare"/>). Every direction is
    /// true.
    /// </summary>
    private static ColumnBracket StationBracket(WeatherProfile profile, SurfaceWindSample wind, WindSamplePoint at, double altitudeFt)
    {
        var uncapped = new ColumnLevel(wind.ElevationFt, wind.DirectionTrueDeg, wind.SpeedKts, wind.GustExcessKts, wind.HalfSpreadDeg, false)
        {
            VectorShare = 1.0,
        };
        (double gustExcess, double halfSpread) = WindVariation.CapAmplitudes(wind.SpeedKts, wind.GustExcessKts, wind.HalfSpreadDeg);
        ColumnLevel surface = uncapped with { GustExcessKts = gustExcess, HalfSpreadDeg = halfSpread };
        ColumnBracket? overGrid = null;
        if (profile.WindGrid is { } grid)
        {
            double clearFt = PressureAltitudeFt(wind.ElevationFt, wind.AltimeterInHg) + GridLevelGroundClearanceFt;
            double floorFt = Math.Max(clearFt, Math.BitIncrement(wind.ElevationFt));
            overGrid = new StationGridColumn(grid, at, surface, uncapped, floorFt).BracketAt(altitudeFt);
        }

        ColumnBracket bracket = overGrid ?? LayerBracket(profile.WindLayers, surface, altitudeFt);
        return bracket with
        {
            WanderKts = wind.WanderKts,
            EddySpeedKts = profile.WindLayers.Count > 0 ? profile.WindLayers[0].Speed : DefaultEddySpeedKts,
        };
    }

    /// <summary>
    /// How much of itself a level counts for over a clearance floor: none at the floor, all of itself
    /// <see cref="LevelFadeInFt"/> above it.
    /// </summary>
    private static double LevelShare(double altitudeFt, double floorFt) => Math.Clamp((altitudeFt - floorFt) / LevelFadeInFt, 0.0, 1.0);

    /// <summary>
    /// A level counted by its share: the rest is what the column has at its altitude without it, on the line from the surface to
    /// the next level <paramref name="above"/>, or the surface wind with none above. The line starts at the surface even with
    /// another level between: that one lies lower and counts for less, and is itself measured against this one.
    /// </summary>
    private static ColumnLevel ByShare(ColumnLevel own, double share, ColumnLevel surface, ColumnLevel? above)
    {
        if (share >= 1.0)
        {
            return own;
        }

        ColumnLevel without = above is { } high
            ? LevelBetween(surface, high, (own.AltitudeFt - surface.AltitudeFt) / (high.AltitudeFt - surface.AltitudeFt))
            : surface;
        return LevelBetween(without, own, share) with { AltitudeFt = own.AltitudeFt, VectorShare = 1.0 - share };
    }

    /// <summary>A level a fraction <paramref name="t"/> of the way between two: whole mean vectors and amplitudes lerped.</summary>
    private static ColumnLevel LevelBetween(ColumnLevel low, ColumnLevel high, double t)
    {
        WindAtAltitude mean = VectorLerp(new WindAtAltitude(low.DirectionDeg, low.SpeedKts), new WindAtAltitude(high.DirectionDeg, high.SpeedKts), t);
        return new ColumnLevel(
            low.AltitudeFt + (t * (high.AltitudeFt - low.AltitudeFt)),
            mean.DirectionDeg,
            mean.SpeedKts,
            low.GustExcessKts + (t * (high.GustExcessKts - low.GustExcessKts)),
            low.HalfSpreadDeg + (t * (high.HalfSpreadDeg - low.HalfSpreadDeg)),
            false
        );
    }

    /// <summary>
    /// The grid levels over a surface wind, those under <paramref name="FloorFt"/> left out. A level borrows the amplitudes of
    /// <paramref name="Uncapped"/>, the surface wind before they were capped against its own speed.
    /// </summary>
    private readonly record struct StationGridColumn(
        GriddedWindField Grid,
        WindSamplePoint At,
        ColumnLevel Surface,
        ColumnLevel Uncapped,
        double FloorFt
    )
    {
        /// <summary>Null outside the grid or with no level kept.</summary>
        public ColumnBracket? BracketAt(double altitudeFt)
        {
            if (
                (Grid.SampleBracket(At.Position.Lat, At.Position.Lon, altitudeFt, FloorFt) is not { } bracket)
                || ((bracket.Below is null) && (bracket.Above is null))
            )
            {
                return null;
            }

            ColumnLevel? above = bracket.Above is { } sampleAbove ? Counted(sampleAbove) : null;
            ColumnLevel low = bracket.Below is { } sampleBelow ? Counted(sampleBelow, above) : Surface;
            return Between(low, above, altitudeFt, Surface.AltitudeFt);
        }

        /// <summary>A level by its share. One that counts in part needs the level over it, itself by its share.</summary>
        private ColumnLevel Counted(GriddedWindSample sample)
        {
            if (LevelShare(sample.AltitudeFt, FloorFt) >= 1.0)
            {
                return Counted(sample, null);
            }

            double overFt = Math.BitIncrement(sample.AltitudeFt);
            GriddedWindSample? next = Grid.SampleBracket(At.Position.Lat, At.Position.Lon, overFt, FloorFt)?.Above;
            return Counted(sample, next is { } higher ? Counted(higher) : null);
        }

        private ColumnLevel Counted(GriddedWindSample sample, ColumnLevel? above) =>
            ByShare(GridLevel(sample, Uncapped, Surface.AltitudeFt, At, ColumnFrame.True), LevelShare(sample.AltitudeFt, FloorFt), Surface, above);
    }

    /// <summary>
    /// The bracket in a column of <paramref name="ground"/> and the grid levels at a position that clear its pressure altitude by
    /// <see cref="GridLevelGroundClearanceFt"/>. Null outside the grid or with no level kept.
    /// </summary>
    private static ColumnBracket? KeptGridBracket(
        GriddedWindField grid,
        ColumnGround ground,
        WindSamplePoint at,
        double altitudeFt,
        ColumnFrame frame
    )
    {
        double floorFt = Math.Max(ground.PressureAltitudeFt + GridLevelGroundClearanceFt, Math.BitIncrement(ground.ElevationFt));
        if (grid.SampleBracket(at.Position.Lat, at.Position.Lon, altitudeFt, floorFt) is not { } bracket)
        {
            return null;
        }

        ColumnLevel? above = bracket.Above is { } sampleAbove ? GridLevel(sampleAbove, ground.Surface, ground.ElevationFt, at, frame) : null;
        ColumnLevel? below = bracket.Below is { } sampleBelow ? GridLevel(sampleBelow, ground.Surface, ground.ElevationFt, at, frame) : null;
        if ((above ?? below) is not { } kept)
        {
            return null;
        }

        // With neither a level below nor a surface wind, the altitude clamps to the lowest level kept.
        return Between(below ?? ground.Surface ?? kept, above, altitudeFt, ground.ElevationFt);
    }

    /// <summary>
    /// The bracket in a column of <paramref name="surface"/> and the wind layers at least <see cref="GridLevelGroundClearanceFt"/>
    /// above it, each by its share. The averaged surface layer, authored at 0 ft, is never among them. Walked from the lowest
    /// layer that counts in full at or above the altitude downwards, since a layer that counts in part leans on the one above.
    /// </summary>
    private static ColumnBracket LayerBracket(List<WindLayer> layers, ColumnLevel surface, double altitudeFt)
    {
        double floorFt = surface.AltitudeFt + GridLevelGroundClearanceFt;
        int top = 0;
        while ((top < layers.Count - 1) && ((layers[top].Altitude < altitudeFt) || (LevelShare(layers[top].Altitude, floorFt) < 1.0)))
        {
            top++;
        }

        ColumnLevel? above = null;
        for (int i = top; (i >= 0) && (i < layers.Count) && (layers[i].Altitude >= floorFt); i--)
        {
            // Every layer that reaches the column lies above the height a variable wind wanders to, so it is its mean alone.
            ColumnLevel own = ColumnLevel.Of(layers[i]) with
            {
                Variable = false,
            };
            ColumnLevel level = ByShare(own, LevelShare(own.AltitudeFt, floorFt), surface, above);
            if (level.AltitudeFt < altitudeFt)
            {
                return Between(level, above, altitudeFt, surface.AltitudeFt);
            }

            above = level;
        }

        return Between(surface, above, altitudeFt, surface.AltitudeFt);
    }

    private static ColumnBracket Between(ColumnLevel low, ColumnLevel? high, double altitudeFt, double surfaceFt)
    {
        if ((high is not { } highLevel) || (altitudeFt <= low.AltitudeFt))
        {
            return new ColumnBracket(low, null, 0, surfaceFt, 0);
        }

        return new ColumnBracket(low, highLevel, (altitudeFt - low.AltitudeFt) / (highLevel.AltitudeFt - low.AltitudeFt), surfaceFt, 0);
    }

    /// <summary>
    /// The mean wind a fraction <paramref name="t"/> of the way from <paramref name="low"/> to <paramref name="high"/>: the lerp of
    /// the whole vectors by <see cref="ColumnLevel.VectorShare"/> of the low level, and <see cref="InterpolateMean"/> for the
    /// rest, so that no direction is borrowed from above over a calm or variable field.
    /// </summary>
    private static WindAtAltitude MeanBetween(ColumnLevel low, ColumnLevel high, double t)
    {
        if (low.VectorShare <= 0)
        {
            return InterpolateMean(low.DirectionDeg, low.SpeedKts, high.DirectionDeg, high.SpeedKts, t);
        }

        var lowMean = new WindAtAltitude(low.DirectionDeg, low.SpeedKts);
        var highMean = new WindAtAltitude(high.DirectionDeg, high.SpeedKts);
        WindAtAltitude whole = VectorLerp(lowMean, highMean, t);
        return low.VectorShare >= 1.0
            ? whole
            : VectorLerp(InterpolateMean(low.DirectionDeg, low.SpeedKts, high.DirectionDeg, high.SpeedKts, t), whole, low.VectorShare);
    }

    /// <summary>The wind a fraction <paramref name="t"/> of the way between two, as whole vectors.</summary>
    private static WindAtAltitude VectorLerp(WindAtAltitude low, WindAtAltitude high, double t)
    {
        (double lowNorth, double lowEast) = FromVector(low);
        (double highNorth, double highEast) = FromVector(high);
        return OfFromVector(((1.0 - t) * lowNorth) + (t * highNorth), ((1.0 - t) * lowEast) + (t * highEast));
    }

    private static (double NorthKts, double EastKts) FromVector(WindAtAltitude wind)
    {
        double fromRad = wind.DirectionDeg * DegToRad;
        return (wind.SpeedKts * Math.Cos(fromRad), wind.SpeedKts * Math.Sin(fromRad));
    }

    private static WindAtAltitude OfFromVector(double northKts, double eastKts) =>
        new(MagneticDeclination.NormalizeDeg(Math.Atan2(eastKts, northKts) * RadToDeg), Math.Sqrt((northKts * northKts) + (eastKts * eastKts)));

    /// <summary>A mean wind perturbed, with the variable wind's wander on top.</summary>
    private static WindAtAltitude WithWander(WindAtAltitude wind, WindAtAltitude wander)
    {
        (double north, double east) = FromVector(wind);
        (double wanderNorth, double wanderEast) = FromVector(wander);
        return OfFromVector(north + wanderNorth, east + wanderEast);
    }
}
