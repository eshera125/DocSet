using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Documents.Pdf;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace DocSet.Integration.Tests;

public sealed class MaterialAttachmentIntegrationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("docset-m03-").FullName;
    private readonly FileSystemObjectWorkspace workspace;
    private readonly ObjectLocation location;
    private readonly Guid materialId = Guid.NewGuid();
    private readonly Policy policy = new();
    private readonly Analyzer analyzer = new();
    private readonly JsonRecognitionStore journal;

    private readonly Xunit.Abstractions.ITestOutputHelper output;

    public MaterialAttachmentIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        this.output = output;
        workspace = new(Path.Combine(root, "workspace"));
        location = ObjectSetup.Create(workspace, "Synthetic", "", null);
        journal = new(Queue);
        using var session = Open();
        var data = Data(session);
        data.ObjectMaterials.Add(new ObjectMaterial { Id = materialId, ObjectId = session.Catalog.Site.Id, DisplayName = "Fixture" });
        Save(session, data);
    }

    private string Queue => Path.Combine(location.Folder, ".docset", "recognition");
    private ObjectSession Open() => ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
    private static ObjectData Data(ObjectSession session) => new(session.Catalog, () => session.InitialActs,
        session.Files, session.Location.Folder, session.Library.Folder, history: session.EditingHistory);

    private static MaterialWorkingSetSaveStatus Save(ObjectSession session, ObjectData data)
    {
        data.PrepareSave();
        session.Save(data.CollectLibraryChanges(), new([], [], session.Catalog) { MaterialVersions = data.ObjectMaterialVersionEdits });
        data.AcceptChanges();
        return MaterialWorkingSetSaveStatus.Saved;
    }

    private string Source(int index, string? name = null)
    {
        var path = Path.Combine(root, name ?? $"fixture-{index}.pdf");
        File.WriteAllText(path, $"%PDF-1.4 synthetic {index}");
        return path;
    }

    private (MaterialAttachmentWorkflow Workflow, AttachmentRequest Request) Setup(ObjectSession session,
        ObjectData data, string[] paths, Func<MaterialWorkingSetSaveStatus>? save = null,
        IMaterialPdfPreparer? preparer = null, Guid? sharedCard = null, string? queueFolder = null)
    {
        var request = new AttachmentRequest(Guid.NewGuid(), session.Catalog.Site.Id, session.Library.StoreId,
            sharedCard.HasValue ? MaterialDocumentScope.Shared : MaterialDocumentScope.Object, sharedCard ?? materialId, paths);
        data.SelectObjectMaterial(session.Catalog.ObjectMaterial(materialId));
        var editor = new MaterialAttachmentSession(request.SessionId, session, data, new JsonRecognitionStore(
            sharedCard.HasValue ? Path.Combine(session.Library.Folder, ".docset", "recognition") : queueFolder ?? Queue),
            () => true, save ?? (() => Save(session, data)), () => new(CatalogState.From(session.Catalog), [],
                data.CollectLibraryChanges(), data.ObjectMaterialVersionEdits, null, [new("acts", Guid.NewGuid(), "Volume", "12,x")]));
        return (new(preparer ?? new Preparation(session.Files), editor, analyzer, policy), request);
    }

    [Fact]
    public Task M02_series_1_files() => BatchPreservesOrderAsync(1);

    [Fact]
    public Task M02_series_24_files() => BatchPreservesOrderAsync(24);

    [Fact]
    public Task M02_series_100_files() => BatchPreservesOrderAsync(100);

    [Fact]
    public Task M02_series_101_files() => BatchPreservesOrderAsync(101);

    private async Task BatchPreservesOrderAsync(int count)
    {
        using var session = Open();
        var imageFolder = Environment.GetEnvironmentVariable("DOCSET_M02_IMAGES");
        var paths = Enumerable.Range(1, count).Select(i =>
        {
            if (count <= 100 && !string.IsNullOrEmpty(imageFolder))
                return Path.Combine(imageFolder, $"sample-{i}.png");
            var path = Path.Combine(root, $"sample-{i}.pdf");
            using var pdf = new PdfDocumentBuilder();
            var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
            pdf.AddPage(PageSize.A4).AddText($"Document {i}", 18, new PdfPoint(40, 740), font);
            File.WriteAllBytes(path, pdf.Build());
            return path;
        }).ToArray();
        var (workflow, request) = Setup(session, Data(session), paths,
            preparer: LocalMaterialPdfPreparer.FromEnvironment(Path.Combine(root, "pdf-temp")));
        int savedAtFirstSend = -1;
        analyzer.OnSend = n =>
        {
            if (n == 1) savedAtFirstSend = session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents.Count;
        };
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var report = await workflow.ExecuteAsync(request);
        timer.Stop();
        process.Refresh();
        output.WriteLine($"M02 count={count} elapsedMs={timer.ElapsedMilliseconds} testHostPeakBytes={process.PeakWorkingSet64}");
        Assert.Equal(count, savedAtFirstSend);
        if (count <= 100 && !string.IsNullOrEmpty(imageFolder))
            Assert.All(report.Rows, row => Assert.True(row.WasConverted));
        Assert.Equal(count, report.SavedCount);
        Assert.Equal(count, analyzer.Sends);
        Assert.Equal(paths.Select(p => Path.GetFileName(p)), report.Rows.Select(row => row.OriginalName));
    }

    [Fact]
    public async Task Swapped_source_is_rejected_and_card_selection_cannot_redirect_the_next_input()
    {
        using var session = Open();
        var data = Data(session);
        var card = data.CreateCard("Shared A");
        var other = data.CreateCard("Shared B");
        data.SelectCard(card);
        var first = Source(1);
        var second = Source(2);
        string[] paths = [first, second];
        var preparer = new Preparation(session.Files, path =>
        {
            if (path != first) return;
            data.SelectCard(other);
            paths[1] = first;
            File.AppendAllText(path, "changed");
        });
        var (workflow, request) = Setup(session, data, paths, preparer: preparer, sharedCard: card.Id);
        var report = await workflow.ExecuteAsync(request);
        Assert.Equal(MaterialImportOutcome.Failed, report.Rows[0].ImportOutcome);
        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[1].ImportOutcome);
        var cards = session.Library.Load().Materials;
        Assert.Empty(cards.Single(c => c.Id == other.Id).Documents);
        Assert.Equal(session.Files.Hash(second), Assert.Single(cards.Single(c => c.Id == card.Id).Documents).FileHash);
        Assert.Equal(1, analyzer.Sends);
    }

    [Fact]
    public async Task Changed_profile_with_same_revision_cannot_resume_remote_sends()
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, [Source(1), Source(2)]);
        using var cancel = new CancellationTokenSource();
        analyzer.OnSend = _ => cancel.Cancel();
        var report = await workflow.ExecuteAsync(request, cancellationToken: cancel.Token);
        analyzer.OnSend = null;
        policy.Snapshot = AiAccessSnapshot.ApiEnabled(Guid.NewGuid(), "New profile", policy.Snapshot.Route!,
            policy.Snapshot.PolicyRevision);
        var rows = await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.Equal(MaterialRecognitionProgress.Finished, rows[1].Progress);
        Assert.Equal(MaterialAnalysisChannel.Local, rows[1].Analysis!.Channel);
        Assert.Equal(1, analyzer.Sends);
    }

    [Fact]
    public async Task Cancellation_at_fourth_send_then_reopen_keeps_24_originals_and_only_sends_20_more()
    {
        Guid batchId;
        using (var session = Open())
        {
            using var cancel = new CancellationTokenSource();
            var (workflow, request) = Setup(session, Data(session), Enumerable.Range(1, 24).Select(i => Source(i)).ToArray());
            analyzer.OnSend = count =>
            {
                if (count == 1) Assert.Equal(24, session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents.Count);
                if (count == 4) cancel.Cancel();
            };
            var report = await workflow.ExecuteAsync(request, cancellationToken: cancel.Token);
            batchId = report.BatchId;
            Assert.Equal(24, report.SavedCount);
            Assert.Equal(4, report.ApiPostCount);
            Assert.Equal(3, report.Rows.Count(r => r.FieldsSaveOutcome == MaterialFieldsSaveOutcome.Saved));
            Assert.Equal(MaterialAnalysisOutcome.Unknown, report.Rows[3].AnalysisOutcome);
        }
        analyzer.OnSend = null;
        using var reopened = Open();
        var (resume, context) = Setup(reopened, Data(reopened), []);
        var rows = await resume.ResumeMaterialRecognitionAsync(context, batchId);
        Assert.Equal(24, rows.Count);
        Assert.Equal(MaterialRecognitionProgress.NeedsReview, rows[3].Progress);
        Assert.Equal(23, rows.Count(r => r.Progress == MaterialRecognitionProgress.Finished));
        await resume.ResumeMaterialRecognitionAsync(context, batchId);
        Assert.Equal(24, analyzer.Sends);
        var documents = reopened.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents;
        Assert.Equal(24, documents.Count);
        Assert.Equal(23, documents.Count(d => d.Number == "N-42"));
    }

    [Fact]
    public async Task Verified_draft_defers_fields_until_explicit_save_then_reuses_answer()
    {
        using var session = Open();
        var data = Data(session);
        bool blocked = true;
        var (workflow, request) = Setup(session, data, [Source(1)],
            () => blocked ? MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked : Save(session, data));
        var report = await workflow.ExecuteAsync(request);
        var row = Assert.Single(report.Rows);
        Assert.Equal(MaterialFieldsSaveOutcome.DeferredToDraft, row.FieldsSaveOutcome);
        Assert.Equal("12,x", Assert.Single(Assert.Single(session.ReadDrafts()).Draft!.Content.Inputs).Text);
        Assert.Empty(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
        Assert.Empty(Assert.Single(session.Catalog.ObjectMaterial(materialId)!.Documents).Number);
        Assert.Equal(MaterialRecognitionProgress.ResultReady, journal.ReadCheckpoint(row.JobId!.Value).Progress);
        blocked = false;
        Save(session, data);
        await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.Equal(1, analyzer.Sends);
        Assert.Equal("N-42", Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents).Number);
        Assert.Equal(MaterialRowAction.OpenHistory, journal.ReadCheckpoint(row.JobId!.Value).Report!.AvailableAction);
        await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.Equal(1, analyzer.Sends);
        Assert.Equal(MaterialRowAction.OpenHistory, journal.ReadCheckpoint(row.JobId.Value).Report!.AvailableAction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicate_before_save_stays_unbound_after_reopen_without_an_original(bool earlyFinished)
    {
        Guid batchId;
        MaterialRecognitionCheckpoint? beforeSave = null;
        using (var session = Open())
        {
            var (workflow, request) = Setup(session, Data(session), [Source(1), Source(1, "copy.pdf")], () =>
            {
                var batch = journal.ReadBatches().Single();
                beforeSave = journal.ReadCheckpoint(batch.Items![1].JobId);
                return MaterialWorkingSetSaveStatus.Failed;
            });
            var report = await workflow.ExecuteAsync(request);
            batchId = report.BatchId;
            Assert.Equal(1, report.DuplicateCount);
            Assert.NotNull(beforeSave);
            Assert.Equal(MaterialRecognitionProgress.Unbound, beforeSave.Progress);
            Assert.Null(beforeSave.Import);
            Assert.Equal(report.Rows[0].DocumentId, beforeSave.Report!.DocumentId);
            Assert.Equal(report.Rows[0].VersionId, beforeSave.Report.VersionId);
            // Earlier v2 writers could publish Finished without a report before Save.
            journal.SaveCheckpoint(earlyFinished
                ? beforeSave with { Progress = MaterialRecognitionProgress.Finished, Report = null }
                : beforeSave);
        }
        using var reopened = Open();
        var (resume, context) = Setup(reopened, Data(reopened), []);
        var rows = await resume.ResumeMaterialRecognitionAsync(context, batchId);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(MaterialRecognitionProgress.Unbound, row.Progress));
        Assert.Empty(reopened.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
        Assert.Equal(0, analyzer.Sends);
    }

    [Fact]
    public async Task Stale_draft_unbinds_original_and_duplicate_until_save_without_repeating_analysis()
    {
        using var session = Open();
        var data = Data(session);
        bool blocked = true;
        var (workflow, request) = Setup(session, data, [Source(1), Source(1, "copy.pdf")],
            () => blocked ? MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked : Save(session, data));
        var report = await workflow.ExecuteAsync(request);
        Assert.Equal(1, report.DraftCount);
        Assert.Equal(1, report.DuplicateCount);
        Assert.Equal(1, analyzer.Sends);
        var original = report.Rows[0].JobId!.Value;
        var duplicate = report.Rows[1].JobId!.Value;
        Assert.Equal(MaterialRecognitionProgress.ResultReady, journal.ReadCheckpoint(original).Progress);
        Assert.Equal(MaterialRecognitionProgress.Unbound, journal.ReadCheckpoint(duplicate).Progress);
        var content = Assert.Single(session.ReadDrafts()).Draft!.Content;
        session.WriteDraft(content with { Inputs = [new("acts", Guid.NewGuid(), "Volume", "edited")] });
        var stale = await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.Equal(2, stale.Count);
        Assert.All(stale, row => Assert.Equal(MaterialRecognitionProgress.Unbound, row.Progress));
        Assert.Empty(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
        Assert.Equal("edited", Assert.Single(Assert.Single(session.ReadDrafts()).Draft!.Content.Inputs).Text);
        Assert.Equal(MaterialRecognitionProgress.ResultReady, journal.ReadCheckpoint(original).Progress);
        blocked = false;
        Save(session, data);
        var resumed = await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.All(resumed, row => Assert.Equal(MaterialRecognitionProgress.Finished, row.Progress));
        Assert.Null(resumed[1].Analysis);
        Assert.Equal(MaterialPersistenceState.ConfirmedSaved, journal.ReadCheckpoint(duplicate).Report!.PersistenceState);
        Assert.Equal("N-42", Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents).Number);
        Assert.Equal(1, analyzer.Sends);
    }

    [Fact]
    public async Task Reimport_checks_the_actual_original_and_never_repairs_corruption_by_creating_a_second_document()
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, [Source(1), Source(1, "other.pdf"), Source(2)]);
        var first = await workflow.ExecuteAsync(request);
        Assert.Equal(2, first.SavedCount);
        Assert.Equal(1, first.DuplicateCount);
        Assert.Equal(MaterialRecognitionProgress.Finished, journal.ReadCheckpoint(first.Rows[1].JobId!.Value).Progress);
        Assert.Equal(3, (await workflow.ExecuteAsync(request)).DuplicateCount);
        Assert.Equal(2, analyzer.Sends);
        var docs = session.Catalog.ObjectMaterial(materialId)!.Documents;
        File.WriteAllText(data.FullPath(docs[0])!, "corrupt synthetic blob");
        var repeated = await workflow.ExecuteAsync(request);
        Assert.Equal(2, repeated.FailedCount);
        Assert.Equal(1, repeated.DuplicateCount);
        Assert.Empty(journal.ReadBatches().Single(b => b.Id == repeated.BatchId).PendingImports!);
        foreach (var row in repeated.Rows.Take(2))
        {
            var state = journal.ReadCheckpoint(row.JobId!.Value);
            Assert.Equal(MaterialRecognitionProgress.Failed, state.Progress);
            Assert.Null(state.Import);
            Assert.Null(state.Target);
        }
        var resumed = await workflow.ResumeMaterialRecognitionAsync(request, repeated.BatchId);
        Assert.Equal(2, resumed.Count(row => row.Progress == MaterialRecognitionProgress.Failed));
        Assert.Equal(2, docs.Count);
        Assert.Equal(2, analyzer.Sends);
    }

    [Fact]
    public async Task Refused_binding_closes_intention_and_does_not_block_the_next_input()
    {
        using var session = Open();
        var stored = session.Files.Import(Source(1), location.Folder);
        // A preparer must not hand the managed destination back as its own temporary file.
        var managed = session.Files.Resolve(location.Folder, stored.RelativePath)!;
        var next = Source(2);
        var (workflow, request) = Setup(session, Data(session), [managed, next]);
        var report = await workflow.ExecuteAsync(request);
        Assert.Equal(MaterialImportOutcome.Failed, report.Rows[0].ImportOutcome);
        Assert.Equal(MaterialImportOutcome.Saved, report.Rows[1].ImportOutcome);
        var failed = journal.ReadCheckpoint(report.Rows[0].JobId!.Value);
        Assert.Equal(MaterialRecognitionProgress.Failed, failed.Progress);
        Assert.Equal(stored.Hash, failed.SourceSha256);
        Assert.Null(failed.Import);
        var batch = Assert.Single(journal.ReadBatches());
        Assert.Empty(batch.PendingImports!);
        Assert.Equal(session.Files.Hash(next), Assert.Single(batch.Targets).Sha256);
        var resumed = await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.Equal(MaterialRecognitionProgress.Failed, resumed[0].Progress);
        Assert.Equal(session.Files.Hash(next), Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents).FileHash);
        Assert.Equal(1, analyzer.Sends);
    }

    [Fact]
    public void Prepared_replacement_preserves_identity_manual_fields_version_name_and_undo()
    {
        using var session = Open();
        var data = Data(session);
        var material = session.Catalog.ObjectMaterial(materialId)!;
        data.SelectObjectMaterial(material);
        var first = Source(1);
        var old = data.AttachRecognizableDocument(MaterialDocumentScope.Object, first, session.Files.Hash(first));
        old.Document.Number = "manual";
        var expected = new AttachmentReplacementTarget(old.Document.Id, old.Version, old.Document.FilePath, old.Document.FileHash);
        var next = Source(2, "prepared.pdf");
        var stored = session.Files.Import(next, location.Folder);
        using var prepared = new PreparedMaterialPdf(next, "Лист.01.pdf", "Лист.01.JPG", new string('A', 64),
            stored.Hash, new FileInfo(next).Length, 1, true);
        AttachedMaterialDocument Replace(StoredFile file) => data.AttachRecognizableDocument(
            MaterialDocumentScope.Object, materialId, prepared, file, expected);
        Assert.Throws<InvalidDataException>(() => Replace(stored with { Hash = new string('F', 64) }));
        var updated = Replace(stored);
        Assert.Throws<InvalidOperationException>(() => Replace(stored));
        Assert.Same(old.Document, updated.Document);
        Assert.Equal("manual", updated.Document.Number);
        var versions = ((IVersionedDocumentFiles)session.Files).Inventory(location.Folder).Versions;
        Assert.Equal(2, versions.Count);
        Assert.Equal("Лист.01.pdf", versions.Single(v => v.Id == updated.Version).OriginalName);
        Assert.True(data.ObjectDocuments.History.Undo());
        Assert.True(data.IsCurrentRecognitionOriginal(old));
        Assert.True(data.ObjectDocuments.History.Redo());
        Assert.True(data.IsCurrentRecognitionOriginal(updated));
        Assert.Single(material.Documents);
    }

    [Fact]
    public async Task Damaged_manifest_checkpoint_and_unknown_contract_are_isolated_and_not_overwritten()
    {
        using var session = Open();
        var (workflow, request) = Setup(session, Data(session), [Source(1), Source(2)]);
        var report = await workflow.ExecuteAsync(request);
        var job = report.Rows[0].JobId!.Value;
        var bad = Path.Combine(Queue, $"target-{job:N}.json");
        var batch = Assert.Single(journal.ReadBatches());
        var foreign = batch with { Id = Guid.NewGuid(), ContractVersion = 99 };
        File.WriteAllText(Path.Combine(Queue, $"batch-{foreign.Id:N}.json"), System.Text.Json.JsonSerializer.Serialize(foreign));
        File.WriteAllText(Path.Combine(Queue, $"batch-{Guid.NewGuid():N}.json"), "{");
        File.WriteAllText(bad, "{");
        Assert.Single(Assert.Single(journal.ReadBatches()).Targets);
        Assert.Equal(3, journal.BatchDiagnostics.Count);
        Assert.Throws<System.Text.Json.JsonException>(() => journal.SaveCheckpoint(new(job, MaterialRecognitionProgress.Pending)));
        Assert.Throws<InvalidDataException>(() => journal.SaveBatch(foreign));
        Assert.Equal("{", File.ReadAllText(bad));
        using var lease = journal.TryOwnBatch(batch.Id);
        Assert.NotNull(lease);
        Assert.Null(new JsonRecognitionStore(Queue).TryOwnBatch(batch.Id));
    }

    [Theory]
    [InlineData(MaterialRecognitionProgress.Pending, false, false)]
    [InlineData(MaterialRecognitionProgress.Processing, true, false)]
    [InlineData(MaterialRecognitionProgress.ResultReady, true, false)]
    [InlineData(MaterialRecognitionProgress.ResultReady, true, true)]
    [InlineData(MaterialRecognitionProgress.Applying, true, false)]
    [InlineData(MaterialRecognitionProgress.Processing, false, false)]
    public async Task Legacy_resume_never_inherits_api_or_replays_uncertain_or_foreign_results(
        MaterialRecognitionProgress progress, bool hasAnswer, bool foreign)
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, []);
        var path = Source(1);
        var original = data.AttachRecognizableDocument(request.Scope, path, session.Files.Hash(path));
        Save(session, data);
        var target = new MaterialRecognitionTarget(Guid.NewGuid(), materialId, original.Document.Id,
            original.Version!.Value, original.Document.FileHash!, AttachedMaterialDocument.Fingerprint(original.Document));
        var batch = new MaterialRecognitionBatch(Guid.NewGuid(), request.ObjectId, request.LibraryStoreId,
            DateTimeOffset.UtcNow, [target], CloudConsentId: policy.Snapshot.PolicyRevision);
        journal.SaveBatch(batch);
        var id = Guid.NewGuid();
        if (hasAnswer)
            journal.RecordAutomatic(new(id, target.DocumentId, foreign ? Guid.NewGuid() : materialId, target.VersionId,
                target.Sha256, DateTimeOffset.UtcNow, AutomaticRecognitionStatus.Recognized, "Fixture",
                [new(Requisite.PageCount, "7", ValueState.Found, Verification.FormatValid)], [1],
                JobId: target.JobId, ObjectId: request.ObjectId));
        journal.SaveCheckpoint(new(target.JobId, progress,
            progress is MaterialRecognitionProgress.ResultReady or MaterialRecognitionProgress.Applying ? id : null,
            progress == MaterialRecognitionProgress.Pending ? 0 : 1,
            progress == MaterialRecognitionProgress.Applying ? new string('A', 64) : null));
        var row = Assert.Single(await workflow.ResumeMaterialRecognitionAsync(request, batch.Id));
        var saved = Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
        Assert.Equal(0, analyzer.Sends);
        if (progress == MaterialRecognitionProgress.Pending)
            Assert.Equal("N-42", saved.Number);
        else if (!hasAnswer || foreign || progress == MaterialRecognitionProgress.Applying)
        {
            Assert.Equal(MaterialRecognitionProgress.NeedsReview, row.Progress);
            Assert.Null(saved.SheetCount);
        }
        else Assert.Equal(7, saved.SheetCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Interrupted_import_reconciles_only_the_intended_persisted_document(bool bound)
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, []);
        var path = Source(1);
        var hash = session.Files.Hash(path);
        var original = data.AttachRecognizableDocument(request.Scope, path, hash);
        Save(session, data);
        var job = Guid.NewGuid();
        var batch = new MaterialRecognitionBatch(Guid.NewGuid(), request.ObjectId, request.LibraryStoreId,
            DateTimeOffset.UtcNow, [], 2, Scope: request.Scope, Items: [new(job, 1, materialId, "fixture.pdf")]);
        journal.SaveBatch(batch);
        journal.SaveCheckpoint(new(job, MaterialRecognitionProgress.Pending, BatchId: batch.Id,
            Import: new(job, materialId, "fixture.pdf", hash, IntendedDocumentId: bound ? original.Document.Id : Guid.NewGuid())));
        var row = Assert.Single(await workflow.ResumeMaterialRecognitionAsync(request, batch.Id));
        Assert.Equal(bound ? MaterialRecognitionProgress.Finished : MaterialRecognitionProgress.Unbound, row.Progress);
        Assert.Equal(bound ? "N-42" : "", Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents).Number);
        Assert.Equal(0, analyzer.Sends);
    }

    [Fact]
    public async Task Interrupted_import_before_persisted_save_never_posts_or_finishes()
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, []);
        var path = Source(1);
        var hash = session.Files.Hash(path);
        var original = data.AttachRecognizableDocument(request.Scope, path, hash);
        var job = Guid.NewGuid();
        var batch = new MaterialRecognitionBatch(Guid.NewGuid(), request.ObjectId, request.LibraryStoreId,
            DateTimeOffset.UtcNow, [], 2, Scope: request.Scope, Items: [new(job, 1, materialId, "fixture.pdf")]);
        journal.SaveBatch(batch);
        journal.SaveCheckpoint(new(job, MaterialRecognitionProgress.Pending, BatchId: batch.Id,
            Import: new(job, materialId, "fixture.pdf", hash, IntendedDocumentId: original.Document.Id)));
        var row = Assert.Single(await workflow.ResumeMaterialRecognitionAsync(request, batch.Id));
        Assert.Equal(MaterialRecognitionProgress.Unbound, row.Progress);
        Assert.Empty(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
        Assert.Equal(0, analyzer.Sends);
    }

    [Fact]
    public async Task Backup_restore_resumes_locally_without_transferring_api_access_or_repeating_posts()
    {
        Guid batchId;
        using (var session = Open())
        {
            using var cancel = new CancellationTokenSource();
            var (workflow, request) = Setup(session, Data(session), [Source(1), Source(2)]);
            analyzer.OnSend = _ => cancel.Cancel();
            var report = await workflow.ExecuteAsync(request, cancellationToken: cancel.Token);
            batchId = report.BatchId;
        }
        analyzer.OnSend = null;
        Assert.Equal(1, analyzer.Sends);
        string backupFolder = Path.Combine(root, "backup03");
        string restoredFolder = Path.Combine(root, "restored03");
        var backupService = new WorkspaceBackup("fixture");
        backupService.Create(workspace.Root, backupFolder);
        backupService.Restore(backupFolder, restoredFolder);
        var restoredWorkspace = new FileSystemObjectWorkspace(restoredFolder);
        var restoredLocation = Assert.Single(restoredWorkspace.ListObjects());
        string restoredQueue = Path.Combine(restoredLocation.Folder, ".docset", "recognition");
        var restoredJournal = new JsonRecognitionStore(restoredQueue);
        var restoredBatch = Assert.Single(restoredJournal.ReadBatches());
        Assert.Equal(batchId, restoredBatch.Id);
        Assert.Null(restoredBatch.CloudConsentId);
        Assert.Null(restoredBatch.PolicyRevision);
        Assert.Null(restoredBatch.RouteFingerprint);
        using var restoredSession = ObjectSession.Open(restoredWorkspace, restoredLocation, new AosrDocumentRenderer());
        var (resume, context) = Setup(restoredSession, Data(restoredSession), [], queueFolder: restoredQueue);
        var rows = await resume.ResumeMaterialRecognitionAsync(context, batchId);
        Assert.Equal(2, rows.Count);
        Assert.Equal(MaterialRecognitionProgress.NeedsReview, rows[0].Progress);
        Assert.Equal(MaterialRecognitionProgress.Finished, rows[1].Progress);
        Assert.Equal(1, analyzer.Sends);
        var documents = restoredSession.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents;
        Assert.Equal(2, documents.Count);
        Assert.Equal("", documents.Single(d => d.FileHash == restoredSession.Files.Hash(Source(1))).Number);
        Assert.Equal("N-42", documents.Single(d => d.FileHash == restoredSession.Files.Hash(Source(2))).Number);
    }

    [Fact]
    public async Task Replaced_draft_stamp_blocks_dispatch_and_preserves_input()
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, [Source(1)],
            () => MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked);
        analyzer.BeforeSend = () =>
        {
            var old = Assert.Single(session.ReadDrafts()).Draft!.Content;
            session.WriteDraft(old with { Inputs = [new("acts", Guid.NewGuid(), "Volume", "new input")] });
        };
        var result = await workflow.ExecuteAsync(request);
        Assert.Equal(0, analyzer.Sends);
        Assert.Equal(0, result.ApiPostCount);
        Assert.Equal("new input", Assert.Single(Assert.Single(session.ReadDrafts()).Draft!.Content.Inputs).Text);
        Assert.Empty(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents);
    }

    [Fact]
    public async Task Failed_field_save_stops_further_saves_but_keeps_answers_and_reconciles_after_manual_save()
    {
        using var session = Open();
        var data = Data(session);
        int calls = 0;
        var (workflow, request) = Setup(session, data, [Source(1), Source(2)],
            () => ++calls == 2 ? MaterialWorkingSetSaveStatus.Failed : Save(session, data));
        var report = await workflow.ExecuteAsync(request);
        Assert.Equal(2, calls);
        Assert.Equal(2, report.ApiPostCount);
        Assert.All(report.Rows, r => Assert.Equal(MaterialFieldsSaveOutcome.BlockedOrFailed, r.FieldsSaveOutcome));
        Assert.All(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents, d => Assert.Empty(d.Number));
        Save(session, data);
        var resumed = await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId);
        Assert.All(resumed, r => Assert.Equal(MaterialRecognitionProgress.Finished, r.Progress));
        Assert.All(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents, d => Assert.Equal("N-42", d.Number));
        Assert.Equal(2, analyzer.Sends);
    }

    [Fact]
    public async Task Saved_undo_is_never_replayed_by_an_applying_checkpoint()
    {
        using var session = Open();
        var data = Data(session);
        var (workflow, request) = Setup(session, data, [Source(1)]);
        var report = await workflow.ExecuteAsync(request);
        var job = Assert.Single(report.Rows).JobId!.Value;
        var state = journal.ReadCheckpoint(job);
        Assert.Equal(MaterialRecognitionProgress.Finished, state.Progress);
        Assert.True(data.ObjectDocuments.History.Undo());
        Save(session, data);
        File.WriteAllText(Path.Combine(Queue, $"target-{job:N}.json"), System.Text.Json.JsonSerializer.Serialize(
            state with { Progress = MaterialRecognitionProgress.Applying }));
        var resumed = Assert.Single(await workflow.ResumeMaterialRecognitionAsync(request, report.BatchId));
        Assert.Equal(MaterialRecognitionProgress.NeedsReview, resumed.Progress);
        Assert.Empty(Assert.Single(session.Repository.LoadCatalog().ObjectMaterial(materialId)!.Documents).Number);
        Assert.Equal(1, analyzer.Sends);
    }

    private sealed class Policy : IAiAccess
    {
        public AiAccessSnapshot Snapshot { get; set; } = AiAccessSnapshot.ApiEnabled(Guid.NewGuid(), "Fixture",
            new(CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "fixture/model"), Guid.NewGuid());
        public AiAccessSnapshot GetSnapshot() => Snapshot;
        public bool IsCurrent(AiAccessSnapshot snapshot, AiPurpose purpose) => snapshot.MatchesRevision(Snapshot);
    }

    private sealed class Preparation(IDocumentFiles files, Action<string>? afterRead = null) : IMaterialPdfPreparer
    {
        public Task<MaterialPdfPreparationResult> PrepareAsync(string sourcePath, CancellationToken cancellationToken = default)
        {
            var hash = files.Hash(sourcePath);
            afterRead?.Invoke(sourcePath);
            return Task.FromResult(MaterialPdfPreparationResult.Succeeded(new(sourcePath, Path.GetFileName(sourcePath),
                Path.GetFileName(sourcePath), hash, hash, new FileInfo(sourcePath).Length, 1, false)));
        }
    }

    private sealed class Analyzer : IMaterialDocumentAnalyzer
    {
        public int Sends { get; private set; }
        public Action<int>? OnSend { get; set; }
        public Action? BeforeSend { get; set; }

        public Task<MaterialDocumentAnalysisResult> AnalyzeAsync(MaterialDocumentAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.AllowApiForThisItem)
            {
                BeforeSend?.Invoke();
                request.OnApiTransportStarted!();
                Sends++;
                OnSend?.Invoke(Sends);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var answer = new AutomaticRecognitionEntry(Guid.NewGuid(), request.DocumentId, request.MaterialId,
                request.VersionId, request.PdfSha256, DateTimeOffset.UtcNow, AutomaticRecognitionStatus.Recognized, "Fixture",
                [new(Requisite.Type, "Паспорт", ValueState.Found, Verification.FormatValid, new(1, 0, "Паспорт")),
                 new(Requisite.Number, "N-42", ValueState.Found, Verification.FormatValid, new(1, 1, "N-42")),
                 new(Requisite.ValidFrom, null, ValueState.NotFound, Verification.Review)], [1],
                Group: new(1, 1, RecognizedKind.Passport, [1], [], false, new Dictionary<int, string>()),
                MayApplyFields: true, JobId: request.JobId, ObjectId: request.Scope == MaterialDocumentScope.Object ? request.ObjectId : null);
            return Task.FromResult(new MaterialDocumentAnalysisResult(MaterialAnalysisOutcome.Full,
                request.AllowApiForThisItem ? MaterialAnalysisChannel.Api : MaterialAnalysisChannel.Local,
                MaterialFieldsSaveOutcome.NotApplicable, request.AllowApiForThisItem, Entry: answer));
        }
    }

    public void Dispose() => Directory.Delete(root, true);
}
