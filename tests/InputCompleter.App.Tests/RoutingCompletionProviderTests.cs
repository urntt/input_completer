using System.Runtime.CompilerServices;
using InputCompleter.App.Runtime;
using InputCompleter.Core;

namespace InputCompleter.App.Tests;

public sealed class RoutingCompletionProviderTests
{
    [Fact]
    public async Task CompleteAsync_LocalProfile_UsesOnlyLocalProvider()
    {
        var local = new RecordingProvider("local result");
        var cloud = new RecordingProvider("cloud result");
        var router = new RoutingCompletionProvider(local, cloud);
        CompletionRequestV1 request = CreateRequest(CompletionProviderKind.LocalLlamaCpp);

        IReadOnlyList<CompletionChunkV1> chunks = await ReadAllAsync(router.CompleteAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal("local result", Assert.Single(chunks).Delta);
        Assert.Equal(1, local.CallCount);
        Assert.Equal(0, cloud.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_OpenAiProfile_UsesOnlyOpenAiProvider()
    {
        var local = new RecordingProvider("local result");
        var cloud = new RecordingProvider("cloud result");
        var router = new RoutingCompletionProvider(local, cloud);
        CompletionRequestV1 request = CreateRequest(CompletionProviderKind.OpenAiCompatible);

        IReadOnlyList<CompletionChunkV1> chunks = await ReadAllAsync(router.CompleteAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal("cloud result", Assert.Single(chunks).Delta);
        Assert.Equal(0, local.CallCount);
        Assert.Equal(1, cloud.CallCount);
    }

    [Fact]
    public async Task CompleteAsync_UnknownProfileKind_FailsClosed()
    {
        var local = new RecordingProvider("local result");
        var cloud = new RecordingProvider("cloud result");
        var router = new RoutingCompletionProvider(local, cloud);
        CompletionRequestV1 request = CreateRequest((CompletionProviderKind)int.MaxValue);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await ReadAllAsync(router.CompleteAsync(request, TestContext.Current.CancellationToken)));

        Assert.Contains("Unsupported provider kind", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, local.CallCount);
        Assert.Equal(0, cloud.CallCount);
    }

    private static CompletionRequestV1 CreateRequest(CompletionProviderKind kind)
    {
        var provider = new ProviderProfileV1(
            "provider",
            "Provider",
            kind,
            new Uri("http://127.0.0.1:8080/v1", UriKind.Absolute),
            "model",
            null,
            true,
            1);
        var target = new TargetDescriptorV1(
            new TargetIdentityV1((nint)123, 456, "test-host", "runtime-id"),
            false,
            false,
            false,
            false,
            false,
            false,
            true);
        var context = new ContextSnapshotV1(
            7,
            target,
            "hello ",
            string.Empty,
            6,
            0,
            CaretRectangleV1.Empty,
            false,
            DateTimeOffset.UtcNow);
        return new CompletionRequestV1(Guid.NewGuid(), 7, context, provider, 2048, 24, 64, 1);
    }

    private static async Task<IReadOnlyList<CompletionChunkV1>> ReadAllAsync(
        IAsyncEnumerable<CompletionChunkV1> chunks)
    {
        var result = new List<CompletionChunkV1>();
        await foreach (CompletionChunkV1 chunk in chunks)
        {
            result.Add(chunk);
        }

        return result;
    }

    private sealed class RecordingProvider(string result) : ICompletionProvider
    {
        public int CallCount { get; private set; }

        public async IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
            CompletionRequestV1 request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            CallCount++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new CompletionChunkV1(request.RequestId, request.Revision, result, true);
        }
    }
}
