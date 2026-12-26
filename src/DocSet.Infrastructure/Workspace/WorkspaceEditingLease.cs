using System.Security.Cryptography;
using System.Text;
using DocSet.Application.Objects;
using DocSet.Infrastructure.Library;

namespace DocSet.Infrastructure.Workspace;

internal static class WorkspaceEditingLease
{
    public static IDisposable Acquire(string root, bool forBackup)
    {
        using var directory = StorageHandles.HoldDirectory(root, create: !forBackup);
        string identity = OperatingSystem.IsWindows() ? StorageHandles.DirectoryIdentity(root) : Path.GetFullPath(root);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        string folder = Path.Combine(Path.GetTempPath(), "DocSet-workspace-leases");
        using var lockDirectory = StorageHandles.HoldDirectory(folder, create: true);
        string path = StoragePath.Require(folder, key + ".lock");
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                forBackup ? FileShare.None : FileShare.ReadWrite);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException(forBackup
                ? "Рабочая область уже открыта для редактирования или резервирования."
                : "Рабочая область занята резервированием. Повторите открытие после его завершения.", error);
        }
    }
}
