using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

public sealed record MaterialSnapshotChange(string Field, string Before, string After, IReadOnlyList<string> AffectedActs);

public sealed partial class ObjectData
{
    public Material? ExactCard(string name, string manufacturer, string brand) => Catalog.Materials.FirstOrDefault(card =>
        SameIdentityText(card.Name, name) && SameIdentityText(card.Manufacturer, manufacturer) && SameIdentityText(card.Brand, brand));

    private static bool SameIdentityText(string first, string second) =>
        string.Equals(string.Join(' ', MaterialSearch.Normalize(first).Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            string.Join(' ', MaterialSearch.Normalize(second).Split(' ', StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);

    private static bool SameDocument(MaterialDocument first, MaterialDocument second) =>
        string.Equals(first.Kind.Trim(), second.Kind.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.Number.Trim(), second.Number.Trim(), StringComparison.OrdinalIgnoreCase) &&
        DateIdentity(first) == DateIdentity(second) &&
        string.Equals(first.Issuer.Trim(), second.Issuer.Trim(), StringComparison.OrdinalIgnoreCase) &&
        first.SheetCount == second.SheetCount && first.Note == second.Note &&
        string.Equals(first.FileHash, second.FileHash, StringComparison.OrdinalIgnoreCase) &&
        (first.FilePath is null) == (second.FilePath is null);

    public IReadOnlyList<string> DocumentKinds => MaterialDocumentKinds.Suggested
        .Concat(KnownMaterialDocuments().Select(d => d.Kind.Trim()).Where(s => s.Length != 0))
        .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    public IReadOnlyList<MaterialDocument> DocumentRequisites => KnownMaterialDocuments()
        .Where(d => !string.IsNullOrWhiteSpace(d.Kind))
        .DistinctBy(d => (d.Kind, d.Number, Dates: DateIdentity(d), d.Issuer, d.SheetCount, d.Note))
        .OrderBy(d => d.Kind, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Number).ToArray();

    private static ((MaterialDateValue?, DocumentDateMeaning?, DocumentDateState?) Date,
        (MaterialDateValue?, DocumentDateMeaning?, DocumentDateState?) From,
        (MaterialDateValue?, DocumentDateMeaning?, DocumentDateState?) Until, string Legacy) DateIdentity(MaterialDocument document)
    {
        var dates = document.Dates;
        return (Value(dates.DocumentDate), Value(dates.ValidFrom), Value(dates.ValidUntil),
            dates.LegacyNeedsReview ? dates.LegacyOriginal.Trim().ToUpperInvariant() : "");

        static (MaterialDateValue?, DocumentDateMeaning?, DocumentDateState?) Value(MaterialDate? date) =>
            (date?.Value, date?.Meaning, date?.State);
    }

    private IEnumerable<MaterialDocument> KnownMaterialDocuments() => Catalog.ObjectMaterials.SelectMany(Catalog.AllDocumentsOf)
        .Concat(Catalog.Materials.SelectMany(c => c.Documents));

    public MaterialDocument AddMaterialDocument(MaterialDocumentScope scope, string kind, MaterialDocument? requisites, string? sourcePath,
        string? expectedHash = null) => AddMaterialDocument(scope, kind, requisites, sourcePath, expectedHash,
            _currentCard, _currentObjectMaterial);

    private MaterialDocument AddMaterialDocument(MaterialDocumentScope scope, string kind, MaterialDocument? requisites,
        string? sourcePath, string? expectedHash, Material? card, ObjectMaterial? owner, StoredFile? imported = null,
        Guid? intendedDocumentId = null)
    {
        if (string.IsNullOrWhiteSpace(kind)) throw new ArgumentException("Укажите тип документа", nameof(kind));
        bool shared = scope == MaterialDocumentScope.Shared;
        var id = (shared ? card?.Id : owner?.Id) ?? throw new InvalidOperationException("Сначала выберите материал");
        var document = requisites?.CopyAs(scope) ?? new MaterialDocument { Scope = scope, Id = intendedDocumentId ?? Guid.NewGuid() };
        document.Kind = kind.Trim();
        document.NeedsAttention = false;
        document.AttentionNote = "";
        document.FilePath = null;
        document.FileHash = sourcePath is null ? null : expectedHash;
        var bindings = new List<VersionBinding>();
        if (sourcePath is not null) StageFile(document, sourcePath, shared ? LibraryFolder : ObjectFolder,
            shared ? "card:" + id : MaterialFileContext(id), bindings, imported: imported);
        var table = shared ? CardDocuments : ObjectDocuments;
        IReadOnlyList<MaterialDocument> Items() => shared ? card!.Documents : Catalog.AllDocumentsOf(owner!);
        var insert = table.PrepareContextAppend(id, document, Items, rows =>
        {
            if (shared) SyncCardDocuments(card!, rows);
            else SyncObjectDocuments(owner!, rows);
        });
        BindVersions(bindings, true);
        try { insert.Redo(); }
        catch { BindVersions(bindings, false); throw; }
        table.PushContextAction(id, new DelegateAction("Добавление документа",
            () => { BindVersions(bindings, false); insert.Undo(); },
            () => { BindVersions(bindings, true); insert.Redo(); }), Items());
        return document;
    }

    public Material PublishObjectMaterial(ObjectMaterial material, Material? card, IReadOnlyCollection<Guid> documentIds)
    {
        if (!Catalog.ObjectMaterials.Contains(material) || string.IsNullOrWhiteSpace(Catalog.ObjectNameOf(material)))
            throw new InvalidOperationException("Выберите материал объекта с заполненным названием");
        bool alreadyLinked = material.MaterialId != Guid.Empty;
        if (alreadyLinked)
            card ??= Catalog.Material(material.MaterialId) ?? throw new InvalidOperationException("Карточка отсутствует в библиотеке");
        if (card is null && ExactCard(material.DisplayName, material.LocalManufacturer, material.LocalBrand) is { } existing)
            throw new InvalidOperationException($"Карточка «{existing.Name}» уже есть. Выберите её в списке.");
        if (card is not null && (!Catalog.Materials.Contains(card) || card.IsArchived ||
            (alreadyLinked && card.Id != material.MaterialId) || Catalog.ObjectMaterials.Any(m => m != material && m.MaterialId == card.Id)))
            throw new InvalidOperationException("Выберите действующую общую карточку, которая ещё не привязана к другой строке объекта");
        var selected = material.Documents.Where(d => documentIds.Contains(d.Id)).ToArray();
        if (selected.Length != documentIds.Distinct().Count())
            throw new InvalidOperationException("Выбранный документ не принадлежит материалу объекта");

        bool create = card is null;
        card ??= new Material { Name = material.DisplayName.Trim(), Manufacturer = material.LocalManufacturer, Brand = material.LocalBrand, Category = material.LocalCategory, Unit = material.LocalUnit };
        var additions = new List<MaterialDocument>();
        var excluded = new HashSet<Guid>();
        var bindings = new List<VersionBinding>();
        var originalNames = new Dictionary<Guid, string?>();
        foreach (var document in selected)
        {
            if (card.Documents.Concat(additions).FirstOrDefault(d => SameDocument(d, document)) is { } duplicate)
            {
                if (!alreadyLinked) excluded.Add(duplicate.Id);
                continue;
            }
            var copy = document.CopyAs(MaterialDocumentScope.Shared);
            if (document.FilePath is not null)
            {
                string source = FullPath(document) ?? throw new InvalidOperationException("Файл документа недоступен");
                if (!File.Exists(source)) throw new FileNotFoundException("Файл документа не найден", source);
                string? originalName = OriginalName(ObjectFolder, MaterialFileContext(material.Id), document);
                originalNames.Add(copy.Id, originalName);
                StageFile(copy, source, LibraryFolder, "card:" + card.Id, bindings, originalName);
            }
            additions.Add(copy);
            excluded.Add(copy.Id);
        }

        if (alreadyLinked && additions.Count == 0) return card;
        var previous = material.CardSnapshot;
        var snapshot = previous;
        if (!alreadyLinked)
        {
            snapshot = card.Snapshot();
            snapshot.Documents.AddRange(additions.Select(d => d.Snapshot()));
            foreach (var document in snapshot.Documents.Where(d => d.FilePath is not null))
                StageFile(document, CheckedLibraryPath(document), ObjectFolder, MaterialFileContext(material.Id), bindings,
                    originalNames.GetValueOrDefault(document.Id) ?? OriginalName(LibraryFolder, "card:" + card.Id, document));
        }
        excluded.ExceptWith(material.ExcludedDocumentIds);
        var insert = create ? LibraryMaterials.PrepareAppend(card) : null;
        void Apply(bool forward)
        {
            BindVersions(bindings, forward);
            if (forward)
            {
                if (insert is not null && !Catalog.Materials.Contains(card)) insert.Redo();
                foreach (var document in additions.Where(d => !card.Documents.Contains(d))) card.Documents.Add(document);
                material.MaterialId = card.Id;
                material.CardSnapshot = snapshot;
                material.ExcludedDocumentIds.UnionWith(excluded);
            }
            else
            {
                card.Documents.RemoveAll(additions.Contains);
                material.MaterialId = alreadyLinked ? card.Id : Guid.Empty;
                material.CardSnapshot = previous;
                material.ExcludedDocumentIds.ExceptWith(excluded);
                if (insert is not null && card.Documents.Count == 0 && Catalog.ObjectMaterialFor(card.Id) is null) insert.Undo();
            }
            MarkLibraryChanged(card.Id);
            LibraryMaterials.RowOf(card)?.Refresh();
            CardDocuments.RefreshContext(card.Id, Catalog.Materials.Contains(card) ? card.Documents : []);
            RefreshMaterialWorkflow(material);
        }
        Apply(true);
        ObjectMaterials.History.Push(new DelegateAction("Публикация материала", () => Apply(false), () => Apply(true)));
        return card;
    }

    public IReadOnlyList<MaterialSnapshotChange> CompareMaterialSnapshot(ObjectMaterial material)
    {
        var card = SnapshotSource(material);
        var snapshot = material.CardSnapshot!;
        var changes = new List<MaterialSnapshotChange>();
        void Field(string label, string before, string after)
        {
            if (before != after) changes.Add(new(label, before, after, []));
        }
        Field("Наименование", snapshot.Name, card.Name);
        Field("Марка / тип", snapshot.Brand, card.Brand);
        Field("Производитель", snapshot.Manufacturer, card.Manufacturer);
        Field("Категория", snapshot.Category, card.Category);
        Field("Ед. изм.", snapshot.Unit, card.Unit);
        Field("Примечание", snapshot.Note, card.Note);
        foreach (var before in snapshot.Documents)
        {
            var after = card.Documents.FirstOrDefault(d => d.Id == before.Id);
            if (after is null || !SameDocument(before, after))
                changes.Add(new("Документ", DescribeDocument(before), after is null ? "Удалён из карточки" : DescribeDocument(after),
                    Acts.Where(a => a.Materials.Any(m => m.ObjectMaterialId == material.Id && m.DocumentIds.Contains(before.Id)))
                        .Select(a => ActNumbering.FinalNumber(a, Catalog.Site.Settings.NumberMask)).ToArray()));
        }
        foreach (var document in card.Documents.Where(d => snapshot.Documents.All(b => b.Id != d.Id)))
            changes.Add(new("Новый документ", "", DescribeDocument(document), []));
        if (!snapshot.Documents.Select(d => d.Id).SequenceEqual(card.Documents.Select(d => d.Id)) && changes.Count == 0)
            changes.Add(new("Порядок документов", string.Join(" → ", snapshot.Documents.Select(AosrProjection.MaterialDocumentText)),
                string.Join(" → ", card.Documents.Select(AosrProjection.MaterialDocumentText)), []));
        return changes;
    }

    public bool UpdateMaterialSnapshot(ObjectMaterial material)
    {
        if (CompareMaterialSnapshot(material).Count == 0) return false;
        var previous = material.CardSnapshot!;
        var updated = SnapshotSource(material).Snapshot();
        var bindings = new List<VersionBinding>();
        foreach (var document in updated.Documents)
        {
            if (previous.Documents.FirstOrDefault(d => d.Id == document.Id) is { } old)
            {
                document.HasAttentionMark = old.HasAttentionMark;
                document.AttentionNote = old.AttentionNote;
                if (old.FilePath is not null && old.FileHash == document.FileHash && Inspect(old).Available)
                {
                    document.FilePath = old.FilePath;
                    continue;
                }
                if (old.FilePath is not null && document.FilePath is null) StageUnbind(document.Id, ObjectFolder, MaterialFileContext(material.Id), bindings);
            }
            if (document.FilePath is not null) StageFile(document, CheckedLibraryPath(document), ObjectFolder, MaterialFileContext(material.Id), bindings,
                OriginalName(LibraryFolder, "card:" + updated.Id, document));
        }
        var removed = previous.Documents.Select(d => d.Id).Except(updated.Documents.Select(d => d.Id)).ToHashSet();
        foreach (var id in removed) StageUnbind(id, ObjectFolder, MaterialFileContext(material.Id), bindings);
        var links = DocumentDeletion(material.Id, removed);
        void Apply(Material snapshot, bool forward)
        {
            BindVersions(bindings, forward);
            material.CardSnapshot = snapshot;
            if (forward) links.Redo(); else links.Undo();
            RefreshMaterialWorkflow(material);
        }
        Apply(updated, true);
        ObjectMaterials.History.Push(new DelegateAction("Обновление снимка материала", () => Apply(previous, false), () => Apply(updated, true)));
        return true;
    }

    private Material SnapshotSource(ObjectMaterial material) =>
        Catalog.ObjectMaterials.Contains(material) && material.CardSnapshot is not null && Catalog.Material(material.MaterialId) is { } card
            ? card : throw new InvalidOperationException("Для материала нет доступной общей карточки");

    private static string DescribeDocument(MaterialDocument d) => string.Join(" · ", new[]
    {
        AosrProjection.MaterialDocumentText(d), d.Issuer, d.SheetCount is { } count ? $"{count} л." : "", d.Note,
        d.FileHash is { Length: > 0 } hash ? $"SHA-256 {hash[..Math.Min(hash.Length, 12)]}" : d.FilePath is not null ? "Файл прикреплён" : "Без файла",
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private void RefreshMaterialWorkflow(ObjectMaterial material)
    {
        ObjectMaterials.RowOf(material)?.Refresh();
        ObjectDocuments.RefreshContext(material.Id, Catalog.AllDocumentsOf(material));
        SyncAllObjectDocumentsLive(material);
        MarkObjectChanged();
    }

    private string CheckedLibraryPath(MaterialDocument document)
    {
        var status = DocumentFileStatus.Inspect(Files, LibraryFolder, document.FilePath, document.FileHash);
        return status.Available ? status.Path! : throw new IOException("Не удалось создать автономный снимок: " + status.Text);
    }

    private sealed record VersionBinding(string Root, string Context, Guid DocumentId, Guid? Before, Guid? After);

    private void StageFile(MaterialDocument document, string source, string? root, string context, List<VersionBinding> bindings,
        string? originalName = null, StoredFile? imported = null)
    {
        var stored = imported ?? ImportFile(source, root);
        if (document.FileHash is { } expected && !string.Equals(expected, stored.Hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 копии документа не совпадает с исходной версией");
        (document.FilePath, document.FileHash) = (stored.RelativePath, stored.Hash);
        if (Files is not IVersionedDocumentFiles versions || root is null) return;
        var before = CurrentVersion(versions, root, context, document.Id);
        var after = versions.Register(root, context, document.Id, stored, originalName ?? Path.GetFileName(source), bind: false).Id;
        if (before == after) return;
        bindings.Add(new(root, context, document.Id, before, after));
    }

    private Guid? CurrentVersion(IVersionedDocumentFiles versions, string root, string context, Guid id) =>
        _materialVersions.TryGetValue((root, context, id), out var edited) ? edited :
            versions.Inventory(root).Links.SingleOrDefault(link => link.Context == context && link.DocumentId == id)?.VersionId;

    private void StageUnbind(Guid id, string? root, string context, List<VersionBinding> bindings)
    {
        if (Files is IVersionedDocumentFiles versions && root is not null && CurrentVersion(versions, root, context, id) is { } before)
            bindings.Add(new(root, context, id, before, null));
    }

    private void BindVersions(IReadOnlyList<VersionBinding> bindings, bool forward)
    {
        if (Files is not IVersionedDocumentFiles versions) return;
        var immediate = bindings.Where(binding => !binding.Context.StartsWith("card:", StringComparison.Ordinal)).ToList();
        int applied = 0;
        try
        {
            foreach (var binding in immediate)
            {
                versions.BindVersion(binding.Root, binding.Context, binding.DocumentId, forward ? binding.After : binding.Before);
                applied++;
            }
        }
        catch
        {
            foreach (var binding in immediate.Take(applied).Reverse())
                versions.BindVersion(binding.Root, binding.Context, binding.DocumentId, forward ? binding.Before : binding.After);
            throw;
        }
        foreach (var binding in bindings.Where(binding => binding.Context.StartsWith("card:", StringComparison.Ordinal) ||
            binding.Context.StartsWith("material:", StringComparison.Ordinal)))
            TrackMaterialVersion(binding.Root, binding.Context, binding.DocumentId, forward ? binding.After : binding.Before);
    }
}
