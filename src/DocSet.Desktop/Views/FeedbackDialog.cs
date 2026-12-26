using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using DocSet.Desktop.Feedback;
using DocSet.Desktop.Controls;

namespace DocSet.Desktop.Views;

internal static class FeedbackDialog
{
    internal static FeedbackSubmission? Show(Window owner, string activeSection)
    {
        FeedbackSubmission? submission = null;
        var store = new FeedbackStore();
        var window = DialogShell.CreateWindow(owner, "Обратная связь", 680, 640, minWidth: 520, minHeight: 480);
        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        const string diagnosticLabel = "Приложить безопасные технические сведения (по умолчанию выключено)";
        var diagnostic = new CheckBox
        {
            Content = new TextBlock { Text = diagnosticLabel, TextWrapping = TextWrapping.Wrap },
            IsChecked = false,
            Margin = new Thickness(0, 4, 0, 8),
        };
        AutomationProperties.SetName(diagnostic, diagnosticLabel);
        AutomationProperties.SetAutomationId(diagnostic, "FeedbackDiagnosticsConsent");
        var save = new Button { Content = "Сохранить локально", IsDefault = true, MinWidth = 140, Margin = new Thickness(4) };
        var send = new Button { Content = "Отправить…", MinWidth = 105, Margin = new Thickness(4) };
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 80, Margin = new Thickness(4) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(save);
        actions.Children.Add(send);
        actions.Children.Add(cancel);
        footer.Children.Add(diagnostic);
        footer.Children.Add(actions);
        root.Children.Add(footer);
        var content = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var kind = new ComboBox { ItemsSource = new[] { "Ошибка", "Неудобство интерфейса", "Улучшение", "Новая функция" }, SelectedIndex = 0, Margin = new Thickness(0, 4, 0, 10) };
        var title = new TextBox { MaxLength = 160, Height = 32, Margin = new Thickness(0, 4, 0, 10) };
        var description = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 130, MaxLength = 20000,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 10) };
        void Field(string label, UIElement element) { content.Children.Add(new TextBlock { Text = label }); content.Children.Add(element); }
        Field("Тип обращения", kind); Field("Краткое название", title); Field("Описание", description);
        var files = new ListBox { MinHeight = 90, AllowDrop = true };
        var paths = new List<string>();
        var transientImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void RefreshFiles() { files.Items.Clear(); foreach (var p in paths) { var i = new FileInfo(p); files.Items.Add($"{i.Name} · {i.Length / 1024d:0.#} КБ"); } }
        void AddFiles(IEnumerable<string> values) { foreach (var p in values) if (File.Exists(p) && !paths.Contains(p, StringComparer.OrdinalIgnoreCase)) paths.Add(p); RefreshFiles(); }
        var add = new Button { Content = "Добавить файлы…", Margin = new Thickness(0, 4, 4, 4) };
        var remove = new Button { Content = "Удалить выбранное", Margin = new Thickness(4) };
        add.Click += (_, _) => { var picker = new OpenFileDialog { Multiselect = true, Title = "Выберите вложения" }; if (picker.ShowDialog(window) == true) AddFiles(picker.FileNames); };
        remove.Click += (_, _) =>
        {
            if (files.SelectedIndex < 0) return;
            string selected = paths[files.SelectedIndex];
            try
            {
                if (transientImages.Contains(selected) && File.Exists(selected)) File.Delete(selected);
                transientImages.Remove(selected);
                paths.RemoveAt(files.SelectedIndex);
            }
            catch (IOException ex) { MessageBox.Show(window, $"Не удалось удалить временный файл изображения: {ex.Message}", "Вложение", MessageBoxButton.OK, MessageBoxImage.Warning); }
            RefreshFiles();
        };
        files.DragEnter += (_, e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        files.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped) AddFiles(dropped); };
        content.Children.Add(new TextBlock { Text = "Вложения · перетащите файлы сюда или вставьте изображение через Ctrl+V" });
        var fileButtons = new WrapPanel(); fileButtons.Children.Add(add); fileButtons.Children.Add(remove); content.Children.Add(fileButtons); content.Children.Add(files);
        var preview = new Image { MaxHeight = 180, MaxWidth = 320, Stretch = System.Windows.Media.Stretch.Uniform };
        var previewFrame = new Border { Child = preview, MinHeight = 8, Margin = new Thickness(0, 4, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
        content.Children.Add(previewFrame);
        files.SelectionChanged += (_, _) =>
        {
            preview.Source = null;
            if (files.SelectedIndex < 0) { previewFrame.MinHeight = 8; return; }
            string path = paths[files.SelectedIndex];
            if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetExtension(path).Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            { previewFrame.MinHeight = 8; return; }
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.UriSource = new Uri(path); bitmap.EndInit(); bitmap.Freeze();
                preview.Source = bitmap;
                previewFrame.MinHeight = 90;
            }
            catch (Exception)
            { previewFrame.MinHeight = 8; }
        };
        content.Children.Add(new TextBlock { Text = "Не прикладывайте рабочие базы или документы с персональными и финансовыми данными.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        AutomationProperties.SetAutomationId(save, "FeedbackSaveButton");
        AutomationProperties.SetAutomationId(send, "FeedbackSendButton");
        FeedbackReport? SaveReport()
        {
            try
            {
                var types = new[] { FeedbackKind.Bug, FeedbackKind.Usability, FeedbackKind.Enhancement, FeedbackKind.Feature };
                return store.Save(types[kind.SelectedIndex], title.Text, description.Text, paths, diagnostic.IsChecked == true,
                    diagnostic.IsChecked == true ? FeedbackDiagnostics.Capture(activeSection,
                        System.Windows.Media.VisualTreeHelper.GetDpi(owner).DpiScaleX,
                        ViewModels.UiSettings.Current.TableRowHeight,
                        (owner.DataContext as ViewModels.ShellViewModel)?.BackgroundTasks.FirstOrDefault(task => task.IsRunning)?.Category ?? "unknown") : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            { MessageBox.Show(window, ex.Message, "Не удалось сохранить обращение", MessageBoxButton.OK, MessageBoxImage.Warning); return null; }
        }
        save.Click += (_, _) =>
        {
            var report = SaveReport();
            if (report is null) return;
            submission = new FeedbackSubmission(report.Id, false);
                MessageBox.Show(window, $"Обращение {report.DisplayId} сохранено локально. Оно не отправлено в интернет.\n\nХранилище: {store.Root}", "Обратная связь", MessageBoxButton.OK, MessageBoxImage.Information);
                window.DialogResult = true;
        };
        send.Click += (_, _) =>
        {
            string attachmentSummary = paths.Count == 0 ? "Вложений нет." : "Вложения:\n" + string.Join("\n", paths.Select(path => $"• {Path.GetFileName(path)} ({new FileInfo(path).Length / 1024d:0.#} КБ)"));
            string consent = $"После подтверждения DocSet отправит обращение в приватный репозиторий GitHub Issues и выбранные файлы в Google Drive.\n\n{attachmentSummary}\n\nДиагностика: {(diagnostic.IsChecked == true ? "будет приложена" : "не включена")}. Локальная копия сохранится до подтверждения всех этапов доставки. Продолжить?";
            if (MessageBox.Show(window, consent, "Подтвердите отправку обратной связи", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var report = SaveReport();
            if (report is null) return;
            submission = new FeedbackSubmission(report.Id, true);
            window.DialogResult = true;
        };
        window.Content = root;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            string? temp = null;
            try
            {
                if (!Clipboard.ContainsImage()) return;
                var image = Clipboard.GetImage();
                if (image is null) return;
                temp = Path.Combine(Path.GetTempPath(), "DocSet-feedback-" + Guid.NewGuid().ToString("N") + ".png");
                using (var stream = File.Create(temp)) new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } }.Save(stream);
                transientImages.Add(temp);
                AddFiles([temp]);
                e.Handled = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
            {
                try { if (temp is not null && File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                MessageBox.Show(window, $"Не удалось добавить изображение из буфера: {ex.Message}", "Обратная связь", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        window.Closed += (_, _) =>
        {
            foreach (string temp in transientImages) { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        };
        window.ShowDialog();
        return submission;
    }
}
