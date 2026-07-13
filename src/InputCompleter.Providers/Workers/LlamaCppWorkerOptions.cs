namespace InputCompleter.Providers.Workers;

public sealed record LlamaCppWorkerOptions(string ExecutablePath, string ModelPath)
{
    public int Port { get; init; }

    public int ContextSize { get; init; } = 2048;

    public int MaximumTokens { get; init; } = 24;

    public int Threads { get; init; }

    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan HealthPollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    public IReadOnlyList<string> AdditionalArguments { get; init; } = [];
}

public sealed class LlamaCppWorkerSession
{
    public LlamaCppWorkerSession(Uri endpoint, string apiKey, int processId)
    {
        Endpoint = endpoint;
        ApiKey = apiKey;
        ProcessId = processId;
    }

    public Uri Endpoint { get; }

    public string ApiKey { get; }

    public int ProcessId { get; }

    public override string ToString() => $"llama.cpp process {ProcessId} at {Endpoint}";
}
