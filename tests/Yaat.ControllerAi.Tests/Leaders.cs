using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Tests;

/// <summary>Leader rows with valid defaults: a leader that has not departed, does not use the runway and is judged against a category F.</summary>
internal static class Leaders
{
    /// <summary>The runway in use, the rolls of both starting at the same place.</summary>
    public static readonly LeaderRunway Same = new(
        SamePavement: true,
        CentrelineFt: 0,
        PathsCross: true,
        StartsApart: false,
        ThresholdsOffset: false
    );

    /// <summary>The runway in use, the rolls starting apart.</summary>
    public static readonly LeaderRunway SameApart = Same with { StartsApart = true };

    /// <summary>A parallel, the paths not crossing, the thresholds level and the rolls starting abeam each other.</summary>
    public static LeaderRunway Parallel(double feet) =>
        new(SamePavement: false, feet, PathsCross: false, StartsApart: false, ThresholdsOffset: false);

    /// <summary>A departure in the judged departure's direction.</summary>
    public static LeaderDeparture Rolled(LeaderRunway runway, double? rollStarted, double? airborne) =>
        new(runway, FromOtherEnd: false, rollStarted, airborne);

    /// <summary>A departure from the other end.</summary>
    public static LeaderDeparture FromOtherEnd(LeaderRunway runway, double? airborne) =>
        new(runway, FromOtherEnd: true, RollStartedAtSeconds: null, airborne);

    public static LeaderWake Wake(string id, WakeCategory category) =>
        new()
        {
            AircraftId = id,
            Category = category,
            DepartureCategory = WakeCategory.F,
            FromIntersection = false,
            Awaited = null,
            AwaitedFromOtherEnd = null,
            Departed = null,
        };

    public static LeaderRow Row(LeaderWake wake) =>
        new()
        {
            Wake = wake,
            UsesFromOtherEnd = OtherEndUse.None,
            Ahead = null,
        };
}
