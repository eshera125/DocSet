using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Acts;

/// <summary>
/// Что строке нужно знать об объекте: маска номера и подписи РД (для вычисляемых колонок «№» и «РД»).
/// </summary>
public sealed record ActRowContext(Func<IReadOnlyList<string>> Mask, Func<IReadOnlyList<Guid>, string> DesignSummary)
{
    public static ActRowContext Default { get; } = new(() => ObjectSettings.Default.NumberMask, ids => ids.Count == 0 ? string.Empty : $"{ids.Count} разд.");

    /// <summary>Постоянная маска (тесты, замеры).</summary>
    public ActRowContext(IReadOnlyList<string> numberMask, Func<IReadOnlyList<Guid>, string> designSummary)
        : this(() => numberMask, designSummary)
    {
    }

    /// <summary>Текущая маска номера объекта (читается при каждом показе: правка маски сразу видна в таблице).</summary>
    public IReadOnlyList<string> NumberMask => Mask();

    public static ActRowContext For(ObjectCatalog catalog) => new(
        () => catalog.Site.Settings.NumberMask,
        ids => string.Join("; ", ids.Select(catalog.DesignDocument).OfType<Domain.Library.DesignDocument>().Select(d => d.DisplayText)));
}

/// <summary>
/// Строка таблицы «Акты» поверх доменного акта (<see cref="Domain.Acts.Act"/>): значения ячеек читаются из акта
/// и пишутся в акт. Числовые и датовые колонки редактируются через текстовые свойства (*Text): неверный ввод не
/// отбрасывается и не блокирует ячейку — текст остаётся видимым в строке, значение в акте становится пустым,
/// ошибка доступна через *Error (подсветка в UI). Любая правка помечает строку изменённой (<see cref="IsDirty"/>).
/// </summary>
public sealed class ActRow : ObservableBase, IGridRow
{
    public const string DefaultStatus = "Черновик";

    private static long s_nextId;

    private string? _numberRaw;
    private string? _numberParseError;
    private string? _volumeRaw;
    private string? _volumeParseError;
    private string? _startDateRaw;
    private string? _startDateParseError;
    private string? _endDateRaw;
    private string? _endDateParseError;
    private string? _actDateRaw;
    private string? _actDateParseError;
    private bool _isDirty;

    public ActRow()
        : this(new Act())
    {
    }

    public ActRow(Act act, ActRowContext? context = null)
    {
        Act = act ?? throw new ArgumentNullException(nameof(act));
        Context = context ?? ActRowContext.Default;
        Id = Interlocked.Increment(ref s_nextId);
    }

    public static IReadOnlyList<string> Statuses => ActStatuses.Titles;

    public static IReadOnlyList<string> ActKinds => ActTypes.All;

    /// <summary>Доменный акт, который показывает строка.</summary>
    public Act Act { get; }

    public Guid ActId => Act.Id;

    public ActRowContext Context { get; set; }

    /// <summary>Порядковый номер экземпляра строки (стабильный порядок при равенстве ключей сортировки).</summary>
    public long Id { get; }

    /// <summary>Есть несохранённые изменения.</summary>
    public bool IsDirty
    {
        get => _isDirty;
        set => SetField(ref _isDirty, value);
    }

    /// <summary>Кому сообщать о пользовательских правках. null — правки не записываются в историю.</summary>
    public IGridEditSink? EditSink { get; set; }

    /// <summary>Прикладной страж перед редактированием поля (защита подписанных актов и переходов статуса).</summary>
    public Func<ActRow, string, string?, bool>? EditGuard { get; set; }

    /// <summary>Управляемый обработчик смены статуса (возвращает true, если переход выполнен стражем).</summary>
    public Func<ActRow, ActStatus, bool>? StatusTransitionHandler { get; set; }

    /// <summary>Подавить страж при программном восстановлении (Undo/Redo, восстановление черновика).</summary>
    internal bool BypassGuard { get; set; }

    public bool IsSelected
    {
        get => Act.MarkedForGeneration;
        set => Edit(ColumnKeys.IsSelected, () => Set(Act.MarkedForGeneration, value, v => Act.MarkedForGeneration = v, nameof(IsSelected)));
    }

    /// <summary>Итоговый номер акта по маске объекта (только чтение).</summary>
    public string FinalNumber => ActNumbering.FinalNumber(Act, Context.NumberMask);

    /// <summary>Маска номера объекта изменилась — показать итоговый номер заново.</summary>
    public void RefreshNumber() => OnPropertyChanged(nameof(FinalNumber));

    public int? Number => Act.NumberBase;

    public string NumberText
    {
        get => _numberRaw ?? CellValueParsers.FormatInt(Act.NumberBase);
        set => Edit(ColumnKeys.Number, () => ApplyNumberText(value));
    }

    public string? NumberError => _numberParseError ?? (Act.NumberBase < 0 ? "Номер не может быть отрицательным" : null);

    public string Suffix
    {
        get => Act.NumberSuffix;
        set { if (!BypassGuard && Act.NumberSuffix == (value ?? string.Empty)) return; Edit(ColumnKeys.Suffix, () => Set(Act.NumberSuffix, value ?? string.Empty, v => Act.NumberSuffix = v, nameof(Suffix), nameof(FinalNumber))); }
    }

    public string ActKind
    {
        get => Act.ActType;
        set { if (!BypassGuard && Act.ActType == (value ?? string.Empty)) return; Edit(ColumnKeys.ActKind, () => Set(Act.ActType, value ?? string.Empty, v => Act.ActType = v, nameof(ActKind))); }
    }

    public string WorkName
    {
        get => Act.WorkName;
        set { if (!BypassGuard && Act.WorkName == (value ?? string.Empty)) return; Edit(ColumnKeys.WorkName, () => Set(Act.WorkName, value ?? string.Empty, v => Act.WorkName = v, nameof(WorkName), nameof(WorkNameError), nameof(HasErrors))); }
    }

    public string? WorkNameError => string.IsNullOrWhiteSpace(Act.WorkName) ? "Обязательное поле: наименование работ" : null;

    /// <summary>Помещение / участок — «Уровень 1» акта.</summary>
    public string Location
    {
        get => Act.Level1;
        set { if (!BypassGuard && Act.Level1 == (value ?? string.Empty)) return; Edit(ColumnKeys.Location, () => Set(Act.Level1, value ?? string.Empty, v => Act.Level1 = v, nameof(Location), nameof(FinalNumber))); }
    }

    /// <summary>Отметка / этаж — «Отм.» акта.</summary>
    public string Level
    {
        get => Act.Elevation;
        set { if (!BypassGuard && Act.Elevation == (value ?? string.Empty)) return; Edit(ColumnKeys.Level, () => Set(Act.Elevation, value ?? string.Empty, v => Act.Elevation = v, nameof(Level))); }
    }

    public string Axes
    {
        get => Act.Axes;
        set { if (!BypassGuard && Act.Axes == (value ?? string.Empty)) return; Edit(ColumnKeys.Axes, () => Set(Act.Axes, value ?? string.Empty, v => Act.Axes = v, nameof(Axes))); }
    }

    public string Unit
    {
        get => Act.Unit;
        set { if (!BypassGuard && Act.Unit == (value ?? string.Empty)) return; Edit(ColumnKeys.Unit, () => Set(Act.Unit, value ?? string.Empty, v => Act.Unit = v, nameof(Unit))); }
    }

    public decimal? Volume => Act.Quantity;

    public string VolumeText
    {
        get => _volumeRaw ?? CellValueParsers.FormatDecimal(Act.Quantity);
        set => Edit(ColumnKeys.Volume, () => ApplyVolumeText(value));
    }

    public string? VolumeError => _volumeParseError ?? (Act.Quantity < 0 ? "Объём не может быть отрицательным" : null);

    public DateTime? StartDate => ToDateTime(Act.StartDate);

    public string StartDateText
    {
        get => _startDateRaw ?? CellValueParsers.FormatDate(StartDate);
        set => Edit(ColumnKeys.StartDate, () => ApplyDateText(value, ref _startDateRaw, ref _startDateParseError, d => Act.StartDate = d, nameof(StartDate), nameof(StartDateText), nameof(StartDateError), nameof(EndDateError)));
    }

    public string? StartDateError => _startDateParseError;

    public DateTime? EndDate => ToDateTime(Act.EndDate);

    public string EndDateText
    {
        get => _endDateRaw ?? CellValueParsers.FormatDate(EndDate);
        set => Edit(ColumnKeys.EndDate, () => ApplyDateText(value, ref _endDateRaw, ref _endDateParseError, d => Act.EndDate = d, nameof(EndDate), nameof(EndDateText), nameof(EndDateError)));
    }

    public string? EndDateError => _endDateParseError
        ?? (Act.StartDate is { } s && Act.EndDate is { } e && e < s ? "Дата окончания раньше даты начала" : null);

    public DateTime? ActDate => ToDateTime(Act.ActDate);

    public string ActDateText
    {
        get => _actDateRaw ?? CellValueParsers.FormatDate(ActDate);
        set => Edit(ColumnKeys.ActDate, () => ApplyDateText(value, ref _actDateRaw, ref _actDateParseError, d => Act.ActDate = d, nameof(ActDate), nameof(ActDateText), nameof(ActDateError)));
    }

    public string? ActDateError => _actDateParseError
        ?? (Act.ActDate is { } a && Act.EndDate is { } e && a < e ? "Дата акта раньше окончания работ" : null);

    public string Status
    {
        get => ActStatuses.Title(Act.Status);
        set
        {
            if (value is null || !ActStatuses.TryParse(value, out var target) || target == Act.Status)
            {
                return;
            }

            if (!BypassGuard && StatusTransitionHandler is { } handler)
            {
                if (!handler(this, target))
                {
                    OnPropertyChanged(nameof(Status));
                    return;
                }

                IsDirty = true;
                Refresh();
                return;
            }

            Edit(ColumnKeys.Status, () => Set(Act.Status, target, v => Act.Status = v, nameof(Status)));
        }
    }

    /// <summary>РД акта одной строкой (только чтение; выбирается в редакторе акта).</summary>
    public string DesignDoc => Context.DesignSummary(Act.DesignDocumentIds.ToList());

    public string Note
    {
        get => Act.Note;
        set { if (!BypassGuard && Act.Note == (value ?? string.Empty)) return; Edit(ColumnKeys.Note, () => Set(Act.Note, value ?? string.Empty, v => Act.Note = v, nameof(Note))); }
    }

    public bool HasErrors => NumberError is not null || WorkNameError is not null || VolumeError is not null
                             || StartDateError is not null || EndDateError is not null || ActDateError is not null;

    /// <summary>Текст ячейки так, как он показан пользователю и копируется в буфер.</summary>
    public string GetCellText(string columnKey) => columnKey switch
    {
        ColumnKeys.IsSelected => CellValueParsers.FormatBool(IsSelected),
        ColumnKeys.FinalNumber => FinalNumber,
        ColumnKeys.Number => NumberText,
        ColumnKeys.Suffix => Suffix,
        ColumnKeys.ActKind => ActKind,
        ColumnKeys.WorkName => WorkName,
        ColumnKeys.Location => Location,
        ColumnKeys.Level => Level,
        ColumnKeys.Axes => Axes,
        ColumnKeys.Unit => Unit,
        ColumnKeys.Volume => VolumeText,
        ColumnKeys.StartDate => StartDateText,
        ColumnKeys.EndDate => EndDateText,
        ColumnKeys.ActDate => ActDateText,
        ColumnKeys.Status => Status,
        ColumnKeys.DesignDoc => DesignDoc,
        ColumnKeys.Note => Note,
        _ => throw new ArgumentException($"Неизвестная колонка: {columnKey}", nameof(columnKey)),
    };

    /// <summary>Ошибка проверки для ячейки или null.</summary>
    public string? GetCellError(string columnKey) => columnKey switch
    {
        ColumnKeys.Number => NumberError,
        ColumnKeys.WorkName => WorkNameError,
        ColumnKeys.Volume => VolumeError,
        ColumnKeys.StartDate => StartDateError,
        ColumnKeys.EndDate => EndDateError,
        ColumnKeys.ActDate => ActDateError,
        _ => null,
    };

    public string? GetInputError(string columnKey) => columnKey switch
    {
        ColumnKeys.Number => _numberParseError,
        ColumnKeys.Volume => _volumeParseError,
        ColumnKeys.StartDate => _startDateParseError,
        ColumnKeys.EndDate => _endDateParseError,
        ColumnKeys.ActDate => _actDateParseError,
        _ => null,
    };

    /// <summary>
    /// Записать текст в ячейку (вставка, очистка, отмена). Флажок и списки при непонятном тексте
    /// не меняются — возвращается false и причина. Числа и даты принимают любой текст: неверный
    /// подсвечивается как ошибка, а не отклоняется. Вычисляемые колонки не записываются.
    /// </summary>
    public bool TrySetCellText(string columnKey, string? text, out string? rejection)
    {
        rejection = null;
        text ??= string.Empty;
        switch (columnKey)
        {
            case ColumnKeys.IsSelected:
                if (!CellValueParsers.TryParseBool(text, out bool flag, out rejection))
                {
                    return false;
                }

                IsSelected = flag;
                return true;
            case ColumnKeys.FinalNumber:
            case ColumnKeys.DesignDoc:
                rejection = $"«{ActColumns.Get(columnKey).Header}» вычисляется и не редактируется в таблице";
                return false;
            case ColumnKeys.Number:
                NumberText = text;
                return true;
            case ColumnKeys.Suffix:
                Suffix = text;
                return true;
            case ColumnKeys.ActKind:
                if (!CellValueParsers.TryParseChoice(text, ActKinds, out string kind, out rejection))
                {
                    return false;
                }

                ActKind = kind;
                return true;
            case ColumnKeys.WorkName:
                WorkName = text;
                return true;
            case ColumnKeys.Location:
                Location = text;
                return true;
            case ColumnKeys.Level:
                Level = text;
                return true;
            case ColumnKeys.Axes:
                Axes = text;
                return true;
            case ColumnKeys.Unit:
                Unit = text;
                return true;
            case ColumnKeys.Volume:
                VolumeText = text;
                return true;
            case ColumnKeys.StartDate:
                StartDateText = text;
                return true;
            case ColumnKeys.EndDate:
                EndDateText = text;
                return true;
            case ColumnKeys.ActDate:
                ActDateText = text;
                return true;
            case ColumnKeys.Status:
                if (!CellValueParsers.TryParseChoice(text, Statuses, out string status, out rejection))
                {
                    return false;
                }

                Status = status;
                return true;
            case ColumnKeys.Note:
                Note = text;
                return true;
            default:
                throw new ArgumentException($"Неизвестная колонка: {columnKey}", nameof(columnKey));
        }
    }

    public decimal? GetNumber(string columnKey) => columnKey switch
    {
        ColumnKeys.Number => Number,
        ColumnKeys.Volume => Volume,
        _ => null,
    };

    public DateTime? GetDate(string columnKey) => columnKey switch
    {
        ColumnKeys.StartDate => StartDate,
        ColumnKeys.EndDate => EndDate,
        ColumnKeys.ActDate => ActDate,
        _ => null,
    };

    public bool GetFlag(string columnKey) => columnKey == ColumnKeys.IsSelected && IsSelected;

    IGridRow IGridRow.CloneRow() => Clone();

    internal ActRow CopyForPreview() => new(Act.CloneSnapshot(), Context)
    {
        _numberRaw = _numberRaw,
        _numberParseError = _numberParseError,
        _volumeRaw = _volumeRaw,
        _volumeParseError = _volumeParseError,
        _startDateRaw = _startDateRaw,
        _startDateParseError = _startDateParseError,
        _endDateRaw = _endDateRaw,
        _endDateParseError = _endDateParseError,
        _actDateRaw = _actDateRaw,
        _actDateParseError = _actDateParseError,
    };

    /// <summary>Безопасная копия строки: новый акт (новый Id), пустой номер, статус Черновик, без истории выпуска и подписания.</summary>
    public ActRow Clone(ActCopyOptions? options = null, ObjectCatalog? catalog = null)
    {
        var effective = (options ?? ActCopyOptions.Full).Normalized();
        return new ActRow(Act.Copy(effective, catalog), Context)
        {
            _volumeRaw = effective.VolumesAndUnits ? _volumeRaw : null,
            _volumeParseError = effective.VolumesAndUnits ? _volumeParseError : null,
            _startDateRaw = effective.Dates ? _startDateRaw : null,
            _startDateParseError = effective.Dates ? _startDateParseError : null,
            _endDateRaw = effective.Dates ? _endDateRaw : null,
            _endDateParseError = effective.Dates ? _endDateParseError : null,
            _actDateRaw = effective.Dates ? _actDateRaw : null,
            _actDateParseError = effective.Dates ? _actDateParseError : null,
            _isDirty = true,
            EditGuard = EditGuard,
            StatusTransitionHandler = StatusTransitionHandler,
        };
    }

    public string GetCommittedCellText(string columnKey) => columnKey switch
    {
        ColumnKeys.Number => _numberRaw is null ? CellValueParsers.FormatInt(Act.NumberBase) : string.Empty,
        ColumnKeys.Volume => _volumeRaw is null ? Act.Quantity?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty : string.Empty,
        ColumnKeys.StartDate => _startDateRaw is null ? CellValueParsers.FormatDate(StartDate) : string.Empty,
        ColumnKeys.EndDate => _endDateRaw is null ? CellValueParsers.FormatDate(EndDate) : string.Empty,
        ColumnKeys.ActDate => _actDateRaw is null ? CellValueParsers.FormatDate(ActDate) : string.Empty,
        _ => GetCellText(columnKey),
    };

    public GridCellState CaptureCell(string columnKey)
    {
        bool hasRaw = columnKey switch
        {
            ColumnKeys.Number => _numberRaw is not null,
            ColumnKeys.Volume => _volumeRaw is not null,
            ColumnKeys.StartDate => _startDateRaw is not null,
            ColumnKeys.EndDate => _endDateRaw is not null,
            ColumnKeys.ActDate => _actDateRaw is not null,
            _ => false,
        };
        object? typedValue = hasRaw ? null : columnKey switch
        {
            ColumnKeys.Number => Act.NumberBase,
            ColumnKeys.Volume => Act.Quantity,
            ColumnKeys.StartDate => Act.StartDate,
            ColumnKeys.EndDate => Act.EndDate,
            ColumnKeys.ActDate => Act.ActDate,
            _ => null,
        };
        return new(GetCellText(columnKey), GetCommittedCellText(columnKey), typedValue, hasRaw);
    }

    public string GetClipboardText(string columnKey) =>
        columnKey == ColumnKeys.Volume && _volumeRaw is null
            ? Act.Quantity?.ToString("G29", CellValueParsers.Ru) ?? string.Empty
            : GetCellText(columnKey);

    public void RestoreCell(string columnKey, GridCellState state) => CellReplay.Run(() =>
    {
        if ((EditGuard is not null || StatusTransitionHandler is not null) &&
            columnKey != ColumnKeys.IsSelected && Act.Status is (ActStatus.Signed or ActStatus.Cancelled))
            throw new InvalidOperationException("Редакция акта защищена от отмены и повтора.");

        var values = (Act.MarkedForGeneration, Act.NumberBase, Act.NumberSuffix, Act.ActType, Act.WorkName,
            Act.Level1, Act.Elevation, Act.Axes, Act.Unit, Act.Quantity, Act.StartDate, Act.EndDate,
            Act.ActDate, Act.Status, Act.Note);
        var inputState = (_numberRaw, _numberParseError, _volumeRaw, _volumeParseError, _startDateRaw,
            _startDateParseError, _endDateRaw, _endDateParseError, _actDateRaw, _actDateParseError, _isDirty);
        CellReplay.OnRollback(() =>
        {
            (Act.MarkedForGeneration, Act.NumberBase, Act.NumberSuffix, Act.ActType, Act.WorkName,
                Act.Level1, Act.Elevation, Act.Axes, Act.Unit, Act.Quantity, Act.StartDate, Act.EndDate,
                Act.ActDate, Act.Status, Act.Note) = values;
            (_numberRaw, _numberParseError, _volumeRaw, _volumeParseError, _startDateRaw,
                _startDateParseError, _endDateRaw, _endDateParseError, _actDateRaw, _actDateParseError, _isDirty) = inputState;
        });

        bool previous = BypassGuard;
        var sink = EditSink;
        BypassGuard = true;
        EditSink = null;
        try
        {
            string input = state.HasRawInput ? state.Text : state.Committed;
            if (!TrySetCellText(columnKey, input, out var rejection))
                throw new InvalidOperationException(rejection ?? "Не удалось восстановить значение ячейки акта.");
            if (!state.HasRawInput && columnKey == ColumnKeys.Volume && state.Value is decimal exactVolume)
                Act.Quantity = exactVolume;
            if (CaptureCell(columnKey) != state)
                throw new InvalidOperationException("Фактическое состояние ячейки акта не совпадает с ожидаемым.");
        }
        finally
        {
            BypassGuard = previous;
            EditSink = sink;
        }
    });

    /// <summary>Пометить изменённой (правки связей в редакторе акта) и обновить вычисляемые колонки.</summary>
    public void MarkDirty()
    {
        IsDirty = true;
        Refresh();
    }

    /// <summary>Обновить отображение всех значений (акт изменён не через свойства строки).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    private void Edit(string columnKey, Action apply)
    {
        var before = CaptureCell(columnKey);
        if (!BypassGuard && columnKey != ColumnKeys.IsSelected && EditGuard is { } guard)
        {
            if (!guard(this, columnKey, null))
            {
                Refresh();
                return;
            }
        }

        apply();
        var after = CaptureCell(columnKey);
        if (before == after)
        {
            return;
        }

        IsDirty = true;
        EditSink?.OnCellEdited(this, columnKey, before, after);
    }

    private void Set<T>(T current, T value, Action<T> assign, params string[] changed)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        foreach (string name in changed)
        {
            OnPropertyChanged(name);
        }
    }

    private void ApplyNumberText(string? text)
    {
        if (CellValueParsers.TryParseInt(text, out var value, out var error))
        {
            Act.NumberBase = value;
            _numberRaw = null;
            _numberParseError = null;
        }
        else
        {
            Act.NumberBase = null;
            _numberRaw = text;
            _numberParseError = error;
        }

        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(NumberText));
        OnPropertyChanged(nameof(NumberError));
        OnPropertyChanged(nameof(FinalNumber));
        OnPropertyChanged(nameof(HasErrors));
    }

    private void ApplyVolumeText(string? text)
    {
        if (CellValueParsers.TryParseDecimal(text, out var value, out var error))
        {
            Act.Quantity = value;
            _volumeRaw = null;
            _volumeParseError = null;
        }
        else
        {
            Act.Quantity = null;
            _volumeRaw = text;
            _volumeParseError = error;
        }

        OnPropertyChanged(nameof(Volume));
        OnPropertyChanged(nameof(VolumeText));
        OnPropertyChanged(nameof(VolumeError));
        OnPropertyChanged(nameof(HasErrors));
    }

    private void ApplyDateText(string? text, ref string? raw, ref string? parseError, Action<DateOnly?> assign, params string[] changed)
    {
        if (CellValueParsers.TryParseDate(text, out var value, out var error))
        {
            assign(value is { } d ? DateOnly.FromDateTime(d) : null);
            raw = null;
            parseError = null;
        }
        else
        {
            assign(null);
            raw = text;
            parseError = error;
        }

        foreach (string name in changed)
        {
            OnPropertyChanged(name);
        }

        OnPropertyChanged(nameof(ActDateError));
        OnPropertyChanged(nameof(HasErrors));
    }

    private static DateTime? ToDateTime(DateOnly? d) => d?.ToDateTime(TimeOnly.MinValue);
}
