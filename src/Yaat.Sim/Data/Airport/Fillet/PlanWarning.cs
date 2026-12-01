namespace Yaat.Sim.Data.Airport.Fillet;

public sealed record PlanWarning(int? JunctionNodeId, int? CornerId, string Code, string Message)
{
    public const string DegenerateRadius = "DEGENERATE_RADIUS";
    public const string SingleCutRejected = "SINGLE_CUT_REJECTED";
    public const string CornerDemoted = "CORNER_DEMOTED";
    public const string SharedArmScaled = "SHARED_ARM_SCALED";
    public const string CoincidentCutMerged = "COINCIDENT_CUT_MERGED";
    public const string NoOwningCut = "NO_OWNING_CUT";

    /// <summary>A forced through pair is filleted, so its junction loses the preserved node it has without the force.</summary>
    public const string ForcedCornerUnpreserves = "FORCED_CORNER_UNPRESERVES";

    /// <summary>
    /// A pinned tangent cut leaves less than <see cref="FilletConstants.MinSharedArmClearGapFt"/> of straight to the
    /// neighbouring junction's cuts on a shared arm; the pin is honoured.
    /// </summary>
    public const string PinnedShortStraight = "PINNED_SHORT_STRAIGHT";

    /// <summary>
    /// A pinned corner builds, but its arc's tightest radius is under the jet category's main-gear turn radius: jets slow
    /// right down to take it, and larger jets need a wider radius.
    /// </summary>
    public const string PinnedTightRadius = "PINNED_TIGHT_RADIUS";

    /// <summary>
    /// Both arms of a built pinned corner hold pins more than <see cref="FilletConstants.AsymmetryThreshold"/> apart in
    /// length: no circular arc meets both, so the turn tightens at the nearer pin.
    /// </summary>
    public const string PinnedLopsided = "PINNED_LOPSIDED";
    public const string SubThresholdCutSkipped = "SUB_THRESHOLD_CUT_SKIPPED";
    public const string UnconsumedIncidentEdge = "UNCONSUMED_INCIDENT_EDGE";
    public const string UnconsumedReconnectSafetyNet = "UNCONSUMED_RECONNECT_SAFETY_NET";
}
