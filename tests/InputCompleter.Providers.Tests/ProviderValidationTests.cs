using InputCompleter.Core;
using InputCompleter.Providers.Credentials;
using InputCompleter.Providers.Models;
using InputCompleter.Providers.OpenAI;
using InputCompleter.Providers.Prompting;
using InputCompleter.Providers.Workers;

namespace InputCompleter.Providers.Tests;

public sealed class ProviderValidationTests
{
    [Fact]
    public void ConstructorsRejectMissingRequiredDependencies()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called.")));
        var resolver = new NullApiKeyResolver();
        var client = new OpenAiCompatibleClient(httpClient);
        var workerOptions = new LlamaCppWorkerOptions("llama-server.exe", "model.gguf");

        Assert.Throws<ArgumentNullException>(() => new OpenAiCompatibleClient(null!));
        Assert.Throws<ArgumentNullException>(() => new OpenAiCompatibleCompletionProvider(httpClient, null!));
        Assert.Throws<ArgumentNullException>(() => new OpenAiCompatibleCompletionProvider((HttpClient)null!, resolver));
        Assert.Throws<ArgumentNullException>(() => new CredentialApiKeyResolver(null!));
        Assert.Throws<ArgumentNullException>(() => new ModelInstaller(null!));
        Assert.Throws<ArgumentNullException>(() => new LlamaCppCompletionProvider(null!, client));
        Assert.Throws<ArgumentException>(() => new WindowsCredentialStore(string.Empty));
        Assert.Throws<ArgumentNullException>(() => new LlamaCppWorker(null!, httpClient));
        Assert.Throws<ArgumentNullException>(() => new LlamaCppWorker(workerOptions, null!));
    }

    [Fact]
    public async Task IdleWorkerCanBeStoppedHealthCheckedAndDisposedRepeatedly()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called.")));
        var worker = new LlamaCppWorker(new LlamaCppWorkerOptions("llama-server.exe", "model.gguf"), httpClient);

        Assert.False(await worker.IsHealthyAsync(TestContext.Current.CancellationToken));
        await worker.StopAsync(TestContext.Current.CancellationToken);
        await worker.DisposeAsync();
        await worker.DisposeAsync();
    }

    [Fact]
    public async Task PublicMethodsValidateRequiredValues()
    {
        var verifier = new ModelArtifactVerifier();
        var artifact = new ModelArtifactV1(
            "test",
            "Test",
            "owner/repository",
            new string('a', 40),
            "model.gguf",
            new Uri("https://models.example.test/model.gguf"),
            5,
            new string('0', 64),
            "Apache-2.0",
            1,
            "Q4_K_M");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            verifier.VerifyAsync(string.Empty, artifact, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            verifier.VerifyAsync("model.gguf", null!, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => QwenPromptProfiles.Get(1).BuildMessages(null!));
    }

    [Fact]
    public void PromptProfileRemovesBrowserAccessibilityPlaceholders()
    {
        var target = new TargetDescriptorV1(
            new TargetIdentityV1((nint)1, 2, "msedge", "search"),
            false, false, false, false, false, false, true);
        var snapshot = new ContextSnapshotV1(
            1,
            target,
            "w\uFFFC\u200E",
            "\uFFFDend",
            3,
            0,
            CaretRectangleV1.Empty,
            false,
            DateTimeOffset.UnixEpoch);

        IReadOnlyList<PromptMessage> messages = QwenPromptProfiles.Get(1).BuildMessages(snapshot);

        Assert.DoesNotContain("\uFFFC", messages[1].Content, StringComparison.Ordinal);
        Assert.DoesNotContain("\u200E", messages[1].Content, StringComparison.Ordinal);
        Assert.DoesNotContain("\uFFFD", messages[1].Content, StringComparison.Ordinal);
        Assert.Contains("w", messages[1].Content, StringComparison.Ordinal);
        Assert.Contains("end", messages[1].Content, StringComparison.Ordinal);
    }

    private sealed class NullApiKeyResolver : IProviderApiKeyResolver
    {
        public ValueTask<string?> ResolveAsync(InputCompleter.Core.ProviderProfileV1 profile, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(null);
    }
}
