using System.Text;
using System.Text.Json;

namespace InputCompleter.App.Infrastructure;

internal sealed class RedactingFileLogger
{
    private const long MaximumLogBytes = 2 * 1024 * 1024;
    private readonly object gate = new();

    public static RedactingFileLogger Shared { get; } = new();

    public void Info(string eventCode, IReadOnlyDictionary<string, object?>? properties = null) =>
        Write("info", eventCode, null, properties);

    public void Error(
        string eventCode,
        Exception exception,
        IReadOnlyDictionary<string, object?>? properties = null) =>
        Write("error", eventCode, exception.GetType().Name, properties);

    public static string GetLogPath(DateTimeOffset? date = null) => Path.Combine(
        AppPaths.LogsDirectory,
        $"input-completer-{(date ?? DateTimeOffset.Now):yyyyMMdd}.jsonl");

    internal static IReadOnlyDictionary<string, object?>? RedactProperties(
        IReadOnlyDictionary<string, object?>? properties) => properties?.ToDictionary(
            static pair => pair.Key,
            static pair => IsSensitivePropertyName(pair.Key) ? "[redacted]" : pair.Value);

    private void Write(
        string level,
        string eventCode,
        string? errorType,
        IReadOnlyDictionary<string, object?>? properties)
    {
        IReadOnlyDictionary<string, object?>? safeProperties = RedactProperties(properties);
        var entry = new
        {
            timestamp = DateTimeOffset.UtcNow,
            level,
            eventCode,
            errorType,
            properties = safeProperties,
        };

        lock (gate)
        {
            try
            {
                AppPaths.EnsureCreated();
                string path = GetLogPath();
                if (File.Exists(path) && new FileInfo(path).Length > MaximumLogBytes)
                {
                    File.Move(path, string.Concat(path, ".1"), true);
                }

                File.AppendAllText(path, string.Concat(JsonSerializer.Serialize(entry), Environment.NewLine), new UTF8Encoding(false));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Logging must never break global input handling.
            }
        }
    }

    private static bool IsSensitivePropertyName(string name) =>
        name.Contains("text", StringComparison.OrdinalIgnoreCase)
        || name.Contains("prompt", StringComparison.OrdinalIgnoreCase)
        || name.Contains("key", StringComparison.OrdinalIgnoreCase);
}
