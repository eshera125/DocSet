using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class RecognitionWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DocSet-J1-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Queue_recovers_interrupted_job_and_can_retry_after_cancellation_and_failure()
    {
        var store = new JsonRecognitionStore(_root);
        var pipeline = new ScriptedPipeline();
        var queue = new RecognitionQueue(store, pipeline);
        Directory.CreateDirectory(_root);
        var first = Assert.Single(queue.Enqueue([Source("паспорт.pdf", "synthetic input")], new()));
        store.Save(first with { State = RecognitionJobState.Running });
        Assert.Equal(RecognitionJobState.Interrupted, Assert.Single(queue.Jobs).State);
        Assert.Equal(first.Id, Assert.Single(queue.Enqueue([first.Path], new())).Id);

        using var cancellation = new CancellationTokenSource();
        pipeline.Read = token => { cancellation.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.RunAsync(first.Id, cancellation.Token));
        Assert.Equal(RecognitionJobState.Cancelled, Assert.Single(queue.Jobs).State);

        pipeline.Read = _ => throw new IOException("OCR отказал");
        await queue.RunAsync(first.Id, default);
        Assert.Equal(RecognitionJobState.Failed, Assert.Single(queue.Jobs).State);

        pipeline.Read = _ => Task.CompletedTask;
        var reopened = new RecognitionQueue(new JsonRecognitionStore(_root), pipeline);
        await reopened.RunAsync(first.Id, default);
        Assert.Equal(first.Id, Assert.Single(reopened.Jobs).Result?.Id);
    }

    [Fact]
    public async Task Queue_deduplicates_between_instances_and_refuses_a_second_live_worker()
    {
        Directory.CreateDirectory(_root);
        string path = Source("synthetic.pdf", "synthetic input");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new ScriptedPipeline { Read = async _ => { started.SetResult(); await release.Task; } };
        var rival = new ScriptedPipeline { Read = _ => throw new InvalidOperationException("Duplicate OCR") };
        var firstQueue = new RecognitionQueue(new JsonRecognitionStore(_root), worker);
        var secondQueue = new RecognitionQueue(new JsonRecognitionStore(_root), rival);
        var jobs = await Task.WhenAll(Task.Run(() => firstQueue.Enqueue([path], new())),
            Task.Run(() => secondQueue.Enqueue([path], new())));
        var id = Assert.Single(jobs[0]).Id;
        Assert.Equal(id, Assert.Single(jobs[1]).Id);
        var running = firstQueue.RunAsync(id, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.Equal(RecognitionJobState.Running, Assert.Single(secondQueue.Jobs).State);
            await secondQueue.RunAsync(id, default);
            Assert.Equal(RecognitionJobState.Running, Assert.Single(secondQueue.Jobs).State);
        }
        finally { release.SetResult(); await running; }
        await secondQueue.RunAsync(id, default);
        Assert.Equal(1, Assert.Single(secondQueue.Jobs).Attempts);
        File.WriteAllText(path, "replacement");
        await secondQueue.RunAsync(id, default);
        Assert.Equal(RecognitionJobState.Stale, Assert.Single(secondQueue.Jobs).State);
        Assert.NotEqual(id, Assert.Single(secondQueue.Enqueue([path], new())).Id);
    }

    [Fact]
    public async Task Queue_preserves_a_corrupt_entry_for_diagnosis_without_hiding_healthy_jobs()
    {
        Directory.CreateDirectory(_root);
        var queue = new RecognitionQueue(new JsonRecognitionStore(_root), new ScriptedPipeline());
        var valid = Assert.Single(queue.Enqueue([Source("valid.pdf", "synthetic input")], new()));
        string broken = Source($"job-{Guid.NewGuid():N}.json", "<broken>");
        Assert.Contains(queue.Jobs, job => job.State == RecognitionJobState.Failed);
        await queue.RunAsync(valid.Id, default);
        Assert.Contains(queue.Jobs, job => job.Id == valid.Id && job.State == RecognitionJobState.Ready);
        Assert.Equal("<broken>", File.ReadAllText(broken));
    }

    [Fact]
    public void Import_uses_versions_and_hash_dedup_preserves_originals_and_supports_undo()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Учебный объект", "", null);
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var material = Assert.Single(data.AddObjectMaterialsFromText("Кабель"));
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        var versions = Assert.IsAssignableFrom<IVersionedDocumentFiles>(session.Files);
        string original = Source("оригинал.png", "Синтетический оригинал");
        string pdf = Source("результат.pdf", "Синтетический результат");
        string alias = Source("синоним.pdf", "Синтетический результат");
        var run = new RecognitionResult(Guid.NewGuid(), new(original, Path.GetFileName(original), Hash(original), new FileInfo(original).Length),
            RecognizedKind.Passport, [new(1, RecognitionProvider.LocalOcr, [])], [], [], [], new());
        var requisites = new MaterialDocument { Kind = "Паспорт", Number = "б/н", DateText = "б/д", SheetCount = 1 };
        var doc = data.ApplyRecognition(material, null, requisites, pdf, Hash(pdf), [new(run, 1)], [], store);
        var duplicate = data.ApplyRecognition(material, null, requisites, alias, Hash(alias), [new(run, 1)], [], store);
        data.SelectObjectMaterial(material);
        Assert.Equal(doc.FilePath, duplicate.FilePath);
        Assert.True(data.ObjectDocuments.History.Undo());
        Assert.Same(doc, Assert.Single(material.Documents));
        Assert.True(data.ObjectDocuments.History.Redo());
        string historical = data.FullPath(doc)!;
        var oldHash = doc.FileHash;

        string replacement = Source("замена.pdf", "Другая версия");
        data.ApplyRecognition(material, doc, requisites, replacement, Hash(replacement), [new(run, 1)], [], store);
        Assert.NotEqual(oldHash, doc.FileHash);
        Assert.Equal(oldHash, Hash(historical));
        Assert.Equal("б/н", doc.Number);
        Assert.True(data.ObjectDocuments.History.Undo());
        Assert.Equal(oldHash, doc.FileHash);
        Assert.Equal("Синтетический оригинал", File.ReadAllText(original));
        var inventory = versions.Inventory(location.Folder);
        Assert.Contains(inventory.Versions, version => version.Sha256 == Hash(original) && version.OriginalName == "оригинал.png");
        Assert.Contains(inventory.Versions, version => version.Sha256 == Hash(replacement));
    }

    [Fact]
    public async Task Ollama_is_loopback_only_and_returns_evidence_bound_to_input_page()
    {
        using var client = new HttpClient(new ResponseHandler());
        var provider = new OllamaRecognitionProvider(client);
        Assert.Equal("local:latest", Assert.Single(await provider.ListModelsAsync(default)));
        var fields = await provider.ExtractAsync(new("local:latest", [new(2, RecognitionProvider.LocalPdfText, [new("Номер: П-01")])],
            false, (_, _) => throw new InvalidOperationException("Render should not run in text mode")), default);
        var value = Assert.Single(fields.Fields);
        Assert.Equal(new ProviderField(Requisite.Number, 2, "Номер: П-01", "П-01"), value);
    }

    [Fact]
    public async Task Hybrid_retains_image_and_pdf_candidates_when_they_disagree()
    {
        Directory.CreateDirectory(_root);
        string path = Source("сертификат.pdf", "Данные для имитации чтения PDF");
        const string original = "ЕАЭС RU С-RU.АБ01.В.12345/26";
        const string proposed = "ЕАЭС RU С-RU.АБ01.В.12346/26";
        var region = new PageRegion(.3, .2, .5, .03);
        var provider = new DisagreeingProvider(original, proposed, region);
        var rules = new RequisiteRules();
        var adapter = new FailingOcr();
        var pipeline = new RecognitionPipeline(new NumberText(original, region), adapter, adapter, rules, rules, rules, [provider]);

        var result = await pipeline.ReadAsync(Guid.NewGuid(), path,
            new(RecognitionMode.LocalWithOllama, "local:latest", UsePageImages: true), default);

        Assert.Empty(result.Errors);
        var number = result.Fields.Single(field => field.Field == Requisite.Number);
        Assert.Null(number.Value);
        Assert.Contains(number.NumberCandidates!, item => item.Provider == RecognitionProvider.LocalPdfText && item.Raw == original);
        Assert.Contains(number.NumberCandidates!, item =>
            item.Provider == RecognitionProvider.Ollama && item.Raw == proposed && item.Region == region &&
            item.Confidence is null && item.Basis.Contains("Последний знак", StringComparison.Ordinal));
    }

    private sealed class NumberText(string number, PageRegion region) : IPdfTextExtractor
    {
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) =>
            [new(1, RecognitionProvider.LocalPdfText, [new("Сертификат соответствия"), new(number, region)])];
    }

    private sealed class DisagreeingProvider(string original, string proposed, PageRegion region) : IRecognitionProvider
    {
        public RecognitionProvider Kind => RecognitionProvider.Ollama;

        public Task<ProviderResult> ExtractAsync(ProviderInput input, CancellationToken cancellationToken)
        {
            Assert.Equal(RecognizedKind.Certificate, input.DocumentKind);
            Assert.Contains(input.NumberCandidates!, item => item.Raw == original);
            return Task.FromResult(new ProviderResult(
                [new(Requisite.Number, 1, proposed, proposed, "Последний знак перед дробью — 6.", region, true)]));
        }
    }

    [Fact]
    public async Task Local_mode_leaves_a_readable_job_result_after_ocr_failure_without_transport()
    {
        Directory.CreateDirectory(_root);
        string path = Source("скан.png", "Данные для имитации отказа движка");
        var rules = new RequisiteRules();
        var provider = new NoNetworkProvider();
        var adapter = new FailingOcr();
        var local = new RecognitionPipeline(adapter, adapter, adapter, rules, rules, rules, [provider]);
        var result = await local.ReadAsync(Guid.NewGuid(), path, new(), default);
        Assert.False(provider.Called);
        Assert.Contains("движок недоступен", Assert.Single(result.Errors));
        Assert.True(Assert.Single(result.Pages).Unreadable);
        Assert.Contains(result.Fields, field => field.Field == Requisite.Number && field.State == ValueState.Unreadable);
    }

    private sealed class NoNetworkProvider : IRecognitionProvider
    {
        public bool Called { get; private set; }
        public RecognitionProvider Kind => RecognitionProvider.Ollama;
        public Task<ProviderResult> ExtractAsync(ProviderInput input, CancellationToken cancellationToken)
        {
            Called = true;
            throw new HttpRequestException("Сеть недоступна");
        }
    }

    private sealed class FailingOcr : IPdfTextExtractor, IImageOcr, IPageImages, IPageImageDocument
    {
        public int Count => 1;
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IPageImageDocument>(this);
        public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) => Task.FromResult(new PageImage([], 1, 1));
        public ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken) =>
            ValueTask.FromException<RecognizedPage>(new InvalidOperationException("движок недоступен"));
        public void Dispose() { }
    }

    private sealed class ResponseHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("127.0.0.1", request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath == "/api/tags")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { models = new[] { new { name = "local:latest" }, new { name = "example:cloud" } } }) };
            Assert.Equal("/api/chat", request.RequestUri.AbsolutePath);
            using var payload = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("object", payload.RootElement.GetProperty("format").GetProperty("type").GetString());
            string content = System.Text.Json.JsonSerializer.Serialize(new
            {
                fields = new[] { new { field = "Number", value = "П-01", quote = "Номер: П-01" } }
            });
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { message = new { content } }) };
        }
    }

    private sealed class ScriptedPipeline : IRecognitionPipeline
    {
        public Func<CancellationToken, Task> Read { get; set; } = _ => Task.CompletedTask;
        public async Task<RecognitionResult> ReadAsync(Guid id, string path, RecognitionOptions options, CancellationToken cancellationToken)
        {
            await Read(cancellationToken);
            return new(id, new(path, Path.GetFileName(path), Hash(path), new FileInfo(path).Length), RecognizedKind.Other, [], [], [], [], options);
        }
    }

    private string Source(string name, string contents)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
