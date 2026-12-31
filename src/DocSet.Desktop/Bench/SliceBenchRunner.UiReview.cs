using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Library;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Bench;

internal sealed partial class SliceBenchRunner
{
    private void MarkUiReviewProgress(string step)
    {
        string path = Path.Combine(Path.GetDirectoryName(options.OutputPath)!, "ui-review-progress.log");
        File.AppendAllText(path, $"{DateTimeOffset.Now:O} {step}{Environment.NewLine}");
    }

    private async Task ReviewUiAsync()
    {
        UiSettings.Current.Theme = UiTheme.Light;
        ((App)System.Windows.Application.Current).ApplyAppearance();
        window.WindowState = WindowState.Normal;
        window.Width = 1360;
        window.Height = 850;
        window.Left = 0;
        window.Top = 0;
        AddText("Масштаб окна", $"{VisualTreeHelper.GetDpi(window).DpiScaleX:P0}", "фактический DPI окна");
        await Shot("00-start.png");
        await ReviewStartupAsync();
        var startupRail = (Border)window.FindName("NavigationRail");
        var startupLinks = ExcelGridController.FindVisualChildren<Button>(startupRail).ToArray();
        Check("Навигация доступна без открытого объекта", startupRail.IsVisible && startupRail.ActualWidth > 0 &&
            startupLinks.Length == Enum.GetValues<ShellSection>().Length &&
            startupLinks.All(b => !b.IsEnabled && b.ToolTip != null && ToolTipService.GetShowOnDisabled(b)), "");
        await CreateReviewObjectAsync();
        await NavigateUiAsync(ShellSection.Acts);
        await Shot("01-empty-acts.png");
        bool savedSidebar = shell.IsSidebarCollapsed;
        shell.IsSidebarCollapsed = false;
        foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
        foreach (var width in new[] { 460, 680, 1360 })
        {
            UiSettings.Current.Theme = theme;
            ((App)System.Windows.Application.Current).ApplyAppearance();
            window.Width = width;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var bar = (Border)window.FindName("TitleBar");
            var surface = ((SolidColorBrush)bar.Background).Color;
            var buttons = ExcelGridController.FindVisualChildren<Control>(bar)
                .Where(b => b.IsVisible && b is ButtonBase or MenuItem).ToArray();
            static double Luminance(Color color) => 0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;
            static double Contrast(Color a, Color b)
            {
                double ratio = (Luminance(a) + 0.05) / (Luminance(b) + 0.05);
                return Math.Max(ratio, 1 / ratio);
            }
            static string ControlId(Control control) =>
                AutomationProperties.GetAutomationId(control) is { Length: > 0 } id ? id : control.GetType().Name;
            static string DescribeControl(Control control)
            {
                var glyphs = ExcelGridController.FindVisualChildren<TextBlock>(control)
                    .Where(t => t.IsVisible && t.Text is [>= '\uE000' and <= '\uF8FF'])
                    .Select(t => t.Text).ToArray();
                string name = AutomationProperties.GetName(control);
                return $"glyph={(glyphs.Length > 0 ? string.Join(",", glyphs) : "нет")}, " +
                    $"name={(string.IsNullOrWhiteSpace(name) ? "нет" : name)}, " +
                    $"tooltip={(control.ToolTip is null ? "нет" : "есть")}";
            }
            static Color BackgroundOf(DependencyObject element, Color fallback)
            {
                for (DependencyObject? current = element; current is not null;
                     current = VisualTreeHelper.GetParent(current))
                {
                    Brush? background = current switch
                    {
                        Control control => control.Background,
                        Border border => border.Background,
                        Panel panel => panel.Background,
                        _ => null,
                    };
                    if (background is SolidColorBrush brush && brush.Color.A > 0)
                        return brush.Color;
                }
                return fallback;
            }
            var titleBarFailures = new List<string>();
            foreach (var control in buttons)
            {
                string description = DescribeControl(control);
                var bounds = control.TransformToAncestor(bar).TransformBounds(new Rect(control.RenderSize));
                if (!new Rect(bar.RenderSize).Contains(bounds))
                    titleBarFailures.Add($"[{ControlId(control)}] границы {bounds} вне {bar.RenderSize}; {description}");
                foreach (var text in ExcelGridController.FindVisualChildren<TextBlock>(control).Where(t => t.IsVisible))
                {
                    var background = BackgroundOf(text, surface);
                    double ratio = text.Foreground is SolidColorBrush brush ? Contrast(brush.Color, background) : 0;
                    if (ratio < 3)
                        titleBarFailures.Add($"[{ControlId(control)}] контраст {ratio:0.00} < 3 (фон {background}); {description}");
                }
            }
            var toggle = ExcelGridController.FindVisualChildren<Control>(bar)
                .FirstOrDefault(control => AutomationProperties.GetAutomationId(control) == "ToggleSidebarButton");
            bool toggleVisible = shell.ShowSidebarToggle;
            if (toggle is null || toggle.IsVisible != toggleVisible)
                titleBarFailures.Add($"[ToggleSidebarButton] видимость {toggle?.IsVisible} != ShowSidebarToggle {toggleVisible}" +
                    (toggle is null ? "; контрол не найден" : $"; {DescribeControl(toggle)}"));
            int expectedTitleControls = 10 + (toggleVisible ? 1 : 0);
            if (buttons.Length != expectedTitleControls)
                titleBarFailures.Add($"видимых контролов {buttons.Length}, ожидается {expectedTitleControls} " +
                    $"(тема {theme}, ширина {width}, окно {window.ActualWidth:0.#}, ids={string.Join(",", buttons.Select(ControlId))})");
            Check($"Верхняя строка {theme} {width}", titleBarFailures.Count == 0,
                titleBarFailures.Count == 0 ? $"контролов: {buttons.Length}" : string.Join("; ", titleBarFailures.Take(6)));
            var rail = (Border)window.FindName("NavigationRail");
            var links = ExcelGridController.FindVisualChildren<Button>(rail).Where(b => b.IsVisible).ToArray();
            Check($"Навигация {theme} {width}", rail.ActualWidth == (width < 900 ? 44 : 184) &&
                links.Length == Enum.GetValues<ShellSection>().Length &&
                links.All(b => b.ToolTip != null) && links.Count(b => Equals(b.Tag, true)) == 1 &&
                links.Any(b => Equals(b.Tag, true) && b.CommandParameter is ShellSection.Acts), "");
            bool compact = width < 900;
            var linkText = links.Select(b => (Button: b, Link: (SectionLink)b.DataContext,
                Text: ExcelGridController.FindVisualChildren<TextBlock>(b).ToArray())).ToArray();
            var glyphs = linkText.Select(item => item.Text.SingleOrDefault(t => t.Text == item.Link.Glyph)).ToArray();
            var groups = ExcelGridController.FindVisualChildren<TextBlock>(rail)
                .Where(t => t.Text is "ОБЪЕКТ" or "СПРАВОЧНИКИ").ToArray();
            var selected = links.FirstOrDefault(b => Equals(b.Tag, true));
            Check($"Навигация: подписи и акцент {theme} {width}",
                linkText.All(item => item.Text.Any(t => t.Text == item.Link.Title && t.IsVisible == !compact)) &&
                groups.Length == 2 && groups.All(t => t.IsVisible == !compact) &&
                glyphs.All(g => g is { IsVisible: true }) &&
                glyphs.Select(g => g!.TransformToAncestor(rail).Transform(new Point(0, 0)).X)
                    .All(x => Math.Abs(x - glyphs[0]!.TransformToAncestor(rail).Transform(new Point(0, 0)).X) < 1) &&
                selected is { BorderThickness.Left: > 0, BorderBrush: SolidColorBrush } &&
                selected.BorderBrush is SolidColorBrush accent && rail.Background is SolidColorBrush railBrush &&
                Contrast(accent.Color, railBrush.Color) >= 3, "");
            await Shot($"top-{theme}-{width}.png");
        }
        foreach (var theme in new[] { UiTheme.Dark, UiTheme.Light })
        {
            UiSettings.Current.Theme = theme;
            ((App)System.Windows.Application.Current).ApplyAppearance();
            window.Width = 420;
            window.Height = 340;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var rail = (Border)window.FindName("NavigationRail");
            var viewport = ExcelGridController.FindVisualChildren<ScrollContentPresenter>(rail).Single();
            var links = ExcelGridController.FindVisualChildren<Button>(rail).Where(b => b.IsVisible).ToArray();
            Check($"Навигация: границы значков {theme} 420x340",
                Math.Abs(window.ActualWidth - 420) < 2 && Math.Abs(window.ActualHeight - 340) < 2 &&
                links.Length == Enum.GetValues<ShellSection>().Length && links.All(button =>
                {
                    var link = (SectionLink)button.DataContext;
                    var glyph = ExcelGridController.FindVisualChildren<TextBlock>(button)
                        .SingleOrDefault(t => t.Text == link.Glyph);
                    if (glyph is not { IsVisible: true } || glyph.ActualWidth <= 0 || glyph.ActualHeight <= 0)
                        return false;
                    var glyphBounds = new Rect(glyph.RenderSize);
                    for (DependencyObject? ancestor = VisualTreeHelper.GetParent(glyph); ancestor != null;
                         ancestor = VisualTreeHelper.GetParent(ancestor))
                    {
                        if (ancestor is UIElement element &&
                            !new Rect(element.RenderSize).Contains(glyph.TransformToAncestor(element).TransformBounds(glyphBounds)))
                            return false;
                        if (ancestor == viewport)
                            return true;
                    }
                    return false;
                }), "");
        }
        window.Width = 1360;
        window.Height = 850;
        shell.IsSidebarCollapsed = savedSidebar;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Навигация: восстановление окна 1360x850",
            Math.Abs(window.ActualWidth - 1360) < 2 && Math.Abs(window.ActualHeight - 850) < 2, "");
        await NavigateUiAsync(ShellSection.Materials);
        await Shot("02-empty-materials.png");
        await CreateReviewMaterialAsync();
        File.WriteAllText(ReviewAttachmentPath, "Синтетический файл приложения для проверки реквизитов и открытия.");
        await AttachReviewDocumentAsync();
        SeedUiReview();
        await ReviewMaterialFoldersAsync();
        foreach (var section in Enum.GetValues<ShellSection>())
        {
            MarkUiReviewProgress($"sections:{section}:navigate:before");
            await NavigateUiAsync(section);
            MarkUiReviewProgress($"sections:{section}:navigate:after");
            if (section == ShellSection.Acts)
                Select(Acts.Editor.Rows[0]);
            await Shot($"10-{section}.png");
            MarkUiReviewProgress($"sections:{section}:actions:before");
            await ReviewActionsAsync(section);
            MarkUiReviewProgress($"sections:{section}:actions:after");
            MarkUiReviewProgress($"sections:{section}:width:420:before");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            window.Width = 420;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check($"Минимальная ширина {section}", Math.Abs(window.ActualWidth - 420) < 2 &&
                timer.Elapsed < TimeSpan.FromSeconds(2) && shell.Section == section &&
                shell.IsShellInspectorVisible == (shell.IsInspectorOpen && section is ShellSection.Object or ShellSection.Schemes), timer.Elapsed.ToString());
            MarkUiReviewProgress($"sections:{section}:width:420:after");
            bool wasOpen = shell.IsInspectorOpen;
            MarkUiReviewProgress($"sections:{section}:420:workspace:before");
            shell.IsInspectorOpen = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var workspace = (Grid)window.FindName("WorkspaceViews");
            var railBounds = ((Border)window.FindName("NavigationRail")).TransformToAncestor(window)
                .TransformBounds(new Rect(((Border)window.FindName("NavigationRail")).RenderSize));
            var workspaceBounds = workspace.TransformToAncestor(window).TransformBounds(new Rect(workspace.RenderSize));
            var visibleViews = workspace.Children.OfType<FrameworkElement>().Where(v => v.IsVisible).ToArray();
            var grids = ExcelGridController.FindVisualChildren<DataGrid>(workspace).Where(g => g.IsVisible).ToArray();
            bool expectedGrid = section switch
            {
                ShellSection.Object => grids.Length == 0,
                ShellSection.Acts => grids.Any(g => g.Name == "ActsGrid"),
                ShellSection.Schemes => grids.Any(g => g.Name == "SchemesGrid"),
                ShellSection.Materials => shell.Materials.ObjectMaterials is { } materials && grids.Any(g => ReferenceEquals(g.DataContext, materials)),
                ShellSection.Design => shell.Design is { } design && grids.Any(g => ReferenceEquals(g.DataContext, design.Grid)),
                ShellSection.Normative => shell.Normative is { } normative && grids.Any(g => ReferenceEquals(g.DataContext, normative.Grid)),
                ShellSection.People => shell.People is { } people && grids.Any(g => ReferenceEquals(g.DataContext, people.Persons)),
                ShellSection.Organizations => shell.Organizations is { } organizations && grids.Any(g => ReferenceEquals(g.DataContext, organizations.Grid)),
                _ => false,
            };
            bool scrollingWorks = true;
            foreach (var grid in grids)
            {
                var scroll = ExcelGridController.FindVisualChildren<ScrollViewer>(grid).FirstOrDefault();
                if (scroll == null || scroll.ViewportWidth <= 0) { scrollingWorks = false; continue; }
                if (scroll.ExtentWidth <= scroll.ViewportWidth + 1) continue;
                double originalOffset = scroll.HorizontalOffset;
                scroll.ScrollToHorizontalOffset(0);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                scroll.ScrollToHorizontalOffset(scroll.ScrollableWidth);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                scrollingWorks &= scroll.HorizontalOffset > 0;
                scroll.ScrollToHorizontalOffset(originalOffset);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            Check($"Доступность рабочей области {section} 420 DIP", workspaceBounds.Width > 0 && workspaceBounds.Height > 0 &&
                expectedGrid && scrollingWorks &&
                railBounds.Right <= workspaceBounds.Left + 1 && visibleViews.Length == 1 &&
                visibleViews[0].ActualWidth > 0 && visibleViews[0].ActualHeight > 0 &&
                new Rect(workspace.RenderSize).Contains(visibleViews[0].TransformToAncestor(workspace)
                    .TransformBounds(new Rect(visibleViews[0].RenderSize))) && grids.All(grid =>
                {
                    var bounds = grid.TransformToAncestor(workspace).TransformBounds(new Rect(grid.RenderSize));
                    var scroll = ExcelGridController.FindVisualChildren<ScrollViewer>(grid).FirstOrDefault();
                    return bounds.Width > 0 && bounds.Height > 0 && new Rect(workspace.RenderSize).Contains(bounds) &&
                        grids.Where(other => other != grid).All(other => !bounds.IntersectsWith(
                            other.TransformToAncestor(workspace).TransformBounds(new Rect(other.RenderSize)))) &&
                        scroll != null && scroll.ViewportWidth > 0 &&
                        (scroll.ExtentWidth <= scroll.ViewportWidth + 1 || scroll.ScrollableWidth > 0);
                }), $"Видимых таблиц: {grids.Length}");
            MarkUiReviewProgress($"sections:{section}:420:workspace:after");
            MarkUiReviewProgress($"sections:{section}:420:restore-inspector:before");
            shell.IsInspectorOpen = wasOpen;
            MarkUiReviewProgress($"sections:{section}:420:restore-inspector:after");
            MarkUiReviewProgress($"sections:{section}:width:1360:before");
            window.Width = 1360;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"sections:{section}:width:1360:after");
            Check($"Восстановление ширины {section}", shell.Section == section && Math.Abs(window.ActualWidth - 1360) < 2, "");
        }

        MarkUiReviewProgress("materials:1360:navigate:before");
        await NavigateUiAsync(ShellSection.Materials);
        MarkUiReviewProgress("materials:1360:navigate:after");
        MarkUiReviewProgress("materials:420:resize:before");
        window.Width = 420;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("materials:420:resize:after");
        var materialsView = window.MaterialsView;
        var materialInspector = (FrameworkElement)materialsView.FindName("MaterialInspectorPane");
        var materialsTables = (FrameworkElement)materialsView.FindName("TablesAndPickerGrid");
        var materialsCenter = (ColumnDefinition)materialsView.FindName("MainAreaColumn");
        var topMenu = (Menu)window.FindName("TopMenuBar");
        MarkUiReviewProgress("materials:420:initial-close:before");
        if (materialInspector.IsVisible)
            await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("materials:420:initial-close:after");
        bool globalInspectorOpen = shell.IsInspectorOpen;
        bool globalInspectorCollapsed = UiSettings.Current.InspectorCollapsed;
        MarkUiReviewProgress("materials:420:open:before");
        await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("materials:420:open:after");
        Check("Меню открывает инспектор материалов на 420 DIP", materialInspector.IsVisible && !materialsTables.IsVisible &&
            materialsTables.Visibility == Visibility.Collapsed &&
            materialsCenter.ActualWidth < 1 && shell.IsInspectorOpen == globalInspectorOpen &&
            UiSettings.Current.InspectorCollapsed == globalInspectorCollapsed, "");
        MarkUiReviewProgress("materials:420:check-open:before");
        var materialMenuItem = await ExpandTopMenuPathAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("materials:420:check-open:after");
        Check("Галочка меню показывает открытый инспектор материалов", materialMenuItem.IsChecked, "");
        MarkUiReviewProgress("materials:420:close:before");
        await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("materials:420:close:after");
        Check("Меню закрывает инспектор материалов на 420 DIP", !materialInspector.IsVisible && materialsTables.IsVisible &&
            materialsCenter.ActualWidth > 0 && shell.IsInspectorOpen == globalInspectorOpen &&
            UiSettings.Current.InspectorCollapsed == globalInspectorCollapsed, "");
        MarkUiReviewProgress("materials:420:check-closed:before");
        materialMenuItem = await ExpandTopMenuPathAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("materials:420:check-closed:after");
        Check("Галочка меню показывает закрытый инспектор материалов", !materialMenuItem.IsChecked, "");
        MarkUiReviewProgress("materials:420:close-menu:before");
        topMenu.Items.OfType<MenuItem>().Single().IsSubmenuOpen = false;
        MarkUiReviewProgress("materials:420:close-menu:after");
        foreach (double width in new[] { 420d, 1360d })
        {
            MarkUiReviewProgress($"materials:{width}:resize:before");
            window.Width = width;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"materials:{width}:resize:after");
            MarkUiReviewProgress($"materials:{width}:prepare-inspector:before");
            materialMenuItem = await ExpandTopMenuPathAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            if (!materialInspector.IsVisible)
                await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            materialMenuItem = await ExpandTopMenuPathAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"materials:{width}:prepare-inspector:after");
            bool visibleBeforeDocuments = materialInspector.IsVisible;
            bool checkedBeforeDocuments = materialMenuItem.IsChecked;
            bool shellBeforeDocuments = shell.IsInspectorOpen;
            bool collapsedBeforeDocuments = UiSettings.Current.InspectorCollapsed;
            MarkUiReviewProgress($"materials:{width}:close-menu-before-documents:before");
            foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;
            MarkUiReviewProgress($"materials:{width}:close-menu-before-documents:after");
            MarkUiReviewProgress($"materials:{width}:documents:before");
            shell.Materials.IsSelectedDocumentsTableMode = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            materialMenuItem = await ExpandTopMenuPathAsync(topMenu, true, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"materials:{width}:documents:after");
            bool disabledInDocuments = !materialMenuItem.IsEnabled && !materialMenuItem.IsChecked && !materialInspector.IsVisible && materialsTables.IsVisible;
            MarkUiReviewProgress($"materials:{width}:disabled-click:before");
            materialMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MarkUiReviewProgress($"materials:{width}:disabled-click:after");
            MarkUiReviewProgress($"materials:{width}:close-menu-before-restore:before");
            foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;
            MarkUiReviewProgress($"materials:{width}:close-menu-before-restore:after");
            MarkUiReviewProgress($"materials:{width}:restore:before");
            shell.Materials.IsSelectedDocumentsTableMode = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            materialMenuItem = await ExpandTopMenuPathAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"materials:{width}:restore:after");
            Check($"Инспектор материалов после таблицы документов {width} DIP",
                visibleBeforeDocuments && checkedBeforeDocuments && disabledInDocuments && materialMenuItem.IsEnabled &&
                materialInspector.IsVisible && materialMenuItem.IsChecked && materialsTables.IsVisible == (materialsView.ActualWidth >= 860) &&
                shell.IsInspectorOpen == shellBeforeDocuments &&
                UiSettings.Current.InspectorCollapsed == collapsedBeforeDocuments, "");
            MarkUiReviewProgress($"materials:{width}:close-menu-after-restore:before");
            foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;
            MarkUiReviewProgress($"materials:{width}:close-menu-after-restore:after");
        }
        MarkUiReviewProgress("acts:420:resize:before");
        window.Width = 420;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("acts:420:resize:after");
        MarkUiReviewProgress("acts:420:navigate:before");
        await NavigateUiAsync(ShellSection.Acts);
        Select(Acts.Editor.Rows[0]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("acts:420:navigate:after");
        var actsView = window.ActsView;
        var actsGrid = (DataGrid)actsView.FindName("ActsGrid");
        var actsDetails = (FrameworkElement)actsView.FindName("DetailsPanel");
        MarkUiReviewProgress("acts:420:initial-close:before");
        if (actsView.IsInspectorOpen)
            await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("acts:420:initial-close:after");
        MarkUiReviewProgress("acts:420:open:before");
        await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("acts:420:open:after");
        Check("Меню открывает инспектор актов на 420 DIP", actsView.IsInspectorOpen && actsDetails.IsVisible && !actsGrid.IsVisible, "");
        MarkUiReviewProgress("acts:420:close:before");
        await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
        MarkUiReviewProgress("acts:420:close:after");
        Check("Меню закрывает инспектор актов и возвращает таблицу", !actsView.IsInspectorOpen && !actsDetails.IsVisible &&
            actsGrid.IsVisible && actsGrid.ActualWidth > 0, "");
        foreach (bool closeFromMenu in new[] { true, false })
        {
            MarkUiReviewProgress($"acts:420:open-{closeFromMenu}:before");
            actsView.IsInspectorOpen = true;
            MarkUiReviewProgress($"acts:420:open-{closeFromMenu}:after");
            MarkUiReviewProgress($"acts:1360:resize-{closeFromMenu}:before");
            window.Width = 1360;
            MarkUiReviewProgress($"acts:1360:resize-{closeFromMenu}:after");
            MarkUiReviewProgress($"acts:1360:idle-{closeFromMenu}:before");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"acts:1360:idle-{closeFromMenu}:after");
            MarkUiReviewProgress($"acts:1360:open-{closeFromMenu}:before");
            shell.IsInspectorOpen = true;
            actsView.IsInspectorOpen = true;
            MarkUiReviewProgress($"acts:1360:open-{closeFromMenu}:after");
            MarkUiReviewProgress($"acts:1360:close-{closeFromMenu}:before");
            if (closeFromMenu)
                await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            else
                actsView.CloseInspector();
            MarkUiReviewProgress($"acts:1360:close-{closeFromMenu}:after");
            MarkUiReviewProgress($"acts:420:close-{closeFromMenu}:resize:before");
            window.Width = 420;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"acts:420:close-{closeFromMenu}:resize:after");
            Check($"Инспектор актов остаётся закрытым после расширения и сужения ({closeFromMenu})",
                !actsView.IsInspectorOpen && !actsDetails.IsVisible && actsGrid.IsVisible && actsGrid.ActualWidth > 0, "");
            MarkUiReviewProgress($"acts:420:restore-inspector-{closeFromMenu}:before");
            shell.IsInspectorOpen = false;
            MarkUiReviewProgress($"acts:420:restore-inspector-{closeFromMenu}:after");
        }
        MarkUiReviewProgress("acts:1360:resize:before");
        window.Width = 1360;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("acts:1360:resize:after");

        bool inspectorWasOpen = shell.IsInspectorOpen;
        double savedInspectorWidth = shell.InspectorWidth;
        foreach (var section in new[] { ShellSection.Acts, ShellSection.Materials })
        {
            MarkUiReviewProgress($"inspector:{section}:1360:navigate:before");
            await NavigateUiAsync(section);
            MarkUiReviewProgress($"inspector:{section}:1360:navigate:after");
            MarkUiReviewProgress($"inspector:{section}:1360:layout:before");
            shell.InspectorWidth = 510;
            shell.IsInspectorOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"inspector:{section}:1360:layout:after");
            bool IsSectionInspectorVisible() => section == ShellSection.Acts
                ? actsView.IsInspectorOpen && actsDetails.IsVisible
                : materialInspector.IsVisible;
            bool initiallyVisible = IsSectionInspectorVisible();
            MarkUiReviewProgress($"inspector:{section}:1360:close:before");
            await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"inspector:{section}:1360:close:after");
            bool closed = !shell.IsInspectorOpen && UiSettings.Current.InspectorCollapsed && !IsSectionInspectorVisible();
            MarkUiReviewProgress($"inspector:{section}:1360:open:before");
            await InvokeTopMenuCommandAsync(topMenu, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"inspector:{section}:1360:open:after");
            Check($"Меню закрывает и открывает инспектор {section} на 1360 DIP",
                initiallyVisible && closed && shell.IsInspectorOpen && !UiSettings.Current.InspectorCollapsed &&
                IsSectionInspectorVisible() && shell.InspectorWidth == 510 && UiSettings.Current.InspectorWidth == 510, "");
            MarkUiReviewProgress($"inspector:{section}:1360:design-navigate:before");
            await NavigateUiAsync(ShellSection.Design);
            MarkUiReviewProgress($"inspector:{section}:1360:design-navigate:after");
            MarkUiReviewProgress($"inspector:{section}:1360:design-menu:before");
            var disabledInspector = await ExpandTopMenuPathAsync(topMenu, true, "MenuCategoryView", "MenuViewInspector");
            MarkUiReviewProgress($"inspector:{section}:1360:design-menu:after");
            Check($"Команда инспектора недоступна и не отмечена после {section}",
                !disabledInspector.IsEnabled && !disabledInspector.IsChecked, "");
            MarkUiReviewProgress($"inspector:{section}:1360:design-close-menu:before");
            foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;
            MarkUiReviewProgress($"inspector:{section}:1360:design-close-menu:after");
            MarkUiReviewProgress($"inspector:{section}:1360:return-navigate:before");
            await NavigateUiAsync(section);
            MarkUiReviewProgress($"inspector:{section}:1360:return-navigate:after");
            MarkUiReviewProgress($"inspector:{section}:1360:return-layout:before");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"inspector:{section}:1360:return-layout:after");
            var sectionColumn = (ColumnDefinition)(section == ShellSection.Acts
                ? actsView.FindName("EditorColumn") : materialsView.FindName("InspectorColumn"));
            bool sectionVisible = IsSectionInspectorVisible();
            var materialsMainColumn = (ColumnDefinition)materialsView.FindName("MainAreaColumn");
            var materialsHost = (Grid)materialsView.FindName("WorkspaceHostGrid");
            Check($"Фактическая ширина инспектора {section} после переключения", sectionVisible &&
                Math.Abs(sectionColumn.ActualWidth - 510) < 2 && shell.InspectorWidth == 510,
                $"visible={sectionVisible}, actual={sectionColumn.ActualWidth:0.##}, width={sectionColumn.Width}, " +
                $"min={sectionColumn.MinWidth:0.##}, shell={shell.InspectorWidth:0.##}, settings={UiSettings.Current.InspectorWidth:0.##}, " +
                $"materialsWidth={materialsView.ActualWidth:0.##}, host={materialsHost.ActualWidth:0.##}, " +
                $"main={materialsMainColumn.ActualWidth:0.##}/{materialsMainColumn.Width}, " +
                $"splitter={materialsHost.ColumnDefinitions[1].ActualWidth:0.##}");
        }

        shell.InspectorWidth = 510;
        shell.IsInspectorOpen = true;
        foreach (var section in Enum.GetValues<ShellSection>())
        {
            MarkUiReviewProgress($"inspector:{section}:1360:navigate-all:before");
            await NavigateUiAsync(section);
            MarkUiReviewProgress($"inspector:{section}:1360:navigate-all:after");
            Check($"Инспектор раздела {section}",
                shell.IsShellInspectorVisible == (section is ShellSection.Object or ShellSection.Schemes) &&
                shell.IsInspectorOpen && shell.InspectorWidth == 510, "");
        }
        MarkUiReviewProgress("object:1360:inspector:before");
        await NavigateUiAsync(ShellSection.Object);
        var centerColumn = (ColumnDefinition)window.FindName("WorkspaceCenterColumn");
        var inspectorColumn = (ColumnDefinition)window.FindName("ShellInspectorColumn");
        MarkUiReviewProgress("object:420:resize:before");
        window.Width = 420;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("object:420:resize:after");
        Check("Инспектор на 420 DIP занимает рабочую область", centerColumn.ActualWidth < 1 && inspectorColumn.ActualWidth > 0, "");
        var inspector = (FrameworkElement)window.FindName("ShellInspector");
        var closeButton = ExcelGridController.FindVisualChildren<Button>(inspector)
            .SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "InspectorCloseButton");
        bool closeAccessible = closeButton is { IsVisible: true, IsEnabled: true } &&
            closeButton.ActualWidth > 0 && closeButton.ActualHeight > 0 &&
            new Rect(inspector.RenderSize).Contains(closeButton.TransformToAncestor(inspector).TransformBounds(new Rect(closeButton.RenderSize))) &&
            new Rect(window.RenderSize).Contains(closeButton.TransformToAncestor(window).TransformBounds(new Rect(closeButton.RenderSize)));
        var closeProvider = closeAccessible && closeButton != null
            ? new ButtonAutomationPeer(closeButton).GetPattern(PatternInterface.Invoke) as IInvokeProvider : null;
        MarkUiReviewProgress("object:420:close:before");
        closeProvider?.Invoke();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("object:420:close:after");
        Check("Закрытие инспектора на 420 DIP возвращает центр", closeProvider != null && !shell.IsInspectorOpen &&
            centerColumn.ActualWidth > 0 && inspectorColumn.ActualWidth < 1, "");
        MarkUiReviewProgress("object:420:reopen:before");
        shell.IsInspectorOpen = true;
        MarkUiReviewProgress("object:420:reopen:after");
        MarkUiReviewProgress("object:1360:resize:before");
        window.Width = 1360;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("object:1360:resize:after");
        Check("Ширина инспектора восстанавливается после сужения", centerColumn.ActualWidth > 0 &&
            Math.Abs(inspectorColumn.ActualWidth - 510) < 2 && shell.InspectorWidth == 510, "");
        MarkUiReviewProgress("object:960:sidebar:before");
        window.Width = 960;
        shell.IsSidebarCollapsed = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        double expandedWidth = inspectorColumn.ActualWidth;
        shell.IsSidebarCollapsed = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress("object:960:sidebar:after");
        Check("Инспектор пересчитывается при сворачивании навигации",
            double.IsFinite(expandedWidth) && double.IsFinite(inspectorColumn.ActualWidth) &&
            inspectorColumn.ActualWidth > expandedWidth && shell.InspectorWidth == 510, "");
        shell.IsSidebarCollapsed = savedSidebar;
        MarkUiReviewProgress("object:1360:restore-width:before");
        window.Width = 1360;
        MarkUiReviewProgress("object:1360:restore-width:after");
        shell.InspectorWidth = savedInspectorWidth;
        shell.IsInspectorOpen = inspectorWasOpen;
        MarkUiReviewProgress("object:1360:inspector:after");

        MarkUiReviewProgress("schemes:1360:navigate:before");
        await NavigateUiAsync(ShellSection.Schemes);
        MarkUiReviewProgress("schemes:1360:navigate:after");
        MarkUiReviewProgress("schemes:1360:find:before");
        shell.Schemes.OpenFindCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("В схемах поиск открывается поверх реестра", shell.Schemes.IsFindBarOpen &&
            ExcelGridController.FindVisualChildren<Controls.InlineFindReplaceBar>(window).Any(bar => bar.IsVisible), "");
        shell.Schemes.IsFindBarOpen = false;
        MarkUiReviewProgress("schemes:1360:find:after");

        MarkUiReviewProgress($"materials:{window.Width}:schemes-transition:before");
        shell.Section = ShellSection.Materials;
        MarkUiReviewProgress($"materials:{window.Width}:schemes-transition:after");
        MarkUiReviewProgress($"materials:{window.Width}:library-enable:before");
        shell.Materials.IsLibraryMode = true;
        MarkUiReviewProgress($"materials:{window.Width}:library-enable:after");
        MarkUiReviewProgress($"materials:{window.Width}:library-shot:before");
        await Shot("21-library.png");
        MarkUiReviewProgress($"materials:{window.Width}:library-shot:after");
        shell.Materials.IsLibraryMode = false;
        shell.Section = ShellSection.Acts;
        var first = Acts.Editor.Rows[0];
        Select(first);
        Check("Выбор строки открывает состав выбранного акта", Acts.ActEditor?.Row == first, "");
        await CheckTableEditsAsync(first);
        await CaptureEditorTabsAsync("30");
        await ReviewFilesAsync();
        await ReviewBatchAsync();
        await ReviewFileLifecycleAsync();
        await ReviewCloudRecognitionAsync();

        var collapse = FindButton(window, b => b.Command == shell.ToggleSidebarCommand);
        Invoke(collapse);
        await Shot("50-collapsed.png");
        Check("Ручное сворачивание навигации сохраняется", shell.IsSidebarCompact && ReviewSettings().SidebarCollapsed, "");
        Invoke(collapse);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        foreach (int width in new[] { 960, 680, 540, 420 })
        {
            window.Width = width;
            window.Height = width switch { 420 => 420, 540 => 480, _ => 700 };
            foreach (var section in new[] { ShellSection.Acts, ShellSection.Materials, ShellSection.Object, ShellSection.People })
            {
                shell.Section = section;
                await Shot($"60-{width}-{section}.png");
            }
            AddText($"Окно {width} DIP", $"{window.ActualWidth:0} × {window.ActualHeight:0}", "фактический размер");
            Check($"Ширина {width} DIP и автоматическая навигация", Math.Abs(window.ActualWidth - width) < 2 &&
                shell.IsSidebarCompact == (width < 900), "");
        }
        await ReviewCompactDetailsAsync();
        await ReviewAppearanceAsync();
        await ReviewFontScaleAsync();
        // Windows can cap the requested window width on a small virtual display.
        // Give the split views room for both panels using the normal navigation toggle.
        bool wasCollapsed = shell.IsSidebarCollapsed;
        try
        {
            if (window.ActualWidth < 1200 && !wasCollapsed)
            {
                Invoke(collapse);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            await ReviewActsWorkspaceH32Async();
            await ReviewMaterialsWorkspaceH33Async();
        }
        finally { shell.IsSidebarCollapsed = wasCollapsed; }
        await ReviewSettingsRecognitionBatchH34Async();
        await ReviewFeedbackConsentAsync();
        Check("Выбранный раздел сохраняется в профиле", ReviewSettings().LastSection == shell.Section, "");
        Check("Сохранённый объект без незафиксированных правок", !Acts.HasUnsavedChanges, "");
    }

    private async Task ReviewActionsAsync(ShellSection section)
    {
        var settings = UiSettings.Current;
        var original = (window.Width, settings.ToolbarLabelMode);
        bool inspectorOpen = shell.IsInspectorOpen;
        if (shell.IsShellInspectorVisible) shell.IsInspectorOpen = false;
        var folders = ExcelGridController.FindVisualChildren<Expander>(window)
            .FirstOrDefault(e => e.IsVisible && Equals(e.Header, "Папки и шаблоны объекта"));
        bool expanded = folders?.IsExpanded == true;
        if (folders != null) folders.IsExpanded = true;
        try
        {
            foreach (int width in new[] { 1360, 680, 460 })
            foreach (var mode in Enum.GetValues<ToolbarLabelMode>())
            {
                MarkUiReviewProgress($"actions:{section}:{width}:{mode}:change:before");
                window.Width = width;
                settings.ToolbarLabelMode = mode;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                MarkUiReviewProgress($"actions:{section}:{width}:{mode}:change:after");
                var actions = ExcelGridController.FindVisualChildren<ButtonBase>(window)
                    .Where(b => b.IsVisible && (ActionLabels.GetGlyph(b) != null ||
                        b.Content is StackPanel stack && stack.Children.OfType<TextBlock>().Any(t => t.Name.EndsWith("ButtonLabel")))).ToArray();
                var actionFailures = new List<string>();
                foreach (var button in actions)
                {
                    var texts = ExcelGridController.FindVisualChildren<TextBlock>(button).ToArray();
                    var scope = ActionLabels.FindScope(button);
                    var effective = ActionLabels.GetEffectiveLabels(button);
                    bool show = scope is not null && scope.ActualWidth > 0 &&
                        ActionLabels.Show(mode, scope.ActualWidth, settings.BaseFontSize);
                    var expected = show ? Visibility.Visible : Visibility.Collapsed;
                    bool hasGlyph = texts.Any(t => t.IsVisible && t.Text is [>= '\uE000' and <= '\uF8FF']);
                    bool hasName = !string.IsNullOrWhiteSpace(AutomationProperties.GetName(button));
                    bool hasTooltip = button.ToolTip is not null;
                    bool labelMatches = texts.Any(t => (t.Name.EndsWith("ButtonLabel", StringComparison.Ordinal) ||
                            t.Text == button.Content?.ToString()) && t.Visibility == expected && t.Visibility == effective);
                    bool scopeMatches = scope is not null && scope.ActualWidth > 0 && effective == expected;
                    if (scopeMatches && labelMatches && hasGlyph && hasName && hasTooltip) continue;
                    string id = AutomationProperties.GetAutomationId(button) is { Length: > 0 } automationId
                        ? automationId
                        : button.Name is { Length: > 0 } name ? name : button.GetType().Name;
                    var bounds = scope is not null
                        ? button.TransformToAncestor(scope).TransformBounds(new Rect(button.RenderSize))
                        : new Rect(button.RenderSize);
                    string scopeText = scope is null
                        ? "нет"
                        : $"{scope.GetType().Name}:{scope.ActualWidth:0.#}";
                    var labelText = texts.FirstOrDefault(t => t.Name.EndsWith("ButtonLabel", StringComparison.Ordinal) ||
                        t.Text == button.Content?.ToString());
                    string labelVisibility = labelText?.Visibility.ToString() ?? "нет";
                    DependencyObject? labelsOwner = null;
                    for (DependencyObject? current = button; current is not null;
                         current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
                    {
                        if (current.ReadLocalValue(ActionLabels.LabelsProperty) == DependencyProperty.UnsetValue) continue;
                        labelsOwner = current;
                        break;
                    }
                    string labelsOwnerText = labelsOwner switch
                    {
                        FrameworkElement element => $"{element.GetType().Name}:{element.ActualWidth:0.#}",
                        null => "нет",
                        _ => labelsOwner.GetType().Name,
                    };
                    actionFailures.Add($"{id}: scope={scopeText}, bounds={bounds}, " +
                        $"labels={effective}/{expected}, labelVisibility={labelVisibility}, labelsOwner={labelsOwnerText}, " +
                        $"glyph={hasGlyph}, name={hasName}, tooltip={hasTooltip}");
                }
                Check($"Команды {section} {width} {mode}", actions.Length > 0 && actionFailures.Count == 0,
                    actionFailures.Count == 0
                        ? $"Кнопок с шаблоном: {actions.Length}"
                        : $"Провалено {actionFailures.Count} из {actions.Length} (режим {mode}, окно {width}, шрифт {settings.BaseFontSize:0.##}): " +
                          string.Join("; ", actionFailures.Take(5)));
            }
        }
        finally
        {
            MarkUiReviewProgress($"actions:{section}:{original.Width}:{original.ToolbarLabelMode}:restore:before");
            (window.Width, settings.ToolbarLabelMode) = original;
            shell.IsInspectorOpen = inspectorOpen;
            if (folders != null) folders.IsExpanded = expanded;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            MarkUiReviewProgress($"actions:{section}:{original.Width}:{original.ToolbarLabelMode}:restore:after");
        }
    }

    private async Task ReviewFeedbackConsentAsync()
    {
        var menu = (Menu)window.FindName("TopMenuBar");
        var dialog = await OpenTopMenuDialogAsync(menu, "Обратная связь", "MenuCategoryHelp", "MenuHelpFeedback");
        try
        {
            var content = (FrameworkElement)dialog.Content;
            var consent = ExcelGridController.FindVisualChildren<CheckBox>(dialog)
                .Single(box => AutomationProperties.GetAutomationId(box) == "FeedbackDiagnosticsConsent");
            foreach (double width in new[] { dialog.Width, dialog.MinWidth })
            {
                dialog.Width = width;
                dialog.UpdateLayout();
                var bounds = consent.TransformToAncestor(content).TransformBounds(new Rect(consent.RenderSize));
                Check($"Согласие на диагностику полностью видно при ширине формы {width:0} DIP",
                    consent.IsChecked == false && !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 &&
                    new Rect(content.RenderSize).Contains(bounds), "");
            }
        }
        finally { dialog.Close(); }
        await UntilAsync(() => !dialog.IsVisible);
    }

    private async Task ReviewStartupAsync()
    {
        Check("Пустая рабочая папка открывает стартовый экран и создаёт библиотеку",
            shell.IsWorkspaceReady && !shell.HasObject && shell.Objects.Count == 0 && shell.Recent.Count == 0 &&
            File.Exists(Path.Combine(options.Workspace, "_library", SqliteLibrary.FileName)), shell.WorkspaceRoot);

        var menu = (Menu)window.FindName("TopMenuBar");
        window.UpdateLayout();
        var root = menu.Items.OfType<MenuItem>().Single();
        var rootPeer = (IExpandCollapseProvider)new MenuItemAutomationPeer(root).GetPattern(PatternInterface.ExpandCollapse)!;
        rootPeer.Expand();
        await UntilAsync(() => root.IsSubmenuOpen);
        var categories = root.Items.OfType<MenuItem>().ToArray();
        bool categoriesOpen = menu.IsVisible && window.IsCompactMenuMode && categories.Length == 6;
        foreach (var category in categories)
        {
            var bounds = new Rect(category.RenderSize);
            categoriesOpen &= category.IsVisible && !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
            var expand = (IExpandCollapseProvider)new MenuItemAutomationPeer(category).GetPattern(PatternInterface.ExpandCollapse)!;
            expand.Expand();
            await UntilAsync(() => category.IsSubmenuOpen);
            categoriesOpen &= category.IsSubmenuOpen;
            expand.Collapse();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        rootPeer.Collapse();
        string[] expectedCategories = ["Файл", "Правка", "Вид", "Настройки", "Инструменты", "Справка"];
        var allMenuItems = EnumerateMenuItems(menu).ToArray();
        bool russianTermsOk = allMenuItems.All(item =>
        {
            string header = item.Header?.ToString() ?? "";
            return !header.Contains("Backup", StringComparison.OrdinalIgnoreCase) &&
                   !header.Contains("Undo", StringComparison.OrdinalIgnoreCase) &&
                   !header.Contains("Redo", StringComparison.OrdinalIgnoreCase) &&
                   !header.Contains("Compact", StringComparison.OrdinalIgnoreCase);
        });
        bool fontLabelsPoints = UiSettings.AllowedBaseFontSizes.All(size =>
        {
            var item = FindMenuItemById(menu, $"MenuFont{size:0}");
            string header = item?.Header?.ToString() ?? "";
            return header == UiSettings.FontSizeLabel(size) &&
                   header.StartsWith(UiSettings.FormatFontSize(size), StringComparison.Ordinal) &&
                   header.IndexOf("пт", StringComparison.Ordinal) is >= 0 &&
                   header.IndexOf("пт", StringComparison.Ordinal) < header.IndexOf("DIP", StringComparison.Ordinal);
        });
        Check("Меню содержит 6 категорий, устойчивые идентификаторы, подписи шрифта в пт с DIP в скобках и русскую терминологию",
            categoriesOpen && fontLabelsPoints && categories.Select(item => item.Header?.ToString()).SequenceEqual(expectedCategories) &&
            FindMenuItemById(menu, "MenuFileChooseWorkspace") is not null &&
            FindMenuItemById(menu, "MenuFileBackupWorkspace")?.Header?.ToString()?.Contains("резервную копию", StringComparison.OrdinalIgnoreCase) == true &&
            FindMenuItemById(menu, "MenuEditUndo")?.Header?.ToString() == "Отменить" &&
            FindMenuItemById(menu, "MenuEditRedo")?.Header?.ToString() == "Повторить" &&
            FindMenuItemById(menu, "MenuDensity25")?.Header?.ToString()?.Contains("Компактный", StringComparison.Ordinal) == true &&
            FindMenuItemById(menu, "MenuSettingsAi")?.Header?.ToString() == "Распознавание и ИИ" &&
            FindMenuItemById(menu, "MenuToolsAiTesting")?.Header?.ToString() == "Тестирование ИИ…" &&
            russianTermsOk &&
            allMenuItems.All(item => !Equals(item.Header, "Технические инструменты")), "");
        var dialog = await OpenTopMenuDialogAsync(menu, "Просмотр — О программе DocSet", "MenuCategoryHelp", "MenuHelpAbout");
        var text = ExcelGridController.FindVisualChildren<TextBox>(dialog).Single(box => box.IsVisible).Text.ReplaceLineEndings("\n");
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var revision = version?.Split('+', 2).ElementAtOrDefault(1);
        Check("О программе показывает версию, Git-ревизию, EXE, рабочую папку и библиотеку",
            version is not null && text.Contains($"Версия сборки\n{version}", StringComparison.Ordinal) &&
            revision is not null && text.Contains($"Git-ревизия сборки\n{revision}", StringComparison.Ordinal) &&
            text.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase) &&
            text.Contains($"Рабочая папка\n{shell.WorkspaceRoot}", StringComparison.OrdinalIgnoreCase) &&
            text.Contains(Path.Combine(shell.WorkspaceRoot, "_library", SqliteLibrary.FileName), StringComparison.OrdinalIgnoreCase), "");
        Invoke(FindButton(dialog, button => Equals(button.Content, "Закрыть")));
        await UntilAsync(() => !dialog.IsVisible);

        // Проверка доступности команд верхнего меню в узком окне (680 и 460 DIP) через UI Automation.
        double previousWidth = window.Width;
        bool narrowMenuOk = true;
        try
        {
            foreach (double narrowWidth in new[] { 680.0, 460.0 })
            {
                window.Width = narrowWidth;
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var narrowBounds = new Rect(window.RenderSize);
                var compactRoot = menu.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => Equals(AutomationProperties.GetAutomationId(item), "CompactMenuButton"));
                bool rootVisible = shell.IsVeryNarrowWindow && shell.HideSaveLabel && window.IsCompactMenuMode &&
                    menu.IsVisible && compactRoot is { IsVisible: true };
                if (rootVisible)
                {
                    var rootRect = compactRoot!.TransformToAncestor(window).TransformBounds(new Rect(compactRoot.RenderSize));
                    rootVisible &= !rootRect.IsEmpty && rootRect.Width > 0 && rootRect.Height > 0 && narrowBounds.Contains(rootRect);
                }
                var narrowAbout = await OpenTopMenuDialogAsync(menu, "Просмотр — О программе DocSet", "MenuCategoryHelp", "MenuHelpAbout");
                narrowMenuOk &= rootVisible && narrowAbout.IsVisible;
                Invoke(FindButton(narrowAbout, button => Equals(button.Content, "Закрыть")));
                await UntilAsync(() => !narrowAbout.IsVisible);
            }
        }
        finally
        {
            window.Width = previousWidth;
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        Check("В узком окне (680 и 460 DIP) команды верхнего меню доступны через UI Automation и восстанавливаются при расширении",
            narrowMenuOk && window.IsCompactMenuMode && menu.Items.OfType<MenuItem>().Single().Items.Count == 6, "");
    }

    private Task<MenuItem> ExpandTopMenuPathAsync(Menu topMenu, params string[] pathIds) =>
        ExpandTopMenuPathAsync(topMenu, false, pathIds);

    private async Task<MenuItem> ExpandTopMenuPathAsync(Menu topMenu, bool allowDisabled, params string[] pathIds)
    {
        MarkUiReviewProgress($"menu:{window.Width}:update-layout:before");
        window.UpdateLayout();
        MarkUiReviewProgress($"menu:{window.Width}:update-layout:after");
        MarkUiReviewProgress($"menu:{window.Width}:idle:before");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress($"menu:{window.Width}:idle:after");
        if (!topMenu.IsVisible)
            throw new InvalidOperationException("Верхнее меню TopMenuBar скрыто.");
        ItemsControl current = topMenu;
        if (window.IsCompactMenuMode)
        {
            var compactRoot = topMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(AutomationProperties.GetAutomationId(item), "CompactMenuButton"));
            MarkUiReviewProgress($"menu:{window.Width}:compact:before");
            await UntilAsync(() => compactRoot.IsVisible);
            ((IExpandCollapseProvider)new MenuItemAutomationPeer(compactRoot).GetPattern(PatternInterface.ExpandCollapse)!).Expand();
            await UntilAsync(() => compactRoot.IsSubmenuOpen);
            MarkUiReviewProgress($"menu:{window.Width}:compact:after");
            current = compactRoot;
        }
        for (int i = 0; i < pathIds.Length - 1; i++)
        {
            var parent = current.Items.OfType<MenuItem>()
                .Single(item => Equals(AutomationProperties.GetAutomationId(item), pathIds[i]));
            MarkUiReviewProgress($"menu:{window.Width}:level-{i}:before");
            await UntilAsync(() => parent.IsVisible);
            ((IExpandCollapseProvider)new MenuItemAutomationPeer(parent).GetPattern(PatternInterface.ExpandCollapse)!).Expand();
            await UntilAsync(() => parent.IsSubmenuOpen);
            MarkUiReviewProgress($"menu:{window.Width}:level-{i}:after");
            current = parent;
        }
        var target = current.Items.OfType<MenuItem>()
            .Single(item => Equals(AutomationProperties.GetAutomationId(item), pathIds[^1]));
        MarkUiReviewProgress($"menu:{window.Width}:target:before");
        await UntilAsync(() => target.IsVisible && (allowDisabled || target.IsEnabled));
        MarkUiReviewProgress($"menu:{window.Width}:target:after");
        return target;
    }

    private async Task InvokeTopMenuCommandAsync(Menu topMenu, params string[] pathIds)
    {
        var target = await ExpandTopMenuPathAsync(topMenu, pathIds);
        var peer = new MenuItemAutomationPeer(target);
        MarkUiReviewProgress($"menu:{window.Width}:invoke:before");
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            invoke.Invoke();
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
            toggle.Toggle();
        else
            throw new InvalidOperationException($"Пункт меню {pathIds[^1]} не поддерживает Invoke/Toggle.");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        MarkUiReviewProgress($"menu:{window.Width}:invoke:after");
    }

    private async Task<Window> OpenTopMenuDialogAsync(Menu topMenu, string title, params string[] pathIds)
    {
        var target = await ExpandTopMenuPathAsync(topMenu, pathIds);
        var peer = new MenuItemAutomationPeer(target);
        var invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!;
        _ = window.Dispatcher.InvokeAsync(() => invoke.Invoke());
        return await WaitForDialogAsync(title);
    }

    private static bool VisibleButtonLabelsFit(DependencyObject root)
    {
        foreach (var button in ExcelGridController.FindVisualChildren<ButtonBase>(root)
            .Where(button => (button is Button or ToggleButton) && button is not CheckBox &&
                button.IsVisible && button.ActualWidth > 0 && button.ActualHeight > 0))
        {
            var buttonBounds = new Rect(button.RenderSize);
            foreach (var text in ExcelGridController.FindVisualChildren<TextBlock>(button)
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
        var cells = ExcelGridController.FindVisualChildren<DataGridCell>(grid)
            .Where(cell => cell.IsVisible && cell.ActualHeight > 0)
            .Take(24)
            .ToArray();
        if (cells.Length == 0) return grid.Items.Count == 0;
        var probe = new TextBlock { TextWrapping = TextWrapping.NoWrap };
        foreach (var cell in cells)
        {
            foreach (var text in ExcelGridController.FindVisualChildren<TextBlock>(cell).Where(t => t.IsVisible && !string.IsNullOrEmpty(t.Text)))
            {
                probe.FontFamily = text.FontFamily;
                probe.FontSize = text.FontSize;
                probe.FontWeight = text.FontWeight;
                probe.FontStyle = text.FontStyle;
                probe.Padding = text.Padding;
                probe.Text = text.Text;
                TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (probe.DesiredSize.Height > cell.ActualHeight + 0.5)
                    return false;
            }
        }
        return true;
    }

    private static IEnumerable<MenuItem> EnumerateMenuItems(ItemsControl root)
    {
        foreach (var item in root.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (var child in EnumerateMenuItems(item))
                yield return child;
        }
    }

    private static MenuItem? FindMenuItemById(ItemsControl root, string automationId)
        => EnumerateMenuItems(root).FirstOrDefault(item => Equals(AutomationProperties.GetAutomationId(item), automationId));

    private UiSettings ReviewSettings() => new(Path.Combine(options.Workspace, "ui-settings.json"));

    private string ReviewAttachmentPath => Path.Combine(options.Workspace, "Приложение к учебному объекту.txt");

    private static Button FindButton(DependencyObject root, Func<Button, bool> predicate)
        => ExcelGridController.FindVisualChildren<Button>(root).Single(button => button.IsVisible && predicate(button));

    private static void Invoke(Button button)
        => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();

    private static void SetValue(TextBox box, string value)
        => ((IValueProvider)new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)!).SetValue(value);

    private static void Toggle(ToggleButton button)
        => ((IToggleProvider)new ToggleButtonAutomationPeer(button).GetPattern(PatternInterface.Toggle)!).Toggle();

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; !condition(); attempt++)
        {
            if (attempt == 160) throw new TimeoutException("Интерфейс не перешёл в ожидаемое состояние.");
            await Task.Delay(50);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task<Window> WaitForDialogAsync(string title, Window? owner = null)
    {
        Window? dialog = null;
        await UntilAsync(() =>
        {
            dialog = System.Windows.Application.Current.Windows.OfType<Window>()
                .SingleOrDefault(w => w.Owner == (owner ?? window) && w.Title == title && w.IsVisible);
            return dialog?.IsLoaded == true;
        });
        return dialog!;
    }

    private async Task NavigateUiAsync(ShellSection section)
    {
        Invoke(FindButton(window, button => button.Command == shell.ShowSectionCommand && Equals(button.CommandParameter, section)));
        await UntilAsync(() => shell.Section == section);
        var workspace = (Grid)window.FindName("WorkspaceViews");
        Check($"UI Automation открывает раздел {section}", workspace.Children.Cast<UIElement>().Count(child => child.IsVisible) == 1, "");
    }

    private async Task CreateReviewObjectAsync()
    {
        Invoke(FindButton(window, button => Equals(button.Content, "Создать строительство")));
        var site = await WaitForDialogAsync("Новое строительство");
        SetValue(ExcelGridController.FindVisualChildren<TextBox>(site).Single(box => box.IsVisible), "Учебное строительство");
        Invoke(FindButton(site, button => Equals(button.Content, "Создать")));
        await UntilAsync(() => !site.IsVisible && shell.ObjectGroups.Count == 1);
        var group = ExcelGridController.FindVisualChildren<Expander>(window).Single(expander => expander.IsVisible);
        var expand = (IExpandCollapseProvider)new ExpanderAutomationPeer(group).GetPattern(PatternInterface.ExpandCollapse)!;
        expand.Collapse();
        await UntilAsync(() => !group.IsExpanded);
        expand.Expand();
        await UntilAsync(() => group.IsExpanded);
        Check("UI Automation сворачивает и раскрывает строительство", group.Header?.ToString() == "Учебное строительство", "");

        Invoke(FindButton(window, button => Equals(button.Content, "+ Рабочий объект")));
        var dialog = await WaitForDialogAsync("Новый рабочий объект");
        SaveWindowPng(Path.Combine(ScreensFolder, "40-create.png"), dialog);
        var fields = ExcelGridController.FindVisualChildren<TextBox>(dialog).Where(box => box.IsVisible).ToArray();
        SetValue(fields[0], "Подрядчик «Север»");
        SetValue(fields[1], "Учебный корпус «Север»");
        SetValue(fields[2], "Проверочная улица, 12");
        Invoke(FindButton(dialog, button => Equals(button.Content, "Создать")));
        await UntilAsync(() => !dialog.IsVisible && shell.HasObject);
        Check("UI Automation создаёт рабочую базу внутри строительства с отдельным наименованием для ИД",
            Acts.Session!.Catalog.Site.Name == "Учебный корпус «Север»" &&
            Acts.Session.Location.ConstructionSiteId == shell.ObjectGroups.Single().Id &&
            Acts.Session.Location.Name == "Подрядчик «Север»", "");
    }

    private async Task CreateReviewMaterialAsync()
    {
        var materials = ExcelGridController.FindVisualChildren<MaterialsView>(window).Single(view => view.IsVisible);
        var pickerToggle = (ToggleButton)materials.FindName("LibraryPanelToggle");
        Toggle(pickerToggle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("22-library-picker.png");
        var tabs = ExcelGridController.FindVisualChildren<TabControl>(materials).Single(control => control.IsVisible);
        tabs.SelectedIndex = 1;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var fields = ExcelGridController.FindVisualChildren<TextBox>(tabs).Where(box => box.IsVisible).ToArray();
        SetValue(fields[0], "Труба стальная оцинкованная · Ду 50");
        SetValue(fields[1], "Учебный трубный завод");
        Invoke(FindButton(tabs, button => Equals(button.Content, "Создать и добавить")));
        await UntilAsync(() => Acts.Data!.Catalog.ObjectMaterials.Count == 1);
        Check("UI Automation создаёт карточку и добавляет объектный снимок", Acts.Data!.Catalog.Materials.Count == 1, "");
        Toggle(pickerToggle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task AttachReviewDocumentAsync()
    {
        var material = Acts.Data!.Catalog.ObjectMaterials.Single();
        var rows = ExcelGridController.FindVisualChildren<RecordGridView>(window)
            .Single(view => view.IsVisible && ReferenceEquals(view.DataContext, shell.Materials.ObjectMaterials));
        rows.Table.FocusCell(Acts.Data.ObjectMaterials.RowOf(material)!, "DisplayName");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Invoke(FindButton(window, button => Equals(button.Content, "Добавить документ…")));
        var dialog = await WaitForDialogAsync("Добавить документ");
        SaveWindowPng(Path.Combine(ScreensFolder, "23-add-document.png"), dialog);
        var fields = ExcelGridController.FindVisualChildren<Control>(dialog)
            .Where(control => control.ReadLocalValue(AutomationProperties.LabeledByProperty) is TextBlock)
            .ToDictionary(control => ((TextBlock)control.ReadLocalValue(AutomationProperties.LabeledByProperty)).Text);
        var kind = (ComboBox)fields["Тип документа *"];
        ((IValueProvider)new ComboBoxAutomationPeer(kind).GetPattern(PatternInterface.Value)!).SetValue("Сертификат соответствия");
        SetValue((TextBox)fields["Номер"], "УЧ-205");
        SetValue((TextBox)fields["Дата документа"], "15.09.2026");
        SetValue((TextBox)fields["Действует с"], "16.09.2026");
        SetValue((TextBox)fields["Действует до"], "2029");
        SetValue((TextBox)fields["Листов"], "1");
        string certificate = Path.Combine(options.Workspace, "Сертификат.pdf");
        using (var pdf = new PdfDocumentBuilder())
        {
            var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
            pdf.AddPage(PageSize.A4).AddText("Synthetic certificate QA-205", 18, new PdfPoint(70, 730), font);
            File.WriteAllBytes(certificate, pdf.Build());
        }
        SetValue(ExcelGridController.FindVisualChildren<TextBox>(dialog)
            .Single(box => AutomationProperties.GetAutomationId(box) == "File"), certificate);
        Invoke(FindButton(dialog, button => Equals(button.Content, "Создать")));
        await UntilAsync(() => !dialog.IsVisible);
        await UntilAsync(() => !shell.Materials.IsAttachingMaterialBatch && material.Documents.Any(d => d.Number == "УЧ-205"));
        Check("UI Automation добавляет сертификат с файлом за один проход", material.Documents.Any(d =>
            d.Kind == "Сертификат соответствия" && d.Number == "УЧ-205" && Acts.Data.Inspect(d).Available), "");
        var document = material.Documents.Single(d => d.Number == "УЧ-205");
        var dates = document.Dates;
        Check("UI Automation сохраняет три даты независимо", dates.DocumentDate?.Value == new MaterialDateValue(2026, 9, 15) &&
            dates.ValidFrom?.Value == new MaterialDateValue(2026, 9, 16) &&
            dates.ValidUntil?.Value == new MaterialDateValue(2029), "");
        var materials = ExcelGridController.FindVisualChildren<MaterialsView>(window).Single(view => view.IsVisible);
        var docModeToggle = (ToggleButton)materials.FindName("DocumentMode");
        Toggle(docModeToggle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var documentGrid = ExcelGridController.FindVisualChildren<RecordGridView>(window)
            .Single(view => view.IsVisible && ReferenceEquals(view.DataContext, shell.Materials.ObjectDocuments));
        var row = Acts.Data.ObjectDocuments.RowOf(document)!;
        documentGrid.Table.FocusCell(row, "Date");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var columns = Acts.Data.ObjectDocuments.Columns;
        Check("В таблице есть два столбца дат документа", columns.Get("Date")?.Header == "Дата документа / с" &&
            columns.Get("ValidUntil")?.Header == "Действует до" && !columns.TryGet("ValidFrom", out _), "");
        Invoke(FindButton(window, button => Equals(button.Content, "Даты документа…")));
        var details = await WaitForDialogAsync("Даты документа");
        SaveWindowPng(Path.Combine(ScreensFolder, "23-document-dates.png"), details);
        var start = ExcelGridController.FindVisualChildren<TextBox>(details).Single(box =>
            AutomationProperties.GetLabeledBy(box) is TextBlock { Text: "Действует с" });
        SetValue(start, "17.09.2026");
        Invoke(FindButton(details, button => Equals(button.Content, "Применить")));
        await UntilAsync(() => !details.IsVisible);
        Check("Дополнительная дата редактируется в подробностях документа",
            document.Dates.ValidFrom?.Value == new MaterialDateValue(2026, 9, 17) &&
            document.Dates.DocumentDate == dates.DocumentDate && document.Dates.ValidUntil == dates.ValidUntil, "");
        Toggle(docModeToggle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task CheckTableEditsAsync(ActRow row)
    {
        var second = Acts.Editor.Rows[1];
        var original = (row.WorkName, second.WorkName);
        var selection = window.ActsView.Table.CaptureSelection();
        int workColumn = Array.IndexOf(selection.ColumnKeys.ToArray(), ColumnKeys.WorkName);
        var rows = selection.ViewRows.OfType<ActRow>().ToList();
        var paste = Acts.Editor.Paste("Проверочная запись A\r\nПроверочная запись B", rows, selection.ColumnKeys,
            [new(rows.IndexOf(row), workColumn)], true);
        Check("Вставка TSV в координаты видимой таблицы", paste.CellsWritten == 2 && (row.WorkName, second.WorkName) ==
            ("Проверочная запись A", "Проверочная запись B"), "системный буфер Windows не используется");
        Acts.Undo();
        bool undone = (row.WorkName, second.WorkName) == original;
        Acts.Redo();
        Check("Undo и Redo применяются ко всему блоку", undone && row.WorkName == "Проверочная запись A", "");
        Acts.Undo();
        Acts.Save();
        Select(row);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task ReviewMaterialFoldersAsync()
    {
        var data = Acts.Data!;
        var material = data.Catalog.ObjectMaterials.Single();
        var card = data.Catalog.Material(material.MaterialId)!;
        data.SelectCard(card);
        data.AddMaterialDocument(MaterialDocumentScope.Shared, "Инструкция", null, ReviewAttachmentPath);
        Check("Сохранение публикует отдельные папки материала", Acts.Save() && Acts.Session!.MaterialFolderIssues.Count == 0, "");

        await NavigateUiAsync(ShellSection.Materials);
        foreach (bool library in new[] { false, true })
        {
            shell.Materials.IsLibraryMode = library;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (library) shell.Materials.Library!.SelectRow(data.LibraryMaterials.RowOf(card), "Name");
            else shell.Materials.ObjectMaterials!.SelectRow(data.ObjectMaterials.RowOf(material), "DisplayName");
            var button = FindButton(window, item => Equals(item.Content, "Материал ▾"));
            var menu = button.ContextMenu;
            var documents = library ? shell.Materials.CardDocuments! : shell.Materials.ObjectDocuments!;
            var exportPlan = shell.Materials.PlanSelectedMaterialExport();
            shell.Materials.IsSelectedDocumentsTableMode = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var documentGrid = ExcelGridController.FindVisualChildren<DataGrid>(window).Single(grid =>
                grid.IsVisible && ReferenceEquals(grid.ItemsSource, documents.RowsView));
            bool fileColVisible = documentGrid.Columns.Any(column => column.SortMemberPath == "File" && column.Visibility == Visibility.Visible);
            shell.Materials.IsSelectedDocumentsTableMode = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check((library ? "Библиотека" : "Объект") + ": команда выгрузки получает выбранный материал и имя вложения",
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Выгрузить материалы с документами")) &&
                fileColVisible &&
                exportPlan.Count == 1 && exportPlan[0].Documents.Count == 1 &&
                exportPlan[0].Documents[0].Name.StartsWith(exportPlan[0].Name + " — ", StringComparison.Ordinal),
                $"Материалов {exportPlan.Count}, вложений {exportPlan.Sum(item => item.Documents.Count)}");
            var command = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Имена и состояние папок…"));
            _ = window.Dispatcher.InvokeAsync(() => command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
            var title = library ? "Папки материалов общей библиотеки" : "Папки материалов объекта";
            var dialog = await WaitForDialogAsync(title);
            var grid = ExcelGridController.FindVisualChildren<DataGrid>(dialog).Single();
            await UntilAsync(() => grid.Items.Count == 2);
            var id = library ? card.Id : material.Id;
            var folder = Acts.Session!.LocateMaterialFolder(library, id, data).Path;
            var row = grid.Items.OfType<MaterialFolderRow>().Single(item => item.DocumentId is not null);
            Check(title + " доступны из таблицы и содержат проверенный файл", folder is not null &&
                row.State == "Проверено" && Acts.Session.LocateMaterialFolder(library, id, data, row.DocumentId).Path is { } file &&
                Path.GetDirectoryName(file) == folder && File.Exists(file), "");
            SaveWindowPng(Path.Combine(ScreensFolder, library ? "25-material-folders-library.png" : "24-material-folders-object.png"), dialog);
            dialog.Close();
            await UntilAsync(() => !dialog.IsVisible);
        }
        shell.Materials.IsLibraryMode = false;
    }

    private void SeedUiReview()
    {
        var data = Acts.Data!;
        var site = data.Catalog.Site;
        var customer = data.Organizations.Add(new Organization { Name = "АО «Учебный заказчик»" }).Item;
        var contractor = data.Organizations.Add(new Organization { Name = "ООО «Учебный подрядчик»" }).Item;
        var engineer = data.Persons.Add(new Person { FullName = "Примеров Алексей Иванович" }).Item;
        shell.Card!.Rebuild();
        shell.Card.Customer = shell.Card.Organizations.First(o => o.Value == customer.Id);
        shell.Card.GeneralContractor = shell.Card.Organizations.First(o => o.Value == contractor.Id);
        foreach (var (role, organization) in new[] { (SignatoryRole.CustomerSupervisor, customer),
                     (SignatoryRole.GeneralContractor, contractor), (SignatoryRole.GeneralContractorSupervisor, contractor) })
        {
            var assignment = data.Assignments.Add(new PersonAssignment
            {
                PersonId = engineer.Id, OrganizationId = organization.Id, ObjectId = site.Id,
                Position = "Инженер строительного контроля", AuthorityDocument = "Учебный приказ № 5 от 01.09.2026", RoleHints = { role },
            }).Item;
            shell.Card.Rebuild();
            var signatory = shell.Card.DefaultSignatories.First(s => s.Title == SignatoryRoles.Title(role));
            signatory.Selected = signatory.Options.First(o => o.Value == assignment.Id);
        }
        var material = data.Catalog.ObjectMaterials.Single();
        data.SelectCard(data.Catalog.Material(material.MaterialId)!);
        data.SelectObjectMaterial(material);
        data.ObjectDocuments.Add(new MaterialDocument
        {
            Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "УЧ-206", DateText = "15.09.2026", SheetCount = 1,
        });
        var design = data.Design.Add(new DesignDocument
        {
            ObjectId = site.Id, Code = "СК-26-ВК", Section = "Сети водоснабжения", Sheets = "4–9", Revision = "Изм. 1",
        }).Item;
        data.AttachFile(design, ReviewAttachmentPath);
        for (int i = 1; i <= 6; i++)
        {
            var row = data.Schemes.Editor.AddRow();
            row.Number = $"ИС-{i:00}";
            row.Title = $"Трубопровод в техническом этаже · участок {i}";
            row.DateText = "09.10.2026";
            row.SheetsText = "1";
            data.AttachFile(row.Document, ReviewAttachmentPath);
        }
        var protocol = data.Schemes.AddDocument(SupportingDocumentKind.TestReport);
        protocol.Number = "ГИ-01";
        protocol.Title = "Гидравлические испытания участка";
        protocol.DateText = "09.10.2026";
        protocol.SheetsText = "1";
        data.AttachFile(protocol.Document, ReviewAttachmentPath);
        shell.Section = ShellSection.Acts;
        for (int i = 1; i <= 48; i++)
        {
            var row = Acts.Editor.AddRow();
            row.NumberText = i.ToString();
            row.WorkName = $"Монтаж трубопровода водоснабжения · секция {(i - 1) / 12 + 1}, участок {i}";
            row.Location = "Учебный корпус, технический этаж";
            if (i == 2 || i % 7 == 0) continue;
            row.StartDateText = "07.10.2026";
            row.EndDateText = "09.10.2026";
            row.ActDateText = "10.10.2026";
        }
        Select(Acts.Editor.Rows[0]);
        var editor = Acts.ActEditor!;
        editor.AddDesign(design.Id, inPoint2: true, inPoint6: true);
        editor.AddMaterial(material.Id);
        foreach (var document in editor.Materials.Single().Documents.Where(document => !document.HasFile))
            document.IsIncluded = false;
        foreach (var scheme in data.Schemes.Editor.Rows)
            editor.AddSupporting(scheme.Document.Id);
        Select(Acts.Editor.Rows[1]);
        Acts.ActEditor!.AddMaterial(material.Id);
        Select(Acts.Editor.Rows[0]);
        Check("Синтетические акты и связи сохранены", Acts.Save() && Acts.TotalCount == 48, "48 актов; паспорт без файла");
    }

    private async Task ReviewBatchAsync()
    {
        window.ActsView.SelectRows(0, 2);
        Invoke(FindButton(window, button => AutomationProperties.GetAutomationId(button) == "OpenBatchRelease"));
        var dialog = await WaitForDialogAsync("Пакетный выпуск АОСР");
        try
        {
            var tabs = (TabControl)dialog.FindName("Steps");
            var selected = (TextBlock)dialog.FindName("SelectionSummary");
            Check("Мастер получает два выделенных в таблице акта", selected.Text.StartsWith("Выбрано 2 "), selected.Text);
            Check("Мастер пакетного выпуска использует 3-шаговую структуру + Журнал",
                tabs.Items.Count == 4 && dialog.FindName("PublishStep") is null, "");
            SaveWindowPng(Path.Combine(ScreensFolder, "42-batch.png"), dialog);

            // Форматы и параметры PDF доступны прямо на шаге 1 до проверки готовности (без обрезки Expander)
            var pdf = (CheckBox)dialog.FindName("Pdf");
            Toggle(pdf);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var expander = ExcelGridController.FindVisualChildren<Expander>(dialog).Single(exp => Equals(exp.Header, "Параметры PDF"));
            expander.IsExpanded = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var combinedCheck = (CheckBox)dialog.FindName("Combined");
            var customOrderCheck = (CheckBox)dialog.FindName("CustomOrder");
            Check("Параметры PDF раскрываются на шаге 1 без обрезки верхних чекбоксов",
                expander.IsVisible && combinedCheck.IsVisible && combinedCheck.ActualHeight > 0 &&
                customOrderCheck.IsVisible && customOrderCheck.ActualHeight > 0, "");
            SaveWindowPng(Path.Combine(ScreensFolder, "45-batch-pdf-settings.png"), dialog);
            Toggle(pdf);
            Toggle((CheckBox)dialog.FindName("Design"));
            string destination = Path.Combine(options.Workspace, "Учебный выпуск");
            Directory.CreateDirectory(destination);
            ((TextBox)dialog.FindName("Destination")).Text = destination;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            SaveWindowPng(Path.Combine(ScreensFolder, "44-batch-formats.png"), dialog);

            // Единая проверка готовности (1 preflight) и прямой выпуск со шага 2
            Invoke((Button)dialog.FindName("ReviewNext"));
            var checks = (ListBox)dialog.FindName("Checks");
            var generate = (Button)dialog.FindName("Generate");
            var status = (TextBlock)dialog.FindName("StatusText");
            await UntilAsync(() => generate.IsEnabled && checks.Items.Count > 0);
            Check("Мастер различает готовый и проблемный акты после единой проверки",
                checks.Items.Count == 2 && status.Text.Contains("Готовы 1 из 2") &&
                ReferenceEquals(tabs.SelectedItem, dialog.FindName("ReviewStep")), status.Text);
            SaveWindowPng(Path.Combine(ScreensFolder, "43-batch-review.png"), dialog);

            Invoke(generate);
            await UntilAsync(() => ReferenceEquals(tabs.SelectedItem, dialog.FindName("ResultsStep")) && tabs.IsEnabled);
            SaveWindowPng(Path.Combine(ScreensFolder, "46-batch-results.png"), dialog);
            MarkUiReviewProgress("batch-results");
            Check("Из интерфейса мастера выпущены DOCX и реестр XLSX", Directory.EnumerateFiles(destination, "*.docx", SearchOption.AllDirectories).Any()
                && Directory.EnumerateFiles(destination, "*.xlsx", SearchOption.AllDirectories).Any(), status.Text);
            var verify = (Button)dialog.FindName("VerifyOutput");
            MarkUiReviewProgress("batch-verify-invoke");
            Invoke(verify);
            MarkUiReviewProgress("batch-verify-invoked");
            await UntilAsync(() => status.Text == "Контрольные суммы совпали");
            MarkUiReviewProgress("batch-checksum-confirmed");
            Check("UI Automation запускает проверку SHA-256 выпуска", true, status.Text);

            // Автозагрузка журнала при переходе на вкладку «Журнал»
            var historyStep = (TabItem)dialog.FindName("HistoryStep");
            var historyList = (ListBox)dialog.FindName("History");
            MarkUiReviewProgress("batch-history-select");
            tabs.SelectedItem = historyStep;
            MarkUiReviewProgress("batch-history-selected");
            await UntilAsync(() => historyList.Items.Count > 0 && tabs.IsEnabled);
            MarkUiReviewProgress($"batch-history-loaded:{historyList.Items.Count}");
            Check("Вкладка Журнал автоматически загружает историю выпусков без ручной кнопки", historyList.Items.Count > 0, "");

            Invoke((Button)dialog.FindName("CloseWizard"));
            MarkUiReviewProgress("batch-close-invoked");
            await UntilAsync(() => !dialog.IsVisible);
            MarkUiReviewProgress("batch-closed");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }
        Select(Acts.Editor.Rows[0]);
        MarkUiReviewProgress("batch-post-close-select");
        Check("После выпуска в карточке отображается закреплённый состав", Acts.ActEditor?.PinnedComposition.Contains("закреплённый") == true, "");
        Check("Последняя папка пакетного выпуска сохранена в настройках",
            !string.IsNullOrWhiteSpace(ReviewSettings().LastBatchOutputFolder), ReviewSettings().LastBatchOutputFolder ?? "");
        MarkUiReviewProgress("batch-review-complete");
    }

    private async Task ReviewFilesAsync(string file = "41-files.png")
    {
        Invoke(FindButton(window, button => AutomationProperties.GetAutomationId(button) == "GlobalSearchTrigger"));
        var dialog = await WaitForDialogAsync("Документы объекта");
        var search = ExcelGridController.FindVisualChildren<TextBox>(dialog).Single();
        var table = ExcelGridController.FindVisualChildren<DataGrid>(dialog).Single();
        SetValue(search, "УЧ-205");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Документы объекта ищутся по номеру прикреплённого сертификата", table.Items.Count == 1, $"{table.Items.Count} совпадение");
        table.SelectedIndex = 0;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var commands = ExcelGridController.FindVisualChildren<Button>(dialog).Where(button => button.IsEnabled)
            .Select(button => button.Content).OfType<string>().ToHashSet();
        Check("Из документария доступны открытие файла, Проводник и копирование пути",
            commands.IsSupersetOf(["Открыть файл", "Показать в Проводнике", "Копировать путь"]), "");
        SaveWindowPng(Path.Combine(ScreensFolder, file), dialog);
        dialog.Close();
        Check("Окно документов закрывается без ошибок", !dialog.IsVisible, "");
    }

    private async Task ReviewFileLifecycleAsync()
    {
        Invoke(FindButton(window, button => AutomationProperties.GetAutomationId(button) == "GlobalSearchTrigger"));
        var documents = await WaitForDialogAsync("Документы объекта");
        documents.Width = 420;
        documents.Height = 420;
        var search = ExcelGridController.FindVisualChildren<TextBox>(documents).Single();
        var table = ExcelGridController.FindVisualChildren<DataGrid>(documents).Single();
        var states = ExcelGridController.FindVisualChildren<ComboBox>(documents)
            .Single(combo => AutomationProperties.GetName(combo) == "Состояние файла");
        SetValue(search, "УЧ-205");
        states.SelectedItem = "Проверен";
        await UntilAsync(() => table.Items.Count == 1);
        Check("Файловый центр проверяет SHA-256 и фильтрует при 420 DIP",
            table.EnableRowVirtualization && table.EnableColumnVirtualization && Math.Abs(documents.ActualWidth - 420) < 2, "");
        table.SelectedIndex = 0;
        Invoke(FindButton(documents, button => Equals(button.Content, "Массовый экспорт…")));
        var scope = await WaitForDialogAsync("Состав экспорта", documents);
        ExcelGridController.FindVisualChildren<ComboBox>(scope).Single().SelectedItem = "Выделенные документы";
        Invoke(FindButton(scope, button => Equals(button.Content, "Проверить файлы…")));
        var preview = await WaitForDialogAsync("Предварительный просмотр экспорта", documents);
        var structure = ExcelGridController.FindVisualChildren<DataGrid>(preview).Single();
        Check("Предпросмотр массового экспорта проверяет выделенный документ",
            structure.Items.Count == 1 && FindButton(preview, button => Equals(button.Content, "Выбрать папку и экспортировать…")).IsEnabled, "");
        preview.Close();
        await ReviewRecognitionAsync(documents);
        documents.Close();

        var settings = (Menu)window.FindName("TopMenuBar");
        Task<Window> OpenMenuDialog(string categoryId, string menuId, string title)
            => OpenTopMenuDialogAsync(settings, title, categoryId, menuId);

        var trash = await OpenMenuDialog("MenuCategoryTools", "MenuToolsTrash", "Корзина");
        var tabs = ExcelGridController.FindVisualChildren<TabControl>(trash).Single();
        Check("Корзина показывает отдельные вкладки объекта и библиотеки", tabs.Items.Count == 2, "");
        trash.Close();

        var session = Acts.Session!;
        string source = Path.Combine(options.Workspace, "Бесхозная синтетическая копия.txt");
        File.WriteAllText(source, "Байты для проверки экрана очистки");
        var orphan = session.Files.Import(source, session.Location.Folder);
        var storage = await OpenMenuDialog("MenuCategoryTools", "MenuToolsStorageReport", "Состояние файлового хранилища");
        var candidates = FindButton(storage, button => Equals(button.Content, "Кандидаты на очистку…"));
        Check("Панель состояния ожидает явного пересчёта", !candidates.IsEnabled, "");
        Invoke(FindButton(storage, button => Equals(button.Content, "Пересчитать")));
        await UntilAsync(() => candidates.IsEnabled);
        Invoke(candidates);
        var cleanup = await WaitForDialogAsync("Подтверждённые кандидаты на очистку", storage);
        var copies = ExcelGridController.FindVisualChildren<DataGrid>(cleanup).Single();
        Check("Кандидат показан до подтверждения и ещё существует", copies.Items.Count == 1 &&
            File.Exists(session.Files.Resolve(session.Location.Folder, orphan.RelativePath)), "");
        cleanup.Close();
        storage.Close();
    }

    private async Task ReviewRecognitionAsync(Window documents)
    {
        var data = Acts.Data!;
        string source = Path.Combine(options.Workspace, "Учебный документ OCR.pdf");
        const string recognizedNumber = "RU С-RU.АВ01.В.00117/26";
        using (var pdf = new PdfDocumentBuilder())
        {
            var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
            var page = pdf.AddPage(PageSize.A4);
            page.AddText("Certificate of conformity", 22, new PdfPoint(70, 730), font);
            page.AddText("RU C-RU.AB01.B.00117/26", 18, new PdfPoint(70, 680), font);
            page.AddText("Date: 01.10.2026", 18, new PdfPoint(70, 625), font);
            File.WriteAllBytes(source, pdf.Build());
        }
        var store = new JsonRecognitionStore(Path.Combine(data.ObjectFolder!, ".docset", "recognition"));
        store.Save(new RecognitionJob(Guid.NewGuid(), source, new(), RecognitionJobState.Pending));
        Invoke(FindButton(documents, button => Equals(button.Content, "Распознать документы…")));
        var queue = await WaitForDialogAsync("Распознать документы", documents);
        try
        {
            var modes = ExcelGridController.FindVisualChildren<ComboBox>(queue)
                .Single(combo => AutomationProperties.GetName(combo) == "Режим распознавания");
            var rows = ExcelGridController.FindVisualChildren<DataGrid>(queue).Single();
            await UntilAsync(() => rows.Items.Count == 1);
            Check("Распознавание открывает сохранённую очередь в локальном режиме", modes.SelectedIndex == 0 && rows.Items.Count == 1, "");
            Invoke(FindButton(queue, button => Equals(button.Content, "Запустить / повторить")));
            await UntilAsync(() => store.ReadJobs().Single().State == RecognitionJobState.Ready);
            var reviewButton = FindButton(queue, button => Equals(button.Content, "Проверить и импортировать…"));
            await UntilAsync(() => reviewButton.IsEnabled);
            rows.SelectedIndex = 0;
            Invoke(reviewButton);
            var review = await WaitForDialogAsync("Проверка распознанного документа", queue);
            try
            {
                var material = ExcelGridController.FindVisualChildren<ComboBox>(review)
                    .Single(combo => AutomationProperties.GetName(combo) == "Материал объекта");
                material.SelectedIndex = 0;
                var pages = ExcelGridController.FindVisualChildren<ListBox>(review)
                    .Single(list => AutomationProperties.GetName(list) == "Порядок страниц");
                var preview = ExcelGridController.FindVisualChildren<Viewbox>(review)
                    .Single(view => AutomationProperties.GetName(view) == "Предпросмотр страницы");
                pages.SelectedIndex = 0;
                await UntilAsync(() => preview.Child is Canvas);
                Check("В проверке OCR открывается исходная страница", true, "");
                var candidates = ExcelGridController.FindVisualChildren<ComboBox>(review)
                    .Single(combo => AutomationProperties.GetName(combo) == "Кандидаты номера");
                Check("Регистрационный номер показывает кандидата с исходным чтением", candidates.IsVisible &&
                    candidates.Items.Count > 0, "");
                var registry = FindButton(review, button => Equals(button.Content, "Сверить с Росаккредитацией…"));
                Invoke(registry);
                var registryDialog = await WaitForDialogAsync("Сверка с Росаккредитацией", review);
                try
                {
                    var searchNumber = ExcelGridController.FindVisualChildren<ComboBox>(registryDialog)
                        .Single(combo => AutomationProperties.GetName(combo) == "Номер для поиска");
                    Check("Ручной поиск получает полный нормализованный номер", Equals(searchNumber.SelectedItem, recognizedNumber), "");
                    Invoke(FindButton(registryDialog, button => Equals(button.Content, "Запись не найдена")));
                    await UntilAsync(() => !registryDialog.IsVisible);
                }
                finally { if (registryDialog.IsVisible) registryDialog.Close(); }
                var import = FindButton(review, button => Equals(button.Content, "Импортировать"));
                Invoke(import);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check("Импорт ждёт явного подтверждения реквизитов", review.IsVisible &&
                    data.PlanDocumentExport().All(document => document.Number != recognizedNumber), "");
                var select = FindButton(review, button => Equals(button.Content, "Подставить номер"));
                Invoke(select);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var confirm = ExcelGridController.FindVisualChildren<CheckBox>(review)
                    .Single(box => Equals(box.Content, "Сверено с оригиналом"));
                Toggle(confirm);
                Invoke(import);
                await UntilAsync(() => !review.IsVisible);
                Check("Подтверждённый файл появляется у материала объекта",
                    data.PlanDocumentExport().Any(document => document.Number == recognizedNumber && data.Inspect(document).Available), "");
                var journal = Directory.EnumerateFiles(Path.Combine(data.ObjectFolder!, ".docset", "recognition"), "import-*.json").Single();
                var entry = System.Text.Json.JsonSerializer.Deserialize<RecognitionImport>(File.ReadAllText(journal));
                Check("Отсутствие записи сохранено отдельно от номера и статуса действия", entry?.ConfirmedFields?
                    .Single(field => field.Field == Requisite.Number).RegistryChecks is
                    [{ Outcome: RegistrySearchOutcome.NotFound, Record: null }], "");
            }
            finally { if (review.IsVisible) review.Close(); }
        }
        finally { if (queue.IsVisible) queue.Close(); }
    }

    private async Task ReviewCloudRecognitionAsync()
    {
        await NavigateUiAsync(ShellSection.Materials);
        Check("В материалах есть команда распознавания документа", FindButton(window,
            button => Equals(button.Content, "Распознать документ…")).IsEnabled, "");
        var data = Acts.Data!;
        var material = data.Catalog.ObjectMaterials.First();
        string source = Path.Combine(options.Workspace, "Учебный документ AI.pdf");
        using (var pdf = new PdfDocumentBuilder())
        {
            var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
            pdf.AddPage(PageSize.A4).AddText("Certificate of conformity", 22, new PdfPoint(70, 730), font);
            pdf.AddPage(PageSize.A4).AddText("Annex to the certificate", 22, new PdfPoint(70, 730), font);
            File.WriteAllBytes(source, pdf.Build());
        }
        var settings = new CloudProfileStore(Path.Combine(options.Workspace, "ai-settings"));
        var profile = new CloudProfile(Guid.NewGuid(), "Учебный API", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, "test-model", MaxPages: 4);
        settings.Activate(profile, "synthetic-ui-review-key");
        var provider = new MockVision();
        _ = window.Dispatcher.BeginInvoke(() => CloudRecognitionDialog.ShowDocument(window, data, data.ObjectFolder!, source,
            material, settings, [provider]));
        var dialog = await WaitForDialogAsync("Распознать документ");
        try
        {
            var pages = ExcelGridController.FindVisualChildren<ListBox>(dialog)
                .Single(list => AutomationProperties.GetName(list) == "Страницы для отправки");
            await UntilAsync(() => pages.Items.Count == 2);
            var preview = ExcelGridController.FindVisualChildren<Image>(dialog)
                .Single(image => AutomationProperties.GetName(image) == "Предпросмотр выбранной страницы");
            await UntilAsync(() => preview.Source is not null);
            var pageBoxes = pages.Items.OfType<ListBoxItem>().Select(item => (CheckBox)item.Content).ToArray();
            var send = FindButton(dialog, button => AutomationProperties.GetAutomationId(button) == "CloudRecognitionRunButton");
            Check("AI показывает выбранный лист и исключает приложение по умолчанию",
                pageBoxes[0].IsChecked == true && pageBoxes[1].IsChecked == false &&
                AutomationProperties.GetName(pageBoxes[1]).Contains("приложение", StringComparison.Ordinal), "");
            Check("Активный профиль не требует отдельного согласия и предпросмотр не отправляет",
                !ExcelGridController.FindVisualChildren<CheckBox>(dialog).Any(box => box.IsVisible &&
                    Equals(box.Content, "Разрешаю отправить отмеченные страницы в указанный сервис")) &&
                send.IsEnabled && provider.Sent.Count == 0, "");
            Toggle(pageBoxes[0]);
            await UntilAsync(() => !send.IsEnabled);
            Toggle(pageBoxes[1]);
            pages.SelectedIndex = 1;
            await UntilAsync(() => send.IsEnabled);
            SaveWindowPng(Path.Combine(ScreensFolder, "46-cloud-preview.png"), dialog);
            Invoke(send);
            var review = await WaitForDialogAsync("Проверка распознанного документа", dialog);
            try
            {
                Check("Mock AI получает ровно выбранную вторую страницу", provider.Sent.SequenceEqual([2]), "");
                Check("Проверка результата AI открывается без команды внешнего реестра",
                    !ExcelGridController.FindVisualChildren<Button>(review).Any(button => button.IsVisible &&
                        Equals(button.Content, "Сверить с Росаккредитацией…")), "");
                var confirm = ExcelGridController.FindVisualChildren<CheckBox>(review).Single(box => Equals(box.Content, "Сверено с оригиналом"));
                Toggle(confirm);
                Invoke(FindButton(review, button => Equals(button.Content, "Импортировать")));
                await UntilAsync(() => !review.IsVisible && !dialog.IsVisible);
            }
            finally { if (review.IsVisible) review.Close(); }
            var imported = material.Documents.Single(document => document.Number == "TEST-42");
            Check("Реквизиты AI сохранены в карточке с полным оригиналом",
                imported.SheetCount == 2 && File.ReadAllBytes(data.FullPath(imported)!).SequenceEqual(File.ReadAllBytes(source)), "");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }

        var cachedProvider = new MockVision();
        _ = window.Dispatcher.BeginInvoke(() => CloudRecognitionDialog.ShowDocument(window, data, data.ObjectFolder!, source,
            material, settings, [cachedProvider]));
        var cached = await WaitForDialogAsync("Распознать документ");
        try
        {
            var cachedReviewButton = FindButton(cached, button => AutomationProperties.GetAutomationId(button) == "CloudRecognitionReviewButton");
            await UntilAsync(() => cachedReviewButton.IsEnabled);
            Check("Совместимый сохранённый ответ доступен без новой отправки", cachedProvider.Sent.Count == 0, "");
            Invoke(cachedReviewButton);
            var cachedReview = await WaitForDialogAsync("Проверка распознанного документа", cached);
            Check("Открытие сохранённого ответа не обращается к сети", cachedProvider.Sent.Count == 0, "");
            cachedReview.Close();
        }
        finally { if (cached.IsVisible) cached.Close(); }
        Acts.SaveCommand.Execute(null);
    }

    private sealed class MockVision : ICloudVisionProvider
    {
        public CloudProviderKind Kind => CloudProviderKind.OpenRouter;
        public IReadOnlyList<int> Sent { get; private set; } = [];
        public Task<CloudReply> ExtractAsync(CloudProfile profile, CloudRequest input, CancellationToken cancellationToken)
        {
            Sent = input.Pages.Select(page => page.Number).ToArray();
            int page = input.Pages[0].Number;
            return Task.FromResult(new CloudReply($$"""
                {"type":"passport","type_source":null,"number":{"value":"TEST-42","page":{{page}},"quote":"TEST-42"},
                "issued":null,"expires":null,"manufacturer":null,"product":null,"models":null}
                """, profile.Model, new(15, 15)));
        }
    }

    private async Task ReviewCompactDetailsAsync()
    {
        await NavigateUiAsync(ShellSection.Acts);
        var row = Acts.Editor.Rows[0];
        Select(row);
        var detailsSwitch = (Button)window.ActsView.FindName("DetailsSwitch");
        var editor = (FrameworkElement)window.ActsView.FindName("DetailsPanel");
        var table = (DataGrid)window.ActsView.FindName("ActsGrid");
        Invoke(detailsSwitch);
        await UntilAsync(() => editor.IsVisible);
        await Shot("61-compact-act-editor.png");
        Check("В узком окне карточка акта использует полную рабочую область", !table.IsVisible && Acts.ActEditor?.Row == row, "");
        Invoke(detailsSwitch);
        await UntilAsync(() => table.IsVisible);
        Check("Возврат в реестр сохраняет выбранный акт", Acts.CurrentRow == row, "");

        await NavigateUiAsync(ShellSection.Materials);
        var materials = ExcelGridController.FindVisualChildren<MaterialsView>(window).Single(view => view.IsVisible);
        var matDocMode = (ToggleButton)materials.FindName("DocumentMode");
        Toggle(matDocMode);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("62-compact-material-documents.png");
        Check("В коротком окне доступны документы выбранного материала", ((FrameworkElement)materials.FindName("ObjectDocumentArea")).IsVisible &&
            !((FrameworkElement)materials.FindName("ObjectRows")).IsVisible, "");
        Toggle(matDocMode);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task ReviewAppearanceAsync()
    {
        App app = (App)System.Windows.Application.Current;
        window.Width = 1360;
        window.Height = 850;
        var settingsMenu = (Menu)window.FindName("TopMenuBar");
        await NavigateUiAsync(ShellSection.Object);
        var objectCombo = ExcelGridController.FindVisualChildren<ComboBox>(window).First(combo => combo.IsVisible);
        var comboChrome = (Border)objectCombo.Template.FindName("ComboChrome", objectCombo);
        Color lightInput = ((SolidColorBrush)comboChrome.Background).Color;
        await InvokeTopMenuCommandAsync(settingsMenu, "MenuCategoryView", "MenuViewTheme", "MenuThemeDark");
        Color darkSurface = ((SolidColorBrush)app.FindResource("SurfaceBrush")).Color;
        Check("Тёмная тема активируется из меню и сохраняется", ReviewSettings().Theme == UiTheme.Dark, "");
        Color darkInput = ((SolidColorBrush)app.FindResource("InputBackgroundBrush")).Color;
        Check("Видимый шаблон ComboBox получает фон тёмной темы без пересоздания",
            objectCombo.IsVisible && ReferenceEquals(comboChrome, objectCombo.Template.FindName("ComboChrome", objectCombo)) &&
            comboChrome.Background is SolidColorBrush brush && brush.Color == darkInput && lightInput != darkInput, "");
        var popup = (Popup)objectCombo.Template.FindName("PART_Popup", objectCombo);
        var popupAutomation = (IExpandCollapseProvider)new ComboBoxAutomationPeer(objectCombo).GetPattern(PatternInterface.ExpandCollapse)!;
        popupAutomation.Expand();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("UI Automation раскрывает список ComboBox в тёмной теме", popup.IsOpen &&
            popup.Child is Border { Background: SolidColorBrush popupBrush } && popupBrush.Color == darkSurface, "");
        popupAutomation.Collapse();
        foreach (var section in Enum.GetValues<ShellSection>())
        {
            await NavigateUiAsync(section);
            await Shot($"70-dark-{section}.png");
        }
        await NavigateUiAsync(ShellSection.Materials);
        shell.Materials.IsLibraryMode = true;
        await Shot("70-dark-library.png");
        shell.Materials.IsLibraryMode = false;
        await ReviewFilesAsync("71-dark-files.png");

        // Тёмная тема на уменьшенных размерах окна (960 и 680 DIP)
        await NavigateUiAsync(ShellSection.Acts);
        window.Width = 960;
        window.Height = 700;
        await Shot("75-dark-960-Acts.png");
        window.Width = 680;
        window.Height = 700;
        await Shot("76-dark-680-Acts.png");
        window.Width = 1360;
        window.Height = 850;
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // Единый центр настроек (раздел «Внешний вид»)
        var appearanceDialog = await OpenTopMenuDialogAsync(settingsMenu, "Настройки", "MenuCategorySettings", "MenuSettingsAppearance");
        SaveWindowPng(Path.Combine(ScreensFolder, "74-appearance-dialog.png"), appearanceDialog);
        var radios = ExcelGridController.FindVisualChildren<RadioButton>(appearanceDialog)
            .ToDictionary(AutomationProperties.GetAutomationId);
        bool fontRadiosPoints = UiSettings.AllowedBaseFontSizes.All(size =>
            radios.TryGetValue($"AppearanceFont{size:0}", out var fontRadio) &&
            Equals(fontRadio.Content, UiSettings.FontSizeLabel(size)) &&
            (fontRadio.Content as string)?.StartsWith(UiSettings.FormatFontSize(size), StringComparison.Ordinal) == true);
        string summary = shell.AppearanceSummary;
        string expectedSummary = $"{UiSettings.DensityLabel(UiSettings.Current.TableRowHeight)} · " +
            $"{UiSettings.Current.TableRowHeight:0} DIP · {UiSettings.FormatFontSize(UiSettings.Current.BaseFontSize)}";
        Check("Диалог и сводка внешнего вида показывают размер шрифта в пт с DIP в скобках",
            fontRadiosPoints &&
            Equals(radios["AppearanceFont12"].Content, "9 пт (12 DIP) — компактный") &&
            Equals(radios["AppearanceFont16"].Content, "12 пт (16 DIP) — максимальный") &&
            summary == expectedSummary &&
            summary.EndsWith(UiSettings.FormatFontSize(UiSettings.Current.BaseFontSize), StringComparison.Ordinal), summary);
        radios["AppearanceThemeLight"].IsChecked = true;
        radios["AppearanceDensity34"].IsChecked = true;
        radios["AppearanceFont13"].IsChecked = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Invoke(FindButton(appearanceDialog, b => AutomationProperties.GetAutomationId(b) == "SettingsDoneButton"));
        await UntilAsync(() => !appearanceDialog.IsVisible);
        await NavigateUiAsync(ShellSection.Acts);
        var lightSurface = ((SolidColorBrush)app.FindResource("SurfaceBrush")).Color;
        var grid = (DataGrid)window.ActsView.FindName("ActsGrid");
        Check("Светлая тема возвращается, плотность и шрифт меняются независимо на открытой таблице",
            darkSurface != lightSurface && grid.RowHeight == 34 && (double)app.FindResource("FontSizeBase") == 13 &&
            ReviewSettings().TableRowHeight == 34 && ReviewSettings().BaseFontSize == 13, "");
        await Shot("72-light-comfortable.png");

        // Правый инспектор оболочки и панель фоновых задач
        shell.IsInspectorOpen = true;
        shell.IsBackgroundTasksOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("73-shell-inspector-tasks.png");
        Check("Правый инспектор оболочки и панель фоновых задач раскрываются и сохраняются",
            !ReviewSettings().InspectorCollapsed && ReviewSettings().BackgroundPanelExpanded, "");
        shell.IsInspectorOpen = false;
        shell.IsBackgroundTasksOpen = false;

        UiSettings.Current.Theme = UiTheme.System;
        UiSettings.Current.TableRowHeight = UiSettings.DefaultTableRowHeight;
        UiSettings.Current.BaseFontSize = UiSettings.DefaultBaseFontSize;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Режим темы Windows и компактная плотность (25/12 DIP) сохраняются",
            ReviewSettings().Theme == UiTheme.System && grid.RowHeight == 25 && (double)app.FindResource("FontSizeBase") == 12, "");
    }

    private async Task ReviewFontScaleAsync()
    {
        App app = (App)System.Windows.Application.Current;
        var settings = UiSettings.Current;
        double originalFont = settings.BaseFontSize;
        double originalRowHeight = settings.TableRowHeight;
        var originalMode = settings.ToolbarLabelMode;
        bool originalSidebar = shell.IsSidebarCollapsed;
        window.Width = 1360;
        window.Height = 850;
        try
        {
            shell.IsSidebarCollapsed = false;
            settings.TableRowHeight = UiSettings.DefaultTableRowHeight;
            settings.ToolbarLabelMode = ToolbarLabelMode.IconAndLabel;
            foreach (double fontSize in new[] { 16.0, 11.0 })
            {
                settings.BaseFontSize = fontSize;
                app.ApplyAppearance();
                shell.RefreshAppearanceSummary();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool buttonsFit = true;
                bool gridsReadable = true;
                int grids = 0;
                foreach (var section in Enum.GetValues<ShellSection>())
                {
                    await NavigateUiAsync(section);
                    window.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    buttonsFit &= VisibleButtonLabelsFit(window);
                    foreach (var grid in ExcelGridController.FindVisualChildren<DataGrid>(window).Where(g => g.IsVisible))
                    {
                        gridsReadable &= VisibleGridCellsFit(grid);
                        grids++;
                    }
                }
                var rail = (Border)window.FindName("NavigationRail");
                var navLinks = ExcelGridController.FindVisualChildren<Button>(rail).Where(b => b.IsVisible).ToArray();
                bool navFit = VisibleButtonLabelsFit(rail) &&
                    navLinks.Length == Enum.GetValues<ShellSection>().Length &&
                    navLinks.All(link => ExcelGridController.FindVisualChildren<TextBlock>(link)
                        .Any(text => text.IsVisible && !string.IsNullOrWhiteSpace(text.Text) &&
                            Math.Abs(text.FontSize - fontSize) < 0.1));
                Check($"Шрифт {fontSize:0} DIP: подписи и кнопки не обрезаны",
                    buttonsFit && navFit, $"таблиц: {grids}");
                if (fontSize == 11.0)
                    Check("На 11 DIP таблицы и навигация читаемы",
                        grids > 0 && gridsReadable && navFit, "");
            }
        }
        finally
        {
            settings.BaseFontSize = originalFont;
            settings.TableRowHeight = originalRowHeight;
            settings.ToolbarLabelMode = originalMode;
            shell.IsSidebarCollapsed = originalSidebar;
            app.ApplyAppearance();
            shell.RefreshAppearanceSummary();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private async Task ReviewActsWorkspaceH32Async()
    {
        App app = (App)System.Windows.Application.Current;
        window.Width = 1360;
        window.Height = 850;
        UiSettings.Current.Theme = UiTheme.Light;
        UiSettings.Current.TableRowHeight = 25;
        UiSettings.Current.BaseFontSize = 12;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        await NavigateUiAsync(ShellSection.Acts);
        AddText("Ширина раздела актов", $"{window.ActsView.ActualWidth:0} DIP", "проверка двух панелей");
        if (Acts.Editor.Rows.Count > 0)
            Select(Acts.Editor.Rows[0]);
        window.ActsView.IsInspectorOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // 1. Отсутствие дублирования инспектора и двусторонняя синхронизация состояния между оболочкой и разделом актов
        var shellInspector = (FrameworkElement)window.FindName("ShellInspector");
        var detailsPanel = (DocSet.Desktop.Controls.ContextInspectorPane)window.ActsView.FindName("DetailsPanel");
        Check("На разделе «Акты АОСР» нет дублирования правого инспектора оболочки",
            detailsPanel.IsVisible && !shellInspector.IsVisible && !shell.IsShellInspectorVisible, "");

        await NavigateUiAsync(ShellSection.Schemes);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool shellSyncedOpen = shell.IsInspectorOpen && shellInspector.IsVisible;
        shell.IsInspectorOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await NavigateUiAsync(ShellSection.Acts);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool actsSyncedClosed = !window.ActsView.IsInspectorOpen && !detailsPanel.IsVisible;
        window.ActsView.IsInspectorOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool shellSyncedReopened = shell.IsInspectorOpen && detailsPanel.IsVisible;
        Check("Состояние открытости инспектора двусторонне синхронизируется между оболочкой и разделом актов",
            shellSyncedOpen && actsSyncedClosed && shellSyncedReopened, "");
        await Shot("80-h32-acts-default-light.png");

        // 2. Последовательный инспектор из 11 секций: сворачивание к сводкам, раскрытие всех, переход к секциям и незаполненным
        var actDetails = (ActEditorView)window.ActsView.FindName("ActDetails");
        var sectionPoint3Check = (DocSet.Desktop.Controls.CollapsibleSection)actDetails.FindName("SectionPoint3");
        var sectionPoint5Check = (DocSet.Desktop.Controls.CollapsibleSection)actDetails.FindName("SectionPoint5");
        Check("Инспектор АОСР получает живой DataContext ActEditor и вычисленные сводки секций",
            ReferenceEquals(actDetails.DataContext, Acts.ActEditor) &&
            !string.IsNullOrWhiteSpace(sectionPoint3Check.SummaryText) &&
            !string.IsNullOrWhiteSpace(sectionPoint5Check.SummaryText), "");
        var sections = ExcelGridController.FindVisualChildren<DocSet.Desktop.Controls.CollapsibleSection>(actDetails).ToArray();
        Check("Последовательный инспектор АОСР содержит 11 секций без TabControl",
            sections.Length == 11 && !ExcelGridController.FindVisualChildren<TabControl>(actDetails).Any(),
            $"секций: {sections.Length}");

        actDetails.CollapseAll();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("83-h32-inspector-collapsed-summary.png");
        Check("Сворачивание всех секций переводит инспектор к компактным сводкам",
            sections.All(s => !s.IsExpanded) && sections.Any(s => !string.IsNullOrWhiteSpace(s.SummaryText)), "");

        actDetails.ExpandAll();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("82-h32-inspector-expanded-light.png");
        Check("Раскрытие всех секций открывает все 11 разделов АОСР",
            sections.All(s => s.IsExpanded), "");

        actDetails.CollapseAll();
        Invoke(FindButton(window.ActsView, b => AutomationProperties.GetAutomationId(b) == "OutlinePoint3"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var sectionPoint3 = (DocSet.Desktop.Controls.CollapsibleSection)actDetails.FindName("SectionPoint3");
        Check("Липкая навигация по секциям раскрывает целевой пункт АОСР",
            sectionPoint3.IsExpanded, "");

        // 3. Полноэкранный режим инспектора (⤢) и возврат к реестру
        window.ActsView.ToggleInspectorFullscreen();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var grid = (DataGrid)window.ActsView.FindName("ActsGrid");
        await Shot("84-h32-inspector-fullscreen.png");
        Check("Полноэкранный режим инспектора скрывает таблицу и расширяет карточку акта",
            window.ActsView.IsInspectorFullscreen && detailsPanel.IsVisible && !grid.IsVisible, "");
        window.ActsView.ToggleInspectorFullscreen();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Выход из полноэкранного режима возвращает раздельный вид реестра и инспектора",
            !window.ActsView.IsInspectorFullscreen && detailsPanel.IsVisible && grid.IsVisible, "");

        // 4. Немодальный поиск и замена, чипы фильтров и контекстная панель массовых операций (☑)
        bool hadMarked = Acts.Editor.Rows.Count > 0 && Acts.Editor.Rows[0].IsSelected;
        if (Acts.Editor.Rows.Count > 0 && !hadMarked)
            Acts.Editor.Rows[0].IsSelected = true;
        Acts.QuickSearch = "секция 1";
        Acts.ApplyFilterNow();
        Acts.Find(replace: true);
        Acts.FindText = "трубопровода";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var batchBar = (FrameworkElement)window.ActsView.FindName("MarkedBatchBar");
        var findBar = (FrameworkElement)window.ActsView.FindName("InlineFindBar");
        var filterBar = (FrameworkElement)window.ActsView.FindName("ActiveFiltersBar");
        await Shot("81-h32-acts-batch-find-filters.png");
        Check("Контекстная панель массовых операций, немодальный поиск и чипы фильтров отображаются одновременно над таблицей",
            batchBar.IsVisible && findBar.IsVisible && filterBar.IsVisible && Acts.MarkedCount > 0 && Acts.HasActiveFilters, "");

        // 5. Тёмная тема для полного рабочего пространства H.3.2
        UiSettings.Current.Theme = UiTheme.Dark;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("85-h32-acts-dark-full.png");

        // Закрыть временные полосы и вернуть чистое состояние объекта
        Acts.IsFindBarOpen = false;
        Acts.ClearFilters();
        if (Acts.Editor.Rows.Count > 0 && !hadMarked)
            Acts.Undo();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Снятие отметок и сброс фильтров скрывают контекстные полосы и сохраняют чистую историю",
            !batchBar.IsVisible && !findBar.IsVisible && !filterBar.IsVisible, "");

        // 6. Проверка всех 24 комбинаций плотности и размера текста на живой таблице.
        bool all16Valid = true;
        foreach (double rowHeight in UiSettings.AllowedTableRowHeights)
        {
            foreach (double fontSize in UiSettings.AllowedBaseFontSizes)
            {
                UiSettings.Current.TableRowHeight = rowHeight;
                UiSettings.Current.BaseFontSize = fontSize;
                app.ApplyAppearance();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                double appliedRow = grid.RowHeight;
                double appliedHeader = grid.ColumnHeaderHeight;
                double appliedFont = (double)app.FindResource("FontSizeBase");
                if (Math.Abs(appliedRow - Math.Max(rowHeight, fontSize + 8)) > 0.1 || Math.Abs(appliedFont - fontSize) > 0.1 || appliedHeader < fontSize + 8 || !VisibleGridCellsFit(grid))
                    all16Valid = false;
            }
        }
        Check("Все 24 комбинации плотности (22..34 DIP) × шрифта (11..16 DIP) применяются с запасом высоты", all16Valid, "");

        // Вернуть базовые настройки профиля (System, 25/12 DIP) и раскрыть секции по умолчанию
        actDetails.CollapseAll();
        actDetails.JumpToSection(DocSet.Application.Acts.AosrSectionId.Header);
        actDetails.JumpToSection(DocSet.Application.Acts.AosrSectionId.Point1);
        actDetails.JumpToSection(DocSet.Application.Acts.AosrSectionId.Point5);
        UiSettings.Current.Theme = UiTheme.System;
        UiSettings.Current.TableRowHeight = UiSettings.DefaultTableRowHeight;
        UiSettings.Current.BaseFontSize = UiSettings.DefaultBaseFontSize;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        if (Acts.HasUnsavedChanges) Acts.Save();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task ReviewMaterialsWorkspaceH33Async()
    {
        App app = (App)System.Windows.Application.Current;
        window.Width = 1440;
        window.Height = 880;
        UiSettings.Current.Theme = UiTheme.Light;
        UiSettings.Current.TableRowHeight = 25;
        UiSettings.Current.BaseFontSize = 12;
        UiSettings.Current.InspectorCollapsed = false;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        shell.IsInspectorOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await NavigateUiAsync(ShellSection.Materials);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var matView = window.MaterialsView;
        AddText("Ширина раздела материалов", $"{matView.ActualWidth:0} DIP", "проверка двух панелей");
        var vm = shell.Materials;
        vm.ShowObjectCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // 1. Отсутствие дублирования ShellInspector и режим 1 (Реестр материалов + правый инспектор)
        var shellInspector = (FrameworkElement)window.FindName("ShellInspector");
        var matInspectorPane = (FrameworkElement)matView.FindName("MaterialInspectorPane");
        var objectRows = (RecordGridView)matView.FindName("ObjectRows");
        if (vm.ObjectMaterials!.Table.Rows.Count > 0)
            vm.ObjectMaterials.SelectRow(vm.ObjectMaterials.Table.Rows[0], "DisplayName");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Check("На разделе Материалы отображается единый правый инспектор без дублирования ShellInspector",
            !shell.IsShellInspectorVisible && !shellInspector.IsVisible && matInspectorPane.IsVisible && objectRows.IsVisible, "");

        // 2. Все 6 сворачиваемых секций инспектора материала
        var inspector = (MaterialInspectorView)matView.FindName("MaterialInspector");
        vm.Inspector.SetAllSectionsExpanded(true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        string[] sectionNames =
        [
            "SectionGeneral", "SectionDocuments", "SectionLinkedActs",
            "SectionOrigin", "SectionRecognition", "SectionIssues",
        ];
        bool allSixSections = sectionNames.All(n => inspector.FindName(n) is Controls.CollapsibleSection { IsVisible: true });
        Check("Контекстный инспектор материала содержит все 6 сворачиваемых секций",
            allSixSections && vm.Inspector.OrderedSections.Count == 6, "");
        await Shot("90-h33-materials-mode1-light.png");

        // 3. Режим 2: Полноширинная таблица документов выбранного материала
        vm.IsSelectedDocumentsTableMode = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var objDocArea = (FrameworkElement)matView.FindName("ObjectDocumentArea");
        Check("Режим 2 открывает полноширинную таблицу документов выбранного материала и скрывает правый инспектор",
            objDocArea.IsVisible && !objectRows.IsVisible && !matInspectorPane.IsVisible, "");
        await Shot("91-h33-materials-mode2-docs-light.png");

        // 4. Режим 3: Общий реестр документов всех материалов объекта + быстрые фильтры + поиск/замена + отметки
        vm.ShowAllDocumentsCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var allDocsArea = (FrameworkElement)matView.FindName("AllDocumentsArea");
        var allDocsGrid = (RecordGridView)matView.FindName("AllObjectDocumentsGrid");
        Check("Режим 3 открывает общий реестр всех документов текущего объекта поверх живых записей",
            allDocsArea.IsVisible && vm.AllObjectDocuments is not null && vm.AllObjectDocuments.TotalCount > 0, "");

        vm.AllDocsQuickFilter = DocSet.Application.Library.AllObjectDocumentsQuickFilter.FromSharedLibrary;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool sharedChipVisible = vm.AllObjectDocuments!.HasActiveFilters &&
            vm.AllObjectDocuments.ActiveFilters.Any(c => c.Key == "AllDocsQuickFilter");
        vm.AllDocsQuickFilter = DocSet.Application.Library.AllObjectDocumentsQuickFilter.All;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // Общий немодальный поиск/замена и пакетные отметки (☑) в общем реестре документов
        var firstDocEntry = vm.AllObjectDocuments.Table.Rows[0].Item;
        vm.AllObjectDocuments.SetMarked(firstDocEntry, true);
        vm.AllObjectDocuments.Find(replace: false);
        vm.AllObjectDocuments.FindText = firstDocEntry.Document.Number;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("92-h33-materials-mode3-alldocs-light.png");
        Check("Общий реестр документов поддерживает быстрые фильтры, немодальный поиск и независимые пакетные отметки",
            sharedChipVisible && vm.AllObjectDocuments.IsFindBarOpen && vm.AllObjectDocuments.FindMatchCount > 0 && vm.AllObjectDocuments.MarkedCount == 1, "");

        vm.AllObjectDocuments.IsFindBarOpen = false;
        vm.AllObjectDocuments.ClearMarked();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // 5. Переход из «Все документы объекта» к материалу и возврат обратно с сохранением контекста
        vm.AllObjectDocuments.SelectRow(vm.AllObjectDocuments.Table.Rows[0], "MaterialName");
        vm.JumpToMaterialFromAllDocumentsCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool jumpedToMaterial = vm.IsObjectRegistryVisible && vm.CanReturnToAllDocuments &&
            vm.ObjectMaterials.Current?.Id == firstDocEntry.MaterialId;
        vm.ReturnToAllDocumentsCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool returnedToAllDocs = vm.IsAllDocumentsVisible && !vm.CanReturnToAllDocuments &&
            vm.AllObjectDocuments.Current?.DocumentId == firstDocEntry.DocumentId;
        Check("Переход из сводного реестра документов к материалу и возврат обратно сохраняют рабочий контекст",
            jumpedToMaterial && returnedToAllDocs, "");

        // 6. Тёмная тема для всех 3 режимов H.3.3
        UiSettings.Current.Theme = UiTheme.Dark;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("95-h33-materials-mode3-alldocs-dark.png");

        vm.ShowObjectCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("93-h33-materials-mode1-dark.png");

        vm.IsSelectedDocumentsTableMode = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Shot("94-h33-materials-mode2-docs-dark.png");

        // 7. Проверка 24 комбинаций плотности × шрифта на таблице материалов.
        vm.ShowObjectCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var matDataGrid = (DataGrid)objectRows.FindName("Grid");
        bool mat16Ok = true;
        foreach (double rowHeight in UiSettings.AllowedTableRowHeights)
        {
            foreach (double fontSize in UiSettings.AllowedBaseFontSizes)
            {
                UiSettings.Current.TableRowHeight = rowHeight;
                UiSettings.Current.BaseFontSize = fontSize;
                app.ApplyAppearance();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (Math.Abs(matDataGrid.RowHeight - Math.Max(rowHeight, fontSize + 8)) > 0.1 ||
                    Math.Abs((double)app.FindResource("FontSizeBase") - fontSize) > 0.1 ||
                    matDataGrid.ColumnHeaderHeight < fontSize + 8 ||
                    !VisibleGridCellsFit(matDataGrid))
                {
                    mat16Ok = false;
                }
            }
        }
        Check("Все 24 комбинации плотности (22..34 DIP) × шрифта (11..16 DIP) применяются к разделу Материалы с запасом высоты", mat16Ok, "");

        // Вернуть базовые настройки профиля и чистое состояние
        UiSettings.Current.Theme = UiTheme.System;
        UiSettings.Current.TableRowHeight = UiSettings.DefaultTableRowHeight;
        UiSettings.Current.BaseFontSize = UiSettings.DefaultBaseFontSize;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        if (Acts.HasUnsavedChanges) Acts.Save();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task ReviewSettingsRecognitionBatchH34Async()
    {
        App app = (App)System.Windows.Application.Current;
        window.Width = 1400;
        window.Height = 860;
        UiSettings.Current.Theme = UiTheme.Light;
        UiSettings.Current.TableRowHeight = 25;
        UiSettings.Current.BaseFontSize = 12;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        // 1. Единый центр настроек (кнопка ⚙ в верхней панели, 7 разделов, живой поиск и авто-раскрытие финансов)
        var quickSettings = FindButton(window, b => AutomationProperties.GetAutomationId(b) == "SettingsQuickButton");
        _ = window.Dispatcher.InvokeAsync(() => Invoke(quickSettings));
        var settingsDialog = await WaitForDialogAsync("Настройки");
        try
        {
            var navAppearance = FindButton(settingsDialog, b => AutomationProperties.GetAutomationId(b) == "SettingsNavAppearance");
            Invoke(navAppearance);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            SaveWindowPng(Path.Combine(ScreensFolder, "96-h34-settings-appearance-light.png"), settingsDialog);

            var navRecognition = FindButton(settingsDialog, b => AutomationProperties.GetAutomationId(b) == "SettingsNavRecognition");
            Invoke(navRecognition);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            SaveWindowPng(Path.Combine(ScreensFolder, "97-h34-settings-ai-light.png"), settingsDialog);
            var modePicker = ExcelGridController.FindVisualChildren<ComboBox>(settingsDialog)
                .Single(combo => AutomationProperties.GetAutomationId(combo) == "SettingsAiModeCombo");
            bool legacyAutomaticConsent = ExcelGridController.FindVisualChildren<CheckBox>(settingsDialog)
                .Any(box => Equals(box.Content, "Разрешить облачное автораспознавание"));
            Check("Настройки ИИ используют единый режим и активный профиль без отдельной галочки",
                modePicker.IsVisible && modePicker.Items.Count == 2 && !legacyAutomaticConsent, "");

            var searchBox = ExcelGridController.FindVisualChildren<TextBox>(settingsDialog)
                .Single(t => AutomationProperties.GetAutomationId(t) == "SettingsSearchBox");
            SetValue(searchBox, "лимит партии");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var financeSection = ExcelGridController.FindVisualChildren<Controls.CollapsibleSection>(settingsDialog)
                .Single(s => AutomationProperties.GetAutomationId(s) == "SettingsAiFinanceSection");
            bool searchExpandedFinance = financeSection.IsVisible && financeSection.IsExpanded;

            SetValue(searchBox, "несуществующая_настройка_h34");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var noMatches = ExcelGridController.FindVisualChildren<Controls.EmptyStateView>(settingsDialog)
                .Single(v => AutomationProperties.GetAutomationId(v) == "SettingsNoMatchesView");
            bool emptyShown = noMatches.IsVisible;

            var clearBtn = FindButton(settingsDialog, b => AutomationProperties.GetAutomationId(b) == "SettingsSearchClearButton");
            Invoke(clearBtn);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check("Центр настроек фильтрует параметры живым поиском и раскрывает сворачиваемый финансовый блок",
                searchExpandedFinance && emptyShown && !noMatches.IsVisible, "");

            // Тёмная тема для центра настроек (раздел Распознавание и ИИ)
            UiSettings.Current.Theme = UiTheme.Dark;
            app.ApplyAppearance();
            shell.RefreshAppearanceSummary();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            SaveWindowPng(Path.Combine(ScreensFolder, "98-h34-settings-ai-dark.png"), settingsDialog);

            Invoke(FindButton(settingsDialog, b => AutomationProperties.GetAutomationId(b) == "SettingsDoneButton"));
            await UntilAsync(() => !settingsDialog.IsVisible);
        }
        finally
        {
            if (settingsDialog.IsVisible) settingsDialog.Close();
        }

        // 2. Тёмная тема 3-шагового мастера пакетного выпуска с запомненной папкой
        await NavigateUiAsync(ShellSection.Acts);
        window.ActsView.SelectRows(0, 2);
        Invoke(FindButton(window, button => AutomationProperties.GetAutomationId(button) == "OpenBatchRelease"));
        var batchDark = await WaitForDialogAsync("Пакетный выпуск АОСР");
        try
        {
            string remembered = ((TextBox)batchDark.FindName("Destination")).Text;
            var pdfDark = (CheckBox)batchDark.FindName("Pdf");
            Toggle(pdfDark);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            SaveWindowPng(Path.Combine(ScreensFolder, "101-h34-batch-dark.png"), batchDark);
            Check("Повторно открытый мастер пакетного выпуска подставляет последнюю папку назначения",
                !string.IsNullOrWhiteSpace(remembered) && Directory.Exists(remembered), remembered);
            Invoke((Button)batchDark.FindName("CloseWizard"));
            await UntilAsync(() => !batchDark.IsVisible);
        }
        finally
        {
            if (batchDark.IsVisible) batchDark.Close();
        }

        // 3. Объединённое 3-панельное пространство распознавания из меню Инструменты (светлая тема)
        UiSettings.Current.Theme = UiTheme.Light;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var topMenu = (Menu)window.FindName("TopMenuBar");
        var recWorkspace = await OpenTopMenuDialogAsync(topMenu, "Распознать документы", "MenuCategoryTools", "MenuToolsRecognition");
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var recBadge = ExcelGridController.FindVisualChildren<Controls.StatusBadge>(recWorkspace)
                .Single(b => AutomationProperties.GetAutomationId(b) == "RecognitionAiModeBadge");
            var recInline = ExcelGridController.FindVisualChildren<Border>(recWorkspace)
                .Single(b => AutomationProperties.GetAutomationId(b) == "RecognitionInlinePreviewPane");
            var recPreview = ExcelGridController.FindVisualChildren<Border>(recWorkspace)
                .Single(b => AutomationProperties.GetAutomationId(b) == "RecognitionPreviewPane");
            var recPreviewView = ExcelGridController.FindVisualChildren<Viewbox>(recWorkspace)
                .Single(v => AutomationProperties.GetAutomationId(v) == "RecognitionQueuePagePreview");
            await UntilAsync(() => recPreviewView.Child is Canvas);
            SaveWindowPng(Path.Combine(ScreensFolder, "99-h34-recognition-workspace-light.png"), recWorkspace);
            Check("Объединённое пространство распознавания открывается из меню и показывает 3 панели и режим ИИ",
                recBadge.IsVisible && recInline.IsVisible && recPreview.IsVisible, recBadge.Text);
            recWorkspace.Close();
            await UntilAsync(() => !recWorkspace.IsVisible);
        }
        finally
        {
            if (recWorkspace.IsVisible) recWorkspace.Close();
        }

        // 4. Нижняя панель фоновых задач: индикатор и подробный тултип без открытия, служебные метки в подсказке строки,
        //    остановка из панели и строки, очистка завершённых.
        var statusBar = (DocSet.Desktop.Controls.ShellStatusBar)window.FindName("StatusBar");
        var tasksToggle = ExcelGridController.FindVisualChildren<ToggleButton>(statusBar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "BackgroundTasksToggle");
        var tasksDrawer = ExcelGridController.FindVisualChildren<Border>(statusBar)
            .Single(b => AutomationProperties.GetAutomationId(b) == "BackgroundTasksDrawer");

        shell.IsBackgroundTasksOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool hasTrackedBatch = shell.BackgroundTasks.Any(t => t.Category == "Пакетный выпуск");
        bool noEmptyHintInDrawer = !ExcelGridController.FindVisualChildren<TextBlock>(tasksDrawer)
            .Any(t => t.IsVisible && t.Text.Contains("Нет активных фоновых задач", StringComparison.Ordinal));
        await Shot("100-h34-background-tasks-light.png");
        shell.ClearCompletedBackgroundTasksCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Нижняя панель фоновых задач фиксирует выполненные операции, очищает завершённые и не показывает пустую подсказку",
            hasTrackedBatch && !shell.HasBackgroundTaskItems && noEmptyHintInDrawer, "");
        shell.IsBackgroundTasksOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        bool panelStopped = false;
        bool secondStopped = false;
        var panelTask = shell.StartBackgroundTask("Проверка", "Фоновая задача WS-E", "Подробность WS-E", () => panelStopped = true);
        var modalTask = shell.StartBackgroundTask("Проверка", "Диалоговая задача WS-E", "Подробность диалога WS-E",
            () => secondStopped = true, isModal: true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        string activeTooltip = tasksToggle.ToolTip as string ?? "";
        var activeTaskTexts = ExcelGridController.FindVisualChildren<TextBlock>(statusBar)
            .Where(t => t.IsVisible)
            .Select(t => t.Text)
            .ToArray();
        Check("Индикатор активных задач виден без открытия панели",
            tasksToggle.IsVisible && !shell.IsBackgroundTasksOpen && tasksDrawer.Visibility != Visibility.Visible &&
            shell.BackgroundTaskSummary.Length > 0 && activeTaskTexts.Contains(shell.BackgroundTaskSummary), "");
        Check("Тултип индикатора содержит подробный список идущих задач (название и подробность)",
            activeTooltip.Contains(panelTask.Title, StringComparison.Ordinal) &&
            activeTooltip.Contains(panelTask.Detail, StringComparison.Ordinal) &&
            activeTooltip.Contains(modalTask.Title, StringComparison.Ordinal) &&
            activeTooltip.Contains(modalTask.Detail, StringComparison.Ordinal), activeTooltip);

        Toggle(tasksToggle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Клик по индикатору открывает панель фоновых задач",
            shell.IsBackgroundTasksOpen && tasksDrawer.IsVisible, "");
        var rowTooltips = ExcelGridController.FindVisualChildren<Border>(tasksDrawer)
            .Select(b => b.ToolTip)
            .OfType<string>()
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToArray();
        var drawerTexts = ExcelGridController.FindVisualChildren<TextBlock>(tasksDrawer)
            .Where(t => t.IsVisible)
            .Select(t => t.Text)
            .ToArray();
        var rowCancelButtons = ExcelGridController.FindVisualChildren<Button>(tasksDrawer)
            .Where(b => b.IsVisible && (ReferenceEquals(b.Command, panelTask.CancelCommand) ||
                ReferenceEquals(b.Command, modalTask.CancelCommand)))
            .ToArray();
        Check("Строка задачи оставляет статус, название, подробность и «Остановить», а время и режим уносит в тултип",
            drawerTexts.Contains(panelTask.StateLabel) && drawerTexts.Contains(modalTask.StateLabel) &&
            drawerTexts.Contains(panelTask.Title) && drawerTexts.Contains(panelTask.Detail) &&
            rowCancelButtons.Length == 2 && rowCancelButtons.All(b => Equals(b.Content, "Остановить")) &&
            !drawerTexts.Contains(panelTask.TimeLabel) && !drawerTexts.Contains(panelTask.ExecutionLabel) &&
            !drawerTexts.Contains(modalTask.ExecutionLabel) &&
            rowTooltips.Any(t => t.Contains(panelTask.TimeLabel, StringComparison.Ordinal) &&
                t.Contains(panelTask.ExecutionLabel, StringComparison.Ordinal)) &&
            rowTooltips.Any(t => t.Contains(modalTask.TimeLabel, StringComparison.Ordinal) &&
                t.Contains(modalTask.ExecutionLabel, StringComparison.Ordinal)),
            $"panelState={drawerTexts.Contains(panelTask.StateLabel)}, modalState={drawerTexts.Contains(modalTask.StateLabel)}, " +
            $"title={drawerTexts.Contains(panelTask.Title)}, detail={drawerTexts.Contains(panelTask.Detail)}, " +
            $"cancelCount={rowCancelButtons.Length}, cancelLabels={rowCancelButtons.All(b => Equals(b.Content, "Остановить"))}, " +
            $"panelTimeVisible={drawerTexts.Contains(panelTask.TimeLabel)}, panelModeVisible={drawerTexts.Contains(panelTask.ExecutionLabel)}, " +
            $"modalModeVisible={drawerTexts.Contains(modalTask.ExecutionLabel)}, tooltipCount={rowTooltips.Length}, " +
            $"panelTooltip={rowTooltips.Any(t => t.Contains(panelTask.TimeLabel, StringComparison.Ordinal) && t.Contains(panelTask.ExecutionLabel, StringComparison.Ordinal))}, " +
            $"modalTooltip={rowTooltips.Any(t => t.Contains(modalTask.TimeLabel, StringComparison.Ordinal) && t.Contains(modalTask.ExecutionLabel, StringComparison.Ordinal))}");

        Invoke(FindButton(statusBar, b => AutomationProperties.GetAutomationId(b) == "CancelBackgroundTasksButton"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Остановка из панели фоновых задач отменяет идущие задачи", panelStopped && secondStopped, "");
        shell.FinishBackgroundTask(panelTask, BackgroundTaskState.Cancelled, "Остановлено");
        shell.FinishBackgroundTask(modalTask, BackgroundTaskState.Cancelled, "Остановлено");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Invoke(FindButton(tasksDrawer, b => AutomationProperties.GetAutomationId(b) == "ClearCompletedBackgroundTasksButton"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Завершённые фоновые задачи очищаются из панели", !shell.HasBackgroundTaskItems && !shell.HasCompletedBackgroundTasks, "");

        bool rowStopped = false;
        var rowTask = shell.StartBackgroundTask("Проверка", "Задача для строки WS-E", "Остановка из строки WS-E", () => rowStopped = true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var rowStop = ExcelGridController.FindVisualChildren<Button>(tasksDrawer)
            .Single(b => b.IsVisible && ReferenceEquals(b.Command, rowTask.CancelCommand));
        Invoke(rowStop);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Остановка из строки фоновой задачи отменяет выбранную задачу", rowStopped, "");
        shell.FinishBackgroundTask(rowTask, BackgroundTaskState.Cancelled, "Остановлено");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        shell.IsBackgroundTasksOpen = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        UiSettings.Current.Theme = UiTheme.System;
        app.ApplyAppearance();
        shell.RefreshAppearanceSummary();
        if (Acts.HasUnsavedChanges) Acts.Save();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
}
