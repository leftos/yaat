namespace Yaat.Phraseology;

/// <summary>What a hold short is short of.</summary>
/// <param name="IsRunway">True when the name is a runway designator, which is spoken as one.</param>
/// <param name="Name">The target's name, as it is spelled when spoken.</param>
/// <param name="Written">The target as it is written ("28R", "spot 17"); the host's, since it knows its target names.</param>
public sealed record HoldTarget(bool IsRunway, string Name, string Written);

/// <summary>Where a pilot calls from. The kinds are closed, so a test can walk them.</summary>
public abstract record CallPlace
{
    private CallPlace() { }

    /// <summary>No known place.</summary>
    public sealed record Ramp : CallPlace;

    /// <summary>On a stand or a ramp spot.</summary>
    /// <param name="Noun">The noun before the name.</param>
    /// <param name="Name">The stand's or spot's name.</param>
    public sealed record AtStand(StandNoun Noun, string Name) : CallPlace;

    /// <summary>Off the stand a completed push started from.</summary>
    /// <param name="Noun">The noun before the name.</param>
    /// <param name="Name">The stand's name.</param>
    public sealed record PushedBackFrom(StandNoun Noun, string Name) : CallPlace;

    /// <summary>Sitting on a movement-area taxiway.</summary>
    /// <param name="Taxiway">The taxiway's name.</param>
    public sealed record OnTaxiway(string Taxiway) : CallPlace;

    /// <summary>Holding short of a target on a taxiway.</summary>
    /// <param name="Target">What the aircraft holds short of.</param>
    /// <param name="Taxiway">The taxiway it holds on.</param>
    public sealed record HoldingShortAt(HoldTarget Target, string Taxiway) : CallPlace;
}
