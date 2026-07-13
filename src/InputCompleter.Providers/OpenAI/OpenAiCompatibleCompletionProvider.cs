using System.Runtime.CompilerServices;
using InputCompleter.Core;
using InputCompleter.Providers.Credentials;

namespace InputCompleter.Providers.OpenAI;

public sealed class OpenAiCompatibleCompletionProvider : ICompletionProvider
{
    private readonly OpenAiCompatibleClient client;
    private readonly IProviderApiKeyResolver apiKeyResolver;

    public OpenAiCompatibleCompletionProvider(HttpClient httpClient, IProviderApiKeyResolver apiKeyResolver)
        : this(new OpenAiCompatibleClient(httpClient), apiKeyResolver)
    {
    }

    public OpenAiCompatibleCompletionProvider(OpenAiCompatibleClient client, IProviderApiKeyResolver apiKeyResolver)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.apiKeyResolver = apiKeyResolver ?? throw new ArgumentNullException(nameof(apiKeyResolver));
    }

    public async IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Provider.Enabled)
        {
            throw new ProviderException("The selected provider is disabled.");
        }

        var apiKey = await apiKeyResolver.ResolveAsync(request.Provider, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(request.Provider.CredentialName) && string.IsNullOrEmpty(apiKey))
        {
            throw new ProviderException($"Credential '{request.Provider.CredentialName}' was not found.");
        }

        await foreach (var chunk in client.CompleteAsync(request, request.Provider, apiKey, cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }
}
