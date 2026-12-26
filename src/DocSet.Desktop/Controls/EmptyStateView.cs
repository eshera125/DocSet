using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace DocSet.Desktop.Controls;

/// <summary>Переиспользуемое пустое состояние таблицы или списка (заголовок, пояснение и необязательное действие).</summary>
public sealed class EmptyStateView : UserControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(EmptyStateView),
        new PropertyMetadata("\uE8A5", OnChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyStateView),
        new PropertyMetadata("Пока нет записей", OnChanged));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(EmptyStateView),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText), typeof(string), typeof(EmptyStateView),
        new PropertyMetadata("", OnChanged));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(EmptyStateView),
        new PropertyMetadata(null, OnChanged));

    private readonly TextBlock _glyph;
    private readonly TextBlock _title;
    private readonly TextBlock _description;
    private readonly Button _actionButton;

    public EmptyStateView()
    {
        _glyph = new TextBlock
        {
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        };
        _glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");

        _title = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        _title.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _title.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSection");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        _description = new TextBlock
        {
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        _description.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _description.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
        _description.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        _actionButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
        };
        _actionButton.SetResourceReference(StyleProperty, "SegmentButton");
        AutomationProperties.SetAutomationId(_actionButton, "EmptyStateActionButton");

        var stack = new StackPanel
        {
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(_glyph);
        stack.Children.Add(_title);
        stack.Children.Add(_description);
        stack.Children.Add(_actionButton);

        var card = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack,
        };
        card.SetResourceReference(StyleProperty, "EmptyStateBorder");
        Content = card;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        UpdateVisuals();
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((EmptyStateView)d).UpdateVisuals();

    private void UpdateVisuals()
    {
        _glyph.Text = Glyph ?? "";
        _glyph.Visibility = string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
        _title.Text = Title ?? "";
        _description.Text = Description ?? "";
        _description.Visibility = string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;
        _actionButton.Content = ActionText ?? "";
        _actionButton.Command = ActionCommand;
        _actionButton.Visibility = !string.IsNullOrWhiteSpace(ActionText) && ActionCommand is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
