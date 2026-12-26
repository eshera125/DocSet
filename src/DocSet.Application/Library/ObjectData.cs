using System.Globalization;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Library;

/// <summary>
/// Данные открытого объекта для разделов программы (без WPF): таблицы справочников над рабочим набором и сбор
/// изменений для одного сохранения. Разделение данных:
/// <list type="bullet">
/// <item><b>общая библиотека</b> (все объекты): карточки материалов и их общие документы, НТД, люди, организации;</item>
/// <item><b>объект</b>: карточка объекта, назначения людей, материалы объекта (название на объекте, объектные документы),
/// схемы и протоколы, РД, акты и их связи.</item>
/// </list>
/// Правка общей карточки материала — отдельное явное действие (раздел «Общая библиотека»); в материалах объекта
/// меняются только объектные сведения.
/// </summary>
public sealed partial class ObjectData
{
    private readonly Func<IEnumerable<Act>> _acts;
    private readonly HashSet<Guid> _dirtyLibrary = [];
    private bool _objectDirty;
    private ObjectMaterial? _currentObjectMaterial;
    private Material? _currentCard;

    public ObjectData(ObjectCatalog catalog, Func<IEnumerable<Act>> acts, IDocumentFiles? files = null, string? objectFolder = null,
        string? libraryFolder = null, ConstructionDesignSession? constructionDesign = null, UndoRedoStack? history = null)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _acts = acts ?? throw new ArgumentNullException(nameof(acts));
        Files = files;
        ObjectFolder = objectFolder;
        LibraryFolder = libraryFolder;
        ConstructionDesign = constructionDesign;
        Schemes = new SchemeLibrary(catalog, acts, d => Inspect(d).Text);

        ObjectMaterials = new RecordTable<ObjectMaterial>(ObjectMaterialSchema(), () => new ObjectMaterial { ObjectId = Catalog.Site.Id },
            items =>
            {
                Sync(items, Catalog.ObjectMaterials, Catalog.AddObjectMaterial, Catalog.RemoveObjectMaterial, Catalog.ReorderObjectMaterials, m => m.Id);
                if (_currentObjectMaterial is not null && Catalog.ObjectMaterial(_currentObjectMaterial.Id) is null)
                    SelectObjectMaterial(null);
                SyncAllObjectDocumentsLive();
            },
            m => m.LegacyId ??= Catalog.NextObjectMaterialLegacyId());
        ObjectDocuments = new RecordTable<MaterialDocument>(DocumentSchema(objectContext: true), () => _currentObjectMaterial is null
                ? throw new InvalidOperationException("Сначала выберите материал объекта — документ добавляется к нему")
                : new MaterialDocument { Scope = MaterialDocumentScope.Object, Number = "б/н" },
            items => SyncObjectDocuments(items));
        LibraryMaterials = new RecordTable<Material>(CardSchema(), () => new Material(),
            items =>
            {
                Sync(items, Catalog.Materials, Catalog.AddMaterial, Catalog.RemoveMaterial, null, m => m.Id);
                if (_currentCard is not null && Catalog.Material(_currentCard.Id) is null)
                    SelectCard(null);
            });
        CardDocuments = new RecordTable<MaterialDocument>(DocumentSchema(objectContext: false), () => _currentCard is null
                ? throw new InvalidOperationException("Сначала выберите карточку общей библиотеки — документ добавляется к ней")
                : new MaterialDocument { Scope = MaterialDocumentScope.Shared, Number = "б/н" },
            items => SyncCardDocuments(items));
        Design = new RecordTable<DesignDocument>(DesignSchema(), () => new DesignDocument { ObjectId = Catalog.Site.Id },
            items =>
            {
                if (ConstructionDesign is { } archive) archive.SetDocuments(items);
                else Sync(items, Catalog.DesignDocuments, Catalog.AddDesignDocument, Catalog.RemoveDesignDocument, Catalog.ReorderDesignDocuments, d => d.Id);
            },
            d =>
            {
                if (ConstructionDesign is { } archive)
                {
                    d.ObjectId = archive.SiteId;
                    d.ProjectId ??= Guid.NewGuid();
                }
                d.LegacyId = Design!.Items.Select(x => x.LegacyId ?? 0).DefaultIfEmpty(0).Max() + 1;
            });
        Normative = new RecordTable<NormativeDocument>(NormativeSchema(), () => new NormativeDocument(),
            items => Sync(items, Catalog.NormativeDocuments, Catalog.AddNormativeDocument, Catalog.RemoveNormativeDocument, null, n => n.Id));
        Organizations = new RecordTable<Organization>(OrganizationSchema(), () => new Organization(),
            items => Sync(items, Catalog.Organizations, Catalog.AddOrganization, Catalog.RemoveOrganization, null, o => o.Id));
        Persons = new RecordTable<Person>(PersonSchema(), () => new Person(),
            items => Sync(items, Catalog.Persons, Catalog.AddPerson, Catalog.RemovePerson, null, p => p.Id));
        Assignments = new RecordTable<PersonAssignment>(AssignmentSchema(), NewAssignment,
            items => Sync(items, Catalog.Assignments, Catalog.AddAssignment, Catalog.RemoveAssignment, null, a => a.Id));

        ObjectMaterials.DeleteRelations = rows => RemoveActLinks(rows.Select(r => r.Item.Id), a => a.Materials, m => m.ObjectMaterialId);
        Design.DeleteRelations = rows => DesignDeletion(rows.Select(r => r.Item.Id).ToHashSet());
        Schemes.Editor.DeleteRelations = rows => RemoveActLinks(rows.Select(r => r.DocumentId), a => a.SupportingDocumentIds, id => id);
        ObjectDocuments.DeleteRelations = rows => DocumentDeletion(rows.Select(r => r.Item.Id).ToHashSet());
        Assignments.DeleteRelations = rows => AssignmentDeletion(rows.Select(r => r.Item.Id).ToHashSet());
        ObjectDocuments.IsContextAlive = id => Catalog.ObjectMaterial(id) is not null;
        CardDocuments.IsContextAlive = id => Catalog.Material(id) is not null;
        ObjectDocuments.ItemIdSelector = d => d.Id;
        CardDocuments.ItemIdSelector = d => d.Id;
        ObjectDocuments.OnContextRowCreated = MirrorDocumentInputToObjectRow;
        ObjectDocuments.CustomFlagPlanner = PlanUsedOnObjectFlags;
        if (history is not null)
        {
            Schemes.Editor.UseSessionHistory(history);
            ObjectMaterials.UseSessionHistory(history);
            ObjectDocuments.UseSessionHistory(history);
            LibraryMaterials.UseSessionHistory(history);
            CardDocuments.UseSessionHistory(history);
            Design.UseSessionHistory(history);
            Normative.UseSessionHistory(history);
            Organizations.UseSessionHistory(history);
            Persons.UseSessionHistory(history);
            Assignments.UseSessionHistory(history);
        }
        ObjectDocuments.SyncInactiveContext = (id, rows) =>
            SyncObjectDocuments(Catalog.ObjectMaterial(id) ?? throw new InvalidOperationException("Материал объекта удалён."), rows);
        CardDocuments.SyncInactiveContext = (id, rows) =>
            SyncCardDocuments(Catalog.Material(id) ?? throw new InvalidOperationException("Карточка библиотеки удалена."), rows);
        InitializeAllObjectDocuments(history);
        Reload();
    }

    public ObjectCatalog Catalog { get; }

    /// <summary>Акты объекта в текущем (в том числе несохранённом) состоянии.</summary>
    public IEnumerable<Act> Acts => _acts();

    public IDocumentFiles? Files { get; }

    public string? ObjectFolder { get; }

    public string? LibraryFolder { get; }
    public ConstructionDesignSession? ConstructionDesign { get; }

    /// <summary>Исполнительные схемы объекта (раздел «Схемы»).</summary>
    public SchemeLibrary Schemes { get; }

    /// <summary>Материалы текущего объекта.</summary>
    public RecordTable<ObjectMaterial> ObjectMaterials { get; }

    /// <summary>
    /// Документы выбранного материала: общие документы его сохранённого снимка (реквизиты защищены;
    /// здесь меняются только «Используется на объекте» и отметка) и объектные/партийные.
    /// </summary>
    public RecordTable<MaterialDocument> ObjectDocuments { get; }

    /// <summary>Общая библиотека материалов (все известные карточки).</summary>
    public RecordTable<Material> LibraryMaterials { get; }

    /// <summary>Общие документы выбранной карточки.</summary>
    public RecordTable<MaterialDocument> CardDocuments { get; }

    public RecordTable<DesignDocument> Design { get; }

    public RecordTable<NormativeDocument> Normative { get; }

    public RecordTable<Organization> Organizations { get; }

    public RecordTable<Person> Persons { get; }

    public RecordTable<PersonAssignment> Assignments { get; }

    /// <summary>Списки выбора для назначений (обновляются при изменении людей и организаций).</summary>
    public List<string> PersonChoices { get; } = [];

    public List<string> OrganizationChoices { get; } = [];

    public ObjectMaterial? CurrentObjectMaterial => _currentObjectMaterial;

    public Material? CurrentCard => _currentCard;

    /// <summary>Что-то изменилось (для индикатора несохранённого).</summary>
    public event EventHandler? Changed;

    public bool HasChanges => _objectDirty || _dirtyLibrary.Count > 0 || Schemes.HasChanges ||
                              AllTables().Any(t => t.HasChanges) || (_allObjectDocumentsLoaded && AllObjectDocuments.HasChanges);

    public int DirtyCount => Schemes.DirtyCount + ObjectMaterials.DirtyCount + Design.DirtyCount + Assignments.DirtyCount + _dirtyLibrary.Count
                             + LibraryMaterials.Removed.Count + Normative.Removed.Count + Organizations.Removed.Count + Persons.Removed.Count + (_objectDirty ? 1 : 0);

    /// <summary>Показать рабочий набор в таблицах (после открытия и после отказа от изменений).</summary>
    public void Reload()
    {
        Schemes.Load();
        ObjectMaterials.Load(Catalog.ObjectMaterials);
        LibraryMaterials.Load(Catalog.Materials.OrderBy(m => m.IsArchived).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase));
        Design.Load(Catalog.DesignChoices);
        Normative.Load(Catalog.NormativeDocuments);
        Organizations.Load(Catalog.Organizations.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase));
        Persons.Load(Catalog.Persons.OrderBy(p => p.FullName, StringComparer.CurrentCultureIgnoreCase));
        RefreshChoices();
        Assignments.Load(Catalog.Assignments);
        ObjectDocuments.ClearContexts();
        CardDocuments.ClearContexts();
        _allObjectDocumentsLoaded = false;
        _allObjectDocumentsDirty = true;
        ClearAllObjectDocumentsState();
        AllObjectDocuments.Load([]);
        SelectObjectMaterial(null);
        SelectCard(null);
    }

    /// <summary>Карточка объекта, настройки или иные данные объекта вне таблиц изменены.</summary>
    public void MarkObjectChanged()
    {
        bool previous = _objectDirty;
        CellReplay.OnRollback(() => _objectDirty = previous);
        _objectDirty = true;
        if (Changed is { } changed) CellReplay.Notify(() => changed(this, EventArgs.Empty));
    }

    /// <summary>Запись общей библиотеки изменена (будет записана при сохранении).</summary>
    public void MarkLibraryChanged(Guid id)
    {
        if (_dirtyLibrary.Add(id))
            CellReplay.OnRollback(() => _dirtyLibrary.Remove(id));
        if (Changed is { } changed) CellReplay.Notify(() => changed(this, EventArgs.Empty));
    }

    // ===== Материалы объекта и общая библиотека =====

    public void SelectObjectMaterial(ObjectMaterial? material)
    {
        _currentObjectMaterial = material;
        ObjectDocuments.SelectContext(material?.Id, material is null ? [] : Catalog.AllDocumentsOf(material));
    }

    /// <summary>
    /// Подтверждение исключения общего документа, уже выбранного в актах объекта (текст → да/нет). Задаёт окно;
    /// null — без вопроса.
    /// </summary>
    public Func<string, bool>? ConfirmExclude { get; set; }

    /// <summary>
    /// Уровень B: использовать ли общий документ карточки на этом объекте. Исключение не трогает общую библиотеку и
    /// другие объекты; из актов этого объекта документ снимается (акт видит только доступные на объекте документы).
    /// Возвращает false, если пользователь отказался.
    /// </summary>
    public bool SetUsedOnObject(ObjectMaterial om, MaterialDocument document, bool used)
    {
        if (document.Scope != MaterialDocumentScope.Shared || om.Uses(document) == used)
        {
            return true;
        }

        if (!Catalog.ObjectMaterials.Contains(om) ||
            !Catalog.AllDocumentsOf(om).Any(d => ReferenceEquals(d, document) && d.Id == document.Id))
        {
            return false;
        }

        Act[] linked = [];
        if (!used)
        {
            if (HasProtectedActUsing(om.Id, document.Id))
            {
                return false;
            }

            var linkedBefore = _acts()
                .Where(act => act.Materials.Any(item => item.ObjectMaterialId == om.Id && item.DocumentIds.Contains(document.Id)))
                .ToArray();
            string acts = ActsWhere(a => a.Materials.Any(m => m.ObjectMaterialId == om.Id && m.DocumentIds.Contains(document.Id)));
            if (acts.Length > 0 && ConfirmExclude is { } confirm && !confirm(
                    $"«{AosrProjection.MaterialDocumentText(document)}» выбран в актах: {acts}." + Environment.NewLine + Environment.NewLine +
                    "Не использовать документ на этом объекте? Из этих актов он будет снят. Общая карточка и другие объекты не меняются."))
            {
                return false;
            }

            // Повторная проверка после диалога подтверждения, включая неизменность состава связанных актов (H331-R01)
            if (!Catalog.ObjectMaterials.Contains(om) ||
                !Catalog.AllDocumentsOf(om).Any(d => ReferenceEquals(d, document) && d.Id == document.Id) ||
                om.Uses(document) == used ||
                HasProtectedActUsing(om.Id, document.Id))
            {
                return false;
            }

            linked = _acts()
                .Where(act => act.Materials.Any(item => item.ObjectMaterialId == om.Id && item.DocumentIds.Contains(document.Id)))
                .ToArray();
            var beforeIds = linkedBefore.Select(act => act.Id).ToHashSet();
            if (linked.Length != linkedBefore.Length || !linked.All(act => beforeIds.Contains(act.Id)))
            {
                return false;
            }
        }
        (ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)[] batch = [(om, document, used, linked)];
        ApplyUsedOnObjectBatch(batch, forward: true);
        ObjectDocuments.History.Push(new DelegateAction("Применимость документа на объекте",
            () => ApplyUsedOnObjectBatch(batch, forward: false),
            () => ApplyUsedOnObjectBatch(batch, forward: true)));
        return true;
    }

    private GridEditor<RecordRow<MaterialDocument>>.BulkEditPlan? PlanUsedOnObjectFlags(
        IReadOnlyList<(RecordRow<MaterialDocument> Row, string Key, bool Value)> assignments,
        string description) =>
        PlanUsedOnObjectFlagsCore(
            ObjectDocuments,
            assignments,
            description,
            row => (OwnerOfObjectDocument(row.Item), row.Item));

    public void SelectCard(Material? card)
    {
        _currentCard = card;
        CardDocuments.SelectContext(card?.Id, card?.Documents ?? []);
    }

    /// <summary>Поиск карточек библиотеки: название, марка, производитель, категория и названия на этом объекте.</summary>
    public IReadOnlyList<Material> SearchLibrary(string query, bool includeArchived = false)
        => Catalog.Materials
            .Where(m => includeArchived || !m.IsArchived)
            .Where(m => MaterialSearch.Matches(query, m.Name, m.Brand, m.Manufacturer, m.Category, Catalog.ObjectMaterialFor(m.Id)?.DisplayName))
            .OrderBy(m => Catalog.ObjectMaterialFor(m.Id) is null ? 0 : 1)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Поиск материалов объекта (название на объекте, каноническое, марка, производитель).</summary>
    public IReadOnlyList<ObjectMaterial> SearchObject(string query)
        => Catalog.ObjectMaterials.Where(om => Catalog.ObjectCard(om) is var m
                                                && MaterialSearch.Matches(query, om.DisplayName, om.LocalBrand, om.LocalManufacturer, om.LocalCategory, m?.Name, m?.Brand, m?.Manufacturer, m?.Category))
            .ToList();

    /// <summary>
    /// Добавить на объект снимок карточки и проверенные локальные копии её документов. Если материал уже на объекте —
    /// вернуть существующую запись (материал не дублируется). Название на объекте по умолчанию = каноническое
    /// (пользователь видит его сразу и может заменить «по смете»; карточка при этом не меняется).
    /// </summary>
    public ObjectMaterial AddToObject(Material card, string displayName = "")
    {
        if (Catalog.ObjectMaterialFor(card.Id) is { } existing)
        {
            return existing;
        }

        var materialId = Guid.NewGuid();
        var om = new ObjectMaterial
        {
            Id = materialId,
            ObjectId = Catalog.Site.Id,
            MaterialId = card.Id,
            CardSnapshot = LocalSnapshot(card, materialId),
            DisplayName = displayName.Trim().Length > 0 ? displayName.Trim() : card.Name,
            LegacyId = Math.Max(Catalog.NextObjectMaterialLegacyId(), ObjectMaterials.Items.Select(x => x.LegacyId ?? 0).DefaultIfEmpty(0).Max() + 1),
        };
        ObjectMaterials.Add(om);
        LibraryMaterials.RefreshAll();
        SyncAllObjectDocumentsLive();
        MarkObjectChanged();
        return om;
    }

    /// <summary>Создать строки объекта из первого столбца текста, сохраняя порядок и повторения.</summary>
    public IReadOnlyList<ObjectMaterial> AddObjectMaterialsFromText(string text)
    {
        var added = ParseObjectMaterialNames(text).Select(name => new ObjectMaterial { ObjectId = Catalog.Site.Id, DisplayName = name }).ToArray();
        if (added.Length == 0) return added;
        var action = new CompositeAction("Добавление списка материалов", added.Select(ObjectMaterials.PrepareAppend).ToArray());
        action.Redo();
        ObjectMaterials.History.Push(action);
        return added;
    }

    public static IReadOnlyList<string> ParseObjectMaterialNames(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TsvParser.Parse(text).Where(row => row.Length > 0 && !string.IsNullOrWhiteSpace(row[0])).Select(row => row[0]).ToList();
    }

    /// <summary>Похожие карточки для нового материала (защита от дублей; создание не блокируется).</summary>
    public IReadOnlyList<Material> SimilarCards(string name, string manufacturer = "", Guid? except = null)
        => MaterialSearch.FindSimilar(name, manufacturer, Catalog.Materials.Where(m => !m.IsArchived), except);

    /// <summary>Создать карточку в общей библиотеке (проверка похожих — до вызова, см. <see cref="SimilarCards"/>).</summary>
    public Material CreateCard(string name, string manufacturer = "", string brand = "", string category = "")
    {
        if (ExactCard(name, manufacturer, brand) is { } existing)
            throw new InvalidOperationException($"Карточка «{existing.Name}» уже есть в библиотеке. Выберите существующую карточку.");
        var card = new Material { Name = name.Trim(), Manufacturer = manufacturer.Trim(), Brand = brand.Trim(), Category = category.Trim() };
        LibraryMaterials.Add(card);
        MarkLibraryChanged(card.Id);
        return card;
    }

    /// <summary>Убрать карточку из выбора (архив) или вернуть. Объекты и акты, где она уже есть, продолжают работать.</summary>
    public void SetArchived(Material card, bool archived)
    {
        if (card.IsArchived == archived) return;
        if (LibraryMaterials.RowOf(card) is not { } row)
            throw new InvalidOperationException("Карточка больше не доступна в общей библиотеке.");
        row.TrySetCellText("Archived", CellValueParsers.FormatBool(archived), out _);
    }

    /// <summary>Номера актов объекта, где используется материал объекта.</summary>
    public string ActsUsing(ObjectMaterial om) => ActsWhere(a => a.Materials.Any(m => m.ObjectMaterialId == om.Id));

    public string ActsUsingDesign(DesignDocument d) => ActsWhere(a => a.DesignRefs.Any(r => r.DesignDocumentId == d.Id));

    public int ActCount(ObjectMaterial om) => _acts().Count(a => a.Materials.Any(m => m.ObjectMaterialId == om.Id));

    /// <summary>Номера актов этого объекта, где выбран документ материала.</summary>
    public string ActsUsingDocument(MaterialDocument d) => ActsWhere(a => a.Materials.Any(m => m.DocumentIds.Contains(d.Id)));

    /// <summary>Карточка общей библиотеки, к которой относится материал объекта.</summary>
    public Material? CardOf(ObjectMaterial om) => Catalog.Material(om.MaterialId);

    /// <summary>Показать заново документы текущего материала объекта (после правки общей карточки).</summary>
    public void RefreshObjectDocuments() => SelectObjectMaterial(_currentObjectMaterial);

    // ===== Файлы документов =====

    public void AttachFile(MaterialDocument document, string sourcePath) =>
        ChangeMaterialFile(document, ImportFile(sourcePath, DocumentRoot(document), document.Id, FileContext(document)));

    public void DetachFile(MaterialDocument document) => ChangeMaterialFile(document, null);

    private void ChangeMaterialFile(MaterialDocument document, StoredFile? file)
    {
        var table = Catalog.Materials.Any(card => card.Documents.Contains(document)) ? CardDocuments : ObjectDocuments;
        ChangeFile(document, file, table.History, () => OnFileChanged(document));
    }

    private void ChangeFile(IAttachedFile document, StoredFile? file, UndoRedoStack history, Action changed,
        Action<IUndoableAction>? pushInContext = null)
    {
        var sharedDesign = ConstructionDesign is not null ? document as DesignDocument : null;
        string? root = document is MaterialDocument material ? DocumentRoot(material) : ObjectFolder;
        Guid id = document switch { MaterialDocument d => d.Id, SupportingDocument d => d.Id, DesignDocument d => d.Id, _ => Guid.Empty };
        string context = FileContext(document);
        var versions = Files as IVersionedDocumentFiles;
        Guid? previous = sharedDesign?.AttachmentVersionId;
        if (sharedDesign is null && versions is not null && root is not null && document.FilePath is not null)
        {
            var inventory = versions.Inventory(root);
            previous = VersionFor(inventory, context, id, document, document is MaterialDocument ? PreferredMaterialVersion(versions, root, context, id) : null)?.Id;
        }
        var before = (document.FilePath, document.FileHash, previous);
        var after = (file?.RelativePath, file?.Hash, file?.VersionId);
        if (before == after) return;
        void Apply((string? Path, string? Hash, Guid? Version) value)
        {
            if (sharedDesign is not null)
                sharedDesign.AttachmentVersionId = value.Version;
            else if (versions is not null && root is not null)
            {
                if (!context.StartsWith("card:", StringComparison.Ordinal))
                    versions.BindVersion(root, context, id, value.Version);
                if (document is MaterialDocument) TrackMaterialVersion(root, context, id, value.Version);
            }
            (document.FilePath, document.FileHash) = (value.Path, value.Hash);
            changed();
        }
        var action = new DelegateAction("Изменение файла", () => Apply(before), () => Apply(after));
        action.Redo();
        if (pushInContext is null) history.Push(action);
        else pushInContext(action);
    }

    public DocumentFileStatus Inspect(MaterialDocument d) => DocumentFileStatus.Inspect(Files,
        DocumentRoot(d), d.FilePath, d.FileHash);

    public DocumentFileStatus Inspect(DesignDocument d) => DocumentFileStatus.Inspect(Files,
        ConstructionDesign is { } archive && archive.Documents.Any(document => ReferenceEquals(document, d)) ? archive.Folder : ObjectFolder,
        d.FilePath, d.FileHash);

    public DocumentFileStatus Inspect(SupportingDocument d) => DocumentFileStatus.Inspect(Files, ObjectFolder, d.FilePath, d.FileHash);

    public string FileState(MaterialDocument d) => Inspect(d).Text;

    public string FileState(DesignDocument d) => Inspect(d).Text;

    /// <summary>
    /// Файл документа изменился: обновляются строки с тем же экземпляром документа и сводки материалов.
    /// Независимые снимки с тем же ID не получают новые FilePath/FileHash общей карточки.
    /// </summary>
    private void OnFileChanged(MaterialDocument document)
    {
        BeforeDocumentRefreshed?.Invoke(document);
        var owner = OwnerOfObjectDocument(document);
        OnDocumentEdited(document, owner);
        foreach (var table in new[] { ObjectDocuments, CardDocuments })
        {
            if (table.FindRow(document) is { } row)
            {
                row.IsDirty = true;
                row.Refresh();
            }
        }

        RefreshAllObjectDocumentsFor(document, owner);
    }

    private void OnFileChanged(DesignDocument design)
    {
        if (Design.RowOf(design) is { } row)
        {
            row.IsDirty = true;
            row.Refresh();
        }

        MarkObjectChanged();
    }

    public void AttachFile(SupportingDocument scheme, string sourcePath) => ChangeSchemeFile(scheme, ImportFile(sourcePath, ObjectFolder, scheme.Id, "supporting"));

    public void DetachFile(SupportingDocument scheme) => ChangeSchemeFile(scheme, null);

    private void ChangeSchemeFile(SupportingDocument scheme, StoredFile? file) =>
        ChangeFile(scheme, file, Schemes.Editor.History, () => { Schemes.MarkEdited(scheme); MarkObjectChanged(); });

    public void AttachFile(DesignDocument design, string sourcePath) =>
        ChangeFile(design, ConstructionDesign?.Attach(design.Id, sourcePath) ?? ImportFile(sourcePath, ObjectFolder, design.Id, "design"),
            Design.History, () => OnFileChanged(design));

    public void DetachFile(DesignDocument design) =>
        ChangeFile(design, null, Design.History, () => OnFileChanged(design));

    /// <summary>Полный путь файла документа материала (null — файла нет).</summary>
    public string? FullPath(MaterialDocument d)
        => Files?.Resolve(DocumentRoot(d) ?? string.Empty, d.FilePath);

    private string? DocumentRoot(MaterialDocument d) =>
        Catalog.Materials.Any(c => c.Documents.Contains(d)) ? LibraryFolder : ObjectFolder;

    private string FileContext(IAttachedFile file)
    {
        if (file is SupportingDocument) return "supporting";
        if (file is DesignDocument) return "design";
        var document = (MaterialDocument)file;
        if (Catalog.Materials.FirstOrDefault(c => c.Documents.Contains(document)) is { } shared) return "card:" + shared.Id;
        if (Catalog.ObjectMaterials.FirstOrDefault(m => Catalog.AllDocumentsOf(m).Contains(document)) is { } material)
            return MaterialFileContext(material.Id);
        throw new InvalidOperationException("Владелец документа не найден");
    }

    private Material LocalSnapshot(Material card, Guid materialId)
    {
        var snapshot = card.Snapshot();
        foreach (var document in snapshot.Documents.Where(d => !string.IsNullOrWhiteSpace(d.FilePath)))
        {
            if (Files is null || ObjectFolder is null || LibraryFolder is null)
                throw new InvalidOperationException("Для снимка с файлами требуется хранилище объекта и библиотеки");
            var source = DocumentFileStatus.Inspect(Files, LibraryFolder, document.FilePath, document.FileHash);
            if (!source.Available) throw new IOException("Не удалось создать автономный снимок: " + source.Text);
            var stored = ImportFile(source.Path!, ObjectFolder, document.Id, MaterialFileContext(materialId),
                OriginalName(LibraryFolder, "card:" + card.Id, document));
            if (!string.Equals(stored.Hash, source.Hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("SHA-256 локальной копии не совпадает");
            if (Files is IVersionedDocumentFiles versions && stored.VersionId is { } version)
            {
                versions.BindVersion(ObjectFolder, MaterialFileContext(materialId), document.Id, version);
                TrackMaterialVersion(ObjectFolder, MaterialFileContext(materialId), document.Id, version);
            }
            document.FilePath = stored.RelativePath;
            document.FileHash = stored.Hash;
        }
        return snapshot;
    }

    public string? FullPath(string? relativeToObject) => Files?.Resolve(ObjectFolder ?? string.Empty, relativeToObject);

    // ===== Сохранение =====

    /// <summary>Изменения общей библиотеки для сохранения: изменённые и новые записи, удалённые НТД / люди / организации.</summary>
    public LibraryChanges CollectLibraryChanges()
        => IncludeRecoveredLibrary(CollectLiveLibraryChanges());

    private LibraryChanges CollectLiveLibraryChanges()
        => new LibraryChanges(
            Catalog.Materials.Where(m => _dirtyLibrary.Contains(m.Id) || LibraryMaterials.IsChanged(m)).ToList(),
            Catalog.NormativeDocuments.Where(n => _dirtyLibrary.Contains(n.Id) || Normative.IsChanged(n)).ToList(),
            Catalog.Organizations.Where(o => !o.IsObjectOnly && (_dirtyLibrary.Contains(o.Id) || Organizations.IsChanged(o))).ToList(),
            Catalog.Persons.Where(p => !p.IsObjectOnly && (_dirtyLibrary.Contains(p.Id) || Persons.IsChanged(p))).ToList(),
            Normative.Removed.Select(n => n.Id).ToList(),
            Organizations.Removed.Where(o => !o.IsObjectOnly).Select(o => o.Id).ToList(),
            Persons.Removed.Where(p => !p.IsObjectOnly).Select(p => p.Id).ToList(),
            LibraryMaterials.Removed.Select(m => m.Id).ToList()) { MaterialVersions = MaterialVersionEdits(LibraryFolder) };

    private readonly Dictionary<(string Root, string Context, Guid Document), Guid?> _materialVersions = [];
    public IReadOnlyList<MaterialVersionEdit> ObjectMaterialVersionEdits => MaterialVersionEdits(ObjectFolder);

    internal bool MaterialFolderNeedsSave(bool library, Guid id, IReadOnlyList<MaterialFolderMaterial> saved)
    {
        var previous = saved.SingleOrDefault(material => material.Id == id);
        if (previous is null) return true;
        if (_materialVersions.Keys.Any(edit => edit.Root == (library ? LibraryFolder : ObjectFolder) && edit.Context == previous.Context))
            return true;
        if (library && Catalog.Materials.SingleOrDefault(card => card.Id == id) is { } card)
            return _dirtyLibrary.Contains(id) || LibraryMaterials.IsChanged(card);
        if (!library && Catalog.ObjectMaterial(id) is { } material)
        {
            var current = MaterialFolderSource.FromObjectMaterial(material);
            return ObjectMaterials.IsChanged(material) || current.Name != previous.Name || current.Manufacturer != previous.Manufacturer ||
                current.Model != previous.Model || !current.Documents.SequenceEqual(previous.Documents) ||
                ObjectDocuments.HasContextChanges(material.Id);
        }
        return true;
    }

    private MaterialVersionEdit[] MaterialVersionEdits(string? root) => _materialVersions
        .Where(entry => entry.Key.Root == root).Select(entry => new MaterialVersionEdit(entry.Key.Context, entry.Key.Document, entry.Value)).ToArray();

    private void TrackMaterialVersion(string root, string context, Guid document, Guid? version) =>
        _materialVersions[(root, context, document)] = version;

    private Guid? PreferredMaterialVersion(IVersionedDocumentFiles files, string root, string context, Guid document) =>
        _materialVersions.TryGetValue((root, context, document), out var edited) ? edited : files.SavedMaterialVersion(root, context, document);

    /// <summary>Перед сохранением: связи рабочих актов на удалённые записи объекта снимаются (подписанные и отменённые акты защищены от тихой мутации).</summary>
    public void PrepareSave()
    {
        Schemes.CollectChanges();
        var materials = Catalog.ObjectMaterials.Select(m => m.Id).ToHashSet();
        var design = Catalog.DesignDocuments.Concat(Catalog.DesignChoices).Select(d => d.Id).ToHashSet();
        var assignments = Catalog.Assignments.Select(a => a.Id).ToHashSet();
        var supporting = Catalog.SupportingDocuments.Select(s => s.Id).ToHashSet();
        foreach (var act in _acts())
        {
            if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                continue;

            if (act.Materials.RemoveAll(m => !materials.Contains(m.ObjectMaterialId)) > 0)
                _changedActLinks.Add(act.Id);
            foreach (var m in act.Materials)
            {
                if (Catalog.ObjectMaterial(m.ObjectMaterialId) is { ExcludedDocumentIds.Count: > 0 } om)
                {
                    int before = m.DocumentIds.Count;
                    m.DocumentIds.ExceptWith(om.ExcludedDocumentIds);
                    if (m.DocumentIds.Count != before)
                        _changedActLinks.Add(act.Id);
                }
            }

            if (act.SupportingDocumentIds.RemoveAll(id => !supporting.Contains(id)) > 0)
                _changedActLinks.Add(act.Id);
            if (act.DesignRefs.RemoveAll(r => !design.Contains(r.DesignDocumentId)) > 0)
                _changedActLinks.Add(act.Id);
            foreach (var role in act.Signatories.Where(kv => !assignments.Contains(kv.Value)).Select(kv => kv.Key).ToList())
            {
                act.Signatories.Remove(role);
                _changedActLinks.Add(act.Id);
            }
        }
    }

    public void AcceptChanges()
    {
        _recoveredLibrary = null;
        _objectDirty = false;
        _dirtyLibrary.Clear();
        _changedActLinks.Clear();
        _materialVersions.Clear();
        Schemes.AcceptChanges([]);
        foreach (var t in AllTables())
        {
            t.AcceptChanges();
        }
        if (_allObjectDocumentsLoaded)
        {
            AllObjectDocuments.AcceptChanges();
            PruneDetachedAllObjectDocumentRows();
        }
    }

    private IEnumerable<IRecordTable> AllTables()
    {
        yield return ObjectMaterials;
        yield return ObjectDocuments;
        yield return LibraryMaterials;
        yield return CardDocuments;
        yield return Design;
        yield return Normative;
        yield return Organizations;
        yield return Persons;
        yield return Assignments;
    }

    private StoredFile ImportFile(string sourcePath, string? store, Guid? documentId = null, string context = "document", string? originalName = null)
    {
        if (Files is null || store is null)
        {
            throw new InvalidOperationException("Хранилище файлов недоступно");
        }

        var file = Files.Import(sourcePath, store);
        if (documentId is { } id && Files is IVersionedDocumentFiles versions)
            file = file with { VersionId = versions.Register(store, context, id, file, originalName ?? Path.GetFileName(sourcePath), bind: false).Id };
        return file;
    }

    private string? OriginalName(string? root, string context, MaterialDocument document) => root is not null && Files is IVersionedDocumentFiles files
        ? VersionFor(files.Inventory(root), context, document.Id, document, PreferredMaterialVersion(files, root, context, document.Id))?.OriginalName : null;

    private static FileVersion? VersionFor(FileInventory inventory, string context, Guid id, IAttachedFile document, Guid? preferred)
    {
        var record = inventory.Records.SingleOrDefault(r => r.Context == context && r.DocumentId == id);
        var bound = inventory.Links.SingleOrDefault(link => link.Context == context && link.DocumentId == id)?.VersionId;
        var matching = inventory.Versions.Where(version => version.FileRecordId == record?.Id && version.Sha256 == document.FileHash &&
            inventory.Locations.Any(location => location.VersionId == version.Id && SamePath(location.RelativePath, document.FilePath))).ToArray();
        return matching.FirstOrDefault(version => version.Id == preferred) ?? matching.FirstOrDefault(version => version.Id == bound) ?? matching.LastOrDefault();
    }

    private string ActsWhere(Func<Act, bool> predicate)
    {
        var mask = Catalog.Site.Settings.NumberMask;
        return string.Join("; ", _acts().Where(predicate).Select(a => ActNumbering.FinalNumber(a, mask)));
    }

    private readonly HashSet<Guid> _changedActLinks = [];
    public bool ActLinksChanged(Guid actId) => _changedActLinks.Contains(actId);

    private IUndoableAction RemoveActLinks<T>(IEnumerable<Guid> deleted, Func<Act, List<T>> links, Func<T, Guid> key)
    {
        var ids = deleted.ToHashSet();
        if (Acts.Any(act => act.Status is ActStatus.Signed or ActStatus.Cancelled && links(act).Any(item => ids.Contains(key(item)))))
            throw new InvalidOperationException("Запись используется в защищённой редакции акта.");
        var changes = new List<IUndoableAction>();
        foreach (var act in Acts.Where(a => a.Status is not (ActStatus.Signed or ActStatus.Cancelled)))
        {
            var list = links(act);
            var removed = list.Select((item, index) => (item, index)).Where(e => ids.Contains(key(e.item))).ToList();
            if (removed.Count == 0) continue;
            changes.Add(new DelegateAction("Связи АОСР", () =>
            {
                if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                    throw new InvalidOperationException("Редакция связанного акта защищена от отмены и повтора.");
                foreach (var (item, index) in removed)
                    if (!list.Any(x => key(x) == key(item))) list.Insert(Math.Min(index, list.Count), item);
                _changedActLinks.Add(act.Id);
            }, () =>
            {
                if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                    throw new InvalidOperationException("Редакция связанного акта защищена от отмены и повтора.");
                list.RemoveAll(item => ids.Contains(key(item)));
                _changedActLinks.Add(act.Id);
            }));
        }
        return new CompositeAction("Связи АОСР", changes);
    }

    private IUndoableAction AssignmentDeletion(HashSet<Guid> ids)
    {
        if (Acts.Any(act => act.Status is ActStatus.Signed or ActStatus.Cancelled && act.Signatories.Values.Any(ids.Contains)))
            throw new InvalidOperationException("Назначение используется в защищённой редакции акта.");
        var changes = new List<IUndoableAction>();
        foreach (var act in Acts.Where(a => a.Status is not (ActStatus.Signed or ActStatus.Cancelled)))
        {
            var removed = act.Signatories.Where(kv => ids.Contains(kv.Value)).ToArray();
            if (removed.Length == 0) continue;
            changes.Add(new DelegateAction("Подписанты АОСР", () =>
            {
                if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                    throw new InvalidOperationException("Редакция связанного акта защищена от отмены и повтора.");
                foreach (var (role, assignmentId) in removed)
                    if (!act.Signatories.ContainsKey(role)) act.SetSignatory(role, assignmentId);
                _changedActLinks.Add(act.Id);
            }, () =>
            {
                if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                    throw new InvalidOperationException("Редакция связанного акта защищена от отмены и повтора.");
                foreach (var (role, assignmentId) in removed)
                    if (act.Signatories.TryGetValue(role, out var current) && current == assignmentId)
                        act.SetSignatory(role, null);
                _changedActLinks.Add(act.Id);
            }));
        }
        var defaultRemoved = Catalog.Site.Settings.DefaultSignatories.Where(kv => ids.Contains(kv.Value)).ToArray();
        if (defaultRemoved.Length > 0)
        {
            changes.Add(new DelegateAction("Представители по умолчанию", () =>
            {
                var map = Catalog.Site.Settings.DefaultSignatories.ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var (role, id) in defaultRemoved)
                    if (!map.ContainsKey(role)) map[role] = id;
                Catalog.Site.Settings = Catalog.Site.Settings with { DefaultSignatories = map };
                MarkObjectChanged();
            }, () =>
            {
                var map = Catalog.Site.Settings.DefaultSignatories.ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var (role, id) in defaultRemoved)
                    if (map.TryGetValue(role, out var cur) && cur == id) map.Remove(role);
                Catalog.Site.Settings = Catalog.Site.Settings with { DefaultSignatories = map };
                MarkObjectChanged();
            }));
        }
        return new CompositeAction("Удаление назначений", changes);
    }

    private IUndoableAction DesignDeletion(HashSet<Guid> ids)
    {
        var removedLinks = ConstructionDesign is null ? ids : ids.Except(Catalog.DesignDocuments.Select(document => document.Id)).ToHashSet();
        var changes = new List<IUndoableAction> { RemoveActLinks(removedLinks, a => a.DesignRefs, r => r.DesignDocumentId) };
        foreach (var d in Design.Items.Where(d => d.SupersededById is { } next && ids.Contains(next)))
        {
            var next = d.SupersededById;
            void Set(Guid? value) { d.SupersededById = value; Design.RowOf(d)?.Refresh(); }
            changes.Add(new DelegateAction("Связь редакций", () => Set(next), () => Set(null)));
        }
        return new CompositeAction("Удаление РД", changes);
    }

    private IUndoableAction DocumentDeletion(HashSet<Guid> ids) => DocumentDeletion(_currentObjectMaterial?.Id, ids);

    private IUndoableAction DocumentDeletion(Guid? materialId, HashSet<Guid> ids)
    {
        if (Acts.Any(act => act.Status is ActStatus.Signed or ActStatus.Cancelled &&
            act.Materials.Any(item => item.ObjectMaterialId == materialId && item.DocumentIds.Overlaps(ids))))
            throw new InvalidOperationException("Документ используется в защищённой редакции акта.");
        var changes = new List<IUndoableAction>();
        foreach (var act in Acts.Where(a => a.Status is not (ActStatus.Signed or ActStatus.Cancelled)))
        {
            foreach (var m in act.Materials.Where(m => m.ObjectMaterialId == materialId))
            {
                var selected = m.DocumentIds.Intersect(ids).ToArray();
                if (selected.Length == 0) continue;
                void Apply(bool restore)
                {
                    if (act.Status is ActStatus.Signed or ActStatus.Cancelled)
                        throw new InvalidOperationException("Редакция связанного акта защищена от отмены и повтора.");
                    var current = act.Materials.FirstOrDefault(item => item.ObjectMaterialId == materialId);
                    if (current is null)
                    {
                        if (restore) throw new InvalidOperationException("Материал акта изменился.");
                        return;
                    }
                    if (restore) current.DocumentIds.UnionWith(selected);
                    else current.DocumentIds.ExceptWith(selected);
                    _changedActLinks.Add(act.Id);
                }
                changes.Add(new DelegateAction("Выбор документов", () => Apply(true), () => Apply(false)));
            }
        }
        return new CompositeAction("Выбор документов", changes);
    }

    private void Sync<T>(IReadOnlyList<T> rows, IReadOnlyList<T> current, Action<T> add, Func<Guid, bool> remove, Action<IEnumerable<Guid>>? reorder, Func<T, Guid> key)
    {
        var inRows = rows.Select(key).ToHashSet();
        foreach (var item in current.Where(x => !inRows.Contains(key(x))).ToList())
        {
            remove(key(item));
        }

        foreach (var item in rows)
        {
            add(item);
        }

        reorder?.Invoke(rows.Select(key));
        if (typeof(T) == typeof(Person) || typeof(T) == typeof(Organization))
        {
            RefreshChoices();
        }

        MarkObjectChanged();
    }

    private void SyncObjectDocuments(IReadOnlyList<MaterialDocument> rows)
    {
        if (_currentObjectMaterial is { } om) SyncObjectDocuments(om, rows);
    }

    private void SyncObjectDocuments(ObjectMaterial om, IReadOnlyList<MaterialDocument> rows)
    {
        om.Documents.Clear();
        om.Documents.AddRange(rows.Where(d => d.Scope == MaterialDocumentScope.Object));
        ObjectMaterials.RowOf(om)?.Refresh();
        SyncAllObjectDocumentsLive(om);
        MarkObjectChanged();
    }

    private void SyncCardDocuments(IReadOnlyList<MaterialDocument> rows)
    {
        if (_currentCard is { } card) SyncCardDocuments(card, rows);
    }

    private void SyncCardDocuments(Material card, IReadOnlyList<MaterialDocument> rows)
    {
        card.Documents.Clear();
        card.Documents.AddRange(rows);
        MarkLibraryChanged(card.Id);
        LibraryMaterials.RowOf(card)?.Refresh();
    }

    private void OnDocumentEdited(MaterialDocument d, ObjectMaterial? knownOwner = null, bool skipAllDocsRefresh = false)
    {
        var owner = knownOwner ?? OwnerOfObjectDocument(d);
        if (owner is not null)
        {
            ObjectMaterials.RowOf(owner)?.Refresh();
        }
        else if (d.Scope == MaterialDocumentScope.Object)
        {
            ObjectMaterials.RefreshAll();
        }

        if (!skipAllDocsRefresh)
            RefreshAllObjectDocumentsFor(d, owner);

        if (d.Scope == MaterialDocumentScope.Shared)
        {
            var card = Catalog.Materials.FirstOrDefault(m => m.Documents.Contains(d));
            if (card is not null)
            {
                MarkLibraryChanged(card.Id);
                LibraryMaterials.RowOf(card)?.Refresh();
            }
            else
                MarkObjectChanged();
        }
        else
        {
            MarkObjectChanged();
        }
    }

    private void RefreshChoices()
    {
        ReplaceChoices(PersonChoices, Catalog.Persons.Select(p => p.FullName));
        ReplaceChoices(OrganizationChoices, Catalog.Organizations.Select(o => o.Name));

        static void ReplaceChoices(List<string> choices, IEnumerable<string> names)
        {
            if (CellReplay.IsActive)
            {
                string[] before = choices.ToArray();
                CellReplay.OnRollback(() =>
                {
                    choices.Clear();
                    choices.AddRange(before);
                });
            }
            choices.Clear();
            choices.AddRange(names.Where(n => n.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase));
        }
    }

    /// <summary>
    /// Новое назначение — пустое: человек и организация выбираются явно (никаких «первых записей справочника»,
    /// чтобы случайно не сохранить неверного подписанта). Организация и должность предлагаются из карточки человека.
    /// </summary>
    private PersonAssignment NewAssignment() => new() { ObjectId = Catalog.Site.Id };

    /// <summary>
    /// Назначить человека: организация и должность (если ещё не заданы) подставляются из текущих данных его карточки —
    /// пользователь может их изменить. Значения копируются в назначение (снимок): дальнейшая правка карточки человека
    /// это назначение не меняет.
    /// </summary>
    public static void ApplyPersonDefaults(PersonAssignment assignment, Person person)
    {
        if (assignment.PersonId != person.Id)
        {
            assignment.PersonNameSnapshot = null;
            assignment.PersonNrsSnapshot = null;
        }
        assignment.PersonId = person.Id;
        if (assignment.OrganizationId == Guid.Empty && person.CurrentOrganizationId is { } org)
        {
            assignment.OrganizationId = org;
        }

        if (assignment.Position.Trim().Length == 0 && person.CurrentPosition.Trim().Length > 0)
        {
            assignment.Position = person.CurrentPosition.Trim();
        }
    }

    private sealed record AssignmentPersonState(Guid PersonId, string? Name, string? Nrs, Guid OrganizationId, string Position)
    {
        public static AssignmentPersonState Capture(PersonAssignment row) =>
            new(row.PersonId, row.PersonNameSnapshot, row.PersonNrsSnapshot, row.OrganizationId, row.Position);

        public void Restore(PersonAssignment row) =>
            (row.PersonId, row.PersonNameSnapshot, row.PersonNrsSnapshot, row.OrganizationId, row.Position) =
            (PersonId, Name, Nrs, OrganizationId, Position);
    }

    private sealed record AssignmentOrganizationState(Guid Id, string? Name, string? Requisites)
    {
        public static AssignmentOrganizationState Capture(PersonAssignment row) =>
            new(row.OrganizationId, row.OrganizationNameSnapshot, row.OrganizationRequisitesOverride);

        public void Restore(PersonAssignment row) =>
            (row.OrganizationId, row.OrganizationNameSnapshot, row.OrganizationRequisitesOverride) = (Id, Name, Requisites);
    }

    /// <summary>Что мешает сохранению (незаполненные назначения). Пусто — можно сохранять.</summary>
    public IReadOnlyList<string> ValidateForSave()
    {
        var problems = AllTables().SelectMany(table => table.ValidateContextInputs()).Concat(Schemes.Editor.ValidateInputs()).ToList();
        if (_allObjectDocumentsLoaded)
        {
            var reportedObjectDocErrors = new HashSet<(Guid DocId, string Key)>();
            foreach (var objDocRow in ObjectDocuments.DraftRows)
            {
                if (!objDocRow.HasErrors) continue;
                foreach (var col in ObjectDocuments.Columns.All.Where(c => c.IsEditable))
                {
                    if (objDocRow.GetInputError(col.Key) is not null)
                        reportedObjectDocErrors.Add((objDocRow.Item.Id, col.Key));
                }
            }

            int rowIndex = 0;
            foreach (var row in AllObjectDocuments.Rows)
            {
                rowIndex++;
                if (!row.HasErrors) continue;
                foreach (var col in AllObjectDocuments.Columns.All.Where(c => c.IsEditable))
                {
                    if (row.GetInputError(col.Key) is { } error &&
                        !reportedObjectDocErrors.Contains((row.Item.DocumentId, col.Key)))
                    {
                        problems.Add($"Строка {rowIndex}, «{col.Header}»: {error}");
                    }
                }
            }
        }
        foreach (var material in Catalog.ObjectMaterials.Where(m => ObjectMaterials.IsChanged(m) && string.IsNullOrWhiteSpace(Catalog.ObjectNameOf(m))))
            problems.Add($"Материал объекта {material.LegacyId?.ToString(CultureInfo.InvariantCulture) ?? "без номера"}: укажите наименование");
        foreach (var person in Catalog.Persons.Where(p => !p.IsObjectOnly && p.CurrentOrganizationId is { } id && Catalog.Organization(id)?.IsObjectOnly == true))
            problems.Add($"Общий человек «{person.FullName}»: текущая организация принадлежит только объекту");
        int n = 0;
        foreach (var a in Catalog.Assignments)
        {
            n++;
            if (!a.IsComplete)
            {
                string who = Catalog.Person(a.PersonId)?.FullName is { Length: > 0 } name ? name : "человек не выбран";
                problems.Add($"Назначение {n} ({who}): выберите " + (a.PersonId == Guid.Empty ? "человека" : "организацию") + " (раздел «Люди»)");
            }
        }

        return problems;
    }

    /// <summary>
    /// Новая редакция записи РД: создаётся новая запись (шифр, раздел, листы, организация — как у прежней), прежняя
    /// помечается заменённой и не удаляется. Акты, где выбрана прежняя редакция, не меняются; новым актам предлагается новая.
    /// </summary>
    public DesignDocument NewDesignRevision(DesignDocument current, string revision)
    {
        var next = current.NewRevision(revision.Trim());
        int index = Design.Rows.ToList().FindIndex(r => ReferenceEquals(r.Item, current));
        Guid? previous = current.SupersededById;
        void SetSuccessor(Guid? id)
        {
            current.SupersededById = id;
            Design.RowOf(current)?.Refresh();
            MarkObjectChanged();
        }
        Design.Add(next, index + 1, new DelegateAction("Новая редакция РД", () => SetSuccessor(previous), () => SetSuccessor(next.Id)));
        return next;
    }

    // ===== Схемы таблиц =====

    private RecordSchema<ObjectMaterial> ObjectMaterialSchema()
    {
        var schema = new RecordSchema<ObjectMaterial>(
        [
            RecordField<ObjectMaterial>.Text("DisplayName", "Название на объекте (по смете)", m => m.DisplayName, (m, v) => m.DisplayName = v, 260),
            RecordField<ObjectMaterial>.ReadOnly("Canonical", "Происхождение", m => m.MaterialId == Guid.Empty ? "Только этот объект" : Catalog.ObjectCard(m)?.Name ?? "(нет карточки)", 260),
            RecordField<ObjectMaterial>.Text("Brand", "Марка / тип", m => m.MaterialId == Guid.Empty ? m.LocalBrand : Catalog.ObjectCard(m)?.Brand ?? string.Empty, (m, v) => m.LocalBrand = v, 110),
            RecordField<ObjectMaterial>.Text("Manufacturer", "Производитель", m => m.MaterialId == Guid.Empty ? m.LocalManufacturer : Catalog.ObjectCard(m)?.Manufacturer ?? string.Empty, (m, v) => m.LocalManufacturer = v, 140),
            RecordField<ObjectMaterial>.Text("Category", "Категория", m => m.MaterialId == Guid.Empty ? m.LocalCategory : Catalog.ObjectCard(m)?.Category ?? string.Empty, (m, v) => m.LocalCategory = v, 110),
            RecordField<ObjectMaterial>.Text("Unit", "Ед. изм.", m => m.MaterialId == Guid.Empty ? m.LocalUnit : Catalog.ObjectCard(m)?.Unit ?? string.Empty, (m, v) => m.LocalUnit = v, 75),
            RecordField<ObjectMaterial>.ReadOnly("Docs", "Документы на объекте", DocumentsSummary, 200),
            RecordField<ObjectMaterial>.Bool("Ready", "Готов к АОСР", m => m.IsReadyForAosr, (m, v) => m.IsReadyForAosr = v),
            RecordField<ObjectMaterial>.Bool("Attention", "Требует внимания", m => m.NeedsAttention, (m, v) => m.NeedsAttention = v),
            RecordField<ObjectMaterial>.ReadOnly("Status", "Статус", MaterialStatus, 140),
            RecordField<ObjectMaterial>.Text("Note", "Примечание", m => m.Note, (m, v) => m.Note = v, 160),
            RecordField<ObjectMaterial>.ReadOnly("Acts", "Акты", ActsUsing, 160),
        ])
        {
            ReadOnlyReasonOf = (m, key) => m.MaterialId != Guid.Empty && (key is "Brand" or "Manufacturer" or "Category" or "Unit")
                ? "Реквизиты общей карточки меняются в общей библиотеке" : null,
            RowMark = m => string.IsNullOrWhiteSpace(Catalog.ObjectNameOf(m)) ? "Укажите название материала" : null,
        };
        schema.OnEdited = (material, key) =>
        {
            if (key == "DisplayName")
            {
                if (ReferenceEquals(material, _currentObjectMaterial)) ObjectDocuments.RefreshAll();
                RefreshAllObjectDocumentsForMaterial(material);
            }
            MarkObjectChanged();
        };
        return schema;
    }

    public string MaterialStatus(ObjectMaterial material)
    {
        var documents = Catalog.DocumentsOf(material);
        if (material.NeedsAttention || documents.Any(d => d.NeedsAttention)) return "Требует внимания";
        if (material.IsReadyForAosr) return "Готов";
        var card = Catalog.ObjectCard(material);
        return documents.Count > 0 || material.Note.Length > 0 || material.LocalBrand.Length > 0 || material.LocalManufacturer.Length > 0 || material.LocalCategory.Length > 0 || material.LocalUnit.Length > 0 ||
            (card is not null && (card.Brand.Length > 0 || card.Manufacturer.Length > 0 || card.Category.Length > 0 || card.Unit.Length > 0 || card.Note.Length > 0)) ? "В работе" : "Пусто";
    }

    /// <summary>«общих 2 из 3 · объекта 1 · файлов 2/3 · ! 1» — сводка документов материала на объекте.</summary>
    private string DocumentsSummary(ObjectMaterial m)
    {
        var shared = Catalog.ObjectCard(m)?.Documents ?? [];
        var available = Catalog.DocumentsOf(m);
        int used = shared.Count(m.Uses);
        string text = used == shared.Count ? $"общих {shared.Count}" : $"общих {used} из {shared.Count}";
        text += $" · объекта {m.Documents.Count}";
        if (available.Count > 0)
        {
            text += $" · файлов {available.Count(d => d.FilePath is not null)}/{available.Count}";
        }

        int attention = available.Count(d => d.NeedsAttention);
        return attention > 0 ? text + $" · ! {attention}" : text;
    }

    private RecordSchema<Material> CardSchema()
    {
        var schema = new RecordSchema<Material>(
        [
            RecordField<Material>.Text("Name", "Наименование (каноническое)", m => m.Name, (m, v) => m.Name = v, 280),
            RecordField<Material>.Text("Brand", "Марка / тип", m => m.Brand, (m, v) => m.Brand = v, 110),
            RecordField<Material>.Text("Manufacturer", "Производитель", m => m.Manufacturer, (m, v) => m.Manufacturer = v, 150),
            RecordField<Material>.Text("Category", "Категория", m => m.Category, (m, v) => m.Category = v, 120),
            RecordField<Material>.Text("Unit", "Ед. изм.", m => m.Unit, (m, v) => m.Unit = v, 60),
            RecordField<Material>.ReadOnly("Docs", "Общих документов", m => m.Documents.Count.ToString(CultureInfo.InvariantCulture), 90),
            RecordField<Material>.ReadOnly("DocumentStatus", "Статус документов",
                m => m.Documents.Any(document => document.NeedsAttention) ? "Требует внимания" : "", 145),
            RecordField<Material>.ReadOnly("OnObject", "На объекте", m => Catalog.ObjectMaterialFor(m.Id) is { } om ? Catalog.ObjectNameOf(om) : string.Empty, 200),
            RecordField<Material>.Bool("Archived", "Архив", m => m.IsArchived, (m, v) => m.IsArchived = v),
            RecordField<Material>.Text("Note", "Примечание", m => m.Note, (m, v) => m.Note = v, 160),
        ])
        {
            Clone = m => new Material { Name = m.Name, Brand = m.Brand, Manufacturer = m.Manufacturer, Category = m.Category, Unit = m.Unit, Note = m.Note },
        };
        schema.OnEdited = (m, key) =>
        {
            if (key == "Name" && ReferenceEquals(m, _currentCard)) CardDocuments.RefreshAll();
            MarkLibraryChanged(m.Id);
        };
        return schema;
    }

    private ObjectMaterial? OwnerOfObjectDocument(MaterialDocument d) =>
        _currentObjectMaterial is { } cur && Catalog.AllDocumentsOf(cur).Contains(d)
            ? cur
            : Catalog.ObjectMaterials.FirstOrDefault(m => Catalog.AllDocumentsOf(m).Contains(d));

    private Material? OwnerOfCardDocument(MaterialDocument d) =>
        _currentCard is { } cur && cur.Documents.Contains(d)
            ? cur
            : Catalog.Materials.FirstOrDefault(c => c.Documents.Contains(d));

    private RecordSchema<MaterialDocument> DocumentSchema(bool objectContext)
    {
        var fields = new List<RecordField<MaterialDocument>>();
        if (objectContext)
        {
            fields.Add(RecordField<MaterialDocument>.Bool("UsedOnObject", "Используется на объекте",
                d => OwnerOfObjectDocument(d)?.Uses(d) ?? true,
                (d, v) =>
                {
                    if (OwnerOfObjectDocument(d) is { } om)
                    {
                        SetUsedOnObject(om, d, v);
                    }
                }, 96, allowPaste: false) with { OwnHistory = true });
        }

        fields.AddRange(
        [
            new RecordField<MaterialDocument>(new GridColumn("Attention", "Отметка", CellKind.Choice, true, AttentionChoices),
                d => d.HasAttentionMark ? AttentionMarked : AttentionNone,
                (d, v) =>
                {
                    string t = v.Trim();
                    d.HasAttentionMark = t.Length > 0 && !string.Equals(t, AttentionNone, StringComparison.CurrentCultureIgnoreCase)
                                       && !string.Equals(t, "нет", StringComparison.CurrentCultureIgnoreCase);
                    return null;
                }, Width: 150),
            RecordField<MaterialDocument>.Text("AttentionNote", "Причина отметки / что сделать", d => d.AttentionNote, (d, v) => d.AttentionNote = v, 200),
            RecordField<MaterialDocument>.ReadOnly("CompletenessWarning", "Комплектность",
                d => d.CompletenessWarning ?? "", 220),
            RecordField<MaterialDocument>.ReadOnly("Scope", "Источник", d => d.Scope == MaterialDocumentScope.Shared
                ? objectContext ? "Снимок общей карточки" : "Общая библиотека" : "Объект / партия", 155),
            RecordField<MaterialDocument>.Text("Kind", "Тип документа", d => d.Kind, (d, v) => d.Kind = v, 170),
            RecordField<MaterialDocument>.ReadOnly("RecognitionTitle", "Заголовок документа",
                d => MaterialDocumentTitle(d, objectContext
                    ? (OwnerOfObjectDocument(d) is { } owner ? Catalog.ObjectNameOf(owner) : null)
                    : OwnerOfCardDocument(d)?.Name), 260),
            RecordField<MaterialDocument>.Text("Number", "Номер", d => d.Number, (d, v) => d.Number = v, 170),
            MaterialDateField("Date", "Дата документа / с", null),
            MaterialDateField("ValidUntil", "Действует до", MaterialDateSlot.Until, DocumentDateMeaning.Expiration),
            RecordField<MaterialDocument>.ReadOnly("ValidityStatus", "Состояние срока", d =>
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                return d.Dates.ValidUntil is { State: DocumentDateState.Recorded, Value: { } until } &&
                    new MaterialDateValue(today.Year, today.Month, today.Day).IsAfter(until) ? "Срок истёк" : "";
            }, 135),
            RecordField<MaterialDocument>.Int("Sheets", "Листов", d => d.SheetCount, (d, v) => d.SheetCount = v),
            RecordField<MaterialDocument>.Text("Issuer", "Кем выдан / производитель", d => d.Issuer, (d, v) => d.Issuer = v, 150),
            RecordField<MaterialDocument>.ReadOnly("File", "Имя файла", d => d.FilePath is null ? "" : MaterialFileName(d,
                objectContext
                    ? (OwnerOfObjectDocument(d) is { } owner ? Catalog.ObjectNameOf(owner) : null)
                    : OwnerOfCardDocument(d)?.Name), 320),
            RecordField<MaterialDocument>.ReadOnly("FileState", "Файл на диске", FileState, 90),
            RecordField<MaterialDocument>.Text("Note", "Примечание", d => d.Note, (d, v) => d.Note = v, 140),
            RecordField<MaterialDocument>.ReadOnly("InAct", "Как в акте", AosrProjection.MaterialDocumentText, 240),
        ]);
        var schema = new RecordSchema<MaterialDocument>(fields)
        {
            Clone = d => d.CopyAs(objectContext ? MaterialDocumentScope.Object : MaterialDocumentScope.Shared),
            RowMark = d => d.NeedsAttention
                ? "Требует внимания" + (d.AttentionReason.Length > 0 ? ": " + d.AttentionReason : string.Empty)
                : d.Dates.LegacyNeedsReview ? "Сверьте прежнюю запись дат." : null,
            Validate = (d, key) => key is "Date" or "ValidUntil" && d.Dates.ValidFrom?.Value is { } from &&
                d.Dates.ValidUntil?.Value is { } until && from.IsAfter(until) ? "Начало действия позже окончания." : null,
            ReadOnlyReasonOf = objectContext
                ? (d, key) => key switch
                {
                    // Применимость на объекте и пользовательская отметка — не правка содержания общей карточки.
                    "UsedOnObject" when d.Scope == MaterialDocumentScope.Object =>
                        "Документ объекта / партии всегда используется на этом объекте",
                    "UsedOnObject" when OwnerOfObjectDocument(d) is { } om && _acts().Any(a =>
                        a.Status is ActStatus.Signed or ActStatus.Cancelled &&
                        a.Materials.Any(m => m.ObjectMaterialId == om.Id && m.DocumentIds.Contains(d.Id))) =>
                        "Документ используется в защищённой редакции акта",
                    "UsedOnObject" => null,
                    "Attention" or "AttentionNote" => null,
                    _ => d.Scope == MaterialDocumentScope.Shared ? "Снимок документа объекта защищён от изменения реквизитов" : null,
                }
                : null,
        };
        schema.OnEdited = (d, _) => OnDocumentEdited(d);
        if (objectContext)
            schema.OnCellStateChanged = OnObjectDocumentCellStateChanged;
        return schema;
    }

    private static RecordField<MaterialDocument> MaterialDateField(string key, string header, MaterialDateSlot? slot,
        DocumentDateMeaning? meaning = null) => new(new GridColumn(key, header, CellKind.Text),
        document => MaterialDocumentDates.EditText(document.Dates.Get(slot ?? document.Dates.PrimarySlot)),
        (document, text) =>
        {
            var target = slot ?? document.Dates.PrimarySlot;
            if (slot is null && text.TrimStart().StartsWith("с ", StringComparison.OrdinalIgnoreCase))
            {
                target = MaterialDateSlot.From;
                text = text.TrimStart()[2..];
            }
            var previous = document.Dates.Get(target);
            var inputMeaning = target == MaterialDateSlot.From ? DocumentDateMeaning.ValidFrom :
                meaning ?? previous?.Meaning ?? MaterialDocumentCompleteness.DefaultDateMeaning(document.Kind);
            var error = MaterialDocumentDates.ParseInput(text, inputMeaning, out var date);
            if (error is null && (date is null ? previous is not null :
                previous is null || previous.Value != date.Value || previous.State != date.State ||
                previous.Meaning != date.Meaning || previous.NeedsReview))
                document.Dates = document.Dates.WithDate(target, date);
            return error;
        }, Width: 115, Capture: document => document.Dates,
        Restore: (document, state) => document.Dates = (MaterialDocumentDates)state);

    public void EditMaterialDocumentDates(MaterialDocument document, MaterialDocumentDates dates)
    {
        var table = Catalog.Materials.Any(c => c.Documents.Contains(document)) ? CardDocuments :
            document.Scope == MaterialDocumentScope.Object ? ObjectDocuments : null;
        bool known = table?.FindRow(document) is not null ||
            (_allObjectDocumentsLoaded && AllObjectDocuments.Rows.Any(r => ReferenceEquals(r.Item.Document, document)));
        if (table is null || !known || document.Dates == dates) return;
        var previous = document.Dates;
        var action = new DelegateAction("Редактирование дат документа", () => Apply(previous), () => Apply(dates));
        action.Redo();
        table.History.Push(action);

        void Apply(MaterialDocumentDates value)
        {
            document.Dates = value;
            OnFileChanged(document);
        }
    }

    private const string AttentionNone = "Без отметки";
    private const string AttentionMarked = "! Требует внимания";
    private static readonly IReadOnlyList<string> AttentionChoices = [AttentionNone, AttentionMarked];

    private RecordSchema<DesignDocument> DesignSchema()
    {
        var schema = new RecordSchema<DesignDocument>(
        [
            RecordField<DesignDocument>.Text("Code", "Шифр", d => d.Code, (d, v) => d.Code = v, 130),
            RecordField<DesignDocument>.Text("Section", "Название раздела (или «шифр + название»)", d => d.Section, (d, v) => d.Section = v, 300),
            RecordField<DesignDocument>.Text("Sheets", "Листы", d => d.Sheets, (d, v) => d.Sheets = v, 90),
            RecordField<DesignDocument>.Text("Revision", "Ревизия / изм.", d => d.Revision, (d, v) => d.Revision = v, 90),
            RecordField<DesignDocument>.Text("IssueDate", "Дата", d => d.IssueDate, (d, v) => d.IssueDate = v, 90),
            RecordField<DesignDocument>.ReadOnly("State", "Состояние", d => d.IsSuperseded ? "заменена новой редакцией" : "действует", 150),
            RecordField<DesignDocument>.Text("Organization", "Организация, ГИП", d => d.OrganizationText, (d, v) => d.OrganizationText = v, 220),
            RecordField<DesignDocument>.ReadOnly("File", "Имя файла", d => d.FilePath is null ? string.Empty : FileName(d), 200),
            RecordField<DesignDocument>.ReadOnly("FileState", "Файл на диске", FileState, 90),
            RecordField<DesignDocument>.Text("Note", "Примечание", d => d.Note, (d, v) => d.Note = v, 150),
            RecordField<DesignDocument>.ReadOnly("Acts", "Акты", ActsUsingDesign, 160),
            RecordField<DesignDocument>.ReadOnly("InAct", "Как в п. 2", d => AosrProjection.DesignTexts([d]).Point2, 260),
        ])
        {
            Clone = d => new DesignDocument { ObjectId = d.ObjectId, Code = d.Code, Section = d.Section, Sheets = d.Sheets, OrganizationText = d.OrganizationText, Revision = d.Revision, IssueDate = d.IssueDate, Note = d.Note },
        };
        schema.OnEdited = (_, _) => MarkObjectChanged();
        return schema;
    }

    private RecordSchema<NormativeDocument> NormativeSchema()
    {
        var schema = new RecordSchema<NormativeDocument>(
        [
            RecordField<NormativeDocument>.Text("Designation", "Обозначение", n => n.Designation, (n, v) => n.Designation = v, 240),
            RecordField<NormativeDocument>.Text("Title", "Наименование", n => n.Title, (n, v) => n.Title = v, 460),
            RecordField<NormativeDocument>.Text("Status", "Статус", n => n.Status, (n, v) => n.Status = v, 100),
            RecordField<NormativeDocument>.Text("Note", "Примечание", n => n.Note, (n, v) => n.Note = v, 160),
        ])
        {
            Clone = n => new NormativeDocument { Designation = n.Designation, Title = n.Title, Status = n.Status, Note = n.Note },
        };
        schema.OnEdited = (n, _) => MarkLibraryChanged(n.Id);
        return schema;
    }

    private RecordSchema<Organization> OrganizationSchema()
    {
        var schema = new RecordSchema<Organization>(
        [
            RecordField<Organization>.Text("Name", "Наименование", o => o.Name, (o, v) => o.Name = v, 260),
            RecordField<Organization>.Text("Requisites", "Реквизиты (ОГРН, ИНН, адрес, СРО — как в акте)", o => o.Requisites, (o, v) => o.Requisites = v, 620),
            RecordField<Organization>.ReadOnly("Origin", "Происхождение", o => o.IsObjectOnly ? "Только этот объект" : "Общая библиотека", 150),
        ])
        {
            Clone = o => new Organization { Name = o.Name, Requisites = o.Requisites, IsObjectOnly = o.IsObjectOnly },
        };
        schema.OnEdited = (o, _) =>
        {
            if (o.IsObjectOnly) MarkObjectChanged(); else MarkLibraryChanged(o.Id);
            RefreshChoices();
        };
        return schema;
    }

    private RecordSchema<Person> PersonSchema()
    {
        var schema = new RecordSchema<Person>(
        [
            RecordField<Person>.Text("FullName", "ФИО", p => p.FullName, (p, v) => p.FullName = v, 260),
            RecordField<Person>.Text("Nrs", "Номер в НРС и дата", p => p.NrsNumber, (p, v) => p.NrsNumber = v, 260),
            RecordField<Person>.ReadOnly("Origin", "Происхождение", p => p.IsObjectOnly ? "Только этот объект" : "Общая библиотека", 150),
            new RecordField<Person>(new GridColumn("CurrentOrganization", "Текущая организация (для новых назначений)", CellKind.Choice, true, OrganizationChoices),
                p => p.CurrentOrganizationId is { } o ? Catalog.Organization(o)?.Name ?? string.Empty : string.Empty,
                (p, v) =>
                {
                    if (v.Trim().Length == 0)
                    {
                        p.CurrentOrganizationId = null;
                        return null;
                    }

                    var organizations = Catalog.Organizations.Where(x => string.Equals(x.Name, v.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
                    if (organizations.Count == 0)
                    {
                        return "Нет такой организации в разделе «Организации»";
                    }

                    if (organizations.Count > 1) return "Несколько организаций с таким названием: уточните записи в разделе «Организации»";
                    var o = organizations[0];
                    if (!p.IsObjectOnly && o.IsObjectOnly) return "Общая карточка человека не может ссылаться на организацию только этого объекта";

                    p.CurrentOrganizationId = o.Id;
                    return null;
                }, Width: 230),
            RecordField<Person>.Text("CurrentPosition", "Текущая должность (для новых назначений)", p => p.CurrentPosition, (p, v) => p.CurrentPosition = v, 220),
        ])
        {
            Clone = p => new Person { FullName = p.FullName, NrsNumber = p.NrsNumber, CurrentOrganizationId = p.CurrentOrganizationId, CurrentPosition = p.CurrentPosition, IsObjectOnly = p.IsObjectOnly },
        };
        schema.OnEdited = (p, _) =>
        {
            if (p.IsObjectOnly) MarkObjectChanged(); else MarkLibraryChanged(p.Id);
            RefreshChoices();
        };
        return schema;
    }

    private RecordSchema<PersonAssignment> AssignmentSchema()
    {
        string? SetPerson(PersonAssignment a, string v)
        {
            var people = Catalog.Persons.Where(x => string.Equals(x.FullName, v.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
            if (people.Count == 0)
            {
                return "Нет такого человека в разделе «Люди»";
            }

            if (people.Count > 1) return "Несколько людей с таким ФИО: уточните записи в разделе «Люди»";
            var p = people[0];

            ApplyPersonDefaults(a, p);
            return null;
        }

        string? SetOrg(PersonAssignment a, string v)
        {
            var organizations = Catalog.Organizations.Where(x => string.Equals(x.Name, v.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
            if (organizations.Count == 0)
            {
                return "Нет такой организации в разделе «Организации»";
            }

            if (organizations.Count > 1) return "Несколько организаций с таким названием: уточните записи в разделе «Организации»";
            var o = organizations[0];

            if (a.OrganizationId != o.Id)
            {
                a.OrganizationNameSnapshot = null;
                a.OrganizationRequisitesOverride = null;
            }
            a.OrganizationId = o.Id;
            return null;
        }

        string? SetHints(PersonAssignment a, string v)
        {
            var hints = new HashSet<SignatoryRole>();
            foreach (string part in v.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (SignatoryRoles.FromLegacyHint(part) is not { } role)
                {
                    return "Роли: СК Заказчика, Генподрядчик, СК Генподрядчика, Авторский надзор, Подрядчик, Иное лицо";
                }

                hints.Add(role);
            }

            a.RoleHints.Clear();
            a.RoleHints.UnionWith(hints);
            return null;
        }

        var schema = new RecordSchema<PersonAssignment>(
        [
            new RecordField<PersonAssignment>(new GridColumn("Person", "ФИО", CellKind.Choice, true, PersonChoices),
                a => a.PersonNameSnapshot ?? Catalog.Person(a.PersonId)?.FullName ?? string.Empty, SetPerson, Width: 220,
                Capture: AssignmentPersonState.Capture, Restore: (a, state) => ((AssignmentPersonState)state).Restore(a)),
            new RecordField<PersonAssignment>(new GridColumn("Organization", "Организация", CellKind.Choice, true, OrganizationChoices),
                a => a.OrganizationNameSnapshot ?? Catalog.Organization(a.OrganizationId)?.Name ?? string.Empty, SetOrg, Width: 200,
                Capture: AssignmentOrganizationState.Capture, Restore: (a, state) => ((AssignmentOrganizationState)state).Restore(a)),
            RecordField<PersonAssignment>.Text("Position", "Должность", a => a.Position, (a, v) => a.Position = v, 200),
            RecordField<PersonAssignment>.Text("Authority", "Документ о полномочиях (приказ №, дата)", a => a.AuthorityDocument, (a, v) => a.AuthorityDocument = v, 260),
            new RecordField<PersonAssignment>(new GridColumn("Roles", "Обычно подписывает как (подсказка)", CellKind.Text), a => string.Join(", ", a.RoleHints.Order().Select(r => r == SignatoryRole.Other1 ? "Иное лицо" : SignatoryRoles.Title(r))), SetHints, Width: 200),
            RecordField<PersonAssignment>.DateField("From", "Действует с", a => a.ValidFrom, (a, v) => a.ValidFrom = v),
            RecordField<PersonAssignment>.DateField("To", "Действует по", a => a.ValidTo, (a, v) => a.ValidTo = v),
        ])
        {
            // Пустое назначение подсвечивается: человек и организация выбираются явно.
            Validate = (a, key) => key switch
            {
                "Person" when a.PersonId == Guid.Empty => "Выберите человека",
                "Organization" when a.OrganizationId == Guid.Empty => "Выберите организацию",
                _ => null,
            },
            Clone = a => new PersonAssignment
            {
                PersonId = a.PersonId,
                OrganizationId = a.OrganizationId,
                ObjectId = a.ObjectId,
                Position = a.Position,
                AuthorityDocument = a.AuthorityDocument,
                ValidFrom = a.ValidFrom,
                ValidTo = a.ValidTo,
                RoleHints = [.. a.RoleHints],
                IncludeOrganizationRequisites = a.IncludeOrganizationRequisites,
                OrganizationRequisitesOverride = a.OrganizationRequisitesOverride,
                PersonNameSnapshot = a.PersonNameSnapshot,
                PersonNrsSnapshot = a.PersonNrsSnapshot,
                OrganizationNameSnapshot = a.OrganizationNameSnapshot,
            },
        };
        schema.OnEdited = (_, _) => MarkObjectChanged();
        return schema;
    }
}
