using System.Collections.ObjectModel;
using System.Windows.Input;
using DocSet.Application.Grid;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Views;

namespace DocSet.Desktop.ViewModels;

/// <summary>Чип активного фильтра таблицы с индивидуальным сбросом.</summary>
public sealed record ActiveFilterChip(string Key, string Label, string Value, ICommand RemoveCommand)
{
    public string DisplayText => $"{Label}: {Value}";
}

/// <summary>Контракт немодальной панели поиска и замены поверх таблицы для переиспользуемого UI-контрола.</summary>
public interface IInlineFindHost
{
    bool IsFindBarOpen { get; set; }

    bool IsReplaceExpanded { get; set; }

    void NavigateFind(int direction);

    bool ExecuteReplace(bool all);
}

public abstract partial class GridViewModel<TRow> : IInlineFindHost
{
    private bool _isFindBarOpen;
    private bool _isReplaceExpanded;
    private string _findText = string.Empty;
    private string _replaceText = string.Empty;
    private bool _findMatchCase;
    private bool _findWholeCell;
    private int _findScopeIndex;
    private string _findStatusText = "Совпадений: 0";
    private int _findMatchCount;
    private IReadOnlyList<GridCell> _findHits = [];
    private int _findCurrentIndex = -1;
    private IReadOnlyList<TRow> _findSnapshotRows = [];
    private IReadOnlyList<string> _findSnapshotColumnKeys = [];
    private HashSet<(object RowId, string ColumnKey)> _pinnedFindCells = [];
    private string? _pinnedFindColumnKey;
    private bool _navigatingFind;

    public IReadOnlyList<string> FindScopeOptions { get; } =
    [
        "Видимая таблица",
        "Текущий столбец",
        "Выделенные ячейки",
    ];

    public ObservableCollection<ActiveFilterChip> ActiveFilters { get; } = [];

    public bool HasActiveFilters => ActiveFilters.Count > 0;

    /// <summary>Переопределить на false для экранов, которые ещё не показывают встроенную немодальную панель поиска.</summary>
    protected virtual bool UsesInlineFindBar => true;

    public bool IsFindBarOpen
    {
        get => _isFindBarOpen;
        set
        {
            if (SetField(ref _isFindBarOpen, value) && !value)
            {
                _findHits = [];
                _findCurrentIndex = -1;
                _pinnedFindCells.Clear();
                _pinnedFindColumnKey = null;
                FindMatchCount = 0;
                FindStatusText = "Совпадений: 0";
            }
        }
    }

    public bool IsReplaceExpanded
    {
        get => _isReplaceExpanded;
        set => SetField(ref _isReplaceExpanded, value);
    }

    public string FindText
    {
        get => _findText;
        set
        {
            if (SetField(ref _findText, value ?? string.Empty) && IsFindBarOpen)
                RefreshFindMatches(refreshSnapshot: false);
        }
    }

    public string ReplaceText
    {
        get => _replaceText;
        set => SetField(ref _replaceText, value ?? string.Empty);
    }

    public bool FindMatchCase
    {
        get => _findMatchCase;
        set
        {
            if (SetField(ref _findMatchCase, value) && IsFindBarOpen)
                RefreshFindMatches(refreshSnapshot: false);
        }
    }

    public bool FindWholeCell
    {
        get => _findWholeCell;
        set
        {
            if (SetField(ref _findWholeCell, value) && IsFindBarOpen)
                RefreshFindMatches(refreshSnapshot: false);
        }
    }

    public int FindScopeIndex
    {
        get => _findScopeIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, FindScopeOptions.Count - 1);
            if (SetField(ref _findScopeIndex, clamped) && IsFindBarOpen)
                RefreshFindMatches(refreshSnapshot: true, captureScope: true);
        }
    }

    public int FindMatchCount
    {
        get => _findMatchCount;
        private set
        {
            if (SetField(ref _findMatchCount, value))
            {
                FindPreviousCommand.RaiseCanExecuteChanged();
                FindNextCommand.RaiseCanExecuteChanged();
                PreviewReplaceCurrentCommand.RaiseCanExecuteChanged();
                PreviewReplaceAllCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string FindStatusText
    {
        get => _findStatusText;
        private set => SetField(ref _findStatusText, value);
    }

    public RelayCommand OpenFindCommand { get; private set; } = null!;
    public RelayCommand OpenReplaceCommand { get; private set; } = null!;
    public RelayCommand CloseFindBarCommand { get; private set; } = null!;
    public RelayCommand FindPreviousCommand { get; private set; } = null!;
    public RelayCommand FindNextCommand { get; private set; } = null!;
    public RelayCommand PreviewReplaceCurrentCommand { get; private set; } = null!;
    public RelayCommand PreviewReplaceAllCommand { get; private set; } = null!;

    /// <summary>Запрошен показ/фокус немодальной панели поиска и замены (аргумент: раскрыть замену).</summary>
    public event EventHandler<bool>? FindBarRequested;

    /// <summary>Подтверждение предпросмотра замены (заголовок, сообщение → применить да/нет).</summary>
    public Func<string, string, bool>? ConfirmReplace { get; set; }

    /// <summary>Сообщение об отклонении замены (заголовок, сообщение).</summary>
    public Action<string, string>? NotifyReplaceRejected { get; set; }

    protected void InitializeFindFeatures()
    {
        OpenFindCommand = new RelayCommand(() => Find(replace: false));
        OpenReplaceCommand = new RelayCommand(() => Find(replace: true));
        CloseFindBarCommand = new RelayCommand(() => IsFindBarOpen = false);
        FindPreviousCommand = new RelayCommand(() => NavigateFind(-1), () => FindMatchCount > 0);
        FindNextCommand = new RelayCommand(() => NavigateFind(1), () => FindMatchCount > 0);
        PreviewReplaceCurrentCommand = new RelayCommand(() => ExecuteReplace(all: false), () => FindMatchCount > 0);
        PreviewReplaceAllCommand = new RelayCommand(() => ExecuteReplace(all: true), () => FindMatchCount > 0);
    }

    /// <summary>Стабильный идентификатор строки для удержания области массовой замены при сортировке и фильтрации.</summary>
    protected virtual object GetRowIdentity(TRow row) => row;

    /// <summary>Хук синхронизации производных быстрых фильтров перед перестроением чипов.</summary>
    protected virtual void OnBeforeRefreshActiveFilters() { }

    /// <summary>Дополнительные чипы активных фильтров (например, быстрые фильтры реестра документов).</summary>
    protected virtual void AppendExtraFilterChips(List<ActiveFilterChip> chips) { }

    public void RefreshActiveFilters()
    {
        OnBeforeRefreshActiveFilters();

        var chips = new List<ActiveFilterChip>();
        if (QuickSearch.Trim().Length > 0)
        {
            string query = QuickSearch.Trim();
            chips.Add(new ActiveFilterChip(
                "QuickSearch",
                "Поиск",
                query,
                new RelayCommand(() =>
                {
                    QuickSearch = string.Empty;
                    ApplyFilterNow();
                })));
        }

        AppendExtraFilterChips(chips);

        foreach (var column in Columns.All)
        {
            var filter = Filters.ByColumn[column.Key];
            var values = Filters.ValuesByColumn[column.Key];
            if (!filter.IsActive && !values.IsActive) continue;

            string summary = FormatFilterSummary(filter, values);
            string key = column.Key;
            chips.Add(new ActiveFilterChip(
                key,
                column.Header,
                summary,
                new RelayCommand(() => ClearColumnFilter(key))));
        }

        ActiveFilters.Clear();
        foreach (var chip in chips) ActiveFilters.Add(chip);
        OnPropertyChanged(nameof(HasActiveFilters));
    }

    protected void ClearColumnFilter(string columnKey)
    {
        Filters.ByColumn[columnKey].Clear();
        Filters.ValuesByColumn[columnKey].Clear();
        OnBeforeRefreshActiveFilters();
        ApplyFilterNow();
    }

    private static string FormatFilterSummary(ColumnFilter filter, ValueFilter values)
    {
        var parts = new List<string>();
        switch (filter)
        {
            case TextFilter { IsActive: true } tf:
                parts.Add(tf.Exact ? $"«{tf.Text}»" : $"содержит «{tf.Text}»");
                break;
            case NumberFilter { IsActive: true } nf:
                parts.Add(FormatRange(nf.MinText, nf.MaxText));
                break;
            case DateFilter { IsActive: true } df:
                parts.Add(FormatRange(df.FromText, df.ToText));
                break;
            case ChoiceFilter { IsActive: true } cf:
                var chosen = cf.Items.Where(i => i.IsChecked).Select(i => i.Display).ToArray();
                parts.Add(chosen.Length <= 2 ? string.Join(", ", chosen) : $"{chosen.Length} знач.");
                break;
            case BoolFilter { IsActive: true } bf:
                parts.Add(BoolFilter.Modes[bf.ModeIndex]);
                break;
        }

        if (values.IsActive)
        {
            int checkedCount = values.Items.Count(i => i.IsChecked);
            parts.Add($"значений: {checkedCount}");
        }

        return string.Join("; ", parts.Where(p => p.Length > 0));

        static string FormatRange(string from, string to)
        {
            if (from.Length > 0 && to.Length > 0) return from == to ? from : $"{from}–{to}";
            return from.Length > 0 ? $"от {from}" : $"до {to}";
        }
    }

    public virtual void Find(bool replace)
    {
        if (!UsesInlineFindBar)
        {
            ShowLegacyFindWindow(replace);
            return;
        }

        IsFindBarOpen = true;
        if (replace) IsReplaceExpanded = true;
        RefreshFindMatches(refreshSnapshot: true, captureScope: true);
        FindBarRequested?.Invoke(this, IsReplaceExpanded);
    }

    public void RefreshFindMatches(bool refreshSnapshot = true, bool captureScope = false, bool keepCurrentIndex = false)
    {
        (object RowId, string ColumnKey)? previousCurrent = null;
        if (keepCurrentIndex && _findCurrentIndex >= 0 && _findCurrentIndex < _findHits.Count)
        {
            var prevCell = _findHits[_findCurrentIndex];
            if (prevCell.Row >= 0 && prevCell.Row < _findSnapshotRows.Count &&
                prevCell.Column >= 0 && prevCell.Column < _findSnapshotColumnKeys.Count)
            {
                previousCurrent = (GetRowIdentity(_findSnapshotRows[prevCell.Row]), _findSnapshotColumnKeys[prevCell.Column]);
            }
        }

        if (refreshSnapshot || _findSnapshotColumnKeys.Count == 0)
            CaptureFindContext(captureScope);

        if (_findSnapshotRows.Count == 0 || _findSnapshotColumnKeys.Count == 0)
        {
            _findHits = [];
            _findCurrentIndex = -1;
            FindMatchCount = 0;
            FindStatusText = "Совпадений: 0";
            return;
        }

        var query = new GridSearchQuery(FindText, FindMatchCase, FindWholeCell);
        HashSet<int> columnIndexes;
        if (FindScopeIndex == 1)
        {
            // H.3.2 fix (§6 H.3.3): when "Текущий столбец" is selected and no column is pinned (or it was hidden),
            // never fall back to searching the entire table.
            int colIdx = _pinnedFindColumnKey is null ? -1 : IndexOfColumn(_findSnapshotColumnKeys, _pinnedFindColumnKey);
            columnIndexes = colIdx >= 0 ? [colIdx] : [];
        }
        else
        {
            columnIndexes = Enumerable.Range(0, _findSnapshotColumnKeys.Count).ToHashSet();
        }

        HashSet<GridCell>? selectionFilter = null;
        if (FindScopeIndex == 2)
        {
            selectionFilter = ProjectPinnedSelection(_findSnapshotRows, _findSnapshotColumnKeys, _pinnedFindCells);
        }

        _findHits = GridSearch.Find(
            _findSnapshotRows,
            _findSnapshotColumnKeys,
            query,
            columnIndexes,
            selectionFilter);

        if (!keepCurrentIndex)
        {
            _findCurrentIndex = -1;
        }
        else if (previousCurrent is { } prev)
        {
            _findCurrentIndex = FindHitIndex(prev.RowId, prev.ColumnKey);
        }
        else if (_findCurrentIndex >= _findHits.Count)
        {
            _findCurrentIndex = -1;
        }

        FindMatchCount = _findHits.Count;
        FindStatusText = _findCurrentIndex >= 0 && _findHits.Count > 0
            ? $"Совпадение {_findCurrentIndex + 1:N0} из {_findHits.Count:N0}"
            : $"Совпадений: {_findHits.Count:N0}";
    }

    public void NavigateFind(int direction)
    {
        if (!IsFindBarOpen) return;
        RefreshFindMatches(refreshSnapshot: true, captureScope: false, keepCurrentIndex: true);
        if (_findHits.Count == 0) return;

        _findCurrentIndex = _findCurrentIndex < 0
            ? (direction > 0 ? 0 : _findHits.Count - 1)
            : (_findCurrentIndex + direction + _findHits.Count) % _findHits.Count;

        var cell = _findHits[_findCurrentIndex];
        if (cell.Row >= 0 && cell.Row < _findSnapshotRows.Count &&
            cell.Column >= 0 && cell.Column < _findSnapshotColumnKeys.Count)
        {
            var row = _findSnapshotRows[cell.Row];
            string key = _findSnapshotColumnKeys[cell.Column];
            _navigatingFind = true;
            try
            {
                SelectRow(row, key);
            }
            finally
            {
                _navigatingFind = false;
            }
        }

        FindStatusText = $"Совпадение {_findCurrentIndex + 1:N0} из {_findHits.Count:N0}";
    }

    public bool ExecuteReplace(bool all)
    {
        if (!IsFindBarOpen) return false;
        // Перепроецируем закреплённую область (без перезаписи _pinnedFindCells/_pinnedFindColumnKey) на случай
        // сортировки, фильтрации, перестановки или скрытия колонок между открытием поиска и запуском замены.
        RefreshFindMatches(refreshSnapshot: true, captureScope: false, keepCurrentIndex: true);
        if (_findHits.Count == 0) return false;

        if (!all && _findCurrentIndex < 0)
            NavigateFind(1);

        if (!all && (_findCurrentIndex < 0 || _findCurrentIndex >= _findHits.Count))
            return false;

        var targets = all ? _findHits : [_findHits[_findCurrentIndex]];
        var query = new GridSearchQuery(FindText, FindMatchCase, FindWholeCell);
        var assignments = targets.Select(cell =>
        {
            var row = _findSnapshotRows[cell.Row];
            string key = _findSnapshotColumnKeys[cell.Column];
            string value = row.GetCellText(key);
            return (Row: row, Key: key, Text: query.Replace(value, ReplaceText));
        }).ToArray();

        var plan = Editor.PlanCells(assignments, "Замена");
        var summary = plan.Summary;
        var samples = assignments.Zip(targets).Take(8).Select(pair =>
        {
            string header = Columns.Get(pair.First.Key).Header;
            return $"Строка {pair.Second.Row + 1}, {header}: «{Shorten(pair.First.Row.GetCellText(pair.First.Key))}» → «{Shorten(pair.First.Text)}»";
        }).ToArray();

        string totals = $"Строк: {summary.ChangedRows:N0}. Ячеек: {summary.ChangedCells:N0}.\n" +
            $"Корректных: {summary.Valid:N0}. Ошибок: {summary.Invalid:N0}. Пропусков: {summary.Skipped:N0}. " +
            $"Защищённых: {summary.Protected:N0}. Конфликтов: {summary.Conflicts:N0}.\n\n";
        string message = totals + string.Join("\n", summary.Messages.Concat(samples).Take(14));

        if (!summary.CanApply)
        {
            StatusMessage = $"Замена отклонена: ошибок {summary.Invalid:N0}, защищённых {summary.Protected:N0}, конфликтов {summary.Conflicts:N0}";
            StatusDetails = message;
            if (!SuppressDialogs) NotifyReplaceRejected?.Invoke("Замена отклонена", message);
            return false;
        }

        if (summary.ChangedCells == 0) return false;

        if (!SuppressDialogs && ConfirmReplace is { } confirm && !confirm("Применить замену?", message))
            return false;

        if (!plan.Apply())
        {
            StatusMessage = "Данные изменились. Постройте предпросмотр заново.";
            if (!SuppressDialogs) NotifyReplaceRejected?.Invoke("Замена отклонена", "Данные изменились. Постройте предпросмотр заново.");
            return false;
        }

        StatusMessage = $"Замена: {summary.ChangedRows:N0} строк, {summary.ChangedCells:N0} ячеек";
        RefreshCounts();
        RefreshFindMatches(refreshSnapshot: true, captureScope: false);
        FindStatusText = $"Изменено ячеек: {summary.ChangedCells:N0}. {FindStatusText}";
        return true;
    }

    protected void RefreshOpenFindBarIfIdle()
    {
        if (IsFindBarOpen && !_navigatingFind)
            RefreshFindMatches(refreshSnapshot: true, captureScope: false, keepCurrentIndex: true);
    }

    private void CaptureFindContext(bool captureScope)
    {
        if (_surface is not null)
        {
            var snapshot = Snapshot();
            _findSnapshotRows = Rows(snapshot.ViewRows);
            _findSnapshotColumnKeys = snapshot.ColumnKeys;
            if (captureScope)
            {
                _pinnedFindCells = [];
                foreach (var cell in snapshot.Cells)
                {
                    if (cell.Row >= 0 && cell.Row < _findSnapshotRows.Count &&
                        cell.Column >= 0 && cell.Column < _findSnapshotColumnKeys.Count)
                    {
                        _pinnedFindCells.Add((GetRowIdentity(_findSnapshotRows[cell.Row]), _findSnapshotColumnKeys[cell.Column]));
                    }
                }
                _pinnedFindColumnKey = snapshot.CurrentColumnKey;
            }
            return;
        }

        _findSnapshotRows = RowsView.OfType<TRow>().ToArray();
        _findSnapshotColumnKeys = Columns.All.Select(c => c.Key).ToArray();
        if (captureScope)
        {
            _pinnedFindCells = [];
            _pinnedFindColumnKey = null;
        }
    }

    private int FindHitIndex(object rowId, string columnKey)
    {
        for (int i = 0; i < _findHits.Count; i++)
        {
            var cell = _findHits[i];
            if (cell.Row >= 0 && cell.Row < _findSnapshotRows.Count &&
                cell.Column >= 0 && cell.Column < _findSnapshotColumnKeys.Count &&
                Equals(GetRowIdentity(_findSnapshotRows[cell.Row]), rowId) &&
                string.Equals(_findSnapshotColumnKeys[cell.Column], columnKey, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }

    private static int IndexOfColumn(IReadOnlyList<string> keys, string key)
    {
        for (int i = 0; i < keys.Count; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private HashSet<GridCell> ProjectPinnedSelection(
        IReadOnlyList<TRow> viewRows,
        IReadOnlyList<string> columnKeys,
        HashSet<(object RowId, string ColumnKey)> pinned)
    {
        var result = new HashSet<GridCell>();
        if (pinned.Count == 0) return result;

        var colMap = new Dictionary<string, int>(columnKeys.Count, StringComparer.Ordinal);
        for (int c = 0; c < columnKeys.Count; c++) colMap[columnKeys[c]] = c;

        var rowMap = new Dictionary<object, int>(viewRows.Count);
        for (int r = 0; r < viewRows.Count; r++) rowMap[GetRowIdentity(viewRows[r])] = r;

        foreach (var (rowId, colKey) in pinned)
        {
            if (rowMap.TryGetValue(rowId, out int r) && colMap.TryGetValue(colKey, out int c))
                result.Add(new GridCell(r, c));
        }

        return result;
    }

    private void ShowLegacyFindWindow(bool replace)
    {
        if (_surface is null || SuppressDialogs) return;
        var snapshot = Snapshot();
        var rows = Rows(snapshot.ViewRows);
        var columns = snapshot.ColumnKeys.Select(key => Columns.Get(key).Header).ToArray();
        int currentColumn = Array.IndexOf(snapshot.ColumnKeys.ToArray(), snapshot.CurrentColumnKey);
        var selected = snapshot.Cells.ToHashSet();

        GridFindWindow.Show(System.Windows.Application.Current.MainWindow, replace, columns, currentColumn, selected.Count > 0,
            (query, indexes, selectionOnly) =>
                GridSearch.Find(rows, snapshot.ColumnKeys, query, indexes, selectionOnly ? selected : null),
            cell => _surface?.FocusCell(rows[cell.Row], snapshot.ColumnKeys[cell.Column]),
            (query, replacement, hits) =>
            {
                var assignments = hits.Select(cell =>
                {
                    var row = rows[cell.Row];
                    string key = snapshot.ColumnKeys[cell.Column];
                    string value = row.GetCellText(key);
                    return (Row: row, Key: key, Text: query.Replace(value, replacement));
                }).ToArray();
                var plan = Editor.PlanCells(assignments, "Замена");
                var samples = assignments.Zip(hits).Take(8).Select(pair =>
                    $"Строка {pair.Second.Row + 1}, {columns[pair.Second.Column]}: «{Shorten(pair.First.Row.GetCellText(pair.First.Key))}» → «{Shorten(pair.First.Text)}»")
                    .ToArray();
                return new GridFindWindow.Preview(plan.Summary, samples, () =>
                {
                    if (!plan.Apply()) return false;
                    StatusMessage = $"Замена: {plan.Summary.ChangedRows:N0} строк, {plan.Summary.ChangedCells:N0} ячеек";
                    RefreshCounts();
                    return true;
                });
            });
    }

    private static string Shorten(string value)
    {
        string line = value.ReplaceLineEndings(" ");
        return line.Length <= 78 ? line : line[..78] + "…";
    }
}
