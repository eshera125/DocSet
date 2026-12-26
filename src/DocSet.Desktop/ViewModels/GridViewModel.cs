using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Threading;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Views;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// То, что модель представления запрашивает у таблицы: выделение в координатах вида,
/// завершение редактирования, отображение сортировки, переход к ячейке.
/// Реализуется кодом представления (это чисто UI-техническая часть).
/// </summary>
public interface IGridSurface
{
    void CommitEdit();

    GridSelectionSnapshot CaptureSelection();

    void ShowSort(IReadOnlyList<ColumnSort> keys);

    void FocusCell(IGridRow row, string columnKey);
}

public sealed record GridSelectionSnapshot(
    IReadOnlyList<IGridRow> ViewRows,
    IReadOnlyList<string> ColumnKeys,
    IReadOnlyList<GridCell> Cells,
    IReadOnlyList<IGridRow> SelectedRows,
    IGridRow? CurrentRow,
    string? CurrentColumnKey)
{
    public static GridSelectionSnapshot Empty { get; } = new([], [], [], [], null, null);
}

/// <summary>Что Excel-подобной таблице (код представления) нужно от модели представления — без типа строки.</summary>
public interface IGridViewModel
{
    ListCollectionView RowsView { get; }

    GridColumnSet Columns { get; }

    /// <summary>Сколько колонок слева закреплено (выбирает пользователь; по умолчанию — ни одной).</summary>
    int FrozenColumnCount { get; set; }

    IReadOnlyDictionary<string, ColumnHeaderModel> Headers { get; }

    IReadOnlyList<ColumnOptionViewModel> ColumnOptions { get; }

    bool SuppressDialogs { get; }

    event EventHandler<string>? UserError;

    void AttachSurface(IGridSurface surface);

    void UpdateSelectionInfo(int cells, int rows);

    void ToggleSort(string columnKey, bool addLevel);

    void OnCurrentRowChanged(object? row);

    void Copy();

    void Cut();

    void Paste();

    void PasteAt(string? columnKey, bool append);

    bool PasteFromEditor();

    void Find(bool replace);

    void Undo();

    void Redo();

    void FillDown();

    void AddRow();

    void ClearSelectedCells();

    void ToggleFlags();

    void RefreshCounts();
}

/// <summary>
/// Общая часть экранов-таблиц (акты, схемы): Excel-подобные операции из Фазы 1A поверх
/// <see cref="GridEditor{TRow}"/> — выделение, буфер обмена, отмена, сортировка, фильтры, счётчики, замер времени.
/// </summary>
public abstract partial class GridViewModel<TRow> : ObservableBase, IGridViewModel
    where TRow : class, IGridRow
{
    protected static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _filterTimer;
    private readonly List<ColumnSort> _sortKeys = [];
    private readonly string _defaultEditColumn;
    private IGridSurface? _surface;
    private bool _hasUnsavedChanges;
    private int _dirtyCount;
    private string _quickSearch = string.Empty;
    private string _statusMessage = "Готово";
    private string _statusDetails = string.Empty;
    private string _lastOperation = string.Empty;
    private string _selectionInfo = "Выделено: 0";
    private int _frozenColumnCount;
    private int _visibleCount;
    private int _errorCount;

    protected GridViewModel(GridEditor<TRow> editor, GridFilterSet filters, string defaultEditColumn, int frozenColumnCount)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _defaultEditColumn = defaultEditColumn;
        _frozenColumnCount = frozenColumnCount;
        Editor = editor;
        RowsView = new ListCollectionView(Editor.Rows);
        Filters = filters;
        Headers = Columns.All.ToDictionary(c => c.Key, c => new ColumnHeaderModel(c, Filters.ByColumn[c.Key], Filters.ValuesByColumn[c.Key], () => Filters.ValuesByColumn[c.Key].RefreshValues(Editor.Rows), descending => SetSort([new ColumnSort(c.Key, descending)])));
        ColumnOptions = Columns.All.Select(c => new ColumnOptionViewModel(c.Key, c.Header)).ToArray();

        _filterTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) => ApplyFilterNow();
        Filters.Changed += (_, _) =>
        {
            _filterTimer.Stop();
            _filterTimer.Start();
            OnPropertyChanged(nameof(ActiveFilterCount));
            RefreshActiveFilters();
            OnFiltersChanged();
        };

        UndoCommand = new RelayCommand(Undo, () => Editor.History.CanUndo);
        RedoCommand = new RelayCommand(Redo, () => Editor.History.CanRedo);
        CopyCommand = new RelayCommand(Copy);
        CutCommand = new RelayCommand(Cut);
        PasteCommand = new RelayCommand(Paste);
        ClearCellsCommand = new RelayCommand(ClearSelectedCells);
        FillDownCommand = new RelayCommand(FillDown);
        AddRowCommand = new RelayCommand(AddRow);
        DuplicateRowsCommand = new RelayCommand(DuplicateSelectedRows);
        DeleteRowsCommand = new RelayCommand(DeleteSelectedRows);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ResetSortCommand = new RelayCommand(() => SetSort([]));
        SaveCommand = new RelayCommand(() => Save(), () => CanSave);
        InitializeFindFeatures();

        Editor.HistoryChanged += (_, _) =>
        {
            if (!_deletingRows)
                DropRemovedSelection();
            UndoCommand.RaiseCanExecuteChanged();
            RedoCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(UndoToolTip));
            OnPropertyChanged(nameof(RedoToolTip));

            // Ручная правка ячейки идёт мимо команд — счётчики обновляем по изменению истории.
            RefreshCounts();
        };
    }

    public GridEditor<TRow> Editor { get; }

    public GridColumnSet Columns => Editor.Columns;

    public ListCollectionView RowsView { get; }

    public GridFilterSet Filters { get; }

    public IReadOnlyDictionary<string, ColumnHeaderModel> Headers { get; }

    public IReadOnlyList<ColumnOptionViewModel> ColumnOptions { get; }

    public IReadOnlyList<int> FrozenOptions { get; } = [0, 1, 2, 3, 4, 5];

    public RelayCommand UndoCommand { get; }

    public RelayCommand RedoCommand { get; }

    public RelayCommand CopyCommand { get; }

    public RelayCommand CutCommand { get; }

    public RelayCommand PasteCommand { get; }

    public RelayCommand ClearCellsCommand { get; }

    public RelayCommand FillDownCommand { get; }

    public RelayCommand AddRowCommand { get; }

    public RelayCommand DuplicateRowsCommand { get; }

    public RelayCommand DeleteRowsCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand ResetSortCommand { get; }

    public RelayCommand SaveCommand { get; }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        protected set
        {
            if (SetField(ref _hasUnsavedChanges, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int DirtyCount
    {
        get => _dirtyCount;
        protected set => SetField(ref _dirtyCount, value);
    }

    /// <summary>Ошибки для пользователя (окно сообщения показывает представление; в режиме замеров — только статус).</summary>
    public event EventHandler<string>? UserError;

    /// <summary>Не показывать окна сообщений (автоматические сценарии и замеры).</summary>
    public bool SuppressDialogs { get; set; }

    public PasteResult? LastPasteResult { get; private set; }

    public IReadOnlyList<ColumnSort> SortKeys => _sortKeys;

    public string QuickSearch
    {
        get => _quickSearch;
        set
        {
            if (SetField(ref _quickSearch, value ?? string.Empty))
            {
                Filters.QuickSearch = _quickSearch;
            }
        }
    }

    public int ActiveFilterCount => Filters.ActiveCount;

    public int FrozenColumnCount
    {
        get => _frozenColumnCount;
        set => SetField(ref _frozenColumnCount, Math.Clamp(value, 0, Math.Max(0, Columns.All.Count - 1)));
    }

    public int TotalCount => Editor.Rows.Count;

    public int VisibleCount
    {
        get => _visibleCount;
        private set => SetField(ref _visibleCount, value);
    }

    public int ErrorCount
    {
        get => _errorCount;
        private set => SetField(ref _errorCount, value);
    }

    public string SelectionInfo
    {
        get => _selectionInfo;
        private set => SetField(ref _selectionInfo, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        protected set => SetField(ref _statusMessage, value);
    }

    public string StatusDetails
    {
        get => _statusDetails;
        set => SetField(ref _statusDetails, value);
    }

    public string LastOperation
    {
        get => _lastOperation;
        private set => SetField(ref _lastOperation, value);
    }

    public string UndoToolTip => Editor.History.UndoDescription is { } d ? $"Отменить: {d} (Ctrl+Z)" : "Отменить (Ctrl+Z)";

    public string RedoToolTip => Editor.History.RedoDescription is { } d ? $"Повторить: {d} (Ctrl+Y)" : "Повторить (Ctrl+Y)";

    protected IGridSurface? Surface => _surface;

    protected virtual bool CanSave => HasUnsavedChanges;

    public void AttachSurface(IGridSurface surface) => _surface = surface;

    public void UpdateSelectionInfo(int cells, int rows)
        => SelectionInfo = rows > 1 ? $"Выделено: {cells:N0} яч. в {rows:N0} строках" : $"Выделено: {cells:N0} яч.";

    /// <summary>Сохранить изменения (Ctrl+S).</summary>
    public abstract bool Save();

    /// <summary>Выбрана другая строка таблицы.</summary>
    public virtual void OnCurrentRowChanged(object? row)
    {
    }

    /// <summary>
    /// Сделать строку текущей. Источник истины — модель представления: сначала выбор фиксируется здесь
    /// (редактор открывается сразу), затем таблица только показывает его (курсор и прокрутка).
    /// Не зависит от того, поднимет ли DataGrid событие смены ячейки (фокус, виртуализация, сброс представления).
    /// </summary>
    public void SelectRow(TRow? row, string? columnKey = null)
    {
        ApplySelection(row);
        if (row is not null)
        {
            _surface?.FocusCell(row, columnKey ?? _defaultEditColumn);
        }
    }

    /// <summary>
    /// Выбор, заданный моделью (в отличие от сообщений таблицы, null здесь — действительно «ничего не выбрано»).
    /// </summary>
    protected virtual void ApplySelection(TRow? row) => OnCurrentRowChanged(row);

    /// <summary>Подтвердить незавершённую правку ячейки (перед перезагрузкой строк из другого раздела).</summary>
    public void CommitPendingEdit() => _surface?.CommitEdit();

    /// <summary>Текущая строка модели (для восстановления выбора после удаления и отмены).</summary>
    protected virtual TRow? SelectedRowForEditing => null;

    public void ToggleSort(string columnKey, bool addLevel)
    {
        int i = _sortKeys.FindIndex(k => k.ColumnKey == columnKey);
        if (!addLevel)
        {
            if (_sortKeys.Count == 1 && i == 0)
            {
                if (_sortKeys[0].Descending)
                {
                    _sortKeys.Clear();
                }
                else
                {
                    _sortKeys[0] = new ColumnSort(columnKey, true);
                }
            }
            else
            {
                _sortKeys.Clear();
                _sortKeys.Add(new ColumnSort(columnKey, false));
            }
        }
        else if (i < 0)
        {
            _sortKeys.Add(new ColumnSort(columnKey, false));
        }
        else if (!_sortKeys[i].Descending)
        {
            _sortKeys[i] = new ColumnSort(columnKey, true);
        }
        else
        {
            _sortKeys.RemoveAt(i);
        }

        ApplySort();
    }

    public void SetSort(IReadOnlyList<ColumnSort> keys)
    {
        _sortKeys.Clear();
        _sortKeys.AddRange(keys);
        ApplySort();
    }

    protected virtual Func<TRow, bool>? BuildExtraRowFilter() => null;

    public void ApplyFilterNow()
    {
        _filterTimer.Stop();
        RunTimed("Фильтр", () =>
        {
            _surface?.CommitEdit();
            var predicate = Filters.BuildPredicate();
            var extra = BuildExtraRowFilter();
            if (predicate is null && extra is null)
                RowsView.Filter = null;
            else if (predicate is not null && extra is not null)
                RowsView.Filter = o => predicate((IGridRow)o) && extra((TRow)o);
            else if (predicate is not null)
                RowsView.Filter = o => predicate((IGridRow)o);
            else
                RowsView.Filter = o => extra!((TRow)o);
            return Filters.IsAnyActive || extra is not null
                ? $"Активных фильтров: {ActiveFilters.Count}"
                : "Фильтры сняты";
        });
    }

    public void RefreshActiveFiltersSoon()
    {
        if (!Filters.IsAnyActive) return;
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    public virtual void ClearFilters()
    {
        _quickSearch = string.Empty;
        OnPropertyChanged(nameof(QuickSearch));
        Filters.ClearAll();
        RefreshActiveFilters();
        OnFiltersChanged();
        ApplyFilterNow();
    }

    public void Copy() => RunTimed("Копирование", () =>
    {
        var s = Snapshot();
        if (s.Cells.Count == 0)
        {
            return "Нет выделенных ячеек";
        }

        string text = Editor.Copy(Rows(s.ViewRows), s.ColumnKeys, s.Cells, out int rows, out int columns);
        ClipboardAccess.SetText(text);
        return $"Скопировано {rows:N0}×{columns} ({text.Length:N0} символов)";
    });

    public void Cut() => RunTimed("Вырезание", () =>
    {
        var s = Snapshot();
        if (s.Cells.Count == 0)
        {
            return "Нет выделенных ячеек";
        }

        var viewRows = Rows(s.ViewRows);
        string text = Editor.Copy(viewRows, s.ColumnKeys, s.Cells, out int rows, out int columns);
        ClipboardAccess.SetText(text);
        int cleared = Editor.ClearCells(viewRows, s.ColumnKeys, s.Cells);
        return SelectionEditStatus($"Вырезано {rows:N0}×{columns}, очищено ячеек: {cleared:N0}");
    });

    protected virtual bool CanAppendPasteRows => true;

    public void Paste() => PasteAt(null, false);

    public void PasteAt(string? columnKey, bool append) => PasteCore(ClipboardAccess.GetText, columnKey, append);

    public bool PasteFromEditor()
    {
        string? text;
        try { text = ClipboardAccess.GetText(); }
        catch (System.Runtime.InteropServices.COMException) { return false; }
        if (text?.IndexOfAny(['\t', '\n', '\r']) is not >= 0) return false;
        PasteCore(() => text, null, false);
        return true;
    }

    private void PasteCore(Func<string?> readClipboard, string? columnKey, bool append) => RunTimed("Вставка", () =>
    {
        var s = Snapshot();
        string? key = columnKey ?? s.CurrentColumnKey;
        var cells = s.Cells;
        if (append || columnKey is not null || (s.ViewRows.Count == 0 && cells.Count == 0))
        {
            if (key is null || !s.ColumnKeys.Contains(key) || !Editor.CanPasteColumn(key))
                key = columnKey is not null ? null : s.ColumnKeys.FirstOrDefault(k => k == _defaultEditColumn && Editor.CanPasteColumn(k))
                    ?? s.ColumnKeys.FirstOrDefault(Editor.CanPasteColumn);
            cells = key is null ? [] : [new GridCell(append ? s.ViewRows.Count : 0, Array.IndexOf(s.ColumnKeys.ToArray(), key))];
        }

        var result = Editor.PasteChecked(readClipboard(), Rows(s.ViewRows), s.ColumnKeys, cells, CanAppendPasteRows);
        LastPasteResult = result;
        StatusDetails = string.Join(Environment.NewLine, result.Messages.Take(15));
        if (result.RowsAdded > 0 && key is not null)
        {
            var focus = append || s.CurrentRow is null ? Editor.Rows[Editor.Rows.Count - result.RowsAdded] : s.CurrentRow;
            if (RowsView.Contains(focus)) _surface?.FocusCell(focus, key);
        }

        return Describe(result);
    });

    public void ClearSelectedCells() => RunTimed("Очистка", () =>
    {
        var s = Snapshot();
        int n = Editor.ClearCells(Rows(s.ViewRows), s.ColumnKeys, s.Cells);
        return SelectionEditStatus($"Очищено ячеек: {n:N0}");
    });

    public void FillDown() => RunTimed("Заполнить вниз", () =>
    {
        var s = Snapshot();
        int n = Editor.FillDown(Rows(s.ViewRows), s.ColumnKeys, s.Cells);
        return SelectionEditStatus($"Заполнено ячеек: {n:N0}");
    });

    private string SelectionEditStatus(string success)
    {
        if (Editor.LastSelectionEdit is not { CanApply: false } summary) return success;
        StatusDetails = string.Join(Environment.NewLine, summary.Messages);
        return $"Операция отклонена: ошибок {summary.Invalid:N0}, защищённых ячеек {summary.Protected:N0}, конфликтов {summary.Conflicts:N0}";
    }

    public void ToggleFlags() => RunTimed("Флажки", () =>
    {
        var s = Snapshot();
        int n = Editor.ToggleFlags(Rows(s.ViewRows), s.ColumnKeys, s.Cells);
        return SelectionEditStatus($"Изменено флажков: {n:N0}");
    });

    public void AddRow() => RunTimed("Добавление строки", () =>
    {
        var s = Snapshot();
        int? index = null;
        if (s.CurrentRow is TRow current)
        {
            int i = Editor.Rows.IndexOf(current);
            index = i >= 0 ? i + 1 : null;
        }

        var row = Editor.AddRow(index);
        SelectRow(row);
        return "Добавлена строка";
    });

    public virtual void DuplicateSelectedRows() => RunTimed("Дублирование", () =>
    {
        var s = Snapshot();
        var clones = Editor.DuplicateRows(Rows(s.SelectedRows));
        if (clones.Count > 0)
        {
            SelectRow(clones[0], s.CurrentColumnKey ?? _defaultEditColumn);
        }

        return $"Продублировано строк: {clones.Count:N0}";
    });

    private bool _deletingRows;

    public void DeleteSelectedRows() => RunTimed("Удаление строк", () =>
    {
        var s = Snapshot();
        var rows = Rows(s.SelectedRows);
        if (rows.Count > 0 && !ConfirmDelete(rows))
        {
            return "Удаление отменено";
        }

        // После удаления текущей строки выбор переходит на строку, вставшую на её место (иначе — на последнюю).
        int firstIndex = rows.Count == 0 ? -1 : rows.Select(r => IndexInView(s.ViewRows, r)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        var priorEditing = SelectedRowForEditing;
        int n;
        _deletingRows = true;
        try
        {
            n = Editor.DeleteRows(rows);
            if (n > 0) OnRowsDeleted();
        }
        finally
        {
            _deletingRows = false;
        }
        if (n > 0 && priorEditing is { } current && !Editor.Rows.Contains(current))
        {
            var remaining = s.ViewRows.OfType<TRow>().Where(r => Editor.Rows.Contains(r)).ToList();
            SelectRow(remaining.Count == 0 ? null : remaining[Math.Clamp(firstIndex, 0, remaining.Count - 1)]);
        }

        return $"Удалено строк: {n:N0}";
    });

    public void Undo() => RunTimed("Отмена", () =>
    {
        _surface?.CommitEdit();
        string? description = Editor.History.UndoDescription;
        bool done = Editor.Undo();
        DropRemovedSelection();
        if (done) OnHistoryReplayed();
        return done ? $"Отменено: {description}" : "Нечего отменять";
    });

    public void Redo() => RunTimed("Повтор", () =>
    {
        _surface?.CommitEdit();
        string? description = Editor.History.RedoDescription;
        bool done = Editor.Redo();
        DropRemovedSelection();
        if (done) OnHistoryReplayed();
        return done ? $"Повторено: {description}" : "Нечего повторять";
    });

    protected virtual void OnHistoryReplayed() { }

    /// <summary>Пересчитать счётчики строки состояния.</summary>
    public void RefreshCounts()
    {
        OnPropertyChanged(nameof(TotalCount));
        VisibleCount = RowsView.Count;
        int errors = 0;
        int dirty = 0;
        foreach (var row in Editor.Rows)
        {
            if (row.HasErrors)
            {
                errors++;
            }

            if (row.IsDirty)
            {
                dirty++;
            }
        }

        ErrorCount = errors;
        UpdateUnsaved(dirty);
        RefreshOpenFindBarIfIdle();
        OnCountsRefreshed();
    }

    protected virtual void OnCountsRefreshed() { }

    protected virtual void OnFiltersChanged() { }

    /// <summary>Обновить <see cref="HasUnsavedChanges"/> и <see cref="DirtyCount"/> (dirtyRows — изменённые строки таблицы).</summary>
    protected abstract void UpdateUnsaved(int dirtyRows);

    /// <summary>Подтвердить удаление строк (например, связанных с другими данными). По умолчанию — без вопросов.</summary>
    protected virtual bool ConfirmDelete(IReadOnlyList<TRow> rows) => true;

    protected virtual void OnRowsDeleted() { }

    protected void RaiseUserError(string message) => UserError?.Invoke(this, message);

    /// <summary>
    /// Выполнить операцию и показать её время: «логика» — синхронная часть, «до простоя» — до момента,
    /// когда диспетчер WPF обработал разметку и отрисовку (приоритет ApplicationIdle).
    /// </summary>
    protected void RunTimed(string name, Func<string?> action)
    {
        var sw = Stopwatch.StartNew();
        string? message;
        try
        {
            message = action();
        }
        catch (Exception ex)
        {
            StatusMessage = $"{name}: ошибка — {ex.Message}";
            StatusDetails = ex.ToString();
            return;
        }

        double logicMs = sw.Elapsed.TotalMilliseconds;
        if (message is not null)
        {
            StatusMessage = message;
        }

        RefreshCounts();
        _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            LastOperation = string.Create(Ru, $"{name}: {sw.Elapsed.TotalMilliseconds:0} мс (логика {logicMs:0} мс)");
        });
    }

    protected GridSelectionSnapshot Snapshot()
    {
        if (_surface is null)
        {
            return GridSelectionSnapshot.Empty;
        }

        _surface.CommitEdit();
        return _surface.CaptureSelection();
    }

    /// <summary>Строки снимка выделения в типе строк этой таблицы (без копирования списка).</summary>
    protected static IReadOnlyList<TRow> Rows(IReadOnlyList<IGridRow> rows) => rows as IReadOnlyList<TRow> ?? new CastList(rows);

    void IGridViewModel.OnCurrentRowChanged(object? row) => OnCurrentRowChanged(row);

    /// <summary>Текущая строка удалена (отмена добавления, повтор удаления) — редактор закрывается, а не показывает удалённое.</summary>
    private void DropRemovedSelection()
    {
        if (SelectedRowForEditing is { } current && !Editor.Rows.Contains(current))
        {
            ApplySelection(null);
        }
    }

    private static int IndexInView(IReadOnlyList<IGridRow> view, TRow row)
    {
        for (int i = 0; i < view.Count; i++)
        {
            if (ReferenceEquals(view[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    private void ApplySort()
    {
        string description = _sortKeys.Count == 0
            ? "Сортировка снята"
            : "Сортировка: " + string.Join(", ", _sortKeys.Select(k => $"{Columns.Get(k.ColumnKey).Header} {(k.Descending ? "↓" : "↑")}"));
        RunTimed("Сортировка", () =>
        {
            _surface?.CommitEdit();
            RowsView.CustomSort = _sortKeys.Count > 0 ? new GridRowComparer(Columns, _sortKeys.ToArray()) : null;
            foreach (var header in Headers.Values)
            {
                int index = _sortKeys.FindIndex(k => k.ColumnKey == header.Key);
                header.SortBadge = _sortKeys.Count > 1 && index >= 0 ? (index + 1).ToString(CultureInfo.InvariantCulture) : string.Empty;
            }

            _surface?.ShowSort(_sortKeys.ToArray());
            return description;
        });
    }

    private static string Describe(PasteResult r)
    {
        if (r.Validation is { CanApply: false } summary)
            return $"Вставка отклонена. Корректных: {summary.Valid:N0}. Ошибок: {summary.Invalid:N0}. " +
                $"Пропусков: {summary.Skipped:N0}. Защищённых: {summary.Protected:N0}. Конфликтов: {summary.Conflicts:N0}.";
        if (r.SourceRows == 0)
        {
            return r.Messages.FirstOrDefault() ?? "Нечего вставлять";
        }

        var parts = new List<string>
        {
            r.IsFill ? $"Заполнено ячеек: {r.CellsWritten:N0}" : $"Вставлено {r.SourceRows:N0}×{r.SourceColumns}: записано ячеек {r.CellsWritten:N0}",
        };
        if (r.RowsAdded > 0)
        {
            parts.Add($"добавлено строк {r.RowsAdded:N0}");
        }

        if (r.Invalid > 0)
        {
            parts.Add($"с ошибкой {r.Invalid:N0} (подсвечены)");
        }

        if (r.Rejected > 0)
        {
            parts.Add($"не принято {r.Rejected:N0}");
        }

        if (r.TruncatedColumns > 0)
        {
            parts.Add($"не поместилось колонок {r.TruncatedColumns}");
        }
        if (r.TruncatedRows > 0) parts.Add($"не поместилось строк {r.TruncatedRows:N0}");

        return string.Join("; ", parts);
    }

    private sealed class CastList(IReadOnlyList<IGridRow> source) : IReadOnlyList<TRow>
    {
        public TRow this[int index] => (TRow)source[index];

        public int Count => source.Count;

        public IEnumerator<TRow> GetEnumerator()
        {
            foreach (var row in source)
            {
                yield return (TRow)row;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
