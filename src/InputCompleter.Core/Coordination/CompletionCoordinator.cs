using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading.Channels;

namespace InputCompleter.Core;

public sealed class CompletionCoordinator : IAsyncDisposable
{
    private readonly IContextSource _contextSource;
    private readonly ICompletionProvider _completionProvider;
    private readonly IOverlayPresenter _overlayPresenter;
    private readonly ITextInserter _textInserter;
    private readonly ISensitiveTargetPolicy _sensitiveTargetPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<CoordinatorCommand> _commands;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly object _operationGate = new();
    private readonly Task _eventLoop;

    private SettingsV1 _settings;
    private CancellationTokenSource? _operationCancellation;
    private CompletionCoordinatorStatusV1 _status = new(CompletionState.Idle, 0);
    private CandidateLease? _visibleCandidate;
    private RecentAcceptance? _recentAcceptance;
    private long _latestRevision;
    private int _disposed;

    public CompletionCoordinator(
        IContextSource contextSource,
        ICompletionProvider completionProvider,
        IOverlayPresenter overlayPresenter,
        ITextInserter textInserter,
        ISensitiveTargetPolicy sensitiveTargetPolicy,
        SettingsV1 settings,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(contextSource);
        ArgumentNullException.ThrowIfNull(completionProvider);
        ArgumentNullException.ThrowIfNull(overlayPresenter);
        ArgumentNullException.ThrowIfNull(textInserter);
        ArgumentNullException.ThrowIfNull(sensitiveTargetPolicy);
        ArgumentNullException.ThrowIfNull(settings);
        SettingsValidator.Validate(settings).ThrowIfInvalid();

        _contextSource = contextSource;
        _completionProvider = completionProvider;
        _overlayPresenter = overlayPresenter;
        _textInserter = textInserter;
        _sensitiveTargetPolicy = sensitiveTargetPolicy;
        _settings = settings;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _commands = Channel.CreateUnbounded<CoordinatorCommand>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _eventLoop = Task.Run(RunEventLoopAsync);
    }

    public event EventHandler<CompletionCoordinatorStatusChangedEventArgs>? StatusChanged;

    public long LatestRevision => Interlocked.Read(ref _latestRevision);

    public CompletionCoordinatorStatusV1 Status => Volatile.Read(ref _status);

    public VisibleCompletionV1? VisibleCompletion => Volatile.Read(ref _visibleCandidate)?.PublicValue;

    public long NotifyChange(InputChangeKind changeKind)
    {
        ThrowIfDisposed();

        var revision = Interlocked.Increment(ref _latestRevision);
        InvalidateVisibleCandidate();
        CancelCurrentOperation();
        var shouldComplete = changeKind == InputChangeKind.TextInput;
        ObjectDisposedException.ThrowIf(
            !_commands.Writer.TryWrite(new InputChangedCommand(revision, changeKind, shouldComplete)),
            this);

        return revision;
    }

    public KeyHandlingDecisionV1 HandleKey(KeyEventV1 keyEvent, TargetIdentityV1? currentTarget)
    {
        ThrowIfDisposed();

        if (!keyEvent.IsKeyDown || keyEvent.IsSelfInjected)
        {
            return KeyHandlingDecisionV1.PassThrough;
        }

        if (keyEvent.Key == CompletionKey.Tab)
        {
            var candidate = Volatile.Read(ref _visibleCandidate);
            if (keyEvent.Modifiers == CompletionKeyModifiers.None &&
                currentTarget is not null &&
                candidate is not null &&
                TryAcceptClaimedCandidate(
                    candidate.PublicValue.Revision,
                    currentTarget,
                    candidate.PublicValue.Text))
            {
                return KeyHandlingDecisionV1.SuppressAcceptedTab;
            }

            if (Status.State is CompletionState.Visible or CompletionState.Accepting &&
                Volatile.Read(ref _visibleCandidate) is null)
            {
                return KeyHandlingDecisionV1.PassThrough;
            }

            InvalidateWithoutCompletion(InputChangeKind.Caret);
            return KeyHandlingDecisionV1.PassThrough;
        }

        if (keyEvent.Key == CompletionKey.Escape)
        {
            var candidate = Volatile.Read(ref _visibleCandidate);
            if (candidate is not null &&
                TryDismissClaimedCandidate(
                    candidate.PublicValue.Revision,
                    candidate.PublicValue.Target,
                    candidate.PublicValue.Text))
            {
                return KeyHandlingDecisionV1.SuppressDismissedEscape;
            }

            if (Status.State is CompletionState.Visible or CompletionState.Accepting &&
                Volatile.Read(ref _visibleCandidate) is null)
            {
                return KeyHandlingDecisionV1.PassThrough;
            }

            CancelPendingWorkWithoutCompletion();
            return KeyHandlingDecisionV1.PassThrough;
        }

        if (keyEvent.Modifiers == CompletionKeyModifiers.None || keyEvent.Modifiers == CompletionKeyModifiers.Shift)
        {
            NotifyChange(InputChangeKind.TextInput);
        }
        else
        {
            InvalidateWithoutCompletion(InputChangeKind.Caret);
        }

        return KeyHandlingDecisionV1.PassThrough;
    }

    public bool TryAcceptClaimedCandidate(
        long revision,
        TargetIdentityV1? claimedTarget,
        string? claimedText)
    {
        return TryQueueClaimedCandidateAcceptance(
            revision,
            claimedTarget,
            claimedText,
            completion: null,
            cancellationToken: CancellationToken.None);
    }

    public bool TryBeginAcceptClaimedCandidate(
        long revision,
        TargetIdentityV1? claimedTarget,
        string? claimedText,
        out Task<TextInsertionResultV1> completion,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<TextInsertionResultV1> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        completion = cancellationToken.CanBeCanceled
            ? source.Task.WaitAsync(cancellationToken)
            : source.Task;

        return TryQueueClaimedCandidateAcceptance(
            revision,
            claimedTarget,
            claimedText,
            source,
            cancellationToken);
    }

    private bool TryQueueClaimedCandidateAcceptance(
        long revision,
        TargetIdentityV1? claimedTarget,
        string? claimedText,
        TaskCompletionSource<TextInsertionResultV1>? completion,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        var candidate = Volatile.Read(ref _visibleCandidate);
        if (candidate is null ||
            claimedTarget is null ||
            claimedText is null ||
            candidate.Revision != revision ||
            candidate.Revision != LatestRevision ||
            !candidate.Snapshot.Target.Identity.Matches(claimedTarget))
        {
            completion?.TrySetResult(new TextInsertionResultV1(
                TextInsertionStatus.TargetChanged,
                "candidate-claim-mismatch"));
            return false;
        }

        if (!string.Equals(candidate.Completion, claimedText, StringComparison.Ordinal))
        {
            InvalidateMismatchedClaim(candidate);
            completion?.TrySetResult(new TextInsertionResultV1(
                TextInsertionStatus.TargetChanged,
                "candidate-text-changed"));
            return false;
        }

        if (Interlocked.CompareExchange(
                ref candidate.ClaimState,
                CandidateLease.Accepted,
                CandidateLease.Available) != CandidateLease.Available)
        {
            completion?.TrySetResult(new TextInsertionResultV1(
                TextInsertionStatus.TargetChanged,
                "candidate-already-claimed"));
            return false;
        }

        Interlocked.CompareExchange(ref _visibleCandidate, null, candidate);
        bool queued = _commands.Writer.TryWrite(new AcceptCandidateCommand(
            candidate,
            claimedTarget,
            completion,
            cancellationToken));
        if (!queued)
        {
            completion?.TrySetResult(new TextInsertionResultV1(
                TextInsertionStatus.Failed,
                "accept-queue-closed"));
        }

        return queued;
    }

    public bool TryDismissClaimedCandidate(
        long revision,
        TargetIdentityV1? claimedTarget,
        string? claimedText)
    {
        ThrowIfDisposed();

        var candidate = Volatile.Read(ref _visibleCandidate);
        if (candidate is null ||
            claimedTarget is null ||
            claimedText is null ||
            candidate.Revision != revision ||
            candidate.Revision != LatestRevision ||
            !candidate.Snapshot.Target.Identity.Matches(claimedTarget))
        {
            return false;
        }

        if (!string.Equals(candidate.Completion, claimedText, StringComparison.Ordinal))
        {
            InvalidateMismatchedClaim(candidate);
            return false;
        }

        if (Interlocked.CompareExchange(
                ref candidate.ClaimState,
                CandidateLease.Dismissed,
                CandidateLease.Available) != CandidateLease.Available)
        {
            return false;
        }

        Interlocked.CompareExchange(ref _visibleCandidate, null, candidate);
        var invalidatingRevision = Interlocked.Increment(ref _latestRevision);
        CancelCurrentOperation();
        return _commands.Writer.TryWrite(new DismissCandidateCommand(candidate, invalidatingRevision));
    }

    private void InvalidateMismatchedClaim(CandidateLease candidate)
    {
        if (Interlocked.CompareExchange(
                ref candidate.ClaimState,
                CandidateLease.Invalidated,
                CandidateLease.Available) != CandidateLease.Available)
        {
            return;
        }

        Interlocked.CompareExchange(ref _visibleCandidate, null, candidate);
        var invalidatingRevision = Interlocked.Increment(ref _latestRevision);
        CancelCurrentOperation();
        _commands.Writer.TryWrite(new DismissCandidateCommand(candidate, invalidatingRevision));
    }

    public async ValueTask ApplySettingsAsync(SettingsV1 settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();
        SettingsValidator.Validate(settings).ThrowIfInvalid();

        var revision = Interlocked.Increment(ref _latestRevision);
        InvalidateVisibleCandidate();
        CancelCurrentOperation();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ObjectDisposedException.ThrowIf(
            !_commands.Writer.TryWrite(new ApplySettingsCommand(settings, revision, completion)),
            this);

        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        InvalidateVisibleCandidate();
        CancelCurrentOperation();
        _commands.Writer.TryComplete();
        _lifetimeCancellation.Cancel();

        try
        {
            await _eventLoop.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
        }

        await HideOverlayIgnoringFailureAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_operationGate)
        {
            _operationCancellation?.Dispose();
            _operationCancellation = null;
        }

        _lifetimeCancellation.Dispose();
    }

    private async Task RunEventLoopAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync(_lifetimeCancellation.Token).ConfigureAwait(false))
        {
            switch (command)
            {
                case InputChangedCommand inputChanged:
                    await HandleInputChangedAsync(inputChanged).ConfigureAwait(false);
                    break;
                case DebounceElapsedCommand debounceElapsed:
                    HandleDebounceElapsed(debounceElapsed);
                    break;
                case CaptureCompletedCommand captureCompleted:
                    HandleCaptureCompleted(captureCompleted);
                    break;
                case CaptureBlockedCommand captureBlocked:
                    HandleCaptureBlocked(captureBlocked);
                    break;
                case GenerationCompletedCommand generationCompleted:
                    await HandleGenerationCompletedAsync(generationCompleted).ConfigureAwait(false);
                    break;
                case PipelineFailedCommand pipelineFailed:
                    await HandlePipelineFailedAsync(pipelineFailed).ConfigureAwait(false);
                    break;
                case AcceptCandidateCommand acceptCandidate:
                    await HandleAcceptCandidateAsync(acceptCandidate).ConfigureAwait(false);
                    break;
                case DismissCandidateCommand dismissCandidate:
                    await HandleDismissCandidateAsync(dismissCandidate).ConfigureAwait(false);
                    break;
                case ApplySettingsCommand applySettings:
                    await HandleApplySettingsAsync(applySettings).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task HandleInputChangedAsync(InputChangedCommand command)
    {
        if (command.Revision != LatestRevision)
        {
            return;
        }

        await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
        if (!command.ShouldComplete || !_settings.Enabled)
        {
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.Revision));
            return;
        }

        var cancellationToken = BeginOperation();
        SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Debouncing, command.Revision));
        _ = RunDebounceAsync(command.Revision, _settings.DebounceMilliseconds, cancellationToken);
    }

    private void HandleDebounceElapsed(DebounceElapsedCommand command)
    {
        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            return;
        }

        SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Capturing, command.Revision));
        var settings = _settings;
        _ = Task.Run(
            () => RunCaptureAsync(command.Revision, settings, command.CancellationToken),
            command.CancellationToken);
    }

    private void HandleCaptureCompleted(CaptureCompletedCommand command)
    {
        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            return;
        }

        var snapshot = command.Snapshot;
        if (snapshot is null || snapshot.IsImeComposing || snapshot.SelectionLength != 0)
        {
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.Revision));
            return;
        }

        if (_recentAcceptance is { } recent
            && recent.Target.Matches(snapshot.Target.Identity)
            && string.Equals(recent.TextBeforeCaret, snapshot.TextBeforeCaret, StringComparison.Ordinal)
            && string.Equals(recent.TextAfterCaret, snapshot.TextAfterCaret, StringComparison.Ordinal))
        {
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.Revision));
            return;
        }

        _recentAcceptance = null;

        var limitedSnapshot = snapshot.LimitContext(
            command.Settings.MaximumPrefixCharacters,
            command.Settings.MaximumSuffixCharacters);
        var profile = command.Settings.ProviderProfiles.First(
            item => string.Equals(item.Id, command.Settings.SelectedProviderId, StringComparison.OrdinalIgnoreCase));
        var request = new CompletionRequestV1(
            Guid.NewGuid(),
            command.Revision,
            limitedSnapshot,
            profile,
            command.Settings.ModelContextTokens,
            command.Settings.MaximumCompletionTokens,
            command.Settings.MaximumCompletionCharacters,
            profile.PromptProfileVersion);

        SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Generating, command.Revision));
        _ = Task.Run(
            () => RunGenerationAsync(request, command.CancellationToken),
            command.CancellationToken);
    }

    private void HandleCaptureBlocked(CaptureBlockedCommand command)
    {
        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            return;
        }

        SetStatus(new CompletionCoordinatorStatusV1(
            CompletionState.Idle,
            command.Revision,
            command.Decision.Reason));
    }

    private async Task HandleGenerationCompletedAsync(GenerationCompletedCommand command)
    {
        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            return;
        }

        if (command.Completion is null)
        {
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.Revision));
            return;
        }

        try
        {
            await _overlayPresenter.ShowAsync(
                command.Snapshot,
                command.Completion,
                command.CancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (command.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            SetStatus(new CompletionCoordinatorStatusV1(
                CompletionState.Idle,
                command.Revision,
                FailureCode: "overlay_failed"));
            return;
        }

        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
            return;
        }

        var candidate = new CandidateLease(command.Snapshot, command.Completion, _timeProvider.GetUtcNow());
        Volatile.Write(ref _visibleCandidate, candidate);
        SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Visible, command.Revision));
    }

    private async Task HandlePipelineFailedAsync(PipelineFailedCommand command)
    {
        if (!IsCurrent(command.Revision, command.CancellationToken))
        {
            return;
        }

        InvalidateVisibleCandidate();
        await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
        SetStatus(new CompletionCoordinatorStatusV1(
            CompletionState.Idle,
            command.Revision,
            FailureCode: command.FailureCode));
    }

    private async Task HandleAcceptCandidateAsync(AcceptCandidateCommand command)
    {
        TextInsertionResultV1 result;
        if (command.Candidate.Revision != LatestRevision ||
            !command.Candidate.Snapshot.Target.Identity.Matches(command.CurrentTarget))
        {
            await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
            result = new TextInsertionResultV1(TextInsertionStatus.TargetChanged, "candidate-invalidated");
            command.Completion?.TrySetResult(result);
            return;
        }

        SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Accepting, command.Candidate.Revision));
        await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);

        using CancellationTokenSource acceptanceCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            command.CancellationToken,
            GetCurrentOperationToken(),
            _lifetimeCancellation.Token);
        try
        {
            result = await _textInserter.InsertAsync(
                command.Candidate.Snapshot,
                command.Candidate.Completion,
                acceptanceCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (acceptanceCancellation.IsCancellationRequested)
        {
            result = new TextInsertionResultV1(TextInsertionStatus.Failed, "accept-cancelled");
        }
        catch (Exception)
        {
            result = new TextInsertionResultV1(TextInsertionStatus.Failed, "insert_exception");
        }

        if (command.Candidate.Revision == LatestRevision)
        {
            var completedRevision = command.Candidate.Revision + 1;
            Interlocked.CompareExchange(ref _latestRevision, completedRevision, command.Candidate.Revision);
            SetStatus(result.Status == TextInsertionStatus.Inserted
                ? new CompletionCoordinatorStatusV1(CompletionState.Idle, LatestRevision)
                : new CompletionCoordinatorStatusV1(
                    CompletionState.Idle,
                    LatestRevision,
                    FailureCode: result.ErrorCode ?? "insert_failed"));
        }

        if (result.Status == TextInsertionStatus.Inserted)
        {
            _recentAcceptance = new RecentAcceptance(
                command.Candidate.Snapshot.Target.Identity,
                string.Concat(
                    command.Candidate.Snapshot.TextBeforeCaret,
                    command.Candidate.Completion),
                command.Candidate.Snapshot.TextAfterCaret);
        }

        command.Completion?.TrySetResult(result);
    }

    private async Task HandleDismissCandidateAsync(DismissCandidateCommand command)
    {
        await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
        if (command.InvalidatingRevision == LatestRevision)
        {
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.InvalidatingRevision));
        }
    }

    private async Task HandleApplySettingsAsync(ApplySettingsCommand command)
    {
        try
        {
            _settings = command.Settings;
            await HideOverlayIgnoringFailureAsync(_lifetimeCancellation.Token).ConfigureAwait(false);
            SetStatus(new CompletionCoordinatorStatusV1(CompletionState.Idle, command.Revision));
            command.Completion.TrySetResult();
        }
        catch (Exception exception)
        {
            command.Completion.TrySetException(exception);
        }
    }

    private async Task RunDebounceAsync(long revision, int debounceMilliseconds, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(
                TimeSpan.FromMilliseconds(debounceMilliseconds),
                _timeProvider,
                cancellationToken).ConfigureAwait(false);
            _commands.Writer.TryWrite(new DebounceElapsedCommand(revision, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunCaptureAsync(long revision, SettingsV1 settings, CancellationToken cancellationToken)
    {
        try
        {
            var target = await _contextSource.GetFocusedTargetAsync(cancellationToken).ConfigureAwait(false);
            if (target is null)
            {
                _commands.Writer.TryWrite(new CaptureCompletedCommand(revision, null, settings, cancellationToken));
                return;
            }

            var decision = _sensitiveTargetPolicy.Evaluate(target, settings);
            if (!decision.IsAllowed)
            {
                _commands.Writer.TryWrite(new CaptureBlockedCommand(revision, decision, cancellationToken));
                return;
            }

            var snapshot = await _contextSource.CaptureAsync(target, revision, cancellationToken).ConfigureAwait(false);
            if (snapshot is not null && !IsValidSnapshot(snapshot, target, revision))
            {
                _commands.Writer.TryWrite(new PipelineFailedCommand(
                    revision,
                    "invalid_context_snapshot",
                    cancellationToken));
                return;
            }

            _commands.Writer.TryWrite(new CaptureCompletedCommand(revision, snapshot, settings, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            _commands.Writer.TryWrite(new PipelineFailedCommand(revision, "context_capture_failed", cancellationToken));
        }
    }

    private async Task RunGenerationAsync(CompletionRequestV1 request, CancellationToken cancellationToken)
    {
        try
        {
            var builder = new StringBuilder();
            var hardLimit = checked(
                request.Context.TextBeforeCaret.Length +
                (request.MaxCharacters * 4) +
                1024);

            await foreach (var chunk in _completionProvider
                               .CompleteAsync(request, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                if (chunk is null || chunk.RequestId != request.RequestId || chunk.Revision != request.Revision)
                {
                    throw new InvalidDataException("The provider returned a chunk for a different request.");
                }

                if (chunk.Delta is null)
                {
                    throw new InvalidDataException("The provider returned a null completion delta.");
                }

                builder.Append(chunk.Delta);
                if (builder.Length > hardLimit)
                {
                    throw new InvalidDataException("The provider response exceeded the bounded completion buffer.");
                }

                if (chunk.IsFinal)
                {
                    break;
                }
            }

            var sanitized = CompletionSanitizer.Sanitize(builder.ToString(), request.Context, request.MaxCharacters);
            _commands.Writer.TryWrite(new GenerationCompletedCommand(
                request.Revision,
                request.Context,
                sanitized.IsAccepted ? sanitized.Text : null,
                cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (InvalidDataException)
        {
            _commands.Writer.TryWrite(new PipelineFailedCommand(request.Revision, "invalid_provider_response", cancellationToken));
        }
        catch (Exception)
        {
            _commands.Writer.TryWrite(new PipelineFailedCommand(request.Revision, "provider_failed", cancellationToken));
        }
    }

    private void InvalidateWithoutCompletion(InputChangeKind changeKind)
    {
        var revision = Interlocked.Increment(ref _latestRevision);
        InvalidateVisibleCandidate();
        CancelCurrentOperation();
        _commands.Writer.TryWrite(new InputChangedCommand(revision, changeKind, false));
    }

    private void CancelPendingWorkWithoutCompletion()
    {
        var status = Status;
        if (status.State is CompletionState.Idle)
        {
            return;
        }

        InvalidateWithoutCompletion(InputChangeKind.Caret);
    }

    private CancellationToken BeginOperation()
    {
        lock (_operationGate)
        {
            _operationCancellation?.Cancel();
            _operationCancellation?.Dispose();
            _operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
            return _operationCancellation.Token;
        }
    }

    private void CancelCurrentOperation()
    {
        lock (_operationGate)
        {
            _operationCancellation?.Cancel();
        }
    }

    private CancellationToken GetCurrentOperationToken()
    {
        lock (_operationGate)
        {
            return _operationCancellation?.Token ?? _lifetimeCancellation.Token;
        }
    }

    private bool IsCurrent(long revision, CancellationToken cancellationToken) =>
        revision == LatestRevision && !cancellationToken.IsCancellationRequested && !_lifetimeCancellation.IsCancellationRequested;

    private static bool IsValidSnapshot(ContextSnapshotV1 snapshot, TargetDescriptorV1 target, long revision) =>
        snapshot.Revision == revision &&
        snapshot.Target is not null &&
        snapshot.Target.Identity is not null &&
        target.Identity is not null &&
        snapshot.Target.Identity.Matches(target.Identity) &&
        snapshot.TextBeforeCaret is not null &&
        snapshot.TextAfterCaret is not null &&
        snapshot.SelectionStart >= 0 &&
        snapshot.SelectionLength >= 0 &&
        snapshot.Caret is not null &&
        double.IsFinite(snapshot.Caret.X) &&
        double.IsFinite(snapshot.Caret.Y) &&
        double.IsFinite(snapshot.Caret.Width) &&
        double.IsFinite(snapshot.Caret.Height) &&
        snapshot.Caret.Width >= 0 &&
        snapshot.Caret.Height >= 0;

    private void InvalidateVisibleCandidate()
    {
        var candidate = Interlocked.Exchange(ref _visibleCandidate, null);
        if (candidate is not null)
        {
            Interlocked.CompareExchange(ref candidate.ClaimState, CandidateLease.Invalidated, CandidateLease.Available);
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "An observer must not terminate the coordinator state machine.")]
    private void SetStatus(CompletionCoordinatorStatusV1 status)
    {
        Volatile.Write(ref _status, status);
        var handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        var eventArgs = new CompletionCoordinatorStatusChangedEventArgs(status);
        foreach (EventHandler<CompletionCoordinatorStatusChangedEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch (Exception)
            {
            }
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Overlay cleanup is best-effort and must not terminate the coordinator.")]
    private async ValueTask HideOverlayIgnoringFailureAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _overlayPresenter.HideAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private abstract record CoordinatorCommand;

    private sealed record InputChangedCommand(long Revision, InputChangeKind ChangeKind, bool ShouldComplete) : CoordinatorCommand;

    private sealed record DebounceElapsedCommand(long Revision, CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record RecentAcceptance(
        TargetIdentityV1 Target,
        string TextBeforeCaret,
        string TextAfterCaret);

    private sealed record CaptureCompletedCommand(
        long Revision,
        ContextSnapshotV1? Snapshot,
        SettingsV1 Settings,
        CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record CaptureBlockedCommand(
        long Revision,
        SensitiveTargetDecisionV1 Decision,
        CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record GenerationCompletedCommand(
        long Revision,
        ContextSnapshotV1 Snapshot,
        string? Completion,
        CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record PipelineFailedCommand(
        long Revision,
        string FailureCode,
        CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record AcceptCandidateCommand(
        CandidateLease Candidate,
        TargetIdentityV1 CurrentTarget,
        TaskCompletionSource<TextInsertionResultV1>? Completion,
        CancellationToken CancellationToken) : CoordinatorCommand;

    private sealed record DismissCandidateCommand(CandidateLease Candidate, long InvalidatingRevision) : CoordinatorCommand;

    private sealed record ApplySettingsCommand(
        SettingsV1 Settings,
        long Revision,
        TaskCompletionSource Completion) : CoordinatorCommand;

    private sealed class CandidateLease
    {
        public const int Available = 0;
        public const int Accepted = 1;
        public const int Dismissed = 2;
        public const int Invalidated = 3;

        public CandidateLease(ContextSnapshotV1 snapshot, string completion, DateTimeOffset createdAt)
        {
            Snapshot = snapshot;
            Completion = completion;
            PublicValue = new VisibleCompletionV1(snapshot.Revision, snapshot.Target.Identity, completion, createdAt);
        }

        public ContextSnapshotV1 Snapshot { get; }

        public string Completion { get; }

        public long Revision => Snapshot.Revision;

        public VisibleCompletionV1 PublicValue { get; }

        public int ClaimState;
    }
}
