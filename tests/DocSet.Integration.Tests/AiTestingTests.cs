using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DocSet.Application.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

public sealed class AiTestingTests : IDisposable
{
    private const string Key = "mock-key-never-exported-21";
    private const string Model = "author/vision-v2:free";
    private const string Latin = "EАЭС RU C-RU.AБ01.B.12345/26";
    private const string Cyrillic = "ЕАЭС RU С-RU.АБ01.В.12345/26";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"docset-ai-testing-{Guid.NewGuid():N}");

    [Fact]
    public async Task Public_catalog_uses_get_without_key_and_preserves_exact_api_ids_and_capabilities()
    {
        using var http = CatalogHttp(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://openrouter.ai/api/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            return Models();
        });
        var catalog = new OpenRouterCatalog(http, _root);
        var snapshot = await catalog.RefreshAsync(default);
        var model = Assert.Single(snapshot.Models, model => model.Id == Model);
        Assert.Equal("Example Clear Vision", model.Name);
        Assert.Equal("author", model.Author);
        Assert.Equal(128_000, model.ContextLength);
        Assert.True(model.ImageInput && model.TextOutput && model.JsonObject && model.JsonSchema);
        Assert.False(snapshot.Cached);
        Assert.True(catalog.ReadCache().Cached);
    }

    [Fact]
    public async Task Connection_check_reports_http_status_without_reading_keys_or_exposing_response_body()
    {
        using var http = new CloudVisionHttp(new UnusedKeys(), new MockApi((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://openrouter.ai/api/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent(Key) });
        }));
        string result = await http.CheckOpenRouterConnectionAsync(default);
        Assert.Contains("HTTP 503", result);
        Assert.DoesNotContain(Key, result);
    }

    [Fact]
    public async Task Vision_filter_searches_name_and_author_and_prioritizes_recent_api_ids()
    {
        using var http = CatalogHttp(_ => Models());
        var snapshot = await new OpenRouterCatalog(http, _root).RefreshAsync(default);
        var recent = new Dictionary<string, DateTimeOffset> { [Model] = DateTimeOffset.UtcNow };
        Assert.Equal(Model, snapshot.Search("", true, recent).First().Id);
        Assert.Equal(Model, Assert.Single(snapshot.Search("AUTHOR clEar", true, recent)).Id);
        Assert.Empty(snapshot.Search("text only", true, recent));
        var text = Assert.Single(snapshot.Search("text only", false, recent));
        Assert.False(text.ImageInput);
    }

    [Fact]
    public async Task Offline_refresh_uses_disk_catalog_or_allows_manual_id_without_cache()
    {
        using var online = CatalogHttp(_ => Models());
        var original = await new OpenRouterCatalog(online, _root).RefreshAsync(default);
        using var offline = CatalogHttp(_ => throw new HttpRequestException("secret transport details"));
        var cached = await new OpenRouterCatalog(offline, _root).RefreshAsync(default);
        Assert.Equal(original.Models.ToArray(), cached.Models.ToArray());
        Assert.True(cached.Cached);
        Assert.DoesNotContain("secret", cached.Notice);
        var empty = await new OpenRouterCatalog(offline, Path.Combine(_root, "other")).RefreshAsync(default);
        Assert.Empty(empty.Models);
        Assert.Contains("вручную", empty.Notice);
    }

    [Fact]
    public async Task Unavailable_model_fails_on_metadata_only_and_suppresses_provider_error_body()
    {
        using var http = CatalogHttp(request =>
        {
            AssertMetadata(request, $"/api/v1/models/{Model}/endpoints");
            return new(HttpStatusCode.NotFound) { Content = new StringContent(Key) };
        });
        var failure = await Assert.ThrowsAsync<CloudRequestException>(() => new OpenRouterCatalog(http, _root).CheckAsync(Profile(), default));
        Assert.Equal(CloudFailure.ModelUnavailable, failure.Failure);
        Assert.DoesNotContain(Key, failure.ToString());
    }

    [Fact]
    public async Task Schema_on_non_zdr_provider_does_not_authorize_schema_or_automatic_object_fallback()
    {
        using var http = CatalogHttp(request => request.RequestUri!.AbsolutePath switch
        {
            $"/api/v1/models/{Model}/endpoints" => EndpointList(true, [
                Endpoint("metadata-only", ["structured_outputs", "max_tokens"]),
                Endpoint("safe/object", ["response_format", "max_completion_tokens"])]),
            "/api/v1/endpoints/zdr" => ZdrList([
                Endpoint("safe/object", ["response_format", "max_completion_tokens"]),
                Endpoint("metadata-only", ["structured_outputs", "max_tokens"], model: "author/other")]),
            _ => throw new InvalidOperationException("Unexpected route")
        });
        var profile = Profile();
        var result = await new OpenRouterCatalog(http, _root).CheckAsync(profile, default);
        Assert.True(result.ImageInput && result.JsonObject && result.JsonSchema && result.PolicyRoute);
        Assert.Null(result.Route(profile.Output));
        Assert.Contains("Выберите JSON Object", result.Explanation(profile.Output));
        Assert.Equal(new OpenRouterRoute("safe/object", CloudTokenParameter.MaxCompletionTokens), result.Route(CloudOutputFormat.JsonObject));
    }

    [Fact]
    public async Task Text_model_is_detected_from_endpoint_metadata_without_requesting_zdr()
    {
        using var http = CatalogHttp(request =>
        {
            AssertMetadata(request, $"/api/v1/models/{Model}/endpoints");
            return EndpointList(false, [Endpoint("text-route", ["response_format", "max_tokens"])]);
        });
        var result = await new OpenRouterCatalog(http, _root).CheckAsync(Profile(), default);
        Assert.False(result.ImageInput);
        Assert.Null(result.ObjectRoute);
        Assert.Contains("не принимает изображения", result.Explanation(CloudOutputFormat.JsonObject));
    }

    [Fact]
    public async Task Image_only_output_is_not_eligible_for_requisite_extraction()
    {
        using var http = CatalogHttp(request =>
        {
            AssertMetadata(request, $"/api/v1/models/{Model}/endpoints");
            return EndpointList(true, [Endpoint("image-route", ["response_format", "max_tokens"])], textOutput: false);
        });
        var result = await new OpenRouterCatalog(http, _root).CheckAsync(Profile(), default);
        Assert.True(result.ImageInput);
        Assert.False(result.TextOutput);
        Assert.Null(result.ObjectRoute);
    }

    [Fact]
    public async Task Unavailable_zdr_routes_and_inadequate_limits_do_not_authorize_transfer()
    {
        using var http = CatalogHttp(request => request.RequestUri!.AbsolutePath == "/api/v1/endpoints/zdr"
            ? ZdrList([Endpoint("disabled", ["response_format", "max_tokens"], status: 1),
                Endpoint("small", ["response_format", "max_tokens"], outputLimit: 1024)])
            : EndpointList(true, [Endpoint("disabled", ["response_format", "max_tokens"]),
                Endpoint("small", ["response_format", "max_tokens"])]));
        var result = await new OpenRouterCatalog(http, _root).CheckAsync(Profile(), default);
        Assert.True(result.PolicyRoute);
        Assert.Null(result.ObjectRoute);
        Assert.Null(result.SchemaRoute);
        Assert.Contains("другую модель или профиль", result.Explanation(CloudOutputFormat.JsonObject));
    }

    [Fact]
    public async Task No_zdr_route_is_reported_separately_from_json_compatibility()
    {
        using var http = CatalogHttp(request => request.RequestUri!.AbsolutePath == "/api/v1/endpoints/zdr"
            ? ZdrList([]) : EndpointList(true, [Endpoint("public", ["response_format", "structured_outputs", "max_tokens"])]));
        var result = await new OpenRouterCatalog(http, _root).CheckAsync(Profile(), default);
        Assert.True(result.ImageInput && result.JsonObject && result.JsonSchema);
        Assert.False(result.PolicyRoute);
        Assert.Contains("Zero Data Retention", result.Explanation(CloudOutputFormat.JsonSchema));
    }

    [Fact]
    public async Task Page_selection_is_sorted_and_binds_original_page_count_hash_and_prompt_version()
    {
        var original = Original();
        var cloud = Recognition([]);
        var plan = await cloud.PrepareAsync(original, CloudRecognitionMode.DirectVision, default);
        Assert.Throws<ArgumentException>(() => AiTestCase.Create(plan, []));
        Assert.Throws<ArgumentException>(() => AiTestCase.Create(plan, [4]));
        Assert.Throws<ArgumentException>(() => AiTestCase.Create(plan, [0, 1]));
        var test = AiTestCase.Create(plan, [3, 1, 3]);
        Assert.Equal([1, 3], test.Pages);
        Assert.Equal(3, test.DocumentPageCount);
        Assert.Equal(CloudRequisiteSchema.TestingPromptVersion, test.PromptVersion);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))), test.Sha256);
        Assert.False(test.Matches(plan, [1, 2]));
        Assert.False((test with { PromptVersion = "previous" }).Matches(plan, [1, 3]));
        File.WriteAllText(original, "Replaced synthetic data");
        var changed = await cloud.PrepareAsync(original, CloudRecognitionMode.DirectVision, default);
        Assert.False(test.Matches(changed, [1, 3]));
    }

    [Fact]
    public async Task Sequential_models_require_each_consent_use_fixed_prompt_and_compare_same_pages_offline()
    {
        var original = Original();
        byte[] bytes = File.ReadAllBytes(original);
        var requests = new List<(string Model, string Prompt)>();
        using var mock = new MockApi(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(Key, request.Headers.Authorization?.Parameter);
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var payload = data.RootElement;
            string model = payload.GetProperty("model").GetString()!;
            var provider = payload.GetProperty("provider");
            Assert.Equal("zdr/route", provider.GetProperty("only")[0].GetString());
            Assert.True(provider.GetProperty("zdr").GetBoolean());
            Assert.True(provider.GetProperty("require_parameters").GetBoolean());
            Assert.False(provider.GetProperty("allow_fallbacks").GetBoolean());
            Assert.Equal("deny", provider.GetProperty("data_collection").GetString());
            var parts = payload.GetProperty("messages")[1].GetProperty("content");
            Assert.StartsWith("Страница оригинала 1.", parts[0].GetProperty("text").GetString());
            Assert.StartsWith("Страница оригинала 3.", parts[2].GetProperty("text").GetString());
            Assert.Equal(4, parts.GetArrayLength());
            Assert.Contains("data:image/jpeg;base64,Aw==", parts[3].GetProperty("image_url").GetProperty("url").GetString());
            string prompt = payload.GetProperty("messages")[0].GetProperty("content").GetString()!;
            requests.Add((model, prompt));
            bool first = model == Model;
            string format = payload.GetProperty("response_format").GetProperty("type").GetString()!;
            Assert.Equal(first ? "json_schema" : "json_object", format);
            Assert.True(payload.TryGetProperty(first ? "max_tokens" : "max_completion_tokens", out _));
            Assert.Equal(!first, parts[2].GetProperty("text").GetString()!.Contains("OCR", StringComparison.Ordinal));
            return Answer(first ? Latin : Cyrillic);
        });
        using var http = new CloudVisionHttp(new MockKeys(), mock);
        var cloud = Recognition([new OpenRouterVisionProvider(http)]);
        string history = Path.Combine(_root, "history");
        var store = new AiTestingStore(history);
        var runner = new AiTestRunner(cloud, store);
        var direct = await cloud.PrepareAsync(original, CloudRecognitionMode.DirectVision, default);
        var test = AiTestCase.Create(direct, [1, 3]);
        var firstRoute = new OpenRouterRoute("zdr/route", CloudTokenParameter.MaxTokens);
        var secondRoute = firstRoute with { TokenParameter = CloudTokenParameter.MaxCompletionTokens };
        Assert.Null(await runner.RunAsync(test, direct, Profile(), firstRoute, _ => Task.FromResult(false), default));
        Assert.Empty(requests);
        Assert.Empty(store.ReadHistory().Cases);
        var first = await runner.RunAsync(test, direct, Profile(), firstRoute, Confirm, default);
        Assert.Equal(Latin, first!.RawNumber);
        Assert.Equal(Cyrillic, first.NormalizedNumber);
        var hybrid = await cloud.PrepareAsync(original, CloudRecognitionMode.TextAndVision, default);
        var secondProfile = Profile() with { Model = "author/second", Output = CloudOutputFormat.JsonObject };
        Assert.Null(await runner.RunAsync(test, hybrid, secondProfile, secondRoute, _ => Task.FromResult(false), default));
        Assert.Single(requests);
        var second = await runner.RunAsync(test, hybrid, secondProfile, secondRoute, Confirm, default);
        Assert.Equal(Cyrillic, second!.RawNumber);
        Assert.Equal(requests[0].Prompt, requests[1].Prompt);
        Assert.Equal(bytes, File.ReadAllBytes(original));

        store.SaveReference(test, new Dictionary<Requisite, string> { [Requisite.Number] = Cyrillic });
        var reopened = Assert.Single(new AiTestingStore(history).ReadHistory().Cases);
        Assert.Equal(test.Sha256, reopened.Sha256);
        Assert.Equal(test.Pages, reopened.Pages);
        Assert.Equal(new[] { first.Id, second.Id }, reopened.Runs.Select(run => run.Id));
        Assert.All(reopened.Runs, run => Assert.NotNull(run.ElapsedMilliseconds));
        var number = Assert.Single(AiTestComparison.Rows(reopened), row => row.Field == Requisite.Number);
        Assert.True(number.Cells[0].Different);
        Assert.False(number.Cells[1].Different);
        Assert.Contains("U+0415", number.Cells[0].Detail);
        Assert.Contains("U+0045", number.Cells[0].Detail);
        var export = Path.Combine(_root, "compare.json");
        AiTestingStore.Export(export, reopened, includeDocumentDetails: true, [Key]);
        var report = File.ReadAllText(export);
        Assert.DoesNotContain(Key, report);
        Assert.DoesNotContain(original, report);
        Assert.Contains("j2.1-ai-testing-v1", report);
        Assert.Contains("Comparison", report);
        Assert.Contains(Latin, report);
        Assert.Contains(Cyrillic, report);
        Assert.Equal(2, requests.Count);

        Task<bool> Confirm(AiTestTransfer scope)
        {
            Assert.Equal(test.Sha256, scope.Test.Sha256);
            Assert.Equal(test.Pages, scope.Test.Pages);
            Assert.Equal("zdr/route", scope.Route!.Tag);
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task Error_history_never_repeats_send_and_contains_no_raw_provider_body()
    {
        int sends = 0;
        using var http = new CloudVisionHttp(new MockKeys(), new MockApi((_, _) =>
        {
            sends++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Key) });
        }));
        var cloud = Recognition([new OpenRouterVisionProvider(http)]);
        var plan = await cloud.PrepareAsync(Original(), CloudRecognitionMode.DirectVision, default);
        var test = AiTestCase.Create(plan, [1]);
        var store = new AiTestingStore(_root);
        var runner = new AiTestRunner(cloud, store);
        await Assert.ThrowsAsync<CloudRequestException>(() => runner.RunAsync(test, plan, Profile(), null, _ => Task.FromResult(true), default));
        var result = await runner.RunAsync(test, plan, Profile(), new("test", CloudTokenParameter.MaxTokens), _ => Task.FromResult(true), default);
        var run = Assert.Single(Assert.Single(new AiTestingStore(_root).ReadHistory().Cases).Runs);
        Assert.Equal(result!.Id, run.Id);
        Assert.Equal(AiTestStatus.Failed, run.Status);
        Assert.DoesNotContain(Key, run.Error);
        Assert.Equal(1, sends);
    }

    [Fact]
    public void Number_comparison_reports_unicode_code_points_and_extra_characters()
    {
        string details = AiTestComparison.DescribeNumberDifference("А1", "A1Б");
        Assert.Contains("Позиция 1: «А» (U+0410) → «A» (U+0041)", details);
        Assert.Contains("Позиция 3: нет символа → «Б» (U+0411)", details);
        Assert.Equal("", AiTestComparison.DescribeNumberDifference("А1", "А1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Https_tunnel_keeps_certificate_validation_and_never_forwards_credentials_on_redirect(bool trustTestCertificate)
    {
        using var rsa = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=openrouter.ai", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var address = (IPEndPoint)proxy.LocalEndpoint;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var received = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync(token);
            var stream = client.GetStream();
            var connect = await ReadHeaders(stream, token);
            Assert.Equal("CONNECT openrouter.ai:443 HTTP/1.1", connect[0]);
            Assert.DoesNotContain(connect, header => header.Contains(Key, StringComparison.Ordinal));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), token);
            await using var ssl = new SslStream(stream);
            List<string> headers;
            try
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, token);
                headers = await ReadHeaders(ssl, token);
            }
            catch (Exception error) when (!trustTestCertificate && error is IOException or AuthenticationException) { return; }
            if (!trustTestCertificate) { Assert.Empty(headers); return; }
            Assert.Equal($"GET /api/v1/models/{Model}/endpoints HTTP/1.1", headers[0]);
            Assert.Contains("Authorization: Bearer " + Key, headers, StringComparer.OrdinalIgnoreCase);
            await ssl.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 307 Temporary Redirect\r\n" +
                "Location: https://elsewhere.example/api\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token);
        }, token);
        using var handler = CloudVisionHttp.CreateHandler();
        handler.Proxy = new WebProxy($"http://127.0.0.1:{address.Port}");
        if (trustTestCertificate)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, remote, _, _) => remote?.GetCertHashString() == cert.Thumbprint;
        using var http = new CloudVisionHttp(new MockKeys(), handler);
        var catalog = new OpenRouterCatalog(http, _root);
        var failure = await Assert.ThrowsAsync<CloudRequestException>(() => catalog.CheckAsync(Profile(), token));
        await received;
        Assert.Equal(trustTestCertificate ? CloudFailure.Redirect : CloudFailure.Transport, failure.Failure);
        Assert.False(proxy.Pending());
    }

    private static async Task<List<string>> ReadHeaders(Stream stream, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        List<string> headers = [];
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line) headers.Add(line);
        return headers;
    }

    [Fact]
    public async Task Standard_transport_opens_fresh_connections_and_does_not_bypass_an_unavailable_proxy()
    {
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start();
        using var unavailableProxy = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        unavailableProxy.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;

        using var handler = CloudVisionHttp.CreateHandler();
        Assert.True(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.Null(handler.ConnectCallback);
        var route = new WebProxy();
        handler.Proxy = route;
        using var client = new HttpClient(handler);
        var uri = new Uri($"http://127.0.0.1:{((IPEndPoint)origin.LocalEndpoint).Port}/");

        async Task CheckDirectAsync()
        {
            var request = client.GetAsync(uri, token);
            using var connection = await origin.AcceptTcpClientAsync(token);
            var stream = connection.GetStream();
            var headers = await ReadHeaders(stream, token);
            Assert.Equal("GET / HTTP/1.1", headers[0]);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), token);
            using var response = await request;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // The origin leaves the connection open. The client retires it after the response.
            Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
        }

        await CheckDirectAsync();
        route.Address = new Uri($"http://127.0.0.1:{((IPEndPoint)unavailableProxy.LocalEndPoint!).Port}/");
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(uri, token));
        Assert.Equal(HttpRequestError.ConnectionError, failure.HttpRequestError);
        Assert.False(origin.Pending());
        route.Address = null;
        await CheckDirectAsync();
    }

    private string Original()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "synthetic.pdf");
        File.WriteAllText(path, "Synthetic original bytes for stub raster adapter");
        return path;
    }

    private static CloudRecognition Recognition(IEnumerable<ICloudVisionProvider> providers)
    {
        var raster = new Raster();
        return new(raster, raster, raster, providers);
    }

    private static CloudProfile Profile() => new(Guid.NewGuid(), "Mock OpenRouter", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, Model);
    private sealed class UnusedKeys : ICloudKeys
    {
        public string? Read(CloudProfile profile) => throw new InvalidOperationException("The diagnostic must not read keys.");
    }

    private static CloudVisionHttp CatalogHttp(Func<HttpRequestMessage, HttpResponseMessage> reply) => new(new MockKeys(), new MockApi((request, _) =>
    {
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("openrouter.ai", request.RequestUri!.IdnHost);
        Assert.Null(request.Content);
        return Task.FromResult(reply(request));
    }));

    private static void AssertMetadata(HttpRequestMessage request, string path)
    {
        Assert.Equal(path, request.RequestUri!.AbsolutePath);
        Assert.Equal(Key, request.Headers.Authorization?.Parameter);
    }

    private static HttpResponseMessage Models() => Json(new
    {
        data = new[]
        {
            new { id = Model, name = "Example Clear Vision", architecture = new { input_modalities = new[] { "text", "image" }, output_modalities = new[] { "text" } },
                supported_parameters = new[] { "response_format", "structured_outputs" }, context_length = 128_000 },
            new { id = "other/vision", name = "Another Vision", architecture = new { input_modalities = new[] { "image" }, output_modalities = new[] { "text" } },
                supported_parameters = new[] { "response_format" }, context_length = 8_192 },
            new { id = "author/text", name = "Text Only", architecture = new { input_modalities = new[] { "text" }, output_modalities = new[] { "text" } },
                supported_parameters = new[] { "structured_outputs" }, context_length = 2_048 }
        }
    });

    private static HttpResponseMessage EndpointList(bool image, object[] routes, bool textOutput = true) => Json(new
    {
        data = new { id = Model, architecture = new { input_modalities = image ? new[] { "text", "image" } : ["text"],
            output_modalities = new[] { textOutput ? "text" : "image" } }, endpoints = routes }
    });

    private static HttpResponseMessage ZdrList(object[] routes) => Json(new { data = routes });
    private static object Endpoint(string tag, string[] parameters, string model = Model, int status = 0, int outputLimit = 8192) => new
    {
        model_id = model, tag, status, supported_parameters = parameters, max_completion_tokens = outputLimit
    };

    private static HttpResponseMessage Answer(string number) => Json(new
    {
        choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(new
        {
            type = "certificate", type_source = (object?)null,
            number = new { value = number, page = 3, quote = "Регистрационный номер " + number },
            issued = (object?)null, expires = (object?)null, manufacturer = (object?)null, product = (object?)null, models = (object?)null
        }) } } }
    });

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK) { Content = JsonContent.Create(payload) };

    private sealed class MockKeys : ICloudKeys { public string Read(CloudProfile profile) => Key; }
    private sealed class MockApi(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class Raster : IPdfTextExtractor, IPageImages, IPageImageDocument, IImageOcr
    {
        public int Count => 3;
        public IReadOnlyList<RecognizedPage> Read(Stream pdf, CancellationToken cancellationToken) => [];
        public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken) => Task.FromResult<IPageImageDocument>(this);
        public Task<PageImage> RenderAsync(int page, CancellationToken cancellationToken) => Task.FromResult(new PageImage([(byte)page], 1, 1));
        public ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new RecognizedPage(page, RecognitionProvider.LocalOcr, [new("Учебный текст OCR")]));
        public void Dispose() { }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
