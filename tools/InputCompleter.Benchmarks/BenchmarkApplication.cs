using System.Globalization;

namespace InputCompleter.Benchmarks;

internal static class BenchmarkApplication
{
    private const int MinimumHookEventCount = 100_000;

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        CliArguments cli = CliArguments.Parse(args);
        if (cli.Command is "help" or "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        return cli.Command switch
        {
            "hook" => await RunHookAsync(cli, cancellationToken).ConfigureAwait(false),
            "models" => await RunModelsAsync(cli, cancellationToken).ConfigureAwait(false),
            "report" => await RunReportAsync(cli, cancellationToken).ConfigureAwait(false),
            _ => throw new BenchmarkInputException($"未知命令“{cli.Command}”。使用 help 查看用法。"),
        };
    }

    private static async Task<int> RunHookAsync(CliArguments cli, CancellationToken cancellationToken)
    {
        int eventCount = cli.GetInt32("events", MinimumHookEventCount);
        if (eventCount < MinimumHookEventCount)
        {
            throw new BenchmarkInputException($"Hook 评测至少需要 {MinimumHookEventCount.ToString("N0", CultureInfo.InvariantCulture)} 个事件。");
        }

        string outputDirectory = cli.GetOptional("output") ?? OutputPaths.CreateTimestampedDirectory("hook");
        Directory.CreateDirectory(outputDirectory);

        HookBenchmarkReport report = HookBenchmark.Run(eventCount, cancellationToken);
        string reportPath = Path.Combine(outputDirectory, "hook-report.json");
        await JsonFiles.WriteAsync(reportPath, report, cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"Hook p50/p95/p99: {report.Latency.P50Microseconds:F3} / {report.Latency.P95Microseconds:F3} / {report.Latency.P99Microseconds:F3} µs");
        Console.WriteLine($"吞键/缺失/重复/乱序: {report.SwallowedCount} / {report.MissingCount} / {report.DuplicateCount} / {report.OutOfOrderCount}");
        Console.WriteLine($"门槛: {(report.Passed ? "PASS" : "FAIL")}；报告: {Path.GetFullPath(reportPath)}");
        return report.Passed ? 0 : 2;
    }

    private static async Task<int> RunModelsAsync(CliArguments cli, CancellationToken cancellationToken)
    {
        string configPath = cli.GetRequired("config");
        string casesPath = cli.GetOptional("cases") ?? Path.Combine(OutputPaths.RepositoryRoot, "benchmarks", "caret-contexts.v1.json");
        string outputDirectory = cli.GetOptional("output") ?? OutputPaths.CreateTimestampedDirectory("models");
        Directory.CreateDirectory(outputDirectory);

        ModelBenchmarkRun run = await ModelBenchmark.RunAsync(
            configPath,
            casesPath,
            outputDirectory,
            cancellationToken).ConfigureAwait(false);

        await ModelArtifacts.WriteAsync(run, outputDirectory, cancellationToken).ConfigureAwait(false);
        SelectionReport selection = SelectionEngine.Create(run, ratings: null);
        await JsonFiles.WriteAsync(Path.Combine(outputDirectory, "report.json"), selection, cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"三模型实测完成；匿名盲评表: {Path.GetFullPath(Path.Combine(outputDirectory, "blind-review.csv"))}");
        Console.WriteLine($"评分尚未回填，当前结论: {selection.DecisionCode}；机器报告: {Path.GetFullPath(Path.Combine(outputDirectory, "report.json"))}");
        return run.Candidates.All(candidate => candidate.Performance.Passed) ? 0 : 2;
    }

    private static async Task<int> RunReportAsync(CliArguments cli, CancellationToken cancellationToken)
    {
        string runDirectory = Path.GetFullPath(cli.GetRequired("run"));
        string ratingsPath = cli.GetRequired("ratings");
        ModelBenchmarkRun run = await JsonFiles.ReadRequiredAsync<ModelBenchmarkRun>(
            Path.Combine(runDirectory, "model-results.json"),
            cancellationToken).ConfigureAwait(false);
        BlindKey blindKey = await JsonFiles.ReadRequiredAsync<BlindKey>(
            Path.Combine(runDirectory, "blind-key.json"),
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(run.RunId, blindKey.RunId, StringComparison.Ordinal))
        {
            throw new BenchmarkInputException("model-results.json 与 blind-key.json 的 runId 不匹配。");
        }
        IReadOnlyList<BlindRating> ratings = await BlindReview.ReadRatingsAsync(
            ratingsPath,
            blindKey,
            cancellationToken).ConfigureAwait(false);

        SelectionReport report = SelectionEngine.Create(run, ratings);
        string reportPath = Path.Combine(runDirectory, "report.json");
        await JsonFiles.WriteAsync(reportPath, report, cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"评分状态: {report.RatingStatus}；结论: {report.DecisionCode}");
        Console.WriteLine($"报告: {Path.GetFullPath(reportPath)}");
        return report.FinalDecision && report.SelectedCandidateId is not null ? 0 : 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            Input Completer 可复现评测工具

              hook   [--events 100000] [--output DIR]
              models --config FILE [--cases FILE] [--output DIR]
              report --run DIR --ratings FILE

            models 配置必须提供三个 GGUF 的仓库、immutable revision、文件名、长度、SHA-256 和本地路径。
            """);
    }
}

internal sealed class BenchmarkInputException : Exception
{
    public BenchmarkInputException(string message)
        : base(message)
    {
    }
}
