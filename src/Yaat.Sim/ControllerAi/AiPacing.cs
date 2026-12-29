using Yaat.ControllerAi.Desks;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// A frequency is serial: a position transmits at most once per tick, leaves a varying gap between transmissions, and takes a
/// per-aircraft think time between noticing something and keying up. The core's <see cref="Pacing"/> does the work; the rules
/// that have not moved into the core read it here.
/// </summary>
/// <param name="seed">The AI's seed (<see cref="ControllerAiConfig.Seed"/>).</param>
/// <param name="positionId">The position's id.</param>
public sealed class AiPacing(int seed, string positionId)
{
    public const double MinGapSeconds = Pacing.MinGapSeconds;
    public const double GapJitterSeconds = Pacing.GapJitterSeconds;
    public const double ThinkMinSeconds = Pacing.ThinkMinSeconds;
    public const double ThinkMaxSeconds = Pacing.ThinkMaxSeconds;

    public double NextTransmitAtSeconds => Core.NextTransmitAtSeconds ?? double.NegativeInfinity;

    public bool IssuedThisTick => Core.TransmittedThisTick;

    /// <summary>The position's pacing in the core.</summary>
    internal Pacing Core { get; } = new(unchecked((ulong)seed), positionId);

    public void BeginTick() => Core.BeginTick();

    public bool CanTransmit(double now) => Core.CanTransmit(now);

    public void MarkTransmitted(double now) => Core.MarkTransmitted(now);

    /// <summary>Seconds between the rule first applying to the aircraft and the position keying up for it.</summary>
    public static double ThinkTimeSeconds(string callsign, string rule) => Pacing.ThinkSeconds(callsign, rule);

    public void Reset() => Core.Reset();
}
