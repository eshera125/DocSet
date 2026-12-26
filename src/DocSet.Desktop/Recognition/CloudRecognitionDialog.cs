using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Documents.Pdf;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Recognition;
using Microsoft.Win32;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class CloudRecognitionDialog
{
    private sealed record Mode(string Label, CloudRecognitionMode? Cloud);
    private sealed record Hint(RecognizedKind Kind, string Label);
    private sealed record Destination(CloudProfile Profile, string Label);
    private sealed record SavedRow(RecognitionResult Result, string Label);
    private sealed record PageRow(CloudPageChoice Page, CheckBox Include);
    private static CloudRecognitionMode? _preferredRemoteMode;

    public static bool Show(Window owner, ObjectData data, ObjectMaterial? material = null,
        CloudProfileStore? profileStore = null)
    {
        if (data.ObjectFolder is not { } root) return false;
        var picker = new OpenFileDialog { Title = "Выберите документ материала", Filter = "PDF, JPEG и PNG|*.pdf;*.jpg;*.jpeg;*.png" };
        if (picker.ShowDialog(owner) != true) return false;
        return ShowDocument(owner, data, root, picker.FileName, material, profileStore);
    }

    internal static bool ShowDocument(Window owner, ObjectData data, string root, string path, ObjectMaterial? material,
        CloudProfileStore? profileStore = null, IEnumerable<ICloudVisionProvider>? providers = null,
        IMaterialPdfPreparer? preparer = null)
    {
        var settingsStore = profileStore ?? new CloudProfileStore();
        Guid objectId = data.Catalog.Site.Id;
        Guid? materialId = material?.Id;
        string recognitionDir = Path.Combine(root, ".docset", "recognition");
        var history = new JsonRecognitionStore(recognitionDir);
        var manualSources = new ManualRecognitionSourceStore(recognitionDir);
        var effectivePreparer = MaterialPdfPreparerFactory.WrapOffThread(preparer ?? MaterialPdfPreparerFactory.CreateDefault());
        var images = new WindowsPageImages();
        var ocr = new TesseractImageOcr();
        var rules = new RequisiteRules();
        var pdf = new LocalPdfText();
        var local = new RecognitionPipeline(pdf, images, ocr, rules, rules, rules, []);
        var localCloud = new CloudRecognition(pdf, images, ocr, []);
        var initialState = settingsStore.ReadState();
        var initialSnapshot = initialState.Snapshot;
        var initialActive = initialState.Settings.Profiles?.SingleOrDefault(item =>
            item.Id == initialSnapshot.ProfileId && item.Enabled);
        bool initialApi = initialSnapshot.Allows(AiPurpose.MaterialRecognition) && initialActive is not null;
        var destinations = initialApi
            ? new[] { new Destination(initialActive!, initialActive!.Name + " · активный") }
            : Array.Empty<Destination>();
        var modes = new List<Mode>();
        if (initialApi)
        {
            modes.Add(new("ИИ Vision", CloudRecognitionMode.DirectVision));
            modes.Add(new("OCR + ИИ", CloudRecognitionMode.TextAndVision));
        }
        modes.Add(new("Локальный OCR", null));

        var window = DialogShell.CreateWindow(owner, "Распознать документ", 1000, 740, minWidth: 620, minHeight: 460);
        AutomationProperties.SetAutomationId(window, "CloudRecognitionWindow");
        var layout = new DockPanel { LastChildFill = true };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        FileCenterUi.Place(layout, header, Dock.Top);
        var controls = new WrapPanel();
        header.Children.Add(controls);
        var mode = Combo(controls, "Режим распознавания", modes, nameof(Mode.Label), 165);
        AutomationProperties.SetAutomationId(mode, "CloudRecognitionModeCombo");
        var target = Combo(controls, "Профиль AI", destinations, nameof(Destination.Label), 170);
        AutomationProperties.SetAutomationId(target, "CloudRecognitionProfileCombo");
        var model = new TextBox { MinWidth = 180, MaxWidth = 230, MaxLength = 160, Margin = new Thickness(0, 0, 0, 8), IsReadOnly = true };
        model.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        AutomationProperties.SetName(model, "Модель AI");
        AutomationProperties.SetAutomationId(model, "CloudRecognitionModelBox");
        controls.Children.Add(model);
        var hints = Enum.GetValues<RecognizedKind>().Select(kind => new Hint(kind, RequisiteRules.Label(kind))).ToArray();
        var kindHint = Combo(controls, "Тип документа для подбора страниц", hints, nameof(Hint.Label), 150);
        AutomationProperties.SetAutomationId(kindHint, "CloudRecognitionKindCombo");

        var savedChoices = Combo(header, "Сохранённые результаты", Array.Empty<SavedRow>(), nameof(SavedRow.Label), 360);
        savedChoices.Visibility = Visibility.Collapsed;

        var infoCardContent = new StackPanel();
        var scope = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        scope.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        infoCardContent.Children.Add(scope);
        var infoCard = new Border
        {
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1),
            Child = infoCardContent,
        };
        infoCard.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        infoCard.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        infoCard.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        FileCenterUi.Place(layout, infoCard, Dock.Bottom);


        var run = MakeActionButton("Распознать", "PrimaryButton", "CloudRecognitionRunButton");
        var review = MakeActionButton("Проверить реквизиты…", "SegmentButton", "CloudRecognitionReviewButton");
        var newAttempt = MakeActionButton("Отправить повторно…", "ToolbarButton", "CloudRecognitionNewAttemptButton");
        var stop = MakeActionButton("Отменить запрос", "DangerButton", "CloudRecognitionCancelButton");
        var closeBtn = MakeActionButton("Закрыть", "SegmentButton", "CloudRecognitionCloseButton");
        closeBtn.IsCancel = true;
        closeBtn.Click += (_, _) => window.Close();

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "CloudRecognitionStatusText");

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270), MinWidth = 200 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });

        var list = new ListBox();
        AutomationProperties.SetName(list, "Страницы для отправки");
        AutomationProperties.SetAutomationId(list, "CloudRecognitionPagesList");
        var pagesBorder = new Border { BorderThickness = new Thickness(1), Child = list };
        pagesBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        pagesBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        pagesBorder.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        Grid.SetColumn(pagesBorder, 0);

        var bodySplitter = new GridSplitter
        {
            Width = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        };
        bodySplitter.SetResourceReference(FrameworkElement.StyleProperty, "InspectorSplitter");
        Grid.SetColumn(bodySplitter, 1);

        var preview = new System.Windows.Controls.Image { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
        AutomationProperties.SetName(preview, "Предпросмотр выбранной страницы");
        AutomationProperties.SetAutomationId(preview, "CloudRecognitionPagePreview");
        var previewBorder = new Border { BorderThickness = new Thickness(1), Child = preview };
        previewBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        previewBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        previewBorder.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        Grid.SetColumn(previewBorder, 2);

        body.Children.Add(pagesBorder);
        body.Children.Add(bodySplitter);
        body.Children.Add(previewBorder);
        layout.Children.Add(body);

        window.Content = DialogShell.BuildLayout(
            "Распознать документ",
            $"{Path.GetFileName(path)} · выберите режим и страницы; сохранённый активный профиль действует для запуска.",
            layout,
            [newAttempt, review, stop, closeBtn, run],
            status);

        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? active = null;
        PreparedManualSource? preparedSource = null;
        string workingPath = path;
        string? sourcePreparationError = null;
        CloudPagePlan? plan = null;
        RecognitionResult? result = null;
        bool saved = false;
        int previewVersion = 0;
        bool loadingChoices = false;
        IReadOnlyList<JsonRecognitionStore.SavedManualRecognition> savedResults = [];
        bool loadingResult = true;
        Guid? blockedRepeat = null;
        CloudRecognitionMode? CurrentMode() => (mode.SelectedItem as Mode)?.Cloud;
        RecognizedKind CurrentKind() => (kindHint.SelectedItem as Hint)?.Kind ?? RecognizedKind.Other;
        PageRow[] SelectedPages() => list.Items.Cast<ListBoxItem>().Select(item => (PageRow)item.Tag)
            .Where(row => row.Include.IsChecked == true).ToArray();

        // Предпросмотр и передача должны относиться к одному получателю даже после выключения и повторного включения API.
        CloudProfile? CurrentProfile() => initialApi &&
            settingsStore.Access.IsCurrent(initialSnapshot, AiPurpose.MaterialRecognition) ? initialActive : null;

        Guid OperationId(CloudProfile profile, CloudPagePlan current, int[] pages) =>
            CloudOperationIdentity.Create(profile, profile.Endpoint, current.Source.Sha256, current.Mode,
                CurrentKind(), pages, automatic: false, testing: false);

        RecognitionResult? SavedResult(CloudProfile profile, Guid operationId) =>
            savedResults.FirstOrDefault(item =>
                item.Result.Cloud is { Pending: false, Failure: null } cloud && cloud.OperationId == operationId &&
                cloud.ProfileId == profile.Id && cloud.PromptVersion == CloudRequisiteSchema.PromptVersion &&
                cloud.Output == profile.Output && cloud.MaxOutputTokens == profile.MaxOutputTokens)?.Result;

        void Refresh()
        {
            var profile = CurrentProfile();
            bool api = profile is not null;
            bool remote = CurrentMode() is not null;
            bool ready = remote && api && plan is not null;
            target.Visibility = model.Visibility = remote && api ? Visibility.Visible : Visibility.Collapsed;
            target.IsEnabled = remote && api && active is null;
            if (profile is not null) model.Text = profile.Model;
            body.Visibility = kindHint.Visibility = remote ? Visibility.Visible : Visibility.Collapsed;
            mode.IsEnabled = kindHint.IsEnabled = list.IsEnabled = active is null;
            var pages = SelectedPages();
            int count = pages.Length;
            bool inLimit = count > 0 && count <= (profile?.MaxPages ?? 4);
            bool sourceReady = preparedSource is not null && sourcePreparationError is null;
            run.IsEnabled = !loadingResult && sourceReady && active is null && (!remote || (ready && inLimit));
            Guid? currentId = ready && inLimit ? OperationId(profile!, plan!, pages.Select(row => row.Page.Number).Order().ToArray()) : null;
            bool cached = currentId is { } id && SavedResult(profile!, id) is not null;
            bool repeat = currentId.HasValue && currentId == blockedRepeat;
            newAttempt.Visibility = cached || repeat ? Visibility.Visible : Visibility.Collapsed;
            newAttempt.IsEnabled = run.IsEnabled && (cached || repeat);
            if (repeat && !cached) run.IsEnabled = false;
            stop.IsEnabled = active is not null;
            review.IsEnabled = active is null && result is not null;
            run.Content = cached ? "Открыть результат" : remote ? "Отправить и распознать" : "Распознать";
            if (!remote)
            {
                scope.Text = "Локальная обработка на этом компьютере.";
                return;
            }
            if (!api)
            {
                scope.Text = "Настройки API изменились. Откройте документ заново или выберите локальный OCR.";
                return;
            }
            var activeProfile = profile!;
            string recipient = $"{activeProfile.Name} · {activeProfile.Model}\n{activeProfile.Endpoint}" +
                (activeProfile.Provider == CloudProviderKind.OpenRouter ? " · OpenRouter передаст данные поставщику модели." : "");
            string transfer = CurrentMode() == CloudRecognitionMode.TextAndVision
                ? "Отправляются изображения и доступный локальный текст." : "Отправляются изображения страниц.";
            scope.Text = $"{recipient}\nОтмечено {count} из {plan?.PageCount ?? 0}. {transfer}\n" +
                "Стоимость и ограничения расходов задаёт провайдер ключа." +
                (count > activeProfile.MaxPages ? $" Предел профиля: {activeProfile.MaxPages}." : "");
        }

        void SelectionChanged()
        {
            if (loadingChoices) return;
            Refresh();
        }

        void BuildChoices()
        {
            if (plan is null) return;
            loadingChoices = true;
            try
            {
                list.Items.Clear();
                foreach (var page in plan.Choices(CurrentKind()))
                {
                    string label = $"Страница {page.Number}" + (page.Appendix ? " · приложение" : "") +
                        (page.Suggested ? " · есть реквизиты" : "");
                    var include = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = page.Selected };
                    AutomationProperties.SetName(include, label);
                    var entry = new ListBoxItem { Content = include, Tag = new PageRow(page, include) };
                    void Changed(object sender, RoutedEventArgs args) { list.SelectedItem = entry; SelectionChanged(); }
                    include.Checked += Changed;
                    include.Unchecked += Changed;
                    list.Items.Add(entry);
                }
                list.SelectedIndex = 0;
            }
            finally { loadingChoices = false; }
            SelectionChanged();
        }

        async Task<PreparedManualSource?> EnsurePreparedSourceAsync(CancellationToken token)
        {
            if (preparedSource is not null) return preparedSource;
            try
            {
                status.Text = MaterialAttachmentSourceExtensions.IsImage(path)
                    ? "Подготавливается PDF из изображения…"
                    : "Проверяется PDF-документ…";
                preparedSource = await manualSources.PrepareAsync(path, objectId, materialId, effectivePreparer, token);
                workingPath = preparedSource.WorkingPdfPath;
                sourcePreparationError = null;
                return preparedSource;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            {
                sourcePreparationError = error.Message;
                status.Text = "Не удалось подготовить исходный файл. " + error.Message;
                return null;
            }
        }

        async Task Prepare()
        {
            plan = null;
            preview.Source = null;
            list.Items.Clear();
            status.Text = "";
            SelectionChanged();
            if (CurrentMode() is not { } cloudMode) return;
            if (CurrentProfile() is null) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            active = operation;
            Refresh();
            try
            {
                if (await EnsurePreparedSourceAsync(operation.Token) is null) return;
                status.Text = "Страницы анализируются локально…";
                plan = await Task.Run(() => localCloud.PrepareAsync(workingPath, cloudMode, operation.Token), operation.Token);
                loadingChoices = true;
                kindHint.SelectedItem = hints.Single(item => item.Kind == plan.Kind);
                loadingChoices = false;
                BuildChoices();
                status.Text = string.Join("\n", plan.Warnings.Take(3));
            }
            catch (OperationCanceledException) { status.Text = "Подготовка отменена."; }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            { status.Text = "Не удалось подготовить страницы. " + error.Message; }
            finally { active = null; Refresh(); }
        }

        list.SelectionChanged += async (_, _) =>
        {
            int version = ++previewVersion;
            if (plan is not { } current || list.SelectedItem is not ListBoxItem { Tag: PageRow row }) return;
            try
            {
                await Task.Yield();
                if (version != previewVersion || lifetime.IsCancellationRequested) return;
                var rendered = await Task.Run(() => localCloud.PreviewAsync(current, row.Page.Number, lifetime.Token), lifetime.Token);
                if (version != previewVersion || lifetime.IsCancellationRequested) return;
                using var stream = new MemoryStream(rendered.Jpeg);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                preview.Source = bitmap;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error))
            { if (version == previewVersion) status.Text = "Предпросмотр страницы недоступен."; }
        };
        target.SelectionChanged += (_, _) => SelectionChanged();
        kindHint.SelectionChanged += (_, _) => { if (!loadingChoices) BuildChoices(); };
        mode.SelectionChanged += async (_, _) =>
        {
            if (CurrentMode() is { } chosen) _preferredRemoteMode = chosen;
            await Prepare();
        };
        stop.Click += (_, _) => active?.Cancel();

        async Task ReviewAsync()
        {
            if (result is not { } current || active is not null) return;
            using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            active = check;
            Refresh();
            FileStream? original = null;
            FileStream? working = null;
            bool valid = false;
            try
            {
                original = File.OpenRead(path);
                string sourceHash = Convert.ToHexString(await SHA256.HashDataAsync(original, check.Token));
                bool usesManagedWorkingCopy = preparedSource is not null &&
                    string.Equals(Path.GetFullPath(current.Source.Path), Path.GetFullPath(preparedSource.WorkingPdfPath), StringComparison.OrdinalIgnoreCase);
                bool matchesOriginalPath =
                    string.Equals(Path.GetFullPath(current.Source.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

                bool hashMatches;
                if (usesManagedWorkingCopy && preparedSource is { } prepared)
                {
                    working = File.OpenRead(prepared.WorkingPdfPath);
                    string workingHash = Convert.ToHexString(await SHA256.HashDataAsync(working, check.Token));
                    hashMatches = string.Equals(sourceHash, prepared.SourceSha256, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(workingHash, prepared.PdfSha256, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(workingHash, current.Source.Sha256, StringComparison.OrdinalIgnoreCase) &&
                        (prepared.WasConverted || string.Equals(sourceHash, workingHash, StringComparison.OrdinalIgnoreCase));
                }
                else if (matchesOriginalPath)
                {
                    hashMatches = string.Equals(sourceHash, current.Source.Sha256, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    hashMatches = false;
                }

                valid = !check.IsCancellationRequested && hashMatches &&
                    (materialId is null || ReferenceEquals(data.Catalog.ObjectMaterial(materialId.Value), material));
                if (!valid) status.Text = "Оригинал или карточка изменились. Выберите актуальный документ.";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            { status.Text = "Оригинал недоступен. " + error.Message; }
            finally { active = null; Refresh(); }
            using (original)
            using (working)
            {
                if (valid && RecognitionReviewDialog.Show(window, data, history, images, rules, new([current], "", false),
                    material, preserveOriginal: MaterialAttachmentSourceExtensions.IsPdf(current.Source.Path),
                    lockMaterial: materialId is not null, preparer: effectivePreparer))
                {
                    saved = true;
                    window.Close();
                }
            }
        }
        review.Click += async (_, _) => await ReviewAsync();
        savedChoices.SelectionChanged += (_, _) =>
        {
            if (savedChoices.SelectedItem is SavedRow row) result = row.Result;
            Refresh();
        };
        run.Click += async (_, _) => await RunAsync(forcePaid: false);
        newAttempt.Click += async (_, _) => await RunAsync(forcePaid: true);

        async Task RunAsync(bool forcePaid)
        {
            if (active is not null || loadingResult) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            IDisposable? transport = null;
            bool completed = false;
            try
            {
                CloudApproval? approval = null;
                CloudRecognition cloudForRun = localCloud;
                if (CurrentMode() is not null)
                {
                    if (plan is null) return;
                    var snapshot = initialSnapshot;
                    var profile = CurrentProfile();
                    if (profile is null) return;
                    var selected = SelectedPages().Select(row => row.Page.Number).Order().ToArray();
                    if (selected.Length == 0 || selected.Length > profile.MaxPages) return;
                    var kind = CurrentKind();
                    settingsStore.EnsureModelHasNoSecret(profile);
                    Guid operationId = OperationId(profile, plan, selected);
                    var cached = SavedResult(profile, operationId);
                    if (forcePaid && cached is null && blockedRepeat != operationId) return;
                    if (!forcePaid && cached is not null)
                    {
                        result = cached;
                        status.Text = "Открыт сохранённый результат.";
                        await ReviewAsync();
                        return;
                    }
                    approval = plan.Approve(snapshot, kind, selected, settingsStore.Access,
                        confirmAdditionalCharge: !forcePaid ? null : async (repeat, token) => await window.Dispatcher.InvokeAsync(() =>
                            !token.IsCancellationRequested && MessageBox.Show(window, CloudProfileStore.DescribeRepeat(repeat),
                                "Повтор облачного запроса", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes));
                    if (providers is null)
                    {
                        var http = settingsStore.CreateTransport(snapshot);
                        transport = http;
                        cloudForRun = new CloudRecognition(pdf, images, ocr, CloudProfilesDialog.Providers(http), history);
                    }
                    else
                    {
                        cloudForRun = new CloudRecognition(pdf, images, ocr, providers, history);
                    }
                }
                if (preparedSource is null || !await manualSources.VerifySourceUnchangedAsync(preparedSource, operation.Token))
                {
                    status.Text = "Исходный файл изменился или недоступен. Откройте документ заново.";
                    return;
                }
                active = operation;
                Refresh();
                status.Text = approval is null ? "Выполняется локальный OCR…" : "Ожидается ответ AI…";
                var recognized = await Task.Run(async () =>
                {
                    using var lease = history.TryOwnManualSource(objectId, materialId, workingPath) ??
                        throw new IOException("Этот оригинал уже обрабатывается в другом экземпляре DocSet.");
                    if (approval is not null)
                        return await cloudForRun.ReadAsync(approval, operation.Token, Persist);
                    var localResult = await local.ReadAsync(Guid.NewGuid(), workingPath, new(), operation.Token);
                    if (localResult.Errors.Count == 0) Persist(localResult);
                    return localResult;
                }, operation.Token);
                if (recognized.Errors.Count > 0)
                    status.Text = string.Join("\n", recognized.Errors);
                else
                {
                    result = recognized;
                    status.Text = "Результат готов к проверке.";
                    completed = !operation.IsCancellationRequested;
                }
            }
            catch (OperationCanceledException)
            {
                status.Text = "Запрос отменён. Перед повтором проверьте историю использования провайдера.";
            }
            catch (CloudRequestException error) when (error.RepeatApproval is { } decision)
            {
                blockedRepeat = decision.OperationId;
                status.Text = "Запрос уже мог быть оплачен. Для новой попытки выберите «Отправить повторно».";
            }
            catch (CloudRequestException error) when (error.Failure is CloudFailure.Transport or CloudFailure.Timeout or CloudFailure.AutomaticAttemptExists)
            {
                status.Text = error.Message;
            }
            catch (CloudRequestException error) when (error.Problem is { } problem)
            { status.Text = $"{error.Message} {problem.Stage} · {problem.Code} · {problem.Path}."; }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            { status.Text = error.Message; }
            finally { transport?.Dispose(); active = null; Refresh(); }
            if (completed)
            {
                loadingResult = true;
                Refresh();
                try { await LoadSavedAsync(select: result?.Id); }
                finally { loadingResult = false; Refresh(); }
                if (lifetime.IsCancellationRequested) return;
                await ReviewAsync();
            }
        }
        window.Loaded += async (_, _) =>
        {
            target.SelectedIndex = destinations.Length > 0 ? 0 : -1;
            model.Text = destinations.FirstOrDefault()?.Profile.Model ?? "";
            await EnsurePreparedSourceAsync(lifetime.Token);
            var preferred = initialApi
                ? modes.FindIndex(item => item.Cloud == (_preferredRemoteMode ?? CloudRecognitionMode.DirectVision))
                : modes.FindIndex(item => item.Cloud is null);
            mode.SelectedIndex = preferred >= 0 ? preferred : 0;
            await LoadSavedAsync();
            if (result is not null && sourcePreparationError is null)
                status.Text = "Восстановлен сохранённый результат. Откройте проверку реквизитов.";
            loadingResult = false;
            Refresh();
        };

        async Task LoadSavedAsync(Guid? select = null)
        {
            try
            {
                var token = lifetime.Token;
                var loaded = new List<JsonRecognitionStore.SavedManualRecognition>();
                if (preparedSource is not null)
                    loaded.AddRange(await Task.Run(() => history.ReadManualHistoryAsync(objectId, materialId, workingPath, token), token));
                if (!string.Equals(Path.GetFullPath(workingPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(path))
                {
                    var legacySaved = await Task.Run(() => history.ReadManualHistoryAsync(objectId, materialId, path, token), token);
                    loaded.AddRange(legacySaved);
                }
                if (token.IsCancellationRequested) return;
                savedResults = loaded.OrderByDescending(item => item.SavedAt).ThenBy(item => item.Legacy)
                    .DistinctBy(item => item.Result.Id).ToArray();
                var rows = savedResults.Select(item =>
                {
                    bool legacyImg = MaterialAttachmentSourceExtensions.IsImage(item.Result.Source.Path);
                    string origin = item.Result.Cloud is { } attempt
                        ? $"{attempt.Provider} · {attempt.Model} · {attempt.Mode}"
                        : item.Legacy ? "прежняя запись · модель и режим неизвестны" : "локальный OCR";
                    if (legacyImg) origin += " · прежняя запись (изображение)";
                    return new SavedRow(item.Result, $"{item.SavedAt.ToLocalTime():g} · {origin}");
                }).ToArray();
                savedChoices.ItemsSource = rows;
                savedChoices.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                savedChoices.SelectedItem = rows.FirstOrDefault(item => item.Result.Id == select) ?? rows.FirstOrDefault();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            { status.Text = "Не удалось восстановить результат. " + error.Message; }
        }
        window.Closing += (_, args) =>
        {
            if (active is null) { lifetime.Cancel(); return; }
            active.Cancel();
            args.Cancel = true;
        };
        // Keep commands disabled until the asynchronous source and history load finishes.
        Refresh();
        window.ShowDialog();
        return saved;

        void Persist(RecognitionResult recognized) => history.SaveManualResult(objectId, materialId, recognized);
    }

    private static ComboBox Combo(Panel panel, string name, System.Collections.IEnumerable items, string property, double width)
    {
        var combo = new ComboBox { ItemsSource = items, DisplayMemberPath = property, MinWidth = width, Margin = new Thickness(0, 0, 8, 5) };
        AutomationProperties.SetName(combo, name);
        panel.Children.Add(combo);
        return combo;
    }

    private static Button MakeActionButton(string text, string styleKey, string automationId)
    {
        var button = new Button { Content = text };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }
}
