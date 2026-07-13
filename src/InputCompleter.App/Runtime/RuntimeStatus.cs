namespace InputCompleter.App.Runtime;

internal enum RuntimeHealth
{
    Ready,
    Degraded,
    Error,
}

internal sealed record RuntimeStatus(
    bool Enabled,
    RuntimeHealth Health,
    string State,
    string? DetailCode = null,
    string? StartupPhase = null,
    double? ProgressPercent = null,
    DateTimeOffset? PhaseStartedAt = null)
{
    public static RuntimeStatus Starting(bool enabled) => new(enabled, RuntimeHealth.Degraded, "starting");

    public static RuntimeStatus Ready(bool enabled, string state = "idle") => new(enabled, RuntimeHealth.Ready, state);

    public static RuntimeStatus Error(string detailCode) => new(true, RuntimeHealth.Error, "error", detailCode);

    public static RuntimeStatus StartingPhase(bool enabled, string phase, double? progressPercent = null) =>
        new(enabled, RuntimeHealth.Degraded, "starting", null, phase, progressPercent, DateTimeOffset.UtcNow);
}

internal sealed record ModelOperationProgress(double Percent, string Message);
