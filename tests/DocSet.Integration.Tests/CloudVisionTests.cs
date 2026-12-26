using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

public sealed class CloudVisionTests : IDisposable
{
    private const string Key = "private-mock-key-7843";
    private const string Valid = """
        {"type":"passport","type_source":{"page":1,"quote":"Паспорт"},"number":{"page":1,"quote":"Паспорт № P-02","value":"P-02"},
        "issued":{"page":1,"quote":"Дата выдачи 01.05.2026","value":"01.05.2026"},"expires":null,
        "manufacturer":{"page":1,"quote":"Изготовитель Завод","value":"Завод"},"product":null,
        "models":{"page":1,"quote":"Модели M-1, M-2","value":["M-1","M-2"]}}
        """;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DocSet-J2-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, CloudOutputFormat.JsonSchema)]
    [InlineData(CloudProviderKind.OpenAiCompatible, CloudEndpoints.OpenAi, CloudOutputFormat.JsonSchema)]
    [InlineData(CloudProviderKind.OpenAiCompatible, "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", CloudOutputFormat.JsonObject)]
    [InlineData(CloudProviderKind.Gemini, CloudEndpoints.Gemini, CloudOutputFormat.JsonSchema)]
    public async Task Provider_wire_formats_keep_credentials_in_headers(CloudProviderKind kind, string endpoint, CloudOutputFormat format)
    {
        bool gemini = kind == CloudProviderKind.Gemini;
        bool router = kind == CloudProviderKind.OpenRouter;
        var profile = Profile(kind, endpoint) with { Output = format };
        var mock = new MockApi(async (request, token) =>
        {
            Assert.StartsWith(endpoint + "/", request.RequestUri!.AbsoluteUri);
            Assert.Equal("", request.RequestUri.Query);
            Assert.Equal(gemini ? null : Key, request.Headers.Authorization?.Parameter);
            if (gemini) Assert.Equal(Key, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            string body = await request.Content!.ReadAsStringAsync(token);
            Assert.DoesNotContain(Key, body);
            using var json = JsonDocument.Parse(body);
            var data = json.RootElement;
            if (gemini)
            {
                Assert.EndsWith("/models/vision-1:generateContent", request.RequestUri.AbsolutePath);
                Assert.Contains("данные", data.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
                var parts = data.GetProperty("contents")[0].GetProperty("parts");
                Assert.Contains("OCR", parts[0].GetProperty("text").GetString());
                Assert.Equal("AQID", parts[1].GetProperty("inlineData").GetProperty("data").GetString());
                var config = data.GetProperty("generationConfig");
                Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
                Assert.Equal("object", config.GetProperty("responseJsonSchema").GetProperty("type").GetString());
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = Valid } } } } },
                        usageMetadata = new { promptTokenCount = 12, candidatesTokenCount = 21, thoughtsTokenCount = 3 }
                    })
                };
            }
            Assert.EndsWith("/chat/completions", request.RequestUri.AbsolutePath);
            Assert.Equal("vision-1", data.GetProperty("model").GetString());
            Assert.Equal(2048, data.GetProperty(router ? "max_tokens" : "max_completion_tokens").GetInt32());
            Assert.Equal(format == CloudOutputFormat.JsonSchema ? "json_schema" : "json_object",
                data.GetProperty("response_format").GetProperty("type").GetString());
            var message = data.GetProperty("messages")[1].GetProperty("content");
            Assert.Contains("Страница оригинала 1", message[0].GetProperty("text").GetString());
            Assert.Equal("data:image/jpeg;base64,AQID", message[1].GetProperty("image_url").GetProperty("url").GetString());
            if (router)
            {
                Assert.True(data.GetProperty("provider").GetProperty("require_parameters").GetBoolean());
                Assert.False(data.GetProperty("provider").GetProperty("allow_fallbacks").GetBoolean());
                Assert.True(data.GetProperty("provider").GetProperty("zdr").GetBoolean());
            }
            else Assert.False(data.TryGetProperty("provider", out _));
            return Chat(Valid);
        });
        var reply = await Adapter(kind, mock).ExtractAsync(profile,
            new(CloudRecognitionMode.TextAndVision, RecognizedKind.Passport, [new(1, [1, 2, 3], "Текст OCR")]), default);
        Assert.Equal(12, reply.Usage.InputTokens);
        Assert.Equal(gemini ? 24 : 21, reply.Usage.OutputTokens);
        Assert.Equal(router ? 0.005m : null, reply.Usage.ActualUsd);
        Assert.Equal(RecognizedKind.Passport, CloudRequisiteSchema.Parse(reply.Json, new HashSet<int> { 1 }, 3,
            RecognitionProvider.OpenRouterVision).Kind);
        Assert.Equal(1, mock.Calls);
    }

    [Theory]
    [InlineData(401, CloudFailure.Unauthorized)]
    [InlineData(402, CloudFailure.Billing)]
    [InlineData(429, CloudFailure.RateLimit)]
    [InlineData(404, CloudFailure.ModelUnavailable)]
    [InlineData(413, CloudFailure.TooLarge)]
    [InlineData(307, CloudFailure.Redirect)]
    [InlineData(500, CloudFailure.Transport)]
    public async Task Http_errors_do_not_retry_or_surface_response_bodies(int code, CloudFailure expected)
    {
        var mock = new MockApi((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)code)
        {
            Content = new StringContent(Key + " internal payload"),
            Headers = { Location = new Uri("https://redirect.example.org/other") }
        }));
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => Adapter(CloudProviderKind.OpenRouter, mock)
            .ExtractAsync(Profile(), Request(), default));
        Assert.Equal(expected, error.Failure);
        Assert.DoesNotContain(Key, error.ToString());
        Assert.Equal(1, mock.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Manual_and_ai_test_entrypoints_count_zero_transport_calls_when_finance_refuses(
        bool aiTest, bool exhausted)
    {
        string path = Source("financial-fixture.pdf", "Synthetic document");
        var profile = Profile();
        var ledger = new CloudBudgetLedger(Path.Combine(_root, "finance"));
        ledger.SetLimit(new("USD", exhausted ? 0m : 3m),
            new(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, "USD", .1m, 3m, 3m,
                AllowManualEstimate: true));
        using var mock = new MockApi((_, _) => Task.FromResult(Chat(Valid)));
        using var http = new CloudVisionHttp(new MockKeys(), mock, budget: ledger, requireFinancialApproval: true);
        var raster = new Raster(new RecognizedPage(1, RecognitionProvider.LocalPdfText, []));
        var cloud = new CloudRecognition(raster, raster, raster, [new OpenRouterVisionProvider(http)]);
        var plan = await cloud.PrepareAsync(path, CloudRecognitionMode.DirectVision, default);
        var quote = exhausted ? ledger.Quote(profile)?.Approval : null;
        var expected = exhausted ? CloudFailure.BudgetExceeded : CloudFailure.PriceChanged;
        if (aiTest)
        {
            var runner = new AiTestRunner(cloud, new AiTestingStore(Path.Combine(_root, "testing")));
            var run = await runner.RunAsync(AiTestCase.Create(plan, [1]), plan, profile,
                new("fixture/route", CloudTokenParameter.MaxTokens), _ => Task.FromResult(true), default, financialApproval: quote);
            Assert.Equal(expected, run?.Failure);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<CloudRequestException>(
                () => cloud.ReadAsync(plan.Approve(profile, RecognizedKind.Passport, [1], financialApproval: quote), default));
            Assert.Equal(expected, failure.Failure);
        }

        Assert.Equal(0, mock.Calls);
        Assert.Empty(ledger.Read().Charges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderManaged_manual_and_ai_test_entrypoints_succeed_without_price_or_budget(bool aiTest)
    {
        string path = Source("provider-managed-fixture.pdf", "Synthetic document");
        var profile = Profile();
        var ledger = new CloudBudgetLedger(Path.Combine(_root, "finance-pm"));
        ledger.SetLimit(new("USD", 0m),
            new(profile.Id, profile.Model, CloudEndpoints.Validate(profile).AbsoluteUri, "USD", 0m, 0m, 0m, PerBatch: 0m));
        using var mock = new MockApi((_, _) => Task.FromResult(Chat(Valid)));
        using var http = CloudVisionHttp.CreateProviderManagedForTest(new MockKeys(), mock, ledger, policyRevision: Guid.NewGuid());
        var raster = new Raster(new RecognizedPage(1, RecognitionProvider.LocalPdfText, []));
        var cloud = new CloudRecognition(raster, raster, raster, [new OpenRouterVisionProvider(http)]);
        var plan = await cloud.PrepareAsync(path, CloudRecognitionMode.DirectVision, default);
        if (aiTest)
        {
            var runner = new AiTestRunner(cloud, new AiTestingStore(Path.Combine(_root, "testing-pm")));
            var run = await runner.RunAsync(AiTestCase.Create(plan, [1]), plan, profile,
                new("fixture/route", CloudTokenParameter.MaxTokens), _ => Task.FromResult(true), default);
            Assert.Equal(AiTestStatus.Succeeded, run?.Status);
        }
        else
        {
            var result = await cloud.ReadAsync(plan.Approve(profile, RecognizedKind.Passport, [1]), default);
            Assert.Equal("P-02", result.Fields.Single(f => f.Field == Requisite.Number).Value);
        }

        Assert.Equal(1, mock.Calls);
        var charge = Assert.Single(ledger.Read().Charges);
        Assert.Equal(CloudAdmissionStrategy.ProviderManaged, charge.AdmissionStrategy);
        Assert.Equal(0m, charge.Reserved);
    }

    [Fact]
    public async Task Timeout_and_echoed_api_key_are_rejected_without_retry()
    {
        var timeout = new MockApi(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Chat(Valid);
        });
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => Adapter(CloudProviderKind.OpenRouter, timeout,
            TimeSpan.FromMilliseconds(100)).ExtractAsync(Profile(), Request(), default));
        Assert.Equal(CloudFailure.Timeout, error.Failure);
        Assert.Equal(1, timeout.Calls);
        var echo = new MockApi((_, _) => Task.FromResult(Chat(Valid.Replace("P-02", Key, StringComparison.Ordinal))));
        error = await Assert.ThrowsAsync<CloudRequestException>(() => Adapter(CloudProviderKind.OpenRouter, echo)
            .ExtractAsync(Profile(), Request(), default));
        Assert.Equal(CloudFailure.InvalidResponse, error.Failure);
        Assert.DoesNotContain(Key, error.ToString());
    }

    [Fact]
    public async Task Https_mock_receives_one_request_and_transport_blocks_redirect()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=api.example.org", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var endpoint = (IPEndPoint)server.LocalEndpoint;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var receive = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(token);
            await using var ssl = new SslStream(client.GetStream());
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
            using var reader = new StreamReader(ssl, Encoding.ASCII, leaveOpen: true);
            var headers = new List<string>();
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line) headers.Add(line);
            const string lengthHeader = "Content-Length:";
            int length = int.Parse(headers.Single(line => line.StartsWith(lengthHeader, StringComparison.OrdinalIgnoreCase))[lengthHeader.Length..],
                System.Globalization.CultureInfo.InvariantCulture);
            int read = await reader.ReadBlockAsync(new char[length], token);
            Assert.Equal(length, read);
            var response = "HTTP/1.1 307 Temporary Redirect\r\nLocation: https://redirect.example.org/v1/chat/completions\r\n" +
                "Content-Length: 0\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(response), token);
            await ssl.FlushAsync(token);
            return headers;
        }, token);
        using var handler = CloudVisionHttp.CreateHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, remote, _, _) => remote?.GetCertHashString() == certificate.Thumbprint;
        int connections = 0;
        handler.ConnectCallback = async (connection, ct) =>
        {
            Interlocked.Increment(ref connections);
            Assert.Equal("api.example.org", connection.DnsEndPoint.Host);
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(endpoint, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        };
        var adapter = new OpenAiCompatibleVisionProvider(new CloudVisionHttp(new MockKeys(), handler));
        var error = await Assert.ThrowsAsync<CloudRequestException>(() => adapter.ExtractAsync(
            Profile(CloudProviderKind.OpenAiCompatible, "https://api.example.org/v1"), Request(), token));
        var headers = await receive;
        Assert.Equal(CloudFailure.Redirect, error.Failure);
        Assert.Equal("POST /v1/chat/completions HTTP/1.1", headers[0]);
        Assert.Contains("Authorization: Bearer " + Key, headers, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, connections);
    }

    [Theory]
    [InlineData("http://api.example.org/v1")]
    [InlineData("https://api.example.org:8443/v1")]
    [InlineData("https://user@api.example.org/v1")]
    [InlineData("https://api.example.org/v1?secret=xxx")]
    [InlineData("https://api.example.org/v1#fragment")]
    [InlineData("https://127.0.0.1/v1")]
    [InlineData("https://api.local/v1")]
    [InlineData("https://localhost./v1")]
    [InlineData("https://api.local./v1")]
    [InlineData("https://api.localhost./v1")]
    public void Unsafe_endpoint_is_rejected(string endpoint) =>
        Assert.Throws<CloudRequestException>(() => CloudEndpoints.Validate(Profile(CloudProviderKind.OpenAiCompatible, endpoint)));

    [Theory]
    [InlineData("\"passport\"", "\"unknown\"")]
    [InlineData("\"page\":1", "\"page\":5")]
    [InlineData("\"expires\":null", "\"extra\": null")]
    [InlineData("\"expires\":null", "\"expires\":null,\"expires\":null")]
    public void Schema_requires_known_kind_unique_fields_and_sent_page(string oldValue, string wrongValue) =>
        Assert.Throws<CloudRequestException>(() => CloudRequisiteSchema.Parse(Valid.Replace(oldValue, wrongValue, StringComparison.Ordinal),
            new HashSet<int> { 1 }, 3, RecognitionProvider.CustomProvider));

    [Fact]
    public void Original_and_normalized_registration_number_are_preserved()
    {
        const string reading = "EАЭС RU C-RU.AБ01.B.12345/26";
        string source = Valid.Replace("\"passport\"", "\"certificate\"", StringComparison.Ordinal)
            .Replace("P-02", reading, StringComparison.Ordinal);
        var (_, fields) = CloudRequisiteSchema.Parse(source, new HashSet<int> { 1 }, 3, RecognitionProvider.OpenRouterVision);
        var number = fields.Single(field => field.Field == Requisite.Number);
        var candidate = Assert.Single(number.NumberCandidates!);
        Assert.Equal(reading, candidate.Raw);
        Assert.Equal("ЕАЭС RU С-RU.АБ01.В.12345/26", candidate.Normalized);
        Assert.Equal("3", fields.Single(field => field.Field == Requisite.PageCount).Value);
    }

    [Fact]
    public async Task Consent_is_single_use_and_binds_explicit_pages_mode_destination_and_original()
    {
        string path = Source("source.pdf", "Original");
        var raster = new Raster(
            new(1, RecognitionProvider.LocalPdfText, [new("Сертификат соответствия")]),
            new(2, RecognitionProvider.LocalPdfText, [new("Приложение № 1"), new("Изготовитель: Завод")]),
            new(3, RecognitionProvider.LocalPdfText, [new("Дата выдачи: 01.05.2026")]));
        var mock = new MockApi(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var parts = json.RootElement.GetProperty("messages")[1].GetProperty("content");
            Assert.Equal(2, parts.GetArrayLength());
            string text = parts[0].GetProperty("text").GetString()!;
            Assert.Contains("Страница оригинала 1", text);
            Assert.DoesNotContain("Сертификат соответствия", text);
            return Chat(Valid);
        });
        var log = new JsonRecognitionStore(Path.Combine(_root, "history"));
        var cloud = new CloudRecognition(raster, raster, raster, [Adapter(CloudProviderKind.OpenRouter, mock)], log);
        var plan = await cloud.PrepareAsync(path, CloudRecognitionMode.DirectVision, default);
        var pages = plan.Choices(plan.Kind);
        Assert.Equal(RecognizedKind.Certificate, plan.Kind);
        Assert.Equal(1, Assert.Single(pages, page => page.Selected).Number);
        Assert.True(pages[1].Appendix);
        Assert.True(pages[2].Suggested);
        Assert.DoesNotContain(plan.Choices(RecognizedKind.Passport), page => page.Appendix && page.Selected);
        Assert.Throws<CloudRequestException>(() => plan.Approve(Profile(), plan.Kind, []));
        await Assert.ThrowsAsync<ArgumentNullException>(() => cloud.ReadAsync(null!, default));
        Assert.Equal(0, mock.Calls);
        var approval = plan.Approve(Profile(), plan.Kind, [1]);
        var recognized = await cloud.ReadAsync(approval, default);
        Assert.Equal(3, recognized.Pages.Count);
        Assert.Equal(0, raster.OcrCalls);
        Assert.Equal(1, recognized.Cloud?.PageCount);
        await Assert.ThrowsAsync<CloudRequestException>(() => cloud.ReadAsync(approval, default));
        var changed = plan.Approve(Profile(), plan.Kind, [1]);
        File.WriteAllText(path, "Changed!");
        await Assert.ThrowsAsync<InvalidDataException>(() => cloud.ReadAsync(changed, default));
        Assert.Equal(1, mock.Calls);
        string audit = File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_root, "history"))));
        Assert.DoesNotContain(Key, audit);
        Assert.DoesNotContain("Original", audit);
    }

    [Fact]
    public async Task Hybrid_reads_selected_image_text_and_switches_only_to_chosen_provider()
    {
        string path = Source("passport.png", "Original");
        var raster = new Raster(new RecognizedPage(1, RecognitionProvider.LocalPdfText, []));
        var unused = new MockApi((_, _) => throw new InvalidOperationException("Wrong provider"));
        var chosen = new MockApi(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Contains("Номер паспорта", json.RootElement.GetProperty("messages")[1].GetProperty("content")[0].GetProperty("text").GetString());
            return Chat(Valid);
        });
        var cloud = new CloudRecognition(raster, raster, raster, [Adapter(CloudProviderKind.OpenRouter, unused),
            Adapter(CloudProviderKind.OpenAiCompatible, chosen)], new JsonRecognitionStore(_root));
        var plan = await cloud.PrepareAsync(path, CloudRecognitionMode.TextAndVision, default);
        var reply = await cloud.ReadAsync(plan.Approve(Profile(CloudProviderKind.OpenAiCompatible, CloudEndpoints.OpenAi), plan.Kind, [1]), default);
        Assert.Equal(CloudProviderKind.OpenAiCompatible, reply.Cloud?.Provider);
        Assert.Equal(0, unused.Calls);
        Assert.Equal(1, chosen.Calls);
        Assert.Equal(1, raster.OcrCalls);
    }

    [Fact]
    public void Cloud_import_updates_existing_card_and_retains_exact_file_and_evidence()
    {
        var workspace = new FileSystemObjectWorkspace(_root);
        var location = ObjectSetup.Create(workspace, "Учебный объект", "", null);
        using var session = ObjectSession.Open(workspace, location, new AosrDocumentRenderer());
        var data = new ObjectData(session.Catalog, () => [], session.Files, location.Folder, session.Library.Folder);
        var material = Assert.Single(data.AddObjectMaterialsFromText("Кабель"));
        var store = new JsonRecognitionStore(Path.Combine(location.Folder, ".docset", "recognition"));
        string png = Source("original.png", "Unmodified synthetic PNG");
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(png)));
        var id = Guid.NewGuid();
        var result = new RecognitionResult(id, new(png, "original.png", hash, new FileInfo(png).Length), RecognizedKind.Passport,
            [new(1, RecognitionProvider.LocalPdfText, []), new(2, RecognitionProvider.LocalPdfText, [])], [], [], [], new(),
            Cloud: new(id, DateTimeOffset.UtcNow, CloudProviderKind.OpenAiCompatible, "test", CloudRecognitionMode.DirectVision,
                CloudRequisiteSchema.PromptVersion, 1, new(), null));
        var existing = new MaterialDocument { Kind = "Паспорт", Number = "old", Note = "Заметка" };
        material.Documents.Add(existing);
        var changed = new MaterialDocument { Kind = "Паспорт", Number = "P-02", SheetCount = 2, Note = "Марка / модель: M-1" };
        RecognizedField[] fields = [new(Requisite.Number, changed.Number, ValueState.Found, Verification.Confirmed, new(1, null, "Паспорт № P-02"))];
        Assert.Throws<InvalidOperationException>(() => data.ApplyRecognition(material, existing, changed, png, hash, [new(result, 1)], fields, store));
        var doc = data.ApplyRecognition(material, existing, changed, png, hash, [new(result, 1), new(result, 2)], fields, store);
        Assert.Same(existing, doc);
        Assert.Equal("P-02", doc.Number);
        Assert.Equal(2, doc.SheetCount);
        Assert.Contains("Заметка", doc.Note);
        Assert.Equal(hash, doc.FileHash);
        Assert.Equal(File.ReadAllBytes(png), File.ReadAllBytes(data.FullPath(doc)!));
        string entry = Assert.Single(Directory.GetFiles(Path.Combine(location.Folder, ".docset", "recognition"), "import-*.json"));
        var recorded = JsonSerializer.Deserialize<RecognitionImport>(File.ReadAllText(entry));
        Assert.Equal(id, recorded!.CloudOperationId);
        Assert.Equal(fields[0].Source, Assert.Single(recorded.ConfirmedFields!).Source);
        data.SelectObjectMaterial(material);
        Assert.True(data.ObjectDocuments.History.Undo());
        Assert.Equal("old", doc.Number);
        Assert.Null(doc.FilePath);
        Assert.True(data.ObjectDocuments.History.Redo());
        Assert.Equal(hash, doc.FileHash);
    }

    private string Source(string name, string text)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static CloudRequest Request() => new(CloudRecognitionMode.DirectVision, RecognizedKind.Passport, [new(1, [1, 2, 3], null)]);

    private static CloudProfile Profile(CloudProviderKind kind = CloudProviderKind.OpenRouter, string endpoint = CloudEndpoints.OpenRouter) =>
        new(Guid.NewGuid(), "Mock", kind, endpoint, "vision-1");

    private static ICloudVisionProvider Adapter(CloudProviderKind kind, MockApi mock, TimeSpan? timeout = null)
    {
        var http = new CloudVisionHttp(new MockKeys(), mock, timeout);
        return kind switch
        {
            CloudProviderKind.OpenRouter => new OpenRouterVisionProvider(http),
            CloudProviderKind.OpenAiCompatible => new OpenAiCompatibleVisionProvider(http),
            _ => new GeminiVisionProvider(http)
        };
    }

    private static HttpResponseMessage Chat(string content) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content } } },
            usage = new { prompt_tokens = 12, completion_tokens = 21, cost = 0.005m }
        })
    };

    private sealed class MockKeys : ICloudKeys
    {
        public string Read(CloudProfile profile) => Key;
    }

    private sealed class MockApi(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request, cancellationToken);
        }
    }

    private sealed class Raster(params RecognizedPage[] pages) : IPdfTextExtractor, IPageImages, IPageImageDocument, IImageOcr
    {
        public int Count => pages.Length;
        public int OcrCalls { get; private set; }
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) => pages;
        public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken) => Task.FromResult<IPageImageDocument>(this);
        public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) => Task.FromResult(new PageImage([1, 2, 3], 1, 1));
        public ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken)
        {
            OcrCalls++;
            return ValueTask.FromResult(new RecognizedPage(page, RecognitionProvider.LocalOcr, [new("Паспорт"), new("Номер паспорта: P-02")]));
        }
        public void Dispose() { }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
