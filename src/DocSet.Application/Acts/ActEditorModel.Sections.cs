using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.People;

namespace DocSet.Application.Acts;

/// <summary>11 последовательных секций инспектора АОСР в порядке шаблона Приказа Минстроя № 344/пр.</summary>
public enum AosrSectionId
{
    Header,
    Signatories,
    Point1,
    Point2,
    Point3,
    Point4,
    Point5,
    Point6,
    Point7,
    Extra,
    Check,
}

/// <summary>Состояние секции инспектора для индикации ошибок, предупреждений и готовности.</summary>
public enum AosrSectionSeverity
{
    Normal,
    Success,
    Warning,
    Error,
}

/// <summary>Незаполненное обязательное поле или проблемный пункт для быстрого циклического перехода.</summary>
public sealed record AosrMissingTarget(AosrSectionId Section, string FieldKey, string Label, IssueSeverity Severity);

public sealed partial class ActEditorModel
{
    private string _revisionBadge = string.Empty;
    private string _headerSummary = string.Empty;
    private string _signatoriesSummary = string.Empty;
    private string _point1Summary = string.Empty;
    private string _point2Summary = string.Empty;
    private string _point3Summary = string.Empty;
    private string _point4Summary = string.Empty;
    private string _point5Summary = string.Empty;
    private string _point6Summary = string.Empty;
    private string _point7Summary = string.Empty;
    private string _extraSummary = string.Empty;
    private string _checkSectionSummary = string.Empty;

    private string _headerBadge = string.Empty;
    private string _signatoriesBadge = string.Empty;
    private string _point1Badge = string.Empty;
    private string _point2Badge = string.Empty;
    private string _point3Badge = string.Empty;
    private string _point4Badge = string.Empty;
    private string _point5Badge = string.Empty;
    private string _point6Badge = string.Empty;
    private string _point7Badge = string.Empty;
    private string _extraBadge = string.Empty;
    private string _checkBadge = string.Empty;

    private AosrSectionSeverity _headerSeverity;
    private AosrSectionSeverity _signatoriesSeverity;
    private AosrSectionSeverity _point1Severity;
    private AosrSectionSeverity _point2Severity;
    private AosrSectionSeverity _point3Severity;
    private AosrSectionSeverity _point4Severity;
    private AosrSectionSeverity _point5Severity;
    private AosrSectionSeverity _point6Severity;
    private AosrSectionSeverity _point7Severity;
    private AosrSectionSeverity _extraSeverity;
    private AosrSectionSeverity _checkSeverity;

    private int _errorIssueCount;
    private int _warningIssueCount;
    private IReadOnlyList<AosrMissingTarget> _missingTargets = [];

    public string RevisionBadge { get => _revisionBadge; private set => SetField(ref _revisionBadge, value); }
    public string HeaderSummary { get => _headerSummary; private set => SetField(ref _headerSummary, value); }
    public string SignatoriesSummary { get => _signatoriesSummary; private set => SetField(ref _signatoriesSummary, value); }
    public string Point1Summary { get => _point1Summary; private set => SetField(ref _point1Summary, value); }
    public string Point2Summary { get => _point2Summary; private set => SetField(ref _point2Summary, value); }
    public string Point3Summary { get => _point3Summary; private set => SetField(ref _point3Summary, value); }
    public string Point4Summary { get => _point4Summary; private set => SetField(ref _point4Summary, value); }
    public string Point5Summary { get => _point5Summary; private set => SetField(ref _point5Summary, value); }
    public string Point6Summary { get => _point6Summary; private set => SetField(ref _point6Summary, value); }
    public string Point7Summary { get => _point7Summary; private set => SetField(ref _point7Summary, value); }
    public string ExtraSummary { get => _extraSummary; private set => SetField(ref _extraSummary, value); }
    public string CheckSectionSummary { get => _checkSectionSummary; private set => SetField(ref _checkSectionSummary, value); }

    public string HeaderBadge { get => _headerBadge; private set => SetField(ref _headerBadge, value); }
    public string SignatoriesBadge { get => _signatoriesBadge; private set => SetField(ref _signatoriesBadge, value); }
    public string Point1Badge { get => _point1Badge; private set => SetField(ref _point1Badge, value); }
    public string Point2Badge { get => _point2Badge; private set => SetField(ref _point2Badge, value); }
    public string Point3Badge { get => _point3Badge; private set => SetField(ref _point3Badge, value); }
    public string Point4Badge { get => _point4Badge; private set => SetField(ref _point4Badge, value); }
    public string Point5Badge { get => _point5Badge; private set => SetField(ref _point5Badge, value); }
    public string Point6Badge { get => _point6Badge; private set => SetField(ref _point6Badge, value); }
    public string Point7Badge { get => _point7Badge; private set => SetField(ref _point7Badge, value); }
    public string ExtraBadge { get => _extraBadge; private set => SetField(ref _extraBadge, value); }
    public string CheckBadge { get => _checkBadge; private set => SetField(ref _checkBadge, value); }

    public AosrSectionSeverity HeaderSeverity { get => _headerSeverity; private set => SetField(ref _headerSeverity, value); }
    public AosrSectionSeverity SignatoriesSeverity { get => _signatoriesSeverity; private set => SetField(ref _signatoriesSeverity, value); }
    public AosrSectionSeverity Point1Severity { get => _point1Severity; private set => SetField(ref _point1Severity, value); }
    public AosrSectionSeverity Point2Severity { get => _point2Severity; private set => SetField(ref _point2Severity, value); }
    public AosrSectionSeverity Point3Severity { get => _point3Severity; private set => SetField(ref _point3Severity, value); }
    public AosrSectionSeverity Point4Severity { get => _point4Severity; private set => SetField(ref _point4Severity, value); }
    public AosrSectionSeverity Point5Severity { get => _point5Severity; private set => SetField(ref _point5Severity, value); }
    public AosrSectionSeverity Point6Severity { get => _point6Severity; private set => SetField(ref _point6Severity, value); }
    public AosrSectionSeverity Point7Severity { get => _point7Severity; private set => SetField(ref _point7Severity, value); }
    public AosrSectionSeverity ExtraSeverity { get => _extraSeverity; private set => SetField(ref _extraSeverity, value); }
    public AosrSectionSeverity CheckSeverity { get => _checkSeverity; private set => SetField(ref _checkSeverity, value); }

    public int ErrorIssueCount { get => _errorIssueCount; private set => SetField(ref _errorIssueCount, value); }
    public int WarningIssueCount { get => _warningIssueCount; private set => SetField(ref _warningIssueCount, value); }

    public IReadOnlyList<AosrMissingTarget> MissingTargets => _missingTargets;
    public int MissingCount => _missingTargets.Count;
    public bool HasMissingFields => _missingTargets.Count > 0;
    public string MissingButtonText => _missingTargets.Count == 0
        ? "Все обязательные поля заполнены"
        : $"→ Незаполненные ({_missingTargets.Count})";

    /// <summary>Определить секцию и поле инспектора АОСР для любой диагностики проверки готовности.</summary>
    public static (AosrSectionId Section, string FieldKey) ResolveIssueTarget(AosrIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.Code switch
        {
            "act.number.missing" or "act.number.duplicate" or "act.type.unsupported" => (AosrSectionId.Header, "ActNumber"),
            "act.date.missing" or "act.dates.act_before_end" => (AosrSectionId.Header, "ActDate"),
            "signatory.missing" or "signatory.assignment_missing" or "signatory.assignment_expired" => (AosrSectionId.Signatories, "Signatories"),
            "act.work_name.missing" => (AosrSectionId.Point1, "ActWorkName"),
            "design.point2_missing" or "design.missing_ref" => (AosrSectionId.Point2, "DesignPicker"),
            "material.missing_ref" or "material.document_missing_ref" or "material.name_missing"
                or "material.documents_missing" or "material.document_number_missing" => (AosrSectionId.Point3, "MaterialPicker"),
            "supporting.missing_ref" => (AosrSectionId.Point4, "SchemePicker"),
            "act.work_dates.missing" => (AosrSectionId.Point5, "ActStartDate"),
            "act.dates.end_before_start" => (AosrSectionId.Point5, "ActEndDate"),
            "normative.point6_missing" => (AosrSectionId.Point6, "ActNormativeSearch"),
            _ => ResolveByFieldName(issue.Field),
        };
    }

    private static (AosrSectionId Section, string FieldKey) ResolveByFieldName(string? field) => field switch
    {
        nameof(Act.NumberBase) or nameof(Act.NumberSuffix) or nameof(Act.ActType) => (AosrSectionId.Header, "ActNumber"),
        nameof(Act.ActDate) => (AosrSectionId.Header, "ActDate"),
        nameof(Act.WorkName) => (AosrSectionId.Point1, "ActWorkName"),
        nameof(Act.DesignRefs) => (AosrSectionId.Point2, "DesignPicker"),
        nameof(Act.Materials) => (AosrSectionId.Point3, "MaterialPicker"),
        nameof(Act.SupportingDocumentIds) => (AosrSectionId.Point4, "SchemePicker"),
        nameof(Act.StartDate) => (AosrSectionId.Point5, "ActStartDate"),
        nameof(Act.EndDate) => (AosrSectionId.Point5, "ActEndDate"),
        nameof(Act.NormativeRefs) => (AosrSectionId.Point6, "ActNormativeSearch"),
        nameof(Act.NextWorks) => (AosrSectionId.Point7, "NextWorks"),
        _ => (AosrSectionId.Check, "CheckSection"),
    };

    private void RefreshSectionStates(IReadOnlyList<AosrIssue> issues)
    {
        if (_row is not { } row)
        {
            RevisionBadge = string.Empty;
            HeaderSummary = SignatoriesSummary = Point1Summary = Point2Summary = Point3Summary = Point4Summary =
                Point5Summary = Point6Summary = Point7Summary = ExtraSummary = CheckSectionSummary = string.Empty;
            HeaderBadge = SignatoriesBadge = Point1Badge = Point2Badge = Point3Badge = Point4Badge =
                Point5Badge = Point6Badge = Point7Badge = ExtraBadge = CheckBadge = string.Empty;
            HeaderSeverity = SignatoriesSeverity = Point1Severity = Point2Severity = Point3Severity = Point4Severity =
                Point5Severity = Point6Severity = Point7Severity = ExtraSeverity = CheckSeverity = AosrSectionSeverity.Normal;
            ErrorIssueCount = 0;
            WarningIssueCount = 0;
            _missingTargets = [];
            OnPropertyChanged(nameof(MissingTargets));
            OnPropertyChanged(nameof(MissingCount));
            OnPropertyChanged(nameof(HasMissingFields));
            OnPropertyChanged(nameof(MissingButtonText));
            return;
        }

        var act = row.Act;
        RevisionBadge = $"Ред. {act.Lifecycle.RevisionNumber}";

        var sectionIssues = new Dictionary<AosrSectionId, IssueSeverity>();
        void MarkIssue(AosrSectionId sec, IssueSeverity sev)
        {
            if (!sectionIssues.TryGetValue(sec, out var existing) || sev == IssueSeverity.Error)
                sectionIssues[sec] = sev;
        }

        foreach (var issue in issues)
        {
            var (sec, _) = ResolveIssueTarget(issue);
            MarkIssue(sec, issue.Severity);
        }

        // Учитываем ошибки валидации ввода в строке таблицы
        if (!string.IsNullOrEmpty(row.NumberError) || !string.IsNullOrEmpty(row.ActDateError))
            MarkIssue(AosrSectionId.Header, IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.WorkNameError) || !string.IsNullOrEmpty(row.VolumeError))
            MarkIssue(AosrSectionId.Point1, IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.StartDateError) || !string.IsNullOrEmpty(row.EndDateError))
            MarkIssue(AosrSectionId.Point5, IssueSeverity.Error);

        AosrSectionSeverity SeverityFor(AosrSectionId sec, bool hasData)
        {
            if (sectionIssues.TryGetValue(sec, out var sev))
                return sev == IssueSeverity.Error ? AosrSectionSeverity.Error : AosrSectionSeverity.Warning;
            return hasData ? AosrSectionSeverity.Normal : AosrSectionSeverity.Normal;
        }

        // 1. Шапка
        string dateText = string.IsNullOrWhiteSpace(row.ActDateText) ? "дата не указана" : $"от {row.ActDateText}";
        string numText = string.IsNullOrWhiteSpace(row.FinalNumber) ? "без номера" : $"№ {row.FinalNumber}";
        HeaderSummary = $"{row.ActKind} {numText} {dateText} · {row.Status}";
        HeaderBadge = string.IsNullOrWhiteSpace(row.ActDateText) ? "Нет даты" : row.ActDateText;
        HeaderSeverity = SeverityFor(AosrSectionId.Header, !string.IsNullOrWhiteSpace(row.FinalNumber) && !string.IsNullOrWhiteSpace(row.ActDateText));

        // 2. Представители
        int filledSignatories = act.Signatories.Count(kv => _catalog.Assignment(kv.Value) is not null);
        var signerNames = Signatories
            .Where(s => s.Selected?.Value is not null)
            .Take(4)
            .Select(s => ShortenSummary(s.Selected!.Text, 32))
            .ToArray();
        SignatoriesSummary = signerNames.Length == 0
            ? "Подписанты не выбраны"
            : string.Join(", ", signerNames) + (filledSignatories > 4 ? $" и ещё {filledSignatories - 4}" : string.Empty);
        SignatoriesBadge = $"{filledSignatories}/{SignatoryRoles.All.Count}";
        SignatoriesSeverity = SeverityFor(AosrSectionId.Signatories, filledSignatories >= 3);

        // 3. п. 1 — Работы
        Point1Summary = string.IsNullOrWhiteSpace(WorkTitle) ? "Наименование работ не заполнено" : WorkTitle;
        Point1Badge = string.IsNullOrWhiteSpace(row.VolumeText) ? (string.IsNullOrWhiteSpace(row.WorkName) ? "Пусто" : "Заполнен") : $"{row.VolumeText} {row.Unit}".Trim();
        Point1Severity = SeverityFor(AosrSectionId.Point1, !string.IsNullOrWhiteSpace(row.WorkName));

        // 4. п. 2 — РД
        int point2Count = DesignDocuments.Count(d => d.InPoint2);
        Point2Summary = point2Count == 0
            ? "Рабочая документация для п. 2 не выбрана"
            : (string.IsNullOrWhiteSpace(Preview.Point2) ? $"Выбрано записей РД: {point2Count}" : Preview.Point2);
        Point2Badge = point2Count.ToString();
        Point2Severity = SeverityFor(AosrSectionId.Point2, point2Count > 0);

        // 5. п. 3 — Материалы
        int matCount = Materials.Count;
        int matDocCount = act.Materials.Sum(m => m.DocumentIds.Count);
        Point3Summary = matCount == 0
            ? "Материалы не добавлены"
            : (string.IsNullOrWhiteSpace(Preview.Point3) ? $"Материалов: {matCount}, документов: {matDocCount}" : Preview.Point3);
        Point3Badge = matCount == 0 ? "0" : $"{matCount} мат. · {matDocCount} док.";
        Point3Severity = sectionIssues.TryGetValue(AosrSectionId.Point3, out var mSev)
            ? (mSev == IssueSeverity.Error ? AosrSectionSeverity.Error : AosrSectionSeverity.Warning)
            : (matDocCount > 5 ? AosrSectionSeverity.Warning : AosrSectionSeverity.Normal);

        // 6. п. 4 — Схемы и протоколы
        int supportingCount = Schemes.Count + TestReports.Count;
        Point4Summary = supportingCount == 0
            ? "Схемы и протоколы не привязаны"
            : (string.IsNullOrWhiteSpace(Preview.Point4) ? $"Схем: {Schemes.Count}, протоколов: {TestReports.Count}" : Preview.Point4);
        Point4Badge = supportingCount == 0 ? "0" : $"{Schemes.Count} сх. · {TestReports.Count} пр.";
        Point4Severity = sectionIssues.TryGetValue(AosrSectionId.Point4, out var p4Sev)
            ? (p4Sev == IssueSeverity.Error ? AosrSectionSeverity.Error : AosrSectionSeverity.Warning)
            : (supportingCount > 5 ? AosrSectionSeverity.Warning : AosrSectionSeverity.Normal);

        // 7. п. 5 — Даты работ
        string start = string.IsNullOrWhiteSpace(row.StartDateText) ? "…" : row.StartDateText;
        string end = string.IsNullOrWhiteSpace(row.EndDateText) ? "…" : row.EndDateText;
        Point5Summary = string.IsNullOrWhiteSpace(row.StartDateText) && string.IsNullOrWhiteSpace(row.EndDateText)
            ? "Даты начала и окончания работ не указаны"
            : $"Начало: {start} · Окончание: {end}";
        Point5Badge = string.IsNullOrWhiteSpace(row.StartDateText) || string.IsNullOrWhiteSpace(row.EndDateText)
            ? "Не заполнено"
            : $"{start} – {end}";
        Point5Severity = SeverityFor(AosrSectionId.Point5, !string.IsNullOrWhiteSpace(row.StartDateText) && !string.IsNullOrWhiteSpace(row.EndDateText));

        // 8. п. 6 — НТД и РД
        int point6RdCount = DesignDocuments.Count(d => d.InPoint6);
        int point6Total = NormativeRefs.Count + point6RdCount;
        Point6Summary = point6Total == 0
            ? "Нормативы и разделы РД для п. 6 не выбраны"
            : (string.IsNullOrWhiteSpace(Preview.Point6) ? $"НТД: {NormativeRefs.Count}, РД: {point6RdCount}" : Preview.Point6);
        Point6Badge = point6Total.ToString();
        Point6Severity = SeverityFor(AosrSectionId.Point6, point6Total > 0);

        // 9. п. 7 — Последующие работы
        Point7Summary = string.IsNullOrWhiteSpace(NextWorks) ? "Последующие работы не указаны" : NextWorks;
        Point7Badge = string.IsNullOrWhiteSpace(NextWorks) ? "Пусто" : "Заполнен";
        Point7Severity = AosrSectionSeverity.Normal;

        // 10. Доп. сведения, экземпляры, приложения, редакции
        string copiesPart = string.IsNullOrWhiteSpace(Copies) ? "экз. не указаны" : $"экз.: {Copies}";
        ExtraSummary = $"{copiesPart} · приложений: {Attachments.Count} · редакций в истории: {HistoricalRevisions.Count}";
        ExtraBadge = Attachments.Count > 0 ? $"Прил. {Attachments.Count}" : $"Ред. {act.Lifecycle.RevisionNumber}";
        ExtraSeverity = AosrSectionSeverity.Normal;

        // 11. Проверка готовности
        ErrorIssueCount = issues.Count(i => i.Severity == IssueSeverity.Error);
        WarningIssueCount = issues.Count(i => i.Severity == IssueSeverity.Warning);
        CheckSectionSummary = CheckSummary;
        CheckBadge = ErrorIssueCount > 0
            ? $"Ошибок: {ErrorIssueCount}"
            : WarningIssueCount > 0 ? $"Предупр.: {WarningIssueCount}" : "Готов";
        CheckSeverity = ErrorIssueCount > 0
            ? AosrSectionSeverity.Error
            : WarningIssueCount > 0 ? AosrSectionSeverity.Warning : AosrSectionSeverity.Success;

        // Упорядоченный сверху вниз список незаполненных обязательных полей и ошибок
        var targets = new List<AosrMissingTarget>();
        var seen = new HashSet<(AosrSectionId, string)>();
        void AddTarget(AosrSectionId sec, string fieldKey, string label, IssueSeverity sev)
        {
            if (seen.Add((sec, fieldKey)))
                targets.Add(new AosrMissingTarget(sec, fieldKey, label, sev));
        }

        if (!string.IsNullOrEmpty(row.NumberError) || !ActNumbering.HasAssignedNumber(act, _catalog.Site.Settings.NumberMask))
            AddTarget(AosrSectionId.Header, "ActNumber", "Номер акта", IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.ActDateError) || act.ActDate is null)
            AddTarget(AosrSectionId.Header, "ActDate", "Дата акта", IssueSeverity.Error);
        if (issues.Any(i => i.Code.StartsWith("signatory.", StringComparison.Ordinal)))
            AddTarget(AosrSectionId.Signatories, "Signatories", "Подписанты", IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.WorkNameError) || string.IsNullOrWhiteSpace(row.WorkName))
            AddTarget(AosrSectionId.Point1, "ActWorkName", "п. 1: Наименование работ", IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.VolumeError))
            AddTarget(AosrSectionId.Point1, "ActVolume", "п. 1: Объём работ", IssueSeverity.Error);
        if (point2Count == 0 || sectionIssues.ContainsKey(AosrSectionId.Point2))
            AddTarget(AosrSectionId.Point2, "DesignPicker", "п. 2: Рабочая документация", IssueSeverity.Error);
        if (sectionIssues.TryGetValue(AosrSectionId.Point3, out var matSev))
            AddTarget(AosrSectionId.Point3, "MaterialPicker", "п. 3: Материалы", matSev);
        if (sectionIssues.TryGetValue(AosrSectionId.Point4, out var supSev))
            AddTarget(AosrSectionId.Point4, "SchemePicker", "п. 4: Схемы и протоколы", supSev);
        if (!string.IsNullOrEmpty(row.StartDateError) || act.StartDate is null)
            AddTarget(AosrSectionId.Point5, "ActStartDate", "п. 5: Дата начала работ", IssueSeverity.Error);
        if (!string.IsNullOrEmpty(row.EndDateError) || act.EndDate is null || (act.StartDate is { } s && act.EndDate is { } e && e < s))
            AddTarget(AosrSectionId.Point5, "ActEndDate", "п. 5: Дата окончания работ", IssueSeverity.Error);
        if (point6Total == 0 || sectionIssues.ContainsKey(AosrSectionId.Point6))
            AddTarget(AosrSectionId.Point6, "ActNormativeSearch", "п. 6: НТД и РД", IssueSeverity.Error);

        _missingTargets = targets;
        OnPropertyChanged(nameof(MissingTargets));
        OnPropertyChanged(nameof(MissingCount));
        OnPropertyChanged(nameof(HasMissingFields));
        OnPropertyChanged(nameof(MissingButtonText));
    }

    private static string ShortenSummary(string text, int maxLength)
    {
        string clean = text.ReplaceLineEndings(" ").Trim();
        return clean.Length <= maxLength ? clean : clean[..(maxLength - 1)] + "…";
    }
}
