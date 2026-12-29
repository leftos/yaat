namespace Yaat.ControllerAi;

/// <summary>Why a request waits, as far as the crew is told.</summary>
public enum StandbyCause
{
    /// <summary>One other aircraft is in the way of the route.</summary>
    TrafficOnRoute,

    /// <summary>Several aircraft are in the way of the route.</summary>
    SeveralOnRoute,

    /// <summary>No route is found that can be put into words; it waits for no aircraft.</summary>
    NoRoute,
}
