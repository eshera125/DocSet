using System.Security.Cryptography;
using DocSet.Application.AI;
using DocSet.Application.Recognition;

namespace DocSet.Desktop.Recognition;

internal static class ProfileVerification
{
    internal const string TaskKind = "docset-profile-sample/v1";

    public static async Task<string> RunAsync(
        CloudProfileStore profiles,
        CloudProfile profile,
        AiAccessSnapshot snapshot,
        Func<CloudRepeatApproval, CancellationToken, Task<bool>> confirmAdditionalCharge,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(snapshot);
        profiles.EnsureModelHasNoSecret(profile);
        if (!profiles.Access.IsCurrent(snapshot, AiPurpose.ProfileVerification) || snapshot.ProfileId != profile.Id ||
            snapshot.Route is not { } route || route.Provider != profile.Provider || route.Model != profile.Model ||
            route.NormalizedEndpoint != DocSet.Infrastructure.Recognition.CloudEndpoints.Validate(profile).AbsoluteUri)
            throw new CloudRequestException(CloudFailure.ConsentRevoked, dispatched: false);

        byte[] sample = CloudProfilesDialog.SampleImage();
        string fingerprint = Convert.ToHexString(SHA256.HashData(sample));
        var request = new AiStructuredRequest(
            Purpose: AiPurpose.ProfileVerification,
            TaskKind: TaskKind,
            InputFingerprint: fingerprint,
            PromptVersion: CloudRequisiteSchema.PromptVersion,
            SystemInstruction: CloudRequisiteSchema.SystemPrompt(RecognizedKind.Passport,
                route.OutputFormat == CloudOutputFormat.JsonObject),
            Images: [new AiInputImage(1, sample, null)],
            OutputSchemaName: "docset_requisites",
            OutputJsonSchema: CloudRequisiteSchema.Schema.GetRawText(),
            ConfirmAdditionalCharge: confirmAdditionalCharge);

        var dispatch = await profiles.Dispatcher.DispatchAsync(snapshot, request, cancellationToken).ConfigureAwait(false);
        if (dispatch.Status is AiDispatchStatus.CancelledBeforeSend or AiDispatchStatus.CancelledDuringSend)
            return "Проверка отменена.";
        if (!dispatch.IsSuccess || dispatch.RawJson is null)
        {
            if (!string.IsNullOrWhiteSpace(dispatch.DiagnosticMessage))
                return dispatch.DiagnosticMessage;
            return dispatch.Failure is { } failure
                ? new CloudRequestException(failure).Message
                : AiAccessSnapshot.DefaultUnavailableDetail(dispatch.UnavailableReason);
        }

        var parsed = CloudRequisiteSchema.Parse(dispatch.RawJson, new HashSet<int> { 1 }, 1,
            RecognitionProvider.CustomProvider);
        return parsed.Kind == RecognizedKind.Passport &&
            parsed.Fields.Any(field => field.Field == Requisite.Number &&
                field.Value?.Contains("TEST-42", StringComparison.Ordinal) == true)
            ? "Модель ответила и прочитала номер образца."
            : "Модель ответила. Сверьте результат на образце.";
    }
}
