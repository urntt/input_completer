namespace InputCompleter.Providers.Models;

public interface IModelSmokeTester
{
    Task TestAsync(
        string candidatePath,
        ModelArtifactV1 artifact,
        CancellationToken cancellationToken = default);
}

public sealed class DelegateModelSmokeTester : IModelSmokeTester
{
    private readonly Func<string, ModelArtifactV1, CancellationToken, Task> callback;

    public DelegateModelSmokeTester(Func<string, ModelArtifactV1, CancellationToken, Task> callback)
    {
        this.callback = callback ?? throw new ArgumentNullException(nameof(callback));
    }

    public Task TestAsync(
        string candidatePath,
        ModelArtifactV1 artifact,
        CancellationToken cancellationToken = default)
    {
        return callback(candidatePath, artifact, cancellationToken);
    }
}

internal sealed class GgufReopenSmokeTester : IModelSmokeTester
{
    private static readonly byte[] GgufMagic = "GGUF"u8.ToArray();

    public async Task TestAsync(
        string candidatePath,
        ModelArtifactV1 artifact,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
        ArgumentNullException.ThrowIfNull(artifact);

        await using var stream = new FileStream(
            candidatePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: GgufMagic.Length,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        var header = new byte[GgufMagic.Length];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan().SequenceEqual(GgufMagic))
        {
            throw new ModelArtifactValidationException(
                ModelArtifactFailure.InvalidGgufHeader,
                "The verified model candidate could not be reopened as a GGUF file.");
        }
    }
}
