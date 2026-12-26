using System.Security.Cryptography;
using DocSet.Application.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;

namespace DocSet.Infrastructure.Workspace;

/// <summary>Явное обновление формата DocSet. Исходная область используется только для чтения.</summary>
public static class WorkspaceUpgrade
{
    public static void CreateUpgradedCopy(string source, string destination)
    {
        var original = new FileSystemObjectWorkspace(source);
        var target = new FileSystemObjectWorkspace(destination);
        if (!Directory.Exists(original.Root))
            throw new DirectoryNotFoundException("Исходная рабочая папка не найдена.");
        if (Directory.Exists(target.Root) || File.Exists(target.Root))
            throw new InvalidOperationException("Укажите путь новой папки для копии.");

        string relative = Path.GetRelativePath(original.Root, target.Root);
        if (relative == "." || !Path.IsPathRooted(relative) &&
            relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Копия должна находиться вне исходной рабочей папки.");
        target.CheckCompatibility();

        using var sourceLease = StorageHandles.HoldDirectory(original.Root, create: false);
        var objects = Directory.EnumerateDirectories(original.Root)
            .Where(folder => File.Exists(Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName))).ToArray();
        string sourceLibrary = Path.Combine(original.LibraryFolder, SqliteLibrary.FileName);
        if (objects.Length == 0 && !File.Exists(sourceLibrary))
            throw new InvalidOperationException("В исходной папке нет объектов или библиотеки DocSet.");

        string parent = Path.GetDirectoryName(target.Root)!;
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".docset-upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var copy = new FileSystemObjectWorkspace(staging);
            if (Directory.Exists(original.LibraryFolder))
            {
                CopyDirectory(original.LibraryFolder, copy.LibraryFolder);
                string library = Path.Combine(copy.LibraryFolder, SqliteLibrary.FileName);
                if (File.Exists(library))
                    UpgradeDatabase(library, SqliteLibrary.Steps, "библиотеки");
            }
            foreach (string item in objects)
            {
                string folder = StoragePath.Require(copy.Root, Path.GetFileName(item));
                CopyDirectory(item, folder);
                UpgradeDatabase(Path.Combine(folder, FileSystemObjectWorkspace.DatabaseFileName), SqliteSchema.Steps, "объекта");
            }
            CopyConstructionCatalog(original, copy);
            copy.CheckCompatibility();
            using (copy.OpenLibrary()) { }
            Directory.Move(staging, target.Root);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void CopyConstructionCatalog(FileSystemObjectWorkspace original, FileSystemObjectWorkspace copy)
    {
        var state = new ConstructionDirectory(original.Root, original.Files).Read();
        if (state.Sites.Count == 0) return;
        var objectIds = copy.ListObjects().Select(location => location.ObjectId).ToHashSet();
        new ConstructionDirectory(copy.Root, copy.Files).Change(target =>
        {
            target.Sites.AddRange(state.Sites);
            target.Memberships.AddRange(state.Memberships.Where(entry => entry.ExternalFolder is null && objectIds.Contains(entry.ObjectId)));
            return true;
        });
        foreach (var site in state.Sites)
        {
            string relative = Path.Combine(ConstructionDirectory.FolderName, site.Id.ToString("N"));
            string source = StoragePath.Require(original.Root, relative);
            if (Directory.Exists(source)) CopyDirectory(source, StoragePath.Require(copy.Root, relative));
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        using var lease = StorageHandles.HoldDirectory(source, create: false);
        Directory.CreateDirectory(target);
        foreach (string path in Directory.EnumerateFiles(source))
        {
            if (Path.GetFileName(path) is "object.docset-shm" or "library.docset-shm" or "storage.docset-shm" or FileSystemConstructionNumberRegistry.LockFileName) continue;
            using var input = StorageHandles.OpenRead(path);
            using var output = new FileStream(StoragePath.Require(target, Path.GetFileName(path)), FileMode.CreateNew, FileAccess.ReadWrite);
            input.CopyTo(output);
            input.Position = output.Position = 0;
            if (!SHA256.HashData(input).SequenceEqual(SHA256.HashData(output)))
                throw new IOException("Содержимое копии отличается от исходного файла: " + path);
        }
        foreach (string path in Directory.EnumerateDirectories(source))
            CopyDirectory(path, StoragePath.Require(target, Path.GetFileName(path)));
    }

    private static void UpgradeDatabase(string path, IReadOnlyList<string> steps, string kind)
    {
        using var connection = Sql.OpenConnection(path);
        int version = SqliteSchema.GetVersion(connection);
        if (version < 1 || version > steps.Count)
            throw new InvalidOperationException($"Схема БД {kind} {version} не поддерживается для обновления.\n{path}");
        if (version < steps.Count)
            SqliteSchema.Upgrade(connection, steps, kind);
        var violations = connection.Query("PRAGMA foreign_key_check", row => row.GetString(0));
        if (violations.Count > 0)
            throw new InvalidOperationException($"В копии БД {kind} нарушены связи ({violations[0]}).\n{path}");
    }
}
