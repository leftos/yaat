namespace Yaat.Sim;

/// <summary>
/// A bar an aircraft holds at or has ahead on its taxi route, as <see cref="Data.Airport.TaxiRoute.HoldShortsAhead"/> lists it and the training hub
/// sends it.
/// </summary>
/// <param name="NodeId">The bar's ground-layout node.</param>
/// <param name="Target">The runway ("28R/10L"), taxiway ("C") or spot ("$17") held short of; null when the bar names none.</param>
/// <param name="Reason">The <see cref="Data.Airport.HoldShortReason"/> name.</param>
/// <param name="Cleared">Whether the aircraft may pass: a CROSS, the auto-cross or a stored departure clearance cleared the bar.</param>
/// <param name="HoldsAt">
/// Where the nose stops for a hold short of a taxiway, set back from the node; null when it stops at the node itself (a runway's
/// bar, a spot).
/// </param>
public sealed record TaxiHoldShortDto(int NodeId, string? Target, string Reason, bool Cleared, LatLon? HoldsAt);
