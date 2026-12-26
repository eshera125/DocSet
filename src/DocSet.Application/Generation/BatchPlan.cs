using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts.Aosr;

namespace DocSet.Application.Generation;

public enum BatchIssueLevel { Error, Warning, Information }

public enum BatchReleaseMode { ReadyOnly, DraftsAllowed, RequireAllReady, DraftOnly }

public enum ReleaseIntent { Draft, Final, HistoricalRevision }

public enum KitSection { Schemes, Protocols, Materials, Other, Design }

public sealed record BatchIssue(BatchIssueLevel Level, string Code, string Message, Guid? DocumentId = null, string? Context = null);

public sealed record BatchActPlan(Guid ActId, Guid? InputVersionId, string Number, string WorkTitle,
    AosrPreflight? Preflight, IReadOnlyList<BatchIssue> Issues)
{
    internal string? InputFingerprint { get; init; }
    internal ActReleaseRevision? ReleaseRevision { get; init; }
    public ReleaseIntent Intent { get; init; } = ReleaseIntent.Final;
    public Guid? LatestHistoricalInputId { get; init; }
    public bool HasUnpublishedChanges { get; init; }
    public IReadOnlyList<CommandDiagnostic> ValidationDiagnostics { get; init; } = [];
    public IReadOnlyList<KitSection> SectionOrder { get; init; } = [];
    public bool CanDraft => Preflight is not null && Issues.All(i => i.Level != BatchIssueLevel.Error || !IsDraftBlocker(i.Code));
    public bool IsReady => Preflight is not null && Preflight.CanGenerate &&
        Issues.All(i => i.Level != BatchIssueLevel.Error) &&
        ValidationDiagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
    public bool CanRelease(BatchReleaseMode mode) =>
        mode is BatchReleaseMode.DraftsAllowed or BatchReleaseMode.DraftOnly ? CanDraft : IsReady;

    public static bool IsDraftBlocker(string code) => code is
        "act.ineligible" or
        "act.cancelled" or
        "act.type.unsupported" or
        "act.object.mismatch" or
        "input.unavailable" or
        "template.docx_invalid" or
        "template.registry_invalid" or
        "template.registry_unavailable" or
        "template.historical_unavailable";

    public string Title => ActFileNames.Base("АОСР", Number);
}

public sealed record BatchPlan(IReadOnlyList<BatchActPlan> Acts, bool IncludeDesign);
