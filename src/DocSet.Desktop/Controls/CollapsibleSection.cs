using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace DocSet.Desktop.Controls;

public enum SectionSeverity
{
    Normal,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Сворачиваемая секция правого инспектора: в свёрнутом состоянии отображает компактную сводку заполненных
/// сведений с быстрым переходом к редактированию; в раскрытом — содержимое формы.
/// </summary>
[ContentProperty(nameof(BodyContent))]
public sealed class CollapsibleSection : UserControl
{
    public static readonly DependencyProperty SectionTagProperty = DependencyProperty.Register(
        nameof(SectionTag), typeof(string), typeof(CollapsibleSection),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CollapsibleSection),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty SummaryTextProperty = DependencyProperty.Register(
        nameof(SummaryText), typeof(string), typeof(CollapsibleSection),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText), typeof(string), typeof(CollapsibleSection),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(SectionSeverity), typeof(CollapsibleSection),
        new PropertyMetadata(SectionSeverity.Normal, OnChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(CollapsibleSection),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnChanged));

    public static readonly DependencyProperty EditLabelProperty = DependencyProperty.Register(
        nameof(EditLabel), typeof(string), typeof(CollapsibleSection),
        new PropertyMetadata("Править", OnChanged));

    public static readonly DependencyProperty BodyContentProperty = DependencyProperty.Register(
        nameof(BodyContent), typeof(object), typeof(CollapsibleSection),
        new PropertyMetadata(null, OnChanged));

    private readonly Border _outerBorder;
    private readonly Button _headerButton;
    private readonly TextBlock _chevron;
    private readonly Border _tagPill;
    private readonly TextBlock _tagText;
    private readonly TextBlock _titleText;
    private readonly StatusBadge _badge;
    private readonly Button _summaryButton;
    private readonly TextBlock _summaryText;
    private readonly TextBlock _editCue;
    private readonly Border _bodyBorder;
    private readonly ContentControl _bodyHost;

    public CollapsibleSection()
    {
        _chevron = new TextBlock
        {
            Width = 12,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _chevron.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");

        _tagText = new TextBlock
        {
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _tagText.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _tagText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeXSmall");
        _tagText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        _tagPill = new Border
        {
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(4, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(2),
            Child = _tagText,
        };
        _tagPill.SetResourceReference(Border.BackgroundProperty, "BadgeNeutralBrush");

        _titleText = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleText.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _titleText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeBase");
        _titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        _badge = new StatusBadge { ShowDot = false, Margin = new Thickness(6, 0, 0, 0) };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_chevron, 0);
        Grid.SetColumn(_tagPill, 1);
        Grid.SetColumn(_titleText, 2);
        Grid.SetColumn(_badge, 3);
        headerGrid.Children.Add(_chevron);
        headerGrid.Children.Add(_tagPill);
        headerGrid.Children.Add(_titleText);
        headerGrid.Children.Add(_badge);

        _headerButton = new Button
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Content = headerGrid,
        };
        _headerButton.SetResourceReference(StyleProperty, "ToolbarButton");
        _headerButton.SetResourceReference(BackgroundProperty, "SurfaceAltBrush");
        _headerButton.Click += (_, _) => IsExpanded = !IsExpanded;
        AutomationProperties.SetAutomationId(_headerButton, "SectionToggleButton");

        _summaryText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _summaryText.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _summaryText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        _summaryText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        _summaryText.SetResourceReference(FrameworkElement.MaxHeightProperty, "CollapsibleSummaryMaxHeight");

        _editCue = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _editCue.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _editCue.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeXSmall");
        _editCue.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var summaryGrid = new Grid();
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_summaryText, 0);
        Grid.SetColumn(_editCue, 1);
        summaryGrid.Children.Add(_summaryText);
        summaryGrid.Children.Add(_editCue);

        _summaryButton = new Button
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(24, 4, 8, 5),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Cursor = Cursors.Hand,
            Content = summaryGrid,
        };
        _summaryButton.SetResourceReference(StyleProperty, "ToolbarButton");
        _summaryButton.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _summaryButton.SetResourceReference(BorderBrushProperty, "SubtleLineBrush");
        _summaryButton.Click += (_, _) => IsExpanded = true;
        AutomationProperties.SetAutomationId(_summaryButton, "SectionSummaryButton");

        _bodyHost = new ContentControl { Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        _bodyBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 7, 8, 8),
            Child = _bodyHost,
        };
        _bodyBorder.SetResourceReference(Border.BorderBrushProperty, "SubtleLineBrush");
        _bodyBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

        var stack = new StackPanel();
        stack.Children.Add(_headerButton);
        stack.Children.Add(_summaryButton);
        stack.Children.Add(_bodyBorder);

        _outerBorder = new Border
        {
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Child = stack,
        };
        _outerBorder.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        _outerBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

        Content = _outerBorder;
        UpdateVisuals();
    }

    public string SectionTag
    {
        get => (string)GetValue(SectionTagProperty);
        set => SetValue(SectionTagProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string SummaryText
    {
        get => (string)GetValue(SummaryTextProperty);
        set => SetValue(SummaryTextProperty, value);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public SectionSeverity Severity
    {
        get => (SectionSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public string EditLabel
    {
        get => (string)GetValue(EditLabelProperty);
        set => SetValue(EditLabelProperty, value);
    }

    public object? BodyContent
    {
        get => GetValue(BodyContentProperty);
        set => SetValue(BodyContentProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((CollapsibleSection)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        _chevron.Text = IsExpanded ? "▾" : "▸";
        _tagText.Text = SectionTag ?? "";
        _tagPill.Visibility = string.IsNullOrWhiteSpace(SectionTag) ? Visibility.Collapsed : Visibility.Visible;
        _titleText.Text = Title ?? "";
        AutomationProperties.SetName(_headerButton, string.IsNullOrWhiteSpace(SectionTag) ? Title ?? "" : $"{SectionTag} {Title}");

        _badge.Text = BadgeText ?? "";
        _badge.Tone = Severity switch
        {
            SectionSeverity.Error => StatusTone.Error,
            SectionSeverity.Warning => StatusTone.Warning,
            SectionSeverity.Success => StatusTone.Success,
            _ => StatusTone.Neutral,
        };

        string borderKey = Severity switch
        {
            SectionSeverity.Error => "ErrorDotBrush",
            SectionSeverity.Warning => "WarningDotBrush",
            _ => "SubtleLineBrush",
        };
        _outerBorder.SetResourceReference(Border.BorderBrushProperty, borderKey);

        _summaryText.Text = SummaryText ?? "";
        _editCue.Text = EditLabel ?? "Править";
        _summaryButton.Visibility = !IsExpanded && !string.IsNullOrWhiteSpace(SummaryText)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _bodyHost.Content = BodyContent;
        _bodyBorder.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
    }
}
