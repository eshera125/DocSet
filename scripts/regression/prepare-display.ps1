param(
    [string]$Output = 'artifacts/display.json',
    [ValidateRange(640, 8192)][int]$RequiredWidthDip = 1440,
    [ValidateRange(480, 8192)][int]$RequiredHeightDip = 880
)

$ErrorActionPreference = 'Stop'
$outputPath = [IO.Path]::GetFullPath($Output)
$outputDirectory = Split-Path -Parent $outputPath
if ($outputDirectory) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}

$diagnostics = [ordered]@{
    status = 'skipped'
    reason = $null
    timestampUtc = [DateTime]::UtcNow.ToString('o')
    required = [ordered]@{ widthDip = $RequiredWidthDip; heightDip = $RequiredHeightDip }
    runner = [ordered]@{
        githubActions = $env:GITHUB_ACTIONS
        runnerEnvironment = $env:RUNNER_ENVIRONMENT
        runnerOs = $env:RUNNER_OS
        image = $env:ImageOS
        os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        userInteractive = [Environment]::UserInteractive
        sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
    }
    display = $null
    fallback = [ordered]@{
        attempted = $false
        cmdletAvailable = $false
        width = 0
        height = 0
        applied = $false
        error = $null
        candidates = @()
        attempts = @()
        restored = $null
        restoreError = $null
        dedicatedHostRequired = $false
    }
}

function Write-Diagnostics($Value) {
    $Value | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $outputPath -Encoding utf8NoBOM
}

if ($env:GITHUB_ACTIONS -ne 'true') {
    $diagnostics.reason = 'not-github-hosted'
    Write-Diagnostics $diagnostics
    Write-Host 'Display preparation skipped: user desktop is left unchanged.'
    exit 0
}
if (!$IsWindows) {
    $diagnostics.reason = 'not-windows'
    Write-Diagnostics $diagnostics
    Write-Host 'Display preparation skipped: not a Windows runner.'
    exit 0
}
if (![Environment]::UserInteractive -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    $diagnostics.status = 'failed'
    $diagnostics.reason = 'non-interactive-session'
    Write-Diagnostics $diagnostics
    throw 'Display preparation requires an unlocked interactive Windows desktop session.'
}

$hostedRunner = $env:RUNNER_ENVIRONMENT -eq 'github-hosted'
$policyPath = Join-Path $PSScriptRoot 'display/DisplayPolicy.cs'
$policySource = [IO.File]::ReadAllText($policyPath)

if (-not ('DocSetDisplay.Setup' -as [type])) {
    Add-Type -TypeDefinition ($policySource + @'

namespace DocSetDisplay
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
    using System.Runtime.InteropServices;

    public sealed class DisplayRect
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
    }

    public sealed class DisplaySnapshot
    {
        public string DeviceName { get; set; }
        public int Dpi { get; set; }
        public double Scale { get; set; }
        public DisplayModeInfo Mode { get; set; }
        public DisplayRect Monitor { get; set; }
        public DisplayRect WorkArea { get; set; }
        public double WorkAreaWidthDip { get; set; }
        public double WorkAreaHeightDip { get; set; }
    }

    public sealed class DisplaySetupResult
    {
        public string DeviceName { get; set; }
        public bool Sufficient { get; set; }
        public bool AlreadySufficient { get; set; }
        public bool Applied { get; set; }
        public int Dpi { get; set; }
        public double Scale { get; set; }
        public int RequiredWidthDip { get; set; }
        public int RequiredHeightDip { get; set; }
        public int RequiredWidthPx { get; set; }
        public int RequiredHeightPx { get; set; }
        public DisplaySnapshot Before { get; set; }
        public DisplaySnapshot After { get; set; }
        public DisplayModeInfo AppliedMode { get; set; }
        public List<DisplayModeInfo> AvailableModes { get; set; }
        public List<string> Attempts { get; set; }
        public bool RolledBack { get; set; }
        public string RollbackError { get; set; }
    }

    internal sealed class ModeEntry
    {
        public DisplayModeInfo Info;
        public Native.DEVMODE Raw;
    }

    internal static class Native
    {
        public const int EnumCurrentSettings = -1;
        public const uint DmBitsPerPel = 0x00040000;
        public const uint DmPelsWidth = 0x00080000;
        public const uint DmPelsHeight = 0x00100000;
        public const uint DmDisplayFrequency = 0x00400000;
        const uint DisplayDeviceActive = 0x1;
        const uint DisplayDevicePrimary = 0x4;
        const uint DisplayDeviceMirroring = 0x8;
        const int MonitorDefaultToPrimary = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true, EntryPoint = "EnumDisplayDevicesW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplayDevices(string device, uint deviceNumber, ref DISPLAY_DEVICE displayDevice, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true, EntryPoint = "EnumDisplaySettingsExW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumDisplaySettingsEx(string deviceName, int modeNumber, ref DEVMODE devMode, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true, EntryPoint = "ChangeDisplaySettingsExW")]
        internal static extern int ChangeDisplaySettingsEx(string deviceName, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForSystem();

        [DllImport("shcore.dll")]
        internal static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true, EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        internal static string GetPrimaryDevice()
        {
            string fallback = null;
            for (uint index = 0; index < 64; index++)
            {
                DISPLAY_DEVICE device = new DISPLAY_DEVICE();
                device.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                if (!EnumDisplayDevices(null, index, ref device, 0)) break;
                if ((device.StateFlags & DisplayDeviceActive) == 0 || (device.StateFlags & DisplayDeviceMirroring) != 0) continue;
                if ((device.StateFlags & DisplayDevicePrimary) != 0) return device.DeviceName;
                if (fallback == null) fallback = device.DeviceName;
            }
            if (fallback != null) return fallback;
            throw new InvalidOperationException("No active display device is available.");
        }

        internal static DEVMODE GetCurrentMode(string device)
        {
            DEVMODE mode = new DEVMODE();
            mode.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettingsEx(device, EnumCurrentSettings, ref mode, 0))
                throw new InvalidOperationException("EnumDisplaySettingsEx failed for the current mode (error " + Marshal.GetLastWin32Error() + ").");
            return mode;
        }

        internal static DisplayModeInfo ToInfo(DEVMODE mode)
        {
            DisplayModeInfo info = new DisplayModeInfo();
            info.Width = mode.dmPelsWidth;
            info.Height = mode.dmPelsHeight;
            info.BitsPerPel = mode.dmBitsPerPel;
            info.Frequency = mode.dmDisplayFrequency;
            return info;
        }

        internal static List<ModeEntry> EnumerateModes(string device)
        {
            List<ModeEntry> result = new List<ModeEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < 10000; index++)
            {
                DEVMODE mode = new DEVMODE();
                mode.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
                if (!EnumDisplaySettingsEx(device, index, ref mode, 0)) break;
                if (mode.dmBitsPerPel < 32 || mode.dmPelsWidth == 0 || mode.dmPelsHeight == 0) continue;
                string key = mode.dmPelsWidth + "x" + mode.dmPelsHeight + "x" + mode.dmBitsPerPel + "@" + mode.dmDisplayFrequency;
                if (!seen.Add(key)) continue;
                ModeEntry entry = new ModeEntry();
                entry.Raw = mode;
                entry.Info = ToInfo(mode);
                result.Add(entry);
            }
            return result;
        }

        internal static int ApplyMode(string device, DEVMODE source)
        {
            DEVMODE mode = source;
            mode.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
            mode.dmFields |= DmPelsWidth | DmPelsHeight | DmBitsPerPel;
            if (mode.dmDisplayFrequency != 0) mode.dmFields |= DmDisplayFrequency;
            return ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0, IntPtr.Zero);
        }

        internal static DisplaySnapshot TakeSnapshot(string device, DEVMODE mode)
        {
            IntPtr monitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);
            if (monitor == IntPtr.Zero) throw new InvalidOperationException("Primary monitor was not found.");
            int dpi = 0;
            uint dpiX;
            uint dpiY;
            try
            {
                if (GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 && dpiX > 0) dpi = (int)dpiX;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            if (dpi <= 0)
            {
                try { dpi = (int)GetDpiForSystem(); }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
                {
                    dpi = 96;
                }
            }
            if (dpi <= 0) dpi = 96;
            MONITORINFO info = new MONITORINFO();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (!GetMonitorInfo(monitor, ref info))
                throw new InvalidOperationException("GetMonitorInfo failed for the primary monitor (error " + Marshal.GetLastWin32Error() + ").");
            DisplaySnapshot snapshot = new DisplaySnapshot();
            snapshot.DeviceName = device;
            snapshot.Dpi = dpi;
            snapshot.Scale = dpi / 96.0;
            snapshot.Mode = ToInfo(mode);
            snapshot.Monitor = new DisplayRect { Left = info.rcMonitor.Left, Top = info.rcMonitor.Top, Right = info.rcMonitor.Right, Bottom = info.rcMonitor.Bottom };
            snapshot.WorkArea = new DisplayRect { Left = info.rcWork.Left, Top = info.rcWork.Top, Right = info.rcWork.Right, Bottom = info.rcWork.Bottom };
            snapshot.WorkAreaWidthDip = Math.Round(snapshot.WorkArea.Width * 96.0 / dpi, 2);
            snapshot.WorkAreaHeightDip = Math.Round(snapshot.WorkArea.Height * 96.0 / dpi, 2);
            return snapshot;
        }

        internal static DisplaySnapshot WaitForMode(string device, uint width, uint height, uint frequency)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                DEVMODE current = GetCurrentMode(device);
                if (current.dmPelsWidth == width && current.dmPelsHeight == height &&
                    (frequency == 0 || current.dmDisplayFrequency == frequency))
                    return TakeSnapshot(device, current);
                System.Threading.Thread.Sleep(100);
            }
            return null;
        }

        internal static DisplaySnapshot WaitForStableMode(string device, uint width, uint height, uint frequency, int requiredWidthDip, int requiredHeightDip)
        {
            DisplayStability stability = new DisplayStability();
            System.Diagnostics.Stopwatch deadline = System.Diagnostics.Stopwatch.StartNew();
            while (deadline.Elapsed.TotalSeconds < 10)
            {
                DEVMODE current = GetCurrentMode(device);
                DisplaySnapshot snapshot = TakeSnapshot(device, current);
                bool stable = stability.Observe(snapshot.Mode.Width, snapshot.Mode.Height, snapshot.Dpi,
                    snapshot.WorkArea.Left, snapshot.WorkArea.Top, snapshot.WorkArea.Right, snapshot.WorkArea.Bottom,
                    width, height, requiredWidthDip, requiredHeightDip);
                if (stable && (frequency == 0 || current.dmDisplayFrequency == frequency)) return snapshot;
                System.Threading.Thread.Sleep(250);
            }
            return null;
        }

        internal static string RestoreTo(string device, DEVMODE raw, DisplayModeInfo original, IList<string> attempts)
        {
            return DisplayPolicy.RestoreMode(original,
                delegate { return ApplyMode(device, raw); },
                delegate
                {
                    DisplaySnapshot restored = WaitForMode(device, original.Width, original.Height, original.Frequency);
                    if (restored != null) return restored.Mode;
                    return ToInfo(GetCurrentMode(device));
                },
                attempts);
        }

        internal static string RestoreOriginal(string device, DEVMODE original, DisplaySetupResult result)
        {
            return RestoreTo(device, original, ToInfo(original), result.Attempts);
        }
    }

    public static class Setup
    {
        public static DisplaySetupResult Apply(int requiredWidthDip, int requiredHeightDip)
        {
            DisplaySetupResult result = new DisplaySetupResult();
            result.RequiredWidthDip = requiredWidthDip;
            result.RequiredHeightDip = requiredHeightDip;
            result.AvailableModes = new List<DisplayModeInfo>();
            result.Attempts = new List<string>();
            IntPtr previousDpi = IntPtr.Zero;
            bool dpiChanged = false;
            try
            {
                previousDpi = Native.SetThreadDpiAwarenessContext(new IntPtr(-4));
                dpiChanged = previousDpi != IntPtr.Zero;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            string device = null;
            Native.DEVMODE? original = null;
            bool modeChanged = false;
            bool completed = false;
            Exception failure = null;
            try
            {
                device = Native.GetPrimaryDevice();
                result.DeviceName = device;
                original = Native.GetCurrentMode(device);
                DisplaySnapshot before = Native.TakeSnapshot(device, original.Value);
                result.Before = before;
                result.After = before;
                result.Dpi = before.Dpi;
                result.Scale = before.Scale;
                int requiredWidthPx;
                int requiredHeightPx;
                result.Sufficient = DisplayPolicy.IsWorkAreaSufficient(before.WorkArea.Width, before.WorkArea.Height,
                    before.Dpi, requiredWidthDip, requiredHeightDip, out requiredWidthPx, out requiredHeightPx);
                result.RequiredWidthPx = requiredWidthPx;
                result.RequiredHeightPx = requiredHeightPx;
                List<ModeEntry> modes = Native.EnumerateModes(device);
                List<DisplayModeInfo> modeInfos = new List<DisplayModeInfo>();
                foreach (ModeEntry entry in modes)
                {
                    result.AvailableModes.Add(entry.Info);
                    modeInfos.Add(entry.Info);
                }
                if (result.Sufficient)
                {
                    result.AlreadySufficient = true;
                    completed = true;
                    return result;
                }

                int leftGap = Math.Max(0, before.WorkArea.Left - before.Monitor.Left);
                int rightGap = Math.Max(0, before.Monitor.Right - before.WorkArea.Right);
                int topGap = Math.Max(0, before.WorkArea.Top - before.Monitor.Top);
                int bottomGap = Math.Max(0, before.Monitor.Bottom - before.WorkArea.Bottom);
                List<int> candidateIndices = DisplayPolicy.RankCandidates(modeInfos,
                    result.RequiredWidthPx, result.RequiredHeightPx, leftGap, rightGap, topGap, bottomGap);
                foreach (int candidateIndex in candidateIndices)
                {
                    ModeEntry candidate = modes[candidateIndex];
                    string label = candidate.Info.ToString();
                    int code = Native.ApplyMode(device, candidate.Raw);
                    if (code != 0)
                    {
                        result.Attempts.Add(label + ": ChangeDisplaySettingsEx returned " + code);
                        continue;
                    }
                    modeChanged = true;
                    DisplaySnapshot after = Native.WaitForStableMode(device, candidate.Info.Width, candidate.Info.Height, candidate.Info.Frequency, requiredWidthDip, requiredHeightDip);
                    if (after == null)
                    {
                        result.Attempts.Add(label + ": mode and sufficient work area did not stabilize within 10 seconds");
                        continue;
                    }
                    result.After = after;
                    result.Dpi = after.Dpi;
                    result.Scale = after.Scale;
                    int requiredWidthPxAfter;
                    int requiredHeightPxAfter;
                    if (DisplayPolicy.IsWorkAreaSufficient(after.WorkArea.Width, after.WorkArea.Height,
                        after.Dpi, requiredWidthDip, requiredHeightDip, out requiredWidthPxAfter, out requiredHeightPxAfter))
                    {
                        result.Applied = true;
                        result.Sufficient = true;
                        result.AppliedMode = candidate.Info;
                        result.RequiredWidthPx = requiredWidthPxAfter;
                        result.RequiredHeightPx = requiredHeightPxAfter;
                        completed = true;
                        return result;
                    }
                    result.Attempts.Add(label + ": work area " + after.WorkArea.Width + "x" + after.WorkArea.Height +
                        " px (" + after.WorkAreaWidthDip + "x" + after.WorkAreaHeightDip +
                        " DIP) at " + after.Dpi + " DPI is below " + requiredWidthDip + "x" + requiredHeightDip + " DIP");
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (modeChanged && !completed && device != null && original.HasValue)
                {
                    try
                    {
                        string rollbackError = Native.RestoreOriginal(device, original.Value, result);
                        result.RolledBack = rollbackError == null;
                        result.RollbackError = rollbackError;
                        DisplaySnapshot restored = Native.TakeSnapshot(device, Native.GetCurrentMode(device));
                        result.After = restored;
                        result.Dpi = restored.Dpi;
                        result.Scale = restored.Scale;
                    }
                    catch (Exception rollbackException)
                    {
                        result.RolledBack = false;
                        if (result.RollbackError == null) result.RollbackError = rollbackException.Message;
                    }
                }
                if (dpiChanged)
                {
                    try { Native.SetThreadDpiAwarenessContext(previousDpi); }
                    catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
                    {
                    }
                }
            }
            if (failure != null)
            {
                if (!String.IsNullOrEmpty(result.RollbackError))
                    throw new InvalidOperationException("Display preparation failed: " + failure.Message +
                        " Rollback failed: " + result.RollbackError, failure);
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            return result;
        }

        public static DisplaySetupResult Measure(int requiredWidthDip, int requiredHeightDip)
        {
            DisplaySetupResult result = new DisplaySetupResult();
            result.RequiredWidthDip = requiredWidthDip;
            result.RequiredHeightDip = requiredHeightDip;
            result.AvailableModes = new List<DisplayModeInfo>();
            result.Attempts = new List<string>();
            IntPtr previousDpi = IntPtr.Zero;
            bool dpiChanged = false;
            try
            {
                previousDpi = Native.SetThreadDpiAwarenessContext(new IntPtr(-4));
                dpiChanged = previousDpi != IntPtr.Zero;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
            try
            {
                string device = Native.GetPrimaryDevice();
                result.DeviceName = device;
                DisplaySnapshot snapshot = Native.TakeSnapshot(device, Native.GetCurrentMode(device));
                result.Before = snapshot;
                result.After = snapshot;
                result.Dpi = snapshot.Dpi;
                result.Scale = snapshot.Scale;
                int requiredWidthPx;
                int requiredHeightPx;
                result.Sufficient = DisplayPolicy.IsWorkAreaSufficient(snapshot.WorkArea.Width, snapshot.WorkArea.Height,
                    snapshot.Dpi, requiredWidthDip, requiredHeightDip, out requiredWidthPx, out requiredHeightPx);
                result.RequiredWidthPx = requiredWidthPx;
                result.RequiredHeightPx = requiredHeightPx;
                return result;
            }
            finally
            {
                if (dpiChanged) Native.SetThreadDpiAwarenessContext(previousDpi);
            }
        }

        public static string RestoreMode(DisplayModeInfo original, List<string> attempts)
        {
            if (attempts == null) attempts = new List<string>();
            try
            {
                string device = Native.GetPrimaryDevice();
                List<ModeEntry> modes = Native.EnumerateModes(device);
                ModeEntry match = null;
                ModeEntry dimensionMatch = null;
                foreach (ModeEntry entry in modes)
                {
                    if (entry.Info.Width != original.Width || entry.Info.Height != original.Height ||
                        entry.Info.BitsPerPel != original.BitsPerPel) continue;
                    if (dimensionMatch == null) dimensionMatch = entry;
                    if (original.Frequency == 0 || entry.Info.Frequency == original.Frequency)
                    {
                        match = entry;
                        break;
                    }
                }
                if (match == null) match = dimensionMatch;
                if (match == null)
                {
                    string error = "Original mode " + original + " is not enumerated by " + device + ".";
                    attempts.Add("Restore original mode: " + error);
                    return error;
                }
                return Native.RestoreTo(device, match.Raw, original, attempts);
            }
            catch (Exception exception)
            {
                string error = "Restore original mode: " + exception.Message;
                attempts.Add(error);
                return error;
            }
        }
    }
}
'@
)
}

function Wait-DisplayStabilization([int]$Width, [int]$Height) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    $previous = $null
    $stability = [DocSetDisplay.DisplayStability]::new()
    while ($deadline.Elapsed.TotalSeconds -lt 10) {
        $measurement = [DocSetDisplay.Setup]::Measure($RequiredWidthDip, $RequiredHeightDip)
        $snapshot = $measurement.After
        $key = '{0},{1},{2},{3},{4},{5},{6}' -f $snapshot.Mode.Width, $snapshot.Mode.Height, `
            $snapshot.Dpi, $snapshot.WorkArea.Left, $snapshot.WorkArea.Top, $snapshot.WorkArea.Right, $snapshot.WorkArea.Bottom
        if ($stability.Observe($snapshot.Mode.Width, $snapshot.Mode.Height, $snapshot.Dpi, `
            $snapshot.WorkArea.Left, $snapshot.WorkArea.Top, $snapshot.WorkArea.Right, $snapshot.WorkArea.Bottom, `
            $Width, $Height, $RequiredWidthDip, $RequiredHeightDip)) { return $measurement }
        $previous = $key
        Start-Sleep -Milliseconds 250
    }
    throw "Display and sufficient work area did not stabilize at ${Width}x${Height} within 10 seconds. Last measurement: $previous"
}

try {
    if (!$hostedRunner) {
        $result = [DocSetDisplay.Setup]::Measure($RequiredWidthDip, $RequiredHeightDip)
        $diagnostics.display = $result
        if (!$result.Sufficient) {
            $diagnostics.status = 'failed'
            $diagnostics.reason = 'insufficient-work-area'
            throw 'The self-hosted interactive desktop does not have the required work area; its display mode was not changed.'
        }
        $diagnostics.status = 'passed'
        $diagnostics.reason = 'self-hosted-measured'
        Write-Diagnostics $diagnostics
        Write-Host 'Self-hosted display work area verified without changing its mode.'
        exit 0
    }
    $result = [DocSetDisplay.Setup]::Apply($RequiredWidthDip, $RequiredHeightDip)
} catch {
    $diagnostics.status = 'failed'
    if (!$diagnostics.reason) { $diagnostics.reason = $_.Exception.Message }
    Write-Diagnostics $diagnostics
    throw
}
$diagnostics.display = $result
if ($result.RollbackError) {
    $diagnostics.status = 'failed'
    $diagnostics.reason = 'rollback-failed: ' + $result.RollbackError
    Write-Diagnostics $diagnostics
    [DocSetDisplay.DisplayPolicy]::EnsureRollbackVerified($result.RollbackError)
}
if (!$result.Sufficient) {
    try {
        $fallback = $diagnostics.fallback
        $fallback.attempted = $true
        $before = $result.Before
        $leftGap = [Math]::Max(0, $before.WorkArea.Left - $before.Monitor.Left)
        $rightGap = [Math]::Max(0, $before.Monitor.Right - $before.WorkArea.Right)
        $topGap = [Math]::Max(0, $before.WorkArea.Top - $before.Monitor.Top)
        $bottomGap = [Math]::Max(0, $before.Monitor.Bottom - $before.WorkArea.Bottom)
        $candidates = [DocSetDisplay.DisplayPolicy]::FallbackResolutions($RequiredWidthDip, $RequiredHeightDip,
            $before.Dpi, $leftGap, $rightGap, $topGap, $bottomGap)
        $fallback.candidates = @($candidates | ForEach-Object { '{0}x{1}' -f $_[0], $_[1] })
        if ($candidates.Count -eq 0) {
            $fallback.error = 'No standard fallback resolution covers the required work area at the current DPI.'
            $result.Attempts.Add('Fallback: ' + $fallback.error)
        } else {
            $fallbackCommand = Get-Command -Name 'Set-DisplayResolution' -ErrorAction SilentlyContinue
            $fallbackChangeAttempted = $false
            if ($null -eq $fallbackCommand) {
                $fallback.error = 'Set-DisplayResolution is not available on this Windows host.'
                $result.Attempts.Add('Fallback: ' + $fallback.error)
            } else {
                $fallback.cmdletAvailable = $true
                try {
                    foreach ($target in $candidates) {
                        $fallback.width = $target[0]
                        $fallback.height = $target[1]
                        try {
                            $fallbackChangeAttempted = $true
                            Set-DisplayResolution -Width $fallback.width -Height $fallback.height -Force -ErrorAction Stop | Out-Null
                            $fallback.applied = $true
                            $fallback.error = $null
                            $result.Attempts.Add(("Fallback Set-DisplayResolution {0}x{1}: applied" -f $fallback.width, $fallback.height))
                        } catch {
                            $fallback.error = $_.Exception.Message
                            $fallback.attempts += ("{0}x{1}: {2}" -f $fallback.width, $fallback.height, $fallback.error)
                            $result.Attempts.Add(("Fallback Set-DisplayResolution {0}x{1}: {2}" -f $fallback.width, $fallback.height, $fallback.error))
                            continue
                        }
                        try {
                            $measured = Wait-DisplayStabilization $fallback.width $fallback.height
                        } catch {
                            $fallback.applied = $false
                            $fallback.error = $_.Exception.Message
                            $fallback.attempts += ("{0}x{1}: {2}" -f $fallback.width, $fallback.height, $fallback.error)
                            $result.Attempts.Add("Fallback stabilization: " + $fallback.error)
                            continue
                        }
                        if ($measured.Sufficient) {
                            $result.After = $measured.After
                            $result.Dpi = $measured.After.Dpi
                            $result.Scale = $measured.After.Scale
                            $result.RequiredWidthPx = $measured.RequiredWidthPx
                            $result.RequiredHeightPx = $measured.RequiredHeightPx
                            $result.Applied = $true
                            $result.Sufficient = $true
                            $result.AppliedMode = $measured.After.Mode
                            break
                        }
                        $fallback.applied = $false
                        $fallback.error = ("work area {0}x{1} px ({2}x{3} DIP) at {4} DPI is below {5}x{6} DIP" -f `
                            $measured.After.WorkArea.Width, $measured.After.WorkArea.Height,
                            $measured.After.WorkAreaWidthDip, $measured.After.WorkAreaHeightDip, $measured.After.Dpi,
                            $RequiredWidthDip, $RequiredHeightDip)
                        $fallback.attempts += ("{0}x{1}: {2}" -f $fallback.width, $fallback.height, $fallback.error)
                        $result.Attempts.Add(("Fallback Set-DisplayResolution {0}x{1}: {2}" -f $fallback.width, $fallback.height, $fallback.error))
                    }
                } finally {
                    if ($fallbackChangeAttempted -and !$result.Sufficient) {
                        $restoreError = [DocSetDisplay.Setup]::RestoreMode($result.Before.Mode, $result.Attempts)
                        if ($null -eq $restoreError) {
                            try {
                                $restored = [DocSetDisplay.Setup]::Measure($RequiredWidthDip, $RequiredHeightDip)
                                $beforeMode = $result.Before.Mode
                                $restoredMode = $restored.After.Mode
                                if ($restoredMode.Width -eq $beforeMode.Width -and $restoredMode.Height -eq $beforeMode.Height -and
                                    $restoredMode.BitsPerPel -eq $beforeMode.BitsPerPel -and
                                    $restoredMode.Frequency -eq $beforeMode.Frequency) {
                                    $fallback.restored = $true
                                    $result.RolledBack = $true
                                    $result.After = $restored.After
                                    $result.Dpi = $restored.After.Dpi
                                    $result.Scale = $restored.After.Scale
                                } else {
                                    $fallback.restored = $false
                                    $fallback.restoreError = 'Restored display mode does not match the original mode.'
                                    $result.RollbackError = $fallback.restoreError
                                    $result.Attempts.Add('Restore original mode after fallback: ' + $fallback.restoreError)
                                }
                            } catch {
                                $fallback.restored = $false
                                $fallback.restoreError = $_.Exception.Message
                                $result.RollbackError = $fallback.restoreError
                                $result.Attempts.Add('Restore original mode after fallback: ' + $fallback.restoreError)
                            }
                        } else {
                            $fallback.restored = $false
                            $fallback.restoreError = $restoreError
                            $result.RollbackError = $restoreError
                        }
                    }
                }
            }
        }
        $diagnostics.display = $result
    } catch {
        $diagnostics.display = $result
        $diagnostics.status = 'failed'
        $diagnostics.reason = $_.Exception.Message
        Write-Diagnostics $diagnostics
        throw
    }
}
if ($result.RollbackError) {
    $diagnostics.status = 'failed'
    $diagnostics.reason = 'rollback-failed: ' + $result.RollbackError
    Write-Diagnostics $diagnostics
    [DocSetDisplay.DisplayPolicy]::EnsureRollbackVerified($result.RollbackError)
}
if (!$result.Sufficient) {
    $diagnostics.status = 'failed'
    $diagnostics.reason = 'insufficient-work-area'
    $diagnostics.fallback.dedicatedHostRequired = $true
    Write-Diagnostics $diagnostics
    $after = if ($result.After) { $result.After } else { $result.Before }
    $attempts = if ($result.Attempts -and $result.Attempts.Count -gt 0) { $result.Attempts -join '; ' } else { 'no suitable display mode was enumerated' }
    throw (("Display work area {0}x{1} px ({2}x{3} DIP) at {4} DPI does not cover {5}x{6} DIP required for UI tests. {7} " -f `
        $after.WorkArea.Width, $after.WorkArea.Height, $after.WorkAreaWidthDip, $after.WorkAreaHeightDip,
        $after.Dpi, $RequiredWidthDip, $RequiredHeightDip, $attempts) +
        ("Use an interactive Windows host or RDP session with a larger desktop or a dedicated interactive test host " +
         "with a guaranteed work area of at least {0}x{1} DIP before retrying." -f $RequiredWidthDip, $RequiredHeightDip))
}
$diagnostics.status = 'passed'
$diagnostics.reason = if ($result.AlreadySufficient) { 'already-sufficient' } elseif ($result.Applied) { 'mode-applied' } else { 'prepared' }
Write-Diagnostics $diagnostics
$after = $result.After
Write-Host ("Display ready: {0}x{1} px mode, DPI {2}, work area {3}x{4} px ({5}x{6} DIP), required {7}x{8} DIP." -f `
    $after.Mode.Width, $after.Mode.Height, $after.Dpi, $after.WorkArea.Width, $after.WorkArea.Height,
    $after.WorkAreaWidthDip, $after.WorkAreaHeightDip, $RequiredWidthDip, $RequiredHeightDip)
