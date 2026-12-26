using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class StorageCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-cleanup-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Removes_only_confirmed_copy_and_rejects_replay_after_reimport()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Source("orphan.pdf", "synthetic orphan");
        using (var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer()))
        {
            var stored = session.Files.Import(source, location.Folder);
            string common = session.Files.Resolve(session.Library.Folder, session.Files.Import(source, session.Library.Folder).RelativePath)!;
            string orphan = session.Files.Resolve(location.Folder, stored.RelativePath)!;
            string unknown = Path.Combine(location.FilesFolder, "unknown.pdf");
            File.WriteAllText(unknown, "unknown");
            var report = FileDependencies.Inspect(session);
            var candidate = Assert.Single(report.Files, f => f.SafeToRemove).File;
            if (!OperatingSystem.IsWindows())
            {
                Assert.False(StorageCleanup.IsSupported(session));
                Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [candidate]));
                Assert.True(File.Exists(orphan));
                return;
            }
            var rejected = Assert.Single(report.Files, f => f.UnknownOrigin).File;
            Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [candidate, rejected]));
            Assert.True(File.Exists(orphan));
            var result = StorageCleanup.Execute(session, [candidate, candidate]);
            Assert.True(Assert.Single(result.Files).Removed);
            Assert.Equal(new FileInfo(source).Length, result.RemovedBytes);
            Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(unknown));
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(common));
            Assert.Equal("Completed", Assert.Single(((IStorageOperations)session.Files).ReadOperations(location.Folder), o => o.Kind == "cleanup").State);
            Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [candidate]));
            session.Files.Import(source, location.Folder);
            Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [candidate]));
            Assert.True(File.Exists(orphan));
        }
        using var reopened = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        Assert.Equal("Synthetic", reopened.Catalog.Site.Name);
    }

    [Theory]
    [InlineData("Prepared")]
    [InlineData("Quarantined")]
    [InlineData("Deleting")]
    public void Restart_preserves_bytes_if_removal_was_interrupted_before_disposition(string state)
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Source("original.pdf", "recoverable copy");
        var files = new FileSystemDocumentFiles(point =>
        {
            if (point == "cleanup:" + state) throw new IOException("interrupted");
        });
        string original;
        using (var session = ObjectSession.Open(new TestWorkspace(workspace, files), location, new AosrDocumentRenderer()))
        {
            var stored = files.Import(source, location.Folder);
            original = files.Resolve(location.Folder, stored.RelativePath)!;
            var selected = Assert.Single(FileDependencies.Inspect(session).Files, f => f.SafeToRemove).File;
            if (!OperatingSystem.IsWindows())
            {
                Assert.False(StorageCleanup.IsSupported(session));
                Assert.True(File.Exists(original));
                return;
            }
            Assert.False(Assert.Single(StorageCleanup.Execute(session, [selected]).Files).Removed);
            var op = Assert.Single(files.ReadOperations(location.Folder), o => o.Kind == "cleanup");
            Assert.Equal(state, op.State);
            var report = FileDependencies.Inspect(session);
            Assert.False(report.Complete);
            Assert.Equal(1, report.Statistics!.PendingOperations);
        }
        for (int i = 0; i < 2; i++)
        {
            using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
            Assert.Equal("recoverable copy", File.ReadAllText(original));
            var cleanup = Assert.Single(((IStorageOperations)session.Files).ReadOperations(location.Folder), o => o.Kind == "cleanup");
            Assert.Equal("Completed", cleanup.State);
        }
    }

    [Fact]
    public void Recovery_preserves_both_files_when_original_path_is_occupied()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        string source = Source("original.pdf", "original copy");
        var files = new FileSystemDocumentFiles(point =>
        {
            if (point == "cleanup:Quarantined") throw new IOException("interrupted");
        });
        string original;
        string quarantine;
        using (var session = ObjectSession.Open(new TestWorkspace(workspace, files), location, new AosrDocumentRenderer()))
        {
            var stored = files.Import(source, location.Folder);
            original = files.Resolve(location.Folder, stored.RelativePath)!;
            if (!OperatingSystem.IsWindows())
            {
                Assert.False(StorageCleanup.IsSupported(session));
                Assert.True(File.Exists(original));
                return;
            }
            var selected = Assert.Single(FileDependencies.Inspect(session).Files, f => f.SafeToRemove).File;
            Assert.False(Assert.Single(StorageCleanup.Execute(session, [selected]).Files).Removed);
            var operation = Assert.Single(files.ReadOperations(location.Folder), o => o.Kind == "cleanup");
            quarantine = StoragePath.Require(location.Folder, SnapshotJson.Read<PendingCleanup>(operation.Payload).Quarantine);
            File.WriteAllText(original, "new occupant");
        }
        using var reopened = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        Assert.Equal("new occupant", File.ReadAllText(original));
        Assert.Equal("original copy", File.ReadAllText(quarantine));
        Assert.Contains(FileDependencies.Inspect(reopened).Blockers, message => message.Contains("Обе копии сохранены"));
    }

    [Fact]
    public void Recheck_blocks_new_references_corruption_and_unfinished_operations()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var copied = session.Files.Import(Source("orphan.pdf", "orphan bytes"), location.Folder);
        var selected = Assert.Single(FileDependencies.Inspect(session).Files, file => file.SafeToRemove).File;
        string path = session.Files.Resolve(location.Folder, copied.RelativePath)!;

        File.WriteAllText(path, "corrupt");
        Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [selected]));
        Assert.Equal("corrupt", File.ReadAllText(path));
        File.WriteAllText(path, "orphan bytes");

        var operations = (IStorageOperations)session.Files;
        var pending = new StorageOperation(Guid.NewGuid(), "kit", "Building", Path.Combine("generated", "acts", ".partial"), DateTimeOffset.UtcNow);
        operations.WriteOperation(location.Folder, pending);
        Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [selected]));
        Assert.True(File.Exists(path));
        operations.WriteOperation(location.Folder, pending with { State = "Completed",
            Payload = SnapshotJson.Write(new DocSet.Application.Generation.PendingKit("generated", "generated", [], null, [])) });

        var doc = new SupportingDocument { ObjectId = session.Catalog.Site.Id, Title = "New reference", FilePath = copied.RelativePath, FileHash = copied.Hash };
        session.Catalog.AddSupportingDocument(doc);
        session.Repository.SaveChanges(new([], [], session.Catalog));
        Assert.True(FileDependencies.Inspect(session).Complete);
        Assert.Throws<InvalidOperationException>(() => StorageCleanup.Execute(session, [selected]));
        Assert.Equal("orphan bytes", File.ReadAllText(path));
        Assert.DoesNotContain(operations.ReadOperations(location.Folder), o => o.Kind == "cleanup");
    }

    private string Source(string name, string text)
    {
        string file = Path.Combine(_root, name);
        File.WriteAllText(file, text);
        return file;
    }

    private sealed class TestWorkspace(FileSystemObjectWorkspace workspace, IDocumentFiles files) : IObjectWorkspace
    {
        public string Root => workspace.Root;
        public IDocumentFiles Files => files;
        public IReadOnlyList<ObjectLocation> ListObjects() => workspace.ListObjects();
        public ObjectLocation CreateObjectFolder(string name) => workspace.CreateObjectFolder(name);
        public ObjectLocation? TryLocate(string folder) => workspace.TryLocate(folder);
        public IObjectRepository Open(ObjectLocation location) => workspace.Open(location);
        public ISharedLibrary OpenLibrary() => workspace.OpenLibrary();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
