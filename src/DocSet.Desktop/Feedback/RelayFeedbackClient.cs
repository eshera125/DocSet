using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DocSet.Desktop.Feedback;

/// <summary>Sends feedback reports and attachments to the DocSet feedback relay without client-side secrets.</summary>
internal sealed class RelayFeedbackClient(string? baseUrl = null, HttpClient? http = null)
{
    internal const string DefaultBaseUrl = "https://feedback.stadia-id.ru";
    internal const string BaseUrlEnvVar = "DOCSET_FEEDBACK_URL";

    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    private readonly string _baseUrl = ResolveBaseUrl(baseUrl);

    internal static string ResolveBaseUrl(string? explicitUrl = null, FeedbackCredentialStore? credentials = null)
    {
        string? candidate = !string.IsNullOrWhiteSpace(explicitUrl)
            ? explicitUrl
            : Environment.GetEnvironmentVariable(BaseUrlEnvVar);
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = credentials?.ReadSettings().RelayUrl;
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = DefaultBaseUrl;
        return candidate.Trim().TrimEnd('/');
    }

    internal async Task<string> DeliverAsync(
        FeedbackReport report,
        FeedbackStore store,
        IProgress<FeedbackUploadProgress>? progress,
        CancellationToken cancellationToken)
    {
        string folder = store.GetPath(report.Id);
        using var form = new MultipartFormDataContent();
        string reportJson = JsonSerializer.Serialize(new
        {
            id = report.Id,
            displayId = report.DisplayId,
            kind = report.Kind.ToString(),
            title = report.Title,
            description = report.Description,
            appVersion = report.AppVersion,
            gitSha = report.GitSha,
            diagnosticsIncluded = report.DiagnosticsIncluded,
        });
        form.Add(new StringContent(reportJson, Encoding.UTF8, "application/json"), "report");

        var openedStreams = new List<FileStream>();
        try
        {
            long totalBytes = report.Attachments.Sum(a => a.Size);
            void AttachIfExists(string fieldName, string path, string fileName, string contentType)
            {
                if (!File.Exists(path)) return;
                var stream = File.OpenRead(path);
                openedStreams.Add(stream);
                var content = new StreamContent(stream);
                content.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var parsed)
                    ? parsed
                    : new MediaTypeHeaderValue("application/octet-stream");
                form.Add(content, fieldName, fileName);
            }

            if (report.DiagnosticsIncluded)
            {
                string diagPath = Path.Combine(folder, "diagnostics.json");
                if (!File.Exists(diagPath))
                    throw new IOException("Диагностика была включена пользователем, но её локальная копия отсутствует. Обращение осталось в очереди.");
                AttachIfExists("diagnostics", diagPath, "diagnostics.json", "application/json");
            }

            foreach (var attachment in report.Attachments)
            {
                string path = Path.Combine(folder, "attachments", attachment.StoredName);
                if (!File.Exists(path))
                    throw new FileNotFoundException($"Не найдена локальная копия вложения «{attachment.Name}».", path);
                AttachIfExists("file", path, attachment.Name, attachment.ContentType);
            }

            progress?.Report(new FeedbackUploadProgress("обращение", 0, totalBytes));
            using var response = await _http.PostAsync(_baseUrl + "/api/feedback", form, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string detail = TryExtractError(body) ?? $"HTTP {(int)response.StatusCode}";
                throw new HttpRequestException($"Сервер обратной связи отклонил отправку: {detail}", null, response.StatusCode);
            }

            using var json = JsonDocument.Parse(body);
            string? issueUrl = json.RootElement.TryGetProperty("issueUrl", out var urlProp) ? urlProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(issueUrl))
                throw new InvalidDataException("Сервер обратной связи не вернул ссылку на GitHub Issue.");

            progress?.Report(new FeedbackUploadProgress("обращение", totalBytes, totalBytes));
            return issueUrl;
        }
        finally
        {
            foreach (var stream in openedStreams)
                stream.Dispose();
        }
    }

    internal async Task<string?> GetIssueStateAsync(Guid reportId, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(_baseUrl + $"/api/feedback/{reportId:D}", cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("issueState", out var state) ? state.GetString() : null;
    }

    private static string? TryExtractError(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
