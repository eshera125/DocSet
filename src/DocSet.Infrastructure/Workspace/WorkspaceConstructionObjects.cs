using DocSet.Application.Objects;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace DocSet.Infrastructure.Workspace;

public sealed partial class FileSystemObjectWorkspace
{
    private ConstructionDirectory DirectoryCatalog => new(Root, Files);

    public IConstructionNumberRegistry OpenConstructionNumbers(ObjectLocation location) =>
        new FileSystemConstructionNumberRegistry(Root, _files);

    public IConstructionDesignArchive? OpenConstructionDesign(ObjectLocation location)
    {
        var state = DirectoryCatalog.Read();
        if (location.ObjectId is not { } id || state.Find(id) is not { SiteId: { } siteId } membership)
            return null;
        if (membership.ExternalFolder is not null && LocateRegistered(membership, state) is { } registered &&
            !SamePath(location.Folder, registered.Folder))
            throw new InvalidOperationException("Архив РД подключён к другой копии этой рабочей базы.");
        if (membership.ExternalFolder is null && !IsLocal(location.Folder))
            return null;
        return OpenConstructionDesign(siteId);
    }

    private FileSystemConstructionDesignArchive OpenConstructionDesign(Guid siteId) =>
        new(siteId, StoragePath.Require(Root, Path.Combine(ConstructionDirectory.FolderName, siteId.ToString("N"))), _files);

    public IReadOnlyList<ConstructionSite> ListConstructionSites() => DirectoryCatalog.Read().Sites
        .OrderBy(site => site.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    public ConstructionSite CreateConstructionSite(string name) => SaveConstructionSite(Guid.NewGuid(), name, create: true);

    public ConstructionSite RenameConstructionSite(Guid id, string name) => SaveConstructionSite(id, name, create: false);

    private ConstructionSite SaveConstructionSite(Guid id, string name, bool create)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) ||
            string.Equals(name, "Не распределены", StringComparison.CurrentCultureIgnoreCase))
            throw new ArgumentException("Введите допустимое наименование строительства.", nameof(name));
        return DirectoryCatalog.Change(state =>
        {
            var replacement = new ConstructionSite(id, name);
            if (state.Sites.Any(site => site.Id != id && string.Equals(site.Name, name, StringComparison.CurrentCultureIgnoreCase)))
                throw new InvalidOperationException("Строительство с таким наименованием уже существует.");
            if (!create && state.Sites.RemoveAll(site => site.Id == id) == 0)
                throw new InvalidOperationException("Строительный объект не найден.");
            state.Sites.Add(replacement);
            return replacement;
        });
    }

    public IReadOnlyList<ObjectLocation> ListObjects()
    {
        if (!Directory.Exists(Root)) return [];
        var catalog = DirectoryCatalog.Read();
        var local = LocalFolders()
            .Select(folder => Locate(folder, catalog)).OfType<ObjectLocation>().ToList();
        var linked = catalog.Memberships.Where(entry => entry.ExternalFolder is not null)
            .Select(entry => LocateRegistered(entry, catalog)).OfType<ObjectLocation>();
        return local.Concat(linked).DistinctBy(location => location.Folder, StringComparer.OrdinalIgnoreCase)
            .OrderBy(location => location.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public ObjectLocation? TryLocate(string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(Path.GetFileName(full), DatabaseFileName, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            full = Path.GetDirectoryName(full)!;
        return Locate(full, DirectoryCatalog.Read());
    }

    private ObjectLocation? Locate(string folder, ConstructionDirectory.State state)
    {
        if (IsReserved(Path.GetFileName(folder))) return null;
        string? database = Files.Resolve(folder, DatabaseFileName);
        if (!File.Exists(database)) return null;
        Guid? id = ReadObjectId(database);
        return new ObjectLocation(Path.GetFileName(folder), folder)
        {
            ObjectId = id,
            ConstructionSiteId = id is { } objectId ? state.Find(objectId)?.SiteId : null,
        };
    }

    private ObjectLocation? LocateRegistered(ConstructionDirectory.Membership entry, ConstructionDirectory.State state)
    {
        foreach (string? folder in new[] { entry.RenameTarget, entry.ExternalFolder })
        {
            if (folder is null) continue;
            try
            {
                if (Locate(folder, state) is { } location && location.ObjectId == entry.ObjectId)
                    return location;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException)
            {
                // Недоступная внешняя база не блокирует выбор других объектов рабочей области.
            }
        }
        return null;
    }

    public ObjectLocation SetConstructionSite(ObjectLocation location, Guid? siteId) => DirectoryCatalog.Change(state =>
    {
        var current = RequireCurrentLocation(location, state);
        if (siteId is { } id && state.Sites.All(site => site.Id != id))
            throw new InvalidOperationException("Строительный объект не найден.");
        Guid objectId = current.ObjectId!.Value;
        string? external = IsLocal(current.Folder) ? null : current.Folder;
        var registered = state.Find(objectId);
        bool externalDuplicate = registered?.ExternalFolder is not null && LocateRegistered(registered, state) is { } existing &&
            !SamePath(existing.Folder, current.Folder);
        bool localDuplicate = LocalFolders().Where(folder => !SamePath(folder, current.Folder))
            .Select(folder => Locate(folder, state)).OfType<ObjectLocation>().Any(local => local.ObjectId == objectId);
        if (externalDuplicate || localDuplicate)
            throw new InvalidOperationException("Другая копия этой рабочей базы уже зарегистрирована в рабочей области.");
        state.Set(new(objectId, siteId, external));
        var numbers = new FileSystemConstructionNumberRegistry(Root, _files);
        if (registered?.SiteId is { } oldSite && oldSite != siteId) numbers.InvalidateSite(oldSite);
        if (siteId is { } newSite) numbers.InvalidateSite(newSite);
        return current with { ConstructionSiteId = siteId };
    });

    public ObjectLocation RenameObject(ObjectLocation location, string name)
    {
        string validName = ValidateWorkingName(name);
        return DirectoryCatalog.WithLock(save =>
        {
            var state = DirectoryCatalog.Read();
            var current = RequireCurrentLocation(location, state);
            if (string.Equals(current.Name, validName, StringComparison.Ordinal)) return current;
            string parent = Path.GetDirectoryName(current.Folder)!;
            string target = StoragePath.Require(parent, validName);
            if (SamePath(current.Folder, target))
                throw new InvalidOperationException("Выберите имя, отличающееся от прежнего с учётом регистра Windows.");
            if (Path.Exists(target))
                throw new IOException("Папка с таким именем уже существует.");

            using var parentLease = Files.HoldDirectory(parent, create: false);
            using var mutation = StorageMutation.Enter(current.Folder);
            if (((IStorageOperations)Files).ReadOperations(current.Folder).Any(op => op.State is not ("Completed" or "NeedsReview" or "Incomplete")))
                throw new InvalidOperationException("В объекте есть незавершённые операции. Откройте объект, чтобы выполнить восстановление.");
            CheckClosedFiles(current.Folder);

            // Для внешней базы записываем оба пути до перемещения. При прерывании каталог
            // разрешит существующий путь с тем же ObjectId без отката поверх чужой папки.
            if (!IsLocal(current.Folder))
            {
                state.Set(new(current.ObjectId!.Value, current.ConstructionSiteId, current.Folder, target));
                save(state);
            }
            mutation.ReleaseDirectory();
            Directory.Move(current.Folder, target);
            if (current.ConstructionSiteId is { } siteId)
                new FileSystemConstructionNumberRegistry(Root, _files).InvalidateSite(siteId);
            return current with { Name = validName, Folder = target };
        });
    }

    internal bool IsLocal(string folder) => SamePath(Path.GetDirectoryName(folder), Root);

    private IEnumerable<string> LocalFolders() =>
        Directory.EnumerateDirectories(Root).Where(folder => !IsReserved(Path.GetFileName(folder)));

    private ObjectLocation RequireCurrentLocation(ObjectLocation location, ConstructionDirectory.State state)
    {
        var current = Locate(location.Folder, state) ?? throw new InvalidOperationException("Папка рабочей базы недоступна.");
        if (current.ObjectId is null)
            throw new InvalidOperationException("База DocSet не содержит рабочий объект.");
        if (location.ObjectId is { } id && current.ObjectId != id)
            throw new InvalidOperationException("В папке находится другая рабочая база.");
        return current;
    }

    private static Guid? ReadObjectId(string database)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2,
        }.ToString());
        connection.Open();
        return connection.Query("SELECT id FROM object_site", row => row.GetString(0)) switch
        {
            [] => null, // Например, тестовая или незаполненная база после обновления схемы.
            [var value] when Guid.TryParse(value, out var id) && id != Guid.Empty => id,
            _ => throw new InvalidDataException("В базе DocSet отсутствует уникальный идентификатор: " + database),
        };
    }

    private static void CheckClosedFiles(string folder)
    {
        // Обходим каталог без перехода по ссылкам. Открытие проверяет, что файлы
        // сохранились и их не удерживает редактор или другая сессия DocSet.
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
        {
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("В папке рабочей базы есть файловая ссылка: " + entry);
            if (attributes.HasFlag(FileAttributes.Directory))
                CheckClosedFiles(entry);
            else
                using (new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        }
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsReserved(string name) =>
        SamePath(name, LibraryFolderName) || SamePath(name, ConstructionDirectory.FolderName);

    private static string ValidateWorkingName(string name)
    {
        name = name.Trim();
        if (!StoragePath.IsWindowsSegment(name) || IsReserved(name))
            throw new ArgumentException("Введите допустимое имя папки рабочей базы.", nameof(name));
        return name;
    }
}
