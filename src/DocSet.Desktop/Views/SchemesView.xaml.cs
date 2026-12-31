using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Application.Library;
using DocSet.Desktop.Controls;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Library;

namespace DocSet.Desktop.Views;

/// <summary>Раздел «Схемы». UI-техника таблицы — в <see cref="ExcelGridController"/>, логика — в SchemesViewModel и Application.</summary>
public partial class SchemesView : UserControl
{
    public SchemesView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        Table = new ExcelGridController(SchemesGrid);
        Table.OpenCell = (row, key) =>
        {
            if (key != DocSet.Application.Library.SchemeColumnKeys.File || DataContext is not SchemesViewModel vm)
                return false;
            vm.OnCurrentRowChanged(row);
            if (!vm.OpenFileCommand.CanExecute(null)) return false;
            vm.OpenFileCommand.Execute(null);
            return true;
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SchemesViewModel previous)
            {
                previous.FindBarRequested -= OnFindBarRequested;
                previous.ConfirmReplace = null;
                previous.NotifyReplaceRejected = null;
            }
            if (e.NewValue is SchemesViewModel vm)
            {
                vm.FindBarRequested += OnFindBarRequested;
                vm.ConfirmReplace = (title, message) => MessageBox.Show(Window.GetWindow(this), message, title,
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
                vm.NotifyReplaceRejected = (title, message) => MessageBox.Show(Window.GetWindow(this), message, title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Table.Attach(vm, "schemes");
                vm.PickFile = () => Dialogs.PickFile(Window.GetWindow(this), "Файл исполнительной схемы");
                vm.ConfirmDeleteLinked = message => MessageBox.Show(Window.GetWindow(this), message, "DocSet",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
            }
        };
    }

    /// <summary>Таблица схем (для сценариев и снимков экрана).</summary>
    internal ExcelGridController Table { get; }

    private void OnFindBarRequested(object? sender, bool replace) =>
        Dispatcher.BeginInvoke(() => InlineFindBar.FocusQuery(), DispatcherPriority.Input);

    private void OnInlineFindClosedByEscape(object? sender, EventArgs e) => SchemesGrid.Focus();

    private void OnAddProtocol(object sender, RoutedEventArgs e) => AddDocument(SupportingDocumentKind.TestReport);
    private void OnAddOther(object sender, RoutedEventArgs e) => AddDocument(SupportingDocumentKind.Other);

    private void AddDocument(SupportingDocumentKind kind)
    {
        if (DataContext is not SchemesViewModel { Library: { } library }) return;
        Table.CommitEdit();
        var row = library.AddDocument(kind);
        Table.FocusCell(row, SchemeColumnKeys.Title);
    }

    private void OnLinkActs(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SchemesViewModel vm) return;
        var schemes = vm.SelectedSchemes();
        if (schemes.Count == 0 || vm.ActsForLinking.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "Выделите документы и добавьте на объект хотя бы один акт.");
            return;
        }
        var choices = vm.ActsForLinking.Select(row => new ActChoice(row, $"{row.FinalNumber} · {row.WorkName}")).ToArray();
        var list = new ListBox { ItemsSource = choices, DisplayMemberPath = nameof(ActChoice.Text), SelectionMode = SelectionMode.Extended };
        var ok = new Button { Content = "Связать", IsDefault = true, IsEnabled = false, MinWidth = 100 };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 100 };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        cancel.SetResourceReference(StyleProperty, "ToolbarButton");
        const string title = "Связать документы с актами";
        var window = DialogShell.CreateWindow(Window.GetWindow(this), title, 550, 440);
        window.Content = DialogShell.BuildLayout(title, $"Выбрано документов: {schemes.Count}. Выберите акты с Ctrl или Shift.", list, [cancel, ok]);
        list.SelectionChanged += (_, _) => ok.IsEnabled = list.SelectedItems.Count > 0;
        ok.Click += (_, _) => window.DialogResult = true;
        if (window.ShowDialog() == true)
            vm.LinkSelectedSchemes(list.SelectedItems.OfType<ActChoice>().Select(choice => choice.Row).ToArray(), schemes);
    }

    private sealed record ActChoice(ActRow Row, string Text);

    private void OnCalendarSelectedDatesChanged(object? sender, SelectionChangedEventArgs e) => ExcelGridController.OnCalendarSelectedDatesChanged(sender);
}
