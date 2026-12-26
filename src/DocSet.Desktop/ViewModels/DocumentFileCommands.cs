using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using DocSet.Application.Objects;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.Views;

namespace DocSet.Desktop.ViewModels;

public sealed class DocumentFileCommands
{
    public DocumentFileCommands(Func<bool> hasFile, Func<DocumentFileStatus?> inspect, Action<string> report,
        Func<string, string?>? export = null, Func<System.Windows.Window?>? owner = null,
        Func<DocumentFileStatus, string>? openCopy = null, Func<(bool Applies, string? Path)>? readablePath = null)
    {
        RelayCommand Command(Action<DocumentFileStatus> run, Action<string> useReadable) => new(() =>
        {
            try
            {
                if (readablePath?.Invoke() is { Applies: true } readable)
                {
                    if (readable.Path is { } path) useReadable(path);
                    return;
                }
                var file = inspect();
                if (file?.Path is null) { report(file?.Text ?? "Нет файла"); return; }
                run(file);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or COMException or InvalidOperationException)
            {
                report(ex.Message);
            }
        }, hasFile);

        Open = Command(file =>
        {
            if (!file.Available) { report(file.Text); return; }
            LaunchFile(openCopy?.Invoke(file) ?? file.Path!);
        }, LaunchFile);
        Reveal = Command(file =>
        {
            if (!File.Exists(file.Path)) { report(file.Text); return; }
            RevealFile(file.Path!);
        }, RevealFile);
        void Copy(string path) { ClipboardAccess.SetText(path); report("Путь скопирован"); }
        CopyPath = Command(file => Copy(file.Path!), Copy);
        Export = new RelayCommand(() =>
        {
            try
            {
                if (Dialogs.PickFolder(owner?.Invoke() ?? System.Windows.Application.Current?.MainWindow, "Папка экспорта файла") is not { } folder) return;
                if (export?.Invoke(folder) is { } target) report("Файл экспортирован: " + target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                report(ex.Message);
            }
        }, () => export is not null && hasFile());
    }

    private static void LaunchFile(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private static void RevealFile(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });

    public RelayCommand Open { get; }
    public RelayCommand Reveal { get; }
    public RelayCommand CopyPath { get; }
    public RelayCommand Export { get; }

    public void Refresh()
    {
        Open.RaiseCanExecuteChanged();
        Reveal.RaiseCanExecuteChanged();
        CopyPath.RaiseCanExecuteChanged();
        Export.RaiseCanExecuteChanged();
    }
}
