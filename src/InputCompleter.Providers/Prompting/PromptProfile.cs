using System.Text.Encodings.Web;
using System.Text.Json;
using InputCompleter.Core;

namespace InputCompleter.Providers.Prompting;

public sealed record PromptMessage(string Role, string Content);

public sealed record PromptProfile(int Version, string Id, string SystemPrompt)
{
    private static readonly JsonSerializerOptions ContextJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public IReadOnlyList<PromptMessage> BuildMessages(ContextSnapshotV1 context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var payload = JsonSerializer.Serialize(new
        {
            before = CompletionSanitizer.NormalizeContextText(context.TextBeforeCaret),
            after = CompletionSanitizer.NormalizeContextText(context.TextAfterCaret),
        }, ContextJsonOptions);

        return
        [
            new PromptMessage("system", SystemPrompt),
            new PromptMessage("user", $"Continue the text at the caret represented by the boundary between before and after.\nContext JSON: {payload}"),
        ];
    }
}
