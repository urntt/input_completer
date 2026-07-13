using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace InputCompleter.Providers.Workers;

public sealed class LlamaCppWorker : IAsyncDisposable
{
    public const string SupportedLlamaCppBuild = "b9966";

    private static readonly string[] ProtectedArguments =
    [
        "--api-key",
        "--host",
        "--model",
        "--port",
        "-m",
    ];

    private LlamaCppWorkerOptions options;
    private readonly HttpClient healthClient;
    private readonly ILlamaCppProcessLauncher processLauncher;
    private readonly ILoopbackPortAllocator portAllocator;
    private readonly SemaphoreSlim gate = new(1, 1);
    private ILlamaCppProcess? process;
    private LlamaCppWorkerSession? session;
    private bool disposed;

    public LlamaCppWorker(
        LlamaCppWorkerOptions options,
        HttpClient healthClient,
        ILlamaCppProcessLauncher? processLauncher = null,
        ILoopbackPortAllocator? portAllocator = null)
    {
        this.options = ValidateOptions(options ?? throw new ArgumentNullException(nameof(options)));
        this.healthClient = healthClient ?? throw new ArgumentNullException(nameof(healthClient));
        this.processLauncher = processLauncher ?? new LlamaCppProcessLauncher();
        this.portAllocator = portAllocator ?? new LoopbackPortAllocator();
    }

    public LlamaCppWorkerSession? CurrentSession => session;

    public async Task<LlamaCppWorkerSession> StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<LlamaCppWorkerSession> RestartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
            return await StartCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ReconfigureAsync(
        LlamaCppWorkerOptions newOptions,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        LlamaCppWorkerOptions validated = ValidateOptions(
            newOptions ?? throw new ArgumentNullException(nameof(newOptions)));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (OptionsEqual(options, validated))
            {
                return;
            }

            bool restart = process is { HasExited: false };
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
            options = validated;
            if (restart)
            {
                await StartCoreAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return process is { HasExited: false } && session is not null &&
                await IsHealthyCoreAsync(session, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
            gate.Dispose();
        }
    }

    private async Task<LlamaCppWorkerSession> StartCoreAsync(CancellationToken cancellationToken)
    {
        if (process is { HasExited: false } && session is not null &&
            await IsHealthyCoreAsync(session, cancellationToken).ConfigureAwait(false))
        {
            return session;
        }

        await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        var port = options.Port == 0 ? portAllocator.Allocate() : options.Port;
        var apiKey = CreateApiKey();
        var endpoint = new Uri($"http://127.0.0.1:{port}/", UriKind.Absolute);
        var startInfo = CreateStartInfo(port, apiKey);

        process = processLauncher.Start(startInfo);
        session = new LlamaCppWorkerSession(endpoint, apiKey, process.Id);
        try
        {
            await WaitForHealthyAsync(session, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private ProcessStartInfo CreateStartInfo(int port, string apiKey)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = options.ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(options.ExecutablePath)),
        };

        foreach (var argument in options.AdditionalArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(options.ModelPath);
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--api-key");
        startInfo.ArgumentList.Add(apiKey);
        startInfo.ArgumentList.Add("--ctx-size");
        startInfo.ArgumentList.Add(options.ContextSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--n-predict");
        startInfo.ArgumentList.Add(options.MaximumTokens.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--parallel");
        startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("--no-webui");
        if (options.Threads > 0)
        {
            startInfo.ArgumentList.Add("--threads");
            startInfo.ArgumentList.Add(options.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return startInfo;
    }

    private async Task WaitForHealthyAsync(LlamaCppWorkerSession workerSession, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + options.StartupTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process is null || process.HasExited)
            {
                var exitCode = process?.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
                throw new ProviderException($"llama.cpp exited during startup with code {exitCode}.");
            }

            if (await IsHealthyCoreAsync(workerSession, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(options.HealthPollInterval, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"llama.cpp was not healthy within {options.StartupTimeout}.");
    }

    private async Task<bool> IsHealthyCoreAsync(LlamaCppWorkerSession workerSession, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(workerSession.Endpoint, "health"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", workerSession.ApiKey);

        try
        {
            using var response = await healthClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        var oldProcess = process;
        process = null;
        session = null;
        if (oldProcess is null)
        {
            return;
        }

        oldProcess.Kill();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.ShutdownTimeout);
        try
        {
            await oldProcess.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Closing the Job Object below is the final termination guarantee.
        }
        finally
        {
            await oldProcess.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string CreateApiKey()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static bool OptionsEqual(LlamaCppWorkerOptions left, LlamaCppWorkerOptions right) =>
        string.Equals(left.ExecutablePath, right.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.ModelPath, right.ModelPath, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port &&
        left.ContextSize == right.ContextSize &&
        left.MaximumTokens == right.MaximumTokens &&
        left.Threads == right.Threads &&
        left.StartupTimeout == right.StartupTimeout &&
        left.ShutdownTimeout == right.ShutdownTimeout &&
        left.HealthPollInterval == right.HealthPollInterval &&
        left.AdditionalArguments.SequenceEqual(right.AdditionalArguments, StringComparer.Ordinal);

    private static LlamaCppWorkerOptions ValidateOptions(LlamaCppWorkerOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ModelPath);
        if (options.Port is < 0 or > 65535 ||
            options.ContextSize <= 0 ||
            options.MaximumTokens <= 0 ||
            options.Threads < 0 ||
            options.StartupTimeout <= TimeSpan.Zero ||
            options.ShutdownTimeout <= TimeSpan.Zero ||
            options.HealthPollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "llama.cpp worker options contain an invalid numeric value.");
        }

        foreach (var argument in options.AdditionalArguments)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(argument);
            if (ProtectedArguments.Any(protectedArgument =>
                    string.Equals(argument, protectedArgument, StringComparison.Ordinal) ||
                    argument.StartsWith(string.Concat(protectedArgument, "="), StringComparison.Ordinal)))
            {
                throw new ArgumentException($"Additional llama.cpp argument '{argument}' would override a protected worker setting.", nameof(options));
            }
        }

        return options;
    }
}
