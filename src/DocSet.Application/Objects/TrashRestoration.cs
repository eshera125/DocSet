using DocSet.Domain.Acts;
using DocSet.Domain.Library;

namespace DocSet.Application.Objects;

public enum TrashEntryKind { Material, MaterialDocument, SnapshotDocument, Supporting, Design, Act }
public sealed record TrashEntryKey(TrashEntryKind Kind, Guid Id, Guid? OwnerId = null);

public static class TrashRestoration
{
    public static IEnumerable<TrashEntryKey> Entries(CatalogState state, IEnumerable<Act> acts)
    {
        foreach (var material in state.ObjectMaterials)
        {
            yield return new(TrashEntryKind.Material, material.Id);
            foreach (var doc in material.Documents) yield return new(TrashEntryKind.MaterialDocument, doc.Id, material.Id);
            foreach (var doc in material.CardSnapshot?.Documents ?? []) yield return new(TrashEntryKind.SnapshotDocument, doc.Id, material.Id);
        }
        foreach (var doc in state.SupportingDocuments) yield return new(TrashEntryKind.Supporting, doc.Id);
        foreach (var doc in state.DesignDocuments) yield return new(TrashEntryKind.Design, doc.Id);
        foreach (var act in acts) yield return new(TrashEntryKind.Act, act.Id);
    }

    public static IReadOnlyList<TrashEntryKey> RemovedEntries(DeletedItems deleted) =>
        deleted.Entries ?? Entries(deleted.Before, deleted.Acts).Where(entry => deleted.RemovedIds.Contains(entry.Id)).ToList();

    public static ObjectChanges Restore(DeletedItems deleted, CatalogState current, List<Act> acts)
    {
        var removed = RemovedEntries(deleted).ToHashSet();
        var existing = Entries(current, acts).ToHashSet();
        if (removed.Overlaps(existing)
            || removed.Where(entry => entry.Kind == TrashEntryKind.MaterialDocument)
                .Any(entry => existing.Any(row => row.Kind == entry.Kind && row.Id == entry.Id)))
            throw new InvalidOperationException("Конфликт ID: одна из удалённых записей уже существует. Пакет сохранён в корзине.");
        var affected = new HashSet<Guid>();
        bool Has(TrashEntryKind kind, Guid id, Guid? owner = null) => removed.Contains(new(kind, id, owner));
        RestoreRows(current.ObjectMaterials, deleted.Before.ObjectMaterials, m => m.Id, id => Has(TrashEntryKind.Material, id));
        RestoreRows(current.SupportingDocuments, deleted.Before.SupportingDocuments, d => d.Id, id => Has(TrashEntryKind.Supporting, id));
        RestoreRows(current.DesignDocuments, deleted.Before.DesignDocuments, d => d.Id, id => Has(TrashEntryKind.Design, id));
        foreach (var before in deleted.Before.ObjectMaterials.Where(m => removed.Any(r => r.OwnerId == m.Id)))
        {
            var material = current.ObjectMaterials.SingleOrDefault(m => m.Id == before.Id)
                ?? throw new InvalidOperationException($"Сначала восстановите материал «{before.DisplayName}».");
            RestoreRows(material.Documents, before.Documents, d => d.Id, id => Has(TrashEntryKind.MaterialDocument, id, material.Id));
            if (before.CardSnapshot is { } oldCard && removed.Any(r => r.Kind == TrashEntryKind.SnapshotDocument && r.OwnerId == material.Id))
            {
                if (material.CardSnapshot is not { } card || card.Id != oldCard.Id)
                    throw new InvalidOperationException($"Снимок материала «{material.DisplayName}» изменился. Пакет сохранён в корзине.");
                RestoreRows(card.Documents, oldCard.Documents, d => d.Id, id => Has(TrashEntryKind.SnapshotDocument, id, material.Id));
            }
        }
        foreach (var before in deleted.Before.DesignDocuments.Where(d => d.SupersededById is { } next && Has(TrashEntryKind.Design, next)))
            if (current.DesignDocuments.SingleOrDefault(d => d.Id == before.Id) is { SupersededById: null } revision)
                revision.SupersededById = before.SupersededById;

        RestoreRows(acts, deleted.Acts, a => a.Id, id => Has(TrashEntryKind.Act, id));
        var catalog = current.ToCatalog();
        foreach (var act in acts)
        {
            var before = deleted.Acts.SingleOrDefault(a => a.Id == act.Id);
            if (before is null) continue;
            if (Has(TrashEntryKind.Act, act.Id))
            {
                if (act.Materials.Any(m => catalog.ObjectMaterial(m.ObjectMaterialId) is null || m.DocumentIds.Any(id =>
                    !catalog.DocumentsOf(catalog.ObjectMaterial(m.ObjectMaterialId)!).Any(d => d.Id == id)))
                    || act.SupportingDocumentIds.Any(id => catalog.SupportingDocument(id) is null)
                    || act.DesignRefs.Any(reference => catalog.DesignDocument(reference.DesignDocumentId) is null)
                    || act.Signatories.Values.Any(id => current.Assignments.All(a => a.Id != id)))
                    throw new InvalidOperationException("У акта есть отсутствующие связи. Сначала восстановите связанные записи.");
                affected.Add(act.Id);
                continue;
            }

            bool changed = RestoreRows(act.Materials, before.Materials, m => m.ObjectMaterialId, id => Has(TrashEntryKind.Material, id));
            foreach (var material in act.Materials)
            {
                var previous = before.Materials.SingleOrDefault(m => m.ObjectMaterialId == material.ObjectMaterialId);
                if (previous is null || catalog.ObjectMaterial(material.ObjectMaterialId) is not { } owner) continue;
                var allowed = catalog.DocumentsOf(owner).Select(d => d.Id).ToHashSet();
                foreach (var id in previous.DocumentIds.Where(id => allowed.Contains(id) &&
                    (Has(TrashEntryKind.MaterialDocument, id, owner.Id) || Has(TrashEntryKind.SnapshotDocument, id, owner.Id))))
                    changed |= material.DocumentIds.Add(id);
            }
            changed |= RestoreRows(act.SupportingDocumentIds, before.SupportingDocumentIds, id => id, id => Has(TrashEntryKind.Supporting, id));
            changed |= RestoreRows(act.DesignRefs, before.DesignRefs, r => r.DesignDocumentId, id => Has(TrashEntryKind.Design, id));
            if (changed) affected.Add(act.Id);
        }

        if (removed.Any(entry => entry.Kind == TrashEntryKind.Act))
        {
            for (int i = 0; i < acts.Count; i++)
                if (acts[i].SortOrder != i) { acts[i].SortOrder = i; affected.Add(acts[i].Id); }
        }
        return new(acts.Where(a => affected.Contains(a.Id)).ToList(), [], catalog);
    }

    public static bool RestoreRows<T>(List<T> target, IReadOnlyList<T> original, Func<T, Guid> id, Func<Guid, bool> shouldRestore)
    {
        bool changed = false;
        for (int i = 0; i < original.Count; i++)
        {
            Guid itemId = id(original[i]);
            if (!shouldRestore(itemId) || target.Any(t => id(t) == itemId)) continue;
            int next = -1;
            foreach (var successor in original.Skip(i + 1))
            {
                next = target.FindIndex(row => id(row) == id(successor));
                if (next >= 0) break;
            }
            target.Insert(next >= 0 ? next : Math.Min(i, target.Count), original[i]);
            changed = true;
        }
        return changed;
    }

    public static LibraryChanges Restore(LibraryDeletedItems deleted, LibrarySnapshot current)
    {
        var removed = deleted.RemovedIds.ToHashSet();
        var present = current.Materials.Select(m => m.Id).Concat(current.Materials.SelectMany(m => m.Documents).Select(d => d.Id))
            .Concat(current.Normative.Select(n => n.Id)).Concat(current.Organizations.Select(o => o.Id)).Concat(current.Persons.Select(p => p.Id));
        if (removed.Overlaps(present))
            throw new InvalidOperationException("Конфликт ID: одна из удалённых записей уже существует. Пакет сохранён в корзине.");
        var cards = new List<Material>();
        foreach (var previous in deleted.Before.Materials)
        {
            if (removed.Contains(previous.Id)) { cards.Add(previous); continue; }
            if (!previous.Documents.Any(d => removed.Contains(d.Id))) continue;
            var card = current.Materials.SingleOrDefault(m => m.Id == previous.Id)
                ?? throw new InvalidOperationException($"Сначала восстановите карточку «{previous.Name}».");
            RestoreRows(card.Documents, previous.Documents, d => d.Id, removed.Contains);
            cards.Add(card);
        }
        return new(cards, deleted.Before.Normative.Where(n => removed.Contains(n.Id)).ToList(),
            deleted.Before.Organizations.Where(o => removed.Contains(o.Id)).ToList(),
            deleted.Before.Persons.Where(p => removed.Contains(p.Id)).ToList(), [], [], []);
    }
}
