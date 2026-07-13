using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

public sealed class CompletionCoordinatorTests
{
    [Fact]
    public async Task TextInput_TransitionsThroughPipelineAndShowsCandidate()
    {
        var contextSource = new StubContextSource();
        var provider = new StubProvider();
        var overlay = new StubOverlay();
        var statuses = new ConcurrentQueue<CompletionState>();
        await using var coordinator = CoordinatorFactory.Create(contextSource, provider, overlay);
        coordinator.StatusChanged += (_, args) => statuses.Enqueue(args.Status.State);

        var revision = coordinator.NotifyChange(InputChangeKind.TextInput);

        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Visible);

        Assert.Equal(1, revision);
        Assert.Equal(revision, coordinator.VisibleCompletion?.Revision);
        Assert.Equal(" world", coordinator.VisibleCompletion?.Text);
        Assert.Equal(" world", overlay.VisibleText);
        Assert.Equal(1, contextSource.CaptureCount);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(
            [CompletionState.Debouncing, CompletionState.Capturing, CompletionState.Generating, CompletionState.Visible],
            statuses.ToArray());
    }

    [Fact]
    public async Task Debounce_CancelsSupersededRevision()
    {
        var contextSource = new StubContextSource();
        var settings = TestData.CreateSettings(debounceMilliseconds: 100);
        await using var coordinator = CoordinatorFactory.Create(contextSource: contextSource, settings: settings);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        var currentRevision = coordinator.NotifyChange(InputChangeKind.TextInput);

        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Visible);

        Assert.Equal(2, currentRevision);
        Assert.Equal(currentRevision, coordinator.VisibleCompletion?.Revision);
        Assert.Equal(1, contextSource.CaptureCount);
    }

    [Fact]
    public async Task LateProviderResponse_CannotReplaceNewerCandidate()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providerCalls = 0;
        var provider = new StubProvider((request, cancellationToken) =>
            CompleteInControlledOrder(request, Interlocked.Increment(ref providerCalls), firstStarted, releaseFirst, cancellationToken));
        await using var coordinator = CoordinatorFactory.Create(provider: provider);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var latestRevision = coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => provider.CallCount == 2);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion?.Text == " new");

        releaseFirst.TrySetResult();
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(latestRevision, coordinator.VisibleCompletion?.Revision);
        Assert.Equal(" new", coordinator.VisibleCompletion?.Text);
    }

    [Fact]
    public async Task Tab_WithExactUnmodifiedTarget_AcceptsCandidateExactlyOnce()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var candidate = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        var firstDecision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Tab, CompletionKeyModifiers.None, true),
            candidate.Target);
        var repeatedDecision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Tab, CompletionKeyModifiers.None, true),
            candidate.Target);

        Assert.Equal(KeyHandlingDecisionV1.SuppressAcceptedTab, firstDecision);
        Assert.Equal(KeyHandlingDecisionV1.PassThrough, repeatedDecision);
        await TestData.WaitUntilAsync(() => inserter.CallCount == 1);
        Assert.Equal(" world", inserter.InsertedText);
        Assert.Null(coordinator.VisibleCompletion);
    }

    [Fact]
    public async Task Tab_WithModifier_PassesThroughAndInvalidatesCandidate()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var candidate = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        var decision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Tab, CompletionKeyModifiers.Shift, true),
            candidate.Target);

        Assert.Equal(KeyHandlingDecisionV1.PassThrough, decision);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(0, inserter.CallCount);
    }

    [Fact]
    public async Task Tab_WithDifferentTarget_PassesThroughAndDoesNotInsert()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var differentTarget = TestData.CreateTarget(windowHandle: 99).Identity;

        var decision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Tab, CompletionKeyModifiers.None, true),
            differentTarget);

        Assert.Equal(KeyHandlingDecisionV1.PassThrough, decision);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(0, inserter.CallCount);
    }

    [Fact]
    public async Task Escape_WhenVisible_DismissesWithoutInsertion()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var candidate = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        var decision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Escape, CompletionKeyModifiers.None, true),
            candidate.Target);

        Assert.Equal(KeyHandlingDecisionV1.SuppressDismissedEscape, decision);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(0, inserter.CallCount);
    }

    [Fact]
    public async Task Escape_WhenNoCandidate_PassesThrough()
    {
        await using var coordinator = CoordinatorFactory.Create();

        var decision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Escape, CompletionKeyModifiers.None, true),
            TestData.CreateTarget().Identity);

        Assert.Equal(KeyHandlingDecisionV1.PassThrough, decision);
        Assert.Equal(0, coordinator.LatestRevision);
    }

    [Fact]
    public async Task SelfInjectedKey_DoesNotChangeRevision()
    {
        await using var coordinator = CoordinatorFactory.Create();

        var decision = coordinator.HandleKey(
            new KeyEventV1(CompletionKey.Other, CompletionKeyModifiers.None, true, IsSelfInjected: true),
            TestData.CreateTarget().Identity);

        Assert.Equal(KeyHandlingDecisionV1.PassThrough, decision);
        Assert.Equal(0, coordinator.LatestRevision);
    }

    [Fact]
    public async Task ImeComposition_SuppressesProviderRequest()
    {
        var contextSource = new StubContextSource(capture: (target, revision, _) =>
            ValueTask.FromResult<ContextSnapshotV1?>(TestData.CreateSnapshot(revision, target, isImeComposing: true)));
        var provider = new StubProvider();
        var states = new ConcurrentQueue<CompletionState>();
        await using var coordinator = CoordinatorFactory.Create(contextSource, provider);
        coordinator.StatusChanged += (_, args) => states.Enqueue(args.Status.State);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => states.Contains(CompletionState.Capturing));
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);

        Assert.Equal(0, provider.CallCount);
        Assert.Null(coordinator.VisibleCompletion);
    }

    [Fact]
    public async Task Selection_SuppressesProviderRequest()
    {
        var contextSource = new StubContextSource(capture: (target, revision, _) =>
            ValueTask.FromResult<ContextSnapshotV1?>(TestData.CreateSnapshot(revision, target, selectionLength: 3)));
        var provider = new StubProvider();
        var states = new ConcurrentQueue<CompletionState>();
        await using var coordinator = CoordinatorFactory.Create(contextSource, provider);
        coordinator.StatusChanged += (_, args) => states.Enqueue(args.Status.State);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => states.Contains(CompletionState.Capturing));
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task SensitiveTarget_IsRejectedBeforeContentCapture()
    {
        var passwordTarget = TestData.CreateTarget() with { IsPassword = true };
        var contextSource = new StubContextSource(
            getTarget: _ => ValueTask.FromResult<TargetDescriptorV1?>(passwordTarget));
        var provider = new StubProvider();
        await using var coordinator = CoordinatorFactory.Create(contextSource, provider);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.Status.BlockedReason == SensitiveTargetReason.Password);

        Assert.Equal(1, contextSource.TargetReadCount);
        Assert.Equal(0, contextSource.CaptureCount);
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task ProviderFailure_ReturnsToIdleWithRedactedFailureCode()
    {
        var provider = new StubProvider((request, cancellationToken) => ThrowProviderError(request, cancellationToken));
        await using var coordinator = CoordinatorFactory.Create(provider: provider);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.Status.FailureCode is not null);

        Assert.Equal(CompletionState.Idle, coordinator.Status.State);
        Assert.Equal("provider_failed", coordinator.Status.FailureCode);
        Assert.Null(coordinator.VisibleCompletion);
    }

    [Fact]
    public async Task InvalidSnapshot_IsRejectedAtContextBoundary()
    {
        var contextSource = new StubContextSource(capture: (target, revision, _) =>
            ValueTask.FromResult<ContextSnapshotV1?>(TestData.CreateSnapshot(revision, target) with
            {
                TextBeforeCaret = null!,
            }));
        var provider = new StubProvider();
        await using var coordinator = CoordinatorFactory.Create(contextSource, provider);

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.Status.FailureCode is not null);

        Assert.Equal("invalid_context_snapshot", coordinator.Status.FailureCode);
        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task ThrowingStatusObserver_CannotTerminateStateMachine()
    {
        await using var coordinator = CoordinatorFactory.Create();
        coordinator.StatusChanged += (_, _) => throw new InvalidOperationException("Observer failure");

        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);

        Assert.Equal(CompletionState.Visible, coordinator.Status.State);
    }

    [Fact]
    public async Task InsertionFailure_IsReportedWithoutReusingCandidate()
    {
        var inserter = new StubInserter((_, _, _) =>
            ValueTask.FromResult(new TextInsertionResultV1(TextInsertionStatus.AccessDenied, "access_denied")));
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var candidate = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        Assert.True(coordinator.TryAcceptClaimedCandidate(candidate.Revision, candidate.Target, candidate.Text));
        await TestData.WaitUntilAsync(() => coordinator.Status.FailureCode is not null);

        Assert.Equal("access_denied", coordinator.Status.FailureCode);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(1, inserter.CallCount);
    }

    [Fact]
    public async Task AcceptedContextFingerprintSuppressesIdenticalBrowserRegeneration()
    {
        string prefix = "Hello";
        var contextSource = new StubContextSource(capture: (target, revision, _) =>
            ValueTask.FromResult<ContextSnapshotV1?>(TestData.CreateSnapshot(revision, target, prefix)));
        var provider = new StubProvider();
        await using var coordinator = CoordinatorFactory.Create(contextSource: contextSource, provider: provider);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var candidate = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        Assert.True(coordinator.TryAcceptClaimedCandidate(candidate.Revision, candidate.Target, candidate.Text));
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);

        prefix = "Hello world";
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle
            && coordinator.LatestRevision > candidate.Revision + 1);
        Assert.Equal(1, provider.CallCount);
        Assert.Null(coordinator.VisibleCompletion);

        prefix = "Hello world!";
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => provider.CallCount == 2);
    }

    [Fact]
    public async Task AcceptClaim_WithSameRevisionAndTargetButDifferentText_FailsClosed()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var current = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        var accepted = coordinator.TryAcceptClaimedCandidate(
            current.Revision,
            current.Target,
            " superseded text");

        Assert.False(accepted);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(0, inserter.CallCount);
        Assert.True(coordinator.LatestRevision > current.Revision);
    }

    [Fact]
    public async Task DismissClaim_WithSameRevisionAndTargetButDifferentText_FailsClosed()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var current = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        var dismissed = coordinator.TryDismissClaimedCandidate(
            current.Revision,
            current.Target,
            " superseded text");

        Assert.False(dismissed);
        await TestData.WaitUntilAsync(() => coordinator.Status.State == CompletionState.Idle);
        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(0, inserter.CallCount);
    }

    [Fact]
    public async Task AcceptClaim_ConcurrentExactClaims_InsertExactlyOnce()
    {
        var inserter = new StubInserter();
        await using var coordinator = CoordinatorFactory.Create(inserter: inserter);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var current = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);
        using var start = new ManualResetEventSlim(false);

        var first = Task.Run(
            () =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                return coordinator.TryAcceptClaimedCandidate(current.Revision, current.Target, current.Text);
            },
            TestContext.Current.CancellationToken);
        var second = Task.Run(
            () =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                return coordinator.TryAcceptClaimedCandidate(current.Revision, current.Target, current.Text);
            },
            TestContext.Current.CancellationToken);

        start.Set();
        var results = await Task.WhenAll(first, second);
        await TestData.WaitUntilAsync(() => inserter.CallCount == 1);

        Assert.Single(results, result => result);
        Assert.Equal(1, inserter.CallCount);
    }

    [Fact]
    public async Task ClaimedCandidate_NullClaimData_FailsClosedWithoutTouchingCurrentCandidate()
    {
        await using var coordinator = CoordinatorFactory.Create();
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var current = Assert.IsType<VisibleCompletionV1>(coordinator.VisibleCompletion);

        Assert.False(coordinator.TryAcceptClaimedCandidate(current.Revision, null, current.Text));
        Assert.False(coordinator.TryAcceptClaimedCandidate(current.Revision, current.Target, null));
        Assert.False(coordinator.TryDismissClaimedCandidate(current.Revision, null, current.Text));
        Assert.False(coordinator.TryDismissClaimedCandidate(current.Revision, current.Target, null));
        Assert.Equal(current, coordinator.VisibleCompletion);
    }

    [Fact]
    public async Task ApplySettings_InvalidatesCandidateAndUsesNewDebounce()
    {
        await using var coordinator = CoordinatorFactory.Create();
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await TestData.WaitUntilAsync(() => coordinator.VisibleCompletion is not null);
        var settings = TestData.CreateSettings(debounceMilliseconds: 25) with { Enabled = false };

        await coordinator.ApplySettingsAsync(settings, TestContext.Current.CancellationToken);
        coordinator.NotifyChange(InputChangeKind.TextInput);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Null(coordinator.VisibleCompletion);
        Assert.Equal(CompletionState.Idle, coordinator.Status.State);
    }

    private static async IAsyncEnumerable<CompletionChunkV1> CompleteInControlledOrder(
        CompletionRequestV1 request,
        int callNumber,
        TaskCompletionSource firstStarted,
        TaskCompletionSource releaseFirst,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (callNumber == 1)
        {
            firstStarted.TrySetResult();
            await releaseFirst.Task.ConfigureAwait(false);
            yield return new CompletionChunkV1(request.RequestId, request.Revision, " old", true);
            yield break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        yield return new CompletionChunkV1(request.RequestId, request.Revision, " new", true);
    }

    private static async IAsyncEnumerable<CompletionChunkV1> ThrowProviderError(
        CompletionRequestV1 request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Revision > 0)
        {
            throw new InvalidOperationException("Sensitive provider details must not reach coordinator status.");
        }

        yield break;
    }
}
