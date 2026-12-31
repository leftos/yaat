namespace Yaat.Sim.Data.Airport;

public sealed partial class HoldShortPoint
{
    /// <summary>
    /// A copy a dry run may change without the live route seeing it. Taken member for member, so a member added later comes along:
    /// one left out makes the dry run stop at a bar the aircraft passes. Every member is a value or an immutable string.
    /// </summary>
    internal HoldShortPoint Copy() => (HoldShortPoint)MemberwiseClone();
}
