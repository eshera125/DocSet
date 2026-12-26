using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Objects;

/// <summary>
/// Локальная папка объекта: шаблоны объекта, файлы объекта и сформированные документы.
/// <code>
/// &lt;объект&gt;/templates/АОСР.docx, Приложения_*.xlsx — шаблоны объекта (копии, оригиналы legacy не меняются)
///          files/                  — файлы объектных документов (схемы, партийные документы материалов)
///          generated/acts/&lt;акт&gt;/ — комплект акта: DOCX, реестры, копии приложений
/// </code>
/// Где и как хранятся данные объекта (сейчас — локальный SQLite-файл в той же папке), решает реализация
/// <see cref="IObjectWorkspace"/> в Infrastructure; Application о файле БД не знает.
/// </summary>
public sealed record ObjectLocation(string Name, string Folder)
{
    public Guid? ObjectId { get; init; }

    public Guid? ConstructionSiteId { get; init; }

    public string TemplatesFolder => StoragePath.Require(Folder, "templates");

    public string FilesFolder => StoragePath.Require(Folder, "files");

    public string GeneratedActsFolder => StoragePath.Require(Folder, Path.Combine("generated", "acts"));

    public string GeneratedDraftsFolder => StoragePath.Require(Folder, Path.Combine("generated", "drafts"));

    public string GeneratedHistoricalFolder => StoragePath.Require(Folder, Path.Combine("generated", "historical"));

    public string TemplatePath(string actType) => StoragePath.Require(TemplatesFolder, actType + ".docx");

    public string TemplateFile(string fileName) => StoragePath.Require(TemplatesFolder, fileName);
}

/// <summary>
/// Изменения объекта для одного сохранения: акты (изменённые/новые/удалённые) и, если <see cref="Catalog"/> задан, —
/// все данные объекта из рабочего набора (карточка, назначения, материалы объекта, схемы, РД) и снимок используемых
/// записей общей библиотеки. Удалённые из рабочего набора записи удаляются вместе со связями актов.
/// </summary>
public sealed record ObjectChanges(
    IReadOnlyCollection<Act> ActUpserts,
    IReadOnlyCollection<Guid> ActDeletes,
    ObjectCatalog? Catalog = null)
{
    public IReadOnlyList<MaterialVersionEdit>? MaterialVersions { get; init; }
    public bool IsEmpty => ActUpserts.Count == 0 && ActDeletes.Count == 0 && Catalog is null;
}

/// <summary>
/// Рабочая область: список объектов, создание папки объекта, открытие хранилища объекта и общей библиотеки.
/// Текущая реализация — локальная однопользовательская (папка + SQLite); целевая многопользовательская —
/// клиент DocSet API, за которым общая серверная БД (см. docs/TARGET_ARCHITECTURE.md, «Хранение данных»).
/// </summary>
public interface IObjectWorkspace
{
    IMaterialFolders? MaterialFolders => null;
    string Root { get; }

    IReadOnlyList<ObjectLocation> ListObjects();

    IDisposable? HoldObjectCreation() => null;
    IDisposable? HoldEditingSession() => null;
    ObjectLocation CreateObjectFolder(string name);

    /// <summary>Объект в произвольной папке (переносимый объект), если там есть данные объекта.</summary>
    ObjectLocation? TryLocate(string folder);

    IObjectRepository Open(ObjectLocation location);
    IConstructionDesignArchive? OpenConstructionDesign(ObjectLocation location) => null;
    IConstructionNumberRegistry? OpenConstructionNumbers(ObjectLocation location) => null;

    /// <summary>Общая библиотека DocSet этой рабочей области (материалы, НТД, люди, организации).</summary>
    ISharedLibrary OpenLibrary();

    /// <summary>Файлы документов: общие (библиотека) и объектные.</summary>
    IDocumentFiles Files { get; }
}

/// <summary>
/// Хранилище одного объекта (данные объекта адресуются его ObjectId, а не файлом). Все изменения — через этот порт:
/// прямого SQL в Domain, Application и UI нет. Сохранение пакета изменений — одна транзакция
/// (для серверного режима — один запрос к API).
/// </summary>
public interface IObjectRepository : IDisposable, IJournaledSave<ObjectChanges>
{
    Guid? ObjectId { get; }

    /// <summary>
    /// Рабочий набор объекта: данные объекта + общая библиотека. Записи, которых нет в библиотеке, но есть в снимке
    /// объекта (объект перенесён с другого компьютера, данные Фазы 1C), берутся из снимка и попадают в
    /// <see cref="ObjectCatalogLoad.MissingInLibrary"/> — их можно вернуть в библиотеку.
    /// </summary>
    ObjectCatalogLoad LoadCatalog(LibrarySnapshot library);

    IReadOnlyList<Act> LoadActs();

    Act? LoadAct(Guid id);

    void SaveChanges(ObjectChanges changes);

    /// <summary>Заменить всё содержимое объекта (первичный импорт/seed) — одной транзакцией.</summary>
    void ReplaceObject(ObjectCatalog catalog, IReadOnlyCollection<Act> acts);

    IReadOnlyList<GeneratedArtifact> LoadGeneratedArtifacts(Guid actId);
}

/// <summary>Результат загрузки рабочего набора объекта.</summary>
public sealed record ObjectCatalogLoad(ObjectCatalog Catalog, LibrarySnapshot MissingInLibrary);

/// <summary>Содержимое общей библиотеки (или её часть).</summary>
public sealed record LibrarySnapshot(
    IReadOnlyList<Material> Materials,
    IReadOnlyList<NormativeDocument> Normative,
    IReadOnlyList<Organization> Organizations,
    IReadOnlyList<Person> Persons,
    IReadOnlyList<Guid>? DeletedMaterialIds = null)
{
    public static LibrarySnapshot Empty { get; } = new([], [], [], []);

    public bool IsEmpty => Materials.Count == 0 && Normative.Count == 0 && Organizations.Count == 0 && Persons.Count == 0;
}

/// <summary>Изменения общей библиотеки: записи для записи (целиком, карточка материала — с общими документами) и удалённые Id.</summary>
public sealed record LibraryChanges(
    IReadOnlyCollection<Material> Materials,
    IReadOnlyCollection<NormativeDocument> Normative,
    IReadOnlyCollection<Organization> Organizations,
    IReadOnlyCollection<Person> Persons,
    IReadOnlyCollection<Guid> NormativeDeletes,
    IReadOnlyCollection<Guid> OrganizationDeletes,
    IReadOnlyCollection<Guid> PersonDeletes,
    IReadOnlyCollection<Guid>? MaterialDeletes = null)
{
    public IReadOnlyList<MaterialVersionEdit>? MaterialVersions { get; init; }
    public static LibraryChanges Upsert(LibrarySnapshot s) => new(s.Materials, s.Normative, s.Organizations, s.Persons, [], [], []);

    public bool IsEmpty => Materials.Count + Normative.Count + Organizations.Count + Persons.Count
                           + NormativeDeletes.Count + OrganizationDeletes.Count + PersonDeletes.Count + (MaterialDeletes?.Count ?? 0) == 0;
}

/// <summary>
/// Общая библиотека DocSet: повторно используемые данные всех объектов рабочей области — карточки материалов с общими
/// документами, НТД, люди, организации. Поддерживаются архив и явное удаление карточки с tombstone;
/// удаление не должно менять сохранённые снимки объектов и удалять байты файлов.
/// Сейчас — локальная SQLite рядом с объектами; в серверном режиме — часть общей БД за DocSet API.
/// </summary>
public interface ISharedLibrary : IDisposable, IJournaledSave<LibraryChanges>
{
    LibrarySnapshot LoadForEditing();
    bool HasCurrentRevision() => true;
    /// <summary>Stable library identity, used to prevent replaying an interrupted save into another workspace.</summary>
    Guid StoreId => Guid.Empty;
    /// <summary>Папка библиотеки (там же — общие файлы документов).</summary>
    string Folder { get; }

    LibrarySnapshot Load();

    void Save(LibraryChanges changes);
}

/// <summary>Файл, помещённый в хранилище: путь относительно корня хранилища и SHA-256 содержимого.</summary>
public sealed record StoredFile(string RelativePath, string Hash, Guid? VersionId = null);

/// <summary>
/// Хранилище файлов документов. Файл копируется внутрь хранилища (общего — для общих документов материалов,
/// папки объекта — для всех его снимков). Одинаковые байты переиспользуются внутри store;
/// логические документы и неизменяемые версии остаются независимыми.
/// Исходный файл пользователя не меняется и не удаляется.
/// </summary>
public interface IDocumentFiles
{
    StoredFile Import(string sourcePath, string storeRoot);

    /// <summary>SHA-256 выбранного внешнего исходника с теми же правилами доступа, что и при импорте.</summary>
    string HashImportSource(string sourcePath) => Hash(sourcePath);

    string HashImportSource(string sourcePath, long maxBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (new FileInfo(sourcePath).Length > maxBytes) throw new InvalidDataException("Размер исходника превышает предел.");
        return HashImportSource(sourcePath);
    }

    /// <summary>Удерживать безопасный каталог во время файловой операции.</summary>
    IDisposable HoldDirectory(string path, bool create);

    /// <summary>Создать новую копию и проверить её по ожидаемому полному SHA-256.</summary>
    void CopyVerified(string sourcePath, string targetPath, string expectedHash);

    void CopyVerified(string sourcePath, string targetPath, string expectedHash, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CopyVerified(sourcePath, targetPath, expectedHash);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Полный путь файла документа (null — путь не задан).</summary>
    string? Resolve(string storeRoot, string? relativePath);

    /// <summary>SHA-256 файла (для проверки целостности/дедупликации).</summary>
    string Hash(string fullPath);

    string Hash(string fullPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Hash(fullPath);
    }
}

/// <summary>Проверяет, что внешний каталог не принадлежит формату хранилища.</summary>
public interface IExportDestinationGuard
{
    void CheckExportDestination(string directory);
}

/// <summary>Удобные сокращения над хранилищем объекта (сценарии, тесты, замеры).</summary>
public static class ObjectRepositoryExtensions
{
    /// <summary>Рабочий набор только из БД объекта (записи библиотеки — из снимка объекта), без общей библиотеки.</summary>
    public static ObjectCatalog LoadCatalog(this IObjectRepository repository) => repository.LoadCatalog(LibrarySnapshot.Empty).Catalog;

    /// <summary>Рабочий набор: объект + общая библиотека.</summary>
    public static ObjectCatalog LoadCatalog(this IObjectRepository repository, ISharedLibrary library) => repository.LoadCatalog(library.Load()).Catalog;

    public static void SaveActs(this IObjectRepository repository, IReadOnlyCollection<Act> upserts, IReadOnlyCollection<Guid> deletes)
        => repository.SaveChanges(new ObjectChanges(upserts, deletes));
}
