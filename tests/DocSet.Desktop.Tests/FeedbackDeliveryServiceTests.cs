using System.IO;
using System.Threading;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Tests;

public sealed class FeedbackDeliveryServiceTests
{
    private sealed class Drive(Func<FeedbackReport, FeedbackReport> deliver) : IFeedbackDrive
    {
        public Task<FeedbackReport> DeliverReportAsync(FeedbackReport report, FeedbackStore store,
            IProgress<FeedbackUploadProgress>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(store.Update(report.Id, deliver));
    }

    private sealed class Issues(Func<FeedbackReport, string> create) : IFeedbackIssues
    {
        internal int Calls { get; private set; }
        public Task CheckConnectionAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string> CreateOrFindIssueAsync(FeedbackReport report, CancellationToken cancellationToken)
        { Calls++; return Task.FromResult(create(report)); }
        public Task<string?> GetIssueStateAsync(string issueUrl, CancellationToken cancellationToken) => Task.FromResult<string?>("open");
    }

    [Fact]
    public async Task Github_issue_is_not_created_until_required_drive_files_are_confirmed()
    {
        using var temp = new FeedbackStoreTests.TempDirectory();
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic issue", "Synthetic body", [], false, null);
        var github = new Issues(_ => "https://github.com/eshera125/DocSet-feedback/issues/999");
        var drive = new Drive(_ => throw new IOException("Synthetic Drive outage"));
        var service = new FeedbackDeliveryService(store, new FeedbackCredentialStore(Path.Combine(temp.Root, "credentials")), drive, github);

        await Assert.ThrowsAsync<IOException>(() => service.SendAsync(report.Id, null, CancellationToken.None));

        Assert.Equal(0, github.Calls);
        var saved = Assert.Single(store.List());
        Assert.Equal(FeedbackStatus.Failed, saved.Status);
        Assert.Contains("Synthetic Drive outage", saved.Error);
        Assert.True(File.Exists(Path.Combine(store.GetPath(report.Id), "description.md")));
    }

    [Fact]
    public async Task Successful_delivery_persists_issue_url_and_sent_status_only_after_all_required_files()
    {
        using var temp = new FeedbackStoreTests.TempDirectory();
        Directory.CreateDirectory(temp.Root);
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));
        var report = store.Save(FeedbackKind.Feature, "Synthetic feature", "Synthetic request", [], false, null);
        var drive = new Drive(current => current with
        {
            DriveFolderId = "synthetic-folder",
            DriveFolderUrl = "https://drive.google.test/private-folder",
            DriveFiles =
            [
                new FeedbackRemoteFile("description.md", "file-description"),
                new FeedbackRemoteFile("report.json", "file-report"),
            ],
        });
        var issues = new Issues(current =>
        {
            Assert.Equal("https://drive.google.test/private-folder", current.DriveFolderUrl);
            Assert.Equal(2, current.DriveFiles!.Length);
            return "https://github.com/eshera125/DocSet-feedback/issues/456";
        });
        var service = new FeedbackDeliveryService(store, new FeedbackCredentialStore(Path.Combine(temp.Root, "credentials")), drive, issues);

        var result = await service.SendAsync(report.Id, null, CancellationToken.None);

        Assert.Equal(FeedbackStatus.Sent, result.Status);
        Assert.Equal("https://github.com/eshera125/DocSet-feedback/issues/456", result.IssueUrl);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task Missing_opted_in_diagnostics_keeps_issue_uncreated_and_report_failed()
    {
        using var temp = new FeedbackStoreTests.TempDirectory();
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic diagnostics", "Synthetic body", [], true,
            new FeedbackDiagnostics("1.0", "sha", "Windows", DateTimeOffset.UtcNow, "Help", "Light", 1, 1, "Compact", []));
        File.Delete(Path.Combine(store.GetPath(report.Id), "diagnostics.json"));
        var drive = new Drive(current => current with
        {
            DriveFolderId = "synthetic-folder",
            DriveFolderUrl = "https://drive.google.test/private-folder",
            DriveFiles = [new FeedbackRemoteFile("description.md", "description"), new FeedbackRemoteFile("report.json", "report")],
        });
        var issues = new Issues(_ => "https://github.com/eshera125/DocSet-feedback/issues/123");
        var service = new FeedbackDeliveryService(store, new FeedbackCredentialStore(Path.Combine(temp.Root, "credentials")), drive, issues);

        await Assert.ThrowsAsync<IOException>(() => service.SendAsync(report.Id, null, CancellationToken.None));

        Assert.Equal(0, issues.Calls);
        Assert.Equal(FeedbackStatus.Failed, Assert.Single(store.List()).Status);
    }

    [Fact]
    public async Task Cancellation_keeps_report_retryable_and_preserves_local_attachment()
    {
        using var temp = new FeedbackStoreTests.TempDirectory();
        Directory.CreateDirectory(temp.Root);
        string source = Path.Combine(temp.Root, "video.mp4");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic cancel", "Synthetic body", [source], false, null);
        var attachmentCopy = Path.Combine(store.GetPath(report.Id), "attachments", report.Attachments[0].StoredName);
        var cts = new CancellationTokenSource();
        var drive = new Drive(current => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        var issues = new Issues(_ => throw new InvalidOperationException("Must not create issue"));
        var service = new FeedbackDeliveryService(store, new FeedbackCredentialStore(Path.Combine(temp.Root, "credentials")), drive, issues);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SendAsync(report.Id, null, cts.Token));

        var saved = Assert.Single(store.List());
        Assert.Equal(FeedbackStatus.Pending, saved.Status);
        Assert.True(File.Exists(attachmentCopy));
        Assert.Equal(0, issues.Calls);
    }

    [Fact]
    public async Task Relay_delivery_sends_multipart_without_tokens_and_marks_report_sent()
    {
        using var temp = new FeedbackStoreTests.TempDirectory();
        Directory.CreateDirectory(temp.Root);
        string source = Path.Combine(temp.Root, "shot.png");
        await File.WriteAllBytesAsync(source, [1, 2, 3, 4]);
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Relay test", "Body text", [source], false, null);

        string? capturedPath = null;
        string? capturedContentType = null;
        using var http = new System.Net.Http.HttpClient(new StubHandler(req =>
        {
            capturedPath = req.RequestUri?.AbsolutePath;
            capturedContentType = req.Content?.Headers.ContentType?.MediaType;
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(
                    """{"reportId":"00000000-0000-0000-0000-000000000000","issueUrl":"https://github.com/eshera125/DocSet-feedback/issues/42","status":"sent"}""",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            };
        }));

        var relay = new RelayFeedbackClient("https://feedback.example.test", http);
        var service = new FeedbackDeliveryService(store, new FeedbackCredentialStore(Path.Combine(temp.Root, "credentials")), relay: relay);

        var sent = await service.SendAsync(report.Id, null, CancellationToken.None);

        Assert.Equal("/api/feedback", capturedPath);
        Assert.Equal("multipart/form-data", capturedContentType);
        Assert.Equal(FeedbackStatus.Sent, sent.Status);
        Assert.Equal("https://github.com/eshera125/DocSet-feedback/issues/42", sent.IssueUrl);
    }

    private sealed class StubHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> handler) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
