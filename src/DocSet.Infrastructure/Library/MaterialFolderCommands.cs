using DocSet.Application.Objects;

namespace DocSet.Infrastructure.Library;

internal sealed partial class MaterialFolderProjection
{
    public MaterialFolderActivation PreviewActivation(MaterialFolderStore store, Guid materialId, IReadOnlyList<MaterialFolderMaterial> saved)
    {
        using var lease = Enter(store);
        var index = MaterialFolderIndex.Read(store);
        return BuildActivation(store, index, materialId, saved, out _);
    }

    public MaterialFolderReport Activate(MaterialFolderStore store, MaterialFolderActivation plan, IReadOnlyList<MaterialFolderMaterial> saved)
    {
        using var lease = Enter(store);
        var state = MaterialFolderIndex.Read(store);
        var check = BuildActivation(store, state, plan.MaterialId, saved, out var captured);
        if (check.Fingerprint != plan.Fingerprint) throw new InvalidOperationException("Данные изменились после предпросмотра. Проверьте план повторно.");
        if (check.Plan.Issues.Count != 0) return check.Plan;

        state ??= NewIndex(store, all: false);
        var receiptId = MaterialFolderReceipts.Read(store)?.Id;
        if (state.BaselineReceiptId != receiptId) state.Baseline.Clear();
        state.BaselineReceiptId = receiptId;
        state.Selection.Add(plan.MaterialId);
        state.Baseline.RemoveAll(item => item.Material.Id == plan.MaterialId);
        state.Baseline.Add(captured);
        state.Enabled = true;
        state.Write(store);
        return Refresh(store, state, [], repair: false, CancellationToken.None, onlyMaterial: plan.MaterialId);
    }

    private MaterialFolderActivation BuildActivation(MaterialFolderStore store, MaterialFolderIndex? state, Guid materialId,
        IReadOnlyList<MaterialFolderMaterial> saved, out MaterialFolderMaterialInput selected)
    {
        var input = saved.SingleOrDefault(material => material.Id == materialId) ??
            throw new InvalidOperationException("Материал отсутствует в сохранённой базе.");
        var issues = new List<string>();
        if (state is null) DemandFree(VisiblePath(store, MaterialFolderNames.Area));
        var working = state ?? NewIndex(store, all: false);
        var receipt = MaterialFolderReceipts.Capture(files, store, [input], expectedStoreId: working.FileStoreId, migration: true);
        if (receipt.Error is { } error) throw new IOException(error);
        selected = receipt.Materials.Single();
        string folderName = working.Folders.GetValueOrDefault(materialId)?.Name ??
            ChooseFolder(store, working, materialId, MaterialFolderNames.SuggestFolder(input));
        string folder = FolderRelative(folderName);
        var rows = new List<MaterialFolderRow> { new(materialId, null, folder, folderName, null, 0, "Папка материала") };
        var reservations = new List<string>();
        long bytes = 0;
        foreach (var file in selected.Files)
        {
            var id = file.Document.Id;
            if (file.Version is not { } source)
            {
                issues.Add($"{MaterialFolderNames.SuggestDocument(file.Document)} · {file.Error}");
                continue;
            }
            try { CheckBytes(SourcePath(store, source), source.Length, source.Sha256); }
            catch (Exception sourceError) when (MaterialFolderReceipts.IsOperationalError(sourceError))
            {
                System.Diagnostics.Trace.TraceWarning("Источник читаемой копии: {0}", sourceError.Message);
                issues.Add($"{source.OriginalName} · Не удалось проверить сохранённый файл. Проверьте вложение в карточке материала.");
            }
            string name = working.Files.GetValueOrDefault(MaterialFolderIndex.Key(materialId, id))?.Name ??
                MaterialFolderNames.Document(VisiblePath(store, folder), MaterialFolderNames.OriginalStem(source.OriginalName),
                    Path.GetExtension(source.OriginalName), id, candidate => Occupied(store, Path.Combine(folder, candidate), reservations));
            string relative = Path.Combine(folder, name);
            reservations.Add(relative);
            if (working.Files.GetValueOrDefault(MaterialFolderIndex.Key(materialId, id))?.Copy is not { } copy ||
                copy.VersionId != source.VersionId || !SamePath(copy.Path, relative) || Attributes(VisiblePath(store, relative)) is null)
                bytes += source.Length;
            rows.Add(new(materialId, id, relative, MaterialFolderNames.SuggestDocument(file.Document), null, source.Length, "План", source.VersionId));
        }

        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(store.Root))!);
        if (drive.AvailableFreeSpace < bytes) issues.Add("Недостаточно места для проверенных копий.");
        string fingerprint = MaterialFolderReceipts.Fingerprint(new { store.OwnerId, store.Scope, Input = selected, Rows = rows, Issues = issues });
        return new(materialId, fingerprint, new(working.Enabled, rows, issues), bytes);
    }

    public string PreviewName(MaterialFolderStore store, Guid materialId, Guid? documentId, string? name)
    {
        using var lease = Enter(store);
        var state = MaterialFolderIndex.Read(store) ?? throw new InvalidOperationException("Читаемые папки ещё не подключены.");
        var item = Current(store, state).Materials.SingleOrDefault(item => item.Material.Id == materialId) ??
            throw new InvalidOperationException("Материал отсутствует в сохранённом составе.");
        return Name(store, state, item, documentId, name);
    }

    public MaterialFolderReport SetName(MaterialFolderStore store, Guid materialId, Guid? documentId, string? name,
        string? expectedPath, string? restoreComponent)
    {
        using var lease = Enter(store);
        var state = MaterialFolderIndex.Read(store) ?? throw new InvalidOperationException("Читаемые папки ещё не подключены.");
        if (!state.Enabled) throw new InvalidOperationException("Читаемые папки отключены.");
        if (state.PendingFiles.Keys.Any(key => key.StartsWith(materialId.ToString("N") + '/', StringComparison.Ordinal)) || state.PendingDirectory is not null)
            throw new IOException("Сначала завершите обновление читаемых копий.");
        var item = Current(store, state).Materials.SingleOrDefault(item => item.Material.Id == materialId) ??
            throw new InvalidOperationException("Материал отсутствует в сохранённом составе.");
        string relative = Name(store, state, item, documentId, name, restoreComponent);
        if (expectedPath is not null && !string.Equals(expectedPath, relative, StringComparison.Ordinal))
            throw new IOException("Путь изменился после предпросмотра. Проверьте новое имя повторно.");
        string component = Path.GetFileName(relative);
        if (documentId is { } id)
        {
            string key = MaterialFolderIndex.Key(materialId, id);
            var existing = state.Files.GetValueOrDefault(key);
            state.Files[key] = new(component, name, existing?.Copy, Renaming: true, existing?.LastVersionId);
        }
        else state.Folders[materialId] = new(component, name);
        state.Write(store);
        return Refresh(store, state, [], repair: false, CancellationToken.None);
    }

    private static string Name(MaterialFolderStore store, MaterialFolderIndex state, MaterialFolderMaterialInput material,
        Guid? documentId, string? name, string? restoreComponent = null)
    {
        MaterialFolderNames.CheckManual(name);
        MaterialFolderNames.CheckManual(restoreComponent);
        var id = material.Material.Id;
        if (documentId is null)
            return FolderRelative(ChooseFolder(store, state, id, restoreComponent ?? name ?? MaterialFolderNames.SuggestFolder(material.Material)));
        string folder = FolderRelative(state.Folders.GetValueOrDefault(id)?.Name ?? throw new InvalidOperationException("Сначала обновите папку материала."));
        var input = material.Files.SingleOrDefault(file => file.Document.Id == documentId);
        if (input?.Version is not { } source) throw new InvalidOperationException("Сохранённая версия документа недоступна.");
        return Path.Combine(folder, ChooseFile(store, state, id, documentId.Value, folder,
            restoreComponent is { } component ? Path.GetFileNameWithoutExtension(component) : name ?? MaterialFolderNames.OriginalStem(source.OriginalName),
            Path.GetExtension(source.OriginalName)));
    }

    public MaterialFolderReport SetEnabled(MaterialFolderStore store, bool enabled, bool removeCopies)
    {
        using var lease = Enter(store);
        var state = MaterialFolderIndex.Read(store) ?? throw new InvalidOperationException("Читаемые папки ещё не подключены.");
        var issues = new List<string>();
        state.Enabled = enabled;
        state.Write(store);
        if (enabled) return Refresh(store, state, issues, repair: true, CancellationToken.None);
        if (removeCopies)
        {
            foreach (var (key, operation) in state.PendingFiles.ToArray())
                TryChange(issues, operation.Next?.Path ?? operation.Previous?.Path ?? "Материалы",
                    () => CompleteFile(store, state, key, stillWanted: false, CancellationToken.None));
            CompleteDirectory(store, state);
            foreach (var (key, slot) in state.Files.Where(entry => entry.Value.Copy is not null).ToArray())
                TryChange(issues, slot.Copy!.Path, () => Publish(store, state, key, null, null, CancellationToken.None));
            foreach (var directory in state.Directories.Where(path => path != MaterialFolderNames.Area).ToArray())
                TryChange(issues, directory, () => RemoveDirectoryIfEmpty(store, state, directory));
        }
        return Describe(store, state, Current(store, state), issues, CancellationToken.None);
    }

    public MaterialFolderAccess Locate(MaterialFolderStore store, Guid materialId, Guid? documentId)
    {
        try
        {
            using var lease = Enter(store);
            var state = MaterialFolderIndex.Read(store);
            if (state is null || !state.Includes(materialId)) return new(MaterialFolderAccessState.NotConnected);
            if (!state.Enabled) return new(MaterialFolderAccessState.Disabled);
            var material = Current(store, state).Materials.SingleOrDefault(item => item.Material.Id == materialId);
            if (material is null || !state.Folders.TryGetValue(materialId, out var folder)) return new(MaterialFolderAccessState.Pending);

            string relative = FolderRelative(folder.Name);
            string path = VisiblePath(store, relative);
            var attributes = Attributes(path);
            if (attributes is null) return new(MaterialFolderAccessState.Missing);
            if (!attributes.Value.HasFlag(FileAttributes.Directory) || !state.Directories.Contains(relative))
                return new(MaterialFolderAccessState.Conflict);
            using var directory = StorageHandles.HoldDirectory(path, false);
            if (documentId is not { } id)
            {
                bool missingCopies = material.Files.Any(file => file.Version is not null &&
                    state.Files.GetValueOrDefault(MaterialFolderIndex.Key(materialId, file.Document.Id))?.Copy is { } copy &&
                    SamePath(Path.GetDirectoryName(copy.Path)!, relative) && Attributes(Path.Combine(path, Path.GetFileName(copy.Path))) is null);
                return new(MaterialFolderAccessState.Ready, path, missingCopies);
            }

            var file = material.Files.SingleOrDefault(item => item.Document.Id == id);
            if (file is null) return new(MaterialFolderAccessState.Excluded);
            if (file.Version is not { } source) return new(MaterialFolderAccessState.SourceUnavailable);

            string key = MaterialFolderIndex.Key(materialId, id);
            var slot = state.Files.GetValueOrDefault(key);
            if (slot is null) return new(MaterialFolderAccessState.Pending);
            string expected = Path.Combine(relative, slot.Name);
            bool pending = state.PendingFiles.ContainsKey(key);
            if (!pending && (slot.Copy is null || !SamePath(slot.Copy.Path, expected)) && Attributes(VisiblePath(store, expected)) is not null)
                return new(MaterialFolderAccessState.Conflict);
            if (slot.Copy is not { } copy) return new(MaterialFolderAccessState.Pending);
            string copyPath = VisiblePath(store, copy.Path);
            if (Attributes(copyPath) is not { } copyAttributes) return new(MaterialFolderAccessState.Missing);
            if (copyAttributes.HasFlag(FileAttributes.Directory) || !BytesMatch(copyPath, copy.Length, copy.Sha256))
                return new(MaterialFolderAccessState.Conflict);
            if (pending || copy.VersionId != source.VersionId || !SamePath(copy.Path, expected)) return new(MaterialFolderAccessState.Pending);
            return new(MaterialFolderAccessState.Ready, copyPath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return new(MaterialFolderAccessState.Missing); }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error))
        {
            System.Diagnostics.Trace.TraceWarning("Читаемая копия материала: {0}", error.Message);
            return new(MaterialFolderAccessState.Unavailable);
        }
    }

    public IReadOnlyList<string> Repair(MaterialFolderStore store, Guid materialId, CancellationToken cancellationToken) =>
        Report(store, (state, issues) => Refresh(store, state, issues, repair: true, cancellationToken,
            readReport: false, onlyMaterial: materialId)).Issues;

    private MaterialFolderReport Describe(MaterialFolderStore store, MaterialFolderIndex state,
        (Guid? ReceiptId, MaterialFolderMaterialInput[] Materials, Guid? FileStoreId) current, List<string> issues, CancellationToken token)
    {
        var result = new List<MaterialFolderRow>();
        var visibleFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in current.Materials)
        {
            token.ThrowIfCancellationRequested();
            Guid id = item.Material.Id;
            var folder = state.Folders.GetValueOrDefault(id);
            string path = folder is null ? "" : FolderRelative(folder.Name);
            string folderStatus = path.Length == 0 ? "Ожидает публикации" : DirectoryStatus(store, state, path);
            result.Add(new(id, null, path, MaterialFolderNames.SuggestFolder(item.Material), folder?.CustomName, 0, folderStatus));
            foreach (var file in item.Files)
            {
                token.ThrowIfCancellationRequested();
                var slot = state.Files.GetValueOrDefault(MaterialFolderIndex.Key(id, file.Document.Id));
                var copy = slot?.Copy;
                if (copy is not null) visibleFiles.Add(MaterialFolderNames.Key(copy.Path));
                string expected = slot is null || path.Length == 0 ? "" : Path.Combine(path, slot.Name);
                string status = FileStatus(store, copy, file, expected, token);
                result.Add(new(id, file.Document.Id, copy?.Path ?? expected, MaterialFolderNames.SuggestDocument(file.Document),
                    slot?.CustomName, copy is null ? 0 : FileLength(store, copy.Path), status, file.Version?.VersionId));
            }
        }

        foreach (var (key, slot) in state.Files.Where(entry => entry.Value.Copy is not null))
        {
            var copy = slot.Copy!;
            if (visibleFiles.Contains(MaterialFolderNames.Key(copy.Path))) continue;
            var owner = Guid.ParseExact(key[..32], "N");
            var document = Guid.ParseExact(key[33..], "N");
            result.Add(new(owner, document, copy.Path, "", slot.CustomName, FileLength(store, copy.Path),
                "Осталась прежняя копия · " + CopyStatus(store, copy, token), copy.VersionId));
            visibleFiles.Add(MaterialFolderNames.Key(copy.Path));
        }

        foreach (var path in state.Directories)
            TryChange(issues, path, () => InventoryDirectory(store, state, path, visibleFiles, result, token));
        foreach (var pending in state.PendingFiles.Values)
            issues.Add("Обновление копии не завершено: " + (pending.Next?.Path ?? pending.Previous?.Path));
        if (state.PendingDirectory is { } directory) issues.Add("Обновление папки не завершено: " + directory.Path);
        long staging = 0;
        var operations = StoragePath.Require(store.Root, MaterialFolderIndex.Area);
        TryChange(issues, MaterialFolderIndex.Area, () =>
        {
            using var lease = StorageHandles.HoldDirectory(operations, false);
            foreach (var file in Directory.EnumerateFiles(operations))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(file);
                if (!name.StartsWith("staged-", StringComparison.Ordinal) && !name.StartsWith("previous-", StringComparison.Ordinal)) continue;
                TryChange(issues, name, () =>
                {
                    using var input = StorageHandles.OpenRead(file);
                    staging += input.Length;
                });
            }
        });
        return new(state.Enabled, result, issues.Distinct().ToArray()) { StagingBytes = staging };
    }

    private static string DirectoryStatus(MaterialFolderStore store, MaterialFolderIndex state, string path)
    {
        try
        {
            var attributes = Attributes(VisiblePath(store, path));
            if (attributes is null) return "Папка отсутствует";
            return state.Directories.Contains(path) && attributes.Value.HasFlag(FileAttributes.Directory) ? "Папка материала" : "Путь занят";
        }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { return error.Message; }
    }

    private static string FileStatus(MaterialFolderStore store, MaterialFolderCopy? copy, MaterialFolderInput file, string expected, CancellationToken token)
    {
        var state = CopyStatus(store, copy, token);
        if (file.Version is not { } source) return "Ошибка источника · " + file.Error + " · " + state;
        try { CheckBytes(SourcePath(store, source), source.Length, source.Sha256, token); }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { return "Ошибка источника · " + error.Message + " · " + state; }
        return copy is not null && (copy.VersionId != source.VersionId || !SamePath(copy.Path, expected)) ? "Обновление ожидает завершения · " + state : state;
    }

    private static string CopyStatus(MaterialFolderStore store, MaterialFolderCopy? copy, CancellationToken token)
    {
        if (copy is null) return "Ожидает публикации";
        try { CheckBytes(VisiblePath(store, copy.Path), copy.Length, copy.Sha256, token); return "Проверено"; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return "Копия отсутствует"; }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { return error.Message; }
    }

    private static void InventoryDirectory(MaterialFolderStore store, MaterialFolderIndex state, string relative,
        HashSet<string> visibleFiles, List<MaterialFolderRow> result, CancellationToken token)
    {
        string path = VisiblePath(store, relative);
        if (Attributes(path) is null) return;
        using var directory = StorageHandles.HoldDirectory(path, false);
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            token.ThrowIfCancellationRequested();
            var child = Path.GetRelativePath(store.Root, entry);
            if (state.Directories.Contains(child) || visibleFiles.Contains(MaterialFolderNames.Key(child))) continue;
            result.Add(new(Guid.Empty, null, child, "", null, FileLength(store, child), "Сторонний файл или папка · сохранены"));
        }
    }

    private static long FileLength(MaterialFolderStore store, string relative)
    {
        try
        {
            using var input = StorageHandles.OpenRead(VisiblePath(store, relative));
            return input.Length;
        }
        catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error)) { return 0; }
    }
}
