using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;

namespace DocSet.Integration.Tests;

/// <summary>
/// БД объекта, созданная Фазой 1C (схема 1: материал принадлежит объекту, исключённые документы, НТД в объекте),
/// открывается Фазой 1D без потери данных: материал → карточка общей библиотеки + материал объекта, выбор документов
/// акта = все минус исключённые, РД — в п. 2 и п. 6, НТД — в общую библиотеку.
/// </summary>
public sealed class MigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-1d-migration-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Old_Object_Requires_Explicit_Copy_Upgrade_And_Open_Does_Not_Publish_Snapshots()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = workspace.CreateObjectFolder("Объект 1C");
        string db = FileSystemObjectWorkspace.DatabasePath(location);
        Guid site = Guid.NewGuid(), material = Guid.NewGuid(), d1 = Guid.NewGuid(), d2 = Guid.NewGuid(), objectDoc = Guid.NewGuid(), act = Guid.NewGuid(), rd = Guid.NewGuid(), ntd = Guid.NewGuid();
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            Run(c, SqliteSchema.Steps[0] + "PRAGMA user_version = 1;");
            Run(c, $"""
                INSERT INTO object_site VALUES ('{site}', 'Объект', 'г. Тест', NULL, NULL, NULL, '{"{"}{"}"}', '2026-01-01T00:00:00+00:00');
                INSERT INTO material VALUES ('{material}', '{site}', 7, 'Кат', 'Сифон');
                INSERT INTO material_document VALUES ('{d1}', '{material}', 0, 'Паспорт', 'б/н', 'б/д', NULL, '');
                INSERT INTO material_document VALUES ('{d2}', '{material}', 1, 'Сертификат', 'RU.1', '01.01.2026', 2, '');
                INSERT INTO design_document VALUES ('{rd}', '{site}', 1, 'Р1', '1-2', 'ООО «П»');
                INSERT INTO normative_document VALUES ('{ntd}', 'СП 999.1', 'Старая редакция');
                INSERT INTO act (id, object_id, legacy_id, sort_order, act_type, number_base, number_suffix, work_name, level1, level2, level3, elevation, axes,
                    quantity, unit, production_conditions, next_works, start_date, end_date, act_date, copies, additional_info, manual_appendices, note, status,
                    marked_for_generation, updated_at)
                    VALUES ('{act}', '{site}', 1, 1, 'АОСР', 1, '', 'Монтаж', '', '', '', '', '', NULL, '', '', '', NULL, NULL, NULL, '', '', '', '', 0, 0, '2026-01-01T00:00:00+00:00');
                INSERT INTO act_material VALUES ('{act}', '{material}', 0);
                INSERT INTO act_material_excluded_document VALUES ('{act}', '{material}', '{d1}');
                INSERT INTO act_design_document VALUES ('{act}', '{rd}', 0);
                INSERT INTO act_normative_ref VALUES ('{act}', 0, '{ntd}', 'СП 999.1 Старая редакция');
                """);
            var oldSteps = SqliteSchema.Steps.TakeWhile(step => !step.Contains("CREATE TABLE material_document_new", StringComparison.Ordinal)).ToArray();
            SqliteSchema.Upgrade(c, oldSteps, "тестовой базы");
            Run(c, $"""
                INSERT INTO material_document (id, material_id, object_material_id, sort_order, kind, number, date_text, sheet_count, issuer)
                    VALUES ('{objectDoc}', '{material}', '{material}', 2, 'Паспорт партии', '2', 'б/д', 1, '');
                INSERT INTO act_material_document VALUES ('{act}', '{material}', '{objectDoc}');
                """);
        }

        byte[] before = File.ReadAllBytes(db);
        var error = Assert.Throws<InvalidOperationException>(() => ObjectSession.Open(workspace, location, new Documents.Aosr.AosrDocumentRenderer()));
        Assert.Contains("миграции", error.Message);
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.False(Directory.Exists(workspace.LibraryFolder));

        string originalRoot = workspace.Root;
        string upgradedRoot = Path.Combine(originalRoot, "..", Path.GetFileName(originalRoot) + "-copy");
        Assert.Throws<InvalidOperationException>(() => WorkspaceUpgrade.CreateUpgradedCopy(originalRoot, Path.Combine(originalRoot, "Вложенная копия")));
        Directory.CreateDirectory(location.FilesFolder);
        File.WriteAllText(Path.Combine(location.FilesFolder, "Вложение.txt"), "Тестовый файл объекта");
        WorkspaceUpgrade.CreateUpgradedCopy(originalRoot, upgradedRoot);
        workspace = new FileSystemObjectWorkspace(upgradedRoot);
        location = Assert.Single(workspace.ListObjects());
        string copy = FileSystemObjectWorkspace.DatabasePath(location);
        Assert.Equal("Тестовый файл объекта", File.ReadAllText(Path.Combine(location.FilesFolder, "Вложение.txt")));
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.False(Directory.Exists(Path.Combine(originalRoot, "_library")));
        using (var repo = new SqliteObjectRepository(copy))
        {
            Assert.Equal(SqliteSchema.CurrentVersion, repo.SchemaVersion);
        }

        Guid[] originalNormative;
        using (var initialLibrary = workspace.OpenLibrary()) originalNormative = initialLibrary.Load().Normative.Select(n => n.Id).ToArray();
        using var session = ObjectSession.Open(workspace, location, new Documents.Aosr.AosrDocumentRenderer());
        Assert.Equal(0, session.RestoredToLibrary); // открытие не публикует снимки без команды
        var om = Assert.Single(session.Catalog.ObjectMaterials);
        Assert.Equal(material, om.MaterialId);
        Assert.Equal(7, om.LegacyId);
        Assert.Equal("Сифон", session.Catalog.ObjectNameOf(om));
        var loaded = Assert.Single(session.InitialActs);
        Assert.Equal(new[] { d2, objectDoc }.Order(), loaded.Materials[0].DocumentIds.Order());
        Assert.Equal(objectDoc, Assert.Single(om.Documents).Id);
        Assert.Equal([new Domain.Acts.ActDesignRef(rd, true, true)], loaded.DesignRefs);
        Assert.Equal("СП 999.1 Старая редакция", loaded.NormativeRefs[0].Text); // старая редакция НТД не потеряна
        Assert.NotNull(session.Catalog.NormativeDocument(ntd));

        using var library = new SqliteLibrary(workspace.LibraryFolder);
        var snapshot = library.Load();
        Assert.DoesNotContain(snapshot.Materials, m => m.Id == material);
        Assert.DoesNotContain(snapshot.Normative, n => n.Id == ntd);
        Assert.Equal(originalNormative, snapshot.Normative.Select(n => n.Id));
    }

    [Fact]
    public void Previous_object_and_library_schemas_upgrade_only_on_the_new_workspace_copy()
    {
        string original = Path.Combine(_root, "Original");
        string upgraded = Path.Combine(_root, "Upgraded");
        var workspace = new FileSystemObjectWorkspace(original);
        var location = workspace.CreateObjectFolder("Объект");
        string objectDb = FileSystemObjectWorkspace.DatabasePath(location);
        Directory.CreateDirectory(workspace.LibraryFolder);
        string libraryDb = Path.Combine(workspace.LibraryFolder, SqliteLibrary.FileName);

        using (var connection = new SqliteConnection($"Data Source={objectDb};Pooling=False"))
        {
            connection.Open();
            SqliteSchema.Upgrade(connection, SqliteSchema.Steps.SkipLast(1).ToArray(), "тестовой базы");
        }
        using (var connection = new SqliteConnection($"Data Source={libraryDb};Pooling=False"))
        {
            connection.Open();
            SqliteSchema.Upgrade(connection, SqliteLibrary.Steps.SkipLast(1).ToArray(), "тестовой библиотеки");
            Run(connection, $"INSERT INTO material VALUES ('{Guid.NewGuid()}', '', 'Синтетический материал', '', '', '', '', 0, '2026-01-01T00:00:00+00:00');");
        }

        byte[] originalObject = File.ReadAllBytes(objectDb);
        byte[] originalLibrary = File.ReadAllBytes(libraryDb);
        Assert.Throws<InvalidOperationException>(() => workspace.Open(location));
        Assert.Throws<InvalidOperationException>(() => workspace.OpenLibrary());
        WorkspaceUpgrade.CreateUpgradedCopy(original, upgraded);

        var copy = new FileSystemObjectWorkspace(upgraded);
        using var library = copy.OpenLibrary();
        Assert.Equal("Синтетический материал", Assert.Single(library.Load().Materials).Name);
        using var repository = (SqliteObjectRepository)copy.Open(Assert.Single(copy.ListObjects()));
        Assert.Equal(SqliteSchema.CurrentVersion, repository.SchemaVersion);
        Assert.Equal(originalObject, File.ReadAllBytes(objectDb));
        Assert.Equal(originalLibrary, File.ReadAllBytes(libraryDb));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(999)]
    public void IncompatibleLibraryIsLeftUntouched(int version)
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        Directory.CreateDirectory(workspace.LibraryFolder);
        string db = Path.Combine(workspace.LibraryFolder, SqliteLibrary.FileName);
        using (var connection = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            connection.Open();
            Run(connection, $"CREATE TABLE original(id INTEGER); PRAGMA user_version={version};");
        }
        var before = File.ReadAllBytes(db);
        var error = Assert.Throws<InvalidOperationException>(() => workspace.OpenLibrary());
        Assert.Contains("Несовместимая схема", error.Message);
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.Single(Directory.GetFiles(workspace.LibraryFolder));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            if (Directory.Exists(_root + "-copy")) Directory.Delete(_root + "-copy", recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
