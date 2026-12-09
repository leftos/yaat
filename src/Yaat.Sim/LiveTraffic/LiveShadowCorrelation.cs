using Microsoft.Extensions.Logging;

namespace Yaat.Sim.LiveTraffic;

/// <summary>
/// Whether a live-traffic shadow is correlated, as the conflict-alert detector and the client's unlinked display both judge it.
/// </summary>
public static class LiveShadowCorrelation
{
    private static readonly ILogger Log = SimLog.CreateLogger("LiveShadowCorrelation");

    /// <summary>
    /// The VFR conspicuity codes of 7110.65 §5-2-11.a, squawked in lieu of 1200 with no flight plan:
    /// 1200, 1202 (gliders), 1203 (VFR formation lead), 1255 (firefighting), 1277 (SAR).
    /// </summary>
    private static readonly uint[] VfrConspicuityCodes = [1200, 1202, 1203, 1255, 1277];

    /// <summary>True for a 7110.65 §5-2-11.a VFR conspicuity code (see <see cref="VfrConspicuityCodes"/>).</summary>
    public static bool IsVfrConspicuityCode(uint code) => VfrConspicuityCodes.Contains(code);

    /// <summary>
    /// True for a shadow that is uncorrelated: Unknown rules, or no flight plan on a code that is not a VFR conspicuity code,
    /// whatever rules the feed carried. Such a shadow keeps the conflict-alert pairing and the unlinked display it had before
    /// its rules were carried; a plan-less shadow on a conspicuity code is VFR and correlated.
    /// </summary>
    public static bool IsUncorrelated(bool isUnknownRules, bool hasFlightPlan, uint code) =>
        isUnknownRules || (!hasFlightPlan && !IsVfrConspicuityCode(code));
}
