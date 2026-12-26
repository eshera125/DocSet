using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DocSet.Documents.Pdf;

internal sealed class MaterialUnsafePathException(string message) : InvalidOperationException(message);

internal sealed class MaterialSourceChangedException(string message) : IOException(message);

internal sealed record MaterialSourceMetadata(
    long Length,
    DateTime LastWriteUtc,
    string? FileIdentity);

internal sealed class OpenedMaterialSource(
    FileStream stream,
    MaterialSourceMetadata metadata) : IDisposable
{
    public FileStream Stream { get; } = stream;
    public MaterialSourceMetadata Metadata { get; } = metadata;

    public void Dispose() => Stream.Dispose();
}

/// <summary>
/// Безопасное открытие внешнего файла для подготовки PDF по правилам <c>StorageHandles.OpenImportSource</c>:
/// запрет симлинков, junction, жёстких ссылок и каталогов; поддержка Windows Cloud Files placeholders.
/// </summary>
internal static class MaterialSourceOpener
{
    internal static OpenedMaterialSource Open(string fullPath, Action? beforeLinuxFileOpen = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Contains('\0'))
            throw new MaterialUnsafePathException("Небезопасный путь исходного файла.");

        if (OperatingSystem.IsLinux())
            return OpenLinux(fullPath, beforeLinuxFileOpen);

        if (!OperatingSystem.IsWindows())
            return OpenUnix(fullPath);

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299))
            return OpenWindowsLegacy(fullPath);

        const sbyte exposePlaceholders = 2;
        sbyte previous = RtlSetThreadPlaceholderCompatibilityMode(exposePlaceholders);
        try
        {
            return OpenWindowsCloudAware(fullPath);
        }
        finally
        {
            if (previous >= 0)
                RtlSetThreadPlaceholderCompatibilityMode(previous);
        }
    }

    internal static bool HasAnyLink(string path)
    {
        string normalized;
        try { normalized = Path.GetFullPath(path); }
        catch (Exception) { return true; }

        for (string? current = normalized; current is not null; current = Path.GetDirectoryName(current))
        {
            if (IsSingleEntryLink(current))
                return true;
        }
        return false;
    }

    internal static bool IsSingleEntryLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null)
                return true;
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static OpenedMaterialSource OpenLinux(string fullPath, Action? beforeFileOpen)
    {
        const int atFdcwd = -100, closeOnExec = 0x80000, pathOnly = 0x200000;
        const int nonBlocking = 0x800, noControllingTerminal = 0x100;
        // На ARM флаги O_DIRECTORY и O_NOFOLLOW отличаются от x86.
        var (directory, noFollow) = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm or Architecture.Arm64 => (0x4000, 0x8000),
            Architecture.X86 or Architecture.X64 => (0x10000, 0x20000),
            _ => throw new IOException("Неизвестные флаги открытия файлов для этой архитектуры Linux.")
        };
        string[] components = fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (!Path.IsPathFullyQualified(fullPath) || components.Length == 0 || components.Any(c => c is "." or ".."))
            throw new MaterialUnsafePathException("Небезопасный путь исходного файла.");

        // Каждый следующий компонент разрешается относительно уже открытого каталога.
        int parentFlags = pathOnly | directory | noFollow | closeOnExec;
        using var cwd = new SafeFileHandle(atFdcwd, ownsHandle: false);
        var parent = OpenLinuxEntry(cwd, "/", parentFlags);
        SafeFileHandle handle;
        try
        {
            for (int i = 0; i < components.Length - 1; i++)
            {
                var next = OpenLinuxEntry(parent, components[i], parentFlags);
                parent.Dispose();
                parent = next;
            }
            beforeFileOpen?.Invoke();
            // O_NONBLOCK исключает зависание на FIFO до проверки типа файла.
            handle = OpenLinuxEntry(parent, components[^1], noFollow | closeOnExec | nonBlocking | noControllingTerminal);
        }
        finally
        {
            parent.Dispose();
        }

        try
        {
            // statx с AT_EMPTY_PATH проверяет сам дескриптор, как fstat, с единым ABI на x64 и ARM64.
            const int atEmptyPath = 0x1000;
            const uint required = 0x001 | 0x004 | 0x040 | 0x100 | 0x200; // TYPE, NLINK, MTIME, INO, SIZE
            if (Statx(handle, "", atEmptyPath, required, out var info) != 0)
                throw new IOException("Не удалось проверить открытый исходный файл.", new Win32Exception(Marshal.GetLastPInvokeError()));
            if ((info.Mask & required) != required || (info.Mode & 0xF000) != 0x8000 || info.Links != 1)
                throw new MaterialUnsafePathException("Небезопасный тип файла или файловая ссылка.");

            var metadata = new MaterialSourceMetadata(
                info.Size,
                DateTimeOffset.FromUnixTimeSeconds(info.ModifiedSeconds).UtcDateTime.AddTicks(info.ModifiedNanoseconds / 100),
                $"{info.DeviceMajor:X8}:{info.DeviceMinor:X8}:{info.Inode:X16}");
            return new OpenedMaterialSource(new FileStream(handle, FileAccess.Read), metadata);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenLinuxEntry(SafeFileHandle parent, string name, int flags)
    {
        int descriptor = OpenAt(parent, name, flags);
        if (descriptor >= 0)
            return new SafeFileHandle(descriptor, ownsHandle: true);

        int error = Marshal.GetLastPInvokeError();
        throw error switch
        {
            2 => new FileNotFoundException("Исходный файл не найден."),
            1 or 13 => new UnauthorizedAccessException("Нет доступа к исходному файлу."),
            20 or 40 => new MaterialUnsafePathException("Исходный путь содержит ссылку или недопустимый компонент."),
            _ => new IOException("Не удалось открыть исходный файл.", new Win32Exception(error))
        };
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedNanoseconds;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxStatx info);

    private static OpenedMaterialSource OpenUnix(string fullPath)
    {
        if (HasAnyLink(fullPath))
            throw new MaterialUnsafePathException("Исходный путь содержит файловую ссылку.");
        if (Directory.Exists(fullPath))
            throw new MaterialUnsafePathException("Ожидался файл, а не каталог.");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Исходный файл не найден.", fullPath);

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!stream.CanSeek)
                throw new MaterialUnsafePathException("Небезопасный тип исходного файла.");
            var info = new FileInfo(fullPath);
            var metadata = new MaterialSourceMetadata(stream.Length, info.LastWriteTimeUtc, FileIdentity: null);
            return new OpenedMaterialSource(stream, metadata);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static OpenedMaterialSource OpenWindowsLegacy(string fullPath)
    {
        string parent = Path.GetDirectoryName(fullPath)
            ?? throw new MaterialUnsafePathException("Небезопасный путь исходного файла.");
        using var parents = HoldDirectories(parent, allowCloudSource: false);
        var handle = OpenWindowsHandle(fullPath, directory: false, allowCloudSource: false);
        try
        {
            var info = ReadInformation(handle);
            var stream = new FileStream(handle, FileAccess.Read);
            var metadata = new MaterialSourceMetadata(stream.Length, ReadWriteTimeUtc(info), FormatIdentity(info));
            return new OpenedMaterialSource(stream, metadata);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static OpenedMaterialSource OpenWindowsCloudAware(string fullPath)
    {
        string parent = Path.GetDirectoryName(fullPath)
            ?? throw new MaterialUnsafePathException("Небезопасный путь исходного файла.");
        using var parents = HoldDirectories(parent, allowCloudSource: true);
        var handle = OpenWindowsHandle(fullPath, directory: false, allowCloudSource: true);
        try
        {
            var original = ReadInformation(handle);
            if (!original.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var stream = new FileStream(handle, FileAccess.Read);
                var metadata = new MaterialSourceMetadata(stream.Length, ReadWriteTimeUtc(original), FormatIdentity(original));
                return new OpenedMaterialSource(stream, metadata);
            }

            // Открываем через фильтр Windows Cloud Files, чтобы Windows подгрузила содержимое по требованию.
            var readable = OpenWindowsHandle(fullPath, directory: false, allowCloudSource: true, followCloudSource: true);
            try
            {
                var actual = ReadInformation(readable);
                if (original.Volume != actual.Volume || original.IndexHigh != actual.IndexHigh || original.IndexLow != actual.IndexLow)
                    throw new MaterialSourceChangedException("Исходный файл изменился при открытии.");
                var stream = new FileStream(readable, FileAccess.Read);
                handle.Dispose();
                var metadata = new MaterialSourceMetadata(stream.Length, ReadWriteTimeUtc(actual), FormatIdentity(actual));
                return new OpenedMaterialSource(stream, metadata);
            }
            catch
            {
                readable.Dispose();
                throw;
            }
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static DirectoryLease HoldDirectories(string directory, bool allowCloudSource)
    {
        var lease = new DirectoryLease();
        try
        {
            var parents = new Stack<string>();
            for (var d = new DirectoryInfo(directory); d.Parent is not null; d = d.Parent)
                parents.Push(d.FullName);
            foreach (string path in parents)
                lease.Add(OpenWindowsHandle(path, directory: true, allowCloudSource: allowCloudSource));
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenWindowsHandle(
        string path,
        bool directory,
        bool allowCloudSource = false,
        bool followCloudSource = false)
    {
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        const uint genericRead = 0x80000000;
        uint access = directory ? 1u : genericRead;
        FileShare share = directory ? FileShare.ReadWrite : FileShare.Read;

        string nativePath = path.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path[2..]
                : @"\\?\" + path;

        var handle = CreateFileW(
            nativePath,
            access,
            share,
            IntPtr.Zero,
            FileMode.Open,
            (followCloudSource ? 0u : openReparsePoint) | (directory ? backupSemantics : 0u),
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (!directory && error == 5 && Directory.Exists(path))
                throw new MaterialUnsafePathException("Ожидался файл, а не каталог.");
            throw error switch
            {
                2 => new FileNotFoundException("Исходный файл не найден.", path),
                3 => new DirectoryNotFoundException("Каталог исходного файла не найден."),
                5 => new UnauthorizedAccessException("Нет доступа к исходному файлу."),
                _ => WindowsIOException(error),
            };
        }

        try
        {
            var info = ReadInformation(handle);
            if ((info.Attributes.HasFlag(FileAttributes.ReparsePoint) && (!allowCloudSource || !IsCloudFile(handle))) ||
                directory != info.Attributes.HasFlag(FileAttributes.Directory) ||
                (!directory && info.Links > 1))
            {
                throw new MaterialUnsafePathException("Небезопасный тип файла или файловая ссылка.");
            }
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static FileInformation ReadInformation(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info)
            ? info
            : throw WindowsIOException(Marshal.GetLastWin32Error());

    private static bool IsCloudFile(SafeFileHandle handle)
    {
        const int fileAttributeTagInfo = 9;
        const uint cloudTag = 0x9000001a;
        const uint cloudVariantMask = 0x0000f000;
        if (!GetFileInformationByHandleEx(handle, fileAttributeTagInfo, out var tag, 8))
            throw WindowsIOException(Marshal.GetLastWin32Error());
        return (tag.ReparseTag & ~cloudVariantMask) == cloudTag;
    }

    private static string FormatIdentity(FileInformation info) =>
        $"{info.Volume:X8}:{info.IndexHigh:X8}:{info.IndexLow:X8}";

    private static DateTime ReadWriteTimeUtc(FileInformation info)
    {
        long fileTime = ((long)info.Written.dwHighDateTime << 32) | (uint)info.Written.dwLowDateTime;
        return DateTime.FromFileTimeUtc(fileTime);
    }

    private static IOException WindowsIOException(int error) =>
        new(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);

    private sealed class DirectoryLease : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];

        public void Add(SafeFileHandle handle) => _handles.Add(handle);

        public void Dispose()
        {
            for (int i = _handles.Count - 1; i >= 0; i--)
                _handles[i].Dispose();
            _handles.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInformation
    {
        public uint Attributes, ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string path,
        uint access,
        FileShare share,
        IntPtr security,
        FileMode mode,
        uint flags,
        IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle,
        int informationClass,
        out FileAttributeTagInformation info,
        uint size);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);
}
