using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DocSet.Application.AI;
using DocSet.Application.Library;
using DocSet.Domain.Library;

namespace DocSet.Application.Recognition;

public sealed class AutomaticMaterialRecognition(DocumentPageSelector selector, CloudRecognition cloud)
{
    public Task<DocumentPageSelection> PrepareAsync(string path, CancellationToken cancellationToken) =>
        selector.PrepareAsync(path, cancellationToken);

    public Task<AutomaticRecognitionEntry> ReadPreparedAsync(AttachedMaterialDocument attachment, DocumentPageSelection plan,
        AiAccessSnapshot snapshot, IAiAccess access, CancellationToken cancellationToken, DocumentPageGroup? group,
        IAutomaticAttemptStore attempts, bool retry, Action<AutomaticRecognitionEntry> record, Guid? budgetGroupId = null,
        CloudRepeatApproval? repeatApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null,
        Guid? jobId = null, bool cachedOnly = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(access);
        CloudProfile? profile = snapshot.Allows(AiPurpose.MaterialRecognition)
            ? CloudRecognition.ToCloudProfile(snapshot)
            : null;
        return ReadPreparedAsync(
            attachment,
            plan,
            profile,
            () => access.IsCurrent(snapshot, AiPurpose.MaterialRecognition),
            cancellationToken,
            group,
            attempts,
            retry,
            record,
            budgetGroupId: budgetGroupId,
            financialApproval: null,
            confirmAdditionalCharge: confirmAdditionalCharge,
            authorizedBatchMaximum: null,
            jobId: jobId,
            cachedOnly: cachedOnly,
            explicitOriginalConsent: false,
            repeatApproval: repeatApproval,
            policyRevision: snapshot.PolicyRevision);
    }

    public async Task<AutomaticRecognitionEntry> ReadPreparedAsync(AttachedMaterialDocument attachment, DocumentPageSelection plan,
        CloudProfile? profile, Func<bool> hasConsent, CancellationToken cancellationToken, DocumentPageGroup? group,
        IAutomaticAttemptStore attempts, bool retry, Action<AutomaticRecognitionEntry> record, Guid? budgetGroupId = null,
        CloudFinancialApproval? financialApproval = null,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>>? confirmAdditionalCharge = null, decimal? authorizedBatchMaximum = null,
        Guid? jobId = null, bool cachedOnly = false, bool explicitOriginalConsent = false,
        CloudRepeatApproval? repeatApproval = null, Guid? policyRevision = null)
    {
        if (!string.Equals(plan.Source.Sha256, attachment.Baseline.FileHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("SHA-256 оригинала изменился после прикрепления.");
        group ??= plan.Groups.Count == 1 ? plan.Groups[0] : null;
        var reasons = group?.SelectionReasons ?? plan.Groups.SelectMany(item => item.SelectionReasons)
            .ToDictionary(reason => reason.Key, reason => reason.Value);
        var selected = reasons.Keys.Order().ToArray();
        var local = LocalCandidates(plan, group);
        bool oneDocument = HasSingleCardScope(plan, group);
        string? restriction = plan.CloudRestriction(group, profile?.MaxPages ?? CloudProfile.PageLimit);
        var localId = Guid.NewGuid();
        AutomaticCloudAttempt? observed = null;
        if (restriction is not null)
            return Entry(AutomaticRecognitionStatus.Review, restriction, local, false);

        if (profile is null) return Complete(group!.Kind, local, oneDocument);
        if (!hasConsent())
        {
            var result = Complete(group!.Kind, local, oneDocument);
            return result with { Detail = "Облачное согласие изменилось. Выполнен локальный анализ. " + result.Detail };
        }

        try
        {
            var result = await cloud.ReadAutomaticAsync(plan, profile, hasConsent, cancellationToken, group, attempts, retry,
                attempt =>
                {
                    observed = attempt;
                    if (attempt.State == AutomaticCloudState.Pending)
                        record(Entry(AutomaticRecognitionStatus.Pending, "Попытка зарезервирована.", local, oneDocument));
                    else if (attempt.Answer is { } answer)
                        record(Complete(answer.Kind, answer.Fields, oneDocument && !answer.Ambiguous));
                }, budgetGroupId, financialApproval, confirmAdditionalCharge, authorizedBatchMaximum, cachedOnly,
                explicitOriginalConsent, repeatApproval, policyRevision).ConfigureAwait(false);
            return Complete(result.Kind, result.Fields, oneDocument && !result.Ambiguous);
        }
        catch (CloudRequestException error) when (cachedOnly && error.Failure == CloudFailure.UnknownPrice)
        {
            return Complete(group!.Kind, local, oneDocument);
        }
        catch (CloudRequestException error)
        {
            var status = observed?.State is AutomaticCloudState.Uncertain or AutomaticCloudState.Pending
                ? AutomaticRecognitionStatus.Uncertain : AutomaticRecognitionStatus.Error;
            var detail = status == AutomaticRecognitionStatus.Uncertain
                ? "Исход запроса неизвестен или обработка продолжается. Результат можно проверить в истории."
                : "Ошибка обработки. " + (observed?.Operation.Failure is { } failure
                    ? new CloudRequestException(failure, responseIssue: observed.Operation.ResponseIssue).Message : error.Message);
            if (status == AutomaticRecognitionStatus.Error &&
                (observed?.Operation.Problems?.FirstOrDefault() ?? error.Problem) is { } problem)
                detail += $" {problem.Stage} · {problem.Code} · {problem.Path}.";
            return Entry(status, detail, local, status == AutomaticRecognitionStatus.Uncertain && oneDocument);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            bool reserved = observed is not null;
            return Entry(reserved ? AutomaticRecognitionStatus.Uncertain : AutomaticRecognitionStatus.Cancelled,
                reserved ? "Обработка отменена после резервирования. Исход облачного запроса неизвестен." : "Распознавание отменено.",
                local, reserved && oneDocument);
        }

        AutomaticRecognitionEntry Complete(RecognizedKind kind, IReadOnlyList<RecognizedField> fields, bool mayApply)
        {
            string reviewReason = !oneDocument ? "Реквизиты нельзя отнести к одному экземпляру для этой карточки." :
                !mayApply && observed?.Operation.Problems?.Any(problem => problem is
                    { Stage: CloudResponseStage.Evidence, Code: CloudResponseIssue.EvidenceMismatch, Path: "$.type" }) == true
                    ? "Заголовок PDF указывает тип, отличный от предложенного моделью." :
                !mayApply ? "Ответ не подтверждает тип или однозначность экземпляра." :
                "На проверке. Откройте историю для сверки реквизитов.";
            var entry = Entry(AutomaticRecognitionStatus.Partial, "", fields, mayApply);
            return Evaluate(entry, kind, plan, reviewReason);
        }

        AutomaticRecognitionEntry Entry(AutomaticRecognitionStatus status, string detail, IReadOnlyList<RecognizedField> fields, bool mayApply) =>
            new(observed is { } attempt ? ResultId(attempt.Operation.Id) : localId,
                attachment.Document.Id, attachment.MaterialId, attachment.Version,
                plan.Source.Sha256, observed?.Operation.At ?? DateTimeOffset.UtcNow, status, detail, fields, selected,
                observed?.Operation, LocalFields: local, SelectionReasons: reasons, Group: group, MayApplyFields: mayApply,
                RequestKey: observed?.RequestKey, Groups: plan.Groups, JobId: jobId, ObjectId: attachment.ObjectId);

        Guid ResultId(Guid attemptId)
        {
            byte[] target = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = "docset-automatic-result/1", attemptId, jobId, attachment.ObjectId, attachment.MaterialId,
                DocumentId = attachment.Document.Id, attachment.Version, plan.Source.Sha256
            });
            return new Guid(SHA256.HashData(target).AsSpan(0, 16));
        }
    }

    public static AutomaticRecognitionEntry Evaluate(AutomaticRecognitionEntry entry, RecognizedKind kind,
        DocumentPageSelection plan, string reviewReason = "На проверке. Откройте историю для сверки реквизитов.")
    {
        bool registration = RegistrationNumberParser.IsRegistration(kind);
        string? missing = MaterialDocumentCompleteness.MissingReason(RequisiteRules.Label(kind), Usable(Requisite.Number)?.Value,
            new(Usable(Requisite.Date)?.StructuredDate, Usable(Requisite.ValidFrom)?.StructuredDate,
                Usable(Requisite.Expiration)?.StructuredDate));
        bool fullGroup = entry.Group is { } group && entry.Pages.Count == group.LastPage - group.FirstPage + 1;
        bool independentReview = !entry.MayApplyFields || !fullGroup && plan.IncompleteSearch || Usable(Requisite.Type) is null ||
            entry.Fields.Any(field => field.LocalEvidence is LocalEvidence.NoConfirmation or LocalEvidence.OcrError or LocalEvidence.Conflict) ||
            entry.Fields.Any(field => NeedsReview(field) && (!registration ||
                field.Field is not (Requisite.Number or Requisite.Date or Requisite.ValidFrom or Requisite.Expiration)));
        bool review = independentReview || entry.Fields.Any(NeedsReview);
        bool complete = registration ? missing is null : Usable(Requisite.Number) is not null && Usable(Requisite.Date) is not null;
        var status = review ? AutomaticRecognitionStatus.Review : complete
            ? AutomaticRecognitionStatus.Recognized : AutomaticRecognitionStatus.Partial;
        string detail = independentReview ? string.Join(" ", new[] { reviewReason, missing }.OfType<string>()) :
            missing ?? (review ? reviewReason : complete ? "Реквизиты распознаны." : "Распознана часть реквизитов.");
        return entry with { Status = status, Detail = detail, IndependentReview = independentReview };

        RecognizedField? Usable(Requisite key) => entry.Fields.FirstOrDefault(field => field.Field == key &&
            field.Verification == Verification.FormatValid);
        static bool NeedsReview(RecognizedField field) => field.Verification == Verification.Invalid ||
            field.Verification == Verification.Review && field.State is ValueState.Found or ValueState.Unreadable;
    }

    public static bool HasSingleCardScope(DocumentPageSelection plan, DocumentPageGroup? group) =>
        group is not null && plan.Groups.Count == 1 && !plan.PossibleOverlappingDocuments &&
        plan.Assessments.All(page => page.Readable || page.Appendix || group.SelectedPages.Contains(page.Page));

    public static IReadOnlyList<RecognizedField> LocalCandidates(DocumentPageSelection plan, DocumentPageGroup? group)
    {
        var count = new RecognizedField(Requisite.PageCount, plan.Pages.Count.ToString(CultureInfo.InvariantCulture),
            ValueState.Found, Verification.FormatValid, Note: "Количество листов определено локально.");
        if (group is null)
            return [count, .. plan.Assessments.SelectMany(page => page.Signals).Select(signal =>
                new RecognizedField(signal.Field, null, ValueState.NotFound, Verification.Review, signal.Source, signal.Reason))];
        var pages = group.SelectedPages.Where(page => page >= 1 && page <= plan.Pages.Count)
            .Select(page => plan.Pages[page - 1]).ToArray();
        var type = plan.Assessments.Where(page => group.SelectedPages.Contains(page.Page) && page.Heading == group.Kind)
            .SelectMany(page => page.Signals).FirstOrDefault(signal => signal.Field == Requisite.Type && signal.Strength == 100);
        var local = new List<RecognizedField> { count };
        if (type is not null && group.Kind != RecognizedKind.Other)
            local.Add(new(Requisite.Type, RequisiteRules.Label(group.Kind), ValueState.Found, Verification.FormatValid, type.Source,
                SourceProvider: plan.Pages[type.Source.Page - 1].Provider));
        foreach (var field in new RequisiteRules().Extract(group.Kind, pages)
                     .Where(field => field.Field is not (Requisite.Type or Requisite.PageCount) &&
                         (field.State == ValueState.Found || field.NumberCandidates is { Count: > 0 })))
        {
            bool safeNumber = type is not null && field.Field == Requisite.Number && RegistrationNumberParser.IsRegistration(group.Kind) &&
                field.Verification == Verification.FormatValid && field.Source is { } source &&
                field.NumberCandidates is { Count: > 0 } candidates && candidates.All(candidate => candidate.Normalized == field.Value) &&
                !RegistrationNumberParser.IsOtherNumber(source.Quote) &&
                pages.Any(page => page.Number == source.Page && page.Provider == RecognitionProvider.LocalPdfText);
            local.Add(field with { Verification = safeNumber ? Verification.FormatValid : Verification.Review,
                SourceProvider = field.Source is { } origin ? plan.Pages[origin.Page - 1].Provider : null });
        }
        return local;
    }
}
