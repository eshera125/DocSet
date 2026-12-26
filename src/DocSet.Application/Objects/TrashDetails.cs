using DocSet.Domain.Acts;
using DocSet.Domain.Library;

namespace DocSet.Application.Objects;

public sealed record TrashPackageDetails(Guid Id, DateTimeOffset DeletedAt, bool Restored, IReadOnlyList<TrashPackageItem> Items,
    IReadOnlyList<string> Materials, IReadOnlyList<string> ActNumbers, int Artifacts)
{
    public int Count => Items.Count;
    public string Kinds => string.Join(", ", Items.Select(item => item.Type).Distinct());
    public string Title => Count switch { 0 => "Пакет удаления", 1 => Items[0].Title, _ => $"{Items[0].Title} и ещё {Count - 1}" };
    public bool HasDocuments => Items.Any(item => item.IsDocument) || Artifacts > 0;
}

public sealed record TrashPackageItem(string Type, string Title, bool IsDocument, string? File);

public static class TrashDetails
{
    public static TrashPackageDetails Object(TrashHistoryEntry<DeletedItems> entry)
    {
        var deleted = entry.Package;
        var catalog = deleted.Before.ToCatalog();
        var removed = TrashRestoration.RemovedEntries(deleted).ToHashSet();
        bool Has(TrashEntryKind kind, Guid id, Guid? owner = null) => removed.Contains(new(kind, id, owner));
        var items = new List<TrashPackageItem>();
        var materials = new List<string>();
        foreach (var material in deleted.Before.ObjectMaterials)
        {
            bool removedMaterial = Has(TrashEntryKind.Material, material.Id);
            string name = catalog.ObjectNameOf(material);
            var docs = material.Documents.Where(d => Has(TrashEntryKind.MaterialDocument, d.Id, material.Id))
                .Concat((material.CardSnapshot?.Documents ?? []).Where(d => Has(TrashEntryKind.SnapshotDocument, d.Id, material.Id))).ToList();
            if (removedMaterial) items.Add(new("Материал", name, docs.Count > 0, null));
            if (removedMaterial || docs.Count > 0) materials.Add(name);
            items.AddRange(docs.Select(doc => MaterialDocumentItem(doc)));
        }
        foreach (var doc in deleted.Before.SupportingDocuments.Where(doc => Has(TrashEntryKind.Supporting, doc.Id)))
            items.Add(new(doc.TypeText.Length == 0 ? "Приложение" : doc.TypeText, doc.Title, true, doc.FilePath));
        foreach (var doc in deleted.Before.DesignDocuments.Where(doc => Has(TrashEntryKind.Design, doc.Id)))
            items.Add(new("Рабочая документация", doc.DisplayText, true, doc.FilePath));
        string Number(Act act) => ActNumbering.FinalNumber(act, deleted.Before.Site.Settings.NumberMask);
        var acts = deleted.Acts.Where(act => Has(TrashEntryKind.Act, act.Id) ||
            act.Materials.Any(m => Has(TrashEntryKind.Material, m.ObjectMaterialId) || m.DocumentIds.Any(id =>
                Has(TrashEntryKind.MaterialDocument, id, m.ObjectMaterialId) || Has(TrashEntryKind.SnapshotDocument, id, m.ObjectMaterialId))) ||
            act.SupportingDocumentIds.Any(id => Has(TrashEntryKind.Supporting, id)) ||
            act.DesignRefs.Any(reference => Has(TrashEntryKind.Design, reference.DesignDocumentId))).ToList();
        foreach (var act in acts.Where(act => Has(TrashEntryKind.Act, act.Id)))
        {
            items.Add(new("АОСР", $"{Number(act)} · {act.WorkName}",
                act.Materials.Any(m => m.DocumentIds.Count > 0) || act.SupportingDocumentIds.Count + act.DesignRefs.Count > 0, null));
            materials.AddRange(act.Materials.Select(m => catalog.ObjectMaterial(m.ObjectMaterialId)).OfType<ObjectMaterial>()
                .Select(catalog.ObjectNameOf));
        }
        return new(deleted.Id, deleted.CreatedAt, entry.Restored, items, materials.Distinct().ToList(),
            acts.Select(Number).ToList(), deleted.Artifacts?.Count ?? 0);
    }

    public static TrashPackageDetails Library(TrashHistoryEntry<LibraryDeletedItems> entry)
    {
        var deleted = entry.Package;
        var removed = deleted.RemovedIds.ToHashSet();
        var items = new List<TrashPackageItem>();
        var materials = new List<string>();
        foreach (var card in deleted.Before.Materials)
        {
            var docs = card.Documents.Where(d => removed.Contains(d.Id)).ToList();
            if (removed.Contains(card.Id)) items.Add(new("Карточка материала", card.Name, docs.Count > 0, null));
            if (removed.Contains(card.Id) || docs.Count > 0) materials.Add(card.Name);
            items.AddRange(docs.Select(doc => MaterialDocumentItem(doc)));
        }
        items.AddRange(deleted.Before.Normative.Where(n => removed.Contains(n.Id)).Select(n => new TrashPackageItem("Норматив", n.Designation, true, null)));
        items.AddRange(deleted.Before.Organizations.Where(o => removed.Contains(o.Id)).Select(o => new TrashPackageItem("Организация", o.Name, false, null)));
        items.AddRange(deleted.Before.Persons.Where(p => removed.Contains(p.Id)).Select(p => new TrashPackageItem("Человек", p.FullName, false, null)));
        return new(deleted.Id, deleted.CreatedAt, entry.Restored, items, materials.Distinct().ToList(), [], 0);
    }

    private static TrashPackageItem MaterialDocumentItem(MaterialDocument doc) =>
        new(doc.Kind.Length == 0 ? "Документ материала" : doc.Kind, DocumentFileNames.Join(doc.Kind, doc.Number, doc.DateText), true, doc.FilePath);
}
