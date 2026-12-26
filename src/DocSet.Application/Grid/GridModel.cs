namespace DocSet.Application.Grid;

/// <summary>Получатель пользовательских правок ячеек (для истории отмены).</summary>
public interface IGridEditSink
{
    void OnCellEdited(IGridRow row, string columnKey, string oldText, string newText);
    void OnCellEdited(IGridRow row, string columnKey, GridCellState before, GridCellState after) =>
        OnCellEdited(row, columnKey, before.Text, after.Text);
}

public readonly record struct GridCellState(string Text, string Committed, object? Value = null, bool HasRawInput = false)
{
    internal string? InputError { get; init; }
}

/// <summary>
/// Строка Excel-подобной таблицы DocSet (акты, схемы…): значения ячеек как текст для показа, копирования и вставки,
/// типизированные значения для сортировки и фильтров, ошибки проверки, признак несохранённых изменений.
/// </summary>
public interface IGridRow
{
    /// <summary>Порядковый номер экземпляра (стабильный порядок при равенстве ключей сортировки).</summary>
    long Id { get; }

    bool IsDirty { get; set; }

    bool HasErrors { get; }

    IGridEditSink? EditSink { get; set; }

    string GetCellText(string columnKey);

    string GetClipboardText(string columnKey) => GetCellText(columnKey);

    string? GetCellError(string columnKey);

    string GetCommittedCellText(string columnKey) => GetCellText(columnKey);

    string? GetInputError(string columnKey) => null;

    GridCellState CaptureCell(string columnKey) => new(GetCellText(columnKey), GetCommittedCellText(columnKey));

    void RestoreCell(string columnKey, GridCellState state) => CellReplay.Run(() =>
    {
        var before = CaptureCell(columnKey);
        bool dirty = IsDirty;
        var sink = EditSink;
        CellReplay.OnRollback(() =>
        {
            EditSink = null;
            try { if (CaptureCell(columnKey) != before) Apply(before); }
            finally { IsDirty = dirty; EditSink = sink; }
        });

        EditSink = null;
        try { Apply(state); }
        finally { EditSink = sink; }

        void Apply(GridCellState target)
        {
            if (GetCommittedCellText(columnKey) != target.Committed && !TrySetCellText(columnKey, target.Committed, out var committedRejection))
                throw new InvalidOperationException(committedRejection ?? "Не удалось восстановить значение ячейки.");
            if ((target.HasRawInput || GetCellText(columnKey) != target.Text) && !TrySetCellText(columnKey, target.Text, out var textRejection))
                throw new InvalidOperationException(textRejection ?? "Не удалось восстановить текст ячейки.");
            if (CaptureCell(columnKey) != target)
                throw new InvalidOperationException("Фактическое состояние ячейки после применения не совпадает с ожидаемым.");
        }
    });

    bool TrySetCellText(string columnKey, string? text, out string? rejection);

    /// <summary>Число для колонок <see cref="CellKind.Integer"/> и <see cref="CellKind.Number"/>.</summary>
    decimal? GetNumber(string columnKey);

    /// <summary>Дата для колонок <see cref="CellKind.Date"/>.</summary>
    DateTime? GetDate(string columnKey);

    /// <summary>Значение колонки-флажка <see cref="CellKind.Bool"/>.</summary>
    bool GetFlag(string columnKey);

    /// <summary>Копия строки с новой идентичностью (дублирование).</summary>
    IGridRow CloneRow();

    /// <summary>
    /// Почему ячейка этой строки не редактируется (например, общий документ в контексте объекта), или null — можно.
    /// Колонка «только чтение» целиком задаётся <see cref="GridColumn.IsEditable"/>.
    /// </summary>
    string? ReadOnlyReason(string columnKey) => null;
}

public enum CellKind
{
    Text,
    Integer,
    Number,
    Date,
    Bool,
    Choice,
}

/// <summary>Колонка таблицы. Ключ совпадает с SortMemberPath колонки DataGrid.</summary>
public sealed record GridColumn(string Key, string Header, CellKind Kind, bool IsEditable = true, IReadOnlyList<string>? Choices = null, bool AllowPaste = true);

/// <summary>Набор колонок одной таблицы в порядке по умолчанию.</summary>
public sealed class GridColumnSet
{
    private readonly Dictionary<string, GridColumn> _byKey;

    public GridColumnSet(IReadOnlyList<GridColumn> columns, IReadOnlyList<string>? quickSearchKeys = null)
    {
        All = columns;
        _byKey = columns.ToDictionary(c => c.Key, StringComparer.Ordinal);
        QuickSearchKeys = quickSearchKeys ?? columns.Where(c => c.Kind is not CellKind.Bool).Select(c => c.Key).ToArray();
    }

    public IReadOnlyList<GridColumn> All { get; }

    /// <summary>Колонки, по которым ищет быстрый поиск.</summary>
    public IReadOnlyList<string> QuickSearchKeys { get; }

    public GridColumn Get(string key)
        => _byKey.TryGetValue(key, out var column) ? column : throw new ArgumentException($"Неизвестная колонка: {key}", nameof(key));

    public bool TryGet(string key, out GridColumn column) => _byKey.TryGetValue(key, out column!);
}
