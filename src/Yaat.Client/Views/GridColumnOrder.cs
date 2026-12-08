namespace Yaat.Client.Views;

/// <summary>
/// Reconciles a saved or imported Aircraft List column order with the grid's own columns, so a column added since the
/// order was saved lands beside its neighbour rather than at the end. The grid's restore and the column chooser's
/// import staging both order by it.
/// </summary>
internal static class GridColumnOrder
{
    /// <summary>
    /// The column order to use: the saved keys the grid still has, in their saved order and each once, with each grid
    /// column the saved order lacks inserted right after the column that precedes it in the grid's own order, or first
    /// when none does.
    /// </summary>
    public static List<string> Merge(IReadOnlyList<string> saved, IReadOnlyList<string> columns)
    {
        var known = new HashSet<string>(columns);
        List<string> order = [.. saved.Where(known.Contains).Distinct()];
        for (int i = 0; i < columns.Count; i++)
        {
            if (!order.Contains(columns[i]))
            {
                int after = (i == 0) ? -1 : order.IndexOf(columns[i - 1]);
                order.Insert(after + 1, columns[i]);
            }
        }

        return order;
    }
}
