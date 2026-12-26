using System.Globalization;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

/// <summary>Ключи колонок таблицы «Схемы» (совпадают с SortMemberPath колонок DataGrid).</summary>
public static class SchemeColumnKeys
{
    public const string TypeText = nameof(TypeText);
    public const string Number = nameof(Number);
    public const string Title = nameof(Title);
    public const string Date = nameof(Date);
    public const string Sheets = nameof(Sheets);
    public const string Issuer = nameof(Issuer);
    public const string InAct = nameof(InAct);
    public const string LinkedActs = nameof(LinkedActs);
    public const string FileState = nameof(FileState);
    public const string File = nameof(File);
}

/// <summary>
/// Колонки библиотеки исполнительных схем — поля legacy <c>т_Схемы</c>: id, Тип документа, № документа,
/// Название документа, Дата, Число листов, Организация. «Как в акте» и «Акты» вычисляются.
/// </summary>
public static class SchemeColumns
{
    public const string DefaultType = "Исполнительная схема";

    public static GridColumnSet Set { get; } = new(
    [
        new GridColumn(SchemeColumnKeys.TypeText, "Тип документа", CellKind.Text),
        new GridColumn(SchemeColumnKeys.Number, "№ документа", CellKind.Text),
        new GridColumn(SchemeColumnKeys.Title, "Название документа", CellKind.Text),
        new GridColumn(SchemeColumnKeys.Date, "Дата", CellKind.Date),
        new GridColumn(SchemeColumnKeys.Sheets, "Листов", CellKind.Integer),
        new GridColumn(SchemeColumnKeys.Issuer, "Организация", CellKind.Text),
        new GridColumn(SchemeColumnKeys.LinkedActs, "Акты", CellKind.Text, IsEditable: false),
        new GridColumn(SchemeColumnKeys.FileState, "Файл на диске", CellKind.Text, IsEditable: false),
        new GridColumn(SchemeColumnKeys.File, "Файл", CellKind.Text, IsEditable: false),
        new GridColumn(SchemeColumnKeys.InAct, "Как в акте", CellKind.Text, IsEditable: false),
    ]);
}

/// <summary>
/// Строка библиотеки исполнительных схем поверх доменного <see cref="SupportingDocument"/> (вид — схема).
/// Схема живёт в библиотеке объекта независимо от актов; связанные акты показываются, но не хранятся в схеме.
/// Неверный ввод даты и числа листов не отбрасывается: текст остаётся в строке и подсвечивается.
/// </summary>
public sealed class SchemeRow : ObservableBase, IGridRow
{
    private static long s_nextId;

    private string? _dateRaw;
    private string? _dateError;
    private string? _sheetsRaw;
    private string? _sheetsError;
    private bool _isDirty;

    private readonly Func<SupportingDocument, string>? _fileState;

    public string FileState => _fileState?.Invoke(Document) ?? (Document.FilePath is null ? "нет файла" : "не проверен");

    public SchemeRow(SupportingDocument document, Func<Guid, string>? linkedActs = null, Func<SupportingDocument, string>? fileState = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _fileState = fileState;
        LinkedActsOf = linkedActs ?? (_ => string.Empty);
        Id = Interlocked.Increment(ref s_nextId);
    }

    public SupportingDocument Document { get; }

    public Guid DocumentId => Document.Id;

    /// <summary>Номера актов, ссылающихся на схему (вычисляется по текущим актам объекта).</summary>
    public Func<Guid, string> LinkedActsOf { get; set; }

    public long Id { get; }

    public bool IsDirty
    {
        get => _isDirty;
        set => SetField(ref _isDirty, value);
    }

    public IGridEditSink? EditSink { get; set; }

    public int? LegacyId => Document.LegacyId;

    public string LegacyIdText => Document.LegacyId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string TypeText
    {
        get => Document.TypeText;
        set => Edit(SchemeColumnKeys.TypeText, () => Document.TypeText = value ?? string.Empty);
    }

    public string Number
    {
        get => Document.Number;
        set => Edit(SchemeColumnKeys.Number, () => Document.Number = value ?? string.Empty);
    }

    public string Title
    {
        get => Document.Title;
        set => Edit(SchemeColumnKeys.Title, () => Document.Title = value ?? string.Empty);
    }

    public DateTime? Date => Document.Date?.ToDateTime(TimeOnly.MinValue);

    public string DateText
    {
        get => _dateRaw ?? CellValueParsers.FormatDate(Date);
        set => Edit(SchemeColumnKeys.Date, () =>
        {
            if (CellValueParsers.TryParseDate(value, out var d, out var error))
            {
                Document.Date = d is { } x ? DateOnly.FromDateTime(x) : null;
                _dateRaw = null;
                _dateError = null;
            }
            else
            {
                Document.Date = null;
                _dateRaw = value;
                _dateError = error;
            }
        });
    }

    public string? DateError => _dateError;

    public string SheetsText
    {
        get => _sheetsRaw ?? CellValueParsers.FormatInt(Document.SheetCount);
        set => Edit(SchemeColumnKeys.Sheets, () =>
        {
            if (CellValueParsers.TryParseInt(value, out var n, out var error) && n is not <= 0)
            {
                Document.SheetCount = n;
                _sheetsRaw = null;
                _sheetsError = null;
            }
            else
            {
                Document.SheetCount = null;
                _sheetsRaw = value;
                _sheetsError = error ?? "Число листов должно быть больше нуля";
            }
        });
    }

    public string? SheetsError => _sheetsError;

    public string Issuer
    {
        get => Document.Issuer;
        set => Edit(SchemeColumnKeys.Issuer, () => Document.Issuer = value ?? string.Empty);
    }

    /// <summary>Как схема печатается в п. 4 и в приложениях АОСР (правило legacy т_Схемы.Сведено.3).</summary>
    public string InAct => AosrProjection.SupportingText(Document, false);

    public string LinkedActs => LinkedActsOf(Document.Id);

    /// <summary>Имя файла схемы для просмотра и экспорта.</summary>
    public string File => Document.FilePath is null ? string.Empty : ObjectData.FileName(Document);

    public bool HasErrors => _dateError is not null || _sheetsError is not null;

    public string GetCellText(string columnKey) => columnKey switch
    {
        SchemeColumnKeys.TypeText => TypeText,
        SchemeColumnKeys.Number => Number,
        SchemeColumnKeys.Title => Title,
        SchemeColumnKeys.Date => DateText,
        SchemeColumnKeys.Sheets => SheetsText,
        SchemeColumnKeys.Issuer => Issuer,
        SchemeColumnKeys.InAct => InAct,
        SchemeColumnKeys.LinkedActs => LinkedActs,
        SchemeColumnKeys.FileState => FileState,
        SchemeColumnKeys.File => File,
        _ => throw new ArgumentException($"Неизвестная колонка: {columnKey}", nameof(columnKey)),
    };

    public string? GetCellError(string columnKey) => columnKey switch
    {
        SchemeColumnKeys.Date => _dateError,
        SchemeColumnKeys.Sheets => _sheetsError,
        _ => null,
    };

    public string? GetInputError(string columnKey) => GetCellError(columnKey);

    public string GetCommittedCellText(string columnKey) => columnKey switch
    {
        SchemeColumnKeys.Date => _dateRaw is null ? CellValueParsers.FormatDate(Date) : string.Empty,
        SchemeColumnKeys.Sheets => _sheetsRaw is null ? CellValueParsers.FormatInt(Document.SheetCount) : string.Empty,
        _ => GetCellText(columnKey),
    };

    public GridCellState CaptureCell(string columnKey)
    {
        bool hasRaw = columnKey switch
        {
            SchemeColumnKeys.Date => _dateRaw is not null,
            SchemeColumnKeys.Sheets => _sheetsRaw is not null,
            _ => false,
        };
        return new(GetCellText(columnKey), GetCommittedCellText(columnKey), null, hasRaw);
    }

    public void RestoreCell(string columnKey, GridCellState state) => CellReplay.Run(() =>
    {
        if (CaptureCell(columnKey) == state) return;

        var values = (Document.TypeText, Document.Number, Document.Title, Document.Date, Document.SheetCount, Document.Issuer);
        var inputState = (_dateRaw, _dateError, _sheetsRaw, _sheetsError, _isDirty);
        CellReplay.OnRollback(() =>
        {
            (Document.TypeText, Document.Number, Document.Title, Document.Date, Document.SheetCount, Document.Issuer) = values;
            (_dateRaw, _dateError, _sheetsRaw, _sheetsError, _isDirty) = inputState;
        });

        var sink = EditSink;
        EditSink = null;
        try
        {
            if (!TrySetCellText(columnKey, state.HasRawInput ? state.Text : state.Committed, out var rejection))
                throw new InvalidOperationException(rejection ?? "Не удалось восстановить значение ячейки схемы.");
            if (CaptureCell(columnKey) != state)
                throw new InvalidOperationException("Фактическое состояние ячейки схемы не совпадает с ожидаемым.");
        }
        finally
        {
            EditSink = sink;
        }
    });

    public bool TrySetCellText(string columnKey, string? text, out string? rejection)
    {
        rejection = null;
        text ??= string.Empty;
        switch (columnKey)
        {
            case SchemeColumnKeys.TypeText:
                TypeText = text;
                return true;
            case SchemeColumnKeys.Number:
                Number = text;
                return true;
            case SchemeColumnKeys.Title:
                Title = text;
                return true;
            case SchemeColumnKeys.Date:
                DateText = text;
                return true;
            case SchemeColumnKeys.Sheets:
                SheetsText = text;
                return true;
            case SchemeColumnKeys.Issuer:
                Issuer = text;
                return true;
            case SchemeColumnKeys.InAct:
            case SchemeColumnKeys.LinkedActs:
            case SchemeColumnKeys.FileState:
            case SchemeColumnKeys.File:
                rejection = $"«{SchemeColumns.Set.Get(columnKey).Header}» вычисляется и не редактируется";
                return false;
            default:
                throw new ArgumentException($"Неизвестная колонка: {columnKey}", nameof(columnKey));
        }
    }

    public decimal? GetNumber(string columnKey) => columnKey switch
    {
        SchemeColumnKeys.Sheets => Document.SheetCount,
        _ => null,
    };

    public DateTime? GetDate(string columnKey) => columnKey == SchemeColumnKeys.Date ? Date : null;

    public bool GetFlag(string columnKey) => false;

    /// <summary>Копия схемы: новый документ библиотеки (новый Id, id legacy — при сохранении). Связи с актами не копируются.</summary>
    public SchemeRow Clone() => new(
        new SupportingDocument
        {
            ObjectId = Document.ObjectId,
            Kind = Document.Kind,
            TypeText = Document.TypeText,
            Number = Document.Number,
            Date = Document.Date,
            Title = Document.Title,
            SheetCount = Document.SheetCount,
            Issuer = Document.Issuer,
            FilePath = Document.FilePath,
            FileHash = Document.FileHash,
            Note = Document.Note,
        },
        LinkedActsOf, _fileState)
    {
        _dateRaw = _dateRaw,
        _dateError = _dateError,
        _sheetsRaw = _sheetsRaw,
        _sheetsError = _sheetsError,
        _isDirty = true,
    };

    IGridRow IGridRow.CloneRow() => Clone();

    /// <summary>Обновить вычисляемые колонки (изменились связи актов).</summary>
    public void RefreshLinks() => OnPropertyChanged(nameof(LinkedActs));

    /// <summary>Обновить отображение всех значений.</summary>
    public void RefreshAll() => OnPropertyChanged(string.Empty);

    private void Edit(string columnKey, Action apply)
    {
        var before = CaptureCell(columnKey);
        apply();
        var after = CaptureCell(columnKey);
        if (before == after)
        {
            return;
        }

        IsDirty = true;
        OnPropertyChanged(string.Empty);
        EditSink?.OnCellEdited(this, columnKey, before, after);
    }
}

/// <summary>Таблица библиотеки схем на общем ядре таблиц: новая схема получает id legacy = max + 1.</summary>
public sealed class SchemeGridEditor(Func<SchemeRow> newRow, Func<int> nextLegacyId)
    : GridEditor<SchemeRow>(SchemeColumns.Set, newRow)
{
    protected override SchemeRow PreviewRow(SchemeRow row) => row.Clone();

    protected override void InitializeAddedRow(SchemeRow row)
    {
        int max = Rows.Select(r => r.LegacyId ?? 0).DefaultIfEmpty(0).Max();
        row.Document.LegacyId = Math.Max(max + 1, nextLegacyId());
        row.RefreshAll();
    }
}
