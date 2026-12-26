namespace DocSet.Application.Grid;

public sealed record GridSearchQuery(string Text, bool MatchCase = false, bool WholeValue = false)
{
    private StringComparison Comparison => MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public bool Matches(string value) => Text.Length > 0 &&
        (WholeValue ? string.Equals(value, Text, Comparison) : value.Contains(Text, Comparison));

    public string Replace(string value, string replacement) =>
        !Matches(value) ? value : WholeValue ? replacement : value.Replace(Text, replacement, Comparison);
}

public static class GridSearch
{
    public static IReadOnlyList<GridCell> Find<TRow>(IReadOnlyList<TRow> rows, IReadOnlyList<string> keys,
        GridSearchQuery query, IReadOnlySet<int> columns, IReadOnlySet<GridCell>? selection = null)
        where TRow : IGridRow
    {
        if (query.Text.Length == 0) return [];
        var hits = new List<GridCell>();
        var orderedColumns = columns.Order().ToArray();
        for (int row = 0; row < rows.Count; row++)
            foreach (int column in orderedColumns)
            {
                var cell = new GridCell(row, column);
                if ((selection is null || selection.Contains(cell)) && query.Matches(rows[row].GetCellText(keys[column])))
                    hits.Add(cell);
            }
        return hits;
    }
}
