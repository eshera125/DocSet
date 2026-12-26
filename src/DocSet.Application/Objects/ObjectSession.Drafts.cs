using DocSet.Application.Library;

namespace DocSet.Application.Objects;

public sealed partial class ObjectSession
{
    private Guid _draftId = Guid.NewGuid();
    private string? _lastDraftContent;
    private DraftEntry? _writtenDraft;
    private DraftRevision? _draftBase;

    public IReadOnlyList<DraftEntry> ReadDrafts() => Files is IWorkingDraftStore drafts
        ? drafts.Read(Location.Folder).Where(entry => !DraftWasSaved(entry)).ToArray() : [];

    private bool DraftWasSaved(DraftEntry entry) => entry is
        { ProposedSaveId: { } operationId, Draft.Revision: { } revision } &&
        Catalog.Site.Id == revision.ObjectId && Repository.HasApplied(operationId);

    private void LinkDraftSave(DraftEntry? entry, Guid id)
    {
        if (entry is null || Files is not IWorkingDraftStore drafts) return;
        try { drafts.LinkSave(Location.Folder, entry, id); }
        catch (Exception error) when (StorageRecovery.IsRecoveryError(error))
        { System.Diagnostics.Trace.TraceWarning("Не удалось связать черновик с операцией сохранения: {0}", error.Message); }
    }

    public string? DraftProblem(DraftEntry entry)
    {
        if (entry.Draft is not { } draft) return entry.Diagnostic ?? "Снимок черновика недоступен.";
        return CurrentDraftRevision() == draft.Revision ? null
            : "Черновик относится к другой ревизии объекта, библиотеки или архива РД. Его данные можно просмотреть отдельно.";
    }

    public DraftEntry? WriteDraft(DraftContent content, TimeProvider? clock = null)
    {
        if (Files is not IWorkingDraftStore drafts) return null;
        lock (_saveGate)
        {
            var revision = _draftBase ??= CurrentDraftRevision() ?? throw new InvalidOperationException("Ревизия рабочего набора недоступна.");
            var verifiedContent = content with
            {
                ConfirmedOperations = Commands.ExportConfirmedDraftOperations(revision.ObjectRevision, content.Acts),
            };
            string serialized = SnapshotJson.Write(verifiedContent);
            if (_lastDraftContent == serialized && _writtenDraft?.Draft?.Revision == revision) return _writtenDraft;
            using var lease = (Files as IStorageCleanup)?.HoldMutations(Location.Folder);
            var dependencies = DraftDependencies.Collect(verifiedContent, DraftRoot, Files);
            _writtenDraft = drafts.Write(Location.Folder, _draftId, new(revision, SnapshotJson.Read<DraftContent>(serialized), dependencies),
                (clock ?? TimeProvider.System).GetUtcNow());
            _lastDraftContent = serialized;
            return _writtenDraft;
        }
    }

    public DraftContent RestoreDraft(DraftEntry entry)
    {
        lock (_saveGate)
        {
            if (DraftProblem(entry) is { } issue) throw new SaveConflictException(issue);
            var draft = CatalogState.DeepCopy(entry.Draft!);
            DraftDependencies.Verify(draft.Files, DraftRoot, Files);
            var dependencies = DraftDependencies.Collect(draft.Content, DraftRoot, Files);
            if (!draft.Files.SequenceEqual(dependencies))
                throw new InvalidDataException("Список зависимостей черновика отличается от рабочего набора.");
            var catalog = draft.Content.Catalog.ToCatalog();
            Commands.VerifyAndAuthorizeRestoredDraft(draft.Revision, draft.Content, catalog, Repository.LoadActs());
            if (ConstructionDesign is { } archive)
                archive.RestoreWorkingSet(catalog, draft.Content.ArchiveDesign
                    ?? throw new InvalidDataException("В черновике отсутствует рабочий набор архива РД."));
            Catalog = catalog;
            _draftId = entry.Id;
            _writtenDraft = entry;
            _draftBase = draft.Revision;
            _lastDraftContent = SnapshotJson.Write(draft.Content);
            EditingHistory.Clear();
            return draft.Content;
        }
    }

    public bool RemoveDraft(DraftEntry entry)
    {
        lock (_saveGate)
        {
            bool removed = Files is IWorkingDraftStore drafts && drafts.Remove(Location.Folder, entry);
            if (removed && _writtenDraft?.Stamp == entry.Stamp)
            {
                _writtenDraft = null;
                _lastDraftContent = null;
            }
            return removed;
        }
    }

    public DraftEntry? WrittenDraft => _writtenDraft;

    public WorkingDraft VerifyWrittenDraft(Guid id, string stamp) =>
        TryVerifyWrittenDraft(id, stamp) ?? throw new InvalidDataException("Сохранённый черновик недоступен или устарел.");

    internal WorkingDraft? TryVerifyWrittenDraft(Guid id, string stamp)
    {
        lock (_saveGate)
        {
            var entry = ReadDrafts().SingleOrDefault(item => item.Id == id && item.Stamp == stamp);
            if (entry is null) return null;
            if (entry.Draft is not { } draft || entry.Diagnostic is not null)
                throw new InvalidDataException("Сохранённый черновик повреждён.");
            if (DraftProblem(entry) is not null || !Library.HasCurrentRevision()) return null;
            // Collect also verifies the physical dependencies of the reread snapshot.
            if (!draft.Files.SequenceEqual(DraftDependencies.Collect(draft.Content, DraftRoot, Files)))
                throw new InvalidDataException("Набор зависимостей черновика изменился.");
            return draft;
        }
    }

    public void AcceptDraftSave(DraftEntry? entry)
    {
        _draftBase = CurrentDraftRevision();
        if (entry is not null) RemoveDraft(entry);
    }

    private DraftRevision CurrentDraftRevision() =>
        new(Catalog.Site.Id, Library.StoreId, Repository.ExpectedRevision, Library.ExpectedRevision,
            ConstructionDesign?.SiteId, ConstructionDesign?.PublishedRevision);

    private string DraftRoot(DraftStoreScope scope) => scope switch
    {
        DraftStoreScope.Object => Location.Folder,
        DraftStoreScope.Library => Library.Folder,
        DraftStoreScope.DesignArchive => ConstructionDesign?.Folder ?? throw new InvalidDataException("Архив РД черновика недоступен."),
        _ => throw new InvalidDataException("Неизвестная область зависимости черновика."),
    };
}
