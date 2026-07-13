namespace InputCompleter.Core;

using System.Text.RegularExpressions;

public sealed record SettingsValidationError(string Path, string Code, string Message);

public sealed record SettingsValidationResult(IReadOnlyList<SettingsValidationError> Errors)
{
    public bool IsValid => Errors.Count == 0;

    public void ThrowIfInvalid()
    {
        if (!IsValid)
        {
            throw new SettingsValidationException(Errors);
        }
    }
}

public sealed class SettingsValidationException : Exception
{
    public SettingsValidationException(IReadOnlyList<SettingsValidationError> errors)
        : base(string.Join(Environment.NewLine, errors.Select(error => $"{error.Path}: {error.Message}")))
    {
        Errors = errors;
    }

    public IReadOnlyList<SettingsValidationError> Errors { get; }
}

public static class SettingsValidator
{
    public static SettingsValidationResult Validate(SettingsV1 settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = new List<SettingsValidationError>();

        AddRangeError(errors, settings.SchemaVersion, SettingsV1.CurrentSchemaVersion, SettingsV1.CurrentSchemaVersion, "schemaVersion");
        AddRangeError(errors, settings.DebounceMilliseconds, 0, 5_000, "debounceMilliseconds");
        AddRangeError(errors, settings.MaximumPrefixCharacters, 0, 32_768, "maximumPrefixCharacters");
        AddRangeError(errors, settings.MaximumSuffixCharacters, 0, 4_096, "maximumSuffixCharacters");
        AddRangeError(errors, settings.ModelContextTokens, 256, 131_072, "modelContextTokens");
        AddRangeError(errors, settings.MaximumCompletionTokens, 1, 512, "maximumCompletionTokens");
        AddRangeError(errors, settings.MaximumCompletionCharacters, 1, 4_096, "maximumCompletionCharacters");
        AddRangeError(
            errors,
            settings.OutputSanitizerVersion,
            SettingsV1.CurrentOutputSanitizerVersion,
            SettingsV1.CurrentOutputSanitizerVersion,
            "outputSanitizerVersion");

        if (string.IsNullOrWhiteSpace(settings.GhostTextColor)
            || !Regex.IsMatch(settings.GhostTextColor, "^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant))
        {
            AddError(errors, "ghostTextColor", "color", "Ghost text color must use #RRGGBB format.");
        }

        if (string.IsNullOrWhiteSpace(settings.SelectedProviderId))
        {
            AddError(errors, "selectedProviderId", "required", "A provider must be selected.");
        }

        ValidateExclusions(settings.ExcludedApplications, errors);
        ValidateProviders(settings, errors);

        return new SettingsValidationResult(errors);
    }

    private static void ValidateExclusions(
        IReadOnlyList<string>? exclusions,
        ICollection<SettingsValidationError> errors)
    {
        if (exclusions is null)
        {
            AddError(errors, "excludedApplications", "required", "The exclusion list cannot be null.");
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < exclusions.Count; index++)
        {
            var exclusion = exclusions[index];
            if (string.IsNullOrWhiteSpace(exclusion))
            {
                AddError(errors, $"excludedApplications[{index}]", "required", "Application names cannot be blank.");
                continue;
            }

            var normalized = Path.GetFileNameWithoutExtension(exclusion.Trim());
            if (!seen.Add(normalized))
            {
                AddError(errors, $"excludedApplications[{index}]", "duplicate", "Application exclusions must be unique.");
            }
        }
    }

    private static void ValidateProviders(SettingsV1 settings, ICollection<SettingsValidationError> errors)
    {
        if (settings.ProviderProfiles is null || settings.ProviderProfiles.Count == 0)
        {
            AddError(errors, "providerProfiles", "required", "At least one provider profile is required.");
            return;
        }

        var providerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ProviderProfileV1? selectedProvider = null;

        for (var index = 0; index < settings.ProviderProfiles.Count; index++)
        {
            var provider = settings.ProviderProfiles[index];
            var path = $"providerProfiles[{index}]";

            if (provider is null)
            {
                AddError(errors, path, "required", "Provider profiles cannot contain null entries.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(provider.Id))
            {
                AddError(errors, $"{path}.id", "required", "Provider IDs cannot be blank.");
            }
            else if (!providerIds.Add(provider.Id))
            {
                AddError(errors, $"{path}.id", "duplicate", "Provider IDs must be unique.");
            }

            if (string.Equals(provider.Id, settings.SelectedProviderId, StringComparison.OrdinalIgnoreCase))
            {
                selectedProvider = provider;
            }

            if (string.IsNullOrWhiteSpace(provider.DisplayName))
            {
                AddError(errors, $"{path}.displayName", "required", "Provider display names cannot be blank.");
            }

            if (string.IsNullOrWhiteSpace(provider.Model))
            {
                AddError(errors, $"{path}.model", "required", "Provider model names cannot be blank.");
            }

            if (provider.PromptProfileVersion < 1)
            {
                AddError(errors, $"{path}.promptProfileVersion", "range", "Prompt profile versions must be positive.");
            }

            ValidateEndpoint(provider, path, errors);
        }

        if (selectedProvider is null)
        {
            AddError(errors, "selectedProviderId", "unknown", "The selected provider does not exist.");
        }
        else if (!selectedProvider.Enabled)
        {
            AddError(errors, "selectedProviderId", "disabled", "The selected provider is disabled.");
        }
        else if (!selectedProvider.Endpoint.IsLoopback && !settings.CloudProvidersEnabled)
        {
            AddError(errors, "cloudProvidersEnabled", "consentRequired", "Cloud access must be explicitly enabled.");
        }
    }

    private static void ValidateEndpoint(
        ProviderProfileV1 provider,
        string path,
        ICollection<SettingsValidationError> errors)
    {
        if (provider.Endpoint is null || !provider.Endpoint.IsAbsoluteUri)
        {
            AddError(errors, $"{path}.endpoint", "absoluteUri", "Provider endpoints must be absolute URIs.");
            return;
        }

        if (provider.Endpoint.Scheme is not ("http" or "https"))
        {
            AddError(errors, $"{path}.endpoint", "scheme", "Provider endpoints must use HTTP or HTTPS.");
            return;
        }

        var isLoopback = provider.Endpoint.IsLoopback;
        if (!isLoopback && provider.Endpoint.Scheme != Uri.UriSchemeHttps)
        {
            AddError(errors, $"{path}.endpoint", "httpsRequired", "Non-loopback provider endpoints must use HTTPS.");
        }

        if (provider.Kind == CompletionProviderKind.LocalLlamaCpp && !isLoopback)
        {
            AddError(errors, $"{path}.endpoint", "loopbackRequired", "The built-in provider must use a loopback endpoint.");
        }
    }

    private static void AddRangeError(
        ICollection<SettingsValidationError> errors,
        int value,
        int minimum,
        int maximum,
        string path)
    {
        if (value < minimum || value > maximum)
        {
            AddError(errors, path, "range", $"The value must be between {minimum} and {maximum}.");
        }
    }

    private static void AddError(
        ICollection<SettingsValidationError> errors,
        string path,
        string code,
        string message) => errors.Add(new(path, code, message));
}
