using System.Security.Cryptography;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace DocSet.Infrastructure.Workspace;

public sealed partial class WorkspaceBackup
{
    private sealed record Inspection(Guid LibraryStoreId, BackupDatabase[] Databases, BackupObject[] Objects,
        ConstructionSite[] Constructions, BackupJournal[] Journals);

    private static void NormalizeSqlite(string root)
    {
        var databases = EnumerateFiles(root).Where(file => Databases.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var file in databases)
        {
            using var db = OpenDatabase(file, SqliteOpenMode.ReadWrite);
            var checkpoint = db.Query("PRAGMA wal_checkpoint(TRUNCATE)", row => row.GetInt32(0));
            if (checkpoint.Any(status => status != 0) ||
                db.Query("PRAGMA journal_mode=DELETE", row => row.GetString(0)).Single() != "delete")
                throw new InvalidDataException("Не удалось собрать согласованную SQLite-копию: " + file);
        }
    }

    private static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2,
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static BackupFile[] Inventory(string root, CancellationToken cancellation) => EnumerateFiles(root).Select(path =>
    {
        cancellation.ThrowIfCancellationRequested();
        using var stream = StorageHandles.OpenRead(path);
        return new BackupFile(Relative(root, path), stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
    }).OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> EnumerateFiles(string root)
    {
        using var lease = StorageHandles.HoldDirectory(root, create: false);
        foreach (string path in Directory.EnumerateFileSystemEntries(root))
        {
            RejectLink(path);
            if (!Directory.Exists(path)) yield return path;
            else
                foreach (var child in EnumerateFiles(path)) yield return child;
        }
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static void ValidateManifestHeader(WorkspaceBackupManifest manifest)
    {
        if (manifest.Format != Format || manifest.Id == Guid.Empty || manifest.LibraryStoreId == Guid.Empty ||
            manifest.Databases is null || manifest.Objects is null || manifest.Constructions is null ||
            manifest.Files is null || manifest.Journals is null || manifest.ExternalDatabases is null || manifest.Exclusions is null ||
            manifest.Files.Any(file => file is null || file.Path is null || file.Sha256?.Length != 64 || file.Length < 0) ||
            manifest.ExternalDatabases.Any(item => item is null || item.ObjectId == Guid.Empty) ||
            manifest.ExternalDatabases.Select(item => item.ObjectId).Distinct().Count() != manifest.ExternalDatabases.Length ||
            manifest.Complete != manifest.ExternalDatabases.All(item => item.IncludedFolder is not null))
            throw new InvalidDataException("Версия или состав манифеста резервной копии не поддерживается.");
    }

    private static void CheckFileList(WorkspaceBackupManifest manifest, string data, CancellationToken cancellation)
    {
        foreach (var file in manifest.Files) _ = StoragePath.Require(data, file.Path);
        if (manifest.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Files.Length ||
            !Inventory(data, cancellation).SequenceEqual(manifest.Files))
            throw new InvalidDataException("Состав, размеры или SHA-256 файлов отличаются от манифеста.");
    }

    private static void VerifyManifest(WorkspaceBackupManifest manifest, string data, CancellationToken cancellation)
    {
        ValidateManifestHeader(manifest);
        CheckFileList(manifest, data, cancellation);
        var current = Inspect(data, cancellation);
        if (current.LibraryStoreId != manifest.LibraryStoreId || !current.Databases.SequenceEqual(manifest.Databases) ||
            !current.Objects.SequenceEqual(manifest.Objects) || !current.Constructions.SequenceEqual(manifest.Constructions) ||
            !current.Journals.SequenceEqual(manifest.Journals) ||
            manifest.ExternalDatabases.Any(item => item.IncludedFolder is { } folder &&
                !current.Objects.Contains(new(item.ObjectId, folder, item.ConstructionId))))
            throw new InvalidDataException("Идентификаторы, схемы, строительства или журналы отличаются от манифеста.");
    }

    private static Inspection Inspect(string root, CancellationToken cancellation)
    {
        var workspace = new FileSystemObjectWorkspace(root);
        var files = (FileSystemDocumentFiles)workspace.Files;
        var construction = new ConstructionDirectory(root, files).Read();
        if (construction.Memberships.Any(entry => entry.ExternalFolder is not null || entry.RenameTarget is not null))
            throw new InvalidDataException("Путь внешней рабочей базы не перенесён в копию.");
        var databases = new List<BackupDatabase>();
        var objects = new List<BackupObject>();
        var journals = new List<BackupJournal>();
        var versions = new Dictionary<string, FileInventory>(StringComparer.OrdinalIgnoreCase);
        var checkedFiles = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
        var libraryId = Guid.Empty;

        foreach (string path in EnumerateFiles(root).Where(path => Databases.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)))
        {
            cancellation.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(path)!;
            string name = Path.GetFileName(path);
            using var db = OpenDatabase(path, SqliteOpenMode.ReadOnly);
            if (db.Query("PRAGMA integrity_check", row => row.GetString(0)) is not ["ok"] ||
                db.Query("PRAGMA foreign_key_check", row => row.GetString(0)).Count != 0)
                throw new InvalidDataException("Проверка целостности SQLite не прошла: " + Relative(root, path));
            int schema = SqliteSchema.GetVersion(db);
            var (expected, idTable) = name.ToLowerInvariant() switch
            {
                FileSystemObjectWorkspace.DatabaseFileName => (SqliteSchema.CurrentVersion, "object_site"),
                SqliteLibrary.FileName => (SqliteLibrary.Steps.Count, "store_identity"),
                _ => (FileVersionIndex.CurrentVersion, "store"),
            };
            if (schema != expected)
                throw new InvalidDataException("Версия схемы SQLite несовместима: " + Relative(root, path));
            var ids = db.Query("SELECT id FROM " + idTable, row => Guid.Parse(row.GetString(0)));
            if (ids is not [var id] || id == Guid.Empty)
                throw new InvalidDataException("Идентификатор базы отсутствует или неоднозначен: " + Relative(root, path));
            databases.Add(new(Relative(root, path), schema, id));
            if (name.Equals(SqliteLibrary.FileName, StringComparison.OrdinalIgnoreCase))
            {
                if (folder != workspace.LibraryFolder) throw new InvalidDataException("Путь общей библиотеки неверен.");
                libraryId = id;
                Attachments(db, folder, "material_document");
                foreach (var item in db.Query("SELECT json FROM deleted_item WHERE restored=0", row => SnapshotJson.Read<LibraryDeletedItems>(row.GetString(0))))
                    foreach (var doc in item.Before.Materials.SelectMany(material => material.Documents))
                        if (doc.FilePath is { } relative) RequiredFile(folder, relative, doc.FileHash);
            }
            if (!name.Equals(FileSystemObjectWorkspace.DatabaseFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!workspace.IsLocal(folder))
                throw new InvalidDataException("Путь рабочей базы вне каталога объектов: " + folder);
            objects.Add(new(id, Relative(root, folder), construction.Find(id)?.SiteId));
            Attachments(db, folder, "material_document");
            Attachments(db, folder, "supporting_document");
            Attachments(db, folder, "design_document");
            foreach (var artifact in db.Query("SELECT output_path, output_hash FROM generated_artifact", row => (row.GetString(0), row.GetString(1))))
                RequiredFile(folder, artifact.Item1, artifact.Item2);
            var inventory = ReadVersions(folder);
            foreach (var input in db.Query("SELECT json FROM act_input_version", row => SnapshotJson.Read<ActInputVersion>(row.GetString(0))))
                VerifyPinnedInput(folder, inventory, input);
            foreach (var item in db.Query("SELECT json FROM deleted_item WHERE restored=0", row => SnapshotJson.Read<DeletedItems>(row.GetString(0))))
            {
                VerifyCatalog(folder, item.Before);
                foreach (var artifact in item.Artifacts ?? []) RequiredFile(folder, artifact.OutputPath, artifact.OutputHash);
            }
        }
        if (libraryId == Guid.Empty || objects.Select(item => item.ObjectId).Distinct().Count() != objects.Count ||
            construction.Memberships.Any(entry => objects.All(item => item.ObjectId != entry.ObjectId)))
            throw new InvalidDataException("Каталог строительств или идентификаторы рабочей области неполны.");

        var stores = new List<string> { workspace.LibraryFolder };
        foreach (var entry in objects)
        {
            string folder = StoragePath.Require(root, entry.Folder);
            stores.Add(folder);
            foreach (var batch in BatchHistoryBackup.Read(folder, files, portableOnly: true))
                journals.Add(new(entry.Folder, batch.Id, "batch", batch.Status.ToString()));
            foreach (var draftEntry in ((IWorkingDraftStore)files).Read(folder))
            {
                if (draftEntry.Draft is not { } draft)
                    throw new InvalidDataException(draftEntry.Diagnostic ?? "Черновик повреждён.");
                if (draft.Revision.ObjectId != entry.ObjectId)
                    throw new InvalidDataException("Черновик относится к другой рабочей базе: " + entry.Folder);
                foreach (var file in draft.Files)
                {
                    string store = file.Scope switch
                    {
                        DraftStoreScope.Object => folder,
                        DraftStoreScope.Library when draft.Revision.LibraryStoreId == libraryId => workspace.LibraryFolder,
                        DraftStoreScope.DesignArchive when draft.Revision.ConstructionSiteId is { } id &&
                            construction.Sites.Any(site => site.Id == id) => ArchiveFolder(id),
                        _ => throw new InvalidDataException("Хранилище зависимости черновика недоступно: " + file.Path),
                    };
                    RequiredFile(store, file.Path, file.Sha256);
                    if (file.VersionId is { } version && !ReadVersions(store).Locations.Any(location =>
                        location.VersionId == version && Key(location.RelativePath) == Key(file.Path)))
                        throw new InvalidDataException("Файловая версия черновика отсутствует: " + file.Path);
                }
            }
        }
        foreach (var site in construction.Sites)
        {
            string folder = ArchiveFolder(site.Id);
            if (!Directory.Exists(folder)) continue;
            stores.Add(folder);
            var archive = new FileSystemConstructionDesignArchive(site.Id, folder, files).Read();
            var inventory = ReadVersions(folder);
            foreach (var design in archive.Documents.Where(document => document.FilePath is not null))
            {
                if (DesignFileVersion.Find(inventory, design) is null)
                    throw new InvalidDataException("Файловая версия архива РД отсутствует: " + design.DisplayText);
                RequiredFile(folder, design.FilePath!, design.FileHash);
            }
        }
        foreach (var store in stores)
        {
            cancellation.ThrowIfCancellationRequested();
            _ = ReadVersions(store);
            foreach (var op in files.ReadOperations(store))
            {
                if (op.Kind == "journal") throw new InvalidDataException(op.Diagnostic ?? "Журнал операций повреждён.");
                journals.Add(new(Relative(root, store), op.Id, op.Kind, op.State));
                if (op.Kind == "save" && op.State is "Prepared" or "LibrarySaved" or "NeedsOriginalLibrary")
                {
                    var save = SnapshotJson.Read<PendingSave>(op.Payload);
                    if (save.Catalog is { } state) VerifyCatalog(store, state);
                    if (!save.Library.IsEmpty && save.LibraryStoreId == libraryId)
                        foreach (var doc in save.Library.Materials.SelectMany(material => material.Documents))
                            if (doc.FilePath is { } relative) RequiredFile(workspace.LibraryFolder, relative, doc.FileHash);
                }
                if (op.Kind == "kit" && op.State is "Ready" or "Published" or "Completed")
                {
                    var kit = SnapshotJson.Read<PendingKit>(op.Payload);
                    foreach (var (relative, hash) in kit.Hashes)
                    {
                        string final = Path.Combine(kit.Final, relative);
                        if (op.State == "Ready" && !File.Exists(StoragePath.Require(store, final)))
                            final = Path.Combine(kit.Staging, relative);
                        RequiredFile(store, final, hash);
                    }
                    if (kit.Input is { } input) VerifyPinnedInput(store, ReadVersions(store), input);
                }
            }
        }
        return new(libraryId, databases.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray(),
            objects.OrderBy(item => item.Folder, StringComparer.Ordinal).ToArray(),
            construction.Sites.OrderBy(item => item.Id).ToArray(),
            journals.OrderBy(item => item.Folder, StringComparer.Ordinal).ThenBy(item => item.Id).ToArray());

        string ArchiveFolder(Guid id) => StoragePath.Require(root, $"{ConstructionDirectory.FolderName}/{id:N}");

        void Attachments(SqliteConnection db, string folder, string table)
        {
            foreach (var (path, hash) in db.Query($"SELECT file_path, file_hash FROM {table} WHERE file_path IS NOT NULL AND file_path != ''",
                         row => (row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1))))
                RequiredFile(folder, path, hash);
        }

        void RequiredFile(string folder, string relative, string? hash, long? length = null)
        {
            cancellation.ThrowIfCancellationRequested();
            string path = StoragePath.Require(folder, relative);
            if (!checkedFiles.TryGetValue(path, out var file))
            {
                using var stream = StorageHandles.OpenRead(path);
                checkedFiles[path] = file = new(relative, stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
            }
            if ((hash is { Length: > 0 } && !hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) ||
                (length.HasValue && length != file.Length))
                throw new InvalidDataException("Файл повреждён: " + Relative(root, path));
        }

        FileInventory ReadVersions(string folder)
        {
            if (versions.TryGetValue(folder, out var existing)) return existing;
            var inventory = files.Inventory(folder, readOnly: true);
            var locations = inventory.Locations.ToDictionary(location => location.VersionId);
            foreach (var version in inventory.Versions)
            {
                if (!locations.TryGetValue(version.Id, out var where))
                    throw new InvalidDataException("Нет размещения файловой версии " + version.Id);
                RequiredFile(folder, where.RelativePath, version.Sha256, version.Length);
            }
            versions.Add(folder, inventory);
            return inventory;
        }

        void VerifyPinnedInput(string folder, FileInventory inventory, ActInputVersion input)
        {
            foreach (var link in input.Files)
                if (!inventory.Versions.Any(version => version.Id == link.VersionId))
                    throw new InvalidDataException("Версия закреплённого входа отсутствует: " + link.VersionId);
            foreach (var path in input.Templates.Values) RequiredFile(folder, path, null);
        }

        void VerifyCatalog(string folder, CatalogState state)
        {
            var attachments = state.ObjectMaterials.SelectMany(item => item.Documents.Concat(item.CardSnapshot?.Documents ?? []))
                .Cast<IAttachedFile>().Concat(state.SupportingDocuments).Concat(state.DesignDocuments);
            foreach (var file in attachments)
                if (file.FilePath is { Length: > 0 } path) RequiredFile(folder, path, file.FileHash);
        }
    }

    private static string Key(string path) => path.Replace('\\', '/').ToUpperInvariant();
}
