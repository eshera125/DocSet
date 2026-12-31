using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DocSet.Application.AI;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Recognition;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts;
using DocSet.Infrastructure.Recognition;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Tests;

public sealed class UiSettingsRecognitionBatchH34Tests
{
    [Theory]
    [InlineData("sections:{section}:width:420", "window.Width = 420;")]
    [InlineData("sections:{section}:420:restore-inspector", "shell.IsInspectorOpen = wasOpen;")]
    [InlineData("materials:1360:navigate", "await NavigateUiAsync(ShellSection.Materials);")]
    [InlineData("materials:420:resize", "window.Width = 420;")]
    [InlineData("materials:420:check-open", "await ExpandTopMenuPathAsync(")]
    [InlineData("materials:420:close-menu", "topMenu.Items.OfType<MenuItem>().Single().IsSubmenuOpen = false;")]
    [InlineData("materials:{width}:close-menu-before-documents", "foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;")]
    [InlineData("materials:{width}:documents", "shell.Materials.IsSelectedDocumentsTableMode = true;")]
    [InlineData("materials:{width}:disabled-click", "materialMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));")]
    [InlineData("materials:{width}:close-menu-before-restore", "foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;")]
    [InlineData("materials:{width}:restore", "shell.Materials.IsSelectedDocumentsTableMode = false;")]
    [InlineData("materials:{width}:close-menu-after-restore", "foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;")]
    [InlineData("acts:420:navigate", "await NavigateUiAsync(ShellSection.Acts);")]
    [InlineData("acts:420:initial-close", "if (actsView.IsInspectorOpen)")]
    [InlineData("acts:420:initial-close", "await InvokeTopMenuCommandAsync(")]
    [InlineData("acts:420:open-{closeFromMenu}", "actsView.IsInspectorOpen = true;")]
    [InlineData("acts:1360:resize-{closeFromMenu}", "window.Width = 1360;")]
    [InlineData("acts:1360:idle-{closeFromMenu}", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("acts:1360:open-{closeFromMenu}", "shell.IsInspectorOpen = true;")]
    [InlineData("acts:1360:close-{closeFromMenu}", "actsView.CloseInspector();")]
    [InlineData("acts:420:close-{closeFromMenu}:resize", "window.Width = 420;")]
    [InlineData("acts:420:restore-inspector-{closeFromMenu}", "shell.IsInspectorOpen = false;")]
    [InlineData("inspector:{section}:1360:navigate", "await NavigateUiAsync(section);")]
    [InlineData("inspector:{section}:1360:layout", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("inspector:{section}:1360:close", "await InvokeTopMenuCommandAsync(")]
    [InlineData("inspector:{section}:1360:open", "await InvokeTopMenuCommandAsync(")]
    [InlineData("inspector:{section}:1360:design-navigate", "await NavigateUiAsync(ShellSection.Design);")]
    [InlineData("inspector:{section}:1360:design-menu", "await ExpandTopMenuPathAsync(")]
    [InlineData("inspector:{section}:1360:design-close-menu", "foreach (var item in topMenu.Items.OfType<MenuItem>()) item.IsSubmenuOpen = false;")]
    [InlineData("inspector:{section}:1360:return-navigate", "await NavigateUiAsync(section);")]
    [InlineData("inspector:{section}:1360:return-layout", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("object:420:resize", "window.Width = 420;")]
    [InlineData("object:420:reopen", "shell.IsInspectorOpen = true;")]
    [InlineData("actions:{section}:{width}:{mode}:change", "window.Width = width;")]
    [InlineData("actions:{section}:{width}:{mode}:change", "settings.ToolbarLabelMode = mode;")]
    [InlineData("actions:{section}:{width}:{mode}:change", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("actions:{section}:{original.Width}:{original.ToolbarLabelMode}:restore", "(window.Width, settings.ToolbarLabelMode) = original;")]
    [InlineData("actions:{section}:{original.Width}:{original.ToolbarLabelMode}:restore", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("object:1360:restore-width", "window.Width = 1360;")]
    [InlineData("inspector:{section}:1360:navigate-all", "await NavigateUiAsync(section);")]
    [InlineData("schemes:1360:navigate", "await NavigateUiAsync(ShellSection.Schemes);")]
    [InlineData("schemes:1360:find", "shell.Schemes.OpenFindCommand.Execute(null);")]
    [InlineData("materials:{window.Width}:schemes-transition", "shell.Section = ShellSection.Materials;")]
    [InlineData("materials:{window.Width}:library-enable", "shell.Materials.IsLibraryMode = true;")]
    [InlineData("materials:{window.Width}:library-shot", "await Shot(\"21-library.png\");")]
    [InlineData("menu:{window.Width}:update-layout", "window.UpdateLayout();")]
    [InlineData("menu:{window.Width}:idle", "await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);")]
    [InlineData("menu:{window.Width}:compact", "PatternInterface.ExpandCollapse")]
    [InlineData("menu:{window.Width}:level-{i}", "PatternInterface.ExpandCollapse")]
    [InlineData("menu:{window.Width}:target", "await UntilAsync(")]
    [InlineData("menu:{window.Width}:invoke", "invoke.Invoke();")]
    public void Ui_review_progress_markers_surround_operations(string marker, string operation)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "DocSet.Desktop", "Bench", "SliceBenchRunner.UiReview.cs"));
        source = Regex.Replace(source, @"/\*[\s\S]*?\*/", "");
        source = Regex.Replace(source, @"//[^\r\n]*", "");
        string prefix = @"(?m)^[ \t]*MarkUiReviewProgress\(\$?""";
        var before = Regex.Match(source, prefix + Regex.Escape(marker + ":before") + "\"\\);");
        var after = Regex.Match(source, prefix + Regex.Escape(marker + ":after") + "\"\\);");
        Assert.True(before.Success && after.Success && before.Index < after.Index,
            $"UI-review markers missing or out of order: {marker}");
        string between = source.Substring(before.Index + before.Length, after.Index - before.Index - before.Length);
        Assert.Matches(@"(?m)^[ \t]*[^\r\n]*" + Regex.Escape(operation), between);
    }

    [Theory]
    [InlineData("sections:{section}:width:420", "sections:{section}:420:workspace", "sections:{section}:420:restore-inspector", "sections:{section}:width:1360")]
    [InlineData("materials:420:close-menu", "materials:{width}:close-menu-before-documents", "materials:{width}:documents", "materials:{width}:disabled-click")]
    [InlineData("materials:{width}:documents", "materials:{width}:disabled-click", "materials:{width}:close-menu-before-restore", "materials:{width}:restore")]
    [InlineData("materials:{width}:close-menu-before-restore", "materials:{width}:restore", "materials:{width}:close-menu-after-restore", "acts:420:navigate")]
    [InlineData("acts:420:navigate", "acts:420:initial-close", "acts:420:open", "acts:420:close")]
    [InlineData("acts:420:open-{closeFromMenu}", "acts:1360:resize-{closeFromMenu}", "acts:1360:idle-{closeFromMenu}", "acts:1360:open-{closeFromMenu}")]
    [InlineData("acts:1360:idle-{closeFromMenu}", "acts:1360:open-{closeFromMenu}", "acts:1360:close-{closeFromMenu}", "acts:420:close-{closeFromMenu}:resize")]
    [InlineData("acts:1360:close-{closeFromMenu}", "acts:420:close-{closeFromMenu}:resize", "acts:420:restore-inspector-{closeFromMenu}", "acts:1360:resize")]
    [InlineData("object:960:sidebar", "object:1360:restore-width", "schemes:1360:navigate", "schemes:1360:find")]
    [InlineData("inspector:{section}:1360:navigate", "inspector:{section}:1360:layout", "inspector:{section}:1360:close", "inspector:{section}:1360:open")]
    [InlineData("inspector:{section}:1360:design-menu", "inspector:{section}:1360:design-close-menu", "inspector:{section}:1360:return-navigate", "inspector:{section}:1360:return-layout")]
    [InlineData("object:420:resize", "object:420:close", "object:420:reopen", "object:1360:resize")]
    [InlineData("schemes:1360:navigate", "schemes:1360:find", "materials:{window.Width}:schemes-transition", "materials:{window.Width}:library-shot")]
    [InlineData("menu:{window.Width}:update-layout", "menu:{window.Width}:idle", "menu:{window.Width}:compact", "menu:{window.Width}:level-{i}")]
    public void Ui_review_progress_marker_pairs_follow_operation_order(string first, string second, string third, string fourth)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "DocSet.Desktop", "Bench", "SliceBenchRunner.UiReview.cs"));
        source = Regex.Replace(source, @"/\*[\s\S]*?\*/", "");
        source = Regex.Replace(source, @"//[^\r\n]*", "");
        int previous = -1;
        foreach (string marker in new[] { first, second, third, fourth })
        {
            foreach (string boundary in new[] { "before", "after" })
            {
                var match = Regex.Match(source, @"(?m)^[ \t]*MarkUiReviewProgress\(\$?""" +
                    Regex.Escape(marker + ":" + boundary) + "\"\\);");
                Assert.True(match.Success && match.Index > previous, $"UI-review marker missing or out of order: {marker}:{boundary}");
                previous = match.Index;
            }
        }
    }

    [Fact]
    public void Ui_review_batch_progress_markers_cover_post_result_waits()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "DocSet.Desktop", "Bench", "SliceBenchRunner.UiReview.cs"));
        string[] markers = ["batch-results", "batch-verify-invoked", "batch-checksum-confirmed",
            "batch-history-selected", "batch-history-loaded:", "batch-close-invoked", "batch-closed",
            "batch-review-complete"];
        int previous = -1;
        foreach (string marker in markers)
        {
            int current = source.IndexOf($"MarkUiReviewProgress(\"{marker}", StringComparison.Ordinal);
            if (current < 0 && marker.EndsWith(':'))
                current = source.IndexOf("MarkUiReviewProgress($\"" + marker, StringComparison.Ordinal);
            Assert.True(current > previous, $"UI-review progress marker missing or out of order: {marker}");
            previous = current;
        }
    }

    [Theory]
    [InlineData(RecognitionJobState.Failed, RecognitionJobState.Failed, BackgroundTaskState.Failed)]
    [InlineData(RecognitionJobState.Cancelled, RecognitionJobState.Cancelled, BackgroundTaskState.Cancelled)]
    [InlineData(RecognitionJobState.Ready, RecognitionJobState.Failed, BackgroundTaskState.Warning)]
    public void Modal_recognition_queue_uses_job_states_even_when_error_text_claims_success(
        RecognitionJobState first, RecognitionJobState second, BackgroundTaskState expected)
    {
        var jobs = new[] { first, second }.Select(state =>
            new RecognitionJob(Guid.NewGuid(), "fixture.pdf", new RecognitionOptions(), state, Error: "Готово")).ToArray();
        Assert.Equal(expected, RecognitionDialog.QueueOutcome(jobs));
    }

    [Fact]
    public void SettingsCenterWindow_navigates_all_7_sections_and_live_search_filters_and_expands_collapsibles() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект H34", "ул. Инженерная, 10");
        string aiDir = Path.Combine(harness.Root, "ai-h34-search");
        var store = new CloudProfileStore(aiDir);

        int applied = 0;
        var actions = CreateNoOpActions(() => applied++);
        var window = SettingsCenterWindow.BuildWindow(null, harness.Shell, actions, SettingsSection.General, store);
        try
        {
            string[] navIds =
            [
                "SettingsNavGeneral",
                "SettingsNavAppearance",
                "SettingsNavTables",
                "SettingsNavDocuments",
                "SettingsNavRecognition",
                "SettingsNavStorage",
                "SettingsNavAdvanced",
                "SettingsNavFeedback",
            ];
            var navButtons = FindLogical<Button>(window)
                .Where(b => navIds.Contains(AutomationProperties.GetAutomationId(b)))
                .ToDictionary(AutomationProperties.GetAutomationId);
            Assert.Equal(8, navButtons.Count);

            var heading = FindLogical<TextBlock>(window)
                .Single(t => AutomationProperties.GetAutomationId(t) == "SettingsSectionHeading");
            Assert.Equal("Общие", heading.Text);

            navButtons["SettingsNavFeedback"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Обратная связь", heading.Text);
            Assert.Contains(FindLogical<StackPanel>(window).SelectMany(panel => panel.Children.OfType<Button>()),
                button => AutomationProperties.GetAutomationId(button) == "SettingsOpenFeedbackConnectionsButton");

            // Переключение на «Распознавание и ИИ»: финансовый раздел свёрнут по умолчанию
            navButtons["SettingsNavRecognition"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Распознавание и ИИ", heading.Text);
            var financeSection = FindLogical<CollapsibleSection>(window)
                .Single(s => AutomationProperties.GetAutomationId(s) == "SettingsAiFinanceSection");
            var dataSection = FindLogical<CollapsibleSection>(window)
                .Single(s => AutomationProperties.GetAutomationId(s) == "SettingsAiDataSection");
            Assert.False(financeSection.IsExpanded);
            Assert.False(dataSection.IsExpanded);

            // Живой поиск по слову «лимит» находит финансовый блок и автоматически раскрывает его
            var searchBox = FindLogical<TextBox>(window)
                .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsSearchBox");
            var noMatches = FindLogical<EmptyStateView>(window)
                .Single(v => AutomationProperties.GetAutomationId(v) == "SettingsNoMatchesView");
            searchBox.Text = "лимит партии";
            Assert.Equal(Visibility.Visible, financeSection.Visibility);
            Assert.True(financeSection.IsExpanded);
            Assert.Equal(Visibility.Collapsed, noMatches.Visibility);

            // Поисковые запросы E2E (Cloud / Foundation F.3) однозначно выводят целевые секции и элементы управления
            searchBox.Text = "лимит пользователя";
            Assert.Equal(Visibility.Visible, financeSection.Visibility);
            Assert.True(financeSection.IsExpanded);
            Assert.NotNull(FindLogical<Button>(window).SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "SettingsAiFinanceSaveButton"));

            searchBox.Text = "история расходов";
            Assert.Equal(Visibility.Visible, financeSection.Visibility);
            Assert.True(financeSection.IsExpanded);

            searchBox.Text = "хранение очистка";
            Assert.Equal(Visibility.Visible, dataSection.Visibility);
            Assert.True(dataSection.IsExpanded);
            Assert.NotNull(FindLogical<Button>(window).SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "SettingsAiClearDetailedDataButton"));

            searchBox.Text = "активный профиль";
            Assert.Equal(Visibility.Visible, FindLogical<Border>(window)
                .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiPolicyCard").Visibility);
            Assert.Equal(Visibility.Collapsed, financeSection.Visibility);
            Assert.NotNull(FindLogical<Button>(window).SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "SettingsAiSavePolicyButton"));

            searchBox.Text = "режим обработки согласие";
            Assert.NotNull(FindLogical<Button>(window).SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == "SettingsAiSavePolicyButton"));

            // Поиск по несуществующему термину показывает EmptyStateView
            searchBox.Text = "несуществующий_параметр_xyz";
            Assert.Equal(Visibility.Visible, noMatches.Visibility);
            Assert.All(navButtons.Values, btn => Assert.Equal(Visibility.Collapsed, btn.Visibility));

            // Очистка поиска восстанавливает все 7 разделов
            var clearBtn = FindLogical<Button>(window)
                .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsSearchClearButton");
            clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("", searchBox.Text);
            Assert.Equal(Visibility.Collapsed, noMatches.Visibility);
            Assert.All(navButtons.Values, btn => Assert.Equal(Visibility.Visible, btn.Visibility));

            // Переключение в «Внешний вид» применяет независимые параметры сразу
            navButtons["SettingsNavAppearance"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (double size in UiSettings.AllowedBaseFontSizes)
            {
                var fontRadio = FindLogical<RadioButton>(window)
                    .Single(r => AutomationProperties.GetAutomationId(r) == $"AppearanceFont{size:0}");
                Assert.Equal(UiSettings.FontSizeLabel(size), Assert.IsType<string>(fontRadio.Content));
            }
            var fontCard = FindLogical<Border>(window)
                .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAppearanceFontCard");
            Assert.Contains(FindLogical<TextBlock>(fontCard),
                text => text.Text.Contains("12 DIP = 9 пт, 16 DIP = 12 пт", StringComparison.Ordinal));
            var density30 = FindLogical<RadioButton>(window)
                .Single(r => AutomationProperties.GetAutomationId(r) == "AppearanceDensity30");
            density30.IsChecked = true;
            Assert.Equal(30.0, UiSettings.Current.TableRowHeight);
            Assert.True(applied > 0);
        }
        finally
        {
            UiSettings.Current.ResetAppearanceToCompact();
            window.Close();
        }
    });

    [Fact]
    public void RecognitionSettingsPanel_saves_profile_finance_limits_and_retention_without_network() => DesktopHarness.Sta(() =>
    {
        string aiDir = Path.Combine(Path.GetTempPath(), "docset-h34-panel-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CloudProfileStore(aiDir);
            var profile = new CloudProfile(Guid.NewGuid(), "Учебный OpenRouter", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "fixture/vision-model");
            store.Save(new(true, profile.Id, Profiles: [profile]), new Dictionary<Guid, string?> { [profile.Id] = "synthetic-key" });

            var host = new Window();
            var panel = new RecognitionSettingsPanel(host, store, session: null,
                includeAdvancedSections: true, expandFinanceInitially: true, expandDataInitially: true);
            try
            {
                var modeBadge = FindLogical<StatusBadge>(panel.Root)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiModeBadge");
                Assert.Equal("Только локально", modeBadge.Text);

                var financeSection = FindLogical<CollapsibleSection>(panel.Root)
                    .Single(s => AutomationProperties.GetAutomationId(s) == "SettingsAiFinanceSection");
                var dataSection = FindLogical<CollapsibleSection>(panel.Root)
                    .Single(s => AutomationProperties.GetAutomationId(s) == "SettingsAiDataSection");
                Assert.True(financeSection.IsExpanded);
                Assert.True(dataSection.IsExpanded);

                // Сохранение лимита пользователя через панель настроек
                var userLimitBox = FindLogical<TextBox>(panel.Root)
                    .Single(t => AutomationProperties.GetAutomationId(t) == "SettingsAiFinanceUserLimitBox");
                var saveFinanceBtn = FindLogical<Button>(panel.Root)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiFinanceSaveButton");
                userLimitBox.Text = "15";
                saveFinanceBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var savedBudget = store.Budget.Read();
                Assert.Single(savedBudget.Settings.UserLimits);
                Assert.Equal(15m, savedBudget.Settings.UserLimits[0].Monthly);

                // Сохранение срока хранения диагностических данных
                var retentionBox = FindLogical<TextBox>(panel.Root)
                    .Single(t => AutomationProperties.GetAutomationId(t) == "SettingsAiRetentionDaysBox");
                var saveRetentionBtn = FindLogical<Button>(panel.Root)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiSaveRetentionButton");
                retentionBox.Text = "45";
                saveRetentionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(45, store.RetentionDays);

                // Одна активация активного профиля без сети и без отдельной галочки
                var modeCombo = FindLogical<ComboBox>(panel.Root)
                    .Single(c => AutomationProperties.GetAutomationId(c) == "SettingsAiModeCombo");
                var profileCombo = FindLogical<ComboBox>(panel.Root)
                    .Single(c => AutomationProperties.GetAutomationId(c) == "SettingsAiAutoProfileCombo");
                modeCombo.SelectedIndex = 1;
                profileCombo.SelectedIndex = 0;
                var savePolicyBtn = FindLogical<Button>(panel.Root)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiSavePolicyButton");
                savePolicyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.True(store.Snapshot.Allows(AiPurpose.MaterialRecognition));
                Assert.Equal(profile.Id, store.ReadAutomaticProfile()!.Id);
                Assert.Equal("Использовать API", modeBadge.Text);
                var restarted = new CloudProfileStore(aiDir);
                Assert.Equal(profile, restarted.ReadAutomaticProfile());
                Assert.False(restarted.CaptureNextResponse);
                Assert.Empty(restarted.Budget.Read().Charges);
                Assert.Equal(2, modeCombo.Items.Count);
                modeCombo.SelectedIndex = 0;
                savePolicyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(restarted.Snapshot.CanUseApi);
                Assert.True(restarted.HasKey(profile.Id));
            }
            finally
            {
                panel.Dispose();
                host.Close();
            }
        }
        finally
        {
            if (Directory.Exists(aiDir)) Directory.Delete(aiDir, recursive: true);
        }
    });

    [Fact]
    public void RecognitionSettingsPanel_rejects_stale_form_without_partial_policy_write() => DesktopHarness.Sta(() =>
    {
        string aiDir = Path.Combine(Path.GetTempPath(), "docset-h34-stale-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CloudProfileStore(aiDir);
            var profile = new CloudProfile(Guid.NewGuid(), "Учебный OpenRouter", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "fixture/vision-model");
            store.Save(new(true, profile.Id, Profiles: [profile]),
                new Dictionary<Guid, string?> { [profile.Id] = "synthetic-key" });
            var host = new Window();
            var panel = new RecognitionSettingsPanel(host, store, session: null, includeAdvancedSections: false);
            try
            {
                var staleRevision = store.Snapshot.PolicyRevision;
                var other = new CloudProfileStore(aiDir);
                var changed = other.SavePolicy(other.ReadState().Settings with
                {
                    Profiles = [profile with { Model = "changed/model" }],
                }, new Dictionary<Guid, string?> { [profile.Id] = "changed-key" }, staleRevision);
                Assert.NotEqual(staleRevision, changed.PolicyRevision);
                string before = File.ReadAllText(Path.Combine(aiDir, "profiles.json"));

                var modeCombo = FindLogical<ComboBox>(panel.Root)
                    .Single(c => AutomationProperties.GetAutomationId(c) == "SettingsAiModeCombo");
                var profileCombo = FindLogical<ComboBox>(panel.Root)
                    .Single(c => AutomationProperties.GetAutomationId(c) == "SettingsAiAutoProfileCombo");
                modeCombo.SelectedIndex = 1;
                profileCombo.SelectedIndex = 0;
                var savePolicy = FindLogical<Button>(panel.Root)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsAiSavePolicyButton");
                savePolicy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.Equal(before, File.ReadAllText(Path.Combine(aiDir, "profiles.json")));
                Assert.False(store.Snapshot.Allows(AiPurpose.MaterialRecognition));
                Assert.Equal(changed.PolicyRevision, store.Snapshot.PolicyRevision);
                Assert.Equal("changed/model", Assert.Single(store.ReadSettings().Profiles!).Model);
                Assert.Equal("changed-key", store.Read(profile with { Model = "changed/model" }));
                var status = FindLogical<TextBlock>(panel.Root)
                    .Single(t => AutomationProperties.GetAutomationId(t) == "SettingsAiPolicyStatus");
                Assert.Contains("изменились", status.Text);
            }
            finally
            {
                panel.Dispose();
                host.Close();
            }
        }
        finally
        {
            if (Directory.Exists(aiDir)) Directory.Delete(aiDir, recursive: true);
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Manual_windows_send_only_selected_pages_once_or_stop_on_revocation(bool workspace, bool revoke) =>
        DesktopHarness.Sta(() =>
        {
            EnsureWpfResources();
            using var harness = new DesktopHarness();
            harness.Shell.CreateObject("Учебный объект", "Учебная площадка");
            var data = harness.Acts.Data!;
            var directory = Path.Combine(harness.Root, "manual-ai");
            var profile = new CloudProfile(Guid.NewGuid(), "Учебный", CloudProviderKind.OpenRouter,
                CloudEndpoints.OpenRouter, "fixture/vision", MaxPages: 2);
            new CloudProfileStore(directory).Activate(profile, "synthetic-key");
            var store = new CloudProfileStore(directory);
            using var handler = new ManualPostHandler();
            using var http = store.Ai.CreateProviderManagedTransport(store.Snapshot, AiPurpose.MaterialRecognition, handler);
            var providers = CloudProfilesDialog.Providers(http);
            string path = Path.Combine(harness.Root, "manual.pdf");
            using (var pdf = new PdfDocumentBuilder())
            {
                var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
                for (int page = 1; page <= 3; page++)
                    pdf.AddPage(PageSize.A4).AddText($"Synthetic page {page}", 21, new PdfPoint(45, 770), font);
                File.WriteAllBytes(path, pdf.Build());
            }

            var owner = new Window { ShowInTaskbar = false, Width = 100, Height = 100 };
            owner.Show();
            int picks = 0;
            Exception? failure = null;
            bool finished = false;
            var dispatcher = owner.Dispatcher;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                try
                {
                    Window parent = owner;
                    if (workspace)
                    {
                        parent = await Child(owner, "RecognitionWorkspaceWindow");
                        var add = Control<Button>(parent, "RecognitionAddFilesButton");
                        Assert.Contains("для ИИ", add.Content.ToString());
                        Assert.Equal(Visibility.Collapsed, Control<Button>(parent, "RecognitionRunButton").Visibility);
                        _ = dispatcher.BeginInvoke(new Action(() => Click(add)));
                    }
                    var dialog = await Child(parent, "CloudRecognitionWindow");
                    var list = Control<ListBox>(dialog, "CloudRecognitionPagesList");
                    var run = Control<Button>(dialog, "CloudRecognitionRunButton");
                    var preview = Control<System.Windows.Controls.Image>(dialog, "CloudRecognitionPagePreview");
                    await Until(() => list.Items.Count == 3 && list.IsEnabled && preview.Source is not null);
                    Assert.Equal(profile.Model, Control<TextBox>(dialog, "CloudRecognitionModelBox").Text);
                    Assert.NotNull(Control<ComboBox>(dialog, "CloudRecognitionProfileCombo").SelectedItem);
                    var boxes = list.Items.Cast<ListBoxItem>().Select(row => (CheckBox)row.Content).ToArray();
                    foreach (var box in boxes) box.IsChecked = false;
                    Assert.False(run.IsEnabled);
                    foreach (var box in boxes) box.IsChecked = true;
                    Assert.False(run.IsEnabled);
                    var previous = preview.Source;
                    boxes[1].IsChecked = false;
                    list.SelectedIndex = 2;
                    await Until(() => run.IsEnabled && preview.Source is not null && preview.Source != previous);
                    Assert.Equal(0, handler.Posts);
                    if (revoke)
                    {
                        var other = new CloudProfileStore(directory);
                        other.SetLocalOnly();
                        other.Activate(profile.Id);
                        Click(run);
                        Assert.False(run.IsEnabled);
                        Assert.Empty(store.Budget.Read().Charges);
                    }
                    else
                    {
                        _ = dispatcher.BeginInvoke(new Action(() => Click(run)));
                        var review = await Child(dialog, "RecognitionReviewWindow");
                        Assert.Equal(1, handler.Posts);
                        Assert.Equal(profile.Model, handler.Model);
                        Assert.Equal(new[] { "Страница оригинала 1.", "Страница оригинала 3." }, handler.Labels);
                        Assert.Equal(2, handler.Images.Length);
                        using var raster = await new WindowsPageImages().OpenAsync(path, default);
                        foreach (int index in new[] { 0, 1 })
                        {
                            var expected = await raster.RenderAsync(index == 0 ? 1 : 3, default);
                            Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(expected.Jpeg), handler.Images[index]);
                        }
                        review.Close();
                        await Until(() => !review.IsVisible && run.IsEnabled);
                        Assert.Equal("Открыть результат", run.Content);
                        _ = dispatcher.BeginInvoke(new Action(() => Click(run)));
                        var cachedReview = await Child(dialog, "RecognitionReviewWindow");
                        Assert.NotSame(review, cachedReview);
                        Assert.Equal(1, handler.Posts);
                        cachedReview.Close();
                        await Until(() => !cachedReview.IsVisible && run.IsEnabled);
                        store.SetLocalOnly();
                        string recognitionDir = Path.Combine(data.ObjectFolder!, ".docset", "recognition");
                        var history = new JsonRecognitionStore(recognitionDir);
                        var manualSources = new ManualRecognitionSourceStore(recognitionDir);
                        var prepared = await manualSources.PrepareAsync(path, data.Catalog.Site.Id, null, MaterialPdfPreparerFactory.CreateDefault());
                        Assert.True(prepared.ReusedExistingCopy);
                        var saved = Assert.Single(await history.ReadManualHistoryAsync(data.Catalog.Site.Id, null, prepared.WorkingPdfPath, default));
                        Assert.Equal([1, 3], saved.Result.Cloud!.SelectedPages);
                        Assert.True(Control<Button>(dialog, "CloudRecognitionReviewButton").IsEnabled);
                        Assert.Null(Assert.Single(store.Budget.Read().Charges).Actual);
                    }
                    finished = true;
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    if (failure is null) CloseChildren(owner);
                    else owner.Close();
                }
            }));
            try
            {
                if (workspace)
                    RecognitionDialog.Show(owner, data, harness.Shell, store, _ => { picks++; return [path]; }, providers);
                else
                    CloudRecognitionDialog.ShowDocument(owner, data, data.ObjectFolder!, path, null, store, providers);
                if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                Assert.True(finished);
                Assert.Equal(workspace ? 1 : 0, picks);
                Assert.Equal(revoke ? 0 : 1, handler.Posts);
            }
            finally { if (owner.IsVisible) owner.Close(); }

            static T Control<T>(Window window, string id) where T : FrameworkElement =>
                FindLogical<T>(window).Single(item => AutomationProperties.GetAutomationId(item) == id);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static async Task Until(Func<bool> ready)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (!ready()) await Task.Delay(20, timeout.Token);
            }
            static async Task<Window> Child(Window parent, string id)
            {
                Window? Find() => parent.OwnedWindows.Cast<Window>().SingleOrDefault(window =>
                    window.IsLoaded && window.IsVisible && AutomationProperties.GetAutomationId(window) == id);
                await Until(() => Find() is not null);
                return Find()!;
            }
            static void CloseChildren(Window parent)
            {
                foreach (var child in parent.OwnedWindows.Cast<Window>().ToArray())
                {
                    CloseChildren(child);
                    child.Close();
                }
            }
        });

    private sealed class ManualPostHandler : HttpMessageHandler
    {
        public int Posts { get; private set; }
        public string? Model { get; private set; }
        public string[] Labels { get; private set; } = [];
        public string[] Images { get; private set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Posts++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Model = body.RootElement.GetProperty("model").GetString();
            var parts = body.RootElement.GetProperty("messages")[1].GetProperty("content").EnumerateArray().ToArray();
            Labels = parts.Where(item => item.GetProperty("type").GetString() == "text")
                .Select(item => item.GetProperty("text").GetString()!).ToArray();
            Images = parts.Where(item => item.GetProperty("type").GetString() == "image_url")
                .Select(item => item.GetProperty("image_url").GetProperty("url").GetString()!).ToArray();
            const string answer = """
                {"type":"other","type_source":null,"number":null,"issued":null,"expires":null,
                 "manufacturer":null,"product":null,"models":null}
                """;
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "stop", message = new { content = answer } } } })
            };
        }
    }

    [Fact]
    public void UiSettings_persists_LastBatchOutputFolder_and_resets_saved_grid_layouts()
    {
        string dir = Path.Combine(Path.GetTempPath(), "docset-h34-settings-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "ui-settings.json");
        try
        {
            var settings = new UiSettings(path);
            Assert.Null(settings.LastBatchOutputFolder);
            Assert.Empty(settings.SavedGridKeys);

            settings.LastBatchOutputFolder = @"C:\Temp\DocSet-Release";
            settings.SaveLayout("acts", new GridLayout { Columns = [new GridColumnLayout("Number", 0, 80, true)] });
            settings.SaveLayout("schemes", new GridLayout { Columns = [new GridColumnLayout("Title", 0, 120, true)] });
            Assert.Equal(2, settings.SavedGridKeys.Count);

            var reloaded = new UiSettings(path);
            Assert.Equal(@"C:\Temp\DocSet-Release", reloaded.LastBatchOutputFolder);
            Assert.Equal(["acts", "schemes"], reloaded.SavedGridKeys);

            int removed = reloaded.ResetAllLayouts();
            Assert.Equal(2, removed);
            Assert.Empty(reloaded.SavedGridKeys);
            Assert.Empty(new UiSettings(path).SavedGridKeys);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ShellViewModel_tracks_background_tasks_cancellation_and_cleanup() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;

        Assert.Equal(0, shell.ActiveBackgroundTaskCount);
        Assert.False(shell.HasActiveBackgroundTasks);
        Assert.False(shell.HasBackgroundTaskItems);
        Assert.Equal("", shell.BackgroundTaskSummary);
        Assert.Equal("", shell.ActiveTaskDetails);

        bool cancelled = false;
        var task = shell.StartBackgroundTask("Пакетный выпуск", "Пакетный выпуск (3 акта)", "Проверка актов…", () => cancelled = true, isModal: true);
        Assert.Equal("В диалоге", task.ExecutionLabel);
        Assert.NotNull(shell.UpdateBlockReason());
        Assert.Equal(1, shell.ActiveBackgroundTaskCount);
        Assert.True(shell.HasActiveBackgroundTasks);
        Assert.True(shell.HasBackgroundTaskItems);
        Assert.Equal("Проверка актов…", shell.BackgroundTaskSummary);
        Assert.Contains("Пакетный выпуск (3 акта): Проверка актов…", shell.ActiveTaskDetails);
        Assert.True(task.CanCancel);

        shell.UpdateBackgroundTask(task, "Формирование PDF 2 из 3…");
        Assert.Equal("Формирование PDF 2 из 3…", shell.BackgroundTaskSummary);

        shell.CancelBackgroundTasksCommand.Execute(null);
        Assert.True(cancelled);

        shell.FinishBackgroundTask(task, BackgroundTaskState.Cancelled, "Пакетный выпуск отменён.");
        Assert.Equal(0, shell.ActiveBackgroundTaskCount);
        Assert.False(shell.HasActiveBackgroundTasks);
        Assert.True(shell.HasCompletedBackgroundTasks);
        Assert.Equal("", shell.BackgroundTaskSummary);
        Assert.Equal("", shell.ActiveTaskDetails);
        Assert.Equal("Отменено", task.StateLabel);
        Assert.False(task.CanCancel);
        Assert.Null(shell.UpdateBlockReason());

        shell.ClearCompletedBackgroundTasksCommand.Execute(null);
        Assert.False(shell.HasBackgroundTaskItems);
        Assert.False(shell.HasCompletedBackgroundTasks);
    });

    [Fact]
    public void Background_task_tooltip_lists_only_running_titles_and_details() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        var first = shell.StartBackgroundTask("Пакетный выпуск", "Пакетный выпуск (2 акта)", "Формирование PDF 1 из 2…");
        var second = shell.StartBackgroundTask("Распознавание", "Распознавание листа", "Лист 2 из 5", isModal: true);
        var done = shell.StartBackgroundTask("Проверка", "Проверка файлов", "Сверка подписей…");

        Assert.Equal("Проверка файлов: Сверка подписей…" + Environment.NewLine +
            "Распознавание листа: Лист 2 из 5" + Environment.NewLine + "Пакетный выпуск (2 акта): Формирование PDF 1 из 2…",
            shell.ActiveTaskDetails);

        shell.FinishBackgroundTask(done, BackgroundTaskState.Completed, "Готово");
        Assert.Equal("Распознавание листа: Лист 2 из 5" + Environment.NewLine + "Пакетный выпуск (2 акта): Формирование PDF 1 из 2…",
            shell.ActiveTaskDetails);
        Assert.DoesNotContain("Проверка файлов", shell.ActiveTaskDetails);
        Assert.Contains("Распознавание листа: Лист 2 из 5", shell.ActiveTaskDetails);
        Assert.Equal("В диалоге", second.ExecutionLabel);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", second.TimeLabel);

        shell.FinishBackgroundTask(first, BackgroundTaskState.Completed, "Готово");
        shell.FinishBackgroundTask(second, BackgroundTaskState.Cancelled, "Отменено");
        Assert.Equal("", shell.ActiveTaskDetails);
        Assert.Equal("", shell.BackgroundTaskSummary);
    });

    [Fact]
    public void Material_task_cancels_only_its_original_operation_after_switching_objects() => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        var shell = harness.Shell;
        shell.CreateObject("Первый объект R0", "");
        using var firstCancellation = new CancellationTokenSource();
        using var first = shell.Materials.BeginRecognitionOperation("Первый оригинал", firstCancellation);
        var firstTask = Assert.Single(shell.BackgroundTasks);
        shell.CreateObject("Второй объект R0", "");
        using var secondCancellation = new CancellationTokenSource();
        using var second = shell.Materials.BeginRecognitionOperation("Второй оригинал", secondCancellation);
        var secondTask = shell.BackgroundTasks[0];

        // Switching objects cancels the old owner's workers. Invoking the retained item
        // must leave the second object's token untouched.
        Assert.True(firstCancellation.IsCancellationRequested);
        firstTask.CancelCommand.Execute(null);
        Assert.False(secondCancellation.IsCancellationRequested);
        first.Dispose();
        Assert.Equal(BackgroundTaskState.Cancelled, firstTask.State);
        Assert.True(secondTask.IsRunning);
        Assert.NotNull(shell.UpdateBlockReason());
        second.Complete(BackgroundTaskState.Completed, "Ошибок: 0. Отмен: 0.");
        second.Dispose();
        Assert.Equal(BackgroundTaskState.Completed, secondTask.State);
        Assert.Null(shell.UpdateBlockReason());
    });

    [Theory]
    [InlineData(AutomaticRecognitionStatus.Recognized, "Ошибка отмены", BackgroundTaskState.Completed)]
    [InlineData(AutomaticRecognitionStatus.Error, "Готово", BackgroundTaskState.Failed)]
    [InlineData(AutomaticRecognitionStatus.Cancelled, "Готово", BackgroundTaskState.Cancelled)]
    [InlineData(AutomaticRecognitionStatus.Uncertain, "Отменено", BackgroundTaskState.Warning)]
    public void Material_task_outcome_follows_recognition_state(AutomaticRecognitionStatus status,
        string detail, BackgroundTaskState expected) => DesktopHarness.Sta(() =>
    {
        using var harness = new DesktopHarness();
        using var cancellation = new CancellationTokenSource();
        using var operation = harness.Shell.Materials.BeginRecognitionOperation("Распознавание", cancellation);
        var entry = new AutomaticRecognitionEntry(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
            "hash", DateTimeOffset.UtcNow, status, detail, [], []);
        operation.Complete(MaterialsViewModel.RecognitionOutcome(entry, needsReview: false), entry.Detail);
        operation.Dispose();
        Assert.Equal(expected, Assert.Single(harness.Shell.BackgroundTasks).State);
    });

    [Fact]
    public void BatchReleaseWindow_uses_3_step_flow_remembers_output_folder_and_exposes_unclipped_pdf_options() => DesktopHarness.Sta(() =>
    {
        EnsureWpfResources();
        using var harness = new DesktopHarness();
        harness.Shell.CreateObject("Объект H34 Выпуск", "ул. Строителей, 5");
        harness.Shell.Acts.AddRowCommand.Execute(null);
        var act = harness.Shell.Acts.Editor.Rows.First();
        var session = harness.Shell.Acts.Session!;

        string rememberedDir = Path.Combine(harness.Root, "RememberedOutput");
        Directory.CreateDirectory(rememberedDir);
        string? previousSaved = UiSettings.Current.LastBatchOutputFolder;
        UiSettings.Current.LastBatchOutputFolder = rememberedDir;
        try
        {
            var selection = new BatchActSelection([new BatchActChoice(act.ActId, act.FinalNumber, true, true)]);
            var window = new BatchReleaseWindow(session, selection, harness.Shell);
            try
            {
                // 3 шага + Журнал (4 вкладки, без лишнего шага PublishStep)
                var steps = (TabControl)window.FindName("Steps");
                Assert.Equal(4, steps.Items.Count);
                Assert.NotNull(window.FindName("PickStep"));
                Assert.NotNull(window.FindName("ReviewStep"));
                Assert.NotNull(window.FindName("ResultsStep"));
                Assert.NotNull(window.FindName("HistoryStep"));
                Assert.Null(window.FindName("PublishStep"));

                // Папка назначения предзаполнена из UiSettings.Current.LastBatchOutputFolder,
                // а диалог «Обзор…» открывается в родительском каталоге для удобного выбора соседних папок
                var destination = (TextBox)window.FindName("Destination");
                Assert.Equal(rememberedDir, destination.Text);
                Assert.Equal(harness.Root, BatchReleaseWindow.ResolveBrowseInitialDirectory(destination.Text, rememberedDir));
                Assert.Null(BatchReleaseWindow.ResolveBrowseInitialDirectory("", null));

                // Форматы и параметры PDF доступны прямо на шаге 1 до проверки готовности
                var pdfCheck = (CheckBox)window.FindName("Pdf");
                var expander = (Expander)window.FindName("PdfOptionsExpander");
                Assert.Equal(Visibility.Collapsed, expander.Visibility);
                pdfCheck.IsChecked = true;
                Assert.Equal(Visibility.Visible, expander.Visibility);
                Assert.True(expander.IsExpanded);

                // Режимы выпуска и их описания сохраняют контракт Foundation D.1
                var modeDesc = (TextBlock)window.FindName("ModeDescription");
                Assert.Contains("только полностью готовых", modeDesc.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Смешанный режим", BatchReleaseWindow.DescribeMode(BatchReleaseMode.DraftsAllowed), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            UiSettings.Current.LastBatchOutputFolder = previousSaved;
        }
    });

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

    private static SettingsCenterActions CreateNoOpActions(Action applyAppearance) =>
        new(applyAppearance, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { });

    private static IEnumerable<T> FindLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object? child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            if (dep is T match) yield return match;
            foreach (var nested in FindLogical<T>(dep)) yield return nested;
        }
    }
}
