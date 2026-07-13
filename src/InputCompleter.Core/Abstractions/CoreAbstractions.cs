namespace InputCompleter.Core;

public interface IContextSource
{
    ValueTask<TargetDescriptorV1?> GetFocusedTargetAsync(CancellationToken cancellationToken);

    ValueTask<ContextSnapshotV1?> CaptureAsync(
        TargetDescriptorV1 target,
        long revision,
        CancellationToken cancellationToken);
}

public interface ICompletionProvider
{
    IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        CancellationToken cancellationToken);
}

public interface IOverlayPresenter
{
    ValueTask ShowAsync(
        ContextSnapshotV1 snapshot,
        string completion,
        CancellationToken cancellationToken);

    ValueTask HideAsync(CancellationToken cancellationToken);
}

public enum TextInsertionStatus
{
    Inserted,
    TargetChanged,
    AccessDenied,
    Failed,
}

public sealed record TextInsertionResultV1(TextInsertionStatus Status, string? ErrorCode = null)
{
    public static TextInsertionResultV1 Inserted { get; } = new(TextInsertionStatus.Inserted);
}

public interface ITextInserter
{
    ValueTask<TextInsertionResultV1> InsertAsync(
        ContextSnapshotV1 snapshot,
        string text,
        CancellationToken cancellationToken);
}

public interface ISensitiveTargetPolicy
{
    SensitiveTargetDecisionV1 Evaluate(TargetDescriptorV1 target, SettingsV1 settings);
}
