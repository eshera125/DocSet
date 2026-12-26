using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Tests;

public sealed class GitHubIssuesClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    [Fact]
    public async Task Connection_check_uses_separate_Issues_token_and_reports_private_access_errors_without_response_body()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        const string pat = "github_pat_synthetic_feedback_credential_123456";
        credentials.SaveIssuesToken(pat);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(pat, request.Headers.Authorization.Parameter);
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("synthetic-private-details") };
        }));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new GitHubIssuesClient(credentials, http).CheckConnectionAsync(CancellationToken.None));
        Assert.Contains("недоступен", error.Message);
        Assert.DoesNotContain("synthetic-private-details", error.Message);
    }

    [Fact]
    public async Task Retry_finds_existing_unique_issue_and_does_not_create_duplicate()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var store = new FeedbackStore(Path.Combine(dir.Root, "queue"));
        var created = store.Save(FeedbackKind.Usability, "Synthetic UX issue", "Synthetic description", [], false, null)
            with { DriveFolderUrl = "https://drive.google.test/private-folder" };
        var credentials = new FeedbackCredentialStore(Path.Combine(dir.Root, "credentials"));
        const string pat = "github_pat_synthetic_feedback_credential_123456";
        credentials.SaveIssuesToken(pat);
        string? issueBody = null;
        int creates = 0;
        string[] labels = ["bug", "ux", "enhancement", "feature", "needs-triage"];
        var handler = new Handler(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(pat, request.Headers.Authorization.Parameter);
            if (request.RequestUri!.AbsolutePath == "/repos/eshera125/DocSet-feedback")
                return Json(HttpStatusCode.OK, "{\"private\":true}");
            if (request.RequestUri!.AbsolutePath.EndsWith("/labels", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(labels.Select(name => new { name })));
            if (request.RequestUri.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, issueBody is null ? "[]" : JsonSerializer.Serialize(new[] { new { body = issueBody, html_url = "https://github.com/eshera125/DocSet-feedback/issues/123" } }));
            if (request.RequestUri.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
            {
                creates++;
                using var payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                issueBody = payload.RootElement.GetProperty("body").GetString();
                var sentLabels = payload.RootElement.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).ToArray();
                Assert.Contains("ux", sentLabels);
                Assert.Contains("needs-triage", sentLabels);
                Assert.Contains("https://drive.google.test/private-folder", issueBody);
                return Json(HttpStatusCode.Created, "{\"html_url\":\"https://github.com/eshera125/DocSet-feedback/issues/123\"}");
            }
            throw new InvalidOperationException("Unexpected mock request: " + request.RequestUri);
        });
        using var http = new HttpClient(handler);
        var client = new GitHubIssuesClient(credentials, http);

        string first = await client.CreateOrFindIssueAsync(created, CancellationToken.None);
        string retry = await client.CreateOrFindIssueAsync(created, CancellationToken.None);

        Assert.Equal(first, retry);
        Assert.Equal(1, creates);
        Assert.Contains("docset-feedback-id:" + created.Id.ToString("N"), issueBody);
        Assert.DoesNotContain(pat, issueBody);
    }

    [Fact]
    public async Task Refuses_to_send_when_repository_privacy_is_not_confirmed()
    {
        using var dir = new FeedbackStoreTests.TempDirectory();
        var credentials = new FeedbackCredentialStore(dir.Root);
        credentials.SaveIssuesToken("github_pat_synthetic_feedback_credential_123456");
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("/repos/eshera125/DocSet-feedback", request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.OK, "{\"private\":false}");
        }));
        var report = new FeedbackStore(Path.Combine(dir.Root, "queue"))
            .Save(FeedbackKind.Bug, "Synthetic", "Synthetic", [], false, null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GitHubIssuesClient(credentials, http).CreateOrFindIssueAsync(report, CancellationToken.None));

        Assert.Contains("не подтверждён как приватный", error.Message);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
