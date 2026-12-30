namespace Yaat.Phraseology;

/// <summary>Why a crew is told to stand by.</summary>
public abstract record StandbyReason
{
    private protected StandbyReason() { }
}

/// <summary>"traffic Southwest taxiing southeast on W"; "on your route" when the taxiway is unknown or the traffic stands on the ramp.</summary>
/// <param name="Traffic">The traffic.</param>
/// <param name="Taxiing">Where it moves; null for traffic that stands.</param>
/// <param name="Taxiway">The taxiway it is on; null when unknown, and for traffic that stands on the ramp.</param>
public sealed record TrafficOnRoute(Traffic Traffic, CompassPoint? Taxiing, string? Taxiway) : StandbyReason;

/// <summary>"multiple aircraft on your route".</summary>
public sealed record MultipleOnRoute : StandbyReason;

/// <summary>"working on your route".</summary>
public sealed record WorkingOnRoute : StandbyReason;

/// <summary>"company 737 pushing off gate S5"; "pushing in your area" when the stand is unknown.</summary>
/// <param name="Traffic">The traffic that pushes.</param>
/// <param name="Off">The stand it leaves; null when unknown.</param>
public sealed record TrafficPushing(OperatedTraffic Traffic, StandName? Off) : StandbyReason;

/// <summary>"traffic pushing off gates S5 and S6".</summary>
/// <param name="First">The stand one aircraft leaves.</param>
/// <param name="Second">The stand the other leaves.</param>
public sealed record TwoPushing(StandName First, StandName Second) : StandbyReason;

/// <summary>"multiple aircraft pushing in your area".</summary>
public sealed record MultiplePushing : StandbyReason;

/// <summary>"behind company 737 at parking RON9 for push": the traffic pushes first.</summary>
/// <param name="Traffic">The traffic ahead in turn.</param>
/// <param name="At">The stand it waits on.</param>
public sealed record BehindForPush(OperatedTraffic Traffic, StandName At) : StandbyReason;

/// <summary>"company 737 pushing off parking RON9 ahead of you".</summary>
/// <param name="Traffic">The traffic that pushes.</param>
/// <param name="Off">The stand it leaves.</param>
public sealed record PushingAhead(OperatedTraffic Traffic, StandName Off) : StandbyReason;

/// <summary>"company 737 taxiing into the alley behind you".</summary>
/// <param name="Traffic">The traffic that comes in.</param>
public sealed record TaxiingIntoAlley(OperatedTraffic Traffic) : StandbyReason;

/// <summary>A reason in the host's own words, such as one a person typed.</summary>
/// <param name="Text">The words.</param>
public sealed record HostReason(Said Text) : StandbyReason;
