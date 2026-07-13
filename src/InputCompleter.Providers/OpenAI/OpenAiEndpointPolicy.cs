using InputCompleter.Core;

namespace InputCompleter.Providers.OpenAI;

public static class OpenAiEndpointPolicy
{
    private const string ChatCompletionsPath = "/v1/chat/completions";

    public static Uri GetChatCompletionsUri(ProviderProfileV1 profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var endpoint = profile.Endpoint;

        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The provider endpoint must be an absolute HTTP or HTTPS URI.", nameof(profile));
        }

        if (!string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new ArgumentException("Credentials must not be embedded in a provider URI.", nameof(profile));
        }

        if (endpoint.Scheme == Uri.UriSchemeHttp && !endpoint.IsLoopback)
        {
            throw new ArgumentException("Non-loopback provider endpoints must use HTTPS.", nameof(profile));
        }

        if (profile.Kind == CompletionProviderKind.LocalLlamaCpp && !endpoint.IsLoopback)
        {
            throw new ArgumentException("A local llama.cpp provider must use a loopback endpoint.", nameof(profile));
        }

        var existingPath = endpoint.AbsolutePath.TrimEnd('/');
        if (existingPath.EndsWith(ChatCompletionsPath, StringComparison.OrdinalIgnoreCase))
        {
            return endpoint;
        }

        var builder = new UriBuilder(endpoint)
        {
            Query = string.Empty,
            Fragment = string.Empty,
        };

        builder.Path = existingPath.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? string.Concat(existingPath, "/chat/completions")
            : string.Concat(existingPath, ChatCompletionsPath);

        return builder.Uri;
    }
}
