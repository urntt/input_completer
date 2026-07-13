using System.Runtime.CompilerServices;
using InputCompleter.Core;

namespace InputCompleter.App.Runtime;

internal sealed class RoutingCompletionProvider : ICompletionProvider
{
    private readonly ICompletionProvider localProvider;
    private readonly ICompletionProvider openAiProvider;

    public RoutingCompletionProvider(ICompletionProvider localProvider, ICompletionProvider openAiProvider)
    {
        this.localProvider = localProvider ?? throw new ArgumentNullException(nameof(localProvider));
        this.openAiProvider = openAiProvider ?? throw new ArgumentNullException(nameof(openAiProvider));
    }

    public async IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ICompletionProvider selected = request.Provider.Kind switch
        {
            CompletionProviderKind.LocalLlamaCpp => localProvider,
            CompletionProviderKind.OpenAiCompatible => openAiProvider,
            _ => throw new InvalidOperationException($"Unsupported provider kind: {request.Provider.Kind}"),
        };

        await foreach (CompletionChunkV1 chunk in selected.CompleteAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }
}
