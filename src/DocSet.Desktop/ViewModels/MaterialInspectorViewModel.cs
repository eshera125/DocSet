using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Library;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// Модель представления контекстного инспектора материала (H.3.3 §3):
/// 6 сворачиваемых секций, двустороннее редактирование характеристик (с защитой снимков общей библиотеки),
/// компактные сводки, счётчики, быстрые переходы и синхронизация с таблицами.
/// </summary>
public sealed class MaterialInspectorViewModel : ObservableBase
{
    private readonly MaterialsViewModel _owner;
    private MaterialInspectorSnapshot _snapshot = MaterialInspectorSnapshot.Empty;
    private bool _hasSelection;
    private bool _updatingFromModel;

    private string _displayName = string.Empty;
    private string _brand = string.Empty;
    private string _manufacturer = string.Empty;
    private string _category = string.Empty;
    private string _unit = string.Empty;
    private string _note = string.Empty;
    private bool _isReadyForAosr;
    private bool _needsAttention;
    private bool _isArchived;

    private bool _isGeneralExpanded = true;
    private bool _isDocumentsExpanded = true;
    private bool _isLinkedActsExpanded;
    private bool _isOriginExpanded;
    private bool _isRecognitionExpanded;
    private bool _isIssuesExpanded = true;

    public MaterialInspectorViewModel(MaterialsViewModel owner)
    {
        _owner = owner;
        ExpandAllCommand = new RelayCommand(() => SetAllSectionsExpanded(true));
        CollapseAllCommand = new RelayCommand(() => SetAllSectionsExpanded(false));
        SelectDocumentCommand = new RelayCommand(p =>
        {
            if (p is MaterialInspectorDocumentItem item)
                _owner.SelectDocumentInActiveTable(item.Document);
        });
        SelectIssueDocumentCommand = new RelayCommand(p =>
        {
            if (p is MaterialInspectorIssueItem { DocumentId: { } docId })
                _owner.SelectDocumentByIdInActiveTable(docId);
        });
        ToggleDocumentUsedCommand = new RelayCommand(p =>
        {
            if (p is MaterialInspectorDocumentItem item && item.IsShared && _owner.ObjectMaterials?.Current is { } om && _owner.Data is { } data)
            {
                data.SetUsedOnObject(om, item.Document, !item.IsUsedOnObject);
                Refresh();
            }
        });
    }

    public MaterialInspectorSnapshot Snapshot
    {
        get => _snapshot;
        private set
        {
            if (SetField(ref _snapshot, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
                OnPropertyChanged(nameof(HeaderSubtitle));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusSeverity));
                OnPropertyChanged(nameof(IsObjectMaterial));
                OnPropertyChanged(nameof(IsLibraryCard));
                OnPropertyChanged(nameof(DisplayNameLabel));
                OnPropertyChanged(nameof(AreCatalogFieldsEditable));
                OnPropertyChanged(nameof(AreCatalogFieldsReadOnly));
                OnPropertyChanged(nameof(CatalogReadOnlyHint));
                OnPropertyChanged(nameof(Documents));
                OnPropertyChanged(nameof(HasDocuments));
                OnPropertyChanged(nameof(LinkedActs));
                OnPropertyChanged(nameof(HasLinkedActs));
                OnPropertyChanged(nameof(Origin));
                OnPropertyChanged(nameof(HasSnapshotDiff));
                OnPropertyChanged(nameof(RecognitionItems));
                OnPropertyChanged(nameof(HasRecognitionItems));
                OnPropertyChanged(nameof(Issues));
                OnPropertyChanged(nameof(HasIssues));
                OnPropertyChanged(nameof(GeneralSection));
                OnPropertyChanged(nameof(DocumentsSection));
                OnPropertyChanged(nameof(LinkedActsSection));
                OnPropertyChanged(nameof(OriginSection));
                OnPropertyChanged(nameof(RecognitionSection));
                OnPropertyChanged(nameof(IssuesSection));
                OnPropertyChanged(nameof(OrderedSections));
            }
        }
    }

    public bool HasSelection
    {
        get => _hasSelection;
        private set => SetField(ref _hasSelection, value);
    }

    public bool CanAttachMaterialFile => _owner.CanAttachMaterialFile;

    internal void NotifyAttachmentAvailabilityChanged() => OnPropertyChanged(nameof(CanAttachMaterialFile));

    public string HeaderTitle => _snapshot.HeaderTitle;
    public string HeaderSubtitle => _snapshot.HeaderSubtitle;
    public string StatusText => _snapshot.StatusText;
    public MaterialInspectorSeverity StatusSeverity => _snapshot.StatusSeverity;
    public bool IsObjectMaterial => _snapshot.IsObjectMaterial;
    public bool IsLibraryCard => HasSelection && !_snapshot.IsObjectMaterial;
    public string DisplayNameLabel => IsObjectMaterial ? "Название на объекте (по смете)" : "Наименование (каноническое)";
    public bool AreCatalogFieldsEditable => _snapshot.AreCatalogFieldsEditable;
    public bool AreCatalogFieldsReadOnly => !_snapshot.AreCatalogFieldsEditable;
    public string CatalogReadOnlyHint => AreCatalogFieldsReadOnly
        ? "Характеристики связаны с карточкой общей библиотеки и редактируются в разделе «Общая библиотека»."
        : string.Empty;

    public IReadOnlyList<MaterialInspectorDocumentItem> Documents => _snapshot.Documents;
    public bool HasDocuments => _snapshot.Documents.Count > 0;
    public IReadOnlyList<MaterialInspectorLinkedActItem> LinkedActs => _snapshot.LinkedActs;
    public bool HasLinkedActs => _snapshot.LinkedActs.Count > 0;
    public MaterialInspectorOriginInfo Origin => _snapshot.Origin;
    public bool HasSnapshotDiff => _snapshot.Origin.SnapshotDiffCount > 0;
    public IReadOnlyList<MaterialInspectorRecognitionItem> RecognitionItems => _snapshot.RecognitionItems;
    public bool HasRecognitionItems => _snapshot.RecognitionItems.Count > 0;
    public IReadOnlyList<MaterialInspectorIssueItem> Issues => _snapshot.Issues;
    public bool HasIssues => _snapshot.Issues.Count > 0;

    public MaterialInspectorSectionSummary? GeneralSection => Section(MaterialInspectorSectionId.General);
    public MaterialInspectorSectionSummary? DocumentsSection => Section(MaterialInspectorSectionId.Documents);
    public MaterialInspectorSectionSummary? LinkedActsSection => Section(MaterialInspectorSectionId.LinkedActs);
    public MaterialInspectorSectionSummary? OriginSection => Section(MaterialInspectorSectionId.Origin);
    public MaterialInspectorSectionSummary? RecognitionSection => Section(MaterialInspectorSectionId.Recognition);
    public MaterialInspectorSectionSummary? IssuesSection => Section(MaterialInspectorSectionId.Issues);

    public IReadOnlyList<MaterialInspectorSectionSummary> OrderedSections =>
        _snapshot.Sections.Count == 0
            ? []
            :
            [
                _snapshot.Sections[MaterialInspectorSectionId.General],
                _snapshot.Sections[MaterialInspectorSectionId.Documents],
                _snapshot.Sections[MaterialInspectorSectionId.LinkedActs],
                _snapshot.Sections[MaterialInspectorSectionId.Origin],
                _snapshot.Sections[MaterialInspectorSectionId.Recognition],
                _snapshot.Sections[MaterialInspectorSectionId.Issues],
            ];

    public bool IsGeneralExpanded { get => _isGeneralExpanded; set => SetField(ref _isGeneralExpanded, value); }
    public bool IsDocumentsExpanded { get => _isDocumentsExpanded; set => SetField(ref _isDocumentsExpanded, value); }
    public bool IsLinkedActsExpanded { get => _isLinkedActsExpanded; set => SetField(ref _isLinkedActsExpanded, value); }
    public bool IsOriginExpanded { get => _isOriginExpanded; set => SetField(ref _isOriginExpanded, value); }
    public bool IsRecognitionExpanded { get => _isRecognitionExpanded; set => SetField(ref _isRecognitionExpanded, value); }
    public bool IsIssuesExpanded { get => _isIssuesExpanded; set => SetField(ref _isIssuesExpanded, value); }

    // ===== Двусторонние поля характеристик (через RecordRow → Undo/Redo + мгновенная синхронизация таблиц) =====

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetField(ref _displayName, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit(IsObjectMaterial ? "DisplayName" : "Name", _displayName);
        }
    }

    public string Brand
    {
        get => _brand;
        set
        {
            if (SetField(ref _brand, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit("Brand", _brand);
        }
    }

    public string Manufacturer
    {
        get => _manufacturer;
        set
        {
            if (SetField(ref _manufacturer, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit("Manufacturer", _manufacturer);
        }
    }

    public string Category
    {
        get => _category;
        set
        {
            if (SetField(ref _category, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit("Category", _category);
        }
    }

    public string Unit
    {
        get => _unit;
        set
        {
            if (SetField(ref _unit, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit("Unit", _unit);
        }
    }

    public string Note
    {
        get => _note;
        set
        {
            if (SetField(ref _note, value ?? string.Empty) && !_updatingFromModel)
                ApplyFieldEdit("Note", _note);
        }
    }

    public bool IsReadyForAosr
    {
        get => _isReadyForAosr;
        set
        {
            if (SetField(ref _isReadyForAosr, value) && !_updatingFromModel && IsObjectMaterial)
                ApplyFieldEdit("Ready", CellValueParsers.FormatBool(value));
        }
    }

    public bool NeedsAttention
    {
        get => _needsAttention;
        set
        {
            if (SetField(ref _needsAttention, value) && !_updatingFromModel && IsObjectMaterial)
                ApplyFieldEdit("Attention", CellValueParsers.FormatBool(value));
        }
    }

    public bool IsArchived
    {
        get => _isArchived;
        set
        {
            if (SetField(ref _isArchived, value) && !_updatingFromModel && IsLibraryCard)
                ApplyFieldEdit("Archived", CellValueParsers.FormatBool(value));
        }
    }

    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }
    public RelayCommand SelectDocumentCommand { get; }
    public RelayCommand SelectIssueDocumentCommand { get; }
    public RelayCommand ToggleDocumentUsedCommand { get; }

    public void SetAllSectionsExpanded(bool expanded)
    {
        IsGeneralExpanded = expanded;
        IsDocumentsExpanded = expanded;
        IsLinkedActsExpanded = expanded;
        IsOriginExpanded = expanded;
        IsRecognitionExpanded = expanded;
        IsIssuesExpanded = expanded;
    }

    public void ExpandSection(MaterialInspectorSectionId section)
    {
        switch (section)
        {
            case MaterialInspectorSectionId.General: IsGeneralExpanded = true; break;
            case MaterialInspectorSectionId.Documents: IsDocumentsExpanded = true; break;
            case MaterialInspectorSectionId.LinkedActs: IsLinkedActsExpanded = true; break;
            case MaterialInspectorSectionId.Origin: IsOriginExpanded = true; break;
            case MaterialInspectorSectionId.Recognition: IsRecognitionExpanded = true; break;
            case MaterialInspectorSectionId.Issues: IsIssuesExpanded = true; break;
        }
    }

    public void Refresh()
    {
        var data = _owner.Data;
        if (data is null)
        {
            HasSelection = false;
            Snapshot = MaterialInspectorSnapshot.Empty;
            SyncFieldsEmpty();
            return;
        }

        if (_owner.IsLibraryMode)
        {
            if (_owner.Library?.Current is not { } card)
            {
                HasSelection = false;
                Snapshot = MaterialInspectorSnapshot.Empty;
                SyncFieldsEmpty();
                return;
            }

            HasSelection = true;
            var rec = _owner.ReadMaterialRecognitionItems(card.Documents, isLibrary: true);
            Snapshot = MaterialInspectorBuilder.BuildForLibraryCard(data, card, rec);
            SyncFieldsFromLibraryCard(card);
            return;
        }

        ObjectMaterial? material = _owner.IsAllDocumentsMode
            ? _owner.AllObjectDocuments?.Current?.Material ?? _owner.ObjectMaterials?.Current
            : _owner.ObjectMaterials?.Current;

        if (material is null)
        {
            HasSelection = false;
            Snapshot = MaterialInspectorSnapshot.Empty;
            SyncFieldsEmpty();
            return;
        }

        HasSelection = true;
        var allDocs = data.Catalog.AllDocumentsOf(material);
        var recognition = _owner.ReadMaterialRecognitionItems(allDocs, isLibrary: false);
        Snapshot = MaterialInspectorBuilder.BuildForObjectMaterial(data, material, recognition);
        SyncFieldsFromObjectMaterial(data, material);
    }

    private MaterialInspectorSectionSummary? Section(MaterialInspectorSectionId id) =>
        _snapshot.Sections.TryGetValue(id, out var summary) ? summary : null;

    private void SyncFieldsEmpty()
    {
        _updatingFromModel = true;
        try
        {
            DisplayName = string.Empty;
            Brand = string.Empty;
            Manufacturer = string.Empty;
            Category = string.Empty;
            Unit = string.Empty;
            Note = string.Empty;
            IsReadyForAosr = false;
            NeedsAttention = false;
            IsArchived = false;
        }
        finally
        {
            _updatingFromModel = false;
        }
    }

    private void SyncFieldsFromObjectMaterial(ObjectData data, ObjectMaterial material)
    {
        _updatingFromModel = true;
        try
        {
            bool local = material.MaterialId == Guid.Empty;
            var card = data.Catalog.ObjectCard(material);
            DisplayName = material.DisplayName;
            Brand = local ? material.LocalBrand : card?.Brand ?? string.Empty;
            Manufacturer = local ? material.LocalManufacturer : card?.Manufacturer ?? string.Empty;
            Category = local ? material.LocalCategory : card?.Category ?? string.Empty;
            Unit = local ? material.LocalUnit : card?.Unit ?? string.Empty;
            Note = material.Note;
            IsReadyForAosr = material.IsReadyForAosr;
            NeedsAttention = material.NeedsAttention;
            IsArchived = false;
        }
        finally
        {
            _updatingFromModel = false;
        }
    }

    private void SyncFieldsFromLibraryCard(Material card)
    {
        _updatingFromModel = true;
        try
        {
            DisplayName = card.Name;
            Brand = card.Brand;
            Manufacturer = card.Manufacturer;
            Category = card.Category;
            Unit = card.Unit;
            Note = card.Note;
            IsReadyForAosr = false;
            NeedsAttention = false;
            IsArchived = card.IsArchived;
        }
        finally
        {
            _updatingFromModel = false;
        }
    }

    private void ApplyFieldEdit(string columnKey, string value)
    {
        var data = _owner.Data;
        if (data is null) return;

        if (_owner.IsLibraryMode)
        {
            if (_owner.Library?.Current is { } card && data.LibraryMaterials.RowOf(card) is { } row)
            {
                row.TrySetCellText(columnKey, value, out _);
                _owner.Library.RefreshCounts();
                Refresh();
            }
            return;
        }

        ObjectMaterial? material = _owner.IsAllDocumentsMode
            ? _owner.AllObjectDocuments?.Current?.Material ?? _owner.ObjectMaterials?.Current
            : _owner.ObjectMaterials?.Current;
        if (material is not null && data.ObjectMaterials.RowOf(material) is { } omRow)
        {
            omRow.TrySetCellText(columnKey, value, out _);
            _owner.ObjectMaterials?.RefreshCounts();
            Refresh();
        }
    }
}
