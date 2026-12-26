using System.Diagnostics;
using System.Text.Json;
using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Application.Generation;

/// <summary>Результат проверки шаблона перед генерацией.</summary>
public sealed record TemplateCheck(string TemplatePath, string TemplateVersion, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

public sealed record AosrRenderResult(string OutputPath, string TemplateVersion, string InputHash, string OutputHash);

public sealed record RenderResult(string OutputPath, string TemplateVersion, string InputHash, string OutputHash);

/// <summary>
/// Порт рендерера АОСР (реализация — DocSet.Documents, Open XML). Рендерер получает доменные данные снимка,
/// сам строит данные документа и ничего не знает об UI и хранилище.
/// </summary>
public interface IAosrDocumentRenderer
{
    TemplateCheck ValidateTemplate(string templatePath);

    /// <summary>Входной хэш без генерации (для «изменилось ли с прошлой генерации»).</summary>
    string ComputeInputHash(Act act, ObjectCatalog catalog, string templateVersion);

    AosrRenderResult Render(Act act, ObjectCatalog catalog, string templatePath, string outputPath, DateTimeOffset generatedAt);
}

/// <summary>Порт рендерера XLSX-реестров АОСР (реализация — DocSet.Documents, Open XML, без Excel).</summary>
public interface IRegistryRenderer
{
    TemplateCheck ValidateTemplate(string templatePath);

    RenderResult Render(Act act, ObjectCatalog catalog, AosrRegistry registry, string templatePath, string outputPath);
}

public sealed class TemplateValidationException(TemplateCheck check)
    : Exception("Шаблон не подходит для генерации:\n" + string.Join("\n", check.Errors))
{
    public TemplateCheck Check { get; } = check;
}

/// <summary>Генерация остановлена проверкой: есть ошибки (или предупреждения, которые пользователь не подтвердил).</summary>
public sealed class PreflightException(AosrPreflight preflight)
    : Exception("Акт не сформирован:\n" + string.Join("\n",
        (preflight.Errors.Count > 0 ? preflight.Errors : preflight.Warnings).Select(e => "• " + e.Message)))
{
    public AosrPreflight Preflight { get; } = preflight;
}

/// <summary>Файл, который попадёт в комплект акта (копия приложения).</summary>
public sealed record KitAttachment(string SourcePath, string FileName, string Description, bool Exists, string? Hash = null, string? Status = null, Guid? DocumentId = null, Guid? VersionId = null)
{
    public string Context { get; init; } = "";
    public KitSection Section { get; init; }
    public string? OriginalName { get; init; }
}

/// <summary>
/// Проверка акта перед генерацией и состав комплекта: ошибки (генерация невозможна) и предупреждения (можно продолжить),
/// реестры, файлы приложений. Это же — данные структурного предпросмотра «что попадёт в документ».
/// </summary>
public sealed record AosrPreflight(
    AosrTexts Texts,
    IReadOnlyList<AosrIssue> Issues,
    IReadOnlyList<AosrRegistryDecision> RegistryDecisions,
    IReadOnlyList<KitAttachment> Attachments)
{
    public IReadOnlyList<AosrIssue> Errors => Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();

    public IReadOnlyList<AosrIssue> Warnings => Issues.Where(i => i.Severity == IssueSeverity.Warning).ToList();

    public bool CanGenerate => Errors.Count == 0;
    public IReadOnlyList<CommandDiagnostic> Diagnostics { get; init; } = [];
    internal IReadOnlyDictionary<string, string> TemplateHashes { get; init; } = new Dictionary<string, string>();
}

/// <summary>Сформированный файл комплекта.</summary>
public sealed record KitFile(string FullPath, string Kind)
{
    public string? Hash { get; init; }
    public KitAttachment? Source { get; init; }
}

public sealed record AosrGenerationOutcome(
    GeneratedArtifact Artifact,
    string FullPath,
    TemplateCheck Template,
    double LoadMs,
    double RenderMs,
    string KitFolder,
    IReadOnlyList<KitFile> Files,
    AosrPreflight Preflight)
{
    public KitManifest? Manifest { get; init; }
    public ReleaseIntent Intent { get; init; } = ReleaseIntent.Final;
    public Guid? InputVersionId => Manifest?.InputVersionId;
}

/// <summary>Краткое описание исторической закреплённой редакции акта для просмотра и воспроизведения (D.8).</summary>
public sealed record HistoricalRevisionSummary(
    Guid InputVersionId,
    Guid ActId,
    string ActNumber,
    string WorkName,
    int RevisionNumber,
    DateTimeOffset CreatedAt,
    bool IsCurrentPinned,
    int FileCount);

/// <summary>
/// Единый прикладной конвейер формирования АОСР (D.6–D.9):
/// - <see cref="GenerateDraft"/>: черновое формирование из актуального рабочего состояния (уровень 2) в <c>generated/drafts/</c>;
/// - <see cref="ReleaseFinal"/>: официальный окончательный выпуск (уровень 3) с проверкой уникальности номера по строительству
///   под блокировкой, закреплением новой неизменяемой редакции <see cref="ActInputVersion"/> и фиксацией в <c>generated/acts/</c>;
/// - <see cref="ReproduceHistoricalRevision"/>: явное воспроизведение прежней закреплённой редакции в <c>generated/historical/</c>
///   без перезаписи исходного исторического комплекта.
/// </summary>
public sealed class AosrGenerationService(
    IObjectRepository repository,
    IAosrDocumentRenderer renderer,
    ObjectLocation location,
    Func<LibrarySnapshot>? library = null,
    IRegistryRenderer? registryRenderer = null,
    IDocumentFiles? files = null,
    string? libraryFolder = null,
    Func<DateTimeOffset>? clock = null,
    IConstructionNumberRegistry? constructionNumbers = null)
{
    public const string ManifestName = ".docset-kit.json";
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private readonly Func<LibrarySnapshot> _library = library ?? (() => LibrarySnapshot.Empty);
    private IActInputVersions Releases => repository as IActInputVersions ??
        throw new InvalidOperationException("Хранилище выпуска актов недоступно.");

    public BatchPlan PlanBatch(IEnumerable<Guid> actIds, bool includeDesign = false, CancellationToken cancellationToken = default)
        => PlanBatch(actIds, ReleaseIntent.Final, includeDesign, cancellationToken);

    public BatchPlan PlanBatch(IEnumerable<Guid> actIds, ReleaseIntent intent, bool includeDesign = false, CancellationToken cancellationToken = default)
    {
        var plans = new List<BatchActPlan>();
        var workingCatalog = repository.LoadCatalog(_library()).Catalog;
        var allLocalActs = repository.LoadActs();
        var historicalInputs = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var constructionSnapshot = constructionNumbers?.Inspect(location);
        var inventory = (files as IVersionedDocumentFiles)?.Inventory(location.Folder);
        bool strictFinal = intent == ReleaseIntent.Final;

        foreach (var id in actIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var revision = Releases.RequireRelease(id);
                var act = repository.LoadAct(id) ??
                    throw new SaveConflictException("Акт отсутствует в сохранённом объекте.");
                var latestPinned = Releases.LoadActInput(id);
                bool hasUnpublished = latestPinned is not null && HasWorkingDivergedFromPinned(act, workingCatalog, latestPinned);
                var check = CheckCore(act, workingCatalog, input: null, batchIncludeDesign: includeDesign, inventory: inventory,
                    strictFinal: strictFinal, localActs: allLocalActs, historicalInputs: historicalInputs, constructionSnapshot: constructionSnapshot);
                var plan = PlanAct(act, workingCatalog, latestPinned, check, includeDesign, intent, hasUnpublished);
                if (latestPinned?.Id != revision.PinnedInputId || Releases.RequireRelease(id) != revision)
                    throw new SaveConflictException("Акт изменился во время проверки. Составьте план заново.");
                plans.Add(plan with { ReleaseRevision = revision });
            }
            catch (SaveConflictException error)
            {
                var diag = new CommandDiagnostic("act.ineligible", DiagnosticSeverity.Error, "Act", id, nameof(Act.Status), error.Message);
                plans.Add(new(id, null, "", "", null, [new(BatchIssueLevel.Error, "act.ineligible", error.Message)])
                {
                    Intent = intent,
                    ValidationDiagnostics = [diag],
                });
            }
        }
        return new(plans.AsReadOnly(), includeDesign);
    }

    private BatchActPlan PlanAct(Act act, ObjectCatalog catalog, ActInputVersion? latestPinned, AosrPreflight check,
        bool includeDesign, ReleaseIntent intent, bool hasUnpublished)
    {
        var issues = check.Issues.Select(i => new BatchIssue(
            i.Severity == IssueSeverity.Error ? BatchIssueLevel.Error : BatchIssueLevel.Warning, i.Code, i.Message, i.EntityId)).ToList();
        var diagnostics = check.Diagnostics.ToList();
        if (intent == ReleaseIntent.Final && act.Status == ActStatus.Signed)
        {
            const string signedMsg = "Повторный официальный выпуск подписанного акта без открытия корректировки запрещён. Используйте воспроизведение исторической редакции или начните корректировку подписанного акта.";
            issues.Insert(0, new(BatchIssueLevel.Error, "act.signed.release_requires_correction", signedMsg, act.Id));
            diagnostics.Insert(0, new("act.signed.release_requires_correction", DiagnosticSeverity.Error, "Act", act.Id, nameof(Act.Status), signedMsg));
        }
        if (repository is not IActInputVersions || files is not IVersionedDocumentFiles)
            issues.Add(new(BatchIssueLevel.Error, "input.unavailable", "Хранилище закреплённых версий недоступно"));
        else if (latestPinned is null)
            issues.Add(new(BatchIssueLevel.Information, "input.version", "Окончательный выпуск закрепит новую редакцию входных данных"));
        else if (hasUnpublished)
            issues.Add(new(BatchIssueLevel.Information, "input.version.updated", $"Рабочие данные изменились после выпуска {latestPinned.Id:N}. Новый выпуск использует актуальную редакцию"));
        else
            issues.Add(new(BatchIssueLevel.Information, "input.version", $"Предыдущая закреплённая редакция {latestPinned.Id}"));

        foreach (var attachment in check.Attachments.Where(a => !a.Exists))
        {
            var level = intent == ReleaseIntent.Final ? BatchIssueLevel.Error : BatchIssueLevel.Warning;
            if (!issues.Any(i => i.Code == "attachment.unavailable" && i.DocumentId == attachment.DocumentId))
                issues.Add(new(level, "attachment.unavailable", $"{attachment.Description} — {attachment.Status}", attachment.DocumentId));
        }

        if (act.Materials.Count == 0)
            issues.Add(new(BatchIssueLevel.Information, "materials.empty", "Материалы не выбраны. Проверьте, требуются ли они для этих работ"));
        if (!string.IsNullOrWhiteSpace(act.ManualAppendices))
            issues.Add(new(BatchIssueLevel.Warning, "attachment.manual", "Ручная запись в приложениях не содержит ссылки на файл. Проверьте комплект"));
        if (!includeDesign && act.DesignRefs.Count > 0)
            issues.Add(new(BatchIssueLevel.Information, "design.reference", "РД используется как справочная ссылка"));
        foreach (var decision in check.RegistryDecisions)
        {
            string label = decision.Kind == AosrRegistryKind.Materials ? "Реестр материалов" : "Реестр схем и протоколов";
            issues.Add(new(BatchIssueLevel.Information, "registry.plan", $"{label} — {(decision.IsRequired ? "будет сформирован" : "не требуется")} ({decision.DocumentCount})"));
        }

        return new(act.Id, null, check.Texts.ActNumber, check.Texts.WorkTitle, check, issues)
        {
            Intent = intent,
            LatestHistoricalInputId = latestPinned?.Id,
            HasUnpublishedChanges = hasUnpublished,
            ValidationDiagnostics = diagnostics,
            InputFingerprint = renderer.ComputeInputHash(act, catalog, ""),
            SectionOrder = catalog.Site.Settings.AppendixOrder.Select(group => group switch
            {
                AppendixGroup.ExecutiveSchemes => KitSection.Schemes,
                AppendixGroup.TestReports => KitSection.Protocols,
                _ => KitSection.Materials,
            }).Distinct().ToArray(),
        };
    }

    /// <summary>Проверка сохранённого акта для окончательного выпуска (уровень 3) или черновика (уровень 2).</summary>
    public AosrPreflight Check(Guid actId, ValidationLevel level = ValidationLevel.FinalRelease, bool includeDesign = false)
    {
        var catalog = repository.LoadCatalog(_library()).Catalog;
        var act = repository.LoadAct(actId) ?? throw new InvalidOperationException("Акт не найден в базе объекта — сохраните изменения");
        var localActs = repository.LoadActs();
        var historical = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var construction = constructionNumbers?.Inspect(location);
        return CheckCore(act, catalog, input: null, batchIncludeDesign: includeDesign ? true : null,
            strictFinal: level == ValidationLevel.FinalRelease, localActs: localActs, historicalInputs: historical,
            constructionSnapshot: construction);
    }

    /// <summary>Проверка акта в текущем (в том числе несохранённом) состоянии — всегда по актуальным рабочим данным.</summary>
    public AosrPreflight Check(Act act, ObjectCatalog catalog, ValidationLevel level = ValidationLevel.FinalRelease,
        IReadOnlyList<Act>? workingActs = null, bool includeDesign = false)
    {
        var localActs = workingActs ?? repository.LoadActs();
        var historical = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var construction = constructionNumbers?.Inspect(location);
        return CheckCore(act, catalog, input: null, batchIncludeDesign: includeDesign ? true : null,
            strictFinal: level == ValidationLevel.FinalRelease, localActs: localActs, historicalInputs: historical,
            constructionSnapshot: construction);
    }

    /// <summary>Проверка конкретной исторической закреплённой редакции без использования текущего каталога (D.8).</summary>
    public AosrPreflight CheckHistoricalRevision(Guid actId, Guid inputVersionId, bool includeDesign = false)
    {
        var input = RequireHistoricalInput(actId, inputVersionId);
        var inventory = (files as IVersionedDocumentFiles)?.Inventory(location.Folder);
        return CheckCore(input.Act, input.Catalog.ToCatalog(), input, batchIncludeDesign: includeDesign ? true : null,
            inventory: inventory, strictFinal: false, checkStatus: false);
    }

    public IReadOnlyList<HistoricalRevisionSummary> ListHistoricalRevisions(Guid actId)
    {
        if (repository is not IActInputVersions versions) return [];
        var currentId = versions.LoadActInput(actId)?.Id;
        var history = versions.LoadActInputHistory(actId);
        return history.Select((v, idx) =>
        {
            var mask = v.Catalog.Site.Settings.NumberMask;
            return new HistoricalRevisionSummary(
                v.Id,
                v.Act.Id,
                ActNumbering.FinalNumber(v.Act, mask),
                v.Act.WorkName,
                v.Act.Lifecycle.RevisionNumber > 0 ? v.Act.Lifecycle.RevisionNumber : idx + 1,
                v.CreatedAt,
                v.Id == currentId,
                v.Files.Count(f => f.Role != "template"));
        }).ToArray();
    }

    private string Template(string name, ActInputVersion? input) => input?.Templates.TryGetValue(name, out var path) == true
        ? StoragePath.Require(location.Folder, path) : location.TemplateFile(name);

    private AosrPreflight CheckCore(
        Act act,
        ObjectCatalog catalog,
        ActInputVersion? input,
        bool? batchIncludeDesign = null,
        FileInventory? inventory = null,
        bool strictFinal = false,
        IReadOnlyList<Act>? localActs = null,
        IReadOnlyList<ActInputVersion>? historicalInputs = null,
        ConstructionNumberSnapshot? constructionSnapshot = null,
        bool checkStatus = true)
    {
        _ = libraryFolder;
        var issues = new List<AosrIssue>();
        if (checkStatus && act.Status == ActStatus.Cancelled)
        {
            issues.Add(new AosrIssue(IssueSeverity.Error, "Новый выпуск отменённого акта запрещён. Для отменённого акта доступно только воспроизведение исторической редакции.")
            {
                Code = "act.cancelled",
                EntityKind = "Act",
                EntityId = act.Id,
                Field = nameof(Act.Status),
            });
        }

        issues.AddRange(AosrChecks.Check(act, catalog, strictFinal));

        // Проверка уникальности номера в пределах строительства (для рабочих выпусков, не для исторического воспроизведения).
        if (input is null && localActs is not null)
        {
            var numberDiagnostics = ActNumberPolicy.CheckAct(
                act, catalog, localActs, historicalInputs ?? [], constructionSnapshot, strictVerification: strictFinal);
            foreach (var diag in numberDiagnostics)
            {
                var severity = strictFinal && diag.Severity == DiagnosticSeverity.Error
                    ? IssueSeverity.Error
                    : IssueSeverity.Warning;
                issues.Add(new AosrIssue(severity, diag.Message)
                {
                    Code = diag.Code,
                    EntityKind = diag.EntityKind,
                    EntityId = diag.EntityId,
                    Field = diag.Field,
                });
            }
        }

        if (inventory is null && (input is not null || batchIncludeDesign.HasValue || strictFinal) && files is IVersionedDocumentFiles versioned)
            inventory = versioned.Inventory(location.Folder);
        if (input is not null && inventory is not null)
        {
            foreach (var name in new[] { ActTypes.Aosr + ".docx" }.Concat(AosrRegistries.Plan(act, catalog).Select(r => r.TemplateFileName)))
            {
                string? path = input.Templates.GetValueOrDefault(name);
                var link = input.Files.FirstOrDefault(f => f.Context == "template" && f.DocumentId == StableGuid.From("template:" + name));
                var state = InspectVersion(inventory, link, out _, path);
                if (!state.Available)
                {
                    issues.Add(new AosrIssue(IssueSeverity.Error, $"Исторический шаблон {name} — {state.Text}")
                    {
                        Code = "template.historical_unavailable",
                        EntityKind = "Template",
                        Field = name,
                    });
                }
            }
        }

        var texts = AosrProjection.Build(act, catalog);

        TemplateCheck Validate(string name, Func<string, TemplateCheck> validate)
        {
            if (input is not null && (input.Templates.GetValueOrDefault(name) is not { } path || StoragePath.Resolve(location.Folder, path) is null))
                return new(name, "", ["нет безопасного закреплённого шаблона"], []);
            return validate(Template(name, input));
        }

        string docxName = ActTypes.Aosr + ".docx";
        var docx = Validate(docxName, renderer.ValidateTemplate);
        var templateHashes = new Dictionary<string, string> { [docxName] = docx.TemplateVersion };
        issues.AddRange(docx.Errors.Select(e => new AosrIssue(IssueSeverity.Error, "шаблон АОСР: " + e) { Code = "template.docx_invalid", EntityKind = "Template", Field = docxName }));
        issues.AddRange(docx.Warnings.Select(e => new AosrIssue(IssueSeverity.Warning, "шаблон АОСР: " + e) { Code = "template.docx_warning", EntityKind = "Template", Field = docxName }));

        foreach (var registry in texts.Registries)
        {
            if (registryRenderer is null)
            {
                issues.Add(new AosrIssue(IssueSeverity.Error, $"нужен {registry.Title.ToLowerInvariant()}, а генератор реестров не подключён")
                {
                    Code = "template.registry_unavailable",
                    EntityKind = "Template",
                    Field = registry.TemplateFileName,
                });
                continue;
            }

            var check = Validate(registry.TemplateFileName, registryRenderer.ValidateTemplate);
            templateHashes.Add(registry.TemplateFileName, check.TemplateVersion);
            issues.AddRange(check.Errors.Select(e => new AosrIssue(IssueSeverity.Error, "шаблон реестра: " + e) { Code = "template.registry_invalid", EntityKind = "Template", Field = registry.TemplateFileName }));
            issues.AddRange(check.Warnings.Select(e => new AosrIssue(IssueSeverity.Warning, "шаблон реестра: " + e) { Code = "template.registry_warning", EntityKind = "Template", Field = registry.TemplateFileName }));
        }

        var attachments = BuildAttachments(act, catalog, input, inventory, batchIncludeDesign == true);
        foreach (var a in attachments.Where(a => !a.Exists))
        {
            var severity = strictFinal ? IssueSeverity.Error : IssueSeverity.Warning;
            string message = strictFinal
                ? $"файл приложения недоступен ({a.Description}): {a.Status}"
                : $"нет файла приложения ({a.Description}): {a.Status} — в комплект не попадёт";
            issues.Add(new AosrIssue(severity, message)
            {
                Code = "attachment.unavailable",
                EntityKind = "Attachment",
                EntityId = a.DocumentId,
                Field = a.Context,
            });
        }

        var diagnostics = issues.Select(i => new CommandDiagnostic(
            i.Code,
            i.Severity == IssueSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            i.EntityKind,
            i.EntityId ?? act.Id,
            i.Field,
            i.Message)).ToArray();

        return new AosrPreflight(texts, issues, AosrRegistries.Decide(act, catalog), attachments)
        {
            Diagnostics = diagnostics,
            TemplateHashes = templateHashes,
        };
    }

    /// <summary>
    /// Черновое формирование документа из актуального рабочего состояния (D.7, уровень 2).
    /// Разрешено при неполных предметных реквизитах, сохраняется в отдельный каталог <c>generated/drafts/</c>,
    /// не меняет статус официального выпуска и не перезаписывает официальные исторические комплекты.
    /// </summary>
    public AosrGenerationOutcome GenerateDraft(Guid actId, Act? workingAct = null, ObjectCatalog? workingCatalog = null, bool includeDesign = false)
    {
        var sw = Stopwatch.StartNew();
        if (actId == Guid.Empty)
            throw new ArgumentException("Идентификатор акта не задан.", nameof(actId));

        Guid expectedObjectId = repository.ObjectId ?? throw new InvalidOperationException("Идентификатор текущего объекта не определён.");
        if (workingCatalog is not null && workingCatalog.Site.Id != expectedObjectId)
            throw new ArgumentException("Переданный каталог принадлежит другому объекту.", nameof(workingCatalog));

        var savedAct = repository.LoadAct(actId);
        if (savedAct?.Status == ActStatus.Cancelled)
            throw new SaveConflictException("Новое формирование отменённого акта запрещено. Используйте воспроизведение исторической редакции.");

        Act act;
        ObjectCatalog catalog = workingCatalog ?? repository.LoadCatalog(_library()).Catalog;
        if (workingAct is not null)
        {
            if (workingAct.Id != actId)
                throw new ArgumentException("Переданный акт имеет другой идентификатор.", nameof(workingAct));
            if (workingAct.ObjectId != expectedObjectId)
                throw new ArgumentException("Переданный акт принадлежит другому объекту.", nameof(workingAct));

            if (savedAct is null)
            {
                if (WasPreviouslyDeletedOrReleased(actId))
                    throw new SaveConflictException("Удалённый акт нельзя сформировать без восстановления из корзины.");
                if (workingAct.Status == ActStatus.Signed || workingAct.Lifecycle.HasOfficialRelease || workingAct.Lifecycle.HasSigningHistory)
                    throw new ArgumentException("Несохранённый новый акт не может иметь признаки выпуска или подписания.", nameof(workingAct));
            }

            act = workingAct.CloneSnapshot();
        }
        else
        {
            act = savedAct ?? throw new SaveConflictException("Акт отсутствует в сохранённом объекте.");
        }

        if (act.Status == ActStatus.Cancelled)
            throw new SaveConflictException("Новое формирование отменённого акта запрещено. Используйте воспроизведение исторической редакции.");
        if (act.ActType != ActTypes.Aosr)
            throw new NotSupportedException($"Формирование «{act.ActType}» в этой версии не поддерживается — только АОСР");

        var localActs = repository.LoadActs();
        var effectiveLocalActs = savedAct is null
            ? localActs.Append(act).ToArray()
            : localActs.Select(a => a.Id == act.Id ? act : a).ToArray();
        var historical = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var construction = constructionNumbers?.Inspect(location);
        var preflight = CheckCore(act, catalog, input: null, batchIncludeDesign: includeDesign ? true : null,
            strictFinal: false, localActs: effectiveLocalActs, historicalInputs: historical, constructionSnapshot: construction);
        if (!preflight.CanGenerate)
            throw new PreflightException(preflight);

        return RenderEphemeralKit(act, catalog, input: null, preflight, location.GeneratedDraftsFolder,
            prefix: "Черновик", releaseKind: "Draft", artifactStatus: GeneratedArtifact.StatusDraftPreview,
            intent: ReleaseIntent.Draft, sw);
    }

    private bool WasPreviouslyDeletedOrReleased(Guid actId)
    {
        if (repository.LoadGeneratedArtifacts(actId).Count > 0)
            return true;
        if ((repository as IActInputVersions)?.LoadActInputHistory(actId).Count > 0)
            return true;
        if (repository is IObjectTrash trash)
        {
            foreach (var item in trash.LoadTrash())
            {
                if (item.RemovedIds.Contains(actId) ||
                    (item.Entries?.Any(e => e.Kind == TrashEntryKind.Act && e.Id == actId) == true) ||
                    item.Acts.Any(a => a.Id == actId && repository.LoadAct(a.Id) is null && item.RemovedIds.Count == 0 && item.Entries is null))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Официальный окончательный выпуск акта (D.7, уровень 3) с проверкой готовности, уникальности номера
    /// в пределах строительства под межпроцессной блокировкой, созданием неизменяемого комплекта и новой
    /// закреплённой редакции <see cref="ActInputVersion"/>.
    /// </summary>
    public AosrGenerationOutcome ReleaseFinal(Guid actId, bool includeDesign = false)
    {
        return ExecuteWithConstructionLock(snapshot =>
            GenerateOfficialCore(actId, expected: null,
                includeDesign: includeDesign, mode: BatchReleaseMode.ReadyOnly, constructionSnapshot: snapshot));
    }

    /// <summary>
    /// Явное воспроизведение исторической закреплённой редакции (D.8).
    /// Использует исходный снимок <see cref="ActInputVersion"/> и его версии файлов/шаблонов,
    /// записывает результат в отдельный каталог <c>generated/historical/</c> и не изменяет исходный исторический комплект.
    /// Допустимо в том числе для отменённого акта.
    /// </summary>
    public AosrGenerationOutcome ReproduceHistoricalRevision(Guid actId, Guid inputVersionId, bool includeDesign = false)
    {
        var sw = Stopwatch.StartNew();
        var input = RequireHistoricalInput(actId, inputVersionId);
        var act = input.Act;
        var catalog = input.Catalog.ToCatalog();
        if (act.ActType != ActTypes.Aosr)
            throw new NotSupportedException($"Формирование «{act.ActType}» в этой версии не поддерживается — только АОСР");

        var inventory = (files as IVersionedDocumentFiles)?.Inventory(location.Folder);
        var preflight = CheckCore(act, catalog, input, batchIncludeDesign: includeDesign ? true : null,
            inventory: inventory, strictFinal: false, checkStatus: false);
        if (!preflight.CanGenerate)
            throw new PreflightException(preflight);

        return RenderEphemeralKit(act, catalog, input, preflight, location.GeneratedHistoricalFolder,
            prefix: "Историческая копия", releaseKind: "Historical", artifactStatus: GeneratedArtifact.StatusHistoricalCopy,
            intent: ReleaseIntent.HistoricalRevision, sw);
    }

    /// <summary>
    /// Официальный выпуск акта: делегирует в строгий <see cref="ReleaseFinal"/> без возможности ослабления проверки (D-01).
    /// Для чернового формирования с неполными реквизитами используйте <see cref="GenerateDraft"/>.
    /// </summary>
    public AosrGenerationOutcome Generate(Guid actId) => ReleaseFinal(actId);

    internal AosrGenerationOutcome GenerateForBatch(BatchActPlan expected, bool includeDesign, BatchReleaseMode mode)
    {
        if (mode == BatchReleaseMode.DraftOnly || (mode == BatchReleaseMode.DraftsAllowed && !expected.IsReady))
        {
            var revision = Releases.RequireRelease(expected.ActId);
            if (expected.ReleaseRevision != revision)
                throw new SaveConflictException("Редакция акта изменилась после планирования. Повторите проверку пакета.");
            return GenerateDraft(expected.ActId, includeDesign: includeDesign);
        }

        return ExecuteWithConstructionLock(snapshot =>
            GenerateOfficialCore(expected.ActId, expected: expected,
                includeDesign: includeDesign, mode: mode, constructionSnapshot: snapshot));
    }

    internal void PublishBatchOutput(BatchActPlan plan, Guid? inputVersionId, Action publish) =>
        Releases.PublishRelease((plan.ReleaseRevision ?? throw new SaveConflictException("Составьте план выпуска заново"))
            with { PinnedInputId = inputVersionId }, publish);

    private T ExecuteWithConstructionLock<T>(Func<ConstructionNumberSnapshot?, T> action)
    {
        if (constructionNumbers is null)
            return action(null);
        return constructionNumbers.ExecuteLocked(location, snapshot => action(snapshot));
    }

    private AosrGenerationOutcome GenerateOfficialCore(
        Guid actId,
        BatchActPlan? expected,
        bool includeDesign,
        BatchReleaseMode mode,
        ConstructionNumberSnapshot? constructionSnapshot)
    {
        var sw = Stopwatch.StartNew();
        var revision = Releases.RequireRelease(actId);
        if (expected is not null && expected.ReleaseRevision != revision)
            throw new SaveConflictException("Редакция акта или закреплённый вход изменились. Повторите проверку пакета.");

        var act = repository.LoadAct(actId) ?? throw new SaveConflictException("Акт отсутствует в сохранённом объекте.");
        if (act.Status == ActStatus.Signed)
            throw new SaveConflictException("Повторный официальный выпуск подписанного акта без открытия корректировки запрещён. Используйте воспроизведение исторической редакции или начните корректировку подписанного акта.");
        var catalog = repository.LoadCatalog(_library()).Catalog;
        if (act.ActType != ActTypes.Aosr)
            throw new NotSupportedException($"Формирование «{act.ActType}» в этой версии не поддерживается — только АОСР");

        var localActs = repository.LoadActs();
        var historicalInputs = (repository as IActInputVersions)?.LoadActInputHistory() ?? [];
        var latestPinned = Releases.LoadActInput(actId);
        bool? batch = expected is not null ? includeDesign : null;

        var preflight = CheckCore(act, catalog, input: null, batchIncludeDesign: batch, strictFinal: true,
            localActs: localActs, historicalInputs: historicalInputs, constructionSnapshot: constructionSnapshot);

        if (!preflight.CanGenerate)
            throw new PreflightException(preflight);

        bool hasUnpublished = latestPinned is not null && HasWorkingDivergedFromPinned(act, catalog, latestPinned);
        var before = expected is null ? null : PlanAct(act, catalog, latestPinned, preflight, includeDesign,
            ReleaseIntent.Final, hasUnpublished);
        if (before is not null && (before.InputFingerprint != expected!.InputFingerprint ||
            !before.Preflight!.Attachments.SequenceEqual(expected.Preflight!.Attachments) ||
            !before.Preflight.TemplateHashes.SequenceEqual(expected.Preflight.TemplateHashes) ||
            !before.SectionOrder.SequenceEqual(expected.SectionOrder)))
            throw new InvalidOperationException("Состав или файлы акта изменились. Повторите проверку пакета");
        if (before is not null && !before.CanRelease(mode))
            throw new InvalidOperationException("Акт перестал проходить проверку пакета: " + string.Join("; ", before.Issues.Where(i => i.Level != BatchIssueLevel.Information).Select(i => i.Message)));

        // Новый выпуск всегда закрепляет актуальную редакцию, если её ещё нет или данные акта/каталога изменились.
        var input = CaptureInput(act, catalog);
        if (input is not null)
        {
            var pinnedCheck = CheckCore(act, catalog, input, batch, strictFinal: true,
                localActs: localActs, historicalInputs: historicalInputs, constructionSnapshot: constructionSnapshot);
            if (!pinnedCheck.CanGenerate) throw new PreflightException(pinnedCheck);
            if (expected is not null && !pinnedCheck.TemplateHashes.SequenceEqual(expected.Preflight!.TemplateHashes))
                throw new InvalidOperationException("Шаблоны изменились при закреплении. Повторите проверку пакета");
            var mergedAttachments = pinnedCheck.Attachments.Select(att =>
                !att.Exists && preflight.Attachments.FirstOrDefault(orig => orig.DocumentId == att.DocumentId && orig.Context == att.Context && !orig.Exists) is { } origMissing
                    ? att with { Status = origMissing.Status }
                    : att).ToList();
            preflight = pinnedCheck with { Attachments = mergedAttachments };
        }

        var batchPlan = expected is null ? null : PlanAct(act, catalog, input ?? latestPinned, preflight, includeDesign,
            ReleaseIntent.Final, hasUnpublished: false);
        if (batchPlan is not null && (input is null || !batchPlan.CanRelease(mode)))
            throw new InvalidOperationException("Акт не прошёл повторную проверку закреплённого входа: " + string.Join("; ", batchPlan.Issues.Where(i => i.Level != BatchIssueLevel.Information).Select(i => i.Message)));

        double loadMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();

        var texts = preflight.Texts;
        string templatePath = Template(ActTypes.Aosr + ".docx", input);
        var check = renderer.ValidateTemplate(templatePath);
        string baseName = ActFileNames.Base(act.ActType, texts.ActNumber);
        using var parentDirectory = files?.HoldDirectory(location.GeneratedActsFolder, create: true);
        string kitFolder = StoragePath.Require(location.GeneratedActsFolder, ".incomplete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(kitFolder);
        using var stagingDirectory = files?.HoldDirectory(kitFolder, create: false);
        var operation = new StorageOperation(Guid.NewGuid(), "kit", "Building", Path.GetRelativePath(location.Folder, kitFolder), _clock());
        (files as IStorageOperations)?.WriteOperation(location.Folder, operation);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName };
        string Allocate(string proposed)
        {
            string safe = expected is null ? ActFileNames.Safe(proposed) : DocumentFileNames.Name(proposed);
            string name = safe;
            for (int i = 2; !usedNames.Add(name); i++)
                name = $"{Path.GetFileNameWithoutExtension(safe)} ({i}){Path.GetExtension(safe)}";
            return StoragePath.Require(kitFolder, name);
        }

        var now = _clock();
        var written = new List<KitFile>();
        string status = preflight.Warnings.Count > 0 ? GeneratedArtifact.StatusWarnings : GeneratedArtifact.StatusOk;

        string docxPath = Allocate(ActFileNames.Docx(act.ActType, texts.ActNumber, texts.WorkTitle));
        var result = renderer.Render(act, catalog, templatePath, docxPath, now);
        VerifyRenderTemplate(ActTypes.Aosr + ".docx", templatePath, result.TemplateVersion);
        written.Add(new KitFile(result.OutputPath, act.ActType) { Hash = result.OutputHash });
        var artifact = new GeneratedArtifact
        {
            ObjectId = catalog.Site.Id,
            ActId = act.Id,
            DocumentKind = act.ActType,
            OutputPath = Path.GetRelativePath(location.Folder, result.OutputPath),
            GeneratedAt = now,
            TemplateName = Path.GetFileName(templatePath),
            TemplateVersion = result.TemplateVersion,
            InputHash = result.InputHash,
            OutputHash = result.OutputHash,
            Status = status,
        };

        var registryArtifacts = new List<GeneratedArtifact>();
        foreach (var registry in texts.Registries)
        {
            string template = Template(registry.TemplateFileName, input);
            string path = Allocate($"{baseName}_Приложение №{registry.AppendixNumber}.xlsx");
            var r = registryRenderer!.Render(act, catalog, registry, template, path);
            VerifyRenderTemplate(registry.TemplateFileName, template, r.TemplateVersion);
            string kind = registry.Kind == AosrRegistryKind.Materials ? GeneratedArtifact.KindMaterialRegistry : GeneratedArtifact.KindSupportingRegistry;
            written.Add(new KitFile(r.OutputPath, kind) { Hash = r.OutputHash });
            registryArtifacts.Add(new GeneratedArtifact
            {
                ObjectId = catalog.Site.Id,
                ActId = act.Id,
                DocumentKind = kind,
                OutputPath = Path.GetRelativePath(location.Folder, r.OutputPath),
                GeneratedAt = now,
                TemplateName = registry.TemplateFileName,
                TemplateVersion = r.TemplateVersion,
                InputHash = r.InputHash,
                OutputHash = r.OutputHash,
                Status = status,
            });
        }

        var attachmentNames = new List<KitManifestAttachment>();
        foreach (var a in preflight.Attachments.Where(a => a.Exists))
        {
            string target = Allocate(expected is null ? a.FileName : DocumentFileNames.Name(a.OriginalName ?? a.FileName, a.Description));
            files!.CopyVerified(a.SourcePath, target, a.Hash!);
            written.Add(new KitFile(target, "Приложение") { Hash = a.Hash, Source = a });
            attachmentNames.Add(new(a.DocumentId, a.VersionId, a.Description, Path.GetFileName(target), a.Hash, a.Context, a.Section));
        }

        var inputInventory = (files as IVersionedDocumentFiles)?.Inventory(location.Folder);
        var inputVersions = inputInventory?.Versions.ToDictionary(v => v.Id);
        var manifest = new KitManifest(artifact.Id, act.Id, input?.Id, status, input?.Files, input?.Templates,
            written.Select(f => new KitManifestOutput(Path.GetFileName(f.FullPath), files?.Hash(f.FullPath), f.Kind)).ToArray(),
            written.Select(f => Path.GetFileName(f.FullPath)).ToArray(), attachmentNames,
            preflight.Attachments.Where(a => !a.Exists).Select(a => new KitManifestMissing(a.DocumentId, a.Description, a.Status)).ToArray())
        {
            GeneratedAt = now,
            InputHash = artifact.InputHash,
            InputHashes = input?.Files.Select(f => new KitManifestInput(f, inputVersions?.GetValueOrDefault(f.VersionId)?.Sha256)).ToArray() ?? [],
            Issues = batchPlan?.Issues ?? preflight.Issues.Select(i => new BatchIssue(
                i.Severity == IssueSeverity.Error ? BatchIssueLevel.Error : BatchIssueLevel.Warning, i.Code, i.Message, i.EntityId)).ToArray(),
            ReleaseKind = "Final",
            RevisionNumber = act.Lifecycle.RevisionNumber,
        };
        if (files is not null && written.Zip(manifest.Outputs).Any(pair => pair.First.Hash != pair.Second.Hash))
            throw new IOException("Содержимое подготовленного комплекта изменилось");
        File.WriteAllText(StoragePath.Require(kitFolder, ManifestName), JsonSerializer.Serialize(manifest));
        stagingDirectory?.Dispose();
        string folderName = expected is null ? ActFileNames.Safe(baseName) : DocumentFileNames.Segment(baseName, "АОСР") + " " + artifact.Id.ToString("N")[..12];
        string finalFolder = AvailableFolder(location.GeneratedActsFolder, folderName);
        string Published(string path) => Path.Combine(finalFolder, Path.GetFileName(path));
        GeneratedArtifact PublishedArtifact(GeneratedArtifact a) => a with
        {
            OutputPath = Path.GetRelativePath(location.Folder, Published(a.OutputPath)),
        };
        artifact = PublishedArtifact(artifact);
        List<GeneratedArtifact> artifacts = [.. registryArtifacts.Select(PublishedArtifact), artifact];

        var updatedLifecycle = act.Lifecycle.Copy();
        var releaseRecord = new ActReleaseRecord(
            artifact.Id,
            input?.Id,
            now,
            texts.ActNumber,
            artifact.InputHash,
            Path.GetRelativePath(location.Folder, finalFolder),
            updatedLifecycle.RevisionNumber);
        updatedLifecycle.CurrentRelease = releaseRecord;
        updatedLifecycle.ReleaseHistory.Add(releaseRecord);
        updatedLifecycle.ActiveCorrection = null;

        if (files is IStorageOperations journal)
        {
            var hashes = new Dictionary<string, string>();
            foreach (var path in written.Select(f => f.FullPath).Append(Path.Combine(kitFolder, ManifestName)))
            {
                using (var output = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) output.Flush(true);
                hashes.Add(Path.GetFileName(path), files.Hash(path));
            }
            var pending = new PendingKit(Path.GetRelativePath(location.Folder, kitFolder), Path.GetRelativePath(location.Folder, finalFolder),
                artifacts, input, hashes, input?.Id, revision, updatedLifecycle,
                ExpectedConstructionSiteId: constructionSnapshot?.ConstructionSiteId, HasSiteExpectation: constructionNumbers is not null);
            operation = operation with { State = "Ready", Payload = SnapshotJson.Write(pending) };
            journal.WriteOperation(location.Folder, operation);
            KitRecovery.Complete(repository, files, location.Folder, operation);
        }
        else
        {
            Releases.CommitGeneration(operation.Id, revision, input, artifacts,
                () => Directory.Move(kitFolder, finalFolder), updatedLifecycle);
        }

        constructionNumbers?.Refresh(location);
        return new AosrGenerationOutcome(artifact, Published(result.OutputPath), check, loadMs, sw.Elapsed.TotalMilliseconds,
            finalFolder, written.Select(f => f with { FullPath = Published(f.FullPath) }).ToList(), preflight)
        {
            Manifest = manifest,
            Intent = ReleaseIntent.Final,
        };

        void VerifyRenderTemplate(string name, string path, string renderedVersion)
        {
            if (expected is null || files is null) return;
            string hash = preflight.TemplateHashes[name];
            if (renderedVersion != hash || files.Hash(path) != hash)
                throw new IOException("SHA-256 шаблона изменился при генерации — " + name);
        }
    }

    private AosrGenerationOutcome RenderEphemeralKit(
        Act act,
        ObjectCatalog catalog,
        ActInputVersion? input,
        AosrPreflight preflight,
        string rootFolder,
        string prefix,
        string releaseKind,
        string artifactStatus,
        ReleaseIntent intent,
        Stopwatch sw)
    {
        double loadMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var texts = preflight.Texts;
        string templatePath = Template(ActTypes.Aosr + ".docx", input);
        var check = renderer.ValidateTemplate(templatePath);
        string numberLabel = string.IsNullOrWhiteSpace(texts.ActNumber) ? "б_н" : texts.ActNumber;
        string baseName = ActFileNames.Base(act.ActType, numberLabel);
        using var parentDirectory = files?.HoldDirectory(rootFolder, create: true);
        Directory.CreateDirectory(rootFolder);
        string stagingFolder = StoragePath.Require(rootFolder, ".incomplete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingFolder);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName };
        string Allocate(string proposed)
        {
            string safe = ActFileNames.Safe(proposed);
            if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(safe)))
                safe = "АОСР" + Path.GetExtension(safe);
            string name = safe;
            for (int i = 2; !usedNames.Add(name); i++)
                name = $"{Path.GetFileNameWithoutExtension(safe)} ({i}){Path.GetExtension(safe)}";
            return StoragePath.Require(stagingFolder, name);
        }

        try
        {
            var now = _clock();
            var written = new List<KitFile>();
            string docxPath = Allocate(ActFileNames.Docx(act.ActType, numberLabel, string.IsNullOrWhiteSpace(texts.WorkTitle) ? "Черновик" : texts.WorkTitle));
            var result = renderer.Render(act, catalog, templatePath, docxPath, now);
            written.Add(new KitFile(result.OutputPath, act.ActType) { Hash = result.OutputHash });
            var artifact = new GeneratedArtifact
            {
                ObjectId = catalog.Site.Id,
                ActId = act.Id,
                DocumentKind = act.ActType,
                OutputPath = Path.GetRelativePath(location.Folder, result.OutputPath),
                GeneratedAt = now,
                TemplateName = Path.GetFileName(templatePath),
                TemplateVersion = result.TemplateVersion,
                InputHash = result.InputHash,
                OutputHash = result.OutputHash,
                Status = artifactStatus,
            };

            foreach (var registry in texts.Registries)
            {
                string template = Template(registry.TemplateFileName, input);
                string path = Allocate($"{baseName}_Приложение №{registry.AppendixNumber}.xlsx");
                var r = registryRenderer!.Render(act, catalog, registry, template, path);
                string kind = registry.Kind == AosrRegistryKind.Materials ? GeneratedArtifact.KindMaterialRegistry : GeneratedArtifact.KindSupportingRegistry;
                written.Add(new KitFile(r.OutputPath, kind) { Hash = r.OutputHash });
            }

            var attachmentNames = new List<KitManifestAttachment>();
            foreach (var a in preflight.Attachments.Where(a => a.Exists))
            {
                string target = Allocate(DocumentFileNames.Name(a.OriginalName ?? a.FileName, a.Description));
                files!.CopyVerified(a.SourcePath, target, a.Hash!);
                written.Add(new KitFile(target, "Приложение") { Hash = a.Hash, Source = a });
                attachmentNames.Add(new(a.DocumentId, a.VersionId, a.Description, Path.GetFileName(target), a.Hash, a.Context, a.Section));
            }

            var manifest = new KitManifest(artifact.Id, act.Id, input?.Id, artifactStatus, input?.Files, input?.Templates,
                written.Select(f => new KitManifestOutput(Path.GetFileName(f.FullPath), files?.Hash(f.FullPath) ?? f.Hash, f.Kind)).ToArray(),
                written.Select(f => Path.GetFileName(f.FullPath)).ToArray(), attachmentNames,
                preflight.Attachments.Where(a => !a.Exists).Select(a => new KitManifestMissing(a.DocumentId, a.Description, a.Status)).ToArray())
            {
                GeneratedAt = now,
                InputHash = artifact.InputHash,
                Issues = preflight.Issues.Select(i => new BatchIssue(
                    i.Severity == IssueSeverity.Error ? BatchIssueLevel.Error : BatchIssueLevel.Warning, i.Code, i.Message, i.EntityId)).ToArray(),
                ReleaseKind = releaseKind,
                RevisionNumber = act.Lifecycle.RevisionNumber,
            };
            File.WriteAllText(StoragePath.Require(stagingFolder, ManifestName), JsonSerializer.Serialize(manifest));
            string finalFolder = AvailableFolder(rootFolder, $"{prefix} {DocumentFileNames.Segment(baseName, "АОСР")} {artifact.Id.ToString("N")[..8]}");
            Directory.Move(stagingFolder, finalFolder);
            string Published(string path) => Path.Combine(finalFolder, Path.GetFileName(path));
            artifact = artifact with { OutputPath = Path.GetRelativePath(location.Folder, Published(result.OutputPath)) };
            return new AosrGenerationOutcome(artifact, Published(result.OutputPath), check, loadMs, sw.Elapsed.TotalMilliseconds,
                finalFolder, written.Select(f => f with { FullPath = Published(f.FullPath) }).ToList(), preflight)
            {
                Manifest = manifest,
                Intent = intent,
            };
        }
        finally
        {
            if (Directory.Exists(stagingFolder))
            {
                try { Directory.Delete(stagingFolder, recursive: true); } catch (IOException) { }
            }
        }
    }

    private ActInputVersion RequireHistoricalInput(Guid actId, Guid inputVersionId)
    {
        var input = Releases.LoadActInputById(inputVersionId)
            ?? throw new InvalidOperationException("Указанная историческая редакция акта не найдена.");
        if (input.Act.Id != actId)
            throw new InvalidOperationException("Историческая редакция относится к другому акту.");
        return input;
    }

    internal bool HasWorkingDivergedFromPinned(Act act, ObjectCatalog catalog, ActInputVersion pinned)
    {
        string currentHash = renderer.ComputeInputHash(act, catalog, "");
        string pinnedHash = renderer.ComputeInputHash(pinned.Act, pinned.Catalog.ToCatalog(), "");
        return !string.Equals(currentHash, pinnedHash, StringComparison.Ordinal);
    }

    /// <summary>Explicitly adopt the saved current document/file selections for this act only.</summary>
    public Guid UpdateActVersions(Guid actId)
    {
        return ExecuteWithConstructionLock(snapshot =>
        {
            var revision = Releases.RequireRelease(actId);
            var act = repository.LoadAct(actId) ?? throw new InvalidOperationException("Акт не найден");
            if (act.Status == ActStatus.Signed)
                throw new SaveConflictException("Нельзя обновить закреплённую версию подписанного акта без открытия корректировки.");
            var catalog = repository.LoadCatalog(_library()).Catalog;
            var localActs = repository.LoadActs();
            var historicalInputs = Releases.LoadActInputHistory();
            var check = CheckCore(act, catalog, null, strictFinal: false,
                localActs: localActs, historicalInputs: historicalInputs, constructionSnapshot: snapshot);
            var numberIssues = ActNumberPolicy.CheckAct(act, catalog, localActs, historicalInputs, snapshot, strictVerification: true);
            bool numberConflict = numberIssues.Any(i => i.Severity == DiagnosticSeverity.Error);
            if (!check.CanGenerate || numberConflict || !ActNumbering.HasAssignedNumber(act, catalog.Site.Settings.NumberMask) || string.IsNullOrWhiteSpace(act.WorkName))
            {
                var escalated = check.Issues
                    .Select(i => i.Code is "act.number.missing" or "act.work_name.missing" || i.Code.StartsWith("act.number.", StringComparison.Ordinal)
                        ? i with { Severity = IssueSeverity.Error }
                        : i)
                    .ToList();
                throw new PreflightException(check with { Issues = escalated });
            }
            var input = CaptureInput(act, catalog) ?? throw new NotSupportedException("Хранилище версий не подключено");
            Releases.SaveActInput(revision, input);
            constructionNumbers?.Refresh(location);
            return input.Id;
        });
    }

    private ActInputVersion? CaptureInput(Act act, ObjectCatalog catalog)
    {
        if (files is not IVersionedDocumentFiles versions || repository is not IActInputVersions) return null;
        var links = new List<DocumentFileLink>();
        var inventory = versions.Inventory(location.Folder);
        var storedById = inventory.Locations.ToDictionary(l => l.VersionId);
        FileVersion? Existing(string context, Guid id, string path, string hash)
        {
            var record = inventory.Records.SingleOrDefault(r => r.Context == context && r.DocumentId == id);
            return record is null ? null : inventory.Versions.LastOrDefault(v => v.FileRecordId == record.Id && v.Sha256 == hash &&
                string.Equals(storedById.GetValueOrDefault(v.Id)?.RelativePath, path, StringComparison.OrdinalIgnoreCase));
        }
        void Register(Guid id, string context, IAttachedFile document)
        {
            if (document.FilePath is null) return;
            var status = DocumentFileStatus.Inspect(files, location.Folder, document.FilePath, document.FileHash);
            if (!status.Available) return;
            var original = WorkingFileVersion(inventory, id, document.FilePath, status.Hash);
            var version = Existing(context, id, document.FilePath, status.Hash!) ?? versions.Register(location.Folder, context,
                id, new(document.FilePath, status.Hash!), original?.OriginalName ?? Path.GetFileName(document.FilePath), bind: false);
            links.Add(new(context, id, version.Id, "input", links.Count));
        }
        foreach (var item in act.Materials)
            foreach (var doc in catalog.Resolve(item)?.Documents ?? []) Register(doc.Id, "material:" + item.ObjectMaterialId, doc);
        foreach (var doc in act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>()) Register(doc.Id, "supporting", doc);
        foreach (var doc in act.DesignRefs.Select(r => catalog.DesignDocument(r.DesignDocumentId)).OfType<DesignDocument>()) Register(doc.Id, "design", doc);
        var templates = new Dictionary<string, string>();
        foreach (var name in new[] { ActTypes.Aosr + ".docx" }.Concat(AosrProjection.Build(act, catalog).Registries.Select(r => r.TemplateFileName)).Distinct())
        {
            var stored = files.Import(location.TemplateFile(name), location.Folder);
            var id = StableGuid.From("template:" + name);
            var version = Existing("template", id, stored.RelativePath, stored.Hash)
                ?? versions.Register(location.Folder, "template", id, stored, name, bind: false);
            links.Add(new("template", id, version.Id, "template", links.Count));
            templates.Add(name, stored.RelativePath);
        }
        return CatalogState.DeepCopy(new ActInputVersion(Guid.NewGuid(), act, CatalogState.From(catalog), templates, links, _clock()));
    }

    private static string AvailableFolder(string parentFolder, string baseName)
    {
        for (int i = 1; ; i++)
        {
            string candidate = StoragePath.Require(parentFolder, i == 1 ? baseName : $"{baseName} ({i})");
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
    }

    public IReadOnlyList<KitAttachment> Attachments(Act act, ObjectCatalog catalog) => BuildAttachments(act, catalog, null, null, false);

    private DocumentFileStatus InspectVersion(FileInventory? inventory, DocumentFileLink? link, out FileVersion? version, string? expectedPath = null)
    {
        version = inventory?.Versions.SingleOrDefault(v => v.Id == link?.VersionId);
        var locationEntry = inventory?.Locations.SingleOrDefault(l => l.VersionId == link?.VersionId);
        var recordId = version?.FileRecordId;
        var record = inventory?.Records.SingleOrDefault(r => r.Id == recordId);
        if (version is null || locationEntry is null || record is null || record.DocumentId != link!.DocumentId || record.Context != link.Context)
            return new("нет закреплённой версии файла");
        if (expectedPath is not null && !string.Equals(expectedPath, locationEntry.RelativePath, StringComparison.OrdinalIgnoreCase))
            return new("путь не совпадает с закреплённой версией");
        return DocumentFileStatus.Inspect(files, location.Folder, locationEntry.RelativePath, version.Sha256);
    }

    private static FileVersion? WorkingFileVersion(FileInventory? inventory, Guid documentId, string? relative, string? hash)
    {
        if (inventory is null || hash is null) return null;
        var record = inventory.Records.SingleOrDefault(r => r.Context == "document" && r.DocumentId == documentId);
        if (record is null) return null;
        var current = inventory.Links.SingleOrDefault(l => l.Context == "document" && l.DocumentId == documentId);
        return inventory.Versions.Where(v => v.FileRecordId == record.Id && v.Sha256 == hash && inventory.Locations.Any(l =>
            l.VersionId == v.Id && string.Equals(l.RelativePath, relative, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(v => v.Id == current?.VersionId).ThenByDescending(v => v.CreatedAt).FirstOrDefault();
    }

    private IReadOnlyList<KitAttachment> BuildAttachments(Act act, ObjectCatalog catalog, ActInputVersion? input,
        FileInventory? inventory, bool includeDesign)
    {
        var list = new List<KitAttachment>();
        if (files is null) return list;

        KitAttachment Read(Guid id, string context, IAttachedFile document, string prefix, string description, KitSection section)
        {
            var link = input?.Files.FirstOrDefault(f => f.DocumentId == id && f.Context == context);
            FileVersion? version = null;
            var file = input is null ? DocumentFileStatus.Inspect(files, location.Folder, document.FilePath, document.FileHash)
                : InspectVersion(inventory, link, out version);
            if (input is null) version = WorkingFileVersion(inventory, id, document.FilePath, file.Hash);
            var name = Path.GetFileName(file.Path);
            return new(file.Path ?? "", prefix + name, description, file.Available, file.Hash, file.Text, id, link?.VersionId)
            { Context = context, OriginalName = version?.OriginalName ?? name, Section = section };
        }

        foreach (var item in act.Materials)
        {
            if (catalog.ObjectMaterial(item.ObjectMaterialId) is not { } om || catalog.Resolve(item) is not { } resolved)
                continue;

            string id = om.LegacyId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "м";
            int k = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in resolved.Documents)
            {
                var attachment = Read(d.Id, "material:" + item.ObjectMaterialId, d, $"{id}_{k + 1}_",
                    $"{resolved.Name} - {d.Kind} {d.Number}", KitSection.Materials);
                if (attachment.Exists && !seen.Add(attachment.SourcePath))
                    continue;
                k++;
                list.Add(attachment);
            }
        }

        foreach (var doc in act.SupportingDocumentIds.Select(catalog.SupportingDocument).OfType<SupportingDocument>())
        {
            string id = doc.LegacyId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "с";
            var section = doc.Kind switch
            {
                SupportingDocumentKind.ExecutiveScheme => KitSection.Schemes,
                SupportingDocumentKind.TestReport => KitSection.Protocols,
                _ => KitSection.Other,
            };
            list.Add(Read(doc.Id, "supporting", doc, $"{id}_1_", AosrProjection.SupportingText(doc, false), section));
        }
        if (includeDesign)
            foreach (var doc in act.DesignRefs.Select(r => r.DesignDocumentId).Distinct().Select(catalog.DesignDocument).OfType<DesignDocument>())
                list.Add(Read(doc.Id, "design", doc, "РД_", DocumentFileNames.Join(doc.DisplayText, doc.Revision), KitSection.Design));

        return list;
    }
}

/// <summary>Имена файлов как в legacy: «&lt;Тип&gt; &lt;№&gt;_&lt;первые 30 символов названия&gt;.docx», «&lt;Тип&gt; &lt;№&gt;_Приложение №k.xlsx».</summary>
public static class ActFileNames
{
    public static string Base(string actType, string number) => $"{actType} {number}".Trim();

    public static string Docx(string actType, string number, string workTitle)
    {
        string title = workTitle.Length > 30 ? workTitle[..30] : workTitle;
        return Safe($"{Base(actType, number)}_{title}".Trim()) + ".docx";
    }

    /// <summary>Недопустимые в имени файла символы → «_» (Replace_symbols legacy).</summary>
    public static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        return name.TrimEnd('.', ' ');
    }
}
