using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace InputCompleter.Core;

public static class SettingsJson
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    public static SettingsV1 DeserializeAndMigrate(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        JsonNode rootNode;
        try
        {
            rootNode = JsonNode.Parse(json) ?? throw new SettingsFormatException("The settings document is empty.");
        }
        catch (JsonException exception)
        {
            throw new SettingsFormatException("The settings document is not valid JSON.", exception);
        }

        if (rootNode is not JsonObject root)
        {
            throw new SettingsFormatException("The settings document must contain a JSON object.");
        }

        var schemaVersion = ReadSchemaVersion(root);
        if (schemaVersion > SettingsV1.CurrentSchemaVersion)
        {
            throw new SettingsFormatException($"Settings schema version {schemaVersion} is newer than this application supports.");
        }

        if (schemaVersion == 0)
        {
            MigrateVersionZero(root);
        }

        if (schemaVersion <= 1)
        {
            MigrateVersionOne(root);
        }

        SettingsV1 settings;
        try
        {
            settings = root.Deserialize<SettingsV1>(SerializerOptions)
                ?? throw new SettingsFormatException("The settings document could not be read.");
        }
        catch (JsonException exception)
        {
            throw new SettingsFormatException("The settings document contains an invalid value.", exception);
        }

        SettingsValidator.Validate(settings).ThrowIfInvalid();
        return settings;
    }

    public static string Serialize(SettingsV1 settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SettingsValidator.Validate(settings).ThrowIfInvalid();
        return JsonSerializer.Serialize(settings, SerializerOptions);
    }

    private static int ReadSchemaVersion(JsonObject root)
    {
        JsonNode? versionNode = null;
        foreach (var property in root)
        {
            if (string.Equals(property.Key, "schemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                versionNode = property.Value;
                break;
            }
        }

        if (versionNode is null)
        {
            return 0;
        }

        if (versionNode is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version) || version < 0)
        {
            throw new SettingsFormatException("schemaVersion must be a non-negative integer.");
        }

        return version;
    }

    private static void MigrateVersionZero(JsonObject root)
    {
        RenameIfPresent(root, "debounceMs", "debounceMilliseconds");
        RenameIfPresent(root, "maxPrefixCharacters", "maximumPrefixCharacters");
        RenameIfPresent(root, "maxSuffixCharacters", "maximumSuffixCharacters");
        RenameIfPresent(root, "maxCompletionTokens", "maximumCompletionTokens");
        RenameIfPresent(root, "maxCompletionCharacters", "maximumCompletionCharacters");
        root["schemaVersion"] = 1;
        root["outputSanitizerVersion"] ??= SettingsV1.CurrentOutputSanitizerVersion;
    }

    private static void MigrateVersionOne(JsonObject root)
    {
        root["schemaVersion"] = SettingsV1.CurrentSchemaVersion;
        root["ghostTextColor"] ??= SettingsV1.DefaultGhostTextColor;
    }

    private static void RenameIfPresent(JsonObject root, string oldName, string newName)
    {
        if (root.TryGetPropertyValue(oldName, out var value) && !root.ContainsKey(newName))
        {
            root.Remove(oldName);
            root[newName] = value?.DeepClone();
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

public sealed class SettingsFormatException : Exception
{
    public SettingsFormatException(string message)
        : base(message)
    {
    }

    public SettingsFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
