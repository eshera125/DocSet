namespace DocSet.Application.Grid;

/// <summary>Ячейка в координатах представления: строка в текущем (отсортированном/отфильтрованном) виде и видимая колонка.</summary>
public readonly record struct GridCell(int Row, int Column);

/// <summary>Присвоение текста ячейке. Row ≥ числа строк в представлении означает новую строку.</summary>
public readonly record struct CellAssignment(int Row, int Column, string Text);

public sealed class PastePlan
{
    public static PastePlan Empty { get; } = new() { Assignments = [] };

    public required IReadOnlyList<CellAssignment> Assignments { get; init; }

    /// <summary>Сколько строк нужно добавить в конец, чтобы вместить вставку.</summary>
    public int RowsToAdd { get; init; }

    /// <summary>Сколько колонок буфера не поместилось справа и отброшено.</summary>
    public int TruncatedColumns { get; init; }

    /// <summary>Сколько строк буфера отброшено (когда добавление строк запрещено).</summary>
    public int TruncatedRows { get; init; }

    public int SkippedReadOnlyCells { get; init; }

    /// <summary>Одна ячейка буфера размножена на всё выделение.</summary>
    public bool IsFill { get; init; }

    public int SourceRows { get; init; }

    public int SourceColumns { get; init; }
}

/// <summary>
/// Раскладка вставки из буфера. Правила (повторяют привычное поведение Excel в упрощённом виде):
/// 1) якорь — левая верхняя ячейка выделения;
/// 2) одна ячейка в буфере и несколько выделенных ячеек — значение пишется в каждую выделенную;
/// 3) иначе прямоугольник буфера пишется от якоря вправо-вниз. При нескольких ячейках запись ограничена выделением.
///    При одной ячейке не поместившиеся снизу строки становятся новыми строками, если это разрешено;
/// 4) колонки только для чтения пропускаются.
/// Размножение блока на кратное выделение (как в Excel) не поддерживается.
/// </summary>
public static class PastePlanner
{
    public static PastePlan Plan(
        IReadOnlyList<string[]> data,
        IReadOnlyList<GridCell> selection,
        int rowCount,
        int columnCount,
        Func<int, bool> isColumnEditable,
        bool allowAddRows = true)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(isColumnEditable);

        int width = TsvParser.Width(data);
        if (data.Count == 0 || width == 0 || selection.Count == 0 || columnCount <= 0)
        {
            return PastePlan.Empty;
        }

        if (data.Count == 1 && width == 1 && selection.Count > 1)
        {
            string text = data[0].Length > 0 ? data[0][0] : string.Empty;
            var fill = new List<CellAssignment>(selection.Count);
            int skippedFill = 0;
            foreach (var cell in selection)
            {
                if (cell.Row < 0 || cell.Row >= rowCount || cell.Column < 0 || cell.Column >= columnCount)
                {
                    continue;
                }

                if (!isColumnEditable(cell.Column))
                {
                    skippedFill++;
                    continue;
                }

                fill.Add(new CellAssignment(cell.Row, cell.Column, text));
            }

            return new PastePlan
            {
                Assignments = fill,
                SkippedReadOnlyCells = skippedFill,
                IsFill = true,
                SourceRows = 1,
                SourceColumns = 1,
            };
        }

        var anchors = selection.Where(c => c.Row >= 0 && c.Row <= rowCount && c.Column >= 0 && c.Column < columnCount).ToHashSet();
        if (anchors.Count == 0)
        {
            return PastePlan.Empty;
        }
        int anchorRow = anchors.Min(c => c.Row);
        int anchorColumn = anchors.Min(c => c.Column);
        bool bounded = anchors.Count > 1;

        int usedColumns = Math.Min(width, columnCount - anchorColumn);
        int lastRow = anchorRow + data.Count - 1;
        int maxRow = bounded ? Math.Min(lastRow, Math.Min(rowCount - 1, anchors.Max(c => c.Row))) :
            allowAddRows ? lastRow : Math.Min(lastRow, rowCount - 1);
        int truncatedRows = lastRow - maxRow;

        var assignments = new List<CellAssignment>(data.Count * usedColumns);
        int skipped = 0;
        for (int r = 0; r < data.Count; r++)
        {
            int targetRow = anchorRow + r;
            if (targetRow > maxRow)
            {
                break;
            }

            var source = data[r];
            for (int c = 0; c < usedColumns; c++)
            {
                if (c >= source.Length)
                {
                    break;
                }

                int targetColumn = anchorColumn + c;
                if (bounded && !anchors.Contains(new GridCell(targetRow, targetColumn))) continue;
                if (!isColumnEditable(targetColumn))
                {
                    skipped++;
                    continue;
                }

                assignments.Add(new CellAssignment(targetRow, targetColumn, source[c]));
            }
        }

        return new PastePlan
        {
            Assignments = assignments,
            RowsToAdd = assignments.Count == 0 ? 0 : Math.Max(0, assignments[^1].Row - rowCount + 1),
            TruncatedColumns = width - usedColumns,
            TruncatedRows = truncatedRows,
            SkippedReadOnlyCells = skipped,
            SourceRows = data.Count,
            SourceColumns = width,
        };
    }
}
