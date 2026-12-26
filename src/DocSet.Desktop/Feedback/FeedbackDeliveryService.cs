using System.IO;

namespace DocSet.Desktop.Feedback;

internal sealed class FeedbackDeliveryService(
    FeedbackStore store,
    FeedbackCredentialStore credentials,
    IFeedbackDrive? drive = null,
    IFeedbackIssues? github = null,
    RelayFeedbackClient? relay = null)
{
    private readonly IFeedbackDrive? _drive = drive;
    private readonly IFeedbackIssues? _github = github;
    private readonly RelayFeedbackClient? _relay = relay ?? (drive is null && github is null
        ? new RelayFeedbackClient(RelayFeedbackClient.ResolveBaseUrl(credentials: credentials))
        : null);

    internal async Task<FeedbackReport> SendAsync(Guid id, IProgress<FeedbackUploadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var sendingLease = store.AcquireSendingLease(id);
        store.Update(id, report => report with { Status = FeedbackStatus.Sending, Error = null });
        try
        {
            var report = store.List().SingleOrDefault(item => item.Id == id)
                ?? throw new FileNotFoundException("Обращение не найдено в локальной очереди.");

            if (_relay is not null)
            {
                string relayIssueUrl = await _relay.DeliverAsync(report, store, progress, cancellationToken).ConfigureAwait(false);
                return store.Update(id, current => current with { Status = FeedbackStatus.Sent, IssueUrl = relayIssueUrl, Error = null });
            }

            report = await _drive!.DeliverReportAsync(report, store, progress, cancellationToken).ConfigureAwait(false);
            var expected = new HashSet<string>(StringComparer.Ordinal)
            {
                "description.md", "report.json",
            };
            if (report.DiagnosticsIncluded)
            {
                if (!File.Exists(Path.Combine(store.GetPath(id), "diagnostics.json")))
                    throw new IOException("Диагностика была включена пользователем, но её локальная копия отсутствует. Обращение осталось в очереди.");
                expected.Add("diagnostics.json");
            }
            foreach (var attachment in report.Attachments) expected.Add(attachment.StoredName);
            var delivered = (report.DriveFiles ?? []).Select(file => file.StoredName).ToHashSet(StringComparer.Ordinal);
            if (!expected.IsSubsetOf(delivered) || string.IsNullOrWhiteSpace(report.DriveFolderUrl))
                throw new IOException("Не все обязательные файлы подтверждены Google Drive. Обращение осталось в локальной очереди.");
            string issueUrl = await _github!.CreateOrFindIssueAsync(report, cancellationToken).ConfigureAwait(false);
            return store.Update(id, current => current with { Status = FeedbackStatus.Sent, IssueUrl = issueUrl, Error = null });
        }
        catch (Exception error)
        {
            try
            {
                store.Update(id, report => report with
                {
                    Status = cancellationToken.IsCancellationRequested ? FeedbackStatus.Pending : FeedbackStatus.Failed,
                    Error = error is OperationCanceledException ? "Отправка отменена. Локальная копия сохранена; продолжите повтором." : error.Message,
                });
            }
            catch (Exception persistenceError) when (persistenceError is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            throw;
        }
    }
}
