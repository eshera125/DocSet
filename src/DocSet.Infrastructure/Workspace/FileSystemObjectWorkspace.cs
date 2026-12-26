using DocSet.Application.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;

namespace DocSet.Infrastructure.Workspace;

/// <summary>
/// Рабочая область на диске (локальный однопользовательский режим):
/// <code>
/// &lt;рабочая область&gt;\_library\library.docset   — общая библиотека DocSet (материалы, НТД, люди, организации)
///                    \_library\files\          — общие файлы документов материалов
///                    \&lt;объект&gt;\object.docset     — данные объекта (каждый объект — своя изолированная БД)
/// </code>
/// Имя и путь файлов БД — деталь этой реализации, а не Application.
/// Путь задаётся при запуске Desktop или явно передаётся тестами и CLI.
/// </summary>
public sealed partial class FileSystemObjectWorkspace(string root) : IObjectWorkspace
{
    /// <summary>Файл SQLite объекта в его папке.</summary>
    public const string DatabaseFileName = "object.docset";

    public const string LibraryFolderName = "_library";

    public static string LegacyDefaultRoot => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } documents
        ? Path.Combine(documents, "DocSet")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet", "Workspace");

    public static string SuggestedLocalRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSetData");

    public static bool HasExistingWorkspace(string root) =>
        File.Exists(Path.Combine(root, LibraryFolderName, SqliteLibrary.FileName)) ||
        Directory.Exists(root) && Directory.EnumerateDirectories(root)
            .Any(folder => File.Exists(Path.Combine(folder, DatabaseFileName)));

    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string LibraryFolder => StoragePath.Require(Root, LibraryFolderName);

    private readonly FileSystemDocumentFiles _files = new();
    internal FileSystemObjectWorkspace(string root, Action<string> saveCheckpoint) : this(root) =>
        _files = new FileSystemDocumentFiles(saveCheckpoint);

    public IDocumentFiles Files => _files;
    public IMaterialFolders MaterialFolders => _files.MaterialFolders;

    public IDisposable HoldObjectCreation() => StorageMutation.Enter(Root, create: true);

    public IDisposable HoldEditingSession() => WorkspaceEditingLease.Acquire(Root, forBackup: false);

    public ObjectLocation CreateObjectFolder(string name)
    {
        string validName = ValidateWorkingName(name);
        return DirectoryCatalog.WithLock(_ =>
        {
            string folder = StoragePath.Require(Root, validName);
            // Создание не присваивает себе существующую папку, даже если в ней ещё нет object.docset.
            if (Path.Exists(folder)) throw new IOException("Папка с таким именем уже существует.");
            var location = new ObjectLocation(validName, folder);
            Directory.CreateDirectory(location.TemplatesFolder);
            Directory.CreateDirectory(location.GeneratedActsFolder);
            return location;
        });
    }

    public IObjectRepository Open(ObjectLocation location) =>
        new SqliteObjectRepository(DatabasePath(location), OpenConstructionNumbers(location), location);

    public ISharedLibrary OpenLibrary()
    {
        var library = new SqliteLibrary(LibraryFolder);
        if (library.Created)
            try { MaterialFolders.Initialize(new(library.Folder, library.StoreId, MaterialFolderScope.Library)); }
            catch (Exception error) when (MaterialFolderReceipts.IsOperationalError(error))
            { System.Diagnostics.Trace.TraceWarning("Читаемые папки библиотеки: {0}", error.Message); }
        return library;
    }

    /// <summary>Проверка рабочей папки до создания библиотеки или открытия объекта.</summary>
    public void CheckCompatibility()
    {
        if (StoragePath.HasLink(Root))
            throw new InvalidOperationException("Рабочая папка содержит файловую ссылку или облачный заполнитель. Выберите локальную папку.");
        if (File.Exists(Root))
            throw new InvalidOperationException("Для рабочей области нужна папка.");
        for (var folder = new DirectoryInfo(Root); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, DatabaseFileName)) ||
                File.Exists(Path.Combine(folder.FullName, SqliteLibrary.FileName)) ||
                (!string.Equals(folder.FullName, Root, StringComparison.OrdinalIgnoreCase) &&
                 File.Exists(Path.Combine(folder.FullName, LibraryFolderName, SqliteLibrary.FileName))))
                throw new InvalidOperationException("Выберите отдельную папку рабочей области вне объекта, библиотеки и другой рабочей области.");
        }
        var library = Path.Combine(LibraryFolder, SqliteLibrary.FileName);
        if (File.Exists(library))
            SqliteSchema.RequireCurrent(library, SqliteLibrary.Steps.Count, "общей библиотеки");
        if (!Directory.Exists(Root)) return;
        foreach (string folder in Directory.EnumerateDirectories(Root))
        {
            string database = Path.Combine(folder, DatabaseFileName);
            if (File.Exists(database))
                SqliteSchema.RequireCurrent(database, SqliteSchema.CurrentVersion, "объекта");
        }
        _ = DirectoryCatalog.Read();
    }

    public static string DatabasePath(ObjectLocation location) => StoragePath.Require(location.Folder, DatabaseFileName);
}
