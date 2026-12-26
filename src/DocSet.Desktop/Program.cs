using System.IO;
using System.Security.Principal;
using System.Windows;
using DocSet.Desktop.Updates;
using Velopack;

namespace DocSet.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main()
    {
        // Installer hooks must run before WPF, settings or workspace initialization.
        bool restarted = false;
        VelopackApp.Build().SetAutoApplyOnStartup(false).OnRestarted(_ => restarted = true).Run();

        using var user = WindowsIdentity.GetCurrent();
        string? appId = new UpdateManager(ReleaseUpdates.Repository).AppId;
        using var instance = appId is null ? null :
            new Mutex(initiallyOwned: false, $@"Global\DocSet.Installation.{appId}.{user.User}");
        try
        {
            if (instance is not null && (!OwnsInstance(instance) || ReleaseUpdates.IsApplyingUpdate(restarted)))
            {
                MessageBox.Show("DocSet уже открыт или выполняется обновление.", "DocSet");
                return 1;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Не удалось проверить состояние обновления. Проверьте доступ к каталогу установки DocSet.", "DocSet");
            return 1;
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static bool OwnsInstance(Mutex instance)
    {
        try { return instance.WaitOne(TimeSpan.Zero); }
        catch (AbandonedMutexException) { return true; }
    }
}
