using System.Net;
using System.Net.Http.Headers;

namespace InputCompleter.Providers.Models;

public sealed record ModelDownloadProgress(long BytesReceived, long TotalBytes)
{
    public double Fraction => TotalBytes == 0 ? 0 : (double)BytesReceived / TotalBytes;
}

public sealed record ModelInstallationResult(string ActivePath, bool Downloaded, bool Resumed);

public sealed class ModelDownloadException : IOException
{
    public ModelDownloadException(string message)
        : base(message)
    {
    }

    public ModelDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ModelInstaller
{
    private const int CopyBufferSize = 128 * 1024;
    private readonly HttpClient httpClient;
    private readonly IModelSmokeTester smokeTester;
    private readonly IModelArtifactVerifier verifier;

    public ModelInstaller(
        HttpClient httpClient,
        IModelArtifactVerifier? verifier = null,
        IModelSmokeTester? smokeTester = null)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.verifier = verifier ?? new ModelArtifactVerifier();
        this.smokeTester = smokeTester ?? new GgufReopenSmokeTester();
    }

    public async Task<ModelInstallationResult> EnsureInstalledAsync(
        ModelArtifactV1 artifact,
        string modelDirectory,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        EnsureSecureDownloadUri(artifact);
        var activePath = GetActivePath(modelDirectory, artifact.FileName);
        Directory.CreateDirectory(modelDirectory);

        if (File.Exists(activePath))
        {
            try
            {
                await verifier.VerifyAsync(activePath, artifact, cancellationToken).ConfigureAwait(false);
                return new ModelInstallationResult(activePath, false, false);
            }
            catch (ModelArtifactValidationException)
            {
                // The replacement remains hidden until the new artifact is completely verified.
            }
        }

        var partialPath = string.Concat(activePath, ".part");
        var resumed = await DownloadAsync(artifact, partialPath, progress, cancellationToken).ConfigureAwait(false);

        try
        {
            await verifier.VerifyAsync(partialPath, artifact, cancellationToken).ConfigureAwait(false);
            await smokeTester.TestAsync(partialPath, artifact, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }

        File.Move(partialPath, activePath, true);
        return new ModelInstallationResult(activePath, true, resumed);
    }

    public async Task<ModelInstallationResult> ImportAndActivateAsync(
        ModelArtifactV1 artifact,
        string sourcePath,
        string modelDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var activePath = GetActivePath(modelDirectory, artifact.FileName);
        Directory.CreateDirectory(modelDirectory);

        var importingPath = string.Concat(activePath, ".importing");
        TryDelete(importingPath);
        try
        {
            await CopyFileAsync(sourcePath, importingPath, cancellationToken).ConfigureAwait(false);
            await verifier.VerifyAsync(importingPath, artifact, cancellationToken).ConfigureAwait(false);
            await smokeTester.TestAsync(importingPath, artifact, cancellationToken).ConfigureAwait(false);
            File.Move(importingPath, activePath, true);
            return new ModelInstallationResult(activePath, true, false);
        }
        catch
        {
            TryDelete(importingPath);
            throw;
        }
    }

    private async Task<bool> DownloadAsync(
        ModelArtifactV1 artifact,
        string partialPath,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var existingLength = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        if (existingLength > artifact.Length)
        {
            await TruncateAsync(partialPath, cancellationToken).ConfigureAwait(false);
            existingLength = 0;
        }

        if (existingLength == artifact.Length)
        {
            progress?.Report(new ModelDownloadProgress(existingLength, artifact.Length));
            return true;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, artifact.DownloadUri);
        if (existingLength > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existingLength, null);
        }

        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        var append = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            ValidateContentRange(response.Content.Headers.ContentRange, append ? existingLength : 0, artifact.Length);
        }
        else if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new ModelDownloadException($"The model download returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        var writeOffset = append ? existingLength : 0;
        ValidateContentLength(response.Content.Headers.ContentLength, writeOffset, artifact.Length);

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var destination = new FileStream(
            partialPath,
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.Read,
            CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        destination.SetLength(writeOffset);
        destination.Position = writeOffset;

        var total = writeOffset;
        var buffer = new byte[CopyBufferSize];
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > artifact.Length)
            {
                throw new ModelDownloadException("The model download exceeded the length declared in its manifest.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            progress?.Report(new ModelDownloadProgress(total, artifact.Length));
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (total != artifact.Length)
        {
            throw new ModelDownloadException($"The model download ended at {total} bytes, expected {artifact.Length}.");
        }

        return append;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ModelDownloadException("The model download request failed.", exception);
        }
    }

    private static void ValidateContentRange(ContentRangeHeaderValue? range, long expectedStart, long expectedTotal)
    {
        if (range is null || !range.HasRange || range.From != expectedStart || range.Length != expectedTotal)
        {
            throw new ModelDownloadException("The server returned an invalid Content-Range for the resumed model download.");
        }
    }

    private static void ValidateContentLength(long? contentLength, long writeOffset, long totalLength)
    {
        if (contentLength is { } length && length != totalLength - writeOffset)
        {
            throw new ModelDownloadException("The server response length does not match the model manifest.");
        }
    }

    private static string GetActivePath(string modelDirectory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (Path.GetFileName(fileName) != fileName)
        {
            throw new ArgumentException("The model file name must not contain a path.", nameof(fileName));
        }

        return Path.Combine(Path.GetFullPath(modelDirectory), fileName);
    }

    private static void EnsureSecureDownloadUri(ModelArtifactV1 artifact)
    {
        if (!artifact.DownloadUri.IsAbsoluteUri || artifact.DownloadUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Model artifacts must be downloaded from an absolute HTTPS URI.", nameof(artifact));
        }
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(destination, CopyBufferSize, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task TruncateAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1, FileOptions.Asynchronous);
        stream.SetLength(0);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
