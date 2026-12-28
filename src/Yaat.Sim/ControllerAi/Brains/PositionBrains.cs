namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>Which brain plays which controller role, for every host of the controller AI.</summary>
public static class PositionBrains
{
    /// <summary>The brain of <paramref name="position"/>: Ground and Local issue commands, every other role observes.</summary>
    public static IPositionBrain BrainFor(AiPositionConfig position) =>
        position.Role switch
        {
            ControlRole.Ground => new GroundBrain(position),
            ControlRole.Local => new LocalBrain(position),
            _ => new ObserverBrain(position),
        };
}
