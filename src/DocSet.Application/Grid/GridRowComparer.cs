using System.Collections;
using System.Globalization;

namespace DocSet.Application.Grid;

public readonly record struct ColumnSort(string ColumnKey, bool Descending);

/// <summary>
/// Типизированное сравнение строк для сортировки представления (ListCollectionView.CustomSort):
/// текст — по правилам русской культуры без учёта регистра, числа и даты — по значению,
/// списки — в порядке списка. Пустые значения всегда в конце. При равенстве — порядок создания.
/// </summary>
public class GridRowComparer : IComparer, IComparer<IGridRow>
{
    private static readonly CompareInfo Ru = CultureInfo.GetCultureInfo("ru-RU").CompareInfo;

    private readonly Comparison<IGridRow>[] _parts;

    public GridRowComparer(GridColumnSet columns, IReadOnlyList<ColumnSort> keys)
    {
        Keys = keys.ToArray();
        _parts = Keys.Select(k => Build(columns, k)).ToArray();
    }

    public IReadOnlyList<ColumnSort> Keys { get; }

    public int Compare(IGridRow? x, IGridRow? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return 1;
        }

        if (y is null)
        {
            return -1;
        }

        foreach (var part in _parts)
        {
            int c = part(x, y);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Id.CompareTo(y.Id);
    }

    int IComparer.Compare(object? x, object? y) => Compare(x as IGridRow, y as IGridRow);

    private static Comparison<IGridRow> Build(GridColumnSet columns, ColumnSort key)
    {
        // Проверяем ключ сразу, чтобы ошибка была при настройке сортировки, а не на первом сравнении.
        var column = columns.Get(key.ColumnKey);
        int sign = key.Descending ? -1 : 1;
        string k = column.Key;
        return column.Kind switch
        {
            CellKind.Bool => (a, b) => sign * a.GetFlag(k).CompareTo(b.GetFlag(k)),
            CellKind.Integer or CellKind.Number => (a, b) => CompareNullable(a.GetNumber(k), b.GetNumber(k), sign),
            CellKind.Date => (a, b) => CompareNullable(a.GetDate(k), b.GetDate(k), sign),
            CellKind.Choice when column.Choices is { } choices => ChoiceComparison(k, choices, sign),
            _ => (a, b) => CompareText(a.GetCellText(k), b.GetCellText(k), sign),
        };
    }

    private static Comparison<IGridRow> ChoiceComparison(string key, IReadOnlyList<string> order, int sign)
    {
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < order.Count; i++)
        {
            rank[order[i]] = i;
        }

        return (a, b) =>
        {
            string va = a.GetCellText(key);
            string vb = b.GetCellText(key);
            bool ea = va.Length == 0;
            bool eb = vb.Length == 0;
            if (ea || eb)
            {
                return ea == eb ? 0 : (ea ? 1 : -1);
            }

            int ra = rank.TryGetValue(va, out int x) ? x : int.MaxValue;
            int rb = rank.TryGetValue(vb, out int y) ? y : int.MaxValue;
            return sign * ra.CompareTo(rb);
        };
    }

    private static int CompareNullable<T>(T? a, T? b, int sign)
        where T : struct, IComparable<T>
    {
        if (a is null)
        {
            return b is null ? 0 : 1;
        }

        if (b is null)
        {
            return -1;
        }

        return sign * a.Value.CompareTo(b.Value);
    }

    private static int CompareText(string a, string b, int sign)
    {
        bool ea = a.Length == 0;
        bool eb = b.Length == 0;
        if (ea || eb)
        {
            return ea == eb ? 0 : (ea ? 1 : -1);
        }

        return sign * Ru.Compare(a, b, CompareOptions.IgnoreCase);
    }
}
