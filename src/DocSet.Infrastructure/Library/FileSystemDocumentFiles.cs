using System.Security.Cryptography;
using DocSet.Application.Objects;
using DocSet.Domain.Library;

namespace DocSet.Infrastructure.Library;

public sealed partial class FileSystemDocumentFiles(Action<string>? checkpoint = null) :
    IVersionedDocumentFiles, IStorageOperations, IExportDestinationGuard, IStorageCleanup
{
    public IMaterialFolders MaterialFolders => new MaterialFolderProjection(this, checkpoint);

    public StoredFile Import(string sourcePath, string storeRoot)
    {
        string source = Path.GetFullPath(sourcePath);
        using var input = StorageHandles.OpenImportSource(source);
        string hash = Convert.ToHexString(SHA256.HashData(input));
        using var mutation = StorageMutation.Enter(storeRoot, create: true);
        string name = Path.GetFileName(source);
        string oldRelative = Path.Combine("files", hash[..16], name);
        string oldPath = StoragePath.Require(storeRoot, oldRelative);
        if (File.Exists(oldPath))
        {
            string existing = Hash(oldPath);
            if (existing == hash) return new StoredFile(oldRelative, hash);
            if (!existing.StartsWith(hash[..16], StringComparison.Ordinal))
                throw new IOException("Файл в хранилище повреждён: SHA-256 не совпадает. " + oldRelative);
        }
        string relative = Path.Combine("files", hash, name);
        using var hashDirectory = HoldDirectory(Path.Combine(storeRoot, "files", hash), create: true);
        return Publish();

        StoredFile Publish()
        {
            string? blob = Directory.EnumerateFiles(Path.Combine(storeRoot, "files", hash)).FirstOrDefault();
            if (blob is not null) relative = Path.GetRelativePath(storeRoot, blob);
            string target = StoragePath.Require(storeRoot, relative);
            using var directories = HoldDirectory(Path.GetDirectoryName(target)!, create: true);
            if (File.Exists(target)) return VerifyExisting();
            string temporary = StoragePath.Require(storeRoot, Path.Combine(".operations", Guid.NewGuid().ToString("N") + ".tmp"));
            using var temporaryDirectory = HoldDirectory(Path.GetDirectoryName(temporary)!, create: true);
            var operation = new StorageOperation(Guid.NewGuid(), "copy", "Prepared", SnapshotJson.Write(new CopyOperation(Path.GetRelativePath(storeRoot, temporary), relative, hash)), DateTimeOffset.UtcNow);
            WriteOperation(storeRoot, operation);
            using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                input.Position = 0;
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
                output.Dispose();
                if (Hash(temporary) != hash) throw new IOException("SHA-256 копии отличается от исходного файла");
                WriteOperation(storeRoot, operation with { State = "Verified" });
                try
                {
                    File.Move(temporary, StoragePath.Require(storeRoot, relative));
                }
                catch (IOException) when (File.Exists(target))
                {
                    return VerifyExisting();
                }
                WriteOperation(storeRoot, operation with { State = "Completed" });
                return new StoredFile(relative, hash);
            }
            finally
            {
                output.Dispose();
                // Interrupted copies remain journalled; recovery never deletes retained bytes.
            }

            StoredFile VerifyExisting()
            {
                if (Hash(StoragePath.Require(storeRoot, relative)) != hash)
                    throw new IOException("Файл в хранилище повреждён: SHA-256 не совпадает. " + relative);
                return new StoredFile(relative, hash);
            }
        }

    }

    public string HashImportSource(string sourcePath)
    {
        using var input = StorageHandles.OpenImportSource(Path.GetFullPath(sourcePath));
        return Convert.ToHexString(SHA256.HashData(input));
    }

    public string HashImportSource(string sourcePath, long maxBytes, CancellationToken cancellationToken)
    {
        using var input = StorageHandles.OpenImportSource(Path.GetFullPath(sourcePath));
        if (input.Length < 1 || input.Length > maxBytes) throw new InvalidDataException("Размер исходника изменился.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long remaining = input.Length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (count == 0) throw new EndOfStreamException();
            hash.AppendData(buffer, 0, count);
            remaining -= count;
        }
        if (input.Length != input.Position) throw new InvalidDataException("Размер исходника изменился.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public FileVersion Register(string root, string context, Guid documentId, StoredFile file, string originalName, bool bind = true)
    {
        using var mutation = StorageMutation.Enter(root);
        string path = Resolve(root, file.RelativePath) ?? throw new IOException("Небезопасный путь версии");
        if (Hash(path) != file.Hash) throw new IOException("SHA-256 версии не совпадает");
        using var directory = HoldDirectory(root, false);
        using var index = new FileVersionIndex(root);
        return index.Register(context, documentId, file, new FileInfo(path).Length, originalName, bind);
    }

    public void Replicate(string root, string context, Guid documentId, StoredFile file, FileVersion version)
    {
        using var mutation = StorageMutation.Enter(root);
        string path = StoragePath.Require(root, file.RelativePath);
        if (Hash(path) != version.Sha256 || file.Hash != version.Sha256 || new FileInfo(path).Length != version.Length)
            throw new IOException("Содержимое копии не совпадает с метаданными версии.");
        using var index = new FileVersionIndex(root);
        index.Replicate(context, documentId, file.RelativePath, version);
    }

    public FileInventory Inventory(string root)
        => Inventory(root, readOnly: false);

    internal FileInventory Inventory(string root, bool readOnly, bool committedSharedLinks = true)
    {
        string path = StoragePath.Require(root, FileVersionIndex.Name);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return new(Guid.Empty, [], [], [], []); }
        catch (DirectoryNotFoundException) { return new(Guid.Empty, [], [], [], []); }
        using var directory = HoldDirectory(root, false);
        using var index = new FileVersionIndex(root, readOnly);
        var inventory = index.Read();
        return committedSharedLinks ? SharedFileBindings.Read(StoragePath.Require(root, SqliteLibrary.FileName), inventory) : inventory;
    }

    public void BindVersion(string root, string context, Guid documentId, Guid? versionId)
    {
        using var mutation = StorageMutation.Enter(root);
        using var directory = HoldDirectory(root, false);
        using var index = new FileVersionIndex(root);
        index.Bind(context, documentId, versionId);
    }

    public Guid? SavedMaterialVersion(string root, string context, Guid documentId)
    {
        var scope = context.StartsWith("card:", StringComparison.Ordinal) ? MaterialFolderScope.Library : MaterialFolderScope.Object;
        try
        {
            var receipt = MaterialFolderReceipts.Read(new(root, Guid.Empty, scope));
            return receipt?.Materials.FirstOrDefault(material => material.Material.Context == context)?.Files
                .FirstOrDefault(file => file.Document.Id == documentId)?.Version?.VersionId;
        }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { return null; }
    }

    public void WriteOperation(string root, StorageOperation operation)
    {
        using var mutation = StorageMutation.Enter(root, create: true);
        FileOperationJournal.Write(root, operation);
        checkpoint?.Invoke(operation.Kind + ":" + operation.State);
    }

    public IReadOnlyList<StorageOperation> ReadOperations(string root) => FileOperationJournal.Read(root);

    public IReadOnlyList<PhysicalFile> InspectManagedFiles(string root) => InspectManagedFiles(root, CancellationToken.None);

    public IReadOnlyList<PhysicalFile> InspectManagedFiles(string root, CancellationToken cancellationToken)
    {
        var found = new List<PhysicalFile>();
        void Visit(string relative)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string folder = StoragePath.Require(root, relative);
                File.GetAttributes(folder);
                using var held = HoldDirectory(folder, false);
                foreach (var path in Directory.EnumerateFiles(folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string rel = Path.GetRelativePath(root, path);
                    long length = 0;
                    try
                    {
                        string safe = StoragePath.Require(root, rel);
                        using var input = StorageHandles.OpenRead(safe);
                        length = input.Length;
                        string hash = HashStream(input, cancellationToken);
                        found.Add(new(rel, length, hash, null));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        found.Add(new(rel, length, null, ex.Message));
                    }
                }
                foreach (var path in Directory.EnumerateDirectories(folder)) Visit(Path.GetRelativePath(root, path));
            }
            catch (FileNotFoundException) when (!relative.Contains(Path.DirectorySeparatorChar)) { }
            catch (DirectoryNotFoundException) when (!relative.Contains(Path.DirectorySeparatorChar)) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                found.Add(new(relative, 0, null, ex.Message) { DirectoryIssue = true });
            }
        }
        foreach (string area in new[] { "files", "templates", "generated" }) Visit(area);
        return found;
    }

    public void RecoverCopies(string root)
    {
        if (!Directory.Exists(root)) return;
        using var mutation = StorageMutation.Enter(root);
        foreach (var operation in ReadOperations(root).Where(o => o.Kind == "copy" && o.State is "Prepared" or "Verified"))
        {
            try
            {
                var copy = SnapshotJson.Read<CopyOperation>(operation.Payload);
                if (string.IsNullOrWhiteSpace(copy.Temporary) || string.IsNullOrWhiteSpace(copy.Target) || copy.Hash is not { Length: 64 })
                    throw new InvalidDataException("Журнал копирования не содержит пути или SHA-256.");
                string temporary = StoragePath.Require(root, copy.Temporary), target = StoragePath.Require(root, copy.Target);
                using var directory = HoldDirectory(Path.GetDirectoryName(target)!, false);
                using var temporaryDirectory = HoldDirectory(Path.GetDirectoryName(temporary)!, false);
                if (File.Exists(target))
                {
                    if (Hash(target) != copy.Hash) throw new IOException("SHA-256 опубликованной копии не совпадает.");
                }
                else if (File.Exists(temporary) && Hash(temporary) == copy.Hash) File.Move(temporary, target);
                else { WriteOperation(root, operation with { State = "Incomplete" }); continue; }
                WriteOperation(root, operation with { State = "Completed" });
            }
            catch (Exception error) when (StorageRecovery.IsRecoveryError(error))
            {
                StorageRecovery.TryRecordDiagnostic(this, root, operation with
                {
                    State = "NeedsReview",
                    Diagnostic = $"Копия и журнал сохранены для проверки ({root}). {error.Message}",
                });
            }
        }
    }

    public string? Resolve(string storeRoot, string? relativePath)
    {
        string? path = StoragePath.Resolve(storeRoot, relativePath);
        return path is not null && StorageHandles.IsLinkedFile(path) ? null : path;
    }

    public string Hash(string fullPath) => Hash(fullPath, CancellationToken.None);

    public string Hash(string fullPath, CancellationToken cancellationToken)
    {
        using var stream = StorageHandles.OpenRead(Path.GetFullPath(fullPath));
        return HashStream(stream, cancellationToken);
    }

    private static string HashStream(Stream stream, CancellationToken cancellationToken) => Convert.ToHexString(
        cancellationToken.CanBeCanceled ? SHA256.HashDataAsync(stream, cancellationToken).AsTask().GetAwaiter().GetResult()
            : SHA256.HashData(stream));

    public IDisposable HoldDirectory(string path, bool create) => StorageHandles.HoldDirectory(path, create);

    public void CopyVerified(string sourcePath, string targetPath, string expectedHash)
        => CopyVerified(sourcePath, targetPath, expectedHash, CancellationToken.None);

    public void CopyVerified(string sourcePath, string targetPath, string expectedHash, CancellationToken cancellationToken)
    {
        using var input = StorageHandles.OpenRead(sourcePath);
        using var directory = HoldDirectory(Path.GetDirectoryName(targetPath)!, create: false);
        using (var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            for (int count; (count = input.Read(buffer)) > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(Hash(targetPath, cancellationToken), expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 копии приложения не совпадает: " + Path.GetFileName(targetPath));
    }

    public void CheckExportDestination(string directory)
    {
        for (var folder = new DirectoryInfo(directory); folder is not null; folder = folder.Parent)
        {
            foreach (string name in new[] { Workspace.FileSystemObjectWorkspace.DatabaseFileName, SqliteLibrary.FileName, FileVersionIndex.Name })
            {
                try
                {
                    File.GetAttributes(Path.Combine(folder.FullName, name));
                    throw new InvalidOperationException("Выберите папку вне управляемого хранилища DocSet.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
    }
}
