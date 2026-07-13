using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace InputCompleter.Providers.OpenAI;

internal readonly record struct OpenAiStreamEvent(string? Delta, bool IsFinished);

internal static class OpenAiStreamParser
{
    private const int MaximumLineCharacters = 64 * 1024;
    private const int MaximumResponseCharacters = 1024 * 1024;

    public static async IAsyncEnumerable<OpenAiStreamEvent> ParseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, leaveOpen: false);

        await foreach (string line in ReadBoundedLinesAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (line.Length == 0 || line[0] == ':')
            {
                continue;
            }

            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = line.AsSpan(5).Trim();
            if (data.SequenceEqual("[DONE]"))
            {
                yield return new OpenAiStreamEvent(null, true);
                yield break;
            }

            if (data.IsEmpty)
            {
                continue;
            }

            OpenAiStreamEvent parsed;
            try
            {
                using var document = JsonDocument.Parse(data.ToString());
                parsed = ParseEvent(document.RootElement);
            }
            catch (JsonException exception)
            {
                throw new ProviderException("The provider returned malformed streaming JSON.", exception);
            }

            if (parsed.Delta is not null || parsed.IsFinished)
            {
                yield return parsed;
            }
        }
    }

    private static async IAsyncEnumerable<string> ReadBoundedLinesAsync(
        StreamReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        char[] buffer = new char[4096];
        StringBuilder line = new();
        int totalCharacters = 0;
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalCharacters = checked(totalCharacters + read);
            if (totalCharacters > MaximumResponseCharacters)
            {
                throw new ProviderException($"The provider stream exceeded {MaximumResponseCharacters} characters.");
            }

            for (int index = 0; index < read; index++)
            {
                char character = buffer[index];
                if (character == '\n')
                {
                    if (line.Length > 0 && line[^1] == '\r')
                    {
                        line.Length--;
                    }

                    yield return line.ToString();
                    line.Clear();
                    continue;
                }

                line.Append(character);
                if (line.Length > MaximumLineCharacters)
                {
                    throw new ProviderException($"A provider stream line exceeded {MaximumLineCharacters} characters.");
                }
            }
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }

    private static OpenAiStreamEvent ParseEvent(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error))
        {
            var message = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString()
                : null;
            throw new ProviderException(string.IsNullOrWhiteSpace(message)
                ? "The provider reported an error while streaming a completion."
                : $"The provider reported an error: {message}");
        }

        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array)
        {
            throw new ProviderException("The provider stream did not contain a choices array.");
        }

        if (choices.GetArrayLength() == 0)
        {
            return default;
        }

        var choice = choices[0];
        string? delta = null;
        if (choice.TryGetProperty("delta", out var deltaObject) &&
            deltaObject.ValueKind == JsonValueKind.Object &&
            deltaObject.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.String)
        {
            delta = content.GetString();
        }

        var isFinished = choice.TryGetProperty("finish_reason", out var finishReason) &&
            finishReason.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

        return new OpenAiStreamEvent(delta, isFinished);
    }
}
