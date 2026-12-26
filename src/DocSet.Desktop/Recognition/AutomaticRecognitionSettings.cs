using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.AI;
using DocSet.Application.Recognition;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class AutomaticRecognitionSettings
{
    private sealed record ModeChoice(AiAccessMode Value, string Label);

    private static readonly ModeChoice[] Modes =
    [
        new(AiAccessMode.LocalOnly, "Только локально"),
        new(AiAccessMode.UseApi, "Использовать API"),
    ];

    internal static string Label(CloudProcessingMode mode) => mode == CloudProcessingMode.LocalOnly
        ? "Только локально"
        : "Использовать API";

    internal static void Show(Window owner, CloudProfileStore? profileStore = null, bool allowOpeningProfiles = true)
    {
        try
        {
            var store = profileStore ?? new CloudProfileStore();
            var state = store.ReadState();
            var snapshot = state.Snapshot;
            var selectedProfileId = snapshot.ProfileId ?? state.ActiveProfileId ?? state.Settings.Primary;
            var candidates = (state.Settings.Profiles ?? []).Where(profile => profile.Enabled && store.HasKey(profile.Id)).ToArray();
            var panel = new StackPanel { Margin = new Thickness(20) };
            var window = new Window
            {
                Owner = owner, Title = "Доступ к API", Width = 560, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel, ShowInTaskbar = false
            };
            var modePicker = new ComboBox
            {
                ItemsSource = Modes,
                DisplayMemberPath = nameof(ModeChoice.Label),
                SelectedItem = Modes.Single(choice => choice.Value == snapshot.Mode),
            };
            AutomationProperties.SetName(modePicker, "Режим доступа к API");
            panel.Children.Add(modePicker);
            var profiles = new ComboBox
            {
                ItemsSource = candidates, DisplayMemberPath = nameof(CloudProfile.Name),
                SelectedItem = candidates.FirstOrDefault(profile => profile.Id == selectedProfileId) ?? candidates.FirstOrDefault(),
                Margin = new Thickness(0, 8, 0, 8)
            };
            AutomationProperties.SetName(profiles, "Активный профиль API");
            panel.Children.Add(profiles);
            var terms = new TextBlock { Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(terms);
            if (candidates.Length == 0 && allowOpeningProfiles)
            {
                var openProfiles = new Button { Content = "Профили AI…", HorizontalAlignment = HorizontalAlignment.Left };
                openProfiles.Click += (_, _) => { window.Close(); CloudProfilesDialog.Show(owner, store); };
                panel.Children.Add(openProfiles);
            }

            void Refresh()
            {
                var choice = (ModeChoice)modePicker.SelectedItem;
                var candidate = profiles.SelectedItem as CloudProfile;
                profiles.IsEnabled = choice.Value == AiAccessMode.UseApi;
                if (choice.Value == AiAccessMode.LocalOnly)
                {
                    terms.Text = state.MigrationNotice ?? snapshot.UnavailableDetail ??
                        "Сетевые запросы ИИ выключены. Ключ остаётся зашифрованным.";
                    return;
                }
                terms.Text = candidate is null
                    ? "Добавьте профиль с API-ключом и сохраните его как активный."
                    : $"Профиль {candidate.Name}. Провайдер {candidate.Provider}, модель {candidate.Model}, API {candidate.Endpoint}. " +
                      $"DocSet может передать изображения и доступный локальный текст до {candidate.MaxPages} отмеченных листов. " +
                      "Стоимость и ограничения расходов задаёт провайдер ключа. Сохранение активирует профиль для всех функций ИИ. " +
                      "Для отзыва выберите «Только локально» или сохраните другой профиль.";
            }

            modePicker.SelectionChanged += (_, _) => Refresh();
            profiles.SelectionChanged += (_, _) => Refresh();
            Refresh();
            var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0) };
            var apply = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 88 };
            AutomationProperties.SetAutomationId(apply, "AutomaticRecognitionSaveButton");
            apply.Click += (_, _) =>
            {
                try
                {
                    var choice = (ModeChoice)modePicker.SelectedItem;
                    if (choice.Value == AiAccessMode.LocalOnly)
                    {
                        store.SavePolicy(AiAccessMode.LocalOnly, state.ActiveProfileId, state.Settings, null,
                            snapshot.PolicyRevision);
                    }
                    else
                    {
                        if (profiles.SelectedItem is not CloudProfile candidate)
                        {
                            terms.Text = "Выберите профиль с API-ключом.";
                            return;
                        }
                        if (!store.HasKey(candidate.Id))
                        {
                            terms.Text = "Для выбранного профиля не сохранён API-ключ.";
                            return;
                        }
                        store.SavePolicy(AiAccessMode.UseApi, candidate.Id,
                            state.Settings with { UseOwnApi = true, Primary = candidate.Id }, null,
                            snapshot.PolicyRevision);
                    }
                    window.DialogResult = true;
                }
                catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
                { MessageBox.Show(window, error.Message, "Настройки AI"); }
            };
            buttons.Children.Add(apply);
            buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0) });
            panel.Children.Add(buttons);
            window.ShowDialog();
        }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        { MessageBox.Show(owner, error.Message, "Настройки AI"); }
    }
}
