using System.Security.Cryptography;
using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

internal sealed partial class MaterialFolderProjection(FileSystemDocumentFiles files, Action<string>? checkpoint)
{
    private static string StagePath(MaterialFolderStore store, string kind, Guid id) =>
        StoragePath.Require(store.Root, Path.Combine(MaterialFolderIndex.Area, kind + "-" + id.ToString("N")));

    private static string VisiblePath(MaterialFolderStore store, string relative, bool checkLength = true)
    {
        if (!MaterialFolderIndex.IsVisiblePath(relative, 1, 3))
            throw new InvalidOperationException("Путь находится вне папки материалов.");
        var path = StoragePath.Require(store.Root, relative);
        if (checkLength && !MaterialFolderNames.Fits(path))
            throw new IOException("Путь читаемой копии слишком длинный. Выберите более короткий путь рабочей папки.");
        return path;
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void DemandFree(string path)
    {
        if (Attributes(path) is not null) throw new IOException("Путь занят. Существующий файл или каталог сохранён: " + path);
    }

    private void EnsureDirectory(MaterialFolderStore store, MaterialFolderIndex state, string relative, bool repair)
    {
        var path = VisiblePath(store, relative);
        bool known = state.Directories.Contains(relative);
        if (Attributes(path) is { } attributes)
        {
            if (known && attributes.HasFlag(FileAttributes.Directory)) return;
            throw new IOException("Папка читаемых копий занята сторонним содержимым: " + relative);
        }
        if (known && !repair) throw new DirectoryNotFoundException("Читаемая папка отсутствует: " + relative);
        if (state.PendingDirectory is not null) throw new IOException("Сначала завершите предыдущую операцию с папкой.");
        state.PendingDirectory = new(Guid.NewGuid(), relative, null);
        state.Write(store);
        CompleteDirectory(store, state);
    }

    private void CompleteDirectory(MaterialFolderStore store, MaterialFolderIndex state)
    {
        if (state.PendingDirectory is not { } pending) return;
        var target = VisiblePath(store, pending.Path);
        var stage = StagePath(store, "directory", pending.Id);
        using var stageParent = StorageHandles.HoldDirectory(Path.GetDirectoryName(stage)!, false);
        using var targetParent = StorageHandles.HoldDirectory(Path.GetDirectoryName(target)!, false);

        if (Attributes(stage) is null && pending.StageIdentity is null)
        {
            DemandFree(target);
            Directory.CreateDirectory(stage);
        }
        if (Attributes(stage) is not null)
        {
            DemandFree(target);
            var identity = DirectoryIdentity(stage);
            if (pending.StageIdentity is not null && identity != pending.StageIdentity || Directory.EnumerateFileSystemEntries(stage).Any())
                throw new IOException("Временная папка была изменена. Содержимое сохранено: " + stage);
            state.PendingDirectory = pending = pending with { StageIdentity = identity };
            state.Write(store);
            Directory.Move(stage, target);
        }
        if (pending.StageIdentity is null || DirectoryIdentity(target) != pending.StageIdentity)
            throw new IOException("Происхождение папки не подтверждено: " + pending.Path);
        state.Directories.Add(pending.Path);
        state.PendingDirectory = null;
        state.Write(store);
    }

    private static string DirectoryIdentity(string path) => OperatingSystem.IsWindows() ? StorageHandles.DirectoryIdentity(path) :
        Directory.Exists(path) && !StoragePath.HasLink(path) ? "empty-directory" : throw new DirectoryNotFoundException(path);

    private static string FileIdentity(string path) => OperatingSystem.IsWindows() ? StorageHandles.FileIdentity(path) :
        File.Exists(path) && !StoragePath.HasLink(path) ? "physical-file" : throw new FileNotFoundException("Файл не найден", path);

    private static void CheckBytes(string path, long length, string hash, CancellationToken cancellationToken = default)
    {
        if (!BytesMatch(path, length, hash, cancellationToken))
            throw new IOException("Содержимое изменено, SHA-256 или размер не совпадает: " + path);
    }

    private static bool BytesMatch(string path, long length, string hash, CancellationToken cancellationToken = default)
    {
        using var input = StorageHandles.OpenRead(path);
        return input.Length == length && Convert.ToHexString(SHA256.HashDataAsync(input, cancellationToken).AsTask().GetAwaiter().GetResult()) == hash;
    }

    private static string SourcePath(MaterialFolderStore store, MaterialFolderVersion source)
    {
        var path = source.SourcePath.Split(['/', '\\']);
        if (path is not ["files", _, _]) throw new InvalidOperationException("Версия документа находится вне канонического каталога файлов.");
        return StoragePath.Require(store.Root, source.SourcePath);
    }

    private static void MoveCopy(string source, string target, MaterialFolderCopy copy, string? identity = null)
    {
        if (OperatingSystem.IsWindows()) StorageHandles.MoveVerifiedCopy(source, target, copy.Length, copy.Sha256, identity);
        else
        {
            CheckBytes(source, copy.Length, copy.Sha256);
            File.Move(source, target, overwrite: false);
        }
    }

    private static void RemoveCopy(string path, MaterialFolderCopy copy)
    {
        if (OperatingSystem.IsWindows()) StorageHandles.DeleteVerifiedCopy(path, copy.Length, copy.Sha256, () => { });
        else
        {
            CheckBytes(path, copy.Length, copy.Sha256);
            File.Delete(path);
        }
    }

    private void Publish(MaterialFolderStore store, MaterialFolderIndex state, string key, MaterialFolderCopy? next,
        MaterialFolderVersion? source, CancellationToken token, bool keepExternal = false)
    {
        if (state.PendingFiles.ContainsKey(key)) throw new IOException("Сначала завершите предыдущую операцию с читаемой копией.");
        token.ThrowIfCancellationRequested();
        var previous = state.Files[key].Copy;
        if (previous is not null)
        {
            try
            {
                var path = VisiblePath(store, previous.Path);
                if (Attributes(path) is null) previous = null;
                else CheckBytes(path, previous.Length, previous.Sha256, token);
            }
            catch (Exception error) when (next is not null && keepExternal && !SamePath(previous!.Path, next.Path) && MaterialFolderReceipts.IsOperationalError(error))
            { previous = null; }
        }
        if (next is not null && (previous is null || !SamePath(previous.Path, next.Path))) DemandFree(VisiblePath(store, next.Path));
        if (source is not null && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(store.Root))!).AvailableFreeSpace < source.Length)
            throw new IOException("Недостаточно свободного места для читаемой копии.");
        state.PendingFiles[key] = new(Guid.NewGuid(), key, previous, next, source, null);
        state.Write(store);
        checkpoint?.Invoke("material-folder:Prepared");
        CompleteFile(store, state, key, stillWanted: true, token);
    }

    private void CompleteFile(MaterialFolderStore store, MaterialFolderIndex state, string key, bool stillWanted, CancellationToken token)
    {
        if (!state.PendingFiles.TryGetValue(key, out var operation)) return;
        var stage = StagePath(store, "staged", operation.Id);
        var backup = StagePath(store, "previous", operation.Id);
        var previous = operation.Previous;
        var next = operation.Next;
        string? before = previous is null ? null : VisiblePath(store, previous.Path);
        string? target = next is null ? null : VisiblePath(store, next.Path);
        bool published = target is not null && operation.StageIdentity is not null && Attributes(stage) is null &&
            Attributes(target) is not null && FileIdentity(target) == operation.StageIdentity;
        bool indexed = operation.Indexed;

        if (!stillWanted && !published && !indexed)
        {
            if (before is not null && previous is not null && Attributes(backup) is not null)
                MoveCopy(backup, before, previous);
            if (next is not null && operation.StageIdentity is not null && Attributes(stage) is not null && FileIdentity(stage) == operation.StageIdentity)
                RemoveCopy(stage, next);
            state.PendingFiles.Remove(key);
            state.Write(store);
            return;
        }

        if (next is not null && operation.Source is { } source && !published && !indexed)
        {
            token.ThrowIfCancellationRequested();
            if (operation.StageIdentity is null)
            {
                if (Attributes(stage) is not null)
                {
                    // A process can stop while writing the stage. Keep that file and start a new attempt.
                    state.PendingFiles.Remove(key);
                    state.Write(store);
                    throw new IOException("Прерванное копирование сохранено в служебной папке. Повторите обновление.");
                }
                try { files.CopyVerified(SourcePath(store, source), stage, source.Sha256, token); }
                catch
                {
                    state.PendingFiles.Remove(key);
                    state.Write(store);
                    throw;
                }
                state.PendingFiles[key] = operation = operation with { StageIdentity = FileIdentity(stage) };
                state.Write(store);
                checkpoint?.Invoke("material-folder:Verified");
            }
            CheckBytes(stage, next.Length, next.Sha256, token);
        }

        if (!published && !indexed)
        {
            if (previous is not null && before is not null && Attributes(backup) is null && Attributes(before) is not null)
            {
                MoveCopy(before, backup, previous);
                checkpoint?.Invoke("material-folder:Quarantined");
            }
            if (next is not null && target is not null)
            {
                MoveCopy(stage, target, next, operation.StageIdentity);
                checkpoint?.Invoke("material-folder:Published");
            }
        }

        if (next is not null && target is not null) CheckBytes(target, next.Length, next.Sha256, token);
        var slot = state.Files[operation.Key];
        state.Files[operation.Key] = slot with { Copy = next, Renaming = false, LastVersionId = next?.VersionId ?? slot.LastVersionId };
        state.PendingFiles[key] = operation with { Indexed = true };
        state.Write(store);
        checkpoint?.Invoke("material-folder:Indexed");
        if (previous is not null && Attributes(backup) is not null) RemoveCopy(backup, previous);
        state.PendingFiles.Remove(key);
        state.Write(store);
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(MaterialFolderNames.Key(first), MaterialFolderNames.Key(second), StringComparison.OrdinalIgnoreCase);
}
