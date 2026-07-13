using InputCompleter.App.Infrastructure;

namespace InputCompleter.App.Tests;

public sealed class RedactingFileLoggerTests
{
    [Fact]
    public void RedactProperties_NullInput_RemainsNull()
    {
        Assert.Null(RedactingFileLogger.RedactProperties(null));
    }

    [Fact]
    public void RedactProperties_RemovesTextPromptAndKeyValuesCaseInsensitively()
    {
        IReadOnlyDictionary<string, object?> input = new Dictionary<string, object?>
        {
            ["capturedText"] = "private sentence",
            ["PROMPT_LENGTH"] = 42,
            ["apiKey"] = "credential",
            ["revision"] = 17L,
            ["providerKind"] = "local",
        };

        IReadOnlyDictionary<string, object?> result = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            RedactingFileLogger.RedactProperties(input));

        Assert.Equal("[redacted]", result["capturedText"]);
        Assert.Equal("[redacted]", result["PROMPT_LENGTH"]);
        Assert.Equal("[redacted]", result["apiKey"]);
        Assert.Equal(17L, result["revision"]);
        Assert.Equal("local", result["providerKind"]);
        Assert.DoesNotContain(result.Values, value => string.Equals(value as string, "private sentence", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Values, value => string.Equals(value as string, "credential", StringComparison.Ordinal));
    }
}
