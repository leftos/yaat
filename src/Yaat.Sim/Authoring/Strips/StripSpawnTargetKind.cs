namespace Yaat.Sim.Authoring.Strips;

/// <summary>Where an aircraft's strip goes when the session places it without a command.</summary>
public enum StripSpawnTargetKind
{
    /// <summary>No strip is printed automatically.</summary>
    None,

    /// <summary>The departure strip is put into a bay at spawn.</summary>
    Bay,

    /// <summary>The departure strip prints to the departure printer at spawn.</summary>
    DeparturePrinter,

    /// <summary>The approach student's departure strip is put into the position's bay when the aircraft starts its takeoff roll.</summary>
    TakeoffRollBay,

    /// <summary>The arrival strip prints to the arrival printer when the aircraft is airborne and close enough.</summary>
    ArrivalPrinter,

    /// <summary>An arrival whose student facility does not enable arrival strips: none prints automatically.</summary>
    ArrivalStripsOff,
}
