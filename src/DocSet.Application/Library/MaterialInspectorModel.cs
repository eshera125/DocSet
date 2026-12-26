using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;

namespace DocSet.Application.Library;

/// <summary>Идентификаторы 6 сворачиваемых секций контекстного инспектора материала (H.3.3 §3).</summary>
public enum MaterialInspectorSectionId
{
    General,
    Documents,
    LinkedActs,
    Origin,
    Recognition,
    Issues,
}

/// <summary>Уровень важности индикатора секции или диагностического сообщения инспектора материала.</summary>
public enum MaterialInspectorSeverity
{
    Neutral,
    Success,
    Info,
    Warning,
    Error,
}

/// <summary>Сводка секции контекстного инспектора материала (заголовок, счётчик, компактная сводка и уровень).</summary>
public sealed record MaterialInspectorSectionSummary(
    MaterialInspectorSectionId SectionId,
    string Title,
    string ShortTitle,
    int Count,
    string BadgeText,
    string CompactSummary,
    MaterialInspectorSeverity Severity);

/// <summary>Компактный элемент документа о качестве в инспекторе материала.</summary>
public sealed record MaterialInspectorDocumentItem(
    MaterialDocument Document,
    string Title,
    string Kind,
    string Number,
    string DatesText,
    string ScopeText,
    string FileStateText,
    bool HasFile,
    bool FileAvailable,
    bool IsUsedOnObject,
    bool IsShared,
    bool IsExpired,
    bool NeedsAttention,
    string AttentionText,
    MaterialInspectorSeverity Severity);

/// <summary>Связанный акт объекта, в котором используется материал.</summary>
public sealed record MaterialInspectorLinkedActItem(
    Guid ActId,
    string ActNumber,
    string WorkName,
    string StatusText,
    int SelectedDocumentsCount,
    bool IsProtected);

/// <summary>Элемент истории распознавания по документу материала.</summary>
public sealed record MaterialInspectorRecognitionItem(
    Guid DocumentId,
    string DocumentTitle,
    string StatusText,
    string TimestampText,
    string DetailsText,
    MaterialInspectorSeverity Severity);

/// <summary>Строка ошибки или предупреждения в инспекторе материала.</summary>
public sealed record MaterialInspectorIssueItem(
    MaterialInspectorSeverity Severity,
    string Category,
    string Message,
    Guid? DocumentId = null);

/// <summary>Сведения о происхождении материала и состоянии снимка общей библиотеки.</summary>
public sealed record MaterialInspectorOriginInfo(
    bool IsObjectMode,
    bool HasLibraryCard,
    string OriginLabel,
    string CanonicalName,
    string SnapshotStatusText,
    int SnapshotDiffCount,
    IReadOnlyList<string> SnapshotDiffLines,
    bool CanPublishToLibrary,
    bool CanUpdateSnapshot,
    bool CanOpenLibraryCard,
    MaterialInspectorSeverity Severity);

/// <summary>Полный снимок состояния 6 секций контекстного инспектора выбранного материала.</summary>
public sealed record MaterialInspectorSnapshot(
    string HeaderTitle,
    string HeaderSubtitle,
    string StatusText,
    MaterialInspectorSeverity StatusSeverity,
    bool IsObjectMaterial,
    bool AreCatalogFieldsEditable,
    IReadOnlyList<MaterialInspectorDocumentItem> Documents,
    IReadOnlyList<MaterialInspectorLinkedActItem> LinkedActs,
    MaterialInspectorOriginInfo Origin,
    IReadOnlyList<MaterialInspectorRecognitionItem> RecognitionItems,
    IReadOnlyList<MaterialInspectorIssueItem> Issues,
    IReadOnlyDictionary<MaterialInspectorSectionId, MaterialInspectorSectionSummary> Sections)
{
    public static MaterialInspectorSnapshot Empty { get; } = new(
        "Материал не выбран",
        "Выберите строку в реестре материалов",
        string.Empty,
        MaterialInspectorSeverity.Neutral,
        false,
        false,
        [],
        [],
        new MaterialInspectorOriginInfo(true, false, "—", string.Empty, string.Empty, 0, [], false, false, false, MaterialInspectorSeverity.Neutral),
        [],
        [],
        new Dictionary<MaterialInspectorSectionId, MaterialInspectorSectionSummary>());
}

/// <summary>Чистый прикладной построитель сводок для 6 секций контекстного инспектора материала (без WPF и SQLite).</summary>
public static class MaterialInspectorBuilder
{
    public static MaterialInspectorSnapshot BuildForObjectMaterial(
        ObjectData data,
        ObjectMaterial material,
        IReadOnlyList<MaterialInspectorRecognitionItem>? recognitionItems = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(material);

        string name = data.Catalog.ObjectNameOf(material);
        var card = data.Catalog.ObjectCard(material);
        var liveCard = data.CardOf(material);
        bool isLocal = material.MaterialId == Guid.Empty;
        string brand = isLocal ? material.LocalBrand : card?.Brand ?? string.Empty;
        string manufacturer = isLocal ? material.LocalManufacturer : card?.Manufacturer ?? string.Empty;
        string category = isLocal ? material.LocalCategory : card?.Category ?? string.Empty;
        string unit = isLocal ? material.LocalUnit : card?.Unit ?? string.Empty;

        // 2. Документы о качестве
        var allDocs = data.Catalog.AllDocumentsOf(material);
        var docItems = new List<MaterialInspectorDocumentItem>(allDocs.Count);
        var issues = new List<MaterialInspectorIssueItem>();

        if (string.IsNullOrWhiteSpace(name))
            issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Error, "Материал", "Не указано наименование материала на объекте"));
        if (material.NeedsAttention)
            issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Warning, "Материал", "Материал отмечен флагом «Требует внимания»"));

        int usedCount = 0;
        int filesOkCount = 0;
        int docsWithIssues = 0;

        foreach (var doc in allDocs)
        {
            bool used = material.Uses(doc);
            if (used) usedCount++;
            var fileStatus = data.Inspect(doc);
            bool hasFile = !string.IsNullOrWhiteSpace(doc.FilePath);
            if (used && hasFile && fileStatus.Available) filesOkCount++;
            bool expired = ObjectData.IsDocumentExpired(doc);
            var docIssues = data.CollectDocumentIssues(material, doc);
            if (used && docIssues.Count > 0) docsWithIssues++;

            foreach (var (sev, msg) in docIssues)
            {
                string docTitle = FormatDocShort(doc);
                issues.Add(new MaterialInspectorIssueItem(sev, docTitle, msg, doc.Id));
            }

            var docSeverity = !used
                ? MaterialInspectorSeverity.Neutral
                : docIssues.Any(i => i.Severity == MaterialInspectorSeverity.Error)
                    ? MaterialInspectorSeverity.Error
                    : docIssues.Count > 0
                        ? MaterialInspectorSeverity.Warning
                        : hasFile && fileStatus.Available
                            ? MaterialInspectorSeverity.Success
                            : MaterialInspectorSeverity.Neutral;

            string datesText = FormatDocumentDates(doc);
            string attentionText = docIssues.Count > 0 ? string.Join("; ", docIssues.Select(i => i.Text)) : string.Empty;

            docItems.Add(new MaterialInspectorDocumentItem(
                doc,
                AosrProjection.MaterialDocumentText(doc),
                doc.Kind,
                doc.Number,
                datesText,
                doc.Scope == MaterialDocumentScope.Shared ? "Снимок общей карточки" : "Объект / партия",
                fileStatus.Text,
                hasFile,
                fileStatus.Available,
                used,
                doc.Scope == MaterialDocumentScope.Shared,
                expired,
                doc.NeedsAttention || docIssues.Count > 0,
                attentionText,
                docSeverity));
        }

        // 3. Связанные акты
        var mask = data.Catalog.Site.Settings.NumberMask;
        var linkedActs = new List<MaterialInspectorLinkedActItem>();
        foreach (var act in data.Acts)
        {
            var link = act.Materials.FirstOrDefault(m => m.ObjectMaterialId == material.Id);
            if (link is null) continue;
            linkedActs.Add(new MaterialInspectorLinkedActItem(
                act.Id,
                ActNumbering.FinalNumber(act, mask),
                act.WorkName,
                ActStatuses.Title(act.Status),
                link.DocumentIds.Count,
                act.Status is ActStatus.Signed or ActStatus.Cancelled));
        }

        // 4. Происхождение и состояние снимка общей библиотеки
        var diff = !isLocal && liveCard is not null && material.CardSnapshot is not null
            ? data.CompareMaterialSnapshot(material)
            : [];
        var diffLines = diff.Select(FormatSnapshotChange).ToArray();
        MaterialInspectorOriginInfo origin;
        if (isLocal)
        {
            origin = new MaterialInspectorOriginInfo(
                IsObjectMode: true,
                HasLibraryCard: false,
                OriginLabel: "Только этот объект",
                CanonicalName: string.Empty,
                SnapshotStatusText: "Локальный материал объекта (не связан с общей библиотекой)",
                SnapshotDiffCount: 0,
                SnapshotDiffLines: [],
                CanPublishToLibrary: true,
                CanUpdateSnapshot: false,
                CanOpenLibraryCard: false,
                Severity: MaterialInspectorSeverity.Neutral);
        }
        else if (liveCard is null)
        {
            origin = new MaterialInspectorOriginInfo(
                IsObjectMode: true,
                HasLibraryCard: false,
                OriginLabel: "Снимок общей библиотеки (карточка удалена)",
                CanonicalName: card?.Name ?? string.Empty,
                SnapshotStatusText: "Исходная карточка общей библиотеки отсутствует; объект работает со своим автономным снимком",
                SnapshotDiffCount: 0,
                SnapshotDiffLines: [],
                CanPublishToLibrary: false,
                CanUpdateSnapshot: false,
                CanOpenLibraryCard: false,
                Severity: MaterialInspectorSeverity.Warning);
            issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Warning, "Снимок", "Исходная карточка в общей библиотеке не найдена; используется автономный снимок объекта"));
        }
        else if (diff.Count > 0)
        {
            origin = new MaterialInspectorOriginInfo(
                IsObjectMode: true,
                HasLibraryCard: true,
                OriginLabel: "Снимок общей библиотеки",
                CanonicalName: liveCard.Name,
                SnapshotStatusText: $"В общей библиотеке есть изменения ({diff.Count}): снимок объекта можно обновить",
                SnapshotDiffCount: diff.Count,
                SnapshotDiffLines: diffLines,
                CanPublishToLibrary: false,
                CanUpdateSnapshot: true,
                CanOpenLibraryCard: true,
                Severity: MaterialInspectorSeverity.Info);
            issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Info, "Снимок", $"Доступно обновление снимка общей библиотеки (изменений: {diff.Count})"));
        }
        else
        {
            origin = new MaterialInspectorOriginInfo(
                IsObjectMode: true,
                HasLibraryCard: true,
                OriginLabel: "Снимок общей библиотеки",
                CanonicalName: liveCard.Name,
                SnapshotStatusText: "Снимок актуален (совпадает с карточкой общей библиотеки)",
                SnapshotDiffCount: 0,
                SnapshotDiffLines: [],
                CanPublishToLibrary: false,
                CanUpdateSnapshot: false,
                CanOpenLibraryCard: true,
                Severity: MaterialInspectorSeverity.Success);
        }

        // 5. История распознавания
        var recognition = recognitionItems ?? [];

        // 6. Сводки всех 6 секций
        string statusText = data.MaterialStatus(material);
        var statusSeverity = issues.Any(i => i.Severity == MaterialInspectorSeverity.Error)
            ? MaterialInspectorSeverity.Error
            : issues.Any(i => i.Severity == MaterialInspectorSeverity.Warning) || material.NeedsAttention
                ? MaterialInspectorSeverity.Warning
                : material.IsReadyForAosr
                    ? MaterialInspectorSeverity.Success
                    : MaterialInspectorSeverity.Neutral;

        var generalParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(brand)) generalParts.Add(brand);
        if (!string.IsNullOrWhiteSpace(manufacturer)) generalParts.Add(manufacturer);
        if (!string.IsNullOrWhiteSpace(category)) generalParts.Add(category);
        if (!string.IsNullOrWhiteSpace(unit)) generalParts.Add(unit);
        string generalSummary = generalParts.Count > 0 ? string.Join(" · ", generalParts) : "Характеристики не заполнены";

        var generalSeverity = string.IsNullOrWhiteSpace(name)
            ? MaterialInspectorSeverity.Error
            : material.NeedsAttention
                ? MaterialInspectorSeverity.Warning
                : material.IsReadyForAosr
                    ? MaterialInspectorSeverity.Success
                    : MaterialInspectorSeverity.Neutral;

        var docsSeverity = docsWithIssues > 0
            ? MaterialInspectorSeverity.Warning
            : allDocs.Count == 0
                ? MaterialInspectorSeverity.Warning
                : filesOkCount == usedCount && usedCount > 0
                    ? MaterialInspectorSeverity.Success
                    : MaterialInspectorSeverity.Neutral;

        string docsSummary = allDocs.Count == 0
            ? "Документы о качестве не добавлены"
            : $"На объекте: {usedCount} из {allDocs.Count} · Файлов проверено: {filesOkCount}/{usedCount}";

        string actsSummary = linkedActs.Count == 0
            ? "Материал ещё не привязан к актам АОСР"
            : string.Join(", ", linkedActs.Take(4).Select(a => "№ " + a.ActNumber)) + (linkedActs.Count > 4 ? $" и ещё {linkedActs.Count - 4}" : string.Empty);

        string recognitionSummary = recognition.Count == 0
            ? "Распознавание документов этого материала ещё не запускалось"
            : $"Записей истории: {recognition.Count} · Последняя: {recognition[0].StatusText}";
        var recognitionSeverity = recognition.Any(r => r.Severity == MaterialInspectorSeverity.Error)
            ? MaterialInspectorSeverity.Error
            : recognition.Any(r => r.Severity == MaterialInspectorSeverity.Warning)
                ? MaterialInspectorSeverity.Warning
                : recognition.Count > 0
                    ? MaterialInspectorSeverity.Success
                    : MaterialInspectorSeverity.Neutral;

        int criticalCount = issues.Count(i => i.Severity is MaterialInspectorSeverity.Error or MaterialInspectorSeverity.Warning);
        var issuesSeverity = issues.Any(i => i.Severity == MaterialInspectorSeverity.Error)
            ? MaterialInspectorSeverity.Error
            : issues.Any(i => i.Severity == MaterialInspectorSeverity.Warning)
                ? MaterialInspectorSeverity.Warning
                : issues.Count > 0
                    ? MaterialInspectorSeverity.Info
                    : MaterialInspectorSeverity.Success;
        string issuesSummary = issues.Count == 0
            ? "Ошибок и предупреждений нет"
            : $"Замечаний: {issues.Count} (важных: {criticalCount})";

        var sections = new Dictionary<MaterialInspectorSectionId, MaterialInspectorSectionSummary>
        {
            [MaterialInspectorSectionId.General] = new(
                MaterialInspectorSectionId.General,
                "Основные сведения и характеристики",
                "Сведения",
                generalParts.Count,
                statusText,
                generalSummary,
                generalSeverity),
            [MaterialInspectorSectionId.Documents] = new(
                MaterialInspectorSectionId.Documents,
                "Документы о качестве",
                "Документы",
                allDocs.Count,
                $"{allDocs.Count} док.",
                docsSummary,
                docsSeverity),
            [MaterialInspectorSectionId.LinkedActs] = new(
                MaterialInspectorSectionId.LinkedActs,
                "Связанные акты",
                "Акты",
                linkedActs.Count,
                $"{linkedActs.Count} акт.",
                actsSummary,
                linkedActs.Count > 0 ? MaterialInspectorSeverity.Info : MaterialInspectorSeverity.Neutral),
            [MaterialInspectorSectionId.Origin] = new(
                MaterialInspectorSectionId.Origin,
                "Происхождение и снимок общей библиотеки",
                "Снимок",
                origin.SnapshotDiffCount,
                origin.SnapshotDiffCount > 0 ? $"Обновить ({origin.SnapshotDiffCount})" : origin.HasLibraryCard ? "Актуален" : "Локальный",
                origin.SnapshotStatusText,
                origin.Severity),
            [MaterialInspectorSectionId.Recognition] = new(
                MaterialInspectorSectionId.Recognition,
                "История распознавания",
                "Распознавание",
                recognition.Count,
                recognition.Count > 0 ? $"{recognition.Count} зап." : "Нет",
                recognitionSummary,
                recognitionSeverity),
            [MaterialInspectorSectionId.Issues] = new(
                MaterialInspectorSectionId.Issues,
                "Ошибки и предупреждения",
                "Замечания",
                issues.Count,
                issues.Count > 0 ? $"{issues.Count}" : "Ок",
                issuesSummary,
                issuesSeverity),
        };

        string subtitle = string.Join(" · ", new[] { manufacturer, origin.OriginLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new MaterialInspectorSnapshot(
            HeaderTitle: string.IsNullOrWhiteSpace(name) ? "(без наименования)" : name,
            HeaderSubtitle: subtitle,
            StatusText: statusText,
            StatusSeverity: statusSeverity,
            IsObjectMaterial: true,
            AreCatalogFieldsEditable: isLocal,
            Documents: docItems,
            LinkedActs: linkedActs,
            Origin: origin,
            RecognitionItems: recognition,
            Issues: issues,
            Sections: sections);
    }

    public static MaterialInspectorSnapshot BuildForLibraryCard(
        ObjectData data,
        Material card,
        IReadOnlyList<MaterialInspectorRecognitionItem>? recognitionItems = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(card);

        var onObject = data.Catalog.ObjectMaterialFor(card.Id);
        var issues = new List<MaterialInspectorIssueItem>();
        if (string.IsNullOrWhiteSpace(card.Name))
            issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Error, "Карточка", "Не указано каноническое наименование карточки"));

        var docItems = new List<MaterialInspectorDocumentItem>(card.Documents.Count);
        int filesOk = 0;
        foreach (var doc in card.Documents)
        {
            var fileStatus = data.Inspect(doc);
            bool hasFile = !string.IsNullOrWhiteSpace(doc.FilePath);
            if (hasFile && fileStatus.Available) filesOk++;
            bool expired = ObjectData.IsDocumentExpired(doc);
            if (expired)
                issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Warning, FormatDocShort(doc), "Срок действия истёк", doc.Id));
            if (hasFile && !fileStatus.Available)
                issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Error, FormatDocShort(doc), fileStatus.Text, doc.Id));
            if (doc.HasAttentionMark)
                issues.Add(new MaterialInspectorIssueItem(MaterialInspectorSeverity.Warning, FormatDocShort(doc), string.IsNullOrWhiteSpace(doc.AttentionNote) ? "Требует внимания" : doc.AttentionNote, doc.Id));

            var docSev = (hasFile && !fileStatus.Available)
                ? MaterialInspectorSeverity.Error
                : expired || doc.NeedsAttention
                    ? MaterialInspectorSeverity.Warning
                    : hasFile
                        ? MaterialInspectorSeverity.Success
                        : MaterialInspectorSeverity.Neutral;

            docItems.Add(new MaterialInspectorDocumentItem(
                doc,
                AosrProjection.MaterialDocumentText(doc),
                doc.Kind,
                doc.Number,
                FormatDocumentDates(doc),
                "Общая библиотека",
                fileStatus.Text,
                hasFile,
                fileStatus.Available,
                IsUsedOnObject: true,
                IsShared: true,
                IsExpired: expired,
                NeedsAttention: doc.NeedsAttention || expired,
                AttentionText: doc.AttentionNote,
                Severity: docSev));
        }

        var linkedActs = new List<MaterialInspectorLinkedActItem>();
        if (onObject is not null)
        {
            var mask = data.Catalog.Site.Settings.NumberMask;
            foreach (var act in data.Acts)
            {
                var link = act.Materials.FirstOrDefault(m => m.ObjectMaterialId == onObject.Id);
                if (link is null) continue;
                linkedActs.Add(new MaterialInspectorLinkedActItem(
                    act.Id,
                    ActNumbering.FinalNumber(act, mask),
                    act.WorkName,
                    ActStatuses.Title(act.Status),
                    link.DocumentIds.Count,
                    act.Status is ActStatus.Signed or ActStatus.Cancelled));
            }
        }

        var origin = new MaterialInspectorOriginInfo(
            IsObjectMode: false,
            HasLibraryCard: true,
            OriginLabel: card.IsArchived ? "Общая библиотека (архив)" : "Общая библиотека",
            CanonicalName: card.Name,
            SnapshotStatusText: onObject is null
                ? "Карточка общей библиотеки ещё не добавлена на текущий объект"
                : $"Добавлена на объект как «{data.Catalog.ObjectNameOf(onObject)}»",
            SnapshotDiffCount: onObject is not null && onObject.CardSnapshot is not null ? data.CompareMaterialSnapshot(onObject).Count : 0,
            SnapshotDiffLines: onObject is not null && onObject.CardSnapshot is not null
                ? data.CompareMaterialSnapshot(onObject).Select(FormatSnapshotChange).ToArray()
                : [],
            CanPublishToLibrary: false,
            CanUpdateSnapshot: false,
            CanOpenLibraryCard: false,
            Severity: onObject is null ? MaterialInspectorSeverity.Neutral : MaterialInspectorSeverity.Info);

        var recognition = recognitionItems ?? [];
        var generalParts = new[] { card.Brand, card.Manufacturer, card.Category, card.Unit }.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        var sections = new Dictionary<MaterialInspectorSectionId, MaterialInspectorSectionSummary>
        {
            [MaterialInspectorSectionId.General] = new(
                MaterialInspectorSectionId.General,
                "Основные сведения и характеристики",
                "Сведения",
                generalParts.Length,
                card.IsArchived ? "Архив" : "Карточка",
                generalParts.Length > 0 ? string.Join(" · ", generalParts) : "Характеристики не заполнены",
                string.IsNullOrWhiteSpace(card.Name) ? MaterialInspectorSeverity.Error : MaterialInspectorSeverity.Neutral),
            [MaterialInspectorSectionId.Documents] = new(
                MaterialInspectorSectionId.Documents,
                "Документы о качестве",
                "Документы",
                card.Documents.Count,
                $"{card.Documents.Count} док.",
                card.Documents.Count == 0 ? "Общих документов нет" : $"Документов: {card.Documents.Count} · Файлов: {filesOk}/{card.Documents.Count}",
                card.Documents.Count > 0 ? MaterialInspectorSeverity.Success : MaterialInspectorSeverity.Neutral),
            [MaterialInspectorSectionId.LinkedActs] = new(
                MaterialInspectorSectionId.LinkedActs,
                "Связанные акты",
                "Акты",
                linkedActs.Count,
                $"{linkedActs.Count} акт.",
                linkedActs.Count == 0 ? "На текущем объекте не используется в актах" : $"Используется в актах: {linkedActs.Count}",
                linkedActs.Count > 0 ? MaterialInspectorSeverity.Info : MaterialInspectorSeverity.Neutral),
            [MaterialInspectorSectionId.Origin] = new(
                MaterialInspectorSectionId.Origin,
                "Происхождение и снимок общей библиотеки",
                "Снимок",
                origin.SnapshotDiffCount,
                onObject is null ? "Не на объекте" : "На объекте",
                origin.SnapshotStatusText,
                origin.Severity),
            [MaterialInspectorSectionId.Recognition] = new(
                MaterialInspectorSectionId.Recognition,
                "История распознавания",
                "Распознавание",
                recognition.Count,
                recognition.Count > 0 ? $"{recognition.Count} зап." : "Нет",
                recognition.Count == 0 ? "Записей распознавания нет" : $"Записей истории: {recognition.Count}",
                recognition.Count > 0 ? MaterialInspectorSeverity.Info : MaterialInspectorSeverity.Neutral),
            [MaterialInspectorSectionId.Issues] = new(
                MaterialInspectorSectionId.Issues,
                "Ошибки и предупреждения",
                "Замечания",
                issues.Count,
                issues.Count > 0 ? $"{issues.Count}" : "Ок",
                issues.Count == 0 ? "Ошибок и предупреждений нет" : $"Замечаний: {issues.Count}",
                issues.Any(i => i.Severity == MaterialInspectorSeverity.Error) ? MaterialInspectorSeverity.Error
                    : issues.Count > 0 ? MaterialInspectorSeverity.Warning : MaterialInspectorSeverity.Success),
        };

        return new MaterialInspectorSnapshot(
            HeaderTitle: string.IsNullOrWhiteSpace(card.Name) ? "(без наименования)" : card.Name,
            HeaderSubtitle: string.Join(" · ", new[] { card.Manufacturer, origin.OriginLabel }.Where(s => !string.IsNullOrWhiteSpace(s))),
            StatusText: card.IsArchived ? "Архив" : "Общая библиотека",
            StatusSeverity: card.IsArchived ? MaterialInspectorSeverity.Warning : MaterialInspectorSeverity.Info,
            IsObjectMaterial: false,
            AreCatalogFieldsEditable: true,
            Documents: docItems,
            LinkedActs: linkedActs,
            Origin: origin,
            RecognitionItems: recognition,
            Issues: issues,
            Sections: sections);
    }

    private static string FormatSnapshotChange(MaterialSnapshotChange change) =>
        string.IsNullOrWhiteSpace(change.Before)
            ? $"{change.Field}: {change.After}"
            : $"{change.Field}: «{change.Before}» → «{change.After}»";

    private static string FormatDocShort(MaterialDocument doc) =>
        string.IsNullOrWhiteSpace(doc.Number) ? doc.Kind : $"{doc.Kind} № {doc.Number}";

    private static string FormatDocumentDates(MaterialDocument doc)
    {
        var parts = new List<string>();
        string primary = MaterialDocumentDates.EditText(doc.Dates.Get(doc.Dates.PrimarySlot));
        if (!string.IsNullOrWhiteSpace(primary)) parts.Add("от " + primary);
        string until = MaterialDocumentDates.EditText(doc.Dates.ValidUntil);
        if (!string.IsNullOrWhiteSpace(until)) parts.Add("до " + until);
        return parts.Count > 0 ? string.Join(" · ", parts) : "б/д";
    }
}
