using System.IO;
using System.Text.Json;

namespace DocSet.Desktop.Feedback;

internal enum FeedbackKind { Bug, Usability, Enhancement, Feature }
internal enum FeedbackStatus { Draft, Pending, Sending, Sent, Failed }

internal sealed record FeedbackAttachment(string Name, string StoredName, long Size, string ContentType);
internal sealed record FeedbackReport(
    Guid Id, string DisplayId, FeedbackKind Kind, string Title, string Description,
    DateTimeOffset CreatedAt, string AppVersion, string? GitSha,
    FeedbackStatus Status, bool DiagnosticsIncluded, FeedbackAttachment[] Attachments,
    string? IssueUrl = null, string? Error = null,
    string? DriveFolderId = null, string? DriveFolderUrl = null,
    FeedbackRemoteFile[]? DriveFiles = null, string? IssueState = null);
internal sealed record FeedbackRemoteFile(string StoredName, string DriveFileId, string? WebUrl = null);
internal sealed record FeedbackUploadProgress(string FileName, long Uploaded, long Total);
internal sealed record FeedbackSubmission(Guid ReportId, bool SendNow);

internal interface IFeedbackDrive
{
    Task<FeedbackReport> DeliverReportAsync(FeedbackReport report, FeedbackStore store,
        IProgress<FeedbackUploadProgress>? progress, CancellationToken cancellationToken);
}

internal interface IFeedbackIssues
{
    Task CheckConnectionAsync(CancellationToken cancellationToken);
    Task<string> CreateOrFindIssueAsync(FeedbackReport report, CancellationToken cancellationToken);
    Task<string?> GetIssueStateAsync(string issueUrl, CancellationToken cancellationToken);
}

internal sealed class FeedbackStore(string? root = null)
{
    internal const long MaxAttachmentBytes = 500L * 1024 * 1024;
    private readonly string _root = root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet", "Feedback");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal string Root => _root;
    internal string GetPath(Guid id) => Path.Combine(_root, id.ToString("N"));
    internal IDisposable AcquireSendingLease(Guid id)
    {
        string reportPath = GetPath(id);
        if (!Directory.Exists(reportPath)) throw new FileNotFoundException("Обращение не найдено в локальной очереди.");
        return new FileStream(Path.Combine(reportPath, "sending.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal FeedbackReport Update(Guid id, Func<FeedbackReport, FeedbackReport> update)
    {
        string reportPath = Path.Combine(GetPath(id), "report.json");
        var current = JsonSerializer.Deserialize<FeedbackReport>(File.ReadAllText(reportPath))
            ?? throw new InvalidDataException("Обращение повреждено.");
        var next = update(current);
        string temp = reportPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try { WriteJson(temp, next); File.Move(temp, reportPath, overwrite: true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return next;
    }

    internal string? ReadUploadSession(Guid id, string key)
    {
        string path = UploadSessionPath(id, key);
        if (!File.Exists(path)) return null;
        byte[] clear = WindowsUserProtection.Protect(File.ReadAllBytes(path), UploadEntropy(id, key), decrypt: true);
        try { return System.Text.Encoding.UTF8.GetString(clear); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); }
    }

    internal void SaveUploadSession(Guid id, string key, string uri)
    {
        byte[] plain = System.Text.Encoding.UTF8.GetBytes(uri);
        try
        {
            byte[] encrypted = WindowsUserProtection.Protect(plain, UploadEntropy(id, key), decrypt: false);
            string path = UploadSessionPath(id, key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try { File.WriteAllBytes(temp, encrypted); File.Move(temp, path, overwrite: true); }
            finally { if (File.Exists(temp)) File.Delete(temp); System.Security.Cryptography.CryptographicOperations.ZeroMemory(encrypted); }
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain); }
    }

    internal void RemoveUploadSession(Guid id, string key)
    { string path = UploadSessionPath(id, key); if (File.Exists(path)) File.Delete(path); }

    private string UploadSessionPath(Guid id, string key) => Path.Combine(GetPath(id), "upload-state", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".dpapi");
    private static byte[] UploadEntropy(Guid id, string key) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("DocSet feedback upload session:" + id.ToString("N") + ":" + key));

    internal FeedbackReport Save(FeedbackKind kind, string title, string description,
        IReadOnlyList<string> attachments, bool includeDiagnostics, object? diagnostics)
    {
        title = title.Trim();
        if (title.Length is < 1 or > 160) throw new ArgumentException("Название должно содержать от 1 до 160 символов.");
        if (description.Length > 20000) throw new ArgumentException("Описание не должно превышать 20 000 символов.");
        long total = 0;
        foreach (string source in attachments)
        {
            var info = new FileInfo(source);
            if (!info.Exists) throw new FileNotFoundException("Вложение не найдено.", source);
            if (info.Length == 0) throw new InvalidOperationException($"Файл «{info.Name}» пуст. Выберите файл с данными или удалите его из вложений.");
            total = checked(total + info.Length);
            if (total > MaxAttachmentBytes) throw new IOException("Общий размер вложений превышает 500 МБ.");
        }
        var id = Guid.NewGuid();
        string folder = GetPath(id);
        string staging = folder + ".tmp-" + Guid.NewGuid().ToString("N");
        string files = Path.Combine(staging, "attachments");
        Directory.CreateDirectory(files);
        var items = new List<FeedbackAttachment>();
        long copiedBytes = 0;
        try
        {
            foreach (string source in attachments)
            {
                var info = new FileInfo(source);
                string stored = Guid.NewGuid().ToString("N") + Path.GetExtension(info.Name);
                long copied = CopyWithinLimit(source, Path.Combine(files, stored), ref copiedBytes);
                items.Add(new FeedbackAttachment(Path.GetFileName(info.Name), stored, copied, GetContentType(info.Extension)));
            }
            string display = $"FB-{DateTimeOffset.UtcNow:yyyyMMdd}-{id.ToString("N")[..8].ToUpperInvariant()}";
            string version = typeof(FeedbackStore).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";
            var report = new FeedbackReport(id, display, kind, title, description, DateTimeOffset.UtcNow,
                version, ReadGitSha(), FeedbackStatus.Pending, includeDiagnostics, items.ToArray());
            WriteJson(Path.Combine(staging, "report.json"), report);
            File.WriteAllText(Path.Combine(staging, "description.md"), $"# {title}\n\n{description}");
            if (includeDiagnostics && diagnostics is not null) WriteJson(Path.Combine(staging, "diagnostics.json"), diagnostics);
            Directory.Move(staging, folder);
            return report;
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    internal IReadOnlyList<FeedbackReport> List()
    {
        if (!Directory.Exists(_root)) return [];
        var reports = new List<FeedbackReport>();
        foreach (string directory in Directory.EnumerateDirectories(_root, "*", SearchOption.TopDirectoryOnly))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
            string path = Path.Combine(directory, "report.json");
            if (!File.Exists(path)) continue;
            try
            {
                var report = JsonSerializer.Deserialize<FeedbackReport>(File.ReadAllText(path));
                if (report is null) continue;
                if (report.Status == FeedbackStatus.Sending && !IsSendingActive(report.Id))
                {
                    report = report with { Status = FeedbackStatus.Pending, Error = "Отправка была прервана. Можно безопасно повторить." };
                    try { Update(report.Id, _ => report); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                reports.Add(report);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return reports.OrderByDescending(r => r.CreatedAt).ToArray();
    }

    private bool IsSendingActive(Guid id)
    {
        string leasePath = Path.Combine(GetPath(id), "sending.lock");
        try { using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static void WriteJson<T>(string path, T value) => File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
    private static long CopyWithinLimit(string source, string destination, ref long total)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total = checked(total + read);
            if (total > MaxAttachmentBytes) throw new IOException("Общий размер вложений превысил 500 МБ во время копирования.");
            output.Write(buffer, 0, read);
            copied += read;
        }
        return copied;
    }
    private static string? ReadGitSha()
    {
        string? info = typeof(FeedbackStore).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        return info?.Split('+', 2) is [_, var sha] && sha.Length >= 7 ? sha : null;
    }
    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".mp4" => "video/mp4", ".webm" => "video/webm", ".mov" => "video/quicktime", _ => "application/octet-stream" };
}

internal sealed record FeedbackDiagnostics(string AppVersion, string? GitSha, string WindowsVersion,
    DateTimeOffset CapturedAt, string ActiveSection, string Theme, double Scale, double Density,
    string Operation, string[] RecentErrors)
{
    internal static FeedbackDiagnostics Capture(string activeSection, double scale, double density, string operation) => new(
        typeof(FeedbackStore).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown",
        typeof(FeedbackStore).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion?.Split('+', 2).LastOrDefault(),
        $"Windows {Environment.OSVersion.Version}", DateTimeOffset.Now, activeSection,
        ViewModels.UiSettings.Current.Theme.ToString(), scale, density, operation, []);
}
