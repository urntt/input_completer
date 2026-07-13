using InputCompleter.Core;

namespace InputCompleter.Core.Tests;

public sealed class CompletionSanitizerTests
{
    [Fact]
    public void Sanitize_TruncatesAtFirstNewline()
    {
        var result = CompletionSanitizer.Sanitize(" first line\r\nsecond line", TestData.CreateSnapshot(1), 64);

        Assert.True(result.IsAccepted);
        Assert.Equal(" first line", result.Text);
    }

    [Fact]
    public void Sanitize_RemovesExactPrefixEchoAndControls()
    {
        var snapshot = TestData.CreateSnapshot(1, prefix: "Hello");

        var result = CompletionSanitizer.Sanitize("Hello\0 world", snapshot, 64);

        Assert.True(result.IsAccepted);
        Assert.Equal(" world", result.Text);
    }

    [Fact]
    public void Sanitize_RemovesBrowserReplacementAndFormattingCharacters()
    {
        var snapshot = TestData.CreateSnapshot(1, prefix: "w");

        var result = CompletionSanitizer.Sanitize("w\uFFFC useful\u200E text\uFFFD", snapshot, 64);

        Assert.True(result.IsAccepted);
        Assert.Equal(" useful text", result.Text);
    }

    [Fact]
    public void Sanitize_LimitsUnicodeTextElementsWithoutSplittingThem()
    {
        var result = CompletionSanitizer.Sanitize("👍🏽a", TestData.CreateSnapshot(1), 1);

        Assert.True(result.IsAccepted);
        Assert.Equal("👍🏽", result.Text);
    }

    [Theory]
    [InlineData("<|assistant|> hello", CompletionRejectionReason.SpecialToken)]
    [InlineData("assistant: hello", CompletionRejectionReason.RoleLabel)]
    [InlineData("用户：你好", CompletionRejectionReason.RoleLabel)]
    [InlineData("```text", CompletionRejectionReason.Markdown)]
    [InlineData("# heading", CompletionRejectionReason.Markdown)]
    [InlineData("- item", CompletionRejectionReason.Markdown)]
    [InlineData("use `inline code` here", CompletionRejectionReason.Markdown)]
    [InlineData("this is **bold**", CompletionRejectionReason.Markdown)]
    [InlineData("open [link](https://example.com)", CompletionRejectionReason.Markdown)]
    [InlineData("\"quoted continuation\"", CompletionRejectionReason.QuotedOutput)]
    [InlineData("“带引号的补全”", CompletionRejectionReason.QuotedOutput)]
    public void Sanitize_RejectsProtocolAndMarkdownOutput(
        string rawCompletion,
        CompletionRejectionReason expectedReason)
    {
        var result = CompletionSanitizer.Sanitize(rawCompletion, TestData.CreateSnapshot(1), 64);

        Assert.False(result.IsAccepted);
        Assert.Equal(expectedReason, result.RejectionReason);
        Assert.Empty(result.Text);
    }

    [Theory]
    [InlineData("你是谁", "我是李华。")]
    [InlineData("what are you", "I am an assistant.")]
    [InlineData("Why", "I think this happens because...")]
    public void Sanitize_RejectsAnswerStyleOutputForQuestionContext(string prefix, string completion)
    {
        var result = CompletionSanitizer.Sanitize(completion, TestData.CreateSnapshot(1, prefix: prefix), 64);

        Assert.False(result.IsAccepted);
        Assert.Equal(CompletionRejectionReason.AnswerLikeOutput, result.RejectionReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\nignored")]
    [InlineData("\0")]
    public void Sanitize_RejectsEmptyEffectiveOutput(string rawCompletion)
    {
        var result = CompletionSanitizer.Sanitize(rawCompletion, TestData.CreateSnapshot(1), 64);

        Assert.False(result.IsAccepted);
        Assert.Equal(CompletionRejectionReason.Empty, result.RejectionReason);
    }
}
