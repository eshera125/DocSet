using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Documents.Pdf;
using DocSet.Infrastructure.Recognition;
using Microsoft.Win32;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class AiTestingDialog
{
    private sealed record ModeChoice(CloudRecognitionMode Value, string Label);
    private sealed record FormatChoice(CloudOutputFormat Value, string Label);
    private sealed record ProfileChoice(CloudProfile Value, string Label);
    private sealed record HistoryChoice(AiTestCase Test, string Label);
    private sealed record PageChoice(int Number, CheckBox Include);
    private static readonly ModeChoice[] Modes = [new(CloudRecognitionMode.DirectVision, "Direct Vision"),
        new(CloudRecognitionMode.TextAndVision, "OCR + Vision")];
    private static readonly FormatChoice[] Formats = [new(CloudOutputFormat.JsonSchema, "JSON Schema"),
        new(CloudOutputFormat.JsonObject, "JSON Object")];

    public static void Show(Window owner, CloudProfileStore? profiles = null)
    {
        profiles ??= new CloudProfileStore();
        using var http = profiles.CreateTransport();
        var catalog = new OpenRouterCatalog(http, profiles.TestingDirectory);
        var store = new AiTestingStore(profiles.TestingHistoryDirectory, profiles.ReadKnownSecrets);
        var recognition = new CloudRecognition(new LocalPdfText(), new WindowsPageImages(), new TesseractImageOcr(), []);
        var window = DialogShell.CreateWindow(owner, "Тестирование ИИ", 1220, 790, minWidth: 740, minHeight: 500);
        AutomationProperties.SetAutomationId(window, "AiTestingWindow");
        var layout = new DockPanel { LastChildFill = true };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        FileCenterUi.Place(layout, header, Dock.Top);
        var files = Actions(header);
        var open = MakeBtn(files, "Выбрать PDF, JPEG или PNG…", "SegmentButton", "AiTestingOpenFileButton");
        var history = MakeBtn(files, "История…", "ToolbarButton", "AiTestingHistoryButton");
        var settings = MakeBtn(files, "Настройки ИИ…", "ToolbarButton", "AiTestingSettingsButton");
        var document = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 0, 0) };
        files.Children.Add(document);

        var controls = Actions(header);
        var profile = Combo(controls, "Провайдер и профиль", nameof(ProfileChoice.Label), 180);
        var model = new TextBox { MinWidth = 200, MaxLength = 160, Margin = new Thickness(0, 0, 7, 2) };
        model.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        AutomationProperties.SetName(model, "API ID модели");
        controls.Children.Add(model);
        var models = MakeBtn(controls, "Каталог моделей…", "SegmentButton", "AiTestingCatalogButton");
        var saveModel = MakeBtn(controls, "Сохранить модель в профиле", "ToolbarButton", "AiTestingSaveModelButton");
        var mode = Combo(controls, "Режим распознавания", nameof(ModeChoice.Label), 120);
        mode.ItemsSource = Modes;
        mode.SelectedIndex = 0;
        var format = Combo(controls, "Формат ответа", nameof(FormatChoice.Label), 110);

        var actions = Actions(header);
        var check = MakeBtn(actions, "Проверить совместимость", "SegmentButton", "AiTestingCheckCompatButton");
        var connection = MakeBtn(actions, "Проверить соединение с OpenRouter", "ToolbarButton", "AiTestingCheckConnButton");
        var run = MakeBtn(actions, "Распознать…", "PrimaryButton", "AiTestingRunButton");
        var stop = MakeBtn(actions, "Отменить операцию", "DangerButton", "AiTestingStopButton");
        var compatibility = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        compatibility.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        header.Children.Add(compatibility);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        var body = new DockPanel();
        layout.Children.Add(body);
        var left = new DockPanel { Width = 235, Margin = new Thickness(0, 0, 10, 0) };
        FileCenterUi.Place(body, left, Dock.Left);
        var pageSummary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        pageSummary.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        FileCenterUi.Place(left, pageSummary, Dock.Top);
        var list = new ListBox { MinHeight = 100 };
        AutomationProperties.SetName(list, "Страницы оригинала для анализа");
        var preview = new System.Windows.Controls.Image { Height = 180, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(preview, "Предпросмотр страницы");
        FileCenterUi.Place(left, preview, Dock.Bottom);
        left.Children.Add(list);

        var right = new DockPanel();
        body.Children.Add(right);
        var group = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        group.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        FileCenterUi.Place(right, group, Dock.Top);
        var grid = new AiComparisonGrid();
        right.Children.Add(grid.Control);

        var saveReference = new Button { Content = "Сохранить эталон" };
        saveReference.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        var export = new Button { Content = "Экспорт JSON…" };
        export.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        var closeBtn = new Button { Content = "Закрыть", IsCancel = true };
        closeBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        closeBtn.Click += (_, _) => window.Close();

        window.Content = DialogShell.BuildLayout(
            "Тестирование и сравнение моделей ИИ",
            "Проверка маршрутов OpenRouter и сравнительное распознавание страниц документа относительно эталона.",
            layout,
            [saveReference, export, closeBtn],
            status);

        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? active = null;
        CloudPagePlan? documentPlan = null;
        CloudPagePlan? hybridPlan = null;
        AiTestCase? test = null;
        OpenRouterCompatibility? capability = null;
        AiAccessSnapshot displayedPolicy = profiles.Snapshot;
        int previewVersion = 0;

        CloudProfile? CurrentProfile() => (profile.SelectedItem as ProfileChoice)?.Value;
        CloudRecognitionMode CurrentMode() => ((ModeChoice)mode.SelectedItem).Value;
        CloudOutputFormat CurrentFormat() => (format.SelectedItem as FormatChoice)?.Value ?? CurrentProfile()?.Output ?? 0;
        int[] Pages() => list.Items.Cast<ListBoxItem>().Select(item => (PageChoice)item.Tag)
            .Where(item => item.Include.IsChecked == true).Select(item => item.Number).ToArray();
        CloudProfile? Destination() => CurrentProfile() is { } item ? item with { Model = model.Text.Trim(), Output = CurrentFormat() } : null;

        void Refresh()
        {
            bool idle = active is null;
            var target = Destination();
            bool router = target?.Provider == CloudProviderKind.OpenRouter;
            var snapshot = profiles.Snapshot;
            bool hasProfile = displayedPolicy.MatchesRevision(snapshot) && snapshot.Allows(AiPurpose.ModelComparison) && target is not null &&
                snapshot.ProfileId == target.Id && snapshot.Route is not null;
            int[] pages = Pages();
            files.IsEnabled = controls.IsEnabled = list.IsEnabled = grid.Control.IsEnabled = idle;
            check.IsEnabled = idle && hasProfile && router && target!.Model.Length > 0;
            connection.IsEnabled = idle;
            model.IsReadOnly = !router;
            models.Visibility = saveModel.Visibility = router ? Visibility.Visible : Visibility.Collapsed;
            saveModel.IsEnabled = idle && hasProfile && target!.Model.Length > 0 && target.Model != CurrentProfile()?.Model;
            format.IsEnabled = idle && router && format.Items.Count > 1;
            int pageLimit = snapshot.Route?.MaxPages ?? target?.MaxPages ?? 0;
            bool fits = documentPlan is not null && pages.Length > 0 && pageLimit > 0 && pages.Length <= pageLimit;
            run.IsEnabled = idle && hasProfile && fits && target!.Model.Length > 0 &&
                (capability is null || capability.Route(target.Output) is not null);
            stop.IsEnabled = !idle;
            saveReference.IsEnabled = export.IsEnabled = idle && test is not null;
            document.Text = documentPlan is null ? "" : documentPlan.Source.OriginalName;
            pageSummary.Text = documentPlan is null ? "Выберите оригинал для нового запуска." :
                $"Страницы: {(pages.Length == 0 ? "—" : string.Join(", ", pages))} из {documentPlan.PageCount}" +
                (target is not null ? $" · лимит профиля {pageLimit}" : "");
            group.Text = test is null ? "Результаты появятся после запуска. Последующие запуски с теми же страницами добавят колонки." :
                $"{test.DocumentName} · страницы {string.Join(", ", test.Pages)} · промпт {test.PromptVersion}\n" +
                "Введите эталон в таблице. Для номера используйте исходное написание. Точные отличия доступны в подсказке ячейки.";
            if (test is not null && documentPlan is not null && pages.Length > 0 && !test.Pages.SequenceEqual(pages))
                group.Text += "\nСледующий запуск откроет серию для отмеченных страниц.";
            if (target is not null && !hasProfile)
                compatibility.Text = "Настройки API изменились. Откройте настройки и обновите выбор профиля.";
            else if (capability is not null && target is not null)
            {
                compatibility.Text = $"Изображения: {Yes(capability.ImageInput)} · Текстовый ответ: {Yes(capability.TextOutput)} · JSON Object: {Yes(capability.JsonObject)} · " +
                    $"JSON Schema: {Yes(capability.JsonSchema)} · ZDR-маршрут: {Yes(capability.PolicyRoute)}\n" + capability.Explanation(target.Output);
            }
            else
            {
                compatibility.Text = !snapshot.Allows(AiPurpose.ModelComparison)
                    ? "Активируйте профиль: выберите «Использовать API» и сохраните активный профиль в настройках. История доступна локально." :
                    target is null ? "Активный профиль ИИ с API-ключом не найден." :
                    router ? "Совместимость OpenRouter проверяется по маршрутам. Проверка не отправляет документ." :
                    "Формат и доступ к модели заданы в активном профиле. Совместимость этого API подтверждается ответом модели.";
            }
        }

        void Display(AiTestCase? next)
        {
            test = next;
            grid.Render(test);
            Refresh();
        }

        void StoreReference()
        {
            if (test is null) return;
            var values = grid.ReadReference();
            if (values.Count == test.Reference.Count && values.All(entry => test.Reference.GetValueOrDefault(entry.Key) == entry.Value)) return;
            store.SaveReference(test, values);
            Display(test with { Reference = values });
        }

        void LoadProfiles(Guid? selected = null)
        {
            var state = profiles.ReadState();
            var snapshot = state.Snapshot;
            displayedPolicy = snapshot;
            var activeProfile = snapshot.Allows(AiPurpose.ModelComparison) && snapshot.ProfileId is { } activeId
                ? state.Settings.Profiles?.SingleOrDefault(item => item.Id == activeId && item.Enabled)
                : null;
            var choices = activeProfile is null
                ? Array.Empty<ProfileChoice>()
                : new[] { new ProfileChoice(activeProfile, $"{activeProfile.Name} · {activeProfile.Provider} · {activeProfile.Model} · активный") };
            profile.ItemsSource = choices;
            profile.SelectedItem = choices.FirstOrDefault(item => item.Value.Id == selected) ?? choices.FirstOrDefault();
            if (profile.SelectedItem is ProfileChoice picked) model.Text = picked.Value.Model;
            Refresh();
        }

        void RecheckFormat(CloudOutputFormat requested)
        {
            var options = Formats.Where(item => item.Value == requested || capability?.Route(item.Value) is not null).ToArray();
            format.ItemsSource = options;
            format.SelectedItem = options.Single(item => item.Value == requested);
        }

        void ResetModel()
        {
            capability = null;
            RecheckFormat(CurrentProfile()?.Output ?? 0);
            Refresh();
        }

        async Task Busy(string message, Func<CancellationToken, Task> action)
        {
            if (active is not null) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            active = operation;
            status.Text = message;
            Refresh();
            try { await action(operation.Token); }
            catch (OperationCanceledException) { status.Text = "Операция отменена."; }
            catch (CloudRequestException error) { status.Text = error.Message; }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            { status.Text = error is InvalidOperationException or InvalidDataException ? error.Message : "Не удалось открыть файл, настройки или историю AI."; }
            finally { active = null; Refresh(); }
        }

        void BuildPages(IReadOnlyList<int> selected)
        {
            list.Items.Clear();
            preview.Source = null;
            previewVersion++;
            if (documentPlan is null) return;
            foreach (var page in documentPlan.Choices(documentPlan.Kind))
            {
                string label = $"Страница {page.Number}" + (page.Appendix ? " · приложение" : "");
                var include = new CheckBox { Content = label, IsChecked = selected.Contains(page.Number) };
                var row = new ListBoxItem { Content = include, Tag = new PageChoice(page.Number, include) };
                void Changed(object sender, RoutedEventArgs args) { list.SelectedItem = row; Refresh(); }
                include.Checked += Changed;
                include.Unchecked += Changed;
                list.Items.Add(row);
            }
            list.SelectedIndex = selected.Count == 0 ? 0 : selected[0] - 1;
        }

        open.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog { Title = "Оригинал для тестирования", Filter = "PDF, JPEG и PNG|*.pdf;*.jpg;*.jpeg;*.png" };
            if (picker.ShowDialog(window) != true) return;
            await Busy("Чтение оригинала и списка страниц…", async token =>
            {
                StoreReference();
                var prepared = await Task.Run(() => recognition.PrepareAsync(picker.FileName, CloudRecognitionMode.DirectVision, token), token);
                bool existing = test?.Matches(prepared, test.Pages) == true;
                documentPlan = prepared;
                hybridPlan = null;
                BuildPages(existing ? test!.Pages : [1]);
                Display(existing ? test : AiTestCase.Create(prepared, [1]));
                status.Text = "Отметьте страницы, затем выберите профиль и модель.";
            });
        };
        list.SelectionChanged += async (_, _) =>
        {
            int version = ++previewVersion;
            if (documentPlan is not { } plan || list.SelectedItem is not ListBoxItem { Tag: PageChoice page }) return;
            try
            {
                var image = await Task.Run(() => recognition.PreviewAsync(plan, page.Number, lifetime.Token), lifetime.Token);
                if (version != previewVersion || lifetime.IsCancellationRequested) return;
                using var stream = new MemoryStream(image.Jpeg);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                preview.Source = bitmap;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileCenterUi.IsOperationError(error))
            { if (version == previewVersion && !lifetime.IsCancellationRequested) preview.Source = null; }
        };

        settings.Click += (_, _) =>
        {
            var selected = CurrentProfile()?.Id;
            SettingsCenterWindow.Show(window, null, new SettingsCenterActions(
                () => (System.Windows.Application.Current as App)?.ApplyAppearance(),
                () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }),
                SettingsSection.Recognition, profiles);
            try { LoadProfiles(selected); }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { status.Text = "Не удалось прочитать профили ИИ."; }
        };
        profile.SelectionChanged += (_, _) => { model.Text = CurrentProfile()?.Model ?? ""; ResetModel(); };
        model.TextChanged += (_, _) => ResetModel();
        format.SelectionChanged += (_, _) => Refresh();
        models.Click += (_, _) =>
        {
            if (CurrentProfile() is null) return;
            if (OpenRouterModelPicker.Show(window, catalog, store, model.Text) is { } chosen)
            {
                model.Text = chosen.Id;
                status.Text = chosen.Name;
            }
            model.Focus();
        };
        saveModel.Click += async (_, _) => await Busy("Сохранение модели…", _ =>
        {
            var chosen = Destination()!;
            var fresh = profiles.ReadSettings();
            if (fresh.Profiles?.SingleOrDefault(item => item.Id == chosen.Id) is not { } stored || stored != CurrentProfile())
                throw new InvalidOperationException("Профиль изменился. Откройте настройки AI и заново выберите модель.");
            var changed = stored with { Model = chosen.Model, CheckedAt = null, CheckStatus = null };
            profiles.SavePolicy(fresh with { Profiles = fresh.Profiles.Select(item => item.Id == chosen.Id ? changed : item).ToArray() },
                expectedPolicyRevision: displayedPolicy.PolicyRevision);
            LoadProfiles(chosen.Id);
            status.Text = "Точный API ID сохранён в профиле.";
            return Task.CompletedTask;
        });

        async Task<OpenRouterRoute?> Verify(CloudProfile target, AiAccessSnapshot snapshot, CancellationToken token)
        {
            capability = null;
            RecheckFormat(target.Output);
            var endpoint = CloudEndpoints.Validate(target);
            if (!displayedPolicy.MatchesRevision(snapshot) || !profiles.Access.IsCurrent(snapshot, AiPurpose.ModelComparison) ||
                snapshot.ProfileId != target.Id ||
                snapshot.Route is not { } route || route.Provider != target.Provider ||
                !string.Equals(endpoint.AbsoluteUri.TrimEnd('/'), route.NormalizedEndpoint.TrimEnd('/'), StringComparison.Ordinal))
                throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
            profiles.EnsureModelHasNoSecret(target);
            if (!profiles.HasKey(target.Id)) throw new CloudRequestException(CloudFailure.MissingKey);
            if (target.Provider != CloudProviderKind.OpenRouter) return null;
            try
            {
                using var routeHttp = profiles.CreateTransport(snapshot, AiPurpose.ModelComparison);
                var verifyCatalog = new OpenRouterCatalog(routeHttp, profiles.TestingDirectory);
                capability = await verifyCatalog.CheckAsync(target, token);
                if (!profiles.Access.IsCurrent(snapshot, AiPurpose.ModelComparison))
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
            }
            catch (CloudRequestException error) when (error.Failure is CloudFailure.Transport or CloudFailure.Timeout)
            { throw new InvalidOperationException("Проверка маршрутов OpenRouter недоступна. Воспользуйтесь проверкой соединения с OpenRouter."); }
            RecheckFormat(target.Output);
            Refresh();
            status.Text = capability.Explanation(target.Output);
            return capability.Route(target.Output);
        }

        check.Click += async (_, _) => await Busy("Проверка доступных маршрутов OpenRouter…", async token =>
        {
            var snapshot = profiles.Snapshot;
            await Verify(Destination()!, snapshot, token);
        });
        connection.Click += async (_, _) => await Busy("Проверка соединения с OpenRouter…", async token =>
        { status.Text = await http.CheckOpenRouterConnectionAsync(token); });
        run.Click += async (_, _) =>
        {
            if (Destination() is not { } target || documentPlan is not { } plan) return;
            int[] selected = Pages();
            var currentMode = CurrentMode();
            await Busy("Подготовка проверки модели…", async token =>
            {
                var snapshot = profiles.Snapshot;
                if (!displayedPolicy.MatchesRevision(snapshot) || !snapshot.Allows(AiPurpose.ModelComparison) || snapshot.ProfileId != target.Id ||
                    snapshot.Route is not { } route)
                {
                    status.Text = "Активный профиль API недоступен. Сохраните профиль в настройках.";
                    return;
                }
                StoreReference();
                var checkedRoute = await Verify(target, snapshot, token);
                if (target.Provider == CloudProviderKind.OpenRouter && checkedRoute is null) return;
                if (!profiles.Access.IsCurrent(snapshot, AiPurpose.ModelComparison))
                    throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
                if (currentMode == CloudRecognitionMode.TextAndVision)
                {
                    status.Text = "Чтение локального текста и OCR…";
                    plan = hybridPlan ??= await Task.Run(() => recognition.PrepareAsync(plan.Source.Path, currentMode, token), token);
                    if (documentPlan.Source.Sha256 != plan.Source.Sha256)
                    {
                        hybridPlan = null;
                        throw new InvalidDataException("Исходный файл изменился. Заново выберите оригинал.");
                    }
                }
                var comparison = test?.Matches(plan, selected) == true ? test :
                    store.ReadHistory().Cases.FirstOrDefault(saved => saved.Matches(plan, selected)) ?? AiTestCase.Create(plan, selected);
                Display(comparison);
                status.Text = "Ожидается ответ выбранной модели…";
                AiTestRun? result;
                async Task<bool> ConfirmRepeat(CloudRepeatApproval repeat, CancellationToken pending) =>
                    await window.Dispatcher.InvokeAsync(() => !pending.IsCancellationRequested &&
                        MessageBox.Show(window, CloudProfileStore.DescribeRepeat(repeat),
                            "Повтор AI-теста", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
                using var inference = profiles.CreateTransport(snapshot, AiPurpose.ModelComparison);
                var runner = new AiTestRunner(new CloudRecognition(new LocalPdfText(), new WindowsPageImages(),
                    new TesseractImageOcr(), CloudProfilesDialog.Providers(inference)), store);
                string? modelOverride = target.Model.Length > 0 && target.Model != route.Model ? target.Model : null;
                var output = CurrentFormat();
                CloudOutputFormat? outputOverride = output != route.OutputFormat ? output : null;
                try
                {
                    result = await Task.Run(() => runner.RunAsync(comparison, plan, snapshot, profiles.Access, token,
                        modelOverride: modelOverride, route: checkedRoute, outputOverride: outputOverride,
                        confirmAdditionalCharge: ConfirmRepeat), token);
                }
                finally
                {
                    if (store.ReadCase(comparison.Id, out _) is { } latest) Display(latest);
                }
                status.Text = result is null ? "Отправка отменена." : result.Error ?? "Результат добавлен в сравнение и историю.";
            });
        };

        history.Click += async (_, _) => await Busy("Чтение локальной истории…", async token =>
        {
            StoreReference();
            var reports = await Task.Run(() => { profiles.RemoveExpiredDetails(); return store.ReadHistory(); }, token);
            if (PickHistory(window, reports) is { } chosen)
            {
                documentPlan = hybridPlan = null;
                BuildPages([]);
                Display(chosen);
                status.Text = "Открыта сохранённая серия. Чтобы продолжить, выберите оригинал этой серии.";
            }
            else status.Text = reports.Cases.Count == 0 ? "Сохранённых серий пока нет." : "";
            if (reports.UnreadableFiles > 0) status.Text += $" Не удалось прочитать файлов истории: {reports.UnreadableFiles}.";
        });
        saveReference.Click += async (_, _) => await Busy("Сохранение эталона…", _ =>
        {
            StoreReference();
            status.Text = "Эталон сохранён.";
            return Task.CompletedTask;
        });
        export.Click += async (_, _) => await Busy("Экспорт сравнения…", _ =>
        {
            StoreReference();
            var picker = new SaveFileDialog { Title = "Экспорт сравнительного отчёта", Filter = "Отчёт JSON|*.json", DefaultExt = ".json",
                AddExtension = true, OverwritePrompt = false, FileName = $"DocSet-AI-{DateTime.Now:yyyyMMdd-HHmmss}.json" };
            if (picker.ShowDialog(window) == true)
            {
                if (File.Exists(picker.FileName)) status.Text = "Файл уже существует. Выберите другое имя отчёта.";
                else
                {
                    var choice = MessageBox.Show(window,
                        "Включить название документа, распознанные реквизиты и эталоны? Эти данные могут содержать персональные сведения. Выберите «Нет» для технического отчёта.",
                        "Состав отчёта", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                    if (choice == MessageBoxResult.Cancel) return Task.CompletedTask;
                    AiTestingStore.Export(picker.FileName, test!, choice == MessageBoxResult.Yes, profiles.ReadKnownSecrets());
                    status.Text = "Сравнительный отчёт сохранён.";
                }
            }
            else status.Text = "Экспорт отменён.";
            return Task.CompletedTask;
        });
        stop.Click += (_, _) => active?.Cancel();
        window.Closing += (_, args) =>
        {
            if (active is not null) { active.Cancel(); args.Cancel = true; return; }
            try { StoreReference(); }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
            {
                args.Cancel = MessageBox.Show(window, "Не удалось сохранить эталон. Закрыть окно?", "Тестирование AI",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
            }
            if (!args.Cancel) lifetime.Cancel();
        };
        try { LoadProfiles(); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { status.Text = "Не удалось прочитать профили AI."; }
        Refresh();
        window.ShowDialog();
    }

    private static AiTestCase? PickHistory(Window owner, AiTestHistory history)
    {
        if (history.Cases.Count == 0) return null;
        var window = DialogShell.CreateWindow(owner, "История тестирования ИИ", 720, 460, minWidth: 480, minHeight: 320);
        var runs = new ListBox { DisplayMemberPath = nameof(HistoryChoice.Label), ItemsSource = history.Cases.Select(test =>
            new HistoryChoice(test, $"{(test.Runs.LastOrDefault()?.At ?? test.At).ToLocalTime():g} · {test.DocumentName} · " +
                $"стр. {string.Join(", ", test.Pages)} · запросов {test.Runs.Count}")).ToArray(), SelectedIndex = 0 };
        AutomationProperties.SetName(runs, "Сохранённые серии тестирования AI");
        void Open() { if (runs.SelectedItem is HistoryChoice) window.DialogResult = true; }
        var openBtn = new Button { Content = "Открыть серию", IsDefault = true };
        openBtn.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        openBtn.Click += (_, _) => Open();
        var closeBtn = new Button { Content = "Закрыть", IsCancel = true };
        closeBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        closeBtn.Click += (_, _) => window.Close();
        runs.MouseDoubleClick += (_, _) => Open();
        window.Content = DialogShell.BuildLayout(
            "История тестирования ИИ",
            "Выберите сохранённую серию для просмотра таблицы сравнения и эталонов.",
            runs,
            [closeBtn, openBtn]);
        return window.ShowDialog() == true ? ((HistoryChoice)runs.SelectedItem).Test : null;
    }

    private static Button MakeBtn(Panel parent, string text, string styleKey, string automationId)
    {
        var btn = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) };
        btn.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        AutomationProperties.SetAutomationId(btn, automationId);
        parent.Children.Add(btn);
        return btn;
    }

    private static string Yes(bool value) => value ? "да" : "нет";

    private static WrapPanel Actions(Panel panel)
    {
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        panel.Children.Add(actions);
        return actions;
    }

    private static ComboBox Combo(Panel panel, string name, string property, double width)
    {
        var combo = new ComboBox { DisplayMemberPath = property, MinWidth = width, MaxWidth = 340, Margin = new Thickness(0, 0, 7, 2) };
        AutomationProperties.SetName(combo, name);
        panel.Children.Add(combo);
        return combo;
    }
}
