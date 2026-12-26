using System.Diagnostics;
using System.Text;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class FoundationBTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-foundation-b-" + Guid.NewGuid().ToString("N"));
    private static readonly LibraryChanges NoLibraryChanges = LibraryChanges.Upsert(LibrarySnapshot.Empty);

    [Fact]
    public void Second_editing_session_cannot_overwrite_the_saved_object()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        Guid document;
        using (var first = Open(workspace, location))
        {
            Assert.ThrowsAny<InvalidOperationException>(() => Open(workspace, location).Dispose());
            var scheme = new SupportingDocument { ObjectId = first.Catalog.Site.Id, Title = "Synthetic scheme" };
            document = scheme.Id;
            first.Catalog.AddSupportingDocument(scheme);
            first.Save(NoLibraryChanges, new([], [], first.Catalog));
        }
        using var reopened = Open(workspace, location);
        Assert.NotNull(reopened.Catalog.SupportingDocument(document));
    }

    [Fact]
    public async Task Separate_process_excludes_alternate_path_until_it_is_killed()
    {
        var workspace = new FileSystemObjectWorkspace(Path.Combine(_root, "workspace"));
        var external = new FileSystemObjectWorkspace(Path.Combine(_root, "external"));
        var a = ObjectSetup.Create(external, "A", "", null);
        var b = ObjectSetup.Create(workspace, "B", "", null);
        var alias = a with { Folder = Path.Combine(a.Folder, "..", Path.GetFileName(a.Folder), ".") };
        using var holder = StartEditingProcess(workspace, a);
        try
        {
            Assert.Equal("OPEN", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.ThrowsAny<InvalidOperationException>(() => Open(workspace, alias).Dispose());
            using var challenger = StartEditingProcess(external, alias);
            try
            {
                Assert.StartsWith("FAILED Рабочая база уже открыта", await challenger.StandardOutput.ReadLineAsync()
                    .WaitAsync(TimeSpan.FromSeconds(30)));
                await challenger.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, challenger.ExitCode);
            }
            finally { if (!challenger.HasExited) challenger.Kill(); }

            using var independent = Open(workspace, b);
            independent.Catalog.Site.Address = "Different database";
            independent.Save(NoLibraryChanges, new([], [], independent.Catalog));
        }
        finally
        {
            if (!holder.HasExited) holder.Kill();
            await holder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        using var recovered = await OpenAfterEditorExit(holder, workspace, alias);
        Assert.Equal(a.ObjectId, recovered.Catalog.Site.Id);
    }

    internal static async Task<ObjectSession> OpenAfterEditorExit(Process editor,
        FileSystemObjectWorkspace workspace, ObjectLocation location)
    {
        Assert.True(editor.HasExited);
        // Windows can signal process exit before it has unlocked an abandoned byte range.
        const int lockViolation = unchecked((int)0x80070021);
        string databasePath = FileSystemObjectWorkspace.DatabasePath(location);
        long startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return Open(workspace, location);
            }
            catch (InvalidOperationException error) when (OperatingSystem.IsWindows() &&
                error.InnerException is IOException { HResult: lockViolation } &&
                error.Message.EndsWith(" " + databasePath, StringComparison.Ordinal) &&
                Stopwatch.GetElapsedTime(startedAt) < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(40);
            }
        }
    }

    private static Process StartEditingProcess(FileSystemObjectWorkspace workspace, ObjectLocation location)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (string arg in new[] { typeof(EditingProcess).Assembly.Location, "--editing-process", workspace.Root, location.Folder })
            start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    [Fact]
    public void Stale_library_change_cannot_replace_another_objects_material()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "A", "", null);
        var b = ObjectSetup.Create(workspace, "B", "", null);
        var material = new Material { Name = "Original" };
        using (var library = workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([material], [], [], [])));

        using var first = Open(workspace, a);
        using var stale = Open(workspace, b);
        var edited = first.Catalog.Material(material.Id)!;
        edited.Name = "First";
        first.Save(LibraryChanges.Upsert(new([edited], [], [], [])), new([], [], first.Catalog));
        var conflicting = stale.Catalog.Material(material.Id)!;
        conflicting.Name = "Second";
        Assert.ThrowsAny<InvalidOperationException>(() =>
            stale.Save(LibraryChanges.Upsert(new([conflicting], [], [], [])), new([], [], stale.Catalog)));
        Assert.Equal("Second", conflicting.Name);
        Assert.Equal("First", Assert.Single(stale.Library.Load().Materials).Name);
    }

    [Fact]
    public void Unsaved_shared_file_edit_does_not_replace_the_committed_version()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "A", "", null);
        var b = ObjectSetup.Create(workspace, "B", "", null);
        var material = new Material { Name = "Original" };
        var document = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Synthetic" };
        material.Documents.Add(document);
        using (var library = workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([material], [], [], [])));

        using var first = Open(workspace, a);
        using var stale = Open(workspace, b);
        string firstFile = Path.Combine(_root, "first.pdf");
        string staleFile = Path.Combine(_root, "second.pdf");
        File.WriteAllText(firstFile, "first file");
        File.WriteAllText(staleFile, "stale file");
        var firstData = new ObjectData(first.Catalog, () => [], first.Files, a.Folder, first.Library.Folder);
        var staleData = new ObjectData(stale.Catalog, () => [], stale.Files, b.Folder, stale.Library.Folder);
        firstData.AttachFile(Assert.Single(first.Catalog.Material(material.Id)!.Documents), firstFile);
        first.Save(firstData.CollectLibraryChanges(), new([], [], first.Catalog));
        var versions = (IVersionedDocumentFiles)first.Files;
        var committed = Assert.Single(versions.Inventory(first.Library.Folder).Links);

        var secondDoc = Assert.Single(stale.Catalog.Material(material.Id)!.Documents);
        staleData.AttachFile(secondDoc, staleFile);
        Assert.Equal(committed, Assert.Single(versions.Inventory(first.Library.Folder).Links));
        Assert.ThrowsAny<InvalidOperationException>(() => stale.Save(staleData.CollectLibraryChanges(), new([], [], stale.Catalog)));
        Assert.Equal(committed, Assert.Single(versions.Inventory(first.Library.Folder).Links));
        Assert.Equal(stale.Files.Hash(staleFile), secondDoc.FileHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pinned_input_does_not_authorize_new_release_of_deleted_or_cancelled_act(bool delete)
    {
        var (workspace, location) = CreateWithTemplates();
        using var session = Open(workspace, location);
        var act = SaveAct(session);
        var existing = session.Generation.Generate(act.Id);
        act.Status = ActStatus.Cancelled;
        session.Repository.SaveActs(delete ? [] : [act], delete ? [act.Id] : []);

        Assert.False(session.Generation.PlanBatch([act.Id]).Acts.Single().CanDraft);
        Assert.ThrowsAny<InvalidOperationException>(() => session.Generation.Generate(act.Id));
        Assert.Equal(existing.Artifact.OutputHash, session.Files.Hash(existing.FullPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Batch_rejects_a_plan_whose_live_act_was_deleted_or_revised(bool delete)
    {
        var (workspace, location) = CreateWithTemplates();
        using var session = Open(workspace, location);
        var act = SaveAct(session);
        var original = session.Generation.Generate(act.Id);
        var plan = session.Generation.PlanBatch([act.Id]);
        Assert.True(Assert.Single(plan.Acts).CanDraft);
        act.NumberBase = 2;
        session.Repository.SaveActs(delete ? [] : [act], delete ? [act.Id] : []);

        var result = new BatchGenerationService(session.Generation, session.Files, location)
            .Generate(plan, new(), Path.Combine(_root, "output"), BatchReleaseMode.DraftsAllowed);
        Assert.Equal(BatchActStatus.Failed, Assert.Single(result.Acts).Status);
        Assert.Equal(original.Artifact.OutputHash, session.Files.Hash(original.FullPath));
        Assert.Single(Directory.GetDirectories(location.GeneratedActsFolder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Revision_is_checked_again_after_rendering_and_before_publication(bool delete)
    {
        var (workspace, location) = CreateWithTemplates();
        using var session = Open(workspace, location);
        var act = SaveAct(session);
        var renderer = new RenderHook(() =>
        {
            act.WorkName = "Concurrent change";
            session.Repository.SaveActs(delete ? [] : [act], delete ? [act.Id] : []);
        });
        var generation = new AosrGenerationService(session.Repository, renderer, location, files: session.Files);
        Assert.Throws<SaveConflictException>(() => generation.Generate(act.Id));
        Assert.Empty(session.Repository.LoadGeneratedArtifacts(act.Id));
        Assert.StartsWith(".incomplete-", Path.GetFileName(Assert.Single(Directory.GetDirectories(location.GeneratedActsFolder))));
        Assert.Contains(((IStorageOperations)session.Files).ReadOperations(location.Folder),
            op => op.Kind == "kit" && op.State == "NeedsReview");
    }

    private sealed class RenderHook(Action onRendered) : IAosrDocumentRenderer
    {
        private readonly AosrDocumentRenderer _renderer = new();
        public TemplateCheck ValidateTemplate(string templatePath) => _renderer.ValidateTemplate(templatePath);
        public string ComputeInputHash(Act act, ObjectCatalog catalog, string version) => _renderer.ComputeInputHash(act, catalog, version);
        public AosrRenderResult Render(Act act, ObjectCatalog catalog, string templatePath, string outputPath, DateTimeOffset generatedAt)
        {
            var result = _renderer.Render(act, catalog, templatePath, outputPath, generatedAt);
            onRendered();
            return result;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Conflicting_published_kit_does_not_prevent_reopening(bool legacy)
    {
        var (workspace, location) = CreateWithTemplates();
        using (var session = Open(workspace, location))
        {
            var act = SaveAct(session);
            var failing = new FileSystemDocumentFiles(point =>
            {
                if (point == "kit:Published") throw new IOException("Simulated interruption");
            });
            var generator = new AosrGenerationService(session.Repository, new AosrDocumentRenderer(), location, files: failing);
            Assert.Throws<IOException>(() => generator.Generate(act.Id));
            if (legacy)
            {
                var journal = (IStorageOperations)session.Files;
                var record = Assert.Single(journal.ReadOperations(location.Folder), op => op.Kind == "kit");
                var payload = SnapshotJson.Read<PendingKit>(record.Payload) with { ExpectedRelease = null };
                journal.WriteOperation(location.Folder, record with { Payload = SnapshotJson.Write(payload) });
            }
            session.Repository.SaveActs([], [act.Id]);
        }
        for (int i = 0; i < 2; i++)
        {
            using var session = Open(workspace, location);
            Assert.Empty(session.InitialActs);
            Assert.Single(Directory.GetDirectories(location.GeneratedActsFolder));
            Assert.Single(session.RecoveryIssues);
            Assert.Contains(((IStorageOperations)session.Files).ReadOperations(location.Folder),
                op => op.Kind == "kit" && op.State == "NeedsReview");
        }
    }

    [Fact]
    public void Object_commit_before_completed_checkpoint_is_not_applied_twice()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Test", "", null);
        Guid id;
        DateTimeOffset applied;
        using (var session = Open(workspace, location))
        {
            var act = SaveAct(session);
            id = act.Id;
            act.WorkName = "Edited";
            var failing = new BeforeCheckpointFiles("Completed");
            Assert.Throws<IOException>(() => StorageRecovery.Save(session.Repository, session.Library, failing,
                location.Folder, NoLibraryChanges, new([act], [], null)));
            applied = session.Repository.LoadAct(id)!.UpdatedAt;
        }
        using var reopened = Open(workspace, location);
        Assert.Equal("Edited", reopened.Repository.LoadAct(id)!.WorkName);
        Assert.Equal(applied, reopened.Repository.LoadAct(id)!.UpdatedAt);
    }

    [Theory]
    [InlineData("Prepared", false, false)]
    [InlineData("LibrarySaved", true, false)]
    [InlineData("Completed", true, true)]
    public void Interruption_at_commit_boundaries_keeps_receipts_for_each_committed_store(
        string checkpoint, bool libraryApplied, bool objectApplied)
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Test", "", null);
        var card = new Material { Name = "Remove once" };
        using (var library = workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([card], [], [], [])));
        Guid operation, actId;
        long libraryRevision, objectRevision;
        using (var session = Open(workspace, location))
        {
            var act = SaveAct(session);
            actId = act.Id;
            var other = new Act { ObjectId = act.ObjectId, NumberBase = 2, WorkName = "Remove once" };
            session.Repository.SaveActs([other], []);
            libraryRevision = session.Library.ExpectedRevision;
            objectRevision = session.Repository.ExpectedRevision;
            act.WorkName = "Saved once";
            var changes = new LibraryChanges([], [], [], [], [], [], [], [card.Id]);
            var failing = checkpoint == "Prepared"
                ? (IDocumentFiles)new FileSystemDocumentFiles(point => { if (point == "save:Prepared") throw new IOException("Before library COMMIT"); })
                : new BeforeCheckpointFiles(checkpoint);
            Assert.Throws<IOException>(() => StorageRecovery.Save(session.Repository, session.Library, failing,
                location.Folder, changes, new([act], [other.Id])));
            operation = Assert.Single(((IStorageOperations)session.Files).ReadOperations(location.Folder), op => op.Kind == "save").Id;
            Assert.Equal(libraryApplied, session.Library.HasApplied(operation));
            Assert.Equal(objectApplied, session.Repository.HasApplied(operation));
        }

        DateTimeOffset? firstApplied = null;
        for (int i = 0; i < 3; i++)
        {
            using var reopened = Open(workspace, location);
            Assert.Empty(reopened.RecoveryIssues);
            Assert.True(reopened.Library.HasApplied(operation));
            Assert.True(reopened.Repository.HasApplied(operation));
            Assert.Equal(libraryRevision + 1, reopened.Library.ExpectedRevision);
            Assert.Equal(objectRevision + 1, reopened.Repository.ExpectedRevision);
            Assert.Single(((ILibraryTrash)reopened.Library).LoadTrash());
            Assert.Single(((IObjectTrash)reopened.Repository).LoadTrash());
            var act = Assert.Single(reopened.InitialActs);
            Assert.Equal(actId, act.Id);
            Assert.Equal("Saved once", act.WorkName);
            firstApplied ??= act.UpdatedAt;
            Assert.Equal(firstApplied.Value, act.UpdatedAt);
        }
    }

    [Fact]
    public void Recovery_does_not_reapply_library_commit_after_a_newer_edit()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var a = ObjectSetup.Create(workspace, "A", "", null);
        var b = ObjectSetup.Create(workspace, "B", "", null);
        var card = new Material { Name = "Before" };
        using (var library = workspace.OpenLibrary())
            library.Save(LibraryChanges.Upsert(new([card], [], [], [])));
        using (var first = Open(workspace, a))
        {
            var edited = first.Catalog.Material(card.Id)!;
            edited.Name = "Applied before failure";
            first.Catalog.Site.Address = "Waiting object edit";
            Assert.Throws<IOException>(() => StorageRecovery.Save(first.Repository, first.Library,
                new BeforeCheckpointFiles("LibrarySaved"), a.Folder, LibraryChanges.Upsert(new([edited], [], [], [])),
                new([], [], first.Catalog)));
        }
        using (var next = Open(workspace, b))
        {
            var edited = next.Catalog.Material(card.Id)!;
            edited.Name = "Newer saved edit";
            next.Save(LibraryChanges.Upsert(new([edited], [], [], [])), new([], [], next.Catalog));
        }
        using var recovered = Open(workspace, a);
        Assert.Empty(recovered.RecoveryIssues);
        Assert.Equal("Waiting object edit", recovered.Catalog.Site.Address);
        Assert.Equal("Newer saved edit", recovered.Catalog.Material(card.Id)!.Name);
    }

    [Fact]
    public void A_pending_save_can_be_recovered_after_opening_the_same_external_database_in_a_different_workspace()
    {
        var source = new FileSystemObjectWorkspace(Path.Combine(_root, "source"));
        var destination = new FileSystemObjectWorkspace(Path.Combine(_root, "destination"));
        var location = ObjectSetup.Create(source, "A", "", null);
        using (var original = Open(source, location))
        {
            original.Catalog.Site.Address = "Expected";
            var changes = LibraryChanges.Upsert(new([new Material { Name = "Expected card" }], [], [], []));
            var failing = new FileSystemDocumentFiles(point => { if (point == "save:Prepared") throw new IOException("Interrupted"); });
            Assert.Throws<IOException>(() => StorageRecovery.Save(original.Repository, original.Library, failing,
                location.Folder, changes, new([], [], original.Catalog)));
        }
        using (var elsewhere = Open(destination, location))
        {
            Assert.Contains("другой библиотеке", Assert.Single(elsewhere.RecoveryIssues));
            Assert.Empty(elsewhere.Library.Load().Materials);
            Assert.Equal("", elsewhere.Catalog.Site.Address);
        }
        using var reopened = Open(source, location);
        Assert.Empty(reopened.RecoveryIssues);
        Assert.Equal("Expected", reopened.Catalog.Site.Address);
        Assert.Equal("Expected card", Assert.Single(reopened.Library.Load().Materials).Name);
    }

    [Fact]
    public void An_unreadable_journal_entry_is_preserved_and_the_object_remains_available()
    {
        var (workspace, location) = CreateWithTemplates();
        string journal = Directory.CreateDirectory(Path.Combine(location.Folder, ".operations")).FullName;
        string record = Path.Combine(journal, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(record, "{invalid JSON");
        using var session = Open(workspace, location);
        Assert.Contains(record, Assert.Single(session.RecoveryIssues));
        Assert.Equal("{invalid JSON", File.ReadAllText(record));
        var act = SaveAct(session);
        var generated = session.Generation.Generate(act.Id);
        Assert.Equal(generated.Artifact.OutputHash, session.Files.Hash(generated.FullPath));
    }

    [Fact]
    public void Archive_failure_precedes_working_database_save_and_archive_success_survives_partial_save()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var site = workspace.CreateConstructionSite("Site");
        var a = workspace.SetConstructionSite(ObjectSetup.Create(workspace, "A", "", null), site.Id);
        var control = new SaveFaultWorkspace(workspace);
        Guid revision;
        using (var session = ObjectSession.Open(control, a, new AosrDocumentRenderer()))
        {
            var data = new ObjectData(session.Catalog, () => [], session.Files, a.Folder, session.Library.Folder, session.ConstructionDesign);
            revision = data.Design.Add(new DesignDocument { Code = "A-1" }).Item.Id;
            session.Catalog.Site.Address = "Pending address";
            control.FailArchive = true;
            Assert.Throws<IOException>(() => session.Save(NoLibraryChanges, new([], [], session.Catalog)));
            Assert.Empty(workspace.OpenConstructionDesign(a)!.Load().Documents);
            Assert.Equal("", session.Repository.LoadCatalog().Site.Address);

            control.FailArchive = false;
            control.FailSave = true;
            var partial = Assert.Throws<InvalidOperationException>(() => session.Save(NoLibraryChanges, new([], [], session.Catalog)));
            Assert.Contains("Архив РД уже опубликован", partial.Message);
            Assert.Equal(revision, Assert.Single(workspace.OpenConstructionDesign(a)!.Load().Documents).Id);
            Assert.Equal("", session.Repository.LoadCatalog().Site.Address);
        }
        var published = workspace.OpenConstructionDesign(a)!.Load().Revision;
        using var reopened = Open(workspace, a);
        Assert.Equal(published, workspace.OpenConstructionDesign(a)!.Load().Revision);
        Assert.Equal("Pending address", reopened.Catalog.Site.Address);
        Assert.Equal(revision, Assert.Single(reopened.Catalog.DesignChoices).Id);
    }

    private sealed class SaveFaultWorkspace(FileSystemObjectWorkspace workspace) : IObjectWorkspace
    {
        public bool FailArchive { get; set; }
        public bool FailSave { get; set; }
        public string Root => workspace.Root;
        public IDocumentFiles Files => new FileSystemDocumentFiles(point =>
        {
            if (FailSave && point == "save:Prepared") throw new IOException("After archive publication");
        });
        public IReadOnlyList<ObjectLocation> ListObjects() => workspace.ListObjects();
        public ObjectLocation CreateObjectFolder(string name) => workspace.CreateObjectFolder(name);
        public ObjectLocation? TryLocate(string folder) => workspace.TryLocate(folder);
        public IObjectRepository Open(ObjectLocation location) => workspace.Open(location);
        public ISharedLibrary OpenLibrary() => workspace.OpenLibrary();
        public IConstructionDesignArchive OpenConstructionDesign(ObjectLocation location) =>
            new FaultArchive(workspace.OpenConstructionDesign(location)!, () => FailArchive);

        private sealed class FaultArchive(IConstructionDesignArchive archive, Func<bool> fail) : IConstructionDesignArchive
        {
            public Guid ConstructionSiteId => archive.ConstructionSiteId;
            public string Folder => archive.Folder;
            public DesignArchiveSnapshot Load() => archive.Load();
            public DesignArchiveSnapshot Save(Guid expectedRevision, IReadOnlyList<DesignDocument> documents) =>
                fail() ? throw new IOException("Before archive publication") : archive.Save(expectedRevision, documents);
        }
    }

    private (FileSystemObjectWorkspace Workspace, ObjectLocation Location) CreateWithTemplates()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        return (workspace, ObjectSetup.Create(workspace, "Synthetic", "", GoldenCaseFiles.Locate().TemplatesDirectory));
    }

    private static ObjectSession Open(FileSystemObjectWorkspace workspace, ObjectLocation location) =>
        ObjectSession.Open(workspace, location, new AosrDocumentRenderer());

    private static Act SaveAct(ObjectSession session)
    {
        var site = session.Catalog.Site;
        var org = session.Catalog.Organizations.FirstOrDefault() ?? new Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
        if (session.Catalog.Organization(org.Id) is null) session.Catalog.AddOrganization(org);
        site.CustomerId ??= org.Id;
        site.GeneralContractorId ??= org.Id;
        var person = session.Catalog.Persons.FirstOrDefault() ?? new DocSet.Domain.People.Person { FullName = "Тестов И. И.", IsObjectOnly = true };
        if (session.Catalog.Person(person.Id) is null) session.Catalog.AddPerson(person);
        var assignment = session.Catalog.Assignments.FirstOrDefault() ?? new DocSet.Domain.People.PersonAssignment
        {
            ObjectId = site.Id, OrganizationId = org.Id, PersonId = person.Id, Position = "Инженер",
        };
        if (session.Catalog.Assignment(assignment.Id) is null) session.Catalog.AddAssignment(assignment);
        var design = session.Catalog.DesignDocuments.FirstOrDefault() ?? new DesignDocument { ObjectId = site.Id, Code = "РД-1" };
        if (session.Catalog.DesignDocument(design.Id) is null) session.Catalog.AddDesignDocument(design);

        var act = new Act
        {
            ObjectId = site.Id, WorkName = "Synthetic", NumberBase = 1,
            StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2),
        };
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        act.AddDesign(design.Id);
        session.Repository.SaveChanges(new([act], [], session.Catalog));
        return act;
    }

    private sealed class BeforeCheckpointFiles(string state) : IDocumentFiles, IStorageOperations
    {
        private readonly FileSystemDocumentFiles _files = new();

        public void WriteOperation(string root, StorageOperation operation)
        {
            if (operation.Kind == "save" && operation.State == state) throw new IOException("Simulated interruption before journal write");
            _files.WriteOperation(root, operation);
        }
        public IReadOnlyList<StorageOperation> ReadOperations(string root) => _files.ReadOperations(root);
        public void RecoverCopies(string root) => _files.RecoverCopies(root);
        public StoredFile Import(string sourcePath, string storeRoot) => _files.Import(sourcePath, storeRoot);
        public IDisposable HoldDirectory(string path, bool create) => _files.HoldDirectory(path, create);
        public void CopyVerified(string sourcePath, string targetPath, string expectedHash) => _files.CopyVerified(sourcePath, targetPath, expectedHash);
        public string? Resolve(string storeRoot, string? relativePath) => _files.Resolve(storeRoot, relativePath);
        public string Hash(string fullPath) => _files.Hash(fullPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
