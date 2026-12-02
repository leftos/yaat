using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Fillet;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Fillet;

/// <summary>The fillet pass's per-corner report on the committed airport layouts: complete, reasoned, and geometry-neutral.</summary>
public class FilletReportTests
{
    [Theory]
    [InlineData("oak")]
    [InlineData("sfo")]
    [InlineData("fll")]
    [InlineData("iah")]
    public void Report_ListsEveryVisitedJunction_EachArmPairOnce_AndOneBuiltRowPerArc(string shortId)
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet(shortId);
        Assert.NotNull(pre);

        FilletStatistics stats = new FilletArcGenerator().Apply(LayoutCloner.DeepClone(pre), CornerFilletOverrides.None);
        IReadOnlyList<FilletCornerReport> corners = stats.Report.Corners;

        IEnumerable<int> overridable = pre
            .Nodes.Values.Where(n => (n.Type == GroundNodeType.TaxiwayIntersection) && (n.Edges.Count >= 2))
            .Select(n => n.Id);
        Assert.Equal(overridable.Order(), corners.Select(c => c.JunctionNodeId).Distinct().Order());
        List<FilletCornerReport> pairRows = [.. corners.Where(c => c.TaxiwayA is not null)];
        int distinctPairs = pairRows.Select(c => (c.JunctionNodeId, c.TaxiwayA, c.BearingA, c.TaxiwayB, c.BearingB)).Distinct().Count();
        Assert.Equal(pairRows.Count, distinctPairs);
        Assert.Equal(stats.ArcsCreated, corners.Count(c => c.Outcome == FilletCornerOutcome.Built));
        Assert.All(corners.Where(c => c.Outcome == FilletCornerOutcome.Skipped), c => Assert.NotNull(c.SkipReason));
        Assert.All(corners.Where(c => c.Outcome == FilletCornerOutcome.Built), c => Assert.Null(c.SkipReason));
        Assert.All(corners.Where(c => c.Outcome == FilletCornerOutcome.Built), c => Assert.NotNull(c.AchievedRadiusFt));
    }

    [Fact]
    public void ShapePoint_OakNode21_IsSkippedAsAShapePoint() =>
        AssertCorner("oak", 21, null, null, FilletCornerOutcome.Skipped, FilletSkipReason.ShapePoint);

    [Fact]
    public void Ineligible_FllCentrelineProjection364_IsSkippedAsIneligible() =>
        AssertCorner("fll", 364, null, null, FilletCornerOutcome.Skipped, FilletSkipReason.Ineligible);

    [Fact]
    public void JunctionSkipped_FllJunction265_IsSkippedWhole() =>
        AssertCorner("fll", 265, null, null, FilletCornerOutcome.Skipped, FilletSkipReason.JunctionSkipped);

    [Fact]
    public void SameFarNode_SfoJunction116_BB5_IsSkipped() =>
        AssertCorner("sfo", 116, "B", "B5", FilletCornerOutcome.Skipped, FilletSkipReason.SameFarNode);

    [Fact]
    public void Collinear_OakJunction16_WW1_IsSkipped() =>
        AssertCorner("oak", 16, "W", "W1", FilletCornerOutcome.Skipped, FilletSkipReason.Collinear);

    [Fact]
    public void NearHairpin_OakJunction16_W1W2_IsSkipped() =>
        AssertCorner("oak", 16, "W1", "W2", FilletCornerOutcome.Skipped, FilletSkipReason.NearHairpin);

    [Fact]
    public void RadiusFloor_SfoJunction744_BCAY1_IsSkippedWithItsRequestedRadius()
    {
        FilletCornerReport row = AssertCorner("sfo", 744, "BC", "AY1", FilletCornerOutcome.Skipped, FilletSkipReason.RadiusFloor);

        Assert.NotNull(row.RequestedRadiusFt);
    }

    [Fact]
    public void NoOwningCut_IahJunction229_RBRAMP_IsSkippedWithItsWarning()
    {
        FilletCornerReport row = AssertCorner("iah", 229, "RB", "RAMP", FilletCornerOutcome.Skipped, FilletSkipReason.NoOwningCut);

        Assert.Contains(row.Warnings, w => w.StartsWith("NO_OWNING_CUT: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Deduplicated_OakJunction151_TRAMP_IsSkipped() =>
        AssertCorner("oak", 151, "T", "RAMP", FilletCornerOutcome.Skipped, FilletSkipReason.Deduplicated);

    [Fact]
    public void ChordDegraded_FllJunction103_BB8_IsReportedWithNoAchievedRadius()
    {
        FilletCornerReport row = AssertCorner("fll", 103, "B", "B8", FilletCornerOutcome.ChordDegraded, null);

        Assert.Null(row.AchievedRadiusFt);
    }

    [Fact]
    public void ForceProbe_OakRampRampHairpin_IsTheCoincidentCutsAForceHits()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        Assert.NotNull(pre);
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(report);

        List<FilletCornerReport> hairpins =
        [
            .. report.Corners.Where(c =>
                (c.TaxiwayA == "RAMP")
                && (c.TaxiwayB == "RAMP")
                && (c.SkipReason == FilletSkipReason.NearHairpin)
                && (Forced(pre, c) is { Effect: FilletOverrideEffect.Rejected, RejectedReason: FilletSkipReason.CoincidentCuts })
            ),
        ];

        Assert.NotEmpty(hairpins);
        Assert.All(
            hairpins,
            c =>
                Assert.Equal(
                    FilletSkipReason.CoincidentCuts,
                    FilletArcGenerator.ForceRefusal(LayoutCloner.DeepClone(pre), CornerFilletOverrides.None, c)
                )
        );
    }

    [Fact]
    public void ForceProbe_OnASkippedCornerAForceBuilds_IsNull()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        Assert.NotNull(pre);
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(report);

        FilletCornerReport clean = report
            .Corners.Where(c =>
                (c.TaxiwayA is not null)
                && (c.Outcome == FilletCornerOutcome.Skipped)
                && (c.SkipReason is { } reason)
                && FilletCornerReport.ForceBypasses(reason)
            )
            .First(c => Forced(pre, c).Effect == FilletOverrideEffect.Applied);

        Assert.Null(FilletArcGenerator.ForceRefusal(LayoutCloner.DeepClone(pre), CornerFilletOverrides.None, clean));
    }

    // The override row of a pass with the corner forced and nothing else.
    private static FilletOverrideReport Forced(AirportGroundLayout pre, FilletCornerReport corner) =>
        Assert.Single(FilletReportLayouts.Apply(pre, FilletReportLayouts.OverrideFor(corner) with { Force = true }).Overrides);

    /// <summary>
    /// Asserts that the Standard pass at <paramref name="shortId"/> reports a row at <paramref name="junctionNodeId"/> for the
    /// arm pair <paramref name="taxiwayA"/>/<paramref name="taxiwayB"/> (null for the junction's own row) with that outcome
    /// and reason, and returns it.
    /// </summary>
    private static FilletCornerReport AssertCorner(
        string shortId,
        int junctionNodeId,
        string? taxiwayA,
        string? taxiwayB,
        FilletCornerOutcome outcome,
        FilletSkipReason? reason
    )
    {
        FilletReport? report = FilletReportLayouts.StandardReport(shortId);
        Assert.NotNull(report);

        FilletCornerReport? row = report.Corners.FirstOrDefault(c =>
            (c.JunctionNodeId == junctionNodeId) && (c.TaxiwayA == taxiwayA) && (c.TaxiwayB == taxiwayB) && (c.SkipReason == reason)
        );
        Assert.True(row is not null, $"{shortId} junction {junctionNodeId} {taxiwayA}/{taxiwayB}: no row with reason {reason}");
        Assert.Equal(outcome, row.Outcome);
        return row;
    }

    [Theory]
    [InlineData("oak")]
    [InlineData("sfo")]
    public void EditFreeOverrides_LeaveTheLayoutByteIdentical(string shortId)
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet(shortId);
        Assert.NotNull(pre);

        AirportGroundLayout plain = LayoutCloner.DeepClone(pre);
        FilletStatistics plainStats = new FilletArcGenerator().Apply(plain, CornerFilletOverrides.None);
        List<CornerFilletOverride> entries =
        [
            .. plainStats.Report.Corners.Where(c => c.TaxiwayA is not null).Take(40).Select(FilletReportLayouts.OverrideFor),
        ];

        AirportGroundLayout overridden = LayoutCloner.DeepClone(pre);
        FilletStatistics overriddenStats = new FilletArcGenerator().Apply(overridden, new CornerFilletOverrides(entries));

        Assert.Equal(entries.Count, overriddenStats.Report.Overrides.Count(o => o.Match == FilletOverrideMatch.Matched));
        Assert.Equal(GroundLayoutSerializer.Serialize(plain), GroundLayoutSerializer.Serialize(overridden));
    }

    [Fact]
    public void BuiltCorner_TangentsMatchItsArc()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        Assert.NotNull(pre);
        AirportGroundLayout built = LayoutCloner.DeepClone(pre);
        FilletReport report = new FilletArcGenerator().Apply(built, CornerFilletOverrides.None).Report;

        List<FilletCornerReport> rows = [.. report.Corners.Where(c => c.Outcome == FilletCornerOutcome.Built)];
        Assert.NotEmpty(rows);
        int straightArms = 0;
        List<string> misses = [];
        foreach (FilletCornerReport row in rows)
        {
            // A corner whose arc the normalizer removed after the executor built it gives no tangent points: no arc ends there.
            if ((row.TangentA is null) && (row.TangentB is null))
            {
                continue;
            }

            FilletTangent a = Assert.IsType<FilletTangent>(row.TangentA);
            FilletTangent b = Assert.IsType<FilletTangent>(row.TangentB);
            if (!built.Arcs.Any(arc => (FeetBetween(arc.Nodes[0].Position, At(a)) < 0.5) && (FeetBetween(arc.Nodes[1].Position, At(b)) < 0.5)))
            {
                misses.Add($"J{row.JunctionNodeId} {row.TaxiwayA}/{row.TaxiwayB}");
            }

            straightArms += AssertAlongArm(pre, row, row.TaxiwayA!, row.BearingA!.Value, a);
            straightArms += AssertAlongArm(pre, row, row.TaxiwayB!, row.BearingB!.Value, b);
        }

        Assert.True(misses.Count == 0, $"{misses.Count} of {rows.Count} built corners' tangents end no arc: {string.Join("; ", misses.Take(12))}");
        Assert.Equal(
            built.Arcs.Count(arc => arc.Origin?.StartsWith("corner@", StringComparison.Ordinal) == true),
            rows.Count(r => r.TangentA is not null)
        );
        Assert.True(straightArms > 0, "no built corner has a tangent on its arm's first edge");
    }

    [Fact]
    public void PinRange_AgreesWithPinValidation()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(pre);
        Assert.NotNull(report);
        FilletCornerReport corner = report.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        FilletPinRange range = Assert.IsType<FilletPinRange>(corner.PinRangeA);

        FilletOverrideReport atMax = PinA(pre, corner, range.MaxFt);
        Assert.Equal(FilletOverrideEffect.Applied, atMax.Effect);

        TaxiwayArm arm = ArmOf(pre, corner, corner.TaxiwayA!, corner.BearingA!.Value);
        FilletSkipReason expected =
            ((range.MaxFt + 1.0) > (arm.LengthFt - CornerPlanner.PinnedTangentFarMarginFt))
                ? FilletSkipReason.PinBeyondArm
                : FilletSkipReason.PinPastIntersection;
        FilletOverrideReport pastMax = PinA(pre, corner, range.MaxFt + 1.0);
        Assert.Equal((FilletOverrideEffect.Rejected, expected), (pastMax.Effect!.Value, pastMax.RejectedReason!.Value));

        FilletOverrideReport underMin = PinA(pre, corner, range.MinFt - 1.0);
        Assert.Equal((FilletOverrideEffect.Rejected, FilletSkipReason.PinTooClose), (underMin.Effect!.Value, underMin.RejectedReason!.Value));
    }

    [Fact]
    public void JunctionLevelRow_ListsItsArms()
    {
        FilletCornerReport row = AssertCorner("oak", 21, null, null, FilletCornerOutcome.Skipped, FilletSkipReason.ShapePoint);

        Assert.True(row.Arms.Count >= 2, $"junction 21 lists {row.Arms.Count} arms");
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        Assert.NotNull(pre);
        GroundNode node = pre.Nodes[21];
        FilletArm[] expected =
        [
            .. TaxiwayArmBuilder
                .CollectEdges(node)
                .Select(e => new FilletArm(e.TaxiwayName, FilletGeometry.InitialBearing(node, e.OtherNode(node), e))),
        ];
        Assert.Equal(expected, row.Arms);
        Assert.All(row.Arms, arm => Assert.False(string.IsNullOrWhiteSpace(arm.Taxiway)));
        Assert.Null(row.TangentA);
        Assert.Null(row.TangentB);
        Assert.Null(row.PinRangeA);
        Assert.Null(row.PinRangeB);
    }

    [Fact]
    public void PinRangeOf_IsNullOnlyWhenTheFirstCrossingLeavesNoRoom()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(pre);
        Assert.NotNull(report);
        FilletCornerReport corner = report.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        TaxiwayArm arm = ArmOf(pre, corner, corner.TaxiwayA!, corner.BearingA!.Value);

        // The arm as if another taxiway joined it at its first node, 8 ft (no room) or 10 ft (room for exactly one pin) out.
        TaxiwayArm CrossedAt(double ft) =>
            arm with
            {
                Walk = arm.Walk with { Steps = [arm.Walk.Steps[0] with { CumulativeDistFt = ft, HasOtherTaxiways = true }] },
            };

        Assert.Null(FilletReportCollector.PinRangeOf(CrossedAt(8.0)));
        Assert.Equal(
            new FilletPinRange(CornerPlanner.MinPinnedTangentFt, 10.0 - CornerPlanner.PinnedTangentFarMarginFt),
            FilletReportCollector.PinRangeOf(CrossedAt(10.0))
        );
    }

    [Fact]
    public void PinnedTangentPastABend_ReportsItsAlongArmDistance()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(pre);
        Assert.NotNull(report);

        // Built corners whose arm A bends at a shape point, each with a pin 3 ft past the bend, clear of the next node.
        var candidates = report
            .Corners.Where(c => c.Outcome == FilletCornerOutcome.Built)
            .Select(c => (Corner: c, PinFt: PinPastBendFt(ArmOf(pre, c, c.TaxiwayA!, c.BearingA!.Value), pre.Nodes[c.JunctionNodeId])))
            .Where(x => x.PinFt is not null)
            .Take(10)
            .ToList();
        Assert.NotEmpty(candidates);

        // The first whose pin the pass honours (a pin can still be refused for its arc or its neighbours).
        (FilletCornerReport corner, double pinFt, FilletReport pinned) = candidates
            .Select(x =>
                (x.Corner, x.PinFt!.Value, FilletReportLayouts.Apply(pre, FilletReportLayouts.OverrideFor(x.Corner) with { TangentAFt = x.PinFt }))
            )
            .First(x => x.Item3.Overrides[0].Effect == FilletOverrideEffect.Applied);
        FilletCornerReport row = Assert.Single(pinned.Corners, c => IsSameCorner(c, corner));
        Assert.Equal(FilletCornerOutcome.Built, row.Outcome);
        Assert.Equal(pinFt, Assert.IsType<FilletTangent>(row.TangentA).DistanceFt, 0.5);
    }

    [Fact]
    public void ArmPaths_StartAtTheApex_RiseAlongTheArm_AndHoldTheTangentPoints()
    {
        FilletCornerReport row = BentArmCorner();

        foreach (
            (IReadOnlyList<FilletArmPoint>? path, FilletTangent? tangent) in (ReadOnlySpan<(IReadOnlyList<FilletArmPoint>?, FilletTangent?)>)
                [(row.ArmPathA, row.TangentA), (row.ArmPathB, row.TangentB)]
        )
        {
            Assert.NotNull(path);
            Assert.Equal(new FilletArmPoint(row.ApexLat, row.ApexLon, 0.0), path[0]);
            Assert.All(path.Skip(1).Zip(path), pair => Assert.True(pair.First.DistanceFt > pair.Second.DistanceFt));
            FilletTangent onArm = Assert.IsType<FilletTangent>(tangent);
            Assert.InRange(FeetBetween(FilletArmPath.PointAt(path, onArm.DistanceFt), At(onArm)), 0.0, 1.0);
        }

        Assert.True(row.ArmPathA!.Count >= 3, "arm A bends, so its path has a node past the bend");
    }

    [Fact]
    public void JunctionOverride_SetsTheJunctionRowsOverrideIndex()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        Assert.NotNull(pre);
        FilletCornerReport junction = AssertCorner("oak", 21, null, null, FilletCornerOutcome.Skipped, FilletSkipReason.ShapePoint);
        CornerFilletOverride suppress = new(
            junction.ApexLat,
            junction.ApexLon,
            junction.Arms[0].Taxiway.Trim().ToUpperInvariant(),
            junction.Arms[1].Taxiway.Trim().ToUpperInvariant(),
            junction.Arms[0].Bearing,
            junction.Arms[1].Bearing,
            Suppress: true,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );

        FilletReport report = FilletReportLayouts.Apply(pre, suppress);

        Assert.Equal(FilletOverrideMatch.Matched, Assert.Single(report.Overrides).Match);
        FilletCornerReport row = Assert.Single(report.Corners, c => (c.JunctionNodeId == 21) && (c.TaxiwayA is null));
        Assert.Equal(0, row.AppliedOverrideIndex);
    }

    /// <summary>
    /// The first built corner of OAK's Standard report whose arm A bends at a shape point, as
    /// <see cref="PinnedTangentPastABend_ReportsItsAlongArmDistance"/> picks its candidates.
    /// </summary>
    internal static FilletCornerReport BentArmCorner()
    {
        AirportGroundLayout? pre = FilletReportLayouts.LoadPreFillet("oak");
        FilletReport? report = FilletReportLayouts.StandardReport("oak");
        Assert.NotNull(pre);
        Assert.NotNull(report);
        return report.Corners.First(c =>
            (c.Outcome == FilletCornerOutcome.Built)
            && (PinPastBendFt(ArmOf(pre, c, c.TaxiwayA!, c.BearingA!.Value), pre.Nodes[c.JunctionNodeId]) is not null)
        );
    }

    // The arm of the pre-fillet junction the row names, as the pass builds it.
    private static TaxiwayArm ArmOf(AirportGroundLayout pre, FilletCornerReport row, string taxiway, double bearing) =>
        TaxiwayArmBuilder
            .BuildArms(pre.Nodes[row.JunctionNodeId], [])
            .Single(a => (a.TaxiwayName == taxiway) && (a.BearingFromJunctionDeg == bearing));

    // A pin 3 ft past the arm's first node when that node is a shape point the arm bends at by 2 degrees or more and the pin
    // stays clear of the next node and within the arm's pin range; else null.
    private static double? PinPastBendFt(TaxiwayArm arm, GroundNode apex)
    {
        IReadOnlyList<TaxiwayWalk.WalkStep> steps = arm.Walk.Steps;
        if ((steps.Count < 2) || steps[0].HasOtherTaxiways)
        {
            return null;
        }

        double bendDeg = BearingGapDeg(
            GeoMath.BearingTo(apex.Position, steps[0].FarNode.Position),
            GeoMath.BearingTo(steps[0].FarNode.Position, steps[1].FarNode.Position)
        );
        double pinFt = steps[0].CumulativeDistFt + 3.0;
        bool clear = (pinFt + 2.0) < steps[1].CumulativeDistFt;
        return ((bendDeg >= 2.0) && clear && (pinFt <= CornerPlanner.PinFarLimitFt(arm))) ? pinFt : null;
    }

    private static bool IsSameCorner(FilletCornerReport row, FilletCornerReport corner) =>
        (row.ApexLat == corner.ApexLat)
        && (row.ApexLon == corner.ApexLon)
        && (row.TaxiwayA == corner.TaxiwayA)
        && (row.TaxiwayB == corner.TaxiwayB)
        && (row.BearingA == corner.BearingA)
        && (row.BearingB == corner.BearingB);

    // The pass on a copy of pre with one override pinning tangent A of the corner at pinFt, and that override's row.
    private static FilletOverrideReport PinA(AirportGroundLayout pre, FilletCornerReport corner, double pinFt) =>
        Assert.Single(FilletReportLayouts.Apply(pre, FilletReportLayouts.OverrideFor(corner) with { TangentAFt = pinFt }).Overrides);

    // On an arm whose first edge reaches past the tangent, the along-arm distance is the straight distance from the apex: 1
    // when the arm was checked so, else 0.
    private static int AssertAlongArm(AirportGroundLayout pre, FilletCornerReport row, string taxiway, double bearing, FilletTangent tangent)
    {
        GroundNode apex = pre.Nodes[row.JunctionNodeId];
        var apexAt = new LatLon(row.ApexLat, row.ApexLon);
        GroundEdge? first = apex
            .Edges.OfType<GroundEdge>()
            .FirstOrDefault(e => (e.TaxiwayName == taxiway) && (BearingGapDeg(GeoMath.BearingTo(apexAt, e.OtherNode(apex).Position), bearing) < 1.0));
        if ((first is null) || (FeetBetween(first.OtherNode(apex).Position, apexAt) <= (tangent.DistanceFt + 1.0)))
        {
            return 0;
        }

        Assert.Equal(FeetBetween(apexAt, At(tangent)), tangent.DistanceFt, 0.5);
        return 1;
    }

    private static LatLon At(FilletTangent tangent) => new(tangent.Lat, tangent.Lon);

    private static double FeetBetween(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    private static double BearingGapDeg(double first, double second) => Math.Abs(((((first - second) % 360.0) + 540.0) % 360.0) - 180.0);
}

/// <summary>The committed pre-fillet test layouts the fillet report and override tests run on.</summary>
internal static class FilletReportLayouts
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, FilletReport?> StandardReports = new();

    /// <summary>The Standard pass's report on <paramref name="shortId"/>'s committed layout, built once; null when it is not committed.</summary>
    public static FilletReport? StandardReport(string shortId) =>
        StandardReports.GetOrAdd(shortId, id => LoadPreFillet(id) is { } pre ? Apply(pre) : null);

    public static AirportGroundLayout? LoadPreFillet(string shortId)
    {
        string path = Path.Combine("TestData", $"{shortId}.geojson");
        if (!File.Exists(path))
        {
            return null;
        }

        return GeoJsonParser.Parse(shortId, File.ReadAllText(path), null, TestLayoutInputs.For(shortId, videoMap: null), FilletMode.None);
    }

    /// <summary>An edit-free override keyed on <paramref name="corner"/>'s apex, taxiway names and arm bearings.</summary>
    public static CornerFilletOverride OverrideFor(FilletCornerReport corner)
    {
        Assert.NotNull(corner.TaxiwayA);
        Assert.NotNull(corner.TaxiwayB);
        return new(
            corner.ApexLat,
            corner.ApexLon,
            corner.TaxiwayA.Trim().ToUpperInvariant(),
            corner.TaxiwayB.Trim().ToUpperInvariant(),
            Assert.NotNull(corner.BearingA),
            Assert.NotNull(corner.BearingB),
            Suppress: false,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );
    }

    /// <summary>Runs the Standard pass on a copy of <paramref name="pre"/> with <paramref name="entries"/>.</summary>
    public static FilletReport Apply(AirportGroundLayout pre, params CornerFilletOverride[] entries) =>
        new FilletArcGenerator().Apply(LayoutCloner.DeepClone(pre), new CornerFilletOverrides(entries)).Report;
}
