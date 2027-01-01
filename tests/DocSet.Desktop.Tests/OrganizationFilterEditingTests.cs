using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Grid;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Objects;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class OrganizationFilterEditingTests
{
    [Fact]
    public void Committed_name_survives_column_filter_and_row_recreation() => DesktopHarness.Sta(() =>
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.MergedDictionaries.Count == 0)
        {
            foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                });
        }

        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Synthetic object", "Synthetic address");
        harness.Shell.Section = ShellSection.Organizations;
        var vm = (RecordGridViewModel<Organization>)harness.Shell.Organizations!.Grid;
        vm.AddRow();
        var row = Assert.Single(vm.Table.Rows);
        row["Name"] = "Synthetic customer";
        var view = new RecordGridView { DataContext = vm, Width = 420 };
        var grid = (DataGrid)view.FindName("Grid");
        var window = new Window { Content = view, Width = 420, Height = 700, ShowInTaskbar = false };
        void Layout()
        {
            window.UpdateLayout();
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            window.UpdateLayout();
        }

        try
        {
            window.Show();
            Layout();
            var column = Assert.Single(grid.Columns, c => c.SortMemberPath == "Name");
            grid.CurrentCell = new DataGridCellInfo(row, column);
            grid.Focus();
            Assert.True(grid.BeginEdit());
            Layout();
            var editor = Assert.IsType<TextBox>(column.GetCellContent(row));
            editor.Focus();
            editor.Text = "Synthetic customer edited";
            PressEnter(editor);
            Layout();
            Assert.Equal("Synthetic customer edited", row.Item.Name);
            Assert.Equal("Synthetic customer edited", Assert.IsType<TextBlock>(column.GetCellContent(row)).Text);
            var rowContainer = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(row));
            Assert.Equal("Synthetic customer edited", Assert.IsType<TextBlock>(column.GetCellContent(rowContainer)).Text);

            var filter = Assert.IsType<TextFilter>(vm.Filters.ByColumn["Name"]);
            filter.Text = "absent synthetic organization";
            WaitForRowCount(grid, 0);
            Layout();
            Assert.Empty(vm.RowsView.Cast<object>());
            Assert.Single(vm.Table.Rows);
            Assert.Equal("Synthetic customer edited", row.Item.Name);
            Assert.Empty(grid.Items.Cast<object>());
            Assert.Null(grid.ItemContainerGenerator.ContainerFromItem(row));
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(0));
            filter.Clear();
            WaitForRowCount(grid, 1);
            Layout();
            Assert.Same(row, Assert.Single(vm.RowsView.Cast<object>()));
            Assert.Single(vm.Table.Rows);
            Assert.Equal("Synthetic customer edited", row.Item.Name);
            rowContainer = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(row));
            Assert.Equal("Synthetic customer edited", Assert.IsType<TextBlock>(column.GetCellContent(rowContainer)).Text);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    });

    private static void WaitForRowCount(DataGrid grid, int expectedCount)
    {
        var frame = new DispatcherFrame();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background, grid.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(20),
        };
        timer.Tick += (_, _) =>
        {
            if (grid.Items.Count == expectedCount || elapsed.Elapsed >= TimeSpan.FromSeconds(5))
                frame.Continue = false;
        };
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
        Assert.Equal(expectedCount, grid.Items.Count);
    }

    private static void PressEnter(FrameworkElement editor)
    {
        var source = PresentationSource.FromVisual(editor)
            ?? throw new InvalidOperationException("Editor is not attached to a presentation source.");
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter)
        {
            RoutedEvent = Keyboard.KeyDownEvent,
        });
    }
}
