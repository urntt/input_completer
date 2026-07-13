using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InputCompleter.Benchmarks;

internal sealed class LlamaServerSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Process process;
    private readonly HttpClient httpClient;
    private readonly Task<string> standardOutput;
    private readonly Task<string> standardError;
    private readonly string logPath;
    private bool disposed;

    private LlamaServerSession(
        Process process,
        HttpClient httpClient,
        Task<string> standardOutput,
        Task<string> standardError,
        string logPath)
    {
        this.process = process;
        this.httpClient = httpClient;
        this.standardOutput = standardOutput;
        this.standardError = standardError;
        this.logPath = logPath;
    }

    public long WorkingSetBytes
    {
        get
        {
            process.Refresh();
            return Math.Max(process.WorkingSet64, process.PeakWorkingSet64);
        }
    }

    public static async Task<LlamaServerSession> StartAsync(
        string executablePath,
        CandidateProvenance candidate,
        ModelBenchmarkParameters parameters,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        int port = NetworkPorts.ReserveLoopbackPort();
        string apiKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
        };
        AddArguments(startInfo, candidate.ResolvedPath, parameters, port, apiKey);

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("llama-server did not start.");
        }

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> standardError = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var handler = new HttpClientHandler { UseProxy = false };
        var httpClient = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/", UriKind.Absolute),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        string logPath = Path.Combine(outputDirectory, $"llama-{candidate.Role}.log");
        var session = new LlamaServerSession(process, httpClient, standardOutput, standardError, logPath);
        try
        {
            await session.WaitUntilReadyAsync(TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<double> MeasureIdleCpuPercentAsync(int milliseconds, CancellationToken cancellationToken)
    {
        process.Refresh();
        TimeSpan cpuBefore = process.TotalProcessorTime;
        long start = Stopwatch.GetTimestamp();
        await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        long stop = Stopwatch.GetTimestamp();
        process.Refresh();
        TimeSpan cpuAfter = process.TotalProcessorTime;

        double wallMilliseconds = (stop - start) * 1_000d / Stopwatch.Frequency;
        double cpuMilliseconds = (cpuAfter - cpuBefore).TotalMilliseconds;
        return cpuMilliseconds / wallMilliseconds / Environment.ProcessorCount * 100d;
    }

    public async Task<ModelCaseResult> CompleteAsync(
        CaretContextCase item,
        ModelBenchmarkParameters parameters,
        CancellationToken cancellationToken)
    {
        string prompt = PromptProfileV1.Build(item);
        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["prompt"] = prompt,
            ["n_predict"] = parameters.MaximumGeneratedTokens,
            ["temperature"] = parameters.Temperature,
            ["seed"] = parameters.Seed,
            ["stream"] = true,
            ["cache_prompt"] = false,
            ["stop"] = new[] { "\n", "\r\n" },
        };
        string requestJson = JsonSerializer.Serialize(payload, RequestJsonOptions);
        using var request = new HttpRequestMessage(HttpMethod.Post, "completion")
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
        };

        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken requestToken = requestTimeout.Token;
        long requestStart = Stopwatch.GetTimestamp();
        long? firstContent = null;
        long peakWorkingSet = WorkingSetBytes;
        var output = new StringBuilder();

        using HttpResponseMessage response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            requestToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new LlamaRequestException($"HTTP_{(int)response.StatusCode}");
        }

        await using Stream responseStream = await response.Content.ReadAsStreamAsync(requestToken).ConfigureAwait(false);
        using var reader = new StreamReader(responseStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: false);
        while (await reader.ReadLineAsync(requestToken).ConfigureAwait(false) is { } line)
        {
            peakWorkingSet = Math.Max(peakWorkingSet, WorkingSetBytes);
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("error", out _))
            {
                throw new LlamaRequestException("STREAM_ERROR");
            }

            if (root.TryGetProperty("content", out JsonElement contentElement)
                && contentElement.ValueKind == JsonValueKind.String)
            {
                string? content = contentElement.GetString();
                if (!string.IsNullOrEmpty(content))
                {
                    firstContent ??= Stopwatch.GetTimestamp();
                    output.Append(content);
                }
            }
        }

        long requestStop = Stopwatch.GetTimestamp();
        peakWorkingSet = Math.Max(peakWorkingSet, WorkingSetBytes);
        double totalMilliseconds = TicksToMilliseconds(requestStop - requestStart);
        double? firstTokenMilliseconds = firstContent is null
            ? null
            : TicksToMilliseconds(firstContent.Value - requestStart);
        string rawOutput = output.ToString();
        string completion = CompletionForReview.Normalize(rawOutput, parameters.MaximumCompletionCharacters);
        return new ModelCaseResult(
            item.Id,
            item.Language,
            firstTokenMilliseconds,
            totalMilliseconds,
            peakWorkingSet,
            rawOutput,
            completion,
            null);
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        httpClient.Dispose();
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The process was already reaped by the operating system.
        }

        string output = await standardOutput.ConfigureAwait(false);
        string error = await standardError.ConfigureAwait(false);
        await File.WriteAllTextAsync(
            logPath,
            output + Environment.NewLine + error,
            Encoding.UTF8).ConfigureAwait(false);
        process.Dispose();
    }

    private async Task WaitUntilReadyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        while (true)
        {
            timeoutSource.Token.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                throw new InvalidOperationException($"llama-server exited during startup with code {process.ExitCode.ToString(CultureInfo.InvariantCulture)}.");
            }

            try
            {
                using HttpResponseMessage response = await httpClient.GetAsync("health", timeoutSource.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // The loopback listener is not ready yet.
            }

            await Task.Delay(250, timeoutSource.Token).ConfigureAwait(false);
        }
    }

    private static void AddArguments(
        ProcessStartInfo startInfo,
        string modelPath,
        ModelBenchmarkParameters parameters,
        int port,
        string apiKey)
    {
        Add("--model", modelPath);
        Add("--host", "127.0.0.1");
        Add("--port", port.ToString(CultureInfo.InvariantCulture));
        Add("--ctx-size", parameters.ContextTokens.ToString(CultureInfo.InvariantCulture));
        Add("--threads", parameters.Threads.ToString(CultureInfo.InvariantCulture));
        Add("--threads-batch", parameters.Threads.ToString(CultureInfo.InvariantCulture));
        Add("--parallel", "1");
        Add("--api-key", apiKey);
        Add("--n-gpu-layers", "0");
        startInfo.ArgumentList.Add("--no-cache-prompt");
        startInfo.ArgumentList.Add("--no-warmup");

        void Add(string name, string value)
        {
            startInfo.ArgumentList.Add(name);
            startInfo.ArgumentList.Add(value);
        }
    }

    private static double TicksToMilliseconds(long ticks)
    {
        return ticks * 1_000d / Stopwatch.Frequency;
    }
}

internal sealed class LlamaRequestException : Exception
{
    public LlamaRequestException(string code)
        : base(code)
    {
        Code = code;
    }

    public string Code { get; }
}

internal static class NetworkPorts
{
    public static int ReserveLoopbackPort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

internal static class PromptProfileV1
{
    public static string Build(CaretContextCase item)
    {
        return $"""
            Complete the text exactly at <caret>. Return only a short insertion, without quotes, labels, Markdown, or a newline. Do not repeat the prefix or suffix.
            Language: {item.Language}
            PREFIX: {item.Prefix}
            <caret>
            SUFFIX: {item.Suffix}
            INSERTION:
            """;
    }
}

internal static class CompletionForReview
{
    public static string Normalize(string rawOutput, int maximumCharacters)
    {
        string normalized = rawOutput.Replace("\r", string.Empty, StringComparison.Ordinal);
        int newline = normalized.IndexOf('\n', StringComparison.Ordinal);
        if (newline >= 0)
        {
            normalized = normalized[..newline];
        }

        normalized = normalized.TrimEnd();
        return normalized.Length <= maximumCharacters ? normalized : normalized[..maximumCharacters];
    }
}
