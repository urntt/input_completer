using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using InputCompleter.Core;
using InputCompleter.Providers.Prompting;

namespace InputCompleter.Providers.OpenAI;

public sealed class OpenAiCompatibleClient
{
    private const int MaximumErrorBodyCharacters = 8192;
    private readonly HttpClient httpClient;

    public OpenAiCompatibleClient(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async IAsyncEnumerable<CompletionChunkV1> CompleteAsync(
        CompletionRequestV1 request,
        ProviderProfileV1 profile,
        string? apiKey,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);

        var endpoint = OpenAiEndpointPolicy.GetChatCompletionsUri(profile);
        var prompt = QwenPromptProfiles.Get(request.PromptProfileVersion);
        var messages = prompt.BuildMessages(request.Context);
        var payload = new
        {
            model = profile.Model,
            stream = true,
            max_tokens = request.MaxTokens,
            temperature = 0,
            messages = messages.Select(static message => new { role = message.Role, content = message.Content }),
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload, options: JsonSerializerOptions.Web),
        };
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrEmpty(apiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadErrorBodyAsync(response.Content, cancellationToken).ConfigureAwait(false);
            throw new ProviderException(
                $"The provider returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                response.StatusCode,
                body);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var item in OpenAiStreamParser.ParseAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            if (!string.IsNullOrEmpty(item.Delta))
            {
                yield return new CompletionChunkV1(request.RequestId, request.Revision, item.Delta, false);
            }

            if (item.IsFinished)
            {
                yield return new CompletionChunkV1(request.RequestId, request.Revision, string.Empty, true);
                yield break;
            }
        }

        throw new ProviderException("The provider stream ended without a completion terminator.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ProviderException("The provider request failed.", exception);
        }
    }

    private static async Task<string?> ReadErrorBodyAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream, leaveOpen: false);
        char[] buffer = new char[MaximumErrorBodyCharacters];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total == 0 ? null : new string(buffer, 0, total);
    }
}
