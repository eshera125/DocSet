using System.Security.Cryptography;
using DocSet.Application.AI;
using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

public sealed record CloudPageChoice(int Number, bool Appendix, bool Selected, bool Suggested);

public sealed class CloudPagePlan
{
    private const int ScanLimit = 12;

    internal CloudPagePlan(RecognitionSource source, IReadOnlyList<RecognizedPage> pages, CloudRecognitionMode mode,
        IReadOnlyList<string> warnings)
    {
        Source = source;
        Pages = pages;
        Mode = mode;
        Warnings = warnings;
        Kind = new RequisiteRules().Classify(pages);
    }

    public RecognitionSource Source { get; }
    public int PageCount => Pages.Count;
    public RecognizedKind Kind { get; }
    public CloudRecognitionMode Mode { get; }
    public IReadOnlyList<string> Warnings { get; }
    internal IReadOnlyList<RecognizedPage> Pages { get; }

    public IReadOnlyList<CloudPageChoice> Choices(RecognizedKind kind)
    {
        var rules = new RequisiteRules();
        bool registration = RegistrationNumberParser.IsRegistration(kind);
        var mainFields = rules.Extract(kind, [Pages[0]]);
        var missing = mainFields.Where(field => field.State != ValueState.Found && field.Field is
            Requisite.Number or Requisite.Date or Requisite.Expiration or Requisite.Model or Requisite.Manufacturer)
            .Select(field => field.Field).ToHashSet();
        var choices = new List<CloudPageChoice>(PageCount);
        for (int index = 0; index < PageCount; index++)
        {
            RecognizedPage page = Pages[index];
            bool appendix = index > 0 && page.Blocks.Take(12).Any(block =>
                block.Text.TrimStart().StartsWith("Приложение", StringComparison.OrdinalIgnoreCase) ||
                block.Text.TrimStart().StartsWith("Annex", StringComparison.OrdinalIgnoreCase));
            bool suggested = index > 0 && page.Blocks.Count > 0 && rules.Extract(kind, [page]).Any(field =>
                field.State == ValueState.Found && missing.Contains(field.Field));
            // Дополнительные листы официальных документов и приложения требуют ручного выбора.
            bool selectExtra = !registration && kind is RecognizedKind.Passport or RecognizedKind.Manual &&
                !appendix && suggested && choices.Count(item => item.Selected) == 1;
            choices.Add(new(page.Number, appendix, index == 0 || selectExtra, suggested));
        }
        return choices;
    }

    public CloudApproval Approve(CloudProfile? profile, RecognizedKind hint, IEnumerable<int> pages,
        CloudFinancialApproval? financialApproval = null, Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        Guid? budgetGroupId = null, decimal? authorizedBatchMaximum = null, CloudRepeatApproval? repeatApproval = null,
        Guid? policyRevision = null, Func<bool>? hasConsent = null) =>
        Approve(profile, hint, pages, null, testing: false, financialApproval, confirmAdditionalCharge, budgetGroupId,
            authorizedBatchMaximum, repeatApproval, policyRevision, hasConsent);

    public CloudApproval Approve(AiAccessSnapshot snapshot, RecognizedKind hint, IEnumerable<int> pages,
        IAiAccess? access = null, OpenRouterRoute? route = null, CloudRepeatApproval? repeatApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.Allows(AiPurpose.MaterialRecognition) ||
            access is not null && !access.IsCurrent(snapshot, AiPurpose.MaterialRecognition))
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        var profile = CloudRecognition.ToCloudProfile(snapshot);
        route ??= profile.Provider == CloudProviderKind.OpenRouter && snapshot.Route!.RouteTag is { Length: > 0 } tag
            ? new OpenRouterRoute(tag, snapshot.Route.TokenParameter)
            : null;
        Func<bool>? hasConsent = access is null ? null : () => access.IsCurrent(snapshot, AiPurpose.MaterialRecognition);
        return Approve(profile, hint, pages, route, testing: false, financialApproval: null,
            confirmAdditionalCharge: confirmAdditionalCharge, budgetGroupId: null, authorizedBatchMaximum: null,
            repeatApproval: repeatApproval, policyRevision: snapshot.PolicyRevision, hasConsent: hasConsent);
    }

    internal CloudApproval ApproveTest(CloudProfile profile, IEnumerable<int> pages, OpenRouterRoute? route,
        CloudFinancialApproval? financialApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        CloudRepeatApproval? repeatApproval = null, Guid? policyRevision = null, Func<bool>? hasConsent = null) =>
        Approve(profile, RecognizedKind.Other, pages, route, testing: true, financialApproval, confirmAdditionalCharge,
            repeatApproval: repeatApproval, policyRevision: policyRevision, hasConsent: hasConsent);

    private CloudApproval Approve(CloudProfile? profile, RecognizedKind hint, IEnumerable<int> pages, OpenRouterRoute? route,
        bool testing, CloudFinancialApproval? financialApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null, Guid? budgetGroupId = null,
        decimal? authorizedBatchMaximum = null, CloudRepeatApproval? repeatApproval = null, Guid? policyRevision = null,
        Func<bool>? hasConsent = null)
    {
        int[] selected = pages.Distinct().Order().ToArray();
        if (selected.Length == 0 || selected.Length > Math.Min(profile?.MaxPages ?? 4, CloudProfile.PageLimit) ||
            selected.Any(page => page < 1 || page > PageCount))
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        return new(this, profile, hint, selected, route, testing, hasConsent: hasConsent, budgetGroupId: budgetGroupId,
            financialApproval: financialApproval, confirmAdditionalCharge: confirmAdditionalCharge,
            authorizedBatchMaximum: authorizedBatchMaximum, repeatApproval: repeatApproval, policyRevision: policyRevision);
    }

    internal static int HybridScanLimit => ScanLimit;
}

public sealed class CloudApproval
{
    private int _used;

    internal CloudApproval(CloudPagePlan plan, CloudProfile? profile, RecognizedKind hint, int[] pages, OpenRouterRoute? route, bool testing,
        DocumentPageSelection? automatic = null, Func<bool>? hasConsent = null,
        DocumentPageGroup? group = null, IAutomaticAttemptStore? attempts = null, bool retry = false,
        Action<AutomaticCloudAttempt>? observe = null, Guid? budgetGroupId = null,
        CloudFinancialApproval? financialApproval = null, Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        decimal? authorizedBatchMaximum = null, bool cachedOnly = false, bool explicitOriginalConsent = false,
        CloudRepeatApproval? repeatApproval = null, Guid? policyRevision = null)
    {
        Plan = plan;
        Profile = profile;
        Hint = hint;
        Pages = Array.AsReadOnly(pages);
        Route = route;
        Testing = testing;
        Automatic = automatic;
        HasConsent = hasConsent;
        Group = group;
        Attempts = attempts;
        Retry = retry;
        Observe = observe;
        BudgetGroupId = budgetGroupId;
        FinancialApproval = financialApproval;
        ConfirmAdditionalCharge = confirmAdditionalCharge;
        AuthorizedBatchMaximum = authorizedBatchMaximum;
        CachedOnly = cachedOnly;
        ExplicitOriginalConsent = explicitOriginalConsent;
        RepeatApproval = repeatApproval;
        PolicyRevision = policyRevision;
    }

    internal CloudPagePlan Plan { get; }
    internal CloudProfile? Profile { get; }
    internal RecognizedKind Hint { get; }
    internal IReadOnlyList<int> Pages { get; }
    internal OpenRouterRoute? Route { get; }
    internal bool Testing { get; }
    internal DocumentPageSelection? Automatic { get; }
    internal Func<bool>? HasConsent { get; }
    internal DocumentPageGroup? Group { get; }
    internal IAutomaticAttemptStore? Attempts { get; }
    internal bool Retry { get; }
    internal Action<AutomaticCloudAttempt>? Observe { get; }
    internal Guid? BudgetGroupId { get; }
    internal decimal? AuthorizedBatchMaximum { get; }
    internal CloudFinancialApproval? FinancialApproval { get; }
    internal bool CachedOnly { get; }
    internal bool ExplicitOriginalConsent { get; }
    internal CloudRepeatApproval? RepeatApproval { get; }
    internal Guid? PolicyRevision { get; }
    internal Func<CloudRepeatApproval, CancellationToken, Task<bool>>? ConfirmAdditionalCharge { get; }
    internal bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
}

public sealed class CloudRecognition(IPdfTextExtractor pdfText, IPageImages images, IImageOcr ocr,
    IEnumerable<ICloudVisionProvider> providers, ICloudOperationLog? operations = null, IDocSetAiGateway? gateway = null)
{
    private readonly IReadOnlyDictionary<CloudProviderKind, ICloudVisionProvider> _providers =
        providers.ToDictionary(provider => provider.Kind);

    public bool GatewayAvailable => gateway?.IsAvailable == true;

    internal static CloudProfile ToCloudProfile(AiAccessSnapshot snapshot, string? modelOverride = null,
        CloudOutputFormat? outputOverride = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.CanUseApi || snapshot.Route is not { } route || snapshot.ProfileId is not { } profileId)
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        return new CloudProfile(
            profileId,
            snapshot.ProfileName ?? "Активный профиль",
            route.Provider,
            route.Endpoint,
            string.IsNullOrWhiteSpace(modelOverride) ? route.Model : modelOverride.Trim(),
            outputOverride ?? route.OutputFormat,
            route.TokenParameter,
            route.MaxPages,
            route.MaxRequestMiB,
            route.MaxOutputTokens,
            Enabled: true,
            EnableThinking: route.EnableThinking);
    }

    public Task<RecognitionResult> ReadAutomaticAsync(DocumentPageSelection selection, AiAccessSnapshot snapshot,
        IAiAccess access, CancellationToken cancellationToken, DocumentPageGroup? group = null,
        IAutomaticAttemptStore? attempts = null, bool retry = false, Action<AutomaticCloudAttempt>? observe = null,
        Guid? budgetGroupId = null, CloudRepeatApproval? repeatApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        bool cachedOnly = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(access);
        if (!snapshot.Allows(AiPurpose.MaterialRecognition) || !access.IsCurrent(snapshot, AiPurpose.MaterialRecognition))
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        var profile = ToCloudProfile(snapshot);
        return ReadAutomaticAsync(selection, profile, () => access.IsCurrent(snapshot, AiPurpose.MaterialRecognition),
            cancellationToken, group, attempts, retry, observe, budgetGroupId, financialApproval: null,
            confirmAdditionalCharge: confirmAdditionalCharge, authorizedBatchMaximum: null, cachedOnly: cachedOnly,
            explicitOriginalConsent: false, repeatApproval: repeatApproval, policyRevision: snapshot.PolicyRevision);
    }

    public Task<RecognitionResult> ReadAutomaticAsync(DocumentPageSelection selection, CloudProfile keyProfile,
        Func<bool> hasConsent, CancellationToken cancellationToken, DocumentPageGroup? group = null,
        IAutomaticAttemptStore? attempts = null, bool retry = false, Action<AutomaticCloudAttempt>? observe = null,
        Guid? budgetGroupId = null, CloudFinancialApproval? financialApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null, decimal? authorizedBatchMaximum = null,
        bool cachedOnly = false, bool explicitOriginalConsent = false, CloudRepeatApproval? repeatApproval = null,
        Guid? policyRevision = null)
    {
        group ??= selection.Groups.Count == 1 ? selection.Groups[0] : null;
        if (group is null || !keyProfile.Enabled ||
            keyProfile.MaxPages is < 1 or > CloudProfile.PageLimit || keyProfile.MaxRequestMiB is < 1 or > CloudProfile.RequestLimitMiB ||
            !hasConsent())
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        var selected = group.SelectedPages;
        if (selected.Count > keyProfile.MaxPages) throw new CloudRequestException(CloudFailure.TooLarge, dispatched: false);
        if (selection.CloudRestriction(group, keyProfile.MaxPages) is not null)
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        bool usableText = selected.All(page =>
        {
            var local = selection.Pages[page - 1];
            var useful = local.Blocks.Where(block => block.Text.Count(char.IsLetter) >= 4).ToArray();
            return !local.Unreadable && useful.Length >= 2 &&
                (local.Provider == RecognitionProvider.LocalPdfText ||
                 useful.Any(block => block.Confidence is { Percent: >= 55 })) &&
                selection.Assessments[page - 1].Signals.Count > 0;
        });
        var plan = new CloudPagePlan(selection.Source, selection.Pages,
            usableText ? CloudRecognitionMode.TextAndVision : CloudRecognitionMode.DirectVision, []);
        var route = keyProfile.Provider == CloudProviderKind.OpenRouter &&
            keyProfile.Model == AutomaticRequisiteSchema.PilotModel ? AutomaticRequisiteSchema.Route : null;
        return ReadAsync(new CloudApproval(plan, keyProfile, group.Kind, selected.ToArray(), route,
            testing: false, selection, hasConsent, group, attempts, retry, observe, budgetGroupId,
            financialApproval, confirmAdditionalCharge, authorizedBatchMaximum, cachedOnly, explicitOriginalConsent,
            repeatApproval, policyRevision), cancellationToken);
    }

    public async Task<CloudPagePlan> PrepareAsync(string path, CloudRecognitionMode mode, CancellationToken cancellationToken)
    {
        path = Path.GetFullPath(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".pdf" or ".png" or ".jpg" or ".jpeg"))
            throw new InvalidDataException("Выберите PDF, JPEG или PNG.");
        await using var file = File.OpenRead(path);
        if (file.Length is 0 or > RecognitionLimits.MaxFileBytes)
            throw new InvalidDataException("Поддерживаются файлы размером до 150 МБ.");
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
        var source = new RecognitionSource(path, Path.GetFileName(path), hash, file.Length);
        IReadOnlyList<RecognizedPage>? text = null;
        var warnings = new List<string>();
        if (extension == ".pdf")
        {
            file.Position = 0;
            try { text = pdfText.Read(file, cancellationToken); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            { warnings.Add("Текстовый слой PDF недоступен. Страницы можно выбрать вручную."); }
        }
        using var raster = await images.OpenAsync(path, cancellationToken).ConfigureAwait(false);
        int count = raster.Count;
        if (count is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new InvalidDataException($"Поддерживаются файлы от 1 до {RecognitionLimits.MaxPagesPerFile} страниц.");
        var pages = new RecognizedPage[count];
        int skipped = 0;
        for (int page = 1; page <= count; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layer = text?.ElementAtOrDefault(page - 1);
            if (layer is { Unreadable: false, Blocks.Count: > 0 })
            {
                pages[page - 1] = layer;
                continue;
            }
            pages[page - 1] = new(page, RecognitionProvider.LocalPdfText, [], Unreadable: true);
            if (mode != CloudRecognitionMode.TextAndVision || page > CloudPagePlan.HybridScanLimit)
            {
                skipped++;
                continue;
            }
            try { pages[page - 1] = await ReadTextAsync(raster, page, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            { warnings.Add($"Локальный OCR страницы {page} недоступен."); }
        }
        if (skipped > 0)
            warnings.Add("Для части страниц нет текста для подсказок. Проверьте изображения в предпросмотре.");
        return new(source, Array.AsReadOnly(pages), mode, warnings.AsReadOnly());
    }

    public Task<PageImage> PreviewAsync(CloudPagePlan plan, int page, CancellationToken cancellationToken) =>
        RenderPreviewAsync(plan.Source.Path, page, cancellationToken);

    private async Task<PageImage> RenderPreviewAsync(string path, int page, CancellationToken cancellationToken)
    {
        using var raster = await images.OpenAsync(path, cancellationToken).ConfigureAwait(false);
        return await raster.RenderAsync(page, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RecognizedPage> ReadTextAsync(IPageImageDocument raster, int page, CancellationToken cancellationToken) =>
        await ocr.ReadAsync(await raster.RenderAsync(page, cancellationToken).ConfigureAwait(false), page, cancellationToken)
            .ConfigureAwait(false);

    public async Task<RecognitionResult> ReadAsync(CloudApproval approval, CancellationToken cancellationToken,
        Action<RecognitionResult>? persistResult = null)
    {
        ArgumentNullException.ThrowIfNull(approval);
        if (!approval.Consume()) throw new CloudRequestException(CloudFailure.Configuration);
        var plan = approval.Plan;
        var profile = approval.Profile;
        ICloudVisionProvider? provider = null;
        if (profile is null && !GatewayAvailable) throw new CloudRequestException(CloudFailure.Unavailable);
        if (profile is not null && (!profile.Enabled || !_providers.TryGetValue(profile.Provider, out provider)))
            throw new CloudRequestException(CloudFailure.Configuration);

        await using var file = File.OpenRead(plan.Source.Path);
        if (file.Length != plan.Source.Length ||
            !string.Equals(plan.Source.Sha256, Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false)),
                StringComparison.Ordinal))
            throw new InvalidDataException("Исходный файл изменился. Заново выберите страницы и подтвердите отправку.");
        List<CloudPage> payload = [];
        List<string> warnings = [.. plan.Warnings];
        using (var raster = await images.OpenAsync(plan.Source.Path, cancellationToken).ConfigureAwait(false))
        {
            if (raster.Count != plan.PageCount)
                throw new InvalidDataException("Изменилось количество физических страниц оригинала.");
            long bytes = 0;
            foreach (var page in approval.Pages)
            {
                var image = await raster.RenderAsync(page, cancellationToken).ConfigureAwait(false);
                bytes += ((image.Jpeg.Length + 2L) / 3) * 4;
                if (bytes >= (profile?.MaxRequestMiB ?? 12) * 1024L * 1024)
                    throw new CloudRequestException(CloudFailure.TooLarge);
                string? text = null;
                if (plan.Mode == CloudRecognitionMode.TextAndVision && approval.Automatic is { } selection)
                {
                    var evidence = selection.Assessments[page - 1].Signals
                        .Select(signal => signal.Source.Quote).Distinct(StringComparer.Ordinal);
                    var heading = selection.Pages[page - 1].Blocks.Take(6).Select(block => block.Text);
                    string joined = string.Join("\n", evidence.Concat(heading).Distinct(StringComparer.Ordinal));
                    text = joined[..Math.Min(joined.Length, 1800)];
                }
                else if (plan.Mode == CloudRecognitionMode.TextAndVision)
                {
                    var local = plan.Pages[page - 1];
                    if (local.Unreadable && page > CloudPagePlan.HybridScanLimit)
                    {
                        try { local = await ReadTextAsync(raster, page, cancellationToken).ConfigureAwait(false); }
                        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                        { warnings.Add($"Страница {page} отправлена как изображение без текста."); }
                    }
                    string joined = string.Join("\n", local.Blocks.Select(block => block.Text));
                    if (joined.Length > 0) text = joined[..Math.Min(joined.Length, 12_000)];
                }
                payload.Add(new(page, image.Jpeg, text));
            }
        }

        bool automatic = approval.Automatic is not null;
        Guid? operationId = profile is null ? null : CloudOperationIdentity.Create(profile,
            profile.Endpoint.TrimEnd('/') + "/", plan.Source.Sha256, plan.Mode, approval.Hint, approval.Pages, automatic, approval.Testing);
        var attemptId = approval.RepeatApproval is { AttemptId: var approvedAttemptId } && approvedAttemptId != Guid.Empty
            ? approvedAttemptId
            : Guid.NewGuid();
        var operation = new CloudOperation(attemptId, DateTimeOffset.UtcNow, profile?.Provider,
            profile?.Model ?? "", plan.Mode, automatic ? AutomaticRequisiteSchema.PromptVersion :
                approval.Testing ? CloudRequisiteSchema.TestingPromptVersion : CloudRequisiteSchema.PromptVersion,
            payload.Count, null, null, Route: approval.Route?.Tag, Output: profile?.Output,
            MaxOutputTokens: profile?.MaxOutputTokens, OperationId: operationId, ProfileId: profile?.Id,
            SelectedPages: approval.Pages, KindHint: approval.Hint, RequestedModel: profile?.Model);
        var requested = new CloudRequest(plan.Mode, approval.Hint, payload, approval.Route, approval.Testing,
            AttemptId: operation.Id,
            StillApproved: () => !cancellationToken.IsCancellationRequested && (approval.HasConsent is null || approval.HasConsent()),
            BudgetGroupId: approval.BudgetGroupId, OperationId: operationId,
            FinancialApproval: approval.FinancialApproval, RepeatApproval: approval.RepeatApproval,
            ConfirmAdditionalCharge: approval.ConfirmAdditionalCharge,
            AuthorizedBatchMaximum: approval.AuthorizedBatchMaximum, ExplicitOriginalConsent: approval.ExplicitOriginalConsent,
            PolicyRevision: approval.PolicyRevision);
        cancellationToken.ThrowIfCancellationRequested();
        if (approval.HasConsent is not null && !approval.HasConsent())
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
        if (automatic && provider is not IAutomaticVisionProvider)
            throw new CloudRequestException(CloudFailure.Configuration, dispatched: false);
        string? requestKey = automatic && approval.Attempts is not null ? AutomaticKey(approval, payload) : null;
        if (approval.CachedOnly)
        {
            if (requestKey is not null && approval.Attempts!.ReadAutomaticAttempt(requestKey) is
                { State: AutomaticCloudState.Succeeded, Answer: { } answer } cached)
                return Reuse(cached, answer);
            throw new CloudRequestException(CloudFailure.UnknownPrice, dispatched: false);
        }
        if (profile is not null && approval.Route is { } route)
            provider!.ValidateRouteTag(profile, route.Tag);
        using var reservation = requestKey is not null ? approval.Attempts!.Reserve(requestKey, operation, approval.Retry) : null;
        if (reservation is { OwnsReservation: false })
        {
            var existing = reservation.Attempt;
            if (existing is { State: AutomaticCloudState.Succeeded, Answer: { } answer }) return Reuse(existing, answer);
            approval.Observe?.Invoke(existing);
            throw new CloudRequestException(CloudFailure.AutomaticAttemptExists, dispatched: false);
        }

        RecognitionResult Reuse(AutomaticCloudAttempt saved, AutomaticCloudAnswer answer)
        {
            var verified = answer with { Fields = VerifySavedFields(answer.Fields, approval.Automatic!, approval.Pages, answer.Kind) };
            var cached = saved with { Answer = verified,
                Operation = saved.Operation with { Problems = (saved.Operation.Problems ?? []).Distinct().ToArray() } };
            approval.Observe?.Invoke(cached);
            return MakeAutomaticResult(cached.Operation, verified);
        }
        // Запись до HTTP позволяет отличить прерывание процесса от операции, которой не было.
        if (operations is not null && !operations.TryRecordPending(operation with { Pending = true },
                allowReuseBlocked: approval.RepeatApproval is not null))
            throw new CloudRequestException(CloudFailure.AutomaticAttemptExists, dispatched: false);
        if (automatic) approval.Observe?.Invoke(reservation?.Attempt ?? new(operation with { Pending = true }, AutomaticCloudState.Pending));
        AutomaticCloudAttempt? finalAttempt = null;
        try
        {
            if (reservation is not null && approval.HasConsent?.Invoke() != true)
                throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);
            var reply = automatic ? await ((IAutomaticVisionProvider)provider!).ExtractRequisitesAsync(profile!, requested,
                cancellationToken).ConfigureAwait(false) :
                provider is null ? await gateway!.ExtractAsync(requested, cancellationToken).ConfigureAwait(false) :
                await provider.ExtractAsync(profile!, requested, cancellationToken).ConfigureAwait(false);
            operation = operation with { Model = reply.Model, Usage = reply.Usage, Response = reply.Response, Dispatched = true };
            var origin = profile?.Provider == CloudProviderKind.OpenRouter ? RecognitionProvider.OpenRouterVision : RecognitionProvider.CustomProvider;
            if (automatic)
            {
                var (answer, problems) = ReadAutomaticResponse(reply.Json, approval.Pages.ToHashSet(), plan.Pages,
                    approval.Automatic, approval.Hint);
                if (origin != RecognitionProvider.OpenRouterVision)
                    answer = answer with { Fields = answer.Fields.Select(field => field.SourceProvider == RecognitionProvider.OpenRouterVision
                        ? field with { SourceProvider = origin } : field).ToArray() };
                operation = operation with { Problems = problems, ModelJsonParsed = true };
                Finish(AutomaticCloudState.Succeeded, answer);
                return MakeAutomaticResult(operation, answer);
            }
            var (kind, fields, manualProblems) = CloudRequisiteSchema.Read(reply.Json, approval.Pages.ToHashSet(), plan.PageCount, origin,
                preserveNumberWhitespace: approval.Testing, originalPages: plan.Pages);
            operation = operation with { Problems = manualProblems, ModelJsonParsed = true };
            if (fields.Any(field => field.Field is Requisite.Number or Requisite.Date && field.State == ValueState.NotFound))
                warnings.Add("Часть реквизитов не найдена. Можно выбрать страницу с нужными реквизитами и подтвердить новый запрос.");
            var result = new RecognitionResult(Guid.NewGuid(), plan.Source, kind, plan.Pages, fields, warnings, [],
                new(RecognitionMode.CloudOnConfirmation, CloudProvider: origin), Cloud: operation);
            persistResult?.Invoke(result);
            return result;
        }
        catch (CloudRequestException error)
        {
            bool? dispatched = error.Dispatched ?? (error.Response is not null ? true : null);
            operation = operation with
            {
                Failure = error.Failure, Usage = error.Usage ?? operation.Usage, ResponseIssue = error.ResponseIssue,
                Response = error.Response ?? operation.Response, Problems = error.Problem is { } problem ? [problem] : null,
                Dispatched = dispatched,
                ModelJsonParsed = error.Problem?.Stage switch
                {
                    CloudResponseStage.Json => false,
                    CloudResponseStage.Structure or CloudResponseStage.Evidence => true,
                    CloudResponseStage.Safety when error.ResponseIssue == CloudResponseIssue.DuplicateKey => true,
                    _ => null
                }
            };
            bool uncertain = error.Failure is CloudFailure.Timeout or CloudFailure.Transport ||
                error.Failure == CloudFailure.ConsentRevoked && dispatched != false;
            Finish(uncertain ? AutomaticCloudState.Uncertain : AutomaticCloudState.Failed);
            throw;
        }
        catch (OperationCanceledException)
        {
            operation = operation with { Failure = CloudFailure.Cancelled, Dispatched = true };
            Finish(AutomaticCloudState.Uncertain);
            throw;
        }
        catch
        {
            operation = operation with { Failure = CloudFailure.Transport, Dispatched = true };
            Finish(AutomaticCloudState.Uncertain);
            throw;
        }
        finally
        {
            if (finalAttempt is { } outcome)
            {
                reservation?.Complete(outcome);
                approval.Observe?.Invoke(outcome);
            }
            operations?.Record(operation);
        }

        void Finish(AutomaticCloudState state, AutomaticCloudAnswer? answer = null)
        {
            if (automatic) finalAttempt = new(operation, state, answer, reservation?.Attempt.RequestKey);
        }

        RecognitionResult MakeAutomaticResult(CloudOperation appliedOperation, AutomaticCloudAnswer answer) =>
            new(appliedOperation.Id, plan.Source, answer.Kind, plan.Pages, answer.Fields, warnings, [],
                new(plan.Mode == CloudRecognitionMode.TextAndVision ? RecognitionMode.AutomaticHybrid : RecognitionMode.AutomaticDirectVision,
                    CloudProvider: appliedOperation.Provider == CloudProviderKind.OpenRouter
                        ? RecognitionProvider.OpenRouterVision : RecognitionProvider.CustomProvider), Cloud: appliedOperation, Ambiguous: answer.Ambiguous);
    }

    public static (CloudParserReplay Manual, CloudParserReplay Automatic) ReplayRequisiteResponse(string content,
        IReadOnlyList<int> submittedPages, int pageCount, DocumentPageSelection? original = null, RecognizedKind hint = RecognizedKind.Other)
    {
        if (pageCount is < 1 or > RecognitionLimits.MaxPagesPerFile ||
            submittedPages.Any(page => page < 1 || page > pageCount) || original is not null && original.Pages.Count != pageCount)
            throw new ArgumentException("Количество или номера физических страниц не совпадают с историей.");
        var pages = submittedPages.ToHashSet();
        var originalPages = original?.Pages ?? Enumerable.Range(1, pageCount)
            .Select(page => new RecognizedPage(page, RecognitionProvider.LocalPdfText, [], Unreadable: true)).ToArray();
        return (Replay(() =>
        {
            var parsed = CloudRequisiteSchema.Read(content, pages, pageCount, RecognitionProvider.OpenRouterVision,
                originalPages: originalPages);
            return new(parsed.Kind, parsed.Fields, parsed.Problems, null);
        }), Replay(() =>
        {
            var (answer, problems) = ReadAutomaticResponse(content, pages, originalPages, original, hint);
            return new(answer.Kind, answer.Fields, problems, answer.Ambiguous);
        }));

        static CloudParserReplay Replay(Func<CloudParserReplay> read)
        {
            try { return read(); }
            catch (CloudRequestException error) when (error.Problem is not null)
            { return new(null, [], [error.Problem], null); }
        }
    }

    private static (AutomaticCloudAnswer Answer, IReadOnlyList<CloudResponseProblem> Problems) ReadAutomaticResponse(string content,
        IReadOnlySet<int> selected, IReadOnlyList<RecognizedPage> pages, DocumentPageSelection? original, RecognizedKind hint)
    {
        var parsed = AutomaticRequisiteSchema.Parse(content, selected, pages);
        var problems = parsed.Problems.ToList();
        if (original is null) return (new(parsed.Kind, parsed.Fields, parsed.Ambiguous), problems);
        bool conflictingHeading = parsed.Kind != RecognizedKind.Other && parsed.Kind != hint && original.Assessments
            .Where(page => selected.Contains(page.Page))
            .Any(page => page.Heading == hint && page.Signals.Any(signal => signal.Field == Requisite.Type && signal.Strength == 100 &&
                (parsed.Kind != RecognizedKind.Label || !DocumentPageSelector.IsLabelTitle(signal.Source.Quote))));
        var fields = BindLocalBlocks(parsed.Fields, pages, selected, parsed.Kind, problems, parsed.DateKey, parsed.EndKey);
        if (conflictingHeading)
            problems.Add(new(CloudResponseStage.Evidence, CloudResponseIssue.EvidenceMismatch, "$.type"));
        return (new(parsed.Kind, fields, parsed.Ambiguous || conflictingHeading), problems);
    }

    private static string AutomaticKey(CloudApproval approval, IReadOnlyList<CloudPage> payload)
    {
        var group = approval.Group!;
        var profile = approval.Profile!;
        var identity = new
        {
            Format = 2, approval.Plan.Source.Sha256, profile.Id, profile.Provider, profile.Endpoint, profile.Model, profile.Output,
            profile.MaxOutputTokens, profile.EnableThinking, approval.Route,
            PromptVersion = AutomaticRequisiteSchema.RequestKeyPromptVersion,
            approval.Plan.Mode, group.Kind, group.FirstPage, group.LastPage,
            Pages = payload.Select(page => new { page.Number, Image = Convert.ToHexString(SHA256.HashData(page.Jpeg)), page.Text })
        };
        return Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(identity)));
    }

    public static IReadOnlyList<RecognizedField> VerifySavedFields(IReadOnlyList<RecognizedField> fields,
        DocumentPageSelection original, IReadOnlyList<int> pages, RecognizedKind kind)
    {
        if (fields.FirstOrDefault(field => field.Field == Requisite.Type)?.Value is { } type)
            kind = Enum.GetValues<RecognizedKind>().FirstOrDefault(candidate => RequisiteRules.Label(candidate) == type, kind);
        // Phase 04 stored the result after its local OCR gate.
        var candidates = fields.Select(field => field is { LocalEvidence: null, Verification: Verification.Review,
            State: ValueState.Found or ValueState.Absent or ValueState.NotApplicable, Source: not null, Note:
                "Текст листа недоступен для независимой проверки." or
                "Извлечённый текст противоречит предложенному значению." or
                "Цитата встречается в нескольких фрагментах листа." or
                "Цитата не найдена в извлечённом тексте листа." }
            ? field with { Verification = Verification.FormatValid } : field).ToArray();
        var selected = pages.ToHashSet();
        int typeIndex = Array.FindIndex(candidates, field => field.Field == Requisite.Type);
        if (kind == RecognizedKind.Manual && typeIndex >= 0 && candidates[typeIndex].Source is { } source &&
            AutomaticRequisiteSchema.IsCombinedPassport(source, original.Pages, selected))
        {
            kind = RecognizedKind.Passport;
            candidates[typeIndex] = candidates[typeIndex] with { Value = RequisiteRules.Label(kind), Verification = Verification.FormatValid };
        }
        int number = Array.FindIndex(candidates, field => field.Field == Requisite.Number);
        if (number >= 0)
            candidates[number] = AutomaticRequisiteSchema.RecheckSavedNumber(candidates[number], selected, kind);
        AutomaticRequisiteSchema.RecheckSavedDates(candidates, selected, original.Pages, kind);
        return BindLocalBlocks(candidates, original.Pages, selected, kind, [], "date", "expiration");
    }

    private static IReadOnlyList<RecognizedField> BindLocalBlocks(IReadOnlyList<RecognizedField> fields,
        IReadOnlyList<RecognizedPage> pages, IReadOnlySet<int> selected, RecognizedKind kind,
        List<CloudResponseProblem> problems, string dateKey, string endKey)
    {
        var verified = fields.Select(field =>
        {
            if (field.Field == Requisite.PageCount) return field;
            field = field with { SourceProvider = field.SourceProvider ?? RecognitionProvider.OpenRouterVision };
            if (field.Source is not { } source || source.Page < 1 || source.Page > pages.Count ||
                !selected.Contains(source.Page)) return field;
            if (field is { Verification: Verification.Invalid, Note: AutomaticRequisiteSchema.MissingDateEvidence,
                StructuredDate.Meaning: { } meaning } &&
                AutomaticRequisiteSchema.DifferentDateMeaning(source.Quote, meaning) is { } reason)
                return field with { DateMeaning = meaning, Note = reason };
            var checkedField = AutomaticLocalEvidence.BindLocalBlock(field.LocalEvidence == LocalEvidence.Conflict
                ? field with { Verification = Verification.FormatValid } : field, pages[source.Page - 1], kind);
            return field.LocalEvidence == LocalEvidence.Conflict &&
                checkedField.LocalEvidence is LocalEvidence.NoConfirmation or LocalEvidence.OcrError
                ? field : checkedField;
        }).ToArray();
        int end = Array.FindIndex(verified, field => field.Field == Requisite.Expiration);
        if (end >= 0 && verified[end] is { DependsOnValidFrom: true, Verification: Verification.FormatValid } linked &&
            verified.Any(field => field.Field == Requisite.ValidFrom && field.LocalEvidence == LocalEvidence.Conflict))
            verified[end] = linked with
            {
                Verification = Verification.Review, LocalEvidence = LocalEvidence.Conflict,
                Note = "Окончание связано с началом действия, которое противоречит локальному чтению.",
                Source = linked.Source! with { Block = null },
                StructuredDate = linked.StructuredDate! with { NeedsReview = true }
            };
        foreach (var field in verified.Where(field => field.LocalEvidence == LocalEvidence.Conflict))
        {
            string path = field.Field switch
            {
                Requisite.Type => "$.type_source.quote",
                Requisite.Number => "$.number.quote",
                Requisite.Date => "$." + dateKey + ".quote",
                Requisite.ValidFrom => "$.valid_from.quote",
                Requisite.Expiration => "$." + endKey + ".quote",
                _ => "$"
            };
            problems.Add(new(CloudResponseStage.Evidence, CloudResponseIssue.EvidenceMismatch, path));
        }
        return verified;
    }
}
