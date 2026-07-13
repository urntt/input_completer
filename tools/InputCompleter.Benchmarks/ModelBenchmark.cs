using System.Diagnostics.CodeAnalysis;

namespace InputCompleter.Benchmarks;

internal static class ModelBenchmark
{
    private const double TotalP95MaximumMilliseconds = 2_000d;
    private const long WorkingSetMaximumBytes = 2_684_354_560L;
    private const double IdleCpuMaximumPercent = 1d;

    public static async Task<ModelBenchmarkRun> RunAsync(
        string configurationPath,
        string casesPath,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        ModelBenchmarkConfiguration configuration = await JsonFiles.ReadRequiredAsync<ModelBenchmarkConfiguration>(
            configurationPath,
            cancellationToken).ConfigureAwait(false);
        CaretContextSuite suite = await JsonFiles.ReadRequiredAsync<CaretContextSuite>(
            casesPath,
            cancellationToken).ConfigureAwait(false);
        ModelInputs.ValidateCaretCases(suite);

        IReadOnlyList<CandidateProvenance> candidates = await ModelInputs.ValidateCandidatesAsync(
            configuration,
            configurationPath,
            cancellationToken).ConfigureAwait(false);
        LlamaRuntimeProvenance runtime = await ModelInputs.VerifyRuntimeAsync(cancellationToken).ConfigureAwait(false);
        var parameters = new ModelBenchmarkParameters(
            ContextTokens: 2_048,
            MaximumGeneratedTokens: 24,
            MaximumCompletionCharacters: 64,
            Threads: Math.Min(4, Environment.ProcessorCount),
            Seed: 42,
            Temperature: 0d,
            IdleSampleMilliseconds: 2_000,
            Endpoint: "/completion (streaming)");

        var results = new List<CandidateBenchmarkResult>(candidates.Count);
        foreach (CandidateProvenance candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Console.WriteLine($"正在实测 {candidate.Id} ({candidate.Role})...");
            CandidateBenchmarkResult result = await RunCandidateAsync(
                candidate,
                suite.Cases,
                parameters,
                outputDirectory,
                cancellationToken).ConfigureAwait(false);
            results.Add(result);
            Console.WriteLine($"  total p95={Format(result.Performance.TotalP95Milliseconds)} ms, workset={result.Performance.PeakWorkingSetBytes / 1_073_741_824d:F2} GiB, idle CPU={Format(result.Performance.IdleCpuPercent)}%, {(result.Performance.Passed ? "PASS" : "FAIL")}");
        }

        string runId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..25];
        return new ModelBenchmarkRun(
            SchemaVersion: 1,
            RunId: runId,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Environment: EnvironmentSnapshot.Capture(),
            Runtime: runtime,
            Parameters: parameters,
            CaretCases: suite.Cases,
            Candidates: results);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed model must remain represented in the comparative report.")]
    private static async Task<CandidateBenchmarkResult> RunCandidateAsync(
        CandidateProvenance candidate,
        IReadOnlyList<CaretContextCase> cases,
        ModelBenchmarkParameters parameters,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        var results = new List<ModelCaseResult>(cases.Count);
        double? idleCpuPercent = null;
        long peakWorkingSet = 0;
        string? startupError = null;

        try
        {
            await using LlamaServerSession server = await LlamaServerSession.StartAsync(
                ModelInputs.GetRuntimeExecutablePath(),
                candidate,
                parameters,
                outputDirectory,
                cancellationToken).ConfigureAwait(false);

            _ = await server.CompleteAsync(cases[0], parameters, cancellationToken).ConfigureAwait(false);
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            idleCpuPercent = await server.MeasureIdleCpuPercentAsync(
                parameters.IdleSampleMilliseconds,
                cancellationToken).ConfigureAwait(false);
            peakWorkingSet = server.WorkingSetBytes;

            foreach (CaretContextCase item in cases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ModelCaseResult result = await server.CompleteAsync(item, parameters, cancellationToken).ConfigureAwait(false);
                    peakWorkingSet = Math.Max(peakWorkingSet, result.PeakWorkingSetBytes);
                    results.Add(result);
                }
                catch (LlamaRequestException exception)
                {
                    results.Add(FailedCase(item, exception.Code));
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    results.Add(FailedCase(item, "REQUEST_TIMEOUT"));
                }
                catch (Exception exception)
                {
                    results.Add(FailedCase(item, $"REQUEST_{exception.GetType().Name.ToUpperInvariant()}"));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            startupError = exception.GetType().Name;
            foreach (CaretContextCase item in cases.Where(item => results.All(result => result.CaseId != item.Id)))
            {
                results.Add(FailedCase(item, $"SERVER_{startupError.ToUpperInvariant()}"));
            }
        }

        ModelPerformanceSummary summary = Summarize(results, peakWorkingSet, idleCpuPercent, startupError is not null);
        return new CandidateBenchmarkResult(candidate, summary, results, startupError);
    }

    private static ModelCaseResult FailedCase(CaretContextCase item, string errorCode)
    {
        return new ModelCaseResult(item.Id, item.Language, null, 0d, 0, string.Empty, string.Empty, errorCode);
    }

    private static ModelPerformanceSummary Summarize(
        List<ModelCaseResult> results,
        long peakWorkingSet,
        double? idleCpuPercent,
        bool lifecycleFailed)
    {
        ModelCaseResult[] successful = results.Where(item => item.ErrorCode is null).ToArray();
        double[] firstToken = successful
            .Where(item => item.FirstTokenMilliseconds.HasValue)
            .Select(item => item.FirstTokenMilliseconds!.Value)
            .ToArray();
        double[] total = successful.Select(item => item.TotalMilliseconds).ToArray();
        peakWorkingSet = Math.Max(peakWorkingSet, successful.Select(item => item.PeakWorkingSetBytes).DefaultIfEmpty().Max());
        var gates = new ModelPerformanceGates(
            TotalP95MaximumMilliseconds,
            WorkingSetMaximumBytes,
            IdleCpuMaximumPercent,
            true);
        double? totalP95 = PercentileOrNull(total, 0.95);
        bool passed = !lifecycleFailed
            && successful.Length == results.Count
            && totalP95 is <= TotalP95MaximumMilliseconds
            && peakWorkingSet <= WorkingSetMaximumBytes
            && idleCpuPercent <= IdleCpuMaximumPercent;

        return new ModelPerformanceSummary(
            CaseCount: results.Count,
            SuccessfulCaseCount: successful.Length,
            EmptyCompletionCount: successful.Count(item => item.Completion.Length == 0),
            FirstTokenP50Milliseconds: PercentileOrNull(firstToken, 0.50),
            FirstTokenP95Milliseconds: PercentileOrNull(firstToken, 0.95),
            FirstTokenP99Milliseconds: PercentileOrNull(firstToken, 0.99),
            TotalP50Milliseconds: PercentileOrNull(total, 0.50),
            TotalP95Milliseconds: totalP95,
            TotalP99Milliseconds: PercentileOrNull(total, 0.99),
            PeakWorkingSetBytes: peakWorkingSet,
            IdleCpuPercent: idleCpuPercent,
            Gates: gates,
            Passed: passed);
    }

    private static double? PercentileOrNull(double[] values, double percentile)
    {
        return values.Length == 0 ? null : Statistics.Percentile(values, percentile);
    }

    private static string Format(double? value)
    {
        return value?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) ?? "n/a";
    }
}
