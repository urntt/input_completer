using System.Diagnostics;
using InputCompleter.WindowsInterop;

namespace InputCompleter.Benchmarks;

internal static class HookBenchmark
{
    private const int WarmupCount = 10_000;
    private const int MinimumMeasuredEventCount = 100_000;
    private const double P99GateMilliseconds = 1.0;

    public static HookBenchmarkReport Run(int eventCount, CancellationToken cancellationToken)
    {
        for (int index = 0; index < WarmupCount; index++)
        {
            _ = KeyboardHookPolicy.EvaluateKeyDown(
                0x41 + (index % 26),
                SyntheticModifiers(index),
                isSelfInjected: false,
                foregroundWindow: (nint)1,
                claim: null,
                nowTickCount64: index);
        }

        var latencyMicroseconds = new double[eventCount];
        var observedSequences = new List<int>(eventCount);
        int swallowedCount = 0;

        for (int sequence = 0; sequence < eventCount; sequence++)
        {
            if ((sequence & 0x3fff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            long start = Stopwatch.GetTimestamp();
            HookDisposition disposition = KeyboardHookPolicy.EvaluateKeyDown(
                0x41 + (sequence % 26),
                SyntheticModifiers(sequence),
                isSelfInjected: false,
                foregroundWindow: (nint)1,
                claim: null,
                nowTickCount64: sequence);
            long end = Stopwatch.GetTimestamp();

            latencyMicroseconds[sequence] = (end - start) * 1_000_000d / Stopwatch.Frequency;
            if (disposition == HookDisposition.PassThrough)
            {
                observedSequences.Add(sequence);
            }
            else
            {
                swallowedCount++;
            }
        }

        SequenceIntegrity integrity = AnalyzeIntegrity(eventCount, observedSequences);
        var latency = new LatencySummary(
            Statistics.Percentile(latencyMicroseconds, 0.50),
            Statistics.Percentile(latencyMicroseconds, 0.95),
            Statistics.Percentile(latencyMicroseconds, 0.99),
            latencyMicroseconds.Max());
        bool passed = eventCount >= MinimumMeasuredEventCount
            && latency.P99Microseconds / 1_000d <= P99GateMilliseconds
            && swallowedCount == 0
            && integrity.MissingCount == 0
            && integrity.DuplicateCount == 0
            && integrity.OutOfOrderCount == 0;

        return new HookBenchmarkReport(
            SchemaVersion: 1,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Environment: EnvironmentSnapshot.Capture(),
            MeasuredEventCount: eventCount,
            WarmupEventCount: WarmupCount,
            TimerFrequency: Stopwatch.Frequency,
            Latency: latency,
            SwallowedCount: swallowedCount,
            MissingCount: integrity.MissingCount,
            DuplicateCount: integrity.DuplicateCount,
            OutOfOrderCount: integrity.OutOfOrderCount,
            Gate: new HookGate(MinimumMeasuredEventCount, P99GateMilliseconds, true, true, true, true),
            Passed: passed);
    }

    private static InputModifiers SyntheticModifiers(int sequence)
    {
        return (sequence % 8) switch
        {
            1 => InputModifiers.Shift,
            2 => InputModifiers.Control,
            3 => InputModifiers.Alt,
            4 => InputModifiers.Windows,
            _ => InputModifiers.None,
        };
    }

    private static SequenceIntegrity AnalyzeIntegrity(int expectedCount, IReadOnlyList<int> observed)
    {
        var seen = new HashSet<int>();
        int duplicateCount = 0;
        int outOfOrderCount = 0;
        int prior = -1;

        foreach (int sequence in observed)
        {
            if (!seen.Add(sequence))
            {
                duplicateCount++;
            }

            if (sequence <= prior)
            {
                outOfOrderCount++;
            }

            prior = sequence;
        }

        int missingCount = Math.Max(0, expectedCount - seen.Count);
        return new SequenceIntegrity(missingCount, duplicateCount, outOfOrderCount);
    }

    private sealed record SequenceIntegrity(int MissingCount, int DuplicateCount, int OutOfOrderCount);
}

public sealed record HookBenchmarkReport(
    int SchemaVersion,
    DateTimeOffset GeneratedAtUtc,
    EnvironmentSnapshot Environment,
    int MeasuredEventCount,
    int WarmupEventCount,
    long TimerFrequency,
    LatencySummary Latency,
    int SwallowedCount,
    int MissingCount,
    int DuplicateCount,
    int OutOfOrderCount,
    HookGate Gate,
    bool Passed);

public sealed record LatencySummary(
    double P50Microseconds,
    double P95Microseconds,
    double P99Microseconds,
    double MaximumMicroseconds);

public sealed record HookGate(
    int MinimumMeasuredEventCount,
    double P99MaximumMilliseconds,
    bool RequireZeroSwallowed,
    bool RequireZeroMissing,
    bool RequireZeroDuplicates,
    bool RequireZeroOutOfOrder);
