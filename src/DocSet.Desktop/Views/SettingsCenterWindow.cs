using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Documents.Pdf;
using DocSet.Domain.Acts;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Views;

internal enum SettingsSection
{
    General,
    Appearance,
    Tables,
    Documents,
    Recognition,
    Storage,
    Advanced,
    Feedback,
}

internal sealed record SettingsCenterActions(
    Action ApplyAppearance,
    Action ChooseWorkspace,
    Action ReviewDrafts,
    Action BackupWorkspace,
    Action RestoreWorkspace,
    Action OpenTrash,
    Action OpenStorageReport,
    Action OpenMaterialFolders,
    Action OpenRecognitionWorkspace,
    Action OpenAiTesting,
    Action OpenObjectCard,
    Action? OpenFeedbackSettings = null);

/// <summary>
/// Единый центр настроек DocSet (H.3.4): вертикальная навигация по 7 разделам, живой поиск по параметрам,
/// встроенная настройка распознавания и ИИ (с вынесенными в сворачиваемые секции финансами и хранением данных).
/// </summary>
internal static class SettingsCenterWindow
{
    private sealed record SectionDescriptor(
        SettingsSection Section,
        string Title,
        string Glyph,
        string AutomationId,
        string Subtitle,
        StackPanel Content,
        List<SettingsSearchEntry> Entries);

    public static void Show(
        Window owner,
        ShellViewModel? shell,
        SettingsCenterActions actions,
        SettingsSection initialSection = SettingsSection.General,
        CloudProfileStore? profileStore = null,
        bool expandAiFinance = false,
        bool expandAiData = false)
    {
        var window = BuildWindow(owner, shell, actions, initialSection, profileStore, expandAiFinance, expandAiData);
        window.ShowDialog();
    }

    internal static Window BuildWindow(
        Window? owner,
        ShellViewModel? shell,
        SettingsCenterActions actions,
        SettingsSection initialSection = SettingsSection.General,
        CloudProfileStore? profileStore = null,
        bool expandAiFinance = false,
        bool expandAiData = false)
    {
        var settings = UiSettings.Current;
        var store = profileStore ?? new CloudProfileStore();
        var window = DialogShell.CreateWindow(owner, "Настройки", 980, 680, minWidth: 580, minHeight: 420);
        AutomationProperties.SetAutomationId(window, "SettingsCenterWindow");

        var sections = new List<SectionDescriptor>();
        var navButtons = new Dictionary<SettingsSection, (Button Button, TextBlock Badge)>();
        RecognitionSettingsPanel? recognitionPanel = null;
        var footerStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        footerStatus.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetAutomationId(footerStatus, "SettingsStatusText");
        AutomationProperties.SetLiveSetting(footerStatus, AutomationLiveSetting.Polite);

        Action? syncAppearanceControls = null;
        Action? refreshLayoutsList = null;

        SectionDescriptor CreateSection(SettingsSection section, string title, string glyph, string navId, string subtitle)
        {
            var desc = new SectionDescriptor(section, title, glyph, navId, subtitle, new StackPanel(), []);
            sections.Add(desc);
            return desc;
        }

        void AddCard(SectionDescriptor desc, string title, string description, UIElement body, string keywords, string automationId)
        {
            var card = Card(title, description, body, automationId);
            desc.Content.Children.Add(card);
            desc.Entries.Add(new SettingsSearchEntry(card, $"{desc.Title} {title} {description} {keywords}"));
        }

        void AddCollapsible(SectionDescriptor desc, string title, string summary, UIElement body, string keywords, string automationId, bool expanded = false)
        {
            var section = new CollapsibleSection
            {
                Title = title,
                SummaryText = summary,
                IsExpanded = expanded,
                Margin = new Thickness(0, 2, 0, 8),
                BodyContent = body,
            };
            AutomationProperties.SetAutomationId(section, automationId);
            desc.Content.Children.Add(section);
            desc.Entries.Add(new SettingsSearchEntry(section, $"{desc.Title} {title} {summary} {keywords}", section));
        }

        // ===== 1. Общие =====
        var general = CreateSection(SettingsSection.General, "Общие", "\uE713", "SettingsNavGeneral",
            "Рабочая область, стартовый раздел и автосохранение черновиков.");
        {
            var wsStack = new StackPanel();
            var wsPath = new TextBox
            {
                Text = shell?.WorkspaceRoot ?? settings.WorkspaceRoot ?? "",
                IsReadOnly = true,
                Margin = new Thickness(0, 0, 0, 6),
            };
            wsPath.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
            AutomationProperties.SetName(wsPath, "Рабочая папка");
            AutomationProperties.SetAutomationId(wsPath, "SettingsWorkspacePathBox");
            wsStack.Children.Add(wsPath);

            var wsActions = new WrapPanel();
            var chooseWs = MakeButton("Выбрать рабочую папку…", "SegmentButton", "SettingsChooseWorkspaceButton");
            chooseWs.Click += (_, _) =>
            {
                actions.ChooseWorkspace();
                wsPath.Text = shell?.WorkspaceRoot ?? settings.WorkspaceRoot ?? "";
            };
            wsActions.Children.Add(chooseWs);
            if (!string.IsNullOrWhiteSpace(wsPath.Text) && Directory.Exists(wsPath.Text))
            {
                var openWs = MakeButton("Открыть в Проводнике", "ToolbarButton", "SettingsOpenWorkspaceFolderButton");
                openWs.Click += (_, _) => OpenPath(wsPath.Text, footerStatus);
                wsActions.Children.Add(openWs);
            }
            wsStack.Children.Add(wsActions);
            AddCard(general, "Рабочая папка DocSet",
                "Каталог хранения строительств, рабочих баз объектов и общей библиотеки материалов.",
                wsStack, "рабочая папка каталог workspace библиотека", "SettingsGeneralWorkspaceCard");

            var startStack = new StackPanel();
            var sectionItems = new (ShellSection Value, string Label)[]
            {
                (ShellSection.Object, "Карточка объекта"),
                (ShellSection.Acts, "Акты АОСР"),
                (ShellSection.Materials, "Материалы"),
                (ShellSection.Schemes, "Схемы и протоколы"),
                (ShellSection.Design, "Рабочая документация"),
                (ShellSection.Normative, "Нормативы (НТД)"),
                (ShellSection.People, "Люди и подписанты"),
                (ShellSection.Organizations, "Организации"),
            };
            var lastSectionCombo = new ComboBox
            {
                ItemsSource = sectionItems.Select(item => item.Label).ToArray(),
                SelectedIndex = Math.Max(0, Array.FindIndex(sectionItems, item => item.Value == settings.LastSection)),
                MaxWidth = 300,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(lastSectionCombo, "Раздел при открытии объекта");
            AutomationProperties.SetAutomationId(lastSectionCombo, "SettingsLastSectionCombo");
            lastSectionCombo.SelectionChanged += (_, _) =>
            {
                if (lastSectionCombo.SelectedIndex >= 0 && lastSectionCombo.SelectedIndex < sectionItems.Length)
                {
                    settings.LastSection = sectionItems[lastSectionCombo.SelectedIndex].Value;
                    footerStatus.Text = $"Раздел при открытии: {sectionItems[lastSectionCombo.SelectedIndex].Label}.";
                }
            };
            startStack.Children.Add(lastSectionCombo);
            int recentCount = shell?.Recent.Count ?? 0;
            var recentNote = Caption($"Недавних объектов в рабочей области: {recentCount} (хранится до 10 записей в recent.json).");
            recentNote.Margin = new Thickness(0, 6, 0, 0);
            startStack.Children.Add(recentNote);
            AddCard(general, "Стартовый раздел и недавние объекты",
                "Последний открытый раздел восстанавливается автоматически при открытии объекта.",
                startStack, "стартовый раздел последний раздел недавние объекты recent", "SettingsGeneralStartupCard");

            var draftStack = new StackPanel();
            draftStack.Children.Add(Body(shell?.HasObject == true
                ? $"Автосохранение черновика выполняется каждые 20 с. Текущее состояние: {shell.Acts.DraftStatus}"
                : "Автосохранение черновика выполняется каждые 20 с для открытого рабочего объекта."));
            var openDrafts = MakeButton("Открыть черновики объекта…", "SegmentButton", "SettingsOpenDraftsButton");
            openDrafts.IsEnabled = shell?.HasObject == true;
            openDrafts.Margin = new Thickness(0, 6, 0, 0);
            openDrafts.HorizontalAlignment = HorizontalAlignment.Left;
            openDrafts.Click += (_, _) => actions.ReviewDrafts();
            draftStack.Children.Add(openDrafts);
            AddCard(general, "Автосохранение черновиков",
                "Защита незавершённого ввода при аварийном закрытии программы (Foundation C).",
                draftStack, "автосохранение черновик восстановление ввод", "SettingsGeneralDraftsCard");
        }

        // ===== 2. Внешний вид =====
        var appearance = CreateSection(SettingsSection.Appearance, "Внешний вид", "\uE790", "SettingsNavAppearance",
            "Единая дизайн-система Компактный с 4 независимыми параметрами отображения.");
        {
            var themeButtons = new List<(UiTheme Value, RadioButton Radio)>();
            var densityButtons = new List<(double Value, RadioButton Radio)>();
            var fontButtons = new List<(double Value, RadioButton Radio)>();

            var widthValueLabel = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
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

            var sidebarCheck = new CheckBox { Content = "Сворачивать левую панель навигации по умолчанию", Margin = new Thickness(0, 2, 0, 4) };
            AutomationProperties.SetAutomationId(sidebarCheck, "SettingsAppearanceSidebarCollapsedCheck");
            var inspectorCheck = new CheckBox { Content = "Раскрывать правый контекстный инспектор", Margin = new Thickness(0, 2, 0, 4) };
            AutomationProperties.SetAutomationId(inspectorCheck, "SettingsAppearanceInspectorOpenCheck");
            var bgPanelCheck = new CheckBox { Content = "Раскрывать нижнюю панель фоновых задач", Margin = new Thickness(0, 2, 0, 0) };
            AutomationProperties.SetAutomationId(bgPanelCheck, "SettingsAppearanceBackgroundPanelCheck");

            bool syncing = false;
            void SyncAppearance()
            {
                syncing = true;
                try
                {
                    foreach (var (value, radio) in themeButtons) radio.IsChecked = settings.Theme == value;
                    foreach (var (value, radio) in densityButtons) radio.IsChecked = Math.Abs(settings.TableRowHeight - value) < 0.1;
                    foreach (var (value, radio) in fontButtons) radio.IsChecked = Math.Abs(settings.BaseFontSize - value) < 0.1;
                    widthSlider.Value = settings.InspectorWidth;
                    widthValueLabel.Text = $"{settings.InspectorWidth:0} DIP";
                    sidebarCheck.IsChecked = settings.SidebarCollapsed;
                    inspectorCheck.IsChecked = !settings.InspectorCollapsed;
                    bgPanelCheck.IsChecked = settings.BackgroundPanelExpanded;
                }
                finally { syncing = false; }
            }
            syncAppearanceControls = SyncAppearance;

            var themePanel = new WrapPanel();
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
                    actions.ApplyAppearance();
                    footerStatus.Text = $"Тема: {UiSettings.ThemeLabel(value)}.";
                };
                themeButtons.Add((value, radio));
                themePanel.Children.Add(radio);
            }
            AddCard(appearance, "1. Тема оформления",
                "Применяется мгновенно ко всем открытым окнам с поддержкой высокого контраста Windows.",
                themePanel, "тема светлая тёмная системная контраст оформление", "SettingsAppearanceThemeCard");

            var densityPanel = new WrapPanel();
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
                    actions.ApplyAppearance();
                    footerStatus.Text = $"Плотность таблиц: {UiSettings.DensityLabel(value)} ({value:0} DIP).";
                };
                densityButtons.Add((value, radio));
                densityPanel.Children.Add(radio);
            }
            AddCard(appearance, "2. Плотность таблиц",
                "Высота строк таблиц в DIP, настраивается независимо от размера шрифта.",
                densityPanel, "плотность таблиц высота строк компактный сверхплотный комфортный увеличенный", "SettingsAppearanceDensityCard");

            var fontPanel = new WrapPanel();
            foreach (var (value, label, id) in new[]
            {
                (11.0, "11 DIP (мелкий)", "AppearanceFont11"),
                (12.0, "12 DIP (компактный)", "AppearanceFont12"),
                (13.0, "13 DIP (стандартный)", "AppearanceFont13"),
                (14.0, "14 DIP (крупный)", "AppearanceFont14"),
                (15.0, "15 DIP (очень крупный)", "AppearanceFont15"),
                (16.0, "16 DIP (максимальный)", "AppearanceFont16"),
            })
            {
                var radio = new RadioButton { GroupName = "AppearanceFont", Content = label, Margin = new Thickness(0, 2, 14, 2) };
                AutomationProperties.SetAutomationId(radio, id);
                radio.Checked += (_, _) =>
                {
                    if (syncing) return;
                    settings.BaseFontSize = value;
                    actions.ApplyAppearance();
                    footerStatus.Text = $"Размер шрифта: {value:0} DIP.";
                };
                fontButtons.Add((value, radio));
                fontPanel.Children.Add(radio);
            }
            AddCard(appearance, "3. Размер шрифта",
                "Размер шрифта в DIP (12 DIP = 9 пт, 16 DIP = 12 пт). Применяется к таблицам, формам и диалогам независимо от высоты строк.",
                fontPanel, "шрифт кегль пт размер текста типографика dip", "SettingsAppearanceFontCard");

            var toolbarModePanel = new WrapPanel();
            foreach (var (value, label, id) in new[]
            {
                (ToolbarLabelMode.IconAndLabel, "Иконка и подпись (при узком окне — только иконка)", "SettingsToolbarIconAndLabel"),
                (ToolbarLabelMode.IconOnly, "Только иконка", "SettingsToolbarIconOnly"),
            })
            {
                var radio = new RadioButton { GroupName = "SettingsToolbarMode", Content = label, Margin = new Thickness(0, 2, 14, 2), IsChecked = settings.ToolbarLabelMode == value };
                AutomationProperties.SetAutomationId(radio, id);
                radio.Checked += (_, _) =>
                {
                    if (syncing) return;
                    settings.ToolbarLabelMode = value;
                    actions.ApplyAppearance();
                    footerStatus.Text = value == ToolbarLabelMode.IconOnly ? "Кнопки: только иконки." : "Кнопки: иконка и подпись (с автоскрытием).";
                };
                toolbarModePanel.Children.Add(radio);
            }
            AddCard(appearance, "4. Кнопки на панелях действий",
                "В режиме «Иконка и подпись» при сужении рабочей области подписи автоматически скрываются.",
                toolbarModePanel, "кнопки тулбар иконки подписи панель", "SettingsAppearanceToolbarModeCard");

            var widthStack = new StackPanel();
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
                var button = MakeButton(label, "SegmentButton", id);
                button.Click += (_, _) =>
                {
                    settings.InspectorWidth = value;
                    SyncAppearance();
                    actions.ApplyAppearance();
                };
                presetsWrap.Children.Add(button);
            }
            presetRow.Children.Add(presetsWrap);
            widthStack.Children.Add(presetRow);
            widthSlider.ValueChanged += (_, _) =>
            {
                if (syncing) return;
                settings.InspectorWidth = widthSlider.Value;
                widthValueLabel.Text = $"{settings.InspectorWidth:0} DIP";
                actions.ApplyAppearance();
            };
            widthStack.Children.Add(widthSlider);
            AddCard(appearance, "5. Ширина правого инспектора",
                "Также меняется перетаскиванием разделителя мышью и сохраняется между запусками.",
                widthStack, "ширина правого инспектора разделитель", "SettingsAppearanceWidthCard");

            var panelsStack = new StackPanel();
            sidebarCheck.Click += (_, _) =>
            {
                if (syncing) return;
                settings.SidebarCollapsed = sidebarCheck.IsChecked == true;
                if (shell is not null) shell.IsSidebarCollapsed = settings.SidebarCollapsed;
            };
            inspectorCheck.Click += (_, _) =>
            {
                if (syncing) return;
                bool open = inspectorCheck.IsChecked == true;
                settings.InspectorCollapsed = !open;
                if (shell is not null) shell.IsInspectorOpen = open;
                actions.ApplyAppearance();
            };
            bgPanelCheck.Click += (_, _) =>
            {
                if (syncing) return;
                bool expanded = bgPanelCheck.IsChecked == true;
                settings.BackgroundPanelExpanded = expanded;
                if (shell is not null) shell.IsBackgroundTasksOpen = expanded;
            };
            panelsStack.Children.Add(sidebarCheck);
            panelsStack.Children.Add(inspectorCheck);
            panelsStack.Children.Add(bgPanelCheck);
            var resetAppearance = MakeButton("Сбросить к Компактному", "ToolbarButton", "AppearanceResetButton");
            resetAppearance.Margin = new Thickness(0, 8, 0, 0);
            resetAppearance.HorizontalAlignment = HorizontalAlignment.Left;
            resetAppearance.Click += (_, _) =>
            {
                settings.ResetAppearanceToCompact();
                SyncAppearance();
                actions.ApplyAppearance();
                footerStatus.Text = "Внешний вид сброшен к стандартным параметрам Компактный.";
            };
            panelsStack.Children.Add(resetAppearance);
            AddCard(appearance, "Панели интерфейса и сброс",
                "Состояния навигации, инспектора и нижней панели фоновых задач.",
                panelsStack, "панели навигация инспектор фоновые задачи сбросить компактный", "SettingsAppearancePanelsCard");

            SyncAppearance();
        }

        // ===== 3. Таблицы и редактирование =====
        var tables = CreateSection(SettingsSection.Tables, "Таблицы и редактирование", "\uE80A", "SettingsNavTables",
            "Сохранённые раскладки столбцов таблиц и состав копирования актов по умолчанию.");
        {
            var layoutsStack = new StackPanel();
            var layoutsList = new ListBox { MinHeight = 72, MaxHeight = 140, Margin = new Thickness(0, 0, 0, 6) };
            AutomationProperties.SetName(layoutsList, "Сохранённые раскладки таблиц");
            AutomationProperties.SetAutomationId(layoutsList, "SettingsGridLayoutsList");
            var layoutsSummary = Caption();
            void RefreshLayouts()
            {
                var keys = settings.SavedGridKeys;
                layoutsList.ItemsSource = keys.Select(key => new GridLayoutRow(key, FormatGridKey(key))).ToArray();
                layoutsList.DisplayMemberPath = nameof(GridLayoutRow.Display);
                layoutsSummary.Text = keys.Count == 0
                    ? "Пользовательские раскладки столбцов не сохранены — используются стандартные ширины и порядок."
                    : $"Сохранено раскладок таблиц: {keys.Count}. Изменения вступят в силу при повторном открытии таблицы.";
            }
            layoutsStack.Children.Add(layoutsSummary);
            layoutsStack.Children.Add(layoutsList);
            var layoutActions = new WrapPanel();
            var resetOne = MakeButton("Сбросить выбранную", "SegmentButton", "SettingsResetSelectedLayoutButton");
            resetOne.Click += (_, _) =>
            {
                if (layoutsList.SelectedItem is not GridLayoutRow row) return;
                settings.ResetLayout(row.Key);
                RefreshLayouts();
            refreshLayoutsList = RefreshLayouts;
                footerStatus.Text = $"Сброшена раскладка: {row.Display}.";
            };
            var resetAll = MakeButton("Сбросить все раскладки", "ToolbarButton", "SettingsResetAllLayoutsButton");
            resetAll.Click += (_, _) =>
            {
                int removed = settings.ResetAllLayouts();
                RefreshLayouts();
            refreshLayoutsList = RefreshLayouts;
                footerStatus.Text = removed == 0 ? "Нет сохранённых раскладок для сброса." : $"Сброшено раскладок таблиц: {removed}.";
            };
            layoutActions.Children.Add(resetOne);
            layoutActions.Children.Add(resetAll);
            layoutsStack.Children.Add(layoutActions);
            RefreshLayouts();
            refreshLayoutsList = RefreshLayouts;
            AddCard(tables, "Раскладки столбцов таблиц",
                "Порядок, ширины, видимость и закрепление столбцов сохраняются отдельно для каждой таблицы.",
                layoutsStack, "таблицы колонки столбцы раскладка ширина порядок закрепление сброс", "SettingsTablesLayoutsCard");

            var copyStack = new StackPanel();
            var copyState = settings.ActCopyOptions;
            var copyChecks = new List<(string Label, Func<ActCopyOptions, bool> Get, Func<ActCopyOptions, bool, ActCopyOptions> Set, CheckBox Box)>();
            CheckBox AddCopyOption(string label, Func<ActCopyOptions, bool> get, Func<ActCopyOptions, bool, ActCopyOptions> set)
            {
                var box = new CheckBox { Content = label, IsChecked = get(copyState), Margin = new Thickness(0, 2, 12, 3) };
                copyChecks.Add((label, get, set, box));
                return box;
            }
            var copyWrap = new StackPanel();
            copyWrap.Children.Add(AddCopyOption("Основные реквизиты работы", o => o.BasicRequisites, (o, v) => o with { BasicRequisites = v }));
            copyWrap.Children.Add(AddCopyOption("Даты работ и акта", o => o.Dates, (o, v) => o with { Dates = v }));
            copyWrap.Children.Add(AddCopyOption("Объёмы и единицы измерения", o => o.VolumesAndUnits, (o, v) => o with { VolumesAndUnits = v }));
            var materialsBox = AddCopyOption("Материалы акта", o => o.Materials, (o, v) => o with { Materials = v });
            var materialDocsBox = AddCopyOption("Документы материалов (при включённых материалах)", o => o.MaterialDocuments, (o, v) => o with { MaterialDocuments = v });
            copyWrap.Children.Add(materialsBox);
            copyWrap.Children.Add(materialDocsBox);
            copyWrap.Children.Add(AddCopyOption("Рабочая документация (РД)", o => o.DesignDocuments, (o, v) => o with { DesignDocuments = v }));
            copyWrap.Children.Add(AddCopyOption("Нормативы (НТД)", o => o.Normatives, (o, v) => o with { Normatives = v }));
            copyWrap.Children.Add(AddCopyOption("Исполнительные схемы", o => o.Schemes, (o, v) => o with { Schemes = v }));
            copyWrap.Children.Add(AddCopyOption("Протоколы испытаний и обследований", o => o.Protocols, (o, v) => o with { Protocols = v }));
            copyWrap.Children.Add(AddCopyOption("Подписанты и представители", o => o.Signatories, (o, v) => o with { Signatories = v }));
            copyWrap.Children.Add(AddCopyOption("Дополнительные сведения и приложения", o => o.AdditionalInfo, (o, v) => o with { AdditionalInfo = v }));

            bool syncingCopy = false;
            void SyncCopyBoxes()
            {
                syncingCopy = true;
                try
                {
                    var normalized = settings.ActCopyOptions;
                    foreach (var (_, get, _, box) in copyChecks) box.IsChecked = get(normalized);
                    materialDocsBox.IsEnabled = normalized.Materials;
                }
                finally { syncingCopy = false; }
            }
            foreach (var (_, _, set, box) in copyChecks)
            {
                box.Click += (_, _) =>
                {
                    if (syncingCopy) return;
                    var current = settings.ActCopyOptions;
                    settings.ActCopyOptions = set(current, box.IsChecked == true).Normalized();
                    SyncCopyBoxes();
                    footerStatus.Text = "Параметры копирования актов по умолчанию сохранены.";
                };
            }
            SyncCopyBoxes();
            copyStack.Children.Add(copyWrap);
            var resetCopy = MakeButton("Выбрать полный состав", "ToolbarButton", "SettingsResetCopyOptionsButton");
            resetCopy.Margin = new Thickness(0, 6, 0, 0);
            resetCopy.HorizontalAlignment = HorizontalAlignment.Left;
            resetCopy.Click += (_, _) =>
            {
                settings.ActCopyOptions = ActCopyOptions.Full;
                SyncCopyBoxes();
                footerStatus.Text = "Восстановлен полный состав копирования актов.";
            };
            copyStack.Children.Add(resetCopy);
            AddCard(tables, "Копирование актов по умолчанию",
                "Эти флаги предзаполняются в диалоге копирования актов. Номер и история выпуска никогда не копируются.",
                copyStack, "копирование актов редактирование материалы схемы протоколы подписанты", "SettingsTablesCopyCard");
        }

        // ===== 4. Документы и выпуск =====
        var documents = CreateSection(SettingsSection.Documents, "Документы и выпуск", "\uE8A5", "SettingsNavDocuments",
            "Параметры формирования АОСР, реестров, шаблонов объекта и локального движка PDF.");
        {
            if (shell?.HasObject == true && shell.Card is { } cardVm)
            {
                var genStack = new StackPanel();
                var shortNames = new CheckBox { Content = "Сокращённые ФИО подписантов (Фамилия И.О.)", IsChecked = cardVm.ShortSignatoryNames, Margin = new Thickness(0, 2, 0, 4) };
                shortNames.Click += (_, _) => cardVm.ShortSignatoryNames = shortNames.IsChecked == true;
                var matNames = new CheckBox { Content = "Указывать названия материалов в приложениях", IsChecked = cardVm.MaterialNamesInAppendix, Margin = new Thickness(0, 2, 0, 4) };
                matNames.Click += (_, _) => cardVm.MaterialNamesInAppendix = matNames.IsChecked == true;
                var sheets = new CheckBox { Content = "Указывать количество листов в приложениях", IsChecked = cardVm.SheetCountInAppendix, Margin = new Thickness(0, 2, 0, 4) };
                sheets.Click += (_, _) => cardVm.SheetCountInAppendix = sheets.IsChecked == true;
                var matReg = new CheckBox { Content = "Формировать реестр документов материалов (XLSX)", IsChecked = cardVm.MaterialRegistryEnabled, Margin = new Thickness(0, 2, 0, 4) };
                matReg.Click += (_, _) => cardVm.MaterialRegistryEnabled = matReg.IsChecked == true;
                var appReg = new CheckBox { Content = "Формировать реестр приложений (схем и протоколов, XLSX)", IsChecked = cardVm.AppendixRegistryEnabled, Margin = new Thickness(0, 2, 0, 6) };
                appReg.Click += (_, _) => cardVm.AppendixRegistryEnabled = appReg.IsChecked == true;

                genStack.Children.Add(shortNames);
                genStack.Children.Add(matNames);
                genStack.Children.Add(sheets);
                genStack.Children.Add(matReg);
                genStack.Children.Add(appReg);

                var thresholdRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
                var thresholdLabel = Caption("Порог перехода на реестр (документов > N): ");
                thresholdLabel.VerticalAlignment = VerticalAlignment.Center;
                var thresholdBox = new TextBox { Text = cardVm.RegistryThreshold, Width = 64 };
                thresholdBox.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
                AutomationProperties.SetName(thresholdBox, "Порог реестра документов");
                thresholdBox.LostFocus += (_, _) => cardVm.RegistryThreshold = thresholdBox.Text;
                thresholdRow.Children.Add(thresholdLabel);
                thresholdRow.Children.Add(thresholdBox);
                genStack.Children.Add(thresholdRow);

                var numberInfo = Caption($"Маска номера акта (пример): {cardVm.NumberPreview} · Экземпляров: {cardVm.DefaultCopies}");
                numberInfo.Margin = new Thickness(0, 2, 0, 6);
                genStack.Children.Add(numberInfo);

                var openCardBtn = MakeButton("Открыть карточку объекта для маски номера и подписантов…", "SegmentButton", "SettingsOpenObjectCardButton");
                openCardBtn.HorizontalAlignment = HorizontalAlignment.Left;
                openCardBtn.Click += (_, _) => { window.Close(); actions.OpenObjectCard(); };
                genStack.Children.Add(openCardBtn);

                AddCard(documents, $"Параметры выпуска объекта «{shell.CurrentObjectName}»",
                    "Изменения применяются к текущему объекту, поддерживают Отменить/Повторить и сохраняются вместе с объектом.",
                    genStack, "документы выпуск аоср реестр подписанты порог маска номера docx xlsx", "SettingsDocumentsObjectCard");

                var tplStack = new StackPanel();
                tplStack.Children.Add(Body($"Папка шаблонов: {cardVm.TemplatesFolder}"));
                var tplStatus = Caption(cardVm.TemplateReport);
                tplStatus.Margin = new Thickness(0, 4, 0, 6);
                tplStack.Children.Add(tplStatus);
                var tplButtons = new WrapPanel();
                var checkTpl = MakeButton("Проверить шаблоны", "SegmentButton", "SettingsCheckTemplatesButton");
                checkTpl.Click += (_, _) => { cardVm.CheckTemplatesCommand.Execute(null); tplStatus.Text = cardVm.TemplateReport; };
                var restoreTpl = MakeButton("Восстановить встроенные шаблоны", "ToolbarButton", "SettingsRestoreTemplatesButton");
                restoreTpl.Click += (_, _) => { cardVm.RestoreTemplatesCommand.Execute(null); tplStatus.Text = cardVm.TemplateReport; };
                tplButtons.Children.Add(checkTpl);
                tplButtons.Children.Add(restoreTpl);
                tplStack.Children.Add(tplButtons);
                AddCard(documents, "Шаблоны АОСР и реестров",
                    "Проверка целостности закладок и восстановление штатных шаблонов DOCX/XLSX объекта.",
                    tplStack, "шаблоны docx xlsx закладки восстановить проверить", "SettingsDocumentsTemplatesCard");
            }
            else
            {
                var empty = new EmptyStateView
                {
                    Title = "Рабочий объект не открыт",
                    Description = "Параметры генерации АОСР, реестров, маски номеров и шаблонов хранятся в базе конкретного объекта. Откройте объект, чтобы настроить их здесь или в разделе «Карточка объекта».",
                };
                AddCard(documents, "Параметры выпуска объекта", "", empty,
                    "документы выпуск аоср реестр шаблоны маска номера", "SettingsDocumentsNoObjectCard");
            }

            // Папка пакетного выпуска и состояние локального PDF
            var batchStack = new StackPanel();
            var lastFolderBox = new TextBox
            {
                Text = settings.LastBatchOutputFolder ?? "",
                IsReadOnly = true,
                Margin = new Thickness(0, 0, 0, 6),
            };
            lastFolderBox.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
            AutomationProperties.SetName(lastFolderBox, "Последняя папка пакетного выпуска");
            batchStack.Children.Add(Caption("Последняя папка назначения пакетного выпуска:"));
            batchStack.Children.Add(lastFolderBox);
            var folderBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            var pickBatchFolder = MakeButton("Выбрать папку по умолчанию…", "SegmentButton", "SettingsPickBatchFolderButton");
            pickBatchFolder.Click += (_, _) =>
            {
                if (Dialogs.PickFolder(window, "Папка назначения для пакетного выпуска АОСР", lastFolderBox.Text) is { } folder)
                {
                    settings.LastBatchOutputFolder = folder;
                    lastFolderBox.Text = folder;
                    footerStatus.Text = "Папка назначения пакетного выпуска сохранена.";
                }
            };
            var clearBatchFolder = MakeButton("Сбросить", "ToolbarButton", "SettingsClearBatchFolderButton");
            clearBatchFolder.Click += (_, _) =>
            {
                settings.LastBatchOutputFolder = null;
                lastFolderBox.Text = "";
                footerStatus.Text = "Папка назначения пакетного выпуска очищена.";
            };
            folderBtns.Children.Add(pickBatchFolder);
            folderBtns.Children.Add(clearBatchFolder);
            batchStack.Children.Add(folderBtns);

            var pdfResolution = LocalPdfBatchEngine.ResolveFromEnvironment(probeSystemPython: false);
            var pdfStatus = Caption(
                $"LibreOffice: {pdfResolution.LibreOffice.Label} · Python (pypdf/Pillow): {pdfResolution.Python.Label}. Нажмите «Проверить компоненты PDF» для запуска проверки.");
            var checkPdf = MakeButton("Проверить компоненты PDF", "SegmentButton", "SettingsCheckPdfEngineButton");
            checkPdf.HorizontalAlignment = HorizontalAlignment.Left;
            checkPdf.Margin = new Thickness(0, 0, 0, 4);
            checkPdf.Click += async (_, _) =>
            {
                checkPdf.IsEnabled = false;
                pdfStatus.Text = "Проверяю LibreOffice и Python (pypdf, Pillow)…";
                try
                {
                    string version = await Task.Run(() => LocalPdfBatchEngine.CreateDeferredFromEnvironment().CheckAvailability(CancellationToken.None));
                    pdfStatus.Text = "Компоненты PDF готовы: " + version;
                }
                catch (Exception ex) { pdfStatus.Text = "Компоненты PDF недоступны: " + ex.Message; }
                finally { checkPdf.IsEnabled = true; }
            };
            batchStack.Children.Add(checkPdf);
            batchStack.Children.Add(pdfStatus);
            AddCard(documents, "Пакетный выпуск и локальный PDF",
                "Запоминание папки назначения и диагностика локальных компонентов PDF (сначала явный путь, затем встроенные компоненты DocSet, затем системная установка).",
                batchStack, "пакетный выпуск pdf libreoffice python папка назначения", "SettingsDocumentsPdfCard");
        }

        // ===== 5. Распознавание и ИИ =====
        var recognition = CreateSection(SettingsSection.Recognition, "Распознавание и ИИ", "\uE99A", "SettingsNavRecognition",
            "Локальный OCR, Ollama, активный профиль API для всех функций ИИ, история расходов и хранение данных.");
        {
            recognitionPanel = new RecognitionSettingsPanel(
                window,
                store,
                shell?.Acts.Session,
                includeAdvancedSections: true,
                expandFinanceInitially: expandAiFinance,
                expandDataInitially: expandAiData,
                onOpenRecognitionWorkspace: shell?.HasObject == true
                    ? () => { window.Close(); actions.OpenRecognitionWorkspace(); }
                    : null);
            recognition.Content.Children.Add(recognitionPanel.Root);
            recognition.Entries.AddRange(recognitionPanel.SearchEntries);
        }

        // ===== 6. Хранение и резервные копии =====
        var storage = CreateSection(SettingsSection.Storage, "Хранение и резервные копии", "\uEDA2", "SettingsNavStorage",
            "Пути баз данных, резервные копии рабочей области, состояние хранилища, папки материалов и корзина.");
        {
            var pathsStack = new StackPanel();
            string wsRoot = shell?.WorkspaceRoot ?? settings.WorkspaceRoot ?? "";
            pathsStack.Children.Add(Body($"Рабочая область: {wsRoot}"));
            pathsStack.Children.Add(Caption($"Общая библиотека: {Path.Combine(wsRoot, "_library", "library.docset")}"));
            if (shell?.HasObject == true && shell.Acts.Session is { } session)
                pathsStack.Children.Add(Caption($"Текущий объект: {session.Location.Folder}"));
            AddCard(storage, "Расположение данных",
                "Локальные базы SQLite (object.docset и library.docset) без хранения в облачных синхронизируемых папках.",
                pathsStack, "хранение пути база данных sqlite библиотека объект", "SettingsStoragePathsCard");

            var backupStack = new StackPanel();
            string backupNote = shell?.CanBackupWorkspace == true
                ? "Рабочая область готова к созданию проверяемой резервной копии."
                : shell?.HasObject == true
                    ? "Для создания резервной копии рабочей области сначала закройте открытый объект."
                    : "Убедитесь, что рабочая область доступна и не выполняются фоновые задачи распознавания.";
            backupStack.Children.Add(Body(backupNote));
            var backupButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var createBackup = MakeButton("Создать резервную копию…", "PrimaryButton", "SettingsCreateBackupButton");
            createBackup.IsEnabled = shell?.IsWorkspaceReady == true;
            createBackup.Click += (_, _) => { window.Close(); actions.BackupWorkspace(); };
            var restoreBackup = MakeButton("Восстановить резервную копию…", "SegmentButton", "SettingsRestoreBackupButton");
            restoreBackup.Click += (_, _) => { window.Close(); actions.RestoreWorkspace(); };
            backupButtons.Children.Add(createBackup);
            backupButtons.Children.Add(restoreBackup);
            backupStack.Children.Add(backupButtons);
            AddCard(storage, "Резервное копирование и восстановление",
                "Создаёт проверяемый архив рабочей области с манифестом и контрольными суммами SHA-256 (Foundation C).",
                backupStack, "резервная копия бэкап восстановление архив манифест", "SettingsStorageBackupCard");

            var maintStack = new StackPanel();
            var maintButtons = new WrapPanel();
            var storageReport = MakeButton("Состояние хранилища и очистка…", "SegmentButton", "SettingsOpenStorageReportButton");
            storageReport.IsEnabled = shell?.HasObject == true;
            storageReport.Click += (_, _) => { window.Close(); actions.OpenStorageReport(); };
            var foldersBtn = MakeButton("Читаемые папки материалов…", "SegmentButton", "SettingsOpenMaterialFoldersButton");
            foldersBtn.IsEnabled = shell?.HasObject == true;
            foldersBtn.Click += (_, _) => { window.Close(); actions.OpenMaterialFolders(); };
            var trashBtn = MakeButton("Корзина…", "SegmentButton", "SettingsOpenTrashButton");
            trashBtn.IsEnabled = shell?.IsWorkspaceReady == true;
            trashBtn.Click += (_, _) => { window.Close(); actions.OpenTrash(); };
            maintButtons.Children.Add(storageReport);
            maintButtons.Children.Add(foldersBtn);
            maintButtons.Children.Add(trashBtn);
            maintStack.Children.Add(maintButtons);
            AddCard(storage, "Обслуживание хранилища и корзина",
                "Проверка ссылок, журналируемая очистка подтверждённых копий, читаемые папки материалов и восстановление из корзины.",
                maintStack, "хранилище очистка корзина папки материалов обслуживание", "SettingsStorageMaintenanceCard");
        }

        // ===== 7. Дополнительные настройки =====
        var advanced = CreateSection(SettingsSection.Advanced, "Дополнительные настройки", "\uE90F", "SettingsNavAdvanced",
            "Техническая диагностика среды, тестирование моделей ИИ и сброс пользовательских настроек интерфейса.");
        {
            var diagBody = new StackPanel();
            var assembly = typeof(MainWindow).Assembly;
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "—";
            string revision = version.Split('+', 2) is [_, var rev] ? rev : "Не указана";
            diagBody.Children.Add(Body($"Версия сборки: {version}"));
            diagBody.Children.Add(Caption($"Git-ревизия: {revision}"));
            diagBody.Children.Add(Caption($"Исполняемый файл: {Environment.ProcessPath ?? "—"}"));
            diagBody.Children.Add(Caption($"Файл настроек интерфейса: {settings.SettingsFilePath}"));
            var diagPdf = LocalPdfBatchEngine.ResolveFromEnvironment(probeSystemPython: false);
            diagBody.Children.Add(Caption($"DOCSET_AI_PROFILE_DIR: {Environment.GetEnvironmentVariable("DOCSET_AI_PROFILE_DIR") ?? "(по умолчанию %LocalAppData%\\DocSet\\AI)"}"));
            diagBody.Children.Add(Caption($"LibreOffice ({diagPdf.LibreOffice.Label}): {(string.IsNullOrWhiteSpace(diagPdf.LibreOffice.Path) ? "не найден" : diagPdf.LibreOffice.Path)}"));
            diagBody.Children.Add(Caption($"Python PDF ({diagPdf.Python.Label}): {(string.IsNullOrWhiteSpace(diagPdf.Python.Path) ? "не найден" : diagPdf.Python.Path)}"));
            if (shell?.HasRecoveryIssues == true)
            {
                var recoveryWarn = Caption($"Журнал восстановления требует проверки: {shell.RecoveryInfo}");
                recoveryWarn.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                recoveryWarn.Margin = new Thickness(0, 6, 0, 0);
                diagBody.Children.Add(recoveryWarn);
            }
            AddCollapsible(advanced, "Диагностика сборки и переменных среды",
                $"Сборка {version} · пути конфигурации и переменные среды",
                diagBody, "диагностика версия сборка git переменные среды журнал восстановления", "SettingsAdvancedDiagnosticsSection");

            var testingBody = new StackPanel();
            testingBody.Children.Add(Body("Интерактивное сравнение моделей ИИ на выбранных страницах документа с эталоном и экспортом JSON."));
            var openTesting = MakeButton("Открыть «Тестирование ИИ»…", "SegmentButton", "SettingsOpenAiTestingButton");
            openTesting.HorizontalAlignment = HorizontalAlignment.Left;
            openTesting.Margin = new Thickness(0, 8, 0, 0);
            openTesting.Click += (_, _) => { window.Close(); actions.OpenAiTesting(); };
            testingBody.Children.Add(openTesting);
            AddCollapsible(advanced, "Тестирование и сравнение моделей ИИ",
                "Стенд проверки совместимости маршрутов OpenRouter и качества распознавания",
                testingBody, "тестирование ии сравнение моделей эталон openrouter", "SettingsAdvancedAiTestingSection");

            var resetBody = new StackPanel();
            resetBody.Children.Add(Body("Сбрасывает только параметры внешнего вида и сохранённые раскладки столбцов таблиц. Рабочие базы объектов, ключи ИИ и журнал расходов не затрагиваются."));
            var resetUiBtn = MakeButton("Сбросить оформление и раскладки таблиц", "DangerButton", "SettingsResetUiAllButton");
            resetUiBtn.HorizontalAlignment = HorizontalAlignment.Left;
            resetUiBtn.Margin = new Thickness(0, 8, 0, 0);
            resetUiBtn.Click += (_, _) =>
            {
                if (MessageBox.Show(window, "Сбросить тему, плотность, шрифт, ширину инспектора и все сохранённые раскладки столбцов?",
                        "Сброс настроек интерфейса", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                settings.ResetAppearanceToCompact();
                settings.ResetAllLayouts();
                syncAppearanceControls?.Invoke();
                refreshLayoutsList?.Invoke();
                actions.ApplyAppearance();
                footerStatus.Text = "Настройки интерфейса и раскладки таблиц сброшены.";
            };
            resetBody.Children.Add(resetUiBtn);
            AddCollapsible(advanced, "Сброс настроек интерфейса",
                "Возврат к стандартным настройкам Компактный и исходным столбцам таблиц",
                resetBody, "сброс настроек интерфейс таблицы внешний вид", "SettingsAdvancedResetSection");
        }

        // ===== Обратная связь =====
        var feedback = CreateSection(SettingsSection.Feedback, "Обратная связь", "\uE119", "SettingsNavFeedback",
            "Отправка обращений напрямую через сервер поддержки без токенов и OAuth.");
        {
            var body = new StackPanel();
            body.Children.Add(Body("Обращения и выбранные вложения отправляются на сервер обратной связи DocSet без настройки Google Drive и GitHub PAT. Локальная очередь сохраняется отдельно от рабочих баз."));
            var manage = MakeButton("Сервер обратной связи…", "ToolbarButton", "SettingsOpenFeedbackConnectionsButton");
            manage.HorizontalAlignment = HorizontalAlignment.Left;
            manage.Margin = new Thickness(0, 8, 0, 0);
            manage.Click += (_, _) => { window.Close(); actions.OpenFeedbackSettings?.Invoke(); };
            body.Children.Add(manage);
            var openLocal = MakeButton("Мои обращения…", "SegmentButton", "SettingsOpenMyFeedbackButton");
            openLocal.HorizontalAlignment = HorizontalAlignment.Left;
            openLocal.Margin = new Thickness(0, 4, 0, 0);
            openLocal.Click += (_, _) => { window.Close(); FeedbackListWindow.Show(owner ?? System.Windows.Application.Current.MainWindow!); };
            body.Children.Add(openLocal);
            AddCard(feedback, "Отправка и очередь", "Для обычной работы достаточно нажать кнопку обратной связи на верхней панели (Ctrl+Alt+F). Токены и OAuth пользователю не нужны.",
                body, "обратная связь поддержка сервер очередь relay", "SettingsFeedbackConnectionsCard");
        }

        // ===== Компоновка окна: поиск + вертикальная навигация + правое тело =====
        var searchBox = new TextBox
        {
            MinWidth = 260,
            Tag = "Поиск по настройкам (тема, шрифт, тариф, Ollama, PDF, копия…)",
        };
        searchBox.SetResourceReference(FrameworkElement.StyleProperty, "SearchBox");
        AutomationProperties.SetName(searchBox, "Поиск по настройкам");
        AutomationProperties.SetAutomationId(searchBox, "SettingsSearchBox");
        searchBox.ToolTip = "Поиск по названиям разделов и описанию параметров (Ctrl+F)";

        var clearSearchBtn = new Button
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = "Очистить поиск",
        };
        clearSearchBtn.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        AutomationProperties.SetAutomationId(clearSearchBtn, "SettingsSearchClearButton");
        clearSearchBtn.Click += (_, _) => { searchBox.Clear(); searchBox.Focus(); };

        var searchHost = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        searchHost.Children.Add(searchBox);
        searchHost.Children.Add(clearSearchBtn);

        var navList = new StackPanel();
        var sectionHeading = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        sectionHeading.SetResourceReference(FrameworkElement.StyleProperty, "SectionHeadingText");
        AutomationProperties.SetAutomationId(sectionHeading, "SettingsSectionHeading");
        var sectionSubtitle = Caption();
        sectionSubtitle.Margin = new Thickness(0, 0, 0, 10);

        var sectionHost = new ContentControl();
        var noMatchesView = new EmptyStateView
        {
            Title = "Настройки не найдены",
            Description = "Попробуйте изменить запрос или очистить строку поиска.",
            ActionText = "Сбросить поиск",
            ActionCommand = new Mvvm.RelayCommand(() => searchBox.Clear()),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(noMatchesView, "SettingsNoMatchesView");

        var contentStack = new StackPanel();
        contentStack.Children.Add(sectionHeading);
        contentStack.Children.Add(sectionSubtitle);
        contentStack.Children.Add(sectionHost);
        contentStack.Children.Add(noMatchesView);

        var contentScroll = new ScrollViewer
        {
            Content = contentStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 0, 4, 0),
        };

        SettingsSection activeSection = initialSection;

        void UpdateNavHighlight()
        {
            foreach (var (sec, (btn, _)) in navButtons)
            {
                bool active = sec == activeSection;
                btn.SetResourceReference(Control.BackgroundProperty, active ? "SidebarActiveBrush" : "SidebarBrush");
                btn.SetResourceReference(Control.ForegroundProperty, active ? "AccentSoftTextBrush" : "SidebarTextBrush");
                btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        void SelectSection(SettingsSection target)
        {
            activeSection = target;
            var desc = sections.First(s => s.Section == target);
            sectionHeading.Text = desc.Title;
            sectionSubtitle.Text = desc.Subtitle;
            sectionHost.Content = desc.Content;
            contentScroll.ScrollToTop();
            UpdateNavHighlight();
        }

        foreach (var desc in sections)
        {
            var dock = new DockPanel();
            var badge = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            badge.SetResourceReference(FrameworkElement.StyleProperty, "MicroCaptionText");
            badge.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);

            var labelRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var glyph = new TextBlock { Text = desc.Glyph, Width = 16, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(FrameworkElement.StyleProperty, "IconText");
            var label = new TextBlock { Text = desc.Title, Margin = new Thickness(7, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            labelRow.Children.Add(glyph);
            labelRow.Children.Add(label);
            dock.Children.Add(labelRow);

            var button = new Button
            {
                Content = dock,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 1, 0, 1),
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
            AutomationProperties.SetAutomationId(button, desc.AutomationId);
            AutomationProperties.SetName(button, desc.Title);
            var target = desc.Section;
            button.Click += (_, _) => SelectSection(target);
            navButtons[target] = (button, badge);
            navList.Children.Add(button);
        }

        void ApplySearchFilter()
        {
            string query = searchBox.Text.Trim();
            clearSearchBtn.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (query.Length == 0)
            {
                foreach (var desc in sections)
                {
                    foreach (var entry in desc.Entries)
                        entry.Element.Visibility = Visibility.Visible;
                    var (btn, badge) = navButtons[desc.Section];
                    btn.Visibility = Visibility.Visible;
                    badge.Visibility = Visibility.Collapsed;
                }
                noMatchesView.Visibility = Visibility.Collapsed;
                sectionHost.Visibility = Visibility.Visible;
                return;
            }

            string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int totalMatches = 0;
            SettingsSection? firstMatchingSection = null;
            int activeSectionMatches = 0;

            foreach (var desc in sections)
            {
                int sectionMatches = 0;
                foreach (var entry in desc.Entries)
                {
                    bool matched = tokens.All(token => entry.SearchText.Contains(token, StringComparison.CurrentCultureIgnoreCase));
                    entry.Element.Visibility = matched ? Visibility.Visible : Visibility.Collapsed;
                    if (matched)
                    {
                        sectionMatches++;
                        if (entry.Collapsible is not null)
                            entry.Collapsible.IsExpanded = true;
                    }
                }
                var (btn, badge) = navButtons[desc.Section];
                btn.Visibility = sectionMatches > 0 ? Visibility.Visible : Visibility.Collapsed;
                badge.Text = sectionMatches.ToString();
                badge.Visibility = sectionMatches > 0 ? Visibility.Visible : Visibility.Collapsed;
                totalMatches += sectionMatches;
                if (sectionMatches > 0 && firstMatchingSection is null)
                    firstMatchingSection = desc.Section;
                if (desc.Section == activeSection)
                    activeSectionMatches = sectionMatches;
            }

            if (totalMatches == 0)
            {
                sectionHost.Visibility = Visibility.Collapsed;
                noMatchesView.Visibility = Visibility.Visible;
            }
            else
            {
                noMatchesView.Visibility = Visibility.Collapsed;
                sectionHost.Visibility = Visibility.Visible;
                if (activeSectionMatches == 0 && firstMatchingSection is { } next)
                    SelectSection(next);
            }
        }

        searchBox.TextChanged += (_, _) => ApplySearchFilter();

        var navBorder = new Border
        {
            Width = 248,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(0, 0, 8, 0),
            Child = new ScrollViewer
            {
                Content = navList,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        navBorder.SetResourceReference(Border.BorderBrushProperty, "SubtleLineBrush");

        var splitGrid = new Grid();
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(navBorder, 0);
        Grid.SetColumn(contentScroll, 1);
        splitGrid.Children.Add(navBorder);
        splitGrid.Children.Add(contentScroll);

        var mainBody = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(searchHost, Dock.Top);
        mainBody.Children.Add(searchHost);
        mainBody.Children.Add(splitGrid);

        var doneButton = new Button { Content = "Готово", IsDefault = true };
        doneButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(doneButton, "SettingsDoneButton");
        doneButton.Click += (_, _) => window.Close();

        window.Content = DialogShell.BuildLayout(
            "Настройки",
            "Единый центр параметров программы, оформления, таблиц, выпуска и распознавания ИИ.",
            mainBody,
            [doneButton],
            footerStatus);

        window.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                e.Handled = true;
                searchBox.Focus();
                searchBox.SelectAll();
            }
        };
        window.Closing += (_, e) =>
        {
            if (recognitionPanel?.IsBusy == true)
            {
                e.Cancel = true;
                recognitionPanel.CancelPending();
                footerStatus.Text = "Отменяю текущую проверку…";
            }
        };
        window.Closed += (_, _) => recognitionPanel?.Dispose();

        SelectSection(initialSection);
        if (initialSection == SettingsSection.Recognition && (expandAiFinance || expandAiData))
            window.Loaded += (_, _) => recognitionPanel?.BringAdvancedSectionIntoView(expandAiFinance, expandAiData);
        return window;
    }

    private static string FormatGridKey(string key) => key switch
    {
        "acts" => "Акты АОСР (acts)",
        "schemes" => "Схемы и протоколы (schemes)",
        "ObjectFiles" => "Документы объекта (ObjectFiles)",
        _ when key.StartsWith("records:", StringComparison.Ordinal) => $"Таблица «{key["records:".Length..]}»",
        _ => key,
    };

    private static void OpenPath(string path, TextBlock status)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private static Border Card(string title, string description, UIElement body, string automationId)
    {
        var stack = new StackPanel();
        var header = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold };
        header.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(description))
        {
            var subtitle = new TextBlock
            {
                Text = description,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 8),
            };
            subtitle.SetResourceReference(FrameworkElement.StyleProperty, "MicroCaptionText");
            stack.Children.Add(subtitle);
        }

        stack.Children.Add(body);
        var border = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        AutomationProperties.SetAutomationId(border, automationId);
        return border;
    }

    private static TextBlock Caption(string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        return block;
    }

    private static TextBlock Body(string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        return block;
    }

    private static Button MakeButton(string text, string styleKey, string automationId)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private sealed record GridLayoutRow(string Key, string Display);
}
