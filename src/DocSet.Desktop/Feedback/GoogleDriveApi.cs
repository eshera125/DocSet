using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.IO;
using System.Text.Json;

namespace DocSet.Desktop.Feedback;

internal sealed class GoogleDriveApi(FeedbackCredentialStore credentials, HttpClient? http = null) : IFeedbackDrive
{
    private const string Base = "https://www.googleapis.com/drive/v3/files";
    private const string FolderMime = "application/vnd.google-apps.folder";
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    private readonly GoogleDriveOAuth _oauth = new(credentials, http);
    private sealed class UploadSessionExpiredException() : IOException { }
    private sealed class UploadAlreadyCompletedException(string id, string url) : Exception
    { internal string Id { get; } = id; internal string Url { get; } = url; }

    internal Task ConnectAsync(CancellationToken cancellationToken) =>
        _oauth.ConnectAsync(credentials.ReadSettings().GoogleClientId ?? "", cancellationToken);

    internal async Task CheckConnectionAsync(CancellationToken cancellationToken)
    {
        string token = await AccessToken(cancellationToken).ConfigureAwait(false);
        using var request = Authorized(HttpMethod.Get, Base + "?pageSize=1&fields=files(id)", token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<(string Id, string WebLink)> EnsureRootFolderAsync(CancellationToken cancellationToken)
    {
        string token = await AccessToken(cancellationToken).ConfigureAwait(false);
        var settings = credentials.ReadSettings();
        if (!string.IsNullOrWhiteSpace(settings.DriveFolderId))
        {
            using var get = Authorized(HttpMethod.Get,
                Base + "/" + Uri.EscapeDataString(settings.DriveFolderId) + "?fields=id,name,mimeType,trashed,webViewLink,permissions(type,role)", token);
            using var response = await _http.SendAsync(get, cancellationToken).ConfigureAwait(false);
            await EnsureSuccess(response, cancellationToken, configuredFolder: true).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            string mime = json.RootElement.GetProperty("mimeType").GetString() ?? "";
            bool trashed = json.RootElement.TryGetProperty("trashed", out var t) && t.GetBoolean();
            if (mime != FolderMime || trashed) throw new InvalidOperationException("Выбранный объект Google Drive не является доступной папкой.");
            RejectPublicPermissions(json.RootElement);
            return (json.RootElement.GetProperty("id").GetString()!, json.RootElement.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
        }

        string query = "mimeType='" + FolderMime + "' and trashed=false and appProperties has { key='docsetFeedbackRoot' and value='1' }";
        using (var find = Authorized(HttpMethod.Get, Base + "?pageSize=10&fields=files(id,name,webViewLink)&q=" + Uri.EscapeDataString(query), token))
        using (var response = await _http.SendAsync(find, cancellationToken).ConfigureAwait(false))
        {
            await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (json.RootElement.GetProperty("files").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } existing)
            {
                string existingId = existing.GetProperty("id").GetString()!;
                await VerifyPrivateFolder(existingId, token, cancellationToken).ConfigureAwait(false);
                return (existingId, existing.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
            }
        }

        var body = JsonSerializer.Serialize(new { name = "DocSet Feedback", mimeType = FolderMime, appProperties = new Dictionary<string, string> { ["docsetFeedbackRoot"] = "1" } });
        using var create = Authorized(HttpMethod.Post, Base + "?fields=id,name,webViewLink", token, body);
        using var created = await _http.SendAsync(create, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(created, cancellationToken).ConfigureAwait(false);
        using var result = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        string id = result.RootElement.GetProperty("id").GetString()!;
        string url = result.RootElement.TryGetProperty("webViewLink", out var web) ? web.GetString() ?? "" : "";
        await VerifyPrivateFolder(id, token, cancellationToken).ConfigureAwait(false);
        credentials.SaveSettings(settings with { DriveFolderId = id });
        return (id, url);
    }

    public async Task<FeedbackReport> DeliverReportAsync(FeedbackReport report, FeedbackStore store,
        IProgress<FeedbackUploadProgress>? progress, CancellationToken cancellationToken)
    {
        var (rootId, _) = await EnsureRootFolderAsync(cancellationToken).ConfigureAwait(false);
        string token = await AccessToken(cancellationToken).ConfigureAwait(false);
        string reportKey = report.Id.ToString("N");
        var remoteFolder = await FindChildByProperty(rootId, "docsetFeedbackReport", reportKey, token, cancellationToken).ConfigureAwait(false);
        if (remoteFolder is null)
        {
            string folderBody = JsonSerializer.Serialize(new
            {
                name = report.DisplayId + " — " + report.Title,
                mimeType = FolderMime,
                parents = new[] { rootId },
                appProperties = new Dictionary<string, string> { ["docsetFeedbackReport"] = reportKey },
            });
            remoteFolder = await CreateJsonFile(folderBody, token, cancellationToken).ConfigureAwait(false);
        }
        string folderId = remoteFolder.Value.Id;
        await VerifyPrivateFolder(folderId, token, cancellationToken).ConfigureAwait(false);
        string folderUrl = FolderUrl(folderId, remoteFolder.Value.Url);
        report = store.Update(report.Id, r => r with { DriveFolderId = folderId, DriveFolderUrl = folderUrl, Status = FeedbackStatus.Sending, Error = null });

        var sources = new List<(string Name, string Path, string Type)>();
        string localFolder = store.GetPath(report.Id);
        foreach (string name in new[] { "description.md", "diagnostics.json" })
        {
            string path = Path.Combine(localFolder, name);
            if (name == "diagnostics.json" && !report.DiagnosticsIncluded) continue;
            if (!File.Exists(path))
            {
                if (name == "diagnostics.json" && report.DiagnosticsIncluded)
                    throw new FileNotFoundException("Диагностика была включена пользователем, но её локальная копия отсутствует. Обращение оставлено в очереди.");
                continue;
            }
            sources.Add((name, path, name.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "text/markdown"));
        }
        foreach (var item in report.Attachments)
            sources.Add((item.Name, Path.Combine(localFolder, "attachments", item.StoredName), item.ContentType));

        var completed = (report.DriveFiles ?? []).ToDictionary(f => f.StoredName, StringComparer.Ordinal);
        foreach (var file in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(file.Path)) throw new FileNotFoundException("Локальная копия вложения отсутствует; обращение оставлено в очереди.");
            string appKey = reportKey + ":" + Path.GetFileName(file.Path);
            var existing = await FindChildByProperty(folderId, "docsetFeedbackFile", appKey, token, cancellationToken).ConfigureAwait(false);
            if (existing is null)
                existing = await UploadResumable(report, file.Name, file.Path, file.Type, appKey, token, store, progress, cancellationToken).ConfigureAwait(false);
            completed[Path.GetFileName(file.Path)] = new FeedbackRemoteFile(Path.GetFileName(file.Path), existing.Value.Id, existing.Value.Url);
            report = store.Update(report.Id, r => r with { DriveFiles = completed.Values.ToArray() });
        }

        // report.json is uploaded last so it contains stable remote IDs for all other files.
        string localReport = Path.Combine(localFolder, "report.json");
        string reportAppKey = reportKey + ":report.json";
        var existingReport = await FindChildByProperty(folderId, "docsetFeedbackFile", reportAppKey, token, cancellationToken).ConfigureAwait(false);
        if (existingReport is null)
        {
            existingReport = await UploadResumable(report, "report.json", localReport, "application/json", reportAppKey, token, store, progress, cancellationToken).ConfigureAwait(false);
        }
        completed["report.json"] = new FeedbackRemoteFile("report.json", existingReport.Value.Id, existingReport.Value.Url);
        report = store.Update(report.Id, r => r with { DriveFiles = completed.Values.ToArray() });
        return store.Update(report.Id, r => r with { DriveFolderId = folderId, DriveFolderUrl = folderUrl, DriveFiles = completed.Values.ToArray() });
    }

    private static string FolderUrl(string id, string? supplied) => !string.IsNullOrWhiteSpace(supplied)
        ? supplied
        : "https://drive.google.com/drive/folders/" + Uri.EscapeDataString(id);

    private async Task VerifyPrivateFolder(string id, string token, CancellationToken cancellationToken)
    {
        using var request = Authorized(HttpMethod.Get, Base + "/" + Uri.EscapeDataString(id) + "?fields=id,mimeType,permissions(type,role)", token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        RejectPublicPermissions(json.RootElement);
    }

    private static void RejectPublicPermissions(JsonElement file)
    {
        if (!file.TryGetProperty("permissions", out var permissions)) return;
        if (permissions.EnumerateArray().Any(permission => permission.TryGetProperty("type", out var type) && type.GetString() == "anyone"))
            throw new InvalidOperationException("Выбранная папка или её общий родитель доступен всем. Используйте приватную папку Google Drive.");
    }

    private async Task<(string Id, string Url)?> FindChildByProperty(string parentId, string property, string value,
        string token, CancellationToken cancellationToken)
    {
        string query = "'" + parentId + "' in parents and trashed=false and appProperties has { key='" + property + "' and value='" + value + "' }";
        string url = Base + "?pageSize=10&fields=files(id,name,webViewLink)&q=" + Uri.EscapeDataString(query);
        using var request = Authorized(HttpMethod.Get, url, token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        foreach (var item in json.RootElement.GetProperty("files").EnumerateArray())
            return (item.GetProperty("id").GetString()!, item.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
        return null;
    }

    private async Task<(string Id, string Url)> CreateJsonFile(string body, string token, CancellationToken cancellationToken)
    {
        using var request = Authorized(HttpMethod.Post, Base + "?fields=id,webViewLink", token, body);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return (json.RootElement.GetProperty("id").GetString()!, json.RootElement.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
    }

    private async Task<(string Id, string Url)> UploadResumable(FeedbackReport report, string name, string path, string mime,
        string appKey, string token, FeedbackStore store, IProgress<FeedbackUploadProgress>? progress, CancellationToken cancellationToken)
    {
        const int chunkSize = 8 * 1024 * 1024;
        long length = new FileInfo(path).Length;
        string? session = store.ReadUploadSession(report.Id, appKey);
        if (session is null)
        {
            session = await StartUploadSession(report, name, mime, appKey, token, length, cancellationToken).ConfigureAwait(false);
            store.SaveUploadSession(report.Id, appKey, session);
        }

        long offset;
        try { offset = await GetResumeOffset(session, length, token, cancellationToken).ConfigureAwait(false); }
        catch (UploadSessionExpiredException)
        {
            store.RemoveUploadSession(report.Id, appKey);
            session = await StartUploadSession(report, name, mime, appKey, token, length, cancellationToken).ConfigureAwait(false);
            store.SaveUploadSession(report.Id, appKey, session);
            offset = 0;
        }
        catch (UploadAlreadyCompletedException complete)
        {
            store.RemoveUploadSession(report.Id, appKey);
            progress?.Report(new FeedbackUploadProgress(name, length, length));
            return (complete.Id, complete.Url);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        stream.Position = offset;
        while (offset < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = offset;
            int count = (int)Math.Min(chunkSize, length - offset);
            byte[] data = new byte[count];
            await stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            using var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue(mime);
            content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + count - 1, length);
            using var put = new HttpRequestMessage(HttpMethod.Put, session) { Content = content };
            put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage rawResponse;
            try { rawResponse = await _http.SendAsync(put, cancellationToken).ConfigureAwait(false); }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(data); }
            using var response = rawResponse;
            if (response.StatusCode == (HttpStatusCode)308)
            {
                offset = ParseUploadedEnd(response.Headers.TryGetValues("Range", out var range) ? range.FirstOrDefault() : null);
                store.SaveUploadSession(report.Id, appKey, session);
                progress?.Report(new FeedbackUploadProgress(name, Math.Min(length, offset), length));
                continue;
            }
            await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            store.RemoveUploadSession(report.Id, appKey);
            progress?.Report(new FeedbackUploadProgress(name, length, length));
            return (json.RootElement.GetProperty("id").GetString()!, json.RootElement.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
        }
        throw new IOException("Google Drive завершил загрузку без подтверждения файла.");
    }

    private async Task<string> StartUploadSession(FeedbackReport report, string name, string mime, string appKey,
        string token, long length, CancellationToken cancellationToken)
    {
        string metadata = JsonSerializer.Serialize(new { name, mimeType = mime, parents = new[] { report.DriveFolderId! }, appProperties = new Dictionary<string, string> { ["docsetFeedbackFile"] = appKey } });
        using var init = Authorized(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&fields=id,webViewLink", token, metadata);
        init.Headers.TryAddWithoutValidation("X-Upload-Content-Type", mime);
        init.Headers.TryAddWithoutValidation("X-Upload-Content-Length", length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var response = await _http.SendAsync(init, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        string? session = response.Headers.Location?.ToString();
        if (string.IsNullOrWhiteSpace(session)) throw new IOException("Google Drive не вернул адрес resumable upload.");
        return session;
    }

    private async Task<long> GetResumeOffset(string session, long length, string token, CancellationToken cancellationToken)
    {
        using var content = new ByteArrayContent([]);
        content.Headers.ContentRange = new ContentRangeHeaderValue(length);
        using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == (HttpStatusCode)308)
            return ParseUploadedEnd(response.Headers.TryGetValues("Range", out var range) ? range.FirstOrDefault() : null);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            throw new UploadAlreadyCompletedException(json.RootElement.GetProperty("id").GetString()!,
                json.RootElement.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? "" : "");
        }
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            throw new UploadSessionExpiredException();
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private static long ParseUploadedEnd(string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return 0;
        int dash = range.LastIndexOf('-');
        return dash < 0 || !long.TryParse(range[(dash + 1)..], out long end) ? 0 : end + 1;
    }

    private async Task<string> AccessToken(CancellationToken cancellationToken)
    {
        string? id = credentials.ReadSettings().GoogleClientId;
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Введите Google OAuth Client ID в настройках обратной связи.");
        return await _oauth.GetAccessTokenAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token, string? body = null)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken cancellationToken, bool configuredFolder = false)
    {
        if (response.IsSuccessStatusCode) return;
        string responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var providerError = ParseProviderError(responseBody);
        string providerDetail = FormatProviderError(providerError);
        if (providerError.Reason == "storageQuotaExceeded")
            throw new HttpRequestException("В хранилище Google Drive недостаточно места. " + providerDetail, null, response.StatusCode);
        if (configuredFolder && (response.StatusCode == HttpStatusCode.NotFound ||
            response.StatusCode == HttpStatusCode.Forbidden &&
            providerError.Reason is "appNotAuthorizedToFile" or "insufficientFilePermissions"))
            throw new HttpRequestException("Папка с указанным ID недоступна DocSet. Доступ drive.file распространяется на папки, " +
                "которые DocSet создал или к которым приложению предоставлен доступ. Чтобы использовать приватную папку DocSet, " +
                "очистите поле ID и нажмите «Создать или проверить целевую папку». " + providerDetail, null, response.StatusCode);
        string message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Авторизация Google истекла. Подключите Google Drive повторно.",
            HttpStatusCode.Forbidden => "Google Drive отказал в доступе. Проверьте scope drive.file и доступ к папке.",
            HttpStatusCode.NotFound => "Папка Google Drive недоступна или удалена. Проверьте её ID и разрешения.",
            HttpStatusCode.InsufficientStorage => "В хранилище Google Drive недостаточно места.",
            _ => $"Google Drive API вернул HTTP {(int)response.StatusCode}.",
        };
        throw new HttpRequestException(message + " " + providerDetail, null, response.StatusCode);
    }

    private sealed record SafeProviderError(string? Code, string? Reason, string? Message);

    private static SafeProviderError ParseProviderError(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("error", out var error))
                return new SafeProviderError(null, null, null);
            if (error.ValueKind == JsonValueKind.String)
                return new SafeProviderError(null, SafeProviderValue(error.GetString()), null);
            if (error.ValueKind != JsonValueKind.Object) return new SafeProviderError(null, null, null);

            string? code = error.TryGetProperty("code", out var codeValue) && codeValue.ValueKind == JsonValueKind.Number
                ? codeValue.GetRawText() : null;
            string? message = error.TryGetProperty("message", out var messageValue) && messageValue.ValueKind == JsonValueKind.String
                ? SafeProviderValue(messageValue.GetString()) : null;
            string? reason = null;
            if (error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                foreach (var item in errors.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("reason", out var reasonValue) &&
                        reasonValue.ValueKind == JsonValueKind.String && (reason = SafeProviderValue(reasonValue.GetString())) is not null)
                        break;
            return new SafeProviderError(code, reason, message);
        }
        catch (JsonException) { return new SafeProviderError(null, null, null); }
    }

    private static string? SafeProviderValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string safe = System.Text.RegularExpressions.Regex.Replace(value,
            "(?i)\\b(Bearer\\s+|ya29\\.|GOCSPX-|(?:access|refresh|id)[_ -]?token\\s*[=:]\\s*|authorization[_ -]?code\\s*[=:]\\s*|client[_ -]?(?:id|secret)\\s*[=:]\\s*|code[_ -]?verifier\\s*[=:]\\s*|state\\s*[=:]\\s*)[A-Z0-9._~+/=%-]+",
            "$1[redacted]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        safe = string.Concat(safe.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (safe.Length > 240) safe = safe[..240];
        return safe;
    }

    private static string FormatProviderError(SafeProviderError error)
    {
        string[] parts =
        [
            error.Code is null ? "" : $"код {error.Code}",
            error.Reason is null ? "" : $"причина {error.Reason}",
            error.Message is null ? "" : error.Message,
        ];
        string detail = string.Join("; ", parts.Where(part => part.Length > 0));
        return detail.Length == 0 ? "" : "Google Drive сообщил: " + detail + ".";
    }
}
