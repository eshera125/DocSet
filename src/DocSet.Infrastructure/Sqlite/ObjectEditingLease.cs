using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DocSet.Infrastructure.Sqlite;

/// <summary>A process-owned lease on the database file itself, outside the SQLite locking range.</summary>
internal static class ObjectEditingLease
{
    private const long Offset = long.MaxValue - 1;

    internal static FileStream Acquire(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        try
        {
            if (OperatingSystem.IsWindows())
                stream.Lock(Offset, 1);
            else if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
            {
                // Linux open-file-description lock. Closing an unrelated SQLite handle
                // to the same inode does not release this lease.
                const int setOfdLock = 37;
                var range = new FileRange { Type = 1, Start = Offset, Length = 1 };
                if (Fcntl(stream.SafeFileHandle, setOfdLock, ref range) != 0)
                    throw new IOException($"fcntl: {Marshal.GetLastWin32Error()}");
            }
            else
                throw new PlatformNotSupportedException("Защита рабочей базы доступна на Windows и 64-разрядном Linux.");
            return stream;
        }
        catch (IOException error)
        {
            stream.Dispose();
            throw new InvalidOperationException("Рабочая база уже открыта для редактирования или не удалось занять её блокировку. " + path, error);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileRange
    {
        public short Type;
        public short Origin;
        public long Start;
        public long Length;
        public int ProcessId;
    }

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(SafeFileHandle handle, int command, ref FileRange range);
}
