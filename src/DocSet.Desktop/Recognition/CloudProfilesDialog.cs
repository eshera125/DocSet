using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using DocSet.Application.Objects;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Infrastructure.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class CloudProfilesDialog
{
    private sealed record Template(string Label, CloudProviderKind Provider, string Endpoint, CloudOutputFormat Output,
        CloudTokenParameter Tokens, bool? Thinking = null);

    private static readonly Template[] Templates =
    [
        new("OpenRouter", CloudProviderKind.OpenRouter, CloudEndpoints.OpenRouter, CloudOutputFormat.JsonSchema, CloudTokenParameter.MaxTokens),
        new("OpenAI", CloudProviderKind.OpenAiCompatible, CloudEndpoints.OpenAi, CloudOutputFormat.JsonSchema, CloudTokenParameter.MaxCompletionTokens),
        new("Gemini API", CloudProviderKind.Gemini, CloudEndpoints.Gemini, CloudOutputFormat.JsonSchema, CloudTokenParameter.MaxCompletionTokens),
        new("Alibaba Cloud Qwen", CloudProviderKind.OpenAiCompatible, "https://dashscope-intl.aliyuncs.com/compatible-mode/v1",
            CloudOutputFormat.JsonObject, CloudTokenParameter.MaxTokens, false),
        new("Другой OpenAI-compatible", CloudProviderKind.OpenAiCompatible, "", CloudOutputFormat.JsonObject, CloudTokenParameter.MaxTokens)
    ];

    public static ICloudVisionProvider[] Providers(CloudVisionHttp http) =>
        [new OpenRouterVisionProvider(http), new OpenAiCompatibleVisionProvider(http), new GeminiVisionProvider(http)];

    public static bool IsSettingsError(Exception error) => FileCenterUi.IsOperationError(error) ||
        error is CloudRequestException or CryptographicException or InvalidDataException;

    public static void Show(Window owner, CloudProfileStore? profileStore = null, ObjectSession? session = null)
    {
        var store = profileStore ?? new CloudProfileStore();
        CloudSettings settings;
        Guid policyRevision;
        try
        {
            var initialState = store.ReadState();
            settings = initialState.Settings;
            policyRevision = initialState.Snapshot.PolicyRevision;
        }
        catch (Exception error) when (IsSettingsError(error))
        {
            MessageBox.Show(owner, "Не удалось прочитать настройки AI.", "DocSet", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var window = FileCenterUi.Window(owner, "AI · Дополнительно", 820, 490);
        var panel = new DockPanel { Margin = new Thickness(14) };
        var header = new StackPanel();
        FileCenterUi.Place(panel, header, Dock.Top);
        var policy = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(policy);
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        FileCenterUi.Place(panel, footer, Dock.Bottom);
        var actions = new WrapPanel();
        footer.Children.Add(actions);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var profiles = new ListBox { DisplayMemberPath = nameof(ProfileRow.Label) };
        AutomationProperties.SetName(profiles, "Профили AI");
        panel.Children.Add(profiles);
        window.Content = panel;
        using var lifetime = new CancellationTokenSource();
        bool testing = false;
        window.Closing += (_, args) =>
        {
            if (!testing) return;
            args.Cancel = true;
            lifetime.Cancel();
        };

        void Refresh(Guid? selected = null)
        {
            var state = store.ReadState();
            settings = state.Settings;
            policyRevision = state.Snapshot.PolicyRevision;
            var snapshot = state.Snapshot;
            policy.Text = state.MigrationNotice ?? (snapshot.Allows(AiPurpose.MaterialRecognition)
                ? $"Режим — Использовать API. Активный профиль — {snapshot.ProfileName ?? snapshot.ProfileId?.ToString("N") ?? "—"}. " +
                  "Стоимость и ограничения расходов задаёт провайдер ключа."
                : snapshot.UnavailableDetail ?? "Режим — Только локально. Ключи и история сохранены.");
            var rows = (settings.Profiles ?? []).Select(profile => new ProfileRow(profile, Label(profile, settings, store))).ToArray();
            profiles.ItemsSource = rows;
            profiles.SelectedItem = rows.FirstOrDefault(row => row.Profile.Id == selected) ?? rows.FirstOrDefault();
        }

        bool Save(CloudSettings updated, IReadOnlyDictionary<Guid, string?>? keys = null, Guid? selected = null,
            Guid? activateProfileId = null, string successMessage = "Настройки сохранены.")
        {
            try
            {
                store.SavePolicy(updated, keys, policyRevision, activateProfileId);
                Refresh(selected);
                status.Text = successMessage;
                return true;
            }
            catch (Exception error) when (IsSettingsError(error))
            {
                status.Text = error is CloudRequestException or InvalidOperationException
                    ? error.Message : "Не удалось сохранить настройки или ключ.";
            }
            return false;
        }

        CloudProfile? Selected() => (profiles.SelectedItem as ProfileRow)?.Profile;
        bool Replace(CloudProfile profile, IReadOnlyDictionary<Guid, string?>? keys = null, bool activate = false)
        {
            var updated = (settings.Profiles ?? []).ToList();
            int index = updated.FindIndex(item => item.Id == profile.Id);
            if (index >= 0) updated[index] = profile;
            else updated.Add(profile);
            bool activating = activate && profile.Enabled;
            return Save(settings with
            {
                Profiles = updated.ToArray(),
                Primary = profile.Enabled ? settings.Primary ?? profile.Id : settings.Primary == profile.Id ? null : settings.Primary,
                Reserve = !profile.Enabled && settings.Reserve == profile.Id ? null : settings.Reserve
            }, keys, profile.Id, activating ? profile.Id : null,
                activating ? "Профиль сохранён и активирован для всех функций ИИ." : "Настройки сохранены.");
        }
        void Edit(CloudProfile? profile)
        {
            if (EditProfile(window, store, profile) is not { } edit) return;
            var keys = new Dictionary<Guid, string?>();
            if (edit.RemoveKey || edit.Key is not null) keys.Add(edit.Profile.Id, edit.Key);
            Replace(edit.Profile, keys, edit.Activate);
        }

        FileCenterUi.Button(actions, "Режим обработки…", (_, _) =>
        {
            var selected = Selected()?.Id;
            AutomaticRecognitionSettings.Show(window, store, allowOpeningProfiles: false);
            Refresh(selected);
        });
        FileCenterUi.Button(actions, "Добавить…", (_, _) => Edit(null));
        FileCenterUi.Button(actions, "Изменить…", (_, _) => { if (Selected() is { } profile) Edit(profile); });
        FileCenterUi.Button(actions, "История расходов…", (_, _) =>
        {
            if (Selected() is { } profile) CloudBudgetDialog.Show(window, store, profile);
        });
        FileCenterUi.Button(actions, "Данные AI…", (_, _) =>
        {
            var privacy = FileCenterUi.Window(window, "Хранение данных AI", 500, 300);
            var content = new StackPanel { Margin = new Thickness(14) };
            privacy.Content = content;
            var storage = new AiTestingStore(store.TestingHistoryDirectory, store.ReadKnownSecrets);
            var ocr = session is null ? null : new JsonRecognitionStore(Path.Combine(session.Location.Folder, ".docset", "recognition"));
            string cleanupReport = "";
            var days = Number(store.RetentionDays);
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
            content.Children.Add(new TextBlock { Text = "Срок хранения подробностей OCR и AI-тестов в днях (1–365)" });
            content.Children.Add(days);
            content.Children.Add(info);
            FileCenterUi.Button(content, "Сохранить срок и удалить просроченные", (_, _) => Update(() =>
            {
                if (!int.TryParse(days.Text, out int value)) throw new ArgumentException("Введите срок в днях.");
                store.RetentionDays = value;
                Expire();
            }));
            FileCenterUi.Button(content, "Очистить подробные данные…", (_, _) =>
            {
                if (MessageBox.Show(privacy, "Удалить диагностические ответы, подробности завершённых AI-тестов и полный текст OCR проверенных импортов? Реквизиты и история операций сохранятся.",
                    "Очистка данных AI", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                Update(() => { store.ClearDiagnosticResponses(); storage.Cleanup(null); CleanOcr(null); });
            });
            Update(Expire);
            privacy.ShowDialog();

            void Expire()
            {
                store.RemoveExpiredDetails();
                CleanOcr(DateTimeOffset.UtcNow.AddDays(-store.RetentionDays));
            }

            void CleanOcr(DateTimeOffset? cutoff)
            {
                if (ocr is null || session is null) return;
                var outcome = ocr.CleanupDetails(cutoff, CommittedRecognitionDocuments(session));
                cleanupReport = $" Обновлено OCR-записей: {outcome.Compacted}, отложено: {outcome.Deferred}, " +
                    $"ошибок: {outcome.Failed}, освобождено {outcome.RemovedBytes:N0} байт.";
            }

            void Update(Action action)
            {
                string errorMessage = "";
                try { action(); }
                catch (Exception error) when (IsSettingsError(error) || error is ArgumentException)
                { errorMessage = "Очистка могла выполниться частично. "; }
                try
                {
                    string objectSize = ocr is null ? "Откройте объект для очистки OCR." : $"Записи OCR объекта: {ocr.DetailedBytes():N0} байт.";
                    info.Text = errorMessage + $"{objectSize} Подробности AI-тестов: {storage.DetailedBytes():N0} байт. " +
                        $"Диагностические ответы: {store.DiagnosticBytes():N0} байт (до 7 дней).{cleanupReport}";
                }
                catch (Exception error) when (IsSettingsError(error))
                { info.Text = errorMessage + "Оставшийся объём данных временно недоступен."; }
            }

        });
        FileCenterUi.Button(actions, "Основной", (_, _) =>
        {
            if (Selected() is not { Enabled: true } profile) return;
            var updated = settings with
            {
                Primary = profile.Id,
                Reserve = settings.Reserve == profile.Id ? null : settings.Reserve
            };
            var snapshot = store.Snapshot;
            if (snapshot.Allows(AiPurpose.MaterialRecognition) && snapshot.ProfileId != profile.Id)
                Save(updated, selected: profile.Id, activateProfileId: profile.Id,
                    successMessage: "Профиль активирован для всех функций ИИ.");
            else
                Save(updated, selected: profile.Id);
        });
        FileCenterUi.Button(actions, "Резервный", (_, _) =>
        {
            if (Selected() is { Enabled: true } profile && settings.Primary != profile.Id)
                Save(settings with { Reserve = profile.Id }, selected: profile.Id);
        });
        FileCenterUi.Button(actions, "Без резерва", (_, _) => Save(settings with { Reserve = null }, selected: Selected()?.Id));
        FileCenterUi.Button(actions, "Удалить…", (_, _) =>
        {
            if (Selected() is not { } profile ||
                MessageBox.Show(window, "Удалить профиль и сохранённый ключ?", "AI", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            Save(settings with
            {
                Profiles = (settings.Profiles ?? []).Where(item => item.Id != profile.Id).ToArray(),
                Primary = settings.Primary == profile.Id ? null : settings.Primary,
                Reserve = settings.Reserve == profile.Id ? null : settings.Reserve
            });
        });
        FileCenterUi.Button(actions, "Проверить на образце…", async (_, _) =>
        {
            if (Selected() is not { Enabled: true } profile || testing) return;
            var snapshot = store.Snapshot;
            if (snapshot.PolicyRevision != policyRevision || !snapshot.Allows(AiPurpose.ProfileVerification) || snapshot.ProfileId != profile.Id)
            {
                status.Text = "Выберите «Использовать API» и сохраните этот профиль как активный для проверки.";
                return;
            }
            testing = true;
            panel.IsEnabled = false;
            status.Text = "Проверяется доступ к модели и формат ответа…";
            string result;
            try
            {
                Func<CloudRepeatApproval, CancellationToken, Task<bool>> confirm = async (repeat, token) =>
                    await window.Dispatcher.InvokeAsync(() => !token.IsCancellationRequested &&
                        MessageBox.Show(window, CloudProfileStore.DescribeRepeat(repeat),
                            "Повтор проверки модели", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
                result = await ProfileVerification.RunAsync(store, profile, snapshot, confirm, lifetime.Token);
            }
            catch (OperationCanceledException) { result = "Проверка отменена."; }
            catch (Exception error) when (IsSettingsError(error))
            { result = error is CloudRequestException ? error.Message : "Не удалось проверить профиль."; }
            finally { testing = false; panel.IsEnabled = true; }
            if (lifetime.IsCancellationRequested) { window.Close(); return; }
            if (Replace(profile with { CheckedAt = DateTimeOffset.UtcNow, CheckStatus = result }))
                status.Text = result;
        });
        Refresh();
        window.ShowDialog();
    }

    internal static IReadOnlyDictionary<Guid, string> CommittedRecognitionDocuments(ObjectSession session) =>
        session.Repository.LoadCatalog().ObjectMaterials.SelectMany(material => material.Documents)
            .Where(document => !string.IsNullOrEmpty(document.FileHash))
            .ToDictionary(document => document.Id, document => document.FileHash!);

    private sealed record ProfileRow(CloudProfile Profile, string Label);

    internal static string ProfileLabel(CloudProfile profile, CloudSettings settings, CloudProfileStore store) =>
        Label(profile, settings, store);

    private static string Label(CloudProfile profile, CloudSettings settings, CloudProfileStore store)
    {
        var snapshot = store.Snapshot;
        string role = snapshot.CanUseApi && snapshot.ProfileId == profile.Id ? " · активный для API"
            : settings.Primary == profile.Id ? " · основной" : settings.Reserve == profile.Id ? " · резервный вручную" : "";
        string state = !profile.Enabled ? "отключён" : store.HasKey(profile.Id) ? "ключ сохранён" : "требуется ключ";
        return $"{profile.Name} · {profile.Model}{role} · {state}" +
            (profile.CheckedAt is { } date ? $" · {date.ToLocalTime():dd.MM HH:mm} {profile.CheckStatus}" : "");
    }

    internal sealed record ProfileEdit(CloudProfile Profile, string? Key, bool RemoveKey, bool Activate = false);

    internal static ProfileEdit? EditProfile(Window owner, CloudProfileStore store, CloudProfile? profile)
    {
        string heading = profile is null ? "Новый профиль ИИ" : "Профиль ИИ";
        var window = DialogShell.CreateWindow(owner, heading, 640, 720, minWidth: 460, minHeight: 420);
        AutomationProperties.SetAutomationId(window, "CloudProfileEditorWindow");
        var panel = new StackPanel();
        var template = new ComboBox { ItemsSource = Templates, DisplayMemberPath = nameof(Template.Label) };
        AutomationProperties.SetAutomationId(template, "CloudProfileProviderCombo");
        var name = new TextBox { Text = profile?.Name ?? "", MaxLength = 100 };
        AutomationProperties.SetAutomationId(name, "CloudProfileNameBox");
        var endpoint = new TextBox { Text = profile?.Endpoint ?? "", MaxLength = 512 };
        AutomationProperties.SetAutomationId(endpoint, "CloudProfileEndpointBox");
        var model = new TextBox { Text = profile?.Model ?? "", MaxLength = 160 };
        AutomationProperties.SetAutomationId(model, "CloudProfileModelBox");
        var modelControls = new DockPanel();
        var pickerActions = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
        FileCenterUi.Place(modelControls, pickerActions, Dock.Right);
        var catalogButton = new Button { Content = "Каталог моделей…" };
        catalogButton.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        AutomationProperties.SetAutomationId(catalogButton, "CloudProfileOpenRouterCatalogButton");
        pickerActions.Children.Add(catalogButton);
        modelControls.Children.Add(model);
        var key = new PasswordBox { MaxLength = 2048 };
        AutomationProperties.SetAutomationId(key, "CloudProfileApiKeyBox");
        var output = new ComboBox { ItemsSource = new[] { "JSON Schema", "JSON Object" }, SelectedIndex = (int)(profile?.Output ?? 0) };
        var tokens = new ComboBox { ItemsSource = new[] { "max_tokens", "max_completion_tokens" }, SelectedIndex = (int)(profile?.TokenParameter ?? CloudTokenParameter.MaxTokens) };
        var thinking = new ComboBox { ItemsSource = new[] { "По умолчанию API", "Выключить", "Включить" },
            SelectedIndex = profile?.EnableThinking == true ? 2 : profile?.EnableThinking == false ? 1 : 0 };
        var pages = Number(profile?.MaxPages ?? 4);
        var size = Number(profile?.MaxRequestMiB ?? 12);
        var outputLimit = Number(profile?.MaxOutputTokens ?? 2048);
        var enabled = new CheckBox { Content = "Профиль включён", IsChecked = profile?.Enabled ?? true, Margin = new Thickness(0, 8, 0, 2) };
        var removeKey = new CheckBox { Content = "Удалить сохранённый ключ", Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible, Margin = new Thickness(0, 4, 0, 2) };

        void Add(Panel target, string label, FrameworkElement input)
        {
            var prompt = new Label { Content = label, Target = input, Padding = new Thickness(0), Margin = new Thickness(0, 6, 0, 2) };
            prompt.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            target.Children.Add(prompt);
            target.Children.Add(input);
            AutomationProperties.SetLabeledBy(input, prompt);
        }
        Add(panel, "Провайдер", template);
        Add(panel, "Название профиля", name);
        Add(panel, "Базовый HTTPS-адрес API", endpoint);
        Add(panel, "Идентификатор Vision-модели", modelControls);
        AutomationProperties.SetName(model, "Идентификатор Vision-модели");
        Add(panel, "API-ключ (пустое поле сохраняет текущий ключ для прежнего адреса)", key);
        panel.Children.Add(removeKey);
        panel.Children.Add(enabled);
        panel.Children.Add(new TextBlock
        {
            Text = "Активный профиль используется во всех функциях ИИ. Провайдер получает изображения выбранных страниц и доступный текст. Стоимость и лимиты расходов задаёт провайдер.",
            TextWrapping = TextWrapping.Wrap,
        });

        var technicalStack = new StackPanel();
        Add(technicalStack, "Формат ответа (входные страницы передаются как JPEG)", output);
        Add(technicalStack, "Параметр лимита ответа", tokens);
        Add(technicalStack, "Режим reasoning (только для совместимых API)", thinking);
        Add(technicalStack, $"Лимит страниц (1–{CloudProfile.PageLimit})", pages);
        Add(technicalStack, $"Лимит запроса в МиБ (1–{CloudProfile.RequestLimitMiB})", size);
        Add(technicalStack, $"Лимит токенов ответа (256–{CloudProfile.OutputTokenLimit})", outputLimit);

        var technicalSection = new CollapsibleSection
        {
            Title = "Дополнительные параметры запроса",
            SummaryText = "Формат ответа, reasoning, лимиты страниц, объёма и токенов",
            IsExpanded = false,
            Margin = new Thickness(0, 10, 0, 0),
            BodyContent = technicalStack,
        };
        AutomationProperties.SetAutomationId(technicalSection, "CloudProfileTechnicalSection");
        panel.Children.Add(technicalSection);

        void ApplyCapabilities(Template item)
        {
            endpoint.IsReadOnly = item.Provider != CloudProviderKind.OpenAiCompatible;
            output.IsEnabled = item.Provider != CloudProviderKind.Gemini;
            tokens.IsEnabled = thinking.IsEnabled = item.Provider == CloudProviderKind.OpenAiCompatible;
            catalogButton.Visibility = item.Provider == CloudProviderKind.OpenRouter ? Visibility.Visible : Visibility.Collapsed;
        }
        template.SelectedItem = profile is null ? Templates[0] :
            Templates.FirstOrDefault(item => item.Provider == profile.Provider && item.Endpoint == profile.Endpoint) ??
            Templates.Last(item => item.Provider == profile.Provider);
        if (profile is null && template.SelectedItem is Template initial)
        {
            name.Text = initial.Label;
            endpoint.Text = initial.Endpoint;
        }
        ApplyCapabilities((Template)template.SelectedItem);
        endpoint.TextChanged += (_, _) => key.Clear();
        catalogButton.Click += (_, _) =>
        {
            using var http = store.CreateTransport();
            var catalog = new OpenRouterCatalog(http, store.TestingDirectory);
            var history = new AiTestingStore(Path.Combine(store.TestingDirectory, "history"));
            if (OpenRouterModelPicker.Show(window, catalog, history, model.Text) is { } picked)
                model.Text = picked.Id;
            model.Focus();
        };
        template.SelectionChanged += (_, _) =>
        {
            if (template.SelectedItem is not Template item) return;
            key.Clear();
            name.Text = item.Label;
            endpoint.Text = item.Endpoint;
            model.Clear();
            output.SelectedIndex = (int)item.Output;
            tokens.SelectedIndex = (int)item.Tokens;
            thinking.SelectedIndex = item.Thinking == false ? 1 : 0;
            ApplyCapabilities(item);
        };

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);

        ProfileEdit? result = null;
        var saveButton = new Button { Content = "Сохранить", IsDefault = true };
        saveButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(saveButton, "CloudProfileSaveButton");
        var activateButton = new Button { Content = "Сохранить и использовать API" };
        activateButton.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(activateButton, "CloudProfileActivateButton");
        saveButton.Click += (_, _) => SaveEdit(false);
        activateButton.Click += (_, _) => SaveEdit(true);
        void SaveEdit(bool activate)
        {
            if (!int.TryParse(pages.Text, out int pageCount) || !int.TryParse(size.Text, out int bytes) ||
                !int.TryParse(outputLimit.Text, out int maxTokens))
            { status.Text = "Введите целые числа в полях лимитов."; technicalSection.IsExpanded = true; return; }
            var item = (Template)template.SelectedItem;
            var next = new CloudProfile(profile?.Id ?? Guid.NewGuid(), name.Text.Trim(), item.Provider, endpoint.Text.Trim(),
                model.Text.Trim(), (CloudOutputFormat)output.SelectedIndex, (CloudTokenParameter)tokens.SelectedIndex,
                pageCount, bytes, maxTokens, enabled.IsChecked == true,
                thinking.IsEnabled && thinking.SelectedIndex > 0 ? thinking.SelectedIndex == 2 : null);
            try { _ = CloudEndpoints.Validate(next); }
            catch (CloudRequestException error) { status.Text = error.Message; return; }
            string? replacement = key.Password.Length == 0 ? null : key.Password;
            bool remove = removeKey.IsChecked == true;
            if (activate && (!next.Enabled || remove || replacement is null &&
                (profile is null || profile.Provider != next.Provider || CloudEndpoints.Validate(profile) != CloudEndpoints.Validate(next) ||
                 !store.HasKey(next.Id))))
            {
                status.Text = "Включите профиль и укажите ключ для выбранного адреса.";
                return;
            }
            result = new(next, remove ? null : replacement, remove, activate);
            key.Clear();
            window.DialogResult = true;
        }

        var cancelButton = new Button { Content = "Отмена", IsCancel = true };
        cancelButton.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        AutomationProperties.SetAutomationId(cancelButton, "CloudProfileCancelButton");
        cancelButton.Click += (_, _) => window.Close();

        var scroll = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        window.Content = DialogShell.BuildLayout(
            heading,
            "Ключ шифруется средствами Windows DPAPI для текущей учётной записи и не записывается в базу объекта.",
            scroll,
            [cancelButton, saveButton, activateButton],
            status);
        window.ShowDialog();
        return result;
    }

    internal static TextBox Number(int value) => new() { Text = value.ToString(CultureInfo.InvariantCulture), MaxLength = 5 };

    internal static byte[] SampleImage()
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, 800, 480));
            var label = new FormattedText("ПАСПОРТ\nНомер паспорта: TEST-42\nИзготовитель: Учебный завод",
                CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), 34, Brushes.Black, 1);
            context.DrawText(label, new Point(45, 48));
        }
        var bitmap = new RenderTargetBitmap(800, 480, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
