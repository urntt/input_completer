using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using InputCompleter.Providers.Models;

namespace InputCompleter.Providers.Tests;

public sealed class ModelTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(Path.GetTempPath(), "InputCompleter.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void EmbeddedManifestPinsOfficialQwenArtifact()
    {
        var manifest = ModelManifestCatalog.Default;
        var artifact = Assert.Single(manifest.Models);

        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal("Qwen/Qwen2.5-1.5B-Instruct-GGUF", artifact.Repository);
        Assert.Equal("62a8d092b0a1047016f3edbd0fde387598727aa5", artifact.Revision);
        Assert.Equal(1_117_320_736, artifact.Length);
        Assert.Equal("6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e", artifact.Sha256);
        Assert.Equal("Apache-2.0", artifact.License);
        Assert.Equal("Q4_K_M", artifact.Quantization);
        Assert.Contains(artifact.Revision, artifact.DownloadUri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifierAcceptsExactGgufAndRejectsWrongMagic()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var path = Path.Combine(temporaryDirectory, "model.gguf");
        var validBytes = "GGUF-test-data"u8.ToArray();
        await File.WriteAllBytesAsync(path, validBytes, TestContext.Current.CancellationToken);
        var artifact = CreateArtifact(validBytes);
        var verifier = new ModelArtifactVerifier();

        await verifier.VerifyAsync(path, artifact, TestContext.Current.CancellationToken);

        var invalidBytes = "NOPE-test-data"u8.ToArray();
        await File.WriteAllBytesAsync(path, invalidBytes, TestContext.Current.CancellationToken);
        var invalidArtifact = CreateArtifact(invalidBytes);
        var exception = await Assert.ThrowsAsync<ModelArtifactValidationException>(
            () => verifier.VerifyAsync(path, invalidArtifact, TestContext.Current.CancellationToken));
        Assert.Equal(ModelArtifactFailure.InvalidGgufHeader, exception.Failure);
    }

    [Fact]
    public async Task VerifierReportsStreamingProgressAndRejectsHashMismatch()
    {
        Directory.CreateDirectory(temporaryDirectory);
        byte[] bytes = new byte[300_000];
        "GGUF"u8.CopyTo(bytes);
        RandomNumberGenerator.Fill(bytes.AsSpan(4));
        string path = Path.Combine(temporaryDirectory, "progress.gguf");
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        ModelArtifactV1 artifact = CreateArtifact(bytes);
        var reports = new List<ModelVerificationProgress>();

        await ModelArtifactVerifier.VerifyWithProgressAsync(
            path,
            artifact,
            new InlineProgress<ModelVerificationProgress>(reports.Add),
            TestContext.Current.CancellationToken);

        Assert.True(reports.Count >= 3);
        Assert.Equal(bytes.Length, reports[^1].BytesRead);
        Assert.Equal(100, reports[^1].Percent);

        ModelArtifactV1 wrongHash = artifact with { Sha256 = new string('0', 64) };
        ModelArtifactValidationException exception = await Assert.ThrowsAsync<ModelArtifactValidationException>(() =>
            ModelArtifactVerifier.VerifyWithProgressAsync(path, wrongHash, null, TestContext.Current.CancellationToken));
        Assert.Equal(ModelArtifactFailure.HashMismatch, exception.Failure);
    }

    [Fact]
    public async Task VerifierHonorsCancellationBeforeReading()
    {
        Directory.CreateDirectory(temporaryDirectory);
        byte[] bytes = "GGUF-cancel"u8.ToArray();
        string path = Path.Combine(temporaryDirectory, "cancel.gguf");
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ModelArtifactVerifier.VerifyWithProgressAsync(path, CreateArtifact(bytes), null, cancellation.Token));
    }

    [Fact]
    public async Task InstallerResumesWithRangeAndAtomicallyActivatesVerifiedArtifact()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-resumable-model"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var partialPath = Path.Combine(temporaryDirectory, string.Concat(artifact.FileName, ".part"));
        await File.WriteAllBytesAsync(partialPath, bytes[..7], TestContext.Current.CancellationToken);
        RangeHeaderValue? receivedRange = null;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            receivedRange = request.Headers.Range;
            var content = new ByteArrayContent(bytes[7..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(7, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var installer = new ModelInstaller(httpClient);

        var result = await installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Downloaded);
        Assert.True(result.Resumed);
        Assert.Equal(7, Assert.Single(receivedRange!.Ranges).From);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(result.ActivePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(partialPath));
    }

    [Fact]
    public async Task InstallerRestartsWhenServerIgnoresRange()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-full-response"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var partialPath = Path.Combine(temporaryDirectory, string.Concat(artifact.FileName, ".part"));
        await File.WriteAllBytesAsync(partialPath, bytes[..6], TestContext.Current.CancellationToken);
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            Assert.NotNull(request.Headers.Range);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        });
        using var httpClient = new HttpClient(handler);
        var installer = new ModelInstaller(httpClient);

        var result = await installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Resumed);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(result.ActivePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InstallerDeletesFailedPartialAndDoesNotReplaceActiveModel()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var expected = "GGUF-expected"u8.ToArray();
        var corrupt = "GGUF-corrupt!"u8.ToArray();
        Assert.Equal(expected.Length, corrupt.Length);
        var artifact = CreateArtifact(expected);
        var activePath = Path.Combine(temporaryDirectory, artifact.FileName);
        var oldActive = "old-active-model"u8.ToArray();
        await File.WriteAllBytesAsync(activePath, oldActive, TestContext.Current.CancellationToken);
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(corrupt),
        }));
        using var httpClient = new HttpClient(handler);
        var installer = new ModelInstaller(httpClient);

        var exception = await Assert.ThrowsAsync<ModelArtifactValidationException>(() =>
            installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(ModelArtifactFailure.HashMismatch, exception.Failure);
        Assert.Equal(oldActive, await File.ReadAllBytesAsync(activePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(string.Concat(activePath, ".part")));
    }

    [Fact]
    public async Task OfflineImportVerifiesBeforeActivation()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-offline-import"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var sourcePath = Path.Combine(temporaryDirectory, "source.gguf");
        var destinationDirectory = Path.Combine(temporaryDirectory, "models");
        await File.WriteAllBytesAsync(sourcePath, bytes, TestContext.Current.CancellationToken);
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No download expected.")));
        var installer = new ModelInstaller(httpClient);

        var result = await installer.ImportAndActivateAsync(artifact, sourcePath, destinationDirectory, TestContext.Current.CancellationToken);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(result.ActivePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(string.Concat(result.ActivePath, ".importing")));
    }

    [Fact]
    public async Task DownloadSmokeFailureDeletesCandidateAndPreservesExistingActiveModel()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-smoke-download"u8.ToArray();
        var oldActive = "existing-active"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var activePath = Path.Combine(temporaryDirectory, artifact.FileName);
        await File.WriteAllBytesAsync(activePath, oldActive, TestContext.Current.CancellationToken);
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        }));
        using var httpClient = new HttpClient(handler);
        var smokeInvocations = 0;
        var smokeTester = new DelegateModelSmokeTester((candidatePath, candidateArtifact, _) =>
        {
            smokeInvocations++;
            Assert.EndsWith(".part", candidatePath, StringComparison.Ordinal);
            Assert.Equal(artifact, candidateArtifact);
            Assert.Equal(oldActive, File.ReadAllBytes(activePath));
            throw new InvalidOperationException("smoke failed");
        });
        var installer = new ModelInstaller(httpClient, smokeTester: smokeTester);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(1, smokeInvocations);
        Assert.Equal(oldActive, await File.ReadAllBytesAsync(activePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(string.Concat(activePath, ".part")));
    }

    [Fact]
    public async Task ImportSmokeFailureDeletesCandidateAndPreservesExistingActiveModel()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-smoke-import"u8.ToArray();
        var oldActive = "existing-active"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var sourcePath = Path.Combine(temporaryDirectory, "source-for-smoke.gguf");
        var destinationDirectory = Path.Combine(temporaryDirectory, "import-models");
        Directory.CreateDirectory(destinationDirectory);
        var activePath = Path.Combine(destinationDirectory, artifact.FileName);
        await File.WriteAllBytesAsync(sourcePath, bytes, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(activePath, oldActive, TestContext.Current.CancellationToken);
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("No download expected.")));
        var smokeInvocations = 0;
        var smokeTester = new DelegateModelSmokeTester((candidatePath, candidateArtifact, _) =>
        {
            smokeInvocations++;
            Assert.EndsWith(".importing", candidatePath, StringComparison.Ordinal);
            Assert.Equal(artifact, candidateArtifact);
            Assert.Equal(oldActive, File.ReadAllBytes(activePath));
            throw new InvalidOperationException("smoke failed");
        });
        var installer = new ModelInstaller(httpClient, smokeTester: smokeTester);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.ImportAndActivateAsync(artifact, sourcePath, destinationDirectory, TestContext.Current.CancellationToken));

        Assert.Equal(1, smokeInvocations);
        Assert.Equal(oldActive, await File.ReadAllBytesAsync(activePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(string.Concat(activePath, ".importing")));
    }

    [Fact]
    public async Task InstallerReusesAlreadyVerifiedActiveModelWithoutNetwork()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-already-active"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var activePath = Path.Combine(temporaryDirectory, artifact.FileName);
        await File.WriteAllBytesAsync(activePath, bytes, TestContext.Current.CancellationToken);
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("No download expected.")));
        var installer = new ModelInstaller(httpClient);

        var result = await installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Downloaded);
        Assert.False(result.Resumed);
        Assert.Equal(activePath, result.ActivePath);
    }

    [Fact]
    public async Task InstallerTruncatesOversizedPartialBeforeDownloading()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-right-size"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var partialPath = Path.Combine(temporaryDirectory, string.Concat(artifact.FileName, ".part"));
        await File.WriteAllBytesAsync(partialPath, new byte[bytes.Length + 1], TestContext.Current.CancellationToken);
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            Assert.Null(request.Headers.Range);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        });
        using var httpClient = new HttpClient(handler);
        var installer = new ModelInstaller(httpClient);

        var result = await installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(result.ActivePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InstallerRejectsInvalidResumeRange()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-range-check"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        var partialPath = Path.Combine(temporaryDirectory, string.Concat(artifact.FileName, ".part"));
        await File.WriteAllBytesAsync(partialPath, bytes[..4], TestContext.Current.CancellationToken);
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var content = new ByteArrayContent(bytes[4..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(5, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
        });
        using var httpClient = new HttpClient(handler);
        var installer = new ModelInstaller(httpClient);

        var exception = await Assert.ThrowsAsync<ModelDownloadException>(() =>
            installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("Content-Range", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallerRejectsResponseLengthMismatchAndHttpFailure()
    {
        Directory.CreateDirectory(temporaryDirectory);
        var bytes = "GGUF-length-check"u8.ToArray();
        var artifact = CreateArtifact(bytes);
        using (var shortClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
                   Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                   {
                       Content = new ByteArrayContent(bytes[..^1]),
                   }))))
        {
            var installer = new ModelInstaller(shortClient);
            await Assert.ThrowsAsync<ModelDownloadException>(() =>
                installer.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));
        }

        using var failedClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        var failedInstaller = new ModelInstaller(failedClient);
        var exception = await Assert.ThrowsAsync<ModelDownloadException>(() =>
            failedInstaller.EnsureInstalledAsync(artifact, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("500", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallerWrapsNetworkFailureAndRequiresHttps()
    {
        var bytes = "GGUF-network"u8.ToArray();
        var insecure = CreateArtifact(bytes, new Uri("http://models.example.test/model.gguf"));
        using var unusedClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called.")));
        var installer = new ModelInstaller(unusedClient);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            installer.EnsureInstalledAsync(insecure, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));

        var secure = CreateArtifact(bytes);
        using var failedClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("offline")));
        var failedInstaller = new ModelInstaller(failedClient);
        var exception = await Assert.ThrowsAsync<ModelDownloadException>(() =>
            failedInstaller.EnsureInstalledAsync(secure, temporaryDirectory, cancellationToken: TestContext.Current.CancellationToken));
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public void CatalogAndProgressExposeDeterministicValues()
    {
        Assert.Throws<KeyNotFoundException>(() => ModelManifestCatalog.GetRequired("missing"));
        Assert.Equal(0.25, new ModelDownloadProgress(25, 100).Fraction);
        Assert.Equal(0, new ModelDownloadProgress(0, 0).Fraction);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static ModelArtifactV1 CreateArtifact(byte[] bytes, Uri? downloadUri = null)
    {
        return new ModelArtifactV1(
            "test",
            "Test",
            "owner/repository",
            new string('a', 40),
            "model.gguf",
            downloadUri ?? new Uri("https://models.example.test/model.gguf"),
            bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            "Apache-2.0",
            1,
            "Q4_K_M");
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
