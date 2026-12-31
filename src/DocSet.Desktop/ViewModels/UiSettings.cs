using System.Globalization;
using System.IO;
using System.Text.Json;
using DocSet.Domain.Acts;

namespace DocSet.Desktop.ViewModels;

/// <summary>Раскладка колонок таблицы, выбранная пользователем: порядок, ширина, видимость, закреплённые колонки.</summary>
public sealed class GridLayout
{
    public int FrozenColumnCount { get; set; }

    public List<GridColumnLayout> Columns { get; set; } = [];
}

public sealed record GridColumnLayout(string Key, int DisplayIndex, double Width, bool Visible);

public enum UiTheme { System, Light, Dark }

public enum ToolbarLabelMode { IconAndLabel, IconOnly }

/// <summary>
/// Пользовательские настройки интерфейса (не данные объекта): тема, плотность таблиц, размер текста,
/// ширина инспектора, состояния сворачиваемых панелей и раскладки таблиц.
/// Scope — пользователь Windows (%AppData%\DocSet\ui-settings.json).
/// </summary>
public sealed class UiSettings
{
    public const double DefaultTableRowHeight = 25.0;
    public const double DefaultBaseFontSize = 12.0;
    public const double DefaultInspectorWidth = 430.0;
    public const double MinInspectorWidth = 320.0;
    public const double MaxInspectorWidth = 680.0;

    public static readonly IReadOnlyList<double> AllowedTableRowHeights = [22.0, 25.0, 30.0, 34.0];
    public static readonly IReadOnlyList<double> AllowedBaseFontSizes = [11.0, 12.0, 13.0, 14.0, 15.0, 16.0];
    public static readonly IReadOnlyList<double> InspectorWidthPresets = [380.0, 430.0, 520.0];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly string _path;
    private Data _data;

    public UiSettings(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DocSet", "ui-settings.json");
        _data = Load(_path);
    }

    /// <summary>Общий экземпляр приложения (окно и таблицы). Сценарии в окне задают свой путь.</summary>
    public static UiSettings Current { get; set; } = new();

    public event EventHandler? AppearanceChanged;

    public string SettingsFilePath => _path;

    public string? WorkspaceRoot => _data.WorkspaceRoot;

    public string? LastBatchOutputFolder
    {
        get => _data.LastBatchOutputFolder;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (string.Equals(_data.LastBatchOutputFolder, normalized, StringComparison.Ordinal)) return;
            _data.LastBatchOutputFolder = normalized;
            Save();
        }
    }

    public void SetWorkspaceRoot(string root)
    {
        string? previous = _data.WorkspaceRoot;
        _data.WorkspaceRoot = root;
        try
        {
            Write();
        }
        catch
        {
            _data.WorkspaceRoot = previous;
            throw;
        }
    }

    public UiTheme Theme
    {
        get => Enum.IsDefined(_data.Theme) ? _data.Theme : UiTheme.System;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : UiTheme.System;
            if (_data.Theme == normalized) return;
            _data.Theme = normalized;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Независимая плотность таблиц (высота строки в DIP): 22, 25 (Компактный), 30 или 34.</summary>
    public double TableRowHeight
    {
        get => NormalizeTableRowHeight(_data.TableRowHeight ?? (_data.ComfortableRows ? 34.0 : DefaultTableRowHeight));
        set
        {
            double normalized = NormalizeTableRowHeight(value);
            bool comfortable = normalized >= 30.0;
            if (_data.TableRowHeight == normalized && _data.ComfortableRows == comfortable) return;
            _data.TableRowHeight = normalized;
            _data.ComfortableRows = comfortable;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Совместимость с прежней бинарной настройкой плотности (true = 34 DIP, false = 25 DIP).</summary>
    public bool ComfortableRows
    {
        get => TableRowHeight >= 30.0;
        set => TableRowHeight = value ? 34.0 : DefaultTableRowHeight;
    }

    /// <summary>Независимый размер основного текста (в DIP): 11, 12 (Компактный), 13, 14, 15 или 16.</summary>
    public double BaseFontSize
    {
        get => NormalizeBaseFontSize(_data.BaseFontSize ?? DefaultBaseFontSize);
        set
        {
            double normalized = NormalizeBaseFontSize(value);
            if (_data.BaseFontSize == normalized) return;
            _data.BaseFontSize = normalized;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Независимая ширина правого инспектора в DIP (320..680, по умолчанию 430).</summary>
    public double InspectorWidth
    {
        get => NormalizeInspectorWidth(_data.InspectorWidth ?? DefaultInspectorWidth);
        set
        {
            double normalized = NormalizeInspectorWidth(value);
            if (_data.InspectorWidth == normalized) return;
            _data.InspectorWidth = normalized;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Состояние правого инспектора оболочки (свёрнут/открыт).</summary>
    public bool InspectorCollapsed
    {
        get => _data.InspectorCollapsed ?? true;
        set
        {
            if (_data.InspectorCollapsed == value) return;
            _data.InspectorCollapsed = value;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Состояние раскрываемой нижней панели фоновых задач.</summary>
    public bool BackgroundPanelExpanded
    {
        get => _data.BackgroundPanelExpanded;
        set
        {
            if (_data.BackgroundPanelExpanded == value) return;
            _data.BackgroundPanelExpanded = value;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ShellSection LastSection
    {
        get => _data.LastSection;
        set { _data.LastSection = value; Save(); }
    }

    public bool SidebarCollapsed
    {
        get => _data.SidebarCollapsed;
        set
        {
            if (_data.SidebarCollapsed == value) return;
            _data.SidebarCollapsed = value;
            Save();
        }
    }

    public ActCopyOptions ActCopyOptions
    {
        get => (_data.ActCopyOptions ?? ActCopyOptions.Full).Normalized();
        set
        {
            _data.ActCopyOptions = (value ?? ActCopyOptions.Full).Normalized();
            Save();
        }
    }

    /// <summary>Режим подписей кнопок на панелях действий: иконка+подпись (с автосхлопыванием) или только иконка.</summary>
    public ToolbarLabelMode ToolbarLabelMode
    {
        get => Enum.IsDefined(_data.ToolbarLabelMode) ? _data.ToolbarLabelMode : ToolbarLabelMode.IconAndLabel;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : ToolbarLabelMode.IconAndLabel;
            if (_data.ToolbarLabelMode == normalized) return;
            _data.ToolbarLabelMode = normalized;
            Save();
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ResetAppearanceToCompact()
    {
        _data.Theme = UiTheme.System;
        _data.TableRowHeight = DefaultTableRowHeight;
        _data.ComfortableRows = false;
        _data.BaseFontSize = DefaultBaseFontSize;
        _data.InspectorWidth = DefaultInspectorWidth;
        _data.ToolbarLabelMode = ToolbarLabelMode.IconAndLabel;
        Save();
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    public string FormatAppearanceSummary() =>
        $"{DensityLabel(TableRowHeight)} · {TableRowHeight:0} DIP · {FormatFontSize(BaseFontSize)}";

    /// <summary>Единый формат размера шрифта: привычный кегль в пунктах (DIP × 0,75), затем DIP в скобках.</summary>
    public static string FormatFontSize(double baseFontSize)
    {
        double normalized = NormalizeBaseFontSize(baseFontSize);
        double points = normalized * 0.75;
        return string.Create(Ru, $"{points:0.##} пт ({normalized:0} DIP)");
    }

    public static string FontSizeLabel(double baseFontSize)
    {
        double normalized = NormalizeBaseFontSize(baseFontSize);
        string description = normalized switch
        {
            11.0 => "мелкий",
            12.0 => "компактный",
            13.0 => "стандартный",
            14.0 => "крупный",
            15.0 => "очень крупный",
            _ => "максимальный",
        };
        return $"{FormatFontSize(normalized)} — {description}";
    }

    public static double NormalizeTableRowHeight(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultTableRowHeight;
        double best = DefaultTableRowHeight;
        double bestDistance = double.MaxValue;
        foreach (double allowed in AllowedTableRowHeights)
        {
            double distance = Math.Abs(allowed - value);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = allowed;
            }
        }
        return best;
    }

    public static double NormalizeBaseFontSize(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultBaseFontSize;
        double best = DefaultBaseFontSize;
        double bestDistance = double.MaxValue;
        foreach (double allowed in AllowedBaseFontSizes)
        {
            double distance = Math.Abs(allowed - value);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = allowed;
            }
        }
        return best;
    }

    public static double NormalizeInspectorWidth(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultInspectorWidth;
        return Math.Round(Math.Clamp(value, MinInspectorWidth, MaxInspectorWidth));
    }

    public static string DensityLabel(double rowHeight) => NormalizeTableRowHeight(rowHeight) switch
    {
        22.0 => "Сверхплотный",
        25.0 => "Компактный",
        30.0 => "Комфортный",
        _ => "Увеличенный",
    };

    public static string ThemeLabel(UiTheme theme) => theme switch
    {
        UiTheme.Light => "Светлая",
        UiTheme.Dark => "Тёмная",
        _ => "Системная",
    };

    public IReadOnlyList<string> SavedGridKeys =>
        _data.Grids.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToArray();

    public GridLayout? Layout(string key) => _data.Grids.GetValueOrDefault(key);

    public void SaveLayout(string key, GridLayout layout)
    {
        _data.Grids[key] = layout;
        Save();
    }

    public void ResetLayout(string key)
    {
        if (_data.Grids.Remove(key))
        {
            Save();
        }
    }

    public int ResetAllLayouts()
    {
        int count = _data.Grids.Count;
        if (count == 0) return 0;
        _data.Grids.Clear();
        Save();
        return count;
    }

    private static Data Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data() : new Data();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Data();
        }
    }

    private void Save()
    {
        try
        {
            Write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Настройки интерфейса — удобство, не данные.
        }
    }

    private void Write()
    {
        string directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(_data, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed class Data
    {
        public bool SidebarCollapsed { get; set; }

        public UiTheme Theme { get; set; }

        public bool ComfortableRows { get; set; }

        public double? TableRowHeight { get; set; }

        public double? BaseFontSize { get; set; }

        public ToolbarLabelMode ToolbarLabelMode { get; set; }

        public double? InspectorWidth { get; set; }

        public bool? InspectorCollapsed { get; set; }

        public bool BackgroundPanelExpanded { get; set; }

        public ShellSection LastSection { get; set; } = ShellSection.Acts;

        public string? WorkspaceRoot { get; set; }

        public string? LastBatchOutputFolder { get; set; }

        public ActCopyOptions? ActCopyOptions { get; set; }

        public Dictionary<string, GridLayout> Grids { get; set; } = [];
    }
}
