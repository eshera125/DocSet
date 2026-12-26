using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DocSet.Desktop;

internal static class WindowsUserProtection
{
    internal static byte[] Protect(byte[] input, byte[] entropy, bool decrypt)
    {
        const int forbidUi = 1;
        GCHandle dataHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        Blob output = default;
        try
        {
            Blob data = new(input.Length, dataHandle.AddrOfPinnedObject());
            Blob salt = new(entropy.Length, entropyHandle.AddrOfPinnedObject());
            bool ok = decrypt
                ? CryptUnprotectData(in data, IntPtr.Zero, in salt, IntPtr.Zero, IntPtr.Zero, forbidUi, out output)
                : CryptProtectData(in data, null, in salt, IntPtr.Zero, IntPtr.Zero, forbidUi, out output);
            if (!ok) throw new CryptographicException("Windows не удалось открыть защищённое хранилище ключей DocSet.");
            var bytes = new byte[output.Length];
            Marshal.Copy(output.Data, bytes, 0, output.Length);
            return bytes;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                if (decrypt) Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                _ = LocalFree(output.Data);
            }
            entropyHandle.Free();
            dataHandle.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Blob(int length, IntPtr data)
    {
        public readonly int Length = length;
        public readonly IntPtr Data = data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(in Blob input, string? description, in Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(in Blob input, IntPtr description, in Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
