using DocSet.Application.Grid;
using DocSet.Application.Objects;

namespace DocSet.Application.Library;

public sealed partial class ObjectData
{
    internal const string AllObjectDocumentDraftSectionPrefix = "all-object-document:";

    private LibraryChanges? _recoveredLibrary;

    public static string AllObjectDocumentDraftSection(Guid materialId) =>
        AllObjectDocumentDraftSectionPrefix + materialId.ToString("N");

    public static bool TryParseAllObjectDocumentDraftSection(string section, out Guid materialId)
    {
        materialId = Guid.Empty;
        return section.StartsWith(AllObjectDocumentDraftSectionPrefix, StringComparison.Ordinal) &&
               Guid.TryParseExact(section.AsSpan(AllObjectDocumentDraftSectionPrefix.Length), "N", out materialId);
    }

    public void RestoreDraft(DraftContent content)
    {
        _recoveredLibrary = content.Library;
        if (ObjectFolder is { } objectFolder)
            foreach (var edit in content.MaterialVersions)
                TrackMaterialVersion(objectFolder, edit.Context, edit.DocumentId, edit.VersionId);
        if (LibraryFolder is { } libraryFolder)
            foreach (var edit in content.Library.MaterialVersions ?? [])
                TrackMaterialVersion(libraryFolder, edit.Context, edit.DocumentId, edit.VersionId);

        var inputs = content.Inputs
            .Where(value => value.Section is not ("acts" or "card" or "act-details" or "act-material"))
            .OrderBy(value => value.IsActive ? 1 : 0)
            .ToArray();

        bool hasAllObjectDocInputs = inputs.Any(input => TryParseAllObjectDocumentDraftSection(input.Section, out _));
        if (hasAllObjectDocInputs)
            EnsureAllObjectDocumentsLoaded();

        foreach (var material in Catalog.ObjectMaterials.Where(material => inputs.Any(input => input.Section == "object-document" &&
                     Catalog.AllDocumentsOf(material).Any(doc => doc.Id == input.RowId))))
            SelectObjectMaterial(material);
        foreach (var material in Catalog.Materials.Where(material => inputs.Any(input => input.Section == "library-document" &&
                     material.Documents.Any(doc => doc.Id == input.RowId))))
            SelectCard(material);
        SelectObjectMaterial(null);
        SelectCard(null);
        var rows = DraftRows().ToLookup(row => (row.Section, row.Id));
        foreach (var input in inputs)
            foreach (var row in rows[(input.Section, input.RowId)].Take(1))
                if (row.Columns.All.Any(column => column.Key == input.Field && column.IsEditable))
                    row.Row.TrySetCellText(input.Field, input.Text, out _);
        foreach (var table in AllTables()) table.ClearDraftReplayHistory();
        if (_allObjectDocumentsLoaded) ((IRecordTable)AllObjectDocuments).ClearDraftReplayHistory();
        Schemes.Editor.History.Clear();
        MarkObjectChanged();
    }

    public IEnumerable<(string Section, Guid Id, IGridRow Row, GridColumnSet Columns)> DraftRows()
    {
        var all = Rows("object-material", ObjectMaterials, item => item.Id)
            .Concat(Rows("object-document", ObjectDocuments, item => item.Id))
            .Concat(Rows("library-material", LibraryMaterials, item => item.Id))
            .Concat(Rows("library-document", CardDocuments, item => item.Id))
            .Concat(Rows("design", Design, item => item.Id))
            .Concat(Rows("normative", Normative, item => item.Id))
            .Concat(Rows("organization", Organizations, item => item.Id))
            .Concat(Rows("person", Persons, item => item.Id))
            .Concat(Rows("assignment", Assignments, item => item.Id))
            .Concat(Schemes.Rows.Select(row => ("supporting", row.DocumentId, (IGridRow)row, Schemes.Editor.Columns)));

        if (_allObjectDocumentsLoaded)
        {
            all = all.Concat(AllObjectDocuments.Rows.Select(row =>
                (AllObjectDocumentDraftSection(row.Item.MaterialId), row.Item.DocumentId, (IGridRow)row, AllObjectDocuments.Columns)));
        }

        return all;

        static IEnumerable<(string, Guid, IGridRow, GridColumnSet)> Rows<T>(string section, RecordTable<T> table, Func<T, Guid> id)
            where T : class => table.DraftRows.Select(row => (section, id(row.Item), (IGridRow)row, table.Columns));
    }

    private LibraryChanges IncludeRecoveredLibrary(LibraryChanges changes)
    {
        if (_recoveredLibrary is not { } recovered) return changes;
        var organizations = Catalog.Organizations.Where(item => !item.IsObjectOnly).ToArray();
        var people = Catalog.Persons.Where(item => !item.IsObjectOnly).ToArray();
        return changes with
        {
            Materials = Pending(changes.Materials, recovered.Materials, Catalog.Materials, item => item.Id),
            Normative = Pending(changes.Normative, recovered.Normative, Catalog.NormativeDocuments, item => item.Id),
            Organizations = Pending(changes.Organizations, recovered.Organizations, organizations, item => item.Id),
            Persons = Pending(changes.Persons, recovered.Persons, people, item => item.Id),
            MaterialDeletes = Deleted(changes.MaterialDeletes ?? [], recovered.MaterialDeletes ?? [], Catalog.Materials.Select(item => item.Id)),
            NormativeDeletes = Deleted(changes.NormativeDeletes, recovered.NormativeDeletes, Catalog.NormativeDocuments.Select(item => item.Id)),
            OrganizationDeletes = Deleted(changes.OrganizationDeletes, recovered.OrganizationDeletes, organizations.Select(item => item.Id)),
            PersonDeletes = Deleted(changes.PersonDeletes, recovered.PersonDeletes, people.Select(item => item.Id)),
        };

        static T[] Pending<T>(IEnumerable<T> changed, IEnumerable<T> recovered, IEnumerable<T> current, Func<T, Guid> id)
        {
            var pending = changed.Concat(recovered).Select(id).ToHashSet();
            return current.Where(item => pending.Contains(id(item))).ToArray();
        }

        static Guid[] Deleted(IEnumerable<Guid> changed, IEnumerable<Guid> recovered, IEnumerable<Guid> current) =>
            changed.Union(recovered).Except(current).ToArray();
    }
}
