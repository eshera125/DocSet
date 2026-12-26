using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;
using static DocSet.Infrastructure.Sqlite.Sql;

namespace DocSet.Infrastructure.Workspace;

/// <summary>
/// Согласованный реестр номеров актов на уровне строительства (D.3, D-05).
/// Источник истины — рабочие SQLite-базы строительства из <see cref="ConstructionDirectory"/>.
/// Файл <c>_construction/&lt;siteId&gt;/numbers.json</c> (формат 2) является исключительно проверяемым ускоряющим кэшем
/// исторических снимков: активные акты и штамп таблиц сверяются напрямую с SQLite и криптографической суммой SHA-256.
/// Иерархия блокировок: <c>_construction/catalog.lock</c> (Read/Write) → <c>_construction/&lt;siteId&gt;/numbers.lock</c> (Exclusive) → БД объекта.
/// </summary>
internal sealed class FileSystemConstructionNumberRegistry(string root, IDocumentFiles files) : IConstructionNumberRegistry
{
    internal const string IndexFileName = "numbers.json";
    internal const string LockFileName = "numbers.lock";
    private const int CurrentCacheFormat = 2;

    private sealed record CachedObjectNumbers(
        Guid ObjectId,
        string ObjectName,
        long Revision,
        string DbStampHash,
        string EntriesHash,
        List<ConstructionActNumber> Entries);

    private sealed record IndexFile(int Format, Guid ConstructionSiteId, List<CachedObjectNumbers> Objects);

    private sealed record DatabaseStamp(
        Guid ObjectId,
        int SchemaVersion,
        long Revision,
        IReadOnlyList<string> NumberMask,
        IReadOnlyList<Act> ActiveActs,
        IReadOnlyList<Guid> HistoricalInputIds,
        string DbStampHash);

    [ThreadStatic]
    private static HashSet<(string Root, Guid SiteId)>? _heldSiteLocks;

    private readonly string _normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    private ConstructionDirectory DirectoryCatalog => new(_normalizedRoot, files);

    public ConstructionNumberSnapshot Inspect(ObjectLocation location)
    {
        using var catalogLock = DirectoryCatalog.EnterReadLock();
        Guid? siteId = ResolveSiteId(location);
        if (siteId is null)
            return ConstructionNumberSnapshot.Empty(null);

        return Reconcile(siteId.Value, writeCache: false);
    }

    public T ExecuteLocked<T>(ObjectLocation location, Func<ConstructionNumberSnapshot, T> action)
    {
        // Удерживаем разделяемую блокировку каталога строительств до завершения всей операции,
        // чтобы SetConstructionSite/RenameObject не могли изменить принадлежность баз во время проверки или выпуска.
        using var catalogLock = DirectoryCatalog.EnterReadLock();
        Guid? siteId = ResolveSiteId(location);
        if (siteId is null)
            return action(ConstructionNumberSnapshot.Empty(null));

        using var lockScope = EnterSiteLock(siteId.Value);
        var snapshot = Reconcile(siteId.Value, writeCache: true);
        return action(snapshot);
    }

    public void Refresh(ObjectLocation location)
    {
        try
        {
            using var catalogLock = DirectoryCatalog.EnterReadLock();
            Guid? siteId = ResolveSiteId(location);
            if (siteId is null) return;
            using var lockScope = EnterSiteLock(siteId.Value);
            Reconcile(siteId.Value, writeCache: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            Trace.TraceWarning("Обновление индекса номеров строительства: {0}", ex.Message);
        }
    }

    public IReadOnlyList<CommandDiagnostic> InspectConflicts(ObjectLocation location)
    {
        using var catalogLock = DirectoryCatalog.EnterReadLock();
        Guid? siteId = ResolveSiteId(location);
        string dbPath = Path.Combine(location.Folder, FileSystemObjectWorkspace.DatabaseFileName);
        if (!File.Exists(dbPath))
            return [];

        var stamp = ReadDatabaseStamp(dbPath);
        var historical = ReadHistoricalInputs(dbPath, stamp.SchemaVersion);
        var snapshot = siteId is { } s ? Reconcile(s, writeCache: false) : ConstructionNumberSnapshot.Empty(null);
        var site = new ObjectSite { Id = stamp.ObjectId, Settings = ObjectSettings.Default with { NumberMask = stamp.NumberMask } };
        var catalog = new ObjectCatalog(site, [], [], [], [], [], [], [], []);
        var results = new List<CommandDiagnostic>();
        foreach (var act in stamp.ActiveActs)
        {
            results.AddRange(ActNumberPolicy.CheckAct(act, catalog, stamp.ActiveActs, historical, snapshot, strictVerification: false));
        }
        return results;
    }

    internal void InvalidateSite(Guid siteId)
    {
        try
        {
            string folder = SiteFolder(siteId);
            if (!Directory.Exists(folder)) return;
            using var lockScope = EnterSiteLock(siteId);
            string indexPath = StoragePath.Require(folder, IndexFileName);
            if (File.Exists(indexPath)) File.Delete(indexPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Сброс индекса номеров строительства: {0}", ex.Message);
        }
    }

    private SiteLockScope EnterSiteLock(Guid siteId)
    {
        var held = _heldSiteLocks ??= new(RootSiteComparer.Instance);
        var key = (_normalizedRoot, siteId);
        if (!held.Add(key))
            return new SiteLockScope(key, stream: null, owned: false);

        try
        {
            return new SiteLockScope(key, AcquireConstructionLock(siteId), owned: true);
        }
        catch
        {
            held.Remove(key);
            throw;
        }
    }

    private sealed class RootSiteComparer : IEqualityComparer<(string Root, Guid SiteId)>
    {
        public static RootSiteComparer Instance { get; } = new();
        public bool Equals((string Root, Guid SiteId) x, (string Root, Guid SiteId) y) =>
            x.SiteId == y.SiteId && string.Equals(x.Root, y.Root, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Root, Guid SiteId) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Root), obj.SiteId);
    }

    private readonly struct SiteLockScope((string Root, Guid SiteId) key, FileStream? stream, bool owned) : IDisposable
    {
        public void Dispose()
        {
            if (!owned) return;
            try { stream?.Dispose(); }
            finally { _heldSiteLocks?.Remove(key); }
        }
    }

    private Guid? ResolveSiteId(ObjectLocation location)
    {
        if (location.ObjectId is { } id)
        {
            var state = DirectoryCatalog.Read();
            return state.Find(id)?.SiteId;
        }

        string dbPath = Path.Combine(location.Folder, FileSystemObjectWorkspace.DatabaseFileName);
        if (File.Exists(dbPath))
        {
            try
            {
                var stamp = ReadDatabaseStamp(dbPath);
                return DirectoryCatalog.Read().Find(stamp.ObjectId)?.SiteId;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
            {
                // Fall back to location metadata below.
            }
        }
        return location.ConstructionSiteId;
    }

    private string SiteFolder(Guid siteId) =>
        StoragePath.Require(_normalizedRoot, Path.Combine(ConstructionDirectory.FolderName, siteId.ToString("N")));

    private FileStream AcquireConstructionLock(Guid siteId)
    {
        string folder = SiteFolder(siteId);
        Directory.CreateDirectory(folder);
        string lockPath = StoragePath.Require(folder, LockFileName);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(15))
            {
                Thread.Sleep(20);
            }
        }
    }

    private ConstructionNumberSnapshot Reconcile(Guid siteId, bool writeCache)
    {
        var state = DirectoryCatalog.Read();
        var members = state.Memberships.Where(m => m.SiteId == siteId).ToArray();
        var localFoldersByObjectId = DiscoverLocalObjects();
        var cached = ReadCache(siteId);
        var entries = new List<ConstructionActNumber>();
        var unreachable = new List<UnreachableConstructionDatabase>();
        var updatedCache = new List<CachedObjectNumbers>();
        bool cacheChanged = cached is null || cached.Objects.Count != members.Length;

        foreach (var member in members)
        {
            var candidateFolders = ResolveMemberFolders(member, localFoldersByObjectId, out bool hasDuplicateCopies);
            string displayName = candidateFolders.Count > 0
                ? Path.GetFileName(candidateFolders[0])
                : member.ExternalFolder is not null
                    ? Path.GetFileName(member.ExternalFolder)
                    : member.ObjectId.ToString("N")[..8];

            if (hasDuplicateCopies)
            {
                unreachable.Add(new(member.ObjectId, displayName, "обнаружены дублирующиеся копии рабочей базы с одинаковым ObjectId"));
                cacheChanged = true;
            }

            if (candidateFolders.Count == 0)
            {
                unreachable.Add(new(member.ObjectId, displayName, "папка рабочей базы недоступна"));
                continue;
            }

            for (int copyIdx = 0; copyIdx < candidateFolders.Count; copyIdx++)
            {
                string folder = candidateFolders[copyIdx];
                string copyName = Path.GetFileName(folder);
                string database = Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName);
                if (!File.Exists(database))
                {
                    unreachable.Add(new(member.ObjectId, copyName, "файл object.docset не найден"));
                    continue;
                }

                try
                {
                    if (StoragePath.HasLink(database))
                    {
                        unreachable.Add(new(member.ObjectId, copyName, "путь содержит файловую ссылку"));
                        continue;
                    }

                    var stamp = ReadDatabaseStamp(database);
                    if (stamp.ObjectId != member.ObjectId)
                    {
                        unreachable.Add(new(member.ObjectId, copyName, "по пути находится база с другим идентификатором объекта"));
                        continue;
                    }

                    var cachedEntry = !hasDuplicateCopies
                        ? cached?.Objects.FirstOrDefault(o => o.ObjectId == member.ObjectId)
                        : null;

                    if (cachedEntry is not null && IsValidCachedEntry(siteId, member.ObjectId, copyName, stamp, cachedEntry))
                    {
                        entries.AddRange(cachedEntry.Entries);
                        updatedCache.Add(cachedEntry);
                        continue;
                    }

                    var historical = ReadHistoricalInputs(database, stamp.SchemaVersion);
                    var scanned = ActNumberPolicy.ExtractNumbers(member.ObjectId, copyName, stamp.NumberMask, stamp.ActiveActs, historical).ToList();
                    entries.AddRange(scanned);
                    if (!hasDuplicateCopies)
                    {
                        string entriesHash = ComputeEntriesHash(siteId, member.ObjectId, copyName, stamp.DbStampHash, scanned);
                        updatedCache.Add(new(member.ObjectId, copyName, stamp.Revision, stamp.DbStampHash, entriesHash, scanned));
                    }
                    cacheChanged = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException or InvalidDataException)
                {
                    unreachable.Add(new(member.ObjectId, copyName, ex.Message));
                }
            }
        }

        if (writeCache && cacheChanged)
        {
            TryWriteCache(siteId, new IndexFile(CurrentCacheFormat, siteId, updatedCache));
        }

        return new ConstructionNumberSnapshot(siteId, entries, unreachable);
    }

    private static bool IsValidCachedEntry(
        Guid siteId,
        Guid expectedObjectId,
        string expectedName,
        DatabaseStamp stamp,
        CachedObjectNumbers cachedEntry)
    {
        if (cachedEntry.Entries is null ||
            cachedEntry.Revision != stamp.Revision ||
            !string.Equals(cachedEntry.ObjectName, expectedName, StringComparison.Ordinal) ||
            !string.Equals(cachedEntry.DbStampHash, stamp.DbStampHash, StringComparison.Ordinal))
        {
            return false;
        }

        if (cachedEntry.Entries.Any(e => e is null || e.ObjectId != expectedObjectId || string.IsNullOrWhiteSpace(e.NormalizedNumber)))
            return false;

        string expectedEntriesHash = ComputeEntriesHash(siteId, expectedObjectId, expectedName, stamp.DbStampHash, cachedEntry.Entries);
        return string.Equals(cachedEntry.EntriesHash, expectedEntriesHash, StringComparison.Ordinal);
    }

    private static string ComputeEntriesHash(
        Guid siteId,
        Guid objectId,
        string objectName,
        string dbStampHash,
        IReadOnlyList<ConstructionActNumber> entries)
    {
        var sb = new StringBuilder(256 + entries.Count * 96);
        sb.Append(siteId.ToString("N")).Append('|')
          .Append(objectId.ToString("N")).Append('|')
          .Append(objectName).Append('|')
          .Append(dbStampHash).Append('|')
          .Append(entries.Count).Append('|');
        foreach (var e in entries)
        {
            sb.Append(e.ActId.ToString("N")).Append(':')
              .Append(e.ActType).Append(':')
              .Append(e.NormalizedNumber).Append(':')
              .Append((int)e.Status).Append(':')
              .Append(e.IsHistorical ? '1' : '0').Append(':')
              .Append(e.InputVersionId?.ToString("N") ?? "-").Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private Dictionary<Guid, List<string>> DiscoverLocalObjects()
    {
        var map = new Dictionary<Guid, List<string>>();
        if (!Directory.Exists(_normalizedRoot)) return map;
        foreach (string folder in Directory.EnumerateDirectories(_normalizedRoot))
        {
            string name = Path.GetFileName(folder);
            if (name.Equals(FileSystemObjectWorkspace.LibraryFolderName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(ConstructionDirectory.FolderName, StringComparison.OrdinalIgnoreCase))
                continue;
            string db = Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName);
            if (!File.Exists(db)) continue;
            try
            {
                var stamp = ReadDatabaseStamp(db);
                if (stamp.ObjectId != Guid.Empty)
                {
                    if (!map.TryGetValue(stamp.ObjectId, out var list))
                        map[stamp.ObjectId] = list = [];
                    list.Add(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException or InvalidDataException)
            {
                // Недоступные локальные папки будут отражены при проверке конкретного члена.
            }
        }
        return map;
    }

    private static List<string> ResolveMemberFolders(
        ConstructionDirectory.Membership member,
        Dictionary<Guid, List<string>> localByObjectId,
        out bool hasDuplicateCopies)
    {
        var folders = new List<string>();
        hasDuplicateCopies = false;

        if (member.ExternalFolder is not null)
        {
            foreach (string? candidate in new[] { member.RenameTarget, member.ExternalFolder })
            {
                if (candidate is not null && File.Exists(Path.Combine(candidate, FileSystemObjectWorkspace.DatabaseFileName)))
                {
                    folders.Add(candidate);
                    break;
                }
            }

            if (localByObjectId.TryGetValue(member.ObjectId, out var conflictingLocals))
            {
                foreach (string local in conflictingLocals)
                {
                    if (!folders.Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(local), StringComparison.OrdinalIgnoreCase)))
                    {
                        folders.Add(local);
                        hasDuplicateCopies = true;
                    }
                }
            }

            return folders;
        }

        if (localByObjectId.TryGetValue(member.ObjectId, out var locals))
        {
            folders.AddRange(locals);
            if (locals.Count > 1)
                hasDuplicateCopies = true;
        }

        return folders;
    }

    private static DatabaseStamp ReadDatabaseStamp(string database)
    {
        using var connection = OpenReadOnly(database);
        int schemaVersion = SqliteSchema.GetVersion(connection);
        if (schemaVersion <= 0)
            throw new InvalidDataException("Рабочая база не инициализирована.");

        var sites = connection.Query("SELECT id, settings_json FROM object_site", row => (IdText: row.GetString(0), SettingsJson: row.GetString(1)));
        if (sites is not [var siteRow] || !Guid.TryParse(siteRow.IdText, out var objectId) || objectId == Guid.Empty)
            throw new InvalidDataException("Отсутствует уникальный идентификатор объекта.");

        long revision = HasTable(connection, "save_revision")
            ? connection.Query("SELECT value FROM save_revision", row => row.GetInt64(0)).SingleOrDefault()
            : 0L;

        var mask = SettingsJson.Read(siteRow.SettingsJson).NumberMask;
        var acts = connection.Query(
            "SELECT id, act_type, number_base, number_suffix, level1, level2, level3, legacy_id, status FROM act ORDER BY id",
            row => new Act
            {
                Id = G(row, 0),
                ObjectId = objectId,
                ActType = row.GetString(1),
                NumberBase = NI(row, 2),
                NumberSuffix = row.GetString(3),
                Level1 = row.GetString(4),
                Level2 = row.GetString(5),
                Level3 = row.GetString(6),
                LegacyId = NI(row, 7),
                Status = (ActStatus)row.GetInt32(8),
            });

        List<Guid> historicalIds = HasTable(connection, "act_input_version")
            ? connection.Query("SELECT id FROM act_input_version ORDER BY rowid", row => G(row, 0))
            : [];

        var sb = new StringBuilder(256 + acts.Count * 80 + historicalIds.Count * 36);
        sb.Append(schemaVersion).Append('|')
          .Append(revision.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(siteRow.SettingsJson).Append('|')
          .Append(acts.Count).Append('|');
        foreach (var a in acts)
        {
            sb.Append(a.Id.ToString("N")).Append(':')
              .Append(a.ActType).Append(':')
              .Append(a.NumberBase?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(':')
              .Append(a.NumberSuffix).Append(':')
              .Append(a.Level1).Append(':')
              .Append(a.Level2).Append(':')
              .Append(a.Level3).Append(':')
              .Append(a.LegacyId?.ToString(CultureInfo.InvariantCulture) ?? "-").Append(':')
              .Append((int)a.Status).Append(';');
        }
        sb.Append("|hist=").Append(historicalIds.Count).Append('|');
        foreach (var hid in historicalIds)
            sb.Append(hid.ToString("N")).Append(',');

        string dbStampHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        return new DatabaseStamp(objectId, schemaVersion, revision, mask, acts, historicalIds, dbStampHash);
    }

    private static List<ActInputVersion> ReadHistoricalInputs(string database, int schemaVersion)
    {
        if (schemaVersion < 12) return [];
        using var connection = OpenReadOnly(database);
        if (!HasTable(connection, "act_input_version")) return [];
        return connection.Query("SELECT json FROM act_input_version ORDER BY rowid",
            row => SnapshotJson.Read<ActInputVersion>(row.GetString(0)));
    }

    private static bool HasTable(SqliteConnection connection, string tableName) =>
        connection.Query("SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name",
            row => row.GetInt32(0), ("$name", tableName)).Count > 0;

    private static SqliteConnection OpenReadOnly(string database)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private IndexFile? ReadCache(Guid siteId)
    {
        try
        {
            string path = StoragePath.Require(SiteFolder(siteId), IndexFileName);
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var file = JsonSerializer.Deserialize<IndexFile>(stream);
            return file is { Format: CurrentCacheFormat, Objects: not null } && file.ConstructionSiteId == siteId ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void TryWriteCache(Guid siteId, IndexFile index)
    {
        try
        {
            string folder = SiteFolder(siteId);
            Directory.CreateDirectory(folder);
            ConstructionDirectory.Write(StoragePath.Require(folder, IndexFileName), index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Запись индекса номеров строительства: {0}", ex.Message);
        }
    }
}
