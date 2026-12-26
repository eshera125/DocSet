using System.Security.Cryptography;
using System.Text.Json;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace DocSet.Infrastructure.Workspace;

public enum ExternalDatabaseBackup { RequireChoice, Include, Exclude }

public sealed record BackupFile(string Path, long Length, string Sha256);
public sealed record BackupDatabase(string Path, int Schema, Guid StoreId);
public sealed record BackupObject(Guid ObjectId, string Folder, Guid? ConstructionId);
public sealed record BackupExternal(Guid ObjectId, Guid? ConstructionId, string Name, string? IncludedFolder);
public sealed record BackupJournal(string Folder, Guid Id, string Kind, string State);
public sealed record WorkspaceBackupManifest(int Format, Guid Id, DateTimeOffset CreatedAt, string DocSetVersion, string? GitSha,
    Guid LibraryStoreId, BackupDatabase[] Databases, BackupObject[] Objects, ConstructionSite[] Constructions,
    BackupFile[] Files, BackupJournal[] Journals, BackupExternal[] ExternalDatabases, string[] Exclusions, bool Complete);

public sealed partial class WorkspaceBackup(string version, string? gitSha = null, TimeProvider? clock = null)
{
    public const string ManifestName = "manifest.json";
    private const string DataFolder = "workspace";
    private const int Format = 1;
    private static readonly string[] Databases = [FileSystemObjectWorkspace.DatabaseFileName, SqliteLibrary.FileName, FileVersionIndex.Name];
    private static readonly HashSet<string> StoreEntries = new([
        .. Databases, .. Databases.Select(name => name + "-wal"), .. Databases.Select(name => name + "-journal"),
        "files", "templates", "generated", "design.json", FileSystemConstructionNumberRegistry.IndexFileName, ".operations",
        FileSystemDocumentFiles.DraftDirectory, MaterialFolderNames.Area,
    ], StringComparer.OrdinalIgnoreCase);

    internal Action<string>? Checkpoint { get; init; }

    public WorkspaceBackupManifest Create(string source, string destination, ExternalDatabaseBackup external = ExternalDatabaseBackup.RequireChoice,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var workspace = new FileSystemObjectWorkspace(source);
        string target = RequireNewDestination(workspace.Root, destination);
        if (!Directory.Exists(workspace.Root)) throw new DirectoryNotFoundException(workspace.Root);
        using var workspaceLease = WorkspaceEditingLease.Acquire(workspace.Root, forBackup: true);
        // The catalog guard precedes the store locks, matching object creation and rename.
        using var catalogLease = StorageMutation.Enter(workspace.Root);
        var original = new ConstructionDirectory(workspace.Root, workspace.Files).Read();
        var externalEntries = original.Memberships.Where(item => item.ExternalFolder is not null).ToArray();
        if (externalEntries.Length != 0 && external == ExternalDatabaseBackup.RequireChoice)
            throw new InvalidOperationException("Выберите включение или явное исключение внешних баз: " +
                string.Join(", ", externalEntries.Select(item => Path.GetFileName(item.ExternalFolder))));

        var stores = new List<(string Source, string Relative)> { (workspace.LibraryFolder, FileSystemObjectWorkspace.LibraryFolderName) };
        if (!File.Exists(Path.Combine(workspace.LibraryFolder, SqliteLibrary.FileName)))
            throw new InvalidDataException("В рабочей области отсутствует общая библиотека DocSet.");
        var exclusions = new List<string>();
        foreach (var folder in Directory.EnumerateFileSystemEntries(workspace.Root))
        {
            RejectLink(folder);
            string name = Path.GetFileName(folder);
            if (name is FileSystemObjectWorkspace.LibraryFolderName or ConstructionDirectory.FolderName) continue;
            if (Directory.Exists(folder) && File.Exists(Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName)))
                stores.Add((folder, name));
            else exclusions.Add("Вне формата рабочей области: " + name);
        }
        foreach (var site in original.Sites)
        {
            string relative = $"{ConstructionDirectory.FolderName}/{site.Id:N}";
            string path = StoragePath.Require(workspace.Root, relative);
            if (Directory.Exists(path)) stores.Add((path, relative));
        }
        var externalDatabases = new List<BackupExternal>();
        foreach (var entry in externalEntries)
        {
            if (external == ExternalDatabaseBackup.Exclude)
            {
                externalDatabases.Add(new(entry.ObjectId, entry.SiteId, Path.GetFileName(entry.ExternalFolder!), null));
                continue;
            }
            string folder = new[] { entry.RenameTarget, entry.ExternalFolder }.OfType<string>()
                .FirstOrDefault(path => File.Exists(StoragePath.Require(path, FileSystemObjectWorkspace.DatabaseFileName)))
                ?? throw new IOException("Внешняя рабочая база недоступна: " + entry.ExternalFolder);
            if (Overlaps(workspace.Root, folder) || Overlaps(folder, target) ||
                stores.Any(store => Overlaps(store.Source, folder)))
                throw new IOException("Пути внешней рабочей базы пересекаются с рабочей областью или назначением: " + folder);
            string relative = "Внешняя база " + entry.ObjectId.ToString("N");
            stores.Add((folder, relative));
            externalDatabases.Add(new(entry.ObjectId, entry.SiteId, Path.GetFileName(folder), relative));
        }

        if (stores.Select(x => x.Relative).Distinct(StringComparer.OrdinalIgnoreCase).Count() != stores.Count)
            throw new IOException("Имена папок архива конфликтуют.");
        var leases = new Stack<IDisposable>();
        try
        {
            // Keep both guards through publication. A session entering after discovery can only
            // acquire its database lease after the archive is finished.
            foreach (var store in stores.OrderBy(store => store.Source, StringComparer.OrdinalIgnoreCase))
            {
                leases.Push(StorageMutation.Enter(store.Source));
                string db = StoragePath.Require(store.Source, FileSystemObjectWorkspace.DatabaseFileName);
                if (File.Exists(db)) leases.Push(ObjectEditingLease.Acquire(db));
            }
            Checkpoint?.Invoke("backup:Locked");
            return Publish(target, staging =>
            {
                string data = Directory.CreateDirectory(Path.Combine(staging, DataFolder)).FullName;
                foreach (var (store, relative) in stores)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report("Копирование: " + relative);
                    string storeCopy = StoragePath.Require(data, relative);
                    CopyStore(store, storeCopy, exclusions, cancellationToken);
                    CopyRecognitionPlan(store, storeCopy, cancellationToken);
                    if (File.Exists(StoragePath.Require(store, FileSystemObjectWorkspace.DatabaseFileName)))
                        CopyBatchHistory(workspace.Files, store, storeCopy, target, cancellationToken);
                }

                var membership = original.Memberships.Where(item => item.ExternalFolder is null ||
                    externalDatabases.Any(entry => entry.ObjectId == item.ObjectId && entry.IncludedFolder is not null))
                    .Select(item => item with { ExternalFolder = null, RenameTarget = null }).ToList();
                string catalog = Directory.CreateDirectory(StoragePath.Require(data, ConstructionDirectory.FolderName)).FullName;
                ConstructionDirectory.Write(Path.Combine(catalog, "catalog.json"), new ConstructionDirectory.State(original.Sites, membership));
                NormalizeSqlite(data);
                var inspection = Inspect(data, cancellationToken);
                var inventory = Inventory(data, cancellationToken);
                var manifest = new WorkspaceBackupManifest(Format, Guid.NewGuid(), (clock ?? TimeProvider.System).GetUtcNow(), version, gitSha,
                    inspection.LibraryStoreId, inspection.Databases, inspection.Objects, inspection.Constructions, inventory,
                    inspection.Journals, [.. externalDatabases], [.. exclusions.Order(StringComparer.Ordinal)],
                    externalDatabases.All(entry => entry.IncludedFolder is not null));
                ConstructionDirectory.Write(Path.Combine(staging, ManifestName), manifest);
                VerifyManifest(manifest, data, cancellationToken);
                return manifest;
            });
        }
        finally
        {
            while (leases.TryPop(out var lease)) lease.Dispose();
        }
    }

    public WorkspaceBackupManifest Restore(string backup, string destination, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string archive = Path.GetFullPath(backup);
        string target = RequireNewDestination(archive, destination);
        new FileSystemObjectWorkspace(target).CheckCompatibility();
        using var sourceLease = StorageHandles.HoldDirectory(archive, create: false);
        using var manifestStream = StorageHandles.OpenRead(StoragePath.Require(archive, ManifestName));
        WorkspaceBackupManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<WorkspaceBackupManifest>(manifestStream)
                ?? throw new InvalidDataException("Манифест пуст.");
        }
        catch (JsonException error) { throw new InvalidDataException("Манифест резервной копии повреждён.", error); }
        string data = StoragePath.Require(archive, DataFolder);
        ValidateManifestHeader(manifest);
        CheckFileList(manifest, data, cancellationToken);
        return Publish(target, staging =>
        {
            foreach (var file in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report("Восстановление: " + file.Path);
                string to = StoragePath.Require(staging, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                CopyFile(StoragePath.Require(data, file.Path), to);
            }
            VerifyManifest(manifest, staging, cancellationToken);
            return manifest;
        });
    }

    private WorkspaceBackupManifest Publish(string target, Func<string, WorkspaceBackupManifest> prepare)
    {
        string parent = Path.GetDirectoryName(target)!;
        using var parentLease = StorageHandles.HoldDirectory(parent, create: false);
        string stage = Path.Combine(parent, ".docset-backup-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var manifest = prepare(stage);
            Checkpoint?.Invoke("backup:Verified");
            Directory.Move(stage, target);
            return manifest;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private void CopyStore(string source, string target, List<string> exclusions, CancellationToken cancellation)
    {
        Directory.CreateDirectory(target);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            cancellation.ThrowIfCancellationRequested();
            RejectLink(path);
            string name = Path.GetFileName(path);
            if (!StoreEntries.Contains(name))
            {
                if (!Databases.Any(db => name.Equals(db + "-shm", StringComparison.OrdinalIgnoreCase)) &&
                    !name.Equals(FileSystemConstructionNumberRegistry.LockFileName, StringComparison.OrdinalIgnoreCase))
                    exclusions.Add(Path.GetFileName(source) + "/" + name);
                continue;
            }
            string to = StoragePath.Require(target, name);
            if (Directory.Exists(path))
                CopyTree(path, to, cancellation);
            else
                CopyFile(path, to, databaseLease: name.Equals(FileSystemObjectWorkspace.DatabaseFileName, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void CopyRecognitionPlan(string source, string target, CancellationToken cancellation)
    {
        string sourceArea = Path.Combine(source, ".docset");
        string sourceQueue = Path.Combine(sourceArea, "recognition");
        if (!Directory.Exists(sourceQueue)) return;
        RejectLink(sourceArea);
        RejectLink(sourceQueue);
        var from = new JsonRecognitionStore(sourceQueue);
        var to = new JsonRecognitionStore(Path.Combine(target, ".docset", "recognition"));
        foreach (var batch in from.ReadBatches())
        {
            cancellation.ThrowIfCancellationRequested();
            to.SaveBatch(batch with { CloudConsentId = null, PolicyRevision = null, RouteFingerprint = null }, isolatedCopy: true);
            foreach (var job in batch.Items?.Select(item => item.JobId) ?? batch.Targets.Select(item => item.JobId))
            {
                MaterialRecognitionCheckpoint checkpoint;
                try
                {
                    checkpoint = from.ReadCheckpoint(job);
                    if (checkpoint.BatchId != (batch.ContractVersion == 2 ? batch.Id : (Guid?)null) ||
                        checkpoint.Target is { } targetRow && !batch.Targets.Contains(targetRow) ||
                        checkpoint.Import is { } pending && batch.PendingImports?.Contains(pending) != true)
                        throw new InvalidDataException();
                }
                catch (Exception e) when (e is InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
                {
                    checkpoint = new(job, MaterialRecognitionProgress.NeedsReview,
                        BatchId: batch.ContractVersion == 2 ? batch.Id : null);
                }
                to.SaveCheckpoint(checkpoint with
                {
                    // Parsed results and external request history stay in the original workspace.
                    Progress = (checkpoint.ResultId is not null || checkpoint.Progress == MaterialRecognitionProgress.Processing) &&
                        checkpoint.Progress != MaterialRecognitionProgress.Finished
                        ? MaterialRecognitionProgress.NeedsReview : checkpoint.Progress
                }, isolatedCopy: true);
            }
        }
    }

    private void CopyTree(string source, string target, CancellationToken cancellation)
    {
        using var directory = StorageHandles.HoldDirectory(source, create: false);
        Directory.CreateDirectory(target);
        foreach (string path in Directory.EnumerateFileSystemEntries(source))
        {
            cancellation.ThrowIfCancellationRequested();
            RejectLink(path);
            string name = Path.GetFileName(path);
            if (Path.GetFileName(source) == FileSystemDocumentFiles.DraftDirectory && Path.GetExtension(name) is ".part" or ".tmp")
                continue;
            string to = StoragePath.Require(target, name);
            if (Directory.Exists(path)) CopyTree(path, to, cancellation);
            else CopyFile(path, to);
        }
    }

    private void CopyBatchHistory(IDocumentFiles files, string source, string target, string backupTarget, CancellationToken cancellation)
    {
        foreach (var batch in BatchHistoryBackup.Read(source, files))
        {
            if (Overlaps(batch.SourceFolder, backupTarget))
                throw new IOException("Назначение резервной копии пересекается с папкой выпуска: " + batch.SourceFolder);
            string folder = StoragePath.Require(target, batch.ArchiveFolder);
            using var lease = batch.Files.Count == 0 ? null : StorageHandles.HoldDirectory(batch.SourceFolder, create: false);
            foreach (var file in batch.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                string to = StoragePath.Require(folder, file.RelativePath);
                string from = StoragePath.Require(batch.SourceFolder, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                // An already restored area contains the same managed archive files.
                if (!File.Exists(to)) CopyFile(from, to);
                if (!string.Equals(files.Hash(to), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Файл пакетного выпуска изменился: " + file.RelativePath);
            }
            string start = StoragePath.Require(target, batch.JournalPath);
            File.WriteAllText(start, batch.PortableJournal);
        }
    }

    private void CopyFile(string source, string target, bool databaseLease = false)
    {
        using var input = StorageHandles.OpenRead(source, allowWriter: databaseLease);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Checkpoint?.Invoke("backup:CopyFile");
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
        input.Position = output.Position = 0;
        if (!SHA256.HashData(input).SequenceEqual(SHA256.HashData(output)))
            throw new IOException("Файл изменился при копировании: " + source);
    }

    private static string RequireNewDestination(string source, string destination)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Overlaps(source, target) || StoragePath.HasLink(target) || Path.Exists(target))
            throw new IOException("Укажите новую папку вне источника без файловых ссылок: " + target);
        string? parent = Path.GetDirectoryName(target);
        if (parent is null || !Directory.Exists(parent) || !StoragePath.IsWindowsSegment(Path.GetFileName(target)))
            throw new IOException("Родительская папка назначения недоступна: " + target);
        return target;
    }

    private static bool Overlaps(string first, string second) => Inside(first, second) || Inside(second, first);
    private static bool Inside(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Файловая ссылка или облачный заполнитель: " + path);
    }
}
