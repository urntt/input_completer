using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace InputCompleter.Core;

public enum CompletionRejectionReason
{
    None,
    Empty,
    SpecialToken,
    RoleLabel,
    Markdown,
    QuotedOutput,
    AnswerLikeOutput,
}

public sealed record CompletionSanitizationResultV1(
    bool IsAccepted,
    string Text,
    CompletionRejectionReason RejectionReason)
{
    public static CompletionSanitizationResultV1 Reject(CompletionRejectionReason reason) => new(false, string.Empty, reason);

    public static CompletionSanitizationResultV1 Accept(string text) => new(true, text, CompletionRejectionReason.None);
}

public static partial class CompletionSanitizer
{
    public static string NormalizeContextText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return RemoveUnsafeUnicode(value);
    }

    public static CompletionSanitizationResultV1 Sanitize(
        string? rawCompletion,
        ContextSnapshotV1 context,
        int maximumCharacters)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCharacters, 1);

        if (string.IsNullOrEmpty(rawCompletion))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.Empty);
        }

        var firstLine = TakeFirstLine(rawCompletion);
        if (SpecialTokenRegex().IsMatch(firstLine))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.SpecialToken);
        }

        firstLine = RemoveExactPrefixEcho(firstLine, context.TextBeforeCaret);
        firstLine = RemoveUnsafeUnicode(firstLine);

        if (RoleLabelRegex().IsMatch(firstLine))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.RoleLabel);
        }

        if (MarkdownRegex().IsMatch(firstLine))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.Markdown);
        }

        if (QuotedOutputRegex().IsMatch(firstLine))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.QuotedOutput);
        }

        if (LooksLikeQuestion(context.TextBeforeCaret) && AnswerLikeOutputRegex().IsMatch(firstLine))
        {
            return CompletionSanitizationResultV1.Reject(CompletionRejectionReason.AnswerLikeOutput);
        }

        var bounded = TakeTextElements(firstLine, maximumCharacters).TrimEnd();
        return bounded.Length == 0
            ? CompletionSanitizationResultV1.Reject(CompletionRejectionReason.Empty)
            : CompletionSanitizationResultV1.Accept(bounded);
    }

    private static string TakeFirstLine(string value)
    {
        var newlineIndex = value.AsSpan().IndexOfAny('\r', '\n');
        return newlineIndex < 0 ? value : value[..newlineIndex];
    }

    private static string RemoveExactPrefixEcho(string value, string prefix)
    {
        if (prefix.Length > 0 && value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return value[prefix.Length..];
        }

        return value;
    }

    private static string RemoveUnsafeUnicode(string value)
    {
        StringBuilder? builder = null;
        for (var index = 0; index < value.Length; index++)
        {
            char current = value[index];
            UnicodeCategory category = char.GetUnicodeCategory(current);
            bool remove = category is UnicodeCategory.Control or UnicodeCategory.Format
                || current is '\uFFFC' or '\uFFFD';
            if (!remove)
            {
                builder?.Append(current);
                continue;
            }

            builder ??= new StringBuilder(value.Length).Append(value, 0, index);
        }

        return builder?.ToString() ?? value;
    }

    private static bool LooksLikeQuestion(string prefix)
    {
        string current = prefix.TrimEnd();
        return current.EndsWith('?')
            || current.EndsWith('？')
            || ChineseQuestionRegex().IsMatch(current)
            || EnglishQuestionRegex().IsMatch(current);
    }

    private static string TakeTextElements(string value, int maximumCharacters)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(value);
        var count = 0;
        var endIndex = 0;

        while (count < maximumCharacters && enumerator.MoveNext())
        {
            endIndex = enumerator.ElementIndex + enumerator.GetTextElement().Length;
            count++;
        }

        return endIndex == value.Length ? value : value[..endIndex];
    }

    [GeneratedRegex(@"(?:<\|[^\r\n>]*\|>|\[/?INST\]|</?s>|<unk>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialTokenRegex();

    [GeneratedRegex(@"^\s*(?:assistant|user|system|developer|助手|用户|系统)\s*[:：]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleLabelRegex();

    [GeneratedRegex(@"(?:^\s*(?:```|#{1,6}\s|>\s|[-*+]\s|\d+[.)]\s)|`[^`]+`|\*\*[^*]+\*\*|__[^_]+__|\[[^\]]+\]\([^\s)]+\))", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownRegex();

    [GeneratedRegex("^\\s*[\\\"'“”‘’「」『』]", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedOutputRegex();

    [GeneratedRegex(@"^\s*(?:我(?:是|叫|会|可以|认为|觉得)|I(?:'m| am| can| think| believe)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnswerLikeOutputRegex();

    [GeneratedRegex(@"(?:谁|什么|哪(?:个|些|里|儿)?|怎么|为什么|多少|几|是否|吗|呢)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChineseQuestionRegex();

    [GeneratedRegex(@"(?:^|[.!?]\s*)(?:who|what|where|when|why|how|which|is|are|am|do|does|did|can|could|would|will|should)\b[^.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishQuestionRegex();
}
