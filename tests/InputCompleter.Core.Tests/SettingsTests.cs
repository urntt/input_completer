using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void Validate_AcceptsDefaultLocalConfiguration()
    {
        var result = SettingsValidator.Validate(TestData.CreateSettings());

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_RejectsRemoteHttpEndpoint()
    {
        var remote = TestData.LocalProvider with
        {
            Kind = CompletionProviderKind.OpenAiCompatible,
            Endpoint = new Uri("http://api.example.com/"),
        };
        var settings = TestData.CreateSettings() with
        {
            CloudProvidersEnabled = true,
            ProviderProfiles = [remote],
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Contains(result.Errors, error => error.Code == "httpsRequired");
    }

    [Fact]
    public void Validate_RequiresExplicitCloudConsent()
    {
        var remote = TestData.LocalProvider with
        {
            Kind = CompletionProviderKind.OpenAiCompatible,
            Endpoint = new Uri("https://api.example.com/"),
        };
        var settings = TestData.CreateSettings() with
        {
            ProviderProfiles = [remote],
            CloudProvidersEnabled = false,
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Contains(result.Errors, error => error.Code == "consentRequired");
    }

    [Fact]
    public void Validate_AllowsLoopbackOpenAiEndpointWithoutCloudConsent()
    {
        var localOpenAi = TestData.LocalProvider with
        {
            Kind = CompletionProviderKind.OpenAiCompatible,
            Endpoint = new Uri("http://localhost:11434/"),
        };
        var settings = TestData.CreateSettings() with
        {
            ProviderProfiles = [localOpenAi],
            CloudProvidersEnabled = false,
        };

        var result = SettingsValidator.Validate(settings);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_RejectsUnknownProviderAndOutOfRangeValues()
    {
        var settings = TestData.CreateSettings() with
        {
            SelectedProviderId = "missing",
            DebounceMilliseconds = -1,
            MaximumCompletionCharacters = 0,
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Contains(result.Errors, error => error.Path == "selectedProviderId" && error.Code == "unknown");
        Assert.Contains(result.Errors, error => error.Path == "debounceMilliseconds" && error.Code == "range");
        Assert.Contains(result.Errors, error => error.Path == "maximumCompletionCharacters" && error.Code == "range");
    }

    [Fact]
    public void Validate_NormalizesExcludedProcessNamesForDuplicates()
    {
        var settings = TestData.CreateSettings() with
        {
            ExcludedApplications = ["Notepad.exe", "notepad"],
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Contains(result.Errors, error => error.Path == "excludedApplications[1]" && error.Code == "duplicate");
    }

    [Fact]
    public void DeserializeAndMigrate_UpgradesVersionZeroNames()
    {
        const string json = """
            {
              "debounceMs": 123,
              "maxPrefixCharacters": 1024,
              "maxSuffixCharacters": 128,
              "maxCompletionTokens": 16,
              "maxCompletionCharacters": 32,
              "selectedProviderId": "local",
              "providerProfiles": [
                {
                  "id": "local",
                  "displayName": "Local",
                  "kind": "localLlamaCpp",
                  "endpoint": "http://127.0.0.1:8080/",
                  "model": "model",
                  "credentialName": null,
                  "enabled": true,
                  "promptProfileVersion": 1
                }
              ]
            }
            """;

        var settings = SettingsJson.DeserializeAndMigrate(json);

        Assert.Equal(SettingsV1.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(123, settings.DebounceMilliseconds);
        Assert.Equal(1024, settings.MaximumPrefixCharacters);
        Assert.Equal(32, settings.MaximumCompletionCharacters);
    }

    [Fact]
    public void DeserializeAndMigrate_RejectsFutureSchema()
    {
        const string json = """{ "schemaVersion": 999 }""";

        var exception = Assert.Throws<SettingsFormatException>(() => SettingsJson.DeserializeAndMigrate(json));

        Assert.Contains("newer", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeserializeAndMigrate_UpgradesVersionOneWithDefaultGhostColor()
    {
        SettingsV1 original = TestData.CreateSettings() with
        {
            Enabled = false,
            DebounceMilliseconds = 777,
            MaximumPrefixCharacters = 3210,
            ExcludedApplications = ["sample.exe"],
        };
        string json = SettingsJson.Serialize(original)
            .Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1", StringComparison.Ordinal)
            .Replace(",\n  \"ghostTextColor\": \"#6C7383\"", string.Empty, StringComparison.Ordinal);

        SettingsV1 settings = SettingsJson.DeserializeAndMigrate(json);

        Assert.Equal(2, settings.SchemaVersion);
        Assert.Equal(SettingsV1.DefaultGhostTextColor, settings.GhostTextColor);
        Assert.Equal(original.Enabled, settings.Enabled);
        Assert.Equal(original.DebounceMilliseconds, settings.DebounceMilliseconds);
        Assert.Equal(original.MaximumPrefixCharacters, settings.MaximumPrefixCharacters);
        Assert.Equal(original.ExcludedApplications, settings.ExcludedApplications);
        Assert.Equal(original.ProviderProfiles, settings.ProviderProfiles);
    }

    [Theory]
    [InlineData("#6C7383", true)]
    [InlineData("#abcdef", true)]
    [InlineData("#FFF", false)]
    [InlineData("#806C7383", false)]
    [InlineData("blue", false)]
    public void ValidateChecksGhostTextColor(string color, bool expectedValid)
    {
        SettingsValidationResult result = SettingsValidator.Validate(TestData.CreateSettings() with
        {
            GhostTextColor = color,
        });

        Assert.Equal(expectedValid, result.IsValid);
    }

    [Fact]
    public void Serialize_RoundTripsCredentialReferenceWithoutSecretField()
    {
        var profile = TestData.LocalProvider with { CredentialName = "InputCompleter/provider/local" };
        var settings = TestData.CreateSettings() with { ProviderProfiles = [profile] };

        var json = SettingsJson.Serialize(settings);
        var roundTripped = SettingsJson.DeserializeAndMigrate(json);

        Assert.Equal(profile.CredentialName, roundTripped.ProviderProfiles[0].CredentialName);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }
}
