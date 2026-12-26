using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using DocSet.Application.Common;
using DocSet.Application.Library;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Views;
using DocSet.Domain.Library;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// Раздел «Материалы» в двух контекстах:
/// <list type="bullet">
/// <item><b>Материалы объекта</b> — что используется на этом объекте: название на объекте (по смете), объектные/партийные
/// документы; общие документы карточки видны, но меняются только в общей библиотеке;</item>
/// <item><b>Общая библиотека</b> — все известные карточки DocSet с общими документами (уже добавленные материалы хранят снимки).</item>
/// </list>
/// Основной сценарий: «Материалы объекта → Добавить из общей библиотеки → поиск → выбрать».
/// </summary>
public sealed partial class MaterialsViewModel : ObservableBase
{
    private readonly ActsViewModel _acts;
    private readonly ObjectData? _data;
    private bool _isLibraryMode;
    private string _librarySearch = string.Empty;
    private string _newCardName = string.Empty;
    private string _newCardManufacturer = string.Empty;
    private string _similarInfo = string.Empty;
    private string _message = string.Empty;
    private PickItem<Material>? _selectedCandidate;

    public MaterialsViewModel(ActsViewModel acts, ObjectData? data)
    {
        _acts = acts;
        _data = data;
        if (data is not null)
        {
            data.Changed += OnDataChanged;
            data.BeforeDocumentRefreshed += OnBeforeDocumentRefreshed;
            ObjectMaterials = new RecordGridViewModel<ObjectMaterial>(acts, data.ObjectMaterials, "Материалы объекта", "DisplayName", addLabel: "Материал",
                leadingColumns: ["DisplayName", "Brand", "Manufacturer", "Docs", "Status", "Canonical", "Acts"],
                rowIdentitySelector: m => m.Id);
            if (ObjectMaterials.Filters.ByColumn["Status"] is TextFilter statusFilter)
                statusFilter.PropertyChanged += (_, _) => OnPropertyChanged(nameof(StatusFilter));
            ObjectDocuments = new RecordGridViewModel<MaterialDocument>(acts, data.ObjectDocuments, "Документы материала", "Kind", addLabel: "Документ объекта / партии",
                leadingColumns: ["Kind", "Number", "File", "FileState", "Date", "ValidUntil", "CompletenessWarning", "Scope", "UsedOnObject", "Attention", "AttentionNote"],
                rowIdentitySelector: d => d.Id)
                { CanAppendRows = () => data.CurrentObjectMaterial is not null };
            Library = new RecordGridViewModel<Material>(acts, data.LibraryMaterials, "Общая библиотека материалов", "Name", addLabel: "Карточка",
                leadingColumns: ["Name", "Brand", "Manufacturer", "Docs", "DocumentStatus"],
                rowIdentitySelector: m => m.Id);
            CardDocuments = new RecordGridViewModel<MaterialDocument>(acts, data.CardDocuments, "Общие документы карточки", "Kind", addLabel: "Общий документ",
                leadingColumns: ["Kind", "Number", "File", "FileState", "Date", "ValidUntil", "CompletenessWarning", "Attention", "AttentionNote"],
                rowIdentitySelector: d => d.Id)
                { CanAppendRows = () => data.CurrentCard is not null };
            ObjectMaterials.CurrentChanged += (_, _) =>
            {
                // Незавершённая правка ячейки документа и инспектора подтверждается до перезагрузки списка документов.
                CommitInspectorInput?.Invoke();
                ObjectDocuments.CommitPendingEdit();
                data.SelectObjectMaterial(ObjectMaterials.Current);
                OnPropertyChanged(nameof(CurrentObjectMaterialTitle));
                RefreshCommands();
                Inspector?.Refresh();
            };
            Library.CurrentChanged += (_, _) =>
            {
                CommitInspectorInput?.Invoke();
                CardDocuments.CommitPendingEdit();
                data.SelectCard(Library.Current);
                OnPropertyChanged(nameof(CurrentCardTitle));
                RefreshCommands();
                Inspector?.Refresh();
            };
            ObjectDocuments.CurrentChanged += (_, _) => RefreshCommands();
            CardDocuments.CurrentChanged += (_, _) => RefreshCommands();
            ObjectMaterials.DeleteGuard = items =>
            {
                var used = items.Where(m => data.ActCount(m) > 0).ToList();
                return used.Count == 0 || ConfirmDelete is null || ConfirmDelete(
                    "Материалы используются в актах:\n" + string.Join("\n", used.Take(10).Select(m => $"{data.Catalog.ObjectNameOf(m)}: {data.ActsUsing(m)}")) +
                    "\n\nУбрать с объекта? Ctrl+Z вернёт материал и связи с актами. Карточка общей библиотеки и её документы не удаляются.");
            };
            ObjectDocuments.DeleteGuard = items =>
            {
                if (items.Any(d => d.Scope == MaterialDocumentScope.Shared))
                {
                    Message = "Снимок общего документа сохраняется в объекте. В акте его можно просто не выбирать.";
                    return false;
                }

                return true;
            };
            // Документы и карточки объекта хранят независимые снимки.
            data.ConfirmExclude = message => ConfirmAction?.Invoke(message) ?? true;
            Library.DeleteGuard = items => ConfirmDelete is null || ConfirmDelete(
                $"Удалить карточек из общей библиотеки: {items.Count}?\n\nМатериалы и документы, уже добавленные в объекты и акты, сохранятся. До сохранения удаление можно отменить Ctrl+Z.");
        }

        AddFromLibraryCommand = new RelayCommand(AddFromLibrary, () => _data is not null && SelectedCandidate is not null);
        CreateCardCommand = new RelayCommand(CreateCard, () => _data is not null && NewCardName.Trim().Length > 0);
        AttachFileCommand = new RelayCommand(AttachFile, () => CurrentDocument is not null && CanAttachSingleMaterialFile);
        FileCommands = new(() => CurrentDocument is { FilePath: not null },
            () => CurrentDocument is { } d ? _data?.Inspect(d) : null, text => Message = text,
            folder => CurrentDocument is { } doc ? _data?.Export(doc, folder, objectContext: IsObjectMode) : null, readablePath: () =>
            {
                CommitMaterialFolderEdits();
                if (_acts.Session is not { } session || MaterialFolderSelection is not { } materialId ||
                    CurrentDocument is not { } document || System.Windows.Application.Current?.MainWindow is not { } owner)
                    return (true, null);
                return (true, MaterialFolderDialog.ResolvePath(owner, session, IsLibraryMode, materialId, _data, document.Id));
            });
        DetachFileCommand = new RelayCommand(DetachFile, () => CurrentDocument is { FilePath: not null });
        ShowObjectCommand = new RelayCommand(() =>
        {
            CommitAllWorkspaceEdits();
            _isAllDocumentsMode = false;
            _isLibraryMode = false;
            _isSelectedDocumentsTableMode = false;
            OnWorkspaceModeChanged();
        });
        EditCardCommand = new RelayCommand(EditCurrentCard, () => _data is not null && ObjectMaterials?.Current is { } m && _data.CardOf(m) is not null);
        AddSharedDocumentCommand = new RelayCommand(AddSharedDocument, () => _data is not null && (IsLibraryMode ? Library?.Current is not null : ObjectMaterials?.Current is { } m && _data.CardOf(m) is not null));
        ShowLibraryCommand = new RelayCommand(() => IsLibraryMode = true);
        InitializeWorkspaceH33();
        InitializeAttachmentReporting();
        RefreshCandidates();
        Inspector.Refresh();
    }

    public RecordGridViewModel<ObjectMaterial>? ObjectMaterials { get; }
    internal ObjectData? Data => _data;

    public IReadOnlyList<string> MaterialStatuses { get; } = ["Все", "Пусто", "В работе", "Готов", "Требует внимания"];

    public string StatusFilter
    {
        get => ObjectMaterials?.Filters.ByColumn["Status"] is TextFilter { Text.Length: > 0 } filter ? filter.Text : "Все";
        set
        {
            if (value is null) return;
            if (ObjectMaterials?.Filters.ByColumn["Status"] is not TextFilter filter) return;
            filter.Exact = true;
            filter.Text = value == "Все" ? string.Empty : value;
        }
    }

    public IReadOnlyList<Material> PublicationCards(ObjectMaterial material)
        => _data is null ? [] : _data.SimilarCards(material.DisplayName, material.LocalManufacturer)
            .Concat(_data.SearchLibrary("")).DistinctBy(m => m.Id)
            .Where(m => !m.IsArchived && (material.MaterialId == Guid.Empty || material.MaterialId == m.Id) &&
                (_data.Catalog.ObjectMaterialFor(m.Id) is not { } used || used == material)).ToList();

    public Material? ExactPublicationCard(ObjectMaterial material) => _data?.ExactCard(material.DisplayName, material.LocalManufacturer, material.LocalBrand);

    public IReadOnlyList<MaterialSnapshotChange> SnapshotChanges(ObjectMaterial material) => _data?.CompareMaterialSnapshot(material) ?? [];

    public void UpdateSnapshot(ObjectMaterial material)
    {
        if (_data?.UpdateMaterialSnapshot(material) != true) return;
        Message = "Снимок обновлён. Отмена доступна в таблице материалов объекта.";
        OnPropertyChanged(nameof(CurrentObjectMaterialTitle));
    }

    public IReadOnlyList<string> DocumentKinds => _data?.DocumentKinds ?? [];

    public IReadOnlyList<MaterialDocument> DocumentRequisites => _data?.DocumentRequisites ?? [];

    public void AddDocument(MaterialDocument requisites, string? sourcePath = null)
    {
        if (_data is null) return;
        if (!string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidOperationException("Добавление документа с файлом выполняется асинхронно с подготовкой PDF.");
        var view = IsLibraryMode ? CardDocuments : ObjectDocuments;
        var scope = IsLibraryMode ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object;
        view?.CommitPendingEdit();
        var document = _data.AddMaterialDocument(scope, requisites.Kind, requisites, null);
        view?.SelectRow(view.Table.RowOf(document), "Kind");
        Message = IsLibraryMode ? "Добавлен документ общей карточки." : "Добавлен документ объекта.";
    }

    public void PublishMaterial(ObjectMaterial material, Material? card, IReadOnlyCollection<Guid> documents)
    {
        if (_data is null) return;
        _data.PublishObjectMaterial(material, card, documents);
        Message = "Материал связан с общей библиотекой. Отмена доступна в таблице материалов объекта.";
        RefreshCandidates();
        RefreshCommands();
        OnPropertyChanged(nameof(CurrentObjectMaterialTitle));
    }

    public RecordGridViewModel<MaterialDocument>? ObjectDocuments { get; }

    public RecordGridViewModel<Material>? Library { get; }

    public RecordGridViewModel<MaterialDocument>? CardDocuments { get; }

    public string ObjectTitle => _acts.ObjectTitle;

    public bool HasObject => _data is not null;

    public string LibraryFolder => _data?.LibraryFolder ?? string.Empty;

    public bool IsLibraryMode
    {
        get => _isLibraryMode;
        set
        {
            if (_isLibraryMode == value) return;
            CommitAllWorkspaceEdits();
            if (SetField(ref _isLibraryMode, value))
            {
                if (value && _isAllDocumentsMode)
                {
                    _isAllDocumentsMode = false;
                    OnPropertyChanged(nameof(IsAllDocumentsMode));
                }
                if (_isSelectedDocumentsTableMode)
                {
                    _isSelectedDocumentsTableMode = false;
                    OnPropertyChanged(nameof(IsSelectedDocumentsTableMode));
                }
                if (!value)
                {
                    // Вернулись из общей библиотеки: общие документы карточки могли измениться.
                    CardDocuments?.CommitPendingEdit();
                    _data?.RefreshObjectDocuments();
                    ObjectMaterials?.Table.RefreshAll();
                }

                RefreshCandidates();
                OnWorkspaceModeChanged();
            }
        }
    }

    public bool IsObjectMode => !IsLibraryMode && !IsAllDocumentsMode;

    internal ObjectSession? MaterialFolderSession => _acts.Session;

    internal ObjectData? MaterialFolderData => _data;

    internal void CommitMaterialFolderEdits() => CommitAllWorkspaceEdits();

    internal Guid? MaterialFolderSelection =>
        IsLibraryMode ? Library?.Current?.Id
        : IsAllDocumentsMode ? AllObjectDocuments?.Current?.MaterialId ?? ObjectMaterials?.Current?.Id
        : ObjectMaterials?.Current?.Id;

    public string CurrentObjectMaterialTitle => ObjectMaterials?.Current is { } m && _data is not null
        ? $"Документы: {_data.Catalog.ObjectNameOf(m)} ({(_data.Catalog.ObjectCard(m) is { } card ? "снимок: " + card.Name : "только этот объект")})"
        : "Документы — выберите материал объекта";

    public string CurrentCardTitle => Library?.Current is { } c ? $"Общие документы: {c.Name}" : "Общие документы — выберите карточку";

    /// <summary>Поиск в общей библиотеке для добавления на объект: название, марка, производитель, категория.</summary>
    public string LibrarySearch
    {
        get => _librarySearch;
        set
        {
            if (SetField(ref _librarySearch, value ?? string.Empty))
            {
                RefreshCandidates();
            }
        }
    }

    public ObservableCollection<PickItem<Material>> Candidates { get; } = [];

    public PickItem<Material>? SelectedCandidate
    {
        get => _selectedCandidate;
        set
        {
            if (SetField(ref _selectedCandidate, value))
            {
                AddFromLibraryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string NewCardName
    {
        get => _newCardName;
        set
        {
            if (SetField(ref _newCardName, value ?? string.Empty))
            {
                SimilarInfo = string.Empty;
                CreateCardCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string NewCardManufacturer
    {
        get => _newCardManufacturer;
        set
        {
            if (SetField(ref _newCardManufacturer, value ?? string.Empty))
            {
                SimilarInfo = string.Empty;
            }
        }
    }

    /// <summary>Похожие карточки (защита от дублей). Повторное «Создать» создаёт карточку всё равно.</summary>
    public string SimilarInfo
    {
        get => _similarInfo;
        private set => SetField(ref _similarInfo, value);
    }

    public string Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    public RelayCommand AddFromLibraryCommand { get; }

    public RelayCommand CreateCardCommand { get; }

    public RelayCommand AttachFileCommand { get; }

    public DocumentFileCommands FileCommands { get; }

    public RelayCommand OpenFileCommand => FileCommands.Open;

    /// <summary>Убрать файл у текущего документа (запись остаётся; файл хранилища не удаляется).</summary>
    public RelayCommand DetachFileCommand { get; }

    public RelayCommand ShowObjectCommand { get; }

    public RelayCommand ShowLibraryCommand { get; }

    /// <summary>Явно перейти к правке общей карточки текущего материала.</summary>
    public RelayCommand EditCardCommand { get; }

    /// <summary>Добавить документ в общую карточку для последующих добавлений на объекты.</summary>
    public RelayCommand AddSharedDocumentCommand { get; }

    /// <summary>Выбор файла (окно задаёт диалог): null — отмена.</summary>
    public Func<string?>? PickFile { get; set; }

    public Func<string, bool>? ConfirmDelete { get; set; }

    /// <summary>Подтверждение действия, влияющего на общую библиотеку (текст → да/нет).</summary>
    public Func<string, bool>? ConfirmAction { get; set; }

    private MaterialDocument? CurrentDocument =>
        IsLibraryMode ? CardDocuments?.Current
        : IsAllDocumentsMode ? AllObjectDocuments?.Current?.Document
        : ObjectDocuments?.Current;

    /// <summary>Перешли в раздел: таблицы и подписи могли измениться в редакторе актов.</summary>
    public void OnShown()
    {
        InvalidateRecognitionCache();
        ObjectMaterials?.Table.RefreshAll();
        Library?.Table.RefreshAll();
        CardDocuments?.Table.RefreshAll();
        ObjectDocuments?.Table.RefreshAll();
        if (IsAllDocumentsMode)
            EnsureAllObjectDocumentsReady(forceRebuild: true);
        else
            RefreshAllDocsSummaryCounts();
        RefreshCandidates();
        OnPropertyChanged(nameof(ObjectTitle));
        RefreshCommands();
        Inspector.Refresh();
    }

    public void Detach()
    {
        _detached = true;
        CancelAutomaticRecognition();
        if (_data is not null)
        {
            _data.Changed -= OnDataChanged;
            _data.BeforeDocumentRefreshed -= OnBeforeDocumentRefreshed;
        }
        ObjectMaterials?.Detach();
        ObjectDocuments?.Detach();
        AllObjectDocuments?.Detach();
        Library?.Detach();
        CardDocuments?.Detach();
    }

    private void OnBeforeDocumentRefreshed(MaterialDocument document) =>
        InvalidateRecognitionCacheFor(document.Id);

    private bool _dataChangedRefreshPending;

    private void OnDataChanged(object? sender, EventArgs e)
    {
        ObjectMaterials?.RefreshActiveFiltersSoon();
        if (IsAllDocumentsMode && _data is not null)
        {
            AllObjectDocuments?.RefreshActiveFiltersSoon();
        }
        if (_dataChangedRefreshPending || _detached) return;
        _dataChangedRefreshPending = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () =>
            {
                _dataChangedRefreshPending = false;
                if (_detached) return;
                OnPropertyChanged(nameof(CurrentObjectMaterialTitle));
                FileCommands.Refresh();
                DetachFileCommand.RaiseCanExecuteChanged();
                if (IsAllDocumentsMode && AllObjectDocuments is not null &&
                    (AllDocsQuickFilter != AllObjectDocumentsQuickFilter.All || AllObjectDocuments.ActiveFilterCount > 0))
                {
                    AllObjectDocuments.RefreshExtraFilter();
                }
                RefreshAllDocsSummaryCounts();
                Inspector?.Refresh();
            });
    }

    public void AddObjectMaterialsFromText(string text)
    {
        if (_data is null) return;
        var added = _data.AddObjectMaterialsFromText(text);
        Message = $"Добавлено материалов объекта: {added.Count}";
        _acts.RefreshCounts();
        if (added.FirstOrDefault() is { } first)
            ObjectMaterials?.SelectRow(ObjectMaterials.Table.RowOf(first), "DisplayName");
    }

    public void RefreshCommands()
    {
        AttachFileCommand.RaiseCanExecuteChanged();
        FileCommands.Refresh();
        DetachFileCommand.RaiseCanExecuteChanged();
        EditCardCommand.RaiseCanExecuteChanged();
        AddSharedDocumentCommand.RaiseCanExecuteChanged();
        OpenSelectedDocumentsTableCommand?.RaiseCanExecuteChanged();
        JumpToMaterialFromAllDocumentsCommand?.RaiseCanExecuteChanged();
        ReturnToAllDocumentsCommand?.RaiseCanExecuteChanged();
        RaiseBatchCommandsChanged();
    }

    /// <summary>Перейти в «Общую библиотеку» на карточке текущего материала объекта.</summary>
    public bool EditCurrentCardCore()
    {
        if (_data is null || ObjectMaterials?.Current is not { } om || _data.CardOf(om) is not { } card || Library is null)
        {
            return false;
        }

        ObjectDocuments?.CommitPendingEdit();
        IsLibraryMode = true;
        Library.SelectRow(Library.Table.RowOf(card), "Name");
        Message = $"Общая карточка «{card.Name}»: изменения не затронут материалы, уже добавленные в объекты. «Материалы объекта» — вернуться.";
        return true;
    }

    private void EditCurrentCard() => EditCurrentCardCore();

    private void AddSharedDocument()
    {
        if (_data is null || CardDocuments is null)
        {
            return;
        }

        if (!IsLibraryMode)
        {
            if (ObjectMaterials?.Current is not { } om || _data.CardOf(om) is not { } card)
            {
                return;
            }

            if (ConfirmAction is { } confirm && !confirm(
                    $"Добавить общий документ в карточку «{card.Name}»?\n\nДокумент будет доступен при последующем добавлении карточки на объект. " +
                    "Документ только этой партии/поставки добавляйте кнопкой «Документ объекта / партии»."))
            {
                return;
            }

            EditCurrentCardCore();
        }

        if (Library?.Current is null)
        {
            return;
        }

        CardDocuments.AddRowCommand.Execute(null);
        Message = $"Новый общий документ карточки «{Library.Current.Name}» — заполните тип, номер, дату; «Файл…» — прикрепить PDF.";
    }

    private void RefreshCandidates()
    {
        Candidates.Clear();
        if (_data is null)
        {
            return;
        }

        foreach (var m in _data.SearchLibrary(LibrarySearch).Take(80))
        {
            var om = _data.Catalog.ObjectMaterialFor(m.Id);
            string hint = string.Join(" · ", new[] { m.Brand, m.Manufacturer, m.Category, $"документов: {m.Documents.Count}", om is null ? string.Empty : "уже на объекте: " + _data.Catalog.ObjectNameOf(om) }
                .Where(s => s.Length > 0));
            Candidates.Add(new PickItem<Material>(m, m.Name, hint));
        }

        SelectedCandidate = Candidates.FirstOrDefault(c => _data.Catalog.ObjectMaterialFor(c.Value.Id) is null) ?? Candidates.FirstOrDefault();
    }

    private void AddFromLibrary()
    {
        if (_data is null || SelectedCandidate?.Value is not { } card)
        {
            return;
        }

        bool already = _data.Catalog.ObjectMaterialFor(card.Id) is not null;
        var om = _data.AddToObject(card);
        Message = already
            ? $"«{card.Name}» уже есть на объекте — материал не дублируется"
            : $"Добавлен на объект: «{card.Name}». Название на объекте = название карточки; при необходимости замените его «по смете» в таблице (карточка не изменится).";
        RefreshCandidates();
        _acts.RefreshCounts();
        ObjectMaterials?.SelectRow(ObjectMaterials.Table.RowOf(om), "DisplayName");
    }

    private void CreateCard()
    {
        if (_data is null)
        {
            return;
        }

        if (_data.ExactCard(NewCardName, NewCardManufacturer, "") is { } existing)
        {
            LibrarySearch = NewCardName;
            SelectedCandidate = Candidates.FirstOrDefault(c => c.Value.Id == existing.Id);
            SimilarInfo = $"Карточка «{existing.Name}» уже существует{(existing.IsArchived ? " и находится в архиве" : "")}.";
            return;
        }
        var similar = _data.SimilarCards(NewCardName, NewCardManufacturer);
        if (similar.Count > 0 && SimilarInfo.Length == 0)
        {
            SimilarInfo = "Похожие карточки уже есть — возможно, это тот же материал:\n" + string.Join("\n", similar.Take(8).Select(m => "• " + m.Name + (m.Manufacturer.Length > 0 ? " (" + m.Manufacturer + ")" : string.Empty))) +
                          "\nВыберите её в поиске выше или нажмите «Создать» ещё раз.";
            LibrarySearch = NewCardName;
            return;
        }

        var card = _data.CreateCard(NewCardName, NewCardManufacturer);
        ObjectMaterial? added = IsObjectMode ? _data.AddToObject(card) : null;

        Message = IsObjectMode ? $"Создана карточка «{card.Name}» и добавлена на объект" : $"Создана карточка «{card.Name}»";
        NewCardName = string.Empty;
        NewCardManufacturer = string.Empty;
        SimilarInfo = string.Empty;
        RefreshCandidates();
        _acts.RefreshCounts();
        if (added is not null)
        {
            ObjectMaterials?.SelectRow(ObjectMaterials.Table.RowOf(added), "DisplayName");
        }
        else
        {
            Library?.SelectRow(Library.Table.RowOf(card), "Name");
        }
    }

    private async void AttachFile()
    {
        if (CurrentDocument is not { } document || PickFile?.Invoke() is not { } path)
        {
            return;
        }

        if (!IsLibraryMode && document.Scope == MaterialDocumentScope.Shared)
        {
            Message = "Снимок общего документа редактируется в общей библиотеке.";
            return;
        }

        await AttachFileFromDiskAsync(path, document);
    }

    /// <summary>Убрать файл у текущего документа.</summary>
    public void DetachFile()
    {
        if (_data is null || CurrentDocument is not { FilePath: not null } doc)
        {
            return;
        }

        string shared = doc.Scope == MaterialDocumentScope.Shared ? " Снимки документов в других объектах не изменятся." : string.Empty;
        if (ConfirmAction is { } confirm && !confirm($"Убрать файл у документа «{DocSet.Domain.Acts.Aosr.AosrProjection.MaterialDocumentText(doc)}»?{shared}\n\nЗапись документа останется; сам файл в хранилище не удаляется."))
        {
            return;
        }

        _recognitionJobs.GetValueOrDefault(doc.Id)?.Cancel();
        _data.DetachFile(doc);
        Message = "Файл убран у документа";
        RefreshCommands();
        _acts.RefreshCounts();
    }
}
