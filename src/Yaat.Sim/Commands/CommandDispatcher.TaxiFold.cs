using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

/// <summary>Folds the runway crossings chained behind a TAXI into that TAXI.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// A <c>CROSS</c> of runways chained directly behind a <c>TAXI</c> (<c>TAXI B W 30; CROSS 28R</c>) is the inline
    /// <c>TAXI B W 30 CROSS 28R</c>: its runways join <see cref="TaxiCommand.CrossRunways"/> and its block goes, so the crossing is
    /// cleared as the route is built and the aircraft never stops at the bar. Each further such CROSS behind it folds too; the
    /// first block that does not fold ends the run. A CROSS stays as typed when it has a condition, a sibling, its own HS or EXP,
    /// or names a taxiway, and when its TAXI has an HS or a CROSS beside it or names the same runway as its destination. Reads the
    /// parsed commands only, never the layout or a route, so recorded text and a restored block fold alike.
    /// </summary>
    public static CompoundCommand FoldCrossingsIntoTaxi(CompoundCommand compound) => FoldCrossings(compound).Folded;

    /// <summary>
    /// <paramref name="ctx"/> with the crossings <see cref="FoldCrossingsIntoTaxi"/> takes out of <paramref name="typed"/> carried
    /// for the takeoff or line-up clearance behind them, as the CROSS blocks would have carried them.
    /// </summary>
    private static DispatchContext WithFoldedCrossings(DispatchContext ctx, CompoundCommand typed)
    {
        List<string> carried = FoldCrossings(typed).Carried;
        return carried.Count == 0 ? ctx : ctx with { CrossingsClearedInTransmission = [.. ctx.CrossingsClearedInTransmission ?? [], .. carried] };
    }

    /// <summary>
    /// <paramref name="compound"/> folded, and the folded runways a later takeoff or line-up clearance carries: none when such a
    /// clearance already stands at or before the TAXI, since it was given before the crossing.
    /// </summary>
    private static (CompoundCommand Folded, List<string> Carried) FoldCrossings(CompoundCommand compound)
    {
        List<ParsedBlock> blocks = [];
        List<string> carried = [];
        bool clearanceGiven = false;
        TaxiCommand? taxi = null;
        foreach (ParsedBlock block in compound.Blocks)
        {
            if ((taxi is not null) && (FoldableCrossing(block, taxi) is { } cross))
            {
                TaxiCommand crossing = taxi with { CrossRunways = [.. taxi.CrossRunways ?? [], .. cross.RunwayIds] };
                blocks[^1] = blocks[^1] with { Commands = [.. blocks[^1].Commands.Select(c => ReferenceEquals(c, taxi) ? crossing : c)] };
                taxi = crossing;
                carried.AddRange(clearanceGiven ? [] : cross.RunwayIds);
                continue;
            }

            blocks.Add(block);
            taxi = TaxiTakingCrossings(block);
            clearanceGiven |= block.Commands.Exists(IsTakeoffOrLineUp);
        }

        return (blocks.Count == compound.Blocks.Count ? compound : compound with { Blocks = blocks }, carried);
    }

    /// <summary>The one TAXI of <paramref name="block"/> when a CROSS chained behind it folds in: no HS of its own, no CROSS beside it.</summary>
    private static TaxiCommand? TaxiTakingCrossings(ParsedBlock block)
    {
        List<TaxiCommand> taxis = [.. block.Commands.OfType<TaxiCommand>()];
        return (taxis is [{ HoldShorts.Count: 0 } taxi]) && !block.Commands.Exists(c => c is CrossRunwayCommand) ? taxi : null;
    }

    /// <summary>
    /// The CROSS that is all of <paramref name="block"/> when it folds into <paramref name="taxi"/>: unconditioned, runways only, no
    /// HS or EXP, and none of them the runway the TAXI goes to.
    /// </summary>
    private static CrossRunwayCommand? FoldableCrossing(ParsedBlock block, TaxiCommand taxi) =>
        (block is { Condition: null, Commands: [CrossRunwayCommand { Expedite: false } cross] })
        && CarriesIntoClearance(cross)
        && !NamesDestination(cross, taxi)
            ? cross
            : null;

    private static bool NamesDestination(CrossRunwayCommand cross, TaxiCommand taxi) =>
        (taxi.DestinationRunway is { } destination)
        && cross.RunwayIds.Any(runway => RunwayIdentifier.Parse(destination).Overlaps(RunwayIdentifier.Parse(runway)));
}
