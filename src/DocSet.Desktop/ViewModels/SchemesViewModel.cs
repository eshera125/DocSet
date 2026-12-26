using DocSet.Application.Acts;
using DocSet.Application.Grid;
using DocSet.Application.Library;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// Раздел «Схемы»: библиотека исполнительных схем открытого объекта в Excel-подобной таблице.
/// Схема независима от актов (ObjectSite → Схема ↔ Акт); связи задаются в редакторе АОСР, здесь — только видны.
/// Таблица работает прямо с редактором библиотеки (<see cref="SchemeLibrary.Editor"/>), поэтому модель
/// создаётся на каждый открытый объект. Сохранение общее с актами (одна транзакция): Ctrl+S здесь сохраняет и акты.
/// </summary>
public sealed class SchemesViewModel : GridViewModel<SchemeRow>
{
    private readonly ActsViewModel _acts;

    public SchemesViewModel(ActsViewModel acts, SchemeLibrary? library)
        : base(library?.Editor ?? EmptyEditor(), new GridFilterSet(SchemeColumns.Set), SchemeColumnKeys.Title, frozenColumnCount: 0)
    {
        _acts = acts;
        Library = library;
        FileCommands = new(() => _current?.Document.FilePath is not null,
            () => _current is { } row ? _acts.Data?.Inspect(row.Document) : null, text => StatusMessage = text,
            folder => _current is { } row ? _acts.Data?.Export(row.Document, folder) : null);
        DetachFileCommand = new(() =>
        {
            if (_current is { } row) _acts.Data?.DetachFile(row.Document);
        }, () => _current?.Document.FilePath is not null);
        Editor.HistoryChanged += (_, _) => RefreshFileCommands();
        _acts.PropertyChanged += OnActsChanged;
        RefreshCounts();
    }

    /// <summary>Библиотека схем открытого объекта (null — объект не открыт).</summary>
    public SchemeLibrary? Library { get; }

    public IReadOnlyList<ActRow> ActsForLinking => _acts.ActsForLinking;

    public IReadOnlyList<Guid> SelectedSchemes()
    {
        var selected = Rows(Snapshot().SelectedRows).Select(row => row.DocumentId).ToArray();
        return selected.Length == 0 && _current is not null ? [_current.DocumentId] : selected;
    }

    public void LinkSelectedSchemes(IReadOnlyList<ActRow> acts, IReadOnlyList<Guid> schemes)
    {
        RunTimed("Связать схемы с актами", () =>
        {
            int count = _acts.LinkSupportingDocuments(acts, schemes);
            return $"Создано связей: {count}. Ctrl+Z — отменить.";
        });
    }

    public string ObjectTitle => _acts.ObjectTitle;

    public string ObjectSubtitle => Library is null ? string.Empty : $"Библиотека исполнительных схем объекта · схем: {TotalCount:N0}";

    private SchemeRow? _current;

    /// <summary>Выбор файла схемы (задаёт окно).</summary>
    public Func<string?>? PickFile { get; set; }

    /// <summary>Прикрепить файл к текущей схеме (копия в папку объекта; исходный файл не меняется).</summary>
    public Mvvm.RelayCommand? AttachFileCommand => _attach ??= new Mvvm.RelayCommand(() =>
    {
        if (_current is { } row && _acts.Data is { } data && PickFile?.Invoke() is { } path)
        {
            try
            {
                data.AttachFile(row.Document, path);
                row.RefreshAll();
                RefreshFileCommands();
                StatusMessage = $"Файл «{System.IO.Path.GetFileName(path)}» прикреплён к схеме {row.Number}";
                RefreshCounts();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                StatusMessage = "Файл не прикреплён: " + ex.Message;
            }
        }
    });

    /// <summary>Открыть прикреплённый файл схемы в приложении системы.</summary>
    public Mvvm.RelayCommand OpenFileCommand => FileCommands.Open;
    public Mvvm.RelayCommand DetachFileCommand { get; }
    public DocumentFileCommands FileCommands { get; }

    private void RefreshFileCommands()
    {
        FileCommands.Refresh();
        DetachFileCommand.RaiseCanExecuteChanged();
    }

    private Mvvm.RelayCommand? _attach;

    public override void OnCurrentRowChanged(object? row)
    {
        _current = row as SchemeRow;
        RefreshFileCommands();
    }

    /// <summary>Подтверждение удаления схем, связанных с актами (текст вопроса → да/нет).</summary>
    public Func<string, bool>? ConfirmDeleteLinked { get; set; }

    protected override bool CanSave => Library is not null && HasUnsavedChanges;

    /// <summary>Объект закрыт: отписаться от экрана актов.</summary>
    public void Detach() => _acts.PropertyChanged -= OnActsChanged;

    /// <summary>Перешли в раздел: связи могли измениться в редакторе актов.</summary>
    public void OnShown()
    {
        Library?.RefreshLinks();
        if (Library is not null) foreach (var row in Library.Rows) row.RefreshAll();
        RefreshCounts();
        OnPropertyChanged(nameof(ObjectTitle));
    }

    /// <summary>Сохранить объект (схемы и акты одной транзакцией).</summary>
    public override bool Save()
    {
        if (Library is null)
        {
            return false;
        }

        Surface?.CommitEdit();
        bool ok = _acts.Save();
        StatusMessage = _acts.StatusMessage;
        RefreshCounts();
        return ok;
    }

    /// <summary>Несохранённое — общее для объекта (схемы и акты): индикатор и счётчик берутся из сохранения объекта.</summary>
    protected override void UpdateUnsaved(int dirtyRows)
    {
        _acts.RefreshCounts();
        SyncFromActs();
        OnPropertyChanged(nameof(ObjectSubtitle));
    }

    private void OnActsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActsViewModel.HasUnsavedChanges) or nameof(ActsViewModel.DirtyCount))
        {
            SyncFromActs();
        }
    }

    private void SyncFromActs()
    {
        DirtyCount = _acts.DirtyCount;
        HasUnsavedChanges = Library is not null && _acts.HasUnsavedChanges;
    }

    protected override bool ConfirmDelete(IReadOnlyList<SchemeRow> rows)
    {
        if (Library is null)
        {
            return false;
        }

        var linked = rows.Where(r => Library.LinkCount(r.DocumentId) > 0).ToList();
        if (linked.Count == 0 || SuppressDialogs || ConfirmDeleteLinked is null)
        {
            return true;
        }

        var lines = linked.Take(10).Select(r => $"{r.InAct}: акты {Library.LinkedActs(r.DocumentId)}");
        string more = linked.Count > 10 ? $"\n… и ещё {linked.Count - 10}" : string.Empty;
        return ConfirmDeleteLinked(
            "Схемы используются в актах:\n" + string.Join("\n", lines) + more +
            "\n\nУдалить схемы из библиотеки? Связи с актами будут сняты при сохранении (Ctrl+Z — вернуть до сохранения).");
    }

    private static SchemeGridEditor EmptyEditor()
        => new(() => throw new InvalidOperationException("Объект не открыт"), () => 1);
}
