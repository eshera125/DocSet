using System.IO;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Desktop.ViewModels;

/// <summary>Режим рабочей области раздела «Материалы» (H.3.3 §2–§4).</summary>
public enum MaterialsWorkspaceMode
{
    ObjectRegistry,
    SelectedDocuments,
    AllObjectDocuments,
    SharedLibrary,
}

public sealed partial class MaterialsViewModel
{
    private bool _isAllDocumentsMode;
    private bool _isSelectedDocumentsTableMode;
    private AllObjectDocumentsQuickFilter _allDocsQuickFilter = AllObjectDocumentsQuickFilter.All;
    private (Guid MaterialId, Guid DocumentId, AllObjectDocumentsQuickFilter Filter, string Search)? _returnToAllDocsContext;
    private int _allDocsTotalCount;
    private int _allDocsMissingFilesCount;
    private int _allDocsExpiredCount;
    private int _allDocsNeedsReviewCount;
    private int _allDocsSharedCount;

    private readonly Dictionary<Guid, string> _recognitionStatusCache = [];
    private HashSet<Guid>? _knownRecognitionDocumentIds;
    private bool _recognitionCacheDirty = true;

    public RecordGridViewModel<ObjectDocumentEntry>? AllObjectDocuments { get; private set; }

    public MaterialInspectorViewModel Inspector { get; private set; } = null!;

    public bool IsAllDocumentsMode
    {
        get => _isAllDocumentsMode;
        set
        {
            if (_isAllDocumentsMode == value) return;
            CommitAllWorkspaceEdits();
            if (SetField(ref _isAllDocumentsMode, value))
            {
                if (value)
                {
                    if (_isLibraryMode)
                    {
                        _isLibraryMode = false;
                        OnPropertyChanged(nameof(IsLibraryMode));
                    }
                    if (_isSelectedDocumentsTableMode)
                    {
                        _isSelectedDocumentsTableMode = false;
                        OnPropertyChanged(nameof(IsSelectedDocumentsTableMode));
                    }
                    EnsureAllObjectDocumentsReady();
                }
                OnWorkspaceModeChanged();
            }
        }
    }

    /// <summary>Режим 2: полноширинная таблица документов выбранного материала (объектного или карточки библиотеки).</summary>
    public bool IsSelectedDocumentsTableMode
    {
        get => _isSelectedDocumentsTableMode;
        set
        {
            if (_isSelectedDocumentsTableMode == value) return;
            CommitAllWorkspaceEdits();
            if (SetField(ref _isSelectedDocumentsTableMode, value))
            {
                if (value && _isAllDocumentsMode)
                {
                    _isAllDocumentsMode = false;
                    OnPropertyChanged(nameof(IsAllDocumentsMode));
                }
                OnWorkspaceModeChanged();
            }
        }
    }

    public MaterialsWorkspaceMode ActiveMode =>
        _isSelectedDocumentsTableMode ? MaterialsWorkspaceMode.SelectedDocuments
        : _isAllDocumentsMode ? MaterialsWorkspaceMode.AllObjectDocuments
        : _isLibraryMode ? MaterialsWorkspaceMode.SharedLibrary
        : MaterialsWorkspaceMode.ObjectRegistry;

    public bool IsObjectRegistryVisible => !IsLibraryMode && !IsAllDocumentsMode && !IsSelectedDocumentsTableMode;
    public bool IsSelectedObjectDocumentsVisible => !IsLibraryMode && !IsAllDocumentsMode && IsSelectedDocumentsTableMode;
    public bool IsAllDocumentsVisible => IsAllDocumentsMode;
    public bool IsLibraryRegistryVisible => IsLibraryMode && !IsSelectedDocumentsTableMode;
    public bool IsSelectedLibraryDocumentsVisible => IsLibraryMode && IsSelectedDocumentsTableMode;

    public bool CanReturnToAllDocuments => _returnToAllDocsContext is not null && !IsAllDocumentsMode;

    public string ReturnToAllDocumentsLabel => _returnToAllDocsContext is not null
        ? "← Вернуться к «Все документы объекта»"
        : string.Empty;

    public AllObjectDocumentsQuickFilter AllDocsQuickFilter
    {
        get => _allDocsQuickFilter;
        set
        {
            if (!SetField(ref _allDocsQuickFilter, value)) return;
            OnPropertyChanged(nameof(IsAllDocsFilterAll));
            OnPropertyChanged(nameof(IsAllDocsFilterMissingFiles));
            OnPropertyChanged(nameof(IsAllDocsFilterExpired));
            OnPropertyChanged(nameof(IsAllDocsFilterNeedsReview));
            OnPropertyChanged(nameof(IsAllDocsFilterShared));
            AllObjectDocuments?.RefreshExtraFilter();
        }
    }

    public bool IsAllDocsFilterAll => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.All;
    public bool IsAllDocsFilterMissingFiles => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.MissingFiles;
    public bool IsAllDocsFilterExpired => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.Expired;
    public bool IsAllDocsFilterNeedsReview => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.NeedsReview;
    public bool IsAllDocsFilterShared => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.FromSharedLibrary;

    public int AllDocsTotalCount { get => _allDocsTotalCount; private set => SetField(ref _allDocsTotalCount, value); }
    public int AllDocsMissingFilesCount { get => _allDocsMissingFilesCount; private set => SetField(ref _allDocsMissingFilesCount, value); }
    public int AllDocsExpiredCount { get => _allDocsExpiredCount; private set => SetField(ref _allDocsExpiredCount, value); }
    public int AllDocsNeedsReviewCount { get => _allDocsNeedsReviewCount; private set => SetField(ref _allDocsNeedsReviewCount, value); }
    public int AllDocsSharedCount { get => _allDocsSharedCount; private set => SetField(ref _allDocsSharedCount, value); }

    public int ObjectAttentionMaterialsCount => _data?.Catalog.ObjectMaterials.Count(m => m.NeedsAttention) ?? 0;

    public RelayCommand ShowAllDocumentsCommand { get; private set; } = null!;
    public RelayCommand OpenSelectedDocumentsTableCommand { get; private set; } = null!;
    public RelayCommand CloseSelectedDocumentsTableCommand { get; private set; } = null!;
    public RelayCommand JumpToMaterialFromAllDocumentsCommand { get; private set; } = null!;
    public RelayCommand ReturnToAllDocumentsCommand { get; private set; } = null!;
    public RelayCommand SetAllDocsFilterCommand { get; private set; } = null!;

    // Пакетные операции по отмеченным флажками (☑) записям
    public RelayCommand BatchMarkMaterialsReadyCommand { get; private set; } = null!;
    public RelayCommand BatchSetMaterialsAttentionCommand { get; private set; } = null!;
    public RelayCommand BatchClearMaterialsAttentionCommand { get; private set; } = null!;
    public RelayCommand BatchDeleteMarkedMaterialsCommand { get; private set; } = null!;
    public RelayCommand BatchSetDocsAttentionCommand { get; private set; } = null!;
    public RelayCommand BatchClearDocsAttentionCommand { get; private set; } = null!;
    public RelayCommand BatchSetDocsUsedCommand { get; private set; } = null!;
    public RelayCommand BatchExcludeDocsUsedCommand { get; private set; } = null!;
    public RelayCommand BatchAddLibraryToObjectCommand { get; private set; } = null!;
    public RelayCommand BatchArchiveLibraryCommand { get; private set; } = null!;

    /// <summary>Вызывается перед переключением режима/материала для фиксации активного поля ввода инспектора.</summary>
    public Action? CommitInspectorInput { get; set; }

    private void InitializeWorkspaceH33()
    {
        Inspector = new MaterialInspectorViewModel(this);

        if (_data is not null)
        {
            _data.RecognitionStatusProvider = GetRecognitionStatusLabel;

            AllObjectDocuments = new RecordGridViewModel<ObjectDocumentEntry>(
                _acts,
                _data.AllObjectDocuments,
                "Все документы объекта",
                "Number",
                addLabel: "Документ",
                canAdd: false,
                leadingColumns:
                [
                    "MaterialName", "Kind", "Number", "Date", "ValidFrom", "ValidUntil",
                    "Sheets", "FileState", "RecognitionState", "Scope", "Issues",
                    "UsedOnObject", "Attention", "AttentionNote", "File", "Issuer", "Note",
                ],
                rowIdentitySelector: e => (e.MaterialId, e.DocumentId));

            AllObjectDocuments.ExtraFilter = entry =>
                _allDocsQuickFilter == AllObjectDocumentsQuickFilter.All ||
                _data.MatchesAllDocumentsQuickFilter(entry, _allDocsQuickFilter);

            AllObjectDocuments.ExtraFilterChip = () => _allDocsQuickFilter == AllObjectDocumentsQuickFilter.All
                ? null
                : new ActiveFilterChip(
                    "AllDocsQuickFilter",
                    "Быстрый фильтр",
                    QuickFilterTitle(_allDocsQuickFilter),
                    new RelayCommand(() => AllDocsQuickFilter = AllObjectDocumentsQuickFilter.All));

            AllObjectDocuments.OnClearExtraFilter = () =>
            {
                if (_allDocsQuickFilter != AllObjectDocumentsQuickFilter.All)
                {
                    _allDocsQuickFilter = AllObjectDocumentsQuickFilter.All;
                    OnPropertyChanged(nameof(AllDocsQuickFilter));
                    OnPropertyChanged(nameof(IsAllDocsFilterAll));
                    OnPropertyChanged(nameof(IsAllDocsFilterMissingFiles));
                    OnPropertyChanged(nameof(IsAllDocsFilterExpired));
                    OnPropertyChanged(nameof(IsAllDocsFilterNeedsReview));
                    OnPropertyChanged(nameof(IsAllDocsFilterShared));
                }
            };

            AllObjectDocuments.DeleteGuard = items =>
            {
                if (items.Any(e => e.Document.Scope == MaterialDocumentScope.Shared))
                {
                    Message = "Снимок общего документа сохраняется в объекте. Снимите «На объекте» или отредактируйте общую библиотеку.";
                    return false;
                }
                return true;
            };

            AllObjectDocuments.CurrentChanged += (_, _) =>
            {
                RefreshCommands();
                Inspector.Refresh();
            };

            AllObjectDocuments.MarkedChanged += (_, _) => RaiseBatchCommandsChanged();
            if (ObjectMaterials is not null)
                ObjectMaterials.MarkedChanged += (_, _) => RaiseBatchCommandsChanged();
            if (ObjectDocuments is not null)
                ObjectDocuments.MarkedChanged += (_, _) => RaiseBatchCommandsChanged();
            if (Library is not null)
                Library.MarkedChanged += (_, _) => RaiseBatchCommandsChanged();
        }

        ShowAllDocumentsCommand = new RelayCommand(() => IsAllDocumentsMode = true, () => _data is not null);
        OpenSelectedDocumentsTableCommand = new RelayCommand(
            () => IsSelectedDocumentsTableMode = true,
            () => _data is not null && (IsLibraryMode ? Library?.Current is not null : ObjectMaterials?.Current is not null));
        CloseSelectedDocumentsTableCommand = new RelayCommand(() => IsSelectedDocumentsTableMode = false);
        JumpToMaterialFromAllDocumentsCommand = new RelayCommand(
            JumpToMaterialFromAllDocuments,
            () => IsAllDocumentsMode && AllObjectDocuments?.Current is not null);
        ReturnToAllDocumentsCommand = new RelayCommand(
            ReturnToAllDocuments,
            () => CanReturnToAllDocuments);
        SetAllDocsFilterCommand = new RelayCommand(p =>
        {
            if (p is AllObjectDocumentsQuickFilter f) AllDocsQuickFilter = f;
            else if (p is string s && Enum.TryParse<AllObjectDocumentsQuickFilter>(s, out var parsed)) AllDocsQuickFilter = parsed;
        });

        BatchMarkMaterialsReadyCommand = new RelayCommand(() => BatchSetObjectMaterialsFlag("Ready", true, "Отметить готовыми к АОСР"),
            () => ObjectMaterials?.HasMarkedRows == true);
        BatchSetMaterialsAttentionCommand = new RelayCommand(() => BatchSetObjectMaterialsFlag("Attention", true, "Пометить «Требует внимания»"),
            () => ObjectMaterials?.HasMarkedRows == true);
        BatchClearMaterialsAttentionCommand = new RelayCommand(() => BatchSetObjectMaterialsFlag("Attention", false, "Снять «Требует внимания»"),
            () => ObjectMaterials?.HasMarkedRows == true);
        BatchDeleteMarkedMaterialsCommand = new RelayCommand(BatchDeleteMarkedMaterials,
            () => ObjectMaterials?.HasMarkedRows == true);

        BatchSetDocsAttentionCommand = new RelayCommand(() => BatchSetDocumentsAttention(true), HasMarkedDocumentsInActiveView);
        BatchClearDocsAttentionCommand = new RelayCommand(() => BatchSetDocumentsAttention(false), HasMarkedDocumentsInActiveView);
        BatchSetDocsUsedCommand = new RelayCommand(() => BatchSetDocumentsUsedOnObject(true), HasMarkedDocumentsInActiveView);
        BatchExcludeDocsUsedCommand = new RelayCommand(() => BatchSetDocumentsUsedOnObject(false), HasMarkedDocumentsInActiveView);

        BatchAddLibraryToObjectCommand = new RelayCommand(BatchAddLibraryToObject, () => Library?.HasMarkedRows == true);
        BatchArchiveLibraryCommand = new RelayCommand(() => BatchSetLibraryArchived(true), () => Library?.HasMarkedRows == true);

        RefreshAllDocsSummaryCounts();
    }

    public void EnsureAllObjectDocumentsReady(bool forceRebuild = false)
    {
        if (_data is null || AllObjectDocuments is null) return;
        InvalidateRecognitionCache();
        _data.EnsureAllObjectDocumentsLoaded(forceRebuild);
        AllObjectDocuments.RefreshCounts();
        AllObjectDocuments.RefreshExtraFilter();
        RefreshAllDocsSummaryCounts();
        if (AllObjectDocuments.Current is null && AllObjectDocuments.Table.Rows.Count > 0)
            AllObjectDocuments.SelectRow(AllObjectDocuments.Table.Rows[0], "MaterialName");
        Inspector.Refresh();
    }

    public void JumpToMaterialFromAllDocuments()
    {
        if (_data is null || AllObjectDocuments?.Current is not { } entry || ObjectMaterials is null)
            return;

        CommitAllWorkspaceEdits();
        _returnToAllDocsContext = (entry.MaterialId, entry.DocumentId, _allDocsQuickFilter, AllObjectDocuments.QuickSearch);
        _isAllDocumentsMode = false;
        _isLibraryMode = false;
        _isSelectedDocumentsTableMode = false;

        var matRow = ObjectMaterials.Table.RowOf(entry.Material);
        if (matRow is not null)
            ObjectMaterials.SelectRow(matRow, "DisplayName");
        if (ObjectDocuments?.Table.RowOf(entry.Document) is { } docRow)
            ObjectDocuments.SelectRow(docRow, "Kind");

        OnWorkspaceModeChanged();
        Message = $"Переход к материалу «{_data.Catalog.ObjectNameOf(entry.Material)}» · документ «{AosrProjection.MaterialDocumentText(entry.Document)}».";
    }

    public void ReturnToAllDocuments()
    {
        if (_data is null || _returnToAllDocsContext is not { } ctx || AllObjectDocuments is null)
            return;

        CommitAllWorkspaceEdits();
        _isLibraryMode = false;
        _isSelectedDocumentsTableMode = false;
        _isAllDocumentsMode = true;
        EnsureAllObjectDocumentsReady();

        AllDocsQuickFilter = ctx.Filter;
        AllObjectDocuments.QuickSearch = ctx.Search;
        AllObjectDocuments.ApplyFilterNow();

        if (_data.FindAllObjectDocumentRow(ctx.MaterialId, ctx.DocumentId) is { } row)
            AllObjectDocuments.SelectRow(row, "MaterialName");

        _returnToAllDocsContext = null;
        OnWorkspaceModeChanged();
    }

    public void SelectDocumentInActiveTable(MaterialDocument document)
    {
        if (IsLibraryMode)
        {
            if (CardDocuments?.Table.RowOf(document) is { } cardRow)
                CardDocuments.SelectRow(cardRow, "Kind");
        }
        else if (IsAllDocumentsMode)
        {
            if (AllObjectDocuments?.Table.Rows.FirstOrDefault(r => ReferenceEquals(r.Item.Document, document)) is { } allRow)
                AllObjectDocuments.SelectRow(allRow, "Number");
        }
        else
        {
            if (ObjectDocuments?.Table.RowOf(document) is { } objRow)
                ObjectDocuments.SelectRow(objRow, "Kind");
        }
        RefreshCommands();
    }

    public void SelectDocumentByIdInActiveTable(Guid documentId)
    {
        if (IsLibraryMode)
        {
            if (CardDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == documentId) is { } row)
                CardDocuments.SelectRow(row, "Kind");
        }
        else if (IsAllDocumentsMode)
        {
            if (AllObjectDocuments?.Table.Rows.FirstOrDefault(r => r.Item.DocumentId == documentId) is { } row)
                AllObjectDocuments.SelectRow(row, "Number");
        }
        else
        {
            if (ObjectDocuments?.Table.Rows.FirstOrDefault(r => r.Item.Id == documentId) is { } row)
                ObjectDocuments.SelectRow(row, "Kind");
        }
        RefreshCommands();
    }

    public void CommitAllWorkspaceEdits()
    {
        CommitInspectorInput?.Invoke();
        ObjectMaterials?.CommitPendingEdit();
        ObjectDocuments?.CommitPendingEdit();
        AllObjectDocuments?.CommitPendingEdit();
        Library?.CommitPendingEdit();
        CardDocuments?.CommitPendingEdit();
    }

    private void OnWorkspaceModeChanged()
    {
        OnPropertyChanged(nameof(IsObjectMode));
        OnPropertyChanged(nameof(IsLibraryMode));
        OnPropertyChanged(nameof(IsAllDocumentsMode));
        OnPropertyChanged(nameof(IsSelectedDocumentsTableMode));
        OnPropertyChanged(nameof(ActiveMode));
        OnPropertyChanged(nameof(IsObjectRegistryVisible));
        OnPropertyChanged(nameof(IsSelectedObjectDocumentsVisible));
        OnPropertyChanged(nameof(IsAllDocumentsVisible));
        OnPropertyChanged(nameof(IsLibraryRegistryVisible));
        OnPropertyChanged(nameof(IsSelectedLibraryDocumentsVisible));
        OnPropertyChanged(nameof(CanReturnToAllDocuments));
        OnPropertyChanged(nameof(ReturnToAllDocumentsLabel));
        RefreshCommands();
        Inspector.Refresh();
    }

    private void RefreshAllDocsSummaryCounts()
    {
        if (_data is null)
        {
            AllDocsTotalCount = AllDocsMissingFilesCount = AllDocsExpiredCount = AllDocsNeedsReviewCount = AllDocsSharedCount = 0;
            return;
        }

        int total = 0, missing = 0, expired = 0, review = 0, shared = 0;
        if (_data.IsAllObjectDocumentsLoaded && !_data.IsAllObjectDocumentsStale)
        {
            foreach (var row in _data.AllObjectDocuments.Rows)
            {
                var doc = row.Item.Document;
                total++;
                if (string.IsNullOrWhiteSpace(doc.FilePath) || !_data.Inspect(doc).Available) missing++;
                if (ObjectData.IsDocumentExpired(doc)) expired++;
                if (doc.NeedsAttention || doc.Dates.LegacyNeedsReview || !string.IsNullOrWhiteSpace(doc.CompletenessWarning)) review++;
                if (doc.Scope == MaterialDocumentScope.Shared) shared++;
            }
        }
        else
        {
            total = _data.CountAllObjectDocuments();
        }

        AllDocsTotalCount = total;
        AllDocsMissingFilesCount = missing;
        AllDocsExpiredCount = expired;
        AllDocsNeedsReviewCount = review;
        AllDocsSharedCount = shared;
        OnPropertyChanged(nameof(ObjectAttentionMaterialsCount));
    }

    private void RaiseBatchCommandsChanged()
    {
        BatchMarkMaterialsReadyCommand?.RaiseCanExecuteChanged();
        BatchSetMaterialsAttentionCommand?.RaiseCanExecuteChanged();
        BatchClearMaterialsAttentionCommand?.RaiseCanExecuteChanged();
        BatchDeleteMarkedMaterialsCommand?.RaiseCanExecuteChanged();
        BatchSetDocsAttentionCommand?.RaiseCanExecuteChanged();
        BatchClearDocsAttentionCommand?.RaiseCanExecuteChanged();
        BatchSetDocsUsedCommand?.RaiseCanExecuteChanged();
        BatchExcludeDocsUsedCommand?.RaiseCanExecuteChanged();
        BatchAddLibraryToObjectCommand?.RaiseCanExecuteChanged();
        BatchArchiveLibraryCommand?.RaiseCanExecuteChanged();
    }

    private bool HasMarkedDocumentsInActiveView() =>
        IsAllDocumentsMode
            ? AllObjectDocuments?.HasMarkedRows == true
            : ObjectDocuments?.HasMarkedRows == true;

    private void BatchSetObjectMaterialsFlag(string columnKey, bool value, string title)
    {
        if (ObjectMaterials is null) return;
        CommitAllWorkspaceEdits();
        var markedRows = ObjectMaterials.Table.Rows.Where(r => r.IsBatchMarked).ToArray();
        if (markedRows.Length == 0) return;

        var plan = ObjectMaterials.Table.PlanFlags(
            markedRows.Select(r => (r, columnKey, value)).ToArray(),
            title);
        if (!plan.Summary.CanApply || !plan.Apply())
        {
            Message = $"{title}: операция отклонена.";
            return;
        }

        ObjectMaterials.RefreshCounts();
        Inspector.Refresh();
        Message = $"{title}: обновлено материалов — {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
    }

    private void BatchDeleteMarkedMaterials()
    {
        if (ObjectMaterials is null || _data is null) return;
        CommitAllWorkspaceEdits();
        var markedRows = ObjectMaterials.Table.Rows.Where(r => r.IsBatchMarked).ToArray();
        if (markedRows.Length == 0) return;

        var items = markedRows.Select(r => r.Item).ToList();
        if (ObjectMaterials.DeleteGuard is { } guard && !guard(items)) return;

        int deleted = ObjectMaterials.Table.DeleteRows(markedRows);
        ObjectMaterials.RefreshCounts();
        Inspector.Refresh();
        RefreshAllDocsSummaryCounts();
        Message = $"Удалено отмеченных материалов: {deleted:N0}. Ctrl+Z — отменить.";
    }

    private void BatchSetDocumentsAttention(bool attention)
    {
        CommitAllWorkspaceEdits();
        string text = attention ? "! Требует внимания" : "Без отметки";
        string title = attention ? "Пометить документы «Требует внимания»" : "Снять отметку «Требует внимания»";

        if (IsAllDocumentsMode && AllObjectDocuments is not null)
        {
            var markedRows = AllObjectDocuments.Table.Rows.Where(r => r.IsBatchMarked).ToArray();
            if (markedRows.Length == 0) return;
            var plan = AllObjectDocuments.Table.PlanCells(markedRows.Select(r => (r, "Attention", text)).ToArray(), title);
            if (!plan.Summary.CanApply || !plan.Apply())
            {
                Message = $"{title}: операция отклонена.";
                return;
            }
            AllObjectDocuments.RefreshCounts();
            RefreshAllDocsSummaryCounts();
            Inspector.Refresh();
            Message = $"{title}: обновлено документов — {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
        }
        else if (ObjectDocuments is not null)
        {
            var markedRows = ObjectDocuments.Table.Rows.Where(r => r.IsBatchMarked).ToArray();
            if (markedRows.Length == 0) return;
            var plan = ObjectDocuments.Table.PlanCells(markedRows.Select(r => (r, "Attention", text)).ToArray(), title);
            if (!plan.Summary.CanApply || !plan.Apply())
            {
                Message = $"{title}: операция отклонена.";
                return;
            }
            ObjectDocuments.RefreshCounts();
            Inspector.Refresh();
            Message = $"{title}: обновлено документов — {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
        }
    }

    private void BatchSetDocumentsUsedOnObject(bool used)
    {
        CommitAllWorkspaceEdits();
        string title = used ? "Использовать отмеченные документы на объекте" : "Исключить отмеченные документы на объекте";

        if (IsAllDocumentsMode && AllObjectDocuments is not null)
        {
            var markedRows = AllObjectDocuments.Table.Rows.Where(r => r.IsBatchMarked && r.Item.Document.Scope == MaterialDocumentScope.Shared).ToArray();
            if (markedRows.Length == 0)
            {
                Message = "Среди отмеченных нет снимков общих документов (документы партии всегда используются на объекте).";
                return;
            }
            var assignments = markedRows.Select(r => (r, "UsedOnObject", used)).ToArray();
            var plan = AllObjectDocuments.Table.PlanFlags(assignments, title);
            bool applied;
            try { applied = plan.Summary.CanApply && plan.Apply(); }
            catch (InvalidOperationException ex)
            {
                Message = $"{title}: {ex.Message}";
                return;
            }
            if (!applied)
            {
                Message = plan.Summary.Messages.FirstOrDefault() ?? $"{title}: часть документов защищена подписанными актами или отменена.";
                return;
            }
            AllObjectDocuments.RefreshCounts();
            RefreshAllDocsSummaryCounts();
            Inspector.Refresh();
            Message = $"{title}: обновлено документов — {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
        }
        else if (ObjectDocuments is not null)
        {
            var markedRows = ObjectDocuments.Table.Rows.Where(r => r.IsBatchMarked && r.Item.Scope == MaterialDocumentScope.Shared).ToArray();
            if (markedRows.Length == 0)
            {
                Message = "Среди отмеченных нет снимков общих документов.";
                return;
            }
            var assignments = markedRows.Select(r => (r, "UsedOnObject", used)).ToArray();
            var plan = ObjectDocuments.Table.PlanFlags(assignments, title);
            bool applied;
            try { applied = plan.Summary.CanApply && plan.Apply(); }
            catch (InvalidOperationException ex)
            {
                Message = $"{title}: {ex.Message}";
                return;
            }
            if (!applied)
            {
                Message = plan.Summary.Messages.FirstOrDefault() ?? $"{title}: часть документов защищена подписанными актами или отменена.";
                return;
            }
            ObjectDocuments.RefreshCounts();
            Inspector.Refresh();
            Message = $"{title}: обновлено документов — {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
        }
    }

    private void BatchAddLibraryToObject()
    {
        if (Library is null || _data is null) return;
        CommitAllWorkspaceEdits();
        var marked = Library.MarkedItems();
        if (marked.Count == 0) return;

        int added = 0;
        foreach (var card in marked)
        {
            if (_data.Catalog.ObjectMaterialFor(card.Id) is null)
            {
                _data.AddToObject(card);
                added++;
            }
        }
        Library.ClearMarked();
        RefreshCandidates();
        _acts.RefreshCounts();
        Message = added > 0
            ? $"Добавлено материалов на объект: {added:N0}."
            : "Все отмеченные карточки уже добавлены на объект.";
    }

    private void BatchSetLibraryArchived(bool archived)
    {
        if (Library is null) return;
        CommitAllWorkspaceEdits();
        var markedRows = Library.Table.Rows.Where(r => r.IsBatchMarked).ToArray();
        if (markedRows.Length == 0) return;
        var plan = Library.Table.PlanFlags(markedRows.Select(r => (r, "Archived", archived)).ToArray(),
            archived ? "Переместить карточки в архив" : "Вернуть карточки из архива");
        if (!plan.Summary.CanApply || !plan.Apply()) return;
        Library.RefreshCounts();
        Inspector.Refresh();
        Message = $"Обновлено карточек общей библиотеки: {plan.Summary.ChangedRows:N0}. Ctrl+Z — отменить.";
    }

    // ===== Кэшированное чтение статусов и истории распознавания (O(1) для 10 000 материалов) =====

    internal void InvalidateRecognitionCache()
    {
        _recognitionCacheDirty = true;
        _recognitionStatusCache.Clear();
        _knownRecognitionDocumentIds = null;
    }

    internal void InvalidateRecognitionCacheFor(Guid documentId)
    {
        _recognitionStatusCache.Remove(documentId);
        _recognitionCacheDirty = true;
    }

    internal void OnRecognitionEntryRecorded(MaterialDocument document)
    {
        if (_detached || _data is null) return;
        InvalidateRecognitionCacheFor(document.Id);
        ObjectDocuments?.Table.FindRow(document)?.Refresh();
        CardDocuments?.Table.FindRow(document)?.Refresh();
        if (_data.IsAllObjectDocumentsLoaded)
        {
            var row = _data.AllObjectDocuments.Rows.FirstOrDefault(r => ReferenceEquals(r.Item.Document, document) || r.Item.DocumentId == document.Id);
            row?.Refresh();
            AllObjectDocuments?.RefreshCounts();
            if (IsAllDocumentsMode && AllObjectDocuments is not null &&
                (AllDocsQuickFilter != AllObjectDocumentsQuickFilter.All || AllObjectDocuments.ActiveFilterCount > 0))
            {
                AllObjectDocuments.RefreshExtraFilter();
            }
        }
        RefreshAllDocsSummaryCounts();
        Inspector?.Refresh();
    }

    private string GetRecognitionStatusLabel(MaterialDocument document)
    {
        if (_data is null) return "Не распознавался";
        if (_recognitionStatusCache.TryGetValue(document.Id, out var cached))
            return cached;

        EnsureRecognitionIndexLoaded();
        if (_knownRecognitionDocumentIds is null || !_knownRecognitionDocumentIds.Contains(document.Id))
        {
            string fallback = string.IsNullOrWhiteSpace(document.FilePath) ? "Нет файла" : "Не распознавался";
            _recognitionStatusCache[document.Id] = fallback;
            return fallback;
        }

        string? root = document.Scope == MaterialDocumentScope.Shared && IsLibraryMode ? _data.LibraryFolder : _data.ObjectFolder;
        if (root is null) return "Не распознавался";

        var entries = RecognitionStore(root).ReadAutomatic(document.Id);
        string status = entries.Count == 0
            ? (string.IsNullOrWhiteSpace(document.FilePath) ? "Нет файла" : "Не распознавался")
            : FormatRecognitionStatus(entries[^1].Status);
        _recognitionStatusCache[document.Id] = status;
        return status;
    }

    internal IReadOnlyList<MaterialInspectorRecognitionItem> ReadMaterialRecognitionItems(
        IReadOnlyList<MaterialDocument> documents,
        bool isLibrary)
    {
        if (_data is null || documents.Count == 0) return [];
        string? root = isLibrary ? _data.LibraryFolder : _data.ObjectFolder;
        if (root is null) return [];

        EnsureRecognitionIndexLoaded();
        if (_knownRecognitionDocumentIds is null || _knownRecognitionDocumentIds.Count == 0)
            return [];

        var result = new List<MaterialInspectorRecognitionItem>();
        var store = RecognitionStore(root);
        foreach (var doc in documents)
        {
            if (!_knownRecognitionDocumentIds.Contains(doc.Id)) continue;
            var entries = store.ReadAutomatic(doc.Id);
            if (entries.Count == 0) continue;
            var latest = entries[^1];
            string docTitle = string.IsNullOrWhiteSpace(doc.Number) ? doc.Kind : $"{doc.Kind} № {doc.Number}";
            result.Add(new MaterialInspectorRecognitionItem(
                doc.Id,
                docTitle,
                FormatRecognitionStatus(latest.Status),
                latest.At.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                latest.Detail,
                RecognitionSeverity(latest.Status)));
        }

        return result.OrderByDescending(i => i.TimestampText, StringComparer.Ordinal).ToArray();
    }

    private void EnsureRecognitionIndexLoaded()
    {
        if (!_recognitionCacheDirty) return;
        _recognitionCacheDirty = false;
        _knownRecognitionDocumentIds = [];

        if (_data is null) return;
        foreach (var root in new[] { _data.ObjectFolder, _data.LibraryFolder }.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string dir = Path.Combine(root!, ".docset", "recognition");
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    string stem = Path.GetFileNameWithoutExtension(file);
                    if (Guid.TryParse(stem, out var id))
                    {
                        _knownRecognitionDocumentIds.Add(id);
                    }
                    else if (stem.StartsWith("auto-", StringComparison.OrdinalIgnoreCase))
                    {
                        var rest = stem.AsSpan(5);
                        int dash = rest.IndexOf('-');
                        var docPart = dash > 0 ? rest[..dash] : rest;
                        if (Guid.TryParse(docPart, out var autoId))
                            _knownRecognitionDocumentIds.Add(autoId);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string FormatRecognitionStatus(AutomaticRecognitionStatus status) => status switch
    {
        AutomaticRecognitionStatus.Recognized => "Распознан",
        AutomaticRecognitionStatus.Partial => "Распознан частично",
        AutomaticRecognitionStatus.Review => "Требует сверки",
        AutomaticRecognitionStatus.Ambiguous => "Неоднозначно",
        AutomaticRecognitionStatus.Uncertain => "Требует сверки",
        AutomaticRecognitionStatus.Pending => "В очереди",
        AutomaticRecognitionStatus.Error => "Ошибка распознавания",
        AutomaticRecognitionStatus.Cancelled => "Отменено",
        _ => status.ToString(),
    };

    private static MaterialInspectorSeverity RecognitionSeverity(AutomaticRecognitionStatus status) => status switch
    {
        AutomaticRecognitionStatus.Recognized => MaterialInspectorSeverity.Success,
        AutomaticRecognitionStatus.Partial or AutomaticRecognitionStatus.Review or AutomaticRecognitionStatus.Ambiguous or AutomaticRecognitionStatus.Uncertain => MaterialInspectorSeverity.Warning,
        AutomaticRecognitionStatus.Error => MaterialInspectorSeverity.Error,
        AutomaticRecognitionStatus.Pending => MaterialInspectorSeverity.Info,
        _ => MaterialInspectorSeverity.Neutral,
    };

    private static string QuickFilterTitle(AllObjectDocumentsQuickFilter filter) => filter switch
    {
        AllObjectDocumentsQuickFilter.MissingFiles => "Без файла",
        AllObjectDocumentsQuickFilter.Expired => "Срок истёк",
        AllObjectDocumentsQuickFilter.NeedsReview => "Требуют сверки",
        AllObjectDocumentsQuickFilter.FromSharedLibrary => "Из общей библиотеки",
        _ => "Все",
    };
}
