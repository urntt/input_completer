using System.Text.Json;

namespace InputCompleter.Providers.Models;

public sealed record ModelManifestV1(int SchemaVersion, IReadOnlyList<ModelArtifactV1> Models);

public sealed record ModelArtifactV1(
    string Id,
    string DisplayName,
    string Repository,
    string Revision,
    string FileName,
    Uri DownloadUri,
    long Length,
    string Sha256,
    string License,
    int PromptProfileVersion,
    string Quantization);

public static class ModelManifestCatalog
{
    private const string ResourceName = "InputCompleter.Providers.Models.model-manifest.json";
    private static readonly Lazy<ModelManifestV1> EmbeddedManifest = new(LoadEmbedded, LazyThreadSafetyMode.ExecutionAndPublication);

    public static ModelManifestV1 Default => EmbeddedManifest.Value;

    public static ModelArtifactV1 GetRequired(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Default.Models.FirstOrDefault(model => string.Equals(model.Id, id, StringComparison.Ordinal))
            ?? throw new KeyNotFoundException($"Model '{id}' is not present in the embedded manifest.");
    }

    private static ModelManifestV1 LoadEmbedded()
    {
        using var stream = typeof(ModelManifestCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded model manifest '{ResourceName}' is missing.");
        var manifest = JsonSerializer.Deserialize<ModelManifestV1>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("The embedded model manifest is empty.");
        Validate(manifest);
        return manifest;
    }

    private static void Validate(ModelManifestV1 manifest)
    {
        if (manifest.SchemaVersion != 1)
        {
            throw new InvalidDataException($"Unsupported model manifest schema version {manifest.SchemaVersion}.");
        }

        if (manifest.Models.Count == 0)
        {
            throw new InvalidDataException("The model manifest must contain at least one model.");
        }

        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var model in manifest.Models)
        {
            if (string.IsNullOrWhiteSpace(model.Id) ||
                !identifiers.Add(model.Id) ||
                string.IsNullOrWhiteSpace(model.DisplayName) ||
                string.IsNullOrWhiteSpace(model.Repository) ||
                string.IsNullOrWhiteSpace(model.Revision) ||
                string.IsNullOrWhiteSpace(model.License) ||
                string.IsNullOrWhiteSpace(model.Quantization) ||
                model.Length <= 4 ||
                model.PromptProfileVersion <= 0 ||
                Path.GetFileName(model.FileName) != model.FileName ||
                !model.DownloadUri.IsAbsoluteUri ||
                model.DownloadUri.Scheme != Uri.UriSchemeHttps ||
                !IsSha256(model.Sha256))
            {
                throw new InvalidDataException($"Model manifest entry '{model.Id}' is invalid.");
            }
        }
    }

    private static bool IsSha256(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
