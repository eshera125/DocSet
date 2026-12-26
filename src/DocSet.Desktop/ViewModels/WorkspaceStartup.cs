using System.IO;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop.ViewModels;

internal static class WorkspaceStartup
{
    internal static string? Resolve(string? launchRoot, string? savedRoot, string legacyRoot,
        Func<string, bool>? hasExistingWorkspace = null)
    {
        if ((launchRoot ?? savedRoot) is { } root) return root;
        try { return (hasExistingWorkspace ?? FileSystemObjectWorkspace.HasExistingWorkspace)(legacyRoot) ? legacyRoot : null; }
        catch (Exception error) when (IsSelectionError(error)) { return null; }
    }

    internal static void VerifySelection(string path, Func<string, bool> isInstallationPath)
    {
        if (isInstallationPath(path))
            throw new InvalidOperationException("Рабочую папку нужно хранить за пределами каталога программы.");

        var workspace = new FileSystemObjectWorkspace(path);
        workspace.CheckCompatibility();
        Directory.CreateDirectory(workspace.Root);
        string probe = Path.Combine(workspace.Root, $".docset-write-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
        stream.WriteByte(0);
        stream.Flush();
    }

    internal static bool LooksSynchronized(string path, IEnumerable<string?> knownRoots)
    {
        foreach (string? root in knownRoots)
        {
            if (root is null || !Path.IsPathFullyQualified(root)) continue;
            string relative = Path.GetRelativePath(root, path);
            if (relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative)) return true;
        }

        return path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part =>
            part.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ||
            part.StartsWith("Dropbox", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Google Drive", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("GoogleDrive", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("My Drive", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Мой диск", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("iCloudDrive", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("iCloud Drive", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Яндекс.Диск", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("YandexDisk", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Box", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Nextcloud", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsSelectionError(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or NotSupportedException or System.Data.Common.DbException;
}
