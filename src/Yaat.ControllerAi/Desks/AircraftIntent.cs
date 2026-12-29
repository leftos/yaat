namespace Yaat.ControllerAi.Desks;

/// <summary>What a controller last did for an aircraft, and so what it waits to see.</summary>
internal enum AircraftIntent
{
    /// <summary>Nothing it still waits on.</summary>
    None,

    /// <summary>It cleared a pushback.</summary>
    PushIssued,

    /// <summary>It cleared a taxi to a runway.</summary>
    TaxiIssued,

    /// <summary>It asked another position to approve a runway crossing.</summary>
    CrossingRequested,

    /// <summary>It cleared a runway crossing.</summary>
    CrossingIssued,

    /// <summary>It sent the aircraft to the tower.</summary>
    HandedToLocal,

    /// <summary>It cleared a taxi to a stand.</summary>
    TaxiInIssued,
}
