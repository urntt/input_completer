using System.Text.Json;
using System.Text.Json.Serialization;

namespace InputCompleter.Benchmarks;

internal static class JsonFiles
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task<T> ReadRequiredAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new BenchmarkInputException($"文件不存在：{Path.GetFullPath(path)}");
        }

        await using FileStream stream = File.OpenRead(path);
        T? value = await JsonSerializer.DeserializeAsync<T>(stream, Options, cancellationToken).ConfigureAwait(false);
        return value ?? throw new BenchmarkInputException($"无法读取 JSON：{Path.GetFullPath(path)}");
    }

    public static async Task WriteAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using FileStream stream = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, value, Options, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal static class OutputPaths
{
    public static string RepositoryRoot { get; } = FindRepositoryRoot();

    public static string CreateTimestampedDirectory(string category)
    {
        string timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return Path.Combine(RepositoryRoot, "artifacts", "benchmarks", $"{category}-{timestamp}");
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "global.json"))
                && File.Exists(Path.Combine(current.FullName, "PLAN.md")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Cannot locate the repository root from the executable directory.");
    }
}

public sealed record EnvironmentSnapshot(
    string OsDescription,
    string RuntimeVersion,
    string ProcessArchitecture,
    int ProcessorCount,
    string MachineName)
{
    public static EnvironmentSnapshot Capture()
    {
        return new EnvironmentSnapshot(
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.ProcessorCount,
            Environment.MachineName);
    }
}

internal static class Statistics
{
    public static double Percentile(double[] samples, double percentile)
    {
        if (samples.Length == 0)
        {
            return double.NaN;
        }

        double[] sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        int rank = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }
}
