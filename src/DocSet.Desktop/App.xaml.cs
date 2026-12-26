using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using DocSet.Desktop.Bench;
using DocSet.Desktop.Resources;
using DocSet.Application.AI;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop;

/// <summary>
/// Точка сборки (composition root): рабочая область и SQLite — Infrastructure, рендерер DOCX — Documents,
/// сценарии — Application, экран — Desktop. Ключи запуска:
/// --workspace &lt;папка&gt; — временный выбор рабочей области для этого процесса;
/// --bench … — замеры таблицы Фазы 1A на тестовых строках;
/// --slice-bench … — сценарий и замеры vertical slice АОСР (Фаза 1C) и рабочего контура (Фаза 1D).
/// </summary>
public partial class App : System.Windows.Application
{
    private BenchOptions? _bench;
    private SliceBenchOptions? _sliceBench;
    private Appearance? _appearance;
    private AiProfileStore? _aiStore;
    private IAiRequestDispatcher? _aiDispatcher;

    internal AiProfileStore AiStore => _aiStore ??= new AiProfileStore();
    internal IAiAccess AiAccess => AiStore;
    internal IAiRequestDispatcher AiDispatcher =>
        _aiDispatcher ??= new AiRequestDispatcher(AiStore, AiStore.CreateDispatcherTransport());

    internal Func<Recognition.CloudProfileStore, bool, Infrastructure.Recognition.CloudVisionHttp>? RecognitionTransportFactory { get; init; }
    internal Func<string, FileSystemObjectWorkspace>? WorkspaceFactory { get; init; }

    internal void ApplyAppearance() => _appearance?.Apply();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.FirstOrDefault() == "--upgrade-workspace")
        {
            Shutdown(UpgradeWorkspace(e.Args));
            return;
        }

        if (e.Args.FirstOrDefault() is "--backup-workspace" or "--restore-workspace")
        {
            Shutdown(RecoverWorkspace(e.Args));
            return;
        }

        if (e.Args.FirstOrDefault() is "--ocr-benchmark" or "--j2-benchmark" or "--page-selection-benchmark")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunRecognitionBenchmark(e.Args);
            return;
        }

        var culture = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Горизонтальный жест тачпада, горизонтальное колесо мыши и Shift + колесо — во всех таблицах всех окон.
        Views.HorizontalScrolling.Register();

        DateTime processStart = Process.GetCurrentProcess().StartTime;
        _bench = BenchOptions.Parse(e.Args);
        _sliceBench = SliceBenchOptions.Parse(e.Args);
        string? explicitWorkspace = WorkspaceArgument(e.Args);
        Views.Dialogs.IsolateFileDialogs(explicitWorkspace ?? _sliceBench?.Workspace);
        if (_sliceBench is not null)
            UiSettings.Current = new UiSettings(System.IO.Path.Combine(_sliceBench.Workspace, "ui-settings.json"));
        else if (_bench is not null)
            UiSettings.Current = new UiSettings(_bench.OutputPath + ".ui-settings.json");
        else if (explicitWorkspace is not null)
            UiSettings.Current = new UiSettings(System.IO.Path.Combine(explicitWorkspace, "ui-settings.json"));
        else if (Updates.ReleaseUpdates.IsTestInstallation)
            UiSettings.Current = new UiSettings(Updates.ReleaseUpdates.TestSettingsPath);
        if (Updates.ReleaseUpdates.IsTestInstallation && Environment.GetEnvironmentVariable("DOCSET_AI_PROFILE_DIR") is null)
            Environment.SetEnvironmentVariable("DOCSET_AI_PROFILE_DIR", System.IO.Path.Combine(Updates.ReleaseUpdates.TestDataRoot, "AI"));
        _appearance = new Appearance(this);

        bool standardLaunch = explicitWorkspace is null && _sliceBench is null;
        string? root = null;
        if (_bench is null)
        {
            bool testInstallation = Updates.ReleaseUpdates.IsTestInstallation;
            string legacyRoot = testInstallation ? System.IO.Path.Combine(Updates.ReleaseUpdates.TestDataRoot, "Workspace")
                : FileSystemObjectWorkspace.LegacyDefaultRoot;
            root = WorkspaceStartup.Resolve(explicitWorkspace ?? _sliceBench?.Workspace, UiSettings.Current.WorkspaceRoot, legacyRoot);
            if (root is null)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                root = Views.WorkspaceSetupDialog.Show(null, testInstallation ? legacyRoot : FileSystemObjectWorkspace.SuggestedLocalRoot,
                    folder => { UiSettings.Current.SetWorkspaceRoot(folder); return true; });
                if (root is null)
                {
                    Shutdown();
                    return;
                }
            }
        }

        var acts = new ActsViewModel();
        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        if (_bench is not null)
        {
            // Замеры таблицы Фазы 1A: тестовые строки в памяти, без объекта и БД.
            window.ActsView.DataContext = acts;
            window.ShowBenchTable();
            window.Width = _bench.WindowWidth;
            window.Height = _bench.WindowHeight;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var runner = new BenchRunner(window, acts, _bench, processStart);
            window.ContentRendered += async (_, _) => await runner.RunAsync();
        }
        else if (root is not null)
        {
            if (Updates.ReleaseUpdates.IsInstallationPath(root))
            {
                MessageBox.Show("Рабочая папка находится в каталоге установки. Перенесите её за пределы каталога программы и запустите DocSet с ключом --workspace для проверки.", "DocSet");
                Shutdown(1);
                return;
            }
            string templates = System.IO.Path.Combine(AppContext.BaseDirectory, "Templates");
            var shell = new ShellViewModel(WorkspaceFactory?.Invoke(root) ?? new FileSystemObjectWorkspace(root), new AosrDocumentRenderer(), acts,
                new RegistryRenderer(), templates, standardLaunch ? UiSettings.Current.SetWorkspaceRoot : null);
            window.DataContext = shell;
            if (standardLaunch || Updates.ReleaseUpdates.IsTestInstallation)
                window.Loaded += async (_, _) => await window.CheckForUpdatesAsync(interactive: false);
            if (_sliceBench is not null)
            {
                acts.SuppressDialogs = true;
                var runner = new SliceBenchRunner(window, shell, _sliceBench, processStart);
                window.ContentRendered += async (_, _) => await runner.RunAsync();
            }
            else
            {
                window.ContentRendered += (_, _) =>
                {
                    double ms = (DateTime.Now - processStart).TotalMilliseconds;
                    acts.StartupInfo = string.Create(culture, $"Запуск: {ms:0} мс");
                };
            }
        }

        // Окно по умолчанию 1440×860 DIP; на меньшем экране (например, 1280×720 при масштабе 150 %)
        // оно не помещается — тогда открываем развёрнутым.
        var area = SystemParameters.WorkArea;
        if (window.Width > area.Width || window.Height > area.Height)
        {
            window.WindowState = WindowState.Maximized;
        }

        window.Show();
    }

    private async void RunRecognitionBenchmark(string[] args) =>
        Shutdown(args[0] switch
        {
            "--j2-benchmark" => await Recognition.CloudRecognitionBenchmark.RunAsync(args),
            "--page-selection-benchmark" => await Recognition.PageSelectionBenchmark.RunAsync(args),
            _ => await Recognition.RecognitionBenchmark.RunAsync(args)
        });

    private static int UpgradeWorkspace(string[] args)
    {
        try
        {
            if (args.Length != 3)
                throw new ArgumentException("Укажите исходную и новую папки: --upgrade-workspace \"исходная папка\" \"новая папка\".");
            WorkspaceUpgrade.CreateUpgradedCopy(args[1], args[2]);
            MessageBox.Show("Копия рабочей области готова. Выберите её в DocSet.\n\n" + args[2],
                "DocSet — обновление копии", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or
                                   ArgumentException or NotSupportedException or System.Data.Common.DbException)
        {
            MessageBox.Show("Копия не подготовлена.\n\n" + ex.Message, "DocSet — обновление копии",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    private static int RecoverWorkspace(string[] args)
    {
        const string title = "DocSet — резервирование и восстановление";
        try
        {
            var service = Desktop.MainWindow.RecoveryService();
            var manifest = args switch
            {
                ["--backup-workspace", var source, var target] => service.Create(source, target),
                ["--backup-workspace", var source, var target, "--include-external"] =>
                    service.Create(source, target, ExternalDatabaseBackup.Include),
                ["--backup-workspace", var source, var target, "--exclude-external"] =>
                    service.Create(source, target, ExternalDatabaseBackup.Exclude),
                ["--restore-workspace", var source, var target] => service.Restore(source, target),
                _ => throw new ArgumentException("Укажите команду, исходную и новую папки."),
            };
            MessageBox.Show((manifest.Complete ? "Проверенная копия готова." : "Готова неполная копия. Сверьте исключения в манифесте.")
                + "\n\n" + args[2], title, MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
        catch (Exception error) when (DocSet.Application.Objects.StorageRecovery.IsRecoveryError(error) ||
                                      error is System.IO.InvalidDataException or ArgumentException or FormatException or NotSupportedException)
        {
            MessageBox.Show(error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _appearance?.Dispose();
        base.OnExit(e);
    }

    private static string? WorkspaceArgument(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], "--workspace", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (_bench is not null)
        {
            BenchRunner.WriteCrash(_bench, e.Exception);
            e.Handled = true;
            Shutdown(2);
            return;
        }

        if (_sliceBench is not null)
        {
            SliceBenchRunner.WriteCrash(_sliceBench, e.Exception);
            e.Handled = true;
            Shutdown(2);
            return;
        }

        // Ошибка интерфейса не должна закрывать приложение с потерей данных в памяти.
        MessageBox.Show(e.Exception.ToString(), "DocSet — непредвиденная ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
