using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Desktop.Mvvm;

namespace DocSet.Desktop.ViewModels;

/// <summary>Таблица справочника без типа записи — для общего представления <c>RecordGridView</c>.</summary>
public interface IRecordGridViewModel
{
    /// <summary>Колонки: ключ, заголовок, вид, правка, ширина.</summary>
    IReadOnlyList<(GridColumn Column, double Width)> ColumnLayout { get; }

    string Title { get; }

    string AddLabel { get; }

    bool CanAdd { get; }

    int MarkedCount { get; }

    bool HasMarkedRows { get; }

    RelayCommand ClearMarkedCommand { get; }

    void NotifyBatchMarksChanged();

    void ToggleAllVisibleMarks(bool marked);

    void Detach();

    event EventHandler<bool>? FindBarRequested;

    Func<string, string, bool>? ConfirmReplace { get; set; }

    Action<string, string>? NotifyReplaceRejected { get; set; }
}

/// <summary>
/// Таблица одного справочника (материалы объекта, общая библиотека, документы, РД, НТД, люди, организации, назначения)
/// на общем ядре таблиц 1A: правка, вставка из Excel, отмена, сортировка, фильтры, немодальный поиск/замена и пакетные отметки (☑).
/// Сохранение — общее для объекта (одна команда сохраняет всё); индикатор несохранённого берётся из экрана актов.
/// </summary>
public sealed class RecordGridViewModel<T> : GridViewModel<RecordRow<T>>, IRecordGridViewModel
    where T : class
{
    private readonly ActsViewModel _acts;
    private T? _current;
    private RecordRow<T>? _currentRow;
    private int _markedCount;

    public RecordGridViewModel(ActsViewModel acts, RecordTable<T> table, string title, string defaultEditColumn, int frozen = 0,
        string addLabel = "Добавить", bool canAdd = true, string[]? leadingColumns = null, Func<T, object>? rowIdentitySelector = null)
        : base(table, new GridFilterSet(table.Columns), defaultEditColumn, frozen)
    {
        _acts = acts;
        Table = table;
        Title = title;
        AddLabel = addLabel;
        CanAdd = canAdd;
        RowIdentitySelector = rowIdentitySelector;
        ClearMarkedCommand = new RelayCommand(ClearMarked, () => HasMarkedRows);
        var fields = table.Schema.Fields.Select(f => (f.Column, f.Width));
        if (leadingColumns is not null)
        {
            var positions = leadingColumns.Select((key, index) => (key, index)).ToDictionary(p => p.key, p => p.index);
            fields = fields.OrderBy(f => positions.GetValueOrDefault(f.Column.Key, int.MaxValue));
        }
        ColumnLayout = fields.ToArray();
        _acts.PropertyChanged += OnActsChanged;
        table.Reloaded += OnTableReloaded;
        table.ProjectionReconciled += OnProjectionReconciled;
        RefreshCounts();
    }

    private void OnTableReloaded(object? sender, EventArgs e)
    {
        _currentRow = null;
        Current = null;
        NotifyBatchMarksChanged();
    }

    private void OnProjectionReconciled(object? sender, EventArgs e)
    {
        if (_currentRow is not null && !Table.Rows.Contains(_currentRow))
        {
            _currentRow = null;
            Current = null;
        }
        NotifyBatchMarksChanged();
        RefreshCounts();
    }

    public RecordTable<T> Table { get; }

    public string Title { get; }

    public string AddLabel { get; }

    public bool CanAdd { get; }

    public Func<bool>? CanAppendRows { get; init; }

    public Func<T, object>? RowIdentitySelector { get; init; }

    /// <summary>Дополнительный быстрый фильтр строк (например, режимы «Без файла», «Срок истёк» в сводном реестре документов).</summary>
    public Func<T, bool>? ExtraFilter { get; set; }

    /// <summary>Построитель чипа для активного дополнительного фильтра.</summary>
    public Func<ActiveFilterChip?>? ExtraFilterChip { get; set; }

    /// <summary>Сброс дополнительного фильтра при нажатии «Сбросить все».</summary>
    public Action? OnClearExtraFilter { get; set; }

    protected override bool CanAppendPasteRows => CanAdd && (CanAppendRows?.Invoke() ?? true);

    public IReadOnlyList<(GridColumn Column, double Width)> ColumnLayout { get; }

    public RelayCommand ClearMarkedCommand { get; }

    /// <summary>Количество строк, отмеченных флажком (☑) для пакетных операций — отдельно от выделения ячеек и строк.</summary>
    public int MarkedCount
    {
        get => _markedCount;
        private set
        {
            if (SetField(ref _markedCount, value))
            {
                OnPropertyChanged(nameof(HasMarkedRows));
                ClearMarkedCommand.RaiseCanExecuteChanged();
                MarkedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool HasMarkedRows => _markedCount > 0;

    public event EventHandler? MarkedChanged;

    /// <summary>Текущая запись (строка с курсором).</summary>
    public T? Current
    {
        get => _current;
        private set
        {
            if (SetField(ref _current, value))
            {
                CurrentChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public event EventHandler? CurrentChanged;

    /// <summary>Разрешить удаление строк (null — разрешено). Возвращает false, чтобы отменить.</summary>
    public Func<IReadOnlyList<T>, bool>? DeleteGuard { get; set; }

    protected override bool CanSave => _acts.Session is not null && _acts.HasUnsavedChanges;

    protected override object GetRowIdentity(RecordRow<T> row)
        => RowIdentitySelector?.Invoke(row.Item) ?? (object)row.Item;

    protected override Func<RecordRow<T>, bool>? BuildExtraRowFilter()
        => ExtraFilter is { } filter ? row => filter(row.Item) : null;

    protected override void AppendExtraFilterChips(List<ActiveFilterChip> chips)
    {
        if (ExtraFilterChip?.Invoke() is { } chip)
            chips.Add(chip);
    }

    public override void ClearFilters()
    {
        OnClearExtraFilter?.Invoke();
        base.ClearFilters();
    }

    public void RefreshExtraFilter()
    {
        RefreshActiveFilters();
        ApplyFilterNow();
    }

    public IReadOnlyList<T> MarkedItems() =>
        Table.Rows.Where(r => r.IsBatchMarked).Select(r => r.Item).ToArray();

    public void SetMarked(T item, bool marked)
    {
        if (Table.RowOf(item) is { } row && row.IsBatchMarked != marked)
        {
            row.IsBatchMarked = marked;
            NotifyBatchMarksChanged();
        }
    }

    public void ToggleAllVisibleMarks(bool marked)
    {
        bool changed = false;
        foreach (var row in RowsView.OfType<RecordRow<T>>())
        {
            if (row.IsBatchMarked != marked)
            {
                row.IsBatchMarked = marked;
                changed = true;
            }
        }
        if (changed) NotifyBatchMarksChanged();
    }

    public void ClearMarked()
    {
        bool changed = false;
        foreach (var row in Table.Rows)
        {
            if (row.IsBatchMarked)
            {
                row.IsBatchMarked = false;
                changed = true;
            }
        }
        if (changed) NotifyBatchMarksChanged();
    }

    public void NotifyBatchMarksChanged()
    {
        int count = 0;
        foreach (var row in Table.Rows)
        {
            if (row.IsBatchMarked) count++;
        }
        MarkedCount = count;
    }

    public override bool Save()
    {
        Surface?.CommitEdit();
        bool ok = _acts.Save();
        StatusMessage = _acts.StatusMessage;
        RefreshCounts();
        return ok;
    }

    /// <summary>
    /// Таблица сообщила о смене строки. «Нет строки» при живой текущей записи — сброс представления (сортировка, фильтр,
    /// переход фокуса), а не отказ от выбора: иначе зависимая таблица (документы материала) перезагружалась бы пустой.
    /// Выбор снимается при перезагрузке таблицы и удалении записи.
    /// </summary>
    public override void OnCurrentRowChanged(object? row)
    {
        var recordRow = row as RecordRow<T>;
        if (recordRow is null && _currentRow is not null && Table.Rows.Contains(_currentRow))
        {
            return;
        }

        _currentRow = recordRow;
        Current = recordRow?.Item;
    }

    protected override RecordRow<T>? SelectedRowForEditing => _currentRow;

    internal IEnumerable<T> SelectedRecords => Snapshot().SelectedRows.OfType<RecordRow<T>>().Select(row => row.Item);

    protected override void ApplySelection(RecordRow<T>? row)
    {
        _currentRow = row;
        Current = row?.Item;
    }

    public void Detach()
    {
        _acts.PropertyChanged -= OnActsChanged;
        Table.Reloaded -= OnTableReloaded;
        Table.ProjectionReconciled -= OnProjectionReconciled;
    }

    protected override bool ConfirmDelete(IReadOnlyList<RecordRow<T>> rows)
        => DeleteGuard?.Invoke(rows.Select(r => r.Item).ToList()) ?? true;

    protected override void OnCountsRefreshed() => NotifyBatchMarksChanged();

    protected override void UpdateUnsaved(int dirtyRows)
    {
        _acts.RefreshCounts();
        Sync();
    }

    private void OnActsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActsViewModel.HasUnsavedChanges) or nameof(ActsViewModel.DirtyCount))
        {
            Sync();
        }
    }

    private void Sync()
    {
        DirtyCount = _acts.DirtyCount;
        HasUnsavedChanges = _acts.HasUnsavedChanges;
    }
}
