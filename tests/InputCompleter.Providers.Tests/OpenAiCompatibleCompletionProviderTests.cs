using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InputCompleter.Core;
using InputCompleter.Providers;
using InputCompleter.Providers.Credentials;
using InputCompleter.Providers.OpenAI;
using InputCompleter.Providers.Prompting;

namespace InputCompleter.Providers.Tests;

public sealed class OpenAiCompatibleCompletionProviderTests
{
    [Fact]
    public async Task CompleteAsyncStreamsDeltasAndOneFinalChunk()
    {
        Uri? requestUri = null;
        AuthenticationHeaderValue? authorization = null;
        string? requestBody = null;
        var handler = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            requestUri = request.RequestUri;
            authorization = request.Headers.Authorization;
            requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            const string stream = "data: {\"choices\":[{\"delta\":{\"content\":\"很\"},\"finish_reason\":null}]}\n\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"好\"},\"finish_reason\":null}]}\n\n" +
                "data: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream, Encoding.UTF8, "text/event-stream"),
            };
        });
        using var httpClient = new HttpClient(handler);
        var resolver = new StubApiKeyResolver("secret-value");
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, resolver);

        var chunks = await TestData.CollectAsync(
            provider.CompleteAsync(TestData.CreateRequest(), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("https://api.example.test/v1/chat/completions"), requestUri);
        Assert.Equal("Bearer", authorization?.Scheme);
        Assert.Equal("secret-value", authorization?.Parameter);
        Assert.Collection(
            chunks,
            chunk => Assert.Equal("很", chunk.Delta),
            chunk => Assert.Equal("好", chunk.Delta),
            chunk => Assert.True(chunk.IsFinal));
        Assert.All(chunks, chunk =>
        {
            Assert.Equal(7, chunk.Revision);
            Assert.Equal(TestData.CreateRequest().RequestId, chunk.RequestId);
        });

        using var json = JsonDocument.Parse(requestBody!);
        Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(24, json.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("qwen", json.RootElement.GetProperty("model").GetString());
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("今天天气", messages[1].GetProperty("content").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsyncSurfacesHttpStatusAndBoundedErrorBody()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent(new string('x', 9000)),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(8192, exception.ResponseBody?.Length);
    }

    [Fact]
    public async Task CompleteAsyncHandlesHttpErrorWithoutBody()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new ByteArrayContent([]),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Null(exception.ResponseBody);
    }

    [Fact]
    public async Task CompleteAsyncRejectsMalformedStreamingJson()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: {not-json}\n\n", Encoding.UTF8, "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("malformed", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteAsyncRejectsTruncatedStream()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n",
                Encoding.UTF8,
                "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("terminator", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteAsyncRejectsOversizedStreamingLine()
    {
        string stream = string.Concat("data: ", new string('x', (64 * 1024) + 1), "\n");
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(stream, Encoding.UTF8, "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("line exceeded", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteAsyncRejectsOversizedStreamingResponse()
    {
        string eventLine = "data: {\"choices\":[]}\n";
        string stream = string.Concat(Enumerable.Repeat(eventLine, (1024 * 1024 / eventLine.Length) + 2));
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(stream, Encoding.UTF8, "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("stream exceeded", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteAsyncRequiresNamedCredentialToExist()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("HTTP should not be called."));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("not found", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteAsyncAcceptsFinishReasonWithoutDoneMarker()
    {
        const string stream = ": keep-alive\n\n" +
            "event: message\n" +
            "data: {\"choices\":[]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"},\"finish_reason\":null}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"complete\"},\"finish_reason\":\"stop\"}]}\n\n";
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(stream, Encoding.UTF8, "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var chunks = await TestData.CollectAsync(
            provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        Assert.Collection(
            chunks,
            chunk => Assert.Equal("complete", chunk.Delta),
            chunk => Assert.True(chunk.IsFinal));
    }

    [Fact]
    public async Task CompleteAsyncSurfacesErrorEvent()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "data: {\"error\":{\"message\":\"model unavailable\"}}\n\n",
                Encoding.UTF8,
                "text/event-stream"),
        }));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.Contains("model unavailable", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsyncWrapsNetworkFailure()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("offline"));
        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, new StubApiKeyResolver(null));

        var exception = await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(credentialName: null), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));

        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public async Task DisabledRemoteProviderDoesNotResolveCredential()
    {
        var resolver = new CountingApiKeyResolver();
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP should not be called.")));
        var provider = new OpenAiCompatibleCompletionProvider(httpClient, resolver);

        await Assert.ThrowsAsync<ProviderException>(async () =>
            await TestData.CollectAsync(
                provider.CompleteAsync(TestData.CreateRequest(enabled: false), TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken));
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public void PromptCatalogRejectsUnknownVersion()
    {
        Assert.Throws<NotSupportedException>(() => QwenPromptProfiles.Get(2));
    }

    [Theory]
    [InlineData("http://api.example.test/")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("https://user:password@api.example.test/")]
    public void EndpointPolicyRejectsUnsafeEndpoint(string endpoint)
    {
        var profile = TestData.CreateRequest(new Uri(endpoint), credentialName: null).Provider;

        Assert.Throws<ArgumentException>(() => OpenAiEndpointPolicy.GetChatCompletionsUri(profile));
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/", "http://127.0.0.1:8080/v1/chat/completions")]
    [InlineData("http://localhost:8080/v1", "http://localhost:8080/v1/chat/completions")]
    [InlineData("https://api.example.test/v1/chat/completions", "https://api.example.test/v1/chat/completions")]
    public void EndpointPolicyNormalizesSupportedEndpoint(string endpoint, string expected)
    {
        var profile = TestData.CreateRequest(new Uri(endpoint), credentialName: null).Provider;

        Assert.Equal(new Uri(expected), OpenAiEndpointPolicy.GetChatCompletionsUri(profile));
    }

    [Fact]
    public async Task CredentialResolverDelegatesToCredentialStore()
    {
        var store = new StubCredentialStore { Value = "resolved" };
        var resolver = new CredentialApiKeyResolver(store);

        var result = await resolver.ResolveAsync(TestData.CreateRequest().Provider, TestContext.Current.CancellationToken);

        Assert.Equal("resolved", result);
        Assert.Equal("test-key", store.LastName);

        var withoutCredential = TestData.CreateRequest(credentialName: null).Provider;
        Assert.Null(await resolver.ResolveAsync(withoutCredential, TestContext.Current.CancellationToken));
        Assert.Equal("test-key", store.LastName);
    }

    private sealed class StubApiKeyResolver : IProviderApiKeyResolver
    {
        private readonly string? value;

        public StubApiKeyResolver(string? value)
        {
            this.value = value;
        }

        public ValueTask<string?> ResolveAsync(ProviderProfileV1 profile, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(value);
        }
    }

    private sealed class StubCredentialStore : ICredentialStore
    {
        public string? Value { get; init; }

        public string? LastName { get; private set; }

        public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastName = name;
            return ValueTask.FromResult(Value);
        }

        public ValueTask SetAsync(string name, string secret, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CountingApiKeyResolver : IProviderApiKeyResolver
    {
        public int CallCount { get; private set; }

        public ValueTask<string?> ResolveAsync(ProviderProfileV1 profile, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return ValueTask.FromResult<string?>(null);
        }
    }
}
