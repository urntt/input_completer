using System.Security.Cryptography;

namespace InputCompleter.Providers.Models;

public enum ModelArtifactFailure
{
    Missing,
    LengthMismatch,
    InvalidGgufHeader,
    HashMismatch,
}

public sealed class ModelArtifactValidationException : IOException
{
    public ModelArtifactValidationException(ModelArtifactFailure failure, string message)
        : base(message)
    {
        Failure = failure;
    }

    public ModelArtifactFailure Failure { get; }
}

public interface IModelArtifactVerifier
{
    Task VerifyAsync(string path, ModelArtifactV1 artifact, CancellationToken cancellationToken = default);
}

public sealed record ModelVerificationProgress(long BytesRead, long TotalBytes)
{
    public double Percent => TotalBytes == 0 ? 0 : BytesRead * 100d / TotalBytes;
}

public sealed class ModelArtifactVerifier : IModelArtifactVerifier
{
    private static readonly byte[] GgufMagic = "GGUF"u8.ToArray();

    public async Task VerifyAsync(string path, ModelArtifactV1 artifact, CancellationToken cancellationToken = default)
        => await VerifyWithProgressAsync(path, artifact, progress: null, cancellationToken).ConfigureAwait(false);

    public static async Task VerifyWithProgressAsync(
        string path,
        ModelArtifactV1 artifact,
        IProgress<ModelVerificationProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(artifact);

        if (!File.Exists(path))
        {
            throw new ModelArtifactValidationException(ModelArtifactFailure.Missing, "The model artifact does not exist.");
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (stream.Length != artifact.Length)
        {
            throw new ModelArtifactValidationException(
                ModelArtifactFailure.LengthMismatch,
                $"The model artifact length is {stream.Length}, expected {artifact.Length}.");
        }

        var header = new byte[GgufMagic.Length];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan().SequenceEqual(GgufMagic))
        {
            throw new ModelArtifactValidationException(ModelArtifactFailure.InvalidGgufHeader, "The model artifact is not a GGUF file.");
        }

        stream.Position = 0;
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            hasher.AppendData(buffer, 0, read);
            total += read;
            progress?.Report(new ModelVerificationProgress(total, stream.Length));
        }

        byte[] actualHash = hasher.GetHashAndReset();
        var expectedHash = Convert.FromHexString(artifact.Sha256);
        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
        {
            throw new ModelArtifactValidationException(ModelArtifactFailure.HashMismatch, "The model artifact SHA-256 does not match its manifest.");
        }
    }
}
