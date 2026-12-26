using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Velopack;
using Velopack.Sources;

namespace DocSet.Desktop.Updates;

internal sealed class ReleaseUpdates(string? credentialPath = null)
{
    internal const string Repository = "https://github.com/eshera125/DocSet";
    internal const string ProductionId = "DocSet.Desktop";
    internal const string TestId = "DocSet.Desktop.UpdateTest";
    internal static bool IsTestInstallation => Velopack.Locators.VelopackLocator.IsCurrentSet &&
        Velopack.Locators.VelopackLocator.Current.AppId == TestId;
    internal static string TestDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet.UpdateTest");
    internal static string TestSettingsPath => Path.Combine(TestDataRoot, "ui-settings.json");
    private static readonly byte[] Entropy = "DocSet GitHub Releases"u8.ToArray();
    private readonly string _credentialPath = credentialPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSet", "Updates", "github-token.dpapi");

    internal bool HasToken => File.Exists(_credentialPath);
    internal static string BuildVersion => typeof(ReleaseUpdates).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    internal UpdateManager? OpenManager()
    {
        var local = new UpdateManager(Repository);
        if (local.AppId == TestId)
        {
            string? feed = Environment.GetEnvironmentVariable("DOCSET_TEST_UPDATE_FEED");
            if (!Directory.Exists(feed))
                throw new IOException("Тестовый источник обновлений недоступен.");
            return new UpdateManager(new SimpleFileSource(new DirectoryInfo(feed!)));
        }
        if (local.AppId != ProductionId || !HasToken)
            return null;
        return new UpdateManager(new GithubSource(Repository, ReadToken(), prerelease: false));
    }

    internal void SaveToken(string token)
    {
        token = token.Trim();
        if (!token.StartsWith("github_pat_", StringComparison.Ordinal) ||
            token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Введите fine-grained token GitHub.");
        byte[] plain = Encoding.UTF8.GetBytes(token);
        try
        {
            byte[] encrypted = WindowsUserProtection.Protect(plain, Entropy, decrypt: false);
            Directory.CreateDirectory(Path.GetDirectoryName(_credentialPath)!);
            string temporary = _credentialPath + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, _credentialPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void RemoveToken() => File.Delete(_credentialPath);

    internal string ReadToken()
    {
        byte[] plain = WindowsUserProtection.Protect(File.ReadAllBytes(_credentialPath), Entropy, decrypt: true);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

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
