using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using DocSet.Application.Library;
using DocumentPageGroup = DocSet.Application.Recognition.DocumentPageGroup;
using RequisiteRules = DocSet.Application.Recognition.RequisiteRules;
using DocSet.Desktop.Mvvm;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using Microsoft.Win32;

namespace DocSet.Desktop.Views;

/// <summary>
/// Раздел «Материалы» (H.3.3): 3 режима работы (реестр материалов + правый инспектор,
/// полноширинная таблица документов выбранного материала, общий реестр документов всех материалов объекта)
/// и выдвижной подбор из общей библиотеки. Логика — в MaterialsViewModel и ObjectData; здесь только диалоги и раскладка.
/// </summary>
public partial class MaterialsView : UserControl
{
    private const double SplitBreakpoint = 860;
    private bool _showInspector = true;
    private bool _narrowInspector;
    private bool _inspectorFullscreen;
    private bool _split;
    private double _appliedInspectorWidth;

    public MaterialsView()
    {
        InitializeComponent();
        _showInspector = !UiSettings.Current.InspectorCollapsed;
        MaterialInspectorPane.CloseCommand = new RelayCommand(() => OnInspectorClose(this, EventArgs.Empty));
        MaterialInspectorPane.ToggleFullscreenCommand = new RelayCommand(() => OnInspectorFullscreenToggle(this, EventArgs.Empty));
        SizeChanged += (_, _) => UpdateWorkspaceLayout();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => { if (IsVisible) UpdateWorkspaceLayout(); }));
        };
        PreviewKeyDown += OnMaterialsKeys;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MaterialsViewModel oldVm)
            {
                oldVm.PropertyChanged -= OnViewModelPropertyChanged;
                oldVm.CommitInspectorInput = null;
            }

            if (e.NewValue is MaterialsViewModel vm)
            {
                vm.PickFile = () => Dialogs.PickFile(Window.GetWindow(this), "Файл документа (PDF, скан, фото)");
                vm.ConfirmDelete = message => Dialogs.Confirm(Window.GetWindow(this), message);
                vm.ConfirmAction = message => Dialogs.Confirm(Window.GetWindow(this), message);
                vm.CommitInspectorInput = () => MaterialInspector.CommitFocusedInput();
                vm.PropertyChanged += OnViewModelPropertyChanged;
                MaterialInspector.DataContext = vm.Inspector;
                SyncInspectorSettings();
            }
        };
    }

    internal void SyncInspectorSettings()
    {
        _showInspector = !UiSettings.Current.InspectorCollapsed;
        _appliedInspectorWidth = 0;
        if (!_showInspector)
        {
            _inspectorFullscreen = false;
            _narrowInspector = false;
        }
        UpdateWorkspaceLayout();
    }

    internal void CommitFocusedInput()
    {
        MaterialInspector.CommitFocusedInput();
        (DataContext as MaterialsViewModel)?.CommitAllWorkspaceEdits();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MaterialsViewModel.IsSelectedDocumentsTableMode)
            or nameof(MaterialsViewModel.IsAllDocumentsMode)
            or nameof(MaterialsViewModel.IsLibraryMode)
            or nameof(MaterialsViewModel.ActiveMode))
        {
            UpdateWorkspaceLayout();
        }
    }

    private void OnMaterialsKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.Enter || e.SystemKey == Key.Enter))
        {
            if (DataContext is MaterialsViewModel { IsSelectedDocumentsTableMode: false })
            {
                OnInspectorSwitch(sender, e);
                e.Handled = true;
            }
        }
    }

    internal bool IsInspectorVisible => MaterialInspectorPane.IsVisible;

    private void OnInspectorSwitch(object sender, RoutedEventArgs e) => ToggleInspector();

    internal void ToggleInspector()
    {
        CommitFocusedInput();
        if (_inspectorFullscreen)
        {
            _inspectorFullscreen = false;
            if (ActualWidth < SplitBreakpoint) _narrowInspector = false;
        }
        else if (ActualWidth >= SplitBreakpoint)
        {
            _showInspector = !_showInspector;
            UiSettings.Current.InspectorCollapsed = !_showInspector;
        }
        else
        {
            _narrowInspector = !_narrowInspector;
        }

        UpdateWorkspaceLayout();
    }

    private void OnInspectorClose(object? sender, EventArgs e)
    {
        CommitFocusedInput();
        _inspectorFullscreen = false;
        if (ActualWidth >= SplitBreakpoint)
        {
            _showInspector = false;
            UiSettings.Current.InspectorCollapsed = true;
        }
        else
        {
            _narrowInspector = false;
        }
        UpdateWorkspaceLayout();
    }

    private void OnInspectorFullscreenToggle(object? sender, EventArgs e)
    {
        CommitFocusedInput();
        _inspectorFullscreen = !_inspectorFullscreen;
        UpdateWorkspaceLayout();
    }

    private void OnInspectorDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_split && !_inspectorFullscreen && InspectorColumn.ActualWidth >= UiSettings.MinInspectorWidth)
        {
            double normalized = UiSettings.NormalizeInspectorWidth(InspectorColumn.ActualWidth);
            UiSettings.Current.InspectorWidth = normalized;
            _appliedInspectorWidth = normalized;
        }
    }

    private void UpdateWorkspaceLayout()
    {
        if (LibraryPicker is null || MaterialInspectorPane is null) return;

        bool narrowPicker = ActualWidth > 0 && ActualWidth < 900;
        bool takePicker = narrowPicker && LibraryPanelToggle.IsChecked == true;
        Grid.SetColumn(LibraryPicker, narrowPicker ? 0 : 1);
        Grid.SetColumnSpan(LibraryPicker, narrowPicker ? 2 : 1);
        LibraryPicker.Width = narrowPicker ? double.NaN : 320;
        LibraryPicker.Margin = narrowPicker ? new Thickness(0) : new Thickness(10, 0, 0, 0);
        TablesArea.Visibility = takePicker ? Visibility.Collapsed : Visibility.Visible;

        bool documentsFullWidth = DataContext is MaterialsViewModel { IsSelectedDocumentsTableMode: true };
        if (documentsFullWidth)
        {
            _split = false;
            MainAreaColumn.Width = new GridLength(1, GridUnitType.Star);
            TablesAndPickerGrid.Visibility = Visibility.Visible;
            InspectorColumn.Width = new GridLength(0);
            InspectorColumn.MinWidth = 0;
            InspectorSplitter.Visibility = Visibility.Collapsed;
            MaterialInspectorPane.Visibility = Visibility.Collapsed;
            return;
        }

        bool narrow = ActualWidth > 0 && ActualWidth < SplitBreakpoint;
        bool showInspector = narrow ? _narrowInspector : _showInspector;
        if (!showInspector)
        {
            _split = false;
            _inspectorFullscreen = false;
            MainAreaColumn.Width = new GridLength(1, GridUnitType.Star);
            TablesAndPickerGrid.Visibility = Visibility.Visible;
            InspectorColumn.Width = new GridLength(0);
            InspectorColumn.MinWidth = 0;
            InspectorSplitter.Visibility = Visibility.Collapsed;
            MaterialInspectorPane.Visibility = Visibility.Collapsed;
            InspectorSwitch.Content = "Инспектор";
            return;
        }

        bool full = _inspectorFullscreen || narrow;
        MaterialInspectorPane.IsFullscreen = full;
        InspectorSwitch.Content = full ? "К таблице" : "Скрыть инспектор";
        if (full)
        {
            _split = false;
            TablesAndPickerGrid.Visibility = Visibility.Collapsed;
            MainAreaColumn.Width = new GridLength(0);
            InspectorColumn.MinWidth = 0;
            InspectorColumn.Width = new GridLength(1, GridUnitType.Star);
            InspectorSplitter.Visibility = Visibility.Collapsed;
            MaterialInspectorPane.Visibility = Visibility.Visible;
        }
        else
        {
            _split = true;
            double desired = UiSettings.Current.InspectorWidth;
            double maxAllowed = ActualWidth > 420 ? Math.Max(UiSettings.MinInspectorWidth, ActualWidth * 0.56) : UiSettings.DefaultInspectorWidth;
            double target = Math.Min(desired, maxAllowed);
            MainAreaColumn.Width = new GridLength(1, GridUnitType.Star);
            TablesAndPickerGrid.Visibility = Visibility.Visible;
            InspectorColumn.MinWidth = UiSettings.MinInspectorWidth;
            if (Math.Abs(_appliedInspectorWidth - target) > 0.5 || !InspectorColumn.Width.IsAbsolute ||
                Math.Abs(InspectorColumn.Width.Value - target) > 0.5)
            {
                InspectorColumn.Width = new GridLength(target);
                _appliedInspectorWidth = target;
            }
            InspectorSplitter.Visibility = Visibility.Visible;
            MaterialInspectorPane.Visibility = Visibility.Visible;
        }
    }

    private void OnPickerChanged(object sender, RoutedEventArgs e) => UpdateWorkspaceLayout();

    private void OnClosePicker(object sender, RoutedEventArgs e) => LibraryPanelToggle.IsChecked = false;

    private void OnOpenButtonMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            button.Tag = DataContext;
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnOpenDocumentsTableFromInspector(object? sender, EventArgs e)
    {
        if (DataContext is MaterialsViewModel vm && vm.OpenSelectedDocumentsTableCommand.CanExecute(null))
            vm.OpenSelectedDocumentsTableCommand.Execute(null);
    }

    private void OnOpenLibraryCardFromInspector(object? sender, EventArgs e)
    {
        if (DataContext is MaterialsViewModel vm && vm.EditCardCommand.CanExecute(null))
            vm.EditCardCommand.Execute(null);
    }

    private void OnOpenMaterialFolder(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaterialsViewModel { MaterialFolderSession: { } session } vm) return;
        if (vm.MaterialFolderSelection is not { } id)
        {
            MessageBox.Show(Window.GetWindow(this), "Выберите материал, папку которого нужно открыть.", "Папка материала");
            return;
        }
        vm.CommitMaterialFolderEdits();
        MaterialFolderDialog.OpenFolder(Window.GetWindow(this), session, vm.IsLibraryMode, id, vm.MaterialFolderData);
    }

    private void OnMaterialFolders(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaterialsViewModel { MaterialFolderSession: { } session } vm)
        {
            vm.CommitMaterialFolderEdits();
            MaterialFolderDialog.Show(Window.GetWindow(this), session, vm.IsLibraryMode, vm.MaterialFolderSelection, vm.MaterialFolderData);
        }
    }

    internal Func<string[]>? PickAttachmentFiles { get; set; }

    private async void OnAttachMaterialFile(object? sender, EventArgs e) => await AttachMaterialFileAsync();

    internal async Task AttachMaterialFileAsync(
        Recognition.CloudProfileStore? profileStore = null,
        DocSet.Application.Recognition.IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null)
    {
        if (DataContext is not MaterialsViewModel { CanAttachMaterialFile: true } vm) return;
        string[] files;
        if (PickAttachmentFiles is { } pick)
        {
            files = pick();
        }
        else
        {
            if (Window.GetWindow(this) is not { } owner) return;
            var picker = new OpenFileDialog
            {
                Title = "Прикрепить документы материала",
                Filter = "PDF, JPEG, PNG (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png",
                CheckFileExists = true,
                Multiselect = true
            };
            if (picker.ShowDialog(owner) != true || picker.FileNames.Length == 0) return;
            files = picker.FileNames;
        }
        if (files.Length == 0) return;
        await vm.AttachFilesFromPickerAsync(files, profileStore, provider, preparer);
    }

    private async void OnAttachmentReportRowAction(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MaterialAttachmentReportRowViewModel item })
            return;
        await ExecuteAttachmentReportRowActionAsync(item, sender, e);
    }

    internal async Task ExecuteAttachmentReportRowActionAsync(
        MaterialAttachmentReportRowViewModel item,
        object? sender = null,
        RoutedEventArgs? e = null,
        Recognition.CloudProfileStore? profileStore = null,
        DocSet.Application.Recognition.IAutomaticVisionProvider? provider = null,
        IMaterialPdfPreparer? preparer = null)
    {
        if (DataContext is not MaterialsViewModel vm)
            return;

        if (item.Row.AvailableAction is MaterialRowAction.OpenHistory or MaterialRowAction.RetryPreparation)
        {
            Func<Task> action = item.Row.AvailableAction == MaterialRowAction.OpenHistory
                ? () =>
                {
                    OnRecognitionHistory(sender ?? this, e ?? EventArgs.Empty);
                    return Task.CompletedTask;
                }
                : () => AttachMaterialFileAsync(profileStore, provider, preparer);
            await ExecuteTargetScopedAttachmentActionAsync(vm, item, action);
            return;
        }

        if (item.Row.DocumentId is { } docId)
            vm.SelectDocumentByIdInActiveTable(docId);

        Guid? reportBatchId = item.BatchId ?? vm.LastAttachmentReport?.BatchId;

        switch (item.Row.AvailableAction)
        {
            case MaterialRowAction.ViewDuplicate:
                break;
            case MaterialRowAction.SaveAndApply:
                if (item.Row.JobId is { } saveJobId)
                    await vm.SaveAndResumeRecognitionAsync(profileStore, provider, preparer, reportBatchId, saveJobId);
                break;
            case MaterialRowAction.RetryAnalysis:
                if (item.Row.JobId is { } retryJobId)
                    await vm.ResumeMaterialRecognitionAsync(profileStore, provider, preparer, reportBatchId, retryJobId);
                break;
            case MaterialRowAction.RepairFolderCopy:
                OnMaterialFolders(sender ?? this, e ?? new RoutedEventArgs());
                break;
        }
    }

    private sealed record MaterialSelectionSnapshot(
        bool IsLibraryMode,
        bool IsAllDocumentsMode,
        bool IsSelectedDocumentsTableMode,
        Guid? MaterialId,
        Guid? DocumentId);

    private static async Task ExecuteTargetScopedAttachmentActionAsync(
        MaterialsViewModel vm,
        MaterialAttachmentReportRowViewModel item,
        Func<Task> action)
    {
        var snapshot = CaptureSelection(vm);
        if (!TrySelectRowTarget(vm, item)) return;
        try
        {
            await action();
        }
        finally
        {
            RestoreSelection(vm, snapshot);
        }
    }

    private static bool TrySelectRowTarget(MaterialsViewModel vm, MaterialAttachmentReportRowViewModel item)
    {
        if (vm.Data is not { } data || item.Scope is not { } scope)
            return false;
        Guid? documentId = item.Row.DocumentId is { } docId && docId != Guid.Empty ? docId : null;
        if (item.Row.DocumentId == Guid.Empty ||
            item.Row.AvailableAction == MaterialRowAction.OpenHistory && documentId is null)
            return false;

        if (scope == MaterialDocumentScope.Shared)
        {
            if (item.MaterialId is not { } cardId || cardId == Guid.Empty ||
                data.Catalog.Material(cardId) is not { IsArchived: false } card ||
                documentId.HasValue && !card.Documents.Any(doc => doc.Id == documentId))
                return false;
            vm.IsAllDocumentsMode = false;
            vm.IsLibraryMode = true;
            SelectLibraryRow(vm, data, card);
            SelectDocumentRow(vm.CardDocuments, documentId);
            return true;
        }

        if (scope == MaterialDocumentScope.Object)
        {
            if (item.MaterialId is not { } materialId || materialId == Guid.Empty ||
                data.Catalog.ObjectMaterial(materialId) is not { } material ||
                documentId.HasValue && !material.Documents.Any(doc => doc.Id == documentId))
                return false;
            vm.IsLibraryMode = false;
            vm.IsAllDocumentsMode = false;
            SelectObjectMaterialRow(vm, data, material);
            SelectDocumentRow(vm.ObjectDocuments, documentId);
            return true;
        }

        return false;
    }

    private static MaterialSelectionSnapshot CaptureSelection(MaterialsViewModel vm)
    {
        var data = vm.Data;
        if (vm.IsLibraryMode)
            return new(true, false, vm.IsSelectedDocumentsTableMode,
                data?.CurrentCard?.Id ?? vm.Library?.Current?.Id,
                vm.CardDocuments?.Current?.Id);
        if (vm.IsAllDocumentsMode)
            return new(false, true, false,
                vm.AllObjectDocuments?.Current?.MaterialId,
                vm.AllObjectDocuments?.Current?.DocumentId);
        return new(false, false, vm.IsSelectedDocumentsTableMode,
            data?.CurrentObjectMaterial?.Id ?? vm.ObjectMaterials?.Current?.Id,
            vm.ObjectDocuments?.Current?.Id);
    }

    private static void RestoreSelection(MaterialsViewModel vm, MaterialSelectionSnapshot snapshot)
    {
        if (vm.Data is not { } data)
            return;

        if (snapshot.IsAllDocumentsMode)
        {
            vm.IsLibraryMode = false;
            vm.IsAllDocumentsMode = true;
            if (snapshot.MaterialId is { } allMaterialId && allMaterialId != Guid.Empty &&
                snapshot.DocumentId is { } allDocumentId && allDocumentId != Guid.Empty &&
                data.FindAllObjectDocumentRow(allMaterialId, allDocumentId) is { } allRow)
                vm.AllObjectDocuments?.SelectRow(allRow, "MaterialName");
            return;
        }

        if (snapshot.IsLibraryMode)
        {
            vm.IsAllDocumentsMode = false;
            vm.IsLibraryMode = true;
            if (snapshot.MaterialId is { } cardId && cardId != Guid.Empty &&
                data.Catalog.Material(cardId) is { } card)
            {
                SelectLibraryRow(vm, data, card);
                SelectDocumentRow(vm.CardDocuments, snapshot.DocumentId);
            }
        }
        else
        {
            vm.IsAllDocumentsMode = false;
            vm.IsLibraryMode = false;
            if (snapshot.MaterialId is { } materialId && materialId != Guid.Empty &&
                data.Catalog.ObjectMaterial(materialId) is { } material)
            {
                SelectObjectMaterialRow(vm, data, material);
                SelectDocumentRow(vm.ObjectDocuments, snapshot.DocumentId);
            }
        }

        vm.IsSelectedDocumentsTableMode = snapshot.IsSelectedDocumentsTableMode;
    }

    private static void SelectLibraryRow(MaterialsViewModel vm, ObjectData data, Material card)
    {
        if (vm.Library is { } library && library.Table.RowOf(card) is { } row && !ReferenceEquals(library.Current, card))
            library.SelectRow(row);
        else
            data.SelectCard(card);
    }

    private static void SelectObjectMaterialRow(MaterialsViewModel vm, ObjectData data, ObjectMaterial material)
    {
        if (vm.ObjectMaterials is { } materials && materials.Table.RowOf(material) is { } row &&
            !ReferenceEquals(materials.Current, material))
            materials.SelectRow(row);
        else
            data.SelectObjectMaterial(material);
    }

    private static void SelectDocumentRow(RecordGridViewModel<MaterialDocument>? table, Guid? documentId)
    {
        if (documentId is not { } id || id == Guid.Empty ||
            table?.Table.Rows.FirstOrDefault(row => row.Item.Id == id) is not { } row)
            return;
        table.SelectRow(row, "Kind");
    }

    private void OnExportMaterials(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaterialsViewModel { Data: { } data } vm || Window.GetWindow(this) is not { } owner) return;
        const string title = "Выгрузить материалы с документами";
        var plan = vm.PlanSelectedMaterialExport();
        if (plan.Count == 0)
        {
            MessageBox.Show(owner, "Выделите или отметьте один или несколько материалов в таблице.", title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (Dialogs.PickFolder(owner, "Папка для выгрузки материалов") is not { } folder) return;
        var result = FileCenterUi.Run(owner, title, (token, progress) => data.ExportMaterials(plan, folder, token,
            new Progress<DocumentExportProgress>(p => progress.Report(100d * p.Done / p.Total))));
        if (result is null) return;
        ShowMaterialWorkflowReport(owner, "Выгрузка материалов",
            $"Папок: {result.Folders}. Документов: {result.Files}. Пропущено: {result.Issues.Count}.\n{result.Destination}",
            result.Issues.Select(issue => $"{issue.Material} / {issue.Document} — {issue.Reason}").ToArray());
    }

    private static void ShowMaterialWorkflowReport(Window owner, string title, string summary, IReadOnlyList<string> issues)
    {
        if (issues.Count == 0)
        {
            MessageBox.Show(owner, summary, title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var window = FileCenterUi.Window(owner, title, 710, 390);
        var layout = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        FileCenterUi.Place(layout, buttons, Dock.Bottom);
        FileCenterUi.Button(buttons, "Закрыть", (_, _) => window.Close()).IsCancel = true;
        var status = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        FileCenterUi.Place(layout, status, Dock.Top);
        layout.Children.Add(new TextBox
        {
            Text = string.Join(Environment.NewLine, issues),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 8)
        });
        window.Content = layout;
        window.ShowDialog();
    }

    private async void OnResumeRecognition(object sender, RoutedEventArgs e)
    {
        if (DataContext is MaterialsViewModel vm) await vm.ResumeMaterialRecognitionAsync();
    }

    private void OnCancelRecognition(object sender, RoutedEventArgs e) =>
        (DataContext as MaterialsViewModel)?.CancelAutomaticRecognition();

    private void OnRecognitionHistory(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel { HasCurrentRecognitionDocument: true } vm ||
            Window.GetWindow(this) is not { } owner) return;
        try
        {
            Recognition.AutomaticRecognitionHistory.Show(owner, vm.ReadAutomaticHistory(), vm.ApplySavedAutomaticRecognitionAsync,
                () => _ = vm.ReanalyzeCurrentDocumentAsync(ChooseGroup),
                vm.LoadRecognitionReplayOriginalAsync);
        }
        catch (Exception error) when (Recognition.CloudProfilesDialog.IsSettingsError(error))
        { MessageBox.Show(owner, error.Message, "История распознавания"); }

        DocumentPageGroup? ChooseGroup(IReadOnlyList<DocumentPageGroup> groups)
        {
            var choices = groups.ToDictionary(group => $"Листы {group.FirstPage}–{group.LastPage} · {RequisiteRules.Label(group.Kind)}");
            var result = FormDialog.Show(owner, "Выбрать экземпляр", "Выбранный экземпляр будет добавлен в историю распознавания.",
                [new("Group", "Экземпляр", Choices: choices.Keys.ToArray(), Required: true)],
                validate: values => choices.ContainsKey(values["Group"]) ? null : "Выберите экземпляр из списка.",
                confirmLabel: "Выбрать");
            return result is null ? null : choices[result["Group"]];
        }
    }

    private void OnRecognizeDocument(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel { Data: { } data } vm || Window.GetWindow(this) is not { } owner) return;
        vm.CommitAllWorkspaceEdits();
        var material = vm.IsAllDocumentsMode
            ? vm.AllObjectDocuments?.Current?.Material ?? data.CurrentObjectMaterial
            : data.CurrentObjectMaterial;
        if (material is null)
        {
            MessageBox.Show(owner, "Выберите материал объекта.", "DocSet", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Recognition.CloudRecognitionDialog.Show(owner, data, material);
        vm.InvalidateRecognitionCache();
        vm.Inspector.Refresh();
    }

    private void OnCandidateDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MaterialsViewModel vm && vm.AddFromLibraryCommand.CanExecute(null))
        {
            vm.AddFromLibraryCommand.Execute(null);
        }
    }

    private void OnCandidateKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MaterialsViewModel vm || !vm.AddFromLibraryCommand.CanExecute(null)) return;
        vm.AddFromLibraryCommand.Execute(null);
        e.Handled = true;
    }

    private void OnPasteMaterials(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MaterialsViewModel vm) return;
        string? text = TextEditDialog.Show(Window.GetWindow(this), new LongTextRequest("Вставьте список материалов (первый столбец)", "", null));
        if (text is null) return;
        int count = ObjectData.ParseObjectMaterialNames(text).Count;
        if (count > 0 && Dialogs.Confirm(Window.GetWindow(this), $"Будет добавлено материалов: {count}. Продолжить?"))
            vm.AddObjectMaterialsFromText(text);
    }

    private void OnPublishMaterial(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel vm) return;
        var material = vm.IsAllDocumentsMode
            ? vm.AllObjectDocuments?.Current?.Material ?? vm.ObjectMaterials?.Current
            : vm.ObjectMaterials?.Current;
        if (material is null)
        {
            MessageBox.Show("Выберите материал объекта.");
            return;
        }
        vm.CommitAllWorkspaceEdits();
        var exact = vm.ExactPublicationCard(material);
        var candidates = vm.PublicationCards(material);
        var cards = new ComboBox { Margin = new Thickness(0, 6, 0, 12) };
        foreach (var card in candidates.OrderByDescending(c => c.Id == exact?.Id))
            cards.Items.Add(new ComboBoxItem { Content = string.Join(" · ", new[] { card.Name, card.Brand, card.Manufacturer }.Where(s => s.Length != 0)), Tag = card });
        if (exact is null && material.MaterialId == Guid.Empty)
            cards.Items.Add(new ComboBoxItem { Content = "Создать новую общую карточку" });
        if (cards.Items.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "Общая карточка недоступна. Проверьте библиотеку и архив.");
            return;
        }
        cards.SelectedIndex = exact is not null || material.MaterialId != Guid.Empty || candidates.Count == 0 ? 0 : -1;
        var checks = material.Documents.Select(d => new CheckBox
        {
            Content = string.Join(" ", new[] { d.Kind, d.Number, d.DateText }.Where(x => !string.IsNullOrWhiteSpace(x))),
            Tag = d.Id,
            Margin = new Thickness(0, 3, 0, 3),
        }).ToList();
        var list = new StackPanel();
        foreach (var check in checks) list.Children.Add(check);
        var scroll = new ScrollViewer { Content = list, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var ok = new Button { Content = "Добавить", IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 12, 8, 0) };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 100, Margin = new Thickness(0, 12, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Общая карточка (совпадения показаны первыми)", TextWrapping = TextWrapping.Wrap });
        root.Children.Add(cards);
        root.Children.Add(new TextBlock { Text = "Скопировать в библиотеку выбранные документы:", TextWrapping = TextWrapping.Wrap });
        root.Children.Add(scroll);
        root.Children.Add(buttons);
        var window = new Window
        {
            Title = "Добавить в общую библиотеку",
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Width = 500,
            SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
        };
        Dialogs.FitToWorkArea(window);
        ok.IsEnabled = cards.SelectedIndex >= 0;
        cards.SelectionChanged += (_, _) => ok.IsEnabled = cards.SelectedIndex >= 0;
        ok.Click += (_, _) => window.DialogResult = true;
        if (window.ShowDialog() != true) return;
        try
        {
            vm.PublishMaterial(material, (cards.SelectedItem as ComboBoxItem)?.Tag as Material,
                checks.Where(c => c.IsChecked == true).Select(c => (Guid)c.Tag).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(window.Owner, ex.Message, "Не удалось добавить материал", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnUpdateSnapshot(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel vm) return;
        var material = vm.IsAllDocumentsMode
            ? vm.AllObjectDocuments?.Current?.Material ?? vm.ObjectMaterials?.Current
            : vm.ObjectMaterials?.Current;
        if (material is null) return;
        vm.CommitAllWorkspaceEdits();
        try
        {
            var changes = vm.SnapshotChanges(material);
            if (changes.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "Снимок совпадает с общей карточкой.");
                return;
            }
            string details = string.Join("\n\n", changes.Select(change =>
                $"{change.Field}\n{(change.Before.Length == 0 ? "∅" : change.Before)} → {change.After}" +
                (change.AffectedActs.Count == 0 ? "" : "\nВыбран в текущем составе актов: " + string.Join(", ", change.AffectedActs))));
            if (TextEditDialog.Show(Window.GetWindow(this), new LongTextRequest("Отличия снимка и общей карточки", details,
                    "Выпущенные акты сохранят закреплённые версии."), confirmLabel: "Обновить снимок") is not null)
                vm.UpdateSnapshot(material);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Не удалось обновить снимок");
        }
    }

    private async void OnAddDocument(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel vm || (vm.IsLibraryMode ? vm.Library?.Current is null : vm.ObjectMaterials?.Current is null)) return;
        var known = vm.DocumentRequisites.Select((d, i) => (Name: $"{i + 1}. {AosrProjection.MaterialDocumentText(d)} · {d.Issuer}", Document: d))
            .ToDictionary(x => x.Name, x => x.Document);
        MaterialDocument? reused = null;
        MaterialDocument? pendingDocument = null;
        string? pendingFile = null;
        var accepted = FormDialog.Show(Window.GetWindow(this), "Добавить документ", vm.IsLibraryMode ? "Общая карточка" : "Материал объекта",
            [new("Reuse", "Повторить реквизиты", Choices: known.Keys.ToArray()),
             new("Kind", "Тип документа", Choices: vm.DocumentKinds, Required: true), new("Number", "Номер"),
             new("Date", "Дата документа"), new("ValidFrom", "Действует с"), new("ValidUntil", "Действует до"),
             new("Issuer", "Кем выдан"), new("Sheets", "Листов"), new("Note", "Примечание"),
             new("File", "Файл документа (PDF, JPG, PNG)", BrowseFile: true)],
            (key, value, lookup) =>
            {
                if (key != "Reuse" || !known.TryGetValue(value, out var previous)) return;
                reused = previous;
                if (lookup("Kind") is ComboBox kind) kind.Text = previous.Kind;
                void Populate(string name, string text) { if (lookup(name) is TextBox field) field.Text = text; }
                Populate("Number", previous.Number);
                Populate("Date", MaterialDocumentDates.EditText(previous.Dates.DocumentDate));
                Populate("ValidFrom", MaterialDocumentDates.EditText(previous.Dates.ValidFrom));
                Populate("ValidUntil", MaterialDocumentDates.EditText(previous.Dates.ValidUntil));
                Populate("Issuer", previous.Issuer);
                Populate("Sheets", previous.SheetCount?.ToString() ?? "");
                Populate("Note", previous.Note);
            },
            values =>
            {
                int? sheets = null;
                if (values["Sheets"].Length > 0)
                {
                    if (!int.TryParse(values["Sheets"], out int count) || count < 1) return "Введите положительное число листов.";
                    sheets = count;
                }
                string? file = values["File"].Length > 0 ? values["File"] : null;
                if (file is not null && !MaterialAttachmentSourceExtensions.IsSupported(file))
                    return "Поддерживаются только файлы PDF, JPG, JPEG и PNG.";
                try
                {
                    var meaning = reused?.Kind == values["Kind"] &&
                        MaterialDocumentDates.EditText(reused.Dates.DocumentDate) == values["Date"]
                        ? reused.Dates.DocumentDate?.Meaning : MaterialDocumentCompleteness.DefaultDateMeaning(values["Kind"]);
                    var dateError = MaterialDocumentDates.ParseInput(values["Date"], meaning, out var date);
                    var fromError = MaterialDocumentDates.ParseInput(values["ValidFrom"], DocumentDateMeaning.ValidFrom, out var from);
                    var untilError = MaterialDocumentDates.ParseInput(values["ValidUntil"], DocumentDateMeaning.Expiration, out var until);
                    if ((dateError ?? fromError ?? untilError) is { } error) return error;
                    if (from?.Value is { } start && until?.Value is { } end && start.IsAfter(end))
                        return "Начало действия позже окончания.";
                    pendingDocument = new MaterialDocument
                    {
                        Kind = values["Kind"],
                        Number = values["Number"],
                        Dates = new(date, from, until),
                        Issuer = values["Issuer"],
                        SheetCount = sheets,
                        Note = values["Note"]
                    };
                    pendingFile = file;
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    return ex.Message;
                }
            });
        if (accepted is null || pendingDocument is null) return;
        if (pendingFile is null)
            vm.AddDocument(pendingDocument, null);
        else
            await vm.AddDocumentWithFileAsync(pendingDocument, pendingFile);
    }

    private void OnDocumentDates(object? sender, EventArgs e)
    {
        if (DataContext is not MaterialsViewModel { Data: { } data } vm) return;
        vm.CommitAllWorkspaceEdits();
        MaterialDocument? document = vm.IsLibraryMode
            ? vm.CardDocuments?.Current
            : vm.IsAllDocumentsMode
                ? vm.AllObjectDocuments?.Current?.Document
                : vm.ObjectDocuments?.Current;
        if (document is null) return;
        var owner = Window.GetWindow(this);
        var dates = document.Dates;
        var slots = Enum.GetValues<MaterialDateSlot>();
        string Label(MaterialDateSlot slot) => MaterialDocumentDates.DateMeaningLabel(slot switch
        {
            MaterialDateSlot.Document => dates.DocumentDate?.Meaning,
            MaterialDateSlot.From => DocumentDateMeaning.ValidFrom,
            _ => DocumentDateMeaning.Expiration
        });
        string Format(MaterialDateSlot slot)
        {
            var date = dates.Get(slot);
            string text = MaterialDocumentDates.EditText(date);
            if (text.Length == 0) text = date?.State == DocumentDateState.Unreadable ? "не удалось прочитать" : "не указано";
            return $"{Label(slot)} — {text}" +
                (date?.NeedsReview == true ? " · требуется сверка" : "") +
                (date?.Page is { } page ? $" · лист {page}" : "") +
                (date?.Quote is { Length: > 0 } quote ? $"\n{quote}" : "");
        }
        bool readOnly = document.Scope == MaterialDocumentScope.Shared && !vm.IsLibraryMode;
        string details = string.Join("\n\n", slots.Where(slot => readOnly ||
            dates.Get(slot) is { Page: not null } or { Quote: not null } or { NeedsReview: true }).Select(Format));
        if (dates.LegacyNeedsReview) details += "\n\nПрежняя запись · " + dates.LegacyOriginal;
        if (readOnly)
        {
            TextEditDialog.Show(owner, new("Даты документа", details, "Снимок общей карточки. Даты редактируются в общей библиотеке."));
            return;
        }

        var meanings = Enum.GetValues<DocumentDateMeaning>()
            .Where(meaning => meaning is not (DocumentDateMeaning.ValidFrom or DocumentDateMeaning.Expiration))
            .ToDictionary(meaning => MaterialDocumentDates.DateMeaningLabel(meaning), meaning => (DocumentDateMeaning?)meaning);
        const string unspecified = "Не уточнён";
        meanings.Add(unspecified, null);
        var edited = dates;
        var fields = new List<FormField>
        {
            new("Document", "Дата документа", MaterialDocumentDates.EditText(dates.DocumentDate)),
            new("Meaning", "Смысл даты документа", dates.DocumentDate?.Meaning is { } meaning &&
                meanings.ContainsValue(meaning) ? MaterialDocumentDates.DateMeaningLabel(meaning) : unspecified,
                Choices: meanings.Keys.ToArray()),
            new("From", "Действует с", MaterialDocumentDates.EditText(dates.ValidFrom)),
            new("Until", "Действует до", MaterialDocumentDates.EditText(dates.ValidUntil))
        };
        if (FormDialog.Show(owner, "Даты документа", details, fields, validate: values =>
        {
            if (!meanings.TryGetValue(values["Meaning"], out var meaning)) return "Выберите смысл даты из списка.";
            edited = dates;
            foreach (var slot in slots)
            {
                string text = values[slot.ToString()];
                var previous = dates.Get(slot);
                var inputMeaning = slot switch
                {
                    MaterialDateSlot.Document => meaning,
                    MaterialDateSlot.From => DocumentDateMeaning.ValidFrom,
                    _ => DocumentDateMeaning.Expiration
                };
                if (text == MaterialDocumentDates.EditText(previous) &&
                    (slot != MaterialDateSlot.Document || previous?.Meaning == meaning)) continue;
                if (MaterialDocumentDates.ParseInput(text, inputMeaning, out var date) is { } error) return error;
                edited = edited.WithDate(slot, date);
            }
            return edited.ValidFrom?.Value is { } start && edited.ValidUntil?.Value is { } end && start.IsAfter(end)
                ? "Начало действия позже окончания." : null;
        }, confirmLabel: "Применить") is not null)
        {
            data.EditMaterialDocumentDates(document, edited);
            vm.Inspector.Refresh();
        }
    }
}
