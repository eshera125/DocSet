using DocSet.Application.Objects;
using DocSet.Domain.Library;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Library;

/// <summary>Shared attachment selection belongs to the transaction that saves the card.</summary>
internal static class SharedFileBindings
{
    internal static void Write(SqliteConnection db, SqliteTransaction tx, string root, IReadOnlyList<MaterialVersionEdit>? edits)
    {
        if (edits is not { Count: > 0 }) return;
        var inventory = new FileSystemDocumentFiles().Inventory(root, readOnly: true, committedSharedLinks: false);
        var versions = inventory.Versions.ToDictionary(v => v.Id);
        var records = inventory.Records.ToDictionary(r => r.Id);
        var locations = inventory.Locations.ToDictionary(l => l.VersionId);
        foreach (var edit in edits)
        {
            var document = db.Query("SELECT material_id, file_path, file_hash FROM material_document WHERE id=$id",
                row => (Card: G(row, 0), Path: NS(row, 1), Hash: NS(row, 2)), ("$id", S(edit.DocumentId)));
            if (document.Count == 0) continue; // A removed document has no active link.
            var (card, path, hash) = document.Single();
            if (edit.Context != "card:" + card ||
                (edit.VersionId is { } id
                    ? !versions.TryGetValue(id, out var version) || !records.TryGetValue(version.FileRecordId, out var record) ||
                      record.Context != edit.Context || record.DocumentId != edit.DocumentId || version.Sha256 != hash ||
                      !locations.TryGetValue(id, out var location) || !SamePath(location.RelativePath, path)
                    : path is not null))
                throw new InvalidOperationException("Версия файла не соответствует сохраняемому документу библиотеки.");
            db.Exec(tx, "INSERT OR REPLACE INTO material_file_binding VALUES ($c,$d,$v)",
                ("$c", edit.Context), ("$d", S(edit.DocumentId)), ("$v", S(edit.VersionId)));
        }
    }

    internal static FileInventory Read(string path, FileInventory inventory)
    {
        if (!File.Exists(path)) return inventory;
        Sqlite.SqliteSchema.CheckDatabasePaths(path);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        db.Open();
        if (Sqlite.SqliteSchema.GetVersion(db) != SqliteLibrary.Steps.Count) return inventory;
        var saved = db.Query("""
            SELECT d.id, d.material_id, d.file_path, d.file_hash, b.version_id
            FROM material_document d LEFT JOIN material_file_binding b
                ON b.document_id=d.id AND b.context='card:' || d.material_id
            WHERE d.file_path IS NOT NULL
            """, row => (Id: G(row, 0), Card: G(row, 1), Path: row.GetString(2), Hash: NS(row, 3), Version: NG(row, 4)));
        var links = inventory.Links.Where(link => !link.Context.StartsWith("card:", StringComparison.Ordinal)).ToList();
        var legacy = inventory.Links.ToDictionary(link => (link.Context, link.DocumentId));
        var versions = inventory.Versions.ToDictionary(version => version.Id);
        var locations = inventory.Locations.ToDictionary(location => location.VersionId);
        var records = inventory.Records.ToDictionary(record => record.Id);
        foreach (var doc in saved)
        {
            string context = "card:" + doc.Card;
            if ((doc.Version ?? legacy.GetValueOrDefault((context, doc.Id))?.VersionId) is { } id &&
                versions.TryGetValue(id, out var version) && version.Sha256 == doc.Hash &&
                locations.TryGetValue(id, out var location) && SamePath(location.RelativePath, doc.Path) &&
                records.TryGetValue(version.FileRecordId, out var record) && record.Context == context && record.DocumentId == doc.Id)
                links.Add(new(context, doc.Id, id, "attachment", 0));
        }
        return inventory with { Links = links };
    }

    private static bool SamePath(string left, string? right) =>
        string.Equals(left.Replace('\\', '/'), right?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
