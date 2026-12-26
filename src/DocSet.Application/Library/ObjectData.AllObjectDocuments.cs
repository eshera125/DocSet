using System.Globalization;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

/// <summary>Устойчивый составной ключ документа материала объекта (<see cref="MaterialId"/> + <see cref="DocumentId"/>).</summary>
public readonly record struct ObjectDocumentKey(Guid MaterialId, Guid DocumentId);

/// <summary>
/// Строка сводного реестра «Все документы объекта»: тонкая привязка к живому <see cref="MaterialDocument"/>
/// и его однозначному родительскому <see cref="ObjectMaterial"/> (без отдельного хранилища и без копий).
/// </summary>
public sealed class ObjectDocumentEntry
{
    public ObjectDocumentEntry(ObjectMaterial material, MaterialDocument document)
    {
        Material = material ?? throw new ArgumentNullException(nameof(material));
        Document = document ?? throw new ArgumentNullException(nameof(document));
    }

    public ObjectMaterial Material { get; private set; }

    public MaterialDocument Document { get; private set; }

    public Guid MaterialId => Material.Id;

    public Guid DocumentId => Document.Id;

    public ObjectDocumentKey Key => new(MaterialId, DocumentId);

    internal void Rebind(ObjectMaterial material, MaterialDocument document)
    {
        if (material.Id != MaterialId || document.Id != DocumentId)
            throw new InvalidOperationException("Нельзя перепривязать строку реестра к другому материалу или документу.");
        Material = material;
        Document = document;
    }
}

/// <summary>Быстрые фильтры сводного реестра всех документов объекта (H.3.3 §4).</summary>
public enum AllObjectDocumentsQuickFilter
{
    All,
    MissingFiles,
    Expired,
    NeedsReview,
    FromSharedLibrary,
}

public sealed partial class ObjectData
{
    private const string StaleProjectionMessage = "Общий реестр документов устарел. Обновите представление перед выполнением операции.";

    private bool _allObjectDocumentsLoaded;
    private bool _allObjectDocumentsDirty = true;
    private bool _mirroringDocumentState;
    private readonly Dictionary<ObjectDocumentKey, RecordRow<ObjectDocumentEntry>> _allDocRowsByKey = [];
    private readonly Dictionary<MaterialDocument, RecordRow<ObjectDocumentEntry>> _allDocsByDocument =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Guid, List<RecordRow<ObjectDocumentEntry>>> _allDocsByMaterialId = [];

    /// <summary>
    /// Необязательный поставщик статуса распознавания документа для колонки «Состояние распознавания»
    /// (задаётся уровнем представления по локальному журналу распознавания; Domain/Application не зависят от хранилища).
    /// </summary>
    public Func<MaterialDocument, string>? RecognitionStatusProvider { get; set; }

    /// <summary>
    /// Вызывается перед обновлением строк документа после изменения файла, дат или применения результатов распознавания
    /// (позволяет представлению сбросить кэш статуса распознавания до пересчёта вычисляемых колонок).
    /// </summary>
    public event Action<MaterialDocument>? BeforeDocumentRefreshed;

    /// <summary>
    /// Сводный реестр документов всех материалов текущего объекта (H.3.3).
    /// Работает поверх живых <see cref="ObjectMaterial"/> и <see cref="MaterialDocument"/> из <see cref="Catalog"/>
    /// с общей историей Undo/Redo, устойчивыми экземплярами строк по (MaterialId, DocumentId) и защитой снимков общей библиотеки.
    /// Загружается лениво при обращении.
    /// </summary>
    public RecordTable<ObjectDocumentEntry> AllObjectDocuments { get; private set; } = null!;

    public bool IsAllObjectDocumentsLoaded => _allObjectDocumentsLoaded;

    /// <summary>Признак того, что загруженная проекция была явно помечена устаревшей и требует согласования перед операциями.</summary>
    public bool IsAllObjectDocumentsStale => _allObjectDocumentsLoaded && _allObjectDocumentsDirty;

    private void InitializeAllObjectDocuments(UndoRedoStack? history)
    {
        AllObjectDocuments = new RecordTable<ObjectDocumentEntry>(
            AllObjectDocumentsSchema(),
            () => throw new InvalidOperationException("Для добавления документа выберите материал и нажмите «Добавить документ…»."),
            _ => { });
        AllObjectDocuments.CustomDeleteRows = DeleteAllObjectDocumentsRows;
        AllObjectDocuments.CustomFlagPlanner = PlanAllObjectDocumentsUsedOnObjectFlags;
        AllObjectDocuments.StaleProjectionCheck = CheckAllObjectDocumentsNotStale;
        if (history is not null)
            AllObjectDocuments.UseSessionHistory(history);
    }

    private string? CheckAllObjectDocumentsNotStale() =>
        _allObjectDocumentsDirty ? StaleProjectionMessage : null;

    /// <summary>
    /// Гарантировать актуальность сводного реестра всех документов объекта (ленивая загрузка/обновление).
    /// Существующие экземпляры <see cref="RecordRow{ObjectDocumentEntry}"/> сохраняются по паре <c>MaterialId + DocumentId</c>,
    /// что сохраняет ссылки Undo/Redo, незавершённый ввод, ошибки валидации, <c>IsDirty</c> и пакетные отметки.
    /// </summary>
    public void EnsureAllObjectDocumentsLoaded(bool forceRebuild = false)
    {
        if (!forceRebuild && _allObjectDocumentsLoaded && !_allObjectDocumentsDirty)
            return;

        bool firstLoad = !_allObjectDocumentsLoaded;
        var nextRows = new List<RecordRow<ObjectDocumentEntry>>();
        _allDocsByDocument.Clear();
        _allDocsByMaterialId.Clear();

        foreach (var material in Catalog.ObjectMaterials)
        {
            var docs = Catalog.AllDocumentsOf(material);
            if (docs.Count == 0) continue;

            var matRows = new List<RecordRow<ObjectDocumentEntry>>(docs.Count);
            foreach (var doc in docs)
            {
                var key = new ObjectDocumentKey(material.Id, doc.Id);
                if (_allDocRowsByKey.TryGetValue(key, out var row))
                {
                    bool rebound = !ReferenceEquals(row.Item.Material, material) || !ReferenceEquals(row.Item.Document, doc);
                    if (rebound)
                        row.Item.Rebind(material, doc);
                    row.EditSink = AllObjectDocuments;
                    if (rebound || forceRebuild)
                        row.Refresh();
                }
                else
                {
                    row = new RecordRow<ObjectDocumentEntry>(new ObjectDocumentEntry(material, doc), AllObjectDocuments.Schema)
                    {
                        EditSink = AllObjectDocuments,
                    };
                    MirrorDocumentInputToAllRow(row);
                    _allDocRowsByKey[key] = row;
                }

                nextRows.Add(row);
                matRows.Add(row);
                _allDocsByDocument[doc] = row;
            }

            _allDocsByMaterialId[material.Id] = matRows;
        }

        AllObjectDocuments.ReconcileRows(nextRows, resetSaved: firstLoad);
        _allObjectDocumentsLoaded = true;
        _allObjectDocumentsDirty = false;
    }

    private void ClearAllObjectDocumentsState()
    {
        _allDocRowsByKey.Clear();
        _allDocsByDocument.Clear();
        _allDocsByMaterialId.Clear();
    }

    private void PruneDetachedAllObjectDocumentRows()
    {
        if (!_allObjectDocumentsLoaded) return;
        var liveKeys = new HashSet<ObjectDocumentKey>(AllObjectDocuments.Rows.Count);
        foreach (var row in AllObjectDocuments.Rows)
            liveKeys.Add(row.Item.Key);
        foreach (var key in _allDocRowsByKey.Keys.Where(k => !liveKeys.Contains(k)).ToArray())
            _allDocRowsByKey.Remove(key);
    }

    /// <summary>Пометить сводный реестр всех документов устаревшим (для внешнего изменения каталога; операции блокируются до согласования).</summary>
    public void InvalidateAllObjectDocuments()
    {
        _allObjectDocumentsDirty = true;
    }

    /// <summary>
    /// Синхронно поддерживать актуальность сводного реестра, если он уже загружен (H33-04),
    /// сохраняя ленивую загрузку до первого открытия и существующие экземпляры строк.
    /// </summary>
    private void SyncAllObjectDocumentsLive(ObjectMaterial? changedMaterial = null)
    {
        if (!_allObjectDocumentsLoaded)
        {
            _allObjectDocumentsDirty = true;
            return;
        }

        if (changedMaterial is not null && !_allObjectDocumentsDirty && Catalog.ObjectMaterial(changedMaterial.Id) is { } liveMat)
        {
            var docs = Catalog.AllDocumentsOf(liveMat);
            if (_allDocsByMaterialId.TryGetValue(liveMat.Id, out var existingRows) &&
                existingRows.Count == docs.Count)
            {
                bool sameOrder = true;
                for (int i = 0; i < docs.Count; i++)
                {
                    if (existingRows[i].Item.DocumentId != docs[i].Id)
                    {
                        sameOrder = false;
                        break;
                    }
                }

                if (sameOrder)
                {
                    for (int i = 0; i < docs.Count; i++)
                    {
                        var row = existingRows[i];
                        var oldDoc = row.Item.Document;
                        var newDoc = docs[i];
                        if (!ReferenceEquals(oldDoc, newDoc) || !ReferenceEquals(row.Item.Material, liveMat))
                        {
                            _allDocsByDocument.Remove(oldDoc);
                            row.Item.Rebind(liveMat, newDoc);
                            _allDocsByDocument[newDoc] = row;
                        }
                        row.Refresh();
                    }
                    return;
                }
            }
        }

        _allObjectDocumentsDirty = true;
        EnsureAllObjectDocumentsLoaded(forceRebuild: false);
    }

    /// <summary>Обновить строки конкретного документа в сводном реестре (если он уже загружен).</summary>
    private void RefreshAllObjectDocumentsFor(MaterialDocument document, ObjectMaterial? owner = null)
    {
        if (!_allObjectDocumentsLoaded)
        {
            _allObjectDocumentsDirty = true;
            return;
        }

        if (_allDocsByDocument.TryGetValue(document, out var row))
        {
            row.Refresh();
            return;
        }

        if (owner is not null && FindAllObjectDocumentRow(owner.Id, document.Id) is { } keyedRow)
        {
            if (!ReferenceEquals(keyedRow.Item.Document, document))
            {
                _allDocsByDocument.Remove(keyedRow.Item.Document);
                keyedRow.Item.Rebind(owner, document);
                _allDocsByDocument[document] = keyedRow;
            }
            keyedRow.Refresh();
        }
    }

    /// <summary>Обновить все строки документов указанного материала в сводном реестре (например, после смены названия материала).</summary>
    private void RefreshAllObjectDocumentsForMaterial(ObjectMaterial material)
    {
        if (!_allObjectDocumentsLoaded)
        {
            _allObjectDocumentsDirty = true;
            return;
        }

        if (_allDocsByMaterialId.TryGetValue(material.Id, out var rows))
        {
            foreach (var row in rows)
                row.Refresh();
        }
    }

    /// <summary>Быстрая проверка соответствия документа выбранному быстрому фильтру сводного реестра.</summary>
    public bool MatchesAllDocumentsQuickFilter(ObjectDocumentEntry entry, AllObjectDocumentsQuickFilter filter)
    {
        var doc = entry.Document;
        return filter switch
        {
            AllObjectDocumentsQuickFilter.All => true,
            AllObjectDocumentsQuickFilter.MissingFiles => string.IsNullOrWhiteSpace(doc.FilePath) || !Inspect(doc).Available,
            AllObjectDocumentsQuickFilter.Expired => IsDocumentExpired(doc),
            AllObjectDocumentsQuickFilter.NeedsReview => doc.NeedsAttention || doc.Dates.LegacyNeedsReview || !string.IsNullOrWhiteSpace(doc.CompletenessWarning),
            AllObjectDocumentsQuickFilter.FromSharedLibrary => doc.Scope == MaterialDocumentScope.Shared,
            _ => true,
        };
    }

    /// <summary>Проверить, истёк ли срок действия документа относительно сегодняшней даты.</summary>
    public static bool IsDocumentExpired(MaterialDocument document)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return document.Dates.ValidUntil is { State: DocumentDateState.Recorded, Value: { } until } &&
               new MaterialDateValue(today.Year, today.Month, today.Day).IsAfter(until);
    }

    /// <summary>Сводка ошибок и предупреждений по документу материала (для сводного реестра и инспектора).</summary>
    public string DocumentIssuesText(ObjectMaterial owner, MaterialDocument document)
    {
        var issues = CollectDocumentIssues(owner, document);
        return issues.Count == 0 ? string.Empty : string.Join("; ", issues.Select(i => i.Text));
    }

    internal IReadOnlyList<(MaterialInspectorSeverity Severity, string Text)> CollectDocumentIssues(ObjectMaterial owner, MaterialDocument document)
    {
        var list = new List<(MaterialInspectorSeverity, string)>();
        bool used = owner.Uses(document);
        if (!used)
            return list;

        if (string.IsNullOrWhiteSpace(document.FilePath))
        {
            list.Add((MaterialInspectorSeverity.Warning, "Нет файла"));
        }
        else
        {
            var status = Inspect(document);
            if (!status.Available)
                list.Add((MaterialInspectorSeverity.Error, status.Text));
        }

        if (IsDocumentExpired(document))
            list.Add((MaterialInspectorSeverity.Warning, "Срок действия истёк"));

        if (document.Dates.ValidFrom?.Value is { } from && document.Dates.ValidUntil?.Value is { } until && from.IsAfter(until))
            list.Add((MaterialInspectorSeverity.Error, "Начало действия позже окончания"));

        if (document.Dates.LegacyNeedsReview)
            list.Add((MaterialInspectorSeverity.Warning, "Сверьте даты документа"));

        if (!string.IsNullOrWhiteSpace(document.CompletenessWarning))
            list.Add((MaterialInspectorSeverity.Warning, document.CompletenessWarning));

        if (document.HasAttentionMark)
        {
            string note = string.IsNullOrWhiteSpace(document.AttentionNote) ? "Требует внимания" : $"Требует внимания: {document.AttentionNote}";
            list.Add((MaterialInspectorSeverity.Warning, note));
        }

        return list;
    }

    /// <summary>O(1) поиск живой строки документа в сводном реестре по паре <c>MaterialId + DocumentId</c>.</summary>
    public RecordRow<ObjectDocumentEntry>? FindAllObjectDocumentRow(Guid materialId, Guid documentId)
    {
        if (!_allObjectDocumentsLoaded) return null;
        return _allDocRowsByKey.TryGetValue(new ObjectDocumentKey(materialId, documentId), out var row) &&
               ReferenceEquals(AllObjectDocuments.RowOf(row.Item), row)
            ? row
            : null;
    }

    /// <summary>Количество всех документов на объекте (без обязательной материализации таблицы).</summary>
    public int CountAllObjectDocuments()
    {
        int total = 0;
        foreach (var material in Catalog.ObjectMaterials)
            total += Catalog.AllDocumentsOf(material).Count;
        return total;
    }

    // ===== H33-01: Точечное атомарное удаление документов из общего реестра без затрагивания чужих материалов =====

    private int DeleteAllObjectDocumentsRows(IReadOnlyCollection<RecordRow<ObjectDocumentEntry>> rows)
    {
        if (_allObjectDocumentsDirty)
            throw new InvalidOperationException(StaleProjectionMessage);

        var targets = new List<RecordRow<ObjectDocumentEntry>>();
        var seenKeys = new HashSet<ObjectDocumentKey>();
        foreach (var row in rows)
        {
            if (row is null || !ReferenceEquals(AllObjectDocuments.RowOf(row.Item), row)) continue;
            if (seenKeys.Add(row.Item.Key))
                targets.Add(row);
        }

        if (targets.Count == 0)
            return 0;

        if (targets.Any(r => r.Item.Document.Scope == MaterialDocumentScope.Shared))
            throw new InvalidOperationException("Снимок общего документа нельзя удалить из сводного реестра — снимите «На объекте» или отредактируйте общую библиотеку.");

        var deletionsByMaterial = new List<(Guid MaterialId, List<(MaterialDocument Document, int Index)> Docs)>();
        var relationActions = new List<IUndoableAction>();
        foreach (var group in targets.GroupBy(r => r.Item.MaterialId))
        {
            var material = Catalog.ObjectMaterial(group.Key)
                ?? throw new InvalidOperationException("Материал удаляемого документа больше не существует на объекте.");
            var docs = new List<(MaterialDocument Document, int Index)>();
            var docIds = new HashSet<Guid>();
            foreach (var row in group)
            {
                int index = material.Documents.FindIndex(d => ReferenceEquals(d, row.Item.Document) || d.Id == row.Item.DocumentId);
                if (index < 0)
                    throw new InvalidOperationException("Документ уже удалён или изменился. Обновите общий реестр.");
                docs.Add((material.Documents[index], index));
                docIds.Add(row.Item.DocumentId);
            }
            docs.Sort((a, b) => a.Index.CompareTo(b.Index));
            relationActions.Add(DocumentDeletion(material.Id, docIds));
            deletionsByMaterial.Add((material.Id, docs));
        }

        void ApplyDocumentRemoval(bool remove) => CellReplay.Run(() =>
        {
            // Предварительная проверка целостности всех затронутых материалов до мутаций
            var resolved = new List<(ObjectMaterial Material, List<(MaterialDocument Document, int Index)> Docs)>(deletionsByMaterial.Count);
            foreach (var (materialId, docs) in deletionsByMaterial)
            {
                var material = Catalog.ObjectMaterial(materialId)
                    ?? throw new InvalidOperationException("Материал затронутого документа удалён.");
                foreach (var (doc, _) in docs)
                {
                    bool exists = material.Documents.Any(d => ReferenceEquals(d, doc) || d.Id == doc.Id);
                    if (remove && !exists)
                        throw new InvalidOperationException("Состав документов материала изменился.");
                    if (!remove && exists)
                        throw new InvalidOperationException("Документ уже присутствует в материале.");
                }
                resolved.Add((material, docs));
            }

            // Точечная мутация ТОЛЬКО затронутых материалов с откатом CellReplay при сбое
            var touchedMaterials = new List<ObjectMaterial>(resolved.Count);
            foreach (var (material, docs) in resolved)
            {
                if (remove)
                {
                    for (int i = docs.Count - 1; i >= 0; i--)
                    {
                        var (doc, _) = docs[i];
                        int currentIdx = material.Documents.FindIndex(d => ReferenceEquals(d, doc) || d.Id == doc.Id);
                        if (currentIdx < 0)
                            throw new InvalidOperationException("Состав документов материала изменился.");
                        var removedDoc = material.Documents[currentIdx];
                        material.Documents.RemoveAt(currentIdx);
                        int restoreIdx = currentIdx;
                        CellReplay.OnRollback(() =>
                        {
                            if (!material.Documents.Any(d => d.Id == removedDoc.Id))
                                material.Documents.Insert(Math.Min(restoreIdx, material.Documents.Count), removedDoc);
                        });
                    }
                }
                else
                {
                    foreach (var (doc, originalIndex) in docs)
                    {
                        int insertAt = Math.Min(originalIndex, material.Documents.Count);
                        material.Documents.Insert(insertAt, doc);
                        CellReplay.OnRollback(() => material.Documents.Remove(doc));
                    }
                }
                touchedMaterials.Add(material);
            }

            CellReplay.OnRollback(() =>
            {
                foreach (var material in touchedMaterials)
                {
                    ObjectMaterials.RowOf(material)?.Refresh();
                    ObjectDocuments.RefreshContext(material.Id, Catalog.AllDocumentsOf(material));
                }
                SyncAllObjectDocumentsLive();
            });

            foreach (var material in touchedMaterials)
            {
                ObjectMaterials.RowOf(material)?.Refresh();
                ObjectDocuments.RefreshContext(material.Id, Catalog.AllDocumentsOf(material));
            }
            SyncAllObjectDocumentsLive();
            MarkObjectChanged();
            CellReplay.CoverPart();
        });

        var docAction = new DelegateAction(
            $"Удаление {targets.Count} документов",
            () => ApplyDocumentRemoval(remove: false),
            () => ApplyDocumentRemoval(remove: true));

        var parts = new List<IUndoableAction>(relationActions.Count + 1);
        parts.AddRange(relationActions);
        parts.Add(docAction);
        var composite = new CompositeAction($"Удаление {targets.Count} строк", parts);
        composite.Redo();
        AllObjectDocuments.History.Push(composite);
        return targets.Count;
    }

    // ===== H33-03: Единая атомарная реализация применимости общих документов на объекте (UsedOnObject) =====

    private GridEditor<RecordRow<ObjectDocumentEntry>>.BulkEditPlan? PlanAllObjectDocumentsUsedOnObjectFlags(
        IReadOnlyList<(RecordRow<ObjectDocumentEntry> Row, string Key, bool Value)> assignments,
        string description) =>
        PlanUsedOnObjectFlagsCore(
            AllObjectDocuments,
            assignments,
            description,
            row => (row.Item.Material, row.Item.Document),
            CheckAllObjectDocumentsNotStale);

    private GridEditor<RecordRow<TItem>>.BulkEditPlan? PlanUsedOnObjectFlagsCore<TItem>(
        RecordTable<TItem> table,
        IReadOnlyList<(RecordRow<TItem> Row, string Key, bool Value)> assignments,
        string description,
        Func<RecordRow<TItem>, (ObjectMaterial? Owner, MaterialDocument Document)> resolve,
        Func<string?>? staleProjectionCheck = null)
        where TItem : class
    {
        if (assignments.All(a => a.Key != "UsedOnObject")) return null;

        if (staleProjectionCheck?.Invoke() is { } staleReason)
        {
            var staleSummary = new GridBulkSummary(0, 0, 0, 0, 1, 0, 0, [staleReason]);
            return new(staleSummary, () => (false, staleSummary));
        }

        var messages = new List<string>();
        int protectedCount = 0;
        int validCount = 0;
        int conflictCount = 0;
        var seenTargets = new Dictionary<ObjectDocumentKey, bool>();
        var plannedTargets = new List<(RecordRow<TItem> Row, ObjectMaterial Owner, MaterialDocument Document, bool ExpectedBefore, bool TargetValue)>();
        var changes = new List<(RecordRow<TItem> Row, ObjectMaterial Owner, MaterialDocument Document, bool ExpectedBefore, bool TargetValue)>();

        foreach (var (row, key, value) in assignments)
        {
            if (key != "UsedOnObject")
            {
                protectedCount++;
                AddBulkMessage(messages, "Выберите однотипные флажки применимости документа.");
                continue;
            }
            if (row.ReadOnlyReason(key) is { } reason)
            {
                protectedCount++;
                AddBulkMessage(messages, $"«{table.Columns.Get(key).Header}»: {reason}");
                continue;
            }
            var (om, doc) = resolve(row);
            if (om is null || !Catalog.ObjectMaterials.Contains(om) ||
                !Catalog.AllDocumentsOf(om).Any(d => ReferenceEquals(d, doc) && d.Id == doc.Id))
            {
                protectedCount++;
                AddBulkMessage(messages, "Материал или документ не найден на объекте.");
                continue;
            }
            if (doc.Scope != MaterialDocumentScope.Shared)
            {
                protectedCount++;
                AddBulkMessage(messages, "Документ объекта / партии всегда используется на этом объекте.");
                continue;
            }

            var docKey = new ObjectDocumentKey(om.Id, doc.Id);
            if (seenTargets.TryGetValue(docKey, out bool existingTarget))
            {
                if (existingTarget != value)
                {
                    conflictCount++;
                    AddBulkMessage(messages, "Для одного документа заданы противоречивые значения применимости.");
                }
                continue;
            }

            seenTargets[docKey] = value;
            bool before = om.Uses(doc);
            if (!value && HasProtectedActUsing(om.Id, doc.Id))
            {
                protectedCount++;
                AddBulkMessage(messages, "Документ используется в защищённой редакции акта.");
                continue;
            }

            validCount++;
            var targetEntry = (row, om, doc, before, value);
            plannedTargets.Add(targetEntry);
            if (before != value)
                changes.Add(targetEntry);
        }

        int changedRows = changes.Select(c => new ObjectDocumentKey(c.Owner.Id, c.Document.Id)).Distinct().Count();
        var summary = new GridBulkSummary(validCount, 0, 0, protectedCount, conflictCount, changedRows, changes.Count, messages);
        return new(summary, () =>
        {
            // 1. Повторная проверка актуальности плана ДО подтверждения пользователя
            if (ValidateUsedOnObjectPlanFreshness(table, plannedTargets, staleProjectionCheck, summary) is { } staleOrProtected)
                return (false, staleOrProtected);

            if (changes.Count == 0)
                return (true, null);

            // 2. Сбор связанных актов и проверка защищённости
            var (unlinkedByChange, affectedActNumbers, protectedError) = CollectLinkedActsForUsedOnObject(changes, summary);
            if (protectedError is not null)
                return (false, protectedError);

            // 3. Подтверждение пользователем снятия документов из рабочих актов
            if (affectedActNumbers.Count > 0 && ConfirmExclude is { } confirm && !confirm(
                    $"Выбранные документы используются в актах: {string.Join("; ", affectedActNumbers)}." + Environment.NewLine + Environment.NewLine +
                    "Не использовать документы на этом объекте? Из этих актов они будут сняты. Общая карточка и другие объекты не меняются."))
            {
                return (false, null);
            }

            // 4. Повторная проверка ПОСЛЕ диалога подтверждения (защита от изменения состояния и состава связанных актов за время диалога)
            if (ValidateUsedOnObjectPlanFreshness(table, plannedTargets, staleProjectionCheck, summary) is { } staleAfterConfirm)
                return (false, staleAfterConfirm);

            var (unlinkedAfterConfirm, _, protectedAfterConfirm) = CollectLinkedActsForUsedOnObject(changes, summary);
            if (protectedAfterConfirm is not null)
                return (false, protectedAfterConfirm);

            if (!SameLinkedActSets(unlinkedByChange, unlinkedAfterConfirm))
            {
                var updated = new List<string>(summary.Messages);
                AddBulkMessage(updated, "Состав связанных актов изменился во время подтверждения. Повторите операцию для нового подтверждения.");
                return (false, summary with { Conflicts = summary.Conflicts + 1, Messages = updated });
            }

            // 5. Атомарное применение с компенсацией CellReplay при сбое в середине операции
            ApplyUsedOnObjectBatch(unlinkedAfterConfirm, forward: true);
            table.History.Push(new DelegateAction(
                $"{description}: {changes.Count} ячеек",
                () => ApplyUsedOnObjectBatch(unlinkedAfterConfirm, forward: false),
                () => ApplyUsedOnObjectBatch(unlinkedAfterConfirm, forward: true)));
            return (true, null);
        });
    }

    private static bool SameLinkedActSets(
        IReadOnlyList<(ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)> before,
        IReadOnlyList<(ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)> after)
    {
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            var a = before[i].LinkedActs;
            var b = after[i].LinkedActs;
            if (a.Length != b.Length) return false;
            if (a.Length == 0) continue;
            var beforeIds = a.Select(act => act.Id).ToHashSet();
            if (beforeIds.Count != a.Length || !b.All(act => beforeIds.Contains(act.Id)))
                return false;
        }
        return true;
    }

    private GridBulkSummary? ValidateUsedOnObjectPlanFreshness<TItem>(
        RecordTable<TItem> table,
        IReadOnlyList<(RecordRow<TItem> Row, ObjectMaterial Owner, MaterialDocument Document, bool ExpectedBefore, bool TargetValue)> targets,
        Func<string?>? staleProjectionCheck,
        GridBulkSummary baseSummary)
        where TItem : class
    {
        if (staleProjectionCheck?.Invoke() is { } staleReason)
        {
            var updated = new List<string>(baseSummary.Messages);
            AddBulkMessage(updated, staleReason);
            return baseSummary with { Conflicts = baseSummary.Conflicts + 1, Messages = updated };
        }

        foreach (var (row, om, doc, expectedBefore, target) in targets)
        {
            if (!table.IsLiveRow(row) ||
                !Catalog.ObjectMaterials.Contains(om) ||
                !Catalog.AllDocumentsOf(om).Any(d => ReferenceEquals(d, doc) && d.Id == doc.Id) ||
                doc.Scope != MaterialDocumentScope.Shared ||
                om.Uses(doc) != expectedBefore)
            {
                var updated = new List<string>(baseSummary.Messages);
                AddBulkMessage(updated, "План устарел: состав материалов, документов или применимость изменились.");
                return baseSummary with { Conflicts = baseSummary.Conflicts + 1, Messages = updated };
            }

            if (row.ReadOnlyReason("UsedOnObject") is { } readOnlyNow)
            {
                var updated = new List<string>(baseSummary.Messages);
                AddBulkMessage(updated, readOnlyNow);
                return baseSummary with { Protected = baseSummary.Protected + 1, Messages = updated };
            }

            if (!target && HasProtectedActUsing(om.Id, doc.Id))
            {
                var updated = new List<string>(baseSummary.Messages);
                AddBulkMessage(updated, "Документ используется в защищённой редакции акта.");
                return baseSummary with { Protected = baseSummary.Protected + 1, Messages = updated };
            }
        }

        return null;
    }

    private (List<(ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)> Batch,
             HashSet<string> AffectedActNumbers,
             GridBulkSummary? ProtectedError)
        CollectLinkedActsForUsedOnObject<TItem>(
            IReadOnlyList<(RecordRow<TItem> Row, ObjectMaterial Owner, MaterialDocument Document, bool ExpectedBefore, bool TargetValue)> changes,
            GridBulkSummary baseSummary)
        where TItem : class
    {
        var batch = new List<(ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)>(changes.Count);
        var affectedActNumbers = new HashSet<string>(StringComparer.Ordinal);
        int newlyProtected = 0;
        var messages = new List<string>(baseSummary.Messages);

        foreach (var (_, om, doc, _, target) in changes)
        {
            var linked = target ? [] : _acts()
                .Where(act => act.Materials.Any(item => item.ObjectMaterialId == om.Id && item.DocumentIds.Contains(doc.Id)))
                .ToArray();
            if (!target && linked.Any(a => a.Status is ActStatus.Signed or ActStatus.Cancelled))
            {
                newlyProtected++;
                AddBulkMessage(messages, "Документ используется в защищённой редакции акта.");
                continue;
            }

            foreach (var act in linked)
                affectedActNumbers.Add(ActNumbering.FinalNumber(act, Catalog.Site.Settings.NumberMask));
            batch.Add((om, doc, target, linked));
        }

        if (newlyProtected > 0)
            return (batch, affectedActNumbers, baseSummary with { Protected = baseSummary.Protected + newlyProtected, Messages = messages });

        return (batch, affectedActNumbers, null);
    }

    private bool HasProtectedActUsing(Guid materialId, Guid documentId) =>
        _acts().Any(a =>
            a.Status is ActStatus.Signed or ActStatus.Cancelled &&
            a.Materials.Any(m => m.ObjectMaterialId == materialId && m.DocumentIds.Contains(documentId)));

    private void ApplyUsedOnObjectBatch(
        IReadOnlyList<(ObjectMaterial Owner, MaterialDocument Document, bool Target, Act[] LinkedActs)> batch,
        bool forward) => CellReplay.Run(() =>
    {
        // 1. Полная предварительная проверка ВСЕХ записей и связей ДО первой мутации
        var liveActs = _acts().ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var (om, doc, target, linked) in batch)
        {
            bool include = forward ? target : !target;
            bool restoreLinks = !forward && !target;

            if (!Catalog.ObjectMaterials.Contains(om) ||
                !Catalog.AllDocumentsOf(om).Any(d => ReferenceEquals(d, doc) && d.Id == doc.Id))
                throw new InvalidOperationException("Материал или документ изменились и больше не соответствуют операции.");

            if (om.Uses(doc) == include)
                throw new InvalidOperationException("Применимость документа на объекте уже изменилась.");

            if (!include && HasProtectedActUsing(om.Id, doc.Id))
                throw new InvalidOperationException("Документ используется в защищённой редакции акта.");

            foreach (var act in linked)
            {
                if (!liveActs.Contains(act) ||
                    act.Status is ActStatus.Signed or ActStatus.Cancelled ||
                    (restoreLinks && act.Materials.All(m => m.ObjectMaterialId != om.Id)))
                    throw new InvalidOperationException("Связи затронутых актов защищены или изменились.");
            }
        }

        // 2. Атомарное применение с регистрацией точной компенсации в CellReplay
        foreach (var (om, doc, target, linked) in batch)
        {
            bool include = forward ? target : !target;
            bool restoreLinks = !forward && !target;

            bool wasExcluded = om.ExcludedDocumentIds.Contains(doc.Id);
            CellReplay.OnRollback(() =>
            {
                if (wasExcluded) om.ExcludedDocumentIds.Add(doc.Id);
                else om.ExcludedDocumentIds.Remove(doc.Id);
            });

            if (include) om.ExcludedDocumentIds.Remove(doc.Id);
            else om.ExcludedDocumentIds.Add(doc.Id);

            foreach (var act in linked)
            {
                var item = act.Materials.FirstOrDefault(material => material.ObjectMaterialId == om.Id);
                if (item is not null)
                {
                    bool hadDoc = item.DocumentIds.Contains(doc.Id);
                    CellReplay.OnRollback(() =>
                    {
                        if (hadDoc) item.DocumentIds.Add(doc.Id);
                        else item.DocumentIds.Remove(doc.Id);
                    });

                    if (restoreLinks) item.DocumentIds.Add(doc.Id);
                    else item.DocumentIds.Remove(doc.Id);

                    bool hadActLink = _changedActLinks.Contains(act.Id);
                    if (_changedActLinks.Add(act.Id))
                    {
                        CellReplay.OnRollback(() =>
                        {
                            if (!hadActLink) _changedActLinks.Remove(act.Id);
                        });
                    }
                }
            }

            var capturedOm = om;
            var capturedDoc = doc;
            CellReplay.OnRollback(() => RefreshUsedOnObjectRows(capturedOm, capturedDoc));
            RefreshUsedOnObjectRows(om, doc);
        }

        MarkObjectChanged();
        CellReplay.CoverPart();
    });

    private void RefreshUsedOnObjectRows(ObjectMaterial om, MaterialDocument doc)
    {
        ObjectMaterials.RowOf(om)?.Refresh();
        ObjectDocuments.FindRow(doc)?.Refresh();
        RefreshAllObjectDocumentsFor(doc, om);
    }

    private static void AddBulkMessage(List<string> messages, string message)
    {
        if (messages.Count < 50)
            messages.Add(message);
    }

    // ===== H33-02: Двусторонняя синхронизация незавершённого/ошибочного ввода между ObjectDocuments и AllObjectDocuments =====

    private static bool IsMirroredDocumentColumn(string key) =>
        key is "Kind" or "Number" or "ValidUntil" or "Sheets" or "Issuer" or "Note" or "Attention" or "AttentionNote" or "Date";

    private void OnAllObjectDocumentCellStateChanged(RecordRow<ObjectDocumentEntry> allRow, string columnKey)
    {
        if (_mirroringDocumentState) return;
        if (!IsMirroredDocumentColumn(columnKey) && columnKey != "ValidFrom") return;

        var objRow = ObjectDocuments.FindRow(allRow.Item.Document);
        if (objRow is null) return;

        _mirroringDocumentState = true;
        try
        {
            if (columnKey == "ValidFrom")
            {
                // Если в Режиме 3 исправили ValidFrom, а в ObjectDocuments.Date висела ошибка для PrimarySlot == From — очищаем её.
                if (!allRow.HasRawInput("ValidFrom") &&
                    allRow.Item.Document.Dates.PrimarySlot == MaterialDateSlot.From &&
                    objRow.HasRawInput("Date"))
                {
                    objRow.MirrorRawInput("Date", hasRaw: false, rawText: null, error: null, markDirty: true);
                }
                else
                {
                    objRow.Refresh();
                }
                return;
            }

            if (columnKey == "Date" && allRow.Item.Document.Dates.PrimarySlot != MaterialDateSlot.Document && allRow.HasRawInput("Date"))
            {
                objRow.Refresh();
                return;
            }

            bool hasRaw = allRow.HasRawInput(columnKey);
            objRow.MirrorRawInput(
                columnKey,
                hasRaw,
                hasRaw ? allRow.GetCellText(columnKey) : null,
                hasRaw ? allRow.GetInputError(columnKey) : null,
                markDirty: allRow.IsDirty);
        }
        finally
        {
            _mirroringDocumentState = false;
        }
    }

    private void OnObjectDocumentCellStateChanged(RecordRow<MaterialDocument> objRow, string columnKey)
    {
        if (_mirroringDocumentState || !_allObjectDocumentsLoaded) return;
        if (!IsMirroredDocumentColumn(columnKey)) return;

        var doc = objRow.Item;
        if (!_allDocsByDocument.TryGetValue(doc, out var allRow))
            return;

        _mirroringDocumentState = true;
        try
        {
            bool hasRaw = objRow.HasRawInput(columnKey);
            if (columnKey == "Date")
            {
                string? rawText = hasRaw ? objRow.GetCellText("Date") : null;
                bool isFromPrefix = hasRaw && rawText!.TrimStart().StartsWith("с ", StringComparison.OrdinalIgnoreCase);
                string targetCol = isFromPrefix || (!hasRaw && doc.Dates.PrimarySlot == MaterialDateSlot.From) ? "ValidFrom" : "Date";
                allRow.MirrorRawInput(
                    targetCol,
                    hasRaw,
                    hasRaw ? (isFromPrefix ? rawText!.TrimStart()[2..] : rawText) : null,
                    hasRaw ? objRow.GetInputError("Date") : null,
                    markDirty: objRow.IsDirty);
                return;
            }

            allRow.MirrorRawInput(
                columnKey,
                hasRaw,
                hasRaw ? objRow.GetCellText(columnKey) : null,
                hasRaw ? objRow.GetInputError(columnKey) : null,
                markDirty: objRow.IsDirty);
        }
        finally
        {
            _mirroringDocumentState = false;
        }
    }

    private void MirrorDocumentInputToObjectRow(Guid materialId, RecordRow<MaterialDocument> objRow)
    {
        if (_mirroringDocumentState || !_allObjectDocumentsLoaded) return;
        if (FindAllObjectDocumentRow(materialId, objRow.Item.Id) is not { } allRow) return;
        if (allRow.RawInputs.Count == 0 && !allRow.IsDirty) return;

        _mirroringDocumentState = true;
        try
        {
            if (allRow.IsDirty) objRow.IsDirty = true;
            foreach (var (key, text) in allRow.RawInputs)
            {
                if (!IsMirroredDocumentColumn(key)) continue;
                if (key == "Date" && allRow.Item.Document.Dates.PrimarySlot != MaterialDateSlot.Document) continue;
                objRow.MirrorRawInput(key, hasRaw: true, rawText: text, error: allRow.GetInputError(key), markDirty: true);
            }
        }
        finally
        {
            _mirroringDocumentState = false;
        }
    }

    private void MirrorDocumentInputToAllRow(RecordRow<ObjectDocumentEntry> allRow)
    {
        if (_mirroringDocumentState) return;
        if (ObjectDocuments.FindRow(allRow.Item.Document) is not { } objRow) return;
        if (objRow.RawInputs.Count == 0 && !objRow.IsDirty) return;

        _mirroringDocumentState = true;
        try
        {
            if (objRow.IsDirty) allRow.IsDirty = true;
            foreach (var (key, text) in objRow.RawInputs)
            {
                if (!IsMirroredDocumentColumn(key)) continue;
                if (key == "Date" && text.TrimStart().StartsWith("с ", StringComparison.OrdinalIgnoreCase))
                {
                    allRow.MirrorRawInput("ValidFrom", hasRaw: true, rawText: text.TrimStart()[2..], error: objRow.GetInputError("Date"), markDirty: true);
                    continue;
                }
                allRow.MirrorRawInput(key, hasRaw: true, rawText: text, error: objRow.GetInputError(key), markDirty: true);
            }
        }
        finally
        {
            _mirroringDocumentState = false;
        }
    }

    private RecordSchema<ObjectDocumentEntry> AllObjectDocumentsSchema()
    {
        var fields = new List<RecordField<ObjectDocumentEntry>>
        {
            RecordField<ObjectDocumentEntry>.ReadOnly("MaterialName", "Наименование материала",
                e => Catalog.ObjectNameOf(e.Material), 230),
            RecordField<ObjectDocumentEntry>.Text("Kind", "Вид документа",
                e => e.Document.Kind, (e, v) => e.Document.Kind = v, 170),
            RecordField<ObjectDocumentEntry>.Text("Number", "Номер документа",
                e => e.Document.Number, (e, v) => e.Document.Number = v, 160),
            AllDocDateField("Date", "Дата документа", MaterialDateSlot.Document, null),
            AllDocDateField("ValidFrom", "Начало срока действия", MaterialDateSlot.From, DocumentDateMeaning.ValidFrom),
            AllDocDateField("ValidUntil", "Окончание срока действия", MaterialDateSlot.Until, DocumentDateMeaning.Expiration),
            RecordField<ObjectDocumentEntry>.Int("Sheets", "Количество листов",
                e => e.Document.SheetCount, (e, v) => e.Document.SheetCount = v, 86),
            RecordField<ObjectDocumentEntry>.ReadOnly("FileState", "Наличие файла",
                e => FileState(e.Document), 115),
            RecordField<ObjectDocumentEntry>.ReadOnly("RecognitionState", "Состояние распознавания",
                e => RecognitionStatusProvider?.Invoke(e.Document) ?? "Не распознавался", 150),
            RecordField<ObjectDocumentEntry>.ReadOnly("Scope", "Источник документа",
                e => e.Document.Scope == MaterialDocumentScope.Shared ? "Снимок общей карточки" : "Объект / партия", 155),
            RecordField<ObjectDocumentEntry>.ReadOnly("Issues", "Ошибки и предупреждения",
                e => DocumentIssuesText(e.Material, e.Document), 220),
            RecordField<ObjectDocumentEntry>.Bool("UsedOnObject", "На объекте",
                e => e.Material.Uses(e.Document),
                (e, v) => SetUsedOnObject(e.Material, e.Document, v), 88, allowPaste: false) with { OwnHistory = true },
            new RecordField<ObjectDocumentEntry>(new GridColumn("Attention", "Отметка", CellKind.Choice, true, AttentionChoices),
                e => e.Document.HasAttentionMark ? AttentionMarked : AttentionNone,
                (e, v) =>
                {
                    string t = v.Trim();
                    e.Document.HasAttentionMark = t.Length > 0
                        && !string.Equals(t, AttentionNone, StringComparison.CurrentCultureIgnoreCase)
                        && !string.Equals(t, "нет", StringComparison.CurrentCultureIgnoreCase);
                    return null;
                }, Width: 145),
            RecordField<ObjectDocumentEntry>.Text("AttentionNote", "Причина отметки",
                e => e.Document.AttentionNote, (e, v) => e.Document.AttentionNote = v, 180),
            RecordField<ObjectDocumentEntry>.ReadOnly("File", "Имя файла",
                e => e.Document.FilePath is null ? "" : MaterialFileName(e.Document, Catalog.ObjectNameOf(e.Material)), 260),
            RecordField<ObjectDocumentEntry>.Text("Issuer", "Кем выдан / производитель",
                e => e.Document.Issuer, (e, v) => e.Document.Issuer = v, 155),
            RecordField<ObjectDocumentEntry>.Text("Note", "Примечание",
                e => e.Document.Note, (e, v) => e.Document.Note = v, 140),
        };

        var schema = new RecordSchema<ObjectDocumentEntry>(fields)
        {
            DeepCopyForStage = e => new ObjectDocumentEntry(e.Material, CatalogState.DeepCopy(e.Document)),
            ApplyStaged = (live, staged) => RecordRow<MaterialDocument>.ApplyItemFields(live.Document, staged.Document),
            OnCellStateChanged = OnAllObjectDocumentCellStateChanged,
            RowMark = e => e.Document.NeedsAttention
                ? "Требует внимания" + (e.Document.AttentionReason.Length > 0 ? ": " + e.Document.AttentionReason : string.Empty)
                : IsDocumentExpired(e.Document)
                    ? "Срок действия документа истёк"
                    : e.Document.Dates.LegacyNeedsReview
                        ? "Сверьте прежнюю запись дат."
                        : null,
            Validate = (e, key) => key is "Date" or "ValidFrom" or "ValidUntil" &&
                e.Document.Dates.ValidFrom?.Value is { } from &&
                e.Document.Dates.ValidUntil?.Value is { } until &&
                from.IsAfter(until)
                ? "Начало действия позже окончания."
                : null,
            ReadOnlyReasonOf = (e, key) => key switch
            {
                "UsedOnObject" when e.Document.Scope == MaterialDocumentScope.Object =>
                    "Документ объекта / партии всегда используется на этом объекте",
                "UsedOnObject" when HasProtectedActUsing(e.Material.Id, e.Document.Id) =>
                    "Документ используется в защищённой редакции акта",
                "UsedOnObject" => null,
                "Attention" or "AttentionNote" => null,
                _ => e.Document.Scope == MaterialDocumentScope.Shared
                    ? "Снимок документа объекта защищён от изменения реквизитов"
                    : null,
            },
        };

        schema.OnEdited = (entry, _) =>
        {
            OnDocumentEdited(entry.Document, entry.Material, skipAllDocsRefresh: true);
            ObjectDocuments.FindRow(entry.Document)?.Refresh();
        };

        return schema;
    }

    private static RecordField<ObjectDocumentEntry> AllDocDateField(
        string key,
        string header,
        MaterialDateSlot slot,
        DocumentDateMeaning? meaning) =>
        new(
            new GridColumn(key, header, CellKind.Text),
            entry => MaterialDocumentDates.EditText(entry.Document.Dates.Get(slot)),
            (entry, text) =>
            {
                var doc = entry.Document;
                var previous = doc.Dates.Get(slot);
                var inputMeaning = slot == MaterialDateSlot.From
                    ? DocumentDateMeaning.ValidFrom
                    : meaning ?? previous?.Meaning ?? MaterialDocumentCompleteness.DefaultDateMeaning(doc.Kind);
                var error = MaterialDocumentDates.ParseInput(text, inputMeaning, out var date);
                if (error is null && (date is null
                        ? previous is not null
                        : previous is null || previous.Value != date.Value || previous.State != date.State ||
                          previous.Meaning != date.Meaning || previous.NeedsReview))
                {
                    doc.Dates = doc.Dates.WithDate(slot, date);
                }
                return error;
            },
            Width: 112,
            Capture: entry => entry.Document.Dates,
            Restore: (entry, state) => entry.Document.Dates = (MaterialDocumentDates)state);
}
