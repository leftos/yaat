using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Data;

/// <summary>
/// Converts CIFP procedure legs into typed <see cref="ProcedureLeg"/> sequences that preserve
/// ARINC 424 path terminators (VA/VI/VM/CA, course-tracked CF, FM). A phase can then fly the
/// coded path instead of collapsing every leg to a fix position. Shared by SID, STAR, and
/// approach resolution. Mirrors the fix resolution and RF/AF arc expansion of the flat
/// <c>DepartureClearanceHandler.ResolveLegsToTargets</c>, but keeps the fix-less heading/course
/// legs that the flat resolver silently drops.
/// </summary>
internal static class ProcedureLegResolver
{
    /// <summary>
    /// Resolves an ordered CIFP leg sequence into typed procedure legs. RF/AF arcs are
    /// pre-expanded into <see cref="ProcedureLegType.Arc"/> waypoints; PI legs are skipped
    /// (approach-only, handled by hold-in-lieu); unresolvable fixes are skipped.
    /// </summary>
    /// <param name="legs">The CIFP legs, in order.</param>
    /// <param name="holdAirport">
    /// The airport of an obstacle departure, whose HA legs are flown as a climb in the holding pattern
    /// (<see cref="ProcedureLegType.HoldToAltitude"/>), the hold's published inbound course read with that airport
    /// (<see cref="NavigationDatabase.GetPublishedCourseDeclination"/>). Null for any other procedure: an HA is then a fix like any
    /// other, dropped when it repeats the fix before it.
    /// </param>
    /// <returns>The resolved procedure legs.</returns>
    public static List<ProcedureLeg> Resolve(IReadOnlyList<CifpLeg> legs, string? holdAirport)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var result = new List<ProcedureLeg>();
        LatLon? previousFixPos = null;

        foreach (CifpLeg leg in legs)
        {
            // Procedure-turn legs are approach-only (hold-in-lieu); never flown on a SID/STAR body.
            if (leg.PathTerminator == CifpPathTerminator.PI)
            {
                continue;
            }

            void Add(ProcedureLeg built) => result.Add(WithOdpRules(built, leg));

            TurnDirection? turn = TurnOf(leg.TurnDirection);

            // Pure heading/course legs — no terminating fix (VA/CA/FA/VI/CI/VM).
            switch (leg.PathTerminator)
            {
                case CifpPathTerminator.VA:
                    Add(
                        new ProcedureLeg
                        {
                            Type = ProcedureLegType.HeadingToAltitude,
                            CourseMagnetic = leg.OutboundCourse,
                            TargetAltitudeFt = leg.Altitude?.Altitude1Ft,
                            Turn = turn,
                        }
                    );
                    continue;
                case CifpPathTerminator.CA:
                case CifpPathTerminator.FA:
                    Add(
                        new ProcedureLeg
                        {
                            Type = ProcedureLegType.CourseToAltitude,
                            CourseMagnetic = leg.OutboundCourse,
                            TargetAltitudeFt = leg.Altitude?.Altitude1Ft,
                            Turn = turn,
                        }
                    );
                    continue;
                case CifpPathTerminator.VI:
                    Add(
                        new ProcedureLeg
                        {
                            Type = ProcedureLegType.HeadingToIntercept,
                            CourseMagnetic = leg.OutboundCourse,
                            TerminatesOnNextLegIntercept = true,
                            Turn = turn,
                        }
                    );
                    continue;
                case CifpPathTerminator.CI:
                    Add(
                        new ProcedureLeg
                        {
                            Type = ProcedureLegType.CourseToIntercept,
                            CourseMagnetic = leg.OutboundCourse,
                            TerminatesOnNextLegIntercept = true,
                            Turn = turn,
                        }
                    );
                    continue;
                case CifpPathTerminator.VM:
                    Add(
                        new ProcedureLeg
                        {
                            Type = ProcedureLegType.HeadingToManual,
                            CourseMagnetic = leg.OutboundCourse,
                            Turn = turn,
                        }
                    );
                    continue;
            }

            // Course/heading to a DME distance, along-track distance, or radial (CD/VD/FD/FC/CR/VR).
            // The named fix on these legs (FC/FD) is the leg's origin, not its terminus, so they
            // resolve to a reference point + a distance/radial trigger rather than a destination fix.
            if (
                leg.PathTerminator
                is CifpPathTerminator.CD
                    or CifpPathTerminator.VD
                    or CifpPathTerminator.FD
                    or CifpPathTerminator.FC
                    or CifpPathTerminator.CR
                    or CifpPathTerminator.VR
            )
            {
                ProcedureLeg? distanceOrRadial = ResolveDistanceOrRadialLeg(leg, navDb, turn);
                if (distanceOrRadial is not null)
                {
                    Add(distanceOrRadial);
                }
                continue;
            }

            // Fix-bearing legs (IF/TF/DF/CF/FM/HA/HF/HM/RF/AF/Other).
            if (string.IsNullOrWhiteSpace(leg.FixIdentifier))
            {
                continue;
            }

            (double Lat, double Lon)? pos = leg.ResolveFixPosition(navDb);
            if (pos is null)
            {
                continue;
            }

            var fixPos = new LatLon(pos.Value.Lat, pos.Value.Lon);

            // An obstacle departure's climb in the holding pattern, kept though its fix repeats the leg before it.
            if (HoldToAltitudeLeg(leg, fixPos, turn, holdAirport) is { } hold)
            {
                Add(hold);
                previousFixPos = fixPos;
                continue;
            }

            // Deduplicate an adjacent repeat of the same fix.
            if (result.Count > 0 && string.Equals(result[^1].FixName, leg.FixIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                result[^1] = WithCrossingOf(result[^1], leg);
                previousFixPos = fixPos;
                continue;
            }

            // RF leg: expand the radius-to-fix arc into intermediate waypoints.
            if (
                leg.PathTerminator == CifpPathTerminator.RF
                && leg.ArcCenterLat is { } rfLat
                && leg.ArcCenterLon is { } rfLon
                && leg.ArcRadiusNm is { } rfRadius
                && previousFixPos is { } rfPrev
            )
            {
                ExpandArc(result, new LatLon(rfLat, rfLon), rfRadius, rfPrev, fixPos, leg.TurnDirection);
            }

            // AF leg: expand the DME arc about the recommended navaid.
            if (
                leg.PathTerminator == CifpPathTerminator.AF
                && leg.RecommendedNavaidId is not null
                && leg.Rho is { } afRho
                && previousFixPos is { } afPrev
                && navDb.GetFixPosition(leg.RecommendedNavaidId) is { } navaid
            )
            {
                ExpandArc(result, new LatLon(navaid.Lat, navaid.Lon), afRho, afPrev, fixPos, leg.TurnDirection);
            }

            ProcedureLegType type = leg.PathTerminator switch
            {
                CifpPathTerminator.IF => ProcedureLegType.InitialFix,
                CifpPathTerminator.DF => ProcedureLegType.DirectToFix,
                CifpPathTerminator.CF => ProcedureLegType.CourseToFix,
                CifpPathTerminator.FM => ProcedureLegType.HeadingToManual,
                _ => ProcedureLegType.TrackToFix,
            };

            bool isFlyOver =
                leg.IsFlyOver
                || leg.FixRole is CifpFixRole.FAF or CifpFixRole.MAP
                || leg.PathTerminator is CifpPathTerminator.HA or CifpPathTerminator.HF or CifpPathTerminator.HM;

            Add(
                new ProcedureLeg
                {
                    Type = type,
                    FixName = leg.FixIdentifier,
                    FixPosition = fixPos,
                    CourseMagnetic = leg.OutboundCourse,
                    AltitudeRestriction = leg.Altitude,
                    SpeedRestriction = leg.Speed,
                    Turn = turn,
                    IsFlyOver = isFlyOver,
                }
            );

            previousFixPos = fixPos;
        }

        return result;
    }

    private static TurnDirection? TurnOf(char? code) =>
        code switch
        {
            'L' => TurnDirection.Left,
            'R' => TurnDirection.Right,
            _ => null,
        };

    /// <summary>
    /// <paramref name="built"/> with the obstacle departure rules its CIFP leg carries (its speed limit,
    /// <see cref="CifpLeg.OdpSpeedLimit"/>, and its crossing floor, <see cref="CifpLeg.OdpCrossingAtOrAboveFt"/>);
    /// <paramref name="built"/> itself when it carries neither.
    /// </summary>
    private static ProcedureLeg WithOdpRules(ProcedureLeg built, CifpLeg leg) =>
        ((leg.OdpSpeedLimit is null) && (leg.OdpCrossingAtOrAboveFt is null))
            ? built
            : new ProcedureLeg(built) { SpeedLimit = leg.OdpSpeedLimit, CrossingAtOrAboveFt = leg.OdpCrossingAtOrAboveFt };

    /// <summary>
    /// The kept leg of an adjacent repeat of its fix with the dropped CIFP leg's crossing floor (<see cref="CifpLeg.OdpCrossingAtOrAboveFt"/>),
    /// which belongs on the last leg ending at the fix; the kept leg itself when the dropped one carries none.
    /// </summary>
    private static ProcedureLeg WithCrossingOf(ProcedureLeg kept, CifpLeg dropped) =>
        (dropped.OdpCrossingAtOrAboveFt is { } floor) ? new ProcedureLeg(kept) { CrossingAtOrAboveFt = floor } : kept;

    /// <summary>
    /// An HA leg as a <see cref="ProcedureLegType.HoldToAltitude"/> when an <paramref name="airport"/> is given: the hold fix, the
    /// published inbound course (magnetic, and in true whole degrees with the declination a published course is read with at the
    /// fix and <paramref name="airport"/>, as an approach's hold-in-lieu is), the hold's turn, and its at-or-above altitude as the
    /// exit altitude. Null for any other leg, and for every leg when no airport is given.
    /// </summary>
    private static ProcedureLeg? HoldToAltitudeLeg(CifpLeg leg, LatLon fixPos, TurnDirection? turn, string? airport)
    {
        if ((airport is not { } airportId) || (leg.PathTerminator != CifpPathTerminator.HA))
        {
            return null;
        }

        int? inboundTrue = null;
        if (leg.OutboundCourse is { } inbound)
        {
            string navaid = leg.RecommendedNavaidId ?? leg.FixIdentifier;
            double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination(navaid, null, airportId, fixPos);
            inboundTrue = (int)Math.Round(new MagneticHeading(inbound).ToTrue(declination).Degrees) % 360;
        }

        return new ProcedureLeg
        {
            Type = ProcedureLegType.HoldToAltitude,
            FixName = leg.FixIdentifier,
            FixPosition = fixPos,
            CourseMagnetic = leg.OutboundCourse,
            TargetAltitudeFt = leg.Altitude?.Altitude1Ft,
            Turn = turn,
            AltitudeRestriction = leg.Altitude,
            SpeedRestriction = leg.Speed,
            IsFlyOver = true,
            HoldInboundTrueDeg = inboundTrue,
        };
    }

    /// <summary>
    /// Returns the maximal LEADING run of coded legs (heading/intercept legs plus course-to-fix)
    /// that a departure procedure phase should fly, or null when the procedure opens with a plain
    /// fix leg. The run stops at the first plain fix (TF/DF/IF/Arc); those interior fixes stay in
    /// the NavigationRoute so <c>FlightPhysics</c> flies them with full turn anticipation rather
    /// than the phase's simpler steering. So a SID that opens with VA/VI (LINDZ) or a CF on the
    /// runway course is flown as charted, while later fix-to-fix legs are unaffected. A direct-to-fix
    /// leg with a published turn directly after the run joins it (<see cref="IsTurnedDirectToFix"/>)
    /// marked <see cref="ProcedureLeg.EndsAfterTurn"/>: the phase flies only its published turn (FESKO1:
    /// VA, then a left turn direct FESKO the long way) and hands over once the turn is complete, with
    /// the leg's fix still the route's first target, so <c>FlightPhysics</c> flies that fix too.
    /// </summary>
    public static List<ProcedureLeg>? ExtractActiveDepartureLegs(List<ProcedureLeg> legs)
    {
        int runEnd = 0;
        while (runEnd < legs.Count && IsCodedLeg(legs[runEnd].Type))
        {
            runEnd++;
        }

        if (runEnd == 0)
        {
            return null;
        }

        List<ProcedureLeg> run = [.. legs.Take(runEnd)];
        if ((runEnd < legs.Count) && IsTurnedDirectToFix(legs[runEnd]))
        {
            run.Add(new ProcedureLeg(legs[runEnd]) { EndsAfterTurn = true });
        }

        return run;
    }

    /// <summary>Whether <paramref name="leg"/> is a direct-to-fix leg with a published turn direction.</summary>
    private static bool IsTurnedDirectToFix(ProcedureLeg leg) => (leg.Type == ProcedureLegType.DirectToFix) && (leg.Turn is not null);

    private static bool IsCodedLeg(ProcedureLegType type) =>
        type
            is ProcedureLegType.HeadingToAltitude
                or ProcedureLegType.CourseToAltitude
                or ProcedureLegType.HeadingToIntercept
                or ProcedureLegType.CourseToIntercept
                or ProcedureLegType.HeadingToManual
                or ProcedureLegType.CourseToFix
                or ProcedureLegType.CourseToDistance
                or ProcedureLegType.HeadingToDistance
                or ProcedureLegType.CourseToRadial
                or ProcedureLegType.HeadingToRadial;

    /// <summary>
    /// Resolves a CD/VD/FD/FC/CR/VR leg to a distance- or radial-terminated <see cref="ProcedureLeg"/>.
    /// Reference point is the origin fix for FC, the recommended navaid otherwise. Returns null when
    /// the reference position, distance, or radial can't be resolved.
    /// </summary>
    private static ProcedureLeg? ResolveDistanceOrRadialLeg(CifpLeg leg, NavigationDatabase navDb, TurnDirection? turn)
    {
        (double Lat, double Lon)? refPos;
        if (leg.PathTerminator == CifpPathTerminator.FC)
        {
            refPos = string.IsNullOrWhiteSpace(leg.FixIdentifier) ? null : leg.ResolveFixPosition(navDb);
        }
        else
        {
            refPos = string.IsNullOrWhiteSpace(leg.RecommendedNavaidId) ? null : navDb.GetFixPosition(leg.RecommendedNavaidId);
        }

        if (refPos is null)
        {
            return null;
        }
        var reference = new LatLon(refPos.Value.Lat, refPos.Value.Lon);

        bool isHeading = leg.PathTerminator is CifpPathTerminator.VD or CifpPathTerminator.VR;

        if (leg.PathTerminator is CifpPathTerminator.CR or CifpPathTerminator.VR)
        {
            if (leg.Theta is not { } radial)
            {
                return null;
            }
            // A radial is referenced to the facility's variation of record, never the aircraft's live declination
            // (RadialConversion): the live value would move the crossing point as the aircraft flies.
            return new ProcedureLeg
            {
                Type = isHeading ? ProcedureLegType.HeadingToRadial : ProcedureLegType.CourseToRadial,
                CourseMagnetic = leg.OutboundCourse,
                TerminationReferencePosition = reference,
                TerminationRadialMagnetic = radial,
                RadialDeclinationDeg = RadialConversion.Declination(navDb, leg.RecommendedNavaidId, CifpNavaidRef.ForLeg(leg), reference),
                AltitudeRestriction = leg.Altitude,
                SpeedRestriction = leg.Speed,
                Turn = turn,
            };
        }

        if (leg.LegDistanceNm is not { } distance)
        {
            return null;
        }
        return new ProcedureLeg
        {
            Type = isHeading ? ProcedureLegType.HeadingToDistance : ProcedureLegType.CourseToDistance,
            CourseMagnetic = leg.OutboundCourse,
            TerminationReferencePosition = reference,
            TerminationDistanceNm = distance,
            AltitudeRestriction = leg.Altitude,
            SpeedRestriction = leg.Speed,
            Turn = turn,
        };
    }

    private static void ExpandArc(
        List<ProcedureLeg> result,
        LatLon center,
        double radiusNm,
        LatLon previousFix,
        LatLon terminatorFix,
        char? turnDirection
    )
    {
        double startBearing = GeoMath.BearingTo(center, previousFix);
        double endBearing = GeoMath.BearingTo(center, terminatorFix);
        bool turnRight = GeoMath.ResolveArcTurnRight(turnDirection, startBearing, endBearing);
        List<LatLon> arcPoints = GeoMath.GenerateArcPoints(center, radiusNm, startBearing, endBearing, turnRight);

        // Insert intermediate points; the terminator fix itself is added by the caller.
        for (int i = 0; i < arcPoints.Count - 1; i++)
        {
            result.Add(
                new ProcedureLeg
                {
                    Type = ProcedureLegType.Arc,
                    FixName = $"ARC{i + 1:D2}",
                    FixPosition = arcPoints[i],
                }
            );
        }
    }
}
