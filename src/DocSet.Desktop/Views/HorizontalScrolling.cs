using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DocSet.Desktop.Views;

/// <summary>
/// Горизонтальная прокрутка широких таблиц устройствами ввода — общее поведение для всех окон DocSet (все DataGrid и
/// прочие области с горизонтальной прокруткой), без обработчиков на отдельных экранах.
/// <para>
/// WPF не обрабатывает <c>WM_MOUSEHWHEEL</c>: именно это сообщение Windows посылает при горизонтальном жесте двумя
/// пальцами на Precision Touchpad (для приложений без DirectManipulation) и при повороте горизонтального колеса
/// (Logitech MX Master и др.). Поведение перехватывает сообщение окна, находит под указателем ближайшую область
/// с горизонтальной прокруткой и сдвигает её. Вертикальный жест и обычное колесо (<c>WM_MOUSEWHEEL</c>) не трогаются —
/// их по-прежнему обрабатывает WPF. Дополнительно: Shift + колесо — горизонтальная прокрутка.
/// </para>
/// Выделение, редактирование и виртуализация не затрагиваются: меняется только смещение ScrollViewer (полоса прокрутки
/// движется вместе с ним); у края смещение просто ограничивается.
/// </summary>
public static class HorizontalScrolling
{
    /// <summary>WM_MOUSEHWHEEL: горизонтальное колесо / горизонтальный жест тачпада.</summary>
    public const int WmMouseHWheel = 0x020E;

    /// <summary>Пикселей на единицу delta (120 = одна «ступень» колеса → 60 px; тачпад шлёт мелкие delta часто).</summary>
    public const double PixelsPerDelta = 0.5;

    private static bool s_registered;

    /// <summary>Включить для всех окон приложения (вызывается один раз при запуске).</summary>
    public static void Register()
    {
        if (s_registered)
        {
            return;
        }

        s_registered = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnPreviewMouseWheel));
    }

    /// <summary>Подключить обработку горизонтального колеса к окну (для окон, загруженных до <see cref="Register"/>).</summary>
    public static void Attach(Window window)
    {
        if (PresentationSource.FromVisual(window) is HwndSource source)
        {
            source.RemoveHook(WndProc);
            source.AddHook(WndProc);
        }
    }

    /// <summary>
    /// Ближайшая к элементу (вверх по визуальному дереву) область, которую можно прокрутить по горизонтали.
    /// Внутренние области полей ввода пропускаются: жест над ячейкой в режиме правки листает таблицу, а не текст ячейки.
    /// </summary>
    public static ScrollViewer? FindHorizontalScroller(DependencyObject? start)
    {
        for (var node = start; node is not null; node = Parent(node))
        {
            if (node is ScrollViewer sv && sv.TemplatedParent is not TextBoxBase && sv.ScrollableWidth > 0
                && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                return sv;
            }
        }

        return null;
    }

    /// <summary>
    /// Сдвинуть область по горизонтали: delta &gt; 0 — вправо (как WM_MOUSEHWHEEL). Смещение ограничено краями.
    /// Возвращает true, если смещение изменилось.
    /// </summary>
    public static bool Scroll(ScrollViewer viewer, int delta)
    {
        double target = Math.Clamp(viewer.HorizontalOffset + delta * PixelsPerDelta, 0, viewer.ScrollableWidth);
        if (Math.Abs(target - viewer.HorizontalOffset) < 0.5)
        {
            return false;
        }

        viewer.ScrollToHorizontalOffset(target);
        return true;
    }

    /// <summary>Обработать WM_MOUSEHWHEEL для корня окна: точка — в экранных координатах (как в lParam).</summary>
    public static bool HandleHorizontalWheel(Visual root, Point screenPoint, int delta)
    {
        if (root is not UIElement element)
        {
            return false;
        }

        var local = element.PointFromScreen(screenPoint);
        var hit = element.InputHitTest(local) as DependencyObject;
        if (FindHorizontalScroller(hit) is not { } viewer)
        {
            return false;
        }

        Scroll(viewer, delta);

        // Область найдена: сообщение обработано, даже если она уже у края (без «перескока» на соседние элементы).
        return true;
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            Attach(window);
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.Shift || FindHorizontalScroller(e.OriginalSource as DependencyObject) is not { } viewer)
        {
            return;
        }

        // Shift + колесо вниз (delta < 0) — вправо, как в Excel и браузерах.
        Scroll(viewer, -e.Delta);
        e.Handled = true;
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmMouseHWheel || HwndSource.FromHwnd(hwnd)?.RootVisual is not { } root)
        {
            return IntPtr.Zero;
        }

        long w = wParam.ToInt64();
        long l = lParam.ToInt64();
        int delta = (short)((w >> 16) & 0xFFFF);
        var point = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        if (HandleHorizontalWheel(root, point, delta))
        {
            handled = true;

            // Для WM_MOUSEHWHEEL обработанное сообщение возвращает TRUE: иначе часть драйверов (Logitech) шлёт его повторно.
            return new IntPtr(1);
        }

        return IntPtr.Zero;
    }

    private static DependencyObject? Parent(DependencyObject node)
        => node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);
}
