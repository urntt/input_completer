using System.Text;
using InputCompleter.App.Infrastructure;
using InputCompleter.Core;

namespace InputCompleter.App.Tests;

public sealed class AppSettingsStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsFirstRunDefaults()
    {
        using var directory = new TemporaryDirectory();
        var store = new AppSettingsStore(System.IO.Path.Combine(directory.Path, "settings.json"));

        SettingsLoadResult result = store.Load();

        Assert.True(result.IsFirstRun);
        Assert.Null(result.WarningCode);
        Assert.Equal("local", result.Settings.SelectedProviderId);
        Assert.Single(result.Settings.ProviderProfiles);
        Assert.Equal(CompletionProviderKind.LocalLlamaCpp, result.Settings.ProviderProfiles[0].Kind);
    }

    [Fact]
    public void Save_ReplacesCompleteDocumentWithoutTemporaryArtifact()
    {
        using var directory = new TemporaryDirectory();
        string path = System.IO.Path.Combine(directory.Path, "nested", "settings.json");
        var store = new AppSettingsStore(path, static (_, _) => { });
        SettingsV1 initial = SettingsV1.CreateDefault(AppSettingsStore.CreateDefaultLocalProvider());
        SettingsV1 replacement = initial with
        {
            DebounceMilliseconds = 725,
            MaximumCompletionCharacters = 48,
            ExcludedApplications = ["notepad.exe"],
        };

        store.Save(initial);
        store.Save(replacement);

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(string.Concat(path, ".tmp")));
        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        SettingsLoadResult loaded = store.Load();
        Assert.False(loaded.IsFirstRun);
        Assert.Equal(725, loaded.Settings.DebounceMilliseconds);
        Assert.Equal(48, loaded.Settings.MaximumCompletionCharacters);
        Assert.Equal(["notepad.exe"], loaded.Settings.ExcludedApplications);
    }

    [Fact]
    public void Load_MigratesLegacyVersionZeroDocument()
    {
        using var directory = new TemporaryDirectory();
        string path = System.IO.Path.Combine(directory.Path, "settings.json");
        const string legacyJson = """
            {
              "debounceMs": 215,
              "maxPrefixCharacters": 1200,
              "maxSuffixCharacters": 120,
              "maxCompletionTokens": 18,
              "maxCompletionCharacters": 36,
              "selectedProviderId": "local",
              "providerProfiles": [
                {
                  "id": "local",
                  "displayName": "Legacy local",
                  "kind": "localLlamaCpp",
                  "endpoint": "http://127.0.0.1:8080/",
                  "model": "legacy-model",
                  "credentialName": null,
                  "enabled": true,
                  "promptProfileVersion": 1
                }
              ]
            }
            """;
        File.WriteAllText(path, legacyJson, new UTF8Encoding(false));
        var store = new AppSettingsStore(path, static (_, _) => { });

        SettingsLoadResult result = store.Load();

        Assert.False(result.IsFirstRun);
        Assert.Null(result.WarningCode);
        Assert.Equal(SettingsV1.CurrentSchemaVersion, result.Settings.SchemaVersion);
        Assert.Equal(215, result.Settings.DebounceMilliseconds);
        Assert.Equal(1200, result.Settings.MaximumPrefixCharacters);
        Assert.Equal(36, result.Settings.MaximumCompletionCharacters);
    }

    [Fact]
    public void Save_PersistsCredentialReferenceButNeverAnApiKeyField()
    {
        using var directory = new TemporaryDirectory();
        string path = System.IO.Path.Combine(directory.Path, "settings.json");
        var store = new AppSettingsStore(path);
        ProviderProfileV1 provider = AppSettingsStore.CreateDefaultLocalProvider() with
        {
            CredentialName = "InputCompleter/provider/cloud",
        };

        store.Save(SettingsV1.CreateDefault(provider));

        string json = File.ReadAllText(path, Encoding.UTF8);
        Assert.Contains("InputCompleter/provider/cloud", json, StringComparison.Ordinal);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_InvalidButWellFormedSettings_FailsClosedToLocalDefaults()
    {
        using var directory = new TemporaryDirectory();
        string path = System.IO.Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(
            path,
            """
            {
              "schemaVersion": 1,
              "selectedProviderId": "missing",
              "providerProfiles": []
            }
            """,
            new UTF8Encoding(false));
        var store = new AppSettingsStore(path, static (_, _) => { });

        SettingsLoadResult result = store.Load();

        Assert.False(result.IsFirstRun);
        Assert.Equal("settings_load_failed", result.WarningCode);
        Assert.Equal("local", result.Settings.SelectedProviderId);
        Assert.Single(result.Settings.ProviderProfiles);
    }
}
