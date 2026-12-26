using System.Diagnostics;
using System.Text.Json;
using DocSet.Application.Objects;
using DocSet.Domain.Objects;

namespace DocSet.Infrastructure.Workspace;

/// <summary>Каталог строительств и явных привязок нативных объектов одной рабочей области.</summary>
internal sealed class ConstructionDirectory(string root, IDocumentFiles files)
{
    internal const string FolderName = "_construction";
    internal const string LockFileName = "catalog.lock";

    [ThreadStatic]
    private static Dictionary<string, int>? _heldCatalogLocks;

    internal sealed record Membership(Guid ObjectId, Guid? SiteId, string? ExternalFolder, string? RenameTarget = null);

    internal sealed record State(List<ConstructionSite> Sites, List<Membership> Memberships)
    {
        public Membership? Find(Guid id) => Memberships.SingleOrDefault(entry => entry.ObjectId == id);

        public void Set(Membership entry)
        {
            Memberships.RemoveAll(current => current.ObjectId == entry.ObjectId);
            if (entry.SiteId is not null || entry.ExternalFolder is not null)
                Memberships.Add(entry);
        }
    }

    private string Folder => StoragePath.Require(root, FolderName);
    private string CatalogPath => StoragePath.Require(Folder, "catalog.json");
    private string LockPath => StoragePath.Require(Folder, LockFileName);

    public State Read()
    {
        try
        {
            using var stream = new FileStream(CatalogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var state = JsonSerializer.Deserialize<State>(stream);
            if (state is null || state.Sites is null || state.Memberships is null ||
                state.Sites.Any(site => site is null || site.Id == Guid.Empty || string.IsNullOrWhiteSpace(site.Name)) ||
                state.Memberships.Any(entry => entry is null || entry.ObjectId == Guid.Empty ||
                    entry.ExternalFolder is { } path && !Path.IsPathFullyQualified(path) ||
                    entry.RenameTarget is { } target && (entry.ExternalFolder is null || !Path.IsPathFullyQualified(target))) ||
                state.Sites.Select(site => site.Id).Distinct().Count() != state.Sites.Count ||
                state.Memberships.Select(entry => entry.ObjectId).Distinct().Count() != state.Memberships.Count ||
                state.Memberships.Any(entry => entry.SiteId is { } id && state.Sites.All(site => site.Id != id)))
                throw new InvalidDataException("Нарушена целостность каталога строительных объектов.");
            return state;
        }
        catch (FileNotFoundException) { return new([], []); }
        catch (DirectoryNotFoundException) { return new([], []); }
        catch (JsonException ex) { throw new InvalidDataException("Каталог строительных объектов повреждён.", ex); }
    }

    public T Change<T>(Func<State, T> change) => WithLock(save =>
    {
        var state = Read();
        var result = change(state);
        save(state);
        return result;
    });

    /// <summary>
    /// Разделяемая межпроцессная блокировка чтения каталога строительств (уровень 2 иерархии блокировок).
    /// Удерживается во время проверки и фиксации номеров/выпуска, исключая перенос базы между строительствами
    /// в промежутке между определением области проверки и коммитом SQLite.
    /// </summary>
    public IDisposable EnterReadLock()
    {
        string normalized = Path.GetFullPath(LockPath);
        var held = _heldCatalogLocks ??= new(StringComparer.OrdinalIgnoreCase);
        if (held.TryGetValue(normalized, out int depth) && depth > 0)
        {
            held[normalized] = depth + 1;
            return new CatalogLockScope(normalized, null, null);
        }

        var directory = files.HoldDirectory(Folder, create: true);
        try
        {
            var stream = OpenLockWithRetry(normalized, exclusive: false);
            held[normalized] = 1;
            return new CatalogLockScope(normalized, stream, directory);
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    public T WithLock<T>(Func<Action<State>, T> action)
    {
        using var mutation = Library.StorageMutation.Enter(root, create: true);
        string normalized = Path.GetFullPath(LockPath);
        var held = _heldCatalogLocks ??= new(StringComparer.OrdinalIgnoreCase);
        if (held.TryGetValue(normalized, out int depth) && depth > 0)
        {
            return action(state => Write(CatalogPath, state));
        }

        using var directory = files.HoldDirectory(Folder, create: true);
        using var lease = OpenLockWithRetry(normalized, exclusive: true);
        held[normalized] = 1;
        try
        {
            return action(state => Write(CatalogPath, state));
        }
        finally
        {
            held.Remove(normalized);
        }
    }

    private static FileStream OpenLockWithRetry(string lockPath, bool exclusive)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return exclusive
                    ? new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
                    : new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read);
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(15))
            {
                Thread.Sleep(20);
            }
        }
    }

    private sealed class CatalogLockScope(string key, FileStream? stream, IDisposable? directory) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_heldCatalogLocks is { } held && held.TryGetValue(key, out int depth))
                {
                    if (depth <= 1) held.Remove(key);
                    else held[key] = depth - 1;
                }
            }
            finally
            {
                try { stream?.Dispose(); }
                finally { directory?.Dispose(); }
            }
        }
    }

    internal static void Write<T>(string path, T state)
    {
        string temporary = StoragePath.Require(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, state);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
