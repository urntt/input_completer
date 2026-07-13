using System.Runtime.CompilerServices;
using InputCompleter.Core;
using InputCompleter.Providers.OpenAI;

namespace InputCompleter.Providers.Workers;

public sealed class LlamaCppCompletionProvider : ICompletionProvider
{
    private readonly LlamaCppWorker worker;
    private readonly OpenAiCompatibleClient client;

    public LlamaCppCompletionProvider(LlamaCppWorker worker, OpenAiCompatibleClient client)
    {
        this.worker = worker ?? throw new ArgumentNullException(nameof(worker));
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Provider.Enabled)
        {
            throw new ProviderException("The selected local provider is disabled.");
        }

        var session = await worker.StartAsync(cancellationToken).ConfigureAwait(false);
        var runtimeProfile = request.Provider with
        {
            Kind = CompletionProviderKind.LocalLlamaCpp,
            Endpoint = session.Endpoint,
            CredentialName = null,
        };
        var runtimeRequest = request with { Provider = runtimeProfile };

        await foreach (var chunk in client.CompleteAsync(runtimeRequest, runtimeProfile, session.ApiKey, cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }
}
