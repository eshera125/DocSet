using DocSet.Application.Library;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;

namespace DocSet.Integration.Tests;

public sealed class FoundationRecoveryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("docset-foundation-c-").FullName;
    private readonly FileSystemObjectWorkspace _workspace;
    private readonly WorkspaceBackup _backup = new("test", clock: new FixedClock());

    public FoundationRecoveryTests() => _workspace = new(Path.Combine(_root, "workspace"));

    [Fact]
    public void Working_draft_restores_links_pdf_replacement_and_library_changes_through_explicit_save()
    {
        var location = Create("Draft object");
        var clock = new FixedClock();
        Guid original, deleted, materialId, actId;
        string firstPdf = Source("first.pdf"), secondPdf = Source("second.pdf");
        using (var session = Open(location))
        {
            original = Guid.NewGuid();
            deleted = Guid.NewGuid();
            var acts = new[] { NewAct(session, "Stored", original), NewAct(session, "Remove later", deleted) };
            session.Save(LibrarySnapshotChanges(), new(acts, [], session.Catalog));
            session.AcceptDraftSave(null);
            var edited = acts[0];
            edited.WorkName = "Unsaved";
            var added = NewAct(session, "New act");
            actId = added.Id;
            var data = new ObjectData(session.Catalog, () => new[] { edited, added }, session.Files, location.Folder, session.Library.Folder);
            var card = data.CreateCard("Unsaved library material");
            var shared = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Number = "S-1" };
            card.Documents.Add(shared);
            data.AttachFile(shared, firstPdf);
            var material = data.AddToObject(card);
            materialId = material.Id;
            var local = new MaterialDocument { Scope = MaterialDocumentScope.Object, Number = "D-1" };
            material.Documents.Add(local);
            data.AttachFile(local, firstPdf);
            data.AttachFile(local, secondPdf);
            added.AddMaterial(material.Id, [local.Id]);
            session.Catalog.Site.Address = "Unsaved address";

            var content = Capture(session, data, [edited, added], [new("acts", original, "Volume", "12,x", true)]);
            var written = session.WriteDraft(content, clock)!;
            clock.Now = clock.Now.AddMinutes(1);
            Assert.Equal(written.Stamp, session.WriteDraft(content, clock)!.Stamp);
            Assert.Equal(written.WrittenAt, Assert.Single(session.ReadDrafts()).WrittenAt);
            Assert.Empty(session.Library.Load().Materials);
            Assert.Equal("Stored", session.Repository.LoadAct(original)!.WorkName);
            Assert.Contains(written.Draft!.Files, file => file.Path == local.FilePath && file.VersionId is not null);
            Assert.Contains(FileDependencies.Inspect(session).Dependencies, file => file.RelativePath == local.FilePath && file.Kind == "draft");
        }
        using (var reopened = Open(location))
        {
            var entry = Assert.Single(reopened.ReadDrafts());
            Assert.Null(reopened.DraftProblem(entry));
            var draft = reopened.RestoreDraft(entry);
            Assert.Equal("12,x", Assert.Single(draft.Inputs).Text);
            Assert.Equal("Unsaved", draft.Acts.First().WorkName);
            Assert.DoesNotContain(draft.Acts, act => act.Id == deleted);
            Assert.Equal(materialId, Assert.Single(draft.Acts.Single(act => act.Id == actId).Materials).ObjectMaterialId);
            Assert.Empty(reopened.Library.Load().Materials);
            Assert.Equal("Unsaved address", reopened.Catalog.Site.Address);
            var data = new ObjectData(reopened.Catalog, () => draft.Acts, reopened.Files, location.Folder, reopened.Library.Folder);
            data.RestoreDraft(draft);
            data.PrepareSave();
            reopened.Save(data.CollectLibraryChanges(), new(draft.Acts, [deleted], reopened.Catalog)
                { MaterialVersions = data.ObjectMaterialVersionEdits });
            reopened.AcceptDraftSave(entry);
        }
        using var saved = Open(location);
        Assert.Empty(saved.ReadDrafts());
        Assert.Equal("Unsaved library material", Assert.Single(saved.Library.Load().Materials).Name);
        Assert.Equal(2, saved.InitialActs.Count);
        Assert.Null(saved.Repository.LoadAct(deleted));
    }

    [Fact]
    public void Draft_conflict_can_be_inspected_or_deleted_but_cannot_replace_saved_data()
    {
        var location = Create("Conflict");
        using (var first = Open(location))
        {
            first.Catalog.Site.Address = "draft";
            first.WriteDraft(Capture(first));
            first.Catalog.Site.Address = "committed";
            first.Save(LibrarySnapshotChanges(), new([], [], first.Catalog));
        }
        using var current = Open(location);
        var draft = Assert.Single(current.ReadDrafts());
        Assert.NotNull(current.DraftProblem(draft));
        Assert.Throws<SaveConflictException>(() => current.RestoreDraft(draft));
        Assert.Equal("committed", current.Catalog.Site.Address);
        Assert.Equal("draft", draft.Draft!.Content.Catalog.Site.Address);
        Assert.True(current.RemoveDraft(draft));
        Assert.Empty(current.ReadDrafts());
    }

    [Fact]
    public void Committed_operation_hides_linked_draft_even_if_process_ends_before_retirement()
    {
        var location = Create("Receipt");
        using (var session = Open(location))
        {
            session.Catalog.Site.Address = "draft to save";
            var draft = session.WriteDraft(Capture(session))!;
            session.Save(LibrarySnapshotChanges(), new([], [], session.Catalog), draft);
            Assert.Single(((IWorkingDraftStore)session.Files).Read(location.Folder));
        }
        using var reopened = Open(location);
        Assert.Empty(reopened.ReadDrafts());
        Assert.Equal("draft to save", reopened.Catalog.Site.Address);
    }

    [Fact]
    public void Interrupted_draft_publish_keeps_previous_version_and_compare_delete_protects_newer_version()
    {
        var location = Create("Atomic");
        using var session = Open(location);
        var entry = session.WriteDraft(Capture(session))!;
        var edited = entry.Draft! with { Content = entry.Draft.Content with { Inputs = [new("card", session.Catalog.Site.Id, "Name", "edited")] } };
        IWorkingDraftStore failing = new FileSystemDocumentFiles(stage =>
        {
            if (stage == "draft:Flushed") throw new IOException("interruption");
        });
        Assert.Throws<IOException>(() => failing.Write(location.Folder, entry.Id, edited, DateTimeOffset.UtcNow));
        Assert.Equal(entry.Stamp, Assert.Single(session.ReadDrafts()).Stamp);
        IWorkingDraftStore store = new FileSystemDocumentFiles();
        var newer = store.Write(location.Folder, entry.Id, edited, DateTimeOffset.UtcNow);
        Assert.False(session.RemoveDraft(entry));
        Assert.Equal(newer.Stamp, Assert.Single(session.ReadDrafts()).Stamp);
        File.WriteAllText(Path.Combine(location.Folder, ".drafts", entry.Id.ToString("N") + ".json"), "corrupt");
        Assert.NotNull(Assert.Single(session.ReadDrafts()).Diagnostic);
        Assert.Equal("Atomic", session.Catalog.Site.Name);
    }

    [Fact]
    public void Verified_copy_moves_two_constructions_external_database_files_draft_journal_and_historical_kit()
    {
        var a = Create("First");
        var externalWorkspace = new FileSystemObjectWorkspace(Path.Combine(_root, "external"));
        var b = ObjectSetup.Create(externalWorkspace, "Second", "", null);
        var first = _workspace.CreateConstructionSite("North");
        var second = _workspace.CreateConstructionSite("South");
        a = _workspace.SetConstructionSite(a, first.Id);
        b = _workspace.SetConstructionSite(b, second.Id);
        Guid libraryId, actId, batchId;
        string artifactPath, artifactHash;
        var pdf = Source("original.pdf");
        using (var session = Open(a))
        {
            var data = new ObjectData(session.Catalog, () => [], session.Files, a.Folder, session.Library.Folder, session.ConstructionDesign);
            var card = data.CreateCard("Portable material");
            var shared = new MaterialDocument { Scope = MaterialDocumentScope.Shared, Number = "M-1" };
            card.Documents.Add(shared);
            data.AttachFile(shared, pdf);
            data.AttachFile(shared, Source("replacement.pdf"));
            var rd = data.Design.Add(new DesignDocument { ObjectId = first.Id, ProjectId = Guid.NewGuid(), Code = "RD-1" }).Item;
            data.AttachFile(rd, pdf);
            var act = NewAct(session, "Historic act");
            actId = act.Id;
            act.AddDesign(rd.Id);
            session.Save(data.CollectLibraryChanges(), new([act], [], session.Catalog));
            session.AcceptDraftSave(null);
            data.AcceptChanges();
            var kit = session.Generation.Generate(actId);
            artifactPath = kit.Artifact.OutputPath;
            artifactHash = kit.Artifact.OutputHash;
            var batch = new BatchGenerationService(session.Generation, session.Files, session.Location)
                .Generate(session.Generation.PlanBatch([actId]), new(), Target("external batch output"), BatchReleaseMode.DraftsAllowed);
            Assert.NotNull(Assert.Single(batch.Acts).Folder);
            batchId = batch.GenerationId;
            libraryId = session.Library.StoreId;
            session.WriteDraft(Capture(session, data, [NewAct(session, "Draft after release")]));
            ((IStorageOperations)session.Files).WriteOperation(a.Folder, new(Guid.NewGuid(), "copy", "Incomplete",
                SnapshotJson.Write(new CopyOperation(".operations/dead.tmp", "files/dead.pdf", "unavailable")), DateTimeOffset.UtcNow));
        }
        using (var session = Open(b))
        {
            session.Catalog.Site.Address = "Pending cross-store save";
            var failing = new FileSystemDocumentFiles(point =>
            {
                if (point == "save:Prepared") throw new IOException("process interrupted after journal");
            });
            Assert.Throws<IOException>(() => StorageRecovery.Save(session.Repository, session.Library, failing, b.Folder,
                LibrarySnapshotChanges(), new([], [], session.Catalog)));
        }
        File.WriteAllText(Path.Combine(_workspace.Root, "api-key.json"), "never transfer");
        var manifest = _backup.Create(_workspace.Root, Target("backup"), ExternalDatabaseBackup.Include);
        Assert.True(manifest.Complete);
        Assert.Equal(libraryId, manifest.LibraryStoreId);
        Assert.Equal(2, manifest.Objects.Length);
        Assert.Equal(2, manifest.Constructions.Length);
        Assert.Contains(manifest.Journals, operation => operation.State == "Incomplete");
        Assert.Contains(manifest.Journals, operation => operation.State == "Prepared");
        Assert.Contains(manifest.Exclusions, exclusion => exclusion.Contains("api-key.json"));
        Assert.DoesNotContain(manifest.Files, file => file.Path.Contains("api-key"));
        Directory.Move(_workspace.Root, Target("unavailable"));
        Directory.Move(externalWorkspace.Root, Target("external-unavailable"));
        Directory.Move(Target("external batch output"), Target("batch-unavailable"));
        var verified = _backup.Restore(Target("backup"), Target("restored"));
        Assert.Equal(manifest.Id, verified.Id);
        var restored = new FileSystemObjectWorkspace(Target("restored"));
        Assert.Equal(new[] { a.ObjectId, b.ObjectId }.Order(), restored.ListObjects().Select(item => item.ObjectId).Order());
        var copied = restored.ListObjects().Single(item => item.ObjectId == a.ObjectId);
        using var opened = ObjectSession.Open(restored, copied, new AosrDocumentRenderer());
        Assert.Equal(libraryId, opened.Library.StoreId);
        Assert.Equal("RD-1", Assert.Single(opened.ConstructionDesign!.Documents).Code);
        Assert.Equal("Portable material", Assert.Single(opened.Library.Load().Materials).Name);
        Assert.Equal(artifactHash, opened.Files.Hash(Path.Combine(copied.Folder, artifactPath)));
        Assert.NotNull(((IActInputVersions)opened.Repository).LoadActInput(actId));
        var history = new BatchGenerationService(opened.Generation, opened.Files, opened.Location);
        Assert.Contains(history.Verify(batchId), issue => issue.Code == "history.verified");
        Assert.Equal("Draft after release", Assert.Single(Assert.Single(opened.ReadDrafts()).Draft!.Content.Acts).WorkName);
        Assert.Equal("Historic act", Assert.Single(opened.InitialActs).WorkName);
        using var secondObject = ObjectSession.Open(restored, restored.ListObjects().Single(item => item.ObjectId == b.ObjectId),
            new AosrDocumentRenderer());
        Assert.Equal("Pending cross-store save", secondObject.Catalog.Site.Address);
        Assert.Contains(((IStorageOperations)secondObject.Files).ReadOperations(secondObject.Location.Folder),
            operation => operation.Kind == "save" && operation.State == "Completed");
    }

    [Fact]
    public void Backup_applies_wal_from_closed_database_without_touching_source()
    {
        var location = Create("Wal");
        using (Open(location)) { }
        string database = FileSystemObjectWorkspace.DatabasePath(location);
        using var sql = new SqliteConnection("Data Source=" + database + ";Pooling=False");
        sql.Open();
        using var command = sql.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; UPDATE object_site SET address='Wal address';";
        command.ExecuteNonQuery();
        // Persist the original DB and its WAL in a synthetic closed store, as after a crash.
        var simulated = Directory.CreateDirectory(Target("crashed")).FullName;
        var objectFolder = Directory.CreateDirectory(Path.Combine(simulated, "Wal")).FullName;
        var libraryFolder = Directory.CreateDirectory(Path.Combine(simulated, "_library")).FullName;
        string db = Path.Combine(objectFolder, "object.docset");
        File.Copy(database, db);
        File.Copy(database + "-wal", db + "-wal");
        File.Copy(Path.Combine(_workspace.LibraryFolder, SqliteLibrary.FileName), Path.Combine(libraryFolder, SqliteLibrary.FileName));
        string priorWal = Convert.ToHexString(File.ReadAllBytes(db + "-wal"));
        _backup.Create(simulated, Target("wal-backup"));
        Assert.Equal(priorWal, Convert.ToHexString(File.ReadAllBytes(db + "-wal")));
        _backup.Restore(Target("wal-backup"), Target("wal-restored"));
        var restored = new FileSystemObjectWorkspace(Target("wal-restored"));
        using var saved = ObjectSession.Open(restored, Assert.Single(restored.ListObjects()), new AosrDocumentRenderer());
        Assert.Equal("Wal address", saved.Catalog.Site.Address);
    }

    [Theory]
    [InlineData("backup:CopyFile")]
    [InlineData("backup:Verified")]
    public void Backup_errors_leave_no_published_archive_and_allow_retry(string stage)
    {
        var location = Create("Interrupt");
        using (Open(location)) { }
        var failing = new WorkspaceBackup("test") { Checkpoint = value => { if (value == stage) throw new IOException("injected disk error"); } };
        Assert.Throws<IOException>(() => failing.Create(_workspace.Root, Target("backup")));
        Assert.False(Directory.Exists(Target("backup")));
        Assert.Empty(Directory.GetDirectories(_root, ".docset-backup-stage-*"));
        _backup.Create(_workspace.Root, Target("backup"));
        Assert.Throws<IOException>(() => _backup.Create(_workspace.Root, Target("backup")));
        _backup.Create(_workspace.Root, Target("second-backup"));
        File.WriteAllText(Path.Combine(Target("backup"), WorkspaceBackup.ManifestName), "bad manifest");
        Assert.Throws<InvalidDataException>(() => _backup.Restore(Target("backup"), Target("restore")));
        Assert.False(Directory.Exists(Target("restore")));
        WorkspaceUpgrade.CreateUpgradedCopy(_workspace.Root, Target("upgrade"));
        Assert.Single(new FileSystemObjectWorkspace(Target("upgrade")).ListObjects());
    }

    [Fact]
    public void Active_session_blocks_backup_and_a_new_session_cannot_enter_until_publication()
    {
        var location = Create("Lock");
        var outside = new FileSystemObjectWorkspace(Target("outside"));
        var external = ObjectSetup.Create(outside, "Unregistered editor", "", null);
        using (Open(external)) Assert.Throws<InvalidOperationException>(() => _backup.Create(_workspace.Root, Target("backup")));
        var service = new WorkspaceBackup("test")
        {
            Checkpoint = stage =>
            {
                if (stage is "backup:Locked" or "backup:Verified")
                    Assert.Throws<InvalidOperationException>(() => Open(location));
            },
        };
        service.Create(_workspace.Root, Target("backup"));
        using var reopened = Open(location);
        Assert.Equal(location.ObjectId, reopened.Catalog.Site.Id);
    }

    [Fact]
    public void External_exclusion_is_explicit_and_missing_external_cannot_be_marked_complete()
    {
        var own = Create("Local");
        using (Open(own)) { }
        var outside = new FileSystemObjectWorkspace(Target("external"));
        var location = ObjectSetup.Create(outside, "External", "", null);
        _workspace.SetConstructionSite(location, _workspace.CreateConstructionSite("Site").Id);
        Directory.Move(outside.Root, Target("missing"));
        Assert.Throws<InvalidOperationException>(() => _backup.Create(_workspace.Root, Target("backup")));
        Assert.Throws<IOException>(() => _backup.Create(_workspace.Root, Target("backup"), ExternalDatabaseBackup.Include));
        var subset = _backup.Create(_workspace.Root, Target("backup"), ExternalDatabaseBackup.Exclude);
        Assert.False(subset.Complete);
        Assert.Null(Assert.Single(subset.ExternalDatabases).IncludedFolder);
        Assert.False(_backup.Restore(Target("backup"), Target("restored")).Complete);
    }

    [Fact]
    public void Damaged_attachment_and_damaged_archive_are_rejected()
    {
        var location = Create("Attached");
        StoredFile file;
        using (var session = Open(location))
        {
            file = session.Files.Import(Source("pdf.bin"), location.Folder);
            session.Catalog.AddSupportingDocument(new SupportingDocument
            {
                ObjectId = session.Catalog.Site.Id, Title = "Synthetic evidence", FilePath = file.RelativePath, FileHash = file.Hash,
            });
            session.Save(LibrarySnapshotChanges(), new([], [], session.Catalog));
        }
        Assert.Throws<IOException>(() => _backup.Create(_workspace.Root, Path.Combine(_workspace.Root, "invalid target")));
        _backup.Create(_workspace.Root, Target("backup"));
        File.WriteAllText(Path.Combine(location.Folder, file.RelativePath), "damage");
        Assert.Throws<InvalidDataException>(() => _backup.Create(_workspace.Root, Target("bad-backup")));
        File.WriteAllText(Path.Combine(Target("backup"), "workspace", location.Name, file.RelativePath), "damage");
        Assert.Throws<InvalidDataException>(() => _backup.Restore(Target("backup"), Target("bad-restore")));
        Assert.False(Directory.Exists(Target("bad-backup")));
        Assert.False(Directory.Exists(Target("bad-restore")));
    }

    [Fact]
    public void Unreadable_workspace_file_blocks_publication()
    {
        var location = Create("Unavailable");
        using (Open(location)) { }
        string template = location.TemplateFile("АОСР.docx");
        using (new FileStream(template, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => _backup.Create(_workspace.Root, Target("backup")));
            Assert.False(Directory.Exists(Target("backup")));
        }
        Assert.True(_backup.Create(_workspace.Root, Target("backup")).Complete);
    }

    private static LibraryChanges LibrarySnapshotChanges() => LibraryChanges.Upsert(LibrarySnapshot.Empty);
    private ObjectLocation Create(string name) => ObjectSetup.Create(_workspace, name, "", GoldenCaseFiles.Locate().TemplatesDirectory);
    private ObjectSession Open(ObjectLocation location) => ObjectSession.Open(_workspace, location, new AosrDocumentRenderer());
    private string Target(string name) => Path.Combine(_root, name);
    private string Source(string name) { string path = Target(name); File.WriteAllText(path, "synthetic bytes " + name); return path; }

    private int _nextActNumber = 1;

    private Act NewAct(ObjectSession session, string name, Guid? id = null)
    {
        var site = session.Catalog.Site;
        var org = session.Catalog.Organizations.FirstOrDefault() ?? new DocSet.Domain.Objects.Organization { Name = "ООО «Подрядчик»", IsObjectOnly = true };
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
        var act = new Act
        {
            Id = id ?? Guid.NewGuid(), ObjectId = site.Id, NumberBase = _nextActNumber++, WorkName = name,
            StartDate = new(2026, 1, 1), EndDate = new(2026, 1, 1), ActDate = new(2026, 1, 2),
        };
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.CustomerSupervisor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractor, assignment.Id);
        act.SetSignatory(DocSet.Domain.People.SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        return act;
    }

    private static DraftContent Capture(ObjectSession session, ObjectData? data = null, Act[]? acts = null, DraftInput[]? inputs = null) =>
        new(CatalogState.From(session.Catalog), acts ?? session.InitialActs.ToArray(), data?.CollectLibraryChanges() ?? LibrarySnapshotChanges(),
            data?.ObjectMaterialVersionEdits ?? [], session.ConstructionDesign?.Documents.ToArray(), inputs ?? []);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
