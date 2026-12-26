using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace DocSet.Infrastructure.Recognition;

public static class RecognitionStorageLock
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly Lock Sync = new();
    private static readonly Dictionary<string, Gate> Gates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static FileStream? TryAcquire(string path) => TryOpen(Path.GetFullPath(path));

    public static FileStream Acquire(string path)
    {
        string fullPath = Path.GetFullPath(path);
        var started = Stopwatch.StartNew();
        var gate = RetainGate(fullPath);
        bool entered = false;
        bool transferred = false;
        try
        {
            TimeSpan remaining = Timeout - started.Elapsed;
            if (remaining <= TimeSpan.Zero || !gate.Semaphore.Wait(remaining))
                throw Busy();
            entered = true;

            int delayMs = 1;
            while (true)
            {
                if (TryOpen(fullPath, gate) is { } handle)
                {
                    transferred = true;
                    return handle;
                }

                remaining = Timeout - started.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    throw Busy();
                Thread.Sleep(Math.Min(delayMs, Math.Max(1, (int)Math.Ceiling(remaining.TotalMilliseconds))));
                if (delayMs < 16) delayMs *= 2;
            }
        }
        finally
        {
            if (!transferred)
                ReleaseGate(fullPath, gate, entered);
        }
    }

    private static FileStream? TryOpen(string fullPath, Gate? gate = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        try
        {
            return gate is null
                ? new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
                : new GateFileStream(fullPath, gate);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 or 11)
        {
            return null;
        }
    }

    private static Gate RetainGate(string fullPath)
    {
        lock (Sync)
        {
            if (!Gates.TryGetValue(fullPath, out var gate))
            {
                gate = new Gate();
                Gates[fullPath] = gate;
            }
            gate.RefCount++;
            return gate;
        }
    }

    private static void ReleaseGate(string fullPath, Gate gate, bool releaseSemaphore)
    {
        if (releaseSemaphore)
            gate.Semaphore.Release();
        lock (Sync)
        {
            if (--gate.RefCount == 0)
                Gates.Remove(fullPath);
        }
    }

    private static IOException Busy() => new("Хранилище распознавания занято. Повторите операцию.");

    private sealed class Gate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount { get; set; }
    }

    private sealed class GateFileStream : FileStream
    {
        private readonly string _fullPath;
        private readonly SafeFileHandle _handle;
        private Gate? _gate;

        public GateFileStream(string fullPath, Gate gate)
            : base(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
        {
            _fullPath = fullPath;
            _handle = SafeFileHandle;
            _gate = gate;
        }

        ~GateFileStream() => Dispose(disposing: false);

        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (Interlocked.Exchange(ref _gate, null) is { } gate)
                {
                    _handle.Dispose();
                    ReleaseGate(_fullPath, gate, releaseSemaphore: true);
                }
            }
        }
    }
}
