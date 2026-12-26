using System.Net;
using System.Net.Http.Json;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class RecognitionSaveCrashTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "docset-ocr-save-" + Guid.NewGuid().ToString("N"));
    private static readonly Guid ProfileId = Guid.Parse("36f957fd-edef-4106-a58c-798c5f255b1d");
    private static readonly Guid OperationId = Guid.Parse("8f48c8c0-4bfc-4dcf-83d0-28ccc312c995");
    private const string Number = "F3-42";
    private const string ManualNote = "Manual value kept";

    [Theory]
    [InlineData("result", false, MaterialRecognitionProgress.ResultReady)]
    [InlineData("memory", false, MaterialRecognitionProgress.Applying)]
    [InlineData("save:LibrarySaved", true, MaterialRecognitionProgress.Applying)]
    [InlineData("save:Completed", true, MaterialRecognitionProgress.Applying)]
    [InlineData("saved", true, MaterialRecognitionProgress.Applying)]
    [InlineData("finished", true, MaterialRecognitionProgress.Finished)]
    public async Task Process_termination_keeps_response_original_and_financial_history(
        string point, bool committed, MaterialRecognitionProgress checkpoint)
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Recognition crash", "", null);
        string source = Path.Combine(_root, "synthetic.pdf");
        File.WriteAllText(source, "%PDF-1.4 synthetic fixed bytes");
        using (var session = Open(workspace, location))
        {
            var data = Data(session);
            var material = new ObjectMaterial { ObjectId = session.Catalog.Site.Id, DisplayName = "Fixture" };
            data.ObjectMaterials.Add(material);
            data.SelectObjectMaterial(material);
            var attached = data.AttachRecognizableDocument(MaterialDocumentScope.Object, source, session.Files.Hash(source));
            attached.Document.Note = ManualNote;
            Save(session, data, null);
        }

        using var worker = FoundationFTests.Start("--crash-recognition-save", _root, location.Folder, point);
        try
        {
            Assert.Equal("REACHED " + point, await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.False(worker.HasExited);
        }
        finally { await FoundationFTests.Kill(worker); }
        Assert.NotEqual(0, worker.ExitCode);

        var history = Store(location.Folder);
        var target = Assert.Single(Assert.Single(history.ReadBatches()).Targets);
        Assert.Equal(checkpoint, history.ReadCheckpoint(target.JobId).Progress);
        var result = Assert.Single(history.ReadAutomatic(target.DocumentId));
        Assert.Equal(Number, result.Fields.Single(field => field.Field == Requisite.Number).Value);
        Assert.Equal(target.JobId, result.JobId);
        var ledger = new CloudBudgetLedger(Path.Combine(_root, "finance"));
        Assert.Equal(.01m, Assert.Single(ledger.Read().Charges).Actual);
        using var handler = new Mock();
        using var http = new CloudVisionHttp(new Keys(), handler, budget: ledger, mode: CloudProcessingMode.Controlled);
        var repeat = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractRequisitesAsync(Profile(), Request(), default));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, repeat.Failure);
        Assert.Equal(0, handler.Calls);

        using var reopened = await FoundationBTests.OpenAfterEditorExit(worker, workspace, location);
        var dataAfter = Data(reopened);
        var original = Assert.Single(Assert.Single(reopened.Catalog.ObjectMaterials).Documents);
        Assert.Equal(ManualNote, original.Note);
        Assert.Equal(committed ? Number : "", original.Number);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(dataAfter.FullPath(original)!));
        var storedCheckpoint = history.ReadCheckpoint(target.JobId);
        if (committed)
        {
            Assert.Equal(AttachedMaterialDocument.Fingerprint(original), storedCheckpoint.AppliedFingerprint);
            Assert.Empty(reopened.ReadDrafts());
        }
        else
        {
            if (point == "memory")
                Assert.Single(reopened.ReadDrafts());
            var attached = dataAfter.CaptureRecognitionOriginal(original)!;
            Assert.True(dataAfter.ApplyAutomaticRequisites(attached, result));
            Save(reopened, dataAfter, reopened.ReadDrafts().SingleOrDefault());
            Assert.Equal(Number, Assert.Single(Assert.Single(reopened.Repository.LoadCatalog().ObjectMaterials).Documents).Number);
        }
    }

    [Fact]
    public async Task Windows_shm_teardown_ioerr_truncate_recovers_within_bound_and_rejects_unrelated_ioerr()
    {
        if (!OperatingSystem.IsWindows()) return;

        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "SHM teardown recovery", "", null);
        string dbPath = FileSystemObjectWorkspace.DatabasePath(location);
        string shmPath = dbPath + "-shm";
        string walPath = dbPath + "-wal";

        // 1. Воспроизводим состояние после аварийного завершения процесса: оставленные -wal/-shm
        // и временно удерживаемая ядром Windows memory-mapped секция на -shm (вызывает SQLITE_IOERR_TRUNCATE = 1546).
        File.WriteAllBytes(walPath, []);
        File.WriteAllBytes(shmPath, new byte[32768]);

        var fs = new FileStream(shmPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
            fs, null, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        var view = mmf.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite);

        var releaseTask = Task.Run(async () =>
        {
            await Task.Delay(250);
            view.Dispose();
            mmf.Dispose();
        });

        try
        {
            using var reopened = Open(workspace, location);
            Assert.Equal(location.ObjectId, reopened.Catalog.Site.Id);
        }
        finally
        {
            await releaseTask;
        }

        // 2. Посторонний SQLITE_IOERR (например, SQLITE_IOERR_READ = 266 при блокировке страницы 2 БД) НЕ повторяется и падает немедленно.
        using (var pageLock = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            pageLock.Lock(4096, 4096);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var ex = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => Open(workspace, location));
            sw.Stop();
            Assert.Equal(10, ex.SqliteErrorCode);
            Assert.Equal(266, ex.SqliteExtendedErrorCode);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.8), $"Unrelated SQLITE_IOERR_READ should fail immediately, took {sw.Elapsed}.");
        }

        // 3. Проверка строгих границ фильтра: только расширенные коды -shm teardown и только при наличии файла -shm.
        File.WriteAllBytes(shmPath, new byte[32768]);
        Assert.True(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 1546), dbPath));
        Assert.False(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 10), dbPath));
        Assert.False(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 266), dbPath));
        Assert.False(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 778), dbPath));
        Assert.False(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 1034), dbPath));
        File.Delete(shmPath);
        Assert.False(DocSet.Infrastructure.Sqlite.SqliteSchema.IsTransientWindowsShmTeardownError(
            new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10, 1546), dbPath));
    }

    internal static int RunWorker(string root, string folder, string point)
    {
        void Pause(string step)
        {
            if (step != point) return;
            Console.WriteLine("REACHED " + point);
            Console.ReadLine();
        }

        var workspace = new SaveProbeWorkspace(new FileSystemObjectWorkspace(root), Pause);
        using var session = Open(workspace, new("Recognition crash", folder));
        var data = Data(session);
        var original = session.Catalog.ObjectMaterials.Single().Documents.Single();
        var attached = data.CaptureRecognitionOriginal(original)!;
        var target = new MaterialRecognitionTarget(Guid.NewGuid(), attached.MaterialId, original.Id, attached.Version!.Value,
            original.FileHash!, AttachedMaterialDocument.Fingerprint(original));
        var history = Store(folder);
        history.SaveBatch(new(Guid.NewGuid(), session.Catalog.Site.Id, session.Library.StoreId, DateTimeOffset.UtcNow, [target]));
        using var lease = history.TryOwnDocument(target.VersionId);
        var ledger = new CloudBudgetLedger(Path.Combine(root, "finance"));
        using var transport = new CloudVisionHttp(new Keys(), new Mock(), budget: ledger, mode: CloudProcessingMode.Controlled);
        var provider = new OpenRouterVisionProvider(transport);
        var reply = provider.ExtractRequisitesAsync(Profile(), Request(), default).GetAwaiter().GetResult();
        var charge = ledger.Read().Charges.Single();
        var operation = new CloudOperation(charge.AttemptId, charge.Created, Profile().Provider, Profile().Model,
            CloudRecognitionMode.DirectVision, AutomaticRequisiteSchema.PromptVersion, 1, reply.Usage, null);
        var answer = new AutomaticRecognitionEntry(Guid.NewGuid(), original.Id, target.MaterialId, target.VersionId,
            target.Sha256, DateTimeOffset.UtcNow, AutomaticRecognitionStatus.Recognized, "Fixture",
            [new(Requisite.Type, RequisiteRules.Label(RecognizedKind.Passport), ValueState.Found, Verification.FormatValid, new(1, 0, "Passport")),
             new(Requisite.Number, Number, ValueState.Found, Verification.FormatValid, new(1, 1, Number))], [1], operation,
            Group: new(1, 1, RecognizedKind.Passport, [1], [], false, new Dictionary<int, string> { [1] = "fixture" }),
            MayApplyFields: true, JobId: target.JobId, ObjectId: session.Catalog.Site.Id);
        history.RecordAutomatic(answer);
        var receipt = new MaterialRecognitionCheckpoint(target.JobId, MaterialRecognitionProgress.ResultReady, answer.Id, 1);
        history.SaveCheckpoint(receipt);
        Pause("result");
        receipt = receipt with { Progress = MaterialRecognitionProgress.Applying };
        history.SaveCheckpoint(receipt);
        if (!data.ApplyAutomaticRequisites(attached, answer, out var fields, out var blocks))
        {
            Console.WriteLine(string.Join("; ", blocks.Select(block => block.Reason)));
            return 3;
        }
        var draft = session.WriteDraft(new(CatalogState.From(session.Catalog), [], data.CollectLibraryChanges(),
            data.ObjectMaterialVersionEdits, null, []));
        Pause("memory");
        receipt = receipt with { AppliedFingerprint = AttachedMaterialDocument.Fingerprint(original), ApplicationFields = fields.ToArray() };
        history.SaveCheckpoint(receipt);
        Save(session, data, draft);
        Pause("saved");
        history.SaveCheckpoint(receipt with { Progress = MaterialRecognitionProgress.Finished });
        Pause("finished");
        return 0;
    }

    private static CloudProfile Profile() => new(ProfileId, "Fixture", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "fixture/model");
    private static CloudRequest Request() => new(CloudRecognitionMode.DirectVision, RecognizedKind.Passport, [new(1, [1, 2, 3], null)],
        StillApproved: () => true, OperationId: OperationId);
    private static JsonRecognitionStore Store(string folder) => new(Path.Combine(folder, ".docset", "recognition"));
    private static ObjectSession Open(IObjectWorkspace workspace, ObjectLocation location) =>
        ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
    private static ObjectData Data(ObjectSession session) => new(session.Catalog, () => session.InitialActs,
        session.Files, session.Location.Folder, session.Library.Folder, history: session.EditingHistory);
    private static void Save(ObjectSession session, ObjectData data, DraftEntry? draft) =>
        session.Save(data.CollectLibraryChanges(), new([], [], session.Catalog) { MaterialVersions = data.ObjectMaterialVersionEdits }, draft);

    private sealed class SaveProbeWorkspace(FileSystemObjectWorkspace workspace, Action<string> probe) : IObjectWorkspace
    {
        public string Root => workspace.Root;
        public IDocumentFiles Files { get; } = new FileSystemDocumentFiles(probe);
        public IReadOnlyList<ObjectLocation> ListObjects() => workspace.ListObjects();
        public ObjectLocation CreateObjectFolder(string name) => workspace.CreateObjectFolder(name);
        public ObjectLocation? TryLocate(string folder) => workspace.TryLocate(folder);
        public IObjectRepository Open(ObjectLocation location) => workspace.Open(location);
        public ISharedLibrary OpenLibrary() => workspace.OpenLibrary();
        public IDisposable? HoldEditingSession() => ((IObjectWorkspace)workspace).HoldEditingSession();
    }

    private sealed class Keys : ICloudKeys { public string Read(CloudProfile profile) => "fixture-crash-key"; }

    private sealed class Mock : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "stop",
                    message = new { content = "{}" } } }, usage = new { cost = .01m } })
            });
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
