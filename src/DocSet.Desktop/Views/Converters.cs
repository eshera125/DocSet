using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DocSet.Desktop.Views;

/// <summary>Не null (и не пустая строка) → true. С параметром «Visibility» возвращает Visible/Collapsed.</summary>
public sealed class NotNullToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool notNull = value is not null && !(value is string s && s.Length == 0);
        if (parameter is string p && p == "Visibility")
        {
            return notNull ? Visibility.Visible : Visibility.Collapsed;
        }

        return notNull;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => targetType == typeof(Visibility)
            ? (value is true ? Visibility.Collapsed : Visibility.Visible)
            : value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;
}

public sealed class NavigationSelectionConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values[0] is ViewModels.ShellSection section && Equals(section, values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>true → полужирный (активный режим раздела).</summary>
public sealed class BoolToBoldConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? FontWeights.SemiBold : FontWeights.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Значение (как текст) равно параметру → true; с типом Visibility — Visible/Collapsed.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool equal = string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);
        return targetType == typeof(Visibility) ? (equal ? Visibility.Visible : Visibility.Collapsed) : equal;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Текст ячейки-флажка таблицы справочника («да»/«нет», как в Excel-вставке) ↔ bool для CheckBox.</summary>
public sealed class YesNoBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DocSet.Application.Grid.CellValueParsers.TryParseBool(value as string, out bool b, out _) && b;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DocSet.Application.Grid.CellValueParsers.FormatBool(value is true);
}

/// <summary>Уровень критичности секции АОСР (Application) → визуальный уровень CollapsibleSection (Desktop).</summary>
public sealed class AosrSectionSeverityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DocSet.Application.Acts.AosrSectionSeverity s
            ? s switch
            {
                DocSet.Application.Acts.AosrSectionSeverity.Success => Controls.SectionSeverity.Success,
                DocSet.Application.Acts.AosrSectionSeverity.Warning => Controls.SectionSeverity.Warning,
                DocSet.Application.Acts.AosrSectionSeverity.Error => Controls.SectionSeverity.Error,
                _ => Controls.SectionSeverity.Normal,
            }
            : Controls.SectionSeverity.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Текст статуса акта → тон StatusBadge.</summary>
public sealed class ActStatusToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value as string) switch
        {
            "Черновик" => Controls.StatusTone.Draft,
            "Готов" => Controls.StatusTone.Ready,
            "Подписан" => Controls.StatusTone.Signed,
            "Отменён" => Controls.StatusTone.Canceled,
            _ => Controls.StatusTone.Neutral,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Число &gt; 0 → Visible, иначе Collapsed.</summary>
public sealed class PositiveToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>false → Visible, true → Collapsed.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Непустая строка → Visible, иначе Collapsed.</summary>
public sealed class NonEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Уровень важности секции инспектора материала (Application) → визуальный уровень CollapsibleSection (Desktop).</summary>
public sealed class MaterialSeveritySectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DocSet.Application.Library.MaterialInspectorSeverity s
            ? s switch
            {
                DocSet.Application.Library.MaterialInspectorSeverity.Success => Controls.SectionSeverity.Success,
                DocSet.Application.Library.MaterialInspectorSeverity.Warning => Controls.SectionSeverity.Warning,
                DocSet.Application.Library.MaterialInspectorSeverity.Error => Controls.SectionSeverity.Error,
                _ => Controls.SectionSeverity.Normal,
            }
            : Controls.SectionSeverity.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Уровень важности материала (Application) → тон StatusBadge.</summary>
public sealed class MaterialSeverityToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is DocSet.Application.Library.MaterialInspectorSeverity s
            ? s switch
            {
                DocSet.Application.Library.MaterialInspectorSeverity.Success => Controls.StatusTone.Success,
                DocSet.Application.Library.MaterialInspectorSeverity.Info => Controls.StatusTone.Info,
                DocSet.Application.Library.MaterialInspectorSeverity.Warning => Controls.StatusTone.Warning,
                DocSet.Application.Library.MaterialInspectorSeverity.Error => Controls.StatusTone.Error,
                _ => Controls.StatusTone.Neutral,
            }
            : Controls.StatusTone.Neutral;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
