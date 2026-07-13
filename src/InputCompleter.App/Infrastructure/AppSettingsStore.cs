using System.Text;
using InputCompleter.Core;

namespace InputCompleter.App.Infrastructure;

internal sealed record SettingsLoadResult(SettingsV1 Settings, bool IsFirstRun, string? WarningCode = null);

internal sealed class AppSettingsStore
{
    private readonly string settingsFile;
    private readonly Action<string, Exception> logError;

    public AppSettingsStore(
        string? settingsFile = null,
        Action<string, Exception>? logError = null)
    {
        this.settingsFile = settingsFile ?? AppPaths.SettingsFile;
        this.logError = logError ?? ((eventCode, exception) => RedactingFileLogger.Shared.Error(eventCode, exception));
    }

    public SettingsLoadResult Load()
    {
        ProviderProfileV1 localProvider = CreateDefaultLocalProvider();
        if (!File.Exists(settingsFile))
        {
            return new SettingsLoadResult(SettingsV1.CreateDefault(localProvider), true);
        }

        try
        {
            string json = File.ReadAllText(settingsFile, Encoding.UTF8);
            return new SettingsLoadResult(SettingsJson.DeserializeAndMigrate(json), false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SettingsFormatException or SettingsValidationException)
        {
            logError("settings_load_failed", exception);
            return new SettingsLoadResult(SettingsV1.CreateDefault(localProvider), false, "settings_load_failed");
        }
    }

    public void Save(SettingsV1 settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string json = SettingsJson.Serialize(settings);
        string? settingsDirectory = Path.GetDirectoryName(settingsFile);
        if (!string.IsNullOrEmpty(settingsDirectory))
        {
            Directory.CreateDirectory(settingsDirectory);
        }

        string temporary = string.Concat(settingsFile, ".tmp");
        File.WriteAllText(temporary, json, new UTF8Encoding(false));
        File.Move(temporary, settingsFile, true);
    }

    public static ProviderProfileV1 CreateDefaultLocalProvider() => new(
        "local",
        "Qwen2.5 1.5B (local)",
        CompletionProviderKind.LocalLlamaCpp,
        new Uri("http://127.0.0.1/v1", UriKind.Absolute),
        "Qwen2.5-1.5B-Instruct",
        null,
        true,
        1);
}
