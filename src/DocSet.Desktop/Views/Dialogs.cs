using System.Windows;
using System.Windows.Input;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;

namespace DocSet.Desktop.Views;

/// <summary>Стандартные диалоги Windows (выбор файла и папки, подтверждение) и индикатор ожидания.</summary>
public static class Dialogs
{
    private static string? _workspace;
    private static Guid _workspaceDialogs;

    internal static void IsolateFileDialogs(string? workspace)
    {
        _workspace = workspace;
        if (workspace is null) return;
        var digest = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(workspace).ToUpperInvariant()));
        _workspaceDialogs = new Guid(digest.AsSpan(0, 16));
    }

    private static void ApplyWorkspace(CommonItemDialog dialog)
    {
        if (_workspace is null) return;
        dialog.ClientGuid = _workspaceDialogs;
        if (string.IsNullOrEmpty(dialog.InitialDirectory) && Directory.Exists(_workspace))
            dialog.InitialDirectory = _workspace;
    }

    internal static void FitToWorkArea(Window window)
    {
        void Fit()
        {
            nint handle = new WindowInteropHelper(window).Handle;
            if (handle == 0) return;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            uint dpi = GetDpiForWindow(handle);
            if (dpi == 0 || !GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return;
            window.MaxWidth = Math.Max(window.MinWidth, (info.Work.Right - info.Work.Left) * 96.0 / dpi - 16);
            window.MaxHeight = Math.Max(window.MinHeight, (info.Work.Bottom - info.Work.Top) * 96.0 / dpi - 16);
        }

        window.SourceInitialized += (_, _) => Fit();
        window.DpiChanged += (_, _) => { window.Dispatcher.InvokeAsync(Fit); };
        window.LocationChanged += (_, _) => Fit();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    public static string? PickFile(Window? owner, string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Документы (*.pdf;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.doc;*.docx;*.xls;*.xlsx;*.xlsm;*.dwg)|*.pdf;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.doc;*.docx;*.xls;*.xlsx;*.xlsm;*.dwg|Все файлы (*.*)|*.*",
            CheckFileExists = true,
        };
        ApplyWorkspace(dialog);
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public static string? PickFolder(Window? owner, string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        ApplyWorkspace(dialog);
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public static bool Confirm(Window? owner, string message)
        => MessageBox.Show(owner!, message, "DocSet", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    /// <summary>Курсор ожидания на время длительной операции.</summary>
    public static IDisposable Busy()
    {
        Mouse.OverrideCursor = Cursors.Wait;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => Mouse.OverrideCursor = null;
    }
}
