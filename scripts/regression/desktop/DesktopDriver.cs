using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Input;
using static System.Windows.Automation.TreeScope;
using Clipboard = System.Windows.Clipboard;

namespace DocSet.Desktop.Acceptance;

internal sealed class DesktopDriver(string executable, string artifacts, bool isolatedRuntime = false, bool installedTestProfile = false) : IDisposable
{
    private readonly List<Process> _processes = [];
    private readonly OwnedProcessJob _job = new();

    public Process Launch(params string[] arguments) => LaunchExecutable(executable, arguments);

    public void Track(Process process)
    {
        _processes.Add(process);
        _job.Add(process);
    }

    public Process LaunchFixture(params string[] arguments)
    {
        string runtime = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "Runtime");
        string bundledPython = Path.Combine(runtime, "python", "python.exe");
        string bundledLibreOffice = Path.Combine(runtime, "libreoffice", "program", "soffice.com");
        return LaunchExecutable(Environment.ProcessPath!, ["--foundation-f3-fixture", artifacts, .. arguments], start =>
        {
            if ((!start.Environment.TryGetValue("DOCSET_PDF_PYTHON", out string? configuredPython) ||
                 string.IsNullOrWhiteSpace(configuredPython)) && File.Exists(bundledPython))
                start.Environment["DOCSET_PDF_PYTHON"] = bundledPython;
            if ((!start.Environment.TryGetValue("DOCSET_LIBREOFFICE", out string? configuredLibreOffice) ||
                 string.IsNullOrWhiteSpace(configuredLibreOffice)) && File.Exists(bundledLibreOffice))
                start.Environment["DOCSET_LIBREOFFICE"] = bundledLibreOffice;
        });
    }

    private Process LaunchExecutable(string application, string[] arguments, Action<ProcessStartInfo>? configure = null)
    {
        var start = new ProcessStartInfo(application) { UseShellExecute = false };
        if (installedTestProfile)
            start.Environment.Remove("DOCSET_AI_PROFILE_DIR");
        else
            start.Environment["DOCSET_AI_PROFILE_DIR"] = Path.Combine(artifacts, "offline-ai");
        if (isolatedRuntime)
        {
            start.Environment.Remove("DOCSET_LIBREOFFICE");
            start.Environment.Remove("DOCSET_PDF_PYTHON");
            start.Environment["DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY"] = "1";
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            start.Environment["PATH"] = $"{Path.Combine(winDir, "System32")};{winDir}";
        }
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        configure?.Invoke(start);
        Process process = Process.Start(start) ?? throw new InvalidOperationException("DocSet process did not start.");
        _processes.Add(process);
        _job.Add(process);
        Trace($"Started PID {process.Id} ({string.Join(" ", arguments)})");
        return process;
    }

    public void Trace(string message)
    {
        Console.WriteLine(message);
        File.AppendAllText(Path.Combine(artifacts, "events.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    }

    public static T Wait<T>(string description, Func<T?> find, int seconds = 15) where T : class
    {
        var timer = Stopwatch.StartNew();
        Exception? last = null;
        do
        {
            try
            {
                if (find() is { } result) return result;
            }
            catch (Exception e) when (e is ElementNotAvailableException or COMException)
            {
                last = e;
            }
            Thread.Sleep(80);
        } while (timer.Elapsed < TimeSpan.FromSeconds(seconds));
        throw new TimeoutException($"Timed out waiting for {description}.", last);
    }

    public static void Until(string description, Func<bool> ready, int seconds = 15) =>
        Wait(description, () => ready() ? description : null, seconds);

    public static AutomationElement Window(Process process, string title, bool native = false, int seconds = 15) =>
        Wait($"window {title} (PID {process.Id})", () =>
        {
            if (process.HasExited) throw new InvalidOperationException($"PID {process.Id} exited with {process.ExitCode}.");
            return Windows(process).FirstOrDefault(w => w.Current.Name.StartsWith(title, StringComparison.Ordinal) &&
                (!native || w.Current.ClassName == "#32770"));
        }, seconds);

    internal static IEnumerable<AutomationElement> Windows(Process process)
    {
        List<nint> handles = [];
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out uint pid);
            if (pid == process.Id && IsWindowVisible(handle)) handles.Add(handle);
            return true;
        }, 0);
        foreach (nint handle in handles)
        {
            AutomationElement element;
            try { element = AutomationElement.FromHandle(handle); }
            catch (ElementNotAvailableException) { continue; }
            yield return element;
        }
    }

    public static AutomationElement InProcess(Process process, string name, ControlType type) =>
        Wait(name, () => Windows(process).Select(w => w.FindFirst(Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, type),
            new PropertyCondition(AutomationElement.NameProperty, name)))).FirstOrDefault(e => e is not null && !e.Current.IsOffscreen));

    public static AutomationElement InProcessById(Process process, string automationId, ControlType type, int seconds = 15) =>
        Wait(automationId, () => Windows(process).Select(w => w.FindFirst(Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, type),
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)))).FirstOrDefault(e => e is not null && !e.Current.IsOffscreen), seconds);

    public static AutomationElement Find(AutomationElement root, string key, bool byName = false, bool enabled = false, AutomationPattern? pattern = null) =>
        Wait(key, () => Locate(root, key, byName, enabled, pattern));

    public static AutomationElement? Locate(AutomationElement root, string key, bool byName = false, bool enabled = false, AutomationPattern? pattern = null) =>
        root.FindAll(Descendants, new PropertyCondition(byName ? AutomationElement.NameProperty :
            AutomationElement.AutomationIdProperty, key)).Cast<AutomationElement>()
            .FirstOrDefault(e => !e.Current.IsOffscreen && (!enabled || e.Current.IsEnabled) &&
                (pattern is null || e.TryGetCurrentPattern(pattern, out _)));

    public static void Invoke(AutomationElement root, string key, bool byName = false) =>
        Invoke(Find(root, key, byName, enabled: true, pattern: InvokePattern.Pattern));

    public static void Invoke(AutomationElement element) =>
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    public static void Select(AutomationElement element) =>
        ((SelectionItemPattern)element.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

    public static string Value(AutomationElement element) =>
        ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    public static void Value(AutomationElement root, string id, string value) =>
        ((ValuePattern)Find(root, id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);

    public static string Text(AutomationElement root) => string.Join("\n", root.FindAll(Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
        .Select(e => e.Current.Name).Where(s => s.Length > 0));

    public static void Focus(AutomationElement window, AutomationElement focus)
    {
        int handle = window.Current.NativeWindowHandle;
        SetForegroundWindow(handle);
        focus.SetFocus();
        Until("foreground window", () => GetForegroundWindow() == handle);
    }

    public static void Keys(AutomationElement window, AutomationElement focus, params Key[] keys)
    {
        Focus(window, focus);
        SendChord(keys);
    }

    private static void SendChord(params Key[] keys)
    {
        var virtualKeys = keys.Select(key => (ushort)KeyInterop.VirtualKeyFromKey(key)).ToArray();
        var input = virtualKeys.Select(key => new Input { Type = 1, Keyboard = new KeyboardInput { VirtualKey = key } })
            .Concat(virtualKeys.Reverse().Select(key => new Input { Type = 1, Keyboard = new KeyboardInput { VirtualKey = key, Flags = 2 } })).ToArray();
        if (SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) != input.Length)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Windows rejected test keyboard input.");
    }

    public static void Paste(AutomationElement window, AutomationElement focus, string text, Func<bool> applied, bool selectAll = true)
    {
        var before = WithClipboard(() =>
        {
            if (Clipboard.GetDataObject() is not { } previous) return null;
            var snapshot = new System.Windows.DataObject();
            foreach (string format in previous.GetFormats(autoConvert: false))
            {
                if (previous.GetData(format, autoConvert: false) is { } data)
                    snapshot.SetData(format, data, autoConvert: false);
            }
            return snapshot;
        });
        uint? written = null;
        try
        {
            written = WithClipboard(() =>
            {
                Clipboard.SetText(text);
                return GetClipboardSequenceNumber();
            });
            Focus(window, focus);
            if (selectAll) SendChord(Key.LeftCtrl, Key.A);
            SendChord(Key.LeftCtrl, Key.V);
            Until("pasted text applied", applied);
        }
        finally
        {
            WithClipboard(() =>
            {
                if (written != GetClipboardSequenceNumber()) return false;
                if (before is null) Clipboard.Clear();
                else Clipboard.SetDataObject(before, true);
                return true;
            });
        }
    }

    public static string CopyText(AutomationElement window, AutomationElement focus)
    {
        uint before = GetClipboardSequenceNumber();
        Keys(window, focus, Key.LeftCtrl, Key.C);
        Until("grid wrote to clipboard", () => GetClipboardSequenceNumber() != before);
        return WithClipboard(() => Clipboard.GetText());
    }

    public static void SubmitFileDialogValue(AutomationElement dialog, AutomationElement field, string value)
    {
        ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Until("native filename field contains the requested value", () => Value(field) == value);
        // Shell validation may open another dialog while it handles IDOK. Leave
        // the driver free to inspect the resulting windows and observe closure.
        if (!PostMessage(new nint(dialog.Current.NativeWindowHandle), 0x0111, 1, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not confirm the file dialog.");
    }

    private static T WithClipboard<T>(Func<T> work)
    {
        const int clipboardBusy = unchecked((int)0x800401D0);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try { return work(); }
            catch (COMException e) when (e.HResult == clipboardBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(40);
            }
        }
    }

    public static void FolderOrFile(Process process, string title, string path)
    {
        var dialog = Window(process, title, native: true);
        int handle = dialog.Current.NativeWindowHandle;
        string name = Path.GetFileName(Path.GetFullPath(path));
        bool file = File.Exists(path);
        var item = Wait($"shell item {name}", () =>
            Locate(dialog, name, byName: true, pattern: SelectionItemPattern.Pattern) ??
            (file ? Locate(dialog, Path.GetFileNameWithoutExtension(name), byName: true, pattern: SelectionItemPattern.Pattern) : null));
        var selection = (SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern);
        selection.Select();
        Until("shell item selected", () => selection.Current.IsSelected);
        var confirm = Wait("shell confirm button", () =>
        {
            // Pre-25H2: the confirm button is a Button with InvokePattern.
            var btn = dialog.FindFirst(Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "1"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true)));
            if (btn is not null) return btn;
            // Windows 11 25H2: the button is a Pane; search by name instead.
            return dialog.FindFirst(Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new OrCondition(
                    new PropertyCondition(AutomationElement.NameProperty, "Открыть"),
                    new PropertyCondition(AutomationElement.NameProperty, "Выбор папки"))));
        });
        if (confirm.TryGetCurrentPattern(InvokePattern.Pattern, out _))
        {
            Invoke(confirm);
        }
        else if (file)
        {
            // File selector: Enter on the selected file item closes the dialog.
            Keys(dialog, item, Key.Enter);
        }
        else
        {
            // Folder picker: SendMessage WM_COMMAND IDOK.
            SendMessage(new nint(dialog.Current.NativeWindowHandle), 0x0111, 1, 0);
        }
        Until($"closed file dialog {title}", () => !IsWindowVisible(handle));
    }

    public static double WindowDpiScale(AutomationElement window)
    {
        int handle = window.Current.NativeWindowHandle;
        if (handle == 0) return 1.0;
        try
        {
            uint dpi = GetDpiForWindow(handle);
            return dpi >= 96 ? dpi / 96.0 : 1.0;
        }
        catch (EntryPointNotFoundException)
        {
            return 1.0;
        }
    }

    public static void ResizeWindow(AutomationElement window, double width, double height, bool forceNative = false)
    {
        var windowPattern = (WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern);
        if (windowPattern.Current.WindowVisualState != WindowVisualState.Normal)
        {
            windowPattern.SetWindowVisualState(WindowVisualState.Normal);
            Until("window restored to normal state", () => windowPattern.Current.WindowVisualState == WindowVisualState.Normal);
        }
        bool ReachedSize()
        {
            var bounds = window.Current.BoundingRectangle;
            double tolerance = 2 * WindowDpiScale(window);
            return !bounds.IsEmpty && Math.Abs(bounds.Width - width) < tolerance && Math.Abs(bounds.Height - height) < tolerance;
        }

        if (!forceNative)
        {
            try
            {
                var transform = (TransformPattern)window.GetCurrentPattern(TransformPattern.Pattern);
                transform.Resize(width, height);
                Until($"window resized to {width:0}x{height:0}", ReachedSize, seconds: 2);
                return;
            }
            catch (Exception e) when (e is TimeoutException or InvalidOperationException or NotSupportedException or COMException)
            {
                // Fall back to the native resize when UI Automation cannot resize the window.
            }
        }

        int handle = window.Current.NativeWindowHandle;
        // Skip WM_WINDOWPOSCHANGING, whose default processing clamps the size to monitor limits.
        const uint flags = 0x0002 | 0x0004 | 0x0010 | 0x0400; // NOMOVE, NOZORDER, NOACTIVATE, NOSENDCHANGING
        try
        {
            if (!SetWindowPos(handle, 0, 0, 0, (int)Math.Round(width), (int)Math.Round(height), flags))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Until($"window resized to {width:0}x{height:0}", ReachedSize);
        }
        catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception)
        {
            var bounds = window.Current.BoundingRectangle;
            double scale = WindowDpiScale(window);
            var screen = System.Windows.Forms.Screen.FromHandle(handle);
            throw new InvalidOperationException(
                $"Window resize failed: target={width:0.##}x{height:0.##} px ({width / scale:0.##}x{height / scale:0.##} DIP), " +
                $"actual={bounds.Width:0.##}x{bounds.Height:0.##} px ({bounds.Width / scale:0.##}x{bounds.Height / scale:0.##} DIP), " +
                $"DPI={scale * 96:0.##}, screen={screen.Bounds}, work area={screen.WorkingArea}.", e);
        }
    }

    public static void MoveWindow(AutomationElement window, double left, double top)
    {
        const uint flags = 0x0001 | 0x0004 | 0x0010; // NOSIZE, NOZORDER, NOACTIVATE
        if (!SetWindowPos(window.Current.NativeWindowHandle, 0, (int)Math.Round(left), (int)Math.Round(top), 0, 0, flags))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not position test window.");
    }

    public static void PositionWindowForMenu(AutomationElement window, AutomationElement menu)
    {
        var bounds = window.Current.BoundingRectangle;
        var menuBounds = menu.Current.BoundingRectangle;
        var work = System.Windows.Forms.Screen.FromHandle(window.Current.NativeWindowHandle).WorkingArea;
        MoveWindow(window, Math.Ceiling(work.Left - (menuBounds.Left - bounds.Left)), work.Top);
    }

    public static nint SetPerMonitorV2DpiAwareness()
    {
        nint previous = SetThreadDpiAwarenessContext(new nint(-4));
        if (previous == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return previous;
    }

    public static void RestoreDpiAwareness(nint previous)
    {
        if (SetThreadDpiAwarenessContext(previous) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    public static WindowPlacement CaptureWindowPlacement(AutomationElement window)
    {
        var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(window.Current.NativeWindowHandle, ref placement))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return placement;
    }

    public static void RestoreWindowPlacement(AutomationElement window, WindowPlacement placement)
    {
        if (!SetWindowPlacement(window.Current.NativeWindowHandle, ref placement))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    public static System.Windows.Forms.Screen WindowScreen(AutomationElement window) =>
        System.Windows.Forms.Screen.FromHandle(window.Current.NativeWindowHandle);

    public static string? ValidateWindowPlacementRestorable(AutomationElement window, WindowPlacement placement, System.Windows.Forms.Screen screen)
    {
        NativeRect normal = placement.NormalPosition;
        Rectangle monitor = screen.Bounds;
        Rectangle workArea = screen.WorkingArea;
        string? issue = WindowPlacementGeometry.ValidateNormalRectangle(
            normal.Left, normal.Top, normal.Right, normal.Bottom, placement.ShowCommand,
            monitor.Left, monitor.Top, monitor.Right, monitor.Bottom,
            workArea.Left, workArea.Top, workArea.Right, workArea.Bottom,
            out var normalScreen);
        if (issue is not null) return issue;
        RestoreWindowPlacement(window, placement);
        WindowPlacement accepted = CaptureWindowPlacement(window);
        if (!SameNormalPosition(accepted, placement))
        {
            NativeRect adjusted = accepted.NormalPosition;
            var adjustedScreen = WindowPlacementGeometry.WorkspaceToScreen(
                adjusted.Left, adjusted.Top, adjusted.Right, adjusted.Bottom,
                monitor.Left, monitor.Top, workArea.Left, workArea.Top);
            return $"Windows adjusted the initial WINDOWPLACEMENT normal rectangle {FormatRect(normalScreen)} to {FormatRect(adjustedScreen)} " +
                $"within work area {workArea}; prepare a larger interactive desktop before running this scenario.";
        }
        return null;
    }

    private static string FormatRect((int Left, int Top, int Right, int Bottom) rectangle) =>
        $"({rectangle.Left},{rectangle.Top})-({rectangle.Right},{rectangle.Bottom})";

    public static bool SameNormalPosition(WindowPlacement first, WindowPlacement second)
    {
        return first.NormalPosition.Left == second.NormalPosition.Left &&
            first.NormalPosition.Top == second.NormalPosition.Top &&
            first.NormalPosition.Right == second.NormalPosition.Right &&
            first.NormalPosition.Bottom == second.NormalPosition.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPlacement
    {
        public int Length, Flags, ShowCommand;
        public System.Drawing.Point MinPosition, MaxPosition;
        public NativeRect NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    public static void Close(Process process, AutomationElement window)
    {
        if (!PostMessage(new nint(window.Current.NativeWindowHandle), 0x0010, 0, 0)) // WM_CLOSE
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not request a normal window close.");
        if (!process.WaitForExit(12000)) throw new TimeoutException($"PID {process.Id} did not exit normally.");
        if (process.ExitCode != 0) throw new InvalidOperationException($"PID {process.Id} exited with {process.ExitCode}.");
    }

    public static bool WindowVisible(int handle) => IsWindowVisible(handle);

    public void Kill(Process process)
    {
        if (process.HasExited) return;
        process.Kill(entireProcessTree: true);
        if (!process.WaitForExit(10000)) throw new TimeoutException($"PID {process.Id} did not terminate.");
        Trace($"Terminated PID {process.Id}");
    }

    public void Capture()
    {
        foreach (var process in _processes)
        {
            try
            {
                if (process.HasExited) continue;
                var windows = Windows(process).ToArray();
                if (windows.Length == 0)
                {
                    process.Refresh();
                    Trace($"PID {process.Id} alive with 0 visible windows (MainWindowHandle={process.MainWindowHandle}, MainWindowTitle='{process.MainWindowTitle}')");
                }
                var pickers = windows.Where(w => w.Current.ClassName == "#32770" && w.FindFirst(Descendants,
                    new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                        new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "1152")))) is not null).ToArray();
                foreach (var window in windows)
                {
                    int handle = window.Current.NativeWindowHandle;
                    Trace($"PID {process.Id} window {window.Current.Name} [{window.Current.ClassName}] HWND {handle}");
                    // The shell picker can show filenames outside the fixture, including in its owner's automation tree.
                    if (pickers.Contains(window)) continue;
                    if (pickers.Length == 0)
                    {
                        var tree = window.FindAll(Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                            .Take(500).Select(e => $"{e.Current.ControlType.ProgrammaticName} {e.Current.AutomationId} {e.Current.Name}");
                        File.WriteAllLines(Path.Combine(artifacts, $"window-{handle}.txt"), tree);
                    }
                    CaptureWindow(window, handle);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private void CaptureWindow(AutomationElement window, int handle)
    {
        var bounds = window.Current.BoundingRectangle;
        if (handle == 0 || bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return;
        using var image = new Bitmap((int)bounds.Width, (int)bounds.Height);
        using var graphics = Graphics.FromImage(image);
        nint dc = graphics.GetHdc();
        bool captured;
        try { captured = PrintWindow(handle, dc, 2); }
        finally { graphics.ReleaseHdc(dc); }
        if (captured) image.Save(Path.Combine(artifacts, $"window-{handle}.png"), System.Drawing.Imaging.ImageFormat.Png);
        else Trace($"PrintWindow failed for HWND {handle}.");
    }

    public void Dispose()
    {
        List<Exception> errors = [];
        foreach (Process process in _processes.AsEnumerable().Reverse())
        {
            try { Kill(process); }
            catch (Exception e) { errors.Add(e); }
            finally { process.Dispose(); }
        }
        _job.Dispose();
        if (errors.Count > 0) throw new AggregateException("Failed to terminate test processes.", errors);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private delegate bool WindowCallback(nint handle, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint handle, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint handle, ref WindowPlacement placement);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint handle, nint deviceContext, uint flags);

    // INPUT includes a MOUSEINPUT-sized union even when the event is keyboard-only.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

}
