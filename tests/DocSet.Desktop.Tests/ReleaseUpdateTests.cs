using System.IO;
using System.Text;
using DocSet.Desktop.Updates;
using DocSet.Desktop.ViewModels;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class ReleaseUpdateTests
{
    [Fact]
    public void Private_token_round_trips_through_current_user_dpapi_and_can_be_removed()
    {
        using var directory = new TestDirectory();
        string path = Path.Combine(directory.Root, "updates", "token.dpapi");
        const string testToken = "github_pat_synthetic_fixture";
        var store = new ReleaseUpdates(path);

        Assert.False(store.HasToken);
        Assert.Throws<ArgumentException>(() => store.SaveToken("ghp_wrong_type"));
        store.SaveToken(testToken);
        Assert.True(store.HasToken);
        Assert.DoesNotContain(testToken, Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        Assert.Equal(testToken, new ReleaseUpdates(path).ReadToken());
        store.RemoveToken();
        Assert.False(store.HasToken);
    }

    [Fact]
    public void Update_is_blocked_by_pending_input_and_active_operation()
        => DesktopHarness.Sta(() =>
        {
            using var harness = new DesktopHarness();
            var shell = harness.Shell;
            shell.CreateObject("Объект R0", "");
            shell.Acts.CaptureActiveInput = () => new("acts", Guid.NewGuid(), "WorkName", "Ввод", IsActive: true);
            Assert.Contains("Сохраните", shell.UpdateBlockReason());
            shell.Acts.CaptureActiveInput = null;
            var task = shell.StartBackgroundTask("Выпуск", "Формируется документ", "");
            Assert.Contains("Дождитесь", shell.UpdateBlockReason());
            shell.FinishBackgroundTask(task, BackgroundTaskState.Completed, "Готово");
            Assert.Null(shell.UpdateBlockReason());
        });

    [Fact]
    public void SettingsCenter_shows_pdf_runtime_source_diagnostics_without_requiring_env_vars() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        string aiDir = Path.Combine(harness.Root, "ai-r0-diag");
        var store = new DocSet.Desktop.Recognition.CloudProfileStore(aiDir);
        var actions = new DocSet.Desktop.Views.SettingsCenterActions(() => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { });
        var window = DocSet.Desktop.Views.SettingsCenterWindow.BuildWindow(null, harness.Shell, actions, DocSet.Desktop.Views.SettingsSection.Documents, store);
        try
        {
            var texts = FindTextBlocks(window).Select(t => t.Text).ToArray();
            Assert.Contains(texts, t => t.Contains("LibreOffice:", StringComparison.Ordinal) && t.Contains("Python (pypdf/Pillow):", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains("переменные DOCSET_LIBREOFFICE, DOCSET_PDF_PYTHON", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }
    });

    private static IEnumerable<System.Windows.Controls.TextBlock> FindTextBlocks(System.Windows.DependencyObject root)
    {
        foreach (object? child in System.Windows.LogicalTreeHelper.GetChildren(root))
        {
            if (child is not System.Windows.DependencyObject dep) continue;
            if (dep is System.Windows.Controls.TextBlock tb) yield return tb;
            foreach (var nested in FindTextBlocks(dep)) yield return nested;
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("docset-release-test-");
        public string Root => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
