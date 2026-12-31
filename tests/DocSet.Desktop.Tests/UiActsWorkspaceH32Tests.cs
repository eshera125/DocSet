using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DocSet.Application.Acts;
using DocSet.Application.Objects;
using DocSet.Desktop.Controls;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Workspace;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class UiActsWorkspaceH32Tests
{
    [Fact]
    public void ActEditorModel_computes_all_11_sequential_section_summaries_badges_and_missing_targets()
    {
        var catalog = CreateCatalogWithFixtures(out var rdId, out var matId, out var schemeId, out var normId);
        var act = new Act
        {
            NumberBase = null,
            WorkName = string.Empty,
            ActDate = null,
            StartDate = null,
            EndDate = null,
        };
        var row = new ActRow(act, ActRowContext.For(catalog));
        var editor = new ActEditorModel(catalog);
        editor.Load(row);

        // Пустой акт — незаполненные обязательные пункты идут строго сверху вниз
        Assert.True(editor.HasMissingFields);
        Assert.Contains(editor.MissingTargets, t => t.Section == AosrSectionId.Header && t.FieldKey == "ActNumber");
        Assert.Contains(editor.MissingTargets, t => t.Section == AosrSectionId.Point1 && t.FieldKey == "ActWorkName");
        Assert.Contains(editor.MissingTargets, t => t.Section == AosrSectionId.Point2 && t.FieldKey == "DesignPicker");
        Assert.Contains(editor.MissingTargets, t => t.Section == AosrSectionId.Point5 && t.FieldKey == "ActStartDate");
        Assert.Contains(editor.MissingTargets, t => t.Section == AosrSectionId.Point6 && t.FieldKey == "ActNormativeSearch");
        Assert.Equal(AosrSectionSeverity.Error, editor.Point1Severity);
        Assert.Equal("Ред. 1", editor.RevisionBadge);
        Assert.StartsWith("→ Незаполненные (", editor.MissingButtonText, StringComparison.Ordinal);

        // Последовательное заполнение сверху вниз: сводки и индикаторы обновляются на лету
        row.NumberText = "12";
        row.Suffix = "ОВ";
        row.ActDateText = "15.10.2026";
        row.WorkName = "Монтаж трубопровода отопления";
        row.StartDateText = "01.10.2026";
        row.EndDateText = "10.10.2026";
        editor.DesignPicker.Selected = editor.DesignPicker.Results.First(i => i.Value == rdId);
        editor.AddDesignCommand.Execute(null);
        editor.AddMaterials([matId], includeDocuments: true);
        editor.SchemePicker.Selected = editor.SchemePicker.Results.First(i => i.Value == schemeId);
        editor.AddSchemeCommand.Execute(null);
        editor.AddNormatives([normId]);
        editor.NextWorks = "Гидравлические испытания";
        editor.Copies = "3";

        Assert.Contains("12", editor.HeaderSummary, StringComparison.Ordinal);
        Assert.Contains("Монтаж трубопровода отопления", editor.Point1Summary, StringComparison.Ordinal);
        Assert.Equal("1", editor.Point2Badge);
        Assert.Contains("1 мат.", editor.Point3Badge, StringComparison.Ordinal);
        Assert.Contains("1 сх.", editor.Point4Badge, StringComparison.Ordinal);
        Assert.Contains("01.10.2026", editor.Point5Summary, StringComparison.Ordinal);
        Assert.Contains("10.10.2026", editor.Point5Summary, StringComparison.Ordinal);
        Assert.Equal("Заполнен", editor.Point7Badge);
        Assert.Contains("экз.: 3", editor.ExtraSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(editor.MissingTargets, t => t.FieldKey == "ActWorkName");
        Assert.DoesNotContain(editor.MissingTargets, t => t.FieldKey == "ActStartDate");
    }

    [Fact]
    public void ActEditorModel_ResolveIssueTarget_maps_every_issue_category_to_expected_section_and_field()
    {
        Assert.Equal((AosrSectionId.Header, "ActNumber"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет номера") { Code = "act.number.missing" }));
        Assert.Equal((AosrSectionId.Header, "ActDate"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет даты") { Code = "act.date.missing" }));
        Assert.Equal((AosrSectionId.Signatories, "Signatories"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет подписанта") { Code = "signatory.missing" }));
        Assert.Equal((AosrSectionId.Point1, "ActWorkName"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет работы") { Code = "act.work_name.missing" }));
        Assert.Equal((AosrSectionId.Point2, "DesignPicker"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет РД") { Code = "design.point2_missing" }));
        Assert.Equal((AosrSectionId.Point3, "MaterialPicker"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Warning, "Нет паспорта") { Code = "material.documents_missing" }));
        Assert.Equal((AosrSectionId.Point4, "SchemePicker"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Warning, "Нет схемы") { Code = "supporting.missing_ref" }));
        Assert.Equal((AosrSectionId.Point5, "ActStartDate"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет начала") { Code = "act.work_dates.missing" }));
        Assert.Equal((AosrSectionId.Point5, "ActEndDate"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет окончания") { Code = "act.dates.end_before_start" }));
        Assert.Equal((AosrSectionId.Point6, "ActNormativeSearch"),
            ActEditorModel.ResolveIssueTarget(new AosrIssue(IssueSeverity.Error, "Нет НТД") { Code = "normative.point6_missing" }));
    }

    [Fact]
    public void ActsViewModel_separates_marked_acts_active_filter_chips_and_non_modal_find_replace_with_undo_redo()
    {
        RunSta(() =>
        {
            var vm = new ActsViewModel { SuppressDialogs = true };
            vm.LoadRows(
            [
                new ActRow(new Act { NumberBase = 1, NumberSuffix = "ОВ", WorkName = "Монтаж трубы стальной", Status = ActStatus.Draft }),
                new ActRow(new Act { NumberBase = 2, NumberSuffix = "ВК", WorkName = "Монтаж трубы медной", Status = ActStatus.Ready }),
                new ActRow(new Act { NumberBase = 3, NumberSuffix = "ОВ", WorkName = "Гидроизоляция пола", Status = ActStatus.Draft }),
            ]);

            // 1. Отметки (☑) живут отдельно от выделения и снимаются с поддержкой Undo
            Assert.Equal(0, vm.MarkedCount);
            Assert.False(vm.HasMarkedActs);
            vm.Editor.Rows[0].IsSelected = true;
            vm.Editor.Rows[2].IsSelected = true;
            Assert.Equal(2, vm.MarkedCount);
            Assert.True(vm.HasMarkedActs);
            Assert.Equal(2, vm.MarkedActs().Count);

            vm.ClearMarkedCommand.Execute(null);
            Assert.Equal(0, vm.MarkedCount);
            Assert.False(vm.HasMarkedActs);

            vm.Undo();
            Assert.Equal(2, vm.MarkedCount);

            // 2. Активные чипы фильтров: статус + суффикс + быстрый поиск с индивидуальным снятием
            vm.SuffixFilter = "ОВ";
            vm.StatusFilter = "Черновик";
            vm.QuickSearch = "трубы";
            vm.ApplyFilterNow();

            Assert.True(vm.HasActiveFilters);
            Assert.Equal(1, vm.VisibleCount);
            Assert.Contains(vm.ActiveFilters, c => c.Key == "QuickSearch");
            Assert.Contains(vm.ActiveFilters, c => c.Key == ColumnKeys.Suffix);
            Assert.Contains(vm.ActiveFilters, c => c.Key == ColumnKeys.Status);

            vm.ActiveFilters.First(c => c.Key == "QuickSearch").RemoveCommand.Execute(null);
            Assert.Equal(string.Empty, vm.QuickSearch);
            Assert.Equal(2, vm.VisibleCount);

            vm.ClearFilters();
            Assert.False(vm.HasActiveFilters);
            Assert.Equal(3, vm.VisibleCount);
            Assert.Equal(ActsViewModel.AllStatuses, vm.StatusFilter);
            Assert.Equal(ActsViewModel.AllSuffixes, vm.SuffixFilter);

            // 3. Немодальный поиск и замена + групповой Undo/Redo
            vm.Find(replace: true);
            Assert.True(vm.IsFindBarOpen);
            Assert.True(vm.IsReplaceExpanded);
            vm.FindText = "трубы";
            vm.ReplaceText = "магистрали";
            Assert.Equal(2, vm.FindMatchCount);
            Assert.Equal("Совпадений: 2", vm.FindStatusText);

            bool replaced = vm.ExecuteReplace(all: true);
            Assert.True(replaced);
            Assert.Equal("Монтаж магистрали стальной", vm.Editor.Rows[0].WorkName);
            Assert.Equal("Монтаж магистрали медной", vm.Editor.Rows[1].WorkName);

            vm.Undo();
            Assert.Equal("Монтаж трубы стальной", vm.Editor.Rows[0].WorkName);
            Assert.Equal("Монтаж трубы медной", vm.Editor.Rows[1].WorkName);

            vm.Redo();
            Assert.Equal("Монтаж магистрали стальной", vm.Editor.Rows[0].WorkName);
            Assert.Equal("Монтаж магистрали медной", vm.Editor.Rows[1].WorkName);

            vm.CloseFindBarCommand.Execute(null);
            Assert.False(vm.IsFindBarOpen);
        });
    }

    [Fact]
    public void ShellViewModel_suppresses_fallback_shell_inspector_on_Acts_to_avoid_duplicate_inspector()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h32-shell-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var acts = new ActsViewModel { SuppressDialogs = true };
                using var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), acts);
                var location = shell.CreateObject("Тест H.3.2", "Адрес");
                Assert.NotNull(location);

                shell.IsInspectorOpen = true;
                shell.Section = ShellSection.Acts;
                Assert.True(shell.IsInspectorVisible);
                Assert.False(shell.IsShellInspectorVisible);

                foreach (var section in new[] { ShellSection.Design, ShellSection.Normative, ShellSection.Organizations, ShellSection.People })
                {
                    shell.Section = section;
                    Assert.False(shell.IsShellInspectorVisible);
                }
                shell.Section = ShellSection.Schemes;
                Assert.True(shell.IsShellInspectorVisible);

                shell.IsInspectorOpen = false;
                Assert.False(shell.IsShellInspectorVisible);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void All_density_and_font_combinations_preserve_non_clipping_table_geometry_and_styles()
    {
        RunSta(() =>
        {
            var dict = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/DocSet.Desktop;component/Resources/DataGrid.xaml", UriKind.Relative));

            // Компактный флажок ячейки и редакторы ячеек не задают завышенной MinHeight и вписываются даже в 22 DIP
            var checkStyle = Assert.IsType<Style>(dict["CompactCellCheckBox"]);
            var checkHeight = checkStyle.Setters.OfType<Setter>().First(s => s.Property == FrameworkElement.HeightProperty);
            Assert.True((double)checkHeight.Value <= 16.0);

            var cellEditor = Assert.IsType<Style>(dict["CellEditor"]);
            var editorMinH = cellEditor.Setters.OfType<Setter>().First(s => s.Property == FrameworkElement.MinHeightProperty);
            Assert.Equal(0.0, (double)editorMinH.Value);

            var cellCombo = Assert.IsType<Style>(dict["CellComboBox"]);
            var comboMinH = cellCombo.Setters.OfType<Setter>().First(s => s.Property == FrameworkElement.MinHeightProperty);
            Assert.Equal(0.0, (double)comboMinH.Value);

            Assert.Equal(22.0, DocSet.Desktop.Resources.Appearance.EffectiveRowHeight(22.0, 14.0));
            Assert.Equal(23.0, DocSet.Desktop.Resources.Appearance.EffectiveRowHeight(22.0, 15.0));
            Assert.Equal(24.0, DocSet.Desktop.Resources.Appearance.EffectiveRowHeight(22.0, 16.0));
            Assert.Equal(34.0, DocSet.Desktop.Resources.Appearance.EffectiveRowHeight(34.0, 16.0));

            var typography = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/DocSet.Desktop;component/Resources/Typography.xaml", UriKind.Relative));
            var uiFont = Assert.IsType<System.Windows.Media.FontFamily>(typography["UiFont"]);
            var cellTextStyle = Assert.IsType<Style>(dict["CellText"]);

            // Проверка всех 24 комбинаций плотности и размера шрифта, включая фактическое измерение WPF TextBlock.
            int tested = 0;
            foreach (double rowHeight in UiSettings.AllowedTableRowHeights)
            {
                foreach (double baseFont in UiSettings.AllowedBaseFontSizes)
                {
                    double effectiveRowHeight = DocSet.Desktop.Resources.Appearance.EffectiveRowHeight(rowHeight, baseFont);
                    double headerHeight = Math.Max(effectiveRowHeight + 3, baseFont + 14);
                    double smallFont = Math.Max(10, baseFont - 1);
                    Assert.True(effectiveRowHeight >= baseFont + 8,
                        $"Строка {rowHeight} DIP слишком тесная для шрифта {baseFont} DIP");
                    Assert.True(headerHeight >= smallFont + 12,
                        $"Заголовок {headerHeight} DIP слишком тесный для шрифта заголовка {smallFont} DIP");
                    Assert.True(rowHeight >= (double)checkHeight.Value + 6,
                        $"Флажок {checkHeight.Value} DIP не имеет запаса в строке {rowHeight} DIP");

                    var sample = new TextBlock
                    {
                        Style = cellTextStyle,
                        FontFamily = uiFont,
                        FontSize = baseFont,
                        Text = "ЙуЩрДг123 — Проверка высоты строки",
                    };
                    sample.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(sample.DesiredSize.Height > baseFont && sample.DesiredSize.Height <= effectiveRowHeight - 1.0,
                        $"Текст {baseFont} DIP (высота {sample.DesiredSize.Height:0.##} DIP) обрезается в строке {effectiveRowHeight} DIP");
                    tested++;
                }
            }
            Assert.Equal(24, tested);
        });
    }

    [Fact]
    public void Action_panels_and_navigation_fit_at_16_DIP_and_stay_readable_at_11_DIP() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        var app = System.Windows.Application.Current!;
        var previousConfirmDelete = SectionViewModel.ConfirmDelete;
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект масштаба", "Адрес");
        var window = new MainWindow { DataContext = harness.Shell, Width = 1360, Height = 850 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var rail = (Border)window.FindName("NavigationRail");
            var navSections = Enum.GetValues<ShellSection>();
            foreach (double size in new[] { 16.0, 11.0 })
            {
                UiSettings.Current.BaseFontSize = size;
                UiSettings.Current.TableRowHeight = UiSettings.DefaultTableRowHeight;
                DocSet.Desktop.Resources.Appearance.ApplyFontResources(app.Resources, size, UiSettings.DefaultTableRowHeight);
                harness.Shell.RefreshAppearanceSummary();
                window.UpdateLayout();
                Assert.Equal(DocSet.Desktop.Resources.Appearance.CollapsibleSummaryMaxHeight(size),
                    (double)app.FindResource("CollapsibleSummaryMaxHeight"));

                int checkedGrids = 0;
                foreach (var section in navSections)
                {
                    harness.Shell.Section = section;
                    window.UpdateLayout();
                    var workspace = (Grid)window.FindName("WorkspaceViews");
                    Assert.Contains(workspace.Children.OfType<FrameworkElement>(),
                        view => view.IsVisible && view.ActualWidth > 0 && view.ActualHeight > 0);
                    Assert.True(VisibleButtonLabelsFit(window),
                        $"Кнопка или подпись обрезана в разделе {section} при {size} DIP");
                    foreach (var grid in VisualChildren<DataGrid>(workspace).Where(grid => grid.IsVisible))
                    {
                        Assert.True(VisibleGridCellsFit(grid),
                            $"Ячейка таблицы обрезана в разделе {section} при {size} DIP");
                        checkedGrids++;
                    }
                }
                Assert.True(checkedGrids > 0);
                var navButtons = VisualChildren<Button>(rail).Where(button => button.IsVisible).ToArray();
                Assert.Equal(navSections.Length, navButtons.Length);
                Assert.True(VisibleButtonLabelsFit(rail), $"Подписи навигации обрезаны при {size} DIP");
                Assert.All(navButtons, button => Assert.Contains(VisualChildren<TextBlock>(button),
                    text => text.IsVisible && !string.IsNullOrWhiteSpace(text.Text) && text.FontSize == size));
            }
        }
        finally
        {
            UiSettings.Current.ResetAppearanceToCompact();
            DocSet.Desktop.Resources.Appearance.ApplyFontResources(
                app.Resources, UiSettings.DefaultBaseFontSize, UiSettings.DefaultTableRowHeight);
            window.DataContext = null;
            window.Close();
            SectionViewModel.ConfirmDelete = previousConfirmDelete;
        }
    });

    [Fact]
    public void Converters_map_AosrSectionSeverity_and_ActStatus_accurately()
    {
        var severity = new AosrSectionSeverityConverter();
        Assert.Equal(SectionSeverity.Normal, severity.Convert(AosrSectionSeverity.Normal, typeof(SectionSeverity), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(SectionSeverity.Success, severity.Convert(AosrSectionSeverity.Success, typeof(SectionSeverity), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(SectionSeverity.Warning, severity.Convert(AosrSectionSeverity.Warning, typeof(SectionSeverity), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(SectionSeverity.Error, severity.Convert(AosrSectionSeverity.Error, typeof(SectionSeverity), null, System.Globalization.CultureInfo.InvariantCulture));

        var status = new ActStatusToneConverter();
        Assert.Equal(StatusTone.Draft, status.Convert("Черновик", typeof(StatusTone), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(StatusTone.Ready, status.Convert("Готов", typeof(StatusTone), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(StatusTone.Signed, status.Convert("Подписан", typeof(StatusTone), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(StatusTone.Canceled, status.Convert("Отменён", typeof(StatusTone), null, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ContextInspectorPane_and_CollapsibleSection_propagate_live_DataContext_to_body_bindings()
    {
        var catalog = CreateCatalogWithFixtures(out _, out _, out _, out _);
        var act = new Act { NumberBase = 7, WorkName = "Проверка привязок секций", StartDate = new DateOnly(2026, 10, 1), EndDate = new DateOnly(2026, 10, 5) };
        var row = new ActRow(act, ActRowContext.For(catalog));
        var editor = new ActEditorModel(catalog);
        editor.Load(row);

        RunSta(() =>
        {
            var bodyText = new TextBox();
            var section = new CollapsibleSection { BodyContent = bodyText };
            var pane = new ContextInspectorPane { DataContext = editor, BodyContent = section };

            Assert.Same(editor, pane.DataContext);
            Assert.Same(editor, section.DataContext);
            Assert.Same(editor, bodyText.DataContext);

            // При переключении DataContext инспектора дочерние секции и их поля синхронно получают новую модель
            var secondEditor = new ActEditorModel(catalog);
            pane.DataContext = secondEditor;
            Assert.Same(secondEditor, section.DataContext);
            Assert.Same(secondEditor, bodyText.DataContext);
        });
    }

    [Fact]
    public void H32_01_NonModalFindReplace_preserves_pinned_selection_scope_across_navigation_and_replacement()
    {
        RunSta(() =>
        {
            var vm = new ActsViewModel { SuppressDialogs = true };
            vm.LoadRows(
            [
                new ActRow(new Act { NumberBase = 1, WorkName = "Монтаж трубы А" }),
                new ActRow(new Act { NumberBase = 2, WorkName = "Монтаж трубы Б" }),
                new ActRow(new Act { NumberBase = 3, WorkName = "Монтаж трубы В" }),
                new ActRow(new Act { NumberBase = 4, WorkName = "Монтаж трубы Г (вне выделения)" }),
            ]);

            var keys = vm.Columns.All.Select(c => c.Key).ToArray();
            int workCol = Array.IndexOf(keys, ColumnKeys.WorkName);
            var surface = new FakeGridSurface(vm.Editor.Rows, keys,
                [new(0, workCol), new(1, workCol), new(2, workCol)],
                ColumnKeys.WorkName);
            vm.AttachSurface(surface);

            vm.Find(replace: true);
            vm.FindScopeIndex = 2; // «Выделенные ячейки»
            vm.FindText = "трубы";
            vm.ReplaceText = "муфты";

            Assert.Equal(3, vm.FindMatchCount);

            // Навигация переводит фокус DataGrid на одну ячейку (сбрасывая прямоугольное выделение в surface),
            // но зафиксированная область поиска должна сохраняться полностью.
            vm.NavigateFind(1);
            Assert.Single(surface.Cells); // surface действительно схлопнул выделение
            vm.RefreshCounts();
            Assert.Equal(3, vm.FindMatchCount);
            Assert.Equal("Совпадение 1 из 3", vm.FindStatusText);

            vm.NavigateFind(1);
            Assert.Equal("Совпадение 2 из 3", vm.FindStatusText);
            Assert.Same(vm.Editor.Rows[1], surface.LastFocusedRow);

            // Точечная замена текущей ячейки оставляет 2 оставшихся совпадения из исходного выделения
            Assert.True(vm.ExecuteReplace(all: false));
            Assert.Equal("Монтаж муфты Б", vm.Editor.Rows[1].WorkName);
            Assert.Equal(2, vm.FindMatchCount);

            // Массовая замена обрабатывает оставшиеся 2 ячейки выделения и не трогает строку 4 вне выделения
            Assert.True(vm.ExecuteReplace(all: true));
            Assert.Equal("Монтаж муфты А", vm.Editor.Rows[0].WorkName);
            Assert.Equal("Монтаж муфты В", vm.Editor.Rows[2].WorkName);
            Assert.Equal("Монтаж трубы Г (вне выделения)", vm.Editor.Rows[3].WorkName);
            Assert.Equal(0, vm.FindMatchCount);
        });
    }

    [Fact]
    public void H32_01_NonModalFindReplace_preserves_pinned_column_scope_across_refresh()
    {
        RunSta(() =>
        {
            var vm = new ActsViewModel { SuppressDialogs = true };
            vm.LoadRows(
            [
                new ActRow(new Act { NumberBase = 1, NumberSuffix = "ОВ", WorkName = "Система ОВ этаж 1" }),
                new ActRow(new Act { NumberBase = 2, NumberSuffix = "ОВ", WorkName = "Система ВК этаж 2" }),
            ]);

            var keys = vm.Columns.All.Select(c => c.Key).ToArray();
            int workCol = Array.IndexOf(keys, ColumnKeys.WorkName);
            var surface = new FakeGridSurface(vm.Editor.Rows, keys, [new(0, workCol)], ColumnKeys.WorkName);
            vm.AttachSurface(surface);

            vm.Find(replace: false);
            vm.FindScopeIndex = 1; // «Текущий столбец» = WorkName
            vm.FindText = "ОВ";
            Assert.Equal(1, vm.FindMatchCount);

            // Даже если текущий столбец в таблице сдвинулся, зафиксированный столбец поиска не сбивается
            surface.CurrentColumnKey = ColumnKeys.Suffix;
            vm.RefreshCounts();
            Assert.Equal(1, vm.FindMatchCount);
        });
    }

    [Fact]
    public void H32_02_ShellViewModel_syncs_IsInspectorOpen_bidirectionally_with_UiSettings_InspectorCollapsed()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h32-sync-" + Guid.NewGuid().ToString("N"));
        bool prevCollapsed = UiSettings.Current.InspectorCollapsed;
        try
        {
            RunSta(() =>
            {
                UiSettings.Current.InspectorCollapsed = true;
                var workspace = new FileSystemObjectWorkspace(root);
                var acts = new ActsViewModel { SuppressDialogs = true };
                using var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), acts);
                var location = shell.CreateObject("Тест синхронизации H.3.2", "Адрес");
                Assert.NotNull(location);

                shell.Section = ShellSection.Acts;
                Assert.False(shell.IsInspectorOpen);

                // Изменение состояния из ActsView (через UiSettings.Current.InspectorCollapsed) мгновенно отражается в ShellViewModel
                UiSettings.Current.InspectorCollapsed = false;
                Assert.True(shell.IsInspectorOpen);
                Assert.False(shell.IsShellInspectorVisible);

                foreach (var section in new[] { ShellSection.Design, ShellSection.Normative, ShellSection.Organizations, ShellSection.People })
                {
                    shell.Section = section;
                    Assert.False(shell.IsShellInspectorVisible);
                }
                shell.Section = ShellSection.Schemes;
                Assert.True(shell.IsShellInspectorVisible);

                // Закрытие инспектора обратно синхронизирует ShellViewModel
                UiSettings.Current.InspectorCollapsed = true;
                Assert.False(shell.IsInspectorOpen);
                Assert.False(shell.IsShellInspectorVisible);
            });
        }
        finally
        {
            UiSettings.Current.InspectorCollapsed = prevCollapsed;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeGridSurface(
        IReadOnlyList<ActRow> rows,
        IReadOnlyList<string> columnKeys,
        IReadOnlyList<DocSet.Application.Grid.GridCell> initialCells,
        string? initialColumnKey) : IGridSurface
    {
        public List<DocSet.Application.Grid.GridCell> Cells { get; } = [.. initialCells];
        public string? CurrentColumnKey { get; set; } = initialColumnKey;
        public DocSet.Application.Grid.IGridRow? LastFocusedRow { get; private set; }

        public void CommitEdit() { }

        public GridSelectionSnapshot CaptureSelection()
        {
            var selectedRows = Cells.Select(c => c.Row).Distinct()
                .Where(r => r >= 0 && r < rows.Count)
                .Select(r => (DocSet.Application.Grid.IGridRow)rows[r])
                .ToArray();
            var currentRow = LastFocusedRow ?? selectedRows.FirstOrDefault();
            return new GridSelectionSnapshot(rows, columnKeys, Cells.ToArray(), selectedRows, currentRow, CurrentColumnKey);
        }

        public void ShowSort(IReadOnlyList<DocSet.Application.Grid.ColumnSort> keys) { }

        public void FocusCell(DocSet.Application.Grid.IGridRow row, string columnKey)
        {
            LastFocusedRow = row;
            CurrentColumnKey = columnKey;
            int r = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                if (ReferenceEquals(rows[i], row)) { r = i; break; }
            }
            int c = Array.IndexOf(columnKeys.ToArray(), columnKey);
            Cells.Clear();
            if (r >= 0 && c >= 0) Cells.Add(new DocSet.Application.Grid.GridCell(r, c));
        }
    }

    private static ObjectCatalog CreateCatalogWithFixtures(out Guid rdId, out Guid matId, out Guid schemeId, out Guid normId)
    {
        var site = new ObjectSite { Name = "Тестовый объект H.3.2" };
        var rd = new DesignDocument { ObjectId = site.Id, Code = "РД-ОВ-01", Section = "Отопление" };
        var mat = new ObjectMaterial
        {
            ObjectId = site.Id,
            DisplayName = "Труба стальная Ду 50",
            Documents =
            [
                new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "П-101" },
            ],
        };
        var scheme = new SupportingDocument
        {
            ObjectId = site.Id,
            Kind = SupportingDocumentKind.ExecutiveScheme,
            Number = "ИС-01",
            Title = "Схема трубопровода",
        };
        var norm = new NormativeDocument { Designation = "СП 73.13330.2016", Title = "Внутренние санитарно-технические системы зданий" };
        rdId = rd.Id;
        matId = mat.Id;
        schemeId = scheme.Id;
        normId = norm.Id;

        return new ObjectCatalog(
            site,
            [],
            [],
            [],
            [],
            [mat],
            [scheme],
            [rd],
            [norm]);
    }

    private static bool VisibleButtonLabelsFit(DependencyObject root)
    {
        foreach (var button in VisualChildren<ButtonBase>(root)
            .Where(button => (button is Button or ToggleButton) && button is not CheckBox &&
                button.IsVisible && button.ActualWidth > 0 && button.ActualHeight > 0))
        {
            var buttonBounds = new Rect(button.RenderSize);
            foreach (var text in VisualChildren<TextBlock>(button)
                .Where(text => text.IsVisible && !string.IsNullOrWhiteSpace(text.Text)))
            {
                if (text.ActualWidth <= 0 || text.ActualHeight <= 0) return false;
                var textBounds = text.TransformToAncestor(button).TransformBounds(new Rect(text.RenderSize));
                if (textBounds.Left < -0.5 || textBounds.Top < -0.5 ||
                    textBounds.Right > buttonBounds.Width + 0.5 || textBounds.Bottom > buttonBounds.Height + 0.5)
                    return false;
                if (text.TextTrimming == TextTrimming.None || text.TextWrapping == TextWrapping.Wrap)
                {
                    var probe = new TextBlock
                    {
                        Text = text.Text,
                        FontFamily = text.FontFamily,
                        FontSize = text.FontSize,
                        FontWeight = text.FontWeight,
                        FontStyle = text.FontStyle,
                        TextWrapping = text.TextWrapping,
                    };
                    TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
                    probe.Measure(text.TextWrapping == TextWrapping.Wrap
                        ? new Size(text.ActualWidth, double.PositiveInfinity)
                        : new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (probe.DesiredSize.Height > text.ActualHeight + 0.75) return false;
                }
            }
        }
        return true;
    }

    private static bool VisibleGridCellsFit(DataGrid grid)
    {
        grid.UpdateLayout();
        var cells = VisualChildren<DataGridCell>(grid)
            .Where(cell => cell.IsVisible && cell.ActualHeight > 0)
            .Take(24)
            .ToArray();
        if (cells.Length == 0) return grid.Items.Count == 0;
        foreach (var cell in cells)
        {
            foreach (var text in VisualChildren<TextBlock>(cell)
                .Where(text => text.IsVisible && !string.IsNullOrWhiteSpace(text.Text)))
            {
                var probe = new TextBlock
                {
                    Text = text.Text,
                    FontFamily = text.FontFamily,
                    FontSize = text.FontSize,
                    FontWeight = text.FontWeight,
                    FontStyle = text.FontStyle,
                    Padding = text.Padding,
                };
                TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (probe.DesiredSize.Height > cell.ActualHeight + 0.5) return false;
            }
        }
        return true;
    }

    private static IEnumerable<T> VisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in VisualChildren<T>(child)) yield return nested;
        }
    }

    private static void EnsureWpfResources()
    {
        var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (app.Resources.MergedDictionaries.Count == 0)
        {
            foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                });
            }
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
