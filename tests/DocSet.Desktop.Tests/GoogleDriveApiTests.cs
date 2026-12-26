using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Tests;

public sealed class GoogleDriveApiTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Desktop_authorization_uses_loopback_PKCE_and_optional_secret_and_reports_redacted_error(bool includeSecret)
    {
        const string clientId = "synthetic.apps.googleusercontent.com";
        const string code = "synthetic/code?value";
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        if (includeSecret) credentials.SaveGoogleClientSecret("fixture-google-client-secret");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var loopback = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        Uri? consent = null;
        int exchanges = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            exchanges++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri!.AbsoluteUri);
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            var login = HttpUtility.ParseQueryString(consent!.Query);
            var form = HttpUtility.ParseQueryString(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            string verifier = form["code_verifier"]!;
            Assert.Matches("^[A-Za-z0-9_-]{43}$", verifier);
            Assert.Equal(Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_'), login["code_challenge"]);
            string[] expectedKeys = ["client_id", "code", "code_verifier", "grant_type", "redirect_uri"];
            if (includeSecret) expectedKeys = expectedKeys.Append("client_secret").Order().ToArray();
            Assert.Equal(expectedKeys.Order().ToArray(), form.AllKeys.Order().ToArray());
            Assert.Equal(includeSecret ? "fixture-google-client-secret" : null, form["client_secret"]);
            Assert.Equal(clientId, form["client_id"]);
            Assert.Equal(code, form["code"]);
            Assert.Equal(login["redirect_uri"], form["redirect_uri"]);
            Assert.Equal("authorization_code", form["grant_type"]);
            return Json(HttpStatusCode.BadRequest, JsonSerializer.Serialize(new
            {
                error = "invalid_request",
                error_description = "Missing required parameter: client_secret. " +
                    $"Recent input: {clientId}; {code}; {Uri.EscapeDataString(code)}; {verifier}; state={login["state"]}. " +
                    "Unexpected client_secret='fixture-secret-value', access_token=fixture-access-value, " +
                    "refresh_token%3Dfixture-refresh-value, Authorization: Bearer fixture-bearer-value. End of Google explanation.",
            }));
        }));
        var oauth = new GoogleDriveOAuth(credentials, http, url =>
        {
            consent = url;
            Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", url.GetLeftPart(UriPartial.Path));
            var query = HttpUtility.ParseQueryString(url.Query);
            Assert.Equal(clientId, query["client_id"]);
            Assert.Equal("code", query["response_type"]);
            Assert.Equal("S256", query["code_challenge_method"]);
            Assert.Equal("offline", query["access_type"]);
            Assert.Equal("consent", query["prompt"]);
            Assert.Equal(GoogleDriveOAuth.Scope, query["scope"]);
            Assert.Matches("^[A-Za-z0-9_-]{32}$", query["state"]!);
            var redirect = new Uri(query["redirect_uri"]!);
            Assert.Equal("http", redirect.Scheme);
            Assert.Equal("127.0.0.1", redirect.Host);
            Assert.True(redirect.Port > 0 && !redirect.IsDefaultPort);
            Assert.Equal("/", redirect.AbsolutePath);
            callback = loopback.GetAsync($"{redirect}?code={Uri.EscapeDataString(code)}&state={query["state"]}", timeout.Token);
        });

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => oauth.ConnectAsync(clientId, timeout.Token));
        using var callbackResponse = await callback!;
        Assert.True(callbackResponse.IsSuccessStatusCode);
        Assert.Equal(1, exchanges);
        Assert.False(credentials.HasDriveRefreshToken);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Contains("обмен кода", error.Message);
        Assert.Contains("invalid_request. Missing required parameter: client_secret.", error.Message);
        Assert.EndsWith("End of Google explanation.", error.Message);
        Assert.DoesNotContain(clientId, error.Message);
        Assert.DoesNotContain(code, error.Message);
        Assert.DoesNotContain(Uri.EscapeDataString(code), error.Message);
        Assert.DoesNotContain("fixture-secret-value", error.Message);
        Assert.DoesNotContain("fixture-access-value", error.Message);
        Assert.DoesNotContain("fixture-refresh-value", error.Message);
        Assert.DoesNotContain("fixture-bearer-value", error.Message);
        Assert.DoesNotContain("fixture-google-client-secret", error.Message);
        Assert.DoesNotMatch("[A-Za-z0-9_-]{32,}", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Desktop_callback_uses_error_description_only_when_state_matches(bool correctState)
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var loopback = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException("Token exchange must not run.")));
        const string detail = "Bad redirect URI. client_secret=fixture-callback-secret";
        Task<HttpResponseMessage>? callback = null;
        var oauth = new GoogleDriveOAuth(credentials, http, url =>
        {
            var query = HttpUtility.ParseQueryString(url.Query);
            string state = correctState ? query["state"]! : "different-state";
            callback = loopback.GetAsync(query["redirect_uri"] + "?error=invalid_request&state=" + state +
                "&error_description=" + Uri.EscapeDataString(detail), timeout.Token);
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            oauth.ConnectAsync("synthetic.apps.googleusercontent.com", timeout.Token));
        using var callbackResponse = await callback!;
        Assert.True(callbackResponse.IsSuccessStatusCode);
        Assert.False(credentials.HasDriveRefreshToken);
        if (correctState) Assert.Contains("invalid_request. Bad redirect URI.", error.Message);
        else Assert.Equal("Ответ OAuth не прошёл проверку state.", error.Message);
        Assert.DoesNotContain("fixture-callback-secret", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Check_connection_refreshes_Drive_token_and_calls_files_list_with_bearer_token(bool includeSecret)
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveConnection(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com"), null);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        if (includeSecret) credentials.SaveGoogleClientSecret("fixture-google-client-secret");
        int tokenCalls = 0, driveCalls = 0;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                tokenCalls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                var refreshForm = HttpUtility.ParseQueryString(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal(includeSecret ? "fixture-google-client-secret" : null, refreshForm["client_secret"]);
                Assert.Equal("refresh_token", refreshForm["grant_type"]);
                Assert.Equal(includeSecret
                    ? new[] { "client_id", "client_secret", "grant_type", "refresh_token" }
                    : new[] { "client_id", "grant_type", "refresh_token" }, refreshForm.AllKeys.Order().ToArray());
                Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri.AbsoluteUri);
                var form = HttpUtility.ParseQueryString(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal(includeSecret
                    ? new[] { "client_id", "client_secret", "grant_type", "refresh_token" }
                    : new[] { "client_id", "grant_type", "refresh_token" }, form.AllKeys.Order().ToArray());
                Assert.Equal(includeSecret ? "fixture-google-client-secret" : null, form["client_secret"]);
                Assert.Equal("synthetic.apps.googleusercontent.com", form["client_id"]);
                Assert.Equal("refresh_token", form["grant_type"]);
                Assert.Equal("synthetic-refresh-token", form["refresh_token"]);
                return Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\",\"expires_in\":3600}");
            }
            driveCalls++;
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("synthetic-access", request.Headers.Authorization.Parameter);
            Assert.Contains("drive/v3/files", request.RequestUri!.AbsoluteUri);
            return Json(HttpStatusCode.OK, "{\"files\":[]}");
        });
        using var http = new HttpClient(handler);

        await new GoogleDriveApi(credentials, http).CheckConnectionAsync(CancellationToken.None);

        Assert.Equal(1, tokenCalls);
        Assert.Equal(1, driveCalls);
        Assert.Equal("https://www.googleapis.com/auth/drive.file", GoogleDriveOAuth.Scope);
    }

    [Fact]
    public async Task Invalid_refresh_grant_produces_reconnect_message_without_echoing_server_body()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveConnection(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com"), null);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        using var http = new HttpClient(new Handler(_ => Json(HttpStatusCode.BadRequest,
            "{\"error\":\"invalid_grant\",\"error_description\":\"synthetic-secret-details\"}")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GoogleDriveApi(credentials, http).CheckConnectionAsync(CancellationToken.None));
        Assert.Contains("истекла", error.Message);
        Assert.DoesNotContain("synthetic-secret-details", error.Message);
    }

    [Theory]
    [InlineData("{\"error\":\"invalid_request\",\"error_description\":\"The refresh request is malformed. Input: synthetic-refresh-token.\"}", "The refresh request is malformed.")]
    [InlineData("[\"synthetic-refresh-token\"]", "Ошибка авторизации")]
    [InlineData("{\"error\":8,\"error_description\":[\"synthetic-refresh-token\"]}", "Ошибка авторизации")]
    public async Task Refresh_failure_surfaces_only_safe_provider_details(string body, string expected)
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        using var http = new HttpClient(new Handler(_ => Json(HttpStatusCode.BadRequest, body)));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new GoogleDriveOAuth(credentials, http).GetAccessTokenAsync("synthetic.apps.googleusercontent.com", CancellationToken.None));
        Assert.Contains("обновление токена", error.Message);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("synthetic-refresh-token", error.Message);
    }

    [Fact]
    public async Task Ensure_root_refuses_a_folder_that_is_publicly_shared()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveConnection(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com", "public-root"), null);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        var handler = new Handler(request => request.RequestUri!.Host == "oauth2.googleapis.com"
            ? Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\",\"expires_in\":3600}")
            : Json(HttpStatusCode.OK, "{\"id\":\"public-root\",\"mimeType\":\"application/vnd.google-apps.folder\",\"permissions\":[{\"type\":\"anyone\",\"role\":\"reader\"}] }"));
        using var http = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new GoogleDriveApi(credentials, http).EnsureRootFolderAsync(CancellationToken.None));
        Assert.Contains("доступен всем", error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "notFound")]
    [InlineData(HttpStatusCode.Forbidden, "appNotAuthorizedToFile")]
    [InlineData(HttpStatusCode.Forbidden, "insufficientFilePermissions")]
    public async Task Configured_folder_access_error_explains_drive_file_without_automatically_creating_a_folder(
        HttpStatusCode status, string reason)
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveSettings(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com", "unavailable-folder"));
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
                return Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\"}");
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/unavailable-folder", request.RequestUri.AbsolutePath);
            return Json(status, JsonSerializer.Serialize(new
            {
                error = new
                {
                    code = (int)status,
                    message = "File unavailable. refresh_token=synthetic-refresh-token ya29.synthetic-access",
                    errors = new[] { new { reason } },
                },
            }));
        }));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new GoogleDriveApi(credentials, http).EnsureRootFolderAsync(CancellationToken.None));

        Assert.Equal(status, error.StatusCode);
        Assert.Contains("drive.file", error.Message);
        Assert.Contains("очистите поле ID", error.Message);
        Assert.Contains(reason, error.Message);
        Assert.Contains($"код {(int)status}", error.Message);
        Assert.Contains("File unavailable. refresh_token=[redacted] ya29.[redacted]", error.Message);
        Assert.DoesNotContain("synthetic-refresh-token", error.Message);
        Assert.DoesNotContain("synthetic-access", error.Message);
        Assert.DoesNotContain("unavailable-folder", error.Message);
        Assert.Equal("unavailable-folder", credentials.ReadSettings().DriveFolderId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_folder_creates_an_app_tagged_root_and_saves_it_only_after_privacy_check(bool publicFolder)
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveSettings(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com"));
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        var requests = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
                return Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\"}");
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            if (request.Method == HttpMethod.Post)
            {
                requests.Add("create");
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal("DocSet Feedback", body.RootElement.GetProperty("name").GetString());
                Assert.Equal("application/vnd.google-apps.folder", body.RootElement.GetProperty("mimeType").GetString());
                Assert.Equal("1", body.RootElement.GetProperty("appProperties").GetProperty("docsetFeedbackRoot").GetString());
                Assert.False(body.RootElement.TryGetProperty("permissions", out _));
                Assert.False(body.RootElement.TryGetProperty("parents", out _));
                return Json(HttpStatusCode.OK, "{\"id\":\"app-folder\",\"webViewLink\":\"https://drive.google.test/app-folder\"}");
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.RequestUri.AbsolutePath.EndsWith("/app-folder", StringComparison.Ordinal))
            {
                requests.Add("verify");
                Assert.Null(credentials.ReadSettings().DriveFolderId);
                return Json(HttpStatusCode.OK, publicFolder
                    ? "{\"permissions\":[{\"type\":\"anyone\",\"role\":\"reader\"}]}"
                    : "{\"permissions\":[{\"type\":\"user\",\"role\":\"owner\"}]}");
            }
            requests.Add("find");
            Assert.Contains("docsetFeedbackRoot", HttpUtility.ParseQueryString(request.RequestUri.Query)["q"]);
            return Json(HttpStatusCode.OK, "{\"files\":[]}");
        }));
        var api = new GoogleDriveApi(credentials, http);

        if (publicFolder)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => api.EnsureRootFolderAsync(CancellationToken.None));
            Assert.Contains("доступен всем", error.Message);
            Assert.Null(credentials.ReadSettings().DriveFolderId);
        }
        else
        {
            Assert.Equal(("app-folder", "https://drive.google.test/app-folder"),
                await api.EnsureRootFolderAsync(CancellationToken.None));
            Assert.Equal("app-folder", credentials.ReadSettings().DriveFolderId);
        }
        Assert.Equal(new[] { "find", "create", "verify" }, requests);
    }

    [Fact]
    public async Task Delivery_uses_private_per_report_folder_and_resumable_uploads_with_local_ids()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        Directory.CreateDirectory(dir.Root);
        string queue = Path.Combine(dir.Root, "queue");
        string attachment = Path.Combine(dir.Root, "fixture.mp4");
        await File.WriteAllBytesAsync(attachment, [11, 22, 33]);
        var store = new FeedbackStore(queue);
        var report = store.Save(FeedbackKind.Bug, "Synthetic feedback", "Synthetic description", [attachment], false, null);
        var credentials = new FeedbackCredentialStore(Path.Combine(dir.Root, "credentials"));
        credentials.SaveConnection(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com", "root"), null);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        int completedUploads = 0;
        int uploadSessions = 0;
        var remoteFiles = new Dictionary<string, (string Id, string Url)>(StringComparer.Ordinal);
        var remoteFolders = new Dictionary<string, (string Id, string Url)>(StringComparer.Ordinal);
        var sessionKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var handler = new Handler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            if (request.RequestUri.Host == "oauth2.googleapis.com")
                return Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\",\"expires_in\":3600}");
            if (request.Method == HttpMethod.Get && uri.Contains("/files/root", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"id\":\"root\",\"mimeType\":\"application/vnd.google-apps.folder\",\"webViewLink\":\"https://drive.google.test/root\",\"permissions\":[]}");
            if (request.Method == HttpMethod.Get && uri.Contains("/files/feedback-folder", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"id\":\"feedback-folder\",\"mimeType\":\"application/vnd.google-apps.folder\",\"permissions\":[]}");
            if (request.Method == HttpMethod.Get)
            {
                string query = Uri.UnescapeDataString(request.RequestUri.Query);
                if (query.Contains("docsetFeedbackReport", StringComparison.Ordinal))
                {
                    var folder = remoteFolders.FirstOrDefault(item => query.Contains(item.Key, StringComparison.Ordinal));
                    return folder.Value.Id is null ? Json(HttpStatusCode.OK, "{\"files\":[]}")
                        : Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { files = new[] { new { id = folder.Value.Id, webViewLink = folder.Value.Url } } }));
                }
                if (query.Contains("docsetFeedbackFile", StringComparison.Ordinal))
                {
                    var file = remoteFiles.FirstOrDefault(item => query.Contains(item.Key, StringComparison.Ordinal));
                    return file.Value.Id is null ? Json(HttpStatusCode.OK, "{\"files\":[]}")
                        : Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { files = new[] { new { id = file.Value.Id, webViewLink = file.Value.Url } } }));
                }
                return Json(HttpStatusCode.OK, "{\"files\":[]}");
            }
            if (request.Method == HttpMethod.Post && uri.Contains("upload/drive/v3/files", StringComparison.Ordinal))
            {
                using var metadata = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                string key = metadata.RootElement.GetProperty("appProperties").GetProperty("docsetFeedbackFile").GetString()!;
                string session = "https://upload.google.test/session/" + ++uploadSessions;
                sessionKeys[session] = key;
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Headers.Location = new Uri(session);
                return response;
            }
            if (request.Method == HttpMethod.Post)
            {
                using var metadata = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                if (metadata.RootElement.TryGetProperty("appProperties", out var properties) && properties.TryGetProperty("docsetFeedbackReport", out var reportKey))
                {
                    string key = reportKey.GetString()!;
                    remoteFolders[key] = ("feedback-folder", "https://drive.google.test/feedback-folder");
                    return Json(HttpStatusCode.OK, "{\"id\":\"feedback-folder\",\"webViewLink\":\"https://drive.google.test/feedback-folder\"}");
                }
            }
            Assert.Equal(HttpMethod.Put, request.Method);
            if (request.Content!.Headers.ContentRange!.From is null)
                return new HttpResponseMessage((HttpStatusCode)308);
            completedUploads++;
            string fileId = "file-" + completedUploads;
            string fileUrl = "https://drive.google.test/" + fileId;
            remoteFiles[sessionKeys[request.RequestUri!.AbsoluteUri]] = (fileId, fileUrl);
            return Json(HttpStatusCode.OK, $"{{\"id\":\"{fileId}\",\"webViewLink\":\"{fileUrl}\"}}");
        });
        using var http = new HttpClient(handler);

        var result = await new GoogleDriveApi(credentials, http).DeliverReportAsync(report, store, null, CancellationToken.None);

        Assert.Equal("feedback-folder", result.DriveFolderId);
        Assert.StartsWith("https://drive.google.test/", result.DriveFolderUrl);
        Assert.Equal(3, completedUploads); // description, selected video, structured report.json
        Assert.Equal(3, result.DriveFiles!.Length);
        Assert.All(result.DriveFiles, file => Assert.StartsWith("file-", file.DriveFileId));
        Assert.True(File.Exists(Path.Combine(store.GetPath(report.Id), "attachments", report.Attachments[0].StoredName)));
        Assert.Null(store.ReadUploadSession(report.Id, report.Id.ToString("N") + ":" + report.Attachments[0].StoredName));

        // Simulate Drive accepting report.json while the local confirmation was lost.
        var localWithoutManifestAck = store.Update(report.Id, current => current with
            { DriveFiles = current.DriveFiles!.Where(file => file.StoredName != "report.json").ToArray() });
        int uploadsBeforeRetry = completedUploads;
        var recovered = await new GoogleDriveApi(credentials, http).DeliverReportAsync(localWithoutManifestAck, store, null, CancellationToken.None);
        Assert.Equal(uploadsBeforeRetry, completedUploads);
        Assert.Contains(recovered.DriveFiles!, file => file.StoredName == "report.json" && file.DriveFileId == "file-3");
    }

    [Fact]
    public async Task Resumable_upload_repositions_stream_to_confirmed_offset_after_partial_308()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        Directory.CreateDirectory(dir.Root);
        string source = Path.Combine(dir.Root, "partial.bin");
        await File.WriteAllBytesAsync(source, [10, 20, 30, 40, 50]);
        var store = new FeedbackStore(Path.Combine(dir.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic resumable", "Synthetic", [source], false, null);
        report = store.Update(report.Id, current => current with { DriveFolderId = "private-report-folder" });
        string uploadKey = report.Id.ToString("N") + ":" + report.Attachments[0].StoredName;
        store.SaveUploadSession(report.Id, uploadKey, "https://upload.google.test/resume");
        var credentials = new FeedbackCredentialStore(Path.Combine(dir.Root, "credentials"));
        credentials.SaveConnection(new FeedbackConnectionSettings("synthetic.apps.googleusercontent.com", "root"), null);
        credentials.SaveDriveRefreshToken("synthetic-refresh-token");
        int attachmentPut = 0;
        var handler = new Handler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            if (request.RequestUri.Host == "oauth2.googleapis.com")
                return Json(HttpStatusCode.OK, "{\"access_token\":\"synthetic-access\",\"expires_in\":3600}");
            if (request.Method == HttpMethod.Get && uri.Contains("/files/root", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"id\":\"root\",\"mimeType\":\"application/vnd.google-apps.folder\",\"permissions\":[]}");
            if (request.Method == HttpMethod.Get && uri.Contains("/files/private-report-folder", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"id\":\"private-report-folder\",\"mimeType\":\"application/vnd.google-apps.folder\",\"permissions\":[]}");
            if (request.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, "{\"files\":[]}");
            if (request.Method == HttpMethod.Post && uri.Contains("upload/drive/v3/files", StringComparison.Ordinal))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Headers.Location = new Uri("https://upload.google.test/other-session");
                return response;
            }
            if (request.Method == HttpMethod.Post) return Json(HttpStatusCode.OK, "{\"id\":\"private-report-folder\"}");
            Assert.Equal(HttpMethod.Put, request.Method);
            if (request.RequestUri.Host == "upload.google.test" && request.RequestUri.AbsolutePath == "/resume")
            {
                if (request.Content!.Headers.ContentRange!.From is null)
                    return new HttpResponseMessage((HttpStatusCode)308) { Headers = { { "Range", "bytes=0-1" } } };
                attachmentPut++;
                long from = request.Content.Headers.ContentRange.From!.Value;
                byte[] data = request.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                if (attachmentPut == 1)
                {
                    Assert.Equal(2, from);
                    Assert.Equal(new byte[] { 30, 40, 50 }, data);
                    return new HttpResponseMessage((HttpStatusCode)308) { Headers = { { "Range", "bytes=0-2" } } };
                }
                Assert.Equal(2, attachmentPut);
                Assert.Equal(3, from);
                Assert.Equal(new byte[] { 40, 50 }, data);
                return Json(HttpStatusCode.OK, "{\"id\":\"attachment-id\"}");
            }
            if (request.Content!.Headers.ContentRange!.From is null) return new HttpResponseMessage((HttpStatusCode)308);
            return Json(HttpStatusCode.OK, "{\"id\":\"other-file-id\"}");
        });
        using var http = new HttpClient(handler);

        await new GoogleDriveApi(credentials, http).DeliverReportAsync(report, store, null, CancellationToken.None);

        Assert.Equal(2, attachmentPut);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
