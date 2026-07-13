namespace InputCompleter.Core;

public sealed record SettingsV1
{
    public const int CurrentSchemaVersion = 2;
    public const int CurrentOutputSanitizerVersion = 1;
    public const string DefaultGhostTextColor = "#6C7383";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public bool Enabled { get; init; } = true;

    public int DebounceMilliseconds { get; init; } = 350;

    public int MaximumPrefixCharacters { get; init; } = 2048;

    public int MaximumSuffixCharacters { get; init; } = 256;

    public int ModelContextTokens { get; init; } = 2048;

    public int MaximumCompletionTokens { get; init; } = 24;

    public int MaximumCompletionCharacters { get; init; } = 64;

    public string SelectedProviderId { get; init; } = "local";

    public bool CloudProvidersEnabled { get; init; }

    public bool StartWithWindows { get; init; }

    public string GhostTextColor { get; init; } = DefaultGhostTextColor;

    public int OutputSanitizerVersion { get; init; } = CurrentOutputSanitizerVersion;

    public IReadOnlyList<string> ExcludedApplications { get; init; } = [];

    public IReadOnlyList<ProviderProfileV1> ProviderProfiles { get; init; } = [];

    public static SettingsV1 CreateDefault(ProviderProfileV1 localProvider) => new()
    {
        SelectedProviderId = localProvider.Id,
        ProviderProfiles = [localProvider],
    };
}
