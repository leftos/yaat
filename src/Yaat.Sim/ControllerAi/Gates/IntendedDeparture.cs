using Yaat.Sim.Commands;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>The departure clearance a caller is about to give the departure it judges, before the aircraft holds it.</summary>
/// <param name="Instruction">The departure instruction of the clearance.</param>
/// <param name="Route">The SID and route the clearance resolves for that instruction; null when it resolves none.</param>
internal sealed record IntendedDeparture(DepartureInstruction Instruction, DepartureRouteResult? Route);
