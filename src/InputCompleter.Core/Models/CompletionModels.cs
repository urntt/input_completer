namespace InputCompleter.Core;

public enum CompletionProviderKind
{
    LocalLlamaCpp,
    OpenAiCompatible,
}

public sealed record ProviderProfileV1(
    string Id,
    string DisplayName,
    CompletionProviderKind Kind,
    Uri Endpoint,
    string Model,
    string? CredentialName,
    bool Enabled,
    int PromptProfileVersion);

public sealed record CompletionRequestV1(
    Guid RequestId,
    long Revision,
    ContextSnapshotV1 Context,
    ProviderProfileV1 Provider,
    int ModelContextTokens,
    int MaxTokens,
    int MaxCharacters,
    int PromptProfileVersion);

public sealed record CompletionChunkV1(
    Guid RequestId,
    long Revision,
    string Delta,
    bool IsFinal);

public sealed record CaretRectangleV1(
    double X,
    double Y,
    double Width,
    double Height)
{
    public static CaretRectangleV1 Empty { get; } = new(0, 0, 0, 0);
}

public sealed record TargetIdentityV1(
    nint WindowHandle,
    int ProcessId,
    string ProcessName,
    string ControlRuntimeId)
{
    public bool Matches(TargetIdentityV1? other) =>
        other is not null &&
        WindowHandle == other.WindowHandle &&
        ProcessId == other.ProcessId &&
        string.Equals(ProcessName, other.ProcessName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ControlRuntimeId, other.ControlRuntimeId, StringComparison.Ordinal);
}

public sealed record TargetDescriptorV1(
    TargetIdentityV1 Identity,
    bool IsPassword,
    bool IsSecureDesktop,
    bool IsCredentialUi,
    bool IsElevated,
    bool IsTerminal,
    bool IsGameOrAntiCheat,
    bool SupportsTextCapture);

public sealed record ContextSnapshotV1(
    long Revision,
    TargetDescriptorV1 Target,
    string TextBeforeCaret,
    string TextAfterCaret,
    int SelectionStart,
    int SelectionLength,
    CaretRectangleV1 Caret,
    bool IsImeComposing,
    DateTimeOffset CapturedAt)
{
    public ContextSnapshotV1 LimitContext(int maximumPrefixCharacters, int maximumSuffixCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumPrefixCharacters);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumSuffixCharacters);

        var prefix = TextBeforeCaret.Length <= maximumPrefixCharacters
            ? TextBeforeCaret
            : TextBeforeCaret[^maximumPrefixCharacters..];
        var suffix = TextAfterCaret.Length <= maximumSuffixCharacters
            ? TextAfterCaret
            : TextAfterCaret[..maximumSuffixCharacters];

        return this with
        {
            TextBeforeCaret = prefix,
            TextAfterCaret = suffix,
        };
    }
}
