using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Domain.Library;

namespace DocSet.Desktop.Recognition;

internal static class AutomaticRecognitionHistory
{
    internal static void Show(Window owner, IReadOnlyList<AutomaticRecognitionEntry> entries,
        Func<Guid?, Requisite?, Task> applySaved, Action reanalyze,
        Func<AutomaticRecognitionEntry, Task<DocumentPageSelection?>> loadOriginal)
    {
        var text = entries.Count == 0 ? "Для документа пока нет записей распознавания." : string.Join("\n\n", entries.Select(entry =>
            $"{entry.At.ToLocalTime():g} · {entry.Detail}\nПопытка {entry.Id:N}\n" +
            $"Обработка · {TechnicalLabel(entry.TechnicalResult)}\nРеквизиты · {RequisitesLabel(entry.RequisitesState)}\n" +
            (entry.Cloud is { } cloud ? FormatCloud(cloud) : "") +
            (entry.Group is null ? "" : $"Экземпляр на листах {entry.Group.FirstPage}–{entry.Group.LastPage}\n") +
            (entry.Groups is { Count: > 1 } groups ? string.Join("\n", groups.Select(group =>
                $"Листы {group.FirstPage}–{group.LastPage} · {RequisiteRules.Label(group.Kind)} · выбраны {string.Join(", ", group.SelectedPages)}")) + "\n" : "") +
            (entry.SelectionReasons is null ? $"Выбраны листы {string.Join(", ", entry.Pages)}\n" :
                string.Join("\n", entry.SelectionReasons.Select(page => $"Лист {page.Key} · {page.Value}")) + "\n") +
            (entry is { Applied: true, AppliedFields: { Count: > 0 } applied } ? $"Ранее записано: {string.Join(", ", applied.Select(RequisiteRules.Label))}\n" : "") +
            (entry.Conflicts is { Count: > 0 } conflicts ? string.Join("\n", conflicts.Select(conflict =>
                $"{RequisiteRules.Label(conflict.Field)} · в карточке «{conflict.Current}», предложено «{conflict.Proposed}»")) + "\n" : "") +
            string.Join("\n\n", entry.Fields.Select(field => FormatOutcome(entry, field))) +
            (entry.Cloud is not null && entry.LocalFields is { Count: > 1 } local
                ? "\n\nЛокальные кандидаты\n" + string.Join("\n", local.Select(FormatField)) : "")));
        var window = DialogShell.CreateWindow(owner, "История распознавания", 700, 520, minWidth: 480, minHeight: 340);
        AutomationProperties.SetAutomationId(window, "AutomaticRecognitionHistoryWindow");
        var layout = new DockPanel { LastChildFill = true };
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(actions, Dock.Top);
        layout.Children.Add(actions);
        AddAction("Перепроверить и применить сохранённый ответ", () => _ = applySaved(null, null),
            entries.Any(entry => entry.MayApplyFields), "PrimaryButton");
        AddAction("Выбрать экземпляр или повторить…", reanalyze, true, "SegmentButton");
        if (entries.FirstOrDefault(entry => entry.Cloud?.Response?.DiagnosticSaved == true) is { } captured)
        {
            var show = new Button { Content = "Открыть диагностический ответ…", Margin = new Thickness(0, 0, 6, 4) };
            show.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
            show.Click += (_, _) => ShowDiagnostic(window, captured, loadOriginal);
            actions.Children.Add(show);
        }
        var choices = entries.Where(entry => entry.MayApplyFields).SelectMany(entry => entry.Fields
            .Where(field => field.Field is Requisite.Type or Requisite.Number or Requisite.Date or Requisite.ValidFrom or Requisite.Expiration &&
                field.Source is not null && (field.State == ValueState.Found || field.Verification == Verification.FormatValid ||
                    AutomaticRequisiteSchema.CanConfirmDateFromOriginal(field)))
            .Select(field => new SavedCandidate(entry, field))).ToArray();
        if (choices.Length > 0)
        {
            var selection = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            DockPanel.SetDock(selection, Dock.Top);
            var apply = new Button { Content = "Применить выбранный…", IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
            apply.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
            DockPanel.SetDock(apply, Dock.Right);
            selection.Children.Add(apply);
            var combo = new ComboBox { ItemsSource = choices };
            AutomationProperties.SetName(combo, "Кандидат из истории распознавания");
            combo.SelectionChanged += (_, _) => apply.IsEnabled = combo.SelectedItem is SavedCandidate;
            selection.Children.Add(combo);
            apply.Click += (_, _) =>
            {
                if (combo.SelectedItem is not SavedCandidate candidate ||
                    MessageBox.Show(window, "Сверьте реквизит с указанным листом оригинала.\n\n" +
                        FormatOutcome(candidate.Entry, candidate.Field) + "\n\nПрименить выбранное значение?",
                        "Подтверждение реквизита", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) != MessageBoxResult.Yes) return;
                window.Close();
                _ = applySaved(candidate.Entry.Id, candidate.Field.Field);
            };
            layout.Children.Add(selection);
        }
        var logBox = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        logBox.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        layout.Children.Add(logBox);
        var closeBtn = new Button { Content = "Закрыть", IsCancel = true };
        closeBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        closeBtn.Click += (_, _) => window.Close();
        window.Content = DialogShell.BuildLayout(
            "История распознавания",
            entries.Count == 0 ? "Записи распознавания для документа отсутствуют." : $"Записей в истории: {entries.Count}.",
            layout,
            [closeBtn]);
        window.ShowDialog();

        void AddAction(string label, Action action, bool enabled, string styleKey)
        {
            var button = new Button { Content = label, IsEnabled = enabled, Margin = new Thickness(0, 0, 6, 4) };
            button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
            button.Click += (_, _) => { window.Close(); action(); };
            actions.Children.Add(button);
        }
    }

    private sealed record SavedCandidate(AutomaticRecognitionEntry Entry, RecognizedField Field)
    {
        public override string ToString() =>
            $"{Entry.At.ToLocalTime():g} · {RequisiteRules.Label(Field.Field)} · {Field.Value ?? Field.RawValue ?? Field.Source?.Quote}";
    }

    internal static string FormatOutcome(AutomaticRecognitionEntry entry, RecognizedField field)
    {
        string source = field.SourceProvider switch
        {
            RecognitionProvider.LocalOcr => "локальный OCR",
            RecognitionProvider.LocalPdfText => "текст PDF",
            _ when field.Field == Requisite.PageCount => "подсчёт листов PDF",
            _ when entry.Cloud is { } cloud => cloud.Model + " · Vision",
            _ => "локальная обработка"
        };
        string verification = field.LocalEvidence switch
        {
            LocalEvidence.Confirmed => "значение подтверждено локально",
            LocalEvidence.NoConfirmation => "визуальное свидетельство, нужна сверка",
            LocalEvidence.OcrError => "ошибка OCR, нужна сверка визуального свидетельства",
            LocalEvidence.Conflict => "противоречие с локальным чтением",
            _ when field.Verification == Verification.Invalid => "не прошло проверку формата, смысла или свидетельства",
            _ when field.Verification == Verification.FormatValid => "проверка формата и свидетельства пройдена",
            _ => field.Note ?? "подтверждённое значение не получено"
        };
        string? blocked = entry.WriteBlocks?.FirstOrDefault(block => block.Field == field.Field)?.Reason;
        string write = entry is { Applied: true } && entry.AppliedFields?.Contains(field.Field) == true
            ? blocked is null ? "Записано в карточку при предыдущем применении." : $"Ранее записано в карточку. Повторная запись заблокирована. {blocked}"
            : "Не записано. " +
            (entry.PendingFields?.Contains(field.Field) == true || !entry.Applied && entry.AppliedFields?.Contains(field.Field) == true
                ? "Не удалось сохранить карточку." :
                blocked ??
                entry.Conflicts?.Where(conflict => conflict.Field == field.Field)
                    .Select(conflict => $"В карточке уже указано «{conflict.Current}».").FirstOrDefault() ??
                field.Note ?? (entry.MayApplyFields ? "Сохранённый результат можно перепроверить по оригиналу." : entry.Detail));
        string user = entry.UserConfirmedFields?.Contains(field.Field) == true ? "\nПодтверждено пользователем." : "";
        string local = field is { LocalEvidence: LocalEvidence.Conflict, LocalSource: { } reading }
            ? $"\nЛокальное чтение · лист {reading.Page}\n{reading.Quote}" : "";
        return $"{FormatField(field)}\nИсточник · {source}\nПроверка · {verification}{local}{user}\n{write}";
    }

    private static string TechnicalLabel(RecognitionTechnicalResult result) => result switch
    {
        RecognitionTechnicalResult.Received => "Ответ получен",
        RecognitionTechnicalResult.InvalidResponse => "Некорректный ответ",
        RecognitionTechnicalResult.ApiError => "Ошибка API",
        RecognitionTechnicalResult.LocalError => "Ошибка локальной обработки",
        RecognitionTechnicalResult.Cancelled => "Отмена",
        RecognitionTechnicalResult.Uncertain => "Исход неизвестен",
        _ => "Локальная обработка"
    };

    private static string RequisitesLabel(RecognitionRequisitesState state) => state switch
    {
        RecognitionRequisitesState.Filled => "Заполнены",
        RecognitionRequisitesState.Partial => "Заполнены частично",
        RecognitionRequisitesState.Review => "Требуют проверки",
        _ => "Не найдены"
    };

    private static string FormatCloud(CloudOperation cloud)
    {
        string text = $"{cloud.Model} · {(cloud.Mode == CloudRecognitionMode.DirectVision ? "Vision" : "OCR + Vision")}\n";
        if (cloud.Route is { } route)
            text += $"{route} · {cloud.PromptVersion} · {cloud.Output} · лимит {cloud.MaxOutputTokens}\n";
        if (cloud.ModelJsonParsed is { } parsed)
            text += parsed ? "JSON модели прочитан.\n" : "Ошибка чтения JSON модели.\n";
        if (cloud.Response is { } response)
        {
            text += $"HTTP {response.HttpStatus}";
            if (response.FinishReason is { } finish) text += $" · finish_reason · {finish}";
            if (response.ResponseId is { } id) text += $" · {id}";
            text += "\n";
            if (response.ResponseSha256 is { } sha) text += $"SHA-256 · {sha}\n";
            if (response.DiagnosticSaved == false) text += "Не удалось сохранить защищённую копию ответа.\n";
        }
        if (cloud.Usage is { } usage)
        {
            text += $"Токены · вход {usage.InputTokens?.ToString() ?? "—"} · общий выход {usage.OutputTokens?.ToString() ?? "—"}";
            if (usage.ReasoningTokens is { } reasoning) text += $" · из них рассуждение {reasoning}";
            if (usage.VisibleOutputTokens is { } visible) text += $" · ответ {visible}";
            if (usage.TotalTokens is { } total) text += $" · всего {total}";
            text += "\n";
        }
        if (cloud.Response is not null || cloud.Usage is not null)
            text += cloud.Usage?.ActualUsd is { } cost ? $"Стоимость · {cost:G} USD\n" : "Стоимость не сообщена.\n";
        if (cloud.Problems is { Count: > 0 }) text += "Замечания при первоначальной обработке ответа\n";
        foreach (var problem in cloud.Problems ?? [])
            text += $"{problem.Stage} · {problem.Code} · {problem.Path}\n";
        return text;
    }

    private static void ShowDiagnostic(Window owner, AutomaticRecognitionEntry entry,
        Func<AutomaticRecognitionEntry, Task<DocumentPageSelection?>> loadOriginal)
    {
        string? response;
        try { response = new CloudProfileStore().ReadDiagnosticResponse(entry.Cloud?.Id ?? entry.Id); }
        catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error))
        {
            MessageBox.Show(owner, "Windows не удалось открыть защищённый ответ.", "Диагностика AI");
            return;
        }
        if (response is null)
        {
            MessageBox.Show(owner, "Сохранённый ответ отсутствует или уже удалён.", "Диагностика AI");
            return;
        }
        var layout = new DockPanel { LastChildFill = true };
        var replay = new Button { Content = "Сравнить разбор локально", HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8) };
        replay.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        DockPanel.SetDock(replay, Dock.Top);
        layout.Children.Add(replay);
        var text = new TextBox { Text = response, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        text.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        layout.Children.Add(text);
        var window = DialogShell.CreateWindow(owner, $"Ответ модели · {entry.Id:N}", 700, 500, minWidth: 460, minHeight: 340);
        var closeDiag = new Button { Content = "Закрыть", IsCancel = true };
        closeDiag.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        closeDiag.Click += (_, _) => window.Close();
        window.Content = DialogShell.BuildLayout(
            "Диагностический ответ модели",
            $"Попытка {entry.Id:N} · зашифрованный локальный снимок (хранится до 7 дней).",
            layout,
            [closeDiag]);
        replay.Click += async (_, _) =>
        {
            replay.IsEnabled = false;
            DocumentPageSelection? original = null;
            try { original = await loadOriginal(entry); }
            catch (Exception error) when (CloudProfilesDialog.IsSettingsError(error)) { }
            int pageCount = original?.Pages.Count ?? entry.Fields.Concat(entry.LocalFields ?? [])
                .Where(field => field.Field == Requisite.PageCount)
                .Select(field => int.TryParse(field.Value, out int pages) ? pages : 0)
                .Append(entry.Pages.DefaultIfEmpty(1).Max()).Max();
            try
            {
                var result = CloudRecognition.ReplayRequisiteResponse(response, entry.Pages, pageCount, original,
                    entry.Group?.Kind ?? RecognizedKind.Other);
                text.Text = (original is null ? "Сверка по страницам и цитатам из истории. Исходный текст PDF недоступен.\n" : "") +
                    FormatReplay("Ручное распознавание", result.Manual) + "\n\n" +
                    FormatReplay("Автоматическое распознавание", result.Automatic) + "\n\nОтвет модели\n" + response;
            }
            catch (ArgumentException error) { text.Text = error.Message + "\n\n" + response; }
            finally { replay.IsEnabled = true; }
        };
        window.ShowDialog();
    }

    private static string FormatReplay(string label, CloudParserReplay replay)
    {
        string json = replay.Problems.Any(problem => problem.Stage == CloudResponseStage.Json)
            ? "Ошибка JSON" : "JSON прочитан";
        string outcome = replay.Kind is { } kind ? RequisiteRules.Label(kind) : "Структура отклонена";
        return $"{label} · {json} · {outcome}\n" +
            (replay.Ambiguous == true ? "Автоматическая запись заблокирована правилами проверки.\n" : "") +
            string.Join("\n", replay.Problems.Select(problem => $"{problem.Stage} · {problem.Code} · {problem.Path}")
                .Concat(replay.Fields.Where(field => field.Field is not (Requisite.PageCount or Requisite.Standards)).Select(FormatField)));
    }

    private static string FormatField(RecognizedField field)
    {
        string value = field.Value ?? (field.State switch
        {
            ValueState.NotApplicable => field.StructuredDate?.State == DocumentDateState.Indefinite ? "бессрочно" : "не применимо",
            ValueState.Absent => "не указано",
            ValueState.Unreadable => "не удалось прочитать",
            ValueState.NotFound when field.RawValue == "not_stated" => "не найдено",
            _ => field.RawValue ?? "не найдено"
        });
        string label = field.DateMeaning is { } meaning
            ? MaterialDocumentDates.DateMeaningLabel(meaning) : RequisiteRules.Label(field.Field);
        string text = $"{label} — {value}";
        if (field.DatePrecision is { } precision)
            text += " · " + (precision == DocumentDatePrecision.Day ? "точность до дня" :
                precision == DocumentDatePrecision.Month ? "точность до месяца" : "точность до года");
        if (field.State == ValueState.Unreadable || field.Verification == Verification.Invalid ||
            field.State == ValueState.Found && field.Verification == Verification.Review) text += " · на проверке";
        if (field.Note is { } note) text += $"\n{note}";
        if (field.Source is { } source)
        {
            text += $" · лист {source.Page}\n{source.Quote}";
            if (source.Context is { } context) text += $"\nРаздел или подпись · {context}";
        }
        foreach (var number in field.NumberCandidates ?? [])
            text += $"\nВизуальное чтение: {number.Raw}\nНормализованное: {number.Normalized ?? "—"}";
        return text;
    }
}
