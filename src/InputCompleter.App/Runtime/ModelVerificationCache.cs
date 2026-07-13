using System.Text.Json;
using InputCompleter.Providers.Models;

namespace InputCompleter.App.Runtime;

internal sealed record ModelVerificationRecord(
    int SchemaVersion,
    string ModelId,
    string Revision,
    string FileName,
    long Length,
    string Sha256,
    long LastWriteTimeUtcTicks);

internal static class ModelVerificationCache
{
    internal const int CurrentSchemaVersion = 1;

    public static string GetRecordPath(string modelPath) => string.Concat(modelPath, ".verified.json");

    public static bool IsCurrent(string modelPath, ModelArtifactV1 artifact)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(artifact);
        string recordPath = GetRecordPath(modelPath);
        if (!File.Exists(modelPath) || !File.Exists(recordPath))
        {
            return false;
        }

        try
        {
            FileInfo file = new(modelPath);
            ModelVerificationRecord? record = JsonSerializer.Deserialize<ModelVerificationRecord>(
                File.ReadAllText(recordPath));
            if (record is null
                || record.SchemaVersion != CurrentSchemaVersion
                || !string.Equals(record.ModelId, artifact.Id, StringComparison.Ordinal)
                || !string.Equals(record.Revision, artifact.Revision, StringComparison.Ordinal)
                || !string.Equals(record.FileName, artifact.FileName, StringComparison.Ordinal)
                || record.Length != artifact.Length
                || file.Length != artifact.Length
                || !string.Equals(record.Sha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase)
                || record.LastWriteTimeUtcTicks != file.LastWriteTimeUtc.Ticks)
            {
                return false;
            }

            Span<byte> header = stackalloc byte[4];
            using FileStream stream = new(modelPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Read(header) == header.Length && header.SequenceEqual("GGUF"u8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public static void Write(string modelPath, ModelArtifactV1 artifact)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(artifact);
        FileInfo file = new(modelPath);
        ModelVerificationRecord record = new(
            CurrentSchemaVersion,
            artifact.Id,
            artifact.Revision,
            artifact.FileName,
            artifact.Length,
            artifact.Sha256.ToUpperInvariant(),
            file.LastWriteTimeUtc.Ticks);
        string path = GetRecordPath(modelPath);
        string temporaryPath = string.Concat(path, ".tmp");
        try
        {
            using (FileStream stream = new(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, record);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static void Delete(string modelPath)
    {
        File.Delete(GetRecordPath(modelPath));
    }
}
