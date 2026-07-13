using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

internal static class TestData
{
    public static ProviderProfileV1 LocalProvider { get; } = new(
        "local",
        "Local model",
        CompletionProviderKind.LocalLlamaCpp,
        new Uri("http://127.0.0.1:8080/"),
        "test-model",
        null,
        true,
        1);

    public static SettingsV1 CreateSettings(int debounceMilliseconds = 0) => new()
    {
        DebounceMilliseconds = debounceMilliseconds,
        SelectedProviderId = LocalProvider.Id,
        ProviderProfiles = [LocalProvider],
    };

    public static TargetDescriptorV1 CreateTarget(
        string processName = "notepad.exe",
        nint windowHandle = 42,
        string controlRuntimeId = "control-1") => new(
        new TargetIdentityV1(windowHandle, 100, processName, controlRuntimeId),
        false,
        false,
        false,
        false,
        false,
        false,
        true);

    public static ContextSnapshotV1 CreateSnapshot(
        long revision,
        TargetDescriptorV1? target = null,
        string prefix = "Hello",
        string suffix = "",
        bool isImeComposing = false,
        int selectionLength = 0) => new(
        revision,
        target ?? CreateTarget(),
        prefix,
        suffix,
        prefix.Length,
        selectionLength,
        new CaretRectangleV1(10, 20, 1, 18),
        isImeComposing,
        DateTimeOffset.UtcNow);

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected test condition was not reached.");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    public static async IAsyncEnumerable<CompletionChunkV1> CompleteWith(
        CompletionRequestV1 request,
        string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new CompletionChunkV1(request.RequestId, request.Revision, text, true);
    }
}

internal sealed class StubContextSource : IContextSource
{
    private readonly Func<CancellationToken, ValueTask<TargetDescriptorV1?>> _getTarget;
    private readonly Func<TargetDescriptorV1, long, CancellationToken, ValueTask<ContextSnapshotV1?>> _capture;
    private int _targetReadCount;
    private int _captureCount;

    public StubContextSource(
        Func<CancellationToken, ValueTask<TargetDescriptorV1?>>? getTarget = null,
        Func<TargetDescriptorV1, long, CancellationToken, ValueTask<ContextSnapshotV1?>>? capture = null)
    {
        _getTarget = getTarget ?? (_ => ValueTask.FromResult<TargetDescriptorV1?>(TestData.CreateTarget()));
        _capture = capture ?? ((target, revision, _) =>
            ValueTask.FromResult<ContextSnapshotV1?>(TestData.CreateSnapshot(revision, target)));
    }

    public int TargetReadCount => Volatile.Read(ref _targetReadCount);

    public int CaptureCount => Volatile.Read(ref _captureCount);

    public ValueTask<TargetDescriptorV1?> GetFocusedTargetAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _targetReadCount);
        return _getTarget(cancellationToken);
    }

    public ValueTask<ContextSnapshotV1?> CaptureAsync(
        TargetDescriptorV1 target,
        long revision,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _captureCount);
        return _capture(target, revision, cancellationToken);
    }
}

internal sealed class StubProvider : ICompletionProvider
{
    private readonly Func<CompletionRequestV1, CancellationToken, IAsyncEnumerable<CompletionChunkV1>> _complete;
    private int _callCount;

    public StubProvider(Func<CompletionRequestV1, CancellationToken, IAsyncEnumerable<CompletionChunkV1>>? complete = null)
    {
        _complete = complete ?? ((request, cancellationToken) =>
            TestData.CompleteWith(request, " world", cancellationToken));
    }

    public int CallCount => Volatile.Read(ref _callCount);

    public ConcurrentQueue<CompletionRequestV1> Requests { get; } = new();

    public IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        Requests.Enqueue(request);
        return _complete(request, cancellationToken);
    }
}

internal sealed class StubOverlay : IOverlayPresenter
{
    private int _showCount;
    private int _hideCount;

    public int ShowCount => Volatile.Read(ref _showCount);

    public int HideCount => Volatile.Read(ref _hideCount);

    public string? VisibleText { get; private set; }

    public ValueTask ShowAsync(
        ContextSnapshotV1 snapshot,
        string completion,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _showCount);
        VisibleText = completion;
        return ValueTask.CompletedTask;
    }

    public ValueTask HideAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _hideCount);
        VisibleText = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class StubInserter : ITextInserter
{
    private readonly Func<ContextSnapshotV1, string, CancellationToken, ValueTask<TextInsertionResultV1>> _insert;
    private int _callCount;

    public StubInserter(
        Func<ContextSnapshotV1, string, CancellationToken, ValueTask<TextInsertionResultV1>>? insert = null)
    {
        _insert = insert ?? ((_, _, _) => ValueTask.FromResult(TextInsertionResultV1.Inserted));
    }

    public int CallCount => Volatile.Read(ref _callCount);

    public string? InsertedText { get; private set; }

    public ValueTask<TextInsertionResultV1> InsertAsync(
        ContextSnapshotV1 snapshot,
        string text,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        InsertedText = text;
        return _insert(snapshot, text, cancellationToken);
    }
}

internal static class CoordinatorFactory
{
    public static CompletionCoordinator Create(
        StubContextSource? contextSource = null,
        StubProvider? provider = null,
        StubOverlay? overlay = null,
        StubInserter? inserter = null,
        ISensitiveTargetPolicy? policy = null,
        SettingsV1? settings = null) => new(
        contextSource ?? new StubContextSource(),
        provider ?? new StubProvider(),
        overlay ?? new StubOverlay(),
        inserter ?? new StubInserter(),
        policy ?? new DefaultSensitiveTargetPolicy(),
        settings ?? TestData.CreateSettings());
}
