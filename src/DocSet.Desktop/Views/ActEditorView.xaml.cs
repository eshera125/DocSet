using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Application.Common;
using DocSet.Desktop.Controls;
using DocSet.Domain.Acts.Aosr;

namespace DocSet.Desktop.Views;

/// <summary>
/// Последовательный инспектор АОСР из 11 сворачиваемых секций в порядке пунктов шаблона.
/// Бизнес-логика и расчёт сводок — в <see cref="ActEditorModel"/> (Application);
/// здесь только навигация по секциям, перевод фокуса, фиксация активного поля и мультивыбор в списках.
/// </summary>
public partial class ActEditorView : UserControl
{
    private int _missingCursor = -1;

    public ActEditorView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ActEditorModel oldModel)
                oldModel.PropertyChanged -= OnModelPropertyChanged;
            if (e.NewValue is ActEditorModel newModel)
                newModel.PropertyChanged += OnModelPropertyChanged;
            _missingCursor = -1;
        };
    }

    private ActEditorModel? Model => DataContext as ActEditorModel;

    private IReadOnlyList<CollapsibleSection> AllSections =>
    [
        SectionHeader,
        SectionSignatories,
        SectionPoint1,
        SectionPoint2,
        SectionPoint3,
        SectionPoint4,
        SectionPoint5,
        SectionPoint6,
        SectionPoint7,
        SectionExtra,
        SectionCheck,
    ];

    /// <summary>Зафиксировать незавершённый ввод в активном текстовом поле инспектора перед переключением акта.</summary>
    public void CommitFocusedInput()
    {
        if (Keyboard.FocusedElement is TextBox { IsReadOnly: false } box && IsDescendant(box, this))
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    /// <summary>Раскрыть все 11 секций инспектора АОСР.</summary>
    public void ExpandAll()
    {
        foreach (var section in AllSections)
            section.IsExpanded = true;
    }

    /// <summary>Свернуть все 11 секций к компактным сводкам заполненных сведений.</summary>
    public void CollapseAll()
    {
        foreach (var section in AllSections)
            section.IsExpanded = false;
    }

    /// <summary>Перейти к указанной секции (раскрыть, прокрутить и опционально сфокусировать поле).</summary>
    public void JumpToSection(AosrSectionId sectionId, string? fieldKey = null)
    {
        var section = SectionControl(sectionId);
        section.IsExpanded = true;
        section.UpdateLayout();
        section.BringIntoView();

        Dispatcher.InvokeAsync(() =>
        {
            section.BringIntoView();
            if (fieldKey is not null && ResolveFieldControl(fieldKey) is { } target)
            {
                target.BringIntoView();
                target.Focus();
                if (target is TextBox tb) tb.SelectAll();
            }
            else if (sectionId == AosrSectionId.Signatories &&
                     ExcelGridController.FindVisualChildren<ComboBox>(SignatoriesItems).FirstOrDefault() is { } combo)
            {
                combo.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Циклически перейти к следующему незаполненному обязательному пункту или полю с ошибкой.</summary>
    public bool JumpToNextMissing()
    {
        if (Model is not { MissingTargets.Count: > 0 } model) return false;
        _missingCursor = (_missingCursor + 1) % model.MissingTargets.Count;
        var target = model.MissingTargets[_missingCursor];
        JumpToSection(target.Section, target.FieldKey);
        return true;
    }

    /// <summary>Перейти из списка проверки готовности к целевой секции и полю замечания.</summary>
    public void JumpToIssue(AosrIssue issue)
    {
        var (section, fieldKey) = ActEditorModel.ResolveIssueTarget(issue);
        JumpToSection(section, fieldKey);
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActEditorModel.Row))
            _missingCursor = -1;
    }

    private CollapsibleSection SectionControl(AosrSectionId id) => id switch
    {
        AosrSectionId.Header => SectionHeader,
        AosrSectionId.Signatories => SectionSignatories,
        AosrSectionId.Point1 => SectionPoint1,
        AosrSectionId.Point2 => SectionPoint2,
        AosrSectionId.Point3 => SectionPoint3,
        AosrSectionId.Point4 => SectionPoint4,
        AosrSectionId.Point5 => SectionPoint5,
        AosrSectionId.Point6 => SectionPoint6,
        AosrSectionId.Point7 => SectionPoint7,
        AosrSectionId.Extra => SectionExtra,
        AosrSectionId.Check => SectionCheck,
        _ => SectionHeader,
    };

    private FrameworkElement? ResolveFieldControl(string fieldKey) => fieldKey switch
    {
        "ActNumber" => FieldNumber,
        "ActDate" => FieldActDate,
        "ActWorkName" => FieldWorkName,
        "ActVolume" => FieldVolume,
        "DesignPicker" => FieldDesignSearch,
        "MaterialPicker" => FieldMaterialSearch,
        "SchemePicker" => FieldSchemeSearch,
        "ActStartDate" => FieldStartDate,
        "ActEndDate" => FieldEndDate,
        "ActNormativeSearch" => FieldNormativeSearch,
        "NextWorks" => FieldNextWorks,
        "Copies" => FieldCopies,
        _ => null,
    };

    private static bool IsDescendant(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? cur = element; cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
        {
            if (ReferenceEquals(cur, ancestor)) return true;
        }
        return false;
    }

    private void OnPickerResize(object sender, DragDeltaEventArgs e)
    {
        if (sender is Thumb { Tag: ListBox list })
            list.Height = Math.Clamp(list.ActualHeight + e.VerticalChange, 60, 800);
    }

    private void AddSelectedNormatives()
    {
        if (Model is { } m)
        {
            var ids = NormativeList.SelectedItems.OfType<PickItem<Guid>>().Select(i => i.Value).ToList();
            m.AddNormatives(ids);
        }
    }

    private void OnAddNormativeClick(object sender, RoutedEventArgs e) => AddSelectedNormatives();

    private void OnNormativeDoubleClick(object sender, MouseButtonEventArgs e) => AddSelectedNormatives();

    private void OnNormativeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddSelectedNormatives();
            e.Handled = true;
        }
    }

    private void OnRecheckClick(object sender, RoutedEventArgs e) => Model?.RefreshIssues();

    private void OnIssueClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AosrIssue issue })
            JumpToIssue(issue);
    }

    private void AddSelectedMaterials()
    {
        if (Model is not { } model) return;
        var selected = MaterialList.SelectedItems.OfType<PickItem<Guid>>().Select(item => item.Value).ToHashSet();
        var ordered = model.MaterialPicker.Results.Where(item => selected.Contains(item.Value)).Select(item => item.Value).ToArray();
        model.AddMaterials(ordered, IncludeMaterialDocuments.IsChecked == true);
    }

    private void OnAddMaterials(object sender, RoutedEventArgs e) => AddSelectedMaterials();

    private void OnMaterialsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ExcelGridController.FindAncestor<ListBoxItem>(source) is not null)
            AddSelectedMaterials();
    }

    private void OnMaterialsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddSelectedMaterials();
        e.Handled = true;
    }
}
