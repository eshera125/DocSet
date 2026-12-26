using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Workspace;
using DocSet.Infrastructure.Sqlite;

namespace DocSet.FileStorage.Contracts.Tests;

/// <summary>ADR 0003: положительные требования, без Skip и без инверсии Assert ради PASS.</summary>
public sealed class FileStorageContractTests
{
    [Theory]
    [Trait("Probe", "P02")]
    [InlineData("../outside.pdf")]
    [InlineData("..\\outside.pdf")]
    [InlineData("nested/../../outside.pdf")]
    public void P02_Resolve_DoesNotReturnAPathOutsideStore(string relative)
    {
        using var f = new StorageFixture();
        AssertRejected(f, relative);
    }

    [Theory]
    [Trait("Probe", "P02")]
    [InlineData(@"\\server\share\file.pdf")]
    [InlineData(@"\\?\C:\file.pdf")]
    [InlineData(@"C:drive-relative.pdf")]
    [InlineData("files/file.pdf:stream")]
    [InlineData("files/CON.pdf")]
    [InlineData("files/.. /file.pdf")]
    public void P02_WindowsPathFormsAreRejected(string path)
    {
        using var f = new StorageFixture();
        AssertRejected(f, path);
    }

    [Fact]
    [Trait("Probe", "P03")]
    public void P03_InboxSourceGetsAnIndependentCopyAndDamagedDestinationIsPreserved()
    {
        using var f = new StorageFixture();
        string inbox = Path.Combine(f.ObjectFolder, "inbox.pdf");
        File.WriteAllText(inbox, "first");
        var first = f.Files.Import(inbox, f.ObjectFolder);
        string stored = f.Files.Resolve(f.ObjectFolder, first.RelativePath)!;
        Assert.NotEqual(inbox, stored);
        File.WriteAllText(inbox, "second");
        var second = f.Files.Import(inbox, f.ObjectFolder);
        Assert.NotEqual(first.RelativePath, second.RelativePath);
        Assert.Equal("first", File.ReadAllText(stored));
        File.WriteAllText(stored, "damaged");
        var error = Assert.Throws<IOException>(() => f.Files.Import(f.Source("inbox.pdf", "first"), f.ObjectFolder));
        Assert.Contains("SHA-256", error.Message);
        Assert.Equal("damaged", File.ReadAllText(stored));
        Assert.Equal("second", File.ReadAllText(inbox));
        Assert.Equal("second", File.ReadAllText(f.Files.Resolve(f.ObjectFolder, second.RelativePath)!));
    }

    [Fact]
    [Trait("Probe", "P03")]
    public async Task P03_ConcurrentImportsPublishOnlyOneCompleteFile()
    {
        using var f = new StorageFixture();
        string input = f.Source("общий.pdf", new string('a', 128000));
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => f.Files.Import(input, f.ObjectFolder))));
        var stored = Assert.Single(results.Distinct());
        Assert.Equal(f.Files.Hash(input), f.Files.Hash(f.Files.Resolve(f.ObjectFolder, stored.RelativePath)!));
        Assert.Single(Directory.GetFiles(Path.Combine(f.ObjectFolder, "files"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    [Trait("Probe", "P02")]
    public void P02_Resolve_RejectsAbsolutePathsEvenInsideStore()
    {
        using var f = new StorageFixture();
        AssertRejected(f, Path.Combine(f.ObjectFolder, "file.pdf"));
    }

    [Fact]
    [Trait("Probe", "P02")]
    public void P02_Resolve_StillAllowsValidRelativePaths()
    {
        using var f = new StorageFixture();
        var file = f.Files.Import(f.Source("русское имя.pdf", "v1"), f.ObjectFolder);
        Assert.Equal(file.Hash, f.Files.Hash(Assert.IsType<string>(f.Files.Resolve(f.ObjectFolder, file.RelativePath))));
    }

    private static void AssertRejected(StorageFixture f, string path)
    {
        string? resolved = null;
        var error = Record.Exception(() => resolved = f.Files.Resolve(f.ObjectFolder, path));
        // Контракт допускает отказ через null либо явную ошибку входного пути; другие исключения — дефект.
        if (error is not null)
            Assert.True(error is ArgumentException or InvalidOperationException, $"Неожиданный тип ошибки: {error.GetType().Name}");
        else
            Assert.Null(resolved);
    }

    [Theory]
    [Trait("Probe", "P04")]
    [InlineData("attach")]
    [InlineData("replace")]
    [InlineData("detach")]
    public void P04_FileOperation_UndoRedo_RestoresPathHashBytesAndActSelections(string operation)
    {
        using var f = new StorageFixture();
        var act = f.NewAct(1);
        if (operation != "attach")
            f.Data.AttachFile(f.Document, f.Source("old.pdf", "v1"));
        var before = (f.Document.FilePath, f.Document.FileHash);
        string graph = StorageFixture.Graph(act);
        f.Data.ObjectDocuments.History.Clear();

        if (operation == "detach") f.Data.DetachFile(f.Document);
        else f.Data.AttachFile(f.Document, f.Source("new.pdf", "v2"));
        var after = (f.Document.FilePath, f.Document.FileHash);
        Assert.NotEqual(before, after);

        Assert.True(f.Data.ObjectDocuments.Undo(), "Файловая операция должна входить в Undo");
        Assert.Equal(before, (f.Document.FilePath, f.Document.FileHash));
        if (before.FileHash is { } oldHash) f.AssertBytes(f.Document, oldHash);
        Assert.Equal(graph, StorageFixture.Graph(act));
        Assert.True(f.Data.ObjectDocuments.Redo());
        Assert.Equal(after, (f.Document.FilePath, f.Document.FileHash));
        if (after.FileHash is { } newHash) f.AssertBytes(f.Document, newHash);
        Assert.Equal(graph, StorageFixture.Graph(act));
    }

    [Fact]
    [Trait("Probe", "P05")]
    public void P05_DeleteDocument_SwitchMaterial_UndoRestoresOriginalContext()
    {
        using var f = new StorageFixture();
        f.Data.AttachFile(f.Document, f.Source("passport.pdf", "v1"));
        string hash = f.Document.FileHash!;
        var act = f.NewAct(1);
        string graph = StorageFixture.Graph(act);
        var other = f.Data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = f.Catalog.Site.Id, DisplayName = "Other" }).Item;
        f.Data.ObjectDocuments.DeleteRows([f.Data.ObjectDocuments.RowOf(f.Document)!]);
        Assert.True(f.Data.ObjectDocuments.History.CanUndo);
        f.Data.SelectObjectMaterial(other);
        f.Data.SelectObjectMaterial(f.Material);

        Assert.True(f.Data.ObjectDocuments.Undo(), "Смена выбора не должна терять Undo исходного материала");
        Assert.Equal(f.Document.Id, Assert.Single(f.Material.Documents).Id);
        Assert.Empty(other.Documents);
        Assert.Equal(graph, StorageFixture.Graph(act));
        f.AssertBytes(f.Material.Documents.Single(), hash);
    }

    [Fact]
    [Trait("Probe", "P06")]
    public void P06_DeleteMaterial_Save_Undo_Save_ReopenRestoresAllActLinks()
    {
        using var f = new StorageFixture();
        f.Data.AttachFile(f.Document, f.Source("passport.pdf", "v1"));
        string hash = f.Document.FileHash!;
        f.NewAct(1);
        var second = f.NewAct(2);
        second.Materials.Single().DocumentIds.Clear(); // разные наборы документов в актах
        second.Materials.Single().DisplayNameOverride = "Name for second act";
        var unrelated = new Act { ObjectId = f.Catalog.Site.Id, NumberBase = 3, SortOrder = 3, WorkName = "Other" };
        f.Acts.Add(unrelated);
        f.Save();
        var graphs = f.Acts.Select(StorageFixture.Graph).ToArray();
        f.Data.ObjectMaterials.DeleteRows([f.Data.ObjectMaterials.RowOf(f.Material)!]);
        f.Save();
        Assert.All(f.Repository.LoadActs(), a => Assert.Empty(a.Materials));

        Assert.True(f.Data.ObjectMaterials.Undo());
        Assert.Equal(graphs, f.Acts.Select(StorageFixture.Graph));
        f.Save();
        f.Repository.Dispose();
        using var reopened = new SqliteObjectRepository(Path.Combine(f.ObjectFolder, "object.docset"));
        Assert.Equal(graphs, reopened.LoadActs().Select(StorageFixture.Graph));
        var loaded = reopened.LoadCatalog();
        var restored = Assert.Single(loaded.ObjectMaterials);
        Assert.Equal(f.Material.Id, restored.Id);
        Assert.Equal(f.Document.Id, Assert.Single(restored.Documents).Id);
        f.AssertBytes(restored.Documents.Single(), hash);
    }

    [Fact]
    [Trait("Probe", "P07")]
    public void P07_DeleteScheme_Save_Undo_Save_ReopenRestoresOrderedLinksOfBothActs()
    {
        using var f = new StorageFixture();
        var scheme = f.Data.Schemes.Editor.AddRow();
        f.Data.AttachFile(scheme.Document, f.Source("scheme.pdf", "scheme"));
        var other = f.Data.Schemes.Editor.AddRow();
        var a = f.NewAct(1);
        a.SupportingDocumentIds.AddRange([scheme.DocumentId, other.DocumentId]);
        var b = f.NewAct(2);
        b.SupportingDocumentIds.AddRange([other.DocumentId, scheme.DocumentId]);
        f.Save();
        var graphs = f.Acts.Select(StorageFixture.Graph).ToArray();
        f.Data.Schemes.Editor.DeleteRows([scheme]);
        f.Save();
        Assert.All(f.Repository.LoadActs(), act => Assert.DoesNotContain(scheme.DocumentId, act.SupportingDocumentIds));

        Assert.True(f.Data.Schemes.Editor.Undo());
        Assert.Equal(graphs, f.Acts.Select(StorageFixture.Graph));
        f.Save();
        f.Repository.Dispose();
        using var reopened = new SqliteObjectRepository(Path.Combine(f.ObjectFolder, "object.docset"));
        Assert.Equal(graphs, reopened.LoadActs().Select(StorageFixture.Graph));
        var restored = reopened.LoadCatalog().SupportingDocument(scheme.DocumentId)!;
        Assert.NotNull(restored);
        Assert.Equal(scheme.Document.FileHash, f.Files.Hash(f.Data.FullPath(restored.FilePath)!));
    }

    [Fact]
    [Trait("Probe", "P09")]
    public void P09_ExternalByteChange_IsNotReportedAsAvailable()
    {
        using var f = new StorageFixture();
        string unattached = f.Data.FileState(f.Document);
        f.Data.AttachFile(f.Document, f.Source("passport.pdf", "v1"));
        string hash = f.Document.FileHash!;
        string path = f.Data.FullPath(f.Document)!;
        Assert.Equal("есть", f.Data.FileState(f.Document)); // контроль без подмены
        File.Move(path, path + ".offline");
        string missing = f.Data.FileState(f.Document);
        Assert.Equal("не найден", missing);
        File.Move(path + ".offline", path);
        File.WriteAllText(path, "externally changed");
        Assert.NotEqual(hash, f.Files.Hash(path)); // воспроизведение реально состоялось
        string changed = f.Data.FileState(f.Document);
        Assert.False(string.IsNullOrWhiteSpace(changed));
        Assert.NotEqual("есть", changed);
        Assert.NotEqual(unattached, changed);
        Assert.NotEqual(missing, changed); // подмена не должна маскироваться под отсутствие файла
        Assert.Equal(hash, f.Document.FileHash); // нельзя признать подмену новой исторической версией
    }

    [Fact]
    [Trait("Probe", "P10")]
    public void P10_WholeObjectCopy_WithoutOldLibrary_PreservesSharedBytesIdsAndActLinks()
    {
        using var f = new StorageFixture();
        var workspace = new FileSystemObjectWorkspace(Path.Combine(f.Root, "workspace-a"));
        var location = workspace.CreateObjectFolder("Portable");
        Guid materialId, documentId, actId;
        string hash;
        using (var library = workspace.OpenLibrary())
        {
            var stored = f.Files.Import(f.Source("shared.pdf", "shared version"), library.Folder);
            hash = stored.Hash;
            var card = new Material { Name = "Shared card" };
            card.Documents.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Passport", FilePath = stored.RelativePath, FileHash = hash });
            library.Save(LibraryChanges.Upsert(new LibrarySnapshot([card], [], [], [])));
            var catalog = new ObjectCatalog(f.Catalog.Site, [], [], [], [card], [], [], [], []);
            var acts = new List<Act>();
            var data = new ObjectData(catalog, () => acts, f.Files, location.Folder, library.Folder);
            var material = data.AddToObject(card);
            materialId = material.Id;
            documentId = card.Documents.Single().Id;
            var act = new Act { ObjectId = catalog.Site.Id, NumberBase = 1, WorkName = "Synthetic" };
            act.AddMaterial(materialId, [documentId]);
            actId = act.Id;
            acts.Add(act);
            using var repository = workspace.Open(location);
            repository.ReplaceObject(catalog, acts);
        }

        var destination = new FileSystemObjectWorkspace(Path.Combine(f.Root, "workspace-b"));
        var copy = destination.CreateObjectFolder("Copy");
        // Переносим ВСЮ папку, а не только БД; старый workspace не передаётся в новую сессию.
        foreach (string source in Directory.EnumerateFiles(location.Folder, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy.Folder, Path.GetRelativePath(location.Folder, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        using var session = ObjectSession.Open(destination, copy, new UnusedRenderer());
        var loaded = Assert.Single(session.Catalog.ObjectMaterials);
        Assert.Equal(materialId, loaded.Id);
        var document = Assert.Single(session.Catalog.DocumentsOf(loaded));
        Assert.Equal(documentId, document.Id);
        var actRef = Assert.Single(Assert.Single(session.InitialActs).Materials);
        Assert.Equal(actId, Assert.Single(session.InitialActs).Id);
        Assert.Equal(materialId, actRef.ObjectMaterialId);
        Assert.Equal([documentId], actRef.DocumentIds);
        var copiedData = new ObjectData(session.Catalog, () => session.InitialActs, f.Files, copy.Folder, session.Library.Folder);
        string path = Assert.IsType<string>(copiedData.FullPath(document));
        Assert.True(File.Exists(path), "Папка объекта должна содержать байты Shared-снимка без прежней библиотеки");
        Assert.StartsWith(Path.GetFullPath(copy.Folder) + Path.DirectorySeparatorChar, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(hash, f.Files.Hash(path));
    }

    [Fact]
    [Trait("Probe", "P11")]
    public void P11_NewDesignRevision_UndoRedoRestoresPointerAndPinnedActRefs()
    {
        using var f = new StorageFixture();
        var old = f.Data.Design.Add(new DesignDocument { ObjectId = f.Catalog.Site.Id, Code = "RD-1", Revision = "1" }).Item;
        f.Data.AttachFile(old, f.Source("rd.pdf", "revision 1"));
        var a = f.NewAct(1);
        a.DesignRefs.Add(new ActDesignRef(old.Id, InPoint2: true, InPoint6: false));
        var b = f.NewAct(2);
        b.DesignRefs.Add(new ActDesignRef(old.Id, InPoint2: false, InPoint6: true));
        f.Save();
        var graphs = f.Acts.Select(StorageFixture.Graph).ToArray();
        f.Data.Design.History.Clear();

        var next = f.Data.NewDesignRevision(old, "2");
        Assert.Equal(next.Id, old.SupersededById);
        Assert.True(f.Data.Design.Undo());
        Assert.Null(f.Catalog.DesignDocument(next.Id));
        Assert.Null(old.SupersededById);
        Assert.Equal(graphs, f.Acts.Select(StorageFixture.Graph));
        Assert.True(f.Data.Design.Redo());
        Assert.Equal(next.Id, old.SupersededById);
        Assert.NotNull(f.Catalog.DesignDocument(next.Id));
        f.Save();
        f.Repository.Dispose();
        using var reopened = new SqliteObjectRepository(Path.Combine(f.ObjectFolder, "object.docset"));
        Assert.Equal(graphs, reopened.LoadActs().Select(StorageFixture.Graph));
        var loaded = reopened.LoadCatalog().DesignDocument(old.Id)!;
        Assert.Equal(next.Id, loaded.SupersededById);
        Assert.Equal(old.FileHash, f.Files.Hash(f.Data.FullPath(loaded.FilePath)!));
    }
}
