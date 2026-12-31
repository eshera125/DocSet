using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Library;
using DocSet.Desktop.Controls;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>Контекстный инспектор материала с 6 сворачиваемыми секциями и быстрым переходом (H.3.3 §3).</summary>
public partial class MaterialInspectorView : UserControl
{
    public MaterialInspectorView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
    }

    public event EventHandler? AddDocumentRequested;
    public event EventHandler? AttachFileRequested;
    public event EventHandler? OpenDocumentsTableRequested;
    public event EventHandler? EditDatesRequested;
    public event EventHandler? RecognizeDocumentRequested;
    public event EventHandler? RecognitionHistoryRequested;
    public event EventHandler? UpdateSnapshotRequested;
    public event EventHandler? PublishToLibraryRequested;
    public event EventHandler? OpenLibraryCardRequested;

    /// <summary>Подтвердить незавершённый ввод в активном текстовом поле инспектора перед переключением контекста.</summary>
    public void CommitFocusedInput()
    {
        if (Keyboard.FocusedElement is TextBox { IsReadOnly: false } box &&
            ExcelGridController.FindAncestor<MaterialInspectorView>(box) == this)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }

    public void JumpToSection(MaterialInspectorSectionId sectionId)
    {
        if (DataContext is MaterialInspectorViewModel vm)
            vm.ExpandSection(sectionId);

        CollapsibleSection? target = sectionId switch
        {
            MaterialInspectorSectionId.General => SectionGeneral,
            MaterialInspectorSectionId.Documents => SectionDocuments,
            MaterialInspectorSectionId.LinkedActs => SectionLinkedActs,
            MaterialInspectorSectionId.Origin => SectionOrigin,
            MaterialInspectorSectionId.Recognition => SectionRecognition,
            MaterialInspectorSectionId.Issues => SectionIssues,
            _ => null,
        };

        if (target is null) return;
        Dispatcher.BeginInvoke(() => target.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void OnOutlineJump(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: MaterialInspectorSectionId id })
            JumpToSection(id);
    }

    private void OnDocumentCardClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MaterialInspectorDocumentItem item } &&
            DataContext is MaterialInspectorViewModel vm)
        {
            vm.SelectDocumentCommand.Execute(item);
        }
    }

    private void OnIssueClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MaterialInspectorIssueItem item } &&
            DataContext is MaterialInspectorViewModel vm)
        {
            vm.SelectIssueDocumentCommand.Execute(item);
        }
    }

    private void OnAddDocument(object sender, RoutedEventArgs e) => AddDocumentRequested?.Invoke(this, EventArgs.Empty);
    private void OnAttachFile(object sender, RoutedEventArgs e) => AttachFileRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenDocumentsTable(object sender, RoutedEventArgs e) => OpenDocumentsTableRequested?.Invoke(this, EventArgs.Empty);
    private void OnEditDates(object sender, RoutedEventArgs e) => EditDatesRequested?.Invoke(this, EventArgs.Empty);
    private void OnRecognizeDocument(object sender, RoutedEventArgs e) => RecognizeDocumentRequested?.Invoke(this, EventArgs.Empty);
    private void OnRecognitionHistory(object sender, RoutedEventArgs e) => RecognitionHistoryRequested?.Invoke(this, EventArgs.Empty);
    private void OnUpdateSnapshot(object sender, RoutedEventArgs e) => UpdateSnapshotRequested?.Invoke(this, EventArgs.Empty);
    private void OnPublishToLibrary(object sender, RoutedEventArgs e) => PublishToLibraryRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenLibraryCard(object sender, RoutedEventArgs e) => OpenLibraryCardRequested?.Invoke(this, EventArgs.Empty);
}
