using System.Windows;
using System.Windows.Media;
using DocSet.Desktop.ViewModels;
using Microsoft.Win32;

namespace DocSet.Desktop.Resources;

internal sealed class Appearance : IDisposable
{
    private readonly System.Windows.Application _app;
    private readonly ResourceDictionary _dark;

    public Appearance(System.Windows.Application app)
    {
        _app = app;
        _dark = new ResourceDictionary { Source = new Uri("/DocSet.Desktop;component/Resources/Colors.Dark.xaml", UriKind.Relative) };
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        Apply();
    }

    public void Apply()
    {
        var settings = UiSettings.Current;
        var choice = settings.Theme;
#pragma warning disable WPF0001 // WPF's built-in Fluent theme; custom templates use DocSet palette keys.
        var targetMode = choice switch
        {
            UiTheme.Light => ThemeMode.Light,
            UiTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        if (_app.ThemeMode != targetMode)
            _app.ThemeMode = targetMode;
#pragma warning restore WPF0001
        bool dark = choice == UiTheme.Dark || choice == UiTheme.System &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        var highContrast = SystemParameters.HighContrast;
        foreach (string key in _dark.Keys)
        {
            if (highContrast)
                _app.Resources[key] = ContrastBrush(key);
            else if (dark)
                _app.Resources[key] = _dark[key];
            else
                _app.Resources.Remove(key);
        }

        ApplyFontResources(_app.Resources, settings.BaseFontSize, settings.TableRowHeight);
    }

    internal static void ApplyFontResources(ResourceDictionary resources, double fontSize, double tableRowHeight)
    {
        double rowHeight = EffectiveRowHeight(tableRowHeight, fontSize);
        resources["GridRowHeight"] = rowHeight;
        resources["GridHeaderHeight"] = Math.Max(rowHeight + 3.0, fontSize + 14.0);

        resources["FontSizeBase"] = fontSize;
        resources["FontSizeSmall"] = Math.Max(10.0, fontSize - 1.0);
        resources["FontSizeXSmall"] = Math.Max(9.5, fontSize - 1.5);
        resources["FontSizeSection"] = fontSize + 1.0;
        resources["FontSizeTitle"] = fontSize + 4.0;
        resources["FontSizeHeroTitle"] = fontSize + 9.0;
        resources["CollapsibleSummaryMaxHeight"] = CollapsibleSummaryMaxHeight(fontSize);
    }

    internal static double EffectiveRowHeight(double requestedHeight, double fontSize) =>
        Math.Max(requestedHeight, fontSize + 8.0);

    internal static double CollapsibleSummaryMaxHeight(double fontSize) =>
        34.0 * fontSize / UiSettings.DefaultBaseFontSize;

    private static Brush ContrastBrush(string key) => key switch
    {
        "PrimaryTextBrush" => SystemColors.HighlightTextBrush,
        "PrimaryBrush" or "PrimaryHoverBrush" or "PrimaryPressedBrush" => SystemColors.HighlightBrush,
        "TextBrush" or "MutedTextBrush" or "FaintTextBrush" or "SidebarTextBrush" or "SidebarMutedBrush" or
        "AccentSoftTextBrush" or "SuccessBrush" or "SuccessDotBrush" or
        "StatusDraftTextBrush" or "StatusDraftDotBrush" or
        "StatusReadyTextBrush" or "StatusReadyDotBrush" or
        "StatusSignedTextBrush" or "StatusSignedDotBrush" or
        "StatusCanceledTextBrush" or "StatusCanceledDotBrush" or
        "ErrorBrush" or "ErrorDotBrush" or "WarningBrush" or "WarningDotBrush" or
        "LineBrush" or "SubtleLineBrush" or "GridLineBrush" or "FocusBrush" =>
            SystemColors.WindowTextBrush,
        "AccentBrush" => SystemColors.HotTrackBrush,
        "HoverBrush" or "PressedBrush" or "SidebarHoverBrush" or "SidebarActiveBrush" or
        "SelectionBrush" or "SelectionInactiveBrush" or "BadgeNeutralBrush" =>
            SystemColors.ControlBrush,
        _ => SystemColors.WindowBrush,
    };

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        _app.Dispatcher.InvokeAsync(Apply);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
}
