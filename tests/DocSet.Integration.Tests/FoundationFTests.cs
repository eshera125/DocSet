using System.Net;
using System.Diagnostics;
using System.Text;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Workspace;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

public sealed class FoundationFTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DocSet-F-" + Guid.NewGuid().ToString("N"));
    private readonly CloudProfile _profile = new(Guid.NewGuid(), "Fixture", CloudProviderKind.OpenRouter,
        CloudEndpoints.OpenRouter, "fixture/model");

    [Fact]
    public void Atomic_recognition_write_can_replace_a_snapshot_while_another_reader_holds_it()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "shared.json");
        JsonRecognitionStore.WriteAtomic(path, new { State = "running" });
        using var snapshot = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        JsonRecognitionStore.WriteAtomic(path, new { State = "interrupted" });

        using var old = System.Text.Json.JsonDocument.Parse(snapshot);
        using var current = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("running", old.RootElement.GetProperty("State").GetString());
        Assert.Equal("interrupted", current.RootElement.GetProperty("State").GetString());
    }

    [Fact]
    public async Task Atomic_recognition_write_preserves_previous_snapshot_until_windows_reader_releases_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "shared.json");
        JsonRecognitionStore.WriteAtomic(path, "previous");
        using var failedReplace = new ManualResetEventSlim();
        Thread? writerThread = null;
        string? previous = null;
        Exception? readerError = null;
        var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        System.EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> onException = (_, args) =>
        {
            if (Thread.CurrentThread == writerThread && args.Exception is IOException error &&
                error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070497))
            {
                writerThread = null;
                try { previous = File.ReadAllText(path); }
                catch (Exception readError) { readerError = readError; }
                finally { reader.Dispose(); failedReplace.Set(); }
            }
        };

        AppDomain.CurrentDomain.FirstChanceException += onException;
        var pending = Task.Factory.StartNew(() => JsonRecognitionStore.WriteAtomic(path, "committed", () =>
        {
            var gate = RecognitionStorageLock.Acquire(Path.Combine(_root, "publish.lock"));
            writerThread = Thread.CurrentThread;
            return gate;
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Exception? assertionError = null;
        try
        {
            Assert.True(SpinWait.SpinUntil(() => failedReplace.IsSet || pending.IsCompleted, TimeSpan.FromSeconds(5)),
                "The writer didn't reach a failed publication attempt.");
            Assert.True(failedReplace.IsSet, "The writer completed without the expected sharing violation.");
            Assert.Null(readerError);
            Assert.Equal("\"previous\"", previous);
        }
        catch (Exception error) { assertionError = error; }
        finally
        {
            reader.Dispose();
            AppDomain.CurrentDomain.FirstChanceException -= onException;
        }
        try { await pending; }
        catch (Exception error) when (assertionError is not null) { throw new AggregateException(assertionError, error); }
        if (assertionError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(assertionError).Throw();
        Assert.Equal("\"committed\"", File.ReadAllText(path));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement()
    {
        var writer = new JsonRecognitionStore(_root);
        var reader = new JsonRecognitionStore(_root);
        var job = new RecognitionJob(Guid.NewGuid(), Path.Combine(_root, "fixture.pdf"), new(), RecognitionJobState.Running);
        writer.Save(job);
        using var start = new ManualResetEventSlim();
        var updates = Task.Run(() =>
        {
            start.Wait();
            for (int attempt = 1; attempt <= 400; attempt++) writer.Save(job with { Attempts = attempt });
        });
        start.Set();
        try
        {
            int previous = 0;
            for (int iteration = 0; iteration < 400; iteration++)
            {
                var listed = Assert.Single(reader.ReadJobs());
                var current = reader.ReadJob(job.Id);
                Assert.Equal(job.Id, listed.Id);
                Assert.InRange(listed.Attempts, previous, current.Attempts);
                previous = current.Attempts;
            }
        }
        finally { await updates; }
        Assert.Equal(400, reader.ReadJob(job.Id).Attempts);
    }

    [Fact]
    public async Task Long_held_snapshot_lock_in_another_process_times_out_cleanly_and_recovers()
    {
        var store = new JsonRecognitionStore(_root);
        var job = new RecognitionJob(Guid.NewGuid(), Path.Combine(_root, "fixture.pdf"), new(), RecognitionJobState.Running, Attempts: 1);
        store.Save(job);

        using var holder = Start("--hold-recognition-snapshots", _root);
        try
        {
            Assert.Equal("HELD", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));

            var readWatch = Stopwatch.StartNew();
            var readError = Assert.Throws<IOException>(() => store.ReadJob(job.Id));
            Assert.Contains("занято", readError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.InRange(readWatch.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(12));

            var saveError = Assert.Throws<IOException>(() => store.Save(job with { Attempts = 2 }));
            Assert.Contains("занято", saveError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        }
        finally
        {
            await Kill(holder);
        }

        await WaitForRelease(() => store.ReadJob(job.Id).Attempts == 1);
        Assert.Equal(job.Id, Assert.Single(store.ReadJobs()).Id);
        store.Save(job with { Attempts = 2 });
        Assert.Equal(2, store.ReadJob(job.Id).Attempts);
    }

    [Fact]
    public void Late_reconciliation_keeps_the_charge_in_its_original_utc_month()
    {
        var clock = new FixedTime(new(2026, 12, 31, 23, 55, 0, TimeSpan.Zero));
        var ledger = new CloudBudgetLedger(_root, clock);
        ledger.Configure(new([new("USD", 1m)], [Ceiling(_profile, .7m, 1m)]));
        using (var pending = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048)))
            pending.MarkSending();
        clock.Now = clock.Now.AddMinutes(10);
        ledger.Reconcile(Assert.Single(ledger.Read().Charges).Id, .7m);

        using var january = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048));
        Assert.Equal(2, ledger.Read().Charges.Count);
    }

    [Fact]
    public async Task Changing_the_transport_format_does_not_authorize_another_cloud_charge()
    {
        var ledger = Ledger(3m, .7m);
        using var http = CreateCountingTransport(_root, ledger);
        var provider = new OpenRouterVisionProvider(http);
        var input = CrashFixtureRequest();
        await provider.ExtractAsync(_profile, input, default);

        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            provider.ExtractAsync(_profile with { Output = CloudOutputFormat.JsonObject },
                input with { AttemptId = Guid.NewGuid() }, default));
        Assert.Equal(CloudFailure.AutomaticAttemptExists, error.Failure);
        Assert.Single(File.ReadAllLines(Path.Combine(_root, "http-calls.txt")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CloudProcessingMode.Controlled)]
    public async Task Budget_reserves_atomically_for_independent_profiles_and_counts_actual_overspend(CloudProcessingMode? mode)
    {
        var other = _profile with { Id = Guid.NewGuid() };
        var first = Ledger(1m, .7m, other);
        var second = new CloudBudgetLedger(_root);
        var results = await Task.WhenAll(Task.Run(() => TryReserve(first, _profile, mode)),
            Task.Run(() => TryReserve(second, other, mode)));
        using var entry = Assert.Single(results.OfType<CloudBudgetLedger.Reservation>());
        entry.MarkSending();
        entry.Complete(new(2, 3, 1.3m), new(200, ResponseId: "gen-fixture"));
        entry.Complete(new(2, 3, .7m), new(200));
        Assert.Equal(1.3m, Assert.Single(second.Read().Charges).Actual);
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(
            () => second.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048), mode: mode)).Failure);
    }

    [Fact]
    public async Task Shared_transport_preserves_ambiguous_spend_and_requires_explicit_retry()
    {
        var ledger = Ledger(3m, .7m);
        using var handler = new Stub(_ => throw new HttpRequestException("private transport detail"));
        using var http = new CloudVisionHttp(new Keys(), handler, budget: ledger);
        var provider = new OpenRouterVisionProvider(http);
        var input = new CloudRequest(CloudRecognitionMode.DirectVision, RecognizedKind.Passport,
            [new(1, [0xff, 0xd8, 0xff], null)], StillApproved: () => true);
        Assert.Equal(CloudFailure.Transport, (await Assert.ThrowsAsync<CloudRequestException>(
            () => provider.ExtractAsync(_profile, input, default))).Failure);
        Assert.Equal(CloudFailure.AutomaticAttemptExists, (await Assert.ThrowsAsync<CloudRequestException>(
            () => provider.ExtractAsync(_profile, input, default))).Failure);
        Assert.Equal(1, handler.Count);
        Assert.Equal(CloudFailure.Transport, (await Assert.ThrowsAsync<CloudRequestException>(
            () => provider.ExtractAsync(_profile, input with { ConfirmAdditionalCharge = (_, _) => Task.FromResult(true) }, default))).Failure);
        Assert.Equal(2, handler.Count);
        Assert.All(ledger.Read().Charges, charge =>
        {
            Assert.Equal(CloudChargeState.Unknown, charge.State);
            Assert.Null(charge.Actual);
            Assert.Equal(.7m, CloudBudgetLedger.Held(charge));
        });
        var first = ledger.Read().Charges[0];
        ledger.Reconcile(first.Id, .12m);
        Assert.Equal(.12m, ledger.Read().Charges[0].Actual);
        Assert.NotNull(ledger.Read().Charges[0].ReconciledAt);
        string disk = File.ReadAllText(Path.Combine(_root, "budget.json"));
        Assert.DoesNotContain(Keys.Secret, disk);
        Assert.DoesNotContain("private transport detail", disk);
    }

    [Fact]
    public async Task Confirmed_charge_without_a_saved_answer_requires_a_new_explicit_attempt()
    {
        var ledger = Ledger(3m, .7m);
        using var holder = Start("--hold-confirmed-cloud-response", _root, _profile.Id.ToString());
        try
        {
            Assert.Equal("RESPONSE", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(CloudChargeState.Confirmed, Assert.Single(ledger.Read().Charges).State);
        }
        finally { await Kill(holder); }

        string calls = Path.Combine(_root, "http-calls.txt");
        Assert.Single(File.ReadAllLines(calls));
        var recoveredLedger = new CloudBudgetLedger(_root);
        using var reopened = CreateCountingTransport(_root, recoveredLedger);
        var provider = new OpenRouterVisionProvider(reopened);
        var second = CrashFixtureRequest();
        Assert.Equal(CloudFailure.AutomaticAttemptExists, (await Assert.ThrowsAsync<CloudRequestException>(
            () => provider.ExtractAsync(_profile, second, default))).Failure);
        Assert.Single(File.ReadAllLines(calls));
        Assert.Single(recoveredLedger.Read().Charges);

        await provider.ExtractAsync(_profile, second with { ConfirmAdditionalCharge = (_, _) => Task.FromResult(true) }, default);
        Assert.Equal(2, File.ReadAllLines(calls).Length);
        Assert.Equal(2, recoveredLedger.Read().Charges.Count);
    }

    internal static CloudRequest CrashFixtureRequest() => new(CloudRecognitionMode.DirectVision, RecognizedKind.Passport,
        [new(1, [0xff, 0xd8, 0xff], null)], AttemptId: Guid.NewGuid(), StillApproved: () => true);

    internal static CloudVisionHttp CreateCountingTransport(string root, CloudBudgetLedger ledger) =>
        new(new Keys(), new Stub(_ =>
        {
            File.AppendAllLines(Path.Combine(root, "http-calls.txt"), ["POST"]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"id":"gen-fixture","choices":[{"finish_reason":"stop","message":{"content":"{}"}}],
                     "usage":{"prompt_tokens":12,"completion_tokens":21,"cost":0.005}}
                    """)
            };
        }), budget: ledger);

    [Fact]
    public async Task Revocation_between_reservation_and_dispatch_releases_amount_without_a_request()
    {
        var ledger = Ledger(1m, .7m);
        using var handler = new Stub(_ => throw new InvalidOperationException("Request reached transport"));
        using var http = new CloudVisionHttp(new Keys(), handler, budget: ledger);
        int checks = 0;
        var request = new CloudRequest(CloudRecognitionMode.DirectVision, RecognizedKind.Other,
            [new(1, [0xff, 0xd8, 0xff], null)], StillApproved: () => Interlocked.Increment(ref checks) == 1);
        var error = await Assert.ThrowsAsync<CloudRequestException>(() =>
            new OpenRouterVisionProvider(http).ExtractAsync(_profile, request, default));
        Assert.Equal(CloudFailure.ConsentRevoked, error.Failure);
        Assert.Equal(0, handler.Count);
        Assert.Equal(CloudChargeState.NotSent, Assert.Single(ledger.Read().Charges).State);
    }

    [Fact]
    public void Budget_separates_currencies_and_carries_unknown_exposure_between_months()
    {
        var clock = new FixedTime(new(2026, 12, 31, 23, 55, 0, TimeSpan.Zero));
        var ledger = new CloudBudgetLedger(_root, clock);
        var euros = _profile with { Id = Guid.NewGuid() };
        ledger.Configure(new([new("USD", 1m), new("EUR", 1m)],
            [Ceiling(_profile, .7m, 1m), Ceiling(euros, .7m, 1m) with { Currency = "EUR" }]));
        using (var reserved = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048))) reserved.MarkSending();
        clock.Now = clock.Now.AddMinutes(10);
        Assert.Equal(CloudFailure.BudgetExceeded, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048))).Failure);
        using var allowed = ledger.Reserve(euros, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048));
        Assert.Equal(CloudFailure.UnknownPrice, Assert.Throws<CloudRequestException>(() =>
            ledger.Reserve(_profile with { Model = "other/model" }, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048))).Failure);
    }

    [Fact]
    public void Diagnostic_export_and_retention_exclude_secrets_and_preserve_pending_runs()
    {
        var store = new AiTestingStore(_root);
        var test = new AiTestCase(Guid.NewGuid(), DateTimeOffset.UtcNow, "private-document.pdf",
            new string('A', 64), 1, [1], "fixture", new Dictionary<Requisite, string>
            {
                [Requisite.Number] = "private-number " + Keys.Secret
            }, []);
        var run = new AiTestRun(Guid.NewGuid(), DateTimeOffset.UtcNow, CloudProviderKind.OpenRouter, "fixture/model",
            null, null, CloudRecognitionMode.DirectVision, CloudOutputFormat.JsonObject, AiTestStatus.Pending);
        store.SaveRun(test, run);
        Assert.Equal(0, store.Cleanup(null));
        store.SaveRun(test, run with { Status = AiTestStatus.Succeeded });
        var basic = Path.Combine(_root, "basic.json");
        var extended = Path.Combine(_root, "extended.json");
        AiTestingStore.Export(basic, test);
        AiTestingStore.Export(extended, test, true, [Keys.Secret]);
        Assert.DoesNotContain("private-document", File.ReadAllText(basic));
        Assert.DoesNotContain("private-number", File.ReadAllText(basic));
        Assert.DoesNotContain(Keys.Secret, File.ReadAllText(extended));
        Assert.Contains("private-number", File.ReadAllText(extended));
        Assert.True(store.DetailedBytes() > 0);
        Assert.Equal(0, store.Cleanup(DateTimeOffset.UtcNow.AddDays(-30)));
        Assert.True(store.Cleanup(DateTimeOffset.UtcNow.AddDays(1)) > 0);
        Assert.Equal(0, store.DetailedBytes());
        Assert.True(Assert.Single(Assert.Single(store.ReadHistory().Cases).Runs).DetailsRemoved);
    }

    [Theory]
    [InlineData("reserve", CloudChargeState.NotSent)]
    [InlineData("send", CloudChargeState.Unknown)]
    public async Task Budget_recovers_a_crashed_process_without_losing_possible_spend(string phase, CloudChargeState expected)
    {
        var ledger = Ledger(1m, .7m);
        using var holder = Start("--hold-cloud-reserve", _root, _profile.Id.ToString(), phase);
        try
        {
            Assert.Equal("HELD", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            using var rival = Start("--hold-cloud-reserve", _root, _profile.Id.ToString(), "reserve");
            Assert.Equal("BudgetExceeded", await rival.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            await rival.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { await Kill(holder); }
        await WaitForRelease(() => Assert.Single(ledger.Read().Charges).State == expected);
    }

    [Fact]
    public async Task Queue_preserves_running_state_across_processes_and_recovers_after_a_crash()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "test.pdf");
        File.WriteAllText(path, "synthetic input");
        var queue = new RecognitionQueue(new JsonRecognitionStore(_root), new HashPipeline());
        var job = Assert.Single(queue.Enqueue([path], new()));
        using var holder = Start("--hold-recognition-job", _root, job.Id.ToString());
        try
        {
            Assert.Equal("RUNNING", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(RecognitionJobState.Running, Assert.Single(queue.Jobs).State);
            using var rival = Start("--hold-recognition-job", _root, job.Id.ToString());
            Assert.Equal("BUSY", await rival.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            await rival.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { await Kill(holder); }
        await WaitForRelease(() => Assert.Single(queue.Jobs).State == RecognitionJobState.Interrupted);
        await queue.RunAsync(job.Id, default);
        Assert.Equal(RecognitionJobState.Ready, Assert.Single(queue.Jobs).State);
    }

    [Fact]
    public void Backup_restores_batch_metadata_but_excludes_content_and_does_not_restore_user_finances()
    {
        string source = Path.Combine(_root, "workspace");
        string backup = Path.Combine(_root, "backup");
        string restored = Path.Combine(_root, "restored");
        var workspace = new FileSystemObjectWorkspace(source);
        var location = ObjectSetup.Create(workspace, "Recognition fixture", "", null);
        Guid libraryId;
        using (var library = workspace.OpenLibrary()) libraryId = library.StoreId;
        var plan = new MaterialRecognitionBatch(Guid.NewGuid(), location.ObjectId!.Value, libraryId,
            DateTimeOffset.UtcNow, [new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                new string('A', 64), new string('B', 64))], CloudConsentId: Guid.NewGuid());
        var target = Assert.Single(plan.Targets);
        string queue = Path.Combine(location.Folder, ".docset", "recognition");
        var store = new JsonRecognitionStore(queue);
        store.SaveBatch(plan);
        store.SaveCheckpoint(new(target.JobId, MaterialRecognitionProgress.ResultReady, Guid.NewGuid(), 1));
        var job = Guid.NewGuid();
        var v2 = plan with
        {
            Id = Guid.NewGuid(), ContractVersion = 2, CloudConsentId = null, PolicyRevision = Guid.NewGuid(),
            Scope = DocSet.Domain.Library.MaterialDocumentScope.Object, Targets = [], RouteFingerprint = new string('C', 64),
            Items = [new(job, 1, target.MaterialId, "fixture.pdf")]
        };
        store.SaveBatch(v2);
        store.SaveCheckpoint(new(job, MaterialRecognitionProgress.Processing, Attempts: 1, BatchId: v2.Id,
            Target: target with { JobId = job, OriginalName = "fixture.pdf" }));
        File.WriteAllText(Path.Combine(queue, "cloud-sensitive.json"), Keys.Secret);
        File.WriteAllText(Path.Combine(queue, $"document-{target.VersionId:N}.lock"), Keys.Secret);
        var ledger = Ledger(3m, .7m);
        using (var reserved = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048))) reserved.MarkSending();
        var backupService = new WorkspaceBackup("fixture");
        var manifest = backupService.Create(source, backup);
        Assert.All(manifest.Files, file => Assert.DoesNotContain(Keys.Secret,
            Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(backup, "workspace", file.Path)))));
        Assert.DoesNotContain(manifest.Files, file => file.Path.Contains("budget.json") || file.Path.EndsWith(".lock"));
        backupService.Restore(backup, restored);
        string relative = Path.GetRelativePath(source, queue);
        var recovered = new JsonRecognitionStore(Path.Combine(restored, relative));
        var batches = recovered.ReadBatches();
        Assert.Equal(2, batches.Count);
        Assert.Contains(batches, b => b.Id == plan.Id && b.ContractVersion == 1);
        Assert.Equal(job, Assert.Single(batches.Single(b => b.Id == v2.Id).Targets).JobId);
        Assert.All(batches, b => { Assert.Null(b.CloudConsentId); Assert.Null(b.PolicyRevision); Assert.Null(b.RouteFingerprint); });
        Assert.Equal(MaterialRecognitionProgress.NeedsReview, recovered.ReadCheckpoint(job).Progress);
        Assert.Equal(MaterialRecognitionProgress.NeedsReview, recovered.ReadCheckpoint(target.JobId).Progress);
        Assert.Equal(CloudChargeState.Unknown, Assert.Single(ledger.Read().Charges).State);
    }

    [Fact]
    public async Task Two_models_keep_separate_answers_for_the_same_pdf()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "original.pdf");
        File.WriteAllText(source, "same pdf");
        var objectId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var pipeline = new HashPipeline();
        var store = new JsonRecognitionStore(_root);
        foreach (var model in new[] { "fixture/first", "fixture/second" })
        {
            var result = await pipeline.ReadAsync(Guid.NewGuid(), source, new(), default);
            store.SaveManualResult(objectId, materialId, result with
            {
                Cloud = new(result.Id, DateTimeOffset.UtcNow, CloudProviderKind.OpenRouter, model,
                    CloudRecognitionMode.DirectVision, "fixture", 1, null, null)
            });
        }
        Assert.Equal(2, Directory.GetFiles(_root, "manual-*.json").Length);
        Assert.Equal("fixture/second", (await store.ReadManualResultAsync(objectId, materialId, source, default))?.Cloud?.Model);
    }

    [Fact]
    public async Task Legacy_manual_result_remains_readable_alongside_new_history()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "legacy.pdf");
        File.WriteAllText(source, "synthetic legacy source");
        Guid objectId = Guid.NewGuid(), materialId = Guid.NewGuid();
        var legacy = await new HashPipeline().ReadAsync(Guid.NewGuid(), source, new(), default);
        string legacyKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{objectId:N}|{materialId:N}|{Path.GetFullPath(source).ToUpperInvariant()}|{legacy.Source.Sha256}")));
        string fixture = Path.Combine(_root, $"manual-{legacyKey}.json");
        string old = System.Text.Json.JsonSerializer.Serialize(new { ObjectId = objectId, MaterialId = materialId, Result = legacy });
        File.WriteAllText(fixture, old);
        var store = new JsonRecognitionStore(_root);
        var before = Assert.Single(await store.ReadManualHistoryAsync(objectId, materialId, source, default));
        Assert.True(before.Legacy);
        Assert.Equal(legacy.Id, before.Result.Id);
        Assert.Null(before.Result.Cloud);

        var newer = legacy with { Id = Guid.NewGuid() };
        store.SaveManualResult(objectId, materialId, newer);
        var history = await store.ReadManualHistoryAsync(objectId, materialId, source, default);
        Assert.Equal(new[] { newer.Id, legacy.Id }, history.Select(item => item.Result.Id));
        Assert.Equal(old, File.ReadAllText(fixture));
    }

    [Fact]
    public async Task Single_result_survives_reopen_and_requires_the_same_object_card_and_bytes()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "original.pdf");
        File.WriteAllText(source, "original revision");
        var objectId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var result = await new HashPipeline().ReadAsync(Guid.NewGuid(), source, new(), default);
        new JsonRecognitionStore(_root).SaveManualResult(objectId, materialId, result);

        var reopened = new JsonRecognitionStore(_root);
        Assert.Equal(result.Id, (await reopened.ReadManualResultAsync(objectId, materialId, source, default))?.Id);
        Assert.Null(await reopened.ReadManualResultAsync(Guid.NewGuid(), materialId, source, default));
        Assert.Null(await reopened.ReadManualResultAsync(objectId, Guid.NewGuid(), source, default));
        File.WriteAllText(source, "changed revision ");
        Assert.Null(await reopened.ReadManualResultAsync(objectId, materialId, source, default));
        Assert.Empty(reopened.ReadJobs());
    }

    [Fact]
    public async Task Queue_does_not_execute_a_record_with_another_jobs_identity()
    {
        Directory.CreateDirectory(_root);
        string source = Path.Combine(_root, "input.pdf");
        File.WriteAllText(source, "synthetic input");
        var store = new JsonRecognitionStore(_root);
        var queue = new RecognitionQueue(store, new HashPipeline());
        var job = Assert.Single(queue.Enqueue([source], new()));
        string record = Path.Combine(_root, $"job-{job.Id:N}.json");
        var wrong = job with { Id = Guid.NewGuid() };
        File.WriteAllText(record, System.Text.Json.JsonSerializer.Serialize(wrong));
        Assert.Equal(RecognitionJobState.Failed, Assert.Single(queue.Jobs).State);
        await Assert.ThrowsAsync<InvalidDataException>(() => queue.RunAsync(job.Id, default));
        Assert.Equal(wrong, System.Text.Json.JsonSerializer.Deserialize<RecognitionJob>(File.ReadAllText(record)));
    }

    [Fact]
    public void Measure_checkpoint_and_financial_reservation_disk_writes()
    {
        var ledger = Ledger(3m, .7m);
        var store = new JsonRecognitionStore(_root);
        var checkpoint = new MaterialRecognitionCheckpoint(Guid.NewGuid(), MaterialRecognitionProgress.ResultReady, Guid.NewGuid(), 1);
        var timer = Stopwatch.StartNew();
        store.SaveCheckpoint(checkpoint);
        double checkpointMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        using var reserve = ledger.Reserve(_profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048));
        double reserveMs = timer.Elapsed.TotalMilliseconds;
        Assert.Equal(checkpoint, store.ReadCheckpoint(checkpoint.JobId));
        Assert.Equal(CloudChargeState.Reserved, Assert.Single(ledger.Read().Charges).State);
        output.WriteLine($"checkpointFlushMs={checkpointMs:F2} cloudReserveFlushMs={reserveMs:F2}");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(500)]
    public async Task Measure_local_queue_batches(int count)
    {
        Directory.CreateDirectory(_root);
        string[] paths = Enumerable.Range(0, count).Select(i => Path.Combine(_root, $"input-{i}.pdf")).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "synthetic input");
        string records = Path.Combine(_root, "queue");
        var pipeline = new HashPipeline();
        var queue = new RecognitionQueue(new JsonRecognitionStore(records), pipeline);
        long startHeap = GC.GetTotalMemory(forceFullCollection: false);
        var timer = Stopwatch.StartNew();
        var jobs = paths.Chunk(RecognitionLimits.MaxFiles).SelectMany(chunk => queue.Enqueue(chunk, new())).ToArray();
        double enqueueMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        Assert.Equal(count, queue.Jobs.Count);
        double openMs = timer.Elapsed.TotalMilliseconds;
        var store = new JsonRecognitionStore(records);
        store.Save(jobs[0] with { State = RecognitionJobState.Running });
        var reopened = new RecognitionQueue(store, pipeline);
        timer.Restart();
        Assert.Equal(RecognitionJobState.Interrupted, reopened.Jobs.Single(job => job.Id == jobs[0].Id).State);
        double recoverMs = timer.Elapsed.TotalMilliseconds;
        await reopened.RunAsync(jobs[0].Id, default);
        Assert.Equal(RecognitionJobState.Ready, store.ReadJob(jobs[0].Id).State);
        output.WriteLine($"count={count} enqueueMs={enqueueMs:F1} openMs={openMs:F1} recoverMs={recoverMs:F1} " +
            $"managedHeapDelta={GC.GetTotalMemory(false) - startHeap} journalBytes={Directory.EnumerateFiles(records).Sum(path => new FileInfo(path).Length)}");
    }

    internal static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(EditingProcess).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    internal static async Task Kill(Process process)
    {
        if (!process.HasExited) process.Kill();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task WaitForRelease(Func<bool> check)
    {
        var started = Stopwatch.StartNew();
        while (!check())
        {
            if (started.Elapsed >= TimeSpan.FromSeconds(5))
                throw new TimeoutException("The operating system did not release the crashed worker's file handle.");
            await Task.Delay(25);
        }
    }

    private sealed class HashPipeline : IRecognitionPipeline
    {
        public Task<RecognitionResult> ReadAsync(Guid id, string path, RecognitionOptions options, CancellationToken token)
        {
            var bytes = File.ReadAllBytes(path);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            return Task.FromResult(new RecognitionResult(id, new(path, Path.GetFileName(path), hash, bytes.Length),
                RecognizedKind.Other, [], [], [], [], options));
        }
    }

    private CloudBudgetLedger Ledger(decimal budget, decimal cap, CloudProfile? other = null)
    {
        var ledger = new CloudBudgetLedger(_root);
        var ceilings = other is null ? new[] { Ceiling(_profile, cap, budget) } :
            new[] { Ceiling(_profile, cap, budget), Ceiling(other, cap, budget) };
        ledger.Configure(new([new("USD", budget)], ceilings));
        return ledger;
    }

    private static CloudRequestCeiling Ceiling(CloudProfile profile, decimal cap, decimal budget) =>
        new(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, "USD", cap, budget, budget, AllowManualEstimate: true);

    private static CloudBudgetLedger.Reservation? TryReserve(CloudBudgetLedger ledger, CloudProfile profile, CloudProcessingMode? mode)
    {
        try { return ledger.Reserve(profile, Guid.NewGuid(), Guid.NewGuid(), new(1, 1, 100, 50, 2048), mode: mode); }
        catch (CloudRequestException error) when (error.Failure == CloudFailure.BudgetExceeded) { return null; }
    }

    private sealed class Keys : ICloudKeys
    {
        public const string Secret = "synthetic-control-key";
        public string Read(CloudProfile profile) => Secret;
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
