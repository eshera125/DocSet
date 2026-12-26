using DocSet.Application.Common;

namespace DocSet.Application.Grid;

/// <summary>Итог вставки из буфера для строки состояния.</summary>
public sealed record PasteResult(
    int SourceRows,
    int SourceColumns,
    int CellsWritten,
    int CellsChanged,
    int RowsAdded,
    int Rejected,
    int Invalid,
    int TruncatedColumns,
    int TruncatedRows,
    bool IsFill,
    IReadOnlyList<string> Messages)
{
    public GridBulkSummary? Validation { get; init; }

    public static PasteResult Nothing(string message) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, false, [message]);
}

/// <summary>
/// Операции таблицы, не зависящие от WPF: вставка, копирование, очистка, заполнение вниз,
/// массовая смена статуса, добавление/дублирование/удаление строк и отмена/повтор всего этого.
/// Координаты ячеек — в терминах текущего представления (строка вида, видимая колонка),
/// преобразование из выделения DataGrid делает UI.
/// </summary>
public partial class GridEditor<TRow> : IGridEditSink
    where TRow : class, IGridRow
{
    private bool _applying;

    public GridEditor(GridColumnSet columns, Func<TRow> newRow, int undoCapacity = 200)
    {
        Columns = columns;
        NewRow = newRow;
        _localHistory = new UndoRedoStack(undoCapacity);
        _localHistory.Changed += OnHistoryChanged;
    }

    public GridColumnSet Columns { get; }

    public BulkObservableCollection<TRow> Rows { get; } = new();

    private readonly UndoRedoStack _localHistory;
    private UndoRedoStack? _sessionHistory;

    public UndoRedoStack History => _sessionHistory ?? _localHistory;

    protected bool HasSessionHistory => _sessionHistory is not null;

    public event EventHandler? HistoryChanged;

    public void UseSessionHistory(UndoRedoStack? history)
    {
        if (ReferenceEquals(history, _sessionHistory)) return;
        if (_sessionHistory is not null) _sessionHistory.Changed -= OnHistoryChanged;
        _localHistory.Clear();
        _sessionHistory = history;
        if (_sessionHistory is not null) _sessionHistory.Changed += OnHistoryChanged;
        OnHistoryChanged(this, EventArgs.Empty);
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => HistoryChanged?.Invoke(this, e);

    /// <summary>Как создать новую строку (объект, контекст), например при вставке ниже последней строки.</summary>
    public Func<TRow> NewRow { get; set; }

    /// <summary>Заменить все строки (новый набор тестовых данных). История очищается.</summary>
    public void Load(IReadOnlyList<TRow> rows)
    {
        foreach (var row in Rows)
        {
            row.EditSink = null;
        }

        foreach (var row in rows)
        {
            row.EditSink = this;
        }

        Rows.ReplaceAll(rows);
        if (!HasSessionHistory) History.Clear();
    }

    void IGridEditSink.OnCellEdited(IGridRow row, string columnKey, string oldText, string newText)
        => ((IGridEditSink)this).OnCellEdited(row, columnKey, new GridCellState(oldText, oldText), new GridCellState(newText, newText));

    void IGridEditSink.OnCellEdited(IGridRow row, string columnKey, GridCellState before, GridCellState after)
    {
        if (_applying)
        {
            return;
        }

        CellChange[] changes = [new((TRow)row, columnKey, before, after)];
        var action = new CellChangesAction(this, $"Правка «{Columns.Get(columnKey).Header}»", changes);
        History.Push(HasSessionHistory && ValidateBulk is not null && CanPasteColumn(columnKey) &&
                     BulkProtection((TRow)row, columnKey) is null
            ? new DelegateAction(action.Description,
                () => ReplayBulk(action, changes, [], false),
                () => ReplayBulk(action, changes, [], true))
            : action);
    }

    public bool Undo() => History.Undo();

    public bool Redo() => History.Redo();

    protected virtual Action<Action<BulkObservableCollection<TRow>>> CaptureRowMutation() => edit => edit(Rows);

    public PasteResult Paste(string? clipboardText, IReadOnlyList<TRow> viewRows, IReadOnlyList<string> columnKeys, IReadOnlyList<GridCell> selection, bool allowAddRows = true)
    {
        if (HasSessionHistory) return PasteChecked(clipboardText, viewRows, columnKeys, selection, allowAddRows);
        if (string.IsNullOrEmpty(clipboardText))
        {
            return PasteResult.Nothing("Буфер обмена пуст или не содержит текста");
        }

        if (selection.Count == 0)
        {
            return PasteResult.Nothing("Не выбрана ячейка для вставки");
        }

        var data = TsvParser.Parse(clipboardText);
        var plan = PastePlanner.Plan(
            data,
            selection,
            viewRows.Count,
            columnKeys.Count,
            c => CanPasteColumn(columnKeys[c]), allowAddRows);

        if (plan.Assignments.Count == 0 && plan.RowsToAdd == 0)
        {
            return PasteResult.Nothing("Нет доступных ячеек для вставки в выбранной области");
        }

        var newRows = new List<TRow>(plan.RowsToAdd);
        for (int i = 0; i < plan.RowsToAdd; i++)
        {
            newRows.Add(NewRow());
        }

        var changes = new List<CellChange>();
        var messages = new List<string>();
        int written = 0;
        int rejected = plan.SkippedReadOnlyCells;
        int invalid = 0;
        if (rejected > 0) AddMessage(messages, $"Пропущено защищённых ячеек: {rejected}");

        _applying = true;
        try
        {
            foreach (var a in plan.Assignments)
            {
                bool isNew = a.Row >= viewRows.Count;
                var row = isNew ? newRows[a.Row - viewRows.Count] : viewRows[a.Row];
                string key = columnKeys[a.Column];
                try
                {
                    var before = row.CaptureCell(key);
                    if (!row.TrySetCellText(key, a.Text, out var rejection))
                    {
                        rejected++;
                        AddMessage(messages, $"Строка {a.Row + 1}, «{Columns.Get(key).Header}», ввод «{a.Text}»: {rejection}");
                        continue;
                    }

                    written++;
                    if (row.GetCellError(key) is { } error)
                    {
                        invalid++;
                        AddMessage(messages, $"Строка {a.Row + 1}, «{Columns.Get(key).Header}»: {error}");
                    }

                    var after = row.CaptureCell(key);
                    if (!isNew && before != after)
                    {
                        changes.Add(new(row, key, before, after));
                    }
                }
                catch (Exception ex)
                {
                    // Одна «плохая» ячейка не должна прерывать вставку остальных.
                    rejected++;
                    AddMessage(messages, $"Строка {a.Row + 1}, «{key}»: {ex.Message}");
                }
            }

            if (newRows.Count > 0)
            {
                foreach (var row in newRows)
                {
                    row.EditSink = this;
                }

                int start = Rows.Count;
                Rows.AddRange(newRows);
                var inserted = newRows.Select((r, i) => (Index: start + i, Row: r)).ToArray();
                var parts = new List<IUndoableAction> { new RowsInsertedAction(this, "Новые строки при вставке", inserted) };
                if (changes.Count > 0)
                {
                    parts.Add(new CellChangesAction(this, "Вставка", changes));
                }

                History.Push(new CompositeAction($"Вставка {plan.SourceRows}×{plan.SourceColumns}", parts));
            }
            else if (changes.Count > 0)
            {
                History.Push(new CellChangesAction(this, $"Вставка {plan.SourceRows}×{plan.SourceColumns}", changes));
            }
        }
        finally
        {
            _applying = false;
        }

        return new PasteResult(
            plan.SourceRows,
            plan.SourceColumns,
            written,
            changes.Count,
            newRows.Count,
            rejected,
            invalid,
            plan.TruncatedColumns,
            plan.TruncatedRows,
            plan.IsFill,
            messages);
    }

    public bool CanPasteColumn(string key) => Columns.Get(key) is { IsEditable: true, AllowPaste: true };

    public IEnumerable<string> ValidateInputs(IEnumerable<TRow>? rows = null)
    {
        int index = 0;
        foreach (var row in rows ?? Rows)
        {
            index++;
            if (!row.HasErrors) continue;
            foreach (var column in Columns.All.Where(c => c.IsEditable))
                if (row.GetInputError(column.Key) is { } error)
                    yield return $"Строка {index}, «{column.Header}»: {error}";
        }
    }

    /// <summary>
    /// TSV по ограничивающему прямоугольнику выделения. Невыделенные ячейки внутри прямоугольника — пустые
    /// (Excel несмежное выделение копировать вовсе не даёт; мы сохраняем прямоугольную структуру).
    /// </summary>
    public string Copy(IReadOnlyList<TRow> viewRows, IReadOnlyList<string> columnKeys, IReadOnlyList<GridCell> selection, out int rowCount, out int columnCount)
    {
        rowCount = 0;
        columnCount = 0;
        if (selection.Count == 0)
        {
            return string.Empty;
        }

        int minR = int.MaxValue, maxR = int.MinValue, minC = int.MaxValue, maxC = int.MinValue;
        foreach (var cell in selection)
        {
            minR = Math.Min(minR, cell.Row);
            maxR = Math.Max(maxR, cell.Row);
            minC = Math.Min(minC, cell.Column);
            maxC = Math.Max(maxC, cell.Column);
        }

        rowCount = maxR - minR + 1;
        columnCount = maxC - minC + 1;
        bool full = (long)rowCount * columnCount == selection.Count;
        HashSet<GridCell>? selected = full ? null : new HashSet<GridCell>(selection);

        var table = new List<IReadOnlyList<string?>>(rowCount);
        for (int r = minR; r <= maxR; r++)
        {
            var line = new string?[columnCount];
            var row = viewRows[r];
            for (int c = minC; c <= maxC; c++)
            {
                if (selected is null || selected.Contains(new GridCell(r, c)))
                {
                    line[c - minC] = row.GetClipboardText(columnKeys[c]);
                }
            }

            table.Add(line);
        }

        return TsvWriter.Write(table);
    }

    /// <summary>Очистить выделенные ячейки (Delete). Флажок — «нет», остальные — пусто.</summary>
    public int ClearCells(IReadOnlyList<TRow> viewRows, IReadOnlyList<string> columnKeys, IReadOnlyList<GridCell> selection)
    {
        LastSelectionEdit = null;
        if (HasSessionHistory) return EditSelectedCells(viewRows, columnKeys, selection, "Очистка", _ => "");
        return ApplyToCells(viewRows, columnKeys, selection, "Очистка", (_, _) => string.Empty);
    }

    /// <summary>Ctrl+D: в каждой колонке выделения значение верхней ячейки копируется вниз; одна строка — из строки выше.</summary>
    public int FillDown(IReadOnlyList<TRow> viewRows, IReadOnlyList<string> columnKeys, IReadOnlyList<GridCell> selection)
    {
        LastSelectionEdit = null;
        var sources = new Dictionary<int, string>();
        foreach (var group in selection.Where(c => c.Row >= 0 && c.Row < viewRows.Count && c.Column >= 0 && c.Column < columnKeys.Count).GroupBy(c => c.Column))
        {
            int top = group.Min(c => c.Row);
            int bottom = group.Max(c => c.Row);
            int sourceRow = top == bottom ? top - 1 : top;
            if (sourceRow < 0)
            {
                continue;
            }

            sources[group.Key] = viewRows[sourceRow].GetClipboardText(columnKeys[group.Key]);
        }

        var targets = selection.Where(c => c.Row >= 0 && c.Row < viewRows.Count && sources.ContainsKey(c.Column)).ToArray();

        return HasSessionHistory
            ? EditSelectedCells(viewRows, columnKeys, targets, "Заполнить вниз", cell => sources[cell.Column])
            : ApplyToCells(viewRows, columnKeys, targets, "Заполнить вниз", (_, cell) => sources[cell.Column]);
    }

    public GridBulkSummary? LastSelectionEdit { get; protected set; }

    private int EditSelectedCells(IReadOnlyList<TRow> viewRows, IReadOnlyList<string> keys, IReadOnlyList<GridCell> cells,
        string description, Func<GridCell, string> text)
    {
        var validCells = cells.Where(cell => cell.Row >= 0 && cell.Row < viewRows.Count &&
                                             cell.Column >= 0 && cell.Column < keys.Count &&
                                             CanPasteColumn(keys[cell.Column])).ToArray();
        if (validCells.Length == 0) return 0;
        var plan = PlanCells(validCells.Select(cell => (viewRows[cell.Row], keys[cell.Column], text(cell))), description);
        bool applied = plan.Apply();
        LastSelectionEdit = plan.Summary;
        return applied ? plan.Summary.ChangedCells : 0;
    }

    /// <summary>Пробел на флажках: если все отмечены — снять, иначе отметить все.</summary>
    public int ToggleFlags(IReadOnlyList<TRow> viewRows, IReadOnlyList<string> columnKeys, IReadOnlyList<GridCell> selection)
    {
        LastSelectionEdit = null;
        var flags = selection.Where(c => c.Row >= 0 && c.Row < viewRows.Count &&
                                         c.Column >= 0 && c.Column < columnKeys.Count &&
                                         Columns.Get(columnKeys[c.Column]).Kind == CellKind.Bool).ToArray();
        if (flags.Length == 0)
        {
            return 0;
        }

        bool allOn = flags.All(c => viewRows[c.Row].GetFlag(columnKeys[c.Column]));
        bool nextValue = !allOn;
        string description = allOn ? "Снять отметку" : "Отметить";
        string text = CellValueParsers.FormatBool(nextValue);
        if (HasSessionHistory)
        {
            var flagAssignments = flags.Select(c => (Row: viewRows[c.Row], Key: columnKeys[c.Column], Value: nextValue)).ToArray();
            var plan = PlanCustomFlags(flagAssignments, description) ??
                       PlanCells(flagAssignments.Select(a => (a.Row, a.Key, text)), description, [], 0, allowFlags: true);
            bool applied = plan.Apply();
            LastSelectionEdit = plan.Summary;
            return applied ? plan.Summary.ChangedCells : 0;
        }

        return ApplyToCells(viewRows, columnKeys, flags, description, (_, _) => text);
    }

    /// <summary>Одно значение колонки-списка для всех строк (массовая операция; одно действие отмены).</summary>
    public int SetChoice(IReadOnlyCollection<TRow> rows, string columnKey, string value)
    {
        LastSelectionEdit = null;
        var column = Columns.Get(columnKey);
        if (!CellValueParsers.TryParseChoice(value, column.Choices ?? [], out var normalized, out var error))
        {
            throw new ArgumentException(error, nameof(value));
        }

        if (HasSessionHistory)
        {
            var plan = PlanCells(rows.Select(row => (row, columnKey, normalized)), $"{column.Header} «{normalized}»");
            bool applied = plan.Apply();
            LastSelectionEdit = plan.Summary;
            return applied ? plan.Summary.ChangedCells : 0;
        }

        var changes = new List<CellChange>();
        Apply(() =>
        {
            foreach (var row in rows)
            {
                var before = row.CaptureCell(columnKey);
                if (!string.Equals(before.Text, normalized, StringComparison.Ordinal) && row.TrySetCellText(columnKey, normalized, out _))
                {
                    changes.Add(new CellChange(row, columnKey, before, row.CaptureCell(columnKey)));
                }
            }

            return true;
        });

        if (changes.Count > 0)
        {
            History.Push(new CellChangesAction(this, $"{column.Header} «{normalized}» для {changes.Count} строк", changes));
        }

        return changes.Count;
    }

    /// <summary>Добавить пустую строку в позицию исходной коллекции (по умолчанию — в конец).</summary>
    public TRow AddRow(int? sourceIndex = null, IUndoableAction? related = null)
    {
        int index = Math.Clamp(sourceIndex ?? Rows.Count, 0, Rows.Count);
        var row = NewRow();
        InitializeAddedRow(row);
        row.EditSink = this;
        (int Index, TRow Row)[] entries = [(index, row)];
        Apply(() =>
        {
            Rows.InsertAt(entries);
            return true;
        });
        var inserted = new RowsInsertedAction(this, "Добавление строки", entries);
        try
        {
            related?.Redo();
        }
        catch
        {
            Apply(() =>
            {
                inserted.Undo();
                return true;
            });
            row.EditSink = null;
            throw;
        }
        History.Push(related is null ? inserted : new CompositeAction(related.Description, [inserted, related]));
        return row;
    }

    /// <summary>Подготовить строку, добавленную командой «Добавить строку» (например, следующий номер).</summary>
    protected virtual void InitializeAddedRow(TRow row)
    {
    }

    /// <summary>Дублировать строки: копии вставляются после последней из исходных, в исходном порядке.</summary>
    public IReadOnlyList<TRow> DuplicateRows(IReadOnlyCollection<TRow> rows)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var index = IndexMap();
        var ordered = rows.Where(index.ContainsKey).OrderBy(r => index[r]).ToArray();
        if (ordered.Length == 0)
        {
            return [];
        }

        int insertAt = index[ordered[^1]] + 1;
        var clones = ordered.Select(r =>
        {
            var c = (TRow)r.CloneRow();
            c.EditSink = this;
            return c;
        }).ToArray();
        var entries = clones.Select((c, i) => (Index: insertAt + i, Row: c)).ToArray();
        Apply(() =>
        {
            Rows.InsertAt(entries);
            return true;
        });
        History.Push(new RowsInsertedAction(this, $"Дублирование {clones.Length} строк", entries));
        return clones;
    }

    public Func<IReadOnlyCollection<TRow>, IUndoableAction>? DeleteRelations { get; set; }

    protected virtual int? DeleteRowsCustom(IReadOnlyCollection<TRow> rows) => null;

    public int DeleteRows(IReadOnlyCollection<TRow> rows)
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        if (DeleteRowsCustom(rows) is { } customDeleted)
        {
            return customDeleted;
        }

        var index = IndexMap();
        var entries = rows.Where(index.ContainsKey)
            .Select(r => (Index: index[r], Row: r))
            .OrderBy(e => e.Index)
            .ToArray();
        if (entries.Length == 0)
        {
            return 0;
        }

        var removed = new RowsInsertedAction(this, $"Удаление {entries.Length} строк", entries);
        IUndoableAction action = new DelegateAction(removed.Description, removed.Redo, removed.Undo);
        if (DeleteRelations?.Invoke(entries.Select(e => e.Row).ToArray()) is { } relations)
            action = new CompositeAction(action.Description, [relations, action]);
        action.Redo();
        History.Push(action);
        return entries.Length;
    }

    private int ApplyToCells(
        IReadOnlyList<TRow> viewRows,
        IReadOnlyList<string> columnKeys,
        IReadOnlyList<GridCell> cells,
        string description,
        Func<TRow, GridCell, string> valueFor)
    {
        var changes = new List<CellChange>();
        Apply(() =>
        {
            foreach (var cell in cells)
            {
                if (cell.Row < 0 || cell.Row >= viewRows.Count || cell.Column < 0 || cell.Column >= columnKeys.Count)
                {
                    continue;
                }

                string key = columnKeys[cell.Column];
                if (!Columns.Get(key).IsEditable)
                {
                    continue;
                }

                var row = viewRows[cell.Row];
                var before = row.CaptureCell(key);
                if (row.TrySetCellText(key, valueFor(row, cell), out _))
                {
                    var after = row.CaptureCell(key);
                    if (before != after)
                    {
                        changes.Add(new CellChange(row, key, before, after));
                    }
                }
            }

            return true;
        });

        if (changes.Count > 0)
        {
            History.Push(new CellChangesAction(this, $"{description}: {changes.Count} ячеек", changes));
        }

        return changes.Count;
    }

    private Dictionary<TRow, int> IndexMap()
    {
        var map = new Dictionary<TRow, int>(Rows.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < Rows.Count; i++)
        {
            map[Rows[i]] = i;
        }

        return map;
    }

    private bool Apply(Func<bool> action)
    {
        bool previous = _applying;
        _applying = true;
        try
        {
            return action();
        }
        finally
        {
            _applying = previous;
        }
    }

    private static void AddMessage(List<string> messages, string message)
    {
        if (messages.Count < 50)
        {
            messages.Add(message);
        }
    }

    private readonly record struct CellChange(TRow Row, string ColumnKey, GridCellState Before, GridCellState After);

    private sealed class CellChangesAction(GridEditor<TRow> editor, string description, IReadOnlyList<CellChange> changes) : IUndoableAction
    {
        public string Description { get; } = description;

        public void Undo() => Restore(forward: false);

        public void Redo() => Restore(forward: true);

        private void Restore(bool forward) => editor.Apply(() =>
        {
            CellReplay.Run(() =>
            {
                foreach (var change in forward ? changes : changes.Reverse())
                {
                    var row = change.Row;
                    string key = change.ColumnKey;
                    var before = row.CaptureCell(key);
                    bool dirty = row.IsDirty;
                    CellReplay.OnRollback(() =>
                    {
                        if (row.CaptureCell(key) != before)
                            row.RestoreCell(key, before);
                        row.IsDirty = dirty;
                    });
                    row.RestoreCell(key, forward ? change.After : change.Before);
                }
                CellReplay.CoverPart();
            });
            return true;
        });
    }

    private sealed class RowsInsertedAction : IUndoableAction
    {
        private readonly Action<Action<BulkObservableCollection<TRow>>> _mutate;
        private readonly IReadOnlyList<(int Index, TRow Row)> _entries;

        public RowsInsertedAction(GridEditor<TRow> editor, string description, IReadOnlyList<(int Index, TRow Row)> entries)
        {
            _mutate = editor.CaptureRowMutation();
            _entries = entries;
            Description = description;
        }

        public string Description { get; }

        public void Undo() => _mutate(rows => rows.RemoveItems(_entries.Select(e => e.Row).ToArray()));

        public void Redo() => _mutate(rows => rows.InsertAt(_entries));
    }

}
