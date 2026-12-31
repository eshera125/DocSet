using System.Windows;
using System.Windows.Media;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

public static class ActionLabels
{
    public static bool Show(ToolbarLabelMode mode, double width, double font) =>
        mode == ToolbarLabelMode.IconAndLabel && width >= 680 * font / UiSettings.DefaultBaseFontSize;

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached(
        "Glyph", typeof(string), typeof(ActionLabels));
    public static string GetGlyph(DependencyObject target) => (string)target.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject target, string value) => target.SetValue(GlyphProperty, value);

    public static readonly DependencyProperty LabelsProperty = DependencyProperty.RegisterAttached(
        "Labels", typeof(Visibility), typeof(ActionLabels),
        new FrameworkPropertyMetadata(Visibility.Visible, FrameworkPropertyMetadataOptions.Inherits));
    public static Visibility GetLabels(DependencyObject target) => (Visibility)target.GetValue(LabelsProperty);
    public static void SetLabels(DependencyObject target, Visibility value) => target.SetValue(LabelsProperty, value);

    public static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope", typeof(bool), typeof(ActionLabels), new PropertyMetadata(false,
            (d, e) => { if ((bool)e.NewValue) Track((FrameworkElement)d); }));
    public static bool GetScope(DependencyObject target) => (bool)target.GetValue(ScopeProperty);
    public static void SetScope(DependencyObject target, bool value) => target.SetValue(ScopeProperty, value);

    private static readonly DependencyProperty TrackedProperty = DependencyProperty.RegisterAttached(
        "Tracked", typeof(bool), typeof(ActionLabels), new PropertyMetadata(false));

    /// <summary>Ближайшая панель действий с явным Scope.</summary>
    public static FrameworkElement? FindScope(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (current is FrameworkElement panel && GetScope(panel))
                return panel;
        }
        return null;
    }

    /// <summary>Фактическое унаследованное значение видимости подписей для элемента.</summary>
    public static Visibility GetEffectiveLabels(DependencyObject element) => GetLabels(element);

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    public static void Track(FrameworkElement panel)
    {
        if ((bool)panel.GetValue(TrackedProperty)) return;
        panel.SetValue(TrackedProperty, true);
        UiSettings? subscribedSettings = null;
        void Refresh(object? sender, EventArgs args)
        {
            var settings = UiSettings.Current;
            SetLabels(panel, Show(settings.ToolbarLabelMode, panel.ActualWidth, settings.BaseFontSize)
                ? Visibility.Visible : Visibility.Collapsed);
        }

        void Unsubscribe(object? sender, EventArgs args)
        {
            if (subscribedSettings is null) return;
            subscribedSettings.AppearanceChanged -= Refresh;
            panel.Dispatcher.ShutdownStarted -= Unsubscribe;
            subscribedSettings = null;
        }

        panel.Loaded += (_, e) =>
        {
            if (subscribedSettings is null)
            {
                subscribedSettings = UiSettings.Current;
                subscribedSettings.AppearanceChanged += Refresh;
                panel.Dispatcher.ShutdownStarted += Unsubscribe;
            }
            Refresh(panel, e);
        };
        panel.Unloaded += Unsubscribe;
        panel.SizeChanged += Refresh;
        panel.IsVisibleChanged += (_, _) => Refresh(panel, EventArgs.Empty);
    }
}
