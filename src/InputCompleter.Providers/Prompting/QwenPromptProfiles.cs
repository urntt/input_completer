namespace InputCompleter.Providers.Prompting;

public static class QwenPromptProfiles
{
    public const int CurrentVersion = 1;

    private static readonly PromptProfile CurrentProfile = new(
        CurrentVersion,
        "qwen-text-completion-v1",
        "You are an inline text completion engine. Infer the language and style from the supplied context. " +
        "Return only the exact text to insert at the caret. Return one short line, never explain, quote, label, " +
        "format with Markdown, or repeat text that already appears immediately before the caret. If no useful " +
        "continuation is possible, return an empty string.");

    public static PromptProfile Get(int version)
    {
        return version == CurrentVersion
            ? CurrentProfile
            : throw new NotSupportedException($"Prompt profile version {version} is not supported.");
    }
}
