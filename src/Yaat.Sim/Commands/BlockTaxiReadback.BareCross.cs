namespace Yaat.Sim.Commands;

/// <summary>A bare CROSS as issued, and as the CROSS of the runway it cleared.</summary>
/// <param name="Issued">The command as the controller gave it.</param>
/// <param name="Named">The same command naming the runway it cleared.</param>
internal sealed record ResolvedBareCross(CrossRunwayCommand Issued, CrossRunwayCommand Named);

public partial record CommandResult
{
    /// <summary>
    /// The bare CROSS this result answers, with the runway it cleared, so a TAXI's readback in the same block can say that crossing
    /// (<see cref="BlockTaxiReadback"/>). Null for every other command.
    /// </summary>
    internal ResolvedBareCross? BareCross { get; init; }
}

/// <summary>Reads a bare CROSS beside a TAXI as the CROSS of the runway it cleared.</summary>
internal sealed partial class BlockTaxiReadback
{
    private readonly List<ResolvedBareCross> _bareCrosses = [];

    /// <summary><see cref="Observe"/>, keeping what a bare CROSS cleared.</summary>
    public void ObserveApplied(CommandResult result)
    {
        Observe(result);
        if (result.BareCross is { } bare)
        {
            _bareCrosses.Add(bare);
        }
    }

    /// <summary>
    /// <see cref="Settle"/> with each bare CROSS judged as the CROSS of the runway it cleared; what the readback covers is still the
    /// commands as issued, which their clauses are matched by.
    /// </summary>
    public List<HandlerReadback> SettleBlock(IReadOnlyList<HandlerReadback> readbacks, IReadOnlyList<ParsedCommand> block, AircraftState aircraft)
    {
        List<ParsedCommand> named = [.. block.Select(c => _bareCrosses.Find(b => ReferenceEquals(b.Issued, c))?.Named ?? c)];
        return [.. Settle(readbacks, named, aircraft).Select(CoveringAsIssued)];
    }

    private HandlerReadback CoveringAsIssued(HandlerReadback readback) =>
        (readback.Covers.Count == 0) || (_bareCrosses.Count == 0)
            ? readback
            : readback with
            {
                Covers = [.. readback.Covers.Select(c => _bareCrosses.Find(b => ReferenceEquals(b.Named, c))?.Issued ?? c)],
            };
}
