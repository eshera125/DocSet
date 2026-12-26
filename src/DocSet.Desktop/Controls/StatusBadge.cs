using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace DocSet.Desktop.Controls;

public enum StatusTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Error,
    Draft,
    Ready,
    Signed,
    Canceled,
}

/// <summary>Компактный индикатор состояния записи (цвет + точка + обязательная текстовая подпись).</summary>
public sealed class StatusBadge : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusBadge),
        new PropertyMetadata("", OnAppearanceChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(StatusTone), typeof(StatusBadge),
        new PropertyMetadata(StatusTone.Neutral, OnAppearanceChanged));

    public static readonly DependencyProperty ShowDotProperty = DependencyProperty.Register(
        nameof(ShowDot), typeof(bool), typeof(StatusBadge),
        new PropertyMetadata(true, OnAppearanceChanged));

    private readonly Border _pill;
    private readonly Ellipse _dot;
    private readonly TextBlock _label;

    public StatusBadge()
    {
        _dot = new Ellipse
        {
            Width = 5,
            Height = 5,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _label = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _label.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");

        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_dot);
        stack.Children.Add(_label);

        _pill = new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = stack,
        };
        _pill.SetResourceReference(Border.CornerRadiusProperty, "PillRadius");
        Content = _pill;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;
        ApplyVisuals();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public StatusTone Tone
    {
        get => (StatusTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool ShowDot
    {
        get => (bool)GetValue(ShowDotProperty);
        set => SetValue(ShowDotProperty, value);
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((StatusBadge)d).ApplyVisuals();

    private void ApplyVisuals()
    {
        string text = Text ?? "";
        _label.Text = text;
        Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, text);
        _dot.Visibility = ShowDot ? Visibility.Visible : Visibility.Collapsed;

        (string bgKey, string fgKey, string dotKey) = Tone switch
        {
            StatusTone.Info => ("AccentSoftBrush", "AccentSoftTextBrush", "AccentBrush"),
            StatusTone.Success => ("SuccessSoftBrush", "SuccessBrush", "SuccessDotBrush"),
            StatusTone.Warning => ("WarningSoftBrush", "WarningBrush", "WarningDotBrush"),
            StatusTone.Error => ("ErrorSoftBrush", "ErrorBrush", "ErrorDotBrush"),
            StatusTone.Draft => ("StatusDraftBrush", "StatusDraftTextBrush", "StatusDraftDotBrush"),
            StatusTone.Ready => ("StatusReadyBrush", "StatusReadyTextBrush", "StatusReadyDotBrush"),
            StatusTone.Signed => ("StatusSignedBrush", "StatusSignedTextBrush", "StatusSignedDotBrush"),
            StatusTone.Canceled => ("StatusCanceledBrush", "StatusCanceledTextBrush", "StatusCanceledDotBrush"),
            _ => ("BadgeNeutralBrush", "MutedTextBrush", "FaintTextBrush"),
        };

        _pill.SetResourceReference(Border.BackgroundProperty, bgKey);
        _label.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        _dot.SetResourceReference(Shape.FillProperty, dotKey);
    }
}
