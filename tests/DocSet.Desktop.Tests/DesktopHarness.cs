using System.IO;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop.Tests;

/// <summary>Оболочка DocSet на временной рабочей области (без окна). Новый экземпляр = «перезапуск программы».</summary>
internal sealed class DesktopHarness : IDisposable
{
    private readonly bool _ownsRoot;

    public DesktopHarness(string? root = null, string? profilePath = null)
    {
        _ownsRoot = root is null;
        Root = root ?? Path.Combine(Path.GetTempPath(), "docset-desktop-tests-" + Guid.NewGuid().ToString("N"));
        UiSettings.Current = new UiSettings(profilePath ?? Path.Combine(Root, "ui-settings.json"));
        Acts = new ActsViewModel { SuppressDialogs = true };
        Shell = new ShellViewModel(new FileSystemObjectWorkspace(Root), new AosrDocumentRenderer(), Acts, new RegistryRenderer(),
            Path.Combine(AppContext.BaseDirectory, "Templates"), UiSettings.Current.SetWorkspaceRoot);
        ActsSurface = new FakeSurface(Acts);
        Acts.AttachSurface(ActsSurface);
    }

    public string Root { get; }

    public ActsViewModel Acts { get; }

    public ShellViewModel Shell { get; }

    public FakeSurface ActsSurface { get; }

    public void OpenRecent() => Shell.OpenRecentCommand.Execute(Xunit.Assert.Single(Shell.Recent));

    /// <summary>Тестовая поверхность для таблицы раздела (как DataGrid: смена строки → модель).</summary>
    public static FakeSurface Attach(IGridViewModel vm)
    {
        var surface = new FakeSurface(vm);
        vm.AttachSurface(surface);
        return surface;
    }

    public void Dispose()
    {
        Shell.Dispose();
        if (_ownsRoot)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Выполнить тест в STA-потоке с диспетчером WPF (модели представления создают таймеры диспетчера).</summary>
    public static void Sta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}

/// <summary>
/// Поверхность таблицы без окна: выделение задаёт тест; FocusCell, как DataGrid, сообщает модели о смене строки.
/// </summary>
internal sealed class FakeSurface(IGridViewModel vm) : IGridSurface
{
    public IGridRow? Current { get; private set; }

    public List<IGridRow> Selected { get; } = [];

    public void CommitEdit()
    {
    }

    public GridSelectionSnapshot CaptureSelection()
    {
        var view = vm.RowsView.Cast<IGridRow>().ToList();
        var selected = Selected.Count > 0 ? Selected.ToList() : Current is null ? [] : [Current];
        return new GridSelectionSnapshot(view, vm.Columns.All.Select(c => c.Key).ToList(), [], selected, Current, vm.Columns.All[0].Key);
    }

    public void ShowSort(IReadOnlyList<ColumnSort> keys)
    {
    }

    public void FocusCell(IGridRow row, string columnKey)
    {
        Selected.Clear();
        if (!ReferenceEquals(Current, row))
        {
            Current = row;
            vm.OnCurrentRowChanged(row);
        }
    }

    /// <summary>Как DataGrid при сбросе представления/переходе фокуса: «текущей строки нет».</summary>
    public void ReportNoRow()
    {
        Current = null;
        vm.OnCurrentRowChanged(null);
    }
}
