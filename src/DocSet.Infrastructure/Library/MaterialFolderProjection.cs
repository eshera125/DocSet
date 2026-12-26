using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

internal sealed partial class MaterialFolderProjection : IMaterialFolders
{
    public void Initialize(MaterialFolderStore store)
    {
        using var lease = Enter(store);
        if (MaterialFolderIndex.Read(store) is not null) return;
        DemandFree(VisiblePath(store, MaterialFolderNames.Area, checkLength: false));
        NewIndex(store, all: true).Write(store);
    }

    private static MaterialFolderIndex NewIndex(MaterialFolderStore store, bool all) =>
        new() { OwnerId = store.OwnerId, Scope = store.Scope, TrackAll = all };

    public MaterialFolderReport Inspect(MaterialFolderStore store, CancellationToken cancellationToken) =>
        Report(store, (state, issues) => Describe(store, state, Current(store, state), issues, cancellationToken));

    public MaterialFolderReport Refresh(MaterialFolderStore store, bool repairMissing, CancellationToken cancellationToken) =>
        Report(store, (state, issues) => Refresh(store, state, issues, repairMissing, cancellationToken));

    public IReadOnlyList<string> Synchronize(MaterialFolderStore store) => Report(store, (state, issues) =>
        Refresh(store, state, issues, repair: false, CancellationToken.None, readReport: false)).Issues;

    private MaterialFolderReport Report(MaterialFolderStore store,
        Func<MaterialFolderIndex, List<string>, MaterialFolderReport> collect)
    {
        MaterialFolderIndex? state = null;
        var issues = new List<string>();
        try
        {
            using var lease = Enter(store);
            state = MaterialFolderIndex.Read(store);
            return state is null ? new(false, [], []) : collect(state, issues);
        }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error))
        {
            issues.Add(error.Message);
            return new(state?.Enabled ?? false, [], issues);
        }
    }

    private static IDisposable Enter(MaterialFolderStore store)
    {
        string path = Path.GetFullPath(store.Root);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Для читаемых папок требуется локальное хранилище.");
        return StorageMutation.Enter(path);
    }

    private (Guid? ReceiptId, MaterialFolderMaterialInput[] Materials, Guid? FileStoreId) Current(MaterialFolderStore store, MaterialFolderIndex state)
    {
        var receipt = MaterialFolderReceipts.Read(store);
        if (receipt?.Error is { } error) throw new IOException(error);
        var inventory = files.Inventory(store.Root, readOnly: true);
        Guid? fileStore = inventory.StoreId == Guid.Empty ? null : inventory.StoreId;
        Guid? expectedStore = state.FileStoreId ?? receipt?.FileStoreId;
        if (expectedStore is not null && expectedStore != fileStore)
            throw new IOException("Файловый индекс хранилища отсутствует или заменён.");

        var selected = (receipt?.Materials ?? []).Where(item => state.Includes(item.Material.Id)).ToDictionary(item => item.Material.Id);
        if (state.BaselineReceiptId == receipt?.Id)
            foreach (var item in state.Baseline) selected[item.Material.Id] = item;

        var versions = inventory.Versions.ToDictionary(version => version.Id);
        var records = inventory.Records.ToDictionary(record => record.Id);
        var locations = inventory.Locations.ToDictionary(location => location.VersionId);
        MaterialFolderInput Check(string context, MaterialFolderInput input)
        {
            if (input.Version is not { } source) return input;
            if (source.StoreId == fileStore && versions.TryGetValue(source.VersionId, out var version) &&
                version.Sha256 == source.Sha256 && version.Length == source.Length && version.OriginalName == source.OriginalName &&
                records.GetValueOrDefault(version.FileRecordId) is { } record && record.Context == context && record.DocumentId == input.Document.Id &&
                locations.GetValueOrDefault(source.VersionId) is { } location && SamePath(location.RelativePath, source.SourcePath))
                return input;
            return input with { Version = null, Error = "Сохранённая версия не найдена в её контексте." };
        }

        var materials = selected.Values.OrderBy(item => item.Material.Id).Select(item =>
            item with { Files = item.Files.Select(file => Check(item.Material.Context, file)).ToArray() }).ToArray();
        return (receipt?.Id, materials, fileStore);
    }

    private MaterialFolderReport Refresh(MaterialFolderStore store, MaterialFolderIndex state, List<string> issues,
        bool repair, CancellationToken token, bool readReport = true, Guid? onlyMaterial = null)
    {
        var current = Current(store, state);
        if (!state.Enabled) return readReport ? Describe(store, state, current, issues, token) : new(false, [], []);
        var wanted = current.Materials.ToDictionary(item => item.Material.Id);
        if (onlyMaterial is { } selected && !wanted.ContainsKey(selected)) return new(true, [], issues);
        string selectedKey = onlyMaterial?.ToString("N") + '/';
        if (state.FileStoreId is null && current.FileStoreId is { } id)
        {
            state.FileStoreId = id;
            state.Write(store);
        }
        if (wanted.Count > 0 || state.PendingDirectory is not null)
        {
            if (onlyMaterial is null || state.PendingDirectory?.Path == MaterialFolderNames.Area ||
                state.Folders.TryGetValue(onlyMaterial.Value, out var folder) && state.PendingDirectory?.Path == FolderRelative(folder.Name))
                CompleteDirectory(store, state);
            EnsureDirectory(store, state, MaterialFolderNames.Area, repair);
        }

        if (state.PendingFiles.Count != 0)
        {
            var desired = current.Materials.SelectMany(material => material.Files.Select(file =>
                (Key: MaterialFolderIndex.Key(material.Material.Id, file.Document.Id), file.Version))).ToDictionary(item => item.Key, item => item.Version);
            foreach (var pending in state.PendingFiles.Values.ToArray())
            {
                if (onlyMaterial is not null && !pending.Key.StartsWith(selectedKey, StringComparison.Ordinal)) continue;
                bool stillWanted = pending.Next is { } next ? desired.GetValueOrDefault(pending.Key)?.VersionId == next.VersionId : !desired.ContainsKey(pending.Key);
                TryChange(issues, pending.Next?.Path ?? pending.Previous?.Path ?? "Материалы", () => CompleteFile(store, state, pending.Key, stillWanted, token));
            }
        }

        var wantedFiles = new HashSet<string>();
        foreach (var material in current.Materials)
        {
            if (onlyMaterial is { } materialId && material.Material.Id != materialId) continue;
            foreach (var item in material.Files) wantedFiles.Add(MaterialFolderIndex.Key(material.Material.Id, item.Document.Id));
            TryChange(issues, material.Material.Name, () => ReconcileMaterial(store, state, material, issues, repair, token));
        }
        if (onlyMaterial is not null)
            return readReport ? Describe(store, state, current, issues, token) : new(true, [], issues);
        foreach (var (key, slot) in state.Files.Where(entry => entry.Value.Copy is not null && !wantedFiles.Contains(entry.Key)).ToArray())
            TryChange(issues, slot.Copy!.Path, () => Publish(store, state, key, null, null, token));

        var wantedDirectories = wanted.Keys.Where(state.Folders.ContainsKey).Select(id => FolderRelative(state.Folders[id].Name)).ToHashSet();
        foreach (var directory in state.Directories.Where(path => path != MaterialFolderNames.Area && !wantedDirectories.Contains(path)).ToArray())
            TryChange(issues, directory, () => RemoveDirectoryIfEmpty(store, state, directory));
        return readReport ? Describe(store, state, current, issues, token) : new(true, [], issues);
    }

    private void ReconcileMaterial(MaterialFolderStore store, MaterialFolderIndex state, MaterialFolderMaterialInput input,
        List<string> issues, bool repair, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var material = input.Material;
        if (!state.Folders.TryGetValue(material.Id, out var folder))
        {
            var name = ChooseFolder(store, state, material.Id, MaterialFolderNames.SuggestFolder(material));
            state.Folders.Add(material.Id, folder = new(name, null));
            state.Write(store);
        }
        string folderPath = FolderRelative(folder.Name);
        EnsureDirectory(store, state, folderPath, repair);
        if (state.DirectoryOwners.TryAdd(folderPath, material.Id)) state.Write(store);
        foreach (var file in input.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Version is not { } version)
            {
                issues.Add($"{folderPath} · {MaterialFolderNames.SuggestDocument(file.Document)}. {file.Error}");
                continue;
            }
            TryChange(issues, folderPath, () => ReconcileFile(store, state, material.Id, folderPath, file.Document.Id, version, repair, token));
        }
    }

    private void ReconcileFile(MaterialFolderStore store, MaterialFolderIndex state, Guid materialId, string folder, Guid documentId,
        MaterialFolderVersion version, bool repair, CancellationToken token)
    {
        string key = MaterialFolderIndex.Key(materialId, documentId);
        var slot = state.Files.GetValueOrDefault(key);
        string extension = Path.GetExtension(version.OriginalName);
        var name = slot?.Name;
        bool movingFolder = slot?.Copy is { } previous && !SamePath(Path.GetDirectoryName(previous.Path)!, folder);
        if (name is null || !string.Equals(Path.GetExtension(name), extension, StringComparison.Ordinal) ||
            movingFolder && !MaterialFolderNames.Fits(Path.Combine(store.Root, folder, name)))
        {
            string proposed = slot?.CustomName ?? (name is null ? MaterialFolderNames.OriginalStem(version.OriginalName) : Path.GetFileNameWithoutExtension(name));
            name = ChooseFile(store, state, materialId, documentId, folder, proposed, extension);
            state.Files[key] = slot = new(name, slot?.CustomName, slot?.Copy, slot?.Renaming == true, slot?.LastVersionId);
            state.Write(store);
        }
        var target = Path.Combine(folder, name);
        _ = VisiblePath(store, target);
        var next = new MaterialFolderCopy(target, version.VersionId, version.Sha256, version.Length);
        if (slot!.Copy == next && (!repair || Attributes(VisiblePath(store, target)) is not null)) return;
        Publish(store, state, key, next, version, token, keepExternal: movingFolder || slot.Renaming);
    }

    private static void TryChange(List<string> issues, string name, Action change)
    {
        try { change(); }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { issues.Add($"{name} · {error.Message}"); }
    }

    private static string FolderRelative(string name) => Path.Combine(MaterialFolderNames.Area, name);

    private static string ChooseFolder(MaterialFolderStore store, MaterialFolderIndex state, Guid id, string proposed)
    {
        var previous = state.Folders.GetValueOrDefault(id)?.Name;
        var name = MaterialFolderNames.Folder(store.Root, proposed, id, candidate =>
            (previous is null || !SamePath(candidate, previous)) && state.DirectoryOwners.GetValueOrDefault(FolderRelative(candidate)) != id &&
            Occupied(store, FolderRelative(candidate),
                state.Folders.Where(pair => pair.Key != id).Select(pair => FolderRelative(pair.Value.Name))));
        return previous is not null && SamePath(previous, name) ? previous : name;
    }

    private static string ChooseFile(MaterialFolderStore store, MaterialFolderIndex state, Guid materialId, Guid documentId,
        string folder, string proposed, string extension)
    {
        string key = MaterialFolderIndex.Key(materialId, documentId);
        string? previous = state.Files.GetValueOrDefault(key)?.Copy?.Path;
        var reservations = state.Files.Where(entry => entry.Key != key && entry.Key.StartsWith(materialId.ToString("N") + '/', StringComparison.Ordinal))
            .Select(entry => Path.Combine(folder, entry.Value.Name));
        return MaterialFolderNames.Document(VisiblePath(store, folder), proposed, extension, documentId, candidate =>
        {
            string relative = Path.Combine(folder, candidate);
            return (previous is null || !SamePath(previous, relative)) && Occupied(store, relative, reservations);
        });
    }

    private static bool Occupied(MaterialFolderStore store, string relative, IEnumerable<string> reservations)
    {
        if (reservations.Any(reserved => SamePath(relative, reserved))) return true;
        string path = VisiblePath(store, relative);
        if (Attributes(path) is not null) return true;
        var parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent)) return false;
        using var lease = StorageHandles.HoldDirectory(parent, false);
        return Directory.EnumerateFileSystemEntries(parent).Any(entry => SamePath(entry, path));
    }

    private static void RemoveDirectoryIfEmpty(MaterialFolderStore store, MaterialFolderIndex state, string directory)
    {
        if (state.Files.Values.Any(slot => slot.Copy is { } copy && SamePath(Path.GetDirectoryName(copy.Path)!, directory))) return;
        string path = VisiblePath(store, directory);
        using var parent = StorageHandles.HoldDirectory(Path.GetDirectoryName(path)!, false);
        if (Attributes(path) is not null)
        {
            if (Directory.EnumerateFileSystemEntries(path).Any()) return;
            Directory.Delete(path, recursive: false);
        }
        state.Directories.Remove(directory);
        state.DirectoryOwners.Remove(directory);
        state.Write(store);
    }
}
