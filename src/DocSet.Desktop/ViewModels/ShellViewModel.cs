using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using DocSet.Application.Common;
using DocSet.Application.Generation;
using DocSet.Application.Objects;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop.ViewModels;

/// <summary>Разделы объекта в навигации.</summary>
public enum ShellSection
{
    Object,
    Acts,
    Materials,
    Schemes,
    Design,
    Normative,
    People,
    Organizations,
}

public sealed record SectionLink(ShellSection Section, string Title, string Glyph);

public sealed class ObjectGroup(Guid? id, string name, IReadOnlyList<ObjectLocation> objects, bool expanded)
{
    public Guid? Id { get; } = id;
    public string Name { get; } = name;
    public IReadOnlyList<ObjectLocation> Objects { get; } = objects;
    public bool IsConstruction => Id.HasValue;
    public bool IsExpanded { get; set; } = expanded;
}

/// <summary>
/// Оболочка: объекты рабочей области и недавние объекты слева, разделы объекта справа.
/// Пользователь не работает с файлами БД: создать / открыть / закрыть объект, видно, где лежат его данные.
/// Каждый объект — своя изолированная БД в своей папке; общая библиотека — одна на рабочую область.
/// </summary>
public sealed class ShellViewModel : ObservableBase, IDisposable
{
    private FileSystemObjectWorkspace _workspace;
    private readonly IAosrDocumentRenderer _renderer;
    private readonly IRegistryRenderer _registryRenderer;
    private RecentObjects _recent;
    private readonly Action<string>? _saveWorkspace;
    private string? _workspaceProblem;
    private readonly List<(string Folder, MaterialsViewModel Materials)> _finishingRecognition = [];
    private SchemesViewModel _schemes;
    private MaterialsViewModel _materials;
    private SectionViewModel? _design;
    private SectionViewModel? _normative;
    private SectionViewModel? _organizations;
    private PeopleViewModel? _people;
    private ObjectCardViewModel? _card;
    private ShellSection _section = ShellSection.Acts;
    private bool _sidebarCollapsed;
    private bool _compactWindow;
    private bool _veryNarrowWindow;
    private bool _hideSaveLabel;
    private double _windowWidth;
    private bool _inspectorOpen;
    private bool _inspectorFullscreen;
    private double _inspectorWidth;
    private bool _backgroundTasksOpen;
    private readonly UiSettings _settings;

    public IReadOnlyList<SectionLink> ObjectNavigation { get; } =
    [
        new(ShellSection.Object, "Карточка объекта", "\uE80F"),
        new(ShellSection.Acts, "Акты АОСР", "\uE8A5"),
        new(ShellSection.Materials, "Материалы", "\uE7B8"),
        new(ShellSection.Schemes, "Схемы и протоколы", "\uE809"),
        new(ShellSection.Design, "Рабочая документация", "\uE8A1"),
    ];

    public IReadOnlyList<SectionLink> ReferenceNavigation { get; } =
    [
        new(ShellSection.Normative, "Нормативы", "\uE82D"),
        new(ShellSection.People, "Люди и подписанты", "\uE716"),
        new(ShellSection.Organizations, "Организации", "\uE731"),
    ];

    public ShellViewModel(FileSystemObjectWorkspace workspace, IAosrDocumentRenderer renderer, ActsViewModel acts,
        IRegistryRenderer? registryRenderer = null, string? templatesSource = null, Action<string>? saveWorkspace = null)
    {
        _workspace = workspace;
        _renderer = renderer;
        _registryRenderer = registryRenderer ?? new Documents.Registry.RegistryRenderer();
        _recent = new RecentObjects(workspace);
        _saveWorkspace = saveWorkspace;
        TemplatesSource = templatesSource;
        Acts = acts;
        _schemes = new SchemesViewModel(acts, null);
        _materials = new MaterialsViewModel(acts, null);
        _materials.RecognitionStarted += OnMaterialRecognitionStarted;
        Acts.PropertyChanged += OnActsPropertyChanged;
        _settings = UiSettings.Current;
        _settings.AppearanceChanged += OnAppearanceChanged;
        CreateObjectCommand = new RelayCommand(p => CreateObject((p as ObjectGroup)?.Id), _ => !HasWorkspaceProblem);
        CreateConstructionCommand = new RelayCommand(() => EditConstruction(null), () => !HasWorkspaceProblem);
        RenameConstructionCommand = new RelayCommand(p => { if (p is ObjectGroup { Id: not null } group) EditConstruction(group); });
        AssignConstructionCommand = new RelayCommand(p => { if (p is ObjectLocation location) AssignConstruction(location); });
        RenameObjectCommand = new RelayCommand(p => { if (p is ObjectLocation location) RenameObject(location); });
        OpenFolderCommand = new RelayCommand(OpenFolder, () => !HasWorkspaceProblem);
        CloseObjectCommand = new RelayCommand(CloseObject, () => Acts.Session is not null);
        OpenRecentCommand = new RelayCommand(p => { if (p is RecentObject r) { OpenRecent(r); } });
        OpenObjectCommand = new RelayCommand(p =>
        {
            if (p is ObjectLocation location) Select(location);
        });
        ShowSectionCommand = new RelayCommand(p =>
        {
            if (p is ShellSection s)
            {
                Section = s;
            }
            else if (Enum.TryParse<ShellSection>(p?.ToString(), out var parsed))
            {
                Section = parsed;
            }
        });
        ShowActsCommand = new RelayCommand(() => Section = ShellSection.Acts);
        ShowSchemesCommand = new RelayCommand(() => Section = ShellSection.Schemes);
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarCollapsed = !IsSidebarCollapsed);
        ToggleInspectorCommand = new RelayCommand(() => IsInspectorOpen = !IsInspectorOpen, () => HasObject);
        CloseInspectorCommand = new RelayCommand(() => IsInspectorOpen = false);
        ToggleInspectorFullscreenCommand = new RelayCommand(() => IsInspectorFullscreen = !IsInspectorFullscreen, () => IsInspectorVisible);
        ToggleBackgroundTasksCommand = new RelayCommand(() => IsBackgroundTasksOpen = !IsBackgroundTasksOpen);
        CancelBackgroundTasksCommand = new RelayCommand(CancelAllBackgroundTasks, () => HasActiveBackgroundTasks);
        ClearCompletedBackgroundTasksCommand = new RelayCommand(ClearCompletedBackgroundTasks, () => HasCompletedBackgroundTasks);
        _sidebarCollapsed = _settings.SidebarCollapsed;
        _inspectorOpen = !_settings.InspectorCollapsed;
        _inspectorWidth = _settings.InspectorWidth;
        _backgroundTasksOpen = _settings.BackgroundPanelExpanded;
        if (Enum.IsDefined(_settings.LastSection))
            _section = _settings.LastSection;
        try
        {
            InitializeWorkspace(workspace);
            RefreshObjects();
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            _workspaceProblem = ex.Message;
        }
    }

    public ActsViewModel Acts { get; }

    public SchemesViewModel Schemes
    {
        get => _schemes;
        private set => SetField(ref _schemes, value);
    }

    public MaterialsViewModel Materials
    {
        get => _materials;
        private set => SetField(ref _materials, value);
    }

    public SectionViewModel? Design
    {
        get => _design;
        private set => SetField(ref _design, value);
    }

    public SectionViewModel? Normative
    {
        get => _normative;
        private set => SetField(ref _normative, value);
    }

    public SectionViewModel? Organizations
    {
        get => _organizations;
        private set => SetField(ref _organizations, value);
    }

    public PeopleViewModel? People
    {
        get => _people;
        private set => SetField(ref _people, value);
    }

    public ObjectCardViewModel? Card
    {
        get => _card;
        private set => SetField(ref _card, value);
    }

    /// <summary>Папка шаблонов поставки (копируются в новый объект).</summary>
    public string? TemplatesSource { get; }

    public RelayCommand CreateObjectCommand { get; }
    public RelayCommand CreateConstructionCommand { get; }
    public RelayCommand RenameConstructionCommand { get; }
    public RelayCommand AssignConstructionCommand { get; }
    public RelayCommand RenameObjectCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    public RelayCommand CloseObjectCommand { get; }

    public void ShowObjectMaterial(Guid id)
    {
        if (Materials.ObjectMaterials is not { } table || table.Table.Items.FirstOrDefault(m => m.Id == id) is not { } material) return;
        Materials.IsLibraryMode = false;
        Section = ShellSection.Materials;
        table.SelectRow(table.Table.RowOf(material), "DisplayName");
    }

    public void WithTrash(Func<IObjectTrash?, ILibraryTrash?, bool> show)
    {
        if (HasWorkspaceProblem) return;
        var session = Acts.Session;
        if (session is not null && !Acts.Save()) return;
        try
        {
            if (session is null)
            {
                using var library = _workspace.OpenLibrary();
                show(null, library as ILibraryTrash);
            }
            else if (show(session.Repository as IObjectTrash, session.Library as ILibraryTrash))
                Reload(session.Location);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
        { ShowMessage?.Invoke("Корзина недоступна: " + ex.Message); }
    }

    public RelayCommand OpenRecentCommand { get; }

    public RelayCommand OpenObjectCommand { get; }

    public RelayCommand ShowSectionCommand { get; }

    public RelayCommand ShowActsCommand { get; }

    public RelayCommand ShowSchemesCommand { get; }

    public RelayCommand ToggleSidebarCommand { get; }

    public RelayCommand ToggleInspectorCommand { get; }

    public RelayCommand CloseInspectorCommand { get; }

    public RelayCommand ToggleInspectorFullscreenCommand { get; }

    public RelayCommand ToggleBackgroundTasksCommand { get; }

    public RelayCommand CancelBackgroundTasksCommand { get; }

    public RelayCommand ClearCompletedBackgroundTasksCommand { get; }

    public ObservableCollection<BackgroundTaskItem> BackgroundTasks { get; } = [];

    /// <summary>Правый контекстный инспектор оболочки открыт (состояние сохраняется в настройках).</summary>
    public bool IsInspectorOpen
    {
        get => _inspectorOpen;
        set
        {
            if (_inspectorOpen != value)
            {
                _inspectorOpen = value;
                UiSettings.Current.InspectorCollapsed = !value;
                if (!value) IsInspectorFullscreen = false;
                OnPropertyChanged(nameof(IsInspectorOpen));
                OnPropertyChanged(nameof(IsInspectorVisible));
                OnPropertyChanged(nameof(IsShellInspectorVisible));
                ToggleInspectorFullscreenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsInspectorVisible => HasObject && IsInspectorOpen;

    /// <summary>Показывать резервный инспектор оболочки только на разделах без собственного контекстного инспектора (на «Акты АОСР» и «Материалы» используется единый ContextInspectorPane раздела).</summary>
    public bool IsShellInspectorVisible => HasObject && IsInspectorOpen &&
        Section is not (ShellSection.Acts or ShellSection.Materials or ShellSection.Design or ShellSection.Normative or ShellSection.People or ShellSection.Organizations);

    public bool IsInspectorFullscreen
    {
        get => _inspectorFullscreen;
        set => SetField(ref _inspectorFullscreen, value);
    }

    public double InspectorWidth
    {
        get => _inspectorWidth;
        set
        {
            double normalized = UiSettings.NormalizeInspectorWidth(value);
            if (_inspectorWidth != normalized)
            {
                _inspectorWidth = normalized;
                UiSettings.Current.InspectorWidth = normalized;
                OnPropertyChanged(nameof(InspectorWidth));
            }
        }
    }

    public string InspectorTitle =>
        ObjectNavigation.Concat(ReferenceNavigation).FirstOrDefault(item => item.Section == Section)?.Title ?? "Инспектор";

    public string InspectorSubtitle => HasObject ? CurrentObjectName : "Объект не открыт";

    public string InspectorSectionSummary => Section switch
    {
        ShellSection.Acts => $"Актов в объекте: {Acts.TotalCount}. С ошибками: {Acts.ErrorCount}.",
        ShellSection.Materials => $"Материалов объекта: {Acts.Data?.ObjectMaterials.Rows.Count ?? 0}.",
        ShellSection.Schemes => $"Схем и протоколов: {Schemes.TotalCount}.",
        ShellSection.Design => $"Записей рабочей документации: {Acts.Data?.Design.Rows.Count ?? 0}.",
        ShellSection.Normative => $"Нормативов: {Acts.Data?.Normative.Rows.Count ?? 0}.",
        ShellSection.People => $"Людей и подписантов: {Acts.Data?.Persons.Rows.Count ?? 0}.",
        ShellSection.Organizations => $"Организаций: {Acts.Data?.Organizations.Rows.Count ?? 0}.",
        _ => CurrentObjectInfo,
    };

    /// <summary>Нижняя панель фоновых задач раскрыта (состояние сохраняется между запусками).</summary>
    public bool IsBackgroundTasksOpen
    {
        get => _backgroundTasksOpen;
        set
        {
            if (SetField(ref _backgroundTasksOpen, value))
                UiSettings.Current.BackgroundPanelExpanded = value;
        }
    }

    public string ShellSaveStatusText => !HasObject
        ? "Объект не открыт"
        : Acts.HasUnsavedChanges ? "Есть несохранённые изменения" : "Сохранено";

    public string AppearanceSummary => UiSettings.Current.FormatAppearanceSummary();

    public int ActiveBackgroundTaskCount => BackgroundTasks.Count(task => task.IsRunning);

    public bool HasActiveBackgroundTasks => ActiveBackgroundTaskCount > 0;

    public bool HasBackgroundTaskItems => BackgroundTasks.Count > 0;

    public bool HasCompletedBackgroundTasks => BackgroundTasks.Any(task => !task.IsRunning);

    public string BackgroundTaskSummary
    {
        get
        {
            var running = BackgroundTasks.FirstOrDefault(task => task.IsRunning);
            if (running is null)
                return "";
            return string.IsNullOrWhiteSpace(running.Detail) ? running.Title : running.Detail;
        }
    }

    /// <summary>Подробный список идущих задач (название и подробность) для подсказки индикатора в строке состояния.</summary>
    public string ActiveTaskDetails => string.Join(Environment.NewLine, BackgroundTasks
        .Where(task => task.IsRunning)
        .Select(task => string.IsNullOrWhiteSpace(task.Detail) ? task.Title : $"{task.Title}: {task.Detail}"));

    public BackgroundTaskItem StartBackgroundTask(string category, string title, string detail, Action? cancel = null, bool isModal = false)
    {
        var item = new BackgroundTaskItem(category, title, detail, cancel, isModal);
        BackgroundTasks.Insert(0, item);
        TrimBackgroundTasks();
        NotifyBackgroundTaskProperties();
        return item;
    }

    public void UpdateBackgroundTask(BackgroundTaskItem task, string detail, string? title = null)
    {
        task.Update(detail, title);
        NotifyBackgroundTaskProperties();
    }

    public void FinishBackgroundTask(BackgroundTaskItem task, BackgroundTaskState state, string detail)
    {
        task.Finish(state, detail);
        TrimBackgroundTasks();
        NotifyBackgroundTaskProperties();
    }

    private void CancelAllBackgroundTasks()
    {
        foreach (var task in BackgroundTasks.Where(item => item.CanCancel).ToArray())
            task.CancelCommand.Execute(null);
    }

    private void ClearCompletedBackgroundTasks()
    {
        for (int index = BackgroundTasks.Count - 1; index >= 0; index--)
        {
            if (!BackgroundTasks[index].IsRunning)
                BackgroundTasks.RemoveAt(index);
        }
        NotifyBackgroundTaskProperties();
    }

    private void TrimBackgroundTasks()
    {
        const int maxItems = 20;
        while (BackgroundTasks.Count > maxItems)
        {
            int removeIndex = -1;
            for (int i = BackgroundTasks.Count - 1; i >= 0; i--)
            {
                if (!BackgroundTasks[i].IsRunning)
                {
                    removeIndex = i;
                    break;
                }
            }
            if (removeIndex < 0) break;
            BackgroundTasks.RemoveAt(removeIndex);
        }
    }

    private void NotifyBackgroundTaskProperties()
    {
        OnPropertyChanged(nameof(ActiveBackgroundTaskCount));
        OnPropertyChanged(nameof(HasActiveBackgroundTasks));
        OnPropertyChanged(nameof(HasBackgroundTaskItems));
        OnPropertyChanged(nameof(HasCompletedBackgroundTasks));
        OnPropertyChanged(nameof(BackgroundTaskSummary));
        OnPropertyChanged(nameof(ActiveTaskDetails));
        CancelBackgroundTasksCommand.RaiseCanExecuteChanged();
        ClearCompletedBackgroundTasksCommand.RaiseCanExecuteChanged();
    }

    public bool IsVeryNarrowWindow => _veryNarrowWindow;

    public double PickerWidth => Math.Clamp(_windowWidth - 360, 48, 260);

    public bool HideSaveLabel => _hideSaveLabel;

    internal static bool ShouldHideSaveLabel(double width, double baseFontSize) =>
        width > 0 && width < Math.Max(900.0, 860.0 + Math.Max(0.0, baseFontSize - 12.0) * 35.0);

    public void SetWindowWidth(double width)
    {
        _windowWidth = width;
        OnPropertyChanged(nameof(PickerWidth));
        SetCompactWindow(width is > 0 and < 900);
        bool veryNarrow = width is > 0 and < 760;
        if (_veryNarrowWindow != veryNarrow)
        {
            _veryNarrowWindow = veryNarrow;
            OnPropertyChanged(nameof(IsVeryNarrowWindow));
        }
        UpdateHideSaveLabel();
    }

    private void UpdateHideSaveLabel()
    {
        bool hideSaveLabel = ShouldHideSaveLabel(_windowWidth, UiSettings.Current.BaseFontSize);
        if (_hideSaveLabel != hideSaveLabel)
        {
            _hideSaveLabel = hideSaveLabel;
            OnPropertyChanged(nameof(HideSaveLabel));
        }
    }

    public void RefreshAppearanceSummary()
    {
        UpdateHideSaveLabel();
        double width = UiSettings.Current.InspectorWidth;
        if (Math.Abs(_inspectorWidth - width) > 0.5)
        {
            _inspectorWidth = width;
            OnPropertyChanged(nameof(InspectorWidth));
        }
        bool openFromSettings = !UiSettings.Current.InspectorCollapsed;
        if (_inspectorOpen != openFromSettings)
        {
            _inspectorOpen = openFromSettings;
            if (!_inspectorOpen) IsInspectorFullscreen = false;
            OnPropertyChanged(nameof(IsInspectorOpen));
            OnPropertyChanged(nameof(IsInspectorVisible));
            OnPropertyChanged(nameof(IsShellInspectorVisible));
            ToggleInspectorFullscreenCommand.RaiseCanExecuteChanged();
        }
        OnPropertyChanged(nameof(AppearanceSummary));
    }

    /// <summary>Левая панель свёрнута до значков разделов (запоминается в настройках пользователя).</summary>
    public bool IsSidebarCollapsed
    {
        get => _sidebarCollapsed;
        set
        {
            if (SetField(ref _sidebarCollapsed, value))
            {
                UiSettings.Current.SidebarCollapsed = value;
                OnPropertyChanged(nameof(IsSidebarExpanded));
                OnPropertyChanged(nameof(IsSidebarCompact));
                OnPropertyChanged(nameof(SidebarToggleGlyph));
            }
        }
    }

    public bool IsSidebarExpanded => !IsSidebarCollapsed;

    public bool IsSidebarCompact => _compactWindow || IsSidebarCollapsed;

    public bool CanToggleSidebar => !_compactWindow;

    public bool ShowSidebarToggle => HasObject && CanToggleSidebar;

    public void SetCompactWindow(bool compact)
    {
        if (_compactWindow == compact) return;
        _compactWindow = compact;
        OnPropertyChanged(nameof(IsSidebarCompact));
        OnPropertyChanged(nameof(CanToggleSidebar));
        OnPropertyChanged(nameof(ShowSidebarToggle));
    }

    /// <summary>Значок кнопки: «развернуть» (›) или «свернуть» (‹).</summary>
    public string SidebarToggleGlyph => IsSidebarCollapsed ? "\uE76C" : "\uE76B";

    /// <summary>Текущий раздел. Таблицы разделов живут всё время (состояние сортировки и фильтров сохраняется).</summary>
    public ShellSection Section
    {
        get => _section;
        set
        {
            if (_section == value)
            {
                return;
            }
            CommitVisibleRecords?.Invoke();
            Acts.CommitPendingEdit();
            Schemes.CommitPendingEdit();
            if (!SetField(ref _section, value))
            {
                return;
            }
            UiSettings.Current.LastSection = value;

            // Связи и справочники общие: при переходе обновляем то, что мог изменить другой раздел.
            switch (value)
            {
                case ShellSection.Schemes:
                    Schemes.OnShown();
                    break;
                case ShellSection.Materials:
                    Materials.OnShown();
                    break;
                case ShellSection.Design:
                    Design?.OnShown();
                    break;
                case ShellSection.People:
                    People?.OnShown();
                    break;
                case ShellSection.Object:
                    Card?.Rebuild();
                    break;
                default:
                    Acts.OnShown();
                    break;
            }

            OnPropertyChanged(nameof(IsActsSection));
            OnPropertyChanged(nameof(IsSchemesSection));
            OnPropertyChanged(nameof(SectionName));
            OnPropertyChanged(nameof(IsShellInspectorVisible));
            OnPropertyChanged(nameof(InspectorTitle));
            OnPropertyChanged(nameof(InspectorSectionSummary));
        }
    }

    public string SectionName => Section.ToString();

    public bool IsActsSection => Section == ShellSection.Acts;

    public bool IsSchemesSection => Section == ShellSection.Schemes;

    public bool HasObject => Acts.Session is not null;

    public ObservableCollection<ObjectLocation> Objects { get; } = [];

    public ObservableCollection<ObjectGroup> ObjectGroups { get; } = [];

    public ObservableCollection<RecentObject> Recent { get; } = [];

    public string WorkspaceRoot => _workspace.Root;

    public bool HasWorkspaceProblem => _workspaceProblem is not null;

    public bool IsWorkspaceReady => !HasWorkspaceProblem;

    internal bool CanBackupWorkspace => IsWorkspaceReady && Acts.Session is null &&
        !Materials.IsRecognizingDocument && _finishingRecognition.All(entry => !entry.Materials.IsRecognizingDocument);

    public string? WorkspaceProblem => _workspaceProblem is null ? null : _workspaceProblem +
        $"\nВыберите другую рабочую папку. Для новой области можно создать папку вне синхронизируемых каталогов, например {FileSystemObjectWorkspace.SuggestedLocalRoot}.";

    public ObjectLocation? CurrentLocation => Acts.Session?.Location;

    public string CurrentObjectInfo => CurrentLocation is { } location ? $"{CurrentObjectName}\n{location.Folder}" : "Объект не открыт";
    public bool HasRecoveryIssues => Acts.Session?.RecoveryIssues.Count > 0;
    public string RecoveryInfo => Acts.Session is { RecoveryIssues.Count: > 0 } session
        ? string.Join("\n", session.RecoveryIssues) + $"\nЖурнал сохранён в {Path.Combine(session.Location.Folder, ".operations")}."
        : "";

    public string CurrentObjectName => CurrentLocation is { } location
        ? ObjectGroups.FirstOrDefault(group => group.Id is not null && group.Id == location.ConstructionSiteId) is { } group
            ? $"{group.Name} / {location.Name}" : location.Name
        : "Выбор объекта";

    /// <summary>Подтвердить потерю несохранённых изменений (Да — сохранить, Нет — отбросить, null — отмена).</summary>
    public Func<bool?>? ConfirmUnsaved { get; set; }

    public Func<string?, (string Name, string OfficialName, string Address)?>? AskNewWorkingObject { get; set; }
    public Func<IReadOnlyList<ConstructionSite>, Guid?, bool, (Guid? SiteId, bool Confirmed)>? AskConstruction { get; set; }
    public Func<string, string, string?>? AskObjectName { get; set; }
    public Action? CommitVisibleRecords { get; set; }

    /// <summary>Выбор папки объекта (null — отмена).</summary>
    public Func<string?>? PickObjectFolder { get; set; }

    /// <summary>Сообщение пользователю (ошибка открытия и т. п.).</summary>
    public Action<string>? ShowMessage { get; set; }
    internal Func<ObjectSession, DraftContent?>? OfferDraft { get; set; }

    internal bool SwitchWorkspace(string folder)
    {
        try
        {
            if (Updates.ReleaseUpdates.IsInstallationPath(folder))
                throw new InvalidOperationException("Рабочую область нужно хранить за пределами каталога программы.");
            var selected = new FileSystemObjectWorkspace(folder);
            if (!HasWorkspaceProblem && string.Equals(selected.Root, _workspace.Root, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!CanLeaveCurrent()) return false;
            InitializeWorkspace(selected);
            var objects = selected.ListObjects();
            _saveWorkspace?.Invoke(selected.Root);

            CloseCurrent();
            _workspace = selected;
            _recent = new RecentObjects(selected);
            _workspaceProblem = null;
            ObjectGroups.Clear();
            RefreshObjects(objects);
            OnPropertyChanged(nameof(WorkspaceRoot));
            OnPropertyChanged(nameof(HasWorkspaceProblem));
            OnPropertyChanged(nameof(IsWorkspaceReady));
            OnPropertyChanged(nameof(WorkspaceProblem));
            CreateObjectCommand.RaiseCanExecuteChanged();
            CreateConstructionCommand.RaiseCanExecuteChanged();
            OpenFolderCommand.RaiseCanExecuteChanged();
            return true;
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Рабочая папка не выбрана. Выберите другую папку.\n\n" + ex.Message);
            return false;
        }
    }

    private static void InitializeWorkspace(FileSystemObjectWorkspace workspace)
    {
        workspace.CheckCompatibility();
        using var library = workspace.OpenLibrary();
    }

    private static bool WorkspaceError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or System.Data.Common.DbException;

    /// <summary>Создать новый объект в рабочей папке (своя БД, копии шаблонов) и открыть его.</summary>
    public ObjectLocation? CreateObject(string name, string address, Guid? constructionSiteId = null, string? officialName = null)
    {
        if (HasWorkspaceProblem || !CanLeaveCurrent())
        {
            return null;
        }

        using (_workspace.OpenLibrary()) { }
        var location = ObjectSetup.Create(_workspace, name, address, TemplatesSource, officialName);
        if (constructionSiteId is { } siteId)
            location = _workspace.SetConstructionSite(location, siteId);
        RefreshObjects();
        Select(location, skipConfirm: true);
        Section = ShellSection.Object;
        return location;
    }

    /// <summary>Можно ли уйти с текущего объекта (спросить про несохранённое).</summary>
    public bool CanLeaveCurrent()
    {
        Acts.RefreshCounts();
        if (!Acts.HasWorkingDraftChanges)
        {
            return true;
        }

        bool? answer = ConfirmUnsaved is null ? false : ConfirmUnsaved();
        return answer switch
        {
            true => Acts.Save(),
            false => Acts.DiscardWrittenDraft(),
            null => false,
        };
    }

    public void Dispose()
    {
        _settings.AppearanceChanged -= OnAppearanceChanged;
        Acts.PropertyChanged -= OnActsPropertyChanged;
        _materials.RecognitionStarted -= OnMaterialRecognitionStarted;
        CloseCurrent();
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) => RefreshAppearanceSummary();

    private void OnActsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActsViewModel.HasUnsavedChanges) or nameof(ActsViewModel.TotalCount) or nameof(ActsViewModel.ErrorCount))
        {
            OnPropertyChanged(nameof(ShellSaveStatusText));
            OnPropertyChanged(nameof(InspectorSectionSummary));
        }
    }

    private void OnMaterialRecognitionStarted(MaterialRecognitionOperation operation)
    {
        var task = StartBackgroundTask("Распознавание", "Распознавание документов материалов", operation.Detail, operation.Cancel);
        operation.ProgressChanged += () => UpdateBackgroundTask(task, operation.Detail);
        operation.Finished += () => FinishBackgroundTask(task, operation.Outcome, operation.Detail);
    }

    internal string? UpdateBlockReason()
    {
        if (HasActiveBackgroundTasks || Materials.IsRecognizingDocument ||
            _finishingRecognition.Any(entry => entry.Materials.IsRecognizingDocument))
            return "Дождитесь завершения рабочих операций перед обновлением.";
        Acts.RefreshCounts();
        return Acts.HasWorkingDraftChanges ? "Сохраните изменения или завершите ввод перед обновлением." : null;
    }

    private void CreateObject(Guid? constructionSiteId)
    {
        try
        {
            var sites = _workspace.ListConstructionSites();
            if (constructionSiteId is null)
            {
                if (sites.Count == 0)
                {
                    EditConstruction(null);
                    sites = _workspace.ListConstructionSites();
                    if (sites.Count == 0) return;
                }
                if (sites.Count == 1)
                    constructionSiteId = sites[0].Id;
                else if (AskConstruction?.Invoke(sites, CurrentLocation?.ConstructionSiteId, false) is (var siteId, true))
                    constructionSiteId = siteId;
                else
                    return;
            }
            string? groupName = sites.SingleOrDefault(site => site.Id == constructionSiteId)?.Name;
            if (AskNewWorkingObject?.Invoke(groupName) is { } input)
                CreateObject(input.Name, input.Address, constructionSiteId, input.OfficialName);
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Объект не создан: " + ex.Message);
        }
    }

    private void EditConstruction(ObjectGroup? group)
    {
        if (AskObjectName?.Invoke(group is null ? "Новое строительство" : "Переименовать строительство", group?.Name ?? "") is not { } name)
            return;
        try
        {
            if (group?.Id is { } id) _workspace.RenameConstructionSite(id, name);
            else _workspace.CreateConstructionSite(name);
            RefreshObjects();
            RaiseObjectChanged();
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Изменение строительства не сохранено. " + ex.Message);
        }
    }

    private void AssignConstruction(ObjectLocation location)
    {
        try
        {
            var sites = _workspace.ListConstructionSites();
            if (sites.Count == 0)
            {
                ShowMessage?.Invoke("Сначала создайте строительный объект.");
                return;
            }
            if (AskConstruction?.Invoke(sites, location.ConstructionSiteId, true) is not (var siteId, true))
                return;
            bool reopen = SameObject(location);
            if (reopen && !SaveBeforeObjectChange()) return;
            var updated = _workspace.SetConstructionSite(location, siteId);
            RefreshObjects();
            if (reopen) Reload(updated);
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Принадлежность рабочей базы не изменена. " + ex.Message);
        }
    }

    private void RenameObject(ObjectLocation location)
    {
        if (AskObjectName?.Invoke("Переименовать рабочий объект", location.Name) is not { } name || name == location.Name)
            return;
        _finishingRecognition.RemoveAll(entry => !entry.Materials.IsRecognizingDocument);
        if (_finishingRecognition.Any(entry => string.Equals(entry.Folder, location.Folder, StringComparison.OrdinalIgnoreCase)))
        {
            ShowMessage?.Invoke("Дождитесь завершения остановки распознавания в рабочей базе.");
            return;
        }
        bool reopen = SameObject(location);
        if (reopen)
        {
            if (!SaveBeforeObjectChange()) return;
            CloseCurrent();
        }
        ObjectLocation target = location;
        try
        {
            _recent.Rename(location, location);
            target = _workspace.RenameObject(location, name);
            _recent.Rename(location, target);
            RefreshObjects();
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Переименование рабочей базы не завершено. " + ex.Message);
        }
        finally
        {
            if (reopen) Open(target);
        }
    }

    private bool SameObject(ObjectLocation location) =>
        string.Equals(location.Folder, CurrentLocation?.Folder, StringComparison.OrdinalIgnoreCase);

    private bool SaveBeforeObjectChange()
    {
        if (Materials.IsRecognizingDocument)
        {
            ShowMessage?.Invoke("Дождитесь завершения прикрепления и распознавания документов.");
            return false;
        }
        CommitVisibleRecords?.Invoke();
        if (Acts.Save()) return true;
        ShowMessage?.Invoke("Сначала устраните ошибки сохранения рабочей базы.");
        return false;
    }

    private void OpenFolder()
    {
        if (PickObjectFolder?.Invoke() is not { } folder)
        {
            return;
        }

        try
        {
            if (Updates.ReleaseUpdates.IsInstallationPath(folder))
                throw new InvalidOperationException("Объект нужно хранить за пределами каталога программы.");
            if (StoragePath.HasLink(folder))
                throw new InvalidOperationException("Выберите локальную папку объекта. Путь содержит файловую ссылку или облачный заполнитель.");
            if (_workspace.TryLocate(folder) is not { } location)
                throw new InvalidOperationException("В папке нет данных объекта DocSet (object.docset):\n" + folder);
            Select(location);
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Объект не открыт: " + ex.Message);
        }
    }

    private void OpenRecent(RecentObject recent)
    {
        try
        {
            if (_recent.Resolve(recent) is { } location)
            {
                Select(location);
                return;
            }
            ShowMessage?.Invoke("Папка рабочей базы недоступна.\n" + recent.Folder);
            _recent.Remove(recent.Folder);
            RefreshRecent();
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Объект не открыт. " + ex.Message);
        }
    }

    private void CloseObject()
    {
        if (!CanLeaveCurrent())
        {
            return;
        }

        CloseCurrent();
    }

    private void Select(ObjectLocation location, bool skipConfirm = false)
    {
        if (string.Equals(location.Folder, Acts.Session?.Location.Folder, StringComparison.OrdinalIgnoreCase))
            return;
        if (HasWorkspaceProblem || !skipConfirm && !CanLeaveCurrent())
        {
            return;
        }

        Open(location);
    }

    private void Open(ObjectLocation location)
    {
        ObjectSession session;
        try
        {
            session = ObjectSession.Open(_workspace, location, _renderer, _registryRenderer);
        }
        catch (Exception ex) when (WorkspaceError(ex))
        {
            ShowMessage?.Invoke("Объект не открыт: " + ex.Message + "\nРабочую папку можно сменить в меню приложения.");
            return;
        }

        CloseCurrent();
        var draft = OfferDraft?.Invoke(session);
        Acts.Load(session, draft);
        var data = Acts.Data!;
        Schemes.Detach();
        Schemes = new SchemesViewModel(Acts, Acts.Library);
        Materials.RecognitionStarted -= OnMaterialRecognitionStarted;
        Materials.Detach();
        Materials = new MaterialsViewModel(Acts, data);
        Materials.RecognitionStarted += OnMaterialRecognitionStarted;
        Design = SectionViewModel.Design(Acts, data);
        Normative = SectionViewModel.Normative(Acts, data);
        Organizations = SectionViewModel.Organizations(Acts, data);
        People = new PeopleViewModel(Acts, data);
        Card = new ObjectCardViewModel(session, data, _registryRenderer, TemplatesSource) { Navigate = s => Section = s };
        Card.RestoreDraftInputs(draft?.Inputs ?? []);
        if (draft is not null) session.EditingHistory.Clear();
        _recent.Add(location with { ObjectId = session.Catalog.Site.Id });
        RefreshRecent();
        RaiseObjectChanged();
        if (HasRecoveryIssues)
            ShowMessage?.Invoke("Объект открыт. Некоторые операции требуют проверки.\n\n" + RecoveryInfo);
    }

    private void Reload(ObjectLocation location)
    {
        CloseCurrent();
        Open(location);
    }

    private void CloseCurrent()
    {
        var session = Acts.Session;
        _finishingRecognition.RemoveAll(entry => !entry.Materials.IsRecognizingDocument);
        if (session is not null && Materials.IsRecognizingDocument)
            _finishingRecognition.Add((session.Location.Folder, Materials));
        Acts.Unload();
        Schemes.Detach();
        Schemes = new SchemesViewModel(Acts, null);
        Materials.RecognitionStarted -= OnMaterialRecognitionStarted;
        Materials.Detach();
        Materials = new MaterialsViewModel(Acts, null);
        Materials.RecognitionStarted += OnMaterialRecognitionStarted;
        Design?.Detach();
        Normative?.Detach();
        Organizations?.Detach();
        People?.Detach();
        Design = null;
        Normative = null;
        Organizations = null;
        People = null;
        Card = null;
        session?.Dispose();
        RaiseObjectChanged();
    }

    private void RaiseObjectChanged()
    {
        OnPropertyChanged(nameof(HasObject));
        OnPropertyChanged(nameof(ShowSidebarToggle));
        OnPropertyChanged(nameof(IsInspectorVisible));
        OnPropertyChanged(nameof(IsShellInspectorVisible));
        OnPropertyChanged(nameof(CurrentLocation));
        OnPropertyChanged(nameof(CurrentObjectInfo));
        OnPropertyChanged(nameof(CurrentObjectName));
        OnPropertyChanged(nameof(InspectorTitle));
        OnPropertyChanged(nameof(InspectorSubtitle));
        OnPropertyChanged(nameof(InspectorSectionSummary));
        OnPropertyChanged(nameof(ShellSaveStatusText));
        OnPropertyChanged(nameof(HasRecoveryIssues));
        OnPropertyChanged(nameof(RecoveryInfo));
        NotifyBackgroundTaskProperties();
        if (!HasObject) IsInspectorFullscreen = false;
        CloseObjectCommand.RaiseCanExecuteChanged();
        ToggleInspectorCommand.RaiseCanExecuteChanged();
        ToggleInspectorFullscreenCommand.RaiseCanExecuteChanged();
    }

    internal void RefreshObjects() => RefreshObjects(_workspace.ListObjects());

    private void RefreshObjects(IReadOnlyList<ObjectLocation> objects)
    {
        var sites = _workspace.ListConstructionSites();
        var expanded = ObjectGroups.ToDictionary(group => group.Id ?? Guid.Empty, group => group.IsExpanded);
        Objects.Clear();
        foreach (var o in objects)
        {
            Objects.Add(o);
        }

        ObjectGroups.Clear();
        foreach (var site in sites)
            ObjectGroups.Add(new(site.Id, site.Name, objects.Where(o => o.ConstructionSiteId == site.Id).ToArray(), expanded.GetValueOrDefault(site.Id, true)));
        var unassigned = objects.Where(o => o.ConstructionSiteId is null).ToArray();
        if (unassigned.Length > 0)
            ObjectGroups.Add(new(null, "Не распределены", unassigned, expanded.GetValueOrDefault(Guid.Empty, true)));
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        Recent.Clear();
        foreach (var r in _recent.Load(Objects, ObjectGroups))
        {
            Recent.Add(r);
        }
    }

}

/// <summary>Недавний объект в выбранной рабочей папке.</summary>
public sealed record RecentObject(string Folder, string Name, Guid? ObjectId = null)
{
    public string? ConstructionName { get; init; }
    public string Display => ConstructionName is { } name ? $"{name} / {Name}" : Name;
}

/// <summary>Последние объекты хранятся в recent.json этой рабочей области.</summary>
internal sealed class RecentObjects(FileSystemObjectWorkspace workspace)
{
    private const int Limit = 10;

    public IReadOnlyList<RecentObject> Load(IReadOnlyList<ObjectLocation> objects, IEnumerable<ObjectGroup> groups) =>
        Read().Select(r => Resolve(r, objects)).OfType<ObjectLocation>()
            .DistinctBy(location => location.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(location => new RecentObject(location.Folder, location.Name, location.ObjectId)
            {
                ConstructionName = groups.FirstOrDefault(g => g.Id is not null && g.Id == location.ConstructionSiteId)?.Name,
            }).ToArray();

    private IReadOnlyList<RecentObject> Read()
    {
        try
        {
            string path = StoragePath.Require(workspace.Root, "recent.json");
            if (!File.Exists(path)) return [];
            var entries = JsonSerializer.Deserialize<List<RecentObject?>>(File.ReadAllText(path)) ?? [];
            return entries.OfType<RecentObject>().Take(Limit).ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    public ObjectLocation? Resolve(RecentObject recent, IReadOnlyList<ObjectLocation>? objects = null)
    {
        objects ??= workspace.ListObjects();
        return objects.FirstOrDefault(o => string.Equals(o.Folder, recent.Folder, StringComparison.OrdinalIgnoreCase) &&
            (recent.ObjectId is null || o.ObjectId == recent.ObjectId))
            ?? (recent.ObjectId is { } id && objects.Where(o => o.ObjectId == id).Take(2).ToArray() is [var only] ? only : null);
    }

    public void Add(ObjectLocation location)
    {
        if (!EqualPath(Path.GetDirectoryName(location.Folder) ?? "", workspace.Root) &&
            !workspace.ListObjects().Any(o => EqualPath(location.Folder, o.Folder))) return;
        var list = Read().Where(r => !EqualPath(r.Folder, location.Folder) &&
            (location.ObjectId is null || r.ObjectId != location.ObjectId)).ToList();
        list.Insert(0, new RecentObject(location.Folder, location.Name, location.ObjectId));
        Save(list.Take(Limit));
    }

    public void Rename(ObjectLocation source, ObjectLocation target) => Save(Read().Select(r =>
        EqualPath(r.Folder, source.Folder) && (r.ObjectId is null || r.ObjectId == target.ObjectId)
            ? new RecentObject(target.Folder, target.Name, target.ObjectId) : r));

    public void Remove(string folder) => Save(Read().Where(r => !EqualPath(r.Folder, folder)));

    private static bool EqualPath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Save(IEnumerable<RecentObject> list)
    {
        try
        {
            string path = StoragePath.Require(workspace.Root, "recent.json");
            string temporary = StoragePath.Require(workspace.Root, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(list.ToList()));
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Список недавних — удобство, не данные: ошибка записи не мешает работе.
        }
    }
}
