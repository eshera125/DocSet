using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Documents.Pdf;
using DocSet.Infrastructure.Recognition;
using Microsoft.Win32;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

/// <summary>
/// Единое пространство распознавания документов (H.3.4):
/// выбор движка (Локальный OCR / Ollama / переход к облачному распознаванию файла), очередь задач,
/// встроенный предпросмотр извлечённых реквизитов и предпросмотр страницы с подсветкой области.
/// </summary>
internal static class RecognitionDialog
{
    private enum WorkspaceMode { Api, LocalOcr, Ollama, LocalWithOllama }
    private sealed record ModeChoice(string Label, WorkspaceMode Value);

    private sealed record JobRow(RecognitionJob Job, string Duplicate)
    {
        public string Name => Path.GetFileName(Job.Path);
        public string Kind => Job.Result is { } result ? RequisiteRules.Label(result.Kind) : "";
        public int? Pages => Job.Result?.Pages.Count;
        public string Sha256 => Job.Result?.Source.Sha256 ?? "";
        public string Status => Job.State switch
        {
            RecognitionJobState.Pending => Job.Error ?? "В очереди",
            RecognitionJobState.Ready when Job.Result?.Errors.Count > 0 => "Есть ошибки страниц",
            RecognitionJobState.Ready => "На проверку",
            RecognitionJobState.Failed => Job.Error ?? "Ошибка",
            RecognitionJobState.Cancelled => "Отменено",
            RecognitionJobState.Interrupted or RecognitionJobState.Stale => Job.Error ?? "Требует проверки",
            _ => "Выполняется"
        };
    }

    public static bool Show(Window owner, ObjectData data, ShellViewModel? shell = null, CloudProfileStore? profileStore = null) =>
        Show(owner, data, shell, profileStore, PickApiDocuments, null);

    private static string[] PickApiDocuments(Window window)
    {
        var picker = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Выберите документы для ИИ",
            Filter = "PDF, JPEG и PNG|*.pdf;*.jpg;*.jpeg;*.png"
        };
        return picker.ShowDialog(window) == true ? picker.FileNames : [];
    }

    internal static bool Show(Window owner, ObjectData data, ShellViewModel? shell, CloudProfileStore? profileStore,
        Func<Window, string[]> pickApiDocuments, IEnumerable<ICloudVisionProvider>? providers,
        IMaterialPdfPreparer? preparer = null, Func<Window, string[]>? pickLocalDocuments = null)
    {
        if (data.ObjectFolder is not { } root) return false;
        var aiStore = profileStore ?? new CloudProfileStore();
        var window = DialogShell.CreateWindow(owner, "Распознать документы", 1280, 760, minWidth: 720, minHeight: 480);
        AutomationProperties.SetAutomationId(window, "RecognitionWorkspaceWindow");

        string recognitionDir = Path.Combine(root, ".docset", "recognition");
        var store = new JsonRecognitionStore(recognitionDir);
        var manualSources = new ManualRecognitionSourceStore(recognitionDir);
        var effectivePreparer = MaterialPdfPreparerFactory.WrapOffThread(preparer ?? MaterialPdfPreparerFactory.CreateDefault());
        var ollama = new OllamaRecognitionProvider();
        var images = new WindowsPageImages();
        var rules = new RequisiteRules();
        var queue = new RecognitionQueue(store, new RecognitionPipeline(new LocalPdfText(), images, new TesseractImageOcr(),
            rules, rules, rules, [ollama]), data.Catalog.Site.Id);

        // ===== Верхняя панель управления движком и настройками ИИ =====
        var initialModes = new List<ModeChoice>();
        if (aiStore.Snapshot.Allows(AiPurpose.MaterialRecognition))
            initialModes.Add(new("ИИ Vision (активный профиль)", WorkspaceMode.Api));
        initialModes.Add(new("Локальный OCR", WorkspaceMode.LocalOcr));
        initialModes.Add(new("Ollama", WorkspaceMode.Ollama));
        initialModes.Add(new("OCR + Ollama", WorkspaceMode.LocalWithOllama));
        var mode = new ComboBox
        {
            ItemsSource = initialModes,
            DisplayMemberPath = nameof(ModeChoice.Label),
            SelectedItem = initialModes[0],
            MinWidth = 148,
            Margin = new Thickness(0, 0, 0, 4),
        };
        AutomationProperties.SetName(mode, "Режим распознавания");
        AutomationProperties.SetAutomationId(mode, "RecognitionModeCombo");

        var models = new ComboBox
        {
            MinWidth = 145,
            IsEnabled = false,
            Margin = new Thickness(0, 0, 6, 4),
        };
        AutomationProperties.SetName(models, "Модель Ollama");
        AutomationProperties.SetAutomationId(models, "RecognitionOllamaModelCombo");

        var vision = new CheckBox
        {
            Content = "Передавать изображения",
            Margin = new Thickness(4, 0, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        AutomationProperties.SetAutomationId(vision, "RecognitionOllamaVisionCheck");

        var refreshModelsBtn = MakeButton("Обновить список моделей", "ToolbarButton", "RecognitionRefreshModelsButton");
        var cloudSingleBtn = MakeButton("Распознать документ…", "SegmentButton", "RecognitionCloudSingleButton");
        var aiModeBadge = new StatusBadge { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4) };
        AutomationProperties.SetAutomationId(aiModeBadge, "RecognitionAiModeBadge");
        var openAiSettingsBtn = MakeButton("Настройки ИИ…", "ToolbarButton", "RecognitionOpenAiSettingsButton");

        var topControlsLeft = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        topControlsLeft.Children.Add(mode);
        topControlsLeft.Children.Add(models);
        topControlsLeft.Children.Add(vision);
        topControlsLeft.Children.Add(refreshModelsBtn);
        topControlsLeft.Children.Add(cloudSingleBtn);

        var topControlsRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        topControlsRight.Children.Add(aiModeBadge);
        topControlsRight.Children.Add(openAiSettingsBtn);

        var topDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(topControlsRight, Dock.Right);
        topDock.Children.Add(topControlsRight);
        topDock.Children.Add(topControlsLeft);

        var topBarBorder = new Border
        {
            Padding = new Thickness(8, 6, 8, 2),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            Child = topDock,
        };
        topBarBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        topBarBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        topBarBorder.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");

        // ===== 1. Левая панель: Очередь распознавания (единственный DataGrid в окне) =====
        var table = FileCenterUi.Table("Очередь распознавания");
        AutomationProperties.SetAutomationId(table, "RecognitionQueueGrid");
        FileCenterUi.Column(table, "Исходный файл", nameof(JobRow.Name), 185);
        FileCenterUi.Column(table, "Состояние", nameof(JobRow.Status), 130);
        FileCenterUi.Column(table, "Тип", nameof(JobRow.Kind), 125);
        FileCenterUi.Column(table, "Страниц", nameof(JobRow.Pages), 62);
        FileCenterUi.Column(table, "Дубликат", nameof(JobRow.Duplicate), 115);
        FileCenterUi.Column(table, "SHA-256", nameof(JobRow.Sha256), 220);

        var queueSummary = CaptionText("Очередь загружается…");
        AutomationProperties.SetAutomationId(queueSummary, "RecognitionQueueSummary");
        var queuePane = BuildPane("Очередь распознавания", queueSummary, table, "RecognitionQueuePane");

        // ===== 2. Центральная панель: Встроенный предпросмотр извлечённых реквизитов =====
        var fieldsSummary = CaptionText("Выберите документ в очереди");
        var fieldsHost = new StackPanel();
        var fieldsScroll = new ScrollViewer
        {
            Content = fieldsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8),
        };
        var fieldsPane = BuildPane("Извлечённые реквизиты", fieldsSummary, fieldsScroll, "RecognitionInlinePreviewPane");

        // ===== 3. Правая панель: Предпросмотр страницы с подсветкой области =====
        var previewCaption = CaptionText("—");
        var previewBox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Margin = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(previewBox, "Предпросмотр страницы очереди");
        AutomationProperties.SetAutomationId(previewBox, "RecognitionQueuePagePreview");
        var previewPlaceholder = new EmptyStateView
        {
            Title = "Нет предпросмотра",
            Description = "Выберите распознанный документ и реквизит для просмотра исходной страницы.",
        };
        var previewGrid = new Grid();
        previewGrid.Children.Add(previewPlaceholder);
        previewGrid.Children.Add(previewBox);
        var previewPane = BuildPane("Предпросмотр страницы", previewCaption, previewGrid, "RecognitionPreviewPane");

        // 3-колоночная адаптивная сетка с разделителями
        var splitBody = new Grid();
        splitBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star), MinWidth = 280 });
        splitBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        splitBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star), MinWidth = 220 });
        splitBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        splitBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star), MinWidth = 200 });

        Grid.SetColumn(queuePane, 0);
        var split1 = MakeSplitter(1);
        Grid.SetColumn(fieldsPane, 2);
        var split2 = MakeSplitter(3);
        Grid.SetColumn(previewPane, 4);
        splitBody.Children.Add(queuePane);
        splitBody.Children.Add(split1);
        splitBody.Children.Add(fieldsPane);
        splitBody.Children.Add(split2);
        splitBody.Children.Add(previewPane);

        var mainLayout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(topBarBorder, Dock.Top);
        mainLayout.Children.Add(topBarBorder);
        mainLayout.Children.Add(splitBody);

        // ===== Нижняя панель действий =====
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "RecognitionStatusText");

        var add = MakeButton("Добавить файлы…", "SegmentButton", "RecognitionAddFilesButton");
        var retry = MakeButton("Запустить / повторить", "SegmentButton", "RecognitionRunButton");
        var cancel = MakeButton("Отменить обработку", "DangerButton", "RecognitionCancelButton");
        cancel.IsEnabled = false;
        var group = MakeButton("Предложить группировку…", "ToolbarButton", "RecognitionGroupButton");
        var import = MakeButton("Проверить и импортировать…", "PrimaryButton", "RecognitionImportButton");
        var closeBtn = MakeButton("Закрыть", "SegmentButton", "RecognitionCloseButton");
        closeBtn.IsCancel = true;
        closeBtn.Click += (_, _) => window.Close();

        window.Content = DialogShell.BuildLayout(
            "Распознавание документов",
            "Выберите локальный OCR, Ollama или распознавание через активный профиль API.",
            mainLayout,
            [add, retry, cancel, group, import, closeBtn],
            status);

        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? running = null;
        bool changed = false;
        bool closing = false;
        int previewRequest = 0;
        Task previewWork = Task.CompletedTask;

        WorkspaceMode SelectedMode() => (mode.SelectedItem as ModeChoice)?.Value ?? WorkspaceMode.LocalOcr;

        void RefreshAiBadge()
        {
            var snapshot = aiStore.Snapshot;
            if (snapshot.Allows(AiPurpose.MaterialRecognition))
            {
                aiModeBadge.Text = $"ИИ: API · {snapshot.ProfileName ?? "активный профиль"}";
                aiModeBadge.Tone = StatusTone.Info;
            }
            else if (snapshot.UnavailableReason == AiAccessUnavailableReason.MigrationConfirmationRequired)
            {
                aiModeBadge.Text = "ИИ: требуется подтверждение";
                aiModeBadge.Tone = StatusTone.Warning;
            }
            else
            {
                aiModeBadge.Text = "ИИ: только локально";
                aiModeBadge.Tone = StatusTone.Success;
            }
        }

        void ReloadModes()
        {
            var current = SelectedMode();
            bool hadApi = mode.Items.OfType<ModeChoice>().Any(item => item.Value == WorkspaceMode.Api);
            var list = new List<ModeChoice>();
            if (aiStore.Snapshot.Allows(AiPurpose.MaterialRecognition))
                list.Add(new("ИИ Vision (активный профиль)", WorkspaceMode.Api));
            list.Add(new("Локальный OCR", WorkspaceMode.LocalOcr));
            list.Add(new("Ollama", WorkspaceMode.Ollama));
            list.Add(new("OCR + Ollama", WorkspaceMode.LocalWithOllama));
            mode.ItemsSource = list;
            mode.SelectedItem = !hadApi && list[0].Value == WorkspaceMode.Api
                ? list[0] : list.FirstOrDefault(item => item.Value == current) ?? list[0];
            RefreshAiBadge();
        }

        RefreshAiBadge();

        openAiSettingsBtn.Click += (_, _) =>
        {
            if (owner is MainWindow mainWin)
                mainWin.OpenSettingsCenter(SettingsSection.Recognition);
            else if (owner.Owner is MainWindow parentMain)
                parentMain.OpenSettingsCenter(SettingsSection.Recognition);
            else
                SettingsCenterWindow.Show(window, shell, new SettingsCenterActions(
                    () => (System.Windows.Application.Current as App)?.ApplyAppearance(),
                    () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { },
                    () => AiTestingDialog.Show(window, aiStore), () => { }),
                    SettingsSection.Recognition, aiStore);
            ReloadModes();
        };

        void ShowPagePreview(RecognitionResult? result, int pageNumber, PageRegion? highlight)
        {
            if (result is null || pageNumber < 1 || pageNumber > result.Pages.Count || !File.Exists(result.Source.Path))
            {
                previewBox.Child = null;
                previewPlaceholder.Visibility = Visibility.Visible;
                previewCaption.Text = "—";
                return;
            }
            previewCaption.Text = $"{result.Source.OriginalName} · стр. {pageNumber} из {result.Pages.Count}";
            previewWork = RenderPreviewAsync(previewWork, ++previewRequest, result.Source.Path, pageNumber, highlight);
        }

        async Task RenderPreviewAsync(Task previous, int request, string path, int pageNumber, PageRegion? highlight)
        {
            await previous;
            if (request != previewRequest || closing || lifetime.IsCancellationRequested) return;
            try
            {
                var image = await Task.Run(() => images.RenderAsync(new PageAddress(path, pageNumber), CancellationToken.None));
                if (request != previewRequest || closing || lifetime.IsCancellationRequested) return;
                var bitmap = new BitmapImage();
                using var stream = new MemoryStream(image.Jpeg);
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                var canvas = new Canvas { Width = image.Width, Height = image.Height };
                canvas.Children.Add(new Image { Source = bitmap, Width = image.Width, Height = image.Height });
                if (highlight is not null)
                {
                    var rect = new System.Windows.Shapes.Rectangle
                    {
                        Width = image.Width * highlight.Width,
                        Height = image.Height * highlight.Height,
                        Stroke = Brushes.DarkOrange,
                        StrokeThickness = 8,
                        Fill = new SolidColorBrush(Color.FromArgb(65, 255, 180, 0)),
                    };
                    Canvas.SetLeft(rect, image.Width * highlight.X);
                    Canvas.SetTop(rect, image.Height * highlight.Y);
                    canvas.Children.Add(rect);
                }
                previewPlaceholder.Visibility = Visibility.Collapsed;
                previewBox.Child = canvas;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (request == previewRequest && !closing)
                {
                    previewBox.Child = null;
                    previewPlaceholder.Visibility = Visibility.Visible;
                    previewCaption.Text = "Предпросмотр недоступен";
                }
            }
        }

        void RenderSelectedJobPreview()
        {
            fieldsHost.Children.Clear();
            if (table.SelectedItem is not JobRow row)
            {
                fieldsSummary.Text = "Выберите документ в очереди";
                fieldsHost.Children.Add(new EmptyStateView
                {
                    Title = "Документ не выбран",
                    Description = "Выберите строку в очереди слева, чтобы просмотреть извлечённые реквизиты и страницу оригинала.",
                });
                ShowPagePreview(null, 0, null);
                return;
            }

            if (row.Job.Result is not { } result)
            {
                fieldsSummary.Text = $"{row.Name} · {row.Status}";
                fieldsHost.Children.Add(new EmptyStateView
                {
                    Title = row.Status,
                    Description = row.Job.State == RecognitionJobState.Pending
                        ? "Нажмите «Запустить / повторить», чтобы выполнить распознавание документа."
                        : "Результат распознавания ещё не сформирован.",
                });
                ShowPagePreview(null, 0, null);
                return;
            }

            fieldsSummary.Text = $"{RequisiteRules.Label(result.Kind)} · {result.Pages.Count} стр.";
            var metaRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            metaRow.Children.Add(new StatusBadge
            {
                Text = RequisiteRules.Label(result.Kind),
                Tone = result.Errors.Count > 0 ? StatusTone.Warning : StatusTone.Ready,
                Margin = new Thickness(0, 0, 6, 2),
            });
            if (!string.IsNullOrEmpty(row.Duplicate))
            {
                metaRow.Children.Add(new StatusBadge
                {
                    Text = row.Duplicate,
                    Tone = StatusTone.Warning,
                    Margin = new Thickness(0, 0, 6, 2),
                });
            }
            fieldsHost.Children.Add(metaRow);

            foreach (string warning in result.Errors.Concat(result.Warnings).Distinct().Take(3))
            {
                var warnText = CaptionText("⚠ " + warning);
                warnText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                warnText.Margin = new Thickness(0, 0, 0, 4);
                fieldsHost.Children.Add(warnText);
            }

            PageRegion? initialRegion = null;
            int initialPage = 1;
            var visibleFields = result.Fields.Where(f => f.Field is not (Requisite.Type or Requisite.PageCount)).ToArray();
            foreach (var field in visibleFields)
            {
                int pageNum = field.Source is { Page: > 0 } s && s.Page <= result.Pages.Count ? s.Page : 1;
                var block = field.Source is { Page: > 0, Block: { } bIdx } && pageNum <= result.Pages.Count
                    ? result.Pages[pageNum - 1].Blocks.ElementAtOrDefault(bIdx)
                    : null;
                var region = field.NumberCandidates?.FirstOrDefault()?.Region ?? block?.Region;
                if (initialRegion is null && region is not null)
                {
                    initialRegion = region;
                    initialPage = pageNum;
                }

                var cardContent = new StackPanel();
                var cardHead = new DockPanel();
                var stateBadge = new StatusBadge
                {
                    Text = field.Verification switch
                    {
                        Verification.FormatValid => "Формат ОК",
                        Verification.Invalid => "Проверьте",
                        _ => field.State == ValueState.Found ? "На сверку" : "Не найдено",
                    },
                    Tone = field.Verification switch
                    {
                        Verification.FormatValid => StatusTone.Success,
                        Verification.Invalid => StatusTone.Error,
                        _ => field.State == ValueState.Found ? StatusTone.Warning : StatusTone.Neutral,
                    },
                };
                DockPanel.SetDock(stateBadge, Dock.Right);
                cardHead.Children.Add(stateBadge);
                var fieldTitle = new TextBlock { Text = RequisiteRules.Label(field.Field), FontWeight = FontWeights.SemiBold };
                fieldTitle.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
                fieldTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                cardHead.Children.Add(fieldTitle);
                cardContent.Children.Add(cardHead);

                var valueText = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(field.Value) ? "—" : field.Value,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                };
                cardContent.Children.Add(valueText);

                if (field.Source is { Quote.Length: > 0 } src)
                {
                    var quoteText = CaptionText($"стр. {src.Page}: «{src.Quote}»");
                    quoteText.Margin = new Thickness(0, 2, 0, 0);
                    cardContent.Children.Add(quoteText);
                }

                var fieldButton = new Button
                {
                    Content = cardContent,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = "Нажмите, чтобы подсветить источник на странице справа",
                };
                fieldButton.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
                fieldButton.Click += (_, _) => ShowPagePreview(result, pageNum, region);
                fieldsHost.Children.Add(fieldButton);
            }

            ShowPagePreview(result, initialPage, initialRegion);
        }

        table.SelectionChanged += (_, _) => RenderSelectedJobPreview();

        async Task RefreshAsync()
        {
            var selectedId = (table.SelectedItem as JobRow)?.Job.Id;
            var existing = data.PlanDocumentExport().Select(row => row.ExpectedHash).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var jobs = await Task.Run(() => queue.Jobs, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            var repeated = jobs.Where(job => job.Result is not null).GroupBy(job => job.Result!.Source.Sha256)
                .Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = jobs.Select(job => new JobRow(job, job.Result is not { } result ? "" :
                existing.Contains(result.Source.Sha256) ? "Уже в объекте" :
                repeated.Contains(result.Source.Sha256) ? "Повтор в очереди" : "")).ToArray();
            table.ItemsSource = rows;
            table.SelectedItem = rows.FirstOrDefault(r => r.Job.Id == selectedId) ?? rows.FirstOrDefault();
            int readyCount = jobs.Count(j => j.State == RecognitionJobState.Ready);
            int pendingCount = jobs.Count(j => j.State == RecognitionJobState.Pending);
            int issueCount = jobs.Count(j => j.State is RecognitionJobState.Failed or RecognitionJobState.Interrupted or RecognitionJobState.Stale);
            queueSummary.Text = jobs.Count == 0
                ? "Очередь пуста"
                : $"Всего: {jobs.Count} · Готово: {readyCount} · В очереди: {pendingCount}" + (issueCount > 0 ? $" · Внимание: {issueCount}" : "");
            RenderSelectedJobPreview();
        }

        void UpdateModeControls()
        {
            var selected = SelectedMode();
            bool useOllama = selected is WorkspaceMode.Ollama or WorkspaceMode.LocalWithOllama;
            models.IsEnabled = vision.IsEnabled = refreshModelsBtn.IsEnabled = useOllama;
            retry.Visibility = selected == WorkspaceMode.Api ? Visibility.Collapsed : Visibility.Visible;
            add.Content = selected == WorkspaceMode.Api ? "Выбрать документ для ИИ…" : "Добавить файлы…";
            if (selected == WorkspaceMode.Api)
                status.Text = aiStore.Snapshot.Allows(AiPurpose.MaterialRecognition)
                    ? "Активный профиль API выбран. Документ откроется в ручном сценарии распознавания."
                    : "Активный профиль API недоступен. Выберите локальный OCR.";
        }

        async Task FindModels()
        {
            models.ItemsSource = null;
            var selected = SelectedMode();
            bool useOllama = selected is WorkspaceMode.Ollama or WorkspaceMode.LocalWithOllama;
            UpdateModeControls();
            if (!useOllama) return;
            status.Text = "Проверяется локальный Ollama…";
            try
            {
                var available = await ollama.ListModelsAsync(lifetime.Token);
                if (SelectedMode() != WorkspaceMode.Ollama && SelectedMode() != WorkspaceMode.LocalWithOllama) return;
                models.ItemsSource = available;
                models.SelectedIndex = available.Count == 0 ? -1 : 0;
                status.Text = available.Count > 0 ? "" : HasOllamaInstallation()
                    ? "Ollama установлен. Проверьте запуск приложения и наличие локальной модели."
                    : "Локальный сервис Ollama и его модели недоступны.";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error) || error is System.Net.Http.HttpRequestException)
            { status.Text = error.Message; }
        }

        mode.SelectionChanged += async (_, _) => await FindModels();
        refreshModelsBtn.Click += async (_, _) => await FindModels();
        cloudSingleBtn.Click += async (_, _) =>
        {
            if (running is not null || !CloudRecognitionDialog.Show(window, data, profileStore: aiStore)) return;
            changed = true;
            try { await RefreshAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
        };

        cancel.Click += (_, _) => running?.Cancel();

        async Task Run(IEnumerable<RecognitionJob> jobs)
        {
            var batch = jobs.Where(job => job.Path.Length > 0 && job.State is not (RecognitionJobState.Running or RecognitionJobState.Stale) &&
                (job.State != RecognitionJobState.Ready || job.Result?.Errors.Count > 0)).ToArray();
            if (batch.Length == 0 || running is not null) return;
            using var tokenSource = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            running = tokenSource;
            add.IsEnabled = retry.IsEnabled = import.IsEnabled = group.IsEnabled = false;
            cancel.IsEnabled = true;
            var bgTask = shell?.StartBackgroundTask("Распознавание", "Очередь распознавания документов",
                $"Подготовка ({batch.Length} файлов)…", () => tokenSource.Cancel(), isModal: true);
            var finalState = BackgroundTaskState.Completed;
            string finalDetail = "Обработка завершена.";
            try
            {
                for (int index = 0; index < batch.Length; index++)
                {
                    tokenSource.Token.ThrowIfCancellationRequested();
                    var job = batch[index];
                    string stepText = $"{index + 1} из {batch.Length}. {Path.GetFileName(job.Path)}";
                    status.Text = stepText;
                    if (bgTask is not null) shell?.UpdateBackgroundTask(bgTask, stepText);
                    await Task.Run(() => queue.RunAsync(job.Id, tokenSource.Token), tokenSource.Token);
                    tokenSource.Token.ThrowIfCancellationRequested();
                }
                var completed = await Task.Run(() => batch.Select(job => store.ReadJob(job.Id)).ToArray(), tokenSource.Token);
                finalState = QueueOutcome(completed);
                int ready = completed.Count(job => job.State == RecognitionJobState.Ready);
                finalDetail = $"Готово к проверке: {ready} из {completed.Length}.";
                status.Text = finalDetail;
            }
            catch (OperationCanceledException)
            {
                status.Text = "Обработка отменена. Завершённые результаты сохранены.";
                finalState = BackgroundTaskState.Cancelled;
                finalDetail = "Обработка очереди отменена.";
            }
            catch (Exception error) when (FileCenterUi.IsOperationError(error))
            {
                status.Text = error.Message;
                finalState = BackgroundTaskState.Failed;
                finalDetail = error.Message;
            }
            finally
            {
                if (bgTask is not null) shell?.FinishBackgroundTask(bgTask, finalState, finalDetail);
                try { await RefreshAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
                running = null;
                add.IsEnabled = retry.IsEnabled = import.IsEnabled = group.IsEnabled = true;
                cancel.IsEnabled = false;
            }
        }

        add.Click += async (_, _) =>
        {
            var selectedMode = SelectedMode();
            if (selectedMode == WorkspaceMode.Api)
            {
                var files = pickApiDocuments(window);
                if (files.Length == 0) return;
                add.IsEnabled = retry.IsEnabled = false;
                try
                {
                    foreach (string fileName in files)
                    {
                        if (lifetime.IsCancellationRequested || running is not null) break;
                        if (CloudRecognitionDialog.ShowDocument(window, data, root, fileName, null, aiStore, providers, effectivePreparer)) changed = true;
                    }
                    if (!lifetime.IsCancellationRequested) await RefreshAsync();
                }
                catch (OperationCanceledException) { }
                catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
                finally { add.IsEnabled = retry.IsEnabled = true; }
                return;
            }
            var recognitionMode = selectedMode switch
            {
                WorkspaceMode.Ollama => RecognitionMode.Ollama,
                WorkspaceMode.LocalWithOllama => RecognitionMode.LocalWithOllama,
                _ => RecognitionMode.LocalOnly
            };
            if ((selectedMode == WorkspaceMode.Ollama || selectedMode == WorkspaceMode.LocalWithOllama) &&
                models.SelectedItem is not string)
            {
                status.Text = "Выберите модель Ollama.";
                return;
            }
            string[] pickedFiles;
            if (pickLocalDocuments is not null)
            {
                pickedFiles = pickLocalDocuments(window);
                if (pickedFiles.Length == 0) return;
            }
            else
            {
                var picker = new OpenFileDialog
                {
                    Multiselect = true,
                    Title = "Выберите документы",
                    Filter = "PDF и изображения|*.pdf;*.jpg;*.jpeg;*.png;*.tif;*.tiff"
                };
                if (picker.ShowDialog(window) != true) return;
                pickedFiles = picker.FileNames;
            }
            add.IsEnabled = retry.IsEnabled = false;
            try
            {
                var options = new RecognitionOptions(recognitionMode, models.SelectedItem as string, vision.IsChecked == true);
                var enqueuePaths = new List<string>(pickedFiles.Length);
                var prepErrors = new List<string>();
                foreach (string selectedFile in pickedFiles)
                {
                    if (lifetime.IsCancellationRequested) break;
                    // Подготовка PDF и изображений JPG/JPEG/PNG в устойчивое хранилище до анализа в локальной очереди (TZ §3.4).
                    // Общую очередь TIFF и Ollama не мигрируем.
                    if (selectedMode == WorkspaceMode.LocalOcr && MaterialAttachmentSourceExtensions.IsSupported(selectedFile))
                    {
                        try
                        {
                            status.Text = $"Подготовка PDF: {MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(selectedFile)}…";
                            var prepared = await manualSources.PrepareAsync(selectedFile, data.Catalog.Site.Id, null, effectivePreparer, lifetime.Token);
                            enqueuePaths.Add(prepared.WorkingPdfPath);
                        }
                        catch (OperationCanceledException) { break; }
                        catch (Exception prepError) when (CloudProfilesDialog.IsSettingsError(prepError))
                        {
                            prepErrors.Add($"{MaterialAttachmentSourceExtensions.ExtractSafeOriginalName(selectedFile)}: {prepError.Message}");
                        }
                    }
                    else
                    {
                        enqueuePaths.Add(selectedFile);
                    }
                }
                if (prepErrors.Count > 0)
                    status.Text = string.Join(" ", prepErrors.Take(3));
                if (enqueuePaths.Count > 0 && !lifetime.IsCancellationRequested)
                {
                    var jobs = await Task.Run(() => queue.Enqueue(enqueuePaths.ToArray(), options), lifetime.Token);
                    if (!lifetime.IsCancellationRequested) await Run(jobs);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
            finally { add.IsEnabled = retry.IsEnabled = true; }
        };

        retry.Click += async (_, _) =>
        {
            try
            {
                if (SelectedMode() == WorkspaceMode.Api) return;
                var selected = table.SelectedItems.Cast<JobRow>().Select(item => item.Job).ToArray();
                await Run(selected.Length == 0 ? await Task.Run(() => queue.Jobs, lifetime.Token) : selected);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
        };

        async Task Review(bool propose)
        {
            var selected = table.SelectedItems.Cast<JobRow>().Select(item => item.Job.Result).OfType<RecognitionResult>().ToArray();
            if (selected.Length == 0)
            {
                status.Text = "Выберите одну или несколько распознанных строк.";
                return;
            }
            foreach (var result in selected)
            {
                var verification = await manualSources.VerifyWorkingPdfForApplyAsync(
                    result.Source.Path, result.Source.Sha256, data.Catalog.Site.Id, targetMaterialId: null, lifetime.Token);
                if (verification.Status == ManualWorkingSourceStatus.Invalid)
                {
                    status.Text = verification.ErrorMessage ?? "Исходный файл изменился и не соответствует результату распознавания.";
                    return;
                }
            }
            var groups = propose ? PageGrouping.Propose(selected) : [new ProposedPageGroup(selected,
                selected.Length > 1 ? "Группа из выделенных строк. Проверьте порядок страниц." : "", selected.Length > 1)];
            foreach (var batch in groups)
                changed |= RecognitionReviewDialog.Show(window, data, store, images, rules, batch, preparer: effectivePreparer);
            if (changed)
            {
                try { await RefreshAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
            }
        }

        import.Click += async (_, _) => await Review(false);
        group.Click += async (_, _) => await Review(true);

        window.Closing += async (_, args) =>
        {
            if (running is not null)
            {
                args.Cancel = true;
                running.Cancel();
                return;
            }
            if (!previewWork.IsCompleted)
            {
                args.Cancel = true;
                if (closing) return;
                closing = true;
                await previewWork;
                window.Close();
            }
        };

        window.Loaded += async (_, _) =>
        {
            try
            {
                await FindModels();
                await RefreshAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error)) { status.Text = error.Message; }
        };

        window.ShowDialog();
        lifetime.Cancel();
        return changed;
    }

    internal static BackgroundTaskState QueueOutcome(IReadOnlyList<RecognitionJob> jobs)
    {
        if (jobs.All(job => job.State == RecognitionJobState.Ready && job.Result?.Errors.Count == 0))
            return BackgroundTaskState.Completed;
        if (jobs.All(job => job.State == RecognitionJobState.Cancelled))
            return BackgroundTaskState.Cancelled;
        if (jobs.All(job => job.State == RecognitionJobState.Failed))
            return BackgroundTaskState.Failed;
        return BackgroundTaskState.Warning;
    }

    private static Border BuildPane(string title, TextBlock subtitle, UIElement content, string automationId)
    {
        var headDock = new DockPanel { LastChildFill = true };
        var headTitle = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        headTitle.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        headTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        DockPanel.SetDock(headTitle, Dock.Left);
        headDock.Children.Add(headTitle);

        subtitle.VerticalAlignment = VerticalAlignment.Center;
        subtitle.HorizontalAlignment = HorizontalAlignment.Right;
        subtitle.TextWrapping = TextWrapping.NoWrap;
        subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        headDock.Children.Add(subtitle);

        var header = new Border
        {
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headDock,
        };
        header.SetResourceReference(Border.BackgroundProperty, "HeaderBrush");
        header.SetResourceReference(Border.BorderBrushProperty, "SubtleLineBrush");

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(content);

        var pane = new Border
        {
            BorderThickness = new Thickness(1),
            Child = dock,
        };
        pane.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        pane.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        pane.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        AutomationProperties.SetAutomationId(pane, automationId);
        return pane;
    }

    private static GridSplitter MakeSplitter(int column)
    {
        var splitter = new GridSplitter
        {
            Width = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        };
        splitter.SetResourceReference(FrameworkElement.StyleProperty, "InspectorSplitter");
        Grid.SetColumn(splitter, column);
        return splitter;
    }

    private static TextBlock CaptionText(string text = "")
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        return block;
    }

    private static Button MakeButton(string text, string styleKey, string automationId)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static bool HasOllamaInstallation() =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe")) ||
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Ollama", "ollama.exe"));
}
