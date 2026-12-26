using System.Diagnostics;
using DocSet.Application.Commands;
using DocSet.Application.Generation;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Objects;

/// <summary>
/// Открытый объект: хранилище объекта, общая библиотека, рабочий набор (данные объекта + библиотека), акты на момент
/// открытия и сценарий генерации. Один открытый объект на окно; закрытие освобождает хранилища.
/// </summary>
public sealed partial class ObjectSession : IDisposable
{
    private (Guid Id, string Content)? _pendingSave;
    private readonly object _saveGate = new();
    private IDisposable? _workspaceEditor;

    private ObjectSession(ObjectLocation location, IObjectRepository repository, ISharedLibrary library, IDocumentFiles files, ObjectCatalog catalog,
        IReadOnlyList<Act> acts, IAosrDocumentRenderer renderer, IRegistryRenderer? registryRenderer, double openMs, int restored,
        IMaterialFolders? materialFolders, IConstructionNumberRegistry? constructionNumbers)
    {
        Location = location;
        Repository = repository;
        Library = library;
        Files = files;
        Catalog = catalog;
        InitialActs = acts;
        Renderer = renderer;
        ConstructionNumbers = constructionNumbers;
        Generation = new AosrGenerationService(repository, renderer, location, library.Load, registryRenderer, files, library.Folder, constructionNumbers: constructionNumbers);
        Commands = new ActCommandService(this);
        OpenMs = openMs;
        RestoredToLibrary = restored;
        MaterialFolders = materialFolders;
    }

    public ObjectLocation Location { get; }

    public IObjectRepository Repository { get; }

    /// <summary>Общая библиотека DocSet (одна на рабочую область).</summary>
    public ISharedLibrary Library { get; }

    public IDocumentFiles Files { get; }

    public ObjectCatalog Catalog { get; private set; }
    public ConstructionDesignSession? ConstructionDesign { get; private set; }
    public IConstructionNumberRegistry? ConstructionNumbers { get; }

    public IReadOnlyList<Act> InitialActs { get; }

    public IAosrDocumentRenderer Renderer { get; }

    public AosrGenerationService Generation { get; }
    public ActCommandService Commands { get; }
    public UndoRedoStack EditingHistory { get; } = new();
    public IMaterialFolders? MaterialFolders { get; }
    public IReadOnlyList<string> MaterialFolderIssues { get; private set; } = [];
    public IReadOnlyList<string> RecoveryIssues { get; private set; } = [];

    public MaterialFolderStore MaterialStore(bool library) => library
        ? new(Library.Folder, Library.StoreId, MaterialFolderScope.Library)
        : new(Location.Folder, Catalog.Site.Id, MaterialFolderScope.Object);

    public IReadOnlyList<MaterialFolderMaterial> SavedMaterials(bool library) => library
        ? MaterialFolderSource.FromLibrary(Library.Load())
        : MaterialFolderSource.FromObject(Repository.LoadCatalog());

    public MaterialFolderAccess LocateMaterialFolder(bool library, Guid materialId, ObjectData? data, Guid? documentId = null)
    {
        if (data?.HasChanges == true && data.MaterialFolderNeedsSave(library, materialId, SavedMaterials(library)))
            return new(MaterialFolderAccessState.SaveRequired);
        return MaterialFolders?.Locate(MaterialStore(library), materialId, documentId) ?? new(MaterialFolderAccessState.Unavailable);
    }

    /// <summary>Время открытия БД, чтения справочников и актов, мс.</summary>
    public double OpenMs { get; }

    /// <summary>Сколько записей из снимка объекта возвращено в общую библиотеку при открытии.</summary>
    public int RestoredToLibrary { get; }

    public static ObjectSession Open(IObjectWorkspace workspace, ObjectLocation location, IAosrDocumentRenderer renderer, IRegistryRenderer? registryRenderer = null)
    {
        var sw = Stopwatch.StartNew();
        var workspaceEditor = workspace.HoldEditingSession();
        IObjectRepository? repository = null;
        ISharedLibrary? library = null;
        try
        {
            repository = workspace.Open(location);
            var repoObjectId = repository.ObjectId;
            if (location.ObjectId is { } expected && repoObjectId != expected)
                throw new SaveConflictException("По указанному пути находится другая рабочая база.");
            library = workspace.OpenLibrary();
            location = location with { ObjectId = repoObjectId };
            var numbers = workspace.OpenConstructionNumbers(location);
            var issues = StorageRecovery.Recover(repository, library, workspace.Files, location.Folder, numbers, location).ToList();
            try { issues.AddRange(KitRecovery.Recover(repository, workspace.Files, location.Folder, numbers, location)); }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error)) { issues.Add(error.Message); }
            var load = repository.LoadCatalog(library.LoadForEditing());
            var acts = repository.LoadActs();
            int restored = 0; // Открытие переносимого объекта не публикует его снимки в новую библиотеку.
            location = location with { ObjectId = load.Catalog.Site.Id };
            var archive = workspace.OpenConstructionDesign(location);
            location = location with { ConstructionSiteId = archive?.ConstructionSiteId };
            var session = new ObjectSession(location, repository, library, workspace.Files, load.Catalog, acts, renderer, registryRenderer,
                sw.Elapsed.TotalMilliseconds, restored, workspace.MaterialFolders, numbers);
            if (archive is not null &&
                workspace.Files is IVersionedDocumentFiles versions)
            {
                session.ConstructionDesign = new(archive, versions, load.Catalog);
                if (workspace.Files is IStorageOperations operations)
                {
                    try
                    {
                        issues.AddRange(operations.ReadOperations(archive.Folder).Where(o => o.State == "NeedsReview")
                            .Select(StorageRecovery.Describe));
                    }
                    catch (Exception error) when (StorageRecovery.IsRecoveryError(error)) { issues.Add(error.Message); }
                }
            }
            session.RecoveryIssues = issues.AsReadOnly();
            session._draftBase = session.CurrentDraftRevision();
            session.SyncMaterialFolders(includeLibrary: true);
            session._workspaceEditor = workspaceEditor;
            return session;
        }
        catch
        {
            try { repository?.Dispose(); }
            finally
            {
                try { library?.Dispose(); }
                finally { workspaceEditor?.Dispose(); }
            }
            throw;
        }
    }

    /// <summary>
    /// Сохранить объект через единый авторитетный контур проверки мутаций, жизненного цикла и уникальности номеров (D-03, D-04).
    /// Прямой вызов подчиняется тем же правилам, что и <see cref="ActCommandService.SaveWorkingSet"/>.
    /// </summary>
    public void Save(LibraryChanges libraryChanges, ObjectChanges objectChanges, DraftEntry? draft = null)
    {
        ArgumentNullException.ThrowIfNull(libraryChanges);
        ArgumentNullException.ThrowIfNull(objectChanges);

        lock (_saveGate)
        {
            if (_pendingSave is { } pending && pending.Content == SerializePendingContent(libraryChanges, objectChanges))
            {
                SaveCore(libraryChanges, objectChanges, draft);
                return;
            }
        }

        var effectiveCatalog = objectChanges.Catalog ?? Repository.LoadCatalog(Library.Load()).Catalog;
        var deleteSet = objectChanges.ActDeletes.ToHashSet();
        var savedActs = Repository.LoadActs();
        var resultingById = savedActs
            .Where(a => !deleteSet.Contains(a.Id))
            .ToDictionary(a => a.Id);
        foreach (var upserted in objectChanges.ActUpserts)
        {
            if (upserted is not null)
                resultingById[upserted.Id] = upserted;
        }

        var result = Commands.SaveWorkingSetCore(
            libraryChanges,
            effectiveCatalog,
            resultingById.Values.ToArray(),
            objectChanges.ActUpserts,
            objectChanges.ActDeletes,
            inputValidationErrors: null,
            materialVersions: objectChanges.MaterialVersions,
            draft: draft,
            expectedObjectRevision: null,
            propagateStorageExceptions: true);

        if (!result.IsSuccess)
        {
            string message = string.Join("\n", result.Errors.Select(e => e.Message));
            if (result.Status == CommandStatus.Conflict)
                throw new SaveConflictException(message.Length > 0 ? message : "Конфликт сохранения рабочего набора.");
            throw new InvalidOperationException(message.Length > 0 ? message : "Сохранение отклонено прикладной проверкой.");
        }
    }

    internal void SaveVerifiedFromCommand(LibraryChanges libraryChanges, ObjectChanges objectChanges, DraftEntry? draft)
    {
        lock (_saveGate) SaveCore(libraryChanges, objectChanges, draft);
        EditingHistory.Clear();
    }

    private string SerializePendingContent(LibraryChanges libraryChanges, ObjectChanges objectChanges) => SnapshotJson.Write(new
    {
        Library = libraryChanges, objectChanges.ActUpserts, objectChanges.ActDeletes, objectChanges.MaterialVersions,
        Catalog = objectChanges.Catalog is { } catalog ? CatalogState.From(catalog) : null,
        Design = ConstructionDesign?.Documents,
    });

    private void SaveCore(LibraryChanges libraryChanges, ObjectChanges objectChanges, DraftEntry? draft)
    {
        bool includeLibrary = libraryChanges.Materials.Count != 0 || libraryChanges.MaterialDeletes is { Count: > 0 };
        string Content() => SerializePendingContent(libraryChanges, objectChanges);

        Guid? beforeArchive = ConstructionDesign?.PublishedRevision;
        try
        {
            if (_pendingSave is { } pending)
            {
                bool resumed = StorageRecovery.TryResume(Repository, Library, Files, Location.Folder, pending.Id, ConstructionNumbers, Location);
                _pendingSave = null;
                if (resumed && pending.Content == Content())
                {
                    SyncMaterialFolders(includeLibrary);
                    return;
                }
            }
            if (ConstructionDesign is { } design)
                objectChanges = design.Save(objectChanges, Location.Folder);
            var id = Guid.NewGuid();
            _pendingSave = (id, Content());
            LinkDraftSave(draft, id);
            var archiveRevision = ConstructionDesign?.PublishedRevision;
            StorageRecovery.Save(Repository, Library, Files, Location.Folder, libraryChanges, objectChanges, id,
                archiveRevision != beforeArchive ? archiveRevision : null, ConstructionNumbers, Location);
            _pendingSave = null;
            ConstructionNumbers?.Refresh(Location);
            SyncMaterialFolders(includeLibrary);
        }
        catch (SaveConflictException error)
        {
            _pendingSave = null;
            if (ConstructionDesign?.PublishedRevision != beforeArchive && !ReportsPublishedArchive(error))
                throw new SaveConflictException("Архив РД уже опубликован. " + error.Message);
            throw;
        }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error) &&
            ConstructionDesign?.PublishedRevision != beforeArchive && !ReportsPublishedArchive(error))
        {
            throw new InvalidOperationException("Архив РД уже опубликован. " + error.Message, error);
        }
    }

    private static bool ReportsPublishedArchive(Exception error) =>
        error.Message.Contains("Архив РД уже опубликован.", StringComparison.Ordinal);

    public NativeDesignTransferPreview PreviewNativeDesign() => (ConstructionDesign ??
        throw new InvalidOperationException("Назначьте строительный объект перед подключением РД.")).PreviewNativeDesign(Location.Folder);

    public int TransferNativeDesign(NativeDesignTransferPreview preview) => (ConstructionDesign ??
        throw new InvalidOperationException("Назначьте строительный объект перед подключением РД.")).TransferNativeDesign(Location.Folder, preview);

    private void SyncMaterialFolders(bool includeLibrary)
    {
        if (MaterialFolders is not { } materialFolders) return;
        var objectIssues = materialFolders.Synchronize(MaterialStore(library: false));
        MaterialFolderIssues = includeLibrary ? [.. objectIssues, .. materialFolders.Synchronize(MaterialStore(library: true))] : objectIssues;
    }

    /// <summary>Последняя генерация акта и актуальна ли она для текущих (в том числе несохранённых) данных акта.</summary>
    public (GeneratedArtifact Artifact, bool IsCurrent)? LastGeneration(Act act)
    {
        var last = Repository.LoadGeneratedArtifacts(act.Id).LastOrDefault(a => a.DocumentKind == act.ActType);
        if (last is null)
        {
            return null;
        }

        bool current = string.Equals(Renderer.ComputeInputHash(act, Catalog, last.TemplateVersion), last.InputHash, StringComparison.Ordinal);
        return (last, current);
    }

    public void Dispose()
    {
        try { Repository.Dispose(); }
        finally
        {
            try { Library.Dispose(); }
            finally { _workspaceEditor?.Dispose(); }
        }
    }
}

/// <summary>Создание нового объекта: папка, пустая БД объекта с карточкой, копии шаблонов.</summary>
public static class ObjectSetup
{
    /// <summary>Шаблоны, которые нужны объекту для АОСР (копируются из поставки DocSet).</summary>
    public static IReadOnlyList<string> TemplateFiles { get; } = ["АОСР.docx", Domain.Acts.Aosr.AosrRegistries.MaterialsTemplate, Domain.Acts.Aosr.AosrRegistries.SupportingTemplate];

    public static ObjectLocation Create(IObjectWorkspace workspace, string name, string address, string? templatesSource, string? officialName = null)
    {
        using var creation = workspace.HoldObjectCreation();
        if (workspace.ListObjects().Any(o => string.Equals(o.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new InvalidOperationException($"Объект «{name.Trim()}» уже есть в рабочей папке");
        }

        var location = workspace.CreateObjectFolder(name);
        if (workspace.TryLocate(location.Folder) is not null)
            throw new InvalidOperationException("В этой папке уже есть объект");
        CopyTemplates(templatesSource, location, overwrite: false);
        var site = new ObjectSite { Name = officialName?.Trim() ?? name.Trim(), Address = address.Trim() };
        using var repository = workspace.Open(location);
        repository.ReplaceObject(new ObjectCatalog(site, [], [], [], [], [], [], [], []), []);
        try { workspace.MaterialFolders?.Initialize(new(location.Folder, site.Id, MaterialFolderScope.Object)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Trace.TraceWarning("Читаемые папки объекта: {0}", error.Message); }
        return location with { ObjectId = site.Id };
    }

    /// <summary>Скопировать недостающие шаблоны объекта (оригиналы не меняются).</summary>
    public static int CopyTemplates(string? source, ObjectLocation location, bool overwrite)
    {
        if (source is null || !Directory.Exists(source))
        {
            return 0;
        }

        Directory.CreateDirectory(location.TemplatesFolder);
        int copied = 0;
        foreach (string file in TemplateFiles)
        {
            string from = Path.Combine(source, file);
            string to = location.TemplateFile(file);
            if (File.Exists(from) && (overwrite || !File.Exists(to)))
            {
                if (StoragePath.HasLink(from)) throw new InvalidOperationException("Шаблон содержит файловую ссылку");
                string temp = StoragePath.Require(location.TemplatesFolder, Guid.NewGuid().ToString("N") + ".tmp");
                using var input = File.OpenRead(from);
                using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    input.CopyTo(output);
                    input.Position = output.Position = 0;
                    if (!System.Security.Cryptography.SHA256.HashData(input).SequenceEqual(System.Security.Cryptography.SHA256.HashData(output)))
                        throw new IOException("SHA-256 копии шаблона не совпадает");
                    output.Dispose();
                    File.Move(temp, location.TemplateFile(file), overwrite);
                }
                finally
                {
                    output.Dispose();
                    File.Delete(temp);
                }
                copied++;
            }
        }

        return copied;
    }
}
