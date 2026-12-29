namespace Yaat.Sim.Soak;

/// <summary>How serious a soak finding is: HardFailure fails a run, Progress is a suspected pathology, Advisory never fails a run.</summary>
public enum SoakTier
{
    HardFailure,
    Progress,
    Advisory,
}
