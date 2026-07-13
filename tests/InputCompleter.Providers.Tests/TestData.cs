using InputCompleter.Core;

namespace InputCompleter.Providers.Tests;

internal static class TestData
{
    public static CompletionRequestV1 CreateRequest(
        Uri? endpoint = null,
        CompletionProviderKind kind = CompletionProviderKind.OpenAiCompatible,
        string? credentialName = "test-key",
        bool enabled = true)
    {
        var identity = new TargetIdentityV1((nint)123, 42, "editor", "control-1");
        var target = new TargetDescriptorV1(identity, false, false, false, false, false, false, true);
        var context = new ContextSnapshotV1(
            7,
            target,
            "今天天气",
            "。",
            4,
            0,
            new CaretRectangleV1(10, 20, 1, 16),
            false,
            DateTimeOffset.UnixEpoch);
        var provider = new ProviderProfileV1(
            "provider",
            "Provider",
            kind,
            endpoint ?? new Uri("https://api.example.test/"),
            "qwen",
            credentialName,
            enabled,
            1);
        return new CompletionRequestV1(Guid.Parse("5ff1a673-cfcb-46fd-9185-761de4f4ab2c"), 7, context, provider, 2048, 24, 64, 1);
    }

    public static async Task<List<T>> CollectAsync<T>(IAsyncEnumerable<T> source, CancellationToken cancellationToken = default)
    {
        var result = new List<T>();
        await foreach (var item in source.WithCancellation(cancellationToken))
        {
            result.Add(item);
        }

        return result;
    }
}
