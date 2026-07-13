namespace InputCompleter.App.Runtime;

internal static class StartupStageRunner
{
    public static async Task RunAsync(
        string phase,
        TimeSpan timeout,
        Func<CancellationToken, Task> operation,
        Action<string> publishPhase,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phase);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(publishPhase);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        publishPhase(phase);
        using CancellationTokenSource stageCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stageCancellation.CancelAfter(timeout);
        try
        {
            await operation(stageCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (
            stageCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Startup stage '{phase}' exceeded {timeout}.", exception);
        }
    }
}
