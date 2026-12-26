using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DocSet.Application.Objects;
using Microsoft.Win32.SafeHandles;

namespace DocSet.Infrastructure.Library;

/// <summary>Windows: проверяем открытый объект и удерживаем каталоги от замены до конца операции.</summary>
internal sealed class StorageHandles : IDisposable
{
    private readonly List<SafeFileHandle> _directories = [];

    internal static StorageHandles HoldDirectory(string directory, bool create, bool allowCloudSource = false)
    {
        var lease = new StorageHandles();
        try
        {
            var parents = new Stack<string>();
            for (var d = new DirectoryInfo(directory); d.Parent is not null; d = d.Parent)
                parents.Push(d.FullName);
            foreach (string path in parents)
            {
                if (create && !Directory.Exists(path)) Directory.CreateDirectory(path);
                if (OperatingSystem.IsWindows())
                    lease._directories.Add(Open(path, directory: true, allowCloudSource: allowCloudSource));
                else if (StoragePath.HasLink(path))
                    throw new InvalidOperationException("Каталог содержит файловую ссылку");
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    internal static FileStream OpenRead(string path, bool allowWriter = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (StoragePath.HasLink(path)) throw new InvalidOperationException("Путь содержит файловую ссылку");
            return new FileStream(path, FileMode.Open, FileAccess.Read, allowWriter ? FileShare.ReadWrite : FileShare.Read);
        }
        using var parents = HoldDirectory(Path.GetDirectoryName(path)!, create: false);
        // Файл уже открыт без разрешения на запись и удаление. Читаем только из этого дескриптора.
        return new FileStream(Open(path, directory: false, allowWriter: allowWriter), FileAccess.Read);
    }

    // External import sources may be Cloud Files placeholders. Managed paths always use OpenRead.
    internal static FileStream OpenImportSource(string path)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) return OpenRead(path);
        const sbyte exposePlaceholders = 2;
        sbyte previous = RtlSetThreadPlaceholderCompatibilityMode(exposePlaceholders);
        try { return OpenWindowsImportSource(path); }
        finally
        {
            if (previous >= 0) RtlSetThreadPlaceholderCompatibilityMode(previous);
        }
    }

    private static FileStream OpenWindowsImportSource(string path)
    {
        using var parents = HoldDirectory(Path.GetDirectoryName(path)!, create: false, allowCloudSource: true);
        var handle = Open(path, directory: false, allowCloudSource: true);
        try
        {
            var original = ReadInformation(handle);
            if (!original.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return new FileStream(handle, FileAccess.Read);

            // Open through the Cloud Files filter so Windows can supply the contents on demand.
            var readable = Open(path, directory: false, allowCloudSource: true, followCloudSource: true);
            try
            {
                var actual = ReadInformation(readable);
                if (original.Volume != actual.Volume || original.IndexHigh != actual.IndexHigh || original.IndexLow != actual.IndexLow)
                    throw new InvalidOperationException("Исходный файл изменился при открытии: " + path);
                var stream = new FileStream(readable, FileAccess.Read);
                handle.Dispose();
                return stream;
            }
            catch { readable.Dispose(); throw; }
        }
        catch { handle.Dispose(); throw; }
    }

    internal static bool IsLinkedFile(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return false;
        try
        {
            using var handle = Open(path, directory: false, attributesOnly: true);
            return false;
        }
        catch (InvalidOperationException) { return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static string DirectoryIdentity(string root)
    {
        using var handle = Open(root, directory: true);
        return Identity(handle);
    }

    internal static string FileIdentity(string path)
    {
        using var handle = Open(path, directory: false, attributesOnly: true);
        return Identity(handle);
    }

    private static string Identity(SafeFileHandle handle)
    {
        var info = ReadInformation(handle);
        return $"{info.Volume:X8}:{info.IndexHigh:X8}:{info.IndexLow:X8}";
    }

    internal static void MoveVerifiedCopy(string source, string target, long length, string hash, string? expectedIdentity = null)
    {
        using var sourceParents = HoldDirectory(Path.GetDirectoryName(source)!, false);
        using var targetParents = HoldDirectory(Path.GetDirectoryName(target)!, false);
        using var handle = Open(source, directory: false, forDeletion: true);
        using var input = new FileStream(handle, FileAccess.Read);
        if (expectedIdentity is not null && Identity(handle) != expectedIdentity ||
            input.Length != length || Convert.ToHexString(SHA256.HashData(input)) != hash)
            throw new IOException("Байты читаемой копии изменились. Файл сохранён.");

        int lengthOffset = IntPtr.Size * 2;
        int nameOffset = lengthOffset + sizeof(int);
        byte[] name = Encoding.Unicode.GetBytes(target + '\0');
        byte[] rename = new byte[nameOffset + name.Length + IntPtr.Size];
        BitConverter.TryWriteBytes(rename.AsSpan(lengthOffset, sizeof(int)), name.Length - sizeof(char));
        name.CopyTo(rename, nameOffset);
        const int fileRenameInfo = 3;
        if (!SetFileInformationByHandle(handle, fileRenameInfo, rename, (uint)rename.Length))
            throw WindowsIOException(Marshal.GetLastWin32Error());
    }

    internal static void DeleteVerifiedCopy(string path, long length, string hash, Action beforeDelete)
    {
        using var parents = HoldDirectory(Path.GetDirectoryName(path)!, false);
        using var handle = Open(path, directory: false, forDeletion: true);
        using var input = new FileStream(handle, FileAccess.Read);
        if (input.Length != length || Convert.ToHexString(SHA256.HashData(input)) != hash)
            throw new IOException("Байты карантинной копии изменились. Файл сохранён.");
        beforeDelete();
        const int fileDispositionInfo = 4;
        byte deleteFile = 1;
        if (!SetFileInformationByHandle(handle, fileDispositionInfo, ref deleteFile, 1))
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    private static SafeFileHandle Open(string path, bool directory, bool attributesOnly = false, bool allowWriter = false,
        bool forDeletion = false, bool allowCloudSource = false, bool followCloudSource = false)
    {
        const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000, genericRead = 0x80000000;
        // Для каталога требуется FILE_LIST_DIRECTORY. Для файла GENERIC_READ также разрешает чтение атрибутов.
        uint access = attributesOnly ? 0x80u : directory ? 1u : genericRead;
        const uint deleteAccess = 0x00010000;
        if (forDeletion) access |= deleteAccess;
        FileShare share = forDeletion ? FileShare.None :
            attributesOnly ? FileShare.ReadWrite | FileShare.Delete : directory || allowWriter ? FileShare.ReadWrite : FileShare.Read;
        string nativePath = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
            path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        var handle = CreateFileW(nativePath, access, share, IntPtr.Zero, FileMode.Open,
            (followCloudSource ? 0 : openReparsePoint) | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw error switch
            {
                2 => new FileNotFoundException("Файл не найден", path),
                3 => new DirectoryNotFoundException(path),
                5 => new UnauthorizedAccessException(path),
                _ => WindowsIOException(error),
            };
        }
        try
        {
            var info = ReadInformation(handle);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && (!allowCloudSource || !IsCloudFile(handle)) ||
                directory != info.Attributes.HasFlag(FileAttributes.Directory) || !directory && info.Links > 1)
                throw new InvalidOperationException("Небезопасный тип файла или файловая ссылка: " + path);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static FileInformation ReadInformation(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info) ? info : throw WindowsIOException(Marshal.GetLastWin32Error());

    private static bool IsCloudFile(SafeFileHandle handle)
    {
        const int fileAttributeTagInfo = 9;
        const uint cloudTag = 0x9000001a, cloudVariantMask = 0x0000f000;
        if (!GetFileInformationByHandleEx(handle, fileAttributeTagInfo, out var tag, 8))
            throw WindowsIOException(Marshal.GetLastWin32Error());
        return (tag.ReparseTag & ~cloudVariantMask) == cloudTag;
    }

    private static IOException WindowsIOException(int error) =>
        new(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);

    public void Dispose()
    {
        for (int i = _directories.Count - 1; i >= 0; i--) _directories[i].Dispose();
        _directories.Clear();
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
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out FileAttributeTagInformation info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, byte[] information, uint size);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);
}
