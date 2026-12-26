using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Desktop.Mvvm;

namespace DocSet.Desktop.ViewModels;

public sealed partial class ActsViewModel
{
    public const string AllStatuses = "Все статусы";

    private int _markedCount;
    private string _statusFilter = AllStatuses;
    private bool _syncingFilterShortcuts;

    public IReadOnlyList<string> StatusFilterOptions { get; } = [AllStatuses, .. ActRow.Statuses];

    public bool HasCurrentRow => CurrentRow is not null;

    /// <summary>Количество актов, отмеченных флажком (☑) для пакетных операций — отдельно от выделения ячеек и строк.</summary>
    public int MarkedCount
    {
        get => _markedCount;
        private set
        {
            if (SetField(ref _markedCount, value))
            {
                OnPropertyChanged(nameof(HasMarkedActs));
                ClearMarkedCommand.RaiseCanExecuteChanged();
                DuplicateMarkedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasMarkedActs => _markedCount > 0;

    public string StatusFilter
    {
        get => _statusFilter;
        set
        {
            string normalized = string.IsNullOrEmpty(value) ? AllStatuses : value;
            if (!SetField(ref _statusFilter, normalized)) return;
            if (_syncingFilterShortcuts) return;

            if (Filters.ByColumn[ColumnKeys.Status] is ChoiceFilter choice)
            {
                if (normalized == AllStatuses) choice.Clear();
                else choice.Only(normalized);
                ApplyFilterNow();
            }
        }
    }

    public RelayCommand ClearMarkedCommand { get; private set; } = null!;
    public RelayCommand DuplicateMarkedCommand { get; private set; } = null!;
    public RelayCommand SetCurrentStatusCommand { get; private set; } = null!;

    private void InitializeWorkspaceFeatures()
    {
        ClearMarkedCommand = new RelayCommand(ClearMarkedActs, () => HasMarkedActs);
        DuplicateMarkedCommand = new RelayCommand(DuplicateMarkedRows, () => HasMarkedActs);
        SetCurrentStatusCommand = new RelayCommand(
            p => SetCurrentActStatus(p as string),
            p => CurrentRow is not null && p is string s && !string.Equals(CurrentRow.Status, s, StringComparison.Ordinal));
    }

    protected override object GetRowIdentity(ActRow row) => row.ActId;

    protected override void OnBeforeRefreshActiveFilters() => SyncShortcutFiltersFromColumns();

    public IReadOnlyList<ActRow> MarkedActs() => Editor.Rows.Where(row => row.IsSelected).ToArray();

    public void ClearMarkedActs() => RunTimed("Снятие отметок", () =>
    {
        Surface?.CommitEdit();
        var marked = MarkedActs();
        if (marked.Count == 0) return "Нет отмеченных актов";
        var cells = Enumerable.Range(0, marked.Count).Select(i => new GridCell(i, 0)).ToArray();
        int changed = Editor.ToggleFlags(marked, [ColumnKeys.IsSelected], cells);
        return $"Сняты отметки: {changed:N0}";
    });

    public void DuplicateMarkedRows() => RunTimed("Копирование отмеченных актов", () =>
    {
        Surface?.CommitEdit();
        var marked = MarkedActs();
        return DuplicateRowsCore(marked, ColumnKeys.WorkName);
    });

    public void SetCurrentActStatus(string? status)
    {
        if (CurrentRow is not { } row || string.IsNullOrWhiteSpace(status)) return;
        RunTimed($"Статус «{status}»", () =>
        {
            Surface?.CommitEdit();
            return ApplyStatusToRows([row], status, "текущий акт");
        });
    }

    public override void ClearFilters()
    {
        _syncingFilterShortcuts = true;
        try
        {
            if (_suffixFilter != AllSuffixes)
            {
                _suffixFilter = AllSuffixes;
                OnPropertyChanged(nameof(SuffixFilter));
            }
            if (_statusFilter != AllStatuses)
            {
                _statusFilter = AllStatuses;
                OnPropertyChanged(nameof(StatusFilter));
            }
        }
        finally
        {
            _syncingFilterShortcuts = false;
        }

        base.ClearFilters();
    }

    protected override void OnCountsRefreshed()
    {
        int marked = 0;
        foreach (var row in Editor.Rows)
        {
            if (row.IsSelected) marked++;
        }

        MarkedCount = marked;
        SetCurrentStatusCommand?.RaiseCanExecuteChanged();
    }

    private void SyncShortcutFiltersFromColumns()
    {
        _syncingFilterShortcuts = true;
        try
        {
            string suffixVal = Filters.ByColumn[ColumnKeys.Suffix] is TextFilter { Exact: true } tf && tf.Text.Length > 0
                ? tf.Text
                : AllSuffixes;
            if (!string.Equals(_suffixFilter, suffixVal, StringComparison.Ordinal))
            {
                _suffixFilter = Suffixes.Contains(suffixVal) ? suffixVal : AllSuffixes;
                OnPropertyChanged(nameof(SuffixFilter));
            }

            string statusVal = AllStatuses;
            if (Filters.ByColumn[ColumnKeys.Status] is ChoiceFilter cf && cf.IsActive)
            {
                var checkedItems = cf.Items.Where(i => i.IsChecked && i.Value.Length > 0).ToArray();
                if (checkedItems.Length == 1 && !cf.Items.Any(i => i.IsChecked && i.Value.Length == 0))
                    statusVal = checkedItems[0].Value;
            }
            if (!string.Equals(_statusFilter, statusVal, StringComparison.Ordinal))
            {
                _statusFilter = statusVal;
                OnPropertyChanged(nameof(StatusFilter));
            }
        }
        finally
        {
            _syncingFilterShortcuts = false;
        }
    }
}
