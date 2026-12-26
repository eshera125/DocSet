using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

var config = RelayConfig.FromEnvironment();
builder.WebHost.UseUrls(config.BindUrl);
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = config.MaxReportBytes + (2 * 1024 * 1024);
    options.MemoryBufferThreshold = 256 * 1024;
});
builder.Services.AddSingleton(config);
builder.Services.AddHttpClient<GitHubIssuesRelayClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(45);
    client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DocSet-FeedbackRelay", "1.0"));
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
});
builder.Services.AddSingleton<FeedbackDiskStore>();
builder.Services.AddHostedService<AttachmentCleanupService>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        if (context.Request.Path.StartsWithSegments("/healthz"))
            return RateLimitPartition.GetNoLimiter("health");

        string key = context.Request.Headers["X-Real-IP"].FirstOrDefault()
            ?? context.Connection.RemoteIpAddress?.ToString()
            ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.RateLimitPerHour,
            Window = TimeSpan.FromHours(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    });
});

var app = builder.Build();
app.UseRateLimiter();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.MapGet("/api/feedback/{id:guid}", async (
    Guid id,
    FeedbackDiskStore disk,
    GitHubIssuesRelayClient github,
    CancellationToken ct) =>
{
    var meta = disk.ReadMeta(id);
    if (meta is null) return Results.NotFound(new { error = "Обращение не найдено." });

    string? state = meta.IssueState;
    if (meta.IssueNumber is int num && !string.IsNullOrWhiteSpace(config.GitHubToken))
    {
        try
        {
            var fetched = await github.GetIssueStateAsync(num, ct);
            if (fetched is not null && fetched != state)
            {
                state = fetched;
                disk.SaveMeta(meta with
                {
                    IssueState = fetched,
                    ClosedAt = fetched == "closed" ? (meta.ClosedAt ?? DateTimeOffset.UtcNow) : null,
                });
            }
        }
        catch (HttpRequestException)
        {
            // Return cached state when GitHub is temporarily unreachable.
        }
    }

    return Results.Ok(new
    {
        reportId = meta.ReportId,
        displayId = meta.DisplayId,
        issueUrl = meta.IssueUrl,
        issueState = state,
    });
});

app.MapPost("/api/feedback", async (
    HttpRequest request,
    FeedbackDiskStore disk,
    GitHubIssuesRelayClient github,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Ожидается multipart/form-data." });

    IFormCollection form;
    try
    {
        form = await request.ReadFormAsync(ct);
    }
    catch (InvalidDataException)
    {
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    }

    string? reportJson = form["report"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(reportJson))
        return Results.BadRequest(new { error = "Отсутствует поле report." });

    IncomingReport? incoming;
    try
    {
        incoming = JsonSerializer.Deserialize<IncomingReport>(reportJson, JsonDefaults.Options);
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "Некорректный JSON в поле report." });
    }

    if (incoming is null || incoming.Id == Guid.Empty)
        return Results.BadRequest(new { error = "Некорректный идентификатор обращения." });

    string title = (incoming.Title ?? "").Trim();
    if (title.Length is < 1 or > 160)
        return Results.BadRequest(new { error = "Название должно содержать от 1 до 160 символов." });

    string description = incoming.Description ?? "";
    if (description.Length > 20_000)
        return Results.BadRequest(new { error = "Описание превышает 20 000 символов." });

    // Idempotency: if this UUID was already sent to GitHub, return the stored result.
    var existing = disk.ReadMeta(incoming.Id);
    if (existing is not null && !string.IsNullOrWhiteSpace(existing.IssueUrl))
    {
        return Results.Ok(new
        {
            reportId = existing.ReportId,
            displayId = existing.DisplayId,
            issueUrl = existing.IssueUrl,
            status = "sent",
        });
    }

    long incomingBytes = form.Files.Sum(f => f.Length);
    if (incomingBytes > config.MaxReportBytes)
        return Results.Json(new { error = $"Суммарный размер файлов превышает {config.MaxReportBytes / 1024 / 1024} МБ." }, statusCode: StatusCodes.Status413PayloadTooLarge);

    if (disk.GetTotalBytes() + incomingBytes > config.MaxDiskBytes)
        return Results.Json(new { error = "Хранилище вложений на сервере временно заполнено. Попробуйте позже." }, statusCode: StatusCodes.Status507InsufficientStorage);

    if (string.IsNullOrWhiteSpace(config.GitHubToken))
        return Results.Json(new { error = "Сервер обратной связи не настроен (отсутствует GITHUB_TOKEN)." }, statusCode: StatusCodes.Status503ServiceUnavailable);

    string displayId = string.IsNullOrWhiteSpace(incoming.DisplayId)
        ? $"FB-{DateTimeOffset.UtcNow:yyyyMMdd}-{incoming.Id.ToString("N")[..8].ToUpperInvariant()}"
        : incoming.DisplayId.Trim()[..Math.Min(incoming.DisplayId.Trim().Length, 48)];

    var savedFiles = await disk.SaveFilesAsync(incoming.Id, form.Files, ct);
    var meta = new StoredMeta(
        ReportId: incoming.Id,
        DisplayId: displayId,
        Kind: string.IsNullOrWhiteSpace(incoming.Kind) ? "Bug" : incoming.Kind,
        Title: title,
        CreatedAt: DateTimeOffset.UtcNow,
        AppVersion: incoming.AppVersion ?? "unknown",
        GitSha: incoming.GitSha,
        DiagnosticsIncluded: incoming.DiagnosticsIncluded,
        Attachments: savedFiles,
        IssueNumber: existing?.IssueNumber,
        IssueUrl: existing?.IssueUrl,
        IssueState: existing?.IssueState,
        ClosedAt: existing?.ClosedAt);
    disk.SaveMeta(meta);

    try
    {
        var created = await github.CreateOrFindIssueAsync(meta, description, ct);
        meta = meta with
        {
            IssueNumber = created.Number,
            IssueUrl = created.Url,
            IssueState = "open",
        };
        disk.SaveMeta(meta);
        logger.LogInformation("Feedback {DisplayId} ({ReportId}) recorded as issue #{Number}", displayId, incoming.Id, created.Number);
        return Results.Ok(new
        {
            reportId = meta.ReportId,
            displayId = meta.DisplayId,
            issueUrl = meta.IssueUrl,
            status = "sent",
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        logger.LogError(ex, "Failed to create GitHub issue for feedback {DisplayId} ({ReportId})", displayId, incoming.Id);
        return Results.Json(new { error = "Файлы сохранены, но не удалось создать GitHub Issue. Повторите отправку." }, statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/admin/cleanup", async (
    HttpRequest request,
    AttachmentCleanupService cleanup,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(config.AdminToken))
        return Results.NotFound();

    string? auth = request.Headers.Authorization.FirstOrDefault();
    string expected = "Bearer " + config.AdminToken;
    if (auth is null || !FixedTimeEquals(auth, expected))
        return Results.Unauthorized();

    var result = await cleanup.RunOnceAsync(ct);
    return Results.Ok(result);
});

app.Run();

static bool FixedTimeEquals(string a, string b)
{
    byte[] ab = Encoding.UTF8.GetBytes(a);
    byte[] bb = Encoding.UTF8.GetBytes(b);
    return CryptographicOperations.FixedTimeEquals(ab, bb);
}

internal static class JsonDefaults
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

internal sealed record RelayConfig(
    string BindUrl,
    string StorageDir,
    string GitHubRepo,
    string? GitHubToken,
    string? AdminToken,
    long MaxReportBytes,
    long MaxDiskBytes,
    int RetentionDaysClosed,
    int RateLimitPerHour,
    int CleanupIntervalHours)
{
    internal static RelayConfig FromEnvironment()
    {
        long ParseLong(string key, long fallback) =>
            long.TryParse(Environment.GetEnvironmentVariable(key), out long v) && v > 0 ? v : fallback;
        int ParseInt(string key, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(key), out int v) && v > 0 ? v : fallback;

        return new RelayConfig(
            BindUrl: Environment.GetEnvironmentVariable("BIND_URL") ?? "http://127.0.0.1:8095",
            StorageDir: Environment.GetEnvironmentVariable("STORAGE_DIR") ?? "/var/lib/docset-feedback",
            GitHubRepo: Environment.GetEnvironmentVariable("GITHUB_REPO") ?? "eshera125/DocSet-feedback",
            GitHubToken: Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
            AdminToken: Environment.GetEnvironmentVariable("ADMIN_TOKEN"),
            MaxReportBytes: ParseLong("MAX_REPORT_BYTES", 100L * 1024 * 1024),
            MaxDiskBytes: ParseLong("MAX_DISK_BYTES", 2L * 1024 * 1024 * 1024),
            RetentionDaysClosed: ParseInt("RETENTION_DAYS_CLOSED", 30),
            RateLimitPerHour: ParseInt("RATE_LIMIT_PER_HOUR", 10),
            CleanupIntervalHours: ParseInt("CLEANUP_INTERVAL_HOURS", 24));
    }
}

internal sealed record IncomingReport(
    Guid Id,
    string? DisplayId,
    string? Kind,
    string? Title,
    string? Description,
    string? AppVersion,
    string? GitSha,
    bool DiagnosticsIncluded);

internal sealed record SavedFile(string Field, string OriginalName, string StoredName, long Size, string ContentType);

internal sealed record StoredMeta(
    Guid ReportId,
    string DisplayId,
    string Kind,
    string Title,
    DateTimeOffset CreatedAt,
    string AppVersion,
    string? GitSha,
    bool DiagnosticsIncluded,
    SavedFile[] Attachments,
    int? IssueNumber = null,
    string? IssueUrl = null,
    string? IssueState = null,
    DateTimeOffset? ClosedAt = null,
    DateTimeOffset? AttachmentsCleanedAt = null);

internal sealed class FeedbackDiskStore(RelayConfig config)
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    internal string ReportDir(Guid id) => Path.Combine(config.StorageDir, id.ToString("N"));
    internal string AttachmentsDir(Guid id) => Path.Combine(ReportDir(id), "attachments");
    private string MetaPath(Guid id) => Path.Combine(ReportDir(id), "meta.json");

    internal StoredMeta? ReadMeta(Guid id)
    {
        string path = MetaPath(id);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<StoredMeta>(File.ReadAllText(path), JsonDefaults.Options);
    }

    internal void SaveMeta(StoredMeta meta)
    {
        string dir = ReportDir(meta.ReportId);
        Directory.CreateDirectory(dir);
        string path = MetaPath(meta.ReportId);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, JsonSerializer.Serialize(meta, JsonDefaults.Options));
        File.Move(tmp, path, overwrite: true);
    }

    internal async Task<SavedFile[]> SaveFilesAsync(Guid id, IFormFileCollection files, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            string dir = AttachmentsDir(id);
            Directory.CreateDirectory(dir);
            var saved = new List<SavedFile>();
            foreach (var file in files)
            {
                if (file.Length <= 0) continue;
                string safeOriginal = SanitizeFileName(file.FileName);
                string ext = Path.GetExtension(safeOriginal);
                if (ext.Length > 16 || ext.Any(c => !char.IsLetterOrDigit(c) && c != '.')) ext = "";
                string stored = Guid.NewGuid().ToString("N") + ext;
                string fullPath = Path.GetFullPath(Path.Combine(dir, stored));
                if (!fullPath.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException("Некорректный путь сохранения.");

                await using (var target = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await file.CopyToAsync(target, ct);

                saved.Add(new SavedFile(file.Name, safeOriginal, stored, file.Length, file.ContentType ?? "application/octet-stream"));
            }
            return saved.ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    internal IEnumerable<StoredMeta> EnumerateAll()
    {
        if (!Directory.Exists(config.StorageDir)) yield break;
        foreach (string dir in Directory.EnumerateDirectories(config.StorageDir))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out Guid id)) continue;
            StoredMeta? meta = null;
            try { meta = ReadMeta(id); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            if (meta is not null) yield return meta;
        }
    }

    internal long GetTotalBytes()
    {
        if (!Directory.Exists(config.StorageDir)) return 0;
        long total = 0;
        foreach (string file in Directory.EnumerateFiles(config.StorageDir, "*", SearchOption.AllDirectories))
        {
            try { total += new FileInfo(file).Length; }
            catch (IOException) { }
        }
        return total;
    }

    internal long DeleteAttachments(Guid id)
    {
        string dir = AttachmentsDir(id);
        if (!Directory.Exists(dir)) return 0;
        long freed = 0;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { freed += new FileInfo(file).Length; }
            catch (IOException) { }
        }
        Directory.Delete(dir, recursive: true);
        return freed;
    }

    private static string SanitizeFileName(string? name)
    {
        string baseName = Path.GetFileName(name ?? "file").Trim();
        if (baseName.Length == 0) return "file";
        var cleaned = new string(baseName.Select(c => char.IsControl(c) || c is '/' or '\\' ? '_' : c).ToArray());
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }
}

internal sealed class GitHubIssuesRelayClient(HttpClient http, RelayConfig config)
{
    private string ApiBase => "https://api.github.com/repos/" + config.GitHubRepo;

    internal async Task<(int Number, string Url)> CreateOrFindIssueAsync(StoredMeta meta, string description, CancellationToken ct)
    {
        string marker = $"docset-feedback-id:{meta.ReportId:D}";
        var existing = await FindByMarkerAsync(marker, ct);
        if (existing is not null) return existing.Value;

        var body = new StringBuilder();
        body.AppendLine($"**Код обращения:** `{meta.DisplayId}`");
        body.AppendLine($"**Тип:** `{meta.Kind}`");
        body.AppendLine($"**Версия:** `{meta.AppVersion}`" + (string.IsNullOrWhiteSpace(meta.GitSha) ? "" : $" (`{meta.GitSha}`)"));
        body.AppendLine($"**Диагностика:** {(meta.DiagnosticsIncluded ? "приложена" : "не включалась")}");
        body.AppendLine();
        body.AppendLine(string.IsNullOrWhiteSpace(description) ? "_(Описание не заполнено)_" : description);
        if (meta.Attachments.Length > 0)
        {
            body.AppendLine();
            body.AppendLine("### Вложения (хранятся локально на сервере)");
            foreach (var f in meta.Attachments)
                body.AppendLine($"- `{f.OriginalName}` ({f.Size / 1024d:0.0} КБ) → `{meta.ReportId:N}/attachments/{f.StoredName}`");
        }
        body.AppendLine();
        body.AppendLine($"<!-- {marker} -->");

        var payload = new
        {
            title = $"[{meta.DisplayId}] {meta.Title}",
            body = body.ToString(),
            labels = new[] { "feedback", KindLabel(meta.Kind) },
        };

        using var request = Authorized(HttpMethod.Post, ApiBase + "/issues", JsonSerializer.Serialize(payload));
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return (json.RootElement.GetProperty("number").GetInt32(), json.RootElement.GetProperty("html_url").GetString()!);
    }

    internal async Task<string?> GetIssueStateAsync(int number, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, ApiBase + $"/issues/{number}");
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.TryGetProperty("state", out var state) ? state.GetString() : null;
    }

    private async Task<(int Number, string Url)?> FindByMarkerAsync(string marker, CancellationToken ct)
    {
        string q = Uri.EscapeDataString($"repo:{config.GitHubRepo} is:issue \"{marker}\"");
        using var request = Authorized(HttpMethod.Get, $"https://api.github.com/search/issues?q={q}&per_page=1");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0) return null;
        var item = items[0];
        return (item.GetProperty("number").GetInt32(), item.GetProperty("html_url").GetString()!);
    }

    private HttpRequestMessage Authorized(HttpMethod method, string url, string? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.GitHubToken);
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return req;
    }

    private static string KindLabel(string kind) => kind.ToLowerInvariant() switch
    {
        "bug" => "bug",
        "usability" => "usability",
        "enhancement" => "enhancement",
        "feature" => "feature",
        _ => "feedback",
    };
}

internal sealed record CleanupResult(int Checked, int Cleaned, long FreedBytes);

internal sealed class AttachmentCleanupService(
    RelayConfig config,
    FeedbackDiskStore disk,
    GitHubIssuesRelayClient github,
    ILogger<AttachmentCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogError(ex, "Attachment cleanup run failed"); }

            await Task.Delay(TimeSpan.FromHours(config.CleanupIntervalHours), stoppingToken);
        }
    }

    internal async Task<CleanupResult> RunOnceAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config.GitHubToken))
            return new CleanupResult(0, 0, 0);

        int checkedCount = 0;
        int cleanedCount = 0;
        long freedBytes = 0;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-config.RetentionDaysClosed);

        foreach (var meta in disk.EnumerateAll())
        {
            if (meta.AttachmentsCleanedAt is not null || meta.IssueNumber is not int num) continue;
            checkedCount++;
            string? state;
            try { state = await github.GetIssueStateAsync(num, ct); }
            catch (HttpRequestException) { continue; }

            if (state == "closed")
            {
                var closedAt = meta.ClosedAt ?? DateTimeOffset.UtcNow;
                if (meta.ClosedAt is null)
                    disk.SaveMeta(meta with { IssueState = "closed", ClosedAt = closedAt });

                if (closedAt <= cutoff)
                {
                    freedBytes += disk.DeleteAttachments(meta.ReportId);
                    disk.SaveMeta(meta with { IssueState = "closed", ClosedAt = closedAt, AttachmentsCleanedAt = DateTimeOffset.UtcNow });
                    cleanedCount++;
                }
            }
            else if (state is not null && state != meta.IssueState)
            {
                disk.SaveMeta(meta with { IssueState = state, ClosedAt = null });
            }
        }

        if (cleanedCount > 0)
            logger.LogInformation("Cleanup removed attachments for {Count} closed reports ({Bytes} bytes)", cleanedCount, freedBytes);

        return new CleanupResult(checkedCount, cleanedCount, freedBytes);
    }
}
