using System.Diagnostics;
using System.Globalization;
using System.IO;
using DocSet.Application.Acts;
using DocSet.Application.Commands;
using DocSet.Application.Generation;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Poc;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Acts;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// Модель представления экрана «Акты»: таблица актов открытого объекта (Excel-подобная работа из Фазы 1A),
/// редактор выбранного АОСР, сохранение через единый прикладной слой и раздельное формирование черновиков,
/// окончательных выпусков и исторических редакций (Foundation D).
/// </summary>
public sealed partial class ActsViewModel : GridViewModel<ActRow>
{
    private ObjectSession? _session;
    private ObjectData? _data;
    private HashSet<Guid> _savedIds = [];
    private ActEditorModel? _actEditor;
    private ActRow? _currentRow;
    private string _objectTitle = "Объект не открыт";
    private string _objectSubtitle = string.Empty;
    private string _generatedInfo = string.Empty;
    private string? _lastGeneratedPath;
    private bool _isGeneratedCurrent;
    private string _startupInfo = string.Empty;
    private string _massStatus = "Готов";
    private string _suffixFilter = AllSuffixes;

    public ActsViewModel()
        : base(new ActGridEditor(), new ActFilterSet(), ColumnKeys.WorkName, frozenColumnCount: 0)
    {
        ApplyStatusCommand = new RelayCommand(p => ApplyStatus(p as string ?? MassStatus));
        ApplyMarkedStatusCommand = new RelayCommand(() => ApplyMarkedStatus(MassStatus));
        LoadRowsCommand = new RelayCommand(p => LoadRows(int.Parse(p?.ToString() ?? "1000", CultureInfo.InvariantCulture)));
        GenerateCommand = new RelayCommand(() => GenerateCurrent(), () => _session is not null && CurrentRow is not null);
        GenerateDraftCommand = new RelayCommand(() => GenerateCurrentDraft(), () => _session is not null && CurrentRow is not null);
        ReproduceHistoricalCommand = new RelayCommand(() => ReproduceSelectedHistorical(), () => _session is not null && CurrentRow is not null && ActEditor?.SelectedHistoricalRevision is not null);
        UpdateVersionsCommand = new RelayCommand(() => RunTimed("Обновление версий акта", () =>
        {
            if (_session is null || CurrentRow is not { } row) return "Выберите акт";
            if (!SuppressDialogs && ConfirmWarnings?.Invoke($"Закрепить текущий состав акта {row.FinalNumber} для следующих выпусков? Ранее созданные комплекты сохранятся.") == false)
                return "Закрепление оставлено без изменений";
            if (!Save()) return "Не сохранено";
            _session.Generation.UpdateActVersions(row.ActId);
            UpdateGeneratedInfo();
            ActEditor?.RefreshIssues();
            return "Версии выбранного акта обновлены; прежние комплекты сохранены";
        }));
        OpenGeneratedCommand = new RelayCommand(OpenGenerated, () => File.Exists(_lastGeneratedPath));
        OpenFolderCommand = new RelayCommand(OpenGeneratedFolder, () => _session is not null);
        InitializeWorkspaceFeatures();
    }

    public new ActGridEditor Editor => (ActGridEditor)base.Editor;

    public IReadOnlyList<string> Statuses => ActRow.Statuses;

    public RelayCommand ApplyStatusCommand { get; }

    public RelayCommand ApplyMarkedStatusCommand { get; }

    public RelayCommand LoadRowsCommand { get; }

    public RelayCommand GenerateCommand { get; }

    public RelayCommand GenerateDraftCommand { get; }

    public RelayCommand ReproduceHistoricalCommand { get; }

    public RelayCommand UpdateVersionsCommand { get; }

    public RelayCommand OpenGeneratedCommand { get; }

    public RelayCommand OpenFolderCommand { get; }

    /// <summary>Открытый объект (null — режим замеров на тестовых строках).</summary>
    public ObjectSession? Session => _session;

    /// <summary>Библиотека схем открытого объекта (раздел «Схемы»); сохраняется вместе с актами.</summary>
    public SchemeLibrary? Library => _data?.Schemes;

    /// <summary>Данные открытого объекта для разделов (справочники, общая библиотека); сохраняются вместе с актами.</summary>
    public ObjectData? Data => _data;

    /// <summary>Подтвердить формирование при предупреждениях проверки (текст → да/нет).</summary>
    public Func<string, bool>? ConfirmWarnings { get; set; }

    /// <summary>Подтвердить прикладную операцию (редактирование подписанного акта, отмена, повторное открытие, удаление).</summary>
    public Func<ConfirmationRequest, bool>? ConfirmOperation { get; set; }

    /// <summary>Диалог выбора состава копирования актов (D.2).</summary>
    public Func<int, ActCopyOptions, ActCopyOptions?>? AskCopyOptions { get; set; }

    /// <summary>Зафиксировать незавершённый ввод в правом инспекторе перед переключением акта или выпуском.</summary>
    public Action? CommitInspectorInput { get; set; }

    /// <summary>Индикатор длительной операции (курсор ожидания) — задаёт окно.</summary>
    public Func<IDisposable>? BusyScope { get; set; }

    /// <summary>Папка комплекта последнего сформированного акта.</summary>
    public string? LastKitFolder { get; private set; }

    /// <summary>Акты открытого объекта в текущем (в том числе несохранённом) состоянии.</summary>
    public IEnumerable<Act> CurrentActs => Editor.Rows.Select(r => r.Act);

    /// <summary>Редактор выбранного акта (есть, когда открыт объект).</summary>
    public ActEditorModel? ActEditor
    {
        get => _actEditor;
        private set => SetField(ref _actEditor, value);
    }

    public ActRow? CurrentRow
    {
        get => _currentRow;
        private set
        {
            if (SetField(ref _currentRow, value))
            {
                GenerateCommand.RaiseCanExecuteChanged();
                GenerateDraftCommand.RaiseCanExecuteChanged();
                ReproduceHistoricalCommand.RaiseCanExecuteChanged();
                SetCurrentStatusCommand?.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(HasCurrentRow));
            }
        }
    }

    public string ObjectTitle
    {
        get => _objectTitle;
        private set => SetField(ref _objectTitle, value);
    }

    public string ObjectSubtitle
    {
        get => _objectSubtitle;
        private set => SetField(ref _objectSubtitle, value);
    }

    /// <summary>«Сформирован …» для выбранного акта и актуальность относительно текущих данных.</summary>
    public string GeneratedInfo
    {
        get => _generatedInfo;
        private set => SetField(ref _generatedInfo, value);
    }

    public bool IsGeneratedCurrent
    {
        get => _isGeneratedCurrent;
        private set => SetField(ref _isGeneratedCurrent, value);
    }

    public string? LastGeneratedPath
    {
        get => _lastGeneratedPath;
        private set
        {
            if (SetField(ref _lastGeneratedPath, value))
            {
                OpenGeneratedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Последний результат формирования (для сценария end-to-end и замеров).</summary>
    public AosrGenerationOutcome? LastGeneration { get; private set; }

    public string MassStatus
    {
        get => _massStatus;
        set => SetField(ref _massStatus, value);
    }

    public string StartupInfo
    {
        get => _startupInfo;
        set => SetField(ref _startupInfo, value);
    }

    protected override bool CanSave => _session is not null && HasUnsavedChanges;

    public void LoadRows(int count)
    {
        var sw = Stopwatch.StartNew();
        var rows = TestDataGenerator.Generate(count);
        double generateMs = sw.Elapsed.TotalMilliseconds;
        LoadRows(rows, $"генерация {generateMs:0} мс");
    }

    public void LoadRows(IReadOnlyList<ActRow> rows, string? note = null)
    {
        RunTimed($"Загрузка {rows.Count:N0} строк", () =>
        {
            Surface?.CommitEdit();
            Editor.Load(rows);
            return note is null ? $"Загружено {rows.Count:N0} тестовых строк" : $"Загружено {rows.Count:N0} тестовых строк ({note})";
        });
    }

    /// <summary>Показать акты открытого объекта. История отмены очищается; несохранённого нет.</summary>
    public void Load(ObjectSession session, DraftContent? recovered = null)
    {
        RunTimed("Загрузка списка актов", () =>
        {
            Surface?.CommitEdit();
            _session = session;
            Editor.UseSessionHistory(session.EditingHistory);
            Editor.ValidateBulk = previews =>
            {
                var catalog = session.Catalog;
                var mask = catalog.Site.Settings.NumberMask;
                var replacements = previews.Values.ToDictionary(row => row.ActId, row => row.Act);
                var working = CurrentActs.Where(act => !replacements.ContainsKey(act.Id)).Concat(replacements.Values).ToArray();
                bool numbersChanged = previews.Any(pair =>
                    ActNumbering.ComparisonKey(pair.Key.Act, mask) != ActNumbering.ComparisonKey(pair.Value.Act, mask));
                return session.Commands.ValidateWorkingActEdits(working, replacements.Values.ToArray(), catalog, numbersChanged);
            };
            var context = ActRowContext.For(session.Catalog);
            var rows = (recovered?.Acts ?? session.InitialActs)
                .Select(a => AttachRowGuards(new ActRow(a, context) { IsDirty = recovered is not null }))
                .ToList();
            Editor.NewRow = () => AttachRowGuards(new ActRow(NewAct(session), context) { IsDirty = true });
            Editor.Load(rows);
            _savedIds = session.InitialActs.Select(a => a.Id).ToHashSet();
            _data = new ObjectData(session.Catalog, () => CurrentActs, session.Files, session.Location.Folder, session.Library.Folder,
                session.ConstructionDesign, session.EditingHistory);
            _data.Changed += (_, _) => RefreshCounts();
            var editor = new ActEditorModel(session.Catalog)
            {
                IssuesProvider = act => session.Generation.Check(act, session.Catalog, ValidationLevel.FinalRelease, CurrentActs.ToArray()).Issues,
                BeforeMutateAct = EnsureActEditable,
                History = Editor.History,
            };
            editor.ActChanged += (_, _) => RefreshCounts();
            editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ActEditorModel.SelectedHistoricalRevision))
                    ReproduceHistoricalCommand.RaiseCanExecuteChanged();
            };
            ActEditor = editor;
            CurrentRow = null;
            DraftStatus = recovered is null ? string.Empty : "Черновик восстановлен";
            if (recovered is not null) RestoreDraftInputs(recovered);
            ObjectTitle = session.Catalog.Site.Name.Length > 0 ? session.Catalog.Site.Name : session.Location.Name;
            ObjectSubtitle = $"{session.Location.Folder} · актов: {rows.Count:N0}";
            string restored = session.RestoredToLibrary > 0 ? $"; в общую библиотеку возвращено записей: {session.RestoredToLibrary}" : string.Empty;
            GeneratedInfo = string.Empty;
            LastGeneratedPath = null;
            OpenFolderCommand.RaiseCanExecuteChanged();
            RefreshSuffixes();
            return $"Объект открыт: актов {rows.Count:N0} (БД и справочники — {session.OpenMs:0} мс){restored}";
        });
    }

    /// <summary>Закрыть объект (после сохранения или отказа от изменений).</summary>
    public void Unload()
    {
        DraftStatus = string.Empty;
        Surface?.CommitEdit();
        Editor.UseSessionHistory(null);
        Editor.ValidateBulk = null;
        Editor.NewRow = static () => new ActRow();
        Editor.Load([]);
        _savedIds = [];
        _session = null;
        _data = null;
        ActEditor = null;
        CurrentRow = null;
        ObjectTitle = "Объект не открыт";
        ObjectSubtitle = string.Empty;
        GeneratedInfo = string.Empty;
        RefreshCounts();
    }

    /// <summary>Вернулись в раздел «Акты»: справочник схем мог измениться — обновить выбор и список схем акта.</summary>
    public void OnShown()
    {
        if (ActEditor is { } editor)
        {
            editor.RefreshLibrary();
        }

        foreach (var row in Editor.Rows)
        {
            row.RefreshNumber();
        }

        RefreshSuffixes();
        RefreshCounts();
    }

    /// <summary>Суффиксы актов объекта для быстрого фильтра «Система».</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> Suffixes { get; } = [];

    /// <summary>Быстрый фильтр по суффиксу (системе): «все» — без фильтра.</summary>
    public string SuffixFilter
    {
        get => _suffixFilter;
        set
        {
            string v = string.IsNullOrEmpty(value) ? AllSuffixes : value;
            if (!SetField(ref _suffixFilter, v))
            {
                return;
            }

            if (Filters.ByColumn[ColumnKeys.Suffix] is DocSet.Application.Grid.TextFilter f)
            {
                f.Exact = true;
                f.Text = v == AllSuffixes ? string.Empty : v;
                ApplyFilterNow();
            }
        }
    }

    public const string AllSuffixes = "все";

    public void RefreshSuffixes()
    {
        var list = Editor.Rows.Select(r => r.Suffix).Append(_session?.Catalog.Site.Settings.DefaultSuffix ?? string.Empty)
            .Where(s => s.Trim().Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        string keep = _suffixFilter;
        Suffixes.Clear();
        Suffixes.Add(AllSuffixes);
        foreach (string s in list)
        {
            Suffixes.Add(s);
        }

        _suffixFilter = Suffixes.Contains(keep) ? keep : AllSuffixes;
        OnPropertyChanged(nameof(SuffixFilter));
        if (_session is not null)
        {
            ObjectSubtitle = $"{_session.Location.Folder} · актов: {Editor.Rows.Count:N0}";
        }
    }

    protected override ActRow? SelectedRowForEditing => CurrentRow;

    protected override void ApplySelection(ActRow? row)
    {
        if (row is null && ActEditor is { } editor)
        {
            CurrentRow = null;
            editor.Load(null);
            UpdateGeneratedInfo();
            return;
        }

        OnCurrentRowChanged(row);
    }

    public override void OnCurrentRowChanged(object? row)
    {
        var actRow = row as ActRow;
        if (ActEditor is not { } editor)
        {
            return;
        }

        if (actRow is null && CurrentRow is not null && Editor.Rows.Contains(CurrentRow))
        {
            return;
        }

        if (ReferenceEquals(actRow, CurrentRow) && ReferenceEquals(editor.Row, actRow))
        {
            return;
        }

        RunTimed("Открытие акта", () =>
        {
            CommitInspectorInput?.Invoke();
            CurrentRow = actRow;
            editor.Load(actRow);
            UpdateGeneratedInfo();
            return null;
        });
    }

    /// <summary>
    /// Безопасное копирование выделенных актов с диалогом состава копирования (D.2).
    /// Копии получают новые ActId, пустые номера, статус Черновик и не наследуют историю выпуска/подписания.
    /// </summary>
    public override void DuplicateSelectedRows() => RunTimed("Копирование актов", () =>
    {
        var s = Snapshot();
        var selected = Rows(s.SelectedRows);
        if (selected.Count == 0 && CurrentRow is { } current)
            selected = [current];
        return DuplicateRowsCore(selected, s.CurrentColumnKey);
    });

    private string DuplicateRowsCore(IReadOnlyList<ActRow> selected, string? returnColumnKey)
    {
        if (selected.Count == 0)
            return "Не выбраны акты для копирования";

        var initial = UiSettings.Current.ActCopyOptions;
        var chosen = !SuppressDialogs && AskCopyOptions is { } ask
            ? ask(selected.Count, initial)
            : initial;
        if (chosen is null)
            return "Копирование отменено";

        UiSettings.Current.ActCopyOptions = chosen;
        var ordered = Editor.OrderRows(selected);
        if (ordered.Count == 0)
            return "Не выбраны акты для копирования";

        IReadOnlyList<ActRow> clones;
        if (_session is not null)
        {
            var copyResult = _session.Commands.CopyActs(ordered.Select(r => r.Act).ToArray(), chosen, _session.Catalog);
            if (!copyResult.IsSuccess || copyResult.Value is not { } copiedActs)
            {
                string message = string.Join("\n", copyResult.Errors.Select(e => "• " + e.Message));
                RaiseUserError(message);
                return "Копирование не выполнено: " + copyResult.Errors[0].Message;
            }
            clones = Editor.InsertCopiedActs(ordered, copiedActs, ordered[0].Context);
        }
        else
        {
            clones = Editor.CopyActs(ordered, chosen);
        }

        foreach (var clone in clones) AttachRowGuards(clone);
        if (clones.Count > 0)
        {
            SelectRow(clones[0], returnColumnKey ?? ColumnKeys.WorkName);
            RefreshSuffixes();
        }

        return clones.Count == 1
            ? "Скопирован 1 акт (черновик без номера)"
            : $"Скопировано актов: {clones.Count:N0} (черновики без номеров)";
    }

    protected override bool ConfirmDelete(IReadOnlyList<ActRow> rows)
    {
        if (_session is null || rows.Count == 0) return true;
        var result = _session.Commands.PrepareDeleteActs(rows.Select(r => r.Act).ToArray(), catalog: _session.Catalog);
        if (result.Status != CommandStatus.ConfirmationRequired || result.Confirmation is not { } confirmation)
            return result.IsSuccess;

        if (!AskUserConfirmation(confirmation))
            return false;

        var confirmed = _session.Commands.PrepareDeleteActs(rows.Select(r => r.Act).ToArray(), confirmation.Fingerprint, _session.Catalog);
        if (confirmed.IsSuccess) _clearHistoryAfterDelete = true;
        return confirmed.IsSuccess;
    }

    private bool _clearHistoryAfterDelete;

    protected override void OnRowsDeleted()
    {
        if (!_clearHistoryAfterDelete) return;
        _clearHistoryAfterDelete = false;
        Editor.History.Clear();
    }

    protected override void OnHistoryReplayed()
    {
        if (_data is not null)
        {
            foreach (var row in Editor.Rows)
                if (_data.ActLinksChanged(row.ActId)) row.Refresh();
        }
        if (ActEditor?.Row is not null)
            ActEditor.Rebuild();
    }

    /// <summary>
    /// Сохранить рабочий набор через единый прикладной слой (D.1, D.3, D.6 уровень 1):
    /// проверка ввода, каталога, ссылочной целостности, ревизий и уникальности номеров по строительству.
    /// </summary>
    public override bool Save() =>
        SaveCore(suppressUserErrors: false) is MaterialWorkingSetSaveStatus.Saved or MaterialWorkingSetSaveStatus.NoChanges;

    /// <summary>
    /// Типизированное сохранение рабочего набора для единого сценария прикрепления материалов:
    /// различает сохранение, отсутствие изменений, блокировку локальным вводом, конфликт ревизий и системный отказ,
    /// не теряя незавершённый ввод и не выдавая серию модальных ошибок.
    /// </summary>
    internal MaterialWorkingSetSaveStatus SaveWorkingSetForWorkflow() =>
        SaveCore(suppressUserErrors: true);

    private MaterialWorkingSetSaveStatus SaveCore(bool suppressUserErrors)
    {
        if (_session is null)
        {
            return MaterialWorkingSetSaveStatus.Failed;
        }

        var status = MaterialWorkingSetSaveStatus.Failed;
        RunTimed("Сохранение", () =>
        {
            Surface?.CommitEdit();
            CommitForSave?.Invoke();
            if (!_session.Library.HasCurrentRevision())
            {
                const string conflictMessage = "Общая библиотека изменилась в другой сессии. Обновите данные перед сохранением.";
                if (!suppressUserErrors)
                    RaiseUserError(conflictMessage);
                status = MaterialWorkingSetSaveStatus.RevisionConflict;
                return "Не сохранено: " + conflictMessage;
            }

            var rows = Editor.Rows;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Act.SortOrder != i + 1)
                {
                    rows[i].Act.SortOrder = i + 1;
                    rows[i].IsDirty = true;
                }
            }

            var current = rows.Select(r => r.ActId).ToHashSet();
            var problems = Editor.ValidateInputs().Concat(_data?.ValidateForSave() ?? [])
                .Concat(ValidateDraftCard?.Invoke() ?? []).Take(10).ToList();
            if (problems.Count > 0)
            {
                if (!suppressUserErrors)
                    RaiseUserError("Не сохранено — заполните:\n" + string.Join("\n", problems.Take(10).Select(p => "• " + p)));
                status = MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked;
                return "Не сохранено: " + problems[0];
            }

            _data?.PrepareSave();
            var upserts = rows.Where(r => r.IsDirty || _data?.ActLinksChanged(r.ActId) == true || !_savedIds.Contains(r.ActId)).Select(r => r.Act).ToList();
            var deletes = _savedIds.Where(id => !current.Contains(id)).ToList();
            var library = _data?.CollectLibraryChanges() ?? new LibraryChanges([], [], [], [], [], [], []);
            var materialVersions = _data?.ObjectMaterialVersionEdits;
            var draft = _session.WrittenDraft;
            bool hadChanges = HasUnsavedChanges || upserts.Count > 0 || deletes.Count > 0 ||
                !library.IsEmpty || (library.MaterialVersions?.Count ?? 0) > 0 || (materialVersions?.Count ?? 0) > 0;

            var result = _session.Commands.SaveWorkingSet(
                library,
                _session.Catalog,
                CurrentActs.ToArray(),
                upserts,
                deletes,
                problems,
                materialVersions,
                draft);

            if (!result.IsSuccess || result.Value is not { } outcome)
            {
                string message = result.Errors.Count > 0
                    ? string.Join("\n", result.Errors.Select(e => e.Message))
                    : "Не удалось сохранить рабочий набор.";
                if (!suppressUserErrors)
                    RaiseUserError(message);
                status = ClassifySaveFailure(result);
                return "Не сохранено: " + message.Split('\n')[0];
            }

            foreach (var row in rows)
            {
                row.IsDirty = false;
            }

            _savedIds = current;
            RefreshSuffixes();
            _data?.AcceptChanges();
            status = hadChanges ? MaterialWorkingSetSaveStatus.Saved : MaterialWorkingSetSaveStatus.NoChanges;
            FinishDraftSave(draft);
            UpdateGeneratedInfo();
            ActEditor?.RefreshIssues();
            string lib = outcome.LibraryRecordsSaved > 0 ? $"; общая библиотека: записей {outcome.LibraryRecordsSaved:N0}" : string.Empty;
            string folders = _session.MaterialFolderIssues.Count == 0 ? "" : " · Папки материалов требуют проверки";
            string warnings = result.Warnings.Count > 0 ? $" · предупреждений {result.Warnings.Count}" : string.Empty;
            if (result.Warnings.Count > 0)
                StatusDetails = string.Join("\n", result.Warnings.Select(w => w.Message));
            return $"Сохранено: изменено актов {outcome.ActsUpserted:N0}, удалено {outcome.ActsDeleted:N0}{lib}{folders}{warnings}";
        });
        return status;
    }

    private static MaterialWorkingSetSaveStatus ClassifySaveFailure(CommandResult<SaveWorkingSetOutcome> result)
    {
        if (result.Status == CommandStatus.Conflict)
        {
            return result.Errors.Any(e => e.Code is "save.revision_conflict" or "save.conflict")
                ? MaterialWorkingSetSaveStatus.RevisionConflict
                : MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked;
        }

        if (result.Status == CommandStatus.Blocked && result.Errors.Count > 0)
        {
            bool isStructuralOrStorageFailure = result.Errors.Any(e => e.Code is
                "save.failed" or "save.object_mismatch" or "save.catalog_object_mismatch" or
                "save.incomplete_working_set" or "save.unpersisted_working_mutation" or
                "save.unsaved_act_missing_from_upserts" or "save.unverified_upsert" or
                "save.working_upsert_mismatch" or "save.duplicate_catalog_id");
            return isStructuralOrStorageFailure
                ? MaterialWorkingSetSaveStatus.Failed
                : MaterialWorkingSetSaveStatus.UnrelatedValidationBlocked;
        }

        return MaterialWorkingSetSaveStatus.Failed;
    }

    /// <summary>
    /// Черновое формирование документа из текущего рабочего состояния (D.7, уровень 2).
    /// Не требует полноты реквизитов, не меняет официальный статус и не перезаписывает официальные комплекты.
    /// </summary>
    public void GenerateCurrentDraft()
    {
        var row = CurrentRow;
        if (_session is null || row is null)
            return;

        RunTimed("Черновое формирование", () =>
        {
            Surface?.CommitEdit();
            CommitInspectorInput?.Invoke();
            using var busy = BusyScope?.Invoke();
            var result = _session.Commands.GenerateDraft(row.ActId, row.Act, _session.Catalog);
            if (!result.IsSuccess || result.Value is not { } outcome)
            {
                string message = string.Join("\n", result.Errors.Select(e => "• " + e.Message));
                RaiseUserError("Черновик документа не сформирован:\n" + message);
                return "Черновик не сформирован: " + (result.Errors.FirstOrDefault()?.Message ?? "ошибка проверки");
            }

            LastGeneration = outcome;
            LastGeneratedPath = outcome.FullPath;
            LastKitFolder = outcome.KitFolder;
            StatusDetails = string.Join("\n", outcome.Preflight.Warnings.Select(w => "• " + w.Message));
            string warnings = outcome.Preflight.Warnings.Count > 0 ? $" · замечаний {outcome.Preflight.Warnings.Count}" : string.Empty;
            return $"Сформирован черновик «{Path.GetFileName(outcome.KitFolder)}» (не является официальным выпуском){warnings}";
        });
    }

    /// <summary>
    /// Официальный окончательный выпуск выбранного акта (D.7, уровень 3).
    /// Выполняет единую проверку готовности и уникальности номера в строительстве, закрепляет актуальную редакцию.
    /// </summary>
    public void GenerateCurrent()
    {
        var row = CurrentRow;
        if (_session is null || row is null)
        {
            return;
        }

        RunTimed("Окончательный выпуск", () =>
        {
            using var busy = BusyScope?.Invoke();
            if (HasUnsavedChanges && !Save())
            {
                return "Не удалось сохранить изменения — документ не сформирован";
            }

            var result = _session.Commands.ReleaseFinal(row.ActId);
            if (!result.IsSuccess || result.Value is not { } outcome)
            {
                string message = string.Join("\n", result.Errors.Select(e => "• " + e.Message));
                RaiseUserError("Окончательный выпуск остановлен — исправьте замечания:\n" + message);
                return "Документ не выпущен: " + (result.Errors.FirstOrDefault()?.Message ?? "ошибка проверки");
            }

            if (_session.Repository.LoadAct(row.ActId) is { } saved)
            {
                row.Act.Status = saved.Status;
                row.Act.Lifecycle = saved.Lifecycle;
                row.Refresh();
            }

            RefreshCounts();
            LastGeneration = outcome;
            LastGeneratedPath = outcome.FullPath;
            LastKitFolder = outcome.KitFolder;
            UpdateGeneratedInfo();
            ActEditor?.Rebuild();
            StatusDetails = string.Join("\n", outcome.Files.Select(f => $"{f.Kind}: {Path.GetFileName(f.FullPath)}"));
            int registries = outcome.Files.Count(f => f.Kind.StartsWith("Реестр", StringComparison.Ordinal));
            int attachments = outcome.Files.Count(f => f.Kind == "Приложение");
            string warnings = outcome.Preflight.Warnings.Count > 0 ? $" · предупреждений {outcome.Preflight.Warnings.Count}" : string.Empty;
            return $"Выпущен официальный комплект «{Path.GetFileName(outcome.KitFolder)}»: DOCX, реестров {registries}, файлов приложений {attachments} " +
                   $"(данные {outcome.LoadMs:0} мс, документы {outcome.RenderMs:0} мс){warnings}";
        });
    }

    /// <summary>Явное воспроизведение выбранной исторической редакции без перезаписи исходного комплекта (D.8).</summary>
    public void ReproduceSelectedHistorical()
    {
        var row = CurrentRow;
        var selected = ActEditor?.SelectedHistoricalRevision;
        if (_session is null || row is null || selected is null)
            return;

        RunTimed("Воспроизведение исторической редакции", () =>
        {
            using var busy = BusyScope?.Invoke();
            var result = _session.Commands.ReproduceHistoricalRevision(row.ActId, selected.InputVersionId);
            if (!result.IsSuccess || result.Value is not { } outcome)
            {
                string message = string.Join("\n", result.Errors.Select(e => "• " + e.Message));
                RaiseUserError("Историческая редакция не воспроизведена:\n" + message);
                return "Историческая редакция не воспроизведена: " + (result.Errors.FirstOrDefault()?.Message ?? "ошибка");
            }

            LastGeneration = outcome;
            LastGeneratedPath = outcome.FullPath;
            LastKitFolder = outcome.KitFolder;
            return $"Воспроизведена историческая редакция {selected.RevisionNumber} («{Path.GetFileName(outcome.KitFolder)}»); исходный комплект не изменён";
        });
    }

    private static Act NewAct(ObjectSession session) => session.Commands.CreateAct(session.Catalog).Value!;

    public void ApplyStatus(string status) => RunTimed($"Статус «{status}»", () =>
    {
        var s = Snapshot();
        if (s.SelectedRows.Count == 0)
        {
            return "Нет выделенных строк";
        }

        return ApplyStatusToRows(Rows(s.SelectedRows).ToArray(), status, $"выделено строк: {s.SelectedRows.Count:N0}");
    });

    public IReadOnlyList<ActRow> BatchSelectedActs() => Rows(Snapshot().SelectedRows).ToArray();

    internal void RefreshBatchResults()
    {
        if (_session is not null)
        {
            var savedById = _session.Repository.LoadActs().ToDictionary(a => a.Id);
            foreach (var row in Editor.Rows)
            {
                if (savedById.TryGetValue(row.ActId, out var saved))
                {
                    row.Act.Status = saved.Status;
                    row.Act.Lifecycle = saved.Lifecycle;
                    row.Refresh();
                }
            }
        }
        RefreshCounts();
        UpdateGeneratedInfo();
        ActEditor?.Rebuild();
    }

    public void ApplyParameters(IReadOnlyList<ActRow> rows, string? copies, string? suffix, string? nextWorks) =>
        RunTimed("Параметры актов", () =>
        {
            int count = Editor.ApplyParameters(rows, copies, suffix, nextWorks, RefreshSuffixes);
            return $"Изменено актов: {count}. Отмена доступна в таблице актов.";
        });

    public IReadOnlyList<ActRow> ActsForLinking => Editor.Rows.ToArray();

    public int LinkSupportingDocuments(IReadOnlyList<ActRow> acts, IReadOnlyList<Guid> documents)
    {
        if (_data is null) return 0;
        return Editor.AddSupportingDocuments(acts.Where(Editor.Rows.Contains), documents.Where(id => _data.Catalog.SupportingDocument(id) is not null).ToArray(), () =>
        {
            Library?.RefreshLinks();
            ActEditor?.RefreshLibrary();
            RefreshCounts();
        });
    }

    /// <summary>Массовая операция по флажкам: действует и на отмеченные строки вне текущего фильтра.</summary>
    public void ApplyMarkedStatus(string status) => RunTimed($"Статус «{status}»", () =>
    {
        Surface?.CommitEdit();
        var rows = Editor.Rows.Where(row => row.IsSelected).ToArray();
        if (rows.Length == 0) return "Нет отмеченных флажками актов";
        return ApplyStatusToRows(rows, status, $"отмечено: {rows.Length:N0}");
    });

    private string ApplyStatusToRows(ActRow[] rows, string status, string scopeText)
    {
        if (!ActStatuses.TryParse(status, out var target))
            return "Неизвестный статус: " + status;

        if (_session is null)
        {
            int n = Editor.SetStatus(rows, status);
            return $"Статус «{status}» установлен для {n:N0} строк ({scopeText})";
        }

        if (rows.Length == 1)
        {
            int changedSingle = 0;
            if (HandleStatusTransition(rows[0], target))
            {
                rows[0].MarkDirty();
                rows[0].Refresh();
                changedSingle = 1;
            }
            ActEditor?.Rebuild();
            RefreshCounts();
            return $"Статус «{status}» установлен для {changedSingle:N0} строк ({scopeText})";
        }

        if (target is not (ActStatus.Draft or ActStatus.Ready) ||
            rows.Any(r => r.Act.Status is ActStatus.Signed or ActStatus.Cancelled))
        {
            const string protectedMessage = "Массовая смена статуса доступна только для рабочих актов («Черновик» и «Готов»). Для подписанных и отменённых актов выполняйте переход индивидуально.";
            RaiseUserError(protectedMessage);
            return "Массовая смена статуса отклонена: выбраны защищённые редакции или переход требует индивидуального подтверждения";
        }

        // Для массового переключения рабочих статусов Draft ↔ Ready предварительно проверяем весь диапазон до мутации.
        var workingActs = CurrentActs.ToArray();
        var toChange = rows.Where(r => r.Act.Status != target).Distinct().ToArray();
        if (toChange.Length == 0)
            return $"Статус «{status}» установлен для 0 строк ({scopeText})";

        var previewMap = toChange.ToDictionary(r => r.ActId, r => r.Act.CloneSnapshot());
        var previewWorking = workingActs.Select(a => previewMap.GetValueOrDefault(a.Id, a)).ToArray();
        var errors = new List<string>();
        var readinessWarnings = new List<string>();
        foreach (var row in toChange)
        {
            var previewAct = previewMap[row.ActId];
            var check = _session.Commands.ChangeActStatus(previewAct, target, previewWorking, catalog: _session.Catalog);
            if (!check.IsSuccess)
            {
                errors.AddRange(check.Errors.Select(e => "• " + e.Message));
            }
            else
            {
                readinessWarnings.AddRange(check.Warnings.Select(w => "• " + w.Message));
            }
        }
        if (errors.Count > 0)
        {
            string message = string.Join("\n", errors.Distinct());
            RaiseUserError(message);
            return "Массовая смена статуса отклонена: " + errors[0].TrimStart('•', ' ');
        }

        var session = _session;
        var reversible = new List<(ActRow Row, ActStatus Before, ActStatus After, bool WasDirty)>(toChange.Length);
        foreach (var row in toChange)
        {
            var before = row.Act.Status;
            bool wasDirty = row.IsDirty;
            var res = session.Commands.ChangeActStatus(row.Act, target, workingActs, catalog: session.Catalog);
            if (!res.IsSuccess)
            {
                foreach (var (appliedRow, prevStatus, _, prevDirty) in reversible)
                {
                    appliedRow.Act.Status = prevStatus;
                    appliedRow.IsDirty = prevDirty;
                    appliedRow.Refresh();
                }
                string msg = string.Join("\n", res.Errors.Select(e => "• " + e.Message));
                RaiseUserError(msg);
                return "Массовая смена статуса отклонена";
            }
            row.MarkDirty();
            reversible.Add((row, before, target, wasDirty));
        }

        var action = new DocSet.Application.Grid.DelegateAction(
            $"Статус «{status}» для {reversible.Count} строк",
            () =>
            {
                if (reversible.Any(item => item.Row.Act.Status != item.After))
                    throw new InvalidOperationException("Рабочий статус одного из актов изменился.");
                var currentWorking = CurrentActs.ToArray();
                var undoPreviews = reversible.ToDictionary(item => item.Row.ActId, item => item.Row.Act.CloneSnapshot());
                var undoSet = currentWorking.Select(a => undoPreviews.GetValueOrDefault(a.Id, a)).ToArray();
                foreach (var item in reversible)
                {
                    var chk = session.Commands.ChangeActStatus(undoPreviews[item.Row.ActId], item.Before, undoSet, catalog: session.Catalog);
                    if (!chk.IsSuccess)
                        throw new InvalidOperationException(chk.Errors.FirstOrDefault()?.Message ?? "Отмена статуса отклонена.");
                }
                foreach (var (r, before, _, wasDirty) in reversible)
                {
                    session.Commands.ChangeActStatus(r.Act, before, currentWorking, catalog: session.Catalog);
                    r.IsDirty = wasDirty;
                    r.Refresh();
                }
                RefreshCounts();
                ActEditor?.Rebuild();
            },
            () =>
            {
                if (reversible.Any(item => item.Row.Act.Status != item.Before))
                    throw new InvalidOperationException("Рабочий статус одного из актов изменился.");
                var currentWorking = CurrentActs.ToArray();
                var redoPreviews = reversible.ToDictionary(item => item.Row.ActId, item => item.Row.Act.CloneSnapshot());
                var redoSet = currentWorking.Select(a => redoPreviews.GetValueOrDefault(a.Id, a)).ToArray();
                foreach (var item in reversible)
                {
                    var chk = session.Commands.ChangeActStatus(redoPreviews[item.Row.ActId], item.After, redoSet, catalog: session.Catalog);
                    if (!chk.IsSuccess)
                        throw new InvalidOperationException(chk.Errors.FirstOrDefault()?.Message ?? "Повтор статуса отклонён.");
                }
                foreach (var (r, _, after, _) in reversible)
                {
                    session.Commands.ChangeActStatus(r.Act, after, currentWorking, catalog: session.Catalog);
                    r.MarkDirty();
                }
                RefreshCounts();
                ActEditor?.Rebuild();
            });
        Editor.History.Push(action);
        ActEditor?.Rebuild();
        RefreshCounts();
        if (readinessWarnings.Count > 0)
            StatusDetails = string.Join("\n", readinessWarnings.Distinct());
        return $"Статус «{status}» установлен для {reversible.Count:N0} строк ({scopeText})";
    }

    private ActRow AttachRowGuards(ActRow row)
    {
        row.EditGuard = (r, _, _) => EnsureActEditable(r);
        row.StatusTransitionHandler = HandleStatusTransition;
        return row;
    }

    private bool EnsureActEditable(ActRow row)
    {
        if (row.Act.Status == ActStatus.Cancelled)
        {
            StatusMessage = "Отменённый акт нельзя редактировать. Сначала верните его в «Черновик»";
            return false;
        }

        if (_session is null || !ActLifecycleRules.RequiresSignedEditConfirmation(row.Act))
            return true;

        var initial = _session.Commands.BeginSignedCorrection(row.Act, catalog: _session.Catalog);
        if (initial.Status != CommandStatus.ConfirmationRequired || initial.Confirmation is not { } confirmation)
            return initial.IsSuccess;

        if (!AskUserConfirmation(confirmation))
        {
            _session.Commands.CancelCorrectionRequest(row.ActId);
            StatusMessage = "Редактирование подписанного акта отменено";
            return false;
        }

        var session = _session;
        bool wasDirtyBeforeCorrection = row.IsDirty;
        string signedState = ActLifecycleRules.StateFingerprint(row.Act);
        var confirmed = session.Commands.BeginSignedCorrection(row.Act, confirmation.Fingerprint, catalog: session.Catalog);
        if (!confirmed.IsSuccess)
        {
            RaiseUserError(string.Join("\n", confirmed.Errors.Select(e => e.Message)));
            return false;
        }

        var operationId = confirmed.Operation!.OperationId;
        var workingFingerprint = ActLifecycleRules.StateFingerprint(row.Act);
        if (session.Repository.LoadActs().Any(saved => saved.Id == row.ActId && saved.Status == ActStatus.Signed &&
            ActLifecycleRules.StateFingerprint(saved) == signedState))
        {
            Editor.History.Push(new DelegateAction("Начало корректировки подписанного акта",
                () =>
                {
                    if (!session.Commands.UndoSignedCorrection(row.Act, operationId, workingFingerprint))
                        throw new InvalidOperationException("Исходная подписанная редакция изменилась.");
                    row.IsDirty = wasDirtyBeforeCorrection;
                    row.Refresh();
                    RefreshCounts();
                    UpdateGeneratedInfo();
                    ActEditor?.Rebuild();
                },
                () =>
                {
                    var request = session.Commands.BeginSignedCorrection(row.Act, catalog: session.Catalog).Confirmation;
                    if (request is null || !AskUserConfirmation(request))
                    {
                        session.Commands.CancelCorrectionRequest(row.ActId);
                        throw new InvalidOperationException("Повтор корректировки требует нового подтверждения.");
                    }
                    var repeated = session.Commands.BeginSignedCorrection(row.Act, request.Fingerprint, catalog: session.Catalog);
                    if (!repeated.IsSuccess || repeated.Operation is null)
                        throw new InvalidOperationException(repeated.Errors.FirstOrDefault()?.Message ?? "Корректировка отклонена.");
                    operationId = repeated.Operation.OperationId;
                    workingFingerprint = ActLifecycleRules.StateFingerprint(row.Act);
                    RefreshLifecycleEdit();
                }));
        }
        else Editor.History.Clear();

        RefreshLifecycleEdit();
        StatusMessage = $"Подписанный акт переведён в корректировку (ред. {row.Act.Lifecycle.RevisionNumber}, Черновик)";
        return true;

        void RefreshLifecycleEdit()
        {
            row.MarkDirty();
            RefreshCounts();
            UpdateGeneratedInfo();
            ActEditor?.Rebuild();
        }
    }

    private bool HandleStatusTransition(ActRow row, ActStatus target)
    {
        if (_session is null)
        {
            row.Act.Status = target;
            return true;
        }

        var sourceStatus = row.Act.Status;
        if (sourceStatus == target) return true;
        var result = _session.Commands.ChangeActStatus(row.Act, target, CurrentActs.ToArray(), catalog: _session.Catalog);
        if (result.Status == CommandStatus.ConfirmationRequired && result.Confirmation is { } confirmation)
        {
            if (!AskUserConfirmation(confirmation))
            {
                StatusMessage = "Смена статуса отменена";
                return false;
            }

            result = _session.Commands.ChangeActStatus(row.Act, target, CurrentActs.ToArray(), confirmation.Fingerprint, catalog: _session.Catalog);
        }

        if (!result.IsSuccess)
        {
            string message = string.Join("\n", result.Errors.Select(e => "• " + e.Message));
            RaiseUserError(message);
            StatusMessage = result.Errors.FirstOrDefault()?.Message ?? "Переход статуса запрещён";
            return false;
        }

        if (sourceStatus is ActStatus.Draft or ActStatus.Ready && target is ActStatus.Draft or ActStatus.Ready)
        {
            var commands = _session.Commands;
            Editor.History.Push(new DelegateAction("Рабочий статус акта",
                () => ReplayStatus(target, sourceStatus), () => ReplayStatus(sourceStatus, target)));

            void ReplayStatus(ActStatus expected, ActStatus value)
            {
                if (row.Act.Status != expected)
                    throw new InvalidOperationException("Рабочий статус акта изменился.");
                var replay = commands.ChangeActStatus(row.Act, value, CurrentActs.ToArray());
                if (!replay.IsSuccess)
                    throw new InvalidOperationException(replay.Errors.FirstOrDefault()?.Message ?? "Рабочий статус акта не изменён.");
                row.MarkDirty();
                ActEditor?.Rebuild();
            }
        }
        else
            Editor.History.Clear();
        row.MarkDirty();
        RefreshCounts();
        UpdateGeneratedInfo();
        ActEditor?.Rebuild();
        return true;
    }

    private bool AskUserConfirmation(ConfirmationRequest request)
    {
        if (ConfirmOperation is { } confirm)
            return confirm(request);
        if (ConfirmWarnings is { } fallback && !SuppressDialogs)
            return fallback(request.Message);
        return false;
    }

    /// <summary>Изменения объекта: акты (изменённые, новые, удалённые) и библиотека схем — сохраняются вместе.</summary>
    protected override void UpdateUnsaved(int dirtyRows)
    {
        bool added = _session is not null && Editor.Rows.Any(r => !_savedIds.Contains(r.ActId));
        int libraryDirty = _data?.DirtyCount ?? 0;
        DirtyCount = dirtyRows + libraryDirty;
        HasUnsavedChanges = _session is not null
                            && (dirtyRows > 0 || added || Editor.Rows.Count != _savedIds.Count || libraryDirty > 0 || _data?.HasChanges == true);
    }

    private void UpdateGeneratedInfo()
    {
        if (_session is null || CurrentRow is null)
        {
            GeneratedInfo = string.Empty;
            ActEditor?.ShowHistoricalRevisions([]);
            ReproduceHistoricalCommand.RaiseCanExecuteChanged();
            return;
        }

        ActEditor?.ShowPinnedInput((_session.Repository as IActInputVersions)?.LoadActInput(CurrentRow.ActId));
        ActEditor?.ShowHistoricalRevisions(_session.Commands.ListHistoricalRevisions(CurrentRow.ActId));
        ReproduceHistoricalCommand.RaiseCanExecuteChanged();

        var last = _session.LastGeneration(CurrentRow.Act);
        if (last is not { } g)
        {
            GeneratedInfo = "Официальный комплект ещё не выпускался";
            IsGeneratedCurrent = false;
            LastGeneratedPath = null;
            return;
        }

        LastGeneratedPath = _session.Files.Resolve(_session.Location.Folder, g.Artifact.OutputPath);
        IsGeneratedCurrent = g.IsCurrent;
        GeneratedInfo = string.Create(Ru, $"Выпущен {g.Artifact.GeneratedAt.ToLocalTime():dd.MM.yyyy HH:mm} · ") +
                        g.Artifact.Status + " · " + (g.IsCurrent ? "данные не менялись" : "данные изменены после выпуска");
    }

    private void OpenGenerated()
    {
        if (_lastGeneratedPath is not null && !DocSet.Application.Objects.StoragePath.HasLink(_lastGeneratedPath) && File.Exists(_lastGeneratedPath))
        {
            Process.Start(new ProcessStartInfo(_lastGeneratedPath) { UseShellExecute = true });
        }
    }

    private void OpenGeneratedFolder()
    {
        if (_session is null)
        {
            return;
        }

        if (_lastGeneratedPath is not null && !DocSet.Application.Objects.StoragePath.HasLink(_lastGeneratedPath) && File.Exists(_lastGeneratedPath))
        {
            Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(_lastGeneratedPath)}\"");
            return;
        }

        Directory.CreateDirectory(_session.Location.GeneratedActsFolder);
        Process.Start("explorer.exe", $"\"{_session.Location.GeneratedActsFolder}\"");
    }
}
