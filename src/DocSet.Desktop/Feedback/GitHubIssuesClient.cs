using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DocSet.Desktop.Feedback;

internal sealed class GitHubIssuesClient(FeedbackCredentialStore credentials, HttpClient? http = null) : IFeedbackIssues
{
    internal const string Repository = "eshera125/DocSet-feedback";
    private const string Api = "https://api.github.com/repos/" + Repository;
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };

    public async Task CheckConnectionAsync(CancellationToken cancellationToken)
    {
        string token;
        try { token = credentials.ReadIssuesToken(); }
        catch (IOException) { throw new InvalidOperationException("GitHub Issues не подключён. Сохраните отдельный PAT в настройках обратной связи."); }
        await EnsurePrivateRepository(token, cancellationToken).ConfigureAwait(false);
        using var request = Authorized(HttpMethod.Get, Api + "/issues?per_page=1", token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> CreateOrFindIssueAsync(FeedbackReport report, CancellationToken cancellationToken)
    {
        string token;
        try { token = credentials.ReadIssuesToken(); }
        catch (IOException) { throw new InvalidOperationException("GitHub Issues не подключён. Сохраните отдельный PAT в настройках обратной связи."); }
        await EnsurePrivateRepository(token, cancellationToken).ConfigureAwait(false);
        await EnsureLabels(token, cancellationToken).ConfigureAwait(false);
        string marker = Marker(report.Id);
        var existing = await FindByMarker(token, marker, cancellationToken).ConfigureAwait(false);
        if (existing is not null) return existing;

        string driveUrl = string.IsNullOrWhiteSpace(report.DriveFolderUrl) ? "(ссылка на приватную папку отсутствует)" : report.DriveFolderUrl;
        string kind = report.Kind switch
        {
            FeedbackKind.Bug => "Ошибка",
            FeedbackKind.Usability => "Неудобство интерфейса",
            FeedbackKind.Enhancement => "Улучшение",
            FeedbackKind.Feature => "Новая функция",
            _ => "Обратная связь",
        };
        string body = $"{marker}\n\n**Идентификатор:** {report.DisplayId}\n**Тип:** {kind}\n**Версия DocSet:** {report.AppVersion}\n**Git SHA:** {report.GitSha ?? "не указан"}\n**Создано:** {report.CreatedAt:O}\n\n{report.Description}\n\nВложения и структурированные сведения находятся в приватной папке Google Drive: {driveUrl}";
        string title = $"[{report.DisplayId}] {report.Title}";
        var labels = new[] { report.Kind switch
        {
            FeedbackKind.Bug => "bug",
            FeedbackKind.Usability => "ux",
            FeedbackKind.Enhancement => "enhancement",
            FeedbackKind.Feature => "feature",
            _ => "needs-triage",
        }, "needs-triage" }.Distinct(StringComparer.Ordinal).ToArray();
        string jsonBody = JsonSerializer.Serialize(new { title, body, labels });
        using var request = Authorized(HttpMethod.Post, Api + "/issues", token, jsonBody);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return json.RootElement.GetProperty("html_url").GetString()!;
    }

    private async Task EnsurePrivateRepository(string token, CancellationToken cancellationToken)
    {
        using var request = Authorized(HttpMethod.Get, Api, token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!json.RootElement.TryGetProperty("private", out var isPrivate) || isPrivate.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Целевой репозиторий DocSet не подтверждён как приватный. Отправка остановлена.");
    }

    public async Task<string?> GetIssueStateAsync(string issueUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(issueUrl, UriKind.Absolute, out var uri) || uri.Host != "github.com" || !uri.AbsolutePath.StartsWith("/" + Repository + "/issues/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Сохранённая ссылка на GitHub Issue недействительна.");
        string token = credentials.ReadIssuesToken();
        string number = uri.AbsolutePath.Split('/').Last();
        using var request = Authorized(HttpMethod.Get, Api + "/issues/" + Uri.EscapeDataString(number), token);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return json.RootElement.GetProperty("state").GetString();
    }

    private async Task EnsureLabels(string token, CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? next = Api + "/labels?per_page=100";
        while (next is not null)
        {
            using var request = Authorized(HttpMethod.Get, next, token);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            foreach (var label in json.RootElement.EnumerateArray()) existing.Add(label.GetProperty("name").GetString() ?? "");
            next = NextLink(response);
        }
        (string Name, string Color, string Description)[] required =
        [
            ("bug", "d73a4a", "Bug report from DocSet feedback"),
            ("ux", "cfd3d7", "User experience feedback from DocSet"),
            ("enhancement", "a2eeef", "Improvement suggestion from DocSet"),
            ("feature", "7057ff", "Feature request from DocSet"),
            ("needs-triage", "fbca04", "Needs review and triage"),
        ];
        foreach (var label in required)
        {
            if (existing.Contains(label.Name)) continue;
            string body = JsonSerializer.Serialize(new { name = label.Name, color = label.Color, description = label.Description });
            using var request = Authorized(HttpMethod.Post, Api + "/labels", token, body);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict) continue;
            await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string?> FindByMarker(string token, string marker, CancellationToken cancellationToken)
    {
        string? next = Api + "/issues?state=all&per_page=100";
        while (next is not null)
        {
            using var request = Authorized(HttpMethod.Get, next, token);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            await EnsureSuccess(response, cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            foreach (var issue in json.RootElement.EnumerateArray())
            {
                if (issue.TryGetProperty("body", out var body) && body.GetString()?.Contains(marker, StringComparison.Ordinal) == true)
                    return issue.GetProperty("html_url").GetString();
            }
            next = NextLink(response);
        }
        return null;
    }

    private static string Marker(Guid id) => "<!-- docset-feedback-id:" + id.ToString("N") + " -->";

    private HttpRequestMessage Authorized(HttpMethod method, string url, string token, string? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("DocSet-Feedback/0.1");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    private static string? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values)) return null;
        foreach (string item in values.SelectMany(v => v.Split(',')))
        {
            if (!item.Contains("rel=\"next\"", StringComparison.Ordinal)) continue;
            int start = item.IndexOf('<'); int end = item.IndexOf('>');
            if (start >= 0 && end > start) return item[(start + 1)..end];
        }
        return null;
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        string message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "GitHub PAT истёк или отозван. Обновите его в настройках обратной связи.",
            HttpStatusCode.Forbidden => "GitHub отказал в доступе. Для приватного DocSet нужны права Issues read/write.",
            HttpStatusCode.NotFound => "Приватный репозиторий DocSet недоступен для этой авторизации.",
            HttpStatusCode.UnprocessableEntity => "GitHub не принял Issue или метку. Проверьте доступ к репозиторию и его настройки.",
            HttpStatusCode.TooManyRequests => "GitHub временно ограничил запросы. Повторите отправку позже.",
            _ => $"GitHub Issues API вернул HTTP {(int)response.StatusCode}.",
        };
        throw new HttpRequestException(message, null, response.StatusCode);
    }
}
