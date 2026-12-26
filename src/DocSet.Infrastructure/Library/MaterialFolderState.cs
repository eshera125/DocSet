using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Objects;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Library;

internal sealed record MaterialFolderVersion(Guid StoreId, Guid VersionId, string SourcePath, string Sha256, long Length, string OriginalName);
internal sealed record MaterialFolderInput(MaterialFolderDocument Document, MaterialFolderVersion? Version, string? Error);
internal sealed record MaterialFolderMaterialInput(MaterialFolderMaterial Material, MaterialFolderInput[] Files);
internal sealed record MaterialFolderReceipt(Guid Id, Guid? FileStoreId, MaterialFolderMaterialInput[] Materials, string? Error = null);

internal sealed record MaterialFolderSlot(string Name, string? CustomName);
internal sealed record MaterialFileSlot(string Name, string? CustomName, MaterialFolderCopy? Copy, bool Renaming = false, Guid? LastVersionId = null);
internal sealed record MaterialFolderCopy(string Path, Guid VersionId, string Sha256, long Length);
internal sealed record MaterialFolderWrite(Guid Id, string Key, MaterialFolderCopy? Previous, MaterialFolderCopy? Next,
    MaterialFolderVersion? Source, string? StageIdentity, bool Indexed = false);
internal sealed record MaterialDirectoryWrite(Guid Id, string Path, string? StageIdentity);

internal sealed class MaterialFolderIndex
{
    internal static readonly string Area = Path.Combine(".operations", "material-projection");
    private static readonly string IndexPath = Path.Combine(Area, "index.json");

    public int Format { get; init; } = 1;
    public Guid OwnerId { get; init; }
    public MaterialFolderScope Scope { get; init; }
    public bool Enabled { get; set; } = true;
    public bool TrackAll { get; init; }
    public HashSet<Guid> Selection { get; init; } = [];
    public Guid? FileStoreId { get; set; }
    public Guid? BaselineReceiptId { get; set; }
    public List<MaterialFolderMaterialInput> Baseline { get; set; } = [];
    public Dictionary<Guid, MaterialFolderSlot> Folders { get; init; } = [];
    public Dictionary<string, MaterialFileSlot> Files { get; init; } = [];
    public HashSet<string> Directories { get; init; } = [];
    public Dictionary<string, Guid> DirectoryOwners { get; init; } = [];
    public Dictionary<string, MaterialFolderWrite> PendingFiles { get; init; } = [];
    public MaterialDirectoryWrite? PendingDirectory { get; set; }

    internal static MaterialFolderIndex? Read(MaterialFolderStore store)
    {
        string path = StoragePath.Require(store.Root, IndexPath);
        try
        {
            using var input = StorageHandles.OpenRead(path);
            using var reader = new StreamReader(input);
            var state = SnapshotJson.Read<MaterialFolderIndex>(reader.ReadToEnd());
            if (state.Format != 1 || state.Scope != store.Scope || state.OwnerId != store.OwnerId)
                throw new InvalidDataException("Индекс читаемых папок принадлежит другому хранилищу или имеет неизвестный формат.");
            state.ValidatePaths(store);
            return state;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Write(MaterialFolderStore store)
    {
        string path = StoragePath.Require(store.Root, IndexPath);
        using var directory = StorageHandles.HoldDirectory(Path.GetDirectoryName(path)!, create: true);
        string temporary = StoragePath.Require(store.Root, Path.Combine(Area, Guid.NewGuid().ToString("N") + ".new"));
        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            SnapshotJson.Write(output, this);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    internal bool Includes(Guid id) => TrackAll || Selection.Contains(id);

    internal static string Key(Guid material, Guid document) => $"{material:N}/{document:N}";

    private void ValidatePaths(MaterialFolderStore store)
    {
        if (Folders.Values.Any(f => !StoragePath.IsWindowsSegment(f.Name)) ||
            Files.Values.Any(f => !StoragePath.IsWindowsSegment(f.Name)) ||
            Files.Keys.Any(key => key.Length != 65 || key[32] != '/' ||
                !Guid.TryParseExact(key.AsSpan(0, 32), "N", out _) || !Guid.TryParseExact(key.AsSpan(33), "N", out _)) ||
            Directories.Any(path => !IsVisiblePath(path, 1, 2)) ||
            DirectoryOwners.Keys.Any(path => !IsVisiblePath(path, 2, 2)) ||
            Files.Values.Any(f => f.Copy is { } copy && !IsVisiblePath(copy.Path, 3, 3)) ||
            PendingDirectory is { } directory && !IsVisiblePath(directory.Path, 1, 2) ||
            PendingFiles.Values.Any(file => !Files.ContainsKey(file.Key) ||
                file.Previous is { } before && !IsVisiblePath(before.Path, 3, 3) ||
                file.Next is { } next && !IsVisiblePath(next.Path, 3, 3)))
            throw new InvalidDataException("Индекс читаемых папок содержит недопустимые пути: " + store.Root);
    }

    internal static bool IsVisiblePath(string path, int minimum, int maximum)
    {
        var parts = path.Split(['/', '\\']);
        return parts.Length >= minimum && parts.Length <= maximum &&
            parts[0] == MaterialFolderNames.Area && parts.All(StoragePath.IsWindowsSegment);
    }
}

internal static class MaterialFolderReceipts
{
    private const string Table = "material_folder_receipt";

    internal static void Record(SqliteConnection db, SqliteTransaction transaction, MaterialFolderStore store,
        Func<IReadOnlyList<MaterialFolderMaterial>> materials, IReadOnlyList<MaterialVersionEdit>? edits = null, bool restoring = false)
    {
        MaterialFolderReceipt? receipt = null;
        try
        {
            var state = MaterialFolderIndex.Read(store);
            if (state is null) return;
            var previous = Read(db);
            var baseline = state.BaselineReceiptId == previous?.Id ? state.Baseline : [];
            var priorVersions = (previous?.Materials ?? []).Concat(baseline)
                .SelectMany(material => material.Files.Select(file => new MaterialVersionEdit(material.Material.Context, file.Document.Id, file.Version?.VersionId)));
            var desired = new Dictionary<(string, Guid), Guid?>();
            foreach (var choice in priorVersions.Concat(edits ?? [])) desired[(choice.Context, choice.DocumentId)] = choice.VersionId;
            var source = materials().Where(m => state.Includes(m.Id)).ToArray();
            if (restoring)
                foreach (var material in source)
                    foreach (var document in material.Documents)
                        if (state.Files.GetValueOrDefault(MaterialFolderIndex.Key(material.Id, document.Id))?.LastVersionId is { } restored)
                            desired.TryAdd((material.Context, document.Id), restored);
            receipt = Capture(new FileSystemDocumentFiles(), store, source, allowHistorical: restoring, state.FileStoreId, desired: desired);
        }
        catch (Exception error) when (IsOperationalError(error))
        {
            // A failed auxiliary source read is recorded with the save. A pre-existing view must not be removed on this basis.
            receipt = new(Guid.NewGuid(), null, [], error.Message);
        }
        db.Exec(transaction, $"CREATE TABLE IF NOT EXISTS {Table}(id INTEGER PRIMARY KEY CHECK(id=1), json TEXT NOT NULL)");
        db.Exec(transaction, $"INSERT OR REPLACE INTO {Table}(id,json) VALUES(1,$json)", ("$json", SnapshotJson.Write(receipt)));
    }

    internal static MaterialFolderReceipt? Read(MaterialFolderStore store)
    {
        var file = store.Scope == MaterialFolderScope.Library ? SqliteLibrary.FileName : Workspace.FileSystemObjectWorkspace.DatabaseFileName;
        string path = StoragePath.Require(store.Root, file);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        db.Open();
        return Read(db);
    }

    private static MaterialFolderReceipt? Read(SqliteConnection db)
    {
        if (db.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name", r => r.GetInt32(0), ("$name", Table)).Count == 0)
            return null;
        return db.Query($"SELECT json FROM {Table} WHERE id=1", r => SnapshotJson.Read<MaterialFolderReceipt>(r.GetString(0))).SingleOrDefault();
    }

    internal static MaterialFolderReceipt Capture(FileSystemDocumentFiles files, MaterialFolderStore store,
        IEnumerable<MaterialFolderMaterial> materials, bool allowHistorical = false, Guid? expectedStoreId = null, bool migration = false,
        IReadOnlyDictionary<(string, Guid), Guid?>? desired = null)
    {
        var inventory = files.Inventory(store.Root, readOnly: true);
        Guid? fileStoreId = inventory.StoreId == Guid.Empty ? null : inventory.StoreId;
        if (expectedStoreId is { } known && fileStoreId != known)
            return new(Guid.NewGuid(), fileStoreId, [], "Файловый индекс хранилища отсутствует или заменён.");
        var records = inventory.Records.ToDictionary(record => (record.Context, record.DocumentId));
        var links = inventory.Links.ToDictionary(link => (link.Context, link.DocumentId));
        var locations = inventory.Locations.ToDictionary(location => location.VersionId);
        var versions = inventory.Versions.ToLookup(version => version.FileRecordId);

        MaterialFolderInput Input(string context, MaterialFolderDocument document)
        {
            var key = (context, document.Id);
            if (fileStoreId is { } storeId && records.TryGetValue(key, out var record) && document.Sha256 is { Length: 64 })
            {
                var matched = versions[record.Id].Where(version =>
                    string.Equals(version.Sha256, document.Sha256, StringComparison.OrdinalIgnoreCase) &&
                    locations.TryGetValue(version.Id, out var location) && location.StoreId == storeId &&
                    string.Equals(MaterialFolderNames.Key(location.RelativePath), MaterialFolderNames.Key(document.SourcePath!), StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var selected = desired?.GetValueOrDefault(key);
                var version = matched.FirstOrDefault(candidate => candidate.Id == selected);
                if (version is null && matched.Length == 1 && (allowHistorical || matched[0].Id == links.GetValueOrDefault(key)?.VersionId))
                    version = matched[0];
                if (migration && matched.Length != 1) version = null;
                if (version is not null)
                    return new(document, new(storeId, version.Id, locations[version.Id].RelativePath,
                        version.Sha256, version.Length, version.OriginalName), null);
            }
            return new(document, null, "Сохранённая контекстная версия не подтверждена. Проверьте файл и сохраните документ.");
        }

        var result = materials.OrderBy(material => material.Id).Select(material => new MaterialFolderMaterialInput(material,
            material.Documents.Where(document => !string.IsNullOrWhiteSpace(document.SourcePath)).OrderBy(document => document.Id)
                .Select(document => Input(material.Context, document)).ToArray())).ToArray();
        return new(Guid.NewGuid(), fileStoreId, result);
    }

    internal static bool IsOperationalError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException or SqliteException;

    internal static string Fingerprint(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SnapshotJson.Write(value))));
}
