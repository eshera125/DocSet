using System.Collections.Specialized;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Library;

/// <summary>
/// Библиотека исполнительных схем объекта (раздел «Схемы»), без WPF.
/// Строки таблицы и справочник объекта синхронны: новая или восстановленная отменой схема сразу доступна
/// редактору АОСР, удалённая — перестаёт предлагаться. Связи «схема ↔ акт» хранятся в актах
/// (<see cref="Act.SupportingDocumentIds"/>), библиотека их только показывает и при удалении схемы снимает.
/// </summary>
public sealed class SchemeLibrary
{
    private readonly ObjectCatalog _catalog;
    private readonly Func<IEnumerable<Act>> _acts;
    private Dictionary<Guid, List<string>> _links = [];
    private HashSet<Guid> _savedIds = [];

    private readonly Func<SupportingDocument, string>? _fileState;

    public SchemeLibrary(ObjectCatalog catalog, Func<IEnumerable<Act>> acts, Func<SupportingDocument, string>? fileState = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _acts = acts ?? throw new ArgumentNullException(nameof(acts));
        _fileState = fileState;
        Editor = new SchemeGridEditor(NewRow, () => _catalog.NextSupportingLegacyId(SupportingDocumentKind.ExecutiveScheme));
        Editor.Rows.CollectionChanged += OnRowsChanged;
        Load();
    }

    public SchemeGridEditor Editor { get; }

    public IReadOnlyList<SchemeRow> Rows => Editor.Rows;

    /// <summary>Есть несохранённые схемы, правки или удаления.</summary>
    public bool HasChanges => Rows.Any(r => r.IsDirty || !_savedIds.Contains(r.DocumentId)) || _savedIds.Count != Rows.Count;

    public int DirtyCount => Rows.Count(r => r.IsDirty || !_savedIds.Contains(r.DocumentId)) + _savedIds.Count(id => Rows.All(r => r.DocumentId != id));

    /// <summary>Показать схемы справочника объекта (по id legacy). История отмены очищается.</summary>
    public void Load()
    {
        RebuildLinks();
        var rows = _catalog.SupportingDocuments
            .OrderBy(d => d.Kind).ThenBy(d => d.LegacyId ?? int.MaxValue)
            .Select(d => new SchemeRow(d, LinkedActs, _fileState))
            .ToList();
        Editor.Load(rows);
        _savedIds = rows.Select(r => r.DocumentId).ToHashSet();
    }

    public SchemeRow AddDocument(SupportingDocumentKind kind)
    {
        var row = Editor.AddRow();
        row.Document.LegacyId = null;
        row.Document.Kind = kind;
        row.Document.LegacyId = _catalog.NextSupportingLegacyId(kind);
        row.Document.TypeText = kind switch
        {
            SupportingDocumentKind.TestReport => "Протокол испытаний",
            SupportingDocumentKind.Other => "Другое приложение",
            _ => SchemeColumns.DefaultType,
        };
        row.RefreshAll();
        return row;
    }

    /// <summary>Схема изменена вне таблицы (например, прикреплён файл).</summary>
    public void MarkEdited(SupportingDocument document)
    {
        if (Rows.FirstOrDefault(r => r.DocumentId == document.Id) is { } row)
        {
            row.IsDirty = true;
            row.RefreshAll();
        }
    }

    /// <summary>Номера актов, ссылающихся на схему, через «; ».</summary>
    public string LinkedActs(Guid documentId)
        => _links.TryGetValue(documentId, out var list) ? string.Join("; ", list) : string.Empty;

    public int LinkCount(Guid documentId) => _links.TryGetValue(documentId, out var list) ? list.Count : 0;

    /// <summary>Пересчитать «связанные акты» по текущим (в том числе несохранённым) актам.</summary>
    public void RefreshLinks()
    {
        RebuildLinks();
        foreach (var row in Rows)
        {
            row.RefreshLinks();
        }
    }

    /// <summary>
    /// Изменения для сохранения: новые и изменённые схемы, удалённые. Новым схемам без id legacy присваивается max + 1.
    /// </summary>
    public (IReadOnlyCollection<SupportingDocument> Upserts, IReadOnlyCollection<Guid> Deletes) CollectChanges()
    {
        foreach (var row in Rows.Where(r => r.LegacyId is null))
        {
            row.Document.LegacyId = _catalog.NextSupportingLegacyId(row.Document.Kind);
            row.IsDirty = true;
            row.RefreshAll();
        }

        var current = Rows.Select(r => r.DocumentId).ToHashSet();
        var upserts = Rows.Where(r => r.IsDirty || !_savedIds.Contains(r.DocumentId)).Select(r => r.Document).ToList();
        var deletes = _savedIds.Where(id => !current.Contains(id)).ToList();
        return (upserts, deletes);
    }

    /// <summary>
    /// После успешного сохранения: всё сохранено; ссылки актов на удалённые схемы сняты и в памяти
    /// (в БД они удалены той же транзакцией), поэтому акты не помечаются изменёнными.
    /// </summary>
    public void AcceptChanges(IReadOnlyCollection<Guid> deleted)
    {
        foreach (var row in Rows)
        {
            row.IsDirty = false;
        }

        _savedIds = Rows.Select(r => r.DocumentId).ToHashSet();

        // Удалённые схемы (сохранённые ранее или ещё не сохранявшиеся) больше не в справочнике:
        // в БД ссылок на них нет — убираем и из актов в памяти.
        var set = deleted.ToHashSet();
        foreach (var act in _acts())
        {
            act.SupportingDocumentIds.RemoveAll(id => set.Contains(id) || _catalog.SupportingDocument(id) is null);
        }

        RefreshLinks();
    }

    private SchemeRow NewRow() => new(
        new SupportingDocument
        {
            ObjectId = _catalog.Site.Id,
            Kind = SupportingDocumentKind.ExecutiveScheme,
            TypeText = SchemeColumns.DefaultType,
        },
        LinkedActs, _fileState)
    {
        IsDirty = true,
    };

    private void RebuildLinks()
    {
        var mask = _catalog.Site.Settings.NumberMask;
        var links = new Dictionary<Guid, List<string>>();
        foreach (var act in _acts())
        {
            foreach (var id in act.SupportingDocumentIds)
            {
                if (!links.TryGetValue(id, out var list))
                {
                    links[id] = list = [];
                }

                list.Add(ActNumbering.FinalNumber(act, mask));
            }
        }

        _links = links;
    }

    /// <summary>Справочник объекта следует за строками таблицы (добавление, удаление, отмена, вставка).</summary>
    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset || e.NewItems is null && e.OldItems is null)
        {
            var inRows = Rows.Select(r => r.DocumentId).ToHashSet();
            foreach (var d in _catalog.ExecutiveSchemes.Where(d => !inRows.Contains(d.Id)).ToList())
            {
                _catalog.RemoveSupportingDocument(d.Id);
            }

            foreach (var row in Rows)
            {
                _catalog.AddSupportingDocument(row.Document);
            }

            return;
        }

        foreach (SchemeRow row in e.OldItems ?? Array.Empty<SchemeRow>())
        {
            _catalog.RemoveSupportingDocument(row.DocumentId);
        }

        foreach (SchemeRow row in e.NewItems ?? Array.Empty<SchemeRow>())
        {
            _catalog.AddSupportingDocument(row.Document);
        }
    }
}
