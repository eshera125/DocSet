using System.IO;
using System.Text.Json;
using DocSet.Desktop.Feedback;

namespace DocSet.Desktop.Tests;

public sealed class FeedbackStoreTests
{
    internal sealed class TempDirectory : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "DocSet-feedback-test-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
    }

    [Fact]
    public void Saves_copy_and_structured_metadata_across_reopen_without_including_disabled_diagnostics()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.Root);
        string source = Path.Combine(dir.Root, "screen.png");
        File.WriteAllBytes(source, [1, 2, 3, 4]);
        string queue = Path.Combine(dir.Root, "queue");
        var report = new FeedbackStore(queue).Save(FeedbackKind.Bug, "Synthetic title", "Synthetic description",
            [source], false, new { Secret = "must not appear" });
        File.Delete(source);

        var reopened = new FeedbackStore(queue);
        var saved = Assert.Single(reopened.List());
        Assert.Equal(report.Id, saved.Id);
        Assert.Equal(FeedbackStatus.Pending, saved.Status);
        Assert.Equal(FeedbackKind.Bug, saved.Kind);
        Assert.False(saved.DiagnosticsIncluded);
        Assert.True(File.Exists(Path.Combine(reopened.GetPath(saved.Id), "attachments", saved.Attachments[0].StoredName)));
        Assert.False(File.Exists(Path.Combine(reopened.GetPath(saved.Id), "diagnostics.json")));
        Assert.DoesNotContain("must not appear", File.ReadAllText(Path.Combine(reopened.GetPath(saved.Id), "report.json")));
    }

    [Fact]
    public void Writes_diagnostic_snapshot_only_when_explicitly_included()
    {
        using var dir = new TempDirectory();
        var report = new FeedbackStore(dir.Root).Save(FeedbackKind.Usability, "Synthetic title", "Synthetic description",
            [], true, new { AppVersion = "0.1.2", GitSha = "synthetic-sha" });
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.Root, report.Id.ToString("N"), "diagnostics.json")));
        Assert.Equal("synthetic-sha", json.RootElement.GetProperty("GitSha").GetString());
        Assert.Matches("^FB-[0-9]{8}-[A-F0-9]{8}$", report.DisplayId);
    }

    [Fact]
    public void Rejects_overlong_description_before_creating_report()
    {
        using var dir = new TempDirectory();
        Assert.Throws<ArgumentException>(() => { _ = new FeedbackStore(dir.Root).Save(FeedbackKind.Feature,
            "title", new string('x', 20001), [], false, null); });
        Assert.False(Directory.Exists(dir.Root));
    }

    [Fact]
    public void Rejects_empty_attachments_with_actionable_message()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Root);
        string empty = Path.Combine(temp.Root, "empty.png");
        File.WriteAllBytes(empty, []);
        var store = new FeedbackStore(Path.Combine(temp.Root, "queue"));

        var error = Assert.Throws<InvalidOperationException>(() =>
            store.Save(FeedbackKind.Bug, "Synthetic", "Description", [empty], false, null));

        Assert.Contains("пуст", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(store.List());
    }

    [Fact]
    public void Feedback_credentials_round_trip_in_separate_DPAPI_files()
    {
        using var dir = new TempDirectory();
        var store = new FeedbackCredentialStore(dir.Root);
        const string drive = "synthetic-drive-refresh-token";
        const string github = "github_pat_synthetic_feedback_token_123456";
        store.SaveDriveRefreshToken(drive);
        store.SaveIssuesToken(github);
        Assert.Equal(drive, store.ReadDriveRefreshToken());
        Assert.Equal(github, store.ReadIssuesToken());
        string[] protectedFiles = Directory.GetFiles(dir.Root, "*.dpapi");
        Assert.Equal(2, protectedFiles.Length);
        foreach (string file in protectedFiles) Assert.DoesNotContain(github, File.ReadAllText(file));
        Assert.DoesNotContain(drive, File.ReadAllText(protectedFiles.Single(p => p.Contains("drive", StringComparison.Ordinal))));
        File.Copy(protectedFiles.Single(p => p.Contains("drive", StringComparison.Ordinal)),
            protectedFiles.Single(p => p.Contains("issues", StringComparison.Ordinal)), overwrite: true);
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => store.ReadIssuesToken());
    }

    [Fact]
    public void Google_client_secret_uses_its_own_DPAPI_file_and_can_be_removed_independently()
    {
        using var dir = new TempDirectory();
        var store = new FeedbackCredentialStore(dir.Root);
        const string secret = "synthetic-google-client-secret-value";
        const string drive = "synthetic-drive-refresh-token";
        const string github = "github_pat_synthetic_feedback_token_123456";
        store.SaveGoogleClientSecret(secret);
        store.SaveDriveRefreshToken(drive);
        store.SaveIssuesToken(github);

        Assert.True(store.HasGoogleClientSecret);
        Assert.Equal(secret, store.ReadGoogleClientSecret());
        Assert.Equal(drive, store.ReadDriveRefreshToken());
        Assert.Equal(github, store.ReadIssuesToken());
        string[] files = Directory.GetFiles(dir.Root, "*.dpapi");
        Assert.Equal(3, files.Length);
        string secretFile = files.Single(path => Path.GetFileName(path).StartsWith("google-client-secret", StringComparison.Ordinal));
        Assert.DoesNotContain(secret, File.ReadAllText(secretFile));
        Assert.DoesNotContain(secret, File.ReadAllText(files.Single(path => Path.GetFileName(path).StartsWith("drive-refresh", StringComparison.Ordinal))));
        Assert.DoesNotContain(secret, File.ReadAllText(files.Single(path => Path.GetFileName(path).StartsWith("github-issues", StringComparison.Ordinal))));
        store.RemoveGoogleClientSecret();
        Assert.False(store.HasGoogleClientSecret);
        Assert.Equal(drive, store.ReadDriveRefreshToken());
        Assert.Equal(github, store.ReadIssuesToken());
    }

    [Fact]
    public void Resumable_upload_session_url_is_saved_encrypted_outside_report_metadata()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.Root);
        var store = new FeedbackStore(Path.Combine(dir.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic upload", "Synthetic body", [], false, null);
        string key = report.Id.ToString("N") + ":attachment-key";
        const string session = "https://upload.google.test/session/synthetic-capability";
        store.SaveUploadSession(report.Id, key, session);
        string[] protectedFiles = Directory.GetFiles(Path.Combine(store.GetPath(report.Id), "upload-state"), "*.dpapi");

        Assert.Equal(session, store.ReadUploadSession(report.Id, key));
        Assert.Single(protectedFiles);
        Assert.DoesNotContain(session, File.ReadAllText(protectedFiles[0]));
    }

    [Fact]
    public void Abandoned_sending_state_recovers_to_pending_but_active_cross_process_lease_does_not()
    {
        using var dir = new TempDirectory();
        var store = new FeedbackStore(Path.Combine(dir.Root, "queue"));
        var report = store.Save(FeedbackKind.Bug, "Synthetic recovery", "Synthetic body", [], false, null);
        store.Update(report.Id, current => current with { Status = FeedbackStatus.Sending });
        Assert.Equal(FeedbackStatus.Pending, Assert.Single(store.List()).Status);

        using (store.AcquireSendingLease(report.Id))
        {
            store.Update(report.Id, current => current with { Status = FeedbackStatus.Sending });
            Assert.Equal(FeedbackStatus.Sending, Assert.Single(store.List()).Status);
        }
        Assert.Equal(FeedbackStatus.Pending, Assert.Single(store.List()).Status);
    }
}
