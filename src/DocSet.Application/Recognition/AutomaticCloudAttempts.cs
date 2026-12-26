namespace DocSet.Application.Recognition;

public enum AutomaticCloudState { Pending, Succeeded, Failed, Uncertain }

public sealed record AutomaticCloudAnswer(RecognizedKind Kind, IReadOnlyList<RecognizedField> Fields, bool Ambiguous);

public sealed record AutomaticCloudAttempt(CloudOperation Operation, AutomaticCloudState State,
    AutomaticCloudAnswer? Answer = null, string? RequestKey = null);

public interface IAutomaticAttemptStore
{
    AutomaticCloudAttempt? ReadAutomaticAttempt(string key);
    IAutomaticAttemptLease Reserve(string key, CloudOperation operation, bool retry);
}

public interface IAutomaticAttemptLease : IDisposable
{
    AutomaticCloudAttempt Attempt { get; }
    bool OwnsReservation { get; }
    void Complete(AutomaticCloudAttempt outcome);
}
