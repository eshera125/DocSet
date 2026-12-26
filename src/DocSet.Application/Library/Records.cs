using System.Collections.Specialized;
using System.Reflection;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Library;

/// <summary>
/// Поле записи справочника для Excel-подобной таблицы: как показать, как разобрать ввод (null — ок, текст — ошибка),
/// типизированные значения для сортировки и фильтров. Поле без <see cref="Set"/> — только чтение (вычисляется).
/// </summary>
public sealed record RecordField<T>(
    GridColumn Column,
    Func<T, string> Get,
    Func<T, string, string?>? Set = null,
    Func<T, decimal?>? Number = null,
    Func<T, DateTime?>? Date = null,
    Func<T, bool>? Flag = null,
    double Width = 140,
    Func<T, object>? Capture = null,
    Action<T, object>? Restore = null)
{
    public bool OwnHistory { get; init; }
    public string Key => Column.Key;

    public static RecordField<T> Text(string key, string header, Func<T, string> get, Action<T, string>? set = null, double width = 160)
        => new(new GridColumn(key, header, CellKind.Text, set is not null), get, set is null ? null : (r, v) => { set(r, v); return null; }, Width: width);

    public static RecordField<T> ReadOnly(string key, string header, Func<T, string> get, double width = 160)
        => new(new GridColumn(key, header, CellKind.Text, IsEditable: false), get, Width: width);

    public static RecordField<T> Int(string key, string header, Func<T, int?> get, Action<T, int?>? set = null, double width = 72, bool positive = true)
        => new(
            new GridColumn(key, header, CellKind.Integer, set is not null),
            r => CellValueParsers.FormatInt(get(r)),
            set is null ? null : (r, v) =>
            {
                if (!CellValueParsers.TryParseInt(v, out var n, out var error))
                {
                    return error;
                }

                if (positive && n is <= 0)
                {
                    return "Число должно быть больше нуля";
                }

                set(r, n);
                return null;
            },
            Number: r => get(r),
            Width: width);

    public static RecordField<T> DateField(string key, string header, Func<T, DateOnly?> get, Action<T, DateOnly?>? set = null, double width = 100)
        => new(
            new GridColumn(key, header, CellKind.Date, set is not null),
            r => CellValueParsers.FormatDate(get(r)?.ToDateTime(TimeOnly.MinValue)),
            set is null ? null : (r, v) =>
            {
                if (!CellValueParsers.TryParseDate(v, out var d, out var error))
                {
                    return error;
                }

                set(r, d is { } x ? DateOnly.FromDateTime(x) : null);
                return null;
            },
            Date: r => get(r)?.ToDateTime(TimeOnly.MinValue),
            Width: width);

    public static RecordField<T> Bool(string key, string header, Func<T, bool> get, Action<T, bool>? set = null, double width = 64, bool allowPaste = true)
        => new(
            new GridColumn(key, header, CellKind.Bool, set is not null, AllowPaste: allowPaste),
            r => CellValueParsers.FormatBool(get(r)),
            set is null ? null : (r, v) =>
            {
                if (!CellValueParsers.TryParseBool(v, out bool b, out var error))
                {
                    return error;
                }

                set(r, b);
                return null;
            },
            Flag: get,
            Width: width);
}

/// <summary>Ошибки ввода строки по колонкам (для подсветки ячеек: привязка «Errors[ключ]»).</summary>
public sealed class RecordErrors : ObservableBase
{
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

    public string? this[string key] => _errors.GetValueOrDefault(key);

    public int Count => _errors.Count;

    internal void Set(string key, string? error)
    {
        string? previous = this[key];
        if (error is null ? _errors.Remove(key) : !_errors.TryGetValue(key, out var old) || old != error)
        {
            CellReplay.OnRollback(() =>
            {
                if (previous is null) _errors.Remove(key);
                else _errors[key] = previous;
            });
            if (error is not null)
            {
                _errors[key] = error;
            }

            OnPropertyChanged("Item[]");
        }
    }
}

/// <summary>
/// Строка таблицы справочника поверх доменной записи <typeparamref name="T"/>. Значения ячеек — через индексатор
/// (привязка WPF «[ключ]»), правки — через историю отмены. Неверный ввод не отбрасывается: текст остаётся и подсвечивается.
/// </summary>
public sealed class RecordRow<T> : ObservableBase, IGridRow
    where T : class
{
    private static long s_nextId;
    private readonly RecordSchema<T> _schema;
    private readonly Dictionary<string, string> _raw = new(StringComparer.Ordinal);
    private bool _preview;
    private bool _isDirty;
    private bool _isBatchMarked;

    public RecordRow(T item, RecordSchema<T> schema)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _schema = schema;
        Id = Interlocked.Increment(ref s_nextId);
        Revalidate();
    }

    public T Item { get; }

    public long Id { get; }

    public RecordErrors Errors { get; } = new();

    public bool IsDirty
    {
        get => _isDirty;
        set => SetField(ref _isDirty, value);
    }

    /// <summary>Независимая отметка строки флажком (☑) для пакетных операций — не влияет на выделение ячеек и не помечает запись изменённой.</summary>
    public bool IsBatchMarked
    {
        get => _isBatchMarked;
        set => SetField(ref _isBatchMarked, value);
    }

    public bool HasErrors => Errors.Count > 0;

    /// <summary>
    /// Пользовательская отметка строки (например, «Требует внимания: заменить сертификат») — текст подсказки или null.
    /// Таблица показывает значок и подсветку, но источник информации — текст (не только цвет).
    /// </summary>
    public string? Mark => _schema.RowMark?.Invoke(Item);

    public bool IsMarked => Mark is not null;

    public IGridEditSink? EditSink { get; set; }

    /// <summary>Значение ячейки для показа и правки (привязка WPF «[ключ]»).</summary>
    [System.Runtime.CompilerServices.IndexerName("Cell")]
    public string this[string key]
    {
        get => GetCellText(key);
        set
        {
            if (!TrySetCellText(key, value, out _))
            {
                // Отказ (только чтение): элемент, уже показавший новое значение (флажок), возвращается к прежнему.
                OnPropertyChanged("Item[]");
            }
        }
    }

    public string GetCellText(string columnKey)
        => _raw.TryGetValue(columnKey, out var raw) ? raw : _schema.Field(columnKey).Get(Item);

    public string? GetCellError(string columnKey) => Errors[columnKey];

    public string GetCommittedCellText(string columnKey) => _schema.Field(columnKey).Get(Item);

    public string? GetInputError(string columnKey) => _raw.ContainsKey(columnKey) ? Errors[columnKey] : null;

    internal bool HasRawInput(string columnKey) => _raw.ContainsKey(columnKey);

    internal IReadOnlyDictionary<string, string> RawInputs => _raw;

    internal void MirrorRawInput(string columnKey, bool hasRaw, string? rawText, string? error, bool markDirty)
    {
        bool prevHasRaw = _raw.TryGetValue(columnKey, out var prevRaw);
        bool prevDirty = _isDirty;
        if (prevHasRaw == hasRaw &&
            (!hasRaw || string.Equals(prevRaw, rawText, StringComparison.Ordinal)) &&
            string.Equals(Errors[columnKey], error, StringComparison.Ordinal) &&
            (!markDirty || _isDirty))
        {
            return;
        }

        CellReplay.OnRollback(() =>
        {
            if (prevHasRaw) _raw[columnKey] = prevRaw!;
            else _raw.Remove(columnKey);
            _isDirty = prevDirty;
            Refresh();
        });

        if (hasRaw) _raw[columnKey] = rawText ?? string.Empty;
        else _raw.Remove(columnKey);
        Errors.Set(columnKey, error);
        if (markDirty) IsDirty = true;
        Refresh();
    }

    internal void TransferInputStateFrom(RecordRow<T> source)
    {
        if (source.IsDirty) IsDirty = true;
        if (source.IsBatchMarked) IsBatchMarked = true;
        foreach (var (key, text) in source._raw)
        {
            _raw[key] = text;
            Errors.Set(key, source.Errors[key]);
        }
        Refresh();
    }

    public GridCellState CaptureCell(string columnKey)
    {
        bool hasRaw = _raw.TryGetValue(columnKey, out var raw);
        string committed = GetCommittedCellText(columnKey);
        return new(hasRaw ? raw! : committed, committed, _schema.Field(columnKey).Capture?.Invoke(Item), hasRaw)
            { InputError = hasRaw ? Errors[columnKey] : null };
    }

    public void RestoreCell(string columnKey, GridCellState state) => CellReplay.Run(() =>
    {
        var field = _schema.Field(columnKey);
        // OwnHistory fields change relationships through a separate command.
        if (field.Set is null || field.OwnHistory || !_schema.IsEditable(Item, columnKey))
            throw new InvalidOperationException(_schema.ReadOnlyReason(Item, columnKey) ?? $"«{field.Column.Header}» вычисляется и не редактируется");

        var before = CaptureCell(columnKey);
        if (before == state) return;

        var staged = _schema.DeepCopyForStage is { } copy ? copy(Item) : CatalogState.DeepCopy(Item);
        if (state.Value is not null && field.Restore is { } restore)
            restore(staged, state.Value);
        else if (before.Committed != state.Committed && field.Set(staged, state.Committed) is { } rejection)
            throw new InvalidOperationException(rejection);

        // History keeps the original validation result even if the lookup has since changed.
        string? inputError = state.HasRawInput
            ? state.InputError ?? field.Set(_schema.DeepCopyForStage is { } copyInput ? copyInput(staged) : CatalogState.DeepCopy(staged), state.Text)
            : null;
        string committed = field.Get(staged);
        var actual = new GridCellState(state.HasRawInput ? state.Text : committed,
            committed, field.Capture?.Invoke(staged), state.HasRawInput) { InputError = inputError };
        if ((state.HasRawInput && inputError is null) || actual != (state with { InputError = inputError }))
            throw new InvalidOperationException("Фактическое состояние ячейки справочника не совпадает с ожидаемым.");

        if (_schema.ApplyStaged is { } applyStaged)
            applyStaged(Item, staged);
        else
            ApplyItemChanges(staged);
        bool dirty = IsDirty;
        CellReplay.OnRollback(() =>
        {
            if (before.HasRawInput) _raw[columnKey] = before.Text;
            else _raw.Remove(columnKey);
            _isDirty = dirty;
        });
        if (state.HasRawInput) _raw[columnKey] = state.Text;
        else _raw.Remove(columnKey);
        Errors.Set(columnKey, inputError);
        IsDirty = true;
        Refresh();
        if (!_preview) _schema.OnCellStateChanged?.Invoke(this, columnKey);
        if (!_preview && _schema.OnEdited is { } onEdited)
            CellReplay.Notify(() => onEdited(Item, columnKey));
    });

    // Apply the staged value without re-running schema setters on live data, or
    // replacing the record and its unchanged document/relationship instances.
    private static readonly FieldInfo[] ItemFields = typeof(T).GetFields(
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private void ApplyItemChanges(T staged) => ApplyItemFields(Item, staged);

    internal static void ApplyItemFields(T target, T staged)
    {
        foreach (var field in ItemFields)
        {
            object? previous = field.GetValue(target);
            object? next = field.GetValue(staged);
            if (Equals(previous, next)) continue;
            if (previous is HashSet<SignatoryRole> roles && next is HashSet<SignatoryRole> updatedRoles)
            {
                if (roles.SetEquals(updatedRoles)) continue;
                var previousRoles = roles.ToArray();
                CellReplay.OnRollback(() => ReplaceRoles(previousRoles));
                ReplaceRoles(updatedRoles);

                void ReplaceRoles(IEnumerable<SignatoryRole> values)
                {
                    roles.Clear();
                    roles.UnionWith(values);
                }
                continue;
            }
            if (!field.FieldType.IsValueType && field.FieldType != typeof(string) &&
                SnapshotJson.Write(previous) == SnapshotJson.Write(next))
                continue;
            if (field.IsInitOnly)
                throw new InvalidOperationException($"Восстановление ячейки меняет неизменяемое поле записи: {field.Name}.");
            CellReplay.OnRollback(() => field.SetValue(target, previous));
            field.SetValue(target, next);
        }
    }

    public string? ReadOnlyReason(string columnKey)
    {
        var field = _schema.Field(columnKey);
        return field.Set is null
            ? $"«{field.Column.Header}» вычисляется и не редактируется"
            : _schema.ReadOnlyReason(Item, columnKey);
    }

    public bool TrySetCellText(string columnKey, string? text, out string? rejection)
    {
        rejection = null;
        var field = _schema.Field(columnKey);
        if (field.Set is null || !_schema.IsEditable(Item, columnKey))
        {
            rejection = _schema.ReadOnlyReason(Item, columnKey) ?? $"«{field.Column.Header}» вычисляется и не редактируется";
            return false;
        }

        var before = CaptureCell(columnKey);
        string value = text ?? string.Empty;
        string? error = field.Set(Item, value);
        if (error is null)
        {
            _raw.Remove(columnKey);
        }
        else
        {
            _raw[columnKey] = value;
        }

        Errors.Set(columnKey, error ?? _schema.Validate?.Invoke(Item, columnKey));
        var after = CaptureCell(columnKey);
        if (before == after)
        {
            return true;
        }

        IsDirty = true;
        Refresh();
        if (!_preview) _schema.OnCellStateChanged?.Invoke(this, columnKey);
        if (!_preview) _schema.OnEdited?.Invoke(Item, columnKey);
        if (!field.OwnHistory) EditSink?.OnCellEdited(this, columnKey, before, after);
        return true;
    }

    public decimal? GetNumber(string columnKey) => _schema.Field(columnKey).Number?.Invoke(Item);

    public DateTime? GetDate(string columnKey) => _schema.Field(columnKey).Date?.Invoke(Item);

    public bool GetFlag(string columnKey) => _schema.Field(columnKey).Flag?.Invoke(Item) ?? false;

    public IGridRow CloneRow() => new RecordRow<T>(_schema.Clone?.Invoke(Item) ?? throw new NotSupportedException("Дублирование не поддерживается"), _schema) { IsDirty = true };

    internal RecordRow<T> CopyForPreview()
    {
        var copy = _schema.DeepCopyForStage is { } stageCopy ? stageCopy(Item) : Objects.CatalogState.DeepCopy(Item);
        var row = new RecordRow<T>(copy, _schema) { _preview = true };
        foreach (var (key, text) in _raw)
        {
            row._raw.Add(key, text);
            row.Errors.Set(key, Errors[key]);
        }
        return row;
    }

    /// <summary>Обновить показ всех значений (изменились связанные данные).</summary>
    public void Refresh()
    {
        Revalidate();
        // WPF обновляет привязки «[ключ]» только по имени «Item[]» (Binding.IndexerName), независимо от IndexerName.
        OnPropertyChanged("Item[]");
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(Mark));
        OnPropertyChanged(nameof(IsMarked));
    }

    /// <summary>Ошибки заполненности записи (например, «выберите человека») — для полей без ошибочного ввода.</summary>
    private void Revalidate()
    {
        if (_schema.Validate is not { } validate)
        {
            return;
        }

        foreach (var field in _schema.Fields)
        {
            if (!_raw.ContainsKey(field.Key))
            {
                Errors.Set(field.Key, validate(Item, field.Key));
            }
        }
    }
}

/// <summary>Схема таблицы справочника: поля, правила правки, клонирование, реакция на правку.</summary>
public sealed class RecordSchema<T>
    where T : class
{
    private readonly Dictionary<string, RecordField<T>> _fields;

    public RecordSchema(IReadOnlyList<RecordField<T>> fields, IReadOnlyList<string>? quickSearchKeys = null)
    {
        Fields = fields;
        _fields = fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        Columns = new GridColumnSet(fields.Select(f => f.Column).ToList(), quickSearchKeys);
    }

    public IReadOnlyList<RecordField<T>> Fields { get; }

    public GridColumnSet Columns { get; }

    /// <summary>Копия записи для «Дублировать» (null — не поддерживается).</summary>
    public Func<T, T>? Clone { get; init; }

    /// <summary>Вызывается после успешной правки поля (отметить запись изменённой для сохранения).</summary>
    public Action<T, string>? OnEdited { get; set; }

    /// <summary>Вызывается синхронно (в том числе внутри <see cref="CellReplay"/>) при изменении состояния ячейки (сырой ввод, ошибка, значение).</summary>
    internal Action<RecordRow<T>, string>? OnCellStateChanged { get; set; }

    /// <summary>Проверка заполненности поля записи (ключ → текст ошибки или null): подсветка без отказа во вводе.</summary>
    public Func<T, string, string?>? Validate { get; init; }

    /// <summary>Отметка строки для показа (значок, подсветка, подсказка) — текст или null.</summary>
    public Func<T, string?>? RowMark { get; init; }

    /// <summary>Запрет правки конкретной записи (например, общий документ в контексте объекта) — причина или null.</summary>
    public Func<T, string, string?>? ReadOnlyReasonOf { get; init; }

    /// <summary>Необязательное лёгкое клонирование для предпросмотра и Undo/Redo (для прокси-обёрток поверх живых записей).</summary>
    public Func<T, T>? DeepCopyForStage { get; init; }

    /// <summary>Необязательное применение изменений из временной копии в живую запись с поддержкой <see cref="CellReplay"/>.</summary>
    public Action<T, T>? ApplyStaged { get; init; }

    public RecordField<T> Field(string key)
        => _fields.TryGetValue(key, out var f) ? f : throw new ArgumentException($"Неизвестная колонка: {key}", nameof(key));

    internal bool IsEditable(T item, string key) => ReadOnlyReasonOf?.Invoke(item, key) is null;

    internal string? ReadOnlyReason(T item, string key) => ReadOnlyReasonOf?.Invoke(item, key);
}

/// <summary>Таблица справочника без типа записи (для общих операций: признак изменений, принятие сохранения).</summary>
public interface IRecordTable
{
    bool HasChanges { get; }

    int DirtyCount { get; }

    void AcceptChanges();

    IEnumerable<string> ValidateContextInputs();

    void ClearDraftReplayHistory();
}

/// <summary>
/// Таблица справочника: строки над доменными записями, синхронизация со справочником (добавление, удаление,
/// отмена и вставка из Excel сразу видны рабочему набору) и признак несохранённых изменений.
/// </summary>
public sealed class RecordTable<T> : GridEditor<RecordRow<T>>, IRecordTable
    where T : class
{
    private readonly Action<IReadOnlyList<T>> _syncBack;
    private readonly Action<T>? _initialize;
    private readonly Dictionary<T, RecordRow<T>> _rowByItem = new(ReferenceEqualityComparer.Instance);
    private HashSet<T> _saved = [];
    private bool _loading;

    public RecordTable(RecordSchema<T> schema, Func<T> create, Action<IReadOnlyList<T>> syncBack, Action<T>? initialize = null)
        : base(schema.Columns, () => new RecordRow<T>(create(), schema) { IsDirty = true })
    {
        Schema = schema;
        _syncBack = syncBack;
        _initialize = initialize;
        Rows.CollectionChanged += OnRowsChanged;
    }

    public RecordSchema<T> Schema { get; }

    protected override RecordRow<T> PreviewRow(RecordRow<T> row) =>
        row.CopyForPreview();

    protected override bool IsLiveBulkRow(RecordRow<T> row) =>
        Rows.Contains(row) || LiveContexts().Any(c => c.Rows.Contains(row));

    internal bool IsLiveRow(RecordRow<T> row) => IsLiveBulkRow(row);

    protected override string? ProjectionInvalidReason() => StaleProjectionCheck?.Invoke();

    protected override int? DeleteRowsCustom(IReadOnlyCollection<RecordRow<T>> rows) =>
        CustomDeleteRows?.Invoke(rows);

    protected override BulkEditPlan? PlanCustomFlags(IReadOnlyList<(RecordRow<T> Row, string Key, bool Value)> assignments, string description)
        => CustomFlagPlanner?.Invoke(assignments, description);

    /// <summary>Строки изменились (добавление, удаление, порядок).</summary>
    public event EventHandler? StructureChanged;

    /// <summary>Таблица заполнена заново (другой материал, другая карточка, отказ от изменений): прежний выбор недействителен.</summary>
    public event EventHandler? Reloaded;

    /// <summary>Проекция строк согласована с сохранением экземпляров существующих строк.</summary>
    public event EventHandler? ProjectionReconciled;

    public IEnumerable<T> Items => Rows.Select(r => r.Item);

    public IEnumerable<string> ValidateContextInputs() =>
        (IsActiveContextAlive() ? ValidateInputs() : [])
        .Concat(LiveContexts().SelectMany(context => ValidateInputs(context.Rows)));

    public bool HasChanges =>
        (IsActiveContextAlive() && HasRowSetChanges(Rows, _saved)) ||
        LiveContexts().Any(c => HasRowSetChanges(c.Rows, c.Saved));

    public int DirtyCount =>
        (IsActiveContextAlive() ? CountRowSetChanges(Rows, _saved) : 0) +
        LiveContexts().Sum(c => CountRowSetChanges(c.Rows, c.Saved));

    private static bool HasRowSetChanges(IReadOnlyCollection<RecordRow<T>> rows, HashSet<T> saved) =>
        rows.Any(r => r.IsDirty) || saved.Count != rows.Count || rows.Any(r => !saved.Contains(r.Item));

    private static int CountRowSetChanges(IReadOnlyCollection<RecordRow<T>> rows, HashSet<T> saved) =>
        rows.Count(r => r.IsDirty || !saved.Contains(r.Item)) + saved.Count(s => rows.All(r => r.Item != s));

    /// <summary>Удалённые с момента последнего сохранения записи.</summary>
    public IReadOnlyList<T> Removed => _saved.Where(s => Rows.All(r => r.Item != s)).ToList();

    private sealed record Context(RecordRow<T>[] Rows, HashSet<T> Saved, UndoRedoStack.Snapshot History);
    private readonly Dictionary<Guid, Context> _contexts = [];
    private Guid? _context;

    internal Action<Guid, IReadOnlyList<T>>? SyncInactiveContext { get; set; }
    internal Func<Guid, bool>? IsContextAlive { get; set; }
    internal Func<IReadOnlyList<(RecordRow<T> Row, string Key, bool Value)>, string, BulkEditPlan?>? CustomFlagPlanner { get; set; }
    internal Func<IReadOnlyCollection<RecordRow<T>>, int>? CustomDeleteRows { get; set; }
    internal Func<string?>? StaleProjectionCheck { get; set; }
    internal Func<T, Guid>? ItemIdSelector { get; set; }
    internal Action<Guid, RecordRow<T>>? OnContextRowCreated { get; set; }

    private bool IsActiveContextAlive() => _context is not { } id || IsContextAlive?.Invoke(id) != false;

    private IEnumerable<Context> LiveContexts() =>
        _contexts.Where(kv => IsContextAlive?.Invoke(kv.Key) != false).Select(kv => kv.Value);

    internal IEnumerable<RecordRow<T>> DraftRows =>
        (IsActiveContextAlive() ? Rows : Enumerable.Empty<RecordRow<T>>())
        .Concat(LiveContexts().SelectMany(context => context.Rows));

    void IRecordTable.ClearDraftReplayHistory() => History.Clear();

    internal void ClearContexts()
    {
        _contexts.Clear();
        _context = null;
    }

    internal void SelectContext(Guid? id, IEnumerable<T> items)
    {
        if (_context is { } previous)
            _contexts[previous] = new(Rows.ToArray(), [.. _saved], HasSessionHistory ? new([], []) : History.Capture());
        _context = id;
        var records = items.ToArray();
        if (id is { } key && _contexts.Remove(key, out var context) &&
            (HasSessionHistory || records.SequenceEqual(context.Rows.Select(r => r.Item))))
        {
            _loading = true;
            try
            {
                var cachedRows = context.Rows.ToDictionary(row => row.Item, (IEqualityComparer<T>)ReferenceEqualityComparer.Instance);
                var cachedById = ItemIdSelector is { } idSel
                    ? context.Rows.GroupBy(r => idSel(r.Item)).ToDictionary(g => g.Key, g => g.First())
                    : null;
                var restored = records.Select(record =>
                {
                    if (cachedRows.TryGetValue(record, out var row)) return row;
                    var created = new RecordRow<T>(record, Schema);
                    if (cachedById is not null && cachedById.TryGetValue(ItemIdSelector!(record), out var previousRow))
                        created.TransferInputStateFrom(previousRow);
                    OnContextRowCreated?.Invoke(key, created);
                    return created;
                }).ToArray();
                Load(restored);
                RebuildRowIndex();
                if (!HasSessionHistory) History.Restore(context.History);
                _saved = [.. context.Saved];
                foreach (var row in restored) row.Refresh();
            }
            finally { _loading = false; }
            Reloaded?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Load(records);
            if (id is { } createdContext && OnContextRowCreated is { } onCreated)
                foreach (var row in Rows) onCreated(createdContext, row);
        }
    }

    internal void ReconcileRows(IReadOnlyList<RecordRow<T>> desiredRows, bool resetSaved = false)
    {
        bool changed = Rows.Count != desiredRows.Count;
        if (!changed)
        {
            for (int i = 0; i < desiredRows.Count; i++)
            {
                if (!ReferenceEquals(Rows[i], desiredRows[i]))
                {
                    changed = true;
                    break;
                }
            }
        }

        _loading = true;
        try
        {
            foreach (var row in desiredRows)
                row.EditSink = this;

            if (changed)
            {
                Rows.ReplaceAll(desiredRows);
                RebuildRowIndex();
            }

            if (resetSaved)
                _saved = desiredRows.Select(r => r.Item).ToHashSet();
        }
        finally
        {
            _loading = false;
        }

        if (changed || resetSaved)
            ProjectionReconciled?.Invoke(this, EventArgs.Empty);
    }

    public void Load(IEnumerable<T> items)
    {
        _loading = true;
        try
        {
            var rows = items.Select(i => new RecordRow<T>(i, Schema)).ToList();
            Load(rows);
            RebuildRowIndex();
            _saved = rows.Select(r => r.Item).ToHashSet();
        }
        finally
        {
            _loading = false;
        }

        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    public RecordRow<T>? RowOf(T item) => _rowByItem.TryGetValue(item, out var row) ? row : null;

    private void RebuildRowIndex()
    {
        _rowByItem.Clear();
        foreach (var row in Rows)
            _rowByItem[row.Item] = row;
    }

    public RecordRow<T>? FindRow(T item) =>
        RowOf(item) ?? LiveContexts().SelectMany(c => c.Rows).FirstOrDefault(r => ReferenceEquals(r.Item, item));

    internal bool HasContextChanges(Guid id) =>
        _context == id ? HasRowSetChanges(Rows, _saved) :
        _contexts.TryGetValue(id, out var c) && HasRowSetChanges(c.Rows, c.Saved);

    /// <summary>Запись изменена или добавлена после последнего сохранения.</summary>
    public bool IsChanged(T item) => !_saved.Contains(item) || FindRow(item) is { IsDirty: true };

    /// <summary>Добавить готовую запись в конец таблицы (через историю отмены).</summary>
    public RecordRow<T> Add(T item, int? index = null, IUndoableAction? related = null)
    {
        var previous = NewRow;
        NewRow = () => new RecordRow<T>(item, Schema) { IsDirty = true };
        try
        {
            return AddRow(index, related);
        }
        finally
        {
            NewRow = previous;
        }
    }

    internal void RefreshSelectedContext(IEnumerable<T> items)
    {
        var previousById = ItemIdSelector is { } idSel
            ? Rows.GroupBy(r => idSel(r.Item)).ToDictionary(g => g.Key, g => g.First())
            : null;
        var rows = items.Select(item =>
        {
            if (RowOf(item) is { } existing) return existing;
            var created = new RecordRow<T>(item, Schema) { EditSink = this };
            if (previousById is not null && previousById.TryGetValue(ItemIdSelector!(item), out var prev))
                created.TransferInputStateFrom(prev);
            if (_context is { } ctxId) OnContextRowCreated?.Invoke(ctxId, created);
            return created;
        }).ToArray();
        _loading = true;
        try { Rows.ReplaceAll(rows); RebuildRowIndex(); }
        finally { _loading = false; }
        RefreshAll();
    }

    internal void RefreshContext(Guid id, IEnumerable<T> items)
    {
        if (_context == id)
        {
            RefreshSelectedContext(items);
            return;
        }

        if (!_contexts.TryGetValue(id, out var cached)) return;
        var byItem = cached.Rows.ToDictionary(r => r.Item, (IEqualityComparer<T>)ReferenceEqualityComparer.Instance);
        var byId = ItemIdSelector is { } idSel
            ? cached.Rows.GroupBy(r => idSel(r.Item)).ToDictionary(g => g.Key, g => g.First())
            : null;
        var updatedRows = items.Select(item =>
        {
            if (byItem.TryGetValue(item, out var existing)) return existing;
            var created = new RecordRow<T>(item, Schema) { EditSink = this };
            if (byId is not null && byId.TryGetValue(ItemIdSelector!(item), out var prev))
                created.TransferInputStateFrom(prev);
            OnContextRowCreated?.Invoke(id, created);
            return created;
        }).ToArray();
        foreach (var row in updatedRows) row.Refresh();
        _contexts[id] = cached with { Rows = updatedRows };
    }

    internal IUndoableAction PrepareAppend(T item)
    {
        var row = new RecordRow<T>(item, Schema) { IsDirty = true, EditSink = this };
        return new DelegateAction("Добавление строки", () => Rows.Remove(row), () => Rows.Add(row));
    }

    internal IUndoableAction PrepareContextAppend(Guid id, T item, Func<IReadOnlyList<T>> items,
        Action<IReadOnlyList<T>> sync)
    {
        var row = new RecordRow<T>(item, Schema) { IsDirty = true, EditSink = this };
        return new DelegateAction("Добавление строки", () => Apply(false), () => Apply(true));

        void Apply(bool add)
        {
            if (_context == id)
            {
                if (add) Rows.Add(row);
                else Rows.Remove(row);
                return;
            }
            var current = items();
            var context = CachedContext(id, current);
            var rows = add ? context.Rows.Append(row).ToArray() : context.Rows.Where(r => r != row).ToArray();
            _contexts[id] = context with { Rows = rows };
            sync(rows.Select(r => r.Item).ToArray());
        }
    }

    internal void PushContextAction(Guid id, IUndoableAction action, IReadOnlyList<T> items)
    {
        if (HasSessionHistory || _context == id)
        {
            History.Push(action);
            return;
        }
        var context = CachedContext(id, items);
        var undo = context.History.Undo.Append(action).TakeLast(History.Capacity).ToArray();
        _contexts[id] = context with { History = new(undo, []) };
    }

    protected override Action<Action<Common.BulkObservableCollection<RecordRow<T>>>> CaptureRowMutation()
    {
        if (!HasSessionHistory || _context is not { } id || SyncInactiveContext is not { } sync)
            return base.CaptureRowMutation();

        return edit =>
        {
            if (_context == id)
            {
                edit(Rows);
                return;
            }

            if (!_contexts.TryGetValue(id, out var context))
                throw new InvalidOperationException("Карточка операции больше не доступна.");
            var rows = new Common.BulkObservableCollection<RecordRow<T>>();
            rows.ReplaceAll(context.Rows);
            edit(rows);
            sync(id, rows.Select(row => row.Item).ToArray());
            _contexts[id] = context with { Rows = rows.ToArray() };
        };
    }

    private Context CachedContext(Guid id, IReadOnlyList<T> items) =>
        _contexts.TryGetValue(id, out var context) && items.SequenceEqual(context.Rows.Select(row => row.Item))
            ? context
            : new(items.Select(item => new RecordRow<T>(item, Schema) { EditSink = this }).ToArray(), items.ToHashSet(), new([], []));

    /// <summary>После сохранения: всё сохранено.</summary>
    public void AcceptChanges()
    {
        foreach (var row in Rows)
        {
            row.IsDirty = false;
        }

        var deadKeys = _contexts.Keys.Where(k => IsContextAlive?.Invoke(k) == false).ToArray();
        foreach (var dead in deadKeys) _contexts.Remove(dead);

        foreach (var key in _contexts.Keys.ToArray())
        {
            var context = _contexts[key];
            foreach (var row in context.Rows) row.IsDirty = false;
            _contexts[key] = context with { Saved = context.Rows.Select(r => r.Item).ToHashSet() };
        }
        _saved = Rows.Select(r => r.Item).ToHashSet();
    }

    public void RefreshAll()
    {
        foreach (var row in Rows)
        {
            row.Refresh();
        }
    }

    protected override void InitializeAddedRow(RecordRow<T> row) => _initialize?.Invoke(row.Item);

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            foreach (RecordRow<T> row in e.NewItems) _rowByItem[row.Item] = row;
        }
        else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems is not null)
        {
            foreach (RecordRow<T> row in e.OldItems) _rowByItem.Remove(row.Item);
        }
        else
        {
            RebuildRowIndex();
        }

        _syncBack(Rows.Select(r => r.Item).ToList());
        StructureChanged?.Invoke(this, EventArgs.Empty);
    }
}
