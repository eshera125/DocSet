using System.Collections.ObjectModel;
using System.ComponentModel;
using DocSet.Application.Common;
using DocSet.Application.Generation;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Acts;

/// <summary>
/// Редактор одного АОСР (правая панель экрана «Акты»), без WPF. Основные поля привязываются к той же строке
/// таблицы (<see cref="ActRow"/>) — правки идут через историю отмены. Связи (подписанты, РД с назначением п. 2 / п. 6,
/// материалы и выбранные документы, НТД, схемы и протоколы) меняют доменный акт и помечают строку изменённой.
/// Справочники здесь только выбираются. Материалы — только материалы текущего объекта (уровень C «Global → Object → Act»):
/// общая библиотека в акте не видна, материал сначала добавляется на объект в разделе «Материалы»; документы материала —
/// только доступные на объекте.
/// </summary>
public sealed partial class ActEditorModel : ObservableBase
{
    private readonly ObjectCatalog _catalog;
    private ActRow? _row;
    private string _workTitle = string.Empty;
    private bool _onlyReadyMaterials;
    private string _materialWarning = string.Empty;
    private string _registryWarning = string.Empty;
    private bool _refreshing;
    private bool _normativeWithTitle = true;
    private AosrPreview _preview = AosrPreview.Empty;
    private string _checkSummary = string.Empty;
    private string _pinnedComposition = string.Empty;
    private string _lifecycleSummary = string.Empty;
    private HistoricalRevisionSummary? _selectedHistoricalRevision;

    public ActEditorModel(ObjectCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        // Заменённые редакции РД новым актам не предлагаются (в старых актах остаются как были).
        DesignPicker = new SearchList<Guid>(() => _catalog.DesignChoices
            .Where(d => !d.IsSuperseded && (_row is null || _row.Act.DesignRefs.All(r => r.DesignDocumentId != d.Id)))
            .Select(d => new PickItem<Guid>(d.Id, d.DisplayText, string.Join(" · ", new[] { d.Revision.Length > 0 ? "ред. " + d.Revision : string.Empty, d.IssueDate, d.OrganizationText }.Where(s => s.Length > 0)))));
        MaterialPicker = new SearchList<Guid>(MaterialCandidates);
        NormativePicker = new SearchList<Guid>(() => _catalog.NormativeDocuments
            .Where(n => _row is null || _row.Act.NormativeRefs.All(r => r.NormativeDocumentId != n.Id))
            .Select(n => new PickItem<Guid>(n.Id, n.Designation, n.Title)), limit: 120);
        SchemePicker = new SearchList<Guid>(() => SupportingCandidates(SupportingDocumentKind.ExecutiveScheme));
        TestReportPicker = new SearchList<Guid>(() => SupportingCandidates(SupportingDocumentKind.TestReport));

        AddDesignCommand = new DelegateCommand(() => AddDesign(DesignPicker.Selected?.Value));
        AddMaterialCommand = new DelegateCommand(() => AddMaterial(MaterialPicker.Selected?.Value));
        AddNormativeCommand = new DelegateCommand(() => AddNormative(NormativePicker.Selected?.Value));
        AddNormativeTextCommand = new DelegateCommand(() => AddNormativeText(NormativePicker.SearchText));
        AddSchemeCommand = new DelegateCommand(() => AddSupporting(SchemePicker.Selected?.Value));
        AddTestReportCommand = new DelegateCommand(() => AddSupporting(TestReportPicker.Selected?.Value));
        RemoveDesignCommand = new DelegateCommand(p => { if (p is DesignItem i) { RemoveDesign(i.Id); } });
        RemoveMaterialCommand = new DelegateCommand(p => { if (p is MaterialItem i) { RemoveMaterial(i.ObjectMaterialId); } });
        RemoveNormativeCommand = new DelegateCommand(p => { if (p is LinkItem i) { RemoveNormative(i.Index); } });
        RemoveSupportingCommand = new DelegateCommand(p => { if (p is LinkItem i) { RemoveSupporting(i.Id); } });
        MoveDesignUpCommand = new DelegateCommand(p => { if (p is DesignItem i) { MoveDesign(i.Id, -1); } });
        MoveDesignDownCommand = new DelegateCommand(p => { if (p is DesignItem i) { MoveDesign(i.Id, 1); } });
        MoveMaterialUpCommand = new DelegateCommand(p => { if (p is MaterialItem i) { MoveMaterial(i.ObjectMaterialId, -1); } });
        MoveMaterialDownCommand = new DelegateCommand(p => { if (p is MaterialItem i) { MoveMaterial(i.ObjectMaterialId, 1); } });
        MoveNormativeUpCommand = new DelegateCommand(p => { if (p is LinkItem i) { MoveNormative(i.Index, -1); } });
        MoveNormativeDownCommand = new DelegateCommand(p => { if (p is LinkItem i) { MoveNormative(i.Index, 1); } });
        MoveSupportingUpCommand = new DelegateCommand(p => { if (p is LinkItem i) { MoveSupporting(i.Id, -1); } });
        MoveSupportingDownCommand = new DelegateCommand(p => { if (p is LinkItem i) { MoveSupporting(i.Id, 1); } });
        SelectAllDocumentsCommand = new DelegateCommand(p => { if (p is MaterialItem i) { SetAllDocuments(i.ObjectMaterialId, true); } });
        ClearDocumentsCommand = new DelegateCommand(p => { if (p is MaterialItem i) { SetAllDocuments(i.ObjectMaterialId, false); } });
    }

    /// <summary>Акт изменён в редакторе (связи или поля вне таблицы).</summary>
    public event EventHandler? ActChanged;

    /// <summary>Полная проверка акта (данные + шаблоны + файлы); задаётся снаружи (сценарий генерации).</summary>
    public Func<Act, IReadOnlyList<AosrIssue>>? IssuesProvider { get; set; }

    /// <summary>Прикладной страж перед изменением полей или связей акта (защита подписанных актов).</summary>
    public Func<ActRow, bool>? BeforeMutateAct { get; set; }

    public UndoRedoStack? History { get; init; }

    public string PinnedComposition
    {
        get => _pinnedComposition;
        private set => SetField(ref _pinnedComposition, value);
    }

    public string LifecycleSummary
    {
        get => _lifecycleSummary;
        private set => SetField(ref _lifecycleSummary, value);
    }

    public ObservableCollection<HistoricalRevisionSummary> HistoricalRevisions { get; } = [];

    public HistoricalRevisionSummary? SelectedHistoricalRevision
    {
        get => _selectedHistoricalRevision;
        set => SetField(ref _selectedHistoricalRevision, value);
    }

    public void ShowHistoricalRevisions(IReadOnlyList<HistoricalRevisionSummary> revisions)
    {
        HistoricalRevisions.Clear();
        foreach (var item in revisions) HistoricalRevisions.Add(item);
        SelectedHistoricalRevision = HistoricalRevisions.LastOrDefault();
    }

    private Action? _recordEdit;

    private bool TrackList<T>(string description, Func<Act, T[]> get, Action<Act, T[]> set)
    {
        if (!AllowMutation()) return false;
        var row = _row!;
        if (History is not { } history) return true;
        var before = get(row.Act);
        _recordEdit = () =>
        {
            var after = get(row.Act);
            if (before.SequenceEqual(after)) return;
            history.Push(new DelegateAction(description,
                () => Replay(row, () => set(row.Act, before)),
                () => Replay(row, () => set(row.Act, after))));
        };
        return true;
    }

    private static void RestoreSignatories(Act act, KeyValuePair<SignatoryRole, Guid>[] values)
    {
        foreach (var role in act.Signatories.Keys.ToArray()) act.SetSignatory(role, null);
        foreach (var (role, id) in values) act.SetSignatory(role, id);
    }

    private static void Replace<T>(List<T> list, IEnumerable<T> values)
    {
        list.Clear();
        list.AddRange(values);
    }

    private void Replay(ActRow row, Action edit)
    {
        if (row.Act.Status is ActStatus.Signed or ActStatus.Cancelled)
            throw new InvalidOperationException("Редакция акта защищена от отмены и повтора.");
        edit();
        row.MarkDirty();
        if (ReferenceEquals(_row, row)) Rebuild();
        ActChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RecordEdit()
    {
        var record = _recordEdit;
        _recordEdit = null;
        record?.Invoke();
    }

    private bool AllowMutation()
    {
        _recordEdit = null;
        if (_row is null) return false;
        if (BeforeMutateAct is null) return true;
        if (BeforeMutateAct(_row)) return true;
        Rebuild();
        return false;
    }

    public void ShowPinnedInput(ActInputVersion? input)
    {
        if (input is null)
        {
            PinnedComposition = "Выпуск использует текущий состав акта.";
            return;
        }

        var catalog = input.Catalog.ToCatalog();
        var lines = new List<string>
        {
            $"Выпуск использует состав, закреплённый {input.CreatedAt.ToLocalTime():dd.MM.yyyy HH:mm}.",
            $"Материалов {input.Act.Materials.Count}, приложений {input.Act.SupportingDocumentIds.Count}, файлов {input.Files.Count(f => f.Role != "template")}.",
        };
        foreach (var reference in input.Act.DesignRefs)
        {
            if (catalog.DesignDocument(reference.DesignDocumentId) is { } document)
                lines.Add($"РД: {document.DisplayText} · {(document.Revision.Length == 0 ? "редакция не указана" : "ред. " + document.Revision)}");
        }
        PinnedComposition = string.Join(Environment.NewLine, lines);
    }

    public ActRow? Row
    {
        get => _row;
        private set
        {
            var old = _row;
            if (SetField(ref _row, value))
            {
                if (old is not null)
                {
                    old.PropertyChanged -= OnRowChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnRowChanged;
                }

                OnPropertyChanged(nameof(HasAct));
                OnPropertyChanged(nameof(Title));
            }
        }
    }

    public bool HasAct => _row is not null;

    public bool OnlyReadyMaterials
    {
        get => _onlyReadyMaterials;
        set { if (SetField(ref _onlyReadyMaterials, value)) MaterialPicker.Refresh(); }
    }

    public string MaterialWarning
    {
        get => _materialWarning;
        private set => SetField(ref _materialWarning, value);
    }

    public string Title => _row is null ? "Акт не выбран" : $"{_row.ActKind} № {_row.FinalNumber}";

    /// <summary>Полное наименование работ для п. 1 (вычисляется: наименование + уровни + отметки + оси + объём).</summary>
    public string WorkTitle
    {
        get => _workTitle;
        private set => SetField(ref _workTitle, value);
    }

    /// <summary>«Будет создан реестр …» — информация (реестры формируются).</summary>
    public string RegistryWarning
    {
        get => _registryWarning;
        private set => SetField(ref _registryWarning, value);
    }

    /// <summary>Структурный предпросмотр состава акта и тексты пунктов, как в документе.</summary>
    public AosrPreview Preview
    {
        get => _preview;
        private set => SetField(ref _preview, value);
    }

    /// <summary>«Ошибок 0 · предупреждений 2».</summary>
    public string CheckSummary
    {
        get => _checkSummary;
        private set => SetField(ref _checkSummary, value);
    }

    public ObservableCollection<AosrIssue> Issues { get; } = [];

    /// <summary>НТД добавляется «обозначение + наименование» (как флажок «добавлять название» в legacy fSP).</summary>
    public bool NormativeWithTitle
    {
        get => _normativeWithTitle;
        set => SetField(ref _normativeWithTitle, value);
    }

    public ObservableCollection<SignatorySlot> Signatories { get; } = [];

    public ObservableCollection<DesignItem> DesignDocuments { get; } = [];

    public ObservableCollection<MaterialItem> Materials { get; } = [];

    public ObservableCollection<LinkItem> NormativeRefs { get; } = [];

    /// <summary>Исполнительные схемы акта: связь с библиотекой объекта, сама схема в акте не хранится.</summary>
    public ObservableCollection<LinkItem> Schemes { get; } = [];

    /// <summary>Протоколы испытаний акта (п. 4).</summary>
    public ObservableCollection<LinkItem> TestReports { get; } = [];

    /// <summary>Итоговый список приложений — как будет в акте.</summary>
    public ObservableCollection<string> Attachments { get; } = [];

    public SearchList<Guid> DesignPicker { get; }

    public SearchList<Guid> MaterialPicker { get; }

    public SearchList<Guid> NormativePicker { get; }

    public SearchList<Guid> SchemePicker { get; }

    public SearchList<Guid> TestReportPicker { get; }

    public DelegateCommand AddDesignCommand { get; }

    public DelegateCommand AddMaterialCommand { get; }

    public DelegateCommand AddNormativeCommand { get; }

    public DelegateCommand AddNormativeTextCommand { get; }

    public DelegateCommand AddSchemeCommand { get; }

    public DelegateCommand AddTestReportCommand { get; }

    public DelegateCommand RemoveDesignCommand { get; }

    public DelegateCommand RemoveMaterialCommand { get; }

    public DelegateCommand RemoveNormativeCommand { get; }

    public DelegateCommand RemoveSupportingCommand { get; }

    public DelegateCommand MoveDesignUpCommand { get; }

    public DelegateCommand MoveDesignDownCommand { get; }

    public DelegateCommand MoveMaterialUpCommand { get; }

    public DelegateCommand MoveMaterialDownCommand { get; }

    public DelegateCommand MoveNormativeUpCommand { get; }

    public DelegateCommand MoveNormativeDownCommand { get; }

    public DelegateCommand MoveSupportingUpCommand { get; }

    public DelegateCommand MoveSupportingDownCommand { get; }

    public DelegateCommand SelectAllDocumentsCommand { get; }

    public DelegateCommand ClearDocumentsCommand { get; }

    // ===== Поля акта, которых нет в таблице =====

    public string NextWorks
    {
        get => _row?.Act.NextWorks ?? string.Empty;
        set => SetActText(a => a.NextWorks, (a, v) => a.NextWorks = v, value);
    }

    public string Copies
    {
        get => _row?.Act.Copies ?? string.Empty;
        set => SetActText(a => a.Copies, (a, v) => a.Copies = v, value);
    }

    public string AdditionalInfo
    {
        get => _row?.Act.AdditionalInfo ?? string.Empty;
        set => SetActText(a => a.AdditionalInfo, (a, v) => a.AdditionalInfo = v, value);
    }

    public string ManualAppendices
    {
        get => _row?.Act.ManualAppendices ?? string.Empty;
        set => SetActText(a => a.ManualAppendices, (a, v) => a.ManualAppendices = v, value);
    }

    public string Level2
    {
        get => _row?.Act.Level2 ?? string.Empty;
        set => SetActText(a => a.Level2, (a, v) => a.Level2 = v, value);
    }

    public string Level3
    {
        get => _row?.Act.Level3 ?? string.Empty;
        set => SetActText(a => a.Level3, (a, v) => a.Level3 = v, value);
    }

    /// <summary>Открыть акт в редакторе (null — закрыть).</summary>
    public void Load(ActRow? row)
    {
        MaterialWarning = string.Empty;
        Row = row;
        Rebuild();
    }

    /// <summary>Пересобрать все секции из акта (после отмены/повтора или внешних правок).</summary>
    public void Rebuild()
    {
        _refreshing = true;
        try
        {
            Signatories.Clear();
            DesignDocuments.Clear();
            Materials.Clear();
            NormativeRefs.Clear();
            Schemes.Clear();
            TestReports.Clear();
            if (_row is { } row)
            {
                var act = row.Act;
                foreach (var role in SignatoryRoles.All)
                {
                    Signatories.Add(new SignatorySlot(this, role, BuildOptions(role, act.ActDate), act.Signatories.GetValueOrDefault(role)));
                }

                foreach (var r in act.DesignRefs)
                {
                    var d = _catalog.DesignDocument(r.DesignDocumentId);
                    string hint = d is null ? string.Empty : string.Join(" · ", new[] { d.Revision.Length > 0 ? "ред. " + d.Revision : string.Empty, d.IsSuperseded ? "есть новая редакция" : string.Empty, d.OrganizationText }.Where(s => s.Length > 0));
                    DesignDocuments.Add(new DesignItem(this, r, d?.DisplayText ?? "(нет в РД объекта)", hint));
                }

                foreach (var m in act.Materials)
                {
                    if (_catalog.ObjectMaterial(m.ObjectMaterialId) is { } om)
                    {
                        Materials.Add(new MaterialItem(this, _catalog, om, m));
                    }
                }

                for (int i = 0; i < act.NormativeRefs.Count; i++)
                {
                    var r = act.NormativeRefs[i];
                    string hint = r.NormativeDocumentId is null ? "вручную" : _catalog.NormativeDocument(r.NormativeDocumentId.Value) is null ? "нет в справочнике" : "из справочника";
                    NormativeRefs.Add(new LinkItem(r.NormativeDocumentId ?? Guid.Empty, r.Text, hint, i));
                }

                foreach (var id in act.SupportingDocumentIds)
                {
                    var d = _catalog.SupportingDocument(id);
                    var item = new LinkItem(id, d is null ? "(нет в библиотеке объекта)" : AosrProjection.SupportingText(d, false), d is null ? string.Empty : SupportingHint(d));
                    (d?.Kind == SupportingDocumentKind.TestReport ? TestReports : Schemes).Add(item);
                }
            }

            DesignPicker.Refresh();
            MaterialPicker.Refresh();
            NormativePicker.Refresh();
            SchemePicker.Refresh();
            TestReportPicker.Refresh();
            OnPropertyChanged(nameof(NextWorks));
            OnPropertyChanged(nameof(Copies));
            OnPropertyChanged(nameof(AdditionalInfo));
            OnPropertyChanged(nameof(ManualAppendices));
            OnPropertyChanged(nameof(Level2));
            OnPropertyChanged(nameof(Level3));
        }
        finally
        {
            _refreshing = false;
        }

        RefreshPreview();
    }

    public void SetSignatory(SignatoryRole role, Guid? assignmentId)
    {
        if (_row is null || _refreshing || _row.Act.Signatories.GetValueOrDefault(role) == assignmentId.GetValueOrDefault())
        {
            return;
        }

        if (!TrackList("Подписант акта", a => a.Signatories.ToArray(), RestoreSignatories)) return;
        _row.Act.SetSignatory(role, assignmentId);
        Changed();
    }

    // ===== РД =====

    /// <summary>Добавить РД (по умолчанию в п. 2 и п. 6, как в legacy).</summary>
    public void AddDesign(Guid? id, bool inPoint2 = true, bool inPoint6 = true)
    {
        if (_row is null || id is not { } d || _row.Act.DesignRefs.Any(r => r.DesignDocumentId == d))
        {
            return;
        }

        if (!TrackList("Рабочая документация акта", a => a.DesignRefs.ToArray(), (a, values) => Replace(a.DesignRefs, values))) return;
        _row.Act.AddDesign(d, inPoint2, inPoint6);
        ChangedAndRebuild();
    }

    public void RemoveDesign(Guid id)
    {
        if (_row is null || _row.Act.DesignRefs.All(r => r.DesignDocumentId != id)) return;
        if (!TrackList("Рабочая документация акта", a => a.DesignRefs.ToArray(), (a, values) => Replace(a.DesignRefs, values))) return;
        if (_row.Act.DesignRefs.RemoveAll(r => r.DesignDocumentId == id) > 0)
        {
            ChangedAndRebuild();
        }
    }

    public void SetDesignPurpose(Guid id, bool? inPoint2, bool? inPoint6)
    {
        if (_row is null || _refreshing)
        {
            return;
        }
        if (_row.Act.DesignRefs.FirstOrDefault(r => r.DesignDocumentId == id) is not { } existing ||
            ((inPoint2 ?? existing.InPoint2) == existing.InPoint2 && (inPoint6 ?? existing.InPoint6) == existing.InPoint6))
        {
            return;
        }

        if (!TrackList("Рабочая документация акта", a => a.DesignRefs.ToArray(), (a, values) => Replace(a.DesignRefs, values))) return;
        _row.Act.SetDesignPurpose(id, inPoint2, inPoint6);
        Changed();
    }

    public void MoveDesign(Guid id, int delta)
    {
        if (_row is null) return;
        int idx = _row.Act.DesignRefs.FindIndex(r => r.DesignDocumentId == id);
        if (idx < 0 || idx + delta < 0 || idx + delta >= _row.Act.DesignRefs.Count) return;
        if (!TrackList("Рабочая документация акта", a => a.DesignRefs.ToArray(), (a, values) => Replace(a.DesignRefs, values))) return;
        if (Act.Move(_row.Act.DesignRefs, idx, delta))
        {
            ChangedAndRebuild();
        }
    }

    // ===== Материалы =====

    /// <summary>
    /// Добавить материал объекта (Id <see cref="ObjectMaterial"/>). Карточка общей библиотеки, не добавленная на объект,
    /// в акт не попадает. В акт выбираются все документы, доступные материалу на объекте; лишние снимаются флажками.
    /// </summary>
    public void AddMaterial(Guid? id)
    {
        if (id is { } value) AddMaterials([value]);
    }

    public int AddMaterials(IEnumerable<Guid> ids, bool includeDocuments = true)
    {
        if (_row is not { } row) return 0;
        var used = row.Act.Materials.Select(m => m.ObjectMaterialId).ToHashSet();
        var materials = ids.Where(used.Add).Select(_catalog.ObjectMaterial).OfType<ObjectMaterial>().ToArray();
        if (materials.Length == 0) return 0;
        if (!AllowMutation()) return 0;
        var added = materials.Select(material => new ActMaterial
        {
            ObjectMaterialId = material.Id,
            DocumentIds = includeDocuments ? _catalog.DocumentsOf(material).Select(document => document.Id).ToHashSet() : [],
        }).ToArray();
        int notReady = materials.Count(m => !m.IsReadyForAosr);
        MaterialWarning = notReady == 0 ? string.Empty : $"Не отмечены как готовые к АОСР: {notReady}.";
        MaterialPicker.SearchText = string.Empty;
        var addedIds = added.Select(material => material.ObjectMaterialId).ToHashSet();
        var action = new DelegateAction("Добавление материалов в АОСР",
            () => Replay(row, () => row.Act.Materials.RemoveAll(material => addedIds.Contains(material.ObjectMaterialId))),
            () => Replay(row, () => row.Act.Materials.AddRange(added.Select(material => material.Copy()))));
        action.Redo();
        History?.Push(action);
        return added.Length;
    }

    public void RemoveMaterial(Guid objectMaterialId)
    {
        if (_row is null || _row.Act.Materials.All(x => x.ObjectMaterialId != objectMaterialId)) return;
        if (!TrackList("Материалы и документы акта", a => a.Materials.Select(m => m.Copy()).ToArray(), (a, values) => Replace(a.Materials, values.Select(m => m.Copy())))) return;
        if (_row.Act.Materials.RemoveAll(x => x.ObjectMaterialId == objectMaterialId) > 0)
        {
            ChangedAndRebuild();
        }
    }

    public void MoveMaterial(Guid objectMaterialId, int delta)
    {
        if (_row is null) return;
        int idx = _row.Act.Materials.FindIndex(m => m.ObjectMaterialId == objectMaterialId);
        if (idx < 0 || idx + delta < 0 || idx + delta >= _row.Act.Materials.Count) return;
        if (!TrackList("Материалы и документы акта", a => a.Materials.Select(m => m.Copy()).ToArray(), (a, values) => Replace(a.Materials, values.Select(m => m.Copy())))) return;
        if (Act.Move(_row.Act.Materials, idx, delta))
        {
            ChangedAndRebuild();
        }
    }

    /// <summary>Включить/исключить документ материала в этом акте (библиотека, объект и другие акты не меняются).</summary>
    public void SetMaterialDocumentIncluded(Guid objectMaterialId, Guid documentId, bool included)
    {
        if (_row is null || _refreshing)
        {
            return;
        }
        if (_row.Act.Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId) is not { } current ||
            current.Includes(documentId) == included)
        {
            return;
        }

        if (!TrackList("Материалы и документы акта", a => a.Materials.Select(m => m.Copy()).ToArray(), (a, values) => Replace(a.Materials, values.Select(m => m.Copy())))) return;
        _row.Act.SetMaterialDocumentIncluded(objectMaterialId, documentId, included);
        Changed();
        Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId)?.RefreshSummary();
    }

    public void SetAllDocuments(Guid objectMaterialId, bool included)
    {
        if (_row?.Act.Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId) is not { } item || _catalog.ObjectMaterial(objectMaterialId) is not { } om)
        {
            return;
        }
        var targetIds = included ? _catalog.DocumentsOf(om).Select(d => d.Id).ToHashSet() : [];
        if (item.DocumentIds.SetEquals(targetIds))
        {
            return;
        }

        if (!TrackList("Материалы и документы акта", a => a.Materials.Select(m => m.Copy()).ToArray(), (a, values) => Replace(a.Materials, values.Select(m => m.Copy())))) return;
        item.DocumentIds.Clear();
        if (included)
        {
            item.DocumentIds.UnionWith(targetIds);
        }

        ChangedAndRebuild();
    }

    /// <summary>Название материала только для этого акта (пусто — название на объекте).</summary>
    public void SetMaterialNameOverride(Guid objectMaterialId, string name)
    {
        if (_row?.Act.Materials.FirstOrDefault(m => m.ObjectMaterialId == objectMaterialId) is not { } item || _refreshing
            || string.Equals(item.DisplayNameOverride, name.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        if (!TrackList("Материалы и документы акта", a => a.Materials.Select(m => m.Copy()).ToArray(), (a, values) => Replace(a.Materials, values.Select(m => m.Copy())))) return;
        item.DisplayNameOverride = name.Trim();
        Changed();
    }

    // ===== НТД =====

    public void AddNormative(Guid? id)
    {
        if (_row is null || id is not { } n || _catalog.NormativeDocument(n) is not { } doc || _row.Act.NormativeRefs.Any(r => r.NormativeDocumentId == n))
        {
            return;
        }

        if (!TrackList("Нормативная документация акта", a => a.NormativeRefs.ToArray(), (a, values) => Replace(a.NormativeRefs, values))) return;
        _row.Act.NormativeRefs.Add(new ActNormativeRef(n, NormativeWithTitle ? doc.DisplayText : doc.Designation));
        ChangedAndRebuild();
    }

    /// <summary>Добавить несколько НТД сразу (множественный выбор в списке).</summary>
    public void AddNormatives(IEnumerable<Guid> ids)
    {
        if (_row is null)
        {
            return;
        }

        var toAdd = ids
            .Where(n => _catalog.NormativeDocument(n) is not null && _row.Act.NormativeRefs.All(r => r.NormativeDocumentId != n))
            .Distinct()
            .ToArray();
        if (toAdd.Length == 0 || !TrackList("Нормативная документация акта", a => a.NormativeRefs.ToArray(), (a, values) => Replace(a.NormativeRefs, values))) return;

        foreach (var n in toAdd)
        {
            var doc = _catalog.NormativeDocument(n)!;
            _row.Act.NormativeRefs.Add(new ActNormativeRef(n, NormativeWithTitle ? doc.DisplayText : doc.Designation));
        }

        ChangedAndRebuild();
    }

    /// <summary>Свободный текст в п. 6 (технический регламент, проект производства работ…) — как ручной ввод в legacy.</summary>
    public void AddNormativeText(string? text)
    {
        string t = (text ?? string.Empty).Trim();
        if (_row is null || t.Length == 0)
        {
            return;
        }

        if (!TrackList("Нормативная документация акта", a => a.NormativeRefs.ToArray(), (a, values) => Replace(a.NormativeRefs, values))) return;
        _row.Act.NormativeRefs.Add(new ActNormativeRef(null, t));
        NormativePicker.SearchText = string.Empty;
        ChangedAndRebuild();
    }

    public void RemoveNormative(int index)
    {
        if (_row is null || index < 0 || index >= _row.Act.NormativeRefs.Count)
        {
            return;
        }

        if (!TrackList("Нормативная документация акта", a => a.NormativeRefs.ToArray(), (a, values) => Replace(a.NormativeRefs, values))) return;
        _row.Act.NormativeRefs.RemoveAt(index);
        ChangedAndRebuild();
    }

    public void MoveNormative(int index, int delta)
    {
        if (_row is null || index < 0 || index + delta < 0 || index + delta >= _row.Act.NormativeRefs.Count) return;
        if (!TrackList("Нормативная документация акта", a => a.NormativeRefs.ToArray(), (a, values) => Replace(a.NormativeRefs, values))) return;
        if (Act.Move(_row.Act.NormativeRefs, index, delta))
        {
            ChangedAndRebuild();
        }
    }

    // ===== Схемы и протоколы =====

    public void AddSupporting(Guid? id)
    {
        if (_row is null || id is not { } d || _row.Act.SupportingDocumentIds.Contains(d))
        {
            return;
        }

        if (!TrackList("Схемы и протоколы акта", a => a.SupportingDocumentIds.ToArray(), (a, values) => Replace(a.SupportingDocumentIds, values))) return;
        _row.Act.SupportingDocumentIds.Add(d);
        ChangedAndRebuild();
    }

    public void RemoveSupporting(Guid id)
    {
        if (_row is null || !_row.Act.SupportingDocumentIds.Contains(id)) return;
        if (!TrackList("Схемы и протоколы акта", a => a.SupportingDocumentIds.ToArray(), (a, values) => Replace(a.SupportingDocumentIds, values))) return;
        if (_row.Act.SupportingDocumentIds.Remove(id))
        {
            ChangedAndRebuild();
        }
    }

    public void MoveSupporting(Guid id, int delta)
    {
        if (_row is null)
        {
            return;
        }

        var list = _row.Act.SupportingDocumentIds;
        int i = list.IndexOf(id);
        var kind = _catalog.SupportingDocument(id)?.Kind;
        int j = i + delta;
        while (j >= 0 && j < list.Count && _catalog.SupportingDocument(list[j])?.Kind != kind)
        {
            j += delta;
        }

        if (i >= 0 && j >= 0 && j < list.Count)
        {
            if (!TrackList("Схемы и протоколы акта", a => a.SupportingDocumentIds.ToArray(), (a, values) => Replace(a.SupportingDocumentIds, values))) return;
            (list[i], list[j]) = (list[j], list[i]);
            ChangedAndRebuild();
        }
    }

    /// <summary>Пересобрать списки выбора (справочники изменились в других разделах).</summary>
    public void RefreshLibrary()
    {
        SchemePicker.Refresh();
        TestReportPicker.Refresh();
        Rebuild();
    }

    /// <summary>Пересчитать проверку (например, после правки шаблонов или файлов).</summary>
    public void RefreshIssues()
    {
        Issues.Clear();
        if (_row is null)
        {
            CheckSummary = string.Empty;
            RefreshSectionStates([]);
            return;
        }

        var issues = IssuesProvider?.Invoke(_row.Act) ?? AosrChecks.Check(_row.Act, _catalog);
        foreach (var i in issues.OrderBy(i => i.Severity))
        {
            Issues.Add(i);
        }

        int errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        CheckSummary = errors == 0 && issues.Count == 0
            ? "Проверка: замечаний нет"
            : $"Проверка: ошибок {errors}, предупреждений {issues.Count - errors}";
        RefreshSectionStates(issues);
    }

    internal string AssignmentWarning(SignatoryRole role, Guid? assignmentId)
    {
        if (assignmentId is not { } id || _catalog.Assignment(id) is not { } a)
        {
            return string.Empty;
        }

        if (!a.IsValidOn(_row?.Act.ActDate))
        {
            return "назначение не действует на дату акта";
        }

        return a.RoleHints.Count > 0 && !a.RoleHints.Contains(SignatoryRoles.HintFor(role)) ? "обычно в другой роли" : string.Empty;
    }

    private IEnumerable<PickItem<Guid>> MaterialCandidates()
    {
        var used = _row?.Act.Materials.Select(m => m.ObjectMaterialId).ToHashSet() ?? [];
        foreach (var om in _catalog.ObjectMaterials.Where(m => !used.Contains(m.Id) && (!OnlyReadyMaterials || (m.IsReadyForAosr && !m.NeedsAttention && !_catalog.DocumentsOf(m).Any(d => d.NeedsAttention)))))
        {
            var card = _catalog.ObjectCard(om);
            string hint = string.Join(" · ", new[] { card?.Name == _catalog.ObjectNameOf(om) ? string.Empty : card?.Name, card?.Brand, card?.Manufacturer, $"документов на объекте: {_catalog.DocumentsOf(om).Count}", om.IsReadyForAosr ? string.Empty : "ещё не отмечен как готовый" }
                .Where(s => !string.IsNullOrEmpty(s)));
            yield return new PickItem<Guid>(om.Id, _catalog.ObjectNameOf(om), hint);
        }
    }

    private IEnumerable<PickItem<Guid>> SupportingCandidates(SupportingDocumentKind kind)
        => _catalog.SupportingDocuments
            .Where(d => (d.Kind == kind || kind == SupportingDocumentKind.ExecutiveScheme && d.Kind == SupportingDocumentKind.Other) &&
                (_row is null || !_row.Act.SupportingDocumentIds.Contains(d.Id)))
            .OrderByDescending(d => d.Date)
            .Select(d => new PickItem<Guid>(d.Id, AosrProjection.SupportingText(d, false), SupportingHint(d)));

    private static string SupportingHint(SupportingDocument d)
        => string.Join(" · ", new[] { d.SheetCount is { } s ? $"{s} л." : string.Empty, d.Issuer, d.FilePath is null ? string.Empty : "файл" }.Where(x => x.Length > 0));

    private List<PickItem<Guid?>> BuildOptions(SignatoryRole role, DateOnly? date)
    {
        var options = new List<PickItem<Guid?>> { new(null, "— не выбран —") };
        foreach (var a in _catalog.SuggestSignatories(role, date))
        {
            options.Add(new PickItem<Guid?>(a.Id, _catalog.AssignmentTitle(a), a.Suits(role, date) ? "подходит по роли" : string.Empty));
        }

        return options;
    }

    private void SetActText(Func<Act, string> get, Action<Act, string> set, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (_row is null || string.Equals(get(_row.Act), value ?? string.Empty, StringComparison.Ordinal))
        {
            return;
        }

        if (!AllowMutation())
        {
            OnPropertyChanged(name);
            return;
        }

        var row = _row;
        string before = get(row.Act);
        string after = value ?? string.Empty;
        set(row.Act, after);
        History?.Push(new DelegateAction("Реквизиты акта",
            () => Replay(row, () => set(row.Act, before)),
            () => Replay(row, () => set(row.Act, after))));
        OnPropertyChanged(name);
        Changed();
    }

    private void Changed()
    {
        RecordEdit();
        _row?.MarkDirty();
        RefreshPreview();
        ActChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ChangedAndRebuild()
    {
        RecordEdit();
        _row?.MarkDirty();
        Rebuild();
        ActChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActRow.IsDirty) or nameof(ActRow.HasErrors))
        {
            return;
        }

        OnPropertyChanged(nameof(Title));
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            OnPropertyChanged(nameof(NextWorks));
            OnPropertyChanged(nameof(Copies));
        }
        RefreshPreview();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(ActRow.ActDate))
        {
            foreach (var slot in Signatories)
            {
                slot.RefreshWarning();
            }
        }
    }

    private void RefreshPreview()
    {
        if (_row is null)
        {
            WorkTitle = string.Empty;
            RegistryWarning = string.Empty;
            LifecycleSummary = string.Empty;
            Preview = AosrPreview.Empty;
            Attachments.Clear();
            RefreshIssues();
            return;
        }

        var lifecycle = _row.Act.Lifecycle;
        var parts = new List<string> { $"Редакция {lifecycle.RevisionNumber}", $"Статус: {ActStatuses.Title(_row.Act.Status)}" };
        if (lifecycle.CurrentRelease is { } rel)
            parts.Add($"Официальный выпуск: {rel.ReleasedAt.ToLocalTime():dd.MM.yyyy HH:mm}");
        if (lifecycle.CurrentSigning is { } sign)
            parts.Add(sign.SignedAt is { } signedAt && !sign.IsInherited
                ? $"Подписание: {signedAt.ToLocalTime():dd.MM.yyyy HH:mm}"
                : "Подписание: наследованное состояние");
        else if (lifecycle.IsInheritedSignedState)
            parts.Add("Подписание: наследованное состояние");
        else if (lifecycle.ActiveCorrection is { } corr)
            parts.Add($"Корректировка (ред. {corr.FromRevisionNumber} → {corr.ToRevisionNumber}, не подписана)");
        LifecycleSummary = string.Join(" · ", parts);

        var texts = AosrProjection.Build(_row.Act, _catalog);
        WorkTitle = texts.WorkTitle;
        Preview = AosrPreview.Build(_row.Act, _catalog, texts);
        RegistryWarning = texts.Registries.Count == 0
            ? string.Empty
            : "Будет создан " + string.Join(" и ", texts.Registries.Select(r => $"{r.Title.ToLowerInvariant()} (Приложение №{r.AppendixNumber}, строк {r.Rows.Count})"));
        Attachments.Clear();
        foreach (string a in texts.Attachments)
        {
            Attachments.Add(a);
        }

        foreach (var m in Materials)
        {
            m.RefreshSummary();
        }

        RefreshIssues();
    }
}

/// <summary>
/// Структурный предпросмотр: сколько чего попадёт в акт и тексты пунктов, как в документе (не Word/PDF-предпросмотр).
/// </summary>
public sealed record AosrPreview(
    int DesignCount,
    int MaterialCount,
    int MaterialDocumentCount,
    int SchemeCount,
    int TestReportCount,
    int NormativeCount,
    int AttachmentCount,
    IReadOnlyList<string> Registries,
    string Point2,
    string Point3,
    string Point4,
    string Point6,
    string Point6Normative,
    string Point6Design)
{
    public static AosrPreview Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, [], string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

    /// <summary>Строки состава: «РД: 3 позиции», «Материалы: 4», «Будет создан реестр…».</summary>
    public IReadOnlyList<string> Summary =>
    [
        $"РД: {DesignCount}",
        $"Материалы: {MaterialCount}",
        $"Документы качества: {MaterialDocumentCount}" + (Registries.Any(r => r.Contains("материал", StringComparison.Ordinal)) ? " → реестр" : " → в п. 3"),
        $"Схемы: {SchemeCount}, протоколы: {TestReportCount}" + (Registries.Any(r => r.Contains("соответствие", StringComparison.Ordinal)) ? " → реестр" : " → в п. 4"),
        $"НТД и прочее в п. 6: {NormativeCount}",
        $"Приложения: {AttachmentCount}",
        .. Registries.Select(r => "Будет создан: " + r),
    ];

    public static AosrPreview Build(Act act, ObjectCatalog catalog, AosrTexts texts)
    {
        int docs = act.Materials.Select(catalog.Resolve).Sum(r => r?.Documents.Count ?? 0);
        var supporting = act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>().ToList();
        return new AosrPreview(
            act.DesignRefs.Count(r => catalog.DesignDocument(r.DesignDocumentId) is not null),
            act.Materials.Count(m => catalog.ObjectMaterial(m.ObjectMaterialId) is not null),
            docs,
            supporting.Count(d => d.Kind == SupportingDocumentKind.ExecutiveScheme),
            supporting.Count(d => d.Kind == SupportingDocumentKind.TestReport),
            act.NormativeRefs.Count,
            texts.Attachments.Count,
            texts.Registries.Select(r => $"{r.Title} — Приложение №{r.AppendixNumber}, строк {r.Rows.Count}").ToList(),
            texts.DesignDocumentation,
            texts.Materials,
            texts.Point4,
            texts.Point6,
            texts.NormativeDocuments,
            texts.DesignReferences);
    }
}

/// <summary>Подписант одной роли: выбранное назначение и варианты (подходящие по роли и дате — первыми).</summary>
public sealed class SignatorySlot : ObservableBase
{
    private readonly ActEditorModel _owner;
    private PickItem<Guid?> _selected;
    private string _warning = string.Empty;

    internal SignatorySlot(ActEditorModel owner, SignatoryRole role, IReadOnlyList<PickItem<Guid?>> options, Guid current)
    {
        _owner = owner;
        Role = role;
        Options = options;
        _selected = options.FirstOrDefault(o => o.Value == current && current != Guid.Empty) ?? options[0];
        RefreshWarning();
    }

    public SignatoryRole Role { get; }

    public string Title => SignatoryRoles.Title(Role);

    public IReadOnlyList<PickItem<Guid?>> Options { get; }

    public PickItem<Guid?> Selected
    {
        get => _selected;
        set
        {
            if (value is not null && SetField(ref _selected, value))
            {
                _owner.SetSignatory(Role, value.Value);
                RefreshWarning();
            }
        }
    }

    public string Warning
    {
        get => _warning;
        private set => SetField(ref _warning, value);
    }

    internal void RefreshWarning() => Warning = _owner.AssignmentWarning(Role, _selected.Value);
}

/// <summary>Связанный документ в списке редактора (НТД, исполнительный документ).</summary>
public sealed record LinkItem(Guid Id, string Text, string Hint, int Index = 0);

/// <summary>Запись РД в акте с назначением: п. 2 и/или п. 6.</summary>
public sealed class DesignItem : ObservableBase
{
    private readonly ActEditorModel _owner;
    private bool _inPoint2;
    private bool _inPoint6;

    internal DesignItem(ActEditorModel owner, ActDesignRef r, string text, string hint)
    {
        _owner = owner;
        Id = r.DesignDocumentId;
        Text = text;
        Hint = hint;
        _inPoint2 = r.InPoint2;
        _inPoint6 = r.InPoint6;
    }

    public Guid Id { get; }

    public string Text { get; }

    public string Hint { get; }

    public bool InPoint2
    {
        get => _inPoint2;
        set
        {
            if (SetField(ref _inPoint2, value))
            {
                _owner.SetDesignPurpose(Id, value, null);
            }
        }
    }

    public bool InPoint6
    {
        get => _inPoint6;
        set
        {
            if (SetField(ref _inPoint6, value))
            {
                _owner.SetDesignPurpose(Id, null, value);
            }
        }
    }
}

/// <summary>Материал акта: названия (карточка, объект, акт) и документы с отметкой «в этом акте».</summary>
public sealed class MaterialItem : ObservableBase
{
    private readonly ActEditorModel _owner;
    private string _summary = string.Empty;
    private string _nameOverride;

    internal MaterialItem(ActEditorModel owner, ObjectCatalog catalog, ObjectMaterial om, ActMaterial inAct)
    {
        _owner = owner;
        ObjectMaterialId = om.Id;
        CanonicalName = catalog.ObjectCard(om)?.Name ?? "";
        ObjectName = catalog.ObjectNameOf(om);
        _nameOverride = inAct.DisplayNameOverride;
        var card = catalog.ObjectCard(om);
        Hint = string.Join(" · ", new[] { card?.Brand, card?.Manufacturer, card?.Category }.Where(s => !string.IsNullOrEmpty(s)));
        Documents = catalog.DocumentsOf(om)
            .Select(d => new MaterialDocumentItem(owner, om.Id, d, inAct.Includes(d.Id)))
            .ToList();
        RefreshSummary();
    }

    public Guid ObjectMaterialId { get; }

    /// <summary>Итоговое название в акте.</summary>
    public string Name => _nameOverride.Length > 0 ? _nameOverride : ObjectName;

    public string CanonicalName { get; }

    public string ObjectName { get; }

    public string Hint { get; }

    /// <summary>Название только для этого акта (пусто — название на объекте).</summary>
    public string NameOverride
    {
        get => _nameOverride;
        set
        {
            if (SetField(ref _nameOverride, (value ?? string.Empty).Trim()))
            {
                OnPropertyChanged(nameof(Name));
                _owner.SetMaterialNameOverride(ObjectMaterialId, _nameOverride);
            }
        }
    }

    public string NamesInfo => CanonicalName.Length == 0 ? "Материал объекта" : $"Снимок: {CanonicalName}";

    public IReadOnlyList<MaterialDocumentItem> Documents { get; }

    public string Summary
    {
        get => _summary;
        private set => SetField(ref _summary, value);
    }

    internal void RefreshSummary()
    {
        int included = Documents.Count(d => d.IsIncluded);
        int withoutFile = Documents.Count(d => d.IsIncluded && !d.HasFile);
        Summary = Documents.Count == 0 ? "Нет документов на объекте" :
            $"выбрано {included} из {Documents.Count}" + (withoutFile > 0 ? $" · без файла {withoutFile}" : "");
    }
}

public sealed class MaterialDocumentItem : ObservableBase
{
    private readonly ActEditorModel _owner;
    private readonly Guid _objectMaterialId;
    private bool _isIncluded;

    internal MaterialDocumentItem(ActEditorModel owner, Guid objectMaterialId, MaterialDocument document, bool included)
    {
        _owner = owner;
        _objectMaterialId = objectMaterialId;
        DocumentId = document.Id;
        Text = AosrProjection.MaterialDocumentText(document);
        Sheets = document.SheetCount is { } s ? $"{s} л." : string.Empty;
        Scope = (document.Scope == MaterialDocumentScope.Shared ? "снимок" : "объект") + (document.FilePath is null ? " · без файла" : "");
        HasFile = document.FilePath is not null;
        NeedsAttention = document.NeedsAttention;
        AttentionText = document.NeedsAttention
            ? "Требует внимания" + (document.AttentionReason.Length > 0 ? ": " + document.AttentionReason : string.Empty)
            : string.Empty;
        _isIncluded = included;
    }

    public Guid DocumentId { get; }

    public string Text { get; }

    public string Sheets { get; }

    /// <summary>«общий» (карточка библиотеки) или «объекта» (партия/поставка).</summary>
    public string Scope { get; }

    public bool HasFile { get; }

    /// <summary>Пользовательская отметка «Требует внимания» (значок «!» и подсказка с причиной).</summary>
    public bool NeedsAttention { get; }

    public string AttentionText { get; }

    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (SetField(ref _isIncluded, value))
            {
                _owner.SetMaterialDocumentIncluded(_objectMaterialId, DocumentId, value);
            }
        }
    }
}
