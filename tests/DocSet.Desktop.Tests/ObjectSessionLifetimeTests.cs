using System.Runtime.CompilerServices;
using System.Windows.Threading;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

public sealed class ObjectSessionLifetimeTests
{
    [Fact]
    public void Repeated_object_close_releases_grids_and_working_catalog() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Синтетический объект", "Контроль подписок");
        var closed = new List<(string Name, WeakReference Reference)>();
        for (int cycle = 1; cycle <= 10; cycle++)
        {
            if (cycle > 1) harness.OpenRecent();
            closed.AddRange(TrackAndClose(harness));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var retained = closed.Where(item => item.Reference.IsAlive).GroupBy(item => item.Name)
            .Select(group => $"{group.Key}: {group.Count()}").ToArray();

        Assert.True(retained.Length == 0, $"Retained after 10 closes ({closed.Count} tracked): {string.Join(", ", retained)}");
        GC.KeepAlive(harness);
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Name, WeakReference Reference)[] TrackAndClose(DesktopHarness harness)
    {
        var shell = harness.Shell;
        (string Name, WeakReference Reference)[] tracked =
        [
            ("Design", new(shell.Design!.Grid)),
            ("Normative", new(shell.Normative!.Grid)),
            ("Organizations", new(shell.Organizations!.Grid)),
            ("Persons", new(shell.People!.Persons)),
            ("Assignments", new(shell.People!.Assignments)),
            ("Working catalog", new(harness.Acts.Data!)),
        ];
        shell.CloseObjectCommand.Execute(null);
        Assert.Null(harness.Acts.Session);
        return tracked;
    }
}
