using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>Окно независимых настроек внешнего вида: тема, плотность таблиц, размер текста и ширина инспектора.</summary>
internal static class AppearanceSettingsDialog
{
    public static void Show(Window owner, Action onApplied)
    {
        var window = DialogShell.CreateWindow(owner, "Внешний вид", 560, 560, minWidth: 420, minHeight: 380);
        var settings = UiSettings.Current;

        var content = new StackPanel();
        var themeButtons = new List<(UiTheme Value, RadioButton Radio)>();
        var densityButtons = new List<(double Value, RadioButton Radio)>();
        var fontButtons = new List<(double Value, RadioButton Radio)>();
        var toolbarModeButtons = new List<(ToolbarLabelMode Value, RadioButton Radio)>();
        var widthButtons = new List<(double Value, Button Button)>();

        var widthValueLabel = new TextBlock { FontWeight = FontWeights.SemiBold };
        widthValueLabel.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");

        var widthSlider = new Slider
        {
            Minimum = UiSettings.MinInspectorWidth,
            Maximum = UiSettings.MaxInspectorWidth,
            TickFrequency = 10,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        AutomationProperties.SetAutomationId(widthSlider, "AppearanceInspectorWidthSlider");
        AutomationProperties.SetName(widthSlider, "Ширина правого инспектора");

        bool syncing = false;
        void SyncControls()
        {
            syncing = true;
            try
            {
                foreach (var (value, radio) in themeButtons) radio.IsChecked = settings.Theme == value;
                foreach (var (value, radio) in densityButtons) radio.IsChecked = Math.Abs(settings.TableRowHeight - value) < 0.1;
                foreach (var (value, radio) in fontButtons) radio.IsChecked = Math.Abs(settings.BaseFontSize - value) < 0.1;
                foreach (var (value, radio) in toolbarModeButtons) radio.IsChecked = settings.ToolbarLabelMode == value;
                widthSlider.Value = settings.InspectorWidth;
                widthValueLabel.Text = $"{settings.InspectorWidth:0} DIP";
            }
            finally
            {
                syncing = false;
            }
        }

        // 1. Тема оформления
        var themePanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (value, label, id) in new[]
        {
            (UiTheme.System, "Системная (как в Windows)", "AppearanceThemeSystem"),
            (UiTheme.Light, "Светлая", "AppearanceThemeLight"),
            (UiTheme.Dark, "Тёмная", "AppearanceThemeDark"),
        })
        {
            var radio = new RadioButton { GroupName = "AppearanceTheme", Content = label, Margin = new Thickness(0, 2, 14, 2) };
            AutomationProperties.SetAutomationId(radio, id);
            radio.Checked += (_, _) =>
            {
                if (syncing) return;
                settings.Theme = value;
                onApplied();
            };
            themeButtons.Add((value, radio));
            themePanel.Children.Add(radio);
        }
        content.Children.Add(Card("1. Тема оформления", themePanel));

        // 2. Плотность таблиц
        var densityPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (value, label, id) in new[]
        {
            (22.0, "Сверхплотный (22 DIP)", "AppearanceDensity22"),
            (25.0, "Компактный (25 DIP)", "AppearanceDensity25"),
            (30.0, "Комфортный (30 DIP)", "AppearanceDensity30"),
            (34.0, "Увеличенный (34 DIP)", "AppearanceDensity34"),
        })
        {
            var radio = new RadioButton { GroupName = "AppearanceDensity", Content = label, Margin = new Thickness(0, 2, 14, 2) };
            AutomationProperties.SetAutomationId(radio, id);
            radio.Checked += (_, _) =>
            {
                if (syncing) return;
                settings.TableRowHeight = value;
                onApplied();
            };
            densityButtons.Add((value, radio));
            densityPanel.Children.Add(radio);
        }
        content.Children.Add(Card("2. Плотность таблиц (высота строки, независимо от шрифта)", densityPanel));

        // 3. Размер шрифта (кегль)
        var fontPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (value, label, id) in new[]
        {
            (11.0, "11 пт (мелкий)", "AppearanceFont11"),
            (12.0, "12 пт (компактный)", "AppearanceFont12"),
            (13.0, "13 пт (стандартный)", "AppearanceFont13"),
            (14.0, "14 пт (крупный)", "AppearanceFont14"),
            (15.0, "15 пт (очень крупный)", "AppearanceFont15"),
            (16.0, "16 пт (максимальный)", "AppearanceFont16"),
        })
        {
            var radio = new RadioButton { GroupName = "AppearanceFont", Content = label, Margin = new Thickness(0, 2, 14, 2) };
            AutomationProperties.SetAutomationId(radio, id);
            radio.Checked += (_, _) =>
            {
                if (syncing) return;
                settings.BaseFontSize = value;
                onApplied();
            };
            fontButtons.Add((value, radio));
            fontPanel.Children.Add(radio);
        }
        content.Children.Add(Card("3. Размер шрифта (кегль, независимо от плотности таблиц)", fontPanel));

        // 4. Кнопки на панелях действий
        var toolbarModePanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (value, label, id) in new[]
        {
            (ToolbarLabelMode.IconAndLabel, "Иконка и подпись (при узком окне — только иконка)", "AppearanceToolbarIconAndLabel"),
            (ToolbarLabelMode.IconOnly, "Только иконка", "AppearanceToolbarIconOnly"),
        })
        {
            var radio = new RadioButton { GroupName = "AppearanceToolbarMode", Content = label, Margin = new Thickness(0, 2, 14, 2) };
            AutomationProperties.SetAutomationId(radio, id);
            radio.Checked += (_, _) =>
            {
                if (syncing) return;
                settings.ToolbarLabelMode = value;
                onApplied();
            };
            toolbarModeButtons.Add((value, radio));
            toolbarModePanel.Children.Add(radio);
        }
        content.Children.Add(Card("4. Отображение кнопок на панелях действий", toolbarModePanel));

        // 4. Ширина правого инспектора
        var widthContainer = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var presetRow = new DockPanel();
        DockPanel.SetDock(widthValueLabel, Dock.Right);
        presetRow.Children.Add(widthValueLabel);
        var presetsWrap = new WrapPanel();
        foreach (var (value, label, id) in new[]
        {
            (380.0, "Узкий (380)", "AppearanceWidth380"),
            (430.0, "Компактный (430)", "AppearanceWidth430"),
            (520.0, "Широкий (520)", "AppearanceWidth520"),
        })
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 6, 0) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) =>
            {
                settings.InspectorWidth = value;
                SyncControls();
                onApplied();
            };
            widthButtons.Add((value, button));
            presetsWrap.Children.Add(button);
        }
        presetRow.Children.Add(presetsWrap);
        widthContainer.Children.Add(presetRow);
        widthSlider.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            settings.InspectorWidth = widthSlider.Value;
            widthValueLabel.Text = $"{settings.InspectorWidth:0} DIP";
            onApplied();
        };
        widthContainer.Children.Add(widthSlider);
        var widthHint = new TextBlock
        {
            Text = "Также меняется перетаскиванием разделителя мышью и сохраняется между запусками.",
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        widthHint.SetResourceReference(FrameworkElement.StyleProperty, "MicroCaptionText");
        widthContainer.Children.Add(widthHint);
        content.Children.Add(Card("4. Ширина правого инспектора", widthContainer));

        var resetButton = new Button { Content = "Сбросить к Компактному", HorizontalAlignment = HorizontalAlignment.Left };
        resetButton.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(resetButton, "AppearanceResetButton");
        resetButton.Click += (_, _) =>
        {
            settings.ResetAppearanceToCompact();
            SyncControls();
            onApplied();
        };

        var closeButton = new Button { Content = "Готово", IsDefault = true };
        closeButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(closeButton, "AppearanceDoneButton");
        closeButton.Click += (_, _) => window.Close();

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content,
        };

        SyncControls();
        window.Content = DialogShell.BuildLayout(
            "Внешний вид",
            "Единая дизайн-система Компактный с независимыми параметрами отображения.",
            scroll,
            [closeButton],
            resetButton);
        window.ShowDialog();
    }

    private static Border Card(string title, UIElement body)
    {
        var stack = new StackPanel();
        var header = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold };
        header.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(header);
        stack.Children.Add(body);

        var border = new Border
        {
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        return border;
    }
}
