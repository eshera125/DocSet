using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.Library;
using DocSet.Application.Recognition;
using DocSet.Desktop.Controls;
using DocSet.Desktop.Views;
using DocSet.Documents.Pdf;
using DocSet.Domain.Library;
using RecognitionBlock = DocSet.Application.Recognition.TextBlock;
using Path = System.IO.Path;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DocSet.Desktop.Recognition;

internal static class RecognitionReviewDialog
{
    private sealed record PageRow(RecognitionInputPage Input)
    {
        public string Label => $"{Input.Result.Source.OriginalName} · стр. {Input.Page}";
    }

    private sealed record MaterialRow(ObjectMaterial Material, string Label);
    private sealed record DocumentRow(MaterialDocument? Document, string Label);
    private sealed record KindRow(RecognizedKind Kind, string Label);
    private sealed record StateRow(ValueState State, string Label);

    private sealed class FieldRow(RecognizedField field, PageRow? page, RecognitionBlock? block)
    {
        public RecognizedField Original { get; set; } = field;
        public PageRow? Page { get; } = page;
        public RecognitionBlock? Block { get; } = block;
        public string Name => RequisiteRules.Label(Original.Field);
        public string Value { get; set; } = field.Value ?? "";
        public ValueState State { get; set; } = field.State;
        public NumberCandidate? ChosenNumber { get; set; }
        public List<RegistryCheck> Checks { get; } = (field.RegistryChecks ?? []).ToList();
        public string Source => Original.Source?.Quote ?? Original.Note ?? "";
        public string PageName => Page?.Label ?? "";
        public string Confidence => Block?.Confidence is { } score
            ? $"{score.Percent:F1}% · {score.Origin}"
            : Page?.Input.Result.Pages[Page.Input.Page - 1].Provider == RecognitionProvider.LocalPdfText
                ? "Оценка недоступна · текст PDF" : "Оценка недоступна · источник без оценки";
        public string Status => Original.Verification switch
        {
            Verification.FormatValid => "Формат допустим",
            Verification.Invalid => "Проверьте формат",
            _ => "На проверку"
        };
    }

    private static readonly StateRow[] States =
    [
        new(ValueState.Found, "Найдено"), new(ValueState.Absent, "Отсутствует"),
        new(ValueState.Unreadable, "Не читается"), new(ValueState.NotFound, "Не найдено"),
        new(ValueState.NotApplicable, "Неприменимо")
    ];

    public static bool Show(Window owner, ObjectData data, IRecognitionStore store, IPageImages images,
        RequisiteRules rules, ProposedPageGroup group, ObjectMaterial? material = null, bool preserveOriginal = false,
        bool lockMaterial = false, IMaterialPdfPreparer? preparer = null)
    {
        bool cloud = group.Sources.Count == 1 && group.Sources[0].Cloud is not null;
        var effectivePreparer = MaterialPdfPreparerFactory.WrapOffThread(preparer ?? MaterialPdfPreparerFactory.CreateDefault());
        preserveOriginal |= cloud && MaterialAttachmentSourceExtensions.IsPdf(group.Sources[0].Source.Path);
        var window = DialogShell.CreateWindow(owner, "Проверка распознанного документа", 1320, 820, minWidth: 740, minHeight: 500);
        AutomationProperties.SetAutomationId(window, "RecognitionReviewWindow");
        var layout = new DockPanel { LastChildFill = true };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        FileCenterUi.Place(layout, header, Dock.Top);
        var information = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 72 };
        information.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        var warnings = group.Sources.SelectMany(result => result.Errors.Concat(result.Warnings)).Distinct().Take(4);
        information.Text = string.Join("\n", new[] { group.Reason }.Concat(warnings).Where(message => message.Length > 0));
        if (information.Text.Length > 0)
            header.Children.Add(information);
        var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        header.Children.Add(options);
        var kinds = Enum.GetValues<RecognizedKind>().Select(kind => new KindRow(kind, RequisiteRules.Label(kind))).ToArray();
        var kindChoice = Combo(options, "Тип документа", kinds, nameof(KindRow.Label), 195);
        var other = new TextBox { MinWidth = 175, Margin = new Thickness(0, 16, 8, 4), VerticalAlignment = VerticalAlignment.Bottom, ToolTip = "Наименование иного типа" };
        other.SetResourceReference(FrameworkElement.StyleProperty, "FieldBox");
        AutomationProperties.SetName(other, "Наименование иного типа");
        options.Children.Add(other);
        var materialChoice = Combo(options, "Материал объекта", data.Catalog.ObjectMaterials
            .Select(material => new MaterialRow(material, data.Catalog.ObjectNameOf(material))).ToArray(), nameof(MaterialRow.Label), 200);
        var documentChoice = Combo(options, "Действие с документом", Array.Empty<DocumentRow>(), nameof(DocumentRow.Label), 200);
        materialChoice.SelectionChanged += (_, _) =>
        {
            var documents = (materialChoice.SelectedItem as MaterialRow)?.Material.Documents
                .Select(document => new DocumentRow(document, $"Прикрепить к {document.Kind} {document.Number}")) ?? [];
            documentChoice.ItemsSource = new[] { new DocumentRow(null, "Создать новый документ") }.Concat(documents).ToArray();
            documentChoice.SelectedIndex = 0;
        };
        if (lockMaterial) materialChoice.IsEnabled = false;
        if (material is not null)
            materialChoice.SelectedItem = materialChoice.Items.Cast<MaterialRow>().FirstOrDefault(row => row.Material.Id == material.Id);
        else if (materialChoice.Items.Count == 1) materialChoice.SelectedIndex = 0;

        var confirmRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var confirmed = new CheckBox { Content = "Сверено с оригиналом", Margin = new Thickness(0, 2, 14, 2), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(confirmed, "RecognitionReviewConfirmedCheck");
        confirmRow.Children.Add(confirmed);
        var grouping = new CheckBox { Content = "Подтверждаю состав и порядок страниц", Margin = new Thickness(0, 2, 14, 2),
            VerticalAlignment = VerticalAlignment.Center, Visibility = group.ConfirmGrouping ? Visibility.Visible : Visibility.Collapsed };
        confirmRow.Children.Add(grouping);
        FileCenterUi.Place(layout, confirmRow, Dock.Bottom);

        var save = new Button { Content = "Импортировать", IsDefault = true };
        save.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(save, "RecognitionReviewImportButton");
        var closeBtn = new Button { Content = "Закрыть", IsCancel = true };
        closeBtn.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        closeBtn.Click += (_, _) => window.Close();

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "RecognitionReviewStatusText");

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210), MinWidth = 150 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 280 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 220 });
        layout.Children.Add(body);
        var pageLayout = new DockPanel();
        Grid.SetColumn(pageLayout, 0);
        body.Children.Add(pageLayout);
        var order = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (preserveOriginal) order.Visibility = Visibility.Collapsed;
        FileCenterUi.Place(pageLayout, order, Dock.Bottom);
        var list = new ListBox { DisplayMemberPath = nameof(PageRow.Label) };
        AutomationProperties.SetName(list, "Порядок страниц");
        pageLayout.Children.Add(list);
        body.Children.Add(MakeSplitter(1));

        var fields = FileCenterUi.Table("Реквизиты для проверки");
        AutomationProperties.SetAutomationId(fields, "RecognitionReviewFieldsGrid");
        fields.IsReadOnly = false;
        fields.SelectionMode = DataGridSelectionMode.Single;
        var fieldLayout = new DockPanel();
        Grid.SetColumn(fieldLayout, 2);
        body.Children.Add(fieldLayout);
        var numberPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        FileCenterUi.Place(fieldLayout, numberPanel, Dock.Bottom);
        var numberChoices = new ComboBox { DisplayMemberPath = nameof(NumberOption.Label), MaxDropDownHeight = 250 };
        AutomationProperties.SetName(numberChoices, "Кандидаты номера");
        numberPanel.Children.Add(numberChoices);
        var candidateDetails = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        candidateDetails.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        AutomationProperties.SetName(candidateDetails, "Доказательства номера и статус реестра");
        numberPanel.Children.Add(new ScrollViewer { Content = candidateDetails, MaxHeight = 115,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var candidateActions = new WrapPanel();
        numberPanel.Children.Add(candidateActions);
        var chooseNumber = new Button { Content = "Подставить номер", Margin = new Thickness(0, 0, 6, 4) };
        chooseNumber.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        candidateActions.Children.Add(chooseNumber);
        var checkRegistry = new Button { Content = "Сверить с Росаккредитацией…", Margin = new Thickness(0, 0, 6, 4) };
        checkRegistry.SetResourceReference(FrameworkElement.StyleProperty, "SegmentButton");
        candidateActions.Children.Add(checkRegistry);
        fieldLayout.Children.Add(fields);
        FileCenterUi.Column(fields, "Реквизит", nameof(FieldRow.Name), 140);
        fields.Columns[0].IsReadOnly = true;
        fields.Columns.Add(new DataGridTextColumn { Header = "Значение", Binding = new Binding(nameof(FieldRow.Value)), Width = 155 });
        fields.Columns.Add(new DataGridComboBoxColumn
        {
            Header = "Состояние", ItemsSource = States, DisplayMemberPath = nameof(StateRow.Label), SelectedValuePath = nameof(StateRow.State),
            SelectedValueBinding = new Binding(nameof(FieldRow.State)), Width = 110
        });
        FileCenterUi.Column(fields, "Проверка", nameof(FieldRow.Status), 135);
        FileCenterUi.Column(fields, "Источник", nameof(FieldRow.Source), 210);
        FileCenterUi.Column(fields, "Страница", nameof(FieldRow.PageName), 160);
        FileCenterUi.Column(fields, "Уверенность OCR", nameof(FieldRow.Confidence), 185);
        foreach (var column in fields.Columns.Skip(3)) column.IsReadOnly = true;
        body.Children.Add(MakeSplitter(3));

        var preview = new Viewbox { Stretch = Stretch.Uniform, Margin = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(preview, "Предпросмотр страницы");
        var previewBorder = new Border { BorderThickness = new Thickness(1), Child = preview };
        previewBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        previewBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        previewBorder.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        Grid.SetColumn(previewBorder, 4);
        body.Children.Add(previewBorder);

        window.Content = DialogShell.BuildLayout(
            "Проверка распознанного документа",
            "Сверьте распознанные реквизиты с исходным листом, при необходимости поправьте значения и подтвердите импорт.",
            layout,
            [closeBtn, save],
            status);

        var pages = group.Sources.SelectMany(result => result.Pages.Select(page => new PageRow(new(result, page.Number)))).ToList();
        var registryChecks = new List<RegistryCheck>();
        FieldRow[] values = [];
        bool importing = false;
        bool closing = false;
        int previewRequest = 0;
        Task previewWork = Task.CompletedTask;
        using var lifetime = new CancellationTokenSource();

        void RefreshFields(bool useOriginal)
        {
            var ordered = pages.Select((item, index) => item.Input.Result.Pages[item.Input.Page - 1] with { Number = index + 1 }).ToArray();
            useOriginal |= group.Sources.Count == 1 && group.Sources[0].DetailsRemoved &&
                ordered.Length == group.Sources[0].Pages.Count;
            var kind = useOriginal ? group.Sources[0].Kind : rules.Classify(ordered);
            var scanned = useOriginal ? group.Sources[0].Fields : rules.Extract(kind, ordered);
            if (!useOriginal && (RegistrationNumberParser.IsRegistration(kind) || kind == RecognizedKind.Passport))
            {
                var modelNumbers = pages.Where(page => page.Input.Result.Kind == kind).SelectMany(page => (page.Input.Result.Fields
                    .FirstOrDefault(field => field.Field == Requisite.Number)?.NumberCandidates ?? [])
                    .Where(candidate => candidate.Provider == RecognitionProvider.Ollama && candidate.Source.Page == page.Input.Page)
                    .Select(candidate => candidate with { Source = candidate.Source with { Page = pages.IndexOf(page) + 1 } })).ToArray();
                scanned = scanned.Select(field => field.Field == Requisite.Number && modelNumbers.Any()
                    ? RegistrationNumberEvidence.Resolve(field, (field.NumberCandidates ?? []).Concat(modelNumbers).ToArray())
                    : field).ToArray();
            }
            kindChoice.SelectedItem = kinds.Single(item => item.Kind == kind);
            if (cloud && kind == RecognizedKind.Other) other.Text = RequisiteRules.Label(kind);
            values = scanned.Where(field => field.Field is not (Requisite.Type or Requisite.PageCount)).Select(field =>
            {
                var page = field.Source is { Page: > 0 } location && location.Page <= pages.Count ? pages[location.Page - 1] : null;
                var block = page is not null && field.Source!.Block is { } index
                    ? page.Input.Result.Pages[page.Input.Page - 1].Blocks.ElementAtOrDefault(index) : null;
                var row = new FieldRow(field, page, block);
                if (field.Field == Requisite.Number) row.Checks.AddRange(registryChecks);
                return row;
            }).ToArray();
            fields.ItemsSource = values;
            RefreshNumbers();
        }
        void RefreshPages(int selection)
        {
            list.ItemsSource = pages.ToArray();
            list.SelectedIndex = Math.Clamp(selection, -1, pages.Count - 1);
        }
        void Move(int delta)
        {
            int from = list.SelectedIndex;
            int to = from + delta;
            if (from < 0 || to < 0 || to >= pages.Count) return;
            if (!fields.CommitEdit(DataGridEditingUnit.Row, true)) return;
            (pages[from], pages[to]) = (pages[to], pages[from]);
            grouping.Visibility = Visibility.Visible;
            grouping.IsChecked = false;
            RefreshPages(to);
            if (NumberField() is { } number)
            {
                NumberCandidate Remap(NumberCandidate candidate)
                {
                    int page = candidate.Source.Page - 1;
                    return candidate with { Source = candidate.Source with { Page = (page == from ? to : page == to ? from : page) + 1 } };
                }
                number.Original = number.Original with { NumberCandidates = number.Original.NumberCandidates?.Select(Remap).ToArray() };
                if (number.ChosenNumber is { } chosen) number.ChosenNumber = Remap(chosen);
                RefreshNumbers();
            }
        }
        FileCenterUi.Button(order, "Выше", (_, _) => Move(-1));
        FileCenterUi.Button(order, "Ниже", (_, _) => Move(1));
        FileCenterUi.Button(order, "Убрать из группы", (_, _) =>
        {
            if (pages.Count <= 1 || list.SelectedIndex < 0) return;
            int index = list.SelectedIndex;
            pages.RemoveAt(index);
            grouping.Visibility = Visibility.Visible;
            grouping.IsChecked = false;
            RefreshPages(index);
            RefreshFields(false);
        });
        FileCenterUi.Button(order, "Вернуть страницы", (_, _) =>
        {
            pages = group.Sources.SelectMany(result => result.Pages.Select(page => new PageRow(new(result, page.Number)))).ToList();
            grouping.IsChecked = false;
            RefreshPages(0);
            RefreshFields(group.Sources.Count == 1);
        });

        void ShowPage(PageRow? selected, PageRegion? highlight)
        {
            if (selected is null) return;
            previewWork = Render(previewWork, ++previewRequest, selected, highlight);
        }
        async Task Render(Task previous, int request, PageRow selected, PageRegion? highlight)
        {
            await previous;
            if (request != previewRequest || closing) return;
            try
            {
                var address = new PageAddress(selected.Input.Result.Source.Path, selected.Input.Page);
                // Дожидаемся нативного WinRT-вызова перед закрытием окна. Устаревший кадр не отображаем.
                var image = await Task.Run(() => images.RenderAsync(address, CancellationToken.None));
                if (request != previewRequest || closing) return;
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
                        Width = image.Width * highlight.Width, Height = image.Height * highlight.Height,
                        Stroke = Brushes.DarkOrange, StrokeThickness = 8, Fill = new SolidColorBrush(Color.FromArgb(65, 255, 180, 0))
                    };
                    Canvas.SetLeft(rect, image.Width * highlight.X);
                    Canvas.SetTop(rect, image.Height * highlight.Y);
                    canvas.Children.Add(rect);
                }
                preview.Child = canvas;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = "Предпросмотр. " + error.Message; }
        }
        list.SelectionChanged += (_, _) => ShowPage(list.SelectedItem as PageRow, null);
        fields.SelectionChanged += (_, _) =>
        {
            if (fields.SelectedItem is FieldRow { Page: { } page } field)
                ShowPage(page, field.Original.NumberCandidates?.FirstOrDefault()?.Region ?? field.Block?.Region);
        };
        kindChoice.SelectionChanged += (_, _) =>
        {
            other.Visibility = (kindChoice.SelectedItem as KindRow)?.Kind == RecognizedKind.Other ? Visibility.Visible : Visibility.Collapsed;
            RefreshNumberDetails();
        };
        FieldRow? NumberField() => values.SingleOrDefault(row => row.Original.Field == Requisite.Number);
        void RefreshNumbers()
        {
            var candidates = NumberField()?.Original.NumberCandidates ?? [];
            numberChoices.ItemsSource = candidates.Select(candidate => new NumberOption(candidate)).ToArray();
            numberChoices.SelectedIndex = candidates.Count > 0 ? 0 : -1;
            RefreshNumberDetails();
        }
        void RefreshNumberDetails()
        {
            var row = NumberField();
            var candidate = (numberChoices.SelectedItem as NumberOption)?.Candidate;
            bool registry = !cloud && kindChoice.SelectedItem is KindRow kind && RegistrationNumberParser.IsRegistration(kind.Kind);
            numberPanel.Visibility = registry || candidate is not null ? Visibility.Visible : Visibility.Collapsed;
            numberChoices.Visibility = candidate is not null ? Visibility.Visible : Visibility.Collapsed;
            chooseNumber.IsEnabled = candidate is not null;
            checkRegistry.Visibility = registry ? Visibility.Visible : Visibility.Collapsed;
            if (candidate is null || row is null)
            {
                candidateDetails.Text = row?.Checks.LastOrDefault() is { } manual
                    ? $"{manual.SearchedNumber} · {RegistrySummary(manual)}"
                    : "Требуется проверка. Введите номер по оригиналу.";
                return;
            }
            if (candidate.Source.Page < 1 || candidate.Source.Page > pages.Count) return;
            string value = candidate.Normalized ?? candidate.Raw;
            var result = cloud ? null : row.Checks.LastOrDefault(check => RosaccreditationRegistry.IsExact(check.SearchedNumber, value));
            string origin = candidate.Provider == RecognitionProvider.Ollama ? "Предложение Ollama" :
                candidate.Provider == RecognitionProvider.LocalPdfText ? "Текст PDF" :
                cloud ? "Визуальное чтение AI" : "Исходное OCR";
            string reliability = cloud ? "Сверьте с оригиналом" : ReliabilityLabel(
                RosaccreditationRegistry.Reliability(candidate, row.Original.NumberCandidates ?? [], row.Checks));
            string area = candidate.Region is { } region ? $", область {region.X:P0} / {region.Y:P0} · {region.Width:P0} × {region.Height:P0}" : "";
            candidateDetails.Text = $"{origin} — {candidate.Raw}\n" +
                $"Нормализованный вариант — {candidate.Normalized ?? "требуется сверка"}\n" +
                $"{reliability} · {pages[candidate.Source.Page - 1].Label}{area}" +
                (candidate.Confidence is { } score ? $" · OCR {score.Percent:F1}%" : "") + $"\n{candidate.Basis}" +
                (result is null ? "" : "\n" + RegistrySummary(result));
        }
        numberChoices.SelectionChanged += (_, _) =>
        {
            RefreshNumberDetails();
            if (numberChoices.SelectedItem is NumberOption { Candidate: var candidate } &&
                candidate.Source.Page >= 1 && candidate.Source.Page <= pages.Count)
                ShowPage(pages[candidate.Source.Page - 1], candidate.Region);
        };
        chooseNumber.Click += (_, _) =>
        {
            if (NumberField() is not { } row || numberChoices.SelectedItem is not NumberOption { Candidate: var candidate } ||
                !fields.CommitEdit(DataGridEditingUnit.Row, true)) return;
            row.Value = candidate.Normalized ?? candidate.Raw;
            row.State = ValueState.Found;
            row.ChosenNumber = candidate;
            fields.Items.Refresh();
            confirmed.IsChecked = false;
        };
        checkRegistry.Click += async (_, _) =>
        {
            if (NumberField() is not { } row || kindChoice.SelectedItem is not KindRow kind ||
                !fields.CommitEdit(DataGridEditingUnit.Row, true)) return;
            var candidate = (numberChoices.SelectedItem as NumberOption)?.Candidate;
            string number = candidate?.Normalized ?? candidate?.Raw ?? row.Value;
            if (string.IsNullOrWhiteSpace(number)) { status.Text = "Укажите номер для сверки."; return; }
            var type = kind.Kind == RecognizedKind.Certificate ? CertificateRegistryType.RosaccreditationCertificates :
                CertificateRegistryType.RosaccreditationDeclarations;
            var variants = (row.Original.NumberCandidates ?? []).SelectMany(item => new[] { item.Normalized, item.Raw })
                .OfType<string>().Concat([row.Value]).ToArray();
            var result = await RegistryReviewDialog.ShowAsync(window, type, number, variants, lifetime.Token);
            if (result is null) return;
            row.Checks.Add(result);
            registryChecks.Add(result);
            int match = Array.FindIndex((row.Original.NumberCandidates ?? []).ToArray(), item =>
                RosaccreditationRegistry.IsExact(item.Normalized ?? item.Raw, result.SearchedNumber));
            if (match >= 0) numberChoices.SelectedIndex = match;
            RefreshNumberDetails();
            status.Text = "Результат сверки добавлен. Он сохранится в истории импорта.";
        };
        RefreshPages(-1);
        RefreshFields(group.Sources.Count == 1);

        save.Click += async (_, _) =>
        {
            if (importing || !fields.CommitEdit(DataGridEditingUnit.Row, true)) return;
            if (confirmed.IsChecked != true || grouping.IsVisible && grouping.IsChecked != true ||
                materialChoice.SelectedItem is not MaterialRow selectedMaterial || kindChoice.SelectedItem is not KindRow selectedKind)
            {
                status.Text = "Выберите материал и тип. Подтвердите реквизиты и порядок страниц.";
                return;
            }
            string kind = selectedKind.Kind == RecognizedKind.Other ? other.Text.Trim() : selectedKind.Label;
            if (kind.Length == 0) { status.Text = "Введите наименование типа."; return; }
            var edited = new List<RecognizedField>();
            foreach (var row in values)
            {
                string value = row.Value.Trim();
                if (row.State == ValueState.Absent)
                    value = row.Original.Field == Requisite.Date ? "б/д" :
                        row.Original.Field == Requisite.Number && (selectedKind.Kind == RecognizedKind.Passport ||
                            cloud && !RegistrationNumberParser.IsRegistration(selectedKind.Kind)) ? "б/н" : "";
                if (row.State is ValueState.NotFound or ValueState.NotApplicable or ValueState.Unreadable) value = "";
                if (row.State == ValueState.Found && value.Length == 0)
                { status.Text = $"Введите значение поля «{row.Name}» или измените его состояние."; return; }
                if (!cloud && row.Original.Field is Requisite.Number or Requisite.Date &&
                    selectedKind.Kind is RecognizedKind.Certificate or RecognizedKind.Declaration && row.State != ValueState.Found)
                { status.Text = $"Для этого типа нужно сверить и заполнить поле «{row.Name}»."; return; }
                bool same = string.Equals(value, row.Original.Value, StringComparison.Ordinal);
                var chosen = row.ChosenNumber is { } candidate && value == (candidate.Normalized ?? candidate.Raw) ? candidate : null;
                var evidence = chosen?.Source ?? row.Original.Source;
                if (chosen is null && row.Page is not null)
                {
                    int currentPage = pages.IndexOf(row.Page);
                    evidence = currentPage >= 0 && evidence is not null ? evidence with { Page = currentPage + 1 } : null;
                }
                var field = rules.Validate(selectedKind.Kind, row.Original with { State = row.State, Value = value, Verification = Verification.Review,
                    Source = same || chosen is not null ? evidence : null,
                    Note = chosen?.Basis ?? (same ? row.Original.Note : "Подтверждено вручную."),
                    RegistryChecks = row.Checks.Count > 0 ? row.Checks.ToArray() : null });
                if (field.Verification == Verification.Invalid || field.State != row.State)
                { status.Text = $"Поле «{row.Name}». {field.Note ?? "Сверьте значение и состояние."}"; return; }
                edited.Add(field with { Verification = Verification.Confirmed });
            }
            var typeSource = cloud && selectedKind.Kind == group.Sources[0].Kind
                ? group.Sources[0].Fields.FirstOrDefault(field => field.Field == Requisite.Type)?.Source : null;
            edited.Add(new(Requisite.Type, kind, ValueState.Found, Verification.Confirmed, typeSource));
            edited.Add(new(Requisite.PageCount, pages.Count.ToString(CultureInfo.InvariantCulture), ValueState.Found, Verification.Confirmed));
            string Value(Requisite field) => edited.Single(item => item.Field == field).Value ?? "";
            MaterialDate? Date(Requisite field, DocumentDateMeaning? meaning = null)
            {
                if (edited.SingleOrDefault(item => item.Field == field) is not { } confirmed) return null;
                if (confirmed.StructuredDate is { NeedsReview: false } structured &&
                    (confirmed.State == ValueState.NotApplicable && structured.State is DocumentDateState.Indefinite or DocumentDateState.NotApplicable ||
                     confirmed.State == ValueState.Found && MaterialDateValue.Parse(confirmed.Value ?? "") == structured.Value))
                    return structured;
                MaterialDocumentDates.ParseInput(confirmed.Value ?? "", meaning, out var date);
                return date is not null && confirmed.Source is { } evidence
                    ? date with { Page = evidence.Page, Quote = evidence.Quote, Block = evidence.Block } : date;
            }
            var requisites = new MaterialDocument
            {
                Kind = kind, Number = Value(Requisite.Number),
                Dates = new(Date(Requisite.Date, MaterialDocumentCompleteness.DefaultDateMeaning(kind)),
                    Date(Requisite.ValidFrom, DocumentDateMeaning.ValidFrom), Date(Requisite.Expiration, DocumentDateMeaning.Expiration)),
                Issuer = Value(Requisite.Manufacturer), SheetCount = pages.Count,
                Note = string.Join("\n", new[] { Requisite.Product, Requisite.Model, Requisite.Standards }
                    .Where(field => Value(field).Length > 0).Select(field => $"{RequisiteRules.Label(field)}: {Value(field)}"))
            };
            if (requisites.Dates.ValidFrom?.Value is { } from && requisites.Dates.ValidUntil?.Value is { } until && from.IsAfter(until))
            {
                status.Text = "Начало действия позже окончания.";
                return;
            }
            var existing = (documentChoice.SelectedItem as DocumentRow)?.Document;
            if (existing is not null && MessageBox.Show(window,
                cloud ? "Обновить выбранный документ по проверенным полям и прикрепить полный оригинал?" :
                    "Прикрепить файл к выбранному документу? Его реквизиты сохранятся, прежняя версия файла останется в истории.",
                "Прикрепление файла", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            importing = true;
            layout.IsEnabled = false;
            status.Text = "Подготавливается PDF…";
            string temp = Path.Combine(Path.GetTempPath(), "DocSet-OCR-" + Guid.NewGuid().ToString("N"));
            var sourceHandles = new List<FileStream>();
            MaterialPdfPreparationResult? legacyPrepared = null;
            try
            {
                await previewWork;
                var inputs = pages.Select(item => item.Input).ToArray();
                foreach (string path in inputs.Select(item => item.Result.Source.Path).Distinct(StringComparer.OrdinalIgnoreCase))
                    sourceHandles.Add(File.OpenRead(path));

                if (data.ObjectFolder is { Length: > 0 } objectFolder)
                {
                    var manualSources = new ManualRecognitionSourceStore(Path.Combine(objectFolder, ".docset", "recognition"));
                    foreach (var sourceResult in inputs.Select(item => item.Result).DistinctBy(item => item.Id))
                    {
                        var verification = await manualSources.VerifyWorkingPdfForApplyAsync(
                            sourceResult.Source.Path,
                            sourceResult.Source.Sha256,
                            data.Catalog.Site.Id,
                            selectedMaterial.Material.Id,
                            lifetime.Token);
                        if (verification.Status == ManualWorkingSourceStatus.Invalid)
                        {
                            status.Text = verification.ErrorMessage ?? "Исходный файл изменился и не соответствует результату распознавания.";
                            return;
                        }
                        if (verification.Status == ManualWorkingSourceStatus.Verified && verification.Source is { } verifiedSource)
                        {
                            var originalHandle = File.OpenRead(verifiedSource.OriginalSourcePath);
                            sourceHandles.Add(originalHandle);
                            string lockedOriginalSha = Convert.ToHexString(await SHA256.HashDataAsync(originalHandle, lifetime.Token));
                            if (!string.Equals(lockedOriginalSha, verifiedSource.SourceSha256, StringComparison.OrdinalIgnoreCase))
                            {
                                status.Text = "Исходный файл изменился и не соответствует сохранённому результату распознавания.";
                                return;
                            }
                        }
                    }
                }

                bool singleComplete = inputs.All(page => page.Result.Id == inputs[0].Result.Id)
                    && inputs.Select(page => page.Page).SequenceEqual(Enumerable.Range(1, inputs[0].Result.Pages.Count));
                bool sourceIsPdf = MaterialAttachmentSourceExtensions.IsPdf(inputs[0].Result.Source.Path);
                bool preserve = singleComplete && sourceIsPdf;
                string pdf = inputs[0].Result.Source.Path;
                string hash = inputs[0].Result.Source.Sha256;
                var importInputs = inputs;
                if (!preserve)
                {
                    Directory.CreateDirectory(temp);
                    if (singleComplete && MaterialAttachmentSourceExtensions.IsImage(inputs[0].Result.Source.Path))
                    {
                        // Старый результат с SHA изображения: подготовить канонический PDF и локально перепроверить связь
                        // без подмены сохранённой квитанции и без автоматического повторного POST (TZ §3.4).
                        legacyPrepared = await effectivePreparer.PrepareAsync(inputs[0].Result.Source.Path, lifetime.Token);
                        if (!legacyPrepared.IsSuccess || legacyPrepared.Prepared is not { } prepared)
                        {
                            status.Text = legacyPrepared.FailureMessage ?? "Не удалось подготовить PDF из исходного изображения.";
                            return;
                        }
                        if (!string.Equals(prepared.SourceSha256, inputs[0].Result.Source.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            status.Text = "Исходное изображение изменилось и не соответствует сохранённому результату.";
                            return;
                        }
                        pdf = Path.Combine(temp, prepared.VersionFileName);
                        File.Copy(prepared.PdfPath, pdf, overwrite: true);
                        hash = prepared.PdfSha256;
                        if (cloud)
                        {
                            importInputs = inputs
                                .Select(item => item with { Result = item.Result with { Cloud = null } })
                                .ToArray();
                        }
                    }
                    else
                    {
                        pdf = Path.Combine(temp, "Распознанный документ.pdf");
                        await Task.Run(() => new LocalPageGroupWriter(images).WriteAsync(inputs.Select(item =>
                            new PageAddress(item.Result.Source.Path, item.Page)).ToArray(), pdf, lifetime.Token), lifetime.Token);
                        await using var file = File.OpenRead(pdf);
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(file, lifetime.Token));
                    }
                }
                if (data.PlanDocumentExport().Any(row => string.Equals(row.ExpectedHash, hash, StringComparison.OrdinalIgnoreCase)) &&
                    MessageBox.Show(window, "Файл с таким SHA-256 уже есть в объекте. Продолжить привязку?",
                        "Совпадение SHA-256", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                data.ApplyRecognition(selectedMaterial.Material, existing, requisites, pdf, hash, importInputs, edited, store);
                window.DialogResult = true;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = error.Message; }
            finally
            {
                legacyPrepared?.Dispose();
                foreach (var stream in sourceHandles) stream.Dispose();
                if (Directory.Exists(temp))
                {
                    try
                    {
                        Directory.Delete(temp, recursive: true);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { status.Text = "Временный PDF не удалось удалить. " + error.Message; }
                }
                importing = false;
                layout.IsEnabled = true;
            }
        };
        window.Closing += async (_, args) =>
        {
            if (importing && window.DialogResult != true) { args.Cancel = true; return; }
            if (previewWork.IsCompleted) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            await previewWork;
            window.Close();
        };
        bool result = window.ShowDialog() == true;
        lifetime.Cancel();
        return result;
    }

    private sealed record NumberOption(NumberCandidate Candidate)
    {
        public string Label => $"{(Candidate.Provider == RecognitionProvider.Ollama ? "Ollama" :
            Candidate.Provider == RecognitionProvider.LocalPdfText ? "PDF" : "OCR")} · " +
            $"{Candidate.Normalized ?? Candidate.Raw} · стр. {Candidate.Source.Page}";
    }

    private static string ReliabilityLabel(NumberReliability reliability) => reliability switch
    {
        NumberReliability.RegistryConfirmed => "Подтверждено реестром",
        NumberReliability.ProbableMatch => "Найдено вероятное совпадение",
        NumberReliability.LocalOnly => "Только локальное распознавание",
        NumberReliability.Ambiguous => "Неоднозначный номер",
        _ => "Требуется проверка"
    };

    private static string RegistrySummary(RegistryCheck check) =>
        $"{check.Source}, {check.CheckedAt:g}. " + (check.Outcome switch
        {
            RegistrySearchOutcome.Exact => "Подтверждено реестром. ",
            RegistrySearchOutcome.Probable => "Найдено вероятное совпадение. ",
            RegistrySearchOutcome.NotFound => "Запись не найдена. ",
            _ => ""
        }) + (check.Record is { } record ? $"Статус действия — {record.CurrentStatus ?? "не указан"}." : "");

    private static ComboBox Combo(Panel parent, string label, object[] items, string property, double width)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 4) };
        var caption = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 2) };
        caption.SetResourceReference(FrameworkElement.StyleProperty, "CaptionText");
        stack.Children.Add(caption);
        var combo = new ComboBox { MinWidth = width, ItemsSource = items, DisplayMemberPath = property };
        AutomationProperties.SetName(combo, label);
        stack.Children.Add(combo);
        parent.Children.Add(stack);
        return combo;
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
}
