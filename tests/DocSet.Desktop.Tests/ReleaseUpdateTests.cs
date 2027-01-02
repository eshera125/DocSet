using System.IO;
using System.Reflection;
using DocSet.Desktop.Updates;
using DocSet.Desktop.ViewModels;
using Velopack.Locators;
using Velopack.Sources;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class ReleaseUpdateTests
{
    [Fact]
    public void Production_updates_open_direct_public_feed_without_credentials()
    {
        var locator = new TestVelopackLocator(ReleaseUpdates.ProductionId, "0.1.3", Path.GetTempPath());
        var manager = new ReleaseUpdates().OpenManager(locator);

        Assert.NotNull(manager);
        Assert.Equal(ReleaseUpdates.ProductionId, manager!.AppId);
        Assert.True(manager.IsInstalled);
        var source = Assert.IsType<SimpleWebSource>(GetSource(manager));
        Assert.Equal(new Uri("https://github.com/eshera125/DocSet/releases/latest/download"), source.BaseUri);
        Assert.Empty(source.BaseUri.UserInfo);
        Assert.Empty(source.BaseUri.Query);
    }

    [Fact]
    public void Test_installation_uses_local_file_feed()
    {
        string? previous = Environment.GetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED");
        try
        {
            string feed = Path.GetTempPath();
            Environment.SetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED", feed);
            var locator = new TestVelopackLocator(ReleaseUpdates.TestId, "0.1.3", feed);
            var manager = new ReleaseUpdates().OpenManager(locator);

            Assert.NotNull(manager);
            var source = Assert.IsType<SimpleFileSource>(GetSource(manager!));
            Assert.Equal(new DirectoryInfo(feed).FullName, source.BaseDirectory.FullName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED", previous);
        }
    }

    [Fact]
    public void Non_production_app_has_no_update_manager()
    {
        var locator = new TestVelopackLocator("Other.App", "0.1.3", Path.GetTempPath());
        Assert.Null(new ReleaseUpdates().OpenManager(locator));
    }

    private static object? GetSource(Velopack.UpdateManager manager) =>
        typeof(Velopack.UpdateManager).GetProperty("Source", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(manager);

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
}
