using System.Security.Cryptography;
using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

public sealed partial class FileSystemDocumentFiles
{
    public bool IsCleanupSupported(string root)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string full = Path.GetFullPath(root);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(StoragePath.Require(root, Workspace.FileSystemObjectWorkspace.DatabaseFileName))
            || File.Exists(StoragePath.Require(root, SqliteLibrary.FileName))) return false;
        return new DriveInfo(Path.GetPathRoot(full)!).DriveType is DriveType.Fixed or DriveType.Removable;
    }

    public IDisposable HoldMutations(string root) => StorageMutation.Enter(root);

    public void DeleteConfirmedCopy(string root, PhysicalFile verifiedCopy)
    {
        if (!IsCleanupSupported(root) || verifiedCopy.Hash is not { } hash || verifiedCopy.Error is not null ||
            !FileDependencies.IsCopyPath(verifiedCopy.RelativePath, hash))
            throw new InvalidOperationException("Путь копии вне разрешённой области очистки.");
        using var mutation = StorageMutation.Enter(root);
        if (((IWorkingDraftStore)this).Read(root).Any(entry => entry.Draft is null ||
            entry.Draft.Files.Any(file => file.Scope == DraftStoreScope.Object && SamePath(file.Path, verifiedCopy.RelativePath))))
            throw new InvalidOperationException("Копия нужна черновику или его зависимости не удалось проверить.");
        bool known = ReadOperations(root).Where(o => o.Id == verifiedCopy.CopyOperationId && o.Kind == "copy" && o.State == "Completed")
            .Select(o => SnapshotJson.Read<CopyOperation>(o.Payload))
            .Any(o => SamePath(o.Target, verifiedCopy.RelativePath) && o.Hash == hash);
        if (!known) throw new InvalidOperationException("В журнале нет подтверждения происхождения копии.");

        Guid id = Guid.NewGuid();
        var cleanup = new PendingCleanup(verifiedCopy.RelativePath, QuarantinePath(id), hash, verifiedCopy.Length);
        string original = StoragePath.Require(root, cleanup.Original);
        string quarantine = StoragePath.Require(root, cleanup.Quarantine);
        using var originalFolder = HoldDirectory(Path.GetDirectoryName(original)!, false);
        using var quarantineFolder = HoldDirectory(Path.GetDirectoryName(quarantine)!, true);
        VerifyBytes(original, cleanup);
        var operation = new StorageOperation(id, "cleanup", "Prepared", SnapshotJson.Write(cleanup), DateTimeOffset.UtcNow);
        WriteOperation(root, operation);
        File.Move(original, quarantine, overwrite: false);
        WriteOperation(root, operation with { State = "Quarantined" });
        if (Exists(original)) throw new IOException("Исходный путь занят. Карантинная копия сохранена.");
        StorageHandles.DeleteVerifiedCopy(quarantine, cleanup.Length, cleanup.Hash,
            () => WriteOperation(root, operation with { State = "Deleting" }));
        if (Exists(quarantine)) throw new IOException("Не удалось подтвердить освобождение файла из карантина.");
        WriteOperation(root, operation with { State = "Completed" });
    }

    public void RecoverCleanup(string root)
    {
        if (!IsCleanupSupported(root)) return;
        using var mutation = StorageMutation.Enter(root);
        foreach (var operation in ReadOperations(root).Where(o => o.Kind == "cleanup" && o.State != "Completed"))
        {
            var cleanup = SnapshotJson.Read<PendingCleanup>(operation.Payload);
            try
            {
                if (operation.State is not ("Prepared" or "Quarantined" or "Deleting")
                    || !FileDependencies.IsCopyPath(cleanup.Original, cleanup.Hash)
                    || !SamePath(QuarantinePath(operation.Id), cleanup.Quarantine))
                    throw new InvalidOperationException("Недопустимая запись журнала очистки.");
                string original = StoragePath.Require(root, cleanup.Original);
                string quarantine = StoragePath.Require(root, cleanup.Quarantine);
                using var originalFolder = HoldDirectory(Path.GetDirectoryName(original)!, false);
                using var quarantineFolder = HoldDirectory(Path.GetDirectoryName(quarantine)!, false);
                bool originalExists = Exists(original);
                bool quarantined = Exists(quarantine);
                if (quarantined)
                {
                    VerifyBytes(quarantine, cleanup);
                    if (originalExists) throw new IOException("Исходный путь занят. Обе копии сохранены.");
                    File.Move(quarantine, original, overwrite: false);
                }
                else if (originalExists)
                {
                    VerifyBytes(original, cleanup);
                }
                else if (operation.State != "Deleting")
                {
                    throw new IOException("Копия отсутствует по исходному и карантинному путям.");
                }
                WriteOperation(root, operation with { State = "Completed", Payload = SnapshotJson.Write(cleanup with { Conflict = null }) });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                string message = $"Восстановление очистки · {cleanup.Original} — {error.Message}";
                if (cleanup.Conflict != message)
                    WriteOperation(root, operation with { Payload = SnapshotJson.Write(cleanup with { Conflict = message }) });
            }
        }
    }

    private static string QuarantinePath(Guid id) => Path.Combine(".operations", "quarantine", id.ToString("N") + ".copy");

    private static bool SamePath(string first, string second) =>
        string.Equals(first.Replace('\\', '/'), second.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void VerifyBytes(string path, PendingCleanup cleanup)
    {
        using var stream = StorageHandles.OpenRead(path);
        if (stream.Length != cleanup.Length || Convert.ToHexString(SHA256.HashData(stream)) != cleanup.Hash)
            throw new IOException("SHA-256 или длина изменились. Файл сохранён.");
    }
}
