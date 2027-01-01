using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

public sealed partial class SimulationEngine
{
    /// <summary>
    /// The student-only bookkeeping of a successful human dispatch: two-way-comms registration, the session's record that a
    /// command was issued and, in solo training, the evaluator's record of the command. The last two are only for a command not
    /// judged someone else's (<see cref="PreDispatchCapture.IssuedByStudent"/>: true, or null on an older recording or a
    /// bare-engine send). A say-again-only compound answers nothing, so it gets none of them.
    /// </summary>
    private void RecordStudentCommand(AircraftState aircraft, CompoundCommand compound, DispatchFlags flags)
    {
        if (PilotRepeat.IsSayAgainOnly(compound))
        {
            return;
        }

        Pilot.PilotInitialContactEligibility.RegisterControllerContact(aircraft, Scenario, compound);
        SoloTrainingEvaluator.Gradability.RecordPilotCommand(flags.IssuedByStudent);
        if ((flags.SoloTrainingMode) && (flags.IssuedByStudent != false))
        {
            SoloTrainingEvaluator.RecordControllerCommand(aircraft, compound, flags.ElapsedSeconds, World.GetSnapshot());
        }
    }
}
