using System.Security.Cryptography;
using System.Text;

namespace DocSet.Infrastructure.Library;

/// <summary>Согласует запись данных и файлов с повторной проверкой и очисткой объекта.</summary>
internal sealed class StorageMutation : IDisposable
{
    private readonly Mutex _mutex;
    private IDisposable? _directory;

    public static StorageMutation Enter(string root, bool create = false)
    {
        var directory = StorageHandles.HoldDirectory(root, create);
        try
        {
            string identity = OperatingSystem.IsWindows() ? StorageHandles.DirectoryIdentity(root) : Path.GetFullPath(root);
            string prefix = OperatingSystem.IsWindows() ? @"Global\DocSet-Storage-" : "DocSet-Storage-";
            var mutex = new Mutex(false, prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
            try
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(30)))
                        throw new IOException("Хранилище занято другой операцией.");
                }
                catch (AbandonedMutexException) { }
                return new StorageMutation(mutex, directory);
            }
            catch { mutex.Dispose(); throw; }
        }
        catch { directory.Dispose(); throw; }
    }

    private StorageMutation(Mutex mutex, IDisposable directory)
    {
        _mutex = mutex;
        _directory = directory;
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
        ReleaseDirectory();
    }

    // Переименование требует закрыть дескриптор самого каталога, сохранив блокировку записи до Directory.Move.
    internal void ReleaseDirectory()
    {
        _directory?.Dispose();
        _directory = null;
    }
}
