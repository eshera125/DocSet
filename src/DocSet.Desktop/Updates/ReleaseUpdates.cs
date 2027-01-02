using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace DocSet.Desktop.Updates;

internal sealed class ReleaseUpdates
{
    internal const string Repository = "https://github.com/eshera125/DocSet";
    internal const string ProductionFeed = "https://github.com/eshera125/DocSet/releases/latest/download";
    internal const string ProductionId = "DocSet.Desktop";
    internal const string TestId = "DocSet.Desktop.UpdateTest";
    internal static bool IsTestInstallation => VelopackLocator.IsCurrentSet &&
        VelopackLocator.Current.AppId == TestId;
    internal static string TestDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet.UpdateTest");
    internal static string TestSettingsPath => Path.Combine(TestDataRoot, "ui-settings.json");
    internal static string BuildVersion => typeof(ReleaseUpdates).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    internal UpdateManager? OpenManager(IVelopackLocator? locator = null)
    {
        var local = new UpdateManager(Repository, locator: locator);
        if (local.AppId == TestId)
        {
            string? feed = Environment.GetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED");
            if (!Directory.Exists(feed))
                throw new IOException("Тестовый источник обновлений недоступен.");
            return new UpdateManager(new SimpleFileSource(new DirectoryInfo(feed!)), locator: locator);
        }
        if (local.AppId != ProductionId)
            return null;
        return new UpdateManager(ProductionSource(), locator: locator);
    }

    internal static SimpleWebSource ProductionSource() => new(ProductionFeed);

    internal static void ApplyAfterExit(UpdateManager manager, VelopackAsset asset)
    {
        string marker = HandoffMarker();
        File.WriteAllText(marker, asset.Version.ToString());
        try
        {
            manager.WaitExitThenApplyUpdates(asset, restartArgs: Environment.GetCommandLineArgs()[1..]);
        }
        catch
        {
            File.Delete(marker);
            throw;
        }
    }

    internal static bool IsApplyingUpdate(bool restarted)
    {
        // Velopack can replace files after the old process has exited. Keep manual
        // launches from starting a session before the updater finishes or exits.
        string marker = HandoffMarker();
        if (!File.Exists(marker)) return false;
        if (!restarted && Velopack.Locators.VelopackLocator.Current.UpdateExePath is { } updater)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(updater));
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (string.Equals(process.MainModule?.FileName, updater, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception error) when (error.NativeErrorCode == 5) { return true; }
                    catch (Win32Exception) { }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        File.Delete(marker);
        return false;
    }

    private static string HandoffMarker() => Path.Combine(Velopack.Locators.VelopackLocator.Current.RootAppDir!,
        ".docset-update-handoff");

    internal static bool IsInstallationPath(string path)
    {
        if (!Velopack.Locators.VelopackLocator.IsCurrentSet) return false;
        var locator = Velopack.Locators.VelopackLocator.Current;
        if (locator.AppId is not (ProductionId or TestId) || locator.RootAppDir is not { } root) return false;
        string relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}
