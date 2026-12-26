using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.AI;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

/// <summary>Элемент настроек с поисковыми метаданными и опциональной сворачиваемой секцией.</summary>
internal sealed record SettingsSearchEntry(
    FrameworkElement Element,
    string SearchText,
    CollapsibleSection? Collapsible = null);

/// <summary>
/// Единая переиспользуемая поверхность настройки распознавания и ИИ:
/// локальные движки (Tesseract, Ollama), режим обработки и согласие, облачные профили и проверка подключения,
/// а также сворачиваемые дополнительные разделы финансовых ограничений/тарифов и хранения диагностических данных.
/// </summary>
internal sealed class RecognitionSettingsPanel
{
    private readonly Window _owner;
    private readonly CloudProfileStore _store;
    private readonly ObjectSession? _session;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<SettingsSearchEntry> _searchEntries = [];
    private CloudSettings _settings;
    private Guid _policyRevision;
    private Guid? _activeProfileId;
    private bool _testing;
    private bool _suppressPolicyReset;

    private readonly StatusBadge _modeBadge;
    private readonly TextBlock _availabilitySummary;
    private readonly TextBlock _spendSummary;
    private readonly TextBlock _ollamaStatus;
    private readonly ListBox _ollamaModels;
    private sealed record ModeChoice(AiAccessMode Value, string Label);
    private static readonly ModeChoice[] ModeChoices =
    [
        new(AiAccessMode.LocalOnly, "Только локально"),
        new(AiAccessMode.UseApi, "Использовать API"),
    ];
    private readonly ComboBox _modePicker;
    private readonly ComboBox _autoProfilePicker;
    private readonly TextBlock _termsText;
    private readonly TextBlock _policyStatus;
    private readonly ListBox _profilesList;
    private readonly TextBlock _profilesStatus;
    private readonly Panel _profilesActions;

    // Финансы (в сворачиваемом разделе)
    private readonly CollapsibleSection? _financeSection;
    private readonly TextBlock? _financeProfileLabel;
    private readonly TextBox? _financeModel;
    private readonly TextBox? _financeCurrency;
    private readonly TextBox? _financeUserLimit;
    private readonly TextBox? _financeProfileLimit;
    private readonly TextBox? _financeOpLimit;
    private readonly TextBox? _financeBatchLimit;
    private readonly TextBox? _financeReserve;
    private readonly CheckBox? _financeAllowManual;
    private readonly TextBlock? _financeTariffLabel;
    private readonly TextBlock? _financeTariffInfo;
    private readonly TextBlock? _financeStatus;
    private readonly TextBox? _financePeriod;
    private readonly TextBox? _financeFilter;
    private readonly CheckBox? _financeOnlyCurrent;
    private readonly ListBox? _financeStats;
    private readonly ComboBox? _financeOutstanding;
    private readonly TextBox? _financeActual;
    private readonly ComboBox? _financeBasis;
    private readonly TextBox? _financeChargedAt;
    private readonly Button? _financeOpenRouterTariffsButton;
    private CloudTariff? _tariff;
    private string? _tariffModel;

    // Хранение и диагностика (в сворачиваемом разделе)
    private readonly CollapsibleSection? _dataSection;
    private readonly TextBox? _retentionDaysBox;
    private readonly CheckBox? _captureNextCheck;
    private readonly TextBlock? _dataInfo;
    private string _cleanupReport = "";

    public StackPanel Root { get; } = new();

    public IReadOnlyList<SettingsSearchEntry> SearchEntries => _searchEntries;

    public bool IsBusy => _testing;

    public event Action? SettingsChanged;

    public RecognitionSettingsPanel(
        Window owner,
        CloudProfileStore store,
        ObjectSession? session = null,
        bool includeAdvancedSections = true,
        bool expandFinanceInitially = false,
        bool expandDataInitially = false,
        Action? onOpenRecognitionWorkspace = null,
        Action? onOpenFullSettingsFinance = null)
    {
        _owner = owner;
        _store = store;
        _session = session;
        _settings = SafeReadSettings(store);

        // 1. Карточка: Доступность обработки и понятные сведения о расходах
        var summaryStack = new StackPanel();
        var topBadgeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _modeBadge = new StatusBadge { VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_modeBadge, "SettingsAiModeBadge");
        DockPanel.SetDock(_modeBadge, Dock.Left);
        topBadgeRow.Children.Add(_modeBadge);

        if (onOpenRecognitionWorkspace is not null)
        {
            var openWorkspace = MakeButton("Открыть пространство распознавания…", "SegmentButton", "SettingsAiOpenWorkspaceButton");
            openWorkspace.Click += (_, _) => onOpenRecognitionWorkspace();
            DockPanel.SetDock(openWorkspace, Dock.Right);
            topBadgeRow.Children.Add(openWorkspace);
        }
        else if (!includeAdvancedSections && onOpenFullSettingsFinance is not null)
        {
            var openFinance = MakeButton("Финансы и хранение в Настройках…", "ToolbarButton", "RecognitionSetupOpenFinanceButton");
            openFinance.Click += (_, _) => onOpenFullSettingsFinance();
            DockPanel.SetDock(openFinance, Dock.Right);
            topBadgeRow.Children.Add(openFinance);
        }

        _availabilitySummary = CaptionText();
        _availabilitySummary.Margin = new Thickness(8, 0, 8, 0);
        topBadgeRow.Children.Add(_availabilitySummary);
        summaryStack.Children.Add(topBadgeRow);

        _spendSummary = BodyText();
        AutomationProperties.SetAutomationId(_spendSummary, "SettingsAiSpendSummary");
        summaryStack.Children.Add(_spendSummary);

        var overviewCard = BuildCard(
            "Доступность обработки и расходы ИИ",
            "Локальный OCR (Tesseract rus+eng и PDFium) работает без сети. В режиме «Использовать API» стоимость и ограничения расходов задаёт провайдер ключа.",
            summaryStack,
            "SettingsAiOverviewCard");
        AddSearchable(overviewCard, "распознавание ии доступность расходы история расходов tesseract pdfium локальный использовать api");

        // 2. Карточка: Локальное распознавание (Tesseract и Ollama)
        var localStack = new StackPanel();
        bool tessReady = File.Exists(Path.Combine(AppContext.BaseDirectory, "RecognitionAssets", "tessdata", "rus.traineddata"));
        var tessRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        tessRow.Children.Add(new StatusBadge
        {
            Text = tessReady ? "Tesseract готов (rus+eng)" : "Словари Tesseract не найдены",
            Tone = tessReady ? StatusTone.Success : StatusTone.Warning,
            Margin = new Thickness(0, 0, 8, 0),
        });
        tessRow.Children.Add(new StatusBadge
        {
            Text = "PDFium встроен",
            Tone = StatusTone.Success,
        });
        localStack.Children.Add(tessRow);

        var ollamaBar = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        var checkOllamaButton = MakeButton("Проверить Ollama (127.0.0.1:11434)", "SegmentButton", "SettingsCheckOllamaButton");
        ollamaBar.Children.Add(checkOllamaButton);
        localStack.Children.Add(ollamaBar);

        _ollamaStatus = CaptionText("Локальная служба Ollama не проверялась в этом окне. Работает только по локальному адресу 127.0.0.1:11434 без передачи данных в сеть.");
        AutomationProperties.SetLiveSetting(_ollamaStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_ollamaStatus, "SettingsOllamaStatus");
        localStack.Children.Add(_ollamaStatus);

        _ollamaModels = new ListBox
        {
            MaxHeight = 96,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_ollamaModels, "Локальные модели Ollama");
        AutomationProperties.SetAutomationId(_ollamaModels, "SettingsOllamaModelsList");
        localStack.Children.Add(_ollamaModels);

        checkOllamaButton.Click += async (_, _) =>
        {
            checkOllamaButton.IsEnabled = false;
            _ollamaStatus.Text = "Проверяю локальный сервис Ollama (127.0.0.1:11434)…";
            try
            {
                var models = await Task.Run(() => new OllamaRecognitionProvider().ListModelsAsync(_lifetime.Token), _lifetime.Token);
                _ollamaModels.ItemsSource = models;
                _ollamaModels.Visibility = models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                _ollamaStatus.Text = models.Count > 0
                    ? $"Ollama доступна локально. Найдено локальных моделей: {models.Count}."
                    : "Ollama доступна локально, но локальные модели не установлены (облачные прокси-модели исключаются).";
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                _ollamaModels.ItemsSource = null;
                _ollamaModels.Visibility = Visibility.Collapsed;
                _ollamaStatus.Text = "Локальная служба Ollama недоступна: " + error.Message;
            }
            finally { checkOllamaButton.IsEnabled = true; }
        };

        var localCard = BuildCard(
            "Локальное распознавание (Tesseract и Ollama)",
            "Извлечение текстового слоя PDF, растровый OCR Tesseract и опциональный разбор через локальную Ollama без выхода в интернет.",
            localStack,
            "SettingsAiLocalCard");
        AddSearchable(localCard, "локальное распознавание ocr tesseract ollama pdfium модели проверка подключения");

        // 3. Карточка: Единый режим доступа к API и активный профиль
        var policyStack = new StackPanel();
        policyStack.Children.Add(FieldLabel("Режим доступа к ИИ"));
        _modePicker = new ComboBox
        {
            ItemsSource = ModeChoices,
            DisplayMemberPath = nameof(ModeChoice.Label),
            Margin = new Thickness(0, 0, 0, 6),
        };
        AutomationProperties.SetName(_modePicker, "Режим доступа к ИИ");
        AutomationProperties.SetAutomationId(_modePicker, "SettingsAiModeCombo");
        policyStack.Children.Add(_modePicker);

        policyStack.Children.Add(FieldLabel("Активный профиль ИИ"));
        _autoProfilePicker = new ComboBox
        {
            DisplayMemberPath = nameof(CloudProfile.Name),
            Margin = new Thickness(0, 0, 0, 6),
        };
        AutomationProperties.SetName(_autoProfilePicker, "Активный профиль ИИ");
        AutomationProperties.SetAutomationId(_autoProfilePicker, "SettingsAiAutoProfileCombo");
        policyStack.Children.Add(_autoProfilePicker);

        _termsText = CaptionText();
        _termsText.Margin = new Thickness(0, 2, 0, 8);
        policyStack.Children.Add(_termsText);

        var policyButtons = new WrapPanel();
        var savePolicyButton = MakeButton("Сохранить режим и активный профиль", "PrimaryButton", "SettingsAiSavePolicyButton");
        savePolicyButton.Click += (_, _) => SavePolicy();
        policyButtons.Children.Add(savePolicyButton);
        policyStack.Children.Add(policyButtons);

        _policyStatus = CaptionText();
        _policyStatus.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetLiveSetting(_policyStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_policyStatus, "SettingsAiPolicyStatus");
        policyStack.Children.Add(_policyStatus);

        _modePicker.SelectionChanged += (_, _) =>
        {
            if (_suppressPolicyReset) return;
            RefreshPolicyTerms();
        };
        _autoProfilePicker.SelectionChanged += (_, _) =>
        {
            if (_suppressPolicyReset) return;
            RefreshPolicyTerms();
        };

        var policyCard = BuildCard(
            "Режим доступа к ИИ и активный профиль",
            "Одна активация профиля разрешает ИИ во всех разделах. Смена режима или ключа отзывает прежние задания.",
            policyStack,
            "SettingsAiPolicyCard");
        AddSearchable(policyCard, "режим обработки доступа согласие использовать api активный профиль active localonly автоматическое распознавание облако отзыв");

        // 4. Карточка: Облачные провайдеры, модели, профили и API-ключи
        var profilesStack = new StackPanel();
        _profilesList = new ListBox
        {
            DisplayMemberPath = nameof(ProfileRow.Label),
            MinHeight = 76,
            MaxHeight = 170,
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetName(_profilesList, "Профили ИИ");
        AutomationProperties.SetAutomationId(_profilesList, "SettingsAiProfilesList");
        _profilesList.SelectionChanged += (_, _) => LoadFinanceForSelectedProfile();
        profilesStack.Children.Add(_profilesList);

        var actionsWrap = new WrapPanel();
        _profilesActions = actionsWrap;
        AddAction(actionsWrap, "Добавить…", "SegmentButton", "SettingsAiProfileAddButton", () => EditProfile(null));
        AddAction(actionsWrap, "Изменить…", "SegmentButton", "SettingsAiProfileEditButton", () =>
        {
            if (SelectedProfile() is { } profile) EditProfile(profile);
        });
        AddAction(actionsWrap, "Основной", "ToolbarButton", "SettingsAiProfilePrimaryButton", () =>
        {
            if (SelectedProfile() is not { Enabled: true } profile) return;
            var updated = _settings with
            {
                Primary = profile.Id,
                Reserve = _settings.Reserve == profile.Id ? null : _settings.Reserve,
            };
            var snapshot = _store.Snapshot;
            if (snapshot.Allows(AiPurpose.MaterialRecognition) && snapshot.ProfileId != profile.Id)
                SaveSettings(updated, selected: profile.Id, activateProfileId: profile.Id,
                    successMessage: "Профиль сохранён и активирован для всех функций ИИ.");
            else
                SaveSettings(updated, selected: profile.Id);
        });
        AddAction(actionsWrap, "Резервный", "ToolbarButton", "SettingsAiProfileReserveButton", () =>
        {
            if (SelectedProfile() is { Enabled: true } profile && _settings.Primary != profile.Id)
                SaveSettings(_settings with { Reserve = profile.Id }, selected: profile.Id);
        });
        AddAction(actionsWrap, "Без резерва", "ToolbarButton", "SettingsAiProfileClearReserveButton", () =>
            SaveSettings(_settings with { Reserve = null }, selected: SelectedProfile()?.Id));
        AddAction(actionsWrap, "Удалить…", "DangerButton", "SettingsAiProfileDeleteButton", () =>
        {
            if (SelectedProfile() is not { } profile ||
                MessageBox.Show(_owner, "Удалить профиль и сохранённый ключ?", "Профили ИИ", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            SaveSettings(_settings with
            {
                Profiles = (_settings.Profiles ?? []).Where(item => item.Id != profile.Id).ToArray(),
                Primary = _settings.Primary == profile.Id ? null : _settings.Primary,
                Reserve = _settings.Reserve == profile.Id ? null : _settings.Reserve,
            });
        });

        var checkConnButton = MakeButton("Проверить подключение", "SegmentButton", "SettingsAiCheckConnectionButton");
        checkConnButton.Click += async (_, _) => await CheckConnectionAsync();
        actionsWrap.Children.Add(checkConnButton);

        var sampleTestButton = MakeButton("Проверить на образце…", "SegmentButton", "SettingsAiTestSampleButton");
        sampleTestButton.Click += async (_, _) => await TestSampleAsync();
        actionsWrap.Children.Add(sampleTestButton);

        profilesStack.Children.Add(actionsWrap);

        _profilesStatus = CaptionText();
        _profilesStatus.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetLiveSetting(_profilesStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_profilesStatus, "SettingsAiProfilesStatus");
        profilesStack.Children.Add(_profilesStatus);

        var profilesCard = BuildCard(
            "Облачные провайдеры, модели и API-ключи",
            "Профили OpenRouter, OpenAI, Gemini, Qwen и OpenAI-совместимых API. Ключи шифруются Windows DPAPI.",
            profilesStack,
            "SettingsAiProfilesCard");
        AddSearchable(profilesCard, "облачные провайдеры профили openrouter openai gemini qwen api ключ модель проверка подключения");

        // 5. Дополнительные сворачиваемые разделы (финансы/тарифы и хранение/очистка данных)
        if (includeAdvancedSections)
        {
            var financeBody = new StackPanel();
            _financeProfileLabel = CaptionText("Выберите профиль ИИ в списке выше для настройки лимитов и тарифов.");
            _financeProfileLabel.Margin = new Thickness(0, 0, 0, 6);
            financeBody.Children.Add(_financeProfileLabel);

            var limitsGrid = new Grid();
            limitsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            limitsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            limitsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftLimits = new StackPanel();
            var rightLimits = new StackPanel();
            Grid.SetColumn(leftLimits, 0);
            Grid.SetColumn(rightLimits, 2);
            limitsGrid.Children.Add(leftLimits);
            limitsGrid.Children.Add(rightLimits);

            _financeModel = AddNamedField(leftLimits, "Модель", "SettingsAiFinanceModelBox");
            _financeCurrency = AddNamedField(rightLimits, "Валюта (ISO)", "SettingsAiFinanceCurrencyBox", "USD");
            _financeUserLimit = AddNamedField(leftLimits, "Месячный лимит пользователя", "SettingsAiFinanceUserLimitBox");
            _financeProfileLimit = AddNamedField(rightLimits, "Месячный лимит профиля", "SettingsAiFinanceProfileLimitBox");
            _financeOpLimit = AddNamedField(leftLimits, "Лимит одной логической операции", "SettingsAiFinanceOpLimitBox");
            _financeBatchLimit = AddNamedField(rightLimits, "Лимит партии", "SettingsAiFinanceBatchLimitBox");
            _financeReserve = AddNamedField(leftLimits, "Расчётный резерв одного запроса", "SettingsAiFinanceReserveBox");
            financeBody.Children.Add(limitsGrid);

            _financeAllowManual = new CheckBox
            {
                Content = "Использовать указанный резерв при неизвестной цене",
                Margin = new Thickness(0, 6, 0, 6),
            };
            AutomationProperties.SetAutomationId(_financeAllowManual, "SettingsAiFinanceManualReserveCheck");
            financeBody.Children.Add(_financeAllowManual);

            _financeTariffLabel = CaptionText(
                "Пустое поле оставляет лимит без ограничения. Старые лимиты, включая нулевые, не блокируют режим «Использовать API»; они учитываются в истории и строгом CLI. Месячный период считается по UTC.");
            _financeTariffLabel.Margin = new Thickness(0, 0, 0, 6);
            financeBody.Children.Add(_financeTariffLabel);

            var financeButtons = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            AddAction(financeButtons, "Загрузить настройки модели", "ToolbarButton", "SettingsAiFinanceLoadButton", () => RunFinance(LoadFinanceForSelectedProfile));
            AddAction(financeButtons, "Сохранить лимиты", "PrimaryButton", "SettingsAiFinanceSaveButton", () => RunFinance(SaveFinanceLimits));
            AddAction(financeButtons, "Тариф по договору…", "SegmentButton", "SettingsAiFinanceTariffButton", () => RunFinance(EditContractTariff));
            AddAction(financeButtons, "Убрать тариф", "ToolbarButton", "SettingsAiFinanceClearTariffButton", () => RunFinance(() =>
            {
                _tariff = null;
                ShowTariffLabel();
            }));
            _financeOpenRouterTariffsButton = MakeButton("Обновить тарифы OpenRouter", "SegmentButton", "SettingsAiFinanceOpenRouterTariffsButton");
            _financeOpenRouterTariffsButton.Click += async (_, _) => await RefreshOpenRouterTariffsAsync();
            financeButtons.Children.Add(_financeOpenRouterTariffsButton);
            financeBody.Children.Add(financeButtons);

            _financeTariffInfo = CaptionText();
            _financeTariffInfo.Margin = new Thickness(0, 0, 0, 4);
            financeBody.Children.Add(_financeTariffInfo);

            _financeStatus = BodyText();
            _financeStatus.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(_financeStatus, "SettingsAiFinanceStatusText");
            AutomationProperties.SetLiveSetting(_financeStatus, AutomationLiveSetting.Polite);
            financeBody.Children.Add(_financeStatus);

            var statsFilterRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            statsFilterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            statsFilterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            statsFilterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var periodPanel = new StackPanel();
            var filterPanel = new StackPanel();
            Grid.SetColumn(periodPanel, 0);
            Grid.SetColumn(filterPanel, 2);
            _financePeriod = AddNamedField(periodPanel, "Месяц статистики (ГГГГ-ММ)", "SettingsAiFinancePeriodBox",
                DateTimeOffset.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            _financeFilter = AddNamedField(filterPanel, "Модель в статистике", "SettingsAiFinanceFilterBox");
            statsFilterRow.Children.Add(periodPanel);
            statsFilterRow.Children.Add(filterPanel);
            financeBody.Children.Add(statsFilterRow);

            _financeOnlyCurrent = new CheckBox { Content = "Только текущий профиль", Margin = new Thickness(0, 2, 0, 4) };
            financeBody.Children.Add(_financeOnlyCurrent);

            _financeStats = new ListBox { MinHeight = 72, MaxHeight = 160, Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(_financeStats, "Статистика облачных расходов");
            AutomationProperties.SetAutomationId(_financeStats, "SettingsAiFinanceStatsList");
            financeBody.Children.Add(_financeStats);

            financeBody.Children.Add(FieldLabel("Сверка неизвестных списаний по счёту провайдера"));
            _financeOutstanding = new ComboBox { DisplayMemberPath = nameof(ChargeRow.Label), Margin = new Thickness(0, 0, 0, 4) };
            AutomationProperties.SetName(_financeOutstanding, "Запрос для сверки");
            AutomationProperties.SetAutomationId(_financeOutstanding, "SettingsAiFinanceOutstandingCombo");
            financeBody.Children.Add(_financeOutstanding);

            var reconcileGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            reconcileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            reconcileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            reconcileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var recLeft = new StackPanel();
            var recRight = new StackPanel();
            Grid.SetColumn(recLeft, 0);
            Grid.SetColumn(recRight, 2);
            _financeActual = AddNamedField(recLeft, "Сумма по счёту провайдера для выбранного запроса", "SettingsAiFinanceActualBox");
            _financeChargedAt = AddNamedField(recRight, "Дата списания, UTC (ГГГГ-ММ-ДД, если известна)", "SettingsAiFinanceChargedAtBox");
            reconcileGrid.Children.Add(recLeft);
            reconcileGrid.Children.Add(recRight);
            financeBody.Children.Add(reconcileGrid);

            financeBody.Children.Add(FieldLabel("Основание сверки"));
            _financeBasis = new ComboBox
            {
                ItemsSource = new[] { "Счёт провайдера", "История списаний провайдера", "Подтверждённое отсутствие списания" },
                SelectedIndex = 0,
                Margin = new Thickness(0, 0, 0, 6),
            };
            AutomationProperties.SetName(_financeBasis, "Основание сверки");
            AutomationProperties.SetAutomationId(_financeBasis, "SettingsAiFinanceBasisCombo");
            financeBody.Children.Add(_financeBasis);

            var reportButtons = new WrapPanel();
            AddAction(reportButtons, "Обновить статистику", "ToolbarButton", "SettingsAiFinanceRefreshStatsButton", () => RunFinance(() => RefreshFinanceStats(null)));
            AddAction(reportButtons, "Сверить по счёту", "SegmentButton", "SettingsAiFinanceReconcileButton", () => RunFinance(ReconcileCharge));
            financeBody.Children.Add(reportButtons);

            _financeSection = new CollapsibleSection
            {
                Title = "История расходов и сверка",
                SummaryText = "Лимиты и тарифы ниже применяются только к строгому запуску из командной строки.",
                IsExpanded = expandFinanceInitially,
                Margin = new Thickness(0, 4, 0, 6),
                BodyContent = financeBody,
            };
            AutomationProperties.SetAutomationId(_financeSection, "SettingsAiFinanceSection");
            AddSearchable(_financeSection,
                "финансовые ограничения бюджет лимит пользователя лимит профиля лимит операции лимит партии тариф договор резерв сверка счёт расходы история расходов usd",
                _financeSection);

            // Сворачиваемый раздел хранения и очистки диагностических данных ИИ
            var dataBody = new StackPanel();
            _retentionDaysBox = AddNamedField(dataBody, "Срок хранения подробностей OCR и ИИ-тестов в днях (1–365)", "SettingsAiRetentionDaysBox",
                _store.RetentionDays.ToString(CultureInfo.InvariantCulture));
            _retentionDaysBox.MaxLength = 5;
            _retentionDaysBox.Width = 120;
            _retentionDaysBox.HorizontalAlignment = HorizontalAlignment.Left;

            _captureNextCheck = new CheckBox
            {
                Content = "Сохранить полный текст следующего ответа модели локально (шифрование Windows DPAPI, до 7 дней)",
                IsChecked = _store.CaptureNextResponse,
                Margin = new Thickness(0, 8, 0, 4),
            };
            _captureNextCheck.Checked += (_, _) => SaveCaptureFlag(true);
            _captureNextCheck.Unchecked += (_, _) => SaveCaptureFlag(false);
            AutomationProperties.SetAutomationId(_captureNextCheck, "SettingsAiCaptureNextCheck");
            dataBody.Children.Add(_captureNextCheck);

            var captureNote = CaptionText(
                "Текст ответа может содержать данные документа. Файл шифруется для текущей учётной записи Windows, открывается из истории распознавания в течение 7 дней и выключается после одного сохранения.");
            captureNote.Margin = new Thickness(0, 0, 0, 8);
            dataBody.Children.Add(captureNote);

            _dataInfo = BodyText();
            _dataInfo.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(_dataInfo, "SettingsAiDataInfoText");
            dataBody.Children.Add(_dataInfo);

            var dataButtons = new WrapPanel();
            AddAction(dataButtons, "Сохранить срок и удалить просроченные", "SegmentButton", "SettingsAiSaveRetentionButton", SaveRetentionAndExpire);
            AddAction(dataButtons, "Очистить сохранённые ответы", "ToolbarButton", "SettingsAiClearDiagnosticsButton", ClearDiagnosticResponses);
            AddAction(dataButtons, "Очистить подробные данные…", "DangerButton", "SettingsAiClearDetailedDataButton", ClearAllDetailedData);
            dataBody.Children.Add(dataButtons);

            _dataSection = new CollapsibleSection
            {
                Title = "Хранение и очистка диагностических данных ИИ",
                SummaryText = $"Срок хранения: {_store.RetentionDays} дн. · Диагностические ответы до 7 дней",
                IsExpanded = expandDataInitially,
                Margin = new Thickness(0, 2, 0, 6),
                BodyContent = dataBody,
            };
            AutomationProperties.SetAutomationId(_dataSection, "SettingsAiDataSection");
            AddSearchable(_dataSection,
                "хранение очистка диагностические данные ответы срок хранения дней конфиденциальность dpapi ocr",
                _dataSection);
        }

        RefreshAll();
    }

    public void CancelPending() => _lifetime.Cancel();

    public void BringAdvancedSectionIntoView(bool finance, bool data)
    {
        if (finance && _financeSection is not null) _financeSection.BringIntoView();
        else if (data && _dataSection is not null) _dataSection.BringIntoView();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    public void RefreshAll(Guid? selectedProfileId = null)
    {
        var state = _store.ReadState();
        _settings = state.Settings;
        _policyRevision = state.Snapshot.PolicyRevision;
        _activeProfileId = state.ActiveProfileId;
        RefreshPolicyControls(state);
        if (_captureNextCheck is not null && state.CaptureNextResponse != _captureNextCheck.IsChecked)
        {
            _suppressPolicyReset = true;
            try { _captureNextCheck.IsChecked = state.CaptureNextResponse; }
            finally { _suppressPolicyReset = false; }
        }
        RefreshProfilesList(selectedProfileId);
        RefreshOverview();
        LoadFinanceForSelectedProfile();
        RefreshDataInfo();
    }

    private void RefreshOverview()
    {
        var state = _store.ReadState();
        var snapshot = state.Snapshot;
        bool api = snapshot.Allows(AiPurpose.MaterialRecognition);
        _modeBadge.Text = api ? "Использовать API"
            : snapshot.UnavailableReason == AiAccessUnavailableReason.MigrationConfirmationRequired ? "Требуется подтверждение"
            : "Только локально";
        _modeBadge.Tone = api ? StatusTone.Info
            : snapshot.UnavailableReason == AiAccessUnavailableReason.MigrationConfirmationRequired ? StatusTone.Warning
            : StatusTone.Success;
        _availabilitySummary.Text = state.MigrationNotice ?? (api
            ? $"Активный профиль: {snapshot.ProfileName ?? "—"} ({snapshot.Route?.Model ?? "—"})."
            : snapshot.UnavailableDetail ?? "Сетевые запросы ИИ выключены.");

        try
        {
            var data = _store.Budget.Read();
            var now = DateTimeOffset.UtcNow;
            var current = CloudBudgetLedger.Summarize(data.Charges, now, includeCarried: true).ToArray();
            if (current.Length == 0)
            {
                _spendSummary.Text = api
                    ? "История расходов: списаний пока нет. Стоимость и ограничения расходов задаёт провайдер ключа; фактические суммы могут быть не сообщены."
                    : "История расходов: списаний пока нет. Сетевые запросы ИИ выключены локальным режимом.";
            }
            else
            {
                string unit = _financeCurrency?.Text.Trim().ToUpperInvariant() is { Length: > 0 } u ? u : "USD";
                var rows = current.Where(r => r.Currency == unit).ToArray();
                decimal confirmed = rows.Sum(r => r.Confirmed);
                decimal active = rows.Sum(r => r.ActiveReserve);
                decimal unknown = rows.Sum(r => r.UnknownReserve);
                decimal carried = rows.Sum(r => r.CarriedReserve);
                decimal? limit = data.Settings.UserLimits.SingleOrDefault(l => l.Currency == unit)?.Monthly;
                string avail = limit is { } cap
                    ? $"прежний лимит {cap:G} {unit}"
                    : "местный лимит не задан";
                int unpriced = data.Charges.Count(charge => charge.Currency == unit && charge.Actual is null &&
                    charge.ResponseReceived && charge.Created.Year == now.Year && charge.Created.Month == now.Month);
                _spendSummary.Text = $"История расходов за месяц (UTC). Подтверждено {confirmed:G} {unit}, активные резервы {active:G} {unit}, " +
                    $"неизвестно {unknown:G} {unit}, перенос {carried:G} {unit} · {avail}. " +
                    $"Стоимость не сообщена для ответов — {unpriced}.";
                if (_financeSection is not null)
                    _financeSection.SummaryText = $"Списано {confirmed:G} {unit} · {avail}";
            }
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _spendSummary.Text = "Журнал расходов временно недоступен: " + error.Message;
        }
    }

    private void RefreshPolicyControls(AiPolicyState? state = null)
    {
        _suppressPolicyReset = true;
        try
        {
            state ??= _store.ReadState();
            _settings = state.Settings;
            _policyRevision = state.Snapshot.PolicyRevision;
            _activeProfileId = state.ActiveProfileId;
            var snapshot = state.Snapshot;
            var current = _store.ReadAutomaticProfile();
            var candidates = (_settings.Profiles ?? []).Where(profile => profile.Enabled && _store.HasKey(profile.Id)).ToArray();
            _modePicker.SelectedItem = ModeChoices.Single(choice => choice.Value == snapshot.Mode);
            _autoProfilePicker.ItemsSource = candidates;
            Guid? selectedId = snapshot.ProfileId ?? state.ActiveProfileId ?? _settings.Primary;
            _autoProfilePicker.SelectedItem = current ??
                candidates.FirstOrDefault(profile => profile.Id == selectedId) ?? _store.AutomaticProfileCandidate();
            if (_captureNextCheck is not null)
            {
                _suppressPolicyReset = true;
                _captureNextCheck.IsChecked = state.CaptureNextResponse;
            }
            RefreshPolicyTerms(state);
        }
        finally
        {
            _suppressPolicyReset = false;
        }
    }

    private void RefreshPolicyTerms(AiPolicyState? state = null)
    {
        var mode = (_modePicker.SelectedItem as ModeChoice)?.Value ?? AiAccessMode.LocalOnly;
        var candidate = _autoProfilePicker.SelectedItem as CloudProfile;
        _autoProfilePicker.IsEnabled = mode == AiAccessMode.UseApi;
        UpdateCaptureEnabled();
        state ??= _store.ReadState();
        if (mode == AiAccessMode.LocalOnly)
        {
            _termsText.Text = state.MigrationConfirmationRequired
                ? (state.MigrationNotice ?? AiAccessSnapshot.DefaultUnavailableDetail(AiAccessUnavailableReason.MigrationConfirmationRequired)) +
                  " Сетевые запросы ИИ выключены до явного сохранения активного профиля."
                : "Сетевые запросы ИИ выключены. Локальный OCR и сохранённые результаты доступны; ключ остаётся зашифрованным.";
            return;
        }
        _termsText.Text = candidate is null
            ? "Добавьте профиль с API-ключом и сохраните его как активный."
            : $"Профиль {candidate.Name}. Провайдер {candidate.Provider}, модель {candidate.Model}, API {candidate.Endpoint}. " +
              $"DocSet может передать изображения и доступный локальный текст до {candidate.MaxPages} отмеченных листов. " +
              "Стоимость и ограничения расходов задаёт провайдер ключа. Сохранение активирует профиль для всех функций ИИ и отзывает прежние задания. " +
              "Для отзыва выберите «Только локально».";
    }

    private void UpdateCaptureEnabled()
    {
        if (_captureNextCheck is null) return;
        var snapshot = _store.Snapshot;
        bool enabled = (_modePicker.SelectedItem as ModeChoice)?.Value == AiAccessMode.UseApi &&
            _autoProfilePicker.SelectedItem is CloudProfile profile && snapshot.Allows(AiPurpose.MaterialRecognition) &&
            snapshot.PolicyRevision == _policyRevision && snapshot.ProfileId == profile.Id;
        _captureNextCheck.IsEnabled = enabled;
        if (!enabled && _suppressPolicyReset) _captureNextCheck.IsChecked = false;
    }

    private void SaveCaptureFlag(bool capture)
    {
        if (_suppressPolicyReset) return;
        try
        {
            if (capture && _policyRevision != _store.Snapshot.PolicyRevision)
                throw new CloudRequestException(CloudFailure.ConsentRevoked);
            _store.Ai.SetCaptureNextResponse(capture);
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _policyStatus.Text = error.Message;
            RefreshPolicyControls();
        }
    }

    private void SavePolicy()
    {
        try
        {
            var mode = (_modePicker.SelectedItem as ModeChoice)?.Value ?? AiAccessMode.LocalOnly;
            if (mode == AiAccessMode.LocalOnly)
            {
                _store.SavePolicy(AiAccessMode.LocalOnly, _activeProfileId ?? _settings.Primary,
                    _settings, null, _policyRevision);
                _policyStatus.Text = "Режим «Только локально» сохранён. Старые разрешения отозваны.";
            }
            else
            {
                if (_autoProfilePicker.SelectedItem is not CloudProfile candidate)
                {
                    _policyStatus.Text = "Выберите профиль с API-ключом.";
                    return;
                }
                if (!_store.HasKey(candidate.Id))
                {
                    _policyStatus.Text = "Для выбранного профиля не сохранён API-ключ.";
                    return;
                }
                _store.SavePolicy(AiAccessMode.UseApi, candidate.Id,
                    _settings with { Primary = candidate.Id }, null, _policyRevision);
                _policyStatus.Text = "Профиль активирован для всех функций ИИ.";
            }
            RefreshAll(SelectedProfile()?.Id);
            SettingsChanged?.Invoke();
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _policyStatus.Text = error.Message;
        }
    }

    private void RefreshProfilesList(Guid? selectedId = null)
    {
        var previous = selectedId ?? SelectedProfile()?.Id;
        var rows = (_settings.Profiles ?? [])
            .Select(profile => new ProfileRow(profile, CloudProfilesDialog.ProfileLabel(profile, _settings, _store)))
            .ToArray();
        _profilesList.ItemsSource = rows;
        _profilesList.SelectedItem = rows.FirstOrDefault(row => row.Profile.Id == previous) ?? rows.FirstOrDefault();
    }

    private CloudProfile? SelectedProfile() => (_profilesList.SelectedItem as ProfileRow)?.Profile;

    private bool SaveSettings(CloudSettings updated, IReadOnlyDictionary<Guid, string?>? keys = null, Guid? selected = null,
        Guid? activateProfileId = null, string successMessage = "Профили и ключи сохранены.")
    {
        try
        {
            _store.SavePolicy(updated, keys, _policyRevision, activateProfileId);
            var state = _store.ReadState();
            _settings = state.Settings;
            _policyRevision = state.Snapshot.PolicyRevision;
            _activeProfileId = state.ActiveProfileId;
            RefreshPolicyControls(state);
            RefreshProfilesList(selected);
            RefreshOverview();
            LoadFinanceForSelectedProfile();
            _profilesStatus.Text = successMessage;
            SettingsChanged?.Invoke();
            return true;
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _profilesStatus.Text = error is CloudRequestException or InvalidOperationException
                ? error.Message : "Не удалось сохранить настройки или ключ.";
            return false;
        }
    }

    private bool ReplaceProfile(CloudProfile profile, IReadOnlyDictionary<Guid, string?>? keys = null, bool activate = false)
    {
        var updated = (_settings.Profiles ?? []).ToList();
        int index = updated.FindIndex(item => item.Id == profile.Id);
        if (index >= 0) updated[index] = profile;
        else updated.Add(profile);
        bool activating = activate && profile.Enabled;
        return SaveSettings(_settings with
        {
            Profiles = updated.ToArray(),
            Primary = profile.Enabled ? _settings.Primary ?? profile.Id : _settings.Primary == profile.Id ? null : _settings.Primary,
            Reserve = !profile.Enabled && _settings.Reserve == profile.Id ? null : _settings.Reserve,
        }, keys, profile.Id, activating ? profile.Id : null,
            activating ? "Профиль сохранён и активирован для всех функций ИИ." : "Профили и ключи сохранены.");
    }

    private void EditProfile(CloudProfile? profile)
    {
        if (CloudProfilesDialog.EditProfile(_owner, _store, profile) is not { } edit) return;
        var keys = new Dictionary<Guid, string?>();
        if (edit.RemoveKey || edit.Key is not null) keys.Add(edit.Profile.Id, edit.Key);
        ReplaceProfile(edit.Profile, keys, edit.Activate);
    }

    private async Task CheckConnectionAsync()
    {
        if (SelectedProfile() is not { } profile || _testing)
        {
            _profilesStatus.Text = "Выберите профиль для проверки подключения.";
            return;
        }
        _testing = true;
        _profilesActions.IsEnabled = false;
        _profilesStatus.Text = $"Проверяю подключение к {profile.Endpoint}…";
        try
        {
            var endpoint = CloudEndpoints.Validate(profile);
            if (profile.Provider == CloudProviderKind.OpenRouter)
            {
                using var http = _store.CreateTransport();
                _profilesStatus.Text = await http.CheckOpenRouterConnectionAsync(_lifetime.Token);
            }
            else
            {
                bool hasKey = _store.HasKey(profile.Id);
                _profilesStatus.Text = hasKey
                    ? $"Адрес {endpoint.Host} прошёл проверку безопасности (HTTPS), ключ сохранён в Windows DPAPI. Для проверки ответа модели используйте «Проверить на образце…»."
                    : $"Адрес {endpoint.Host} корректен, но для профиля не задан API-ключ.";
            }
        }
        catch (OperationCanceledException) { _profilesStatus.Text = "Проверка подключения отменена."; }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _profilesStatus.Text = error.Message;
        }
        finally
        {
            _testing = false;
            _profilesActions.IsEnabled = true;
        }
    }

    private async Task TestSampleAsync()
    {
        if (SelectedProfile() is not { Enabled: true } profile || _testing)
        {
            _profilesStatus.Text = "Выберите включённый профиль для проверки на образце.";
            return;
        }
        var snapshot = _store.Snapshot;
        if (snapshot.PolicyRevision != _policyRevision || !snapshot.Allows(AiPurpose.ProfileVerification) || snapshot.ProfileId != profile.Id)
        {
            _profilesStatus.Text = "Выберите «Использовать API» и сохраните этот профиль как активный для проверки.";
            return;
        }
        _testing = true;
        _profilesActions.IsEnabled = false;
        _profilesStatus.Text = "Проверяется доступ к модели и формат ответа…";
        string result;
        try
        {
            Func<CloudRepeatApproval, CancellationToken, Task<bool>> confirm = async (repeat, token) =>
                await _owner.Dispatcher.InvokeAsync(() => !token.IsCancellationRequested &&
                    MessageBox.Show(_owner, CloudProfileStore.DescribeRepeat(repeat),
                        "Повтор проверки модели", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
            result = await ProfileVerification.RunAsync(_store, profile, snapshot, confirm, _lifetime.Token);
        }
        catch (OperationCanceledException) { result = "Проверка отменена."; }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            result = error is CloudRequestException ? error.Message : "Не удалось проверить профиль.";
        }
        finally
        {
            _testing = false;
            _profilesActions.IsEnabled = true;
        }
        if (_lifetime.IsCancellationRequested) return;
        if (ReplaceProfile(profile with { CheckedAt = DateTimeOffset.UtcNow, CheckStatus = result }))
            _profilesStatus.Text = result;
    }

    // ===== Финансовые ограничения, тарифы и сверка =====

    private void LoadFinanceForSelectedProfile()
    {
        if (_financeSection is null || _financeModel is null || _financeCurrency is null ||
            _financeUserLimit is null || _financeProfileLimit is null || _financeOpLimit is null ||
            _financeBatchLimit is null || _financeReserve is null || _financeAllowManual is null ||
            _financeProfileLabel is null || _financeOpenRouterTariffsButton is null)
            return;

        var profile = SelectedProfile();
        if (profile is null)
        {
            _financeProfileLabel.Text = "Добавьте и выберите облачный профиль выше для настройки индивидуальных лимитов и тарифов.";
            _financeOpenRouterTariffsButton.Visibility = Visibility.Collapsed;
            RunFinance(() => RefreshFinanceStats(null));
            return;
        }

        _financeProfileLabel.Text = $"Выбран профиль: {profile.Name} ({profile.Provider} · {profile.Endpoint})";
        _financeOpenRouterTariffsButton.Visibility = profile.Provider == CloudProviderKind.OpenRouter ? Visibility.Visible : Visibility.Collapsed;
        _financeModel.Text = profile.Model;
        RunFinance(() =>
        {
            var endpoint = CloudEndpoints.Validate(profile).AbsoluteUri;
            var data = _store.Budget.Read();
            var ceiling = data.Settings.Ceilings.SingleOrDefault(item =>
                (item.ProfileId, item.Model, item.Endpoint) == (profile.Id, _financeModel.Text.Trim(), endpoint));
            if (ceiling is not null) _financeCurrency.Text = ceiling.Currency;
            string unit = _financeCurrency.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(unit)) unit = "USD";
            var limit = data.Settings.UserLimits.SingleOrDefault(item => item.Currency == unit);
            _financeUserLimit.Text = FormatDecimal(limit?.Monthly);
            _financeProfileLimit.Text = FormatDecimal(ceiling?.Monthly);
            _financeReserve.Text = FormatDecimal(ceiling?.UpperBound);
            _financeOpLimit.Text = FormatDecimal(ceiling?.PerOperation);
            _financeBatchLimit.Text = FormatDecimal(ceiling?.PerBatch);
            _financeAllowManual.IsChecked = ceiling?.AllowManualEstimate == true;
            _tariff = ceiling?.Tariff;
            _tariffModel = ceiling?.Model;
            ShowTariffLabel();
            RefreshFinanceStats(data);
        });
    }

    private void SaveFinanceLimits()
    {
        if (SelectedProfile() is not { } profile || _financeModel is null || _financeCurrency is null ||
            _financeUserLimit is null || _financeProfileLimit is null || _financeOpLimit is null ||
            _financeBatchLimit is null || _financeReserve is null || _financeAllowManual is null)
        {
            if (_financeStatus is not null) _financeStatus.Text = "Сначала выберите профиль ИИ.";
            return;
        }

        var endpoint = CloudEndpoints.Validate(profile).AbsoluteUri;
        string unit = _financeCurrency.Text.Trim().ToUpperInvariant();
        string selected = _financeModel.Text.Trim();
        _store.EnsureModelHasNoSecret(profile with { Model = selected });
        if (_tariff is not null && _tariffModel != selected)
            throw new FormatException("Загрузите или настройте тариф для выбранной модели.");
        var ceiling = new CloudRequestCeiling(
            profile.Id,
            selected,
            endpoint,
            unit,
            OptionalAmount(_financeReserve) ?? 0,
            OptionalAmount(_financeProfileLimit),
            OptionalAmount(_financeOpLimit),
            profile.MaxPages,
            profile.MaxRequestMiB,
            profile.MaxOutputTokens,
            profile.EnableThinking,
            OptionalAmount(_financeBatchLimit),
            _tariff,
            _financeAllowManual.IsChecked == true);
        _store.EnsureNoSecrets(ceiling);
        _store.Budget.SetOptionalLimits(ceiling, OptionalAmount(_financeUserLimit));
        LoadFinanceForSelectedProfile();
        RefreshOverview();
        SettingsChanged?.Invoke();
    }

    private void EditContractTariff()
    {
        if (_financeModel is null || _financeCurrency is null || _financeAllowManual is null) return;
        var updated = CloudTariffEditor.Show(_owner, _store, _tariff, _financeCurrency.Text.Trim().ToUpperInvariant());
        if (updated is null) return;
        _tariff = updated;
        _tariffModel = _financeModel.Text.Trim();
        _financeAllowManual.IsChecked = false;
        ShowTariffLabel();
    }

    private async Task RefreshOpenRouterTariffsAsync()
    {
        if (_financeModel is null || _financeTariffInfo is null || _financeOpenRouterTariffsButton is null) return;
        _financeOpenRouterTariffsButton.IsEnabled = false;
        string requestedModel = _financeModel.Text.Trim();
        try
        {
            using var http = _store.CreateTransport();
            var snapshot = await new OpenRouterCatalog(http, _store.TestingDirectory).RefreshAsync(_lifetime.Token);
            var listed = snapshot.Models.FirstOrDefault(item => item.Id == requestedModel)?.Tariff;
            _financeTariffInfo.Text = (snapshot.Notice ?? "Каталог обновлён.") + " " +
                (listed is null ? "Для модели нет тарифа в каталоге." : FormatTariff(listed) +
                    " Каталожные ставки ориентировочные. Для строгого допуска требуется подтверждённая схема оплаты.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _financeTariffInfo.Text = "Каталог тарифов недоступен. " + error.Message;
        }
        finally
        {
            _financeOpenRouterTariffsButton.IsEnabled = true;
        }
    }

    private void RefreshFinanceStats((CloudBudgetSettings Settings, IReadOnlyList<CloudCharge> Charges)? preloaded)
    {
        if (_financeStatus is null || _financePeriod is null || _financeFilter is null || _financeCurrency is null ||
            _financeOnlyCurrent is null || _financeStats is null || _financeOutstanding is null)
            return;

        var data = preloaded ?? _store.Budget.Read();
        var now = DateTimeOffset.UtcNow;
        var requestedPeriod = ParseDate(_financePeriod.Text.Trim(), "yyyy-MM");
        var profiles = (_store.ReadSettings().Profiles ?? []).ToDictionary(item => item.Id, item => item.Name);
        string unit = _financeCurrency.Text.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(unit)) unit = "USD";
        var current = CloudBudgetLedger.Summarize(data.Charges, now, includeCarried: true).Where(row => row.Currency == unit).ToArray();
        decimal confirmed = current.Sum(row => row.Confirmed);
        decimal active = current.Sum(row => row.ActiveReserve);
        decimal unknown = current.Sum(row => row.UnknownReserve);
        decimal carried = current.Sum(row => row.CarriedReserve);
        decimal? limit = data.Settings.UserLimits.SingleOrDefault(item => item.Currency == unit)?.Monthly;
        string available = limit is { } cap
            ? $"{Math.Max(0, cap - confirmed - active - unknown - carried):G} {unit}"
            : "без лимита";
        _financeStatus.Text = $"Текущий месяц UTC. Лимит CLI {FormatDecimal(limit)} {unit}, подтверждено {confirmed:G} {unit}, " +
            $"активные резервы {active:G} {unit}, неизвестные {unknown:G} {unit}, " +
            $"перенос обязательств {carried:G} {unit}. Доступно для CLI {available}. " +
            $"Стоимость не сообщена для ответов — {data.Charges.Count(charge => charge.Currency == unit && charge.ResponseReceived && charge.Actual is null)}.";

        var profile = SelectedProfile();
        _financeStats.ItemsSource = CloudBudgetLedger.Summarize(
                data.Charges,
                requestedPeriod,
                _financeOnlyCurrent.IsChecked == true ? profile?.Id : null,
                _financeFilter.Text.Trim(),
                includeCarried: requestedPeriod.Month == now.Month && requestedPeriod.Year == now.Year)
            .Select(row => $"{profiles.GetValueOrDefault(row.ProfileId, row.ProfileId.ToString("N"))} · {row.Provider?.ToString() ?? "провайдер неизвестен"} · {row.Model}" +
                $" | списано {row.Confirmed:G} {row.Currency}, резерв {row.ActiveReserve:G} {row.Currency}, " +
                $"неизвестно {row.UnknownReserve:G} {row.Currency}, перенос {row.CarriedReserve:G} {row.Currency}" +
                $" | запросов {row.Requests}, успешных {row.Succeeded}, ошибок {row.Failed}, неизвестных {row.Unknown}" +
                $" | токены {row.InputTokens?.ToString() ?? "—"}/{row.OutputTokens?.ToString() ?? "—"}")
            .ToArray();

        _financeOutstanding.ItemsSource = data.Charges
            .Where(charge => charge.State == CloudChargeState.Unknown)
            .Select(charge => new ChargeRow(charge, $"{charge.Created:u} · {charge.Model} · " +
                (charge.HasMonetaryReserve ? $"{charge.Reserved:G} {charge.Currency} · " : "сумма неизвестна · ") +
                (charge.ResponseId ?? charge.AttemptId.ToString("N"))))
            .ToArray();
    }

    private void ReconcileCharge()
    {
        if (_financeOutstanding?.SelectedItem is not ChargeRow row || _financeActual is null ||
            _financeBasis is null || _financeChargedAt is null)
            return;
        decimal amount = ParseAmount(_financeActual);
        string reason = (string)_financeBasis.SelectedItem;
        if (_financeBasis.SelectedIndex == 2 && amount != 0)
            throw new FormatException("При подтверждённом отсутствии списания укажите нулевую сумму.");
        DateTimeOffset? date = string.IsNullOrWhiteSpace(_financeChargedAt.Text) ? null : ParseDate(_financeChargedAt.Text, "yyyy-MM-dd");
        if (MessageBox.Show(_owner, $"Зафиксировать по счёту провайдера {amount} {row.Charge.Currency}?",
                "Сверка расходов", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        _store.Budget.Reconcile(row.Charge.Id, amount, reason, date);
        _financeActual.Clear();
        _financeChargedAt.Clear();
        RefreshFinanceStats(null);
        RefreshOverview();
    }

    private void ShowTariffLabel()
    {
        if (_financeTariffLabel is null) return;
        _financeTariffLabel.Text = (_tariff is null ? "Тариф по договору не задан." : FormatTariff(_tariff)) +
            " Пустое поле оставляет лимит без ограничения. Старые лимиты, включая нулевые, не блокируют режим «Использовать API»; они учитываются в истории и строгом CLI. Месячный период считается по UTC.";
    }

    private void RunFinance(Action operation)
    {
        try { operation(); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error) || error is ArgumentException or FormatException)
        {
            if (_financeStatus is not null) _financeStatus.Text = "Не удалось выполнить операцию. " + error.Message;
        }
    }

    // ===== Хранение и диагностические данные =====

    private void SaveRetentionAndExpire()
    {
        if (_retentionDaysBox is null) return;
        RunDataUpdate(() =>
        {
            if (!int.TryParse(_retentionDaysBox.Text, out int value))
                throw new ArgumentException("Введите срок в днях.");
            _store.RetentionDays = value;
            _store.RemoveExpiredDetails();
            CleanOcr(DateTimeOffset.UtcNow.AddDays(-_store.RetentionDays));
        });
    }

    private void ClearDiagnosticResponses()
    {
        if (MessageBox.Show(_owner, "Удалить сохранённые диагностические ответы и выключить запись следующего ответа?",
                "Диагностика ИИ", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        RunDataUpdate(() =>
        {
            _store.ClearDiagnosticResponses();
            if (_captureNextCheck is not null) _captureNextCheck.IsChecked = false;
        });
    }

    private void ClearAllDetailedData()
    {
        if (MessageBox.Show(_owner,
                "Удалить диагностические ответы, подробности завершённых ИИ-тестов и полный текст OCR проверенных импортов? Реквизиты и история операций сохранятся.",
                "Очистка данных AI", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        RunDataUpdate(() =>
        {
            var storage = new AiTestingStore(_store.TestingHistoryDirectory, _store.ReadKnownSecrets);
            _store.ClearDiagnosticResponses();
            storage.Cleanup(null);
            CleanOcr(null);
        });
    }

    private void CleanOcr(DateTimeOffset? cutoff)
    {
        if (_session is null) return;
        var ocr = new JsonRecognitionStore(Path.Combine(_session.Location.Folder, ".docset", "recognition"));
        var outcome = ocr.CleanupDetails(cutoff, CloudProfilesDialog.CommittedRecognitionDocuments(_session));
        _cleanupReport = $" Обновлено OCR-записей: {outcome.Compacted}, отложено: {outcome.Deferred}, " +
            $"ошибок: {outcome.Failed}, освобождено {outcome.RemovedBytes:N0} байт.";
    }

    private void RunDataUpdate(Action action)
    {
        string errorMessage = "";
        try { action(); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error) || error is ArgumentException)
        { errorMessage = "Очистка могла выполниться частично. "; }
        RefreshDataInfo(errorMessage);
    }

    private void RefreshDataInfo(string prefixError = "")
    {
        if (_dataInfo is null) return;
        try
        {
            var storage = new AiTestingStore(_store.TestingHistoryDirectory, _store.ReadKnownSecrets);
            string objectSize = _session is null
                ? "Откройте объект для очистки подробных OCR-данных."
                : $"Записи OCR объекта: {new JsonRecognitionStore(Path.Combine(_session.Location.Folder, ".docset", "recognition")).DetailedBytes():N0} байт.";
            long diagBytes = _store.DiagnosticBytes();
            _dataInfo.Text = prefixError + $"{objectSize} Подробности ИИ-тестов: {storage.DetailedBytes():N0} байт. " +
                $"Диагностические ответы: {diagBytes:N0} байт (до 7 дней).{_cleanupReport}";
            if (_dataSection is not null)
                _dataSection.SummaryText = $"Срок хранения: {_store.RetentionDays} дн. · Диагностика: {diagBytes:N0} байт (до 7 дн.)";
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            _dataInfo.Text = prefixError + "Оставшийся объём данных временно недоступен.";
        }
    }

    // ===== Вспомогательные методы =====

    private void AddSearchable(FrameworkElement element, string searchText, CollapsibleSection? collapsible = null)
    {
        Root.Children.Add(element);
        _searchEntries.Add(new SettingsSearchEntry(element, searchText, collapsible));
    }

    private static CloudSettings SafeReadSettings(CloudProfileStore store)
    {
        try { return store.ReadSettings(); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { return new(); }
    }

    private static Border BuildCard(string title, string description, UIElement body, string automationId)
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

    private static TextBlock FieldLabel(string text)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, 4, 0, 2), TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        return block;
    }

    private static TextBlock CaptionText(string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        return block;
    }

    private static TextBlock BodyText(string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        return block;
    }

    private static TextBox AddNamedField(Panel parent, string label, string automationId, string value = "")
    {
        parent.Children.Add(FieldLabel(label));
        var box = new TextBox { Text = value };
        box.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetAutomationId(box, automationId);
        parent.Children.Add(box);
        return box;
    }

    private static Button MakeButton(string text, string styleKey, string automationId)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static void AddAction(Panel panel, string text, string styleKey, string automationId, Action onClick)
    {
        var button = MakeButton(text, styleKey, automationId);
        button.Click += (_, _) => onClick();
        panel.Children.Add(button);
    }

    private static DateTimeOffset ParseDate(string value, string format) =>
        DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : throw new FormatException("Укажите дату в указанном формате.");

    private static decimal ParseAmount(TextBox field) =>
        decimal.TryParse(field.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value) ||
        decimal.TryParse(field.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            ? value
            : throw new FormatException("Введите сумму.");

    private static decimal? OptionalAmount(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null : ParseAmount(field);

    private static string FormatDecimal(decimal? value) => value?.ToString(CultureInfo.CurrentCulture) ?? "";

    private static string FormatTariff(CloudTariff tariff) =>
        $"Тариф {tariff.Currency}, источник {tariff.Source}. Получен {tariff.RetrievedAt:u}, действует до {tariff.ValidUntil:u}." +
        (tariff.ValidUntil <= DateTimeOffset.UtcNow ? " Устарел." : "") + " " +
        string.Join(", ", tariff.Rates.Select(rate => $"{rate.Component ?? rate.Unit.ToString()} {rate.Amount:G} {tariff.Currency}/{rate.Per}"));

    private sealed record ProfileRow(CloudProfile Profile, string Label);
    private sealed record ChargeRow(CloudCharge Charge, string Label);
}
