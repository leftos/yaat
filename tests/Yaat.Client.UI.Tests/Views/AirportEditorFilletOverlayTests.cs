using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Fillet layer's case table: each report row fed through <see cref="AirportEditorFilletOverlay.Of"/> gives the shape,
/// badge, mint arc, amber dot and rejected outline its outcome, skip reason, override effect and match call for, or is
/// dropped; with the badge letter and the forceable set on their own.
/// </summary>
public class AirportEditorFilletOverlayTests
{
    private const double ApexLat = 37.7;
    private const double ApexLon = -122.2;

    public static TheoryData<FilletSkipReason> ForceableReasons =>
        [FilletSkipReason.BelowMinAngle, FilletSkipReason.NearHairpin, FilletSkipReason.RadiusFloor, FilletSkipReason.Ineligible];

    public static TheoryData<FilletSkipReason> UnforceableReasons =>
        [FilletSkipReason.SameFarNode, FilletSkipReason.NoTurn, FilletSkipReason.Deduplicated, FilletSkipReason.CoincidentCuts];

    [Fact]
    public void Built_IsAnArc_WithNoBadge()
    {
        AirportEditorFilletCorner corner = Single(Row(FilletCornerOutcome.Built, null));

        Assert.Equal((AirportEditorCornerShape.Arc, null, false, false, false), Look(corner));
        Assert.NotNull(corner.TangentA);
        Assert.NotNull(corner.TangentB);
    }

    [Fact]
    public void ChordDegraded_IsAChord()
    {
        AirportEditorFilletCorner corner = Single(Row(FilletCornerOutcome.ChordDegraded, FilletSkipReason.DegenerateRadius));

        Assert.Equal((AirportEditorCornerShape.Chord, null, false, false, false), Look(corner));
    }

    [Theory]
    [MemberData(nameof(ForceableReasons))]
    public void SkippedForceable_IsAnAmberDot(FilletSkipReason reason)
    {
        AirportEditorFilletCorner corner = Single(Row(FilletCornerOutcome.Skipped, reason));

        Assert.Equal((AirportEditorCornerShape.SkipDot, null, false, false, true), Look(corner));
    }

    [Theory]
    [MemberData(nameof(UnforceableReasons))]
    public void SkippedUnforceable_IsAGreyDot(FilletSkipReason reason)
    {
        AirportEditorFilletCorner corner = Single(Row(FilletCornerOutcome.Skipped, reason));

        Assert.Equal((AirportEditorCornerShape.SkipDot, null, false, false, false), Look(corner));
    }

    [Fact]
    public void Suppressed_IsItsSBadgeAlone()
    {
        FilletReport report = Report(Row(FilletCornerOutcome.Skipped, FilletSkipReason.Suppressed, 0), Applied(Override() with { Suppress = true }));

        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Corners);

        Assert.Equal((AirportEditorCornerShape.None, 'S', true, false, false), Look(corner));
    }

    [Fact]
    public void UnnamedCollinear_IsDropped_AndNamedCollinearIsDrawn()
    {
        Assert.Null(AirportEditorFilletOverlay.Of(Report(Row(FilletCornerOutcome.Skipped, FilletSkipReason.Collinear)), null, null));

        FilletReport named = Report(Row(FilletCornerOutcome.Skipped, FilletSkipReason.Collinear, 0), Applied(Override() with { Force = true }));
        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(named, null, null)!.Corners);
        Assert.Equal((AirportEditorCornerShape.SkipDot, 'F', true, false, true), Look(corner));
    }

    [Fact]
    public void JunctionLevelRow_IsDropped()
    {
        var junction = new FilletCornerReport(
            1,
            ApexLat,
            ApexLon,
            null,
            null,
            null,
            null,
            FilletCornerOutcome.Skipped,
            FilletSkipReason.Ineligible,
            null,
            null,
            []
        );

        Assert.Null(AirportEditorFilletOverlay.Of(Report(junction), null, null));
    }

    [Theory]
    [InlineData(true, 120.0, true, 40.0, 'S')]
    [InlineData(false, 120.0, true, 40.0, 'F')]
    [InlineData(false, 120.0, false, 40.0, 'P')]
    [InlineData(false, 120.0, false, null, 'R')]
    public void Applied_BadgesItsFirstEdit_InSFPROrder(bool suppress, double? radius, bool force, double? pin, char badge)
    {
        CornerFilletOverride entry = Override() with { Suppress = suppress, RadiusFt = radius, Force = force, TangentAFt = pin };
        FilletReport report = Report(Row(FilletCornerOutcome.Built, null, 0), Applied(entry));

        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Corners);

        Assert.Equal((badge, true, false), (corner.Badge, corner.Overridden, corner.BadgeRejected));
    }

    [Fact]
    public void AppliedWithNoEdits_HasNoBadge_AndNoMintArc()
    {
        FilletReport report = Report(Row(FilletCornerOutcome.Built, null, 0), Applied(Override()));

        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Corners);

        Assert.Equal((AirportEditorCornerShape.Arc, null, false, false, false), Look(corner));
    }

    [Theory]
    [InlineData(FilletSkipReason.PinOnNode, 'P')]
    [InlineData(FilletSkipReason.PinTooClose, 'P')]
    [InlineData(FilletSkipReason.Unsteerable, 'F')]
    [InlineData(FilletSkipReason.SharedArmClearGap, 'F')]
    public void Rejected_IsAnOutlinedBadge_PForAPinRefusal_ElseF(FilletSkipReason reason, char badge)
    {
        var rejected = new FilletOverrideReport(
            Override() with
            {
                Force = true,
                TangentAFt = 40,
            },
            FilletOverrideMatch.Matched,
            1,
            "",
            FilletOverrideEffect.Rejected,
            reason,
            null
        );
        FilletReport report = Report(Row(FilletCornerOutcome.Skipped, FilletSkipReason.NearHairpin, 0), rejected);

        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Corners);

        Assert.Equal((AirportEditorCornerShape.SkipDot, badge, false, true, true), Look(corner));
    }

    [Fact]
    public void NotReachable_IsAnOutlinedBadgeOfItsEdit()
    {
        var notReachable = new FilletOverrideReport(
            Override() with
            {
                RadiusFt = 90,
            },
            FilletOverrideMatch.Matched,
            1,
            "",
            FilletOverrideEffect.NotReachable,
            null,
            null
        );
        FilletReport report = Report(Row(FilletCornerOutcome.Skipped, FilletSkipReason.SameFarNode, 0), notReachable);

        AirportEditorFilletCorner corner = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Corners);

        Assert.Equal((AirportEditorCornerShape.SkipDot, 'R', false, true, false), Look(corner));
    }

    [Theory]
    [InlineData(FilletOverrideMatch.Orphaned, false)]
    [InlineData(FilletOverrideMatch.Ambiguous, true)]
    public void AnOverrideMatchingNoSingleCorner_IsDrawnAtItsSavedApex(FilletOverrideMatch match, bool ambiguous)
    {
        CornerFilletOverride entry = Override() with { ApexLat = ApexLat + 0.001, RadiusFt = 90 };
        var report = new FilletReport([], [new FilletOverrideReport(entry, match, null, "", null, null, null)]);

        AirportEditorFilletOrphan orphan = Assert.Single(AirportEditorFilletOverlay.Of(report, null, null)!.Orphans);

        Assert.Equal(new AirportEditorFilletOrphan(new(entry.ApexLat, entry.ApexLon), ambiguous), orphan);
    }

    [Theory]
    [InlineData(FilletSkipReason.Collinear, true)]
    [InlineData(FilletSkipReason.BelowMinAngle, true)]
    [InlineData(FilletSkipReason.NearHairpin, true)]
    [InlineData(FilletSkipReason.RadiusFloor, true)]
    [InlineData(FilletSkipReason.Ineligible, true)]
    [InlineData(FilletSkipReason.SameFarNode, false)]
    [InlineData(FilletSkipReason.NoTurn, false)]
    [InlineData(FilletSkipReason.Unsteerable, false)]
    [InlineData(FilletSkipReason.Suppressed, false)]
    [InlineData(FilletSkipReason.PinOnNode, false)]
    public void IsForceable_IsTheSetForceBypasses(FilletSkipReason reason, bool forceable) =>
        Assert.Equal(forceable, AirportEditorCornerText.IsForceable(reason));

    [Theory]
    [InlineData(FilletSkipReason.PinTooClose, 'P')]
    [InlineData(FilletSkipReason.PinBeyondArm, 'P')]
    [InlineData(FilletSkipReason.PinConflict, 'P')]
    [InlineData(FilletSkipReason.PinPastIntersection, 'P')]
    [InlineData(FilletSkipReason.PinOverlapsNeighbour, 'P')]
    [InlineData(FilletSkipReason.PinOnNode, 'P')]
    [InlineData(FilletSkipReason.Unsteerable, 'F')]
    [InlineData(FilletSkipReason.NoTurn, 'F')]
    public void BadgeLetter_OfARejectedOverride(FilletSkipReason reason, char letter)
    {
        var rejected = new FilletOverrideReport(
            Override() with
            {
                Force = true,
            },
            FilletOverrideMatch.Matched,
            1,
            "",
            FilletOverrideEffect.Rejected,
            reason,
            null
        );

        Assert.Equal(letter, AirportEditorCornerText.BadgeLetter(rejected));
    }

    [Fact]
    public void BadgeLetter_OfASuppressThatAlsoAsksForTheRest_IsS()
    {
        CornerFilletOverride entry = Override() with { Suppress = true, RadiusFt = 90, Force = true, TangentBFt = 30 };

        Assert.Equal('S', AirportEditorCornerText.BadgeLetter(Applied(entry)));
        Assert.Null(AirportEditorCornerText.BadgeLetter(Applied(Override())));
    }

    private static (AirportEditorCornerShape, char?, bool, bool, bool) Look(AirportEditorFilletCorner corner) =>
        (corner.Shape, corner.Badge, corner.Overridden, corner.BadgeRejected, corner.Forceable);

    private static AirportEditorFilletCorner Single(FilletCornerReport row) =>
        Assert.Single(AirportEditorFilletOverlay.Of(Report(row), null, null)!.Corners);

    private static FilletReport Report(FilletCornerReport row, params FilletOverrideReport[] overrides) => new([row], overrides);

    // A right-angle A / B pair row; built and chord rows carry tangent points 60 ft out.
    private static FilletCornerReport Row(FilletCornerOutcome outcome, FilletSkipReason? reason, int? overrideIndex = null)
    {
        bool hasTangents = outcome != FilletCornerOutcome.Skipped;
        return new FilletCornerReport(1, ApexLat, ApexLon, "A", "B", 90, 0, outcome, reason, 75, hasTangents ? 75 : null, [])
        {
            TangentA = hasTangents ? new FilletTangent(ApexLat, ApexLon + 0.0002, 60) : null,
            TangentB = hasTangents ? new FilletTangent(ApexLat + 0.0002, ApexLon, 60) : null,
            AppliedOverrideIndex = overrideIndex,
        };
    }

    private static CornerFilletOverride Override() =>
        new(ApexLat, ApexLon, "A", "B", 90, 0, Suppress: false, RadiusFt: null, Force: false, TangentAFt: null, TangentBFt: null);

    private static FilletOverrideReport Applied(CornerFilletOverride entry) =>
        new(entry, FilletOverrideMatch.Matched, 1, "", FilletOverrideEffect.Applied, null, null);
}
